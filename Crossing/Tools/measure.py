"""Serial launch and validation for the interactive Crossing build on macOS."""
import argparse
import csv
import hashlib
import player_native
from workspace import input_path, require, sha
import feature_evidence
import json
import os
import shutil
import statistics
import subprocess
import sys
import tempfile
import time
from bisect import bisect_left, bisect_right
from collections import deque
from datetime import datetime, timezone
from heapq import merge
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

# Independent acceptance limits. The drill tickHz field is diagnostic and
# cannot change the real-time requirement for Duel.Rate.
SECOND = 1_000_000_000  # nanoseconds on one aligned monotonic clock
MINUTE = 60 * SECOND
TICKS_PER_SECOND = 30
RESPONSE_SAMPLES = 50
RESPONSE_NS = SECOND // 10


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


def _status(*states):
    return "failed" if "failed" in states else "open" if "open" in states else "passed"


def _bound(value, limit, error):
    """An inclusive ceiling. Keep a boundary obscured by clock error open."""
    return "failed" if value - error > limit else "open" if value + error > limit else "passed"


def _timestamp(value):
    if type(value) is not int or value < 0:
        raise ValueError("Expected monotonic integer nanoseconds")
    return value


def _progress(stamps, start, end, rates, phase):
    """Exact signed progress before and after every jump, in units of 1/SECOND.

    E(t) = delivered(t) - expected(t). The largest local deficit is the
    maximum of E(s) - E(t) for s <= t - one second. After one second each
    earlier extremum folds into a running min/max. At exactly a second use
    the same side of both endpoints, including at a batch or rate change.
    Linear scan, bounded history. A burst cannot bank credit for a later dip.
    """
    def points():
        return merge(stamps, (t for t, _ in rates), range(start, end, MINUTE), (end,))

    # Sliding one-second intervals can attain extrema when *either* end
    # touches a jump. Longer intervals also include both independent edges.
    times = merge(points(), (t + SECOND for t in points() if t + SECOND <= end),
                  (t - SECOND for t in points() if t - SECOND >= start))
    pending = deque()
    low = high = None
    seen = segment = 0
    expected = round(phase * SECOND)
    origin = start
    lead = lag = local_lead = local_lag = 0
    minute = []
    last = None
    for t in times:
        if t == last:
            continue
        last = t
        expected += (t - origin) * rates[segment][1]
        origin = t
        if segment + 1 < len(rates) and t == rates[segment + 1][0]:
            segment += 1
        before = seen * SECOND - expected
        if t != start and (t == end or (t-start) % MINUTE == 0):
            minute.append(expected / SECOND)
        while seen < len(stamps) and stamps[seen] == t:
            seen += 1
        after = seen * SECOND - expected
        lead, lag = max(lead, after), max(lag, -before)
        while pending and pending[0][0] < t - SECOND:
            _, left, right = pending.popleft()
            low = left if low is None else min(low, left)
            high = right if high is None else max(high, right)
        if low is not None:
            local_lead = max(local_lead, after - low)
            local_lag = max(local_lag, high - before)
        if pending and pending[0][0] == t - SECOND:
            _, left, right = pending[0]
            local_lead = max(local_lead, before - left, after - right)
            local_lag = max(local_lag, left - before, right - after)
        pending.append((t, before, after))
    terminal_peak = max(high or 0, pending[0][1] if pending[0][0] == end-SECOND else 0)
    return dict(peakLead=lead / SECOND, peakLag=lag / SECOND, localLead=local_lead / SECOND,
                localLag=local_lag / SECOND, endingError=after / SECOND,
                peakDebt=max(lag, local_lag) / SECOND,
                endingDebt=max(0, terminal_peak - after, -after) / SECOND), minute


def _cadence(stamps, start, end, rates, calibration, *, commits=False, one_x=True):
    """Half-open event windows. Gap attribution is by end, without discarding either boundary."""
    if not start < end or any(not start <= _timestamp(t) <= end for t in stamps) or any(
            a > b for a, b in zip(stamps, stamps[1:])):
        raise ValueError("Reversed or out-of-window timestamp")
    if stamps and stamps[-1] == end:
        stamps = stamps[:bisect_left(stamps, end)]
    phase = calibration["phaseTicks"] if commits else 0
    progress, cumulative = _progress(stamps, start, end, rates, phase)
    hz = max(rate for _, rate in rates)
    error = 2 * calibration["clockErrorNs"]
    states = ["passed" if end-start >= SECOND else "open"]
    if commits:
        states.extend((_bound(max(progress["peakLead"], progress["localLead"]),
                              calibration["leadTicks"], hz*error/SECOND),
                       _bound(max(progress["peakLag"], progress["localLag"]),
                              calibration["lagTicks"], hz*error/SECOND)))
    elif one_x:
        allowance = 1 + hz * calibration["refreshJitterNs"] / SECOND
        states.append(_bound(progress["localLag"], allowance, hz*error/SECOND))

    def window(a, b, expected):
        count = bisect_left(stamps, b) - bisect_left(stamps, a)
        if not commits and one_x:
            needed = (b - a) * hz // SECOND
            # A stamp near an internal boundary can belong to either side.
            e = calibration["clockErrorNs"]
            minimum = bisect_left(stamps, b-e) - bisect_left(stamps, a+e)
            maximum = bisect_left(stamps, b+e) - bisect_left(stamps, a-e)
            states.append("failed" if maximum < needed else "open" if minimum < needed else "passed")
        return dict(elapsedNs=b-a, count=count, expected=expected, gaps=0, late=0,
                    worstGapNs=0, certainLate=0, possibleLate=0)

    total = window(start, end, cumulative[-1] - phase)
    minutes = []
    prior = phase
    for a, expected in zip(range(start, end, MINUTE), cumulative, strict=True):
        minutes.append(window(a, min(a+MINUTE, end), expected-prior))
        prior = expected
    previous = start
    for i in range(len(stamps)+1):
        t = stamps[i] if i < len(stamps) else end
        gap = t - previous
        previous = t
        if i == 0 and not gap:
            continue
        minute = minutes[min((t - start)//MINUTE, len(minutes)-1)]
        for record in (total, minute):
            record["gaps"] += 1
            record["worstGapNs"] = max(record["worstGapNs"], gap)
            record["late"] += 2*gap*hz > 3*SECOND
            record["certainLate"] += 2*(gap-error)*hz > 3*SECOND
            record["possibleLate"] += 2*(gap+error)*hz > 3*SECOND
    for record in (total, *minutes):
        certain, possible = record.pop("certainLate"), record.pop("possibleLate")
        if one_x:
            states.extend((_bound(record["worstGapNs"], SECOND//10, error),
                           "failed" if certain*100 > record["gaps"] else
                           "open" if possible*100 > record["gaps"] else "passed"))
        else:
            record["late"] = None
    if not one_x and not commits:
        states.append("open")
    return dict(status=_status(*states), total=total, minutes=minutes, progress=progress,
                pacingScored=one_x)


def _response_stats(samples, error):
    # An unresolved one-second attempt remains in the percentile denominator.
    n = len(samples)
    ordered = sorted(value for value in samples if value is not None)
    def rank(percent):
        return ordered[(percent*n+99)//100 - 1] if n and n == len(ordered) else None
    def ms(value):
        return value / 1_000_000 if value is not None and isfinite(value) else None
    p95 = rank(95)
    state = ("open" if n < RESPONSE_SAMPLES or p95 is None else
             "failed" if p95-error >= RESPONSE_NS else
             "open" if p95+error >= RESPONSE_NS else "passed")
    return dict(status=state, count=n, incomplete=n-len(ordered), unresolved=sum(not isfinite(x) for x in ordered),
                p95Ms=ms(p95), p99Ms=ms(rank(99)), worstMs=ms(rank(100)))


def _binding(row, plan):
    """Seat, actor lifetime and visible world at the original input."""
    seat, actor, generation, world = (row[k] for k in ("seat", "actor", "generation", "visibleGeneration"))
    untargeted = row["action"] in plan.get("untargeted", ())
    # RidgeWatch.All selects privileged local observation for these controls.
    minimum = -1 if untargeted and plan["mode"] == "Watch" else 0
    if type(seat) is not int or not minimum <= seat < plan["seats"] or type(world) is not int or world < 0:
        raise ValueError("Invalid input seat or visible generation")
    if untargeted:
        if actor is not None or generation is not None:
            raise ValueError("Unexpected actor for untargeted input")
    # RidgeCapacity.LastId leaves room for the next signed Int32 issuer cursor.
    # This trace has no issuer count. Even a single stream must advance by one.
    elif (type(actor) is not int or not 0 < actor < 2**31 - 1 or
          type(generation) is not int or generation <= 0):
        raise ValueError("Missing actor lifetime for targeted input")
    return seat, actor, generation, world


def _responses(plan, attempts, presented, start, end, error):
    """The attempt ledger is independent of display confirmations and includes deferrals."""
    actions = plan.get("actions")
    phases = plan.get("conditions")
    if not actions or not phases or attempts is None or presented is None:
        return dict(status="open", reason="Missing planned actions, conditions, input or display")
    binding = {"seat", "actor", "generation", "visibleGeneration"}
    required = binding | {"sequence", "action", "inputNs", "loggedNs", "dispatchNs", "executionNs", "ackFrame"}
    if any(not required <= row.keys() for row in attempts):
        return dict(status="open", reason="Incomplete input and execution trace")
    samples = {a: {c: [] for c in ("quiet", "busy")} for a in actions}
    execution = {a: {c: [] for c in samples[a]} for a in actions}
    if any(v not in ("execute", "refuse") for v in actions.values()):
        raise ValueError("Invalid response expectation")
    cursor = start
    for a, b, condition in phases:
        if _timestamp(a) != cursor or not a < _timestamp(b) <= end or condition not in ("quiet", "busy"):
            raise ValueError("Missing or overlapping input load condition")
        cursor = b
    if cursor != end:
        raise ValueError("Partial input condition coverage")
    visible = {}
    failures = []
    for frame, row in presented.items():
        for change in row.get("visible", ()):
            sequence = change["sequence"]
            if type(sequence) is not int:
                raise ValueError("Invalid visible sequence")
            if not binding <= change.keys():
                return dict(status="open", reason="Missing visible input binding")
            visible.setdefault(sequence, []).append((frame, row["displayNs"], change))
    states = []
    if len(attempts) != plan.get("attemptCount"):
        states.append("open")
    last, phase, identifiers = start, 0, set()
    for row in attempts:
        sequence, action = row["sequence"], row["action"]
        if type(sequence) is not int or sequence in identifiers or action not in actions:
            raise ValueError("Unknown action or duplicate attempt")
        origin = _binding(row, plan)
        identifiers.add(sequence)
        t = _timestamp(row["inputNs"])
        dispatch = row["dispatchNs"]
        log = _timestamp(row["loggedNs"])
        if not last <= t < end or not t <= log <= end or (dispatch is not None and
                not log <= _timestamp(dispatch) <= end):
            raise ValueError("Unordered or retroactively logged input")
        last = t
        while t >= phases[phase][1]:
            phase += 1
        a, b, condition = phases[phase]
        if t-error < a or t+error >= b:
            states.append("open")
        target = actions[action]
        executions = row["executionNs"]
        if not isinstance(executions, list) or any(dispatch is None or not dispatch <= _timestamp(x) <= end
                                                   for x in executions):
            raise ValueError("Invalid execution clock")
        if row.get("lost") or len(executions) > int(target == "execute"):
            failures.append(sequence)
        if not executions and target == "execute":
            if end - t >= SECOND:
                failures.append(sequence)
            else:
                states.append("open")
        if executions:
            execution[action][condition].append(executions[0] - t)
        latency = float("inf")
        result, first_stamp = None, None
        acceptable = {"accepted", "executed"} if target == "execute" else {"refused"}
        for frame, stamp, change in visible.pop(sequence, ()):
            if (change["action"] != action or _binding(change, plan) != origin
                    or stamp < t or change.get("frame", frame) != frame):
                failures.append(sequence)
                continue
            current = change["result"]
            if current == "pending" and result is None:
                continue
            changed = _timestamp(change["visibleNs"])
            # A persistent confirmation can carry its original change time or
            # the current display time. Only acceptance can progress to execution.
            if (dispatch is None or stamp < dispatch or current not in acceptable
                    or (current == "executed" and (not executions or stamp+error < executions[0]))
                    or (abs(changed - stamp) > error and not (current == result and changed == first_stamp))
                    or (result is not None and current != result and (result, current) != ("accepted", "executed"))):
                failures.append(sequence)
                continue
            if result is None:
                if type(row["ackFrame"]) is not int or frame != row["ackFrame"]:
                    failures.append(sequence)
                delay = max(changed, stamp) - t
                if delay < SECOND:
                    latency = delay
            if current != result:
                result, first_stamp = current, changed
        if result is None:
            if end-t >= SECOND:
                failures.append(sequence)
            else:
                latency = None  # Observation ended before the one-second deadline.
                states.append("open")
        samples[action][condition].append(latency)
    groups = {}
    for action, conditions in samples.items():
        groups[action] = {}
        for condition, values in conditions.items():
            stats = _response_stats(values, error)
            executed = execution[action][condition]
            stats["executionMs"] = summary(t / 1_000_000 for t in executed) if executed else None
            groups[action][condition] = stats
            states.append(stats["status"])
    if failures or visible:
        states.append("failed")
    return dict(status=_status(*states), actions=groups, invalid=sorted(set(failures)), unexpected=list(visible))


def _frames(rows, stamp, start, end, calibration, fps, one_x, *, renders=None):
    retained = {}
    excluded = 0
    states = []
    ages = []
    for row in rows:
        if stamp not in row or "frame" not in row:
            return None, dict(status="open", reason="Missing distinct frame identity or clock")
        frame = row["frame"]
        t = _timestamp(row[stamp])
        if t == end:
            continue  # First event of the next window.
        if type(frame) is not int or frame < 0:
            raise ValueError("Invalid frame identity")
        if row.get("generated") is True or row.get("repeated") is True:
            excluded += 1
            continue
        if frame in retained or row.get("complete") is False or row.get("fogCurrent") is False:
            states.append("failed")
            excluded += 1
            continue
        if any(row.get(key) is not required for key, required in (
                ("complete", True), ("fogCurrent", True), ("generated", False), ("repeated", False))):
            return None, dict(status="open", reason="Unverified frame provenance")
        if renders is not None and (frame not in renders or renders[frame]["renderNs"] > t):
            states.append("failed")
        if row.get("publicationNs") is not None:
            age = t - _timestamp(row["publicationNs"])
            if age < 0:
                raise ValueError("Publication after frame")
            ages.append(age)
        retained[frame] = row
    stats = _cadence([r[stamp] for r in retained.values()], start, end, [(start, fps)], calibration, one_x=one_x)
    stats.update(excluded=excluded, publicationSamples=len(ages),
                 publicationCoverage="open" if not ages else "complete" if len(ages) == len(retained) else "partial",
                 oldestPublicationMs=max(ages)/1_000_000 if ages else None,
                 status=_status(stats["status"], *states))
    return retained, stats


def verify_timing(plan, evidence):
    """Check one frozen run in aligned monotonic ns. No sampling or player launch.

    Bind plan and observation to the same predeclared run, machine, build,
    mode, load, seats, display, scope, interval and speed history. Only commitNs, completed renderNs and
    device displayNs are timing witnesses. The polls, Unity Update, GPU
    samples and presentCalledStamp read below cannot substitute for them.
    A timing verdict alone proves no workload, installation or release.
    """
    def missing(reason):
        return dict(status="open", reason=reason)

    identity = ("run", "device", "build", "mode", "load", "seats", "display")
    fields = identity + ("scope", "startNs", "endNs", "firstTick", "speeds")
    if plan is not None:
        changed = [k for k in fields if k in plan and k in evidence and
                   json.dumps(plan[k], sort_keys=True) != json.dumps(evidence[k], sort_keys=True)]
        if changed:
            return dict(status="failed", reason="Changed timing scope", changed=changed)
    if (plan is None or not all(plan.get(k) for k in identity)
            or not all(k in plan and k in evidence for k in fields)):
        # The ordinary CSV benchmark measures Update, presentation calls
        # and software orders. These are intentionally weaker witnesses.
        observed = {k: evidence[k] for k in ("frameBasis", "probeBasis", "elapsedSec",
                                            "sampledTicks", "elapsedTicks") if k in evidence}
        if "presentCallMs" in evidence:
            observed["presentationCalls"] = evidence["presentCallMs"]["updateMatches"]
        if type(evidence.get("frames")) is int:
            observed["updates"] = evidence["frames"]
        return dict(status="open", reason="Unbound timing scope",
                    observed=observed,
                    authority=missing("No independent contiguous authority clock"),
                    render=missing("No completed render timeline"),
                    present=missing("No physical presentation timeline"),
                    input=missing("No predeclared device response coverage"))
    start, end = _timestamp(plan["startNs"]), _timestamp(plan["endNs"])
    if not start < end or plan["scope"] not in ("ordinary", "scale"):
        raise ValueError("Invalid scoring window or scope")
    cal = plan.get("calibration")
    if (not cal or not cal.get("control") or cal.get("stable") is not True or cal.get("aligned") is not True
            or not {"frozenNs", "clockErrorNs", "refreshJitterNs", "phaseTicks", "leadTicks",
                    "lagTicks", "batchTicks", "refreshHz"} <= cal.keys()):
        return missing("Absent or unstable clock calibration")
    if _timestamp(cal["frozenNs"]) >= start:
        raise ValueError("Calibration must precede scoring")
    if any(type(cal.get(k)) not in (int, float) or not isfinite(cal[k]) or cal[k] < 0
           for k in ("refreshHz", "phaseTicks", "leadTicks", "lagTicks", "batchTicks")):
        raise ValueError("Invalid matched-control limits")
    if not cal["refreshHz"] or cal["phaseTicks"] >= 1 or type(cal["batchTicks"]) is not int:
        raise ValueError("Invalid display, tick phase or batch")
    error = _timestamp(cal["clockErrorNs"])
    jitter = _timestamp(cal["refreshJitterNs"])
    rates, previous = [], -1
    for stamp, tenths in plan["speeds"]:
        if not previous < _timestamp(stamp) < end or type(tenths) is not int or not 10 <= tenths <= 80:
            raise ValueError("Invalid speed transition")
        rates.append((stamp, TICKS_PER_SECOND * tenths // 10))
        previous = stamp
    if not rates or rates[0][0] != start:
        raise ValueError("Unobserved starting speed")
    hz = max(rate for _, rate in rates)
    if max(cal["leadTicks"], cal["lagTicks"]) > 1 + cal["batchTicks"] + hz*(2*error+jitter)/SECOND:
        raise ValueError("Tick limits exceed the fixed control allowance")
    if max(cal["leadTicks"], cal["lagTicks"]) >= min(r for _, r in rates) or (
            2*error+jitter)*cal["refreshHz"] >= SECOND:
        return missing("Clock uncertainty spans a full refresh or a scored second")
    one_x = all(rate == TICKS_PER_SECOND for _, rate in rates)
    fps = 60 if plan["scope"] == "scale" else 30
    ticks = missing("No independent contiguous authority clock")
    commits = evidence.get("commits")
    if (commits is not None and evidence.get("authorityClock") == "monotonic-commit"
            and all("commitNs" in row and "tick" in row for row in commits)):
        first = plan["firstTick"]
        if type(first) is not int or first < 0 or any(type(row["tick"]) is not int or
                row["tick"] != first+i for i, row in enumerate(commits)):
            raise ValueError("Skipped or repeated committed tick")
        ticks = _cadence([row["commitNs"] for row in commits], start, end, rates, cal, commits=True, one_x=one_x)
    renders = displayed = None
    render = missing("No completed render timeline")
    if evidence.get("renders") is not None:
        renders, render = _frames(evidence["renders"], "renderNs", start, end, cal, fps, one_x)
    present = missing("No physical presentation timeline")
    if evidence.get("displayClock") == "device" and evidence.get("presents") is not None:
        displayed, present = _frames(evidence["presents"], "displayNs", start, end, cal, fps, one_x, renders=renders)
    responses = missing("No physical input or independent load verification")
    if evidence.get("physicalInput") is True and evidence.get("conditions") == plan.get("conditions"):
        responses = _responses(plan, evidence.get("attempts"), displayed, start, end, 2*error)
    states = [ticks["status"], responses["status"], present["status"]]
    if plan["scope"] == "scale":
        states.append(render["status"])
    if not one_x:
        states.append("open")  # Clock at the chosen speed, never qualification at 1x.
    return dict(status=_status(*states), authority=ticks, render=render, present=present, input=responses)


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
        evidence["timingClaims"] = verify_timing(None, report)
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


def bay_project():
    """Read the study's data locator. Never import code from an optional study."""
    game = ROOT / "Crossing"

    def read(folder, key):
        path = input_path(folder, key)
        info = path.stat()
        require(info.st_uid == os.getuid() and 0 < info.st_size <= 4096, "Invalid review marker")
        return path.read_bytes()

    raw = read(game, "Logs/bay-project.txt")
    project = Path(os.fsdecode(raw))
    temp = Path(tempfile.gettempdir()).resolve()
    require(project.parent == temp and project.name.startswith("BayReview-")
            and project.name.endswith(".noindex") and os.fsencode(project) == raw
            and project.resolve(strict=True) == project and project.is_dir(),
            "Invalid temporary review location")
    owner = project.stat()
    require(owner.st_uid == os.getuid() and not owner.st_mode & 0o077
            and read(project, "BayReviewOnly.txt") == os.fsencode(game), "Wrong review owner")
    return project


def bay_stage(treatments):
    project = bay_project()
    mode = input_path(project, "Builds/pass.txt")
    require(mode.stat().st_size == 2 and mode.stat().st_uid == os.getuid(), "Invalid review pass")
    marker = mode.read_bytes()
    require(treatments and marker in (b"0\n", b"1\n")
            and all(name in RIVER_FLAGS and name.startswith("bay-")
                    and (name in ("bay-decal", "bay-runoff")) == (marker == b"1\n") for name in treatments),
            "Wrong evaluation renderer configuration")
    stage = project / "Builds/Stage/The Crossing.app"
    return stage, signed_inputs(stage)


def signed_inputs(app):
    # Bind the signed executable and its resource envelope across the copy.
    # codesign --deep and the native backend verifier are still mandatory.
    binary = input_path(app, "Contents/MacOS/The Crossing")
    resources = input_path(app, "Contents/_CodeSignature/CodeResources")
    require(os.access(binary, os.X_OK) and all(f.stat().st_uid == os.getuid() and f.stat().st_size
                                             for f in (binary, resources)), "Invalid signed review inputs")
    return sha(binary), sha(resources)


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
    SOURCE_APP = ROOT / "Crossing/Builds/Stage/The Crossing.app"
    review = None
    if args.river and any(value.startswith("bay-") for value in args.river):
        SOURCE_APP, review = bay_stage(args.river)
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
        if review is not None:
            require((SOURCE_APP, review) == bay_stage(args.river) and signed_inputs(APP) == review,
                    "Changed review inputs during copy")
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
