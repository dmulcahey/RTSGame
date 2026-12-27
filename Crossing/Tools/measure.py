"""Serial launch and validation for the interactive Crossing build on macOS."""
import argparse
import csv
import hashlib
import player_native
import feature_evidence
import json
import os
import shutil
import statistics
import subprocess
import sys
import tempfile
import time
from bisect import bisect_right
from datetime import datetime, timezone
from math import ceil, isfinite
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "benchmark"))
import isolation

SOURCE_APP = ROOT / "Crossing/Builds/Stage/The Crossing.app"
APP = SOURCE_APP
PLAYER = APP / "Contents/MacOS/The Crossing"
OUTPUT = APP.parent / "Logs/Scale"
ARCHIVE = ROOT / "design/builder/scale"
RESULTS = ARCHIVE
RAW_FILES = ("frames.csv", "orders.csv", "incident.csv")
TRIAL_TICKS = 330
SQUAD_SIZE = 12


def values(path):
    with path.open() as file:
        return list(csv.DictReader(file))


def summary(rows):
    points = sorted(rows)
    if not points or points[0] < 0 or not all(map(isfinite, points)):
        raise ValueError("Missing, nonfinite or negative timing")
    return {name: round(points[ceil(level * len(points)) - 1], 4)
            for name, level in (("median", .5), ("p95", .95), ("p99", .99), ("max", 1))}


def validate_incident(incident, last_tick):
    army = int(incident["individuals"])
    squads, cohorts = int(incident["squads"]), int(incident["cohorts"])
    if squads != ceil(army / SQUAD_SIZE) or not 1 <= cohorts <= squads:
        raise ValueError("Invalid formation counts")
    # The first probe takes a squad out of the shared order. With one order
    # per squad it simply replaces that squad's sequence.
    active = int(incident["incidentOrders"])
    expected = 2 if cohorts == 1 else cohorts
    if int(incident["initialOrders"]) != cohorts or active != expected:
        raise ValueError("Unexpected independent order count")
    local = int(incident["localSquads"])
    if incident["distinct"] not in ("True", "False") or not 0 <= local < squads:
        raise ValueError("Invalid goal distribution")
    if (local > 0) != (incident["distinct"] == "True"):
        raise ValueError("Incorrect number of own-bank squads")
    if int(incident["clamped"]) != 0:
        raise ValueError("Formation exceeded command bounds")
    ordered = int(incident["atIncident"])
    if int(incident["initialMoving"]) != army or not .95 * army <= ordered <= army:
        raise ValueError("Insufficient population under active orders")
    if not 0 <= int(incident["waiting"]) <= ordered or not 0 < int(incident["displacedAtIncident"]) <= army:
        raise ValueError("Invalid queue or no movement at collapse")
    eligible = int(incident["eligible"])
    if not 0 < int(incident["caught"]) <= army or not 0 < eligible <= army or int(incident["diverted"]) != eligible:
        raise ValueError("Missing crossing failure or incomplete diversion")
    affected = int(incident["ordersAffected"])
    if not 1 <= affected <= min(eligible, active) or (cohorts == squads and affected * SQUAD_SIZE < eligible):
        raise ValueError("Invalid affected order count")
    tick = int(incident["incidentTick"])
    detour = int(incident["detourTick"])
    if int(incident["observedTick"]) != tick or not int(incident["startTick"]) < tick < detour <= last_tick:
        raise ValueError("Invalid observation or detour tick")
    times = [float(incident[k]) for k in ("launchMs", "resolveMs", "scheduleMs", "divertMs")]
    launch, resolve, schedule, divert = times
    if not all(map(isfinite, times)) or launch < 0 or not 0 <= resolve <= schedule <= divert:
        raise ValueError("Invalid incident timing")


def validate_orders(orders):
    previous = 0
    for row in orders:
        sequence = int(row["sequence"])
        matched = sequence == int(row["pingSequence"]) == int(row["actionSequence"])
        if int(row["members"]) != SQUAD_SIZE or sequence <= previous or not matched:
            raise ValueError("Missing full-squad probe or mismatched order sequence")
        previous = sequence
        if int(row["actionTick"]) <= int(row["tick"]):
            raise ValueError("No simulation response to order")
        dispatch = float(row["dispatchMs"])
        if not (0 <= dispatch <= float(row["hudMs"]) <= float(row["readyMs"]) <= float(row["nextUpdateMs"])
                and dispatch <= float(row["actionMs"]) <= float(row["motionReadyMs"])):
            raise ValueError("Invalid probe timing")


def activity(frames, army, start_tick):
    # Several render frames can reuse one simulation tick. After a catch-up
    # Update we only know the last tick, so report coverage without imputing.
    sampled = {}
    for row in frames:
        tick = int(row["tick"])
        ordered, queued, displaced = (int(row[k]) for k in ("inTransit", "queued", "displaced"))
        if not 0 <= queued <= ordered <= army or not 0 <= displaced <= army:
            raise ValueError("Invalid frame population")
        if tick > start_tick:
            sampled[tick] = (ordered, queued, displaced)
    result = {"sampledTicks": len(sampled), "elapsedTicks": int(frames[-1]["tick"]) - start_tick}
    for index, key in enumerate(("orderedFraction", "queuedFraction", "displacedFraction")):
        counts = [population[index] for population in sampled.values()]
        result[key] = {"min": min(counts) / army, "mean": statistics.fmean(counts) / army,
                       "max": max(counts) / army}
    return result


def frame_clock(value):
    value = int(value)
    if not 0 <= value < 2**64:
        raise ValueError("Invalid frame clock")
    return value


def verify_gpu_sample(row, frequency):
    """Independently check RidgeWorkload.InspectGpu against the raw clocks in every trial."""
    start, first, end = (frame_clock(row[k]) for k in ("stamp", "firstSubmitStamp", "completeStamp"))
    frequency = frame_clock(frequency)
    ms = float(row["gpuMs"])
    if ms == 0:
        status = "Missing"
    elif not isfinite(ms) or ms < 0:
        status = "Invalid"
    elif 0 < first < start:
        status = "Contradictory"
    elif not end:
        status = "Unbounded"
    elif end < max(start, first):
        status = "Contradictory"
    elif not frequency:
        status = "Unbounded"
    else:
        status = "Consistent" if ms <= (end - start + 1.) * 1000 / frequency else "Contradictory"
    if row["gpuEvidence"] != status:
        raise ValueError("GPU evidence disagrees with the source clocks")
    return status


def fresh_stamps(rows, latest=0):
    """Only a newer positive timestamp gets a vote. Never merge different polls."""
    for row in rows:
        stamp = frame_clock(row["stamp"])
        fresh = stamp > latest
        if fresh:
            latest = stamp
        yield row, stamp, fresh


def native_timings(rows, frequency, counters, after=0):
    evidence = dict(Consistent=0, Unbounded=0, Contradictory=0, Invalid=0, Missing=0, Stale=0)
    available = {key: [] for key in counters}
    clocks = []
    for row, stamp, fresh in fresh_stamps(rows, after):
        state = verify_gpu_sample(row, frequency)
        if not fresh:
            evidence["Stale" if stamp else "Missing"] += 1
            continue
        evidence[state] += 1
        for key, samples in available.items():
            if key == "gpuMs" and state != "Consistent":
                continue
            value = float(row[key])
            if isfinite(value) and value > 0:
                samples.append(value)
        present = frame_clock(row["presentCalledStamp"])
        clocks.append((present if present >= stamp else 0,
                       int(row["completeStamp"]) if state == "Consistent" else 0))
    # Match the Watch and scale comparison coverage requirement. Retain
    # counts for sparse channels even when no distribution is supportable.
    stats = {key: summary(samples) if len(samples)*10 >= len(rows)*9 else None
             for key, samples in available.items()}
    return stats, {key: len(samples) for key, samples in available.items()}, evidence, clocks


def engine_timings(frames, frequency):
    counters = dict(cpuMs="engineCpuMs", gpuMs="engineGpuMs", mainMs="engineMainMs")
    stats, totals, evidence, clocks = native_timings(frames, frequency, counters)
    counts = {name: totals[key] for key, name in counters.items()}
    counts["freshStamps"] = len(clocks)
    report = {name: stats[key] for key, name in counters.items()}
    report.update(engineSamples=counts, gpuEvidence=evidence)
    for i, key in enumerate(("presentClock", "completeClock")):
        clock = [pair[i] for pair in clocks]
        intervals = [(b - a) * 1000 / frequency for a, b in zip(clock, clock[1:]) if frequency > 0 and b > a > 0]
        counts[key] = len(intervals)
        if len(intervals) > .9 * (len(frames) - 1) and 1 < statistics.median(intervals) < 100:
            report[key] = summary(intervals)
    return report


def submitted_orders(frames, orders, frequency):
    """Associate a rendered acknowledgment with its own Present call, if available.

    Unity can return samples several frames late. Require the start and end
    timestamps of that frame to bracket its own Update on a shared clock.
    Ignore gaps, duplicates and unsupported clocks rather than assuming a lag.
    """
    if not frequency or "updateUptimeSec" not in frames[0]:
        return {}
    updates = {int(row["frame"]): float(row["updateUptimeSec"]) for row in frames}
    by_stamp = {stamp: row for row, stamp, fresh in fresh_stamps(frames) if fresh}
    starts = list(by_stamp)
    matches = {}
    first, last = min(updates), max(updates)
    for frame, update in updates.items():
        index = bisect_right(starts, update * frequency) - 1
        if not 0 <= index < len(starts) - 1:
            continue
        start, following = starts[index:index+2]
        row = by_stamp[start]
        duration = (following - start) * 1000 / frequency
        if not 0 < duration or not abs(duration - float(row["cpuMs"])) <= .15:
            continue
        # Exactly one captured Update belongs to the engine timestamp.
        if frame > first and updates[frame-1] * frequency >= start:
            continue
        if frame < last and updates[frame+1] * frequency < following:
            continue
        present = frame_clock(row["presentCalledStamp"]) / frequency
        if update <= present <= update + 1:
            matches[frame] = present
    result = {"updateMatches": len(matches), "samples": []}
    for order in orders:
        click = float(order["clickUptimeSec"])
        dispatch = int(order["frame"])
        # Guard against a differing epoch or unexpected clock drift.
        if dispatch not in updates or abs((updates[dispatch]-click)*1000-float(order["dispatchMs"])) > 2:
            continue
        event = {"sequence": int(order["sequence"])}
        for key, field, ready in (("ping", "ackFrame", "readyMs"), ("motion", "motionFrame", "motionReadyMs")):
            frame = int(order[field])
            if frame in matches and frame >= dispatch:
                latency = (matches[frame] - click) * 1000
                if float(order[ready]) - .2 <= latency <= 1000:
                    event[key] = round(latency, 4)
        if len(event) > 1:
            result["samples"].append(event)
    for key in ("ping", "motion"):
        accepted = [event[key] for event in result["samples"] if key in event]
        result[key] = summary(accepted) if accepted else None
        result[key+"Count"] = len(accepted)
    return result


def evaluate(folder):
    frames, orders, incidents = (values(folder / name) for name in RAW_FILES)
    incident, = incidents
    # CommandPost advances this drill at Drill.Hz. The exported simulation
    # clock is independent of both the native timer and the frame thresholds.
    clock = incident.get("tickHz")
    if not clock or not clock.isascii() or not clock.isdecimal() or clock.startswith("0") or int(clock) >= 2**31:
        raise ValueError("Missing or invalid drill tick rate")
    tick_hz = int(clock)
    if len(frames) < 2 or len(orders) != 12:
        raise ValueError("Incomplete sampling")
    start = int(incident["startTick"])
    ticks = [int(row["tick"]) for row in frames]
    if ticks[0] < start or ticks[-1] - start < TRIAL_TICKS or any(b < a for a, b in zip(ticks, ticks[1:])):
        raise ValueError("Incomplete or reversed simulation")
    validate_incident(incident, ticks[-1])
    validate_orders(orders)
    army = int(incident["individuals"])
    submitted = [int(row["submitted"]) for row in frames]
    if min(submitted) < .95 * army or max(submitted) > army:
        raise ValueError("Invalid submitted population")
    if not all(int(b["frame"]) == int(a["frame"]) + 1 for a, b in zip(frames, frames[1:])):
        raise ValueError("Nonconsecutive frames")
    durations = [(float(b["startSec"]) - float(a["startSec"])) * 1000 for a, b in zip(frames, frames[1:])]
    if any(not isfinite(value) or value <= 0 for value in durations):
        raise ValueError("Nonmonotonic Update clock")
    elapsed = sum(durations) / 1000
    if elapsed + 1e-6 < (ticks[-1] - ticks[0] - 1) / tick_hz:
        raise ValueError("Simulation ran ahead of the wall clock")
    # Keep complete, isolated slow trials as evidence of the bottleneck.
    fps = round(len(durations) / elapsed, 2)
    warnings = []
    if len(frames) < 90:
        warnings.append("Fewer than 90 Update samples")
    elif fps < 30:
        warnings.append("Mean Update rate below 30 Hz")
    if elapsed > TRIAL_TICKS / tick_hz + 1:
        warnings.append("Simulation lagged the wall clock")
    report = dict(incident)
    report.update(status="slow" if warnings else "measured", pacingWarnings=warnings,
                  frameBasis="Unity Update intervals", elapsedSec=round(elapsed, 6),
                  probeBasis="AppKit post to offline simulation and frame readiness, presentation unverified",
                  frames=len(frames), fps=fps,
                  insetHz=round((int(frames[-1]["insets"]) - int(frames[0]["insets"])) / elapsed, 2),
                  frameMs=summary(durations), above33=sum(t > 1000 / 30 for t in durations),
                  above50=sum(t > 50 for t in durations), minimumSubmitted=min(submitted),
                  displacedAtIncidentFraction=int(incident["displacedAtIncident"]) / army)
    report.update(activity(frames, army, start))
    report.update(engine_timings(frames, int(incident["cpuHz"])))
    calls = submitted_orders(frames, orders, int(incident["cpuHz"]))
    if calls:
        report["presentCallMs"] = calls
    for key in ("stepMs", "drawMs"):
        report[key] = summary(float(row[key]) for row in frames)
    for key in ("dispatchMs", "hudMs", "readyMs", "nextUpdateMs", "actionMs", "motionReadyMs"):
        report[key] = summary(float(row[key]) for row in orders)
    return report


def observe(pid):
    """Keep aggregate load, engine blockers and anonymous load categories."""
    listing = subprocess.check_output(["/bin/ps", "-axwwo", "pid=,pcpu=,comm="], text=True)
    other, high, blockers, kinds = 0., 0., [], {}
    for line in listing.splitlines():
        fields = line.strip().split(None, 2)
        if len(fields) != 3 or int(fields[0]) == pid:
            continue
        process = Path(fields[2]).name
        usage = float(fields[1].replace(",", "."))
        if process in isolation.BLOCKERS:
            blockers.append(process)
        if process == "WindowServer":
            kinds["display"] = usage
            continue
        other += usage
        high = max(high, usage)
        if usage < 20:
            continue
        group = "other"
        for label, names in (("storage", ("fileprovider", "bird", "cloudd", "mds", "mdworker", "spotlight")),
                             ("shader", ("compiler", "metal", "mtl", "shader")),
                             ("system", ("kernel_task", "audio", "distnoted", "syspolicyd")),
                             ("workspace", ("codex", "node", "python", "ffmpeg", "xcode")),
                             ("browser", ("safari", "webkit", "chrome")),
                             ("indexing", ("corespotlight", "photoanalysis", "mediaanalysis", "assetsd")),
                             ("desktop", ("capture", "screen", "replay", "remote", "windowserver"))):
            if any(pattern in process.lower() for pattern in names):
                group = label
                break
        kinds[group] = max(usage, kinds.get(group, 0))
    return {"otherCpu": round(other, 1), "peakProcess": high, "overlap": blockers, "peakByCategory": kinds}


def overloaded(evidence):
    return any(s["overlap"] or s["peakProcess"] > 90 or s["otherCpu"] > 15 * evidence["cpus"]
               for s in evidence["samples"])


def wait_for_idle(evidence):
    """Avoid launching while an indexing burst is still in progress."""
    # Leave headroom for launch. The active rejection thresholds remain
    # independent, including when an indexer starts after this check.
    history = evidence["before"] = []
    consecutive = 0
    for attempt in range(46):
        if attempt:
            time.sleep(2)
        sample = observe(-1)
        history.append(sample)
        if sample["overlap"]:
            sys.exit("Engine overlap before launch")
        if sample["peakProcess"] > 60 or sample["otherCpu"] > 9 * evidence["cpus"]:
            consecutive = 0
            continue
        consecutive += 1
        if consecutive == 4:
            return
    sys.exit("No quiet launch interval within 90 seconds")


def run_player(folder, cmd, evidence):
    wait_for_idle(evidence)
    evidence["start"] = time.time()
    began = time.monotonic()
    with (folder / "startup.log").open("w") as output, \
            isolation.process(cmd, cwd=APP.parent, stdout=output, stderr=subprocess.STDOUT) as proc:
        try:
            while proc.poll() is None:
                if time.monotonic() - began > 65:
                    raise TimeoutError("Player did not finish")
                try:
                    proc.wait(timeout=2)
                except subprocess.TimeoutExpired:
                    sample = observe(proc.pid)
                    sample["elapsedSec"] = round(time.monotonic() - began, 3)
                    evidence["samples"].append(sample)
        finally:
            if proc.poll() is None:
                proc.terminate()
                try:
                    proc.wait(timeout=8)
                except subprocess.TimeoutExpired:
                    proc.kill()
                    proc.wait()
            evidence["exit"] = proc.returncode


def collect_raw(folder, evidence, river=False):
    """Archive even incomplete and rejected runs, never a previous player's CSV."""
    for name in (("river.csv", "river-replay.csv") if river else RAW_FILES):
        source = (OUTPUT.parent if river else OUTPUT) / name
        if source.is_file() and source.stat().st_mtime >= evidence["start"]:
            shutil.copyfile(source, folder / name)
            evidence["rawFiles"].append(name)


def read_result(folder, evidence, count, groups, targets, mode):
    if overloaded(evidence):
        raise RuntimeError("Retire trial due to background load or overlap")
    log = (folder / "player.log").read_text(errors="replace")
    if evidence["exit"] or "CROSSING FINISHED" not in log or "Exception" in log or "Shader error" in log:
        raise RuntimeError(f"Failed player. Inspect {folder / 'player.log'}")
    if not evidence["samples"]:
        raise RuntimeError("No background load samples")
    if len(evidence["rawFiles"]) != len(RAW_FILES):
        raise ValueError("Missing or stale timing files")
    report = evaluate(folder)
    report["features"] = dict(hdrPresentation=feature_evidence.display(log, scope="window", measured=True))
    if int(report["individuals"]) != count or int(report["cohorts"]) != groups or report["mode"] != mode:
        raise ValueError("Player settings mismatch")
    if (report["distinct"] == "True") != (targets == "distinct"):
        raise ValueError("Goal distribution mismatch")
    if report["width"] != "2560" or report["height"] != "1440":
        raise RuntimeError(f"Unexpected framebuffer {report['width']} x {report['height']}")
    return report


def batch_check(label):
    """A batch can be blocked before any player-specific folder exists."""
    try:
        isolation.check(label)
    except (Exception, SystemExit, KeyboardInterrupt) as error:
        RESULTS.mkdir(parents=True, exist_ok=True)
        stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
        log = RESULTS / f"{stamp}-{label}.log"
        log.write_text(f"{type(error).__name__}: {error}\n")
        print(f"Isolation check failed. Inspect {log}", file=sys.stderr, flush=True)
        raise


RIVER_FLAGS = {
    "planar": [], "sky": ["-river-no-mirror"],
    "unprimed": ["-river-skip-warmup"],
    "lit": ["-river-lit"], "lit-base": ["-river-lit", "-river-lit-base"],
    **{f"bay-{style}": [f"-bay-{style}"] for style in ("original", "dry", "wet")},
    "bay-decal": ["-bay-wet"], "bay-runoff": ["-bay-runoff"],
}


def read_river(folder, evidence, view, treatment):
    if overloaded(evidence):
        raise RuntimeError("Retire trial due to background load or overlap")
    text = (folder / "player.log").read_text(errors="replace")
    if (evidence["exit"] or any(issue in text for issue in
                                ("Exception", "Shader error", "Error:", "stripped from the build")) or
            any("unavailable" in line and not line.startswith(feature_evidence.HDR_PREFIX)
                for line in text.splitlines())):
        raise RuntimeError(f"River player failed. Inspect {folder / 'player.log'}")
    if not evidence["samples"] or evidence["rawFiles"] != ["river.csv", "river-replay.csv"]:
        raise RuntimeError("Missing background evidence or timing data")
    comparison = treatment.startswith("bay-")
    planar = comparison or treatment in ("planar", "unprimed")
    control = f"RIVER CONTROL lit={treatment.startswith('lit')} SSR={treatment == 'lit'} planar={planar}"
    if comparison:
        stain = treatment == "bay-runoff"
        uses_pass = treatment in ("bay-decal", "bay-runoff")
        surface = "Wet" if uses_pass else treatment[4:].capitalize()
        if f"BAY TRIAL {surface} runoff={stain} pass={uses_pass} " not in text:
            raise RuntimeError("Incorrect two-bay review treatment")
    profile = f"RIVER PROFILE low={view == 'low'} size=2560x1440 frames=696"
    if control not in text or text.count(profile) != 2:
        raise RuntimeError("Incorrect water treatment, resolution or camera")
    for cycle in range(2):
        if f"{profile} incident=211 caught=24 diverted=36 pass={cycle} prime={treatment != 'unprimed'}" not in text:
            raise RuntimeError("Unmatched incident state")
    report = dict(view=view, treatment=treatment, frames=696, incident=211, status="valid")
    report["features"] = dict(hdrPresentation=feature_evidence.display(text, scope="window", measured=True))
    initial = values(folder / "river.csv")
    replay = values(folder / "river-replay.csv")
    report.update(river_cycle(initial))
    report["replay"] = river_cycle(replay, after=max(frame_clock(r["stamp"]) for r in initial))
    if report["cpuHz"] != report["replay"]["cpuHz"]:
        raise ValueError("River clock frequency changed across passes")
    return report


def river_cycle(rows, *, after=0):
    if (len(rows) != 696 or int(rows[0]["tick"]) != 146 or int(rows[-1]["tick"]) != 494 or
            any(int(row["sample"]) != i or int(row["tick"]) != 146 + (i + 1)//2 for i, row in enumerate(rows))):
        raise RuntimeError("Unmatched simulation sample sequence")
    if any(not float(row["deltaMs"]) > 0 for row in rows):
        raise ValueError("Nonpositive wall interval")
    report = {}
    report["wallMs"] = summary(float(row["deltaMs"]) for row in rows)
    report["above33"] = [int(row["sample"]) for row in rows if float(row["deltaMs"]) > 1000/30]
    report["breakMaxMs"] = max(float(row["deltaMs"]) for row in rows if 126 <= int(row["sample"]) <= 135)
    report["contactMaxMs"] = max(float(row["deltaMs"]) for row in rows if 159 <= int(row["sample"]) <= 194)
    # Delayed timings describe the full pass, never an individual impact.
    rates = {frame_clock(row["cpuHz"]) for row in rows}
    if len(rates) != 1:
        raise ValueError("River clock frequency changed within a pass")
    frequency, = rates
    stats, totals, evidence, _ = native_timings(rows, frequency, ("cpuMs", "gpuMs", "renderMs"), after)
    report.update(stats, cpuHz=frequency, gpuEvidence=evidence)
    report.update({key+"Count": count for key, count in totals.items()})
    return report


def launch(folder, args, count, groups, targets, mode):
    folder.mkdir(parents=True)
    print(datetime.now(timezone.utc).isoformat(), folder.name, flush=True)
    cmd = [str(PLAYER), "-screen-fullscreen", "0", "-screen-width", "2560", "-screen-height", "1440",
           "-logFile", str(folder / "player.log")]
    river = count is None
    if river:
        cmd.extend(["-crossing-river-profile", *RIVER_FLAGS[mode]])
        if targets == "low":
            cmd.append("-low")
    else:
        cmd.extend(["-crossing-scale", str(count), str(groups), targets, mode])
    evidence = dict(cpus=os.cpu_count(), samples=[], rawFiles=[], exit=None, exitChecked=False)
    evidence["source"] = (str(SOURCE_APP.relative_to(ROOT)) if ROOT in SOURCE_APP.parents
                          else "Temporary Rib 02 evaluation project")
    evidence["player"] = str(cmd[0])
    try:
        isolation.check("crossing-begin")
        binary, metadata = player_native.verify_player(APP / "Contents")
        for path, key in ((binary, "sha256"), (metadata, "metadataSha256")):
            with path.open("rb") as stream:
                evidence[key] = hashlib.file_digest(stream, "sha256").hexdigest()
        evidence["backend"] = "IL2CPP"
        try:
            run_player(folder, cmd, evidence)
        finally:
            try:
                isolation.check("crossing-exit")
                evidence["exitChecked"] = True
            finally:
                if "start" in evidence:
                    collect_raw(folder, evidence, river)
        report = (read_river(folder, evidence, targets, mode) if river else
                  read_result(folder, evidence, count, groups, targets, mode))
        evidence["status"] = report["status"]
    except (Exception, SystemExit, KeyboardInterrupt) as error:
        # isolation.check uses SystemExit when an editor or launcher remains.
        status = "contaminated" if overloaded(evidence) or isinstance(error, SystemExit) else "failed"
        reason = f"{type(error).__name__}: {error}"
        evidence.update(status=status, reason=reason)
        (folder / "retired.txt").write_text(reason + "\n")
        print(f"Retired ({status}) {folder}: {reason}", file=sys.stderr, flush=True)
        raise
    finally:
        (folder / "isolation.json").write_text(json.dumps(evidence, indent=2) + "\n")
    (folder / "result.json").write_text(json.dumps(report, indent=2) + "\n")
    print(json.dumps(report), flush=True)
    return report


def main():
    global APP, PLAYER, OUTPUT, RESULTS, SOURCE_APP
    if not os.environ.get("MERIDIAN_OWNER"):
        sys.exit("Run through benchmark/run-comparison.sh --crossing")
    isolation.owned("measure")
    parser = argparse.ArgumentParser()
    task = parser.add_mutually_exclusive_group(required=True)
    task.add_argument("--counts", type=int, nargs="+")
    task.add_argument("--river", choices=RIVER_FLAGS, nargs="+")
    parser.add_argument("--views", choices=["command", "low"], nargs="+", default=["low", "command"])
    parser.add_argument("--layouts", nargs="+", choices=["shared", "split", "unique"], default=["shared", "split", "unique"])
    parser.add_argument("--modes", nargs="+", choices=["quality", "performance"], default=["quality"])
    parser.add_argument("--repeats", type=int, default=1)
    parser.add_argument("--load-retries", type=int, choices=range(5), default=0)
    args = parser.parse_args()
    if args.river and any(value.startswith("bay-") for value in args.river):
        if not all(value.startswith("bay-") for value in args.river):
            sys.exit("Run the Rib 02 study and regular river comparisons separately")
        if not Path(__file__).with_name("bay_project.py").is_file():
            sys.exit("This optional comparison needs the separate bay study assets.")
        import bay_project
        configured = (bay_project.project() / "Builds/pass.txt").read_text().strip() == "1"
        if any((value in ("bay-decal", "bay-runoff")) != configured for value in args.river):
            sys.exit("Wrong evaluation renderer configuration")
        SOURCE_APP = bay_project.project() / "Builds/Stage/The Crossing.app"
    if not all(144 <= n <= 300000 for n in args.counts or []) or not 1 <= args.repeats <= 8:
        sys.exit("Invalid count or repeat number")
    batch_check("crossing-preflight")
    # The synced Documents tree can start indexing each new log while the
    # player is drawing. Run a verified local copy and archive only after exit.
    # Do not pause the user's sync services or change the exclusion thresholds.
    with tempfile.TemporaryDirectory(prefix="crossing-", suffix=".noindex") as tmp:
        APP = Path(tmp) / SOURCE_APP.name
        PLAYER = APP / "Contents/MacOS/The Crossing"
        OUTPUT = APP.parent / "Logs/Scale"
        RESULTS = Path(tmp) / "measurements"
        subprocess.run(["ditto", "--noextattr", "--norsrc", str(SOURCE_APP), str(APP)], check=True)
        subprocess.run(["codesign", "--verify", "--strict", "--deep", str(APP)], check=True)
        try:
            run_batch(args)
        finally:
            try:
                batch_check("crossing-finished")
            finally:
                if RESULTS.exists():
                    shutil.copytree(RESULTS, ARCHIVE, dirs_exist_ok=True)


def run_case(args, label, count, groups, targets, mode):
    for attempt in range(1 + args.load_retries):
        stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
        folder = RESULTS / f"{stamp}-{label}"
        try:
            return launch(folder, args, count, groups, targets, mode)
        except RuntimeError:
            record = json.loads((folder / "isolation.json").read_text())
            # Do not replace slow measurements, failures or engine overlaps.
            if (record["status"] != "contaminated" or not record["exitChecked"] or record["exit"] != 0
                    or any(sample["overlap"] for sample in record["samples"])
                    or attempt >= args.load_retries):
                raise
            batch_check("crossing-repeat-after-load")


def run_batch(args):
    if args.river:
        for i in range(args.repeats):
            order = args.river if i % 2 == 0 else list(reversed(args.river))
            for view in args.views:
                for treatment in order:
                    run_case(args, f"river-{view}-{treatment}", None, None, view, treatment)
        return
    for count in args.counts:
        matrix = [(layout, mode) for mode in args.modes for layout in args.layouts]
        for i in range(args.repeats):
            offset = i % len(matrix)
            for layout, mode in matrix[offset:] + matrix[:offset]:
                groups = 1 if layout == "shared" else ceil(count / SQUAD_SIZE)
                targets = "distinct" if layout == "unique" else "shared"
                run_case(args, f"{count}-{layout}-{mode}", count, groups, targets, mode)


if __name__ == "__main__":
    main()
