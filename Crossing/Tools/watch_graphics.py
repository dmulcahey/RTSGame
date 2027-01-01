"""Validate the real offscreen player after Unity exits."""
from collections import Counter
from contextlib import nullcontext
import csv
from functools import lru_cache
from heapq import heappop, heappush
from itertools import groupby, islice, zip_longest
import json
from math import gcd, isfinite, ulp
import re
from statistics import median

import feature_evidence
import measure
from watch_stops import require, read, sha, valid_hash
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
WALKERS = ("production", "reference", "verify", "omit", "passes")
UPLOAD_KEY = "CROSSING_WALKER_UPLOAD"
UPLOAD_MODES = ("direct", "merge", "scatter")
DEFAULT_UPLOAD = "scatter"


def check_player_log(text, path):
    if any(fragment in text for fragment in
           ("Exception:", "Assertion failed", "Failed to initialize graphics", "Shader error",
            "Failed to load plugin", "Plugin loading is only allowed on main thread")):
        raise RuntimeError(f"Unity reported a failure. Inspect {path}")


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
    check_player_log(log, folder / "unity.log")
    case = json.loads(read(folder / "case.json"), object_pairs_hook=unique)
    inputs = identity.get("inputs", {})
    native = "GameAssembly.dylib" in inputs
    require(native != ("Assembly-CSharp.dll" in inputs), "Missing or ambiguous Watch backend")
    backend = "IL2CPP" if native else "Mono"
    return runtime(log, case.get("graphics"), backend)["features"]


# Each successful submission publishes one pose and one sweep per input slot.
# Separate the two native input tables from indirect outputs and callback reads.
RESIDENT_COUNTERS = ("Frames Enrolled NativeSelections NativeMirrors ReleasedMirrors NativeRows NativeDirtyRows "
                     "DensePublishes DenseExtraRows SparsePublishes StablePublishes DirtyRanges "
                     "BytesCopied BytesUploaded BytesRead Interpolated Readbacks Fences Waits "
                     "PageMarkers TailMarkers LateInvalidations Witnesses PositionMismatches VerifiedPositions "
                     "DenseExtraBytes DenseTrimmedBytes DenseSplits DenseInteriorBytes "
                     "InputSeeds SharedPublishes SharedInputBytes MergedRanges MergeExtraBytes StagingMisses "
                     "PoseCalls SweepCalls PoseBytes SweepBytes PatchDispatches PatchRows PatchCopyBytes PatchIndexBytes "
                     "AcquireTicks PlanTicks CopyTicks SetDataTicks PatchTicks PatchObserved PatchCompletedPages "
                     "RetainedPoses RetainedSelections RetainedInputFrames RetainedInputRows RedrawFrames RedrawRows "
                     "PatchObservedTicks RepeatedFrames RepeatedSelections RepeatedEnrolled RepeatedInterpolated "
                     "RepeatedInversesReused RepeatedPoseBytes RepeatedSweepBytes RepeatedStablePublishes "
                     "RepeatedDirtyRows RepeatedDenseExtraBytes RepeatedDenseTrimmedBytes").split()


# RidgeMetalPose, RidgeWalkerCompute.Input and uint slot indices.
_POSE, _SWEEP, _INDEX = 288, 64, 4


def _columns(rows, size):
    """A mixed payload has exactly one possible count for each stride."""
    poses, rem = divmod(size - rows * _SWEEP, _POSE - _SWEEP)
    require(not rem and 0 <= poses <= rows, "Invalid walker payload strides")
    return poses, rows - poses


def _uploads(d, strategy):
    patches, pages = d["PatchDispatches"], d["PatchCompletedPages"]
    require(pages <= patches <= 2 * pages and pages <= d["Frames"] and patches == d["PatchObserved"]
            and patches <= d["SparsePublishes"] and patches <= d["PatchRows"]
            and d["PatchIndexBytes"] == d["PatchRows"] * _INDEX
            and (patches or not (d["PatchRows"] or d["PatchTicks"] or d["PatchObservedTicks"]))
            and (strategy == "Scatter" or not (patches or d["StagingMisses"])),
            "Unproved walker patch completion")
    require(d["RepeatedInversesReused"] <= d["RepeatedEnrolled"]
            and d["RepeatedFrames"] <= d["RepeatedEnrolled"] <= d["RepeatedSelections"] <= d["NativeSelections"]
            and all(d["Repeated" + name] <= d[name] for name in
                    ("Frames", "Enrolled", "Interpolated", "PoseBytes", "SweepBytes", "StablePublishes",
                     "DenseExtraBytes", "DenseTrimmedBytes"))
            and d["RepeatedDirtyRows"] <= d["NativeDirtyRows"], "Invalid repeated walker transfers")
    require(d["SharedPublishes"] <= d["StablePublishes"] and d["InputSeeds"] == d["NativeMirrors"]
            and bool(d["SharedPublishes"]) == bool(d["SharedInputBytes"])
            and _SWEEP * d["SharedPublishes"] <= d["SharedInputBytes"] <= d["NativeRows"] // 2 * (_POSE + _SWEEP)
            and d["DenseSplits"] <= d["DensePublishes"] and not d["DenseInteriorBytes"] % _POSE
            and bool(d["DenseSplits"]) == bool(d["DenseInteriorBytes"])
            and d["DenseInteriorBytes"] >= 64 * _POSE * d["DenseSplits"], "Invalid walker resident ranges")
    padding = d["MergeExtraBytes"]
    require(bool(padding) == bool(d["MergedRanges"]) and padding >= _SWEEP * d["MergedRanges"]
            and (not padding or strategy != "Direct" and d["SparsePublishes"] > patches)
            and d["BytesUploaded"] == d["PoseBytes"] + d["SweepBytes"]
            and d["DirtyRanges"] == d["PoseCalls"] + d["SweepCalls"]
            and d["DirtyRanges"] >= d["DensePublishes"] + d["DenseSplits"] + d["SparsePublishes"] + patches
            and (d["Frames"] or not d["DirtyRanges"]), "Unaccounted walker uploads")
    dirty = _columns(d["NativeDirtyRows"], d["BytesCopied"] - d["DenseExtraBytes"] - padding)
    dense = _columns(d["DenseExtraRows"], d["DenseExtraBytes"])
    staged = _columns(d["PatchRows"], d["PatchCopyBytes"] - d["PatchIndexBytes"])
    # Each input lease can independently clear a retired suffix. These
    # transfers do not copy live rows or include any patch indices.
    spare = 0
    for i, (name, stride) in enumerate((("Pose", _POSE), ("Sweep", _SWEEP))):
        sent, rem = divmod(d[name + "Bytes"] - staged[i] * _INDEX, stride)
        calls = d[name + "Calls"]
        live = dirty[i] + dense[i]
        require(not rem and staged[i] <= dirty[i] and live <= sent and live <= d["NativeRows"] // 2
                and bool(calls) == bool(sent) and calls <= sent + staged[i] and (not staged[i] or calls >= 2),
                "Invalid walker column transfer")
        spare += (sent - live) * stride
    require(spare >= padding and not padding % gcd(_POSE, _SWEEP) and sum(bool(n) for n in staged) <= patches
            and d["BytesCopied"] + d["SharedInputBytes"] + d["DenseInteriorBytes"] + d["DenseTrimmedBytes"]
                <= d["NativeRows"] // 2 * (_POSE + _SWEEP),
            "Invalid walker padding or patch membership")


def residency(row, previous=None):
    """Admit work from this interval only. A retained mirror can span several cycles."""
    for item in (row,) if previous is None else (previous, row):
        require(all(type(item.get(k)) is int and 0 <= item[k] < 2**63 for k in RESIDENT_COUNTERS),
                "Missing or inconsistent Metal residency counters")
        # Only production has no argument, index or position observers.
        # Each page proof is a fence or a single uint readback. Check both
        # snapshots so the same erroneous offset cannot cancel in a delta.
        if item["Mode"] == "production":
            require(item["Witnesses"] == 0 and item["PageMarkers"] == item["Fences"] + item["Readbacks"]
                    and item["BytesRead"] == _INDEX * item["Readbacks"],
                    "Inconsistent production walker completion markers")
        # Stopwatch frequency is a gauge, independent of Unity's frame timer.
        hz, mode = item.get("ClockFrequency"), item.get("UploadStrategy")
        require(type(hz) is int and ((0 < hz < 2**63 and mode in tuple(m.title() for m in UPLOAD_MODES))
                or (not hz and mode in ("", None) and not item["Frames"])), "Invalid walker mode or clock")
    delta = {k: row[k] - (previous[k] if previous is not None else 0) for k in RESIDENT_COUNTERS}
    require(min(delta.values()) >= 0, "Metal residency counters moved backwards")
    if previous is not None and previous["ClockFrequency"]:
        require(previous["ClockFrequency"] == hz and previous["UploadStrategy"] == mode,
                "Walker mode or clock changed")
    frames = delta["Frames"]
    if row["Mode"] == "production":
        # A late context invalidates an issued tail. The final proof can
        # arrive at reopen, retirement or drain, outside the tail callback.
        late = delta["LateInvalidations"]
        require(late <= delta["TailMarkers"] <= delta["PageMarkers"] and
                frames + late <= delta["PageMarkers"], "Inconsistent production walker marker interval")
    rows = delta["NativeRows"]
    tables = delta["DensePublishes"] + delta["SparsePublishes"] + delta["StablePublishes"]
    require(0 <= row["ReleasedMirrors"] <= row["NativeMirrors"]
            and delta["NativeDirtyRows"] + delta["DenseExtraRows"] <= rows
            and 2 * delta["Enrolled"] <= rows <= 2 * delta["NativeSelections"]
            and tables == 2 * frames and rows % 2 == 0 and (frames or not rows) and row["Waits"] == 0
            and delta["Interpolated"] <= delta["Enrolled"] and row["PositionMismatches"] == 0,
            "Inconsistent native walker publication")
    # A busy attempt can retain selection without submitting. Only completed
    # input pairs count here, including the inactive slots in each prefix.
    held, slots = delta["RetainedInputFrames"], delta["RetainedInputRows"]
    other = rows // 2 - slots
    require(bool(held) == bool(slots) and held <= slots <= delta["RetainedSelections"] <=
            delta["RetainedPoses"] <= delta["RepeatedSelections"] and
            held <= delta["RepeatedInversesReused"] and
            2 * held <= delta["RepeatedStablePublishes"] <= 2 * delta["RepeatedFrames"] and
            other >= frames - held and bool(other) == bool(frames - held) and
            delta["NativeDirtyRows"] + delta["DenseExtraRows"] <= 2 * other and
            (row["Mode"] != "omit" or not held), "Invalid retained walker inputs")
    # FinishWalkers drains every page before each snapshot. A redraw needs
    # pending readers, so both submissions must occur in the same interval.
    redrawn, reused = delta["RedrawFrames"], delta["RedrawRows"]
    unpaired, remaining = frames - 2 * redrawn, delta["Enrolled"] - 2 * reused
    require(bool(redrawn) == bool(reused) and redrawn <= held and
            redrawn <= reused <= min(slots, delta["RepeatedEnrolled"]) and
            bool(slots - reused) == bool(held - redrawn) and held - redrawn <= slots - reused and
            0 <= unpaired <= remaining and bool(unpaired) == bool(remaining) and
            (unpaired or rows == 4 * reused) and
            2 * redrawn <= delta["SharedPublishes"] and reused * (_POSE + _SWEEP) <= delta["SharedInputBytes"] and
            (not row["RedrawFrames"] or row["Mode"] == "production" and not row["Fences"]),
            "Invalid read-only walker redraw")
    if held and held == delta["RepeatedFrames"]:
        require(delta["RepeatedInversesReused"] == delta["RepeatedEnrolled"] <= slots and
                not any(delta["Repeated" + k] for k in ("PoseBytes", "SweepBytes", "DirtyRows",
                                                       "DenseExtraBytes", "DenseTrimmedBytes")),
                "Rebuilt or transferred inputs during a fully held repeat")
    if frames:
        require(row["NativeMirrors"] > 0 and delta["Enrolled"] >= frames
                and delta["Readbacks"] + delta["Fences"] >= frames,
                "Missing Metal storage or completion markers")
    if delta["NativeDirtyRows"]:
        require(min(delta[k] for k in ("DirtyRanges", "BytesUploaded", "BytesCopied")) > 0,
                "Unaccounted Metal row transfers")
    _uploads(delta, mode)
    if row["Mode"] in ("verify", "omit", "passes"):
        require(rows > 0 and 2 * delta["VerifiedPositions"] == rows,
                "Missing GPU position verification")
    return dict(delta, ClockFrequency=hz, UploadStrategy=mode)


def witness(data, mode):
    require(isinstance(data, dict) and data.get("Mode") == mode, "Unexpected Metal submission path")
    def read(key):
        value = data.get(key)
        require(type(value) is int and value >= 0, f"Invalid walker counter {key}")
        return value
    require(read("Pending") == read("Errors") == 0, "Outstanding walker errors or readers")
    if mode == "reference":
        require(read("RedrawFrames") == read("RedrawRows") == read("Dispatches") == read("Enrolled") ==
                read("Commands") == read("PatchDispatches") ==
                read("BytesUploaded") == read("Frames") == 0, "Metal ran in the reference")
    elif mode in ("verify", "omit", "passes"):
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
        residency(data)
    return data


def _walker_callbacks(report, log):
    """Reconcile the whole run, including pre-stop pages that may have a different viewer or lens."""
    from compare_measurements import walker_families
    import watch_defaults
    families = walker_families(report, {}, report)
    counters = ("Session Sequence Busy Fallbacks RepeatedFallbacks PageMarkers Direct Mirror ShadowOnly "
                "MirrorShadowOnly Motion").split()
    require(all(type(report.get(k)) is int and report[k] >= 0 for k in counters) and
            max(report["RepeatedFallbacks"], report["Busy"]) <= report["Fallbacks"],
            "Invalid walker page counters")
    prefix = "WALKER_METAL "
    callbacks = watch_defaults.probes(log, prefix,
        "session sequence camera mirror side motion color shadowOnly bytes mismatch omit exact error family")
    require(len(callbacks) == report["Witnesses"], "Incomplete walker callback trace")
    frames, totals, seen = {}, Counter(), Counter()
    for item in callbacks:
        watch_defaults.numbers(item, ("session", "sequence", "color", "shadowOnly", "bytes"))
        family = item["family"]
        require(family in families and families[family]["Levels"] > 0 and
                item["side"] == ("Custodians" if family.endswith("CU") else "FarShore")
                and item["mirror"] in ("True", "False") and item["motion"] in ("True", "False")
                and all(item[k] == "False" for k in ("error", "mismatch", "omit", "exact")),
                "Unverified GPU walker command")
        mirror = item["mirror"] == "True"
        frame = frames.setdefault((item["session"], item["sequence"]), {})
        key = family, mirror
        require(key not in frame and not (mirror and item["motion"] == "True"),
                "Duplicate or inconsistent walker lens")
        frame[key] = {k: item[k] for k in ("camera", "side", "motion", "color", "shadowOnly", "bytes")}
        seen[key] += 1
        totals["Mirror" if mirror else "Direct"] += item["color"]
        totals["MirrorShadowOnly" if mirror else "ShadowOnly"] += item["shadowOnly"]
        if item["motion"] == "True":
            totals["Motion"] += item["color"]
        totals["BytesRead"] += item["bytes"]

    # RidgeWalkerCompute.Verify reads one five-word indexed argument per
    # color/caster bin and a uint per slot. Only the first primary family
    # reads the two XZ words per slot. All lenses share that slot count.
    slots = reflected = 0
    eligible = []
    for (session,sequence), frame in frames.items():
        direct = [name for name in families if (name, False) in frame]
        river = [name for name in families if (name, True) in frame]
        require(direct and (not river or river == direct), "Incomplete walker camera families")
        reflected += bool(river)
        cameras, counts = {}, set()
        for (name, mirror), item in frame.items():
            lens = (item["camera"], item["motion"])
            require(cameras.setdefault(mirror, lens) == lens, "Mixed walker lens identity or motion")
            bins = 2 * families[name]["Levels"]
            words = bins + (2 if not mirror and name == direct[0] else 0)
            count, rem = divmod(item["bytes"] - bins*5*_INDEX, words*_INDEX)
            require(count > 0 and not rem and max(item["color"], item["shadowOnly"]) <= count,
                    "Invalid walker GPU readback size or membership")
            counts.add(count)
        require(len(counts) == 1 and (not river or cameras[False][0] != cameras[True][0]),
                "Different walker slot counts or duplicate lenses")
        count = counts.pop()
        slots += count
        # A retained pair has the same complete camera/family signatures
        # as its immediate predecessor, with no primary motion recording.
        if cameras[False][1] == "False" and frame == frames.get((session,sequence-1)):
            eligible.append(count)
    held = report["RetainedInputFrames"]
    if held:
        eligible.sort()
        require(held <= len(eligible) and sum(eligible[:held]) <= report["RetainedInputRows"] <= sum(eligible[-held:]),
                "Retained walker inputs do not fit adjacent camera submissions")
    require(len(frames) == report["Frames"] and slots == report["VerifiedPositions"] and
            report["MainRendered"] <= len(frames) and report["MirrorRendered"] <= reflected and
            all(seen[name, False] == row["Primary"] and seen[name, True] == row["Mirror"]
                for name, row in families.items()), "Unmatched walker family submissions")
    # Each successful camera marker is either a fence or a single word
    # readback. A missed frame tail can legitimately be sealed later.
    markers = report["PageMarkers"] - report["Fences"]
    # Reservations refused after binding a buffer can also queue a tail.
    require(markers >= 0 and report["PageMarkers"] >= max(len(frames), report["TailMarkers"]) and
            report["TailMarkers"] <= len(frames) + report["Fallbacks"] and
            report["LateInvalidations"] <= report["PageMarkers"] and
            report["Readbacks"] == 2 * len(callbacks) + len(frames) + markers,
            "Unmatched walker page completion markers")
    totals["BytesRead"] += markers*_INDEX
    require(all(totals[k] == report[k] for k in
                ("Direct", "Mirror", "ShadowOnly", "MirrorShadowOnly", "Motion", "BytesRead")),
            "Walker cumulative totals differ from completed GPU callbacks")
    raw = "\n".join(line for line in log.splitlines() if line.startswith(prefix))
    return frames, sha(raw.encode())


def _walker_signal(data, fmt):
    """Compare finite RGB or normalized depth values. Restoration still requires the exact raw capture."""
    import numpy as np
    if fmt == "B10G11R11_UFloatPack32":
        # The packed red, green and blue exponents are each five bits.
        values = np.frombuffer(data, dtype="<u4")
        require(all(np.all((values >> shift) & 31 != 31) for shift in (6,17,27)), "Nonfinite packed walker lens")
        return sha(data)
    if fmt == "R16G16B16A16_SFloat":
        rgba = np.frombuffer(data, dtype="<f2").reshape(-1,4)
        require(np.isfinite(rgba).all(), "Nonfinite walker lens")
        values = rgba[:,:3]
    else:
        values = np.frombuffer(data, dtype="<f4")
        require(0 <= values.min() <= values.max() <= 1, "Invalid walker shadow depth")
    # IEEE signed zeros are equal contributions even if their sign bits differ.
    normalized = values.copy()
    normalized[normalized == 0] = 0
    return sha(normalized.tobytes())


def walker_passes(folder, sequence, records, log):
    """One settled replay stop. Submission, completed arguments and visible effects are separate facts."""
    directory = folder / "walker-passes"
    case = json.loads(read(folder / "case.json"), object_pairs_hook=unique)
    if case.get("metal_walkers") != "passes":
        require(not directory.exists(), "Unrequested walker pass evidence")
        return None
    family = case.get("walker_family")
    require(isinstance(family, str) and re.fullmatch(r"[A-Z][a-zA-Z0-9]*", family) and len(records) == 1,
            "Expected one targeted walker family and shot")
    require(directory.is_dir() and not directory.is_symlink(), "Missing walker pass evidence")
    report_bytes = read(folder / "walkers-sequence.json")
    report = witness(json.loads(report_bytes, object_pairs_hook=unique), "passes")
    trace = read(directory / "passes.jsonl")
    rows = [json.loads(line, object_pairs_hook=unique) for line in trace.splitlines()]
    order = (-1, 0, -1, 1, -1, 2, -1, 3, -1)
    require(len(rows) == len(order), "Incomplete walker pass controls")
    main, river = report["MainCamera"], report["MirrorCamera"]
    keys = ("primary", "river", "primaryShadow", "riverShadow")
    require(main and river and main != river and report["MirrorRendered"] >= len(rows) and
            report["MainRendered"] >= len(rows), "Missing distinct completed walker cameras")
    callbacks, callback_digest = _walker_callbacks(report, log)
    # Preserve exact raw surfaces privately. Recheck each unique payload once.
    formats = {"R16G16B16A16_SFloat": 8, "B10G11R11_UFloatPack32": 4, "R32_SFloat": 4}
    sizes, signals = {}, {}
    first = rows[0]
    held = callbacks.get((report["Session"], report["Sequence"]))
    last, frame = -1, records[0]["frame"]
    for row, omit in zip(rows, order):
        require(all(type(row[k]) is int for k in ("frame", "sequence", "session", "verified", "witnesses",
                                                 "pending", "markers", "omit")) and
                row["frame"] > frame + 1 and row["sequence"] > last and row["session"] == report["Session"] and
                row["cameras"] == [main, river] and row["family"] == family and row["omit"] == omit and
                row["plan"] == sequence and row["shot"] == records[0]["name"], "Stale or mislabeled walker pass")
        frame, last = row["frame"], row["sequence"]
        require(row["markers"] > 0 and row["pending"] == 0 and row["verified"] == row["witnesses"] >= 2,
                "Incomplete walker page or argument readers")
        require(len(row["transforms"]) == 2 and all(valid_hash(x) for x in
                (row["sweeps"], row["poses"], *row["transforms"])) and
                all(row[k] == first[k] for k in ("sweeps", "poses", "transforms", "generated", "witnesses")),
                "Different walker inputs or camera transforms")
        require(len(row["images"]) == len(row["generated"]) == len(row["submitted"]) == len(keys) and
                all(type(n) is int and n >= 0 for n in row["generated"] + row["submitted"]) and
                row["submitted"] == [0 if i == omit else n for i,n in enumerate(row["generated"])],
                "Walker omission changed another pass")
        # Sibling draws can change the images too. Every family, camera and
        # completed read must stay identical across all nine interventions.
        delivered = callbacks.get((row["session"], last), {})
        require(len(delivered) == row["witnesses"] and delivered == held,
                "Different held walker family arguments")
        for i, lens in enumerate(row["cameras"]):
            found = delivered.get((family, bool(i)))
            require(found and found["camera"] == lens and found["color"] == row["generated"][i] and
                    0 <= row["generated"][i+2] - found["shadowOnly"] <= found["color"],
                    "Draw counts differ from the completed GPU family arguments")
        for i, image in enumerate(row["images"]):
            status, digest = image["status"], image["sha"]
            if status in ("missing", "empty", "copy-unavailable"):
                require(i >= 2 and digest == "" and not any(image.get(k) for k in ("width","height","format")),
                        "Contradictory walker shadow availability")
                continue
            width, height, fmt = image["width"], image["height"], image["format"]
            require(type(width) is int and type(height) is int and min(width, height) > 1
                    and fmt in formats and (fmt == "R32_SFloat") == (i >= 2)
                    and (i or (width, height) == (case["width"], case["height"])),
                    "Incorrect walker surface or dimensions")
            if status in ("format-readback-unsupported", "readback-failed"):
                require(digest == "", "Contradictory walker readback")
                continue
            require(status == "captured" and valid_hash(digest), "Unconfirmed walker render graph copy")
            if digest not in sizes:
                data = read(directory / (digest + ".raw"))
                require(sha(data) == digest and len(data) == width * height * formats[fmt],
                        "Walker surface hash mismatch or incomplete payload")
                sizes[digest] = (width, height, fmt)
                signals[digest] = _walker_signal(data, fmt)
            require(sizes[digest] == (width, height, fmt), "Reinterpreted walker surface")
    require(last == report["Sequence"] and sum(r["verified"] for r in rows) <= report["Verified"]
            and sum(r["markers"] for r in rows) <= report["PageMarkers"], "Unmatched final walker page")
    results = {}
    for i, name in enumerate(keys):
        start, cut, restored = rows[2*i:2*i+3]
        surfaces = [r["images"] for r in (start, cut, restored)]
        changed = []
        unavailable = {}
        drift = []
        for j, other in enumerate(keys):
            a, b, c = (s[j] for s in surfaces)
            if any(img["status"] != "captured" for img in (a,b,c)):
                unavailable[other] = [img["status"] for img in (a,b,c)]
                if a != c:
                    drift.append(other)
            elif a != c or any(a[k] != b[k] for k in ("width", "height", "format")):
                drift.append(other)
            elif signals[a["sha"]] != signals[b["sha"]]:
                changed.append(other)
        # River light can affect the reflection, which in turn may affect
        # the primary image. No change may propagate in the reverse direction.
        allowed = (keys[:1], keys[:2], (keys[0], keys[2]), (keys[0], keys[1], keys[3]))[i]
        unrelated = [key for key in changed if key not in allowed]
        count = start["generated"][i]
        # Each lens depends on its shadow. Primary color can also inherit
        # a reflection change. A stable river image bounds that dependency
        # even if the river's own shadow could not be copied.
        coupled = (i < 2 and keys[i+2] in unavailable) or (i == 0 and "river" in unavailable)
        if unrelated or drift or name in unavailable or coupled or not count or name not in changed:
            result = "inconclusive"
        else:
            result = "verified"
        results[name] = dict(result=result, instances=count, changed=changed, unrelated=unrelated,
                             drift=drift, unavailable=unavailable)
    return dict(family=family, trace=sha(trace), report=sha(report_bytes), callbacks=callback_digest, passes=results)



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


FRAME_COLUMNS = ("ticket,cycle,i,frame,edge,tick,cameras,order,result,status,error,unityQueue,buffer,registry,"
                 "issued,event,gpuStart,gpuEnd,complete,probe,firstTick,lastTick,anchorGpu,anchorCpu,anchorLowNs,"
                 "anchorHighNs,witness,signpost,setPass,allocated,memory").split(",")
FRAME_SCOPE = "Watch update through end of frame on Unity Metal queue"
RIVER_SCOPE = "Watch river mirror request on Unity Metal queue"
PROBE_FAILURES = {-1: "stage sampling unavailable", -2: "timestamp counter absent",
                  -3: "counter allocation failed", -4: "event or witness allocation failed",
                  -5: "blit encoder unavailable", -6: "counter resolve failed",
                  -7: "invalid GPU timestamp", -8: "counter read failed"}


def _mach_quantum(clock, start, end):
    """Use a host step only on a proved common timestamp grid.

    Seconds from the command buffer and integer nanoseconds from the blit
    can be adjacent Mach samples. A nanosecond field does not give the
    resolution. Keep independent Metal timebases on the paired calibration.
    """
    if clock is None:
        return 0.
    require(isinstance(clock, dict) and isinstance(clock.get("implementation"), str)
            and type(clock.get("resolution")) is float and isfinite(clock["resolution"])
            and 1e-9 <= clock["resolution"] < 1, "Invalid recorded host clock")
    if clock["implementation"] != "mach_absolute_time()":
        return 0.
    step = clock["resolution"]
    hz = round(1 / step)
    if abs(step - 1 / hz) > ulp(step):
        return 0.
    for edge in (start, end):
        if not edge["anchorLowNs"] <= edge["anchorCpu"] == edge["anchorGpu"] <= edge["anchorHighNs"]:
            return 0.
        for key in ("anchorLowNs", "anchorHighNs", "anchorGpu", "firstTick", "lastTick"):
            ns = edge[key]
            # Invert the floor conversion to integer nanoseconds exactly.
            if ((ns * hz + 10**9 - 1) // 10**9) * 10**9 // hz != ns:
                return 0.
        for key in ("gpuStart", "gpuEnd"):
            stamp = edge[key]
            if abs(stamp - round(stamp * hz) / hz) > ulp(stamp):
                return 0.
    return step


class _QueueFrames:
    """An ordered GPU clock for the complete Watch render. Never sum tagged durations."""

    def __init__(self, stream, info, clock, *, river=False):
        self.scope = RIVER_SCOPE if river else FRAME_SCOPE
        self.clock = clock
        self.shared = 0
        self.rows = csv.DictReader(stream)
        require(self.rows.fieldnames == FRAME_COLUMNS and info.get("frameScope") == self.scope and
                type(info.get("frameEdges")) is int and info["frameEdges"] == 2 * info["polls"],
                "Incomplete Watch frame clock contract")
        self.count = self.measured = self.valid = self.cameras = 0
        self.last = self.last_event = self.signposts = 0
        self.gaps = Counter()
        self.counters = {n: 0 for n in ("setPass", "allocated", "memory")}
        self.total = self.maximum = self.uncertainty = self.brackets = 0.
        self.minimum = None

    def _edge(self, cycle, poll, frame, tick, end, order, registry):
        source = next(self.rows, None)
        require(source and None not in source and all(source.values()), "Missing Watch frame edge")
        row = {k: float(v) if k in CLOCK_TIMES else int(v) for k, v in source.items()}
        ticket = 2 * self.count + self.cameras + 1 + int(end)
        require((row["cycle"], row["i"], row["frame"], row["tick"], row["edge"], row["order"],
                 row["ticket"], row["cameras"]) ==
                (cycle, poll, frame, tick if end else -1, 5 if end else 4, order, ticket, self.cameras),
                "Stale or partial Watch frame association")
        require(row["registry"] == registry and row["buffer"] > 0 and row["unityQueue"] == 1 and
                (row["result"], row["status"], row["error"]) == (1, 4, 0) and
                all(isfinite(row[k]) for k in CLOCK_TIMES) and
                0 < row["issued"] <= row["event"] <= row["gpuStart"] < row["gpuEnd"] <= row["complete"]
                and row["event"] >= self.last_event, "Unproved Watch frame completion")
        self.last_event = row["event"]
        require(0 <= row["signpost"] < 2**64, "Invalid Watch signpost")
        self.signposts += row["signpost"] != 0
        if end and cycle:
            for key in self.counters:
                require(row[key] >= -1, "Invalid profiler reading")
                self.counters[key] += row[key] >= 0
        code = row["probe"]
        if code != 1:
            require(code in PROBE_FAILURES, "Unknown Watch frame probe")
            self.gaps[PROBE_FAILURES[code]] += 1
            return row
        require(row["witness"] == (1 + ticket % 255) * 0x01010101 and
                0 < row["firstTick"] <= row["lastTick"] < 2**64 - 1 and
                row["firstTick"] > self.last, "Missing or stale GPU frame witness")
        self.last = row["lastTick"]
        require(0 < row["anchorLowNs"] <= row["anchorHighNs"] and
                0 < row["anchorCpu"] < 2**64 - 1 and 0 < row["anchorGpu"] < 2**64 - 1 and
                (row["anchorGpu"] >= row["lastTick"] and row["anchorLowNs"] >= row["complete"] * 1e9 - 1
                 if end else row["anchorGpu"] <= row["firstTick"] and
                 row["event"] * 1e9 - 1 <= row["anchorLowNs"] <= row["anchorHighNs"] <= row["gpuStart"] * 1e9 + 1),
                "Unbounded Watch frame calibration")
        return row

    def observe(self, cycle, poll, frame, tick, pair):
        start = self._edge(cycle, poll, frame, tick, False, 0, pair[0]["registry"])
        self.cameras += len(pair)
        order = int("".join("1" if row["camera"] == "primary" else "2" for row in pair[::2]))
        end = self._edge(cycle, poll, frame, tick, True, order, pair[0]["registry"])
        require(all(start["issued"] <= row["issued"] <= end["issued"] and
                    start["event"] <= row["event"] <= end["event"] for row in pair),
                "Camera outside Watch frame boundary")
        self.count += 1
        self.measured += cycle > 0
        if start["probe"] != 1 or end["probe"] != 1:
            return
        # Metal timestamps are device ticks. Two paired samples bound exactly
        # this frame. Use uptime brackets around sampleTimestamps rather than
        # assuming either a nanosecond GPU clock or a CPU Mach timebase.
        ticks = end["anchorGpu"] - start["anchorGpu"]
        low = end["anchorLowNs"] - start["anchorHighNs"]
        high = end["anchorHighNs"] - start["anchorLowNs"]
        require(ticks > 0 and 0 < low <= high and end["anchorCpu"] > start["anchorCpu"],
                "Invalid Watch frame calibration span")
        scale = (low + high) / (2e6 * ticks)
        # A fresh serial is insufficient: it must be possible to place both
        # samples in the independently completed command buffer, allowing
        # the calibration bracket and one timestamp quantum.
        def bounds(stamp):
            part = (stamp - start["anchorGpu"]) / ticks
            return tuple(((1 - part) * start[key] + part * end[key]) / 1e9
                         for key in ("anchorLowNs", "anchorHighNs"))
        host_step = _mach_quantum(self.clock, start, end)
        self.shared += bool(host_step)
        quantum = max(scale / 1000., host_step)
        for edge in (start, end):
            if host_step:
                # Compare the native ticks directly. Interpolation in absolute
                # seconds can move an exact one-step boundary by a double ULP.
                hz = round(1 / host_step)
                first = (edge["firstTick"] * hz + 10**9 - 1) // 10**9
                last = (edge["lastTick"] * hz + 10**9 - 1) // 10**9
                inside = round(edge["gpuStart"] * hz) <= first + 1 and round(edge["gpuEnd"] * hz) >= last - 1
            else:
                inside = (edge["gpuStart"] <= bounds(edge["firstTick"])[1] + quantum and
                          edge["gpuEnd"] >= bounds(edge["lastTick"])[0] - quantum)
            require(inside, "Watch GPU counter outside its completed buffer")
        begin = bounds(start["lastTick"])[0] - quantum
        finish = bounds(end["firstTick"])[1] + quantum
        require(all(r["gpuEnd"] >= begin and r["gpuStart"] <= finish for r in pair),
                "Stale camera buffer outside Watch frame")
        elapsed = (end["firstTick"] - start["lastTick"]) * scale
        require(elapsed > 0, "Nonpositive Watch frame GPU interval")
        if cycle:
            self.valid += 1
            self.total += elapsed
            self.maximum = max(self.maximum, elapsed)
            self.minimum = elapsed if self.minimum is None else min(self.minimum, elapsed)
            self.uncertainty = max(self.uncertainty, elapsed * (high - low) / (high + low) + 2e3 * host_step)
            self.brackets += sum((r["lastTick"] - r["firstTick"]) * scale for r in (start, end))
            return elapsed

    def finish(self):
        require(next(self.rows, None) is None and self.count and self.measured, "Extra or missing Watch frame")
        complete = self.valid == self.measured and not self.gaps
        return dict(scope=self.scope, status="verified" if complete else "inconclusive",
                    completeFrames=self.valid, measuredFrames=self.measured, gaps=dict(self.gaps),
                    hostClock=self.clock, commonClockFramesIncludingWarmup=self.shared,
                    queueElapsedMs=dict(min=self.minimum, max=self.maximum, mean=self.total/self.valid,
                                        total=self.total, maxCalibrationHalfWidthMs=self.uncertainty,
                                        probeBlitsMs=self.brackets) if complete else None,
                    includesIdle=True, includesSynchronization=True, gpuBusyMs=None, presentation="untested",
                    profiler=dict(scope="latest observable at tail, source frame unknown", samples=self.counters),
                    signposts=dict(emittedEdges=self.signposts, instrumentsCapture="untested"))


def clock(folder, player, cycles):
    """Match each live Watch poll to its submitted camera pairs in bounded space."""
    info = json.loads(read(folder / "gpu-info.json"), object_pairs_hook=unique)
    if "probeBegins" in info or "probeEnds" in info:
        require(all(type(info.get(k)) is int and info[k] >= 0 for k in ("probeBegins", "probeEnds"))
                and info["probeBegins"] == info["probeEnds"], "Unpaired reflection probe callbacks")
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
    ledger = folder / "frame-gpu.csv"
    require(not ledger.is_symlink() and (not ledger.exists() and info.get("frameEdges") == 0
                                          if controlled else ledger.is_file()),
            "Missing or unexpected Watch frame ledger")
    with (paths[0].open(encoding="utf-8-sig", newline="") as frames,
          paths[1].open(encoding="utf-8-sig", newline="") as markers,
          (nullcontext() if controlled else ledger.open(encoding="utf-8-sig", newline="")) as stream):
        queue = None if controlled else _QueueFrames(stream, info, invocation.get("hostClock"))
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
            if queue is not None:
                queue.observe(cycle, poll, frame, int(row["tick"]), pair)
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
        queue_result = queue.finish() if queue is not None else None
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
    return dict(probePairs=info.get("probeEnds"), queueFrames=queue_result, events=events, polls=polls, cyclesIncludingWarmup=last_cycle+1, mirrors=mirrors,
                multipleBufferPolls=multi, repeatedIntervals=buffers.repeated,
                callbacksPastNextPoll=later, maxCallbackLagMs=callback_lag*1000,
                unityGpuEvidence=dict(unity), measured=sample,
                sensitivity=_sensitivity(controls, ambiguous) if controlled else None,
                sameBufferPairs=paired, splitBufferPairs=split, adjacentPollsSharingBuffers=shared,
                uniqueTaggedBuffers=None if buffers.ambiguous else buffers.distinct, observedUnionMs=buffers.union*1000,
                fullFrameGpuMs=None, passCoverage=None, presentation="untested", mode=info["mode"],
                target=size, device=info["device"])
