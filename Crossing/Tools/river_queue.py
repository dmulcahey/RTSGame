"""Private river-only readback after the isolated launch and landscape checks."""
import csv
import json

import watch_graphics as graphics
from watch_stops import read, require, sha, valid_hash
from workspace import unique


def verify(folder, *, digest, build, clock=None, pairs=None):
    """Use the existing completed-camera receipt, never infer work from stills."""
    def load(name):
        return json.loads(read(folder / name), object_pairs_hook=unique)

    from watch import VARIABLE_MIRRORS, ARC_FRAMES, landscape_receipt
    run = load("invocation.json")
    env = run["environment"]
    require(env.get("CROSSING_WATCH_RIVER_QUEUE") == "queue-v1" and
            env.get("CROSSING_GPU_TAGS", "0") == "0" and "CROSSING_GPU_CONTROL" not in env and
            "-batchmode" in run["command"] and valid_hash(digest) and
            env.get("CROSSING_WATCH_LANDSCAPE_SHA256") == digest == sha(read(folder / "landscape-input.json")),
            "Not a dedicated river queue capture")
    if clock is None:
        clock = run.get("hostClock")
    require(clock == run.get("hostClock"), "Different river host clock")
    # Never infer attendance from shading, dry pixels, or missing native rows.
    # Bind each sparse request to independent camera/route and mirror receipts.
    planar = True
    if digest in VARIABLE_MIRRORS:
        frames = load("landscape.json")["frames"]
        require(isinstance(frames, list) and len(frames) == ARC_FRAMES and
                all((r["name"], r["submissions"], r["input"], r["build"]) ==
                    (f"arc-{i:03}", i+2, digest, build) for i, r in enumerate(frames)),
                "Wrong variable mirror sample sequence")
        planar = [r["planar"] for r in frames]
    measured = landscape_receipt(read(folder / "unity.log").decode("utf-8-sig"), planar, digest)
    require(pairs is None or pairs == measured, "Different river camera ledger")
    pairs = measured
    turns = len(pairs)
    active = [planar[0], *planar] if digest in VARIABLE_MIRRORS else [True]*turns
    if digest in VARIABLE_MIRRORS:
        require(all(pairs[i][1] <= r["frame"] and (i+1 == turns or r["frame"] < pairs[i+1][0])
                    for i, r in enumerate(frames, 1)), "Wrong variable mirror camera frame")
    requests = sum(active)
    info = load("river-gpu-info.json")
    player = read(folder / "player.txt").decode("utf-8-sig").splitlines()
    require(turns in (2, 38) and info.get("build") == build == player[1] and
            [info.get(k) for k in ("unity", "device", "driver")] == [player[0], player[3], player[4]] and
            player[6].startswith(f"graphics={info.get('mode')} ") and
            info.get("riverDigest") == digest and info.get("coverage") == "mirror request only" and
            info.get("plugin") == "IUnityGraphicsMetalV2" and info.get("api") == "Metal" and
            info.get("target") == "Watch river RenderTexture" and info.get("presentation") == "unobserved" and
            info.get("format") == "R16G16B16A16_SFloat" and info.get("requested") is True and
            info.get("triplet") is False and info.get("sealedTrace") is True, "Unsealed or stale river trace")
    counts = dict(riverTurns=turns, riverPairs=requests, mirrors=requests, polls=requests, events=2*requests,
                  frameEdges=2*requests, probeBegins=0, probeEnds=0, pending=0, failed=0,
                  renderWidth=1280, renderHeight=720)
    require(all(type(info.get(k)) is int and info[k] == v for k, v in counts.items()) and
            type(info.get("ring")) is int and info["ring"] >= 4*turns and
            type(info.get("unavailableEdges")) is int, "Incomplete river queue evidence")
    paths = [folder / name for name in ("river-metal.csv", "river-frame-gpu.csv")]
    require(all(p.is_file() and not p.is_symlink() for p in paths), "Missing river markers")
    registry = None
    samples = []
    with paths[0].open(encoding="utf-8-sig", newline="") as events, paths[1].open(encoding="utf-8-sig", newline="") as edges:
        rows = graphics._markers(csv.DictReader(events), False)
        queue = graphics._QueueFrames(edges, info, clock, river=True)
        for i, (frame, _) in enumerate(pairs):
            if not active[i]:
                continue
            cycle = int(i > 0)
            pair = [next(rows, None), next(rows, None)]
            for edge, r in zip(("before", "after"), pair):
                require(r is not None and r["camera"] == "mirror" and r["edge"] == edge and
                        r["name"] == f"cycle{cycle}" and r["stage"] == ("sample" if cycle else "settle") and
                        (r["i"], r["frame"], r["width"], r["height"]) == (i, frame, 1280, 720) and
                        registry in (None, r["registry"]), "Wrong river camera, sample or device")
                registry = r["registry"]
            require(pair[0]["event"] <= pair[1]["event"] and pair[0]["issued"] <= pair[1]["issued"],
                    "Reversed river command markers")
            elapsed = queue.observe(cycle, i, frame, 0, pair)
            if cycle:
                samples.append(dict(turn=i, frame=frame, queueElapsedMs=elapsed))
        require(next(rows, None) is None, "Extra river camera tags")
        result = queue.finish()
    require(sum(result["gaps"].values()) == info["unavailableEdges"], "Missing river counter failure")
    report = {k: result[k] for k in ("scope", "status", "gaps", "queueElapsedMs", "includesIdle",
                                     "includesSynchronization", "gpuBusyMs", "presentation")}
    report.update(completeRequests=result["completeFrames"], measuredRequests=result["measuredFrames"],
                  requests=samples if result["status"] == "verified" else None)
    if digest in VARIABLE_MIRRORS:
        report.update(settleSubmitted=active[0], noMirrorSubmission=[
            dict(turn=i, frame=pairs[i][0]) for i, submitted in enumerate(active) if not submitted])
    return report
