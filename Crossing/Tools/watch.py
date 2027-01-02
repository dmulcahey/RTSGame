"""Run offscreen Watch cycles, a stop or a pinned sequence. Use --batch PLAN for independent sequences."""
import argparse
import csv
from dataclasses import dataclass
import hashlib
import json
from math import hypot, isclose, isfinite
import os
from pathlib import Path
import re
import stat
import subprocess
import sys

from measure import ROOT, isolation, summary, values, verify_gpu_sample
import submissions
import toolchain
import player_native
import measure
import unity_log
import watch_graphics
import watch_defaults
import feature_evidence
import watch_experiment
import watch_stops as stops
from watch_stops import require, survey_code

PLAYER = ROOT / "Crossing/Builds/Diagnostics/The Crossing.app/Contents/MacOS/The Crossing"
HOST = ROOT / "Crossing/Builds/Host/CrossingServer"
PRESSURE_HOST = ROOT / "Crossing/Builds/PressureHost/CrossingServer"
PRESSURE_FIXTURE = ROOT / "Crossing/Tests/Fixtures/Scenarios/field-pressure/contact.rcm"


def host_binary(staged=False):
    require(type(staged) is bool, "Staged field pressure flag must be boolean")
    return PRESSURE_HOST if staged else HOST


MIN_TIMING_TICKS = 60
# Watch passes signed Int32 ticks to the player and iterates through cycle zero.
WATCH_INT_MAX = 2**31 - 1
LANDSCAPE_LENS_BYTES = 1024
# Queue admission is independent of the running player's --timeout. A
# previous view and the headroom recheck can outlast a short capture.
WATCH_QUEUE_SECONDS = 5400
TRANSITION_POLLS = 8
LOBBY_SUBMISSIONS = 30  # WatchDiagnostics renders this many lobby camera pairs after each Leave().
ACTIVITY_COLUMNS = ("movement", "combat", "economy", "directed", "sensing",
                    "actors", "minimum", "maximum", "steps", "actorTicks")
# Canonical private endpoint from RidgeWatchSeat.Counts. Unit and site
# lifetimes come from the authority, never observer or remembered rows.
POPULATION_COLUMNS = tuple((
    "opening openingMobile live mobile buildings foundations complete housed transit queued refitting reserved sensing "
    "arrivals replacements returns withdrawals casualties minimum maximum liveTicks activeMinimum activeMaximum actorTicks "
    "mobileTicks buildingTicks movementTicks combatTicks economyTicks productionTicks").split())
POPULATION_LONG = {"arrivals", "replacements", "returns", "withdrawals", "casualties"} | {
    key for key in POPULATION_COLUMNS if key.endswith("Ticks")}
MOVEMENT_COLUMNS = ("players", "legTicks", "strideMm", "arrivals", "departures", "distanceMm")


def hitches(samples):
    # A coverage gap interrupts a streak. Use raw native timestamps, never the poll tick.
    over = worst = streak = 0
    peak = None
    for stamp, ms in samples:
        if ms > 1000 / 30:
            over += 1
            streak += 1
            worst = max(worst, streak)
            if peak is None or ms > peak["cpuMs"]:
                peak = dict(stamp=stamp, cpuMs=ms)
        else:
            streak = 0
    return dict(over33ms=over, longestRun=worst, peak=peak)


ALLOCATION_FIELDS = ("producerStepBytes", "producerReportBytes", "nestedStepBytes", "nestedReportBytes")


def allocation_coverage(rows, previous=1):
    """A repeated report never owns a sample. Keep unsupported counters explicit."""
    totals = {name: 0 for name in ALLOCATION_FIELDS}
    valid = dict(totals)
    publications = 0
    for row in rows:
        tick = int(row["tick"])
        if tick > previous:
            publications += 1
        for name in ALLOCATION_FIELDS:
            raw = row.get(name)
            require(raw is not None and re.fullmatch(r"-1|[0-9]+", str(raw)), f"Invalid {name} allocation")
            value = int(raw)
            require(value < 2**63, f"Overflowed {name} allocation")
            if value >= 0:
                require(tick > previous, "Repeated Watch report counted allocations")
                valid[name] += 1
                totals[name] += value
        previous = tick
    for name in ALLOCATION_FIELDS:
        if not publications or valid[name] != publications:
            totals[name] = None
    return dict(valid=valid, totals=totals,
                attributedBytes=sum(totals.values()) if None not in totals.values() else None)


def report_age(row, count, ready):
    age = float(row["reportAgeMs"])
    require(isfinite(age) and isfinite(ready) and ready >= 0 and
            (age >= ready or (age == -1 and not count and int(row["tick"]) == 1)),
            "Invalid state age at submission")
    return age


def poll_span(group):
    """The first submission is the clock origin. Every subsequent poll owns one interval."""
    times = [float(r["wallSeconds"]) for r in group]
    ticks = [int(r["tick"]) for r in group]
    contacts = [int(r["contacts"]) for r in group]
    require(all(isfinite(t) and t >= 0 for t in times) and all(a < b for a, b in zip(times, times[1:])),
            "Invalid live submission clock")
    require(min(contacts) >= 0, "Invalid live contact count")
    advances = [b-a for a, b in zip(ticks, ticks[1:])]
    require(min(advances) >= 0, "Reversed live tick")
    published, repeated = [], []
    for count, row in zip(advances, group[1:]):
        age = report_age(row, count, float(row["readyToPollMs"]))
        if age >= 0:
            (published if count else repeated).append(age)

    def coverage(ages, eligible):
        return dict(measured=len(ages), eligiblePolls=eligible, ms=summary(ages) if ages else None)

    seconds = times[-1] - times[0]
    steps, polls = ticks[-1] - ticks[0], len(advances)
    batches = [n for n in advances if n]
    return dict(fromTick=ticks[0], throughTick=ticks[-1], ticks=steps, seconds=seconds,
                simulationTicksPerSecond=steps / seconds, intervals=polls, pollsPerSecond=polls / seconds,
                publications=len(batches), publicationsPerSecond=len(batches) / seconds,
                multiStepPublications=sum(n > 1 for n in batches), lastBatchSteps=batches[-1] if batches else None,
                publishedAge=coverage(published, len(batches)), repeatedAge=coverage(repeated, polls-len(batches)),
                actorPolls=sum(n > 0 for n in contacts), contactRows=sum(contacts))


def live_windows(group, rate, speed, *, first=TRANSITION_POLLS):
    """Assign each whole update to its starting game minute. Include the last crossing frame."""
    windows = []
    allocation_coverage(group[:first + 1])
    # Keep the last publication across minute boundaries. Count complete
    # intervals inside the steady sample only, even when a poll repeats.
    last_publication = (float(group[first]["wallSeconds"]) if 0 < first < len(group) and
                        int(group[first]["tick"]) > int(group[first-1]["tick"]) else None)
    while first < len(group) - 1:
        start = group[first]
        tick = int(start["tick"])
        minute = tick // (rate * 60) + 1
        last = first + 1
        while last < len(group) - 1 and int(group[last]["tick"]) < minute * rate * 60:
            last += 1
        rows = group[first+1:last+1]
        dt, steps = [], []
        for previous, row in zip(group[first:last], rows):
            dt.append((float(row["wallSeconds"]) - float(previous["wallSeconds"])) * 1000)
            steps.append(int(row["tick"]) - int(previous["tick"]))
        require(all(isfinite(d) and d > 0 for d in dt) and min(steps) >= 0,
                "Invalid live wall clock or reversed tick")
        elapsed = sum(dt) / 1000
        phases = {}
        for field in ("stepMs", "reportMs", "updateMs", "presentMs", "submitMs"):
            samples = [float(r[field]) for r in rows]
            phases[field] = dict(summary(samples), mean=round(sum(samples) / len(samples), 4))
        # A publication can contain several ticks. A repeated view has
        # no completed batch and must not dilute the worker distribution.
        published, gaps, ages = [], [], []
        fields = ("workerStepMs", "workerReportMs", "publishMs", "workerQueueMs", "readyToPollMs")
        for count, row in zip(steps, rows):
            times = tuple(float(row[k]) for k in fields)
            require(all(isfinite(t) and t >= 0 for t in times), "Invalid worker timing")
            age = report_age(row, count, times[4])
            if age >= 0:
                ages.append(age)
            if count:
                # Five independently formatted values at five fractional digits.
                require(times[2] > 0 and abs(times[0]+times[1]+times[3]+times[4]-times[2]) <= .0000251,
                        "Worker phases disagree with the publication interval")
                published.append(times)
                stamp = float(row["wallSeconds"])
                if last_publication is not None:
                    gaps.append(1000 * (stamp - last_publication))
                last_publication = stamp
            else:
                require(not any(times), "Repeated Watch report counted worker time")
        for i, field in enumerate(fields):
            samples = [p[i] for p in published]
            phases[field] = dict(summary(samples), mean=round(sum(samples) / len(samples), 4)) if samples else None
        windows.append(dict(minute=minute, fromTick=tick, throughTick=int(rows[-1]["tick"]),
                            allocations=allocation_coverage(rows, tick),
                            reportAgeMs=summary(ages) if ages else None, agesMeasured=len(ages),
                            seconds=elapsed, polls=len(rows), publications=len(published), pollsPerSecond=len(rows) / elapsed,
                            publicationsPerSecond=len(published) / elapsed,
                            publicationIntervalMs=summary(gaps) if gaps else None,
                            requestedX=speed / 10, achievedX=sum(steps) / (rate * elapsed),
                            pollIntervalMs=summary(dt), ticksPerPoll=summary(steps),
                            over33ms=sum(d > 1000/30 for d in dt), over100ms=sum(d > 100 for d in dt),
                            collections=int(rows[-1]["collections"]) - int(start["collections"]),
                            peakContacts=max(int(r["contacts"]) for r in rows), **phases))
        first = last
    return windows


def analyze(folder, cycles, ticks, warmup_ticks=None, *, rate, speed, frequency, functional=False, desk=None,
            allocation=None, desk_interval=False, prelude=None):
    memory = values(folder / "memory.csv")
    frames = values(folder / "frames.csv")
    if [(int(r["cycle"]), r["stage"]) for r in memory] != [
            (c, stage) for c in range(cycles + 1) for stage in ("open", "active", "idle")]:
        raise ValueError("Incomplete match lifecycle")
    if any(int(r["tick"]) != dict(open=1, active=ticks if int(r["cycle"]) else warmup_ticks or ticks,
                                  idle=0)[r["stage"]] for r in memory):
        raise ValueError("Match stopped at a different tick")
    require(rate > 0 and speed > 0, "Invalid live Watch rate")
    require(not desk_interval or functional and desk is not None and
            (cycles,ticks,warmup_ticks,speed)==(1,60,60,10), "Invalid guarded desk interval")
    require(allocation is None or functional and desk is None and cycles == 1,
            "Allocation evidence requires a separate functional lobby control")
    allocation_coverage(row for row in frames if int(row["cycle"]) == 0)
    if functional:
        require([int(row["cycle"]) for row in frames] == sorted(int(row["cycle"]) for row in frames)
                and all(0 <= int(row["cycle"]) <= cycles for row in frames), "Unexpected functional cycle")
        prior = 0
        for cycle in range(cycles + 1):
            group = [row for row in frames if int(row["cycle"]) == cycle]
            if cycle:
                allocation_coverage(group)
            positions = [int(row["tick"]) for row in group]
            require(positions and positions[0] == 1 and positions[-1] == ticks and positions == sorted(positions)
                    and all((int(row["rendered"])==int(group[0]["rendered"])+i if desk is not None or allocation is not None else
                             int(row["pollFrame"])==int(group[0]["pollFrame"])+i)
                            for i,row in enumerate(group)), f"Missing functional frame in cycle {cycle}")
            for row in group:
                require(int(row["rendered"]) > prior, f"Missing functional camera in cycle {cycle}")
                prior = int(row["rendered"])
        if allocation is not None:
            return dict(functional=True, liveCoverage=live_desk_receipt(*allocation,frames,allocation_only=True),
                        notes=["Pinned lobby terrain allocation and camera completion only. "
                               "No menu, HUD, timing, presentation or performance claim."])
        if desk is not None:
            pairs = []
            coverage = live_desk_receipt(*desk,frames,fresh=cycles==0,interval_pairs=pairs if desk_interval else None)
            if desk_interval:
                return dict(liveCoverage=coverage, deskInterval=desk_clock(desk[0], frames, pairs, rate, speed),
                            notes=["Exclusive 1× offscreen west desk. Includes opening, all viewer waits and terminal HUD readback.",
                                   "The first tick precedes the clock. Poll windows exclude final drain. No display, per-engine-frame or GPU timing."])
            return dict(functional=True, liveCoverage=coverage,
                        notes=["Live seat, real HUD and fresh AI. Preview only, no timing or performance claim."])
        return dict(functional=True, notes=["Short staged control. No timing or performance claim."])
    idle = memory[5::3]  # exclude cycle zero
    counters = {}
    for name in ("allocated", "reserved", "monoUsed"):
        points = [int(row[name]) for row in idle]
        counters[name] = dict(idleBytes=points, deltaBytes=points[-1] - points[0],
                              persistentRise=len(points) >= 3 and all(
                                  a < b for a, b in zip(points, points[1:])))
    # Frame timings arrive late. Keep frame polls separate from actual source
    # timestamps. Skip the transition period, never attribute a poll to its tick.
    results = []
    # Assign each native frame to its first poll, including the warm-up.
    latest = max((int(row["stamp"]) for row in frames if int(row["cycle"]) == 0), default=0)
    groups = {c: [r for r in frames if int(r["cycle"]) == c] for c in range(1, cycles + 1)}
    gapped = [c for c, group in groups.items()
              if any(int(row["pollFrame"]) != int(group[0]["pollFrame"]) + i for i, row in enumerate(group))]
    waits = None
    if gapped:
        # CheckedWatch holds the next poll until its camera markers prove completion.
        # A gap counts only when the log proves every waiting frame.
        try:
            waits = viewer_waits((folder / "unity.log").read_text(errors="replace"), frames, cycles, prelude=prelude)
        except (OSError, ValueError) as problem:
            raise ValueError(f"Missing or reordered poll in cycle {gapped[0]}. Timing requires consecutive Unity "
                             f"frames or proven viewer waits ({problem}). "
                             "Use --allocation-only for a separate pinned lobby control.") from problem
    for c in range(1, cycles + 1):
        group = groups[c]
        if len(group) < 12 or int(group[0]["tick"]) != 1 or int(group[-1]["tick"]) != ticks:
            raise ValueError(f"Cycle {c} lacks a full observation window")
        rendered = int(group[-1]["rendered"]) - int(group[0]["rendered"])
        if rendered < .9 * (len(group) - 1):
            raise ValueError(f"Offscreen camera missing in cycle {c}")
        # A row is sampled after camera submission. This is not a display timestamp.
        # Exclude the first costly load from the rate and report its delayed timings separately.
        span = poll_span(group)
        start = group[TRANSITION_POLLS]
        elapsed = float(group[-1]["wallSeconds"]) - float(start["wallSeconds"])
        # Keep one slot per poll. Duplicate or invalid samples reduce coverage
        # and break hitch streaks even across the transition/steady boundary.
        cpu = []
        gpu = dict(Consistent=0, Unbounded=0, Contradictory=0, Invalid=0, Missing=0, Stale=0)
        unbounded = []
        samples = {name: [] for name in ("cpuMs", "mainMs", "renderMs", "gpuMs")}
        for i, row in enumerate(group):
            stamp = int(row["stamp"])
            state = verify_gpu_sample(row, frequency)
            if stamp <= latest:
                cpu.append((stamp, 0))
                if i >= TRANSITION_POLLS:
                    gpu["Stale" if stamp else "Missing"] += 1
                continue
            latest = stamp
            ms = float(row["cpuMs"])
            cpu.append((stamp, ms if isfinite(ms) and ms > 0 else 0))
            if i >= TRANSITION_POLLS:
                gpu[state] += 1
                if state == "Unbounded":
                    unbounded.append(float(row["gpuMs"]))
                for name, data in samples.items():
                    if name == "gpuMs" and state != "Consistent":
                        continue
                    value = float(row[name])
                    if isfinite(value) and value > 0:
                        data.append(value)
        transition, steady = cpu[:TRANSITION_POLLS], cpu[TRANSITION_POLLS:]
        valid = sum(ms > 0 for _, ms in transition)
        measurements = {}
        for name, data in samples.items():
            measurements[name] = dict(valid=len(data), eligiblePolls=len(steady),
                                      timing=summary(data) if len(data) >= .9*len(steady) else None)
        measurements["gpuMs"].update(evidence=gpu, unboundedReadings=summary(unbounded) if unbounded else None)
        for name in ("draws", "triangles"):
            data = [int(row[name]) for row in group[TRANSITION_POLLS:] if int(row.get(name, -1)) > 0]
            measurements[name] = dict(valid=len(data), eligiblePolls=len(steady),
                                      count=summary(data) if len(data) >= .9*len(steady) else None)
        result = dict(cycle=c, native=measurements, rendered=rendered, windows=live_windows(group, rate, speed),
                      transitionCpuCoverage=dict(valid=valid, eligiblePolls=len(transition)),
                      transitionCpuHitches=hitches(transition) if valid >= .9*len(transition) else None,
                      cpuHitches=hitches(steady) if measurements["cpuMs"]["timing"] else None,
                      pollSpan=span, simulationRateScope="post-transition",
                      simulationTicksPerSecond=(int(group[-1]["tick"]) - int(start["tick"])) / elapsed,
                      collections=int(group[-1]["collections"]) - int(group[0]["collections"]))
        if c in gapped:
            # Unsampled wait frames break native continuity. Never bridge hitches across them.
            result.update(transitionCpuHitches=None, cpuHitches=None,
                          viewerWaits=dict(waitFrames=waits[c], polls=len(group), nativeContinuity="unavailable"))
        results.append(result)
    notes = ["Cycles with viewerWaits: poll intervals are submission intervals including proven camera "
             "readback waits. No per-frame, display or CPU hitch continuity."] if gapped else []
    return dict(cycles=results, memory=counters, notes=notes + [
        "Offscreen camera. No displayed FPS or speaker output measurement.",
        f"Cycle simulationTicksPerSecond excludes the first {TRANSITION_POLLS} polls. "
        "pollSpan covers first to last submission, with ages on intervals after the first poll. "
        "A publication can batch several ticks. Its age and worker time belong to the batch.",
        "walkerSnapshots and walkers-N.json are cumulative. Only verified cycle deltas show measured work. "
        "Production walker submissions leave camera completion unmeasured.",
        "Windows include whole frame intervals after load. presentMs is LateUpdate preparation. updateMs includes stepMs and reportMs.",
        "publishMs covers queue, step, report and ready-to-poll time for completed batches. "
        "Report age runs from worker completion through submission, including repeated frames.",
        "Managed allocation totals cover completed batches only. Producer includes inline work. "
        "Nested counts off-thread preparation bodies. Missing counters or no publications suppress totals.",
        "Native timing requires 90% fresh coverage. GPU timing also requires consistent completion bounds.",
        "Unbounded GPU readings lack a completion bound. Poll tick can differ from source tick.",
        "Persistent idle growth is a lead only. Confirm retention with snapshots."])


def digest(path):
    sha = hashlib.sha256()
    with path.open("rb") as file:
        for block in iter(lambda: file.read(1024 * 1024), b""):
            sha.update(block)
    return sha.hexdigest()


def require_pressure_fixture(sha):
    # A fixture operation can replace much more than the depot. Accept only
    # the reviewed preparation from this sealed checkout, including on readback.
    require(PRESSURE_FIXTURE.is_file() and not PRESSURE_FIXTURE.is_symlink()
            and sha == digest(PRESSURE_FIXTURE), "Expected the reviewed field-pressure contact recording")


def private_file(path):
    for item, mode in ((path.parent, stat.S_IFDIR | 0o700), (path, stat.S_IFREG | 0o600)):
        status = item.lstat()
        require(status.st_uid == os.getuid() and status.st_mode == mode,
                "Expected owner-only private storage")


def input_receipt(log, opening, board, stamp, host):
    drills = re.findall(r"^Watch drill verified tick=(\d+) checkpoints=(\d+)$", log, re.M)
    require(len(drills) == 1 and int(drills[0][0]) > 0 and int(drills[0][1]) >= 2,
            "Missing native drill before field input receipt")
    rows = re.findall(r"^Watch input verified host=([0-9a-f]{64}) id=([0-9a-f]{32}) board=([0-9A-F]{8}) stamp=([0-9A-F]{16}) "
                      r"unit=(\d+) x=(-?\d+) y=(-?\d+) accepted=(\d+) moved=(\d+) end=(\d+) "
                      r"queueMs=(\S+) acceptedMs=(\S+) movedMs=(\S+) fingerprint=([0-9A-F]{64})$", log, re.M)
    require(len(rows) == 1, "Missing or repeated field input receipt")
    binary, saved, survey, received_stamp, unit, x, y, accepted, moved, end, queued, receipt, shown, state = rows[0]
    queued, receipt, shown = map(float, (queued, receipt, shown))
    require(binary == host and opening != saved and board == survey == survey_code(stamp) and
            stamp == received_stamp and int(unit) > 0 and
            0 < int(accepted) < int(moved) <= int(end) and all(map(isfinite, (queued, receipt, shown))) and
            queued > 0 and 0 <= receipt <= shown, "Invalid field input receipt")
    return dict(hostSha256=binary, drillTick=int(drills[0][0]), drillCheckpoints=int(drills[0][1]),
                id=saved, board=board, surveyStamp=stamp, unit=int(unit), x=int(x), y=int(y),
                acceptedTick=int(accepted), movedTick=int(moved), endTick=int(end), pointerQueueMs=queued,
                acceptanceMs=receipt, movementMs=shown, fingerprint=state)


def field_stamps(row, *fields):
    return all(type(row.get(k)) is int and 0 < row[k] < 2**63 for k in fields)


def field_gesture(t, crew):
    """Check active camera samples and return the exact inputs to compare across live crew trials."""
    # The batch window is environmental evidence. The virtual mouse, HUD
    # and submitted lens must all use the same target pixel coordinates.
    width, height = t["width"], t["height"]
    points = ("select", "press", "capturedPress") + (("dragFrom", "dragTo") if crew else ())
    require(stops.integers(t, ("width", "height", "screenWidth", "screenHeight", "hudWidth", "hudHeight",
                               "selectedUnit", "targetX", "targetY")) and
            min(t["screenWidth"], t["screenHeight"]) > 0 and
            (t["hudWidth"], t["hudHeight"]) == (width, height) and
            all(0 <= t[k]["x"] < width and 0 <= t[k]["y"] < height for k in points) and
            t["hudPress"]["x"] == t["press"]["x"] and
            isclose(t["hudPress"]["y"] + t["press"]["y"], height, rel_tol=1e-6) and
            t["press"] == t["capturedPress"] and t["selectedUnit"] in {o["unit"] for o in t["orders"]},
            "Missing active surface, actor or target press")
    def camera_pivot(cut):
        rx, ry, rz, rw = (cut["rotation"][k] for k in "xyzw")
        fx, fy, fz = 2*(rx*rz + rw*ry), 2*(ry*rz - rw*rx), 1 - 2*(rx*rx + ry*ry)
        d = cut["distance"]
        eye = cut["eye"]
        return (eye["x"] + fx*d, eye["y"] + fy*d, eye["z"] + fz*d), fy

    steps = ("yard", "sweeping", "survey", "click", "down", "up", "target", "delayed") if crew else ("target",)
    cuts = steps + ("motion",) + (("overview", "home") if crew else ())
    poses = []
    for i, name in enumerate(cuts):
        cut = t[name]
        rotation = [cut["rotation"][k] for k in "xyzw"]
        require(stops.integers(cut, ("tick", "frame")) and cut["frame"] > 0 and
                field_stamps(cut, "lensAt", "submission") and
                type(cut.get("fov")) in (int, float) and isfinite(cut["fov"]) and 0 < cut["fov"] < 180 and
                type(cut.get("distance")) in (int, float) and isfinite(cut["distance"]) and cut["distance"] > 0 and
                type(cut.get("grade")) in (int, float) and isfinite(cut["grade"]) and
                all(type(cut["eye"].get(k)) in (int, float) and isfinite(cut["eye"][k]) for k in "xyz") and
                all(type(v) in (int, float) and isfinite(v) for v in rotation) and
                isclose(sum(v*v for v in rotation), 1, rel_tol=1e-5), "Invalid active camera pose")
        if i:
            previous = t[cuts[i-1]]
            require(all(cut[k] > previous[k] for k in ("frame", "submission", "lensAt")) and
                    (cut["tick"] >= previous["tick"] if name in ("overview", "home") else cut["tick"] > previous["tick"]),
                    "Stale camera submission or live report")
        # The real flight advances by frame delta. Match its exact endpoints
        # across trials and check the intermediate sample on each trajectory.
        if name != "sweeping":
            poses.append((cut["eye"], cut["rotation"], cut["distance"], cut["fov"], cut["grade"]))
    require(t["target"]["lensAt"] <= t["queuedAt"] and t[steps[-1]]["tick"] == t["inputTick"],
            "Press and dispatch did not use the declared reports")
    if crew:
        dx, dy = (t["dragTo"][k] - t["dragFrom"][k] for k in "xy")
        (x0, y0, z0), _ = camera_pivot(t["yard"])
        (xf, yf, zf), fy = camera_pivot(t["sweeping"])
        (x1, y1, z1), _ = camera_pivot(t["survey"])
        sx, sz = x1 - x0, z1 - z0
        hx, hz = xf - x0, zf - z0
        dot = sx*hx + sz*hz
        total = sx*sx + sz*sz
        # The inset flight retains command pitch, yaw and lens. FlyTo
        # interpolates range through a float log/exp round trip and lifts the
        # pivot to the public ground grade when crossing higher terrain.
        distance = t["sweeping"]["distance"]
        low, high = sorted((t["yard"]["distance"], t["survey"]["distance"]))
        fraction = dot / total if total > 0 else 0
        expected_eye_y = max(y0 + (y1 - y0)*fraction, t["sweeping"]["grade"]) - fy*distance
        require(0 < dot < total and t["openingTick"] <= t["yard"]["tick"] and
                t["cutTick"] == t["survey"]["tick"] and
                all(t["yard"][k] == t["sweeping"][k] == t["survey"][k] for k in ("rotation", "fov")) and
                isclose(distance, min(high, max(low, distance)), rel_tol=1e-5) and
                isclose(x0 + sx*fraction, xf, abs_tol=1e-3) and
                isclose(z0 + sz*fraction, zf, abs_tol=1e-3) and
                isclose(expected_eye_y, t["sweeping"]["eye"]["y"], abs_tol=1e-3),
                "Missing live camera flight between matched endpoints")
        require(isfinite(t["clickTolerance"]) and t["clickTolerance"] > 0 and
                dx*dx + dy*dy >= t["clickTolerance"]**2 and t["selectedBefore"] == 1 and
                t["openingTick"] <= t["cutTick"] < t["click"]["tick"] and
                t["delayed"]["submission"] == t["target"]["submission"] + 1 and
                t["capturedAt"] <= t["delayed"]["lensAt"] <= t["drainAt"],
                "Invalid live drag or retained press")
    return (t["width"], t["height"], t["screenWidth"], t["screenHeight"],
            poses, [t[k] for k in points], t["selectedUnit"], t["targetX"], t["targetY"],
            t["clickTolerance"], [(o["sequence"], o["unit"], o["startX"], o["startY"], o["heading"],
                                  o["x"], o["y"]) for o in t["orders"]])


def field_receipt(log, opening, single, resolution, pressure_sha=None, pressure_staged=False):
    """Join local Stopwatch stamps to the verified host inputs and exact rendered reports."""
    from workspace import unique
    require(type(pressure_staged) is bool and (not pressure_staged or bool(pressure_sha)),
            "Staged field pressure requires --field-pressure")
    if pressure_staged:
        require_pressure_fixture(pressure_sha)
    rows = re.findall(r"^Watch field verified (.+)$", log, re.M)
    require(len(rows) == (2 if pressure_sha is None else 3), "Missing or unexpected field trial")
    trials = [json.loads(row, object_pairs_hook=unique) for row in rows]
    control, group = trials[:2]
    # FrameTimingManager has a separate counter. Never mix it with Stopwatch.
    frequency = control["frequency"]
    require(type(frequency) is int and frequency > 0 and control["id"] == single["id"] and control["fingerprint"] == single["fingerprint"] and
            control["endTick"] == single["endTick"] and control["motion"]["tick"] == single["movedTick"] and
            group["id"] not in (opening, control["id"]) and group["crew"] == control["crew"] >= 2,
            "Unmatched opening, crew or save")
    baseline = None
    for index, trial in enumerate(trials):
        size = 1 if index == 0 else group["crew"]
        motion, orders = trial["motion"], trial["orders"]
        require((trial["width"], trial["height"]) == resolution,
                "Field camera size differs from the requested Watch target")
        require(stops.integers(trial, ("crew", "inputTick", "endTick")) and
                (not index or stops.integers(trial, ("selectedBefore", "resumedTick"))) and
                field_stamps(trial, "firstSequence") and
                trial["crew"] == group["crew"] and re.fullmatch("[a-f0-9]{32}", trial["id"]) and
                re.fullmatch("[0-9A-F]{64}", trial["fingerprint"]) and trial["frequency"] == frequency and
                0 < trial["openingTick"] <= trial["inputTick"] < motion["tick"] <= trial["endTick"] and
                len(orders) == size == len({o["unit"] for o in orders}) and 1 <= trial["firstSequence"] <= size,
                "Missing or repeated March identity")
        require(stops.integers(trial, ("openingTick", "inputTick", "cutTick", "visibleTraces", "traceTick",
                                       "clickTraces", "clickTraceTick", "responseTraces", "responseTraceTick")) and
                field_stamps(trial, "frequency", "queuedAt", "capturedAt", "drainAt", "ackAt", "observedAt", "motionAt") and
                trial["queuedAt"] <= trial["capturedAt"] <= trial["drainAt"], "Missing or unordered gesture or HUD receipt")
        require(type(trial.get("pressureStaged")) is bool, "Missing or invalid field pressure staging flag")
        gesture = field_gesture(trial, index != 0)
        if index < 2:
            require(trial["opening"] == opening and trial["openingTick"] == 1 and trial["pressureSha256"] == "" and
                    trial["pressureStaged"] is False and
                    trial["visibleTraces"] == trial["traceTick"] == trial["clickTraces"] ==
                    trial["clickTraceTick"] == trial["responseTraces"] == trial["responseTraceTick"] == 0,
                    "Unexpected pressure on calm opening")
            if index == 1:
                baseline = gesture
        else:
            require(trial["pressureStaged"] is pressure_staged,
                    "Field pressure staging disagrees with the requested case")
            require(stops.valid_hash(pressure_sha) and trial["pressureSha256"] == pressure_sha and
                    re.fullmatch("[a-f0-9]{32}", trial["opening"]) and
                    len({opening, control["id"], group["id"], trial["opening"], trial["id"]}) == 5 and
                    trial["visibleTraces"] > 0 and trial["clickTraces"] > 0 and 1 < trial["openingTick"] and
                    trial["cutTick"] < trial["clickTraceTick"] <= trial["click"]["tick"] and
                    trial["up"]["tick"] < trial["traceTick"] <= trial["target"]["tick"] and
                    (trial["responseTraces"] == trial["responseTraceTick"] == 0 or trial["responseTraces"] > 0 and
                     trial["inputTick"] < trial["responseTraceTick"] <= motion["tick"]),
                    "Missing fresh visible fire on the requested live restore")
            require(baseline == gesture, "Crew, camera, gesture or formation changed under pressure")
        for seq, order in enumerate(orders, 1):
            require(stops.integers(order, ("unit", "x", "y", "acceptedTick", "sequence", "startX", "startY", "heading")) and
                    field_stamps(order, "inputAt", "previewAt", "receivedAt") and
                    order["sequence"] == seq and order["unit"] > 0 and
                    trial["inputTick"] <= order["acceptedTick"] <= trial["endTick"] and
                    type(order["pointerQueueMs"]) in (int, float) and
                    isfinite(order["pointerQueueMs"]) and order["pointerQueueMs"] > 0 and
                    order["pointerQueueMs"] == orders[0]["pointerQueueMs"] and
                    0 < trial["drainAt"] <= order["inputAt"] <= order["previewAt"] <= motion["beginAt"] and
                    order["inputAt"] <= order["receivedAt"], "Unordered, missing or invalid March sample")
            # SendFormation can share a timestamp. DuelHost.Commands decides
            # in sequence and DuelOrders.Publish appends receipts in that order.
            if seq > 1:
                require(all(orders[seq - 2][k] <= order[k] for k in ("inputAt", "acceptedTick", "receivedAt")),
                        "March send, decision tick or receipt regressed within the gesture")
            for name, stamp in (("previewMs", "previewAt"), ("acceptanceMs", "receivedAt")):
                order[name] = (order[stamp] - order["inputAt"]) * 1000 / frequency
        first = orders[trial["firstSequence"] - 1]
        # FieldTrial lays out every preview after dispatch and before polling.
        # The socket can already have received a decision at that point.
        require(orders[-1]["receivedAt"] <= trial["ackAt"] and
                all(orders[-1]["inputAt"] <= o["previewAt"] <= min(trial["ackAt"], trial["observedAt"])
                    for o in orders), "Unordered field preview, HUD receipt or moved report")
        # RidgePanel draws the moving pose before OrderLine. A receipt after
        # that poll must wait through readback for the next layout. When the
        # last sequence moved, all decisions were drained and the loop ends.
        require((trial["ackAt"] <= trial["observedAt"] or trial["motionAt"] <= trial["ackAt"]) and
                (orders[-1]["receivedAt"] <= trial["observedAt"] or motion["readAt"] <= trial["ackAt"]) and
                (trial["firstSequence"] < size or trial["ackAt"] <= motion["readAt"]),
                "HUD receipt outside a possible field layout")
        require(first["acceptedTick"] < motion["tick"] and first["receivedAt"] <= trial["observedAt"] <= motion["beginAt"] and
                motion["lensAt"] <= trial["motionAt"] <= motion["readAt"], "Stale motion frame")
        trial["movementMs"] = (trial["motionAt"] - first["inputAt"]) * 1000 / frequency
        trial["offscreenMs"] = (motion["readAt"] - first["inputAt"]) * 1000 / frequency
        frames = [motion]
        if trial is control:
            require(all(first[key] == single[key] for key in ("unit", "x", "y", "acceptedTick")) and
                    (first["x"], first["y"]) == (control["targetX"], control["targetY"]) and
                    isclose(first["pointerQueueMs"], single["pointerQueueMs"], rel_tol=1e-6) and
                    isclose(first["acceptanceMs"], single["acceptanceMs"]) and
                    isclose(trial["movementMs"], single["movementMs"]), "Single order control changed")
        else:
            overview, home = trial["overview"], trial["home"]
            require(trial["ackAt"] <= overview["beginAt"] and
                    motion["tick"] <= overview["tick"] == home["tick"] < trial["resumedTick"] <= trial["endTick"]
                    and overview["distance"] != home["distance"] and overview["pixels"] != home["pixels"] and
                    all(o["receivedAt"] <= overview["beginAt"] and o["acceptedTick"] <= overview["tick"]
                        for o in orders), "Unconfirmed pause, camera change or resume")
            frames += [overview, home]
        for i, frame in enumerate(frames):
            require(field_stamps(frame, "beginAt", "readAt") and
                    0 < frame["beginAt"] <= frame["lensAt"] <= frame["readAt"] and
                    isfinite(frame["distance"]) and frame["distance"] > 0 and
                    re.fullmatch("[a-f0-9]{64}", frame["pixels"]) and frame["frame"] > 0 and
                    (i == 0 or frames[i-1]["frame"] < frame["frame"] and
                     frames[i-1]["readAt"] <= frame["beginAt"]), "Stale or incomplete offscreen sample")
            frame["readMs"] = (frame["readAt"] - frame["beginAt"]) * 1000 / frequency
        def intervals(pairs):
            values = [(end - start) * 1000 / frequency for start, end in pairs]
            return dict(n=len(values), **summary(values))
        trial["intervalsMs"] = dict(
            queueToCapture=intervals([(trial["queuedAt"], trial["capturedAt"])]),
            captureToDrain=intervals([(trial["capturedAt"], trial["drainAt"])]),
            drainToOrderSendStart=intervals((trial["drainAt"], o["inputAt"]) for o in orders),
            sendToPreview=intervals((o["inputAt"], o["previewAt"]) for o in orders),
            sendToReceipt=intervals((o["inputAt"], o["receivedAt"]) for o in orders),
            finalReceiptToHud=intervals([(max(o["receivedAt"] for o in orders), trial["ackAt"])]),
            movingOrderReceiptToMovedReport=intervals([(first["receivedAt"], trial["observedAt"])]),
            movedReportToLens=intervals([(trial["observedAt"], motion["lensAt"])]),
            lensToReadback=intervals([(motion["lensAt"], motion["readAt"])]),
            captureToReadback=intervals([(trial["capturedAt"], motion["readAt"])]))
    notes = [
        "Functional samples only. Capture is a virtual right press with deliberate delay. Preview and acknowledgment are HUD layout.",
        "One gesture per trial. Per-order samples share a gesture. These samples cannot establish peak load or typical latency.",
        "Pressure requires distinct fresh visible traces at selection and target. Only responseTraces reports fresh fire at first motion.",
        "Acceptance ends at client receipt. Movement is the first visible moved pose after lens submission.",
        "Offscreen includes synchronous readback, conversion and PNG encoding. The live survey sweep precedes selection.",
        "Each crew trial checks a distinct in-flight pose. The later overview and home jumps are paused controls.",
        "Host validation, commit and publication wall clocks, GPU completion, sound and physical display are unobserved."]
    if pressure_staged:
        notes.append("The simulator prepared the encounter. This run verifies only the live response after preparation.")
    return dict(single=control, group=group,
                pressure=trials[2] if pressure_sha and not pressure_staged else None,
                stagedPressure=trials[2] if pressure_staged else None,
                pressureStaged=pressure_staged,
                notes=notes)


def population_row(population):
    return "|".join(":".join(str(row[k]) for k in POPULATION_COLUMNS)
                    for row in (population, *population["seats"]))


def check_population(population, count, steps):
    """Reconcile field bodies, handle transitions, occupied jobs and measured work independently."""
    keys = set(POPULATION_COLUMNS)
    require(isinstance(population, dict) and population.keys() == keys | {"seats"}, "Invalid population schema")
    rows = population["seats"]
    require(isinstance(rows, list) and len(rows) == count and
            all(isinstance(row, dict) and row.keys() == keys for row in rows), "Invalid population seats")
    for row in (population, *rows):
        require(all(type(row[k]) is int and 0 <= row[k] < (2**63 if k in POPULATION_LONG else 2**31)
                    for k in keys), "Invalid population counters")
        supplied = row["opening"] + row["arrivals"] + row["returns"]
        require(0 < row["openingMobile"] < row["opening"] and row["complete"] == row["mobile"] + row["buildings"]
                and row["live"] == row["complete"] + row["foundations"]
                and row["live"] + row["withdrawals"] + row["casualties"] == supplied
                and row["replacements"] <= row["arrivals"] and row["refitting"] <= row["queued"]
                and row["reserved"] <= row["mobile"] and row["sensing"] <= row["live"]
                and row["minimum"] <= row["live"] <= row["maximum"], "Impossible live population")
        for low, high, ticks in (("minimum", "maximum", "liveTicks"),
                                 ("activeMinimum", "activeMaximum", "actorTicks")):
            require(row[low] <= row[high] <= supplied and
                    row[low]*(steps-1)+row[high] <= row[ticks] <= row[high]*(steps-1)+row[low],
                    "Impossible population interval")
        roles = [row[k] for k in ("movementTicks", "combatTicks", "economyTicks", "productionTicks")]
        # Actors leaving during a step can still earn that step's action.
        require(row["actorTicks"] == row["mobileTicks"] + row["buildingTicks"] and
                row["actorTicks"] <= row["liveTicks"] + row["withdrawals"] + row["casualties"] and
                max(roles) <= row["actorTicks"] <= sum(roles), "Impossible population participation")
    extrema = {"minimum", "maximum", "activeMinimum", "activeMaximum"}
    require(all(population[k] == sum(row[k] for row in rows) for k in keys - extrema),
            "Population disagrees with per-seat totals")
    for low, high in (("minimum", "maximum"), ("activeMinimum", "activeMaximum")):
        require(sum(row[low] for row in rows) <= population[low] <= population[high] <= sum(row[high] for row in rows)
                and all(row[high] <= population[high] for row in rows), "Inconsistent population bounds")


def ordinary_population(receipt, count, steps):
    require(isinstance(receipt, str) and receipt.count("|") == count, "Invalid ordinary population")
    rows = []
    for values in receipt.split("|"):
        fields = values.split(":")
        require(len(fields) == len(POPULATION_COLUMNS) and
                all(re.fullmatch("0|[1-9][0-9]{0,18}", field) for field in fields), "Invalid population encoding")
        rows.append(dict(zip(POPULATION_COLUMNS, map(int, fields))))
    population = dict(rows[0], seats=rows[1:])
    check_population(population, count, steps)
    return population


def check_activity(ref):
    """Distinct opening lifetimes, overlapping roles and a per-step union."""
    activity = ref["activity"]
    require(isinstance(activity, dict) and activity.keys() == set(ACTIVITY_COLUMNS)
            and stops.integers(activity, ACTIVITY_COLUMNS[:-1])
            and type(activity["actorTicks"]) is int and activity["actorTicks"] < 2**63
            and all(v >= 0 for v in activity.values()), "Invalid actor activity schema")
    steps, total = activity["steps"], activity["actorTicks"]
    low, high, actors = activity["minimum"], activity["maximum"], activity["actors"]
    roles = [activity[key] for key in ("movement", "combat", "economy", "directed")]
    require(steps == ref["endTick"] - ref["startTick"]
            and activity["directed"] <= ref.get("players", ref["controllers"])
            and activity["sensing"] <= min(ref["active"], ref["mobile"])
            and max(roles) <= actors <= min(sum(roles), ref["active"], total)
            and low <= high <= actors and low * (steps-1) + high <= total <= high * (steps-1) + low,
            "Impossible actor activity or step coverage")


def check_movement(ref):
    """The movement control covers two complete round trips. The game verifies speed, lanes and every committed step."""
    actors, activity = ref["active"], ref["activity"]
    legs, steps = 4, activity["steps"]
    # Never let a forged lower rate turn this measured workload into a
    # shared short control. The game checks the exact duration at admission.
    require(steps >= MIN_TIMING_TICKS, "Movement requires an isolated measurement interval")
    require(ref["controller"] == "Human" and ref["winner"] == -1
            and ref["decisions"] == ref["controllers"] == ref["moved"] == ref["events"] == ref["damage"] == 0
            and ref["mobile"] == actors and activity["combat"] == activity["economy"] == 0
            and all(activity[key] == actors for key in ("movement", "directed", "sensing", "actors", "minimum", "maximum"))
            and activity["actorTicks"] == actors * steps, "Expected continuous staged human worker movement only")
    require(3 * ref["legTicks"] == 2 * ref["rate"] and steps == legs * ref["legTicks"]
            and ref["players"] == ref["applied"] == ref["arrivals"] == ref["departures"] == legs * actors
            and ref["strideMm"] > 0 and type(ref["distanceMm"]) is int
            and ref["distanceMm"] == activity["actorTicks"] * ref["strideMm"] < 2**63,
            "Incomplete movement legs, commands or distance")


def workload_reference(source):
    """Bind the checks worker's projection. RidgeWatchWorkload owns actual archive admission in both runtimes."""
    from workspace import unique
    data = stops.read(Path(str(source) + ".json"))
    ref = json.loads(data, object_pairs_hook=unique)
    numbers = {"version", "active", "seats", "startTick", "endTick", "firstApplied", "applied",
               "seed", "survey", "winner", "draw", "moved", "events", "mobile", "decisions", "controllers", "rate"}
    hashes = {"openingFingerprint", "finalFingerprint", "canonicalHash", "fullHash"}
    fields = {"controller", "paired", "staged", "sourceSha256", "board", "surveyStamp", "rules", "seatsHash", "damage", "activity", "population"}
    movement = isinstance(ref, dict) and ref.get("kind") == "movement"
    if movement:
        numbers.update(MOVEMENT_COLUMNS[:-1])
        fields.update(("kind", "distanceMm"))
    require(isinstance(ref, dict) and ref.keys() == numbers | hashes | fields and stops.integers(ref, numbers)
            and type(ref["damage"]) is int and ref["version"] == (2 if movement else 4),
            "Invalid staged roster reference schema")
    count, draw = stops.case_roster(ref)
    stops.outcome(ref["winner"], count, draw)
    stops.check_packets(ref["seatsHash"], count)
    require(count in stops.participant_limits() and not ref["paired"] and ref["staged"] is True
            and ref["active"] >= count and ref["rate"] > 0
            and ref["startTick"] == 1 and ref["firstApplied"] == 0 and ref["endTick"] > ref["startTick"],
            "Invalid staged opening or interval")
    check_activity(ref)
    if movement:
        check_movement(ref)
    else:
        require(ref["controller"] == "Computer" and ref["decisions"] >= count and ref["controllers"] >= 0
                and ref["applied"] == ref["controllers"] + ref["decisions"]
                and 0 < ref["moved"] <= min(ref["active"], ref["mobile"]) and ref["events"] > 0
                # A 64-bit sum of nonnegative Int32 impacts. Repairs contribute zero.
                and 0 < ref["damage"] <= ref["events"] * (2**31 - 1),
                "Expected a live staged computer roster with movement, decisions and positive combat damage")
    population = ref["population"]
    check_population(population, count, ref["activity"]["steps"])
    require(population["openingMobile"] == ref["active"] and population["mobile"] == ref["mobile"]
            and population["sensing"] >= ref["activity"]["sensing"]
            and all(population[role+"Ticks"] >= ref["activity"][role]
                    for role in ("movement", "combat", "economy")),
            "Population disagrees with the staged deployment or opening cohort")
    if movement:
        require(population["actorTicks"] == population["movementTicks"] == ref["activity"]["actorTicks"]
                and population["mobileTicks"] == population["movementTicks"]
                and population["activeMinimum"] == population["activeMaximum"] == ref["active"]
                and population["live"] == population["opening"] == ref["active"] + count
                and population["arrivals"] == population["returns"] == 0,
                "Movement population differs from the worker control")
    require(all(stops.valid_hash(value) and value.upper() == value
                for value in [*(ref[key] for key in hashes), *ref["seatsHash"]])
            and all(isinstance(ref[key], str) and re.fullmatch("[0-9A-F]{8}", ref[key]) for key in ("board", "rules"))
            and survey_code(ref["surveyStamp"]) == ref["board"]
            and ref["sourceSha256"] == digest(source), "Unbound or malformed staged roster reference")
    return data, ref


def workload_controls(ref):
    controls = dict(active=ref["active"], seats=ref["seats"], source_sha256=ref["sourceSha256"],
                    canonical_hash=ref["canonicalHash"], expected_damage=ref["damage"],
                    opening_mobiles=",".join(str(row["openingMobile"]) for row in ref["population"]["seats"]),
                    expected_population=population_row(ref["population"]),
                    expected_activity=",".join(str(ref["activity"][key]) for key in ACTIVITY_COLUMNS))
    if ref.get("kind") == "movement":
        controls.update(movement=True, expected_movement=",".join(str(ref[key]) for key in MOVEMENT_COLUMNS))
    return controls


def bind_opening(args, folder=None):
    """Share the realized geology of a trusted local worker, never its decisions."""
    paths = sys.path.copy()
    try:
        sys.path.insert(0, str(ROOT / "Crossing/Diagnostics"))
        import runner
    finally:
        sys.path[:] = paths
    origin = Path(args.same_opening)
    home = Path(os.environ.get("CROSSING_RECORD_DIR", ""))
    require(origin.is_absolute() and origin.resolve(strict=True) == origin and home.is_absolute(),
            "Use a direct worker folder and its absolute CROSSING_RECORD_DIR")
    for name in ("opening.json", "manifest.json", "case.json", "result.json"):
        private_file(origin / name)
    key = runner.opening_key(origin, required=True)
    case = runner.read(origin / "case.json")
    state = case.get("initialState")
    require(runner.read(origin / "manifest.json").get("opening") == key and
            isinstance(state, str) and re.fullmatch("[0-9A-F]{64}", state) and
            runner.read(origin / "result.json").get("status") == "passed",
            "Missing or changed worker opening")
    draws, requested, assigned = (case.get(k) for k in ("pairedDraws", "requested", "starts"))
    require(type(draws) is int and 0 < draws < 2**31 and
            type(requested) is int and 0 <= requested < draws and
            type(assigned) is int and 0 <= assigned < draws,
            "Missing or invalid worker opening assignment")
    wanted = dict(seed=args.seed, compact=args.compact, lobby=args.lobby, requested=args.starts,
                  west=args.west, ticks=args.ticks, scenario="live", fault="none")
    require(all(type(case.get(k)) is type(v) and case[k] == v for k, v in wanted.items()),
            "Worker and Watch comparison inputs differ")
    source = home / "probe" / "openings" / key
    require(source.resolve(strict=True) == source and source.stat().st_nlink == 1,
            "Expected a direct private opening file")
    private_file(source)
    if folder is None:
        require(digest(source).upper() == key, "Changed private opening bytes")
        args.same_opening_sha256, args.initial_state = key, state
        args.same_opening_starts, args.same_opening_paired_draws = assigned, draws
        return
    require((key, state, assigned, draws) == (
            args.same_opening_sha256, args.initial_state,
            getattr(args, "same_opening_starts", None), getattr(args, "same_opening_paired_draws", None)),
            "Worker opening changed during admission")
    with source.open("rb") as src, (folder / "origin.bin").open("xb") as out:
        os.fchmod(out.fileno(), 0o600)
        fingerprint = hashlib.sha256()
        for block in iter(lambda: src.read(65536), b""):
            fingerprint.update(block)
            out.write(block)
    require(fingerprint.hexdigest().upper() == key, "Worker opening changed during copy")


def bind_workload(args, folder, *, prepare=False):
    source = Path(args.workload)
    require(source.is_file() and not source.is_symlink(), "Missing staged workload")
    data, reference = workload_reference(source)
    controls = workload_controls(reference)
    supplied = {k: v for k, v in vars(args).items() if k in controls or k in ("movement", "expected_movement")}
    require(stops.sha(data) == args.reference_sha256 and stops.canonical(supplied) == stops.canonical(controls)
            and args.warmup_ticks == args.ticks == reference["activity"]["steps"],
            "Staged source, reference or controls changed")
    sealed = folder / "workload.json"
    if prepare:
        sealed.write_bytes(data)
    require(stops.read(sealed) == data, "Changed staged reference copy")
    return reference


def check_workload(folder, args, reference, seats, recordings):
    names = ("cycle", "startTick", "endTick", "applied", "winner", "pov", "speedTenths", "staged", "controller",
             "decisions", "controllers", "moved", "events", "damage", "mobile", "finalFingerprint", "fullHash", "canonicalHash",
             "recordingSha256") + ACTIVITY_COLUMNS + ("population",)
    with (folder / "workload.csv").open(newline="") as stream:
        rows = csv.DictReader(stream, strict=True)
        require(rows.fieldnames == list(names), "Unexpected staged workload columns")
        receipts = list(rows)
    require(len(receipts) == args.cycles + 1, "Incomplete staged workload")
    for cycle, receipt in enumerate(receipts):
        expected = dict(reference, **reference["activity"], population=population_row(reference["population"]), cycle=cycle, pov=stops.viewpoint(args.view, True),
                        speedTenths=args.speed, recordingSha256=recordings[cycle])
        require(receipt == {key: str(expected[key]) for key in names},
                f"Cycle {cycle} disagrees with the staged reference or live request")
    for row in seats:
        require(row["hash"] == reference["seatsHash"][int(row["seat"])] and row["winner"] == str(reference["winner"]),
                f"Staged packet mismatch in cycle {row['cycle']}, seat {row['seat']}")
    return receipts


def check_ordinary(folder, args, fields, seats, recordings):
    """The player replays every input and compares Full and each private packet after the timed loop."""
    roster = stops.live_roster(fields)
    count, _ = stops.case_roster(roster)
    require(roster["paired"] and all(re.fullmatch("[0-9A-F]{8}", fields.get(k, "")) for k in ("board", "rules"))
            and survey_code(fields.get("stamp")) == fields["board"]
            and re.fullmatch("[1-9][0-9]*", fields.get("survey", "")), "Invalid paired Watch survey")
    columns = ("cycle startTick endTick applied winner pov speedTenths staged controller decisions controllers seed "
               "rolledSeed requested starts west board surveyStamp survey rules finalFingerprint fullHash seatHashes recordingSha256 population").split()
    path = folder / "ordinary.csv"
    require(path.is_file() and not path.is_symlink(), "Missing ordinary Watch endpoints")
    with path.open(newline="") as stream:
        reader = csv.DictReader(stream, strict=True)
        require(reader.fieldnames == columns, "Unexpected ordinary Watch columns")
        rows = list(reader)
    require(len(rows) == args.cycles + 1, "Incomplete ordinary Watch lifecycle")
    seen = {}
    fresh = getattr(args, "fresh_menu", False)
    for cycle, row in enumerate(rows):
        packets = seats[cycle*count:(cycle+1)*count]
        expected = dict(cycle=cycle, startTick=0, endTick=args.ticks if cycle else args.warmup_ticks,
                        winner=packets[0]["winner"], pov=stops.viewpoint(args.view, False), speedTenths=args.speed,
                        staged=False, controller="Watch", seed=args.seed,
                        requested=fields["requested"] if fresh else args.starts, starts=fields["starts"], west=args.west,
                        board=fields["board"], surveyStamp=fields["stamp"], survey=fields["survey"], rules=fields["rules"],
                        seatHashes="|".join(packet["hash"] for packet in packets), recordingSha256=recordings[cycle])
        if fresh:
            expected.update(pov=1,seed=fields["seed"],rolledSeed=fields["seed"])
        require(None not in row and all(row[k] == str(v) for k, v in expected.items())
                and all(re.fullmatch("[0-9A-F]{64}", row[k] or "") for k in ("finalFingerprint", "fullHash"))
                and all(re.fullmatch("0|[1-9][0-9]{0,9}", row[k] or "") and int(row[k]) < 2**31
                        for k in ("rolledSeed", "applied", "decisions", "controllers"))
                and min(int(row["decisions"]), int(row["controllers"])) >= count
                and int(row["applied"]) == int(row["decisions"]) + int(row["controllers"]),
                f"Malformed or mismatched ordinary Watch endpoint in cycle {cycle}")
        # A coastal survey can advance the requested seed until a playable
        # board is found. The player checks the actual seed against that map.
        require(row["rolledSeed"] == (rows[0]["rolledSeed"] if args.lobby else str(args.seed)),
                "Ordinary Watch changed its survey seed")
        row["population"] = ordinary_population(row["population"], count, expected["endTick"])
        endpoint = {key: value for key, value in row.items() if key != "cycle"}
        require(seen.setdefault(row["endTick"], endpoint) == endpoint,
                f"Ordinary Watch diverged at the same tick in cycle {cycle}")
    return rows


LANDSCAPE_CASES = Path(__file__).with_name("watch-landscape.json")
ARC_KINDS = ("confluence-37", "reveal-east-37", "cliff-return-37")


def landscape_cases(raw):
    from workspace import unique
    data = json.loads(raw, object_pairs_hook=unique)
    fields = {"version", "motion", "regionalCuts", "waterReflection", "surveys", "stills"}
    require(isinstance(data, dict) and set(data) == fields
            and type(data["version"]) is int and data["version"] == 2
            and isinstance(data["motion"], dict) and set(data["motion"]) == set(ARC_KINDS),
            "Invalid Watch landscape case manifest")
    motion, cuts, water = (data[key] for key in ("motion", "regionalCuts", "waterReflection"))
    for hashes in (list(motion.values()), cuts, water):
        require(isinstance(hashes, list) and all(isinstance(value, str) and re.fullmatch("[a-f0-9]{64}", value)
                                                  for value in hashes)
                and len(hashes) == len(set(hashes)), "Invalid or repeated Watch landscape case hash")
    require(len(cuts) == 3 and not set(cuts).intersection(motion.values())
            and set(motion.values()).intersection(water) == {motion["confluence-37"]},
            "Inconsistent Watch landscape case roles")
    rows = data["surveys"]
    require(isinstance(rows, list) and rows, "Missing Watch landscape surveys")
    surveys = {}
    for row in rows:
        require(isinstance(row, dict) and set(row) == {"seed", "compact", "stamp"}
                and type(row["seed"]) is int and 0 <= row["seed"] < 2**31 and type(row["compact"]) is bool,
                "Invalid Watch landscape survey")
        key = row["seed"], row["compact"]
        survey_code(row["stamp"])
        require(key not in surveys, "Repeated Watch landscape survey")
        surveys[key] = row["stamp"]
    stills = {}
    require(isinstance(data["stills"], list) and data["stills"], "Missing historical landscape stills")
    for row in data["stills"]:
        require(isinstance(row, dict) and set(row) == {"seed", "digest"} and
                type(row["seed"]) is int and any(seed == row["seed"] for seed, _ in surveys) and
                isinstance(row["digest"], str) and re.fullmatch("[a-f0-9]{64}", row["digest"]) and
                row["digest"] not in stills and row["digest"] not in motion.values(), "Invalid or repeated landscape still")
        stills[row["digest"]] = row["seed"]
    require(set(cuts) <= stills.keys() and set(water) - set(motion.values()) <= stills.keys(),
            "Historical camera roles must reference registered cases")
    return motion, tuple(cuts), frozenset(water), surveys, stills


_landscape_bytes = stops.read(LANDSCAPE_CASES)
LANDSCAPE_CASES_SHA256 = stops.sha(_landscape_bytes)
_motion_cases, CUT_INPUTS, WATER_REFLECTION, LANDSCAPE_SURVEYS, LANDSCAPE_STILLS = landscape_cases(_landscape_bytes)
CONFLUENCE, REVEAL, CLIFF = (_motion_cases[kind] for kind in ARC_KINDS)
MOTION = {value: kind for kind, value in _motion_cases.items()}
VARIABLE_MIRRORS = (REVEAL, CLIFF)
ARC_FRAMES = 37
MATERIAL_FRAMES = 4  # original, two alternatives, restoration
CUT_NAMES = ("command", "tideland-heath", "full-overview", "command-return")
# Independent bounds for Submissions.DetailLimit and its broad viewer/probe limits.
PLANT_COMMAND_ROWS = 72 * 1024
PLANT_MAP_ROWS = 22 * 65536
PLANT_MATRIX_BYTES = 16 * 4


def landscape_stamp(seed, compact):
    require(type(seed) is int and type(compact) is bool and
            (seed, compact) in LANDSCAPE_SURVEYS, "Unexpected landscape seed or width")
    return LANDSCAPE_SURVEYS[seed, compact]


def landscape_board(seed, compact):
    return survey_code(landscape_stamp(seed, compact)), 3026 if compact else 3506, 1442


def read_landscape_camera(path):
    require(path.is_file() and not path.is_symlink(), "Missing regular landscape lens")
    with path.open("rb") as stream:
        raw = stream.read(LANDSCAPE_LENS_BYTES + 1)
    require(0 < len(raw) <= LANDSCAPE_LENS_BYTES, "Missing or oversized landscape lens")
    return raw


def landscape_camera(raw, seed, compact):
    """Check a bounded private lens. Exact digests activate historical controls."""
    from workspace import unique
    require(0 < len(raw) <= LANDSCAPE_LENS_BYTES, "Missing or oversized landscape lens")
    entry = json.loads(raw, object_pairs_hook=unique)
    digest = stops.sha(raw)
    moving = digest in MOTION
    fields = {"name", "seed", "pose", "lift"}
    require(isinstance(entry, dict) and set(entry) == (fields | {"arc"} if moving else fields) and
            type(entry["seed"]) is int and entry["seed"] == seed and 0 <= seed <= WATCH_INT_MAX and
            entry["name"] in ("command", "overview") and
            isinstance(entry["pose"], list) and len(entry["pose"]) == 6 and
            all(type(n) in (int, float) and -3.4e38 < n < 3.4e38 for n in (*entry["pose"], entry["lift"])),
            "Unexpected landscape camera or draw")
    _, _, _, distance, pitch, yaw = entry["pose"]
    require(distance > 0 and 0 < pitch < 90 and abs(yaw) <= 360 and
            (0 < entry["lift"] < distance if entry["name"] == "command" else entry["lift"] == 0),
            "Invalid landscape pose")
    if moving:
        require(motion_source(entry, digest, seed, compact), "Unexpected historical landscape motion")
    if digest in LANDSCAPE_STILLS:
        require(LANDSCAPE_STILLS[digest] == seed and (seed, compact) in LANDSCAPE_SURVEYS,
                "Unexpected historical landscape draw or width")
    return entry, digest


def landscape_lens_extent(entry, intended):
    x, y, z, distance, _, _ = entry["pose"]
    require(max(abs(x), abs(y), abs(z), distance) <= hypot(intended["width"], intended["height"]),
            "Landscape lens exceeds the survey extent")


def landscape_identity(row, seed, compact, digest, intended):
    stamp = row.get("surveyStamp")
    require(stamp != "0"*16 and row["board"] == survey_code(stamp) and
            (row["version"], row["mapWidth"], row["mapHeight"]) ==
            (intended["version"], intended["width"], intended["height"]),
            "Unexpected generated landscape geometry")
    if digest in MOTION or digest in LANDSCAPE_STILLS:
        require(stamp == landscape_stamp(seed, compact), "Unexpected historical survey stamp")


# Independent origin oracle for the seven mounted RidgeField.PublicProbe
# cameras, in slot order at the two decimal precision of the Null log.
PROBE_ORIGINS = ("0.00, 1.25, 0.00", "13.00, 4.00, -66.00", "-19.89, 7.35, 70.61",
                 "39.00, 3.25, 37.00", "34.00, 3.25, -11.00", "-32.00, 3.25, -9.00",
                 "-37.00, 4.75, 35.00")


def live_census(raw, seed):
    # The measured, empty public owners must qualify all seven six-face
    # passes before this trial. Recheck the current scene at every dispatch.
    board, w, h = landscape_board(seed, False)
    lines = raw.decode("utf-8", errors="replace").splitlines()
    before = ["-batchmode", "-nographics", "NullResources.Census",
              "PASS CPU static landscape submesh, material, topography, shadow and pass guards.",
              "PASS CPU reflection slot, camera bounds, delayed cut, stale callback and failed proof. No GPU submissions.",
              "PASS CPU landscape teardown: first bake, both cameras, cancellation and failed proofs."]
    after = ["CURRENT PASS owners=staged-empty-all-intact controls=unobserved+empty-seat "
             "cameras=see-logged-views submitted=0 device=Null region=current-roots-only "
             "faces=conservative casters=selected-only", "NULLCONTROL PASS CPU-only", "Exiting batchmode successfully now!"]
    milestones = set(before + after)
    active = [s for s in lines if s in milestones or s.startswith(
        ("CURRENT map=", "CPU CUBE ", "PILOT command cube=", "CURRENT PASS ", "NULLCONTROL PASS "))]
    require(active[:len(before)] == before and active[-len(after):] == after and
            len(active)==len(before)+1+3*len(PROBE_ORIGINS)+len(after), "Missing completed Null survey or lifecycle controls")
    survey, *checks = active[len(before):-len(after)]
    require(survey.startswith(f"CURRENT map={board} draw={seed-(1<<31)} size={w}x{h} stamp={landscape_stamp(seed, False)} ") and
            survey.endswith(" shader=Crossing/ValleySurface lodBias=2 staged=empty-observer publicInlandOwners=2"),
            "Wrong survey, shader, owners or coverage")
    sites = None
    for slot, origin in enumerate(PROBE_ORIGINS):
        first = checks[slot]
        index = len(PROBE_ORIGINS)+2*slot
        row, plan = checks[index:index+2]
        evidence = re.fullmatch(r"CPU CUBE projection=(\d+) origin=\(([^)]+)\) bounded=True proof=True "
                                 r"matching=True casterFaces=(\d+) submitted=0", row)
        totals = re.fullmatch(r"PILOT command cube=(\d+) sites=(\d+) rows=(\d+) batches=(\d+) triangles=(\d+) "
                              r"casterTriangles=(\d+) proxy=(\d+) green=(\d+) sedge=(\d+) "
                              r"faces=(\d+(?:,\d+){5}) possible=(\d+)", plan)
        require(row==first and evidence and totals and int(evidence[1])==(128 if slot else 256) and
                evidence[2]==origin and int(totals[1])==slot, "Unmeasured, stale or reordered probe")
        count, rows, batches, tri, casts, proxy, green, sedge = map(int,totals.group(2,3,4,5,6,7,8,9))
        faces = tuple(map(int,totals[10].split(",")))
        # RidgePlanting.Capacity, Submissions.CubeLimit and BoundedProbe.
        require((sites is None or count==sites) and 0<batches<=min(rows,4096) and
                rows<=min(count,PLANT_MAP_ROWS,batches*511,tri) and count<=24*65536 and
                proxy<=rows and green+sedge<=count and 0<=casts<=tri<=44<<20 and
                6*casts==int(evidence[3])<=12<<20 and
                max(faces)<=tri<=sum(faces)==int(totals[11])<=88<<20, "Contradictory public face budget")
        sites=count
    return stops.sha(raw)


def live_source(path, census_hash):
    # A survey code survives changes to terrain, assets and renderer. Require
    # the completed Null job for this exact source, before and after waiting.
    from workspace import SEAL, unique
    name = re.fullmatch(r"current([0-9]+)a\.unitylog",path.name)
    require(name and path.is_absolute() and path.resolve()==path, "Expected a direct current wide census")
    prefix = "census"+name[1]
    inputs = path.with_name(prefix+".json")
    completed = path.with_name(prefix+"-completed.json")
    for item in (path, inputs, completed):
        info = item.lstat()
        require(info.st_uid==os.getuid() and info.st_mode==(stat.S_IFREG|0o600),
                "Expected owner-only Null census and receipts")
    raw = stops.read(inputs)
    record = json.loads(raw,object_pairs_hook=unique)
    proof = stops.read(completed)
    done = json.loads(proof,object_pairs_hook=unique)
    source = stops.sha(stops.read(ROOT/SEAL))
    require(isinstance(record,dict) and isinstance(done,dict) and
            done.get("source")==source==record.get("seal") and done.get("input")==stops.sha(raw) and
            isinstance(done.get("proof"),dict) and done["proof"].get(path.name)==census_hash,
            "Null census does not qualify this sealed player source")
    return stops.sha(proof)


def live_memory(raw):
    # isolation._player_guard persists the first nonempty observation, then
    # successive sixteenths of the cap. These are sparse high-water points.
    cap = isolation.PLAYER_STOP_BYTES
    stamp = bucket = -1
    points = raw.splitlines()
    require(0 < len(points) <= 16 and raw.endswith(b"\n"), "Missing or incomplete live player memory trace")
    for row in points:
        point = json.loads(row)
        require(type(point) is list and len(point)==3 and type(point[0]) in (float,int) and
                isfinite(point[0]) and point[0]>=0 and point[0]>stamp and
                all(type(v) is int and 0<=v<cap for v in point[1:]), "Malformed or over-limit live memory sample")
        peak = max(point[1:])
        step = peak // (cap//16)
        require(peak>0 and step>bucket, "Empty or inconsistent live memory sample")
        stamp, bucket = point[0], step
    return dict(limitBytes=cap, highWaterPoints=len(points), lastObservedHighWaterBytes=peak)


def live_desk_request(args):
    path = Path(args.live_desk)
    require(path.is_absolute() and path.resolve()==path and path.is_file() and
            path.stat().st_uid==os.getuid() and path.stat().st_mode==stat.S_IFREG|0o600,
            "Use the private owner-only Null census")
    live_desk_settings(args)
    # The Null control qualifies this sealed source's standard-width probe
    # envelope. It is never substituted for a fresh menu roll.
    args.live_census_sha256 = live_census(stops.read(path),905595137)
    args.live_receipt_sha256 = live_source(path, args.live_census_sha256)
    args.live_census, args.live_desk = str(path), True


def allocation_settings(args):
    # Keep ordinary exclusive admission and the full guard. This opt-in
    # changes only what the receipts can prove after the scheduled run.
    require(args.allocation_only is True and args.lobby and args.record and
            args.seed is not None and args.starts is not None and args.view == "all" and
            (args.cycles, args.warmup_ticks, args.ticks, args.speed) == (1, 60, 60, 10) and
            args.configuration == "defaults" and args.graphics == "native" and
            args.metal_walkers == "production" and not (args.workload or args.replay or
            args.verify_live_issues or args.verify_field_orders or getattr(args, "gpu", False) or
            getattr(args, "timing", False) or hasattr(args, "landscape") or hasattr(args, "live_desk") or
            hasattr(args, "fresh_menu")), "Expected a pinned, recorded 60 tick lobby allocation control")


def live_desk_settings(args):
    fresh = getattr(args, "fresh_menu", False)
    require((args.seed,args.west,args.starts,args.view,args.cycles) ==
            ((None,"FarShore",None,"all",0) if fresh else (905595137,"FarShore",0,"west",1)),
            "Unexpected live desk deployment or perspective")
    require(args.lobby and not (args.workload or args.replay or args.compact or args.gpu or args.timing
            or args.verify_live_issues or hasattr(args,"landscape")) and args.configuration=="defaults"
            and args.graphics=="native" and args.metal_walkers=="production" and args.record
            and (args.width,args.height,args.speed,args.warmup_ticks,args.ticks)==(1920,1080,10,60,60)
            and not any(name in os.environ for name in ("CROSSING_STAGE_DRAWS","CROSSING_EXPERIMENT","ATLAS_INSPECTION"))
            and os.getenv("CROSSING_GPU_TAGS","0")=="0" and "CROSSING_GPU_CONTROL" not in os.environ
            and isolation._player_budget_valid() and 0<isolation.PLAYER_SAMPLE_SEC<=.1,
            "Expected a supervised ordinary 60 tick live desk with defaults")
    require(not any(k.startswith("CROSSING_WATCH_") and k != "CROSSING_WATCH_WRAPPER"
                    for k in os.environ) and "CROSSING_EXPERIMENT" not in os.environ,
            "Clear ambient Watch controls before the live desk preview")


def verify_live_source(args):
    census = Path(args.live_census)
    require(digest(census) == args.live_census_sha256 and
            live_source(census, args.live_census_sha256) == args.live_receipt_sha256,
            "Live desk census or source changed")


def verify_menu_reservation(project, environment, *, launch=None):
    # The scheduler also has direct callers. Reconstruct the supported
    # request through Watch itself, including a fresh check of the entire
    # Null census, completion receipt, source seal and requested controls.
    require(project == ROOT, "Wrong Watch source project")
    fields = {k.removeprefix("CROSSING_WATCH_"): v for k, v in environment.items()
              if k.startswith("CROSSING_WATCH_")}
    folder = Path(fields["OUTPUT"])
    require(folder == folder.resolve(strict=True) and not folder.is_relative_to(ROOT)
            and folder.stat().st_uid == os.getuid() and not folder.stat().st_mode & 0o077,
            "Expected a private prepared Watch case")
    args = parse_case(["--fresh-menu", "--live-desk", fields["LIVE_CENSUS"], "--lobby",
                       "--configuration", fields["CONFIGURATION"], "--cycles", "1",
                       "--ticks", fields["TICKS"], "--resolution", fields["WIDTH"], fields["HEIGHT"],
                       "--timeout", fields["TIMEOUT"], "--output", str(folder)])
    config = {key: value for key, value in vars(args).items() if key not in ("gpu", "timing")}
    require(stops.canonical(watch_defaults.load(folder/"case.json")) == stops.canonical(config) and
            watch_defaults.controls(config) == {"CROSSING_WATCH_"+k:v for k,v in fields.items()} and
            all(environment.get(k) == str(folder/"home") for k in ("HOME", "CFFIXED_USER_HOME", "DOTNET_CLI_HOME")) and
            environment.get("TMPDIR") == str(folder/"tmp") + "/" and
            environment.get("CROSSING_METAL_WALKERS") == args.metal_walkers and
            "CROSSING_STAGE_DRAWS" not in environment and "ATLAS_INSPECTION" not in environment and
            not is_measurement(args, environment), "Changed fresh menu request")
    watch_defaults.preflight(environment, args)
    if launch is not None:
        argv, cwd, trace, workers = launch
        expected = watch_defaults.command(PLAYER, args, folder/"unity.log")
        require(type(workers) is int and workers > 0 and
                environment.get("MERIDIAN_JOB_WORKERS") == str(workers) and
                list(map(str, argv)) == list(map(str, expected)) + ["-job-worker-count", str(workers)] and
                Path(cwd) == PLAYER.parents[3] and Path(trace) == folder/"player-memory.jsonl",
                "Changed supervised fresh menu launch")


def check_capture_session(label, args, environment):
    if not getattr(args, "live_desk", False):
        return isolation.check(label)
    live_desk_settings(args)
    expected = watch_defaults.controls({k:v for k,v in vars(args).items() if k not in ("gpu","timing")})
    fresh = getattr(args, "fresh_menu", False)
    require(args.live_desk is True and resource_for(args) == ("player" if fresh else "measure") and
            getattr(args, "live_census_sha256", None) and not hasattr(args, "river_queue") and
            expected == {k:v for k,v in environment.items() if k.startswith("CROSSING_WATCH_")},
            "Mismatched live desk session")
    isolation.check_live_desk(label, environment)
    if getattr(args,"desk_interval",False):
        # Functional desks tolerate these sessions. Timed work must also
        # pass the normal measurement-only exclusions at both boundaries.
        busy = isolation.measurement_sessions()
        require(not busy, f"{label} measurement blocked by {', '.join(busy)}")


def live_plant_work(route, packed, selection, reflected, idle, *, flight=None):
    # Only a verified lobby interval may claim no direct plants here. A real
    # reflected colour draw must still exist. Neither shadows nor a camera
    # callback demonstrate this. Never credit this work to the active seat.
    work = arc_routing(route, reflected, idle=idle)
    fields = re.findall(r"(\w+)=(\d+)(?: |$)",route)
    v = {key:int(value) for key,value in fields}
    require(len(fields)==len(v) and
            v.keys()>={"shadowRows","fullShadowOnlyIndices","reducedRows","savedIndices","shadowOnlyIndices"},
            "Missing or duplicate plant routing field")
    actual = watch_experiment.packed_plants(packed,v["directOnly"],v["reflectedOnly"])
    require(idle==(actual[8]=="lobby"),"Gameplay and lobby plant grants disagree")
    selected = re.fullmatch(r"PILOT PLANTS sites=(\d+) rows=(\d+) batches=(\d+) indices=(\d+) "
                            r"casters=(\d+) faces=(\d+)", selection)
    require(actual and selected and actual.groups()[:4]==work[:4], "Live packed plant work disagrees with routing")
    rows, batches, indices, casters, storage, indexed_main, indexed_mirror = map(int,actual.groups()[:7])
    sites, count, draws, geometry, shadows, faces = map(int,selected.groups())
    direct, mirror = v["directColorIndices"], v["reflectedColorIndices"]
    main, other = v["directCasterIndices"], v["reflectedCasterIndices"]
    depth = v["shadowOnlyIndices"]
    # RidgePlanting's far tiers need not cast. Only the broad flight
    # between the two verified private desks can establish this exception.
    # ShadowEnvelope counts offscreen candidates eliminated *before*
    # selection, including whole bounds. It can reject every nearby
    # caster while both lenses still draw noncasting distant stands.
    if not shadows:
        rejected = v["rejectedAfterSelection"]
        require(flight and not idle and reflected and actual[8] in ("size","indexed") and direct and mirror and
                0<=v.get("casterRejects",-1)<2**31 and
                flight[0].startswith("BLADE VIEW cells=0 near=0 pages=0 triangles=0 dry=False outer=0 command=0 ") and
                re.search(r" caster=[1-9]\d* main=[1-9]\d* ",flight[1]) and
                all(v.get(k)==0 for k in ("shadowRows","reducedRows","savedIndices",
                                          "treesShadowOnly","directTreeShadowOnly","reflectedTreeShadowOnly")) and
                direct+mirror<=faces<=2*geometry and geometry-indices>=3*rejected and
                (geometry>indices)==(rejected>0),
                "Unproven noncasting plant flight")
    require(0<draws<=count<=min(sites,draws*511,geometry//3) and count==v["components"]+v["rejectedAfterSelection"] and
            0<batches<=rows<=min(batches*511,indices//3) and
            storage%PLANT_MATRIX_BYTES==0 and rows<=storage//PLANT_MATRIX_BYTES<=PLANT_MAP_ROWS and
            shadows<=geometry and (shadows>0)==(casters>0) and faces>0 and 0<=depth<=casters<=indices and
            depth>=3*v["shadowRows"] and (depth>0)==(v["shadowRows"]>0) and
            v["shadowRows"]==v["shadowOnly"]+v["crossShadows"] and
            v["fullShadowOnlyIndices"]==depth+v["savedIndices"] and
            max(main,other)<=casters<=main+other and max(direct,mirror)<=indices-depth<=direct+mirror and
            not any(x%3 for x in (geometry,shadows,faces,indices,casters,depth,direct,mirror,main,other)),
            "Contradictory live plant inventory, colour or shadow work")
    return rows, direct==0, indexed_main+indexed_mirror


def terrain_uploads(log, *, live):
    """Independently reconcile the submitted bank with its authorized upload."""
    # The 16-bit inland pages are separate. Only the bank shares both
    # budgets. Count logical MeshData bytes, not total resident memory.
    dry_max, bake_max, page = (1 << 23)-2, (1 << 24)-1, 65535
    inland_max = 128*page
    original = current = None
    seen = False
    for line in log.splitlines():
        if line.startswith(("LANDSCAPE SOURCE", "LANDSCAPE APRON")):
            match = re.fullmatch(r"LANDSCAPE (SOURCE|APRON) dry=(\d+) bank=(\d+) inland=(\d+) pages=(\d+) "
                                 r"dryVertices=(\d+) bankVertices=(\d+) stride=(\d+) dryWidth=(\d+) bankWidth=(\d+) "
                                 r"uploadBytes=(\d+) limit=(\d+)", line)
            require(match, "Missing terrain buffer layout")
            dry, bank, inland, pages, dv, bv, stride, dw, bw, total, limit = map(int, match.groups()[1:])
            require(0 < dry <= dry_max and dry < bank and 0 < inland <= inland_max and
                    not (dry % 3 or bank % 3 or inland % 3) and pages == (inland+page-1)//page and
                    dry+bank <= dry_max+bake_max and bank+inland <= bake_max+inland_max,
                    "Unexpected terrain index or page allocation")
            buffers = (stride*dv, dry*dw, stride*bv, bank*bw)
            require(stride == 44 and dw == (4 if dv > page else 2) and bw == (4 if bv > page else 2) and
                    0 < min(buffers) and max(buffers) <= min(limit, (1 << 31)-1) and
                    sum(buffers) == total <= (dry_max+bake_max)*48 and
                    stride*bv+bank*bw+inland*46 <= bake_max*48+inland_max*46,
                    "Invalid terrain buffer bytes or widths")
            picker = dry, dv, inland, limit
            if match[1] == "SOURCE":
                require(original is None or live and seen, "Duplicate or unused survey upload")
                original = picker, bank
                seen = False
            else:
                require(live and original and picker == original[0], "Apron replaced its survey")
            current = bank
        elif line.startswith("LANDSCAPE STATIC "):
            row = re.match(r"LANDSCAPE STATIC cube=(True|False) .*? bank=(\d+) inland=(\d+) ", line)
            require(row and original and int(row[2])*3 == (original[1] if row[1] == "True" else current) and
                    int(row[3])*3 == original[0][2], "Submitted terrain differs from upload")
            seen |= row[1] == "False"
    require(seen, "Missing terrain upload or viewer")


def live_desk_receipt(log, board, stamp, frames, fresh=False, *, allocation_only=False, interval_pairs=None):
    # WatchDiagnostics records every active poll then renders 30 camera
    # pairs on the lobby after Leave(), including after the second cycle.
    terrain_uploads(log, live=True)
    schedule = []
    for cycle in ((0,) if fresh else (0,1)):
        group = [row for row in frames if int(row["cycle"])==cycle]
        require(group and all(int(row["rendered"])==len(schedule)+i+1 for i,row in enumerate(group)),
                "Unbound live poll or missing lobby interval")
        schedule.extend(group)
        schedule.extend([None]*LOBBY_SUBMISSIONS)
    markers = ("Public ground proved=", "PILOT PLANTS ", "PILOT PLANT ROUTING ", "LANDSCAPE STATIC cube=False ",
               "PILOT CAMERA slot=3 mirror=", "PILOT CAMERA slot=0 mirror=", "PUBLIC BIND ", "LIVE DESK ", "LIVE WALKERS")
    sources = {}
    if fresh:
        markers += ("BLADE VIEW ",)
    if allocation_only:
        require(not fresh, "An allocation control cannot certify a fresh menu")
        markers += ("LANDSCAPE SOURCE", "LIVE DRAIN")
    events = iter(s for s in log.splitlines() if s.startswith(markers))
    def take(prefix):
        line = next(events,"")
        require(line.startswith(prefix), "Missing or misplaced live event "+prefix)
        return line

    mirrors = []
    submitted = reflected_only = indexed = 0
    witnesses = []
    retirements = []
    expected = [-1, -1] if allocation_only else [-1,0,1] if fresh else [0,0]
    switched = False
    for i,row in enumerate(schedule):
        idle = row is None
        if not i or idle!=(schedule[i-1] is None) or switched:
            if allocation_only:
                source = take("LANDSCAPE SOURCE ")
                require(sources.setdefault(idle, source) == source, "Terrain upload changed between pinned cycles")
            require(take("Public ground proved=")=="Public ground proved=2 scratch=released",
                    "Missing live or lobby ground proof")
        switched = False
        selection = take("PILOT PLANTS sites=")
        route = take("PILOT PLANT ROUTING ")
        packed = take("PILOT PLANTS PACKED ")
        blades = take("BLADE VIEW ") if fresh else None
        views = take("LANDSCAPE STATIC cube=False views=")
        reflected = views.startswith("LANDSCAPE STATIC cube=False views=2 ")
        require((reflected or views.startswith("LANDSCAPE STATIC cube=False views=1 ")) and
                route.startswith(f"PILOT PLANT ROUTING mirror={reflected} "), "Incomplete live viewer coverage")
        # Home is issued after seat zero's capture. Both endpoints have
        # real caster requirements, including the final frame of the flight.
        pan = (fresh and witnesses==[-1,0] and not idle and
               row["tick"]==frames[-1]["tick"] and schedule[i+1] is not None)
        rows, reflected_alone, gpu = live_plant_work(route,packed,selection,reflected,idle,
                                                     flight=(blades,views) if pan else None)
        indexed += gpu
        submitted += rows
        reflected_only += int(reflected_alone)
        mirrors.append(reflected)
        if reflected:
            take("PILOT CAMERA slot=3 mirror=True begin frame=")
        begin = take("PILOT CAMERA slot=0 mirror=False begin frame=")
        if not idle:
            cycle, frame = int(row["cycle"]),int(row["pollFrame"])
            require(begin==f"PILOT CAMERA slot=0 mirror=False begin frame={frame}", "Wrong camera poll")
            final = schedule[i+1] is None
            if final or fresh and row["tick"]==frames[-1]["tick"] and len(witnesses)<2:
                require(len(witnesses)<len(expected),"Duplicate live endpoint")
                pov=expected[len(witnesses)]
                if not allocation_only:
                    take(f"LIVE DESK cycle={cycle} frame={frame} tick={row['tick']} pov={pov} ")
                require(take("PUBLIC BIND ")==
                        f"PUBLIC BIND status=bound cubes=7/7 cycle={cycle} pov={pov} survey={board} stamp={stamp} lobby=False",
                        "Missing active scene publication")
                witnesses.append(pov)
                # The fresh menu switches audience after each earlier witness.
                # Its own disclosed survey rebuilds the public ground first.
                switched = fresh and not final
                if final and not allocation_only:
                    waits = []
                    while True:
                        item = re.fullmatch(r"LIVE WALKERS cycle=(\d+) frame=(\d+) pending=(\d+)",
                                            take("LIVE WALKERS "))
                        require(item and int(item[1])==cycle, "Wrong live walker retirement")
                        if int(item[3])==0:
                            retirements.append((i, waits, int(item[2])))
                            break
                        waits.append(int(item[2]))
    require(witnesses==expected, "Incomplete audience or seat sequence")
    end = re.fullmatch(r"PUBLIC BIND status=bound cubes=7/7 cycle=-1 pov=-1 survey=([A-F0-9]{8}) stamp=([A-F0-9]{16}) lobby=True",
                       take("PUBLIC BIND "))
    require(end and end[2]!=stamp and end[1]==survey_code(end[2]) and next(events,None) is None, "Missing distinct final lobby or extra presentation")
    pairs = viewer_markers(log, mirrors)
    if interval_pairs is not None:
        interval_pairs.extend(pairs)
    else:
        require(not any(s.startswith("HUD INTERVAL") for s in log.splitlines()), "Unrequested desk interval")
    # A published endpoint may await instance readers after both viewer
    # markers complete. Require each positive wait and zero on the first
    # lobby submission itself. Ordinary gaps still need viewer evidence.
    walker_drains = 0
    for i, waits, ready in retirements:
        begin, done = pairs[i]
        first = max(begin+1, done)
        require(ready==pairs[i+1][0] and ready==first+len(waits) and
                all(n==first+j for j,n in enumerate(waits)), "Unproven live walker handoff")
        walker_drains += len(waits)
    starts = {first for first,_ in pairs}
    drains = live_viewer_waits(log, pairs, allocation_only)
    for row in frames:
        i=int(row["rendered"])-1
        require(0<=i<len(pairs) and int(row["pollFrame"])==pairs[i][0],
                "Live poll did not submit its own frame")

    # Six masks may not be credited to a later lobby scene or a different
    # mount. A following acquisition requires the previous final mip.
    state=slot=0
    opened=last=-1
    surveys=[]
    probe_rows=0
    public_scene={begin:(end.group(1,2) if row is None else (board,stamp))
                  for (begin,_),row in zip(pairs,schedule,strict=True)}
    for line in log.splitlines():
        if not line.startswith(("PUBLIC ACQUIRE ","PUBLIC BOUNDS ","PUBLIC CUBE ","PUBLIC RETIRED ")):
            continue
        if state==0:
            item=re.fullmatch(r"PUBLIC ACQUIRE frame=(\d+) slot=(\d+) edge=(\d+) survey=([A-F0-9]{8}) stamp=([A-F0-9]{16})",line)
            require(item and int(item[2])==slot and int(item[3])==(128 if slot else 256)
                    and int(item[1]) in starts and int(item[1])>opened and int(item[1])>=last,
                    "Wrong or overlapping public probe")
            opened=int(item[1])
            if not slot: surveys.append(item.group(4,5))
            require(surveys[-1]==item.group(4,5)==public_scene[opened],"Mixed public reflection survey")
        elif state==1:
            item=re.fullmatch(r"PUBLIC BOUNDS frame=(\d+) rows=(\d+) batches=(\d+) indices=(\d+) "
                              r"casters=(\d+) faces=(\d+(?:,\d+){5})",line)
            require(item and int(item[1])==opened,"Missing six-face inventory")
            rows,batches,total,casts=map(int,item.group(2,3,4,5))
            faces=tuple(map(int,item[6].split(",")))
            probe_rows+=rows
            require(0<batches<=4096 and batches<=rows<=min(PLANT_MAP_ROWS,batches*511,total//3) and
                    0<total<=3*(44<<20) and 0<=casts<=min(total,3*(2<<20)) and
                    max(faces)<=total<=sum(faces)<=3*(88<<20) and
                    not any(count%3 for count in (total,casts,*faces)), "Live cube exceeded its profile")
        elif state==2:
            item=re.fullmatch(r"PUBLIC CUBE faces=6 mask=63 frame=(\d+) pending=(?:True|False)",line)
            require(item and int(item[1])==opened,"Incomplete public reflection callbacks")
        else:
            item=re.fullmatch(r"PUBLIC RETIRED frame=(\d+) slot=(\d+) mip=complete",line)
            require(item and int(item[2])==slot and int(item[1])>opened and int(item[1]) in starts,
                    "Missing public reflection retirement")
            last=int(item[1])
            require(surveys[-1]==public_scene[last],"Unretired public probe on scene change")
            slot=(slot+1)%7
        state=(state+1)%4
    require(state==slot==0 and surveys==[(board,stamp),end.group(1,2)], "Missing or unbound public reflection work")
    require(re.findall(r"^Ridge plant submissions indexed=(\d+) direct=(\d+) probes=(\d+)$",log,re.M)==
            [(str(indexed),str(submitted-indexed),str(probe_rows))],"Live viewer or probe rows did not reach the renderer")
    return dict(pairs=len(pairs),planar=sum(mirrors),drainFrames=drains,walkerDrainFrames=walker_drains,publicSets=[s[0] for s in surveys],
                publicStamps=[s[1] for s in surveys],
                livePairs=len(frames),lobbyPairs=len(pairs)-len(frames),lobbyReflectedOnly=reflected_only,
                directRows=submitted-indexed,indexedRows=indexed,probeRows=probe_rows)


def desk_native(device):
    """The observed internal surface, including every transition, must stay native."""
    require(not device["overrides"] and device["backend"]=="IL2CPP" and
            device["start"]["high"]=="True" and device["scenes"] and
            all((s["width"],s["height"],s["scale"],s["requested"])==(1920,1080,1,1)
                for s in device["scenes"]), "Unverified native desk workload")


def desk_clock(log, frames, pairs, rate, speed):
    """Actual measured desk cycle. A drain is elapsed time, never an extra game frame."""
    group = [row for row in frames if int(row["cycle"]) == 1]
    records = [s for s in log.splitlines() if s.startswith("HUD INTERVAL")]
    require(len(records)==len(group)>=2, "Incomplete HUD interval coverage")
    first = previous = None
    last_stamp = gaps = 0
    intervals, waits, submissions, completions = [], [], [], []
    for row, line in zip(group, records, strict=True):
        event = re.fullmatch(r"HUD INTERVAL frame=(\d+) tick=(\d+) stamp=(\d+) begin=(\S+) "
                             r"submitted=(\S+) ready=(\S+) resumed=(\d+)", line)
        require(event, "Malformed desk interval")
        frame,tick,stamp = map(int,event.group(1,2,3))
        begin,submitted,ready = map(float,event.group(4,5,6))
        resumed = int(event[7])
        i = int(row["rendered"])-1
        require(0<=i<len(pairs) and pairs[i][0]==frame==int(row["pollFrame"]) and
                tick==int(row["tick"]) and int(row["contacts"])>0 and stamp>last_stamp and
                resumed>=max(frame+1,pairs[i][1]), "Wrong HUD view or premature camera retirement")
        if previous is None:
            first = previous = begin
        else:
            require(frame==last_frame, "Unaccounted live desk gap")
        phases = [float(row[key]) for key in ("updateMs","presentMs","submitMs")]
        require(isfinite(ready) and 0<=previous<=begin<submitted<=float(row["wallSeconds"])<=ready and
                all(v>=0 for v in phases) and isclose(1000*(submitted-begin), sum(phases),
                        rel_tol=0, abs_tol=.000016), "Inconsistent live desk clock or CPU phases")
        intervals.append((ready-previous)*1000)
        completions.append(ready)
        waits.append((ready-submitted)*1000)
        submissions.append((submitted-begin)*1000)
        previous,last_stamp,last_frame = ready,stamp,resumed
        gaps += resumed-frame-1
    handoff = re.search(r"^LIVE WALKERS cycle=1 frame=(\d+) pending=\d+$",log,re.M)
    require(handoff and int(handoff[1])==last_frame and
            re.findall(r"^LIVE DESK cycle=1 .*? stamp=(\d+) ",log,re.M)==[str(last_stamp)],
            "Missing terminal HUD stamp or walker handoff")
    span = poll_span(group)
    elapsed = previous-first
    require(span["fromTick"]==1 and span["throughTick"]==60, "Incomplete desk tick span")
    # Separate cold first view and the final PNG pair without omitting
    # any intervening hold or replacing the inclusive clock above.
    steady = None
    if len(intervals)>2:
        seconds = completions[-2]-completions[0]
        steps = int(group[-2]["tick"])-span["fromTick"]
        steady = dict(seconds=seconds, fromTick=span["fromTick"], throughTick=int(group[-2]["tick"]),
                      measuredViews=len(intervals)-2, completedViewsPerSecond=(len(intervals)-2)/seconds,
                      simulationTicksPerSecond=steps/seconds, completionIntervalMs=summary(intervals[1:-1]),
                      mainThreadElapsedMs=summary(submissions[1:-1]), postSubmitWaitMs=summary(waits[1:-1]))
    return dict(cycle=1, fromTick=span["fromTick"], throughTick=span["throughTick"],
                seconds=elapsed, simulationTicksPerSecond=span["ticks"]/elapsed,
                requestedX=speed/10, achievedX=span["ticks"]/(elapsed*rate), measuredViews=len(intervals),
                completedViewsPerSecond=len(intervals)/elapsed, repeatedViews=len(intervals)-1-span["publications"],
                waitFrames=gaps, completionIntervalMs=summary(intervals), postSubmitWaitMs=summary(waits),
                mainThreadElapsedMs=summary(submissions), firstIntervalMs=intervals[0],
                endpointIncludingReadbackMs=intervals[-1], betweenFirstAndPenultimate=steady, pollSpan=span,
                pollWindows=live_windows(group,rate,speed,first=0))


def live_viewer_waits(log, pairs, allocation_only):
    if allocation_only:
        # CheckedWatch advances the iterator only when the previous viewer completes.
        # Without desk wait events, a later unexplained start cannot be credited.
        for (begin, done), (following, _) in zip(pairs, pairs[1:]):
            require(following == max(begin + 1, done), "Missing submission after viewer completion")
        return sum(max(0, done - begin - 1) for begin, done in pairs)
    drains = 0
    frame = pairs[0][0]
    for line in log.splitlines():
        if line.startswith("LIVE DRAIN"):
            item = re.fullmatch(r"LIVE DRAIN frame=(\d+)",line)
            require(item, "Malformed live viewer drain")
            current = int(item[1])
            drains += 1
        elif line.startswith("LIVE WALKERS "):
            if line.endswith(" pending=0"):
                continue
            current = int(line.split()[3].split("=")[1])
        elif line.startswith("PILOT CAMERA slot=0 mirror="):
            current = int(line.rsplit("=",1)[1])
        else:
            continue
        require(current==frame, "Unexplained or duplicated live camera gap")
        frame += 1
    require(frame==pairs[-1][1], "Missing final live viewer interval")
    return drains


PRELUDE_MARKERS = (
    ("panel", "Live issue panel verified "),
    ("history", "Live history verified "),
    ("solo", "Private solo save verified "),
    ("drill", "Watch drill verified "),
    ("input", "Watch input verified "),
    ("field", "Watch field verified "),
)


def viewer_waits(log, frames, cycles, *, prelude=None):
    """Ordinary CheckedWatch resumes its iterator only after both camera markers prove completion.
    Bind any verified live-issue prelude, then each poll to its renderer ordinal and its own pair.
    Credit a gap only as proven waiting frames."""
    require(prelude in (None, 0, 2, 3), "Invalid viewer prelude mode")
    require([int(row["cycle"]) for row in frames] == sorted(int(row["cycle"]) for row in frames),
            "Reordered viewer cycle")
    # Submit plans each pair from the live mirror before sending its cameras.
    mirrors, planned, markers = [], False, []
    for line in log.splitlines():
        if line.startswith("LANDSCAPE STATIC cube=False "):
            item = re.match(r"LANDSCAPE STATIC cube=False views=([12]) ", line)
            require(item and not planned, "Malformed or repeated viewer plan")
            mirrors.append(item[1] == "2")
            planned = True
        elif line.startswith("PILOT CAMERA slot=0 mirror="):
            require(planned, "Camera submission without its viewer plan")
            planned = False
        elif line.startswith("Watch openings "):
            require(not planned, "Watch openings interrupted a planned camera submission")
            markers.append(("openings", len(mirrors), line))
        else:
            for kind, prefix in PRELUDE_MARKERS:
                if line.startswith(prefix):
                    require(prelude is not None, "Unexpected live issue prelude in ordinary viewer log")
                    require(not planned, "Prelude marker interrupted a planned camera submission")
                    markers.append((kind, len(mirrors), line))
                    break
    require(not planned, "Missing or extra viewer submissions")
    field_slices = []
    if prelude is None:
        require(all(count == 0 for _, count, _ in markers), "Unexpected camera submissions before Watch openings")
        prelude_count = 0
    else:
        expected_markers = ["panel"] * 4 + ["history", "solo", "drill", "input"] + ["field"] * prelude + ["openings"]
        require([kind for kind, _, _ in markers] == expected_markers,
                "Missing, extra or reordered live issue prelude markers")
        counts = [count for _, count, _ in markers]
        p0, p1, p2, p3, history, solo, drill, single = counts[:8]
        require(p0 >= 5 and p1 == p0 + 3 and p2 == p1 + 3 and p3 == p2 + 3 and
                history > p3 and solo == history and drill == solo and single > drill,
                "Inconsistent live issue prelude camera counts")
        if prelude == 0:
            prelude_count = single
        else:
            fields = markers[8:8 + prelude]
            require(fields[0][1] == single, "Single field receipt disagrees with Watch input camera count")
            prev = drill
            for index, (_, end, line) in enumerate(fields):
                require(end > prev, "Missing camera submissions for prelude field trial")
                field_slices.append((prev, end, index > 0, line))
                prev = end
            prelude_count = prev
        require(counts[-1] == prelude_count, "Unexpected camera submissions between prelude and Watch openings")
    schedule = []
    for cycle in range(cycles + 1):
        group = [row for row in frames if int(row["cycle"]) == cycle]
        require(group and all(int(row["rendered"]) == prelude_count + len(schedule) + i + 1
                              for i, row in enumerate(group)),
                f"Unbound renderer ordinal or missing lobby submissions in cycle {cycle}")
        schedule.extend(group)
        schedule.extend([None] * LOBBY_SUBMISSIONS)
    require(len(schedule) == len(frames) + (cycles + 1) * LOBBY_SUBMISSIONS, "Unexpected viewer cycle")
    require(len(mirrors) == prelude_count + len(schedule), "Missing or extra viewer submissions")
    pairs = viewer_markers(log, mirrors)
    if prelude_count:
        for k in range(prelude_count):
            begin, done = pairs[k]
            following, ready = pairs[k + 1][0], max(begin + 1, done)
            require(following >= ready, "Prelude camera submission before viewer completion")
        from workspace import unique
        for start, end, crew, line in field_slices:
            data = json.loads(line[len("Watch field verified "):], object_pairs_hook=unique)
            cut_names = ("yard", "sweeping", "survey", "click", "down", "up",
                         "target", "delayed", "motion", "overview", "home") if crew else ("target", "motion")
            trial_frames = [pairs[k][0] for k in range(start, end)]
            pos = 0
            for name in cut_names:
                cut = data.get(name)
                frame = cut.get("frame") if isinstance(cut, dict) else None
                require(type(frame) is int, f"Malformed prelude field frame for {name}")
                while pos < len(trial_frames) and trial_frames[pos] < frame:
                    pos += 1
                require(pos < len(trial_frames) and trial_frames[pos] == frame,
                        f"Prelude field cut {name} does not match a submitted camera pair")
                pos += 1
    waits = dict.fromkeys(range(cycles + 1), 0)
    for i, row in enumerate(schedule):
        begin, done = pairs[prelude_count + i]
        require(row is None or int(row["pollFrame"]) == begin, "Poll did not submit its own camera pair")
        if i + 1 == len(schedule):
            break
        following, ready = pairs[prelude_count + i + 1][0], max(begin + 1, done)
        if row is not None and schedule[i + 1] is None:
            # FinishWalkers can hold the lobby handoff without a viewer event. Never credit it.
            require(following >= ready, "Lobby submission before viewer completion")
        else:
            require(following == ready, "Unexplained viewer gap")
            if row is not None:
                waits[int(row["cycle"])] += following - begin - 1
    return waits


def landscape_receipt(log, planar, digest, *, materials=False, cuts=False):
    require(not materials or digest not in MOTION, "Cannot mix motion and material treatments")
    if cuts:
        require(not materials and digest == CUT_INPUTS[0] and isinstance(planar, list) and
                len(planar) == len(CUT_NAMES) and all(type(v) is bool for v in planar) and
                planar[0] == planar[-1] and all(key not in WATER_REFLECTION or flag for key, flag in zip(CUT_INPUTS, planar)),
                "Missing regional mirror history or return")
        mirrors = (planar[0], *planar)
    elif digest in VARIABLE_MIRRORS:
        # The receiver mask remains a separate pixel test. Credit a cliff
        # transition only with a dry origin and return around a wet turn.
        require(isinstance(planar, (list, tuple)) and len(planar) == ARC_FRAMES and
                all(type(v) is bool for v in planar), "Missing mirror history")
        if digest == CLIFF:
            require(not planar[0] and planar[ARC_FRAMES//2] and not planar[-1],
                    "Missing cliff mirror transition or return")
        else:
            require(planar[-1], "Missing reveal mirror history or wet endpoint")
        mirrors = (planar[0], *planar)
    else:
        require(type(planar) is bool and (digest not in WATER_REFLECTION or planar), "Missing expected water reflection")
        mirrors = (planar,) * (ARC_FRAMES + 1 if digest == CONFLUENCE else MATERIAL_FRAMES + 1 if materials else 2)
    pairs = viewer_markers(log, mirrors)
    if digest in MOTION or materials or cuts:
        arc_work(log, pairs, mirrors, fixed=materials, cuts=cuts)
    return pairs


def viewer_markers(log, mirrors):
    pending, sent, finished = set(), set(), set()
    pairs = []
    first = None
    last_frame = last_begin = -1
    for line in log.splitlines():
        if not line.startswith("PILOT CAMERA "):
            continue
        hit = re.fullmatch(r"PILOT CAMERA slot=([03]) (mirror=(?:True|False) begin|marker=sent|proven=True) frame=(\d+)", line)
        require(hit, "Unexpected camera work")
        slot, action, frame = int(hit[1]), hit[2], int(hit[3])
        require(len(pairs) < len(mirrors), "Extra camera presentation")
        expected = {0, 3} if mirrors[len(pairs)] else {0}
        require(slot in expected, "Wrong landscape camera")
        require(frame >= last_frame, "Landscape camera events ran backwards")
        last_frame = frame
        if action.startswith("mirror="):
            if first is None:
                # The last callback can drain on the next presentation's frame.
                require(frame > last_begin, "Repeated landscape presentation frame")
                first = last_begin = frame
            require(action == f"mirror={slot == 3} begin" and frame == first and slot not in pending and not finished, "Overlapping camera work")
            require(slot==3 or len(expected)==1 or 3 in sent, "Main camera before its planned mirror")
            pending.add(slot)
        elif action == "marker=sent":
            require(frame == first and slot in pending and slot not in sent, "Unpaired camera marker")
            sent.add(slot)
        else:
            require(sent == expected and slot in pending and frame >= first, "Unproven camera completion")
            pending.remove(slot)
            finished.add(slot)
            if finished == expected:
                pairs.append((first, frame))
                first = None
                finished.clear()
                sent.clear()
    require(len(pairs) == len(mirrors) and first is None, "Missing or extra camera presentations")
    return pairs


def arc_routing(route, reflected, *, idle=False):
    # At a grazing reveal the water can reflect the bank before it reflects
    # any plants. Check colour against routed components, never a camera flag.
    groups = re.search(r" components=(\d+) directOnly=(\d+) reflectedOnly=(\d+) shared=(\d+) "
                       r"shadowOnly=(\d+) crossShadows=(\d+) rejectedAfterSelection=\d+ ", route)
    work = re.search(r" submittedRows=([1-9]\d*) draws=([1-9]\d*) indices=([1-9]\d*) casterIndices=(\d+) ", route)
    coverage = re.search(r" directColorIndices=(\d+) reflectedColorIndices=(\d+) "
                         r"directCasterIndices=\d+ reflectedCasterIndices=(\d+)(?: |$)", route)
    require(groups and work and coverage, "Incomplete plant routing")
    total, direct, mirror, both, shadow, cross = map(int, groups.groups())
    mirrored = int(coverage[2]) > 0
    require(total == direct + mirror + both + shadow and total + cross == int(work[1]) and
            (int(coverage[1])>0)==(direct+both>0) and
            (direct+both>0 or (idle and reflected and mirrored)) and mirrored == (mirror + both > 0) and
            (reflected or (not mirrored and int(coverage[3]) == 0)),
            "Missing or unexpected clipped direct/reflection routing")
    return (*work.groups(), mirrored)


def arc_work(log, pairs, mirrors, *, fixed=False, cuts=False):
    # A count alone can credit a neighbouring pair. Bind the measured work to
    # each submission in producer order. Only the two completions can swap.
    prefixes = ("PILOT GROUND ", "LANDSCAPE STATIC ", "PILOT PLANTS ",
                "PILOT PLANT ROUTING ", "PILOT CAMERA ")
    events = (line for line in log.splitlines() if line.startswith(prefixes))

    def take(prefix):
        line = next(events, "")
        require(line.startswith(prefix), "Missing or misplaced arc event " + prefix)
        return line

    start = re.fullmatch(r"PILOT GROUND submitted frame=(\d+) managed=\d+", take("PILOT GROUND submitted "))
    proof = re.fullmatch(r"PILOT GROUND proved=2 scratch=released frame=(\d+)", take("PILOT GROUND proved="))
    require(start and proof and int(start[1]) <= int(proof[1]) <= pairs[0][0], "Unproven ground before arc")
    saw_reflected_colour = False
    original = None
    for (begin, _), reflected in zip(pairs, mirrors):
        slots = (3, 0) if reflected else (0,)
        scene = take(f"LANDSCAPE STATIC cube=False views={len(slots)} ")
        selection = take("PILOT PLANTS sites=")
        route = take(f"PILOT PLANT ROUTING mirror={reflected} ")
        work = arc_routing(route, reflected)
        saw_reflected_colour |= work[4]
        direct = take("PILOT PLANTS PACKED ")
        if fixed:
            state = scene, selection, route, direct
            require(original in (None, state), "Geometry, routing or allocation changed in material study")
            original = state
        v = {key:int(value) for key,value in re.findall(r"(\w+)=(\d+)(?: |$)",route)}
        packed = watch_experiment.packed_plants(direct,v["directOnly"],v["reflectedOnly"])
        require(packed.groups()[:4] == work[:4], "Packed work does not match arc route")
        for slot in slots:
            take(f"PILOT CAMERA slot={slot} mirror={slot == 3} begin frame={begin}")
            take(f"PILOT CAMERA slot={slot} marker=sent frame={begin}")
        # landscape_receipt already checked each active slot and completion frame.
        for _ in slots:
            take("PILOT CAMERA ")
    require(next(events, None) is None, "Extra arc work")
    require(fixed or cuts or saw_reflected_colour, "No reflected plant colour along the wet arc")
    if cuts:
        cut_work(log, batch=True)


def cut_work(log, *, batch):
    # One retained array per uninterrupted cut sequence. Check every growth
    # against the submitted rows and keep the original work comparison exact.
    lines = re.findall(r"^(?:LANDSCAPE STATIC |PILOT PLANTS |PILOT PLANT ROUTING ).*$", log, re.M)
    require(len(lines) == 4 * (len(CUT_NAMES)+1 if batch else 2), "Incomplete regional submissions")
    charges, high = [], 0
    for offset in range(0, len(lines), 4):
        scene, selection, route, packed = lines[offset:offset+4]
        measured = re.match(r"PILOT PLANTS PACKED rows=(\d+) .*? allocatedPoseBytes=(\d+) ", packed)
        require(measured, "Missing regional storage receipt")
        demand = int(measured[1])
        require(0 < demand <= PLANT_MAP_ROWS, "Invalid regional pose count")
        if demand > high:
            high = demand if not high else min(1 << (demand-1).bit_length(),
                                                demand + PLANT_COMMAND_ROWS, PLANT_MAP_ROWS)
        require(int(measured[2]) == high * PLANT_MATRIX_BYTES, "Unexpected retained regional pose storage")
        charges.append((scene, selection, route, re.sub(r" allocatedPoseBytes=\d+", "", packed)))
    require(charges[0] == charges[1] == charges[-1], "Regional submission drift on settle or restoration")
    return charges[1:]


def arc_camera(i, digest):
    # Reconstruct the world-space lens independently of the player and its row.
    require(digest in MOTION and type(i) is int and 0 <= i < ARC_FRAMES, "Unexpected motion sample")
    def ease(t):
        return t*t*(3-2*t)
    last = ARC_FRAMES-1
    push = ease(i/last)
    if digest == CLIFF:
        # Independent surveyed heights at the two fixed command witnesses.
        # BoardLibraryChecks also measures both on the compact seed before a render.
        u = ease(1 - abs(2*i/last - 1))
        x, y, z = 381, 9.933 + 1.092083 + (37.663 - 9.933)*u, 405 + 8*u
        distance, pitch, yaw = 34.992081, 37.112202, -10.144422
    elif digest == REVEAL:
        start = (-12, 9.301083, 300, 35, 48, -22)
        end = (130, 1.3, 389, 133, 47, -10)
        x, y, z, distance, pitch, yaw = (a+(b-a)*(push**2 if j < 3 else push)
                                         for j, (a, b) in enumerate(zip(start, end)))
    else:
        turn = ease(min(i, last-i)/(last/2))
        x, y, z, distance = 42+24*turn, 0, 450+5*turn, 315-42*push
        pitch, yaw = 58-3*push, -9+5*turn
    pose = (x, y, z, distance, pitch, yaw)
    return pose, landscape_eye(*pose)


def landscape_eye(x, y, z, distance, pitch, yaw):
    from math import radians, cos, sin
    horizontal = distance*cos(radians(pitch))
    return x-horizontal*sin(radians(yaw)), y+distance*sin(radians(pitch)), z-horizontal*cos(radians(yaw))


def motion_source(entry, digest, seed, compact):
    cliff = digest == CLIFF
    pose = list(arc_camera(0, digest)[0])
    if cliff:
        pose[1] = 0  # the command file supplies lift, the actual survey supplies height
    return (entry["seed"] == seed == (615 if cliff else 905595137) and compact is cliff and
            entry["name"] == ("command" if cliff else "overview") and entry["pose"] == pose and
            entry["arc"] == MOTION[digest] and entry["lift"] == (1.092083 if cliff else 0))


def motion_pixels(rows, digest):
    # An exact reverse may reproduce a frame at the same pose. Its own
    # submission, camera completion and fresh readback are still required.
    seen = {}
    for i, row in enumerate(rows):
        pose = min(i, ARC_FRAMES-1-i) if digest == CLIFF else i
        require(seen.setdefault(row["pixelsSha256"], pose) == pose, "Repeated motion pixels")


def checked_study(raw):
    from workspace import unique
    require(len(raw) <= 1024, "Oversized landscape inputs")
    look = json.loads(raw, object_pairs_hook=unique)
    fields = {"schema","sky","heath","grove","succession","receiver"}
    require(isinstance(look, dict) and set(look) in (fields, fields | {"groveAlternatives"}, fields | {"turns"},
                                                   fields | {"turns","cuts"}) and
            type(look["schema"]) is int and look["schema"] == 2 and look["sky"] in ("Day","Low","Angled","High","Rain","Overcast") and
            type(look["receiver"]) is int and look["receiver"] in (0,1,2) and
            all(isinstance(look[k],list) and len(look[k]) == 4 for k in ("heath","grove")) and
            all(type(f) in (int,float) and -1 <= f <= 1 for f in look["heath"]+look["grove"]+[look["succession"]]) and
            (look["receiver"] == 0 or look["sky"] == "Day" and not look["succession"] and not any(look["heath"]+look["grove"])),
            "Invalid terrain study")
    if "turns" in look:
        order = look["turns"]
        require(isinstance(order,list) and len(order)==4 and
                all(type(v) is int and 1 <= v <= 3 for v in order) and not look["receiver"] and
                not look["succession"] and not any(look["heath"]+look["grove"]),
                "Unknown or mixed landscape rotation")
    if "cuts" in look:
        cuts = look["cuts"]
        require(look["sky"] == "Day" and isinstance(cuts, list) and len(cuts) == 2 and
                all(isinstance(text, str) and stops.sha(text.encode("utf-8")) == key
                    for text, key in zip(cuts, CUT_INPUTS[1:])), "Changed or unmeasured regional cuts")
    if "groveAlternatives" in look:
        choices = look["groveAlternatives"]
        require(look["sky"] == "Day" and not look["receiver"] and not look["succession"] and
                not any(look["heath"]+look["grove"]) and isinstance(choices, list) and len(choices) == 2,
                "Need two material alternatives from ordinary daylight")
        vectors = [look["grove"]]
        for choice in choices:
            require(isinstance(choice, dict) and set(choice) == {"grove"} and isinstance(choice["grove"], list) and
                    len(choice["grove"]) == 4 and all(type(v) in (int,float) and -1 <= v <= 1 for v in choice["grove"]) and
                    all(any(abs(a-b) > 2e-5 for a,b in zip(choice["grove"], prior)) for prior in vectors),
                    "Invalid or repeated grove alternative")
            vectors.append(choice["grove"])
    return look


def check_cut_origin(seed, compact, digest):
    require(seed == 905595137 and compact is False and digest == CUT_INPUTS[0] and
            all(LANDSCAPE_STILLS[key] == seed for key in CUT_INPUTS), "Unapproved regional camera sequence")


def locked_study(args):
    if not hasattr(args, "landscape_study"):
        return dict(schema=2,sky="Day",heath=[0]*4,grove=[0]*4,succession=0,receiver=0)
    raw = stops.read(Path(args.landscape_study))
    require(stops.sha(raw) == args.study_sha256,"Study changed")
    study = checked_study(raw)
    if "cuts" in study:
        check_cut_origin(args.seed, args.compact, args.landscape_sha256)
    return study


def study_region(turn, x, z):
    # Independent double precision check of the world-space field. The pivot
    # samples each family in the same order as the private study payload.
    import math
    if not turn:
        return 0
    k = turn - (x+.4*z)/260 - .52*math.sin(x/238+z/106) - .25*math.cos(x/133-z/211)
    i = math.floor(k)
    u = min(1, max(0, (k-i-.34)/.32))
    f = u*u*(3-2*u)
    return (i%3-1)*(1-f) + ((i+1)%3-1)*f


def observed_study(row, look, digest):
    mode = look["sky"]
    wet = mode == "Rain"
    cloud = wet or mode == "Overcast"
    light = ((-.063102802,.889433288,-.129379918,-.433805600) if mode == "Angled"
             else (-.142719685,.849826466,-.292618719,-.414488062) if mode == "High"
             else (-.001329069,.989543021,-.143942207,-.009136798) if mode == "Low"
             else (-.065769323,.931794727,-.215121763,-.284878237))
    def same(got, expected):
        return all(abs(got[a]-value)<1e-5 for a,value in zip("xyzw",expected))
    turns = look.get("turns",[0]*4)
    for name, turn in zip("xyzw",turns):
        require(all(isinstance(row.get(k),dict) and type(row[k].get(name)) in (int,float)
                    for k in ("turns","region")) and
                row["turns"][name] == turn and -1 <= row["region"][name] <= 1 and
                abs(row["region"][name] - study_region(turn,row["centre"]["x"],row["centre"]["z"])) < .00005,
                "Landscape rotation or region did not reach the renderer")
    require(row["study"] == digest and row["treatment"] == mode and row["receiver"] == look["receiver"] and
            abs(row["succession"]-look["succession"]) < 1e-5 and same(row["heath"],look["heath"]) and
            same(row["grove"],look["grove"]) and
            same(row["climate"],[1,1,0,0] if wet else [0,0,0,0]) and
            row["rainVertices"] == (110592 if wet else 0) and
            type(row["cloud"]) in (int,float) and row["cloud"] == int(cloud) and
            abs(row["bank"]-(.16 if cloud else .08)) < .0001 and
            abs(row["weatherEV"]-(-.25 if wet else 0)) < .0001 and
            abs(row["sun"]-(2.7448 if cloud else 3.76)) < .001 and
            min(sum((row["key"][a] - s*q)**2 for a,q in zip("xyzw",light)) for s in (-1,1)) < 1e-8,
            "Study did not reach the renderer")


def material_match(rows, fresh=None):
    _restored(rows, fresh, cuts=False)


def _restored(rows, fresh, *, cuts):
    # Only the admitted factor may change. Require exact RGB, PNG and state
    # restoration even before separate launches have established parity.
    fields = {"frameSha256","pixelsSha256"}
    fields.update(("input","centre","eye","distance","pitch","yaw","planar","region") if cuts else ("grove",))
    label = "Regional cuts" if cuts else "Material study"
    def fixed(row):
        return {k:v for k,v in row.items() if k not in ("name","frame","submissions","study")}
    def scene(row):
        return {k:v for k,v in fixed(row).items() if k not in fields}
    require(len(rows) == (len(CUT_NAMES) if cuts else MATERIAL_FRAMES) and all(scene(row) == scene(rows[0]) for row in rows) and
            len({row["pixelsSha256"] for row in rows}) == 3 and fixed(rows[0]) == fixed(rows[-1]),
            label + " drifted, repeated pixels or did not restore")
    if fresh is not None:
        require(len(fresh) == 3 and list(map(fixed, fresh)) == list(map(fixed, rows[:3])),
                label + " differs from independent fresh controls")


def landscape_frames(folder, entry, record, args, intended, size, log):
    from workspace import unique
    terrain_uploads(log, live=False)
    digest = args.landscape_sha256
    moving = digest in MOTION
    look = locked_study(args)
    wet = look["sky"] == "Rain"
    materials = "groveAlternatives" in look
    cuts = "cuts" in look
    require(getattr(args,"material_triad",False) is materials and not (materials and moving),
            "Unapproved material sequence")
    rows = record.get("frames") if moving or materials or cuts else [record]
    count = ARC_FRAMES if moving else MATERIAL_FRAMES if materials else len(CUT_NAMES) if cuts else 1
    require(isinstance(rows, list) and len(rows) == count, "Incomplete landscape capture")
    if cuts:
        require(set(record) == {"frames"}, "Unexpected regional sequence")
        cameras = [entry, *(json.loads(text, object_pairs_hook=unique) for text in look["cuts"]), entry]
        _restored(rows, None, cuts=True)
    if materials:
        require(set(record) == {"frames"}, "Unexpected material sequence")
        treatments = (look, *[dict(look, **v) for v in look["groveAlternatives"]], look)
        material_match(rows)
    if moving:
        require(set(record) == {"frames"} and motion_source(entry, digest, args.seed, args.compact),
                "Unexpected motion source")
        motion_pixels(rows, digest)
    shots = []
    for index, row in enumerate(rows):
        name = CUT_NAMES[index] if cuts else f"arc-{index:03}" if moving else f"material-{index}" if materials else entry["name"]
        source = CUT_INPUTS[index] if cuts and index < len(CUT_INPUTS) else digest
        require((row["name"], row["seed"], row["input"], row["sky"], row["tick"]) ==
                (name, args.seed, source, "Rain" if wet else "Day", 7230 if wet else 0) and row["submissions"] == index+2 and
                row["skyOnly"] is True and type(row["planar"]) is bool and (digest != CONFLUENCE or row["planar"]) and
                (row["width"], row["height"]) == size and row["sun"] > 0 and
                row["build"] and row["build"] == rows[0]["build"] and row["board"] and abs(row["fov"] - 39) < .001,
                "Unconfirmed landscape activation " + name)
        landscape_identity(row, args.seed, args.compact, source, intended)
        observed_study(row, treatments[index] if materials else look, getattr(args,"study_sha256",""))
        if moving:
            p, eye = arc_camera(index, digest)
        else:
            lens = cameras[index] if cuts else entry
            p = lens["pose"]
            landscape_lens_extent(lens, intended)
            eye = landscape_eye(p[0], row["centre"]["y"], *p[2:])
        require(all(abs(row["eye"][a]-e) < .002 for a,e in zip("xyz",eye)), "Landscape eye drift " + name)
        require(all(abs(row["centre"][a]-p[i]) < .002 for i,a in enumerate("xyz")
                    if moving or a != "y" or lens["name"] == "overview") and
                abs(row["distance"]-p[3]) < .002 and abs(row["pitch"]-p[4]) < .002 and
                abs((row["yaw"]-p[5]+180) % 360-180) < .002, "Landscape pose drift " + name)
        shots.append(dict(name=name, action="seek" if cuts or index == 0 else "continue"))
    mirrors = [row["planar"] for row in rows] if cuts or digest in VARIABLE_MIRRORS else rows[0]["planar"]
    pairs = landscape_receipt(log, mirrors, digest, materials=materials, cuts=cuts)
    evidence = stops.readback_evidence(folder, log, shots, rows, size)
    if moving or materials or cuts:
        require(evidence["mode"] == "async", "Unproven sequence readback")
        audit = stops.read(folder/"readback.jsonl")
        require(stops.sha(audit) == evidence["audit"] and len(audit.splitlines()) == len(rows),
                "Sequence readback audit changed")
        for index, (row, raw) in enumerate(zip(rows, audit.splitlines()), 1):
            published = json.loads(raw, object_pairs_hook=unique)["published"]
            require(row["frame"] >= pairs[index][1] and
                    (index == len(rows) or published < pairs[index+1][0]), "Readback crossed the next presentation")
    for row in rows:
        stops.decode(folder, row, size)
    return evidence


def verify_material_parity(batch, baseline, first, second):
    return _verify_landscape_parity((batch, baseline, first, second), cuts=False)


def verify_cut_parity(batch, command, heath, bank):
    return _verify_landscape_parity((batch, command, heath, bank), cuts=True)


def _verify_landscape_parity(paths, *, cuts):
    """Only matching, separately launched current controls qualify this static comparison."""
    from workspace import unique
    from stage_smoke import fresh_survey, survey_contract
    contract = None
    folders = [Path(p).resolve(strict=True) for p in paths]
    require(len(set(folders)) == 4, "Need independent launch folders")
    rows, shared = [], None
    for index, folder in enumerate(folders):
        def load(name):
            return json.loads(stops.read(folder/name), object_pairs_hook=unique)
        config, summary, record = load("case.json"), load("summary.json"), load("landscape.json")
        args = argparse.Namespace(**config)
        run, extras = watch_defaults.launched(folder, args)
        require(args.output == str(folder) and args.landscape == str(folder/"landscape-input.json") and
                stops.sha(read_landscape_camera(Path(args.landscape))) == args.landscape_sha256 and args.landscape_sha256 not in MOTION and
                getattr(args,"material_triad",False) is (not cuts and index == 0) and
                getattr(args,"landscape_study",None) == (None if not cuts and index == 1 else str(folder/"landscape-study.json")) and
                getattr(args, "landscape_cases_sha256", None) == LANDSCAPE_CASES_SHA256 and
                stops.sha(stops.read(LANDSCAPE_CASES)) == LANDSCAPE_CASES_SHA256 and
                digest(folder/"case.json") == summary["case"] and record == summary["landscape"],
                "Missing landscape control or changed case")
        log = stops.read(folder/"unity.log").decode(errors="replace")
        size = args.width, args.height
        if contract is None:
            contract = survey_contract(ROOT)
        intended = fresh_survey(ROOT, compact=args.compact, contract=contract)
        entry, _ = landscape_camera(read_landscape_camera(Path(args.landscape)), args.seed, args.compact)
        require(getattr(args, "landscape_plant_subject", False) is (args.landscape_sha256 in LANDSCAPE_STILLS),
                "Changed historical landscape subject")
        audit = landscape_frames(folder, entry, record, args, intended, size, log)
        _, scenes = watch_defaults.scene_targets(log, size)
        require(scenes and all((s["width"],s["height"]) == size and s["scale"] == 1 for s in scenes) and
                audit["mode"] == "async" and audit == summary["readback"] and scenes == summary["scenes"],
                "Changed scene or readback")
        settings = {k:v for k,v in config.items() if k not in
                    ("output","landscape","landscape_study","study_sha256","material_triad","timeout")}
        trace = stops.read(folder/"player-memory.jsonl").splitlines()
        require(trace and all(max(json.loads(line)[1:]) < isolation.PLAYER_STOP_BYTES for line in trace),
                "Memory changed outside the verified bounds")
        if cuts:
            study = locked_study(args)
            require(("cuts" in study) is (index == 0) and args.landscape_sha256 == CUT_INPUTS[max(0,index-1)] and
                    size == (1920,1080) and args.configuration == "defaults" and args.graphics == "native" and
                    args.lobby and not args.record and args.view == "all" and not args.replay and not args.workload,
                    "Unexpected fresh regional control")
            settings.pop("landscape_sha256")
            settings["rotation"] = {k:v for k,v in study.items() if k != "cuts"}
            plants = watch_experiment.routed_plants(log)
            require(plants["viewerRows"] > 0 and not plants["emptyPasses"] and not plants["probeRows"],
                    "Missing regional viewer work")
            geometry = cut_work(log, batch=index == 0)
            if index == 0:
                expected = geometry
            else:
                require(geometry == [expected[index-1]], "Regional work differs from fresh launch")
        else:
            geometry = re.findall(r"^(?:LANDSCAPE STATIC |PILOT PLANTS |PILOT PLANT ROUTING ).*$", log, re.M)
            require(geometry and geometry == geometry[:4] * (MATERIAL_FRAMES+1 if index == 0 else 2),
                    "Material geometry changed outside the verified bounds")
        identity = (settings, summary["player"], run["architecture"], run["backend"], extras, scenes,
                    run["environment"].get("MERIDIAN_JOB_WORKERS"), None if cuts else geometry[:4])
        require(shared in (None,identity), "Non-equivalent landscape launches")
        shared = identity
        rows.append(record)
    _restored(rows[0]["frames"], rows[1:], cuts=cuts)
    return [row["pixelsSha256"] for row in rows[1:]]


def live_history(log):
    checks = re.findall(r"^Live history verified held=(\d+) rewind=(\d+) live=(\d+) viewer=(\d+)$", log, re.M)
    require(len(checks) == 1, "Missing or repeated live history control")
    held, rewind, live, viewer = map(int, checks[0])
    require(held == rewind + 1 and live > held and viewer == 0, "Incorrect historical perspective or stalled live simulation")
    return dict(held=held, rewind=rewind, live=live, viewer=viewer)


def workload_clock(text, reference, cycles, snapshots):
    """WatchDiagnostics stamps the full staged loop on a separate Stopwatch clock."""
    lines = [s for s in text.splitlines() if s.startswith(("Watch validated", "Watch costs"))]
    if not lines:
        for cycle in cycles:
            cycle["liveLoop"] = dict(status="missing")
        return dict(status="missing")
    require(len(lines) == len(cycles)+2 and lines[0].startswith("Watch validated ") and
            all(s.startswith("Watch costs ") for s in lines[1:]), "Incomplete or reordered Watch costs")
    validation, = watch_defaults.probes(lines[0], "Watch validated ", "hash canonical start ticks frequency")
    watch_defaults.numbers(validation, ("ticks", "frequency"))
    hz = validation["frequency"]
    require(validation["hash"] == reference["sourceSha256"] and
            validation["canonical"] == reference["canonicalHash"] and
            validation["start"] == reference["openingFingerprint"], "Unbound Watch validation clock")
    require(0 < hz < 2**63 and 0 <= validation["ticks"] < 2**63 and
            all(row["ClockFrequency"] in (0, hz) for row in snapshots), "Invalid Watch Stopwatch clock")
    costs = watch_defaults.probes("\n".join(lines[1:]), "Watch costs ",
                                  "cycle opening restoreAndSetup live verifyAndSave")
    steps = reference["activity"]["steps"]
    for i, row in enumerate(costs):
        fields = ("restoreAndSetup", "live", "verifyAndSave")
        watch_defaults.numbers(row, fields)
        require(row["cycle"] == str(i) and row["opening"] == reference["openingFingerprint"] and
                row["live"] > 0 and all(row[k] < 2**63 for k in fields), "Invalid Watch cycle costs")
        if i:
            cycle = cycles[i-1]
            live = row["live"] / hz
            require(cycle["cycle"] == i and cycle["pollSpan"]["ticks"] == steps and
                    live >= cycle["pollSpan"]["seconds"], "Watch live loop disagrees with observed polls")
            cycle["liveLoop"] = dict(status="measured", ticks=steps, seconds=live,
                                     simulationTicksPerSecond=steps / live,
                                     restoreAndSetupSeconds=row["restoreAndSetup"] / hz,
                                     verifyAndSaveSeconds=row["verifyAndSave"] / hz)
    return dict(status="measured", frequency=hz, validationSeconds=validation["ticks"] / hz)


def walker_periods(folder, result, snapshots):
    """Use the comparison reader's submission, family, contact and residency proofs."""
    import compare_measurements
    verifier = Path(compare_measurements.__file__)
    result["harness"]["inputs"][verifier.name] = digest(verifier)
    cycles = result["cycles"]
    pacing = [dict(c["pollSpan"], cycle=c["cycle"]) for c in cycles]
    counts = result["configurationComparison"]["executions"]["walkerSnapshots"]
    # Auxiliary counters are cumulative like the storage totals. Never
    # subtract last-submission markers, gauges or unrelated report schemas.
    # RidgeMetalWalkers subscribes to camera completion only during
    # verification. Production snapshots carry default zeros for these fields.
    extra = ("RepeatedFallbacks", "Errors")
    try:
        require(all(row.keys() == snapshots[0].keys() and
                    all(type(row.get(k)) is int and 0 <= row[k] < 2**63 for k in extra)
                    for row in snapshots), "Changed or incomplete walker snapshot schema")
        require(all(k not in row or type(row[k]) is int and row[k] == 0 for row in snapshots
                    for k in ("MainRendered", "MirrorRendered")), "Unexpected production walker camera evidence")
        _, periods = compare_measurements.live_walkers(folder, result, counts, pacing)
        for period, before, after in zip(periods, snapshots[:-1], snapshots[1:], strict=True):
            delta = {k: after[k] - before[k] for k in extra}
            require(min(delta.values()) >= 0 and delta["RepeatedFallbacks"] <= period["Fallbacks"],
                    "Inconsistent supplementary walker counters")
            for k in ("Frames", "Fallbacks", "Busy", "Dispatches", "Commands", "Enrolled", "RedrawFrames", "RedrawRows"):
                delta[k] = period[k]
            for k in ("RepeatedFrames", "RetainedInputFrames", "RetainedInputRows", "RetainedPoses",
                      "RetainedSelections", "NativeDirtyRows", "BytesUploaded", "BytesCopied", "PatchRows",
                      "SharedInputBytes", "NativeMirrors", "ReleasedMirrors", "PageMarkers", "TailMarkers",
                      "LateInvalidations", "Readbacks", "Fences", "BytesRead"):
                delta[k] = period["residency"][k]
            period["delta"] = delta
    except ValueError as problem:
        # A valid ordinary view may have contacts but no eligible walkers.
        # Keep comparison admission strict without inferring a sampled path.
        for cycle in cycles:
            cycle["walkers"] = dict(status="unverified", reason=str(problem))
        return
    for cycle, period in zip(cycles, periods, strict=True):
        cycle["walkers"] = dict(status=period["path"], lastSubmission=period["lastSubmission"],
                                delta=period["delta"])


def menu_roll(log, fields, contract):
    deployments, asked, assigned = watch_defaults.opening(log, fields, None)
    # A current label or matching camera alone cannot establish a new board.
    rows=[s for s in log.splitlines() if s.startswith("LIVE MENU ")]
    require(len(rows)==1,"Missing or ambiguous fresh menu action")
    entry=re.fullmatch(r"LIVE MENU draws=(-?\d+),(-?\d+) requested=(\d+) starts=(\d+) board=([0-9A-F]{8}) stamp=([0-9A-F]{16}) "
                       r"expected=([0-9A-F]{8}) expectedStamp=([0-9A-F]{16}) "
                       r"width=(\d+) height=(\d+) version=(\d+) rules=([0-9A-F]{8}) guard=(\d+) "
                       r"cliffs=([1-9]\d*) reaches=([1-9]\d*)",rows[0])
    require(entry, "Malformed ordinary menu receipt")
    first,second,requested,starts,board,stamp,expected,fresh,width,height,version,rules,guard,cliffs,reaches=entry.groups()
    draws = [int(first),int(second)]
    require(all(-(1<<31)<=d<(1<<31) for d in draws) and
            fields["seed"]==str(draws[0]&0x7fffffff) and
            fields["requested"]==requested and int(requested)==asked and
            fields["starts"]==starts and int(starts)==assigned < deployments and
            fields["board"]==board==expected==survey_code(stamp) and fields.get("stamp")==stamp==fresh and
            fields["rules"]==rules and fields["survey"]==version and
            tuple(map(int,(width,height,version,guard)))==
            tuple(contract[k] for k in ("width","height","version","guardSpeedMmPerSecond")),
            "Menu draw, deployment, actual dimensions, current survey or rules mismatch")
    return dict(draws=draws, requested=int(requested), starts=int(starts), width=int(width), height=int(height),
                survey=int(version), board=board, surveyStamp=stamp, rules=rules,
                cliffs=int(cliffs), reaches=int(reaches))


def live_result(folder, args, player):
    lines = (folder / "player.txt").read_text().splitlines()
    pairs = re.findall(r"\b(\w+)=(\S+)", "\n".join(lines))
    from workspace import unique
    fields = unique(pairs)
    require(survey_code(fields.get("stamp")) == fields.get("board"), "Missing or inconsistent live survey stamp")
    expected = dict(pov=stops.viewpoint(args.view, bool(args.workload)), lobby=args.lobby,
                    speedTenths=args.speed, warmupTicks=args.warmup_ticks)
    ticks, warmup = args.ticks, args.warmup_ticks
    if args.workload:
        reference = bind_workload(args, folder)
        expected.update({key: reference[key] for key in (
            "seed", "board", "survey", "rules", "rate", "seats", "paired", "draw", "active", "startTick",
            "firstApplied", "openingFingerprint", "sourceSha256")})
        expected["stamp"] = reference["surveyStamp"]
        ticks = warmup = reference["endTick"]
    else:
        expected.update(west=args.west, requested=args.starts, seed=args.seed, compact=int(args.compact))
    fresh = getattr(args,"fresh_menu",False)
    if fresh:
        del expected["requested"], expected["seed"]
    require(all(fields.get(k) == str(v) for k, v in expected.items()), "Live player disagrees with the request")
    require(fields.get("cpuTimerFrequency", "").isdigit(), "Missing CPU timer frequency")
    desk = allocation = None
    if hasattr(args, "allocation_only"):
        allocation_settings(args)
        allocation = ((folder/"unity.log").read_text(errors="replace"), fields["board"], fields["stamp"])
    if getattr(args,"live_desk",False):
        log=(folder/"unity.log").read_text(errors="replace")
        if fresh:
            from stage_smoke import fresh_survey, survey_contract, verify_menu_recording
            snapshot=survey_contract(ROOT)
            contract=fresh_survey(ROOT, contract=snapshot)
            menu=menu_roll(log,fields,contract)
            require(watch_defaults.profile(log,True)[0]==contract["localDefaults"],
                    "Live menu settings differ from sealed production defaults")
        else:
            require(fields["stamp"] == landscape_stamp(args.seed,args.compact), "Unexpected live desk survey")
        desk = (log,fields["board"],fields["stamp"])
    pressure_staged = getattr(args, "field_pressure_staged", False)
    require(type(pressure_staged) is bool and (not pressure_staged or
            args.verify_field_orders and bool(getattr(args, "field_pressure_sha256", None))),
            "Staged field pressure requires --field-pressure and functional --verify-field-orders")
    prelude = None
    if args.verify_live_issues:
        prelude = 0 if not args.verify_field_orders else 3 if getattr(args, "field_pressure_sha256", None) else 2
    result = analyze(folder, args.cycles, ticks, warmup, rate=int(fields["rate"]), speed=args.speed,
                     frequency=int(fields["cpuTimerFrequency"]),
                     functional=short_workload(args) or desk is not None or allocation is not None,
                     desk=desk, allocation=allocation, desk_interval=getattr(args,"desk_interval",False),
                     prelude=prelude)
    seats = stops.seat_rows(folder / "seats.csv", stops.live_roster(fields), args.cycles, ticks, warmup, fresh_menu=fresh)
    raw = ["case.json", "invocation.json", "player.txt", "seats.csv", "memory.csv", "frames.csv", "unity.log"]
    result["device"], result["configurationComparison"], result["features"] = watch_defaults.observe(folder, args, fields)
    if hasattr(args, "same_opening"):
        assigned = getattr(args, "same_opening_starts", None)
        draws = getattr(args, "same_opening_paired_draws", None)
        require(type(draws) is int and 0 < draws < 2**31 and
                type(assigned) is int and 0 <= assigned < draws and
                fields.get("privateOpening") == args.same_opening_sha256 and
                fields.get("initialState") == args.initial_state and
                fields.get("starts") == str(assigned) and
                fields.get("pairedDraws") == str(draws) and
                digest(folder / "origin.bin").upper() == args.same_opening_sha256,
                "Watch did not use the worker opening")
        raw.append("origin.bin")
    raw.extend(f"walkers-{cycle}.json" for cycle in range(args.cycles + 1))
    trace = result["device"]["overrides"].get("CROSSING_GPU_TAGS")
    if allocation is not None:
        require(not result["device"]["overrides"], "Unexpected allocation control override")
        result["liveMemory"] = live_memory(stops.read(folder/"player-memory.jsonl"))
        raw.append("player-memory.jsonl")
    require(trace in (None, "0", "1"), "Invalid Metal trace request")
    files = ("gpu-info.json", "metal.csv")
    if trace == "1" and "CROSSING_GPU_CONTROL" not in result["device"]["overrides"]:
        files += ("frame-gpu.csv",)
    else:
        require(not (folder / "frame-gpu.csv").exists() and not (folder / "frame-gpu.csv").is_symlink(),
                "Unexpected Watch frame ledger")
    for name in files:
        evidence = folder / name
        require(not evidence.is_symlink() and
                (evidence.is_file() if trace == "1" else not evidence.exists()),
                f"Missing or unexpected Metal trace file {name}")
    if trace == "1":
        result["taggedBuffers"] = watch_graphics.clock(folder, lines, args.cycles)
        frame_clock = result["taggedBuffers"].pop("queueFrames", None)
        if frame_clock is not None:
            result["queueFrames"] = frame_clock
        raw.extend(files)
    result.update(player=lines, seats=seats, playerSha256=player, harness=harness())
    if args.record:
        recordings = [f"cycle-{i}.rcm" for i in range(args.cycles + 1)]
        result["recordings"] = [digest(folder / path) for path in recordings]
    if args.workload:
        result["workload"] = check_workload(folder, args, reference, seats, result["recordings"])
        result["activity"] = reference["activity"]
        result["population"] = reference["population"]
        raw.extend(["workload.json", "workload.csv"])
        result["workloadKind"] = reference.get("kind", "active-roster")
        if result["workloadKind"] == "movement":
            result["movement"] = {key: reference[key] for key in MOVEMENT_COLUMNS}
            result["notes"].append("Staged human orders only. All opening workers travel on every step and return "
                                   "to their starts. This does not test AI, combat or economy.")
        else:
            result["notes"].append("Staged live AI. Duration starts at tick 1 before any recorded decisions.")
            result["notes"].append("Opening mobiles only. Actors count travel, fire, economy dispatch or accepted AI orders "
                                   "once per lifetime. Sensing counts final observers separately.")
    elif args.record:
        result["ordinary"] = check_ordinary(folder, args, fields, seats, result["recordings"])
        raw.append("ordinary.csv")
        result["notes"].append("Ordinary population is measured on the verified post-clock replay.")
    if args.record:
        result["notes"].append("Population counts live on-map units, completed buildings and foundations once by owner. "
                               "Housed, in transit, queued or reserved are separate. Refits are a subset of the queue. "
                               "Replacements are new arrivals reusing vacated actor slots. Returns retain their ID. "
                               "Actor-ticks count a body's travel, fire, economy dispatch or production progress once "
                               "per step. Role counts can overlap. Orders and sensing alone earn no work.")
    if desk is not None:
        import watch_desk
        result["liveMemory"] = live_memory(stops.read(folder/"player-memory.jsonl"))
        result["liveDesk"] = watch_desk.verify_live_desk(folder,args.cycles,warmup,ticks,fresh=fresh)
        if "deskInterval" in result:
            desk_native(result["device"])
        if fresh:
            row=result["ordinary"][0]
            report=dict(result=dict(**menu,localDefaults=contract["localDefaults"],tick=ticks,
                                    replay=row["finalFingerprint"],applied=int(row["applied"])),
                        evidence={"menu.rcm":row["recordingSha256"]})
            menu["replayCheck"]=verify_menu_recording(ROOT,folder/"cycle-0.rcm",report,contract=snapshot)
            result["freshMenu"]=menu
            result["notes"].append("One fresh click. Audience and both private desks share a terminal tick. Not a signed or installed check.")
        result["harness"]["inputs"]["watch_desk.py"] = digest(Path(watch_desk.__file__))
        raw.append("player-memory.jsonl")
        for i in range(3 if fresh else args.cycles+1):
            raw.extend([f"desk-{i}.png",f"scene-{i}.png",f"desk-{i}.json"])
    inputs = dict(board=fields["board"], surveyStamp=fields["stamp"], rules=fields["rules"], rate=int(fields["rate"]),
                  speedTenths=args.speed, cpuTimerFrequency=int(fields["cpuTimerFrequency"]))
    if args.workload:
        inputs.update(source="workload", workloadKind=result["workloadKind"],
                      seed=reference["seed"], sourceSha256=reference["sourceSha256"])
    else:
        inputs.update(source="lobby" if args.lobby else "generated", seed=args.seed,
                      requested=args.starts, starts=int(fields["starts"]),
                      pairedDraws=int(fields["pairedDraws"]),
                      rolledSeed=int(result["ordinary"][0]["rolledSeed"]) if args.record else None)
    if fresh:
        inputs.update(source="fresh-menu", seed=int(fields["seed"]),
                      requested=int(fields["requested"]), starts=int(fields["starts"]))
    result["configurationComparison"]["inputs"] = inputs
    if args.verify_live_issues:
        log = (folder / "unity.log").read_text(errors="replace")
        result["history"] = live_history(log)
        receipts = re.findall(r"^Live issue panel verified tick=(\d+) applied=(\d+) viewer=(-?\d+) "
                              r"test=(True|False) frames=(\d+) id=([a-f0-9]{32})$", log, re.M)
        require([(int(v), test == "True") for _, _, v, test, _, _ in receipts] ==
                [(-1, False), (0, False), (1, False), (1, True)], "Missing live issue control")
        for tick, applied, viewer, test, count, key in receipts:
            root = Path("live-issues/RidgeIssues") / key
            data = json.loads(stops.read(folder / root / "issue.json"))
            steps = root / "steps.json"
            require((data["tick"], data["applied"], data["viewer"], len(data["flight"])) ==
                    tuple(map(int, (tick, applied, viewer, count))) and data["replay"] and
                    all(f["liveWatch"] and f["requestedX"] == args.speed / 10 for f in data["flight"]) and
                    (int(viewer) != -1 or any(f["achievedX"] > 0 for f in data["flight"])) and
                    data["sourceSha256"].lower() == digest(folder / root / "match.rcm") and
                    (folder / steps).is_file() == (test == "True"), "Live issue cursor or source mismatch")
            raw.extend([root / "issue.json", root / "match.rcm"])
            if test == "True":
                raw.append(steps)
        saves = re.findall(r"^Private solo save verified id=([a-f0-9]{32}) tick=1$", log, re.M)
        require(len(saves) == 1, "Missing private solo save control")
        result["input"] = input_receipt(
            log, saves[0], fields["board"], fields["stamp"], digest(host_binary(pressure_staged)))
        if args.verify_field_orders:
            pressure = getattr(args, "field_pressure_sha256", None)
            result["fieldOrders"] = field_receipt(
                log, saves[0], result["input"], (args.width, args.height), pressure, pressure_staged=pressure_staged)
            saves.append(result["fieldOrders"]["group"]["id"])
            if pressure:
                copy = Path("field-pressure.rcm")
                private_file(folder / copy)
                require(digest(folder / copy) == pressure, "Changed pressure recording")
                raw.append(copy)
                trial = result["fieldOrders"]["stagedPressure" if pressure_staged else "pressure"]
                if pressure_staged:
                    raw.extend(Path("live-issues/PressureFixture") / (key + ".crossing-match")
                               for key in (trial["opening"], trial["id"]))
                else:
                    saves.extend((trial["opening"], trial["id"]))
        for key in (*saves, result["input"]["id"]):
            raw.append(Path("live-issues/RidgeMatches") / (key + ".crossing-match"))
        for item in raw:
            if Path(item).parts[0] == "live-issues":
                private_file(folder / item)
        result["notes"].append("Functional issue verification ran before warmup. Exclude this run from comparisons.")
    result["files"] = {str(path): digest(folder / path) for path in raw}
    if "cycles" in result:
        snapshots = [watch_defaults.load(folder / f"walkers-{i}.json") for i in range(args.cycles + 1)]
        walker_periods(folder, result, snapshots)
        if result["configurationComparison"]["diagnostic"]:
            result["notes"].append("Diagnostic Watch configuration. Keep calibration and tagged captures separate "
                                   "from ordinary offscreen measurements.")
        if args.workload:
            log = (folder / "unity.log").read_text(errors="replace")
            result["workloadClock"] = workload_clock(log, reference, result["cycles"], snapshots)
            result["notes"].append("liveLoop covers the complete staged loop including the first update and final "
                                   "frame wait. Validation, restore and verification costs are separate.")
    return result


def check_stop(folder, args):
    from workspace import unique
    stop = json.loads((folder / "stop.json").read_text(), object_pairs_hook=unique)
    seats = stops.roster_size(stop.get("seats"), stop.get("paired"))
    if (stop["name"] != args.stop or stop["tick"] != args.tick or
            type(stop["pov"]) is not int or stop["pov"] != stops.viewpoint(args.view, True) or
            stop["pov"] >= seats or (args.view in ("west", "east") and not stop["paired"]) or
            stop["camera"] != args.camera or stop["sourceSha256"] != digest(Path(args.replay))):
        raise ValueError("Wrong Watch recording, stop, camera or perspective")
    first, applied, last = (stop[key] for key in ("first", "applied", "last"))
    if not 0 <= first <= applied <= last or applied != (last if args.inputs == -1 else first + args.inputs):
        raise ValueError("Wrong within-tick input position")
    if (stop["rendered"] < 1 or stop["rate"] <= 0 or
            not isclose(stop["seconds"], args.tick / stop["rate"], rel_tol=1e-6, abs_tol=1e-6)):
        raise ValueError("Watch motion clock or render completion mismatch")
    pose = [stop["centre"][axis] for axis in "xyz"] + [stop[k] for k in ("distance", "pitch", "yaw")]
    if (not all(map(isfinite, pose)) or stop["distance"] <= 0 or
            args.pose and (not all(isclose(a, b, rel_tol=1e-6, abs_tol=.0001)
                                   for a, b in zip(pose[:5], args.pose[:5])) or
                           abs((pose[5] - args.pose[5] + 180) % 360 - 180) > .0001)):
        raise ValueError("Camera did not reach the requested pose")
    size = (args.width, args.height)
    require(stops.requested_size(folder) == size, "Changed Watch stop resolution")
    log = stops.read(folder / "unity.log").decode(errors="replace")
    watch_experiment.routed_plants(log)
    scenes = watch_defaults.replay_scenes(log, size)
    readback = stops.readback_evidence(folder, log, [dict(name=args.stop, action="seek")], [stop], size)
    stops.decode(folder, stop, size)
    return stop, dict(resolution=list(size), readback=readback, **scenes)


def resolution_option(parser):
    parser.add_argument("--resolution", type=int, nargs=2, metavar=("WIDTH", "HEIGHT"),
                        help=f"Offscreen pixels. Default {stops.SIZE[0]} x {stops.SIZE[1]}. "
                             "Offline checks use the recorded resolution unless explicitly constrained.")


def parse_resolution(parser, args):
    if args.resolution is not None:
        try:
            args.resolution = stops.resolution(args.resolution)
        except ValueError as exc:
            parser.error(str(exc))


def parse_case(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if any(arg.partition("=")[0] == "--batch" for arg in argv):
        parser = argparse.ArgumentParser(description="Run or recheck independent functional Watch sequences.",
                                         allow_abbrev=False)
        parser.add_argument("--batch", type=Path, required=True, help="Private JSON inventory and sequence paths")
        parser.add_argument("--output", type=Path, required=True, help="New private result directory")
        resolution_option(parser)
        parser.add_argument("--jobs", type=submissions.jobs, help="Bound submissions. Use 1 for serial replay.")
        parser.add_argument("--verify-batch", type=Path, metavar="RUN", help="Recheck retained captures without Unity")
        parser.add_argument("--expect-receipt", metavar="SHA256",
                            help="Bind offline verification to an independently retained capture receipt hash")
        parser.add_argument("--retry", type=Path, metavar="RUN",
                            help="Write retry.json for failed sequences of a completed capture. No player launch.")
        parser.add_argument("--compare", type=Path, metavar="BASE", help="Compare against an earlier captured batch")
        parser.add_argument("--dry-run", action="store_true", help="Validate every case without launching players")
        parser.add_argument("--timeout", type=int, default=600, help="Seconds per player after admission")
        args = parser.parse_args(argv)
        parse_resolution(parser, args)
        if args.expect_receipt is not None and (not args.verify_batch or not re.fullmatch("[a-f0-9]{64}", args.expect_receipt)):
            parser.error("Use --expect-receipt SHA256 with --verify-batch")
        if args.verify_batch and args.dry_run:
            parser.error("Offline Watch verification requires executing the assertions. Omit --dry-run.")
        if args.retry and (args.jobs or args.compare or args.verify_batch or args.dry_run or args.resolution):
            parser.error("Use --batch PLAN --retry RUN --output NEW to plan a retry")
        if not 0 < args.timeout <= 86400:
            parser.error("Invalid timeout")
        return args
    import scenario
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False,
                                     epilog="For batch options use --batch PLAN --help.")
    scenario.purpose_options(parser)
    parser.add_argument("--cycles", type=int, default=3)
    parser.add_argument("--configuration", choices=("fixed", "defaults"), default="fixed",
                        help="Live Watch reference or clean ordinary settings and offline audio")
    resolution_option(parser)
    parser.add_argument("--graphics", choices=tuple(watch_graphics.MODES),
                        help="Verify Metal threading (default native). The build control passes no mode switch.")
    parser.add_argument("--metal-walkers", choices=watch_graphics.WALKERS, default="production",
                        help="Check indirect walker commands on a functional stop or short workload")
    parser.add_argument("--walker-family", default=argparse.SUPPRESS,
                        help="Mesh family to isolate with --metal-walkers passes on one replay sequence shot")
    parser.add_argument("--ticks", type=int, help="Live duration. A staged workload defaults to its exact duration.")
    parser.add_argument("--warmup-ticks", type=int, help="Tick window for the unmeasured first match only")
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--lobby", action="store_true", help="Roll the ordinary coastal lobby survey from the seed")
    source.add_argument("--workload", metavar="FILE.rcm",
                        help="Run a staged --active-roster or --movement-roster recording with its FILE.rcm.json reference")
    source.add_argument("--replay", metavar="FILE.rcm", help="local recording for offscreen capture")
    parser.add_argument("--verify-field-orders", action="store_true",
                        help="Include live issue controls, ordered crew March and paused camera jumps before warmup")
    parser.add_argument("--field-pressure", metavar="SOLO.rcm", default=argparse.SUPPRESS,
                        help="Repeat the same crew gesture during fresh visible fire after a live solo restore")
    parser.add_argument("--field-pressure-staged", action="store_true", default=argparse.SUPPRESS,
                        help="Use a labelled staged --field-pressure fixture instead of an unprepared match")
    parser.add_argument("--verify-live-issues", action="store_true", help="Check live issue controls before recorded cycles")
    parser.add_argument("--speed", metavar="X", help="Live Watch speed in tenths, e.g. 1.1 or 8")
    parser.add_argument("--seed", type=int)
    parser.add_argument("--fresh-menu",action="store_true",default=argparse.SUPPRESS,
                        help="Click Watch AI vs AI in a fresh profile. Requires --live-desk and no deployment controls.")
    parser.add_argument("--live-desk",default=argparse.SUPPRESS,metavar="current<N>a.unitylog",
                        help="Supervised ordinary HUD. Requires matching census<N>.json and census<N>-completed.json")
    parser.add_argument("--desk-interval",action="store_true",default=argparse.SUPPRESS,
                        help="Measure the exclusive west desk through camera completion with HUD on every measured view")
    parser.add_argument("--landscape-study", default=argparse.SUPPRESS, metavar="INPUT.json",
                        help="Private bounded materials, lighting or regional study")
    parser.add_argument("--river-queue", action="store_const", const="queue-v1", default=argparse.SUPPRESS,
                        help="Isolated diagnostic for mirror queue stamps")
    parser.add_argument("--landscape", default=argparse.SUPPRESS, metavar="PRIVATE.json",
                        help="One preflighted Phase A still or camera sweep on the ordinary fresh lobby survey")
    parser.add_argument("--starts", type=int, help="Zero-based opening pair offered on this generated map")
    parser.add_argument("--same-opening", metavar="WORKER", default=argparse.SUPPRESS,
                        help="Compare with a successful live probe using its private CROSSING_RECORD_DIR")
    parser.add_argument("--compact", action="store_true")
    parser.add_argument("--west", choices=["FarShore", "Custodians"])
    parser.add_argument("--view", metavar="VIEW", help="all, a numeric seat ID, or west/east for a paired match")
    parser.add_argument("--output")
    parser.add_argument("--timeout", type=int, default=600)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--gpu", action="store_true", help="Reserve extra GPU capacity for a functional replay capture")
    mode.add_argument("--timing", action="store_true", help="Reserve an exclusive slot. Short staged controls remain functional.")
    mode.add_argument("--allocation-only", action="store_true", default=argparse.SUPPRESS,
                      help="Check guarded terrain uploads and lobby return. Use --lobby --configuration defaults "
                           "--cycles 1 --ticks 60 --seed N --starts N. Exclusive, no timing or HUD claim.")
    parser.add_argument("--no-record", dest="record", action="store_false",
                        help="disable live cycle recording for historical timing comparisons")
    parser.add_argument("--stop", nargs=2, metavar=("NAME", "TICK"))
    parser.add_argument("--sequence", metavar="PLAN", help="private JSON plan with precise scenario replay cursors")
    parser.add_argument("--verify-sequence", metavar="FOLDER", help="recheck a retained sequence without Unity")
    parser.add_argument("--preview-keep", metavar="LABEL", action="append", default=argparse.SUPPRESS,
                        help="Mark a fresh exploratory sequence and pin a still. Repeat to pin more.")
    parser.add_argument("--finish-preview", action="store_true", default=argparse.SUPPRESS,
                        help="Last consumer only. Recheck then release unpinned preview PNGs.")
    parser.add_argument("--compare", metavar="FOLDER", help="also compare to an earlier verified sequence")
    parser.add_argument("--dry-run", action="store_true", help="check sequence or workload inputs without launching a player")
    parser.add_argument("--inputs", type=int, help="inputs to include at that tick (default all)")
    camera = parser.add_mutually_exclusive_group()
    camera.add_argument("--camera", choices=["overview", "home"])
    camera.add_argument("--pose", type=float, nargs=6, metavar=("X", "Y", "Z", "RANGE", "PITCH", "YAW"))
    args = parser.parse_args(argv)
    if hasattr(args,"desk_interval") and (not hasattr(args,"live_desk") or hasattr(args,"fresh_menu") or
                                           watch_defaults.EXTRA.intersection(os.environ)):
        parser.error("--desk-interval requires an exclusive pinned --live-desk without overrides")
    if hasattr(args, "same_opening") and (args.seed is None or args.starts is None or args.workload or
            args.replay or args.verify_live_issues or not args.record or hasattr(args, "landscape") or
            hasattr(args, "fresh_menu") or hasattr(args, "live_desk")):
        parser.error("--same-opening requires a recorded live comparison with explicit --seed and --starts")
    if hasattr(args, "allocation_only") and (args.seed is None or args.starts is None):
        parser.error("Pin --seed and --starts for --allocation-only")
    if getattr(args,"fresh_menu",False):
        if (not hasattr(args,"live_desk") or not args.lobby or
            any(v is not None for v in (args.seed,args.starts,args.west,args.view,args.camera,args.pose,
                                         args.inputs,args.stop,args.sequence)) or args.cycles!=1):
            parser.error("--fresh-menu requires --lobby --live-desk and --cycles 1 without deployment or study controls")
    args.verify_live_issues |= args.verify_field_orders
    if hasattr(args, "field_pressure_staged") and not hasattr(args, "field_pressure"):
        parser.error("--field-pressure-staged requires --field-pressure and functional --verify-field-orders")
    if hasattr(args, "field_pressure"):
        if not args.verify_field_orders or args.timing:
            parser.error("--field-pressure requires functional --verify-field-orders")
        try:
            source = Path(args.field_pressure)
            private_file(source)
            require(source.suffix == ".rcm" and source.stat().st_size > 0, "Expected a private solo .rcm")
            args.field_pressure_sha256 = digest(source)
            if getattr(args, "field_pressure_staged", False):
                require_pressure_fixture(args.field_pressure_sha256)
            args.field_pressure = str(source.resolve(strict=True))
        except (OSError, ValueError) as exc:
            parser.error(str(exc))
    parse_resolution(parser, args)
    args.width, args.height = args.resolution or ((None, None) if args.verify_sequence else stops.SIZE)
    if args.starts is not None and not 0 <= args.starts < 2**31:
        parser.error("--starts must be a nonnegative signed 32-bit index")
    del args.resolution
    if args.replay and args.configuration != "fixed":
        parser.error("Replay requires the fixed configuration")
    # On this Mac even a player packaged for native jobs can start
    # NonThreaded under -batchmode. Keep build as a separate unforced test.
    args.graphics = args.graphics or "native"
    if args.workload is not None:
        if (args.verify_live_issues or not args.record or args.compact or
                any(v is not None for v in (args.seed, args.starts, args.west))):
            parser.error("A staged workload requires recording and uses its own deployment without issue controls")
        try:
            path = Path(args.workload)
            require(path.suffix == ".rcm" and path.is_file() and not path.is_symlink(),
                    "Choose an existing --active-roster or --movement-roster .rcm")
            args.workload = str(path.resolve(strict=True))
            data, reference = workload_reference(Path(args.workload))
            duration = reference["endTick"] - reference["startTick"]
            require(args.ticks in (None, duration) and args.warmup_ticks in (None, duration),
                    "Each cycle including warmup must use the exact staged duration")
            args.ticks = duration
            args.reference_sha256 = stops.sha(data)
            vars(args).update(workload_controls(reference))
        except (OSError, ValueError) as exc:
            parser.error(str(exc))
    else:
        args.seed = 68231 if args.seed is None else args.seed
        args.starts = 0 if args.starts is None else args.starts
        args.west = args.west or "FarShore"
        args.ticks = 150 if args.ticks is None else args.ticks
    if args.replay and (args.speed is not None or args.lobby or args.warmup_ticks is not None or args.verify_live_issues):
        parser.error("Lobby, speed, warmup and issue options require a live Watch cycle")
    if args.verify_live_issues and not args.record:
        parser.error("Live issue verification needs recording")
    if args.speed is not None and not re.fullmatch(r"(?:[1-7](?:[.][0-9])?|8(?:[.]0)?)", args.speed):
        parser.error("Live Watch speed must be 1.0 to 8.0 in tenths")
    args.speed = round(float(args.speed or "1") * 10)
    if args.metal_walkers != "production" and (args.timing or not args.replay and not short_workload(args)):
        parser.error("Separate walker validation from timing. Use a functional replay or short staged workload.")
    if args.metal_walkers == "passes":
        if not args.sequence or not re.fullmatch(r"[A-Z][a-zA-Z0-9]*", getattr(args, "walker_family", "")):
            parser.error("Walker passes require --sequence and --walker-family (for example WorkerCU)")
    elif hasattr(args, "walker_family"):
        parser.error("--walker-family requires --metal-walkers passes")
    if args.warmup_ticks is None:
        args.warmup_ticks = args.ticks
    if args.gpu and not args.replay:
        parser.error("GPU sharing needs a functional replay. Live timing cycles remain exclusive.")
    if bool(args.output) == bool(args.verify_sequence):
        parser.error("Choose a fresh --output directory or --verify-sequence FOLDER")
    minimum = 1 if args.workload else MIN_TIMING_TICKS
    if not (1 <= args.cycles < WATCH_INT_MAX and minimum <= args.warmup_ticks <= args.ticks <= WATCH_INT_MAX and
            0 < args.timeout <= 86400 and (args.workload or 0 <= args.seed <= WATCH_INT_MAX)):
        parser.error("Invalid cycle count, tick window, timeout or seed")
    scenario.parse_purpose(args)
    del args.release_source
    if not args.replay and not args.dry_run and not hasattr(args, "landscape"):
        # These are executed ticks, including the complete warmup. A fresh
        # menu run has only cycle zero; a replay names a cursor instead.
        executed_ticks = args.warmup_ticks
        if not getattr(args, "fresh_menu", False):
            executed_ticks += args.cycles * args.ticks
        scenario.require_duration(args.purpose, executed_ticks)
        if executed_ticks * 10 > args.timeout * args.speed * measure.TICKS_PER_SECOND:
            parser.error("Requested live cycles exceed the player timeout even at the selected speed")
    if args.purpose == "local":
        del args.purpose
    if not args.sequence and (args.dry_run and not args.workload or args.compare and not args.verify_sequence):
        parser.error("--compare needs a sequence, --dry-run needs a sequence or workload")
    if args.verify_sequence and args.sequence:
        parser.error("--verify-sequence uses the retained plan")
    if hasattr(args, "finish_preview") and not args.verify_sequence:
        parser.error("--finish-preview requires --verify-sequence")
    if hasattr(args, "preview_keep") and not hasattr(args, "finish_preview") and (
            not args.sequence or args.dry_run or args.timing or args.metal_walkers != "production"
            or os.getenv("CROSSING_EXPERIMENT") or os.getenv("CROSSING_HUD_CONTROLS") == "1"):
        parser.error("--preview-keep requires an ordinary fresh --sequence or --finish-preview")
    if (args.sequence or args.verify_sequence) and (not args.replay or any(v is not None for v in
            (args.stop, args.inputs, args.camera, args.pose, args.view))):
        parser.error("Use --sequence with --replay only. Set the cursor and camera in each shot.")
    if args.view is None:
        args.view = "all"
    try:
        if args.workload:
            require(args.view not in ("west", "east") and stops.viewpoint(args.view, True) < args.seats,
                    "Choose all or a numeric seat ID on the staged roster")
        else:
            stops.viewpoint(args.view, bool(args.replay))
    except ValueError as exc:
        parser.error(f"Choose all or a staged seat ID from 0 to {args.seats-1}" if args.workload else str(exc))
    watch_experiment.check_plant_environment(os.environ)
    if hasattr(args, "allocation_only"):
        allocation_settings(args)
        require(not watch_defaults.EXTRA.intersection(os.environ), "Clear Watch controls before an allocation check")
    if getattr(args,"fresh_menu",False):
        # Cycle zero is the one fresh match. No second warm replay or
        # user-supplied seed/deployment can reach the executable.
        args.seed=args.starts=None
        args.cycles=0
    if hasattr(args,"live_desk"):
        live_desk_request(args)
    if hasattr(args, "landscape_study") or hasattr(args,"river_queue"):
        require(hasattr(args,"landscape") and not (hasattr(args,"landscape_study") and hasattr(args,"river_queue")),
                "Use one supervised terrain factor")
    if hasattr(args,"landscape_study"):
        study = Path(args.landscape_study)
        private_file(study)
        raw = stops.read(study)
        study_data = checked_study(raw)
        if "groveAlternatives" in study_data:
            args.material_triad = True
        args.landscape_study = str(study.resolve(strict=True))
        args.study_sha256 = stops.sha(raw)
    if hasattr(args, "landscape"):
        if (not args.lobby or args.replay or args.workload or args.view != "all" or
                args.record or args.configuration != "defaults" or args.timing or args.gpu or
                args.graphics != "native" or args.metal_walkers != "production" or
                (args.width,args.height) != (1920,1080) or args.verify_live_issues or args.speed != 10 or
                args.cycles != 1):
            parser.error("Use a single surveyed --lobby --no-record --configuration defaults 1920x1080 view")
        request = Path(args.landscape)
        private_file(request)
        _, camera_digest = landscape_camera(read_landscape_camera(request), args.seed, args.compact)
        moving = camera_digest in MOTION
        if hasattr(args,"landscape_study") and "cuts" in study_data:
            check_cut_origin(args.seed, args.compact, camera_digest)
        require(not (getattr(args,"material_triad",False) and moving), "Use a static camera for material comparisons")
        if moving or camera_digest in LANDSCAPE_STILLS:
            args.landscape_plant_subject = True
        require(isolation._player_budget_valid(),
                "Missing private landscape memory guard")
        args.landscape = str(request.resolve(strict=True))
        args.landscape_sha256 = camera_digest
        args.landscape_cases_sha256 = LANDSCAPE_CASES_SHA256
    if args.replay is None:
        if any(v is not None for v in (args.stop, args.inputs, args.camera, args.pose)):
            parser.error("Stop and camera options require --replay")
        if hasattr(args, "same_opening"):
            bind_opening(args)
        return args
    source = Path(args.replay).resolve()
    if source.suffix != ".rcm" or not source.is_file():
        parser.error("Choose an existing .rcm recording")
    if args.sequence or args.verify_sequence:
        args.replay, args.record = str(source), False
        if args.sequence:
            args.sequence = str(Path(args.sequence).resolve(strict=True))
        if args.compare:
            # Offline comparison records its attempt before touching the
            # control. A missing directory must also put disposal on hold.
            previous = Path(args.compare)
            args.compare = str(previous.absolute() if args.verify_sequence else previous.resolve(strict=True))
        return args
    if not args.stop or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,79}", args.stop[0]):
        parser.error("--replay requires --stop NAME TICK with a simple file name")
    args.stop, tick = args.stop
    if (not re.fullmatch(r"[0-9]{1,10}", tick) or int(tick) > WATCH_INT_MAX or
            args.inputs is not None and not 0 <= args.inputs <= WATCH_INT_MAX):
        parser.error("Invalid tick or within-tick input count")
    args.replay, args.tick, args.record = str(source), int(tick), False
    args.inputs = -1 if args.inputs is None else args.inputs
    args.camera = args.camera or ("overview" if args.view == "all" else "home")
    if args.pose:
        if (not all(isfinite(n) and abs(n) < 3.4e38 for n in args.pose) or
                args.pose[3] <= 0 or not 0 < args.pose[4] < 90 or abs(args.pose[5]) > 360):
            parser.error("Use a finite centre, positive range, pitch between 0 and 90 and yaw within ±360")
        args.camera = "pose"
    return args


def player_environment(folder, config):
    home, tmp = folder / "home", folder / "tmp"
    home.mkdir(mode=0o700)
    tmp.mkdir(mode=0o700)
    env = {k: v for k, v in os.environ.items() if not k.startswith("CROSSING_WATCH_") and k != "ATLAS_INSPECTION"}
    env.update(HOME=str(home), CFFIXED_USER_HOME=str(home), TMPDIR=str(tmp) + "/", DOTNET_CLI_HOME=str(home))
    env.update(watch_defaults.controls(config))
    return env


def short_workload(args):
    return bool(args.workload) and args.ticks < MIN_TIMING_TICKS


def is_measurement(args, environment):
    if getattr(args, "fresh_menu", False):
        # The sole fresh click has no timed cycle. Keep ordinary live Watch
        # and the pinned west desk on their existing exclusive reservations.
        live_desk_settings(args)
        overrides = (watch_defaults.EXTRA - {"CROSSING_GPU_TAGS"}) | set(watch_experiment.ENV.values())
        require(args.fresh_menu is True and getattr(args, "live_desk", None) is True and
                not hasattr(args, "river_queue") and
                environment.get("CROSSING_GPU_TAGS", "0") == "0" and
                not (overrides | {"CROSSING_CAPTURE", "CROSSING_HUD_CONTROLS"}).intersection(environment) and
                getattr(args, "live_census", None) and
                getattr(args, "live_census_sha256", None) and getattr(args, "live_receipt_sha256", None),
                "Expected a qualified fresh menu capture")
        verify_live_source(args)
        return False
    if hasattr(args, "landscape"):
        require(not args.timing and environment.get("CROSSING_GPU_TAGS","0") == "0",
                "Ordinary timing flags cannot measure terrain")
        measure = getattr(args, "river_queue", None) == "queue-v1"
        require("CROSSING_WATCH_RIVER_QUEUE" not in environment or
                measure and environment["CROSSING_WATCH_RIVER_QUEUE"] == "queue-v1", "Unexpected river queue override")
        return measure
    # Use the invocation's GPU controls for both admission and retained evidence.
    # Retained live cases omit the launch-only timing flag.
    return getattr(args, "timing", False) or not args.replay and (
        not short_workload(args) or environment.get("CROSSING_GPU_TAGS") == "1")


def resource_for(args):
    if is_measurement(args, os.environ):
        return "measure"
    return "gpu" if args.gpu else "player"


def prepare_case(args, folder, recording, player_hash, issue_endings=None):
    folder.mkdir(mode=0o700, parents=True)
    if hasattr(args, "field_pressure"):
        source = Path(args.field_pressure)
        private_file(source)
        data = stops.read(source)
        require(stops.sha(data) == args.field_pressure_sha256, "Changed pressure recording")
        copy = folder / "field-pressure.rcm"
        with copy.open("xb") as out:
            os.fchmod(out.fileno(), 0o600)
            out.write(data)
        args.field_pressure = str(copy.resolve(strict=True))
    if hasattr(args, "same_opening"):
        bind_opening(args, folder)
    if args.workload:
        bind_workload(args, folder, prepare=True)
    if hasattr(args, "landscape"):
        payload = read_landscape_camera(Path(args.landscape))
        require(stops.sha(payload) == args.landscape_sha256, "Landscape camera changed at preparation")
        path = folder / "landscape-input.json"
        with path.open("xb") as stream:
            os.fchmod(stream.fileno(), 0o600)
            stream.write(payload)
        args.landscape = str(path)
        if hasattr(args,"landscape_study"):
            raw = stops.read(Path(args.landscape_study))
            require(stops.sha(raw) == args.study_sha256,"Changed landscape study")
            study = folder/"landscape-study.json"
            with study.open("xb") as stream:
                os.fchmod(stream.fileno(),0o600)
                stream.write(raw)
            args.landscape_study = str(study)
    config = dict(vars(args))
    del config["gpu"], config["timing"]
    (folder / "case.json").write_text(json.dumps(config, indent=2))
    plan = None
    if args.sequence:
        try:
            size = args.width, args.height
            settings = {}
            if manifest := os.getenv("CROSSING_EXPERIMENT"):
                settings = watch_experiment.launch_settings(stops.read(Path(manifest)), resource_for(args), size)
            require(size == stops.SIZE or watch_experiment.ENV["arm"] not in os.environ,
                    "Use the reference resolution for MetalFX trials")
            plan = stops.bind(folder, Path(args.sequence), recording, PLAYER, ROOT, player_hash)
            if "preview_keep" in config:
                stops.preview_stills(json.loads(stops.read(folder/"request.json")), config["preview_keep"])
            if args.metal_walkers == "passes":
                shot = plan["shots"][0]
                require(not settings and len(plan["shots"]) == 1 and not plan.get("draws") and
                        not any(shot.get(key) for key in ("generation", "inspect", "isolate")),
                        "Walker passes require one ordinary replay shot with no other treatment")
            if "issue" in settings:
                watch_experiment.preflight_issue(folder, args.replay, recording, issue_endings)
            if args.compare:
                stops.compatible(Path(args.compare), folder)
            config = dict(config, sequence=str(folder / "sequence.json"))
        except Exception as exc:
            stops.failure(folder, exc)
            raise
    return config, plan


def capture(args, folder, config, plan, available, leases=None):
    resource = resource_for(args)
    fresh = getattr(args, "fresh_menu", False)
    timed_replay = resource == "measure" and bool(args.replay)
    project = folder if leases is not None else None
    environment = player_environment(folder, config)
    watch_defaults.preflight(environment, args)
    require("CROSSING_METAL_WALKERS" not in environment, "Use --metal-walkers for a recorded treatment")
    environment["CROSSING_METAL_WALKERS"] = args.metal_walkers
    if args.sequence and (folder / "inspection.json").exists():
        environment["ATLAS_INSPECTION"] = str(folder / "inspection.json")
    log = folder / "unity.log"
    with isolation.slot(resource, WATCH_QUEUE_SECONDS,
                        project=project, landscape=(fresh or hasattr(args, "landscape")) and resource != "measure",
                        live_desk=getattr(args, "live_desk", False) is True and not fresh,
                        fresh_menu=environment if fresh else None) as lease:
        architecture = available()
        check_capture_session("watch-start", args, environment)
        try:
            command = watch_defaults.command(PLAYER, args, log)
            settings = None
            if "CROSSING_EXPERIMENT" in environment:
                require(args.sequence, "Experiments require a Watch sequence")
                settings = watch_experiment.prepare(command, environment, folder, resource, (args.width, args.height))
            elif timed_replay:
                require(environment.setdefault(watch_experiment.ENV["readback"], "sync") == "sync",
                        "Separate capture trials from timing")
            workers = os.getenv("MERIDIAN_JOB_WORKERS")
            # Admission can assign a different worker count or remove an
            # inherited limit. Pass only the actual reservation to the child.
            environment.pop("MERIDIAN_JOB_WORKERS", None)
            if workers is not None:
                require(re.fullmatch("[1-9][0-9]*", workers), "Invalid Watch worker reservation")
                environment["MERIDIAN_JOB_WORKERS"] = workers
                command.extend(["-job-worker-count", workers])
            if not args.replay:
                watch_defaults.invocation(folder, command, environment, player_backend(), architecture)
            if leases is not None:
                leases.append(lease)
                require(isolation.owned(resource, project) == resource and workers
                        and lease.get("workers") == int(workers), "Invalid Watch player reservation")
            if args.sequence and 'generation' in plan['shots'][0]:
                import scale_session
                scale_session.capture(command, environment, args.timeout, folder, plan)
            elif leases is None:
                isolation.command(command, cwd=PLAYER.parents[3], env=environment, timeout=args.timeout,
                                  check=True, memory_trace=folder/"player-memory.jsonl")
            else:
                with (folder / "process.log").open("xb") as output:
                    isolation.command(command, cwd=folder, env=environment, timeout=args.timeout, check=True,
                                      stdout=output, stderr=subprocess.STDOUT, memory_trace=folder/"player-memory.jsonl")
        finally:
            check_capture_session("watch-exit", args, environment)
    text = log.read_text(errors="replace")
    watch_graphics.check_player_log(text, log)
    if args.replay or hasattr(args,"landscape"):
        plants = watch_experiment.routed_plants(text)
        if hasattr(args,"landscape"):
            subject = getattr(args, "landscape_plant_subject", False)
            require(plants["passes"] >= 2 and plants["probeRows"] == 0 and
                    (not subject or plants["viewerRows"] > 0 and plants["emptyPasses"] == 0),
                    "Missing viewer plant coverage or unexpected public cube in landscape study")
    if settings is not None:
        watch_experiment.confirm(folder, settings, timing=timed_replay)
    elif timed_replay:
        require(watch_experiment.readback_matches(folder, text, "sync"), "Missing synchronous readback evidence")
    return watch_graphics.confirm(folder, args, text, player_backend(), workers)["features"]


def player_backend():
    return "Mono" if (PLAYER.parents[1] / "Resources/Data/Managed/Assembly-CSharp.dll").is_file() else "IL2CPP"


def check_player(dry_run):
    if not dry_run and not (os.getenv("MERIDIAN_OWNER") or os.getenv("CROSSING_WATCH_WRAPPER")):
        raise SystemExit("Use benchmark/run-comparison.sh --watch")
    if not PLAYER.is_file() or not os.access(PLAYER, os.X_OK):
        raise SystemExit("Run Crossing/Tools/editor.sh diagnostics first")
    if player_backend() == "IL2CPP":
        player_native.verify_player(PLAYER.parents[1])
        return "arm64"
    else:
        # Only a sealed backend control may request the managed player.
        source = ROOT / "Crossing/Assets/Editor/Package.cs"
        require((ROOT / ".crossing-source.json").is_file() and
                "Backend = ScriptingImplementation.Mono2x;" in source.read_text() and
                not (PLAYER.parents[1] / "Frameworks/GameAssembly.dylib").exists(),
                "Expected an ARM64 IL2CPP diagnostic player")
        return "unknown"


def player_stamp(contents=False):
    """Seal the shared app once. Check every file for replacement between admissions."""
    app = PLAYER.parents[2]
    files = {}
    for path in app.rglob("*"):
        require(not path.is_symlink(), f"Linked player input {path}")
        if path.is_file():
            info = path.stat()
            files[str(path.relative_to(app))] = (digest(path) if contents else
                (info.st_dev, info.st_ino, info.st_size, info.st_ctime_ns, info.st_mtime_ns))
    require(files and os.access(PLAYER, os.X_OK), "Missing diagnostic player")
    return stops.sha(stops.canonical(files))


def inventory(path):
    from workspace import unique
    data = json.loads(stops.read(path), object_pairs_hook=unique)
    fields = {"version", "expected", "cases"}
    require(isinstance(data, dict) and type(data.get("version")) is int
            and ((data["version"] == 1 and set(data) == fields) or
                 (data["version"] == 2 and set(data) == fields | {"retry"} and isinstance(data["retry"], dict)))
            and isinstance(data["cases"], list) and data["cases"], "Expected a Watch batch or pinned retry plan")
    keys = []
    for row in data["cases"]:
        require(isinstance(row, dict) and {"key", "replay", "sequence"} <= set(row)
                and not set(row) - {"key", "replay", "sequence", "gpu"}
                and all(isinstance(row[k], str) and row[k] for k in ("key", "replay", "sequence"))
                and re.fullmatch("[a-z0-9][a-z0-9_-]{0,63}", row["key"])
                and type(row.get("gpu", False)) is bool, "Invalid functional Watch case")
        keys.append(row["key"])
    require(keys == data["expected"] and len(keys) == len(set(keys)),
            "Missing, duplicated, substituted or reordered Watch case")
    return data


def failure_groups(root, results):
    """Keep the first player diagnostic and its call site together, even after a process error."""
    groups = {}
    for row in results:
        if not row["status"]:
            continue
        folder = root / row["key"]
        raw = stops.read(folder / "failure.json")
        details = json.loads(raw)
        require(details["outcome"] in ("failed", "inconclusive") and details["error"] == row["error"]
                and ("failure" not in row or row["failure"] == stops.sha(raw)), "Changed Watch failure")
        cause = details.get("player") or details["error"]
        if details.get("player"):
            log = folder / "unity.log"
            require(log.is_file() and not log.is_symlink(), f"Missing Watch log for {row['key']}")
            with log.open(errors="replace") as lines:
                require(any(line.rstrip("\n")[:512] == cause for line in lines),
                        f"Missing player diagnostic for {row['key']}")
                frame = next(lines, "").strip()
                if frame.startswith("at "):
                    cause += " " + frame.partition(" (")[0]
        groups.setdefault(cause, []).append(row["key"])
    return [dict(cause=cause[:640], keys=keys) for cause, keys in groups.items()]


def experiment_input():
    path = os.getenv("CROSSING_EXPERIMENT")
    return stops.sha(stops.read(Path(path))) if path else None


def retry_plan(path, root, output, manifest):
    """Reconstruct whole failed sequences. A subset never carries over a pass from its parent."""
    data = inventory(path)
    require(data["version"] == 1 and not output.is_relative_to(root),
            "Retry the original inventory with independent output")
    pin = digest(root / "receipt.json")
    prior = stops.batch_receipt(root)
    results = prior["results"]
    require(type(prior["version"]) is int and prior["complete"] is True
            and prior["verify"] is None and prior["compare"] is None and "retryOf" not in prior
            and prior["expected"] == data["expected"] and prior["batch"] == stops.sha(stops.canonical(data))
            and all(type(r["status"]) is int and r["status"] in (0, 1) for r in results)
            and type(prior["failures"]) is int and prior["failures"] == sum(r["status"] for r in results) > 0,
            "Expected a complete, matching, failed Watch capture without comparison")
    require(manifest == prior.get("experiment"), "Changed Watch experiment. Rerun the full batch")
    cases, sources = [], {}
    shared = None
    for row, result in zip(data["cases"], results):
        key = row["key"]
        folder = root / key
        replay = (path.parent / row["replay"]).resolve(strict=True)
        request = (path.parent / row["sequence"]).resolve(strict=True)
        if replay not in sources:
            sources[replay] = digest(replay)
        require(not folder.is_symlink() and result["source"] == sources[replay]
                and result["request"] == stops.sha(stops.read(request))
                and result["resource"] == ("gpu" if row.get("gpu") else "player")
                and result["identity"] == digest(folder / "identity.json"), f"{key} changed Watch inputs")
        spec, _, identity = stops.bound(folder, result["source"])
        require(stops.requested_size(folder) == stops.resolution(prior["resolution"]), "Mixed Watch retry resolutions")
        require("session" not in spec and spec["expected"] == result["labels"]
                and identity["request"] == result["request"] and identity["player"] == prior["player"]
                and all(identity[k] == prior["harness"][k] for k in ("numpy", "pillow"))
                and all(identity["inputs"][k] == prior["harness"]["inputs"][k] for k in ("watch.py", "watch_stops.py"))
                and (shared is None or shared == identity["inputs"]), f"{key} changed sequence or dependencies")
        shared = identity["inputs"]
        if result["status"]:
            watch_experiment.retained(folder, prior, result)
            cases.append(dict(row, replay=str(replay), sequence=str(request)))
        else:
            stops.retained(folder, prior)
    groups = failure_groups(root, results)
    require(prior.get("failureGroups", groups) == groups and digest(root / "receipt.json") == pin,
            "Changed Watch failure groups or receipt")
    retry = dict(plan=str(path), run=str(root), receipt=pin, groups=groups)
    return dict(version=2, expected=[c["key"] for c in cases], cases=cases, retry=retry), prior


def retry_control(data, output, manifest):
    retry = data["retry"]
    plan, prior = retry_plan(Path(retry["plan"]).resolve(strict=True), Path(retry["run"]).resolve(strict=True),
                             output, manifest)
    require(stops.canonical(plan) == stops.canonical(data), "Retry plan differs from the original failures")
    require(prior["harness"] == harness(), "Changed Watch harness. Rerun the full batch")
    return prior


def reference(root, keys, expected_receipt=None):
    """Check capture bindings. The analysis slot checks the raw evidence."""
    data = stops.batch_receipt(root)
    if expected_receipt is not None:
        raw = stops.read(root / "receipt.json")
        require(stops.sha(raw) == expected_receipt and stops.canonical(json.loads(raw)) == stops.canonical(data),
                "Watch capture receipt differs from the independent pin")
    require(type(data["version"]) is int and data["complete"] is True
            and type(data["failures"]) is int and data["failures"] == 0 and data["expected"] == keys
            and all(type(row["status"]) is int and row["status"] == 0 for row in data["results"]),
            "Incomplete or mismatched Watch control")
    for result in data["results"]:
        report, _ = stops.retained(root / result["key"], data)
        if expected_receipt is not None:
            require(report["version"] == 2, "Independent Watch verification requires a pinned sequence identity")
    return data


@dataclass
class Sequence:
    key: str
    output: Path
    folder: Path
    args: argparse.Namespace
    inputs: dict
    config: dict | None
    stamp: str | None

    def ready(self):
        toolchain.scratch(self.output)
        require(digest(Path(self.args.replay)) == self.inputs["source"]
                and digest(Path(self.args.sequence)) == self.inputs["request"]
                and digest(self.folder / "identity.json") == self.inputs["identity"],
                f"{self.key} changed recording, request or binding")
        if self.stamp:
            require(player_stamp() == self.stamp, "Player changed after batch preparation")
        spec, plan, identity = stops.bound(self.folder, self.inputs["source"])
        require(stops.resolution(plan["resolution"]) == (self.args.width, self.args.height),
                f"{self.key} wrong Watch replay resolution")
        require(identity["request"] == self.inputs["request"] and spec["expected"] == self.inputs["labels"],
                f"{self.key} wrong retained sequence")
        return plan


def prepare_sequence(row, opts, stamp, player, issue_endings):
    key, out = row["key"], opts.output / row["key"]
    replay = (opts.batch.parent / row["replay"]).resolve(strict=True)
    request = (opts.batch.parent / row["sequence"]).resolve(strict=True)
    if opts.expect_receipt:
        require(not replay.is_relative_to(opts.verify_batch) and not request.is_relative_to(opts.verify_batch),
                f"{key} needs replay and expected sequence inputs independent of the capture")
    flags = ["--replay", str(replay), "--sequence", str(request), "--output", str(out),
             "--timeout", str(opts.timeout), "--resolution", *map(str, opts.resolution)]
    if row.get("gpu"):
        flags.append("--gpu")
    if opts.dry_run:
        flags.append("--dry-run")
    if opts.compare:
        flags.extend(["--compare", str(opts.compare / key)])
    args = parse_case(flags)
    raw = stops.read(request)
    spec = json.loads(raw)
    require(isinstance(spec, dict) and "session" not in spec,
            "Use a sequence plan. Keep warm component edits in one dedicated scale session")
    source = digest(replay)
    if opts.verify_batch:
        folder = opts.verify_batch / key
        out.mkdir(mode=0o700)
        config = None
        if opts.compare:
            stops.compatible(Path(args.compare), folder)
    else:
        folder = out
        config, _ = prepare_case(args, folder, source, player, issue_endings)
    inputs = dict(source=source, request=stops.sha(raw), identity=digest(folder / "identity.json"),
                  resource=resource_for(args), labels=spec["expected"])
    job = Sequence(key, out, folder, args, inputs, config, stamp)
    job.ready()  # Check even the last plan before the first player can be submitted.
    return job


def run_sequence(job):
    """One process owns this entire sequence. Do not hold the player during image analysis."""
    folder, args = job.folder, job.args
    leases = []
    result = dict(key=job.key, **job.inputs, status=1, leases=leases)
    try:
        if job.config:
            plan = job.ready()
            capture(args, folder, job.config, plan, job.ready, leases)
        with isolation.slot("light", WATCH_QUEUE_SECONDS, project=job.output) as lease:
            leases.append(lease)
            require(isolation.owned("light", job.output) == "light", "Missing analysis reservation")
            job.ready()
            source = job.inputs["source"]
            summary = stops.verify(folder, source, plan) if job.config else stops.recheck(folder, source)
            if args.compare:
                summary["comparison"] = stops.compare(Path(args.compare), folder, summary)
            report = save_summary(job.output, summary)
            result.update(status=0, summary=digest(report), metadata=summary["metadata"],
                          frames=summary["frames"], sequence=summary["sequence"])
    except (Exception, SystemExit) as exc:
        if isinstance(exc, SystemExit) and isinstance(exc.code, int):
            raise
        stops.failure(job.output, exc)
        result.update(error=str(exc), failure=digest(job.output / "failure.json"))
    return result


def harness():
    import numpy
    import PIL
    import watch_metal
    files = (__file__, measure.__file__, watch_experiment.__file__, stops.__file__, submissions.__file__, *isolation.SOURCES, toolchain.__file__,
             watch_graphics.__file__, watch_defaults.__file__, watch_metal.__file__, unity_log.__file__, player_native.__file__, feature_evidence.__file__)
    return dict(inputs={p.name:digest(p) for p in map(Path, files)}, numpy=numpy.__version__,
                pillow=PIL.__version__, python=sys.version)


def batch(opts):
    with isolation.output_producer("watch-batch", opts.output) as owner:
        owner["result"] = _batch(opts)
        return owner["result"]


def _batch(opts):
    from scenario import atomic
    if not opts.retry and isolation._inherited():
        owner = isolation._authenticate()
        require(owner["resource"] == "calibration" and owner["experiment"]["resource"] == "workload",
                "Submit outside an enclosing lease or use --calibrate --exercise watch")
    opts.batch = opts.batch.resolve(strict=True)
    opts.output = opts.output.resolve()
    require(not opts.output.is_relative_to(ROOT), "Choose a private output directory outside the checkout")
    if opts.retry:
        plan, _ = retry_plan(opts.batch, opts.retry.resolve(strict=True), opts.output, experiment_input())
        opts.output.mkdir(mode=0o700, parents=True)
        atomic(opts.output / "retry.json", plan)
        print(f"Planned {len(plan['cases'])} complete failed sequences. No captures. {opts.output / 'retry.json'}")
        return 0
    data = inventory(opts.batch)
    keys = data["expected"]
    batch_sha = stops.sha(stops.canonical(data))
    controls = {}

    def checked_reference(root):
        return reference(root, keys, opts.expect_receipt if root == opts.verify_batch else None)

    for field in ("verify_batch", "compare"):
        path = getattr(opts, field)
        if path:
            root = path.resolve(strict=True)
            require(root not in controls and not opts.output.is_relative_to(root),
                    "Keep controls and output independent")
            setattr(opts, field, root)
            controls[root] = checked_reference(root)
    current_harness = harness()
    if opts.expect_receipt:
        require(not opts.batch.is_relative_to(opts.verify_batch), "Use a batch plan independent of the capture")
        verified = controls[opts.verify_batch]
        require(verified.get("batch") == batch_sha, "Watch capture was bound to a different batch plan")
        require(verified.get("harness") == current_harness, "Watch capture was bound to a different harness")
    # Offline replay uses the sealed capture's settings even when the shell names another experiment.
    manifest = controls[opts.verify_batch].get("experiment") if opts.verify_batch else experiment_input()
    parent = retry_control(data, opts.output, manifest) if "retry" in data else None
    for pinned in (parent, controls.get(opts.verify_batch)):
        if pinned:
            size = stops.resolution(pinned["resolution"])
            require(opts.resolution in (None, size), "Conflicting Watch replay resolution")
            opts.resolution = size
    opts.resolution = opts.resolution or stops.SIZE
    if opts.compare:
        require(opts.resolution == stops.resolution(controls[opts.compare]["resolution"]),
                "Different Watch replay resolution")
    stamp = None
    if opts.verify_batch:
        player = controls[opts.verify_batch]["player"]
    else:
        check_player(opts.dry_run)
        stamp, player = player_stamp(), player_stamp(contents=True)
    if parent:
        require(player == parent["player"], "Changed diagnostic player. Rerun the full batch")
    opts.output.mkdir(mode=0o700, parents=True)
    issue_endings = {}
    jobs = [prepare_sequence(row, opts, stamp, player, issue_endings) for row in data["cases"]]
    if parent:
        failed = [r for r in parent["results"] if r["status"]]
        require(all(all(r[k] == v for k, v in job.inputs.items()) for job, r in zip(jobs, failed)),
                "Changed retry bindings. Rerun the full batch")
    for root, control in controls.items():
        require(control["player"] == player, "Different diagnostic player")
        if parent:
            require(control.get("retryOf") == data["retry"]["receipt"], "Different Watch retry parent")
        require(control.get("experiment") == manifest, "Different Watch experiment")
        for job, prior in zip(jobs, control["results"]):
            require(all(prior[k] == v for k, v in job.inputs.items()), f"{job.key} does not match {root}")
    resources = {"light"} if opts.verify_batch else {"light", *(j.inputs["resource"] for j in jobs)}
    if not opts.verify_batch:
        toolchain.scratch(opts.output, sum(len(job.inputs["labels"]) for job in jobs) *
                          opts.resolution[0] * opts.resolution[1] * 3)
    width = min(len(jobs), submissions.width(opts.jobs, *resources))
    receipt = opts.output / "receipt.json"
    results = [dict(key=job.key, **job.inputs, status=None) for job in jobs]
    status = dict(version=1, expected=keys, results=results, complete=False, width=width, resolution=list(opts.resolution),
                  mode="dry-run" if opts.dry_run else "verify" if opts.verify_batch else "capture",
                  player=player, batch=batch_sha,
                  verify=(opts.expect_receipt or digest(opts.verify_batch / "receipt.json")) if opts.verify_batch else None,
                  compare=digest(opts.compare / "receipt.json") if opts.compare else None, harness=current_harness)
    if parent:
        status["retryOf"] = data["retry"]["receipt"]
    if manifest:
        status["experiment"] = manifest
    atomic(receipt, status)
    if opts.dry_run:
        print(f"Prepared {len(jobs)} Watch sequences. No captures. {receipt}")
        return 0
    for resource in resources:
        isolation.preflight(resource)
    for index, result in submissions.completed(run_sequence, jobs, width):
        require(0 <= index < len(jobs) and results[index]["status"] is None and result["key"] == keys[index]
                and type(result["status"]) is int and result["status"] in (0, 1)
                and all(result[k] == v for k,v in jobs[index].inputs.items()),
                "Unexpected or repeated Watch result")
        results[index] = result
        atomic(receipt, status)
        print(result["key"], result.get("error", "verified"), flush=True)
    require(all(r["status"] is not None for r in results) and inventory(opts.batch) == data
            and (not parent or parent == retry_control(data, opts.output, manifest))
            and (opts.verify_batch or manifest == experiment_input())
            and harness() == status["harness"] and (not stamp or player_stamp() == stamp)
            and all(checked_reference(root) == prior for root, prior in controls.items()),
            "Incomplete Watch batch or changed inputs")
    for index, (job, result) in enumerate(zip(jobs, results)):
        job.ready()
        if manifest and (not result["status"] or (job.folder / "effective.json").exists()):
            result["effective"] = watch_experiment.binding(job.folder, manifest)["effective"]
            if parent:
                require(result["effective"]["observed"] == failed[index]["effective"]["observed"],
                        f"{job.key} changed effective experiment. Rerun the full batch")
        if not result["status"]:
            require(result["frames"] == len(job.inputs["labels"]) and
                    result["summary"] == digest(job.output / "summary.json"), "Incomplete Watch result")
    status.update(complete=True, failures=sum(bool(r["status"]) for r in results))
    if status["failures"]:
        status["failureGroups"] = failure_groups(opts.output, results)
    atomic(receipt, status)
    (opts.output / "receipt.sha256").write_text(digest(receipt) + "\n")
    print(f'{len(jobs)} sequences, {status["failures"]} failed. {receipt}')
    return int(status["failures"] != 0)


def save_summary(folder, result):
    report = folder / "summary.json"
    report.write_text(json.dumps(result, indent=2))
    if "identity" in result or "files" in result:
        (folder / "summary.sha256").write_text(digest(report) + "\n")
    return report


def main():
    args = parse_case()
    if hasattr(args, "batch"):
        return batch(args)
    import scenario
    purpose = vars(args).pop("purpose", "local")
    with scenario.release_source(purpose, after_import=True), \
            isolation.output_producer("watch", args.verify_sequence or args.output):
        return _single(args)


def _single(args):
    if args.verify_sequence:
        folder = Path(args.verify_sequence).resolve(strict=True)
        require(args.width is None or (args.width, args.height) == stops.requested_size(folder),
                "Conflicting Watch replay resolution")
        result = stops.recheck(folder, digest(Path(args.replay)))
        if args.compare:
            result["comparison"] = stops.offline_compare(Path(args.compare), folder, result)
        if hasattr(args, "finish_preview"):
            require(folder == Path(args.verify_sequence).absolute() and not folder.is_relative_to(ROOT),
                    "Use the direct private preview path")
            result["retention"] = stops.finish_preview(folder, result, getattr(args, "preview_keep", []))
        print(json.dumps(result, indent=2))
        return
    folder = Path(args.output).resolve()
    if ROOT in folder.parents:
        raise SystemExit("Choose a private output directory outside the checkout")
    args.output = str(folder)
    if args.workload and args.dry_run:
        prepare_case(args, folder, None, None)
        print(folder / "workload.json")
        return
    architecture = check_player(args.dry_run)
    if args.verify_live_issues:
        import managed
        staged_host = getattr(args, "field_pressure_staged", False)
        host = host_binary(staged_host)
        managed.require_host(ROOT / "Crossing", field_pressure=staged_host)
        native_host = digest(host)
    recording = digest(Path(args.replay)) if args.replay else None
    stamp = player_stamp() if args.sequence or not args.replay else None
    contents = player_stamp(contents=True) if stamp else None
    config, plan = prepare_case(args, folder, recording, contents)
    if args.dry_run:
        print(folder / "sequence.json")
        return
    player = digest(PLAYER)
    binding = digest(folder / "identity.json") if args.sequence else None
    case = digest(folder / "case.json")
    frames = len(json.loads(stops.read(folder / "request.json"))["expected"]) if args.sequence else 1
    contract = None
    def available():
        if args.verify_live_issues:
            require(not host.is_symlink() and digest(host) == native_host, "Input host changed during capture")
        if args.workload:
            bind_workload(args, folder)
        if getattr(args,"live_desk",False):
            verify_live_source(args)
        required = Path(args.replay).stat().st_size if args.replay else 1
        if getattr(args,"live_desk",False):
            required += (3 if getattr(args,"fresh_menu",False) else args.cycles+1)*args.width*args.height*4*2
        if hasattr(args, "landscape"):
            require(args.landscape_cases_sha256 == stops.sha(stops.read(LANDSCAPE_CASES)),
                    "Changed landscape case manifest")
            if contract is not None:
                require(survey_owner(ROOT) == contract[0], "Survey changed during landscape admission")
            require(stops.sha(read_landscape_camera(Path(args.landscape))) == args.landscape_sha256,
                    "Landscape camera changed during admission")
            study = locked_study(args)
            materials = "groveAlternatives" in study
            require(getattr(args,"material_triad",False) is materials, "Changed material sequence")
            count = ARC_FRAMES if args.landscape_sha256 in MOTION else MATERIAL_FRAMES if materials else len(CUT_NAMES) if "cuts" in study else 1
            required += args.width * args.height * 4 * count
        if args.replay:
            required += frames * args.width * args.height * 3
        if args.workload and not (folder / "workload.csv").exists():
            required = (args.cycles + 1) * Path(args.workload).stat().st_size
        toolchain.scratch(folder, required)
        if (not os.access(PLAYER, os.X_OK) or digest(PLAYER) != player or
                args.replay and digest(Path(args.replay)) != recording):
            raise ValueError("Recording or player changed during preparation. Start a new case.")
        if stamp:
            require(player_stamp() == stamp and digest(folder / "case.json") == case,
                    "Player or case changed during capture")
        if args.sequence:
            require(digest(folder / "identity.json") == binding
                    and digest(Path(args.sequence)) == digest(folder / "request.json"),
                    "Player, request or binding changed during capture")
            stops.bound(folder, recording, plan)
        # The lipo check was performed before waiting. Only use its result
        # once the exact same player bundle and case have been confirmed.
        return architecture
    available()
    if hasattr(args, "landscape"):
        from stage_smoke import fresh_survey, survey_contract, survey_owner
        contract = survey_contract(ROOT)
        intended = fresh_survey(ROOT, compact=args.compact, contract=contract)
        entry, camera_digest = landscape_camera(read_landscape_camera(Path(args.landscape)), args.seed, args.compact)
        require(camera_digest == args.landscape_sha256, "Landscape camera changed before launch")
        landscape_lens_extent(entry, intended)
    try:
        features = capture(args, folder, config, plan, available)
        if args.sequence:
            available()
            result = stops.verify(folder, recording, plan)
            require(result.get("identity") == binding, "Sequence identity changed during analysis")
            if args.compare:
                result["comparison"] = stops.compare(Path(args.compare), folder, result)
        elif args.replay:
            result, evidence = check_stop(folder, args)
            # Single-stop consumers compare summary.json to the exact player record.
            (folder / "features.json").write_bytes(stops.canonical(dict(features, **evidence)))
        elif hasattr(args, "landscape"):
            available()
            from workspace import unique
            entry, _ = landscape_camera(read_landscape_camera(Path(args.landscape)), args.seed, args.compact)
            row = json.loads(stops.read(folder / "landscape.json"), object_pairs_hook=unique)
            size = args.width, args.height
            log = stops.read(folder/"unity.log").decode(errors="replace")
            evidence = landscape_frames(folder, entry, row, args, intended, size, log)
            trace = stops.read(folder/"player-memory.jsonl").splitlines()
            river_queue = getattr(args,"river_queue",None)
            stop = isolation.PLAYER_STOP_BYTES
            require(trace and all(max(json.loads(line)[1:]) < stop for line in trace),
                    "Missing or out-of-bounds player memory samples")
            _, scenes = watch_defaults.scene_targets(log, size)
            scope = "Private Phase A static preview, sky lighting, conditional river mirror, no local cubemaps"
            cuts = "cuts" in locked_study(args)
            if cuts or args.landscape_sha256 in MOTION or getattr(args,"material_triad",False):
                require(scenes and all((s["width"],s["height"]) == size and s["scale"] == 1 for s in scenes),
                        "Camera motion requires native scene targets")
                scope = "Private Phase A sampled camera motion, fixed tick, sky lighting and clipped mirror. No match or timing result."
            if river_queue:
                scope = "Private isolated mirror request queue interval. Frame delivery and GPU busy time unknown."
            elif getattr(args,"material_triad",False):
                scope = "Private Phase A material comparison with restoration. Fresh controls checked separately."
            elif cuts:
                scope = "Private Phase A fixed regional cuts with restoration. Fresh controls checked separately."
            elif hasattr(args,"landscape_study"):
                scope = "Private Phase A landscape study. No timing or gameplay claim."
            result = dict(scope=scope, landscape=row, features=features,
                          player=player, case=case, readback=evidence, scenes=scenes)
            if river_queue:
                import river_queue as verify_river
                shot = row["frames"][0] if args.landscape_sha256 in MOTION else row
                require(shot["planar"] or args.landscape_sha256 in VARIABLE_MIRRORS, "Cannot time a skipped mirror")
                result["mirrorQueue"] = verify_river.verify(folder, digest=args.landscape_sha256, build=shot["build"])
        else:
            available()
            result = live_result(folder, args, contents)
            require(result["features"] == features, "Watch activation changed after launch")
    except Exception as exc:
        if args.sequence:
            stops.failure(folder, exc)
        raise
    print(save_summary(folder, result))


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        sys.exit(f"Watch failed. {exc}")
