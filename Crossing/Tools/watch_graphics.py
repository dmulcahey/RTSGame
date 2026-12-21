"""Validate the real offscreen player after Unity exits."""
import json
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
