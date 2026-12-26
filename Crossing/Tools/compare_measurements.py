"""Read existing Watch captures, frame readouts, scenario receipts or isolated --crossing results.

Use design REQUEST.json to rank matched Watch pairs or review a held dependency.
Compare independent repeats on each side. For a frame probe, select two exact shots.
For live Watch, supply recorded --lobby or --workload summary.json files with
the enclosing run.log or sibling NAME.log. Keep the profile fixed on both arms.
A mirror comparison pairs opposite holds in each process. No launcher runs here.
Screens require two repeats per side, 90% channel coverage, separated ranges
and a median shift exceeding both 5% and the larger repeat range.
A screen never accepts a gain. Recheck the joined build under run-comparison.sh.
Exit 1 flags a failure, instability or regression, 2 invalid evidence, 3 insufficient
measurements. Functional receipts without timing channels report performance missing.
"""
import argparse
import csv
from dataclasses import dataclass, field
import json
import math
import os
import re
from pathlib import Path
from statistics import median
import sys

import measure
import watch_experiment
import feature_evidence
import scenario
from scenario import fingerprint
from workspace import unique
import watch_stops as stops
from watch_stops import require, read, sha, valid_hash


@dataclass
class Evidence:
    source: str                           # independent sample or pinned receipt
    identity: dict                        # all fixed inputs
    factors: dict                         # exactly one may change
    outcomes: dict
    metrics: dict = field(default_factory=dict)
    coverage: dict = field(default_factory=dict)
    failures: list = field(default_factory=list)
    executed: dict = field(default_factory=dict)
    timing: dict = field(default_factory=dict)
    classifications: list = field(default_factory=list)
    observations: dict = field(default_factory=dict)


def pick(row, keys):
    return {k: row[k] for k in keys}


def scenario_batch(path, data):
    require(data["schema"] == 2 and valid_hash(data["harness"]) and valid_hash(data["assembly"]),
            "Need a sealed scenario batch")
    pin, rows = scenario.reference(path, data["target"])
    require(pin == sha(read(path)) and rows == data["results"], "Scenario receipt changed")
    profile = json.loads(read(path.parent / "build.json"))["source"]["profile"]
    # The disposable project root is not part of the target.
    project = Path(profile.pop("TargetPath")).parents[len(Path(data["target"]).parts)-1]
    fixed = dict(kind="scenario", workload=scenario.workload(rows), profile=profile, cases={},
                 **pick(data, ("harness", "target", "jobs")))
    failed = [r["key"] for r in rows if r["status"]]
    outcomes = {}
    for row in rows:
        key = row["key"]
        fixed["cases"][key] = row["native"]
        if not row["status"]:
            if row["args"][0] == "suite":
                require(row["pass_lines"] > 0 and "simulation" in row, "Missing verified scenario evidence")
            else:
                files = scenario.paths(row["args"])[1]
                require(row["inputs"] == {os.path.relpath(f, project): scenario.digest(f) for f in files}
                        and "outcome" in row, "Stale scenario input or missing outcome")
        for name in ("pass_lines", "recorded", "outcome", "simulation"):
            outcomes[key + "." + name] = row.get(name)
    # Per-case queue_s and run_s are scheduling observations, never simulation times.
    classifications = [scenario_failure(read(path.parent / key / "output.log").decode(errors="replace"))
                       for key in failed]
    return Evidence(pin, fixed, dict(assembly=data["assembly"]), outcomes, failures=failed,
                    classifications=classifications)


def scenario_failure(log):
    # Deployment admission failures invalidate a fixture. Never translate an
    # arbitrary game exception or an incidental HQ mention into a fixture error.
    if re.search(r"^Scenario failed\. (?:Start \d+ at \(-?\d+, -?\d+\)\. |The starting footprints overlap\.|"
                 r"Invalid starting bank or basin\.)", log, re.M):
        return "invalid fixture"
    return "invalid experiment"


def capture(folder, source, shot=None):
    report = stops.recheck(folder, source)
    identity = json.loads(read(folder / "identity.json"))
    replay = Path(json.loads(read(folder / "case.json"))["replay"])
    require(replay.is_absolute() and replay.is_file() and not replay.is_symlink()
            and scenario.digest(replay) == source, "Stale Watch recording")
    player = identity.pop("player")
    require(valid_hash(player) and report["binding"]["player"] == player, "Unpinned player")
    raw = [json.loads(line) for line in read(folder / "frames.jsonl").splitlines()]
    # Keep harness, request and plan fixed. Player content and generated build ID
    # travel together when the player is the explicitly tested factor.
    binaries = {k: identity["inputs"].pop(k) for k in list(identity["inputs"])
                if k.endswith(".dll") or k in ("The Crossing", "GameAssembly.dylib", "global-metadata.dat")}
    fixed = dict(binding=identity, viewport=stops.resolution(report["resolution"]), frames={}, machine=machine(folder / "unity.log"),
                 features=feature_evidence.fixed(report["features"]))
    claim = report["binding"].get("experiment")
    factors = {}
    if claim:
        require(claim["pinned"], "Unpinned Watch experiment")
        factors = claim["factors"]
        if claim["fixed"] is not None:
            fixed["local"] = claim["fixed"]
    # Settings outside the declared treatment must stay fixed on both arms.
    profile = folder / "local-effective.txt"
    if "local" not in fixed and profile.exists():
        fixed["local"] = sha(read(profile))
    if "metal" in report:
        import watch_metal
        data = read(folder / "metal/evidence.jsonl")
        require(report["metal"]["evidence"] == sha(data), "Stale MetalFX evidence")
        # Keep all consumed reset inputs. The selected treatment and resulting
        # pixels are checked separately. No final image can hide an input drift.
        keys = tuple(k for k in watch_metal.INPUTS if k not in ("arm", "opaque", "requested", "produced"))
        fixed["metal"] = [pick(json.loads(line, object_pairs_hook=unique), keys) for line in data.splitlines()]
    # The same player can choose async or sync without an explicit switch.
    factors = dict(factors, readback=report["readback"]["mode"])
    result = {}
    for row in raw:
        if shot is not None and row["name"] != shot:
            continue
        key = row["name"] if shot is None else "shot"
        fixed["frames"][key] = pick(row, ("unity", "gpu", "quality", "audience", "rate", "seconds") +
                                    tuple(k for k in stops.POSITION if k != "authority") +
                                    stops.CAMERA + stops.LIGHT + stops.SUBJECT + stops.DRAW + ("cue",))
        result[key + ".gameplay"] = pick(row, ("authority",) + stops.PRIVATE)
        require(row["gpu"] and row["quality"], "Missing graphics identity")
        result[key + ".pixels"] = row["pixelsSha256"]
        result[key + ".parts"] = stops.parts(row)
    require(result, "Missing Watch shot")
    return report, fixed, result, dict(player=player, build=(report["build"], binaries), **factors)


def watch_batch(path):
    data = stops.batch_receipt(path.parent)
    require(data["complete"] and data["results"] and data["failures"] == sum(
        bool(r["status"]) for r in data["results"]), "Incomplete Watch receipt")
    fixed = dict(kind="watch", cases={}, viewport=stops.resolution(data["resolution"]),
                 **pick(data, ("batch", "expected", "harness")))
    outcomes, failures, factors = {}, [], None
    counts, classifications, observed = [], [], {}
    for row in data["results"]:
        key = row["key"]
        require(Path(key).name == key and key not in (".", ".."), "Invalid Watch key")
        fixed["cases"][key] = pick(row, ("source", "request", "labels", "resource"))
        folder = path.parent / key
        if row["status"]:
            failure = read(folder / "failure.json")
            require(sha(failure) == row["failure"], "Stale Watch failure")
            classifications.append(json.loads(failure, object_pairs_hook=unique).get("classification", "invalid experiment"))
            failures.append(key)
            continue
        report, view, results, bundle = capture(folder, row["source"])
        executed = watch_experiment.execution(read(folder / "unity.log").decode(errors="replace"), bundle)
        observed[key] = dict(sceneResolution=report["sceneResolution"])
        if "metal" in report:
            executed["arm"] = report["metal"]["frames"]
            observed[key].update(feature_evidence.classify(report["metal"]["execution"], executions=executed["arm"]))
        counts.append(executed)
        require(bundle["player"] == data["player"] and factors in (None, bundle), "Mixed Watch players or settings")
        factors = bundle
        fixed["cases"][key]["view"] = view
        outcomes.update({key + "." + name: value for name, value in results.items()})
    common = set.intersection(*(set(c) for c in counts)) if counts else set()
    return Evidence(sha(read(path)), fixed, factors or {}, outcomes, failures=failures,
                    executed={name: min(c[name] for c in counts) for name in common},
                    classifications=classifications, observations=observed)


def machine(log):
    lines = read(log).decode(errors="replace").splitlines()
    prefixes = ("Initialize engine version:", "GfxDevice:", "Initializing Metal device caps:")
    result = [next((s for s in lines if s.startswith(p)), None) for p in prefixes]
    require(all(result), "Unknown device, engine or threading mode")
    return result


# Shot holds skip the first eight transition polls, including any warmup.
SHOT_TRANSITION = 8
SHOT_TIMING = ("stamp", "cpuMs", "mainMs", "renderMs", "gpuMs", "presentWaitMs",
               "presentCalledStamp", "completeStamp", "firstSubmitStamp", "gpuEvidence")
SHOT_CHANNELS = dict(cpu="cpuMs", main="mainMs", gpu="gpuMs", thread="renderMs")


def shot_samples(selected, after=0):
    """One evidence rule for the private shot readout and independent CSV recheck."""
    values = {key: [] for key in SHOT_CHANNELS}
    frequency, = {measure.frame_clock(row["cpuHz"]) for row in selected}
    evidence = dict(Consistent=0, Unbounded=0, Contradictory=0, Invalid=0, Missing=0, Stale=0)
    for index, (row, stamp, fresh) in enumerate(measure.fresh_stamps(selected, after)):
        state = measure.verify_gpu_sample(row, frequency)
        if index < SHOT_TRANSITION or int(row["i"]) < 0:
            continue
        if not fresh:
            evidence["Stale" if stamp else "Missing"] += 1
            continue
        evidence[state] += 1
        for key, column in SHOT_CHANNELS.items():
            if key == "gpu" and state != "Consistent":
                continue
            value = float(row[column])
            if math.isfinite(value) and value > 0:
                values[key].append(value)
    return values, frequency, evidence


def window(folder, label, sample, observation, *, witnesses):
    """Recompute the selected window. A derived JSON statistic alone cannot prove a shift."""
    # A callback attached at an earlier stop can still change this render.
    # The profiler flag describes a different instrument.
    require(witnesses == dict(requested=False, installations=0, status='unrequested'),
            "Timing requires a sequence without draw witnesses")
    selected, after = [], 0
    with (folder / "samples.csv").open(encoding="utf-8-sig", newline="") as f:
        reader = csv.DictReader(f)
        require(reader.fieldnames and {"cpuHz", *SHOT_TIMING} <= set(reader.fieldnames)
                and len(set(reader.fieldnames)) == len(reader.fieldnames), "Missing or ambiguous shot timing fields")
        for row in reader:
            require(measure.frame_clock(row["cpuHz"]) == sample["cpuHz"], "Changed shot CPU clock")
            if row["name"] != label:
                if not selected:
                    after = max(after, measure.frame_clock(row["stamp"]))
                continue
            i = int(row["i"])
            require(i == len(selected) - sample["warmup"] and
                    int(row["frame"]) == observation["frame"] + len(selected) + 1 and
                    int(row["primaryCount"]) == 1 and int(row["mirrorCount"]) == int(observation["mirrorEnabled"]),
                    "Incomplete or mismatched hold")
            selected.append(row)
    rows = selected[sample["warmup"]:]
    n = len(rows)
    require(n == sample["window"] and n >= 2 and int(rows[0]["frame"]) == sample["startFrame"]
            and int(rows[-1]["frame"]) == sample["endFrame"], "Incorrect frame window")
    values, _, evidence = shot_samples(selected, after)
    require(evidence == sample["gpuEvidence"], "Changed shot GPU evidence")
    times = [float(row["time"]) for row in rows]
    require(all(a < b for a, b in zip(times, times[1:])), "Invalid clock")
    values["wall"] = [(b-a)*1000 for a, b in zip(times, times[1:])]
    values["texBytes"] = [float(r["texBytes"]) for r in rows if float(r["texBytes"]) > 0]
    coverage, metrics = {}, {}
    for key, points in values.items():
        if key == "wall":
            summary, eligible = sample["wall"], n - 1
        else:
            texture = key == "texBytes"
            summary = sample["readings" if texture else "timings"][key]
            eligible = n if texture else n - max(0, SHOT_TRANSITION - sample["warmup"])
            reported = sample["counterCoverage" if texture else "coverage"][key]
            require((reported["valid"], reported["eligiblePolls"]) == (len(points), eligible),
                    f"Changed {key} coverage")
        require(eligible > 0, "Empty timing window")
        if key in sample["coverage"] and "fraction" in sample["coverage"][key]:
            require(sample["coverage"][key]["fraction"] == len(points) / eligible, "Changed coverage fraction")
        coverage[key] = [len(points), eligible]
        valid = len(points)*10 >= eligible*9
        if valid:
            observed = measure.summary(points)
            require(summary and summary["n"] == len(points) and all(
                abs(observed[k]-summary[k]) <= .000051 for k in ("median", "p95", "p99")),
                f"Changed {key} readings")
        else:
            require(summary is None, f"Insufficient coverage for {key} reading")
        for stat in ("median", "p95", "p99"):
            metrics[key + "." + stat] = summary[stat] if valid else None
    return metrics, coverage, times


def probe(path, data, label):
    require(label and data["name"] not in ("", ".", "..") and data["name"] == path.name.removesuffix(".read.json"),
            "Specify the retained shots")
    folder = path.parent / data["name"]
    required = {"identity.json", "request.json", "sequence.json", "summary.json", "summary.sha256",
                "frames.jsonl", "progress.jsonl", "probe.json", "observations.jsonl"}
    require(required <= data["inputs"].keys() and all(
        Path(k).name == k and sha(read(folder / k)) == v for k, v in data["inputs"].items()),
        "Stale frame readout")
    record, fixed, outcomes, bundle = capture(folder, data["record"]["source"], label)
    config = json.loads(read(folder / "probe.json"))
    require(stops.canonical(record) == stops.canonical(data["record"])
            and all(config[k] == record[k] for k in ("build", "identity", "source", "sequence"))
            and config["observations"] == data["inputs"]["observations.jsonl"]
            and config["samples"] == data["inputs"].get("samples.csv", "")
            and data["environment"] == pick(config, data["environment"]), "Changed probe binding")
    plan = json.loads(read(folder / "sequence.json"))
    shot, = (x for x in plan["shots"] if x["name"] == label)
    observation, = (x for x in map(json.loads, read(folder / "observations.jsonl").splitlines()) if x["name"] == label)
    result = data["results"][label]
    frame, = (x for x in map(json.loads, read(folder / "frames.jsonl").splitlines()) if x["name"] == label)
    require(all(observation[k] == frame[k] for k in ("tick", "frame", "contacts", "eye", "rotation", "seconds")),
            "Observation differs from capture")
    mirror = observation["mirrorEnabled"]
    require(observation["build"] == record["build"] and observation["primary"] == 1
            and observation["reflected"] == int(mirror) and type(mirror) is bool
            and observation["mode"] == label.split("-")[0] and result["pixels"] == outcomes["shot.pixels"]
            and result["summary"]["mirrorEnabled"] is mirror, "Unconfirmed rendering path")
    mode = data["mode"]
    require(config["version"] == 1 and valid_hash(data["reader"]) and valid_hash(data["overlay"])
            and config["unity"] == frame["unity"] and (observation["mode"] != "sky" or not mirror),
            "Unverified probe version, reader or control")
    fixed.update(kind="probe", mode=mode,
                 treatment=observation["mode"] if observation["mode"] not in ("normal", "sky") else "planar",
                 operation={k: v for k, v in shot.items() if k != "name"},
                 config=pick(config, ("unity", "development", "batchSize", "targetRate", "vSync", "clockHz",
                                      "timed", "profile", "visible", "natural", "warm")),
                 **pick(data, ("reader", "settings", "overlay")))
    metrics, coverage = {}, {}
    if config["timed"]:
        fixed["sceneResolution"] = record["sceneResolution"]
        sample = result["samples"]
        require(mode == sample["mode"] == "timing" and sample["held"] and not sample["instrumented"]
                and not any(config[k] for k in ("profile", "visible", "natural", "development"))
                and config["timed"] == sample["window"] and config["warm"] == sample["warmup"],
                "Instrumented or incompatible hold")
        metrics, coverage, times = window(folder, label, sample, observation, witnesses=record["drawWitnesses"])
        fixed["cpuHz"] = sample["cpuHz"]
        log = read(path.parent / (data["name"] + ".log")).decode(errors="replace")
        job, = (json.loads(line.removeprefix("MERIDIAN_JOB ")) for line in log.splitlines()
                if line.startswith("MERIDIAN_JOB "))
        require(job["resource"] == "measure" and job["result"] == 0 and job["limit"] == 1
                and job["started_s"] <= times[0] < times[-1] <= job["ended_s"]
                and "watch-start no blockers" in log and "watch-exit no blockers" in log,
                "Unconfirmed measurement isolation")
    else:
        require(mode in ("profile", "inspection"), "Unsupported probe mode")
    source = data["inputs"].get("samples.csv", record["metadata"])
    # These counts come from this exact hold. Full-launch counters cannot
    # establish execution of a particular feature in the measured window.
    executed = dict(player=sample["window"], mirror=sample["window"] if mirror else 0) if config["timed"] else {}
    return Evidence(source, fixed, dict(bundle, mirror=mirror), outcomes, metrics, coverage,
                    executed=executed, timing=sample["gpuEvidence"] if config["timed"] else {},
                    observations={"hdrPresentation":feature_evidence.classify(record["features"]["hdrPresentation"]),
                                  "sceneResolution":record["sceneResolution"]})


def scale(path, data):
    folder = path.parent
    job = json.loads(read(folder / "isolation.json"))
    require(job["exitChecked"] and job["status"] == data["status"] in ("measured", "slow")
            and job["backend"] == "IL2CPP" and valid_hash(job["metadataSha256"])
            and valid_hash(job["sha256"]) and not (folder / "retired.txt").exists(), "Unqualified scale trial")
    checked = measure.read_result(folder, job, int(data["individuals"]), int(data["cohorts"]),
                                  "distinct" if data["distinct"] == "True" else "shared", data["mode"])
    require(checked == data, "Changed scale result")
    fixed = dict(kind="scale", machine=machine(folder / "player.log"), cpus=job["cpus"],
                 features=feature_evidence.fixed(data["features"]),
                 **pick(data, ("individuals", "cohorts", "distinct", "mode", "width", "height", "tickHz", "cpuHz", "vsync")))
    start = int(data["startTick"])
    fixed["incident"] = int(data["incidentTick"]) - start
    orders = measure.values(folder / "orders.csv")
    fixed["orders"] = [(r["sequence"], int(r["tick"]) - start, r["members"]) for r in orders]
    outcomes = pick(data, ("lost", "eligible", "caught", "diverted", "ordersAffected", "initialOrders", "incidentOrders"))
    metrics = {"queue.maxWaitTicks": int(data["maxWaitTicks"]), "queue.peakFraction": data["queuedFraction"]["max"],
               "recovery.divertMs": float(data["divertMs"])}
    coverage = {"queue.peakFraction": [data["sampledTicks"], data["elapsedTicks"]]}
    if data["sampledTicks"]*10 < data["elapsedTicks"]*9:
        metrics["queue.peakFraction"] = None
    for key in ("frameMs", "stepMs", "engineGpuMs", "engineCpuMs", "engineMainMs"):
        eligible = data["frames"] - (key == "frameMs")
        count = data["engineSamples"].get(key, eligible)
        coverage[key] = [count, eligible]
        for stat in ("median", "p95", "p99"):
            metrics[key + "." + stat] = data[key][stat] if count*10 >= eligible*9 else None
    return Evidence(sha(read(folder / "frames.csv")), fixed, dict(assembly=fingerprint(pick(job, ("sha256", "metadataSha256")))), outcomes, metrics, coverage,
                    executed=dict(assembly=data["frames"]), timing=data["gpuEvidence"],
                    observations={"hdrPresentation":feature_evidence.classify(data["features"]["hdrPresentation"])})


def admission(folder, case, seconds, worker_limit):
    """Watch writes its summary path immediately after the exclusive launch receipt."""
    expected = str(Path(case["output"]) / "summary.json")
    captures = []
    for path in (folder.parent / "run.log", folder.parent / (folder.name + ".log")):
        if not path.exists():
            continue
        lines = read(path).decode(errors="replace").splitlines()
        for i, line in enumerate(lines):
            if line != expected:
                continue
            require(i > 2 and lines[i-1].startswith("MERIDIAN_JOB "), "Missing Watch measurement reservation")
            job = json.loads(lines[i-1].removeprefix("MERIDIAN_JOB "), object_pairs_hook=unique)
            start = i-2
            while start and "watch-start no blockers" not in lines[start]:
                start -= 1
            segment = lines[start:i-1]
            require(job["resource"] == "measure" and job["result"] == 0 and job["limit"] == 1
                    and job["reason"] == "admitted" and 0 < seconds <= job["run_s"]
                    and job["workers"] == (int(worker_limit) if worker_limit is not None else None)
                    and 0 <= job["started_s"] < job["ended_s"] and
                    abs(job["ended_s"]-job["started_s"]-job["run_s"]) <= .001
                    and "watch-start no blockers" in segment[0] and "watch-exit no blockers" in segment[-1]
                    and not any(s.startswith("MERIDIAN_JOB ") for s in segment), "Unconfirmed Watch isolation")
            captures.append(dict(interval=[job["started_s"], job["ended_s"]], log=fingerprint(lines[start:i+1])))
    require(len(captures) == 1, "Missing or ambiguous Watch launch log")
    return captures[0]


def live_metrics(rows, cycles, rate):
    """Pool observed cycles for publication and worker cost. Only native CPU discards the load prefix."""
    from collections import Counter
    from itertools import groupby
    groups = groupby(rows, lambda r: int(r["cycle"]))
    warmup, first = next(groups)
    require(warmup == 0, "Missing Watch warmup")
    latest = max(int(row["stamp"]) for row in first)
    clocks = Counter()
    pacing = []
    seconds = ticks = views = steps = stepped = 0
    cpu, eligible, covered = [], 0, True
    for cycle, (index, group) in zip(cycles, groups, strict=True):
        rows = list(group)
        native, windows = cycle["native"], cycle["windows"]
        polls = sum(w["polls"] for w in windows)
        start = len(rows)-polls-1
        require(index == cycle["cycle"] and start > 0 and windows and
                int(rows[start]["tick"]) == windows[0]["fromTick"] and
                int(rows[-1]["tick"]) == windows[-1]["throughTick"] and
                native["cpuMs"]["eligiblePolls"] == polls+1, "Incomplete live measurement window")
        clocks.update(native["gpuMs"]["evidence"])
        require(int(rows[0]["tick"]) == 1 and rate > 0, "Missing initial live state")
        wall = [float(r["wallSeconds"]) for r in rows]
        require(all(math.isfinite(t) and t >= 0 for t in wall) and all(a < b for a,b in zip(wall, wall[1:])),
                "Invalid live submission clock")
        fresh = publications = prefix = actor_polls = contact_rows = 0
        first_publication = None
        for i, (row, stamp, valid) in enumerate(measure.fresh_stamps(rows, latest)):
            contacts = int(row["contacts"])
            require(contacts >= 0, "Invalid live contact count")
            actor_polls += contacts > 0
            contact_rows += contacts
            if valid:
                latest = stamp
            if i >= start and valid and 0 < float(row["cpuMs"]) < math.inf:
                cpu.append(float(row["cpuMs"]))
                fresh += 1
            delta = int(row["tick"])-int(rows[i-1]["tick"]) if i else 0
            require(delta >= 0, "Reversed live tick")
            require(not i or int(row["rendered"]) == int(rows[i-1]["rendered"])+1,
                    "Missing offscreen camera in measured interval")
            # Watch already checks phase accounting after the load cut. The
            # first row is only a time origin, never a completed worker batch.
            cost = float(row["workerStepMs"])
            if i <= start or not delta:
                phases = [float(row[key]) for key in ("workerStepMs", "workerReportMs", "workerQueueMs", "readyToPollMs")]
                elapsed = float(row["publishMs"])
                require(all(math.isfinite(t) and t >= 0 for t in phases) and
                        (elapsed > 0 and abs(sum(phases)-elapsed) <= .0000251 if delta else not any(phases) and elapsed == 0),
                        "Invalid initial or repeated worker timing")
            if delta:
                first_publication = first_publication or i
                steps += cost
                stepped += delta if cost > 0 else 0
                ticks += delta
                publications += 1
                prefix += i <= start
        require(publications and publications-prefix == sum(w["publications"] for w in windows)
                and fresh == native["cpuMs"]["valid"], "Missing live publication or CPU evidence")

        def span(begin, end, count):
            duration = wall[end]-wall[begin]
            advances = int(rows[end]["tick"])-int(rows[begin]["tick"])
            return dict(seconds=duration, ticks=advances, publications=count,
                        achievedX=advances/(rate*duration) if duration else None,
                        msPerView=1000*duration/count if count else None)

        observed = span(0, -1, publications)
        pacing.append(dict(cycle=index, polls=len(rows), actorPolls=actor_polls,
                           contactRows=contact_rows, observed=observed, prefix=span(0, start, prefix),
                           firstPublication=dict(span(0, first_publication, 1),
                                                 workerMs=float(rows[first_publication]["workerStepMs"])),
                           afterFirst=span(first_publication, -1, publications-1),
                           postLoad=span(start, -1, publications-prefix)))
        seconds += observed["seconds"]
        views += publications
        eligible += polls+1
        covered &= native["cpuMs"]["timing"] is not None
    require(views and ticks and seconds > 0, "Empty Watch workload")
    metrics = {"cpuMs.mean": sum(cpu)/len(cpu) if covered else None,
               "msPerView.mean": 1000*seconds/views, "workerMsPerTick.mean": steps/ticks if stepped == ticks else None}
    coverage = dict(cpuMs=[len(cpu), eligible], msPerView=[views, views], workerMsPerTick=[stepped, ticks])
    return metrics, coverage, dict(clocks), pacing


def walker_families(row, previous, delta):
    """Recover the actual primary and reflection submissions for each chassis."""
    required = {"WorkerCU", "WorkerFS", "WalkerCU", "WalkerFS", "PatrolCU", "HeavyCU", "HeavyFS"}
    saved = row.get("Families")
    require(isinstance(saved, list) and len(saved) == len(required), "Incomplete walker family receipt")
    result, redraws, unpaired = {}, [], []
    dispatches = commands = 0
    for entry in saved:
        key = entry.get("Id") if isinstance(entry, dict) else None
        require(isinstance(key, str) and key in required and key not in result,
                "Unrecognized or duplicate walker family")
        fields = ("Primary", "Mirror", "Rows", "RedrawPrimary", "RedrawMirror", "RedrawRows", "Levels")
        require(all(type(entry.get(k)) is int and 0 <= entry[k] < 2**63 for k in fields),
                "Invalid walker family counters")
        prior = previous.get(key, {})
        levels = entry["Levels"]
        a, b, n, ra, rb, rn = (entry[k] - prior.get(k, 0) for k in fields[:-1])
        require((1 <= levels <= 16 if entry["Primary"] else levels == 0) and
                prior.get("Levels", 0) in (0, levels), "Contradictory walker family work")
        result[key] = entry
        # Every snapshot drains the ring. A redraw repeats one complete
        # generation within this interval, including the same river lens.
        redraws.append((ra, rb, rn))
        unpaired.append((a-2*ra, b-2*rb, n-2*rn))
        dispatches += 3*(a-ra+b-rb)
        commands += 2*levels*(a-ra+b-rb)

    def check_group(group, frames, enrolled):
        # All active families either share a river pass or share its absence.
        # Each submission requires at least one actor in each active family.
        primary_only = reflected = submissions = rows = 0
        for primary, mirror, count in group:
            require(0 <= mirror <= primary <= count and bool(primary) == bool(count),
                    "Contradictory walker family work")
            primary_only = max(primary_only, primary - mirror)
            reflected = max(reflected, mirror)
            submissions += primary
            rows += count
        require(primary_only + reflected <= frames <= submissions and rows == enrolled,
                "Contradictory walker family totals")

    check_group(redraws, delta["RedrawFrames"], delta["RedrawRows"])
    check_group(unpaired, delta["Frames"] - 2*delta["RedrawFrames"], delta["Enrolled"] - 2*delta["RedrawRows"])
    require(dispatches == delta["Dispatches"] and commands == delta["Commands"],
            "Contradictory walker family totals")
    return result



def live_walkers(folder, result, snapshots, pacing):
    """MetalDiagnostics accumulates across matches. Only a cycle's own work proves activation."""
    import watch_graphics
    sealed = ("Dispatches", "Commands", "Fallbacks")
    counters = (*sealed, "Busy", "Frames", "Enrolled", "RedrawFrames", "RedrawRows")
    markers = ("Session", "Sequence")
    fields = (*counters, *markers)
    previous = dict.fromkeys(fields, 0)
    previous_storage = None
    prior_families = {}
    measured = []
    require(len(snapshots) == len(pacing) + 1 and pacing, "Incomplete walker measurements")
    for i, saved in enumerate(snapshots):
        name = f"walkers-{i}.json"
        raw = read(folder / name)
        require(sha(raw) == result["files"][name], f"Changed walker receipt {i}")
        row = watch_graphics.witness(json.loads(raw, object_pairs_hook=unique), "production")
        require(all(type(row.get(k)) is int and 0 <= row[k] < 2**(64 if k in markers else 63) for k in fields) and
                isinstance(saved, dict) and saved.keys() == set(sealed) and
                all(type(saved[k]) is int and saved[k] == row[k] for k in sealed),
                f"Missing or inconsistent walker counters in cycle {i}")
        delta = {k: row[k] - previous[k] for k in fields}
        require(min(delta.values()) >= 0, f"Walker counters moved backwards in cycle {i}")
        # A busy page accounts for one fallback. Other refusals (including
        # unsupported completion or an upload failure) cannot be attributed.
        require(delta["Fallbacks"] == delta["Busy"], f"Unexplained walker fallback in cycle {i}")
        frames, enrolled = delta["Frames"], delta["Enrolled"]
        if frames:
            require(delta["Session"] > 0 and delta["Sequence"] >= frames,
                    f"Stale walker submission in cycle {i}")
            require(enrolled >= frames, f"Contradictory walker work in cycle {i}")
        else:
            require(not any(delta[k] for k in ("Enrolled", "Dispatches", "Commands", "Session", "Sequence")),
                    f"Walker work without a frame in cycle {i}")
        previous = pick(row, fields)
        if i == 0:
            prior_families = walker_families(row, prior_families, delta)
            # May include startup rendering before frames.csv begins.
            watch_graphics.residency(row)
            warmup = previous
            previous_storage = row
            continue
        sample = pacing[i-1]
        require(sample["cycle"] == i and frames + delta["Busy"] <= sample["actorPolls"] and
                enrolled <= sample["contactRows"], f"Walker work exceeds recorded contacts in cycle {i}")
        # A flat snapshot is only unambiguous when every measured view is
        # empty. Contacts alone cannot identify which actors were eligible.
        require(frames or not sample["actorPolls"], f"Missing measured walker activation in cycle {i}")
        families = walker_families(row, prior_families, delta)
        active = {key: {k: item[k] - prior_families[key][k] for k in
                        ("Primary", "Mirror", "Rows", "RedrawPrimary", "RedrawMirror", "RedrawRows")}
                  for key, item in families.items() if item["Primary"] > prior_families[key]["Primary"]}
        prior_families = families
        storage = watch_graphics.residency(row, previous_storage)
        previous_storage = row
        attempts = frames + delta["Busy"]
        measured.append(dict(cycle=i, path="active" if frames else "no-contacts", **pick(delta, counters),
                             lastSubmission=pick(row, markers) if frames else None, residency=storage, families=active,
                             busyFraction=delta["Busy"]/attempts if attempts else None))
    return warmup, measured


def live(path):
    import watch
    import watch_defaults
    folder = path.parent
    import watch_graphics
    case, result = watch_defaults.retained(folder, upload_comparison=True)
    config = result["configurationComparison"]
    profile = config["profile"]
    require(config["scope"] == "offscreen" and profile in ("fixed", "defaults") and
            config["inputs"]["source"] in ("lobby", "workload") and bool(case["workload"]) != bool(case["lobby"])
            and not result.get("functional") and case["ticks"] >= watch.MIN_TIMING_TICKS
            and len(result["cycles"]) == case["cycles"] and valid_hash(result["playerSha256"]),
            "Expected a complete recorded lobby or staged live workload")
    # Keep machine, workers, actual runtime, viewer, active layers and every
    # rendered resolution fixed. Build GUID and bundle digest change together.
    lines = result["player"]
    require(len(lines) >= 6 and re.fullmatch("[a-fA-F0-9]{32}", lines[1]), "Missing Watch build identity")
    device = result["device"]
    counts = config["executions"]
    raw = read(folder / "frames.csv")
    require(sha(raw) == result["files"]["frames.csv"], "Changed live Watch samples")
    metrics, coverage, timing, pacing = live_metrics(csv.DictReader(raw.decode().splitlines()), result["cycles"],
                                                     config["inputs"]["rate"])
    warmup, measured = live_walkers(folder, result, counts["walkerSnapshots"], pacing)
    # The summary's walkerDispatch flag covers startup too. Use the measured
    # path below, retaining all other unknowns and the raw execution counts.
    configuration = pick(config, ("inputs", "observed", "declaredDifferences"))
    factors = dict(player=result["playerSha256"], build=lines[1])
    executed = dict(player=coverage["msPerView"][0])
    overrides = device["overrides"]
    if watch_graphics.UPLOAD_KEY in overrides:
        # retained() rejects every other diagnostic. Keep the explicit
        # factor distinct from an implicit default, even for a repeat.
        strategy = factors["walkerUpload"] = overrides[watch_graphics.UPLOAD_KEY]
        configuration["declaredDifferences"] = dict(config["declaredDifferences"], overrides={})
        counter = {"direct":"DirtyRanges", "merge":"MergedRanges", "scatter":"PatchObserved"}[strategy]
        executed["walkerUpload"] = sum(m["residency"][counter] for m in measured)
    configuration["unknown"] = [k for k in config["unknown"] if k != "walkerDispatch"]
    if not any(row["Dispatches"] for row in measured):
        configuration["unknown"].append("walkerDispatch")
    identity = dict(kind="live", profile=profile, harness=result["harness"], machine=lines[:1]+lines[2:],
        case={k:v for k,v in case.items() if k not in ("output", "workload", "timeout")},
        configuration=configuration, features=feature_evidence.fixed(result["features"]),
        walkers=[row["path"] for row in measured],
        walkerClock=measured[-1]["residency"]["ClockFrequency"],
        render=pick(device, ("start", "end", "camera", "scenes")))
    outcomes = pick(result, ("seats", "recordings", "workload" if case["workload"] else "ordinary"))
    if result.get("workloadKind") == "movement":
        outcomes["movement"] = result["movement"]
    seconds = sum(row["observed"]["seconds"] for row in pacing)
    receipt = admission(folder, case, seconds, device["requestedWorkers"])
    receipt.update(summary=sha(read(path)), executions=counts, pacing=pacing,
                   walkerWarmup=warmup, walkerCycles=measured)
    return Evidence(result["files"]["frames.csv"], identity, factors, outcomes,
                    metrics, coverage, executed=executed, timing=timing,
                    observations=receipt)


def load(path, shot=None):
    raw = read(path)
    data = json.loads(raw, object_pairs_hook=unique)
    if path.name.endswith(".read.json"):
        item = probe(path, data, shot)
    elif path.name == "summary.json" and shot is None:
        item = live(path)
    elif path.name == "result.json" and shot is None:
        item = scale(path, data)
    else:
        require(path.name == "receipt.json" and shot is None, "Use a receipt, live summary, scale result or frame readout")
        item = scenario_batch(path, data) if "schema" in data else watch_batch(path)
    require(read(path) == raw, "Input changed during verification")
    return item


def screen(left, right):
    """Conservative screening only. Both ranges must separate beyond observed repeat spread."""
    require(all(v is None or (type(v) in (int, float) and math.isfinite(v) and v >= 0) for v in left + right),
            "Invalid sample")
    if None in left + right or min(len(left), len(right)) < 2:
        return dict(status="missing", reason="coverage" if None in left + right else "repeats",
                    baseline=left, candidate=right)
    a, b = median(left), median(right)
    spread = max(max(values)-min(values) for values in (left, right))
    # A small practical floor guards against classifying rounding as a shift
    # when identical repeat values have zero measured variation.
    threshold = max(spread, .05 * a)
    status = "noise"
    if abs(b-a) > threshold:
        if min(right) > max(left):
            status = "regression"
        elif max(right) < min(left):
            status = "improvement"
    return dict(status=status, baseline=a, candidate=b, delta=b-a, percent=100*(b-a)/a if a else None,
                repeatRange=spread, threshold=threshold)


def _compare(left, right, factor, approval=None):
    all_runs = left + right
    require(left and len(left) == len(right), "Use balanced independent repeats")
    require(all(len({r.source for r in group}) == len(group) for group in (left, right)),
            "A repeated receipt is not an independent run")
    if factor == "mirror":
        require(all(a.source == b.source and a.identity["kind"] == "probe" and a.identity["treatment"] == "planar"
                    and a.factors["mirror"] is True and b.factors["mirror"] is False for a, b in zip(left, right)),
                "Pair opposite mirror holds in each process")
    else:
        require(len({r.source for r in all_runs}) == len(all_runs), "Aliased evidence")
    failed = sorted({name for row in all_runs for name in row.failures})
    if failed:
        causes = {c for r in all_runs for c in r.classifications}
        classification = next((c for c in ("correctness failure", "invalid fixture", "invalid comparison",
            "invalid measurement", "invalid experiment", "environment unavailable", "inconclusive") if c in causes),
            "invalid experiment")
        return dict(status="failure", failures=failed, sources=[r.source for r in all_runs],
                    **feature_evidence.verdict(classification, "Failed input receipt"))
    first = left[0]
    for row in all_runs:
        drift = sorted(k for k in row.identity.keys() | first.identity.keys()
                       if k not in row.identity or k not in first.identity or stops.canonical(row.identity[k]) != stops.canonical(first.identity[k]))
        if drift:
            raise feature_evidence.InvalidExperiment("invalid comparison", "Changed fixed input " + ", ".join(drift))
    if first.identity.get("kind") == "live":
        intervals = sorted(r.observations["interval"] for r in all_runs)
        require(all(a[1] <= b[0] for a,b in zip(intervals, intervals[1:])), "Overlapping live Watch launches")
    for group in (left, right):
        require(all(stops.canonical(row.factors) == stops.canonical(group[0].factors) for row in group),
                "Factor drift within repeats")
    a, b = first.factors, right[0].factors
    changed_factors = {k for k in a if stops.canonical(a[k]) != stops.canonical(b.get(k))}
    require(factor != "build", "Declare a changed player")
    if "player" in changed_factors:
        changed_factors.discard("build")
    require(a.keys() == b.keys() and changed_factors == (set() if factor == "repeat" else {factor}),
            "Changed factor differs from declaration")
    if "walkerUpload" in a:
        require(factor in ("walkerUpload", "repeat"), "Unexpected walker upload diagnostic")
    if factor == "walkerUpload":
        require(first.identity.get("kind") == "live" and all(r.executed.get(factor, 0) > 0 for r in all_runs),
                "Missing measured walker upload execution")
    sources = [r.source for r in all_runs]
    report = dict(factor=factor, values=[a.get(factor), b.get(factor)], runsPerArm=len(left),
                  sources=sources, identity=fingerprint(first.identity),
                  joinedRecheckRequired=True, coverage=[r.coverage for r in all_runs])
    if any(stops.canonical(row.outcomes) != stops.canonical(group[0].outcomes)
           for group in (left, right) for row in group):
        return dict(report, status="failure", reason="Repeat outcomes diverged")
    before, after = first.outcomes, right[0].outcomes
    require(before.keys() == after.keys(), "Incomplete outcome set")
    changed = sorted(k for k in before if stops.canonical(before[k]) != stops.canonical(after[k]))
    metrics = {}
    for name in sorted(set().union(*(r.metrics for r in all_runs))):
        metrics[name] = screen(*([row.metrics.get(name) for row in group] for group in (left, right)))
    states = {v["status"] for v in metrics.values()}
    status = next((s for s in ("regression", "missing", "improvement", "noise") if s in states), "missing")
    if factor == "repeat" and states & {"improvement", "regression"}:
        status = "unstable"
    report.update(metrics=metrics, performance=status)
    if changed:
        report["changed"] = changed
        report["change"] = fingerprint([report, a, b, before, after])
        if approval is None or factor == "repeat" or not all(k.endswith(".pixels") for k in changed):
            return dict(report, status="failure", functional="failure", reason="Unapproved outcome change")
        require(isinstance(approval, dict) and approval.get("change") == report["change"] and all(
            isinstance(approval[k], str) and approval[k].strip() for k in ("reviewer", "reason")),
            "Approval must name the exact change, reviewer and reason")
        return dict(report, status="intended", functional="intended", approval=fingerprint(approval))
    require(approval is None, "Unused approval")
    return dict(report, status=status, functional="matched")


def gpu_status(timing):
    """One invalid clock disqualifies this GPU claim, never an independent CPU measurement."""
    bad = {k: n for k, n in timing.items() if n and k not in ("Consistent", "Missing")}
    if bad:
        return feature_evidence.verdict("invalid measurement", "GPU sample attribution", samples=bad)
    if not timing.get("Consistent"):
        return feature_evidence.verdict("inconclusive", "No consistent GPU samples")
    return None


def verifier():
    # The control log and comparison must describe the same reader and tests.
    names = ("compare_measurements", "test_compare_measurements", "watch_experiment", "feature_evidence",
             "watch_stops", "watch_metal", "watch_graphics", "scenario", "measure", "watch", "watch_defaults",
             "test_watch", "test_watch_graphics", "test_feature_evidence")
    return fingerprint({k: sha(read(Path(__file__).with_name(k + ".py"))) for k in names})


def compare(left, right, factor, approval=None):
    result = _compare(left, right, factor, approval)
    runs = left + right
    if "classification" not in result:
        failure = result["status"] == "failure"
        result.update(feature_evidence.verdict("correctness failure" if failure else "inconclusive",
                      result.get("reason", "Screen only. Independent controls and review required.")))
    # Pin individual observations as well as the summary. A median cannot
    # identify a repeat, a binary, or a particular experimental configuration.
    result.update(verifier=verifier(), scope=left[0].identity.get("kind"),
                  observations=[r.observations for r in runs] if any(r.observations for r in runs) else [],
                  executions=[r.executed.get(factor) for r in runs],
                  gpu=[gpu_status(r.timing) for r in runs] if any(r.timing for r in runs) else [])
    if result["scope"] == "live":
        inputs = left[0].identity["configuration"]["inputs"]
        result.update(profile=left[0].identity["profile"], presentation="untested",
                      workloadKind=inputs.get("workloadKind", inputs["source"]),
                      basis="Post-load native CPU ms per fresh sample. From the first recorded submission to the last, "
                            "elapsed ms per fresh offscreen view and worker step ms per tick advanced. "
                            "No time before the first sample. Results apply only to this profile and workload.")
    result["comparison"] = fingerprint([result, [vars(r) for r in runs]])
    return result


def controls(root, pin, expected):
    """Read the dispatcher's retained check. Do not accept a self-reported pass flag."""
    summary = root / pin["path"]
    raw = read(summary)
    require(sha(raw) == pin["sha256"], "Changed control receipt")
    data = json.loads(raw, object_pairs_hook=unique)
    plan, results = (read(summary.parent / name) for name in ("plan.json", "results.json"))
    require(data["complete"] is True and not data["missing"] and data["failed"] == 0
            and sha(plan) == data["plan"] and sha(results) == data["results"], "Incomplete or stale controls")
    key = "Tools/test_compare_measurements.py"
    check = json.loads(results, object_pairs_hook=unique)[key]
    log = read(summary.parent / Path(check["evidence"]).name)
    require(check["status"] == 0 and key in json.loads(plan, object_pairs_hook=unique)["selected"]
            and sha(log) == check["log"] and b"\nOK\n" in log
            and ("comparison controls " + expected).encode() in log, "Missing or stale deliberate negative control")


def words(data, keys):
    return all(isinstance(data.get(k), str) and data[k].strip().casefold() not in
               ("", "unknown", "pending", "unresolved", "n/a", "none") for k in keys)


def review(path, request, result):
    """Bind human judgement to this exact readout, check run and current dependencies."""
    dependencies = request["dependencies"]
    require(isinstance(dependencies, dict) and dependencies and all(
        name and scenario.digest(path.parent / name) == digest for name, digest in dependencies.items()),
        "Changed decision dependency. Reopen investigation.")
    controls(path.parent, request["controls"], result["verifier"])
    ref = request["review"]
    raw = read(path.parent / ref["path"])
    require(sha(raw) == ref["sha256"], "Changed independent review")
    record = json.loads(raw, object_pairs_hook=unique)
    require(words(request, ("author",)) and words(record, ("reviewer", "findings"))
            and request["author"].strip().casefold() != record["reviewer"].strip().casefold()
            and record["request"] == fingerprint({k: v for k, v in request.items() if k != "review"})
            and record["scope"] == result["scope"] and record["classification"] == result["classification"],
            "Independent review must match the exact decision")
    result.update(review=ref["sha256"], reviewer=record["reviewer"], dependencies=fingerprint(dependencies))


def decide(path, result):
    """Scope verification to this workload and this metric. Never accept a whole architecture here."""
    raw = read(path)
    request = json.loads(raw, object_pairs_hook=unique)
    purpose = request["purpose"]
    require(purpose in ("explore", "verify", "reject") and request["comparison"] == result["comparison"],
            "Unknown or stale decision. Reopen investigation.")
    result = dict(result, purpose=purpose, decision=sha(raw))
    if purpose == "explore":
        require(words(request, ("question", "objective")), "Exploration requires question and objective")
        return result
    # Never override a failed or non-identical correctness outcome with a review.
    if result.get("functional") != "matched":
        return result
    scope, factor, metric = result["scope"], result["factor"], request["metric"]
    channel, stat = metric.split(".")
    supported = {"live": (("player", "walkerUpload"), ("cpuMs", "msPerView", "workerMsPerTick")),
                 "probe": (("player",), ("cpu", "main", "thread", "gpu", "wall")),
                 "scale": (("assembly",), ("frameMs", "stepMs", "engineGpuMs", "engineCpuMs", "engineMainMs"))}
    if scope == "live":
        require(request.get("profile") == result["profile"], "Declare the matched live profile")
    stats = ("mean",) if scope == "live" else ("median", "p95", "p99")
    require(scope in supported and (factor in supported[scope][0] and channel in supported[scope][1])
            and stat in stats and metric in result["metrics"],
            "Unverified scope, treatment or metric")
    result.update(metric=metric, unit="ms", presentation="untested")
    if not all(type(n) is int and n > 0 for n in result["executions"]):
        return dict(result, reason="Missing positive execution counts for this workload")
    if channel in ("gpu", "engineGpuMs"):
        if not result["gpu"]:
            return dict(result, reason="No GPU attribution")
        faults = [issue for issue in result["gpu"] if issue]
        if faults:
            issue = next((f for f in faults if f["classification"] == "invalid measurement"), faults[0])
            return {**result, **issue}
    reading = result["metrics"][metric]
    if reading["status"] == "missing" or not all(
            type(n) is int and type(total) is int and 0 < total and total >= n and n*10 >= total*9
            for n, total in (row[channel] for row in result["coverage"])):
        return dict(result, reason="Insufficient repeats or coverage")
    if reading["status"] == "noise" and (
            reading["baseline"] <= 0 or reading["repeatRange"] > .05 * reading["baseline"]):
        return dict(result, reason="Unresolved repeat spread")
    outcome = {"improvement": "verified improvement", "regression": "verified regression",
               "noise": "equivalent within measured uncertainty"}[reading["status"]]
    result.update(classification=outcome, reason="Matched workload and scoped repeat comparison")
    if purpose == "reject":
        diagnosis = request["diagnosis"]
        require(outcome == "verified regression" and words(diagnosis, (
            "technique", "benefit", "requirements", "implementation", "setup", "activation", "failure",
            "rootCause", "alternatives", "correction", "retest", "remainingDisadvantage", "scope", "reopen"))
            and all(diagnosis[k] in request["dependencies"] for k in ("research", "causeEvidence", "retestEvidence")),
            "Rejection requires diagnosed and retested regression, research and scope")
    review(path, request, result)
    result["promotable"] = purpose == "verify" and outcome == "verified improvement" and result["performance"] != "regression"
    result["rejectable"] = purpose == "reject"
    return result


def metal_support(key, log):
    text = log.decode(errors="replace")
    require("Initializing Metal device caps:" in text, "Missing Metal device")
    matches = set(re.findall(r"^RIVER SUPPORT format=" + re.escape(key) +
        r" render=(True|False) sample=(True|False) linear=(True|False) blend=(True|False)"
        r" combined=(True|False) missing=([\w, ]+)$", text, re.M))
    require(len(matches) == 1, f"Missing or conflicting support observations for {key}")
    flags, = matches
    absent = [name for name, bit in zip(("Render", "Sample", "Linear", "Blend"), flags) if bit == "False"]
    require((", ".join(absent) or "None") == flags[-1] and not (absent and flags[-2] == "True"),
            "Inconsistent format support")
    return dict(missing=flags[-1], combined=flags[-2])


def reconsider(root, hold):
    """Reopen only the named failing dependency. A changed build or scene proves nothing."""
    import watch_experiment
    require(set(hold) in ({"case", "current", "sha256"}, {"case", "current", "sha256", "dependency"}),
            "Unknown or missing hold field")
    folder, current = root / hold["case"], root / hold["current"]
    batch = stops.batch_receipt(folder.parent)
    row, = (r for r in batch["results"] if r["key"] == folder.name)
    cause, = (g["cause"] for g in batch["failureGroups"] if folder.name in g["keys"])
    raw, identity = read(folder/"experiment.json"), read(folder/"identity.json")
    observed = read(current)
    require(batch["complete"] and row["status"] and sha(raw) == batch["experiment"]
            and sha(identity) == row["identity"] and sha(observed) == hold["sha256"], "Stale hold evidence")
    config = watch_experiment.decode(raw)
    if "dependency" in hold:
        key = hold["dependency"]
        before = json.loads(identity)["inputs"][key]
        require(key == current.name and valid_hash(before) and
                re.search(r"(?<![\w.-])" + re.escape(key) + r"(?![\w.-])", cause), "Unrelated dependency")
        after = sha(observed)
        reopen = before != after
    else:
        # RiverMirror.CheckPacked reports the exact four usages and their combined query.
        match = re.match(r"NotSupportedException: River comparison disqualified (\w+): "
                         r"missing=([\w, ]+), combined=(True|False)\.", cause)
        require(match and config == {"reflection": "packed"}, "Unknown disqualification")
        key, missing, combined = match.groups()
        before = metal_support(key, read(folder/"unity.log"))
        after = metal_support(key, observed)
        require(before == dict(missing=missing, combined=combined) and combined == "False", "Stale blocker")
        reopen = after["missing"] == "None" and after["combined"] == "True"
    return dict(config=config, dependency=key, cause=cause, before=before, after=after, reconsider=reopen)


def design(path):
    """Rank matched Watch pairs by cost, breaking ties by hypotheses separated.
    Use one cost unit throughout. A split lists the hypotheses predicting one
    outcome, leaving the others on the opposite side. Paths are request-relative.
    The command only reads evidence. Reconsideration never qualifies a candidate.
    """
    data = json.loads(read(path), object_pairs_hook=unique)
    require(set(data) - {"holds"} == {"remaining", "budget", "pairs"}, "Unknown or missing design fields")
    remaining, budget, pairs = data["remaining"], data["budget"], data["pairs"]
    require(isinstance(remaining, list) and remaining and all(isinstance(k, str) and k.strip() for k in remaining)
            and len(set(remaining)) == len(remaining) and type(budget) in (int, float)
            and math.isfinite(budget) and budget >= 0 and isinstance(pairs, list)
            and isinstance(data.get("holds", []), list), "Invalid hypotheses, comparisons or budget")
    holds = [reconsider(path.parent, h) for h in data.get("holds", [])]
    result = dict(holds=holds, ranked=[])
    if len(remaining) == 1 or not budget:
        return dict(result, stop="decisive" if len(remaining) == 1 else "budget")
    cache, seen, workloads = {}, set(), set()
    for pair in pairs:
        require(set(pair) == {"baseline", "candidate", "factor", "cost", "split"}, "Bad pair fields")
        factor, cost, split = pair["factor"], pair["cost"], pair["split"]
        require(type(cost) in (int, float) and math.isfinite(cost) and cost > 0 and isinstance(split, list)
                and len(set(split)) == len(split) and set(split) <= set(remaining), "Invalid cost or split")
        arms = []
        for field in ("baseline", "candidate"):
            source = path.parent / pair[field]
            if source not in cache:
                cache[source] = load(source)
            arms.append(cache[source])
        proof = compare([arms[0]], [arms[1]], factor)
        require(arms[0].identity["kind"] == "watch" and factor not in ("repeat", "player", "build")
                and proof.get("functional") == "matched", "Require matched Watch experiments")
        workloads.add((proof["identity"], arms[0].factors.get("player")))
        key = frozenset(proof["sources"])
        require(len(workloads) == 1 and key not in seen, "Mixed workloads or duplicate comparison")
        seen.add(key)
        separated = len(split) * (len(remaining) - len(split))
        if separated and not any(not h["reconsider"] and h["config"].items() <= arm.factors.items()
                                 for h in holds for arm in arms):
            result["ranked"].append(dict(factor=factor, cost=cost, split=split, separated=separated,
                values=proof["values"], baseline=pair["baseline"], candidate=pair["candidate"], sources=proof["sources"]))
    result["ranked"].sort(key=lambda x: (x["cost"], -x["separated"], x["sources"]))
    eligible = [p for p in result["ranked"] if p["cost"] <= budget]
    if not eligible:
        return dict(result, stop="budget" if result["ranked"] else "no distinguishing pair")
    return dict(result, next=eligible[0], workload=workloads.pop()[0])


def run(argv):
    if argv[:1] == ["design"]:
        cli = argparse.ArgumentParser(description=design.__doc__)
        cli.add_argument("request", type=Path, help="JSON with remaining hypotheses, budget, pairs "
                         "(baseline and candidate receipt paths, factor, cost, split subset) and optional "
                         "holds (failed case directory, current log or named dependency, sha256)")
        path = cli.parse_args(argv[1:]).request
        return design(path)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--factor", required=True,
                        help="repeat, assembly, player, walkerUpload, mirror or one confirmed Watch experiment field")
    parser.add_argument("--baseline", type=Path, nargs="+", required=True)
    parser.add_argument("--candidate", type=Path, nargs="+", required=True)
    parser.add_argument("--shots", nargs=2, default=(None, None), metavar=("BASE", "CANDIDATE"),
                        help="Required for .read.json, e.g. normal-return-basin sky-basin")
    parser.add_argument("--approval", type=Path, help="Private review JSON with change digest, reviewer and reason")
    parser.add_argument("--decision", type=Path, help="Bounded exploration or pinned, independently reviewed claim")
    args = parser.parse_args(argv)
    require(args.factor == "mirror" or args.shots[0] == args.shots[1], "Unexpected shot substitution")
    groups = [[load(p, shot) for p in paths] for paths, shot in zip((args.baseline, args.candidate), args.shots)]
    approval = json.loads(read(args.approval), object_pairs_hook=unique) if args.approval else None
    result = compare(*groups, args.factor, approval)
    return decide(args.decision, result) if args.decision else result


def main(argv=None):
    try:
        result = run(sys.argv[1:] if argv is None else argv)
        print(json.dumps(result, sort_keys=True, allow_nan=False))
        if result.get("status") in ("regression", "failure", "unstable") or result.get("performance") == "regression":
            return 1
        if result.get("purpose") in ("verify", "reject"):
            return 0 if result["classification"] in ("verified improvement", "equivalent within measured uncertainty") else 3
        return 3 if result.get("metrics") and result["performance"] == "missing" else 0
    except (KeyError, IndexError, OSError, ValueError, RuntimeError, TypeError, AttributeError, ImportError,
            OverflowError, csv.Error) as error:
        print(json.dumps(dict(status="invalid", **feature_evidence.verdict(
            getattr(error, "classification", "invalid experiment"), str(error)))))
        return 2


if __name__ == "__main__":
    sys.exit(main())
