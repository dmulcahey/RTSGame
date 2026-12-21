"""Validate the real offscreen player after Unity exits."""
from collections import Counter
import csv
from functools import lru_cache
from heapq import heappop, heappush
from itertools import groupby, islice, zip_longest
import json
from math import isfinite
import re
from statistics import median

import feature_evidence
import measure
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


CONTROL_COLUMNS = "load threads gpuRounds cpuRounds cpuNs first last cpuHash".split()
# Six orderings, two complete rotations. Check all later tickets but fix the
# comparison sample size before seeing any results or callback delays.
_ROTATION = (1, 2, 3, 2, 3, 1, 3, 1, 2, 1, 3, 2, 3, 2, 1, 2, 1, 3)
_PROOF_POLLS = 2 * len(_ROTATION)


def _pulse(value, rounds):
    for _ in range(rounds):
        value ^= value << 13 & 0xffffffff
        value ^= value >> 17
        value ^= value << 5 & 0xffffffff
    return value


@lru_cache(maxsize=2)
def _cpu_hash(rounds):
    return _pulse(1, rounds)


def _control(row, poll):
    expected = _ROTATION[poll % len(_ROTATION)] if (row["camera"], row["edge"]) == ("primary", "after") else 0
    if not expected:
        require(not any(row[k] for k in CONTROL_COLUMNS), "Unexpected load at passive Metal edge")
        return
    threads = 1 << 18
    gpu = 4096 if expected == 2 else 8
    cpu = 1 << 20 if expected == 3 else 8
    require((row["load"], row["threads"], row["gpuRounds"], row["cpuRounds"]) == (expected, threads, gpu, cpu),
            "Wrong Metal sensitivity treatment")
    seed = row["serial"] & 0xffffffff
    require(row["first"] == _pulse(seed, gpu) and row["last"] == _pulse((seed + threads - 1) & 0xffffffff, gpu),
            "Unconfirmed Metal dispatch output")
    require(row["cpuHash"] == _cpu_hash(cpu) and 0 <= row["cpuNs"] <= (row["complete"] - row["issued"])*1e9,
            "Unconfirmed CPU control")


def _sensitivity(rows, ambiguous):
    result = dict(scope="tagged command buffer and CPU control only", polls=len(rows), status="inconclusive")
    if ambiguous or len(rows) != _PROOF_POLLS:
        return dict(result, reason="ambiguous submissions" if ambiguous else "incomplete rotations")
    groups = [{r["load"]: r for r in rows[i:i+3]} for i in range(0, len(rows), 3)]
    # Require both the median shift and consistent local separation, independently
    # for GPU execution and thread CPU time. Completion-handler delay is neither.
    for channel, treatment, floor_ms in (("gpu", 2, .05), ("cpu", 3, .25)):
        def value(row):
            return (row["gpuEnd"]-row["gpuStart"])*1000 if channel == "gpu" else row["cpuNs"]*1e-6
        def separated(points):
            other = max(t for key, t in points.items() if key != treatment)
            return points[treatment] > max(1.5 * other, other + floor_ms)
        medians = {key: median(value(group[key]) for group in groups) for key in (1, 2, 3)}
        votes = sum(separated({k: value(v) for k, v in group.items()}) for group in groups)
        result[channel] = dict(referenceMs=medians[1], gpuLoadMs=medians[2], cpuLoadMs=medians[3],
                               groups=len(groups), separated=votes,
                               detected=separated(medians) and votes*6 >= 5*len(groups))
    if result["gpu"]["detected"] and result["cpu"]["detected"]:
        return dict(result, status="verified")
    return dict(result, reason="insufficient independent load separation")


def _markers(reader, controlled):
    require(reader.fieldnames == CLOCK_COLUMNS + (CONTROL_COLUMNS if controlled else []), "Unexpected Metal clock columns")
    for serial, row in enumerate(reader, 1):
        require(None not in row and all(row.values()), "Incomplete Metal marker")
        r = {k: v if k in ("name", "stage", "camera", "edge") else float(v) if k in CLOCK_TIMES else int(v)
             for k, v in row.items()}
        require(r["serial"] == serial, "Stale or missing Metal ticket")
        require(r["phase"] == 4 and r["result"] == 1 and r["status"] == 4 and r["error"] == 0 and
                r["unityQueue"] == 1 and min(r["thread"], r["registry"], r["buffer"], r["width"], r["height"]) > 0,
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
        self.distinct = self.repeated = 0
        self.sum = 0.
        self.intervals = Counter()
        self.controls = set()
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
                self.controls.discard(uid)
                self.intervals[uid[2:]] -= 1
                if not self.intervals[uid[2:]]:
                    del self.intervals[uid[2:]]
                self.active[token] -= 1
                if not self.active[token]:
                    del self.active[token]
                if not self.active:
                    self.union += when - self.start

    def observe(self, row):
        self.advance(row["issued"])
        uid = row["uid"]
        if row.get("load"):
            require(uid not in self.controls, "Repeated control in one command buffer")
            self.controls.add(uid)
        if uid not in self.pending:
            # Equal endpoints on distinct buffers are unresolved even when
            # the claimed union is small. Repeated edges on one UID are normal.
            self.repeated += bool(self.intervals[uid[2:]])
            self.intervals[uid[2:]] += 1
            self.sum += row["gpuEnd"] - row["gpuStart"]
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
    invocation = json.loads(read(folder / "invocation.json"), object_pairs_hook=unique)
    env = invocation["environment"]
    controlled = env.get("CROSSING_GPU_CONTROL") == "triplet"
    require(env.get("CROSSING_GPU_TAGS") == "1" and env.get("CROSSING_GPU_CONTROL") in (None, "triplet") and
            info.get("triplet", False) is controlled and "-batchmode" in invocation["command"],
            "Unbound offscreen Metal control")
    frequencies = [measure.frame_clock(line.split("=", 1)[1]) for line in player if line.startswith("cpuTimerFrequency=")]
    require(len(frequencies) == 1, "Missing Unity CPU clock")
    paths = (folder / "frames.csv", folder / "metal.csv")
    require(all(p.is_file() and not p.is_symlink() for p in paths), "Missing Metal trace or polls")
    events = polls = mirrors = paired = split = shared = 0
    last_cycle = last_frame = poll = -1
    previous = set()
    registry = None
    buffers = _TaggedBuffers(info["ring"])
    measured = _TaggedBuffers(info["ring"])
    unity = Counter()
    controls = []
    later = multi = measured_polls = 0
    completed = callback_lag = 0.
    with (paths[0].open(encoding="utf-8-sig", newline="") as frames,
          paths[1].open(encoding="utf-8-sig", newline="") as markers):
        groups = groupby(_markers(csv.DictReader(markers), controlled), lambda r: (r["name"], r["stage"], r["i"], r["frame"]))
        for sample, group in zip_longest(measure.fresh_stamps(csv.DictReader(frames)), groups):
            require(sample is not None and group is not None, "Missing or unexpected Metal poll")
            row, stamp, fresh = sample
            state = measure.verify_gpu_sample(row, frequencies[0])
            unity[state if fresh else "Stale" if stamp else "Missing"] += 1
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
            later += completed > pair[0]["issued"]
            completed = max(r["complete"] for r in pair)
            measured_polls += cycle > 0
            for r in pair:
                if controlled:
                    _control(r, poll)
                    if r["load"] and cycle == 1 and poll < _PROOF_POLLS:
                        controls.append(r)
                callback_lag = max(callback_lag, r["complete"] - r["gpuEnd"])
                require(registry in (None, r["registry"]), "Metal device changed")
                registry = r["registry"]
                require(r["camera"] != "primary" or [r["width"], r["height"]] == size, "Changed primary dimensions")
                buffers.observe(r)
                if cycle:
                    measured.observe(r)
            for a, b in zip(pair[::2], pair[1::2], strict=True):
                require((a["edge"], b["edge"]) == ("before", "after") and
                        all(a[k] == b[k] for k in ("camera", "width", "height")), "Unmatched Metal camera edges")
                if a["uid"] == b["uid"]:
                    paired += 1
                else:
                    split += 1
            current = {r["uid"] for r in pair}
            multi += len(current) > 1
            shared += bool(previous & current)
            previous = current
            last_cycle, last_frame = cycle, frame
    require(last_cycle == cycles and events > 0 and (events, polls, mirrors) ==
            (info["events"], info["polls"], info["mirrors"]), "Incomplete Metal trace counts")
    buffers.advance(float("inf"))
    measured.advance(float("inf"))
    ambiguous = buffers.ambiguous or buffers.repeated > 0
    # Unity reports an earlier frame. Compare coverage over the trace, never
    # align that duration with the camera buffers returned in the same poll.
    sample = dict(controlled=controlled, polls=measured_polls, distinctBuffers=None if ambiguous else measured.distinct,
                  unionMs=measured.union*1000, overlapMs=max(0., measured.sum-measured.union)*1000,
                  taggedMsPerPoll=None if controlled or ambiguous or not measured_polls else measured.union*1000/measured_polls)
    return dict(events=events, polls=polls, cyclesIncludingWarmup=last_cycle+1, mirrors=mirrors,
                multipleBufferPolls=multi, repeatedIntervals=buffers.repeated,
                callbacksPastNextPoll=later, maxCallbackLagMs=callback_lag*1000,
                unityGpuEvidence=dict(unity), measured=sample,
                sensitivity=_sensitivity(controls, ambiguous) if controlled else None,
                sameBufferPairs=paired, splitBufferPairs=split, adjacentPollsSharingBuffers=shared,
                uniqueTaggedBuffers=None if buffers.ambiguous else buffers.distinct, observedUnionMs=buffers.union*1000,
                fullFrameGpuMs=None, passCoverage=None, presentation="untested", mode=info["mode"],
                target=size, device=info["device"])
