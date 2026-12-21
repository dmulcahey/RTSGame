"""Validate the real offscreen player after Unity exits."""
from collections import Counter
import csv
from heapq import heappop, heappush
from itertools import groupby, islice, zip_longest
import json
from math import isfinite
import re

import feature_evidence
from watch_stops import require, read
from workspace import unique
from unity_log import check_shutdown


# On this pinned Editor, GfxDevice and SystemInfo use different names.
# A build control has no switches. It must realize the packaged native mode.
MODES = {
    "native": (("-force-gfx-jobs", "native"), "ClientWorkerNativeJobs", "NativeGraphicsJobs"),
    "legacy": (("-force-gfx-jobs", "legacy"), "ClientWorkerJobs", "LegacyJobified"),
    "split": (("-force-gfx-jobs", "split"), "SplitJobs", "NativeGraphicsJobsSplitThreading"),
    "mt": (("-force-gfx-mt",), "Threaded", "MultiThreaded"),
    "st": (("-force-gfx-st",), "NonThreaded", "SingleThreaded"),
    "direct": (("-force-gfx-direct",), "Direct", "Direct"),
}
MODES["build"] = ((), *MODES["native"][1:])
WALKERS = ("production", "reference", "verify", "omit")


def runtime(text, graphics, backend, workers=None):
    check_shutdown(text)
    require(graphics in MODES, "Missing or unknown graphics request")
    _, device, api = MODES[graphics]
    created = re.findall(r"^GfxDevice: creating device client; kGfxThreadingMode(\w+)\s*$", text, re.M)
    actual = re.findall(r"^Watch runtime backend=(\w+) device=(\w+) graphics=(\w+) workers=(\d+)\s*$", text, re.M)
    require(created == [device] and len(actual) == 1 and actual[0][:3] == (backend, "Metal", api),
            f"Watch graphics mismatch. Requested {graphics} on {backend}, got {created} and {actual}")
    count = actual[0][3]
    if workers is not None:
        queue = re.findall(r"^JobSystem: .*job-worker-count value (\d+)\s*$", text, re.M)
        require(queue == [workers] and count == workers, f"Watch worker activation mismatch. {workers}, {queue}, {count}")
    threading = feature_evidence.record(
        dict(target="Metal", capability="unknown", environment="available", requested=graphics,
             active=actual[0][2], reason="SystemInfo"), witness=("GfxDevice:" + created[0], api))
    features = dict(graphicsThreading=threading, hdrPresentation=feature_evidence.display(text, scope="offscreen"))
    return dict(graphics=api, workers=int(count), backend=backend, features=features)


def retained(folder, log, identity):
    """Repeat runtime checks from the retained request and player inputs."""
    case = json.loads(read(folder / "case.json"), object_pairs_hook=unique)
    inputs = identity.get("inputs", {})
    native = "GameAssembly.dylib" in inputs
    require(native != ("Assembly-CSharp.dll" in inputs), "Missing or ambiguous Watch backend")
    backend = "IL2CPP" if native else "Mono"
    return runtime(log, case.get("graphics"), backend)["features"]


def witness(data, mode):
    require(isinstance(data, dict) and data.get("Mode") == mode, "Unexpected Metal submission path")
    def read(key):
        value = data.get(key)
        require(type(value) is int and value >= 0, f"Invalid walker counter {key}")
        return value
    require(read("Pending") == read("Errors") == 0, "Outstanding walker errors or readers")
    if mode == "reference":
        require(read("Dispatches") == read("Enrolled") == read("Commands") == 0, "Metal ran in the reference")
    elif mode in ("verify", "omit"):
        count = read("Witnesses")
        require(count > 0 and read("Dispatches") == 3 * count and read("Commands") > 0 and
                read("Verified") + read("Mismatches") == count and
                read("Mismatches") == read("Omissions") and (read("Omissions") > 0) == (mode == "omit"),
                "Missing or mismatched GPU walker arguments")
        require(all(read(key) > 0 for key in ("Frames", "Enrolled", "Readbacks", "BytesUploaded", "BytesRead",
                                             "MainRendered")) and data.get("MainCamera"),
                "No completed Metal walker submission")
        if read("MirrorRendered"):
            require(data.get("MirrorCamera") and data["MainCamera"] != data["MirrorCamera"],
                    "Duplicate walker camera identity")
    return data


def confirm(folder, args, text, backend, workers):
    observed = runtime(text, args.graphics, backend, workers)
    if not args.replay:
        card = (folder / "player.txt").read_text()
        require(re.findall(r"^graphics=(\w+) workers=(\d+)$", card, re.M) ==
                [(observed["graphics"], str(observed["workers"]))], "Live Watch runtime changed")
    if args.metal_walkers != "production":
        labels = ["sequence" if args.sequence else "stop"] if args.replay else range(args.cycles + 1)
        for label in labels:
            path = folder / f"walkers-{label}.json"
            witness(json.loads(path.read_bytes(), object_pairs_hook=unique), args.metal_walkers)
    return observed


CLOCK_COLUMNS = ("serial,name,stage,i,frame,camera,edge,width,height,phase,result,issued,event,"
                 "buffer,registry,thread,mainThread,unityQueue,encoder,status,error,gpuStart,gpuEnd,complete").split(",")
CLOCK_TIMES = ("issued", "event", "gpuStart", "gpuEnd", "complete")


def _markers(reader):
    require(reader.fieldnames == CLOCK_COLUMNS, "Unexpected Metal clock columns")
    for serial, row in enumerate(reader, 1):
        require(None not in row and all(row.values()), "Incomplete Metal marker")
        r = {k: v if k in ("name", "stage", "camera", "edge") else float(v) if k in CLOCK_TIMES else int(v)
             for k, v in row.items()}
        require(r["serial"] == serial, "Stale or missing Metal ticket")
        require(r["phase"] == 4 and r["result"] == 1 and r["status"] == 4 and r["error"] == 0 and
                r["unityQueue"] == 1 and min(r["thread"], r["registry"], r["width"], r["height"]) > 0,
                f"Missing or failed Unity Metal completion at ticket {serial}")
        require(all(isfinite(r[k]) for k in CLOCK_TIMES) and
                0 < r["issued"] <= r["event"] <= r["gpuStart"] < r["gpuEnd"] <= r["complete"],
                f"Invalid Metal execution interval at ticket {serial}")
        # A buffer address can be recycled. Merge only the same device, token
        # and exact execution interval, even across camera or poll boundaries.
        r["uid"] = (r["registry"], r["buffer"], r["gpuStart"], r["gpuEnd"])
        yield r


class _TaggedBuffers:
    """Sweep observed GPU endpoints, bounded by the native in-flight ring."""

    def __init__(self, ring):
        self.ring = ring
        self.pending = set()
        self.edges = []
        self.active = Counter()
        self.issued = self.start = self.union = 0.
        self.distinct = 0
        self.ambiguous = False

    def advance(self, issued):
        # Only ticket issue is ordered. A subsequent GPU start cannot precede
        # this host timestamp. Finish equal-time ends before accepting starts.
        require(issued >= self.issued, "Reordered Metal ticket issue")
        self.issued = issued
        while self.edges and self.edges[0][:2] < (issued, True):
            when, entering, uid = heappop(self.edges)
            token = uid[1]
            if entering:
                if not self.active:
                    self.start = when
                # A token can be recycled after retirement. Overlapping
                # lifetimes for the same token leave its identity unresolved.
                self.ambiguous |= token in self.active
                self.active[token] += 1
            else:
                self.pending.remove(uid)
                self.active[token] -= 1
                if not self.active[token]:
                    del self.active[token]
                if not self.active:
                    self.union += when - self.start

    def observe(self, row):
        self.advance(row["issued"])
        uid = row["uid"]
        if uid not in self.pending:
            require(len(self.pending) < self.ring, "Metal intervals exceed outstanding ticket capacity")
            self.pending.add(uid)
            heappush(self.edges, (row["gpuStart"], True, uid))
            heappush(self.edges, (row["gpuEnd"], False, uid))
            self.distinct += 1


def clock(folder, player, cycles):
    """Match each live Watch poll to its submitted camera pairs in bounded space."""
    info = json.loads(read(folder / "gpu-info.json"), object_pairs_hook=unique)
    counters = ("events", "polls", "mirrors", "failed", "pending", "ring", "renderWidth", "renderHeight")
    require(all(type(info.get(k)) is int and info[k] >= 0 for k in counters) and info["ring"] > 0 and
            info.get("requested") is True and info.get("sealedTrace") is True and info["failed"] == info["pending"] == 0,
            "Unrequested, interrupted or failed Metal trace")
    require(info.get("plugin") == "IUnityGraphicsMetalV2" and info.get("api") == "Metal" and
            info.get("target") == "Watch RenderTexture" and info.get("presentation") == "unobserved" and
            info.get("coverage") == "camera request boundaries only", "Unverified Metal boundary")
    size = [info["renderWidth"], info["renderHeight"]]
    require(len(player) > 9 and [info.get(k) for k in ("unity", "build", "device", "driver")] ==
            [player[i] for i in (0, 1, 3, 4)] and player[6].endswith(f"size={size[0]}x{size[1]}") and
            player[9].startswith(f"graphics={info.get('mode')} "), "Stale Metal player or dimensions")
    paths = (folder / "frames.csv", folder / "metal.csv")
    require(all(p.is_file() and not p.is_symlink() for p in paths), "Missing Metal trace or polls")
    events = polls = mirrors = paired = split = shared = 0
    last_cycle = last_frame = poll = -1
    previous = set()
    registry = None
    buffers = _TaggedBuffers(info["ring"])
    with (paths[0].open(encoding="utf-8-sig", newline="") as frames,
          paths[1].open(encoding="utf-8-sig", newline="") as markers):
        groups = groupby(_markers(csv.DictReader(markers)), lambda r: (r["name"], r["stage"], r["i"], r["frame"]))
        for row, group in zip_longest(csv.DictReader(frames), groups):
            require(row is not None and group is not None, "Missing or unexpected Metal poll")
            cycle, frame = int(row["cycle"]), int(row["pollFrame"])
            require(cycle >= 0 and last_cycle <= cycle <= last_cycle + 1 and frame > last_frame, "Reordered Watch poll")
            poll = poll + 1 if cycle == last_cycle else 0
            key, values = group
            require(key == (f"cycle{cycle}", "sample" if cycle else "settle", poll, frame), "Stale Metal poll")
            pair = list(islice(values, 5))
            views = [r["camera"] for r in pair[::2]]
            require(len(pair) in (2, 4) and views.count("primary") == 1 and views.count("mirror") == len(views)-1,
                    "Incomplete or repeated camera pair")
            events += len(pair)
            polls += 1
            mirrors += len(views)-1
            for r in pair:
                require(registry in (None, r["registry"]), "Metal device changed")
                registry = r["registry"]
                require(r["camera"] != "primary" or [r["width"], r["height"]] == size, "Changed primary dimensions")
                buffers.observe(r)
            for a, b in zip(pair[::2], pair[1::2], strict=True):
                require((a["edge"], b["edge"]) == ("before", "after") and
                        all(a[k] == b[k] for k in ("camera", "width", "height")), "Unmatched Metal camera edges")
                if a["uid"] == b["uid"]:
                    paired += 1
                else:
                    split += 1
            current = {r["uid"] for r in pair}
            shared += bool(previous & current)
            previous = current
            last_cycle, last_frame = cycle, frame
    require(last_cycle == cycles and events > 0 and (events, polls, mirrors) ==
            (info["events"], info["polls"], info["mirrors"]), "Incomplete Metal trace counts")
    buffers.advance(float("inf"))
    return dict(events=events, polls=polls, cyclesIncludingWarmup=last_cycle+1, mirrors=mirrors,
                sameBufferPairs=paired, splitBufferPairs=split, adjacentPollsSharingBuffers=shared,
                uniqueTaggedBuffers=None if buffers.ambiguous else buffers.distinct, observedUnionMs=buffers.union*1000,
                fullFrameGpuMs=None, passCoverage=None, presentation="untested", mode=info["mode"],
                target=size, device=info["device"])
