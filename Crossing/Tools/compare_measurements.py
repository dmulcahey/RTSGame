"""Read existing Watch captures, frame readouts, scenario receipts or isolated --crossing results.

Use design REQUEST.json to rank matched Watch pairs or review a held dependency.
Compare independent repeats on each side. For a frame probe, select two exact shots.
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
    return Evidence(pin, fixed, dict(assembly=data["assembly"]), outcomes, failures=failed)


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
                if k.endswith(".dll") or k == "The Crossing"}
    fixed = dict(binding=identity, viewport=stops.SIZE, frames={}, machine=machine(folder / "unity.log"),
                 features=feature_evidence.fixed(report["features"]))
    claim = report["binding"].get("experiment")
    factors = {}
    if claim:
        require(claim["pinned"], "Unpinned Watch experiment")
        factors = claim["factors"]
        if claim["fixed"] is not None:
            fixed["local"] = claim["fixed"]
    # The same player can choose async or sync without an explicit switch.
    factors = dict(factors, readback=report["readback"]["mode"])
    result = {}
    for row in raw:
        if shot is not None and row["name"] != shot:
            continue
        key = row["name"] if shot is None else "shot"
        fixed["frames"][key] = pick(row, ("unity", "gpu", "quality", "audience", "rate", "seconds") +
                                    stops.POSITION + stops.PRIVATE + stops.CAMERA + stops.LIGHT + stops.SUBJECT + ("cue",))
        require(row["gpu"] and row["quality"], "Missing graphics identity")
        result[key + ".pixels"] = row["pixelsSha256"]
        result[key + ".parts"] = stops.parts(row)
    require(result, "Missing Watch shot")
    return report, fixed, result, dict(player=player, build=(report["build"], binaries), **factors)


def watch_batch(path):
    data = stops.batch_receipt(path.parent)
    require(data["complete"] and data["results"] and data["failures"] == sum(
        bool(r["status"]) for r in data["results"]), "Incomplete Watch receipt")
    fixed = dict(kind="watch", cases={}, **pick(data, ("batch", "expected", "harness")))
    outcomes, failures, factors = {}, [], None
    for row in data["results"]:
        key = row["key"]
        require(Path(key).name == key and key not in (".", ".."), "Invalid Watch key")
        fixed["cases"][key] = pick(row, ("source", "request", "labels", "resource"))
        if row["status"]:
            failures.append(key)
            continue
        folder = path.parent / key
        _, view, results, bundle = capture(folder, row["source"])
        require(bundle["player"] == data["player"] and factors in (None, bundle), "Mixed Watch players or settings")
        factors = bundle
        fixed["cases"][key]["view"] = view
        outcomes.update({key + "." + name: value for name, value in results.items()})
    return Evidence(sha(read(path)), fixed, factors or {}, outcomes, failures=failures)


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


def window(folder, label, sample, observation):
    """Recompute the selected window. A derived JSON statistic alone cannot prove a shift."""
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
        sample = result["samples"]
        require(mode == sample["mode"] == "timing" and sample["held"] and not sample["instrumented"]
                and not any(config[k] for k in ("profile", "visible", "natural", "development"))
                and config["timed"] == sample["window"] and config["warm"] == sample["warmup"],
                "Instrumented or incompatible hold")
        metrics, coverage, times = window(folder, label, sample, observation)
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
    return Evidence(source, fixed, dict(bundle, mirror=mirror), outcomes, metrics, coverage)


def scale(path, data):
    folder = path.parent
    job = json.loads(read(folder / "isolation.json"))
    require(job["exitChecked"] and job["status"] == data["status"] in ("measured", "slow")
            and valid_hash(job["sha256"]) and not (folder / "retired.txt").exists(), "Unqualified scale trial")
    checked = measure.read_result(folder, job, int(data["individuals"]), int(data["cohorts"]),
                                  "distinct" if data["distinct"] == "True" else "shared", data["mode"])
    require(checked == data, "Changed scale result")
    fixed = dict(kind="scale", machine=machine(folder / "player.log"), cpus=job["cpus"],
                 features=feature_evidence.fixed(data["features"]),
                 **pick(data, ("individuals", "cohorts", "distinct", "mode", "width", "height", "cpuHz", "vsync")))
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
    return Evidence(sha(read(folder / "frames.csv")), fixed, dict(assembly=job["sha256"]), outcomes, metrics, coverage)


def load(path, shot=None):
    raw = read(path)
    data = json.loads(raw, object_pairs_hook=unique)
    if path.name.endswith(".read.json"):
        item = probe(path, data, shot)
    elif path.name == "result.json" and shot is None:
        item = scale(path, data)
    else:
        require(path.name == "receipt.json" and shot is None, "Use a receipt, scale result or frame readout")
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


def compare(left, right, factor, approval=None):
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
        return dict(status="failure", failures=failed)
    first = left[0]
    for row in all_runs:
        drift = sorted(k for k in row.identity.keys() | first.identity.keys()
                       if k not in row.identity or k not in first.identity or row.identity[k] != first.identity[k])
        require(not drift, "Changed fixed input " + ", ".join(drift))
    for group in (left, right):
        require(all(row.factors == group[0].factors for row in group), "Factor drift within repeats")
    a, b = first.factors, right[0].factors
    changed_factors = {k for k in a if a[k] != b.get(k)}
    require(factor != "build", "Declare a changed player")
    if "player" in changed_factors:
        changed_factors.discard("build")
    require(a.keys() == b.keys() and changed_factors == (set() if factor == "repeat" else {factor}),
            "Changed factor differs from declaration")
    sources = [r.source for r in all_runs]
    report = dict(factor=factor, values=[a.get(factor), b.get(factor)], runsPerArm=len(left),
                  sources=sources, identity=fingerprint(first.identity),
                  joinedRecheckRequired=True, coverage=[r.coverage for r in all_runs])
    if any(row.outcomes != group[0].outcomes for group in (left, right) for row in group):
        return dict(report, status="failure", reason="Repeat outcomes diverged")
    before, after = first.outcomes, right[0].outcomes
    require(before.keys() == after.keys(), "Incomplete outcome set")
    changed = sorted(k for k in before if before[k] != after[k])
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
        if approval is None or factor == "repeat" or not all(k.endswith((".pixels", ".simulation", ".outcome"))
                                                               for k in changed):
            return dict(report, status="failure", functional="failure", reason="Unapproved outcome change")
        require(isinstance(approval, dict) and approval.get("change") == report["change"] and all(
            isinstance(approval[k], str) and approval[k].strip() for k in ("reviewer", "reason")),
            "Approval must name the exact change, reviewer and reason")
        return dict(report, status="intended", functional="intended", approval=fingerprint(approval))
    require(approval is None, "Unused approval")
    return dict(report, status=status, functional="matched")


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
                        help="repeat, assembly, player, mirror or one confirmed Watch experiment field")
    parser.add_argument("--baseline", type=Path, nargs="+", required=True)
    parser.add_argument("--candidate", type=Path, nargs="+", required=True)
    parser.add_argument("--shots", nargs=2, default=(None, None), metavar=("BASE", "CANDIDATE"),
                        help="Required for .read.json, e.g. normal-return-basin sky-basin")
    parser.add_argument("--approval", type=Path, help="Private review JSON with change digest, reviewer and reason")
    args = parser.parse_args(argv)
    require(args.factor == "mirror" or args.shots[0] == args.shots[1], "Unexpected shot substitution")
    groups = [[load(p, shot) for p in paths] for paths, shot in zip((args.baseline, args.candidate), args.shots)]
    approval = json.loads(read(args.approval), object_pairs_hook=unique) if args.approval else None
    return compare(*groups, args.factor, approval)


def main(argv=None):
    try:
        result = run(sys.argv[1:] if argv is None else argv)
        print(json.dumps(result, sort_keys=True, allow_nan=False))
        if result.get("status") in ("regression", "failure", "unstable") or result.get("performance") == "regression":
            return 1
        return 3 if result.get("metrics") and result["performance"] == "missing" else 0
    except (KeyError, IndexError, OSError, ValueError, TypeError, AttributeError, ImportError, OverflowError, csv.Error) as error:
        print(json.dumps(dict(status="invalid", reason=str(error))))
        return 2


if __name__ == "__main__":
    sys.exit(main())
