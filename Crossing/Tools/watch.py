"""Run private offscreen Watch cycles, a single stop or a pinned sequence from an authorized recording."""
import argparse
import hashlib
import json
from math import isclose, isfinite
import os
from pathlib import Path
import re
import struct
import subprocess

from measure import ROOT, isolation, summary, values
import toolchain

PLAYER = ROOT / "Crossing/Builds/Diagnostics/The Crossing.app/Contents/MacOS/The Crossing"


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


def analyze(folder, cycles, ticks):
    memory = values(folder / "memory.csv")
    frames = values(folder / "frames.csv")
    if [(int(r["cycle"]), r["stage"]) for r in memory] != [
            (c, stage) for c in range(cycles + 1) for stage in ("open", "active", "idle")]:
        raise ValueError("Incomplete match lifecycle")
    if any(int(r["tick"]) < ticks for r in memory if r["stage"] == "active"):
        raise ValueError("Match ended before the requested tick")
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
    seen = {int(row["stamp"]) for row in frames if int(row["cycle"]) == 0}
    for c in range(1, cycles + 1):
        group = [r for r in frames if int(r["cycle"]) == c]
        if len(group) < 12 or int(group[0]["tick"]) != 1:
            raise ValueError(f"Cycle {c} lacks a full observation window")
        first = int(group[0]["pollFrame"])
        if any(int(row["pollFrame"]) != first + i for i, row in enumerate(group)):
            raise ValueError(f"Missing or reordered poll in cycle {c}")
        rendered = int(group[-1]["rendered"]) - int(group[0]["rendered"])
        if rendered < .9 * (len(group) - 1):
            raise ValueError(f"Offscreen camera missing in cycle {c}")
        # The clock is sampled before rendering but the row is written afterwards.
        # Exclude the first costly load from the rate and report its delayed timings separately.
        elapsed = float(group[-1]["wallSeconds"]) - float(group[8]["wallSeconds"])
        # Keep one slot per poll. Duplicate or invalid samples reduce coverage
        # and break hitch streaks even across the transition/steady boundary.
        cpu = []
        samples = {name: [] for name in ("cpuMs", "mainMs", "renderMs", "gpuMs")}
        for i, row in enumerate(group):
            stamp = int(row["stamp"])
            if stamp <= 0 or stamp in seen:
                cpu.append((stamp, 0))
                continue
            seen.add(stamp)
            ms = float(row["cpuMs"])
            cpu.append((stamp, ms if isfinite(ms) and ms > 0 else 0))
            if i >= 8:
                for name, data in samples.items():
                    value = float(row[name])
                    if isfinite(value) and value > 0:
                        data.append(value)
        transition, steady = cpu[:8], cpu[8:]
        valid = sum(ms > 0 for _, ms in transition)
        measurements = {}
        for name, data in samples.items():
            measurements[name] = dict(valid=len(data), eligiblePolls=len(steady),
                                      timing=summary(data) if len(data) >= .9*len(steady) else None)
        for name in ("draws", "triangles"):
            data = [int(row[name]) for row in group[8:] if int(row.get(name, -1)) > 0]
            measurements[name] = dict(valid=len(data), eligiblePolls=len(group)-8,
                                      count=summary(data) if len(data) >= .9*(len(group)-8) else None)
        results.append(dict(cycle=c, native=measurements, rendered=rendered,
                            transitionCpuCoverage=dict(valid=valid, eligiblePolls=len(transition)),
                            transitionCpuHitches=hitches(transition) if valid >= .9*len(transition) else None,
                            cpuHitches=hitches(steady) if measurements["cpuMs"]["timing"] else None,
                            simulationTicksPerSecond=(int(group[-1]["tick"]) - int(group[8]["tick"])) / elapsed,
                            collections=int(group[-1]["collections"]) - int(group[0]["collections"])))
    return dict(cycles=results, memory=counters, notes=[
        "Offscreen camera, audio disabled. No displayed FPS measurement.",
        "Null timing means under 90% positive unique coverage. Poll tick is not source tick.",
        "Persistent idle growth is a lead only. Confirm retention with snapshots."])


def digest(path):
    sha = hashlib.sha256()
    with path.open("rb") as file:
        for block in iter(lambda: file.read(1024 * 1024), b""):
            sha.update(block)
    return sha.hexdigest()


def check_stop(folder, args):
    stop = json.loads((folder / "stop.json").read_text())
    if (stop["name"] != args.stop or stop["tick"] != args.tick or
            stop["pov"] != {"all": -1, "west": 0, "east": 1}[args.view] or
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
    image = folder / (args.stop + ".png")
    with image.open("rb") as file:
        header = file.read(24)
        file.seek(max(0, image.stat().st_size - 12))
        end = file.read()
    if (header != b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR" + struct.pack(">II", 1440, 900) or
            end != b"\0\0\0\0IEND\xaeB\x60\x82" or stop["frameSha256"] != digest(image)):
        raise ValueError("Wrong, incomplete or damaged Watch image")
    return stop


def parse_case(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cycles", type=int, default=3)
    parser.add_argument("--ticks", type=int, default=150)
    parser.add_argument("--seed", type=int, default=68231)
    parser.add_argument("--starts", type=int, default=0, choices=range(9))
    parser.add_argument("--compact", action="store_true")
    parser.add_argument("--west", choices=["FarShore", "Custodians"], default="FarShore")
    parser.add_argument("--view", choices=["all", "west", "east"])
    parser.add_argument("--output")
    parser.add_argument("--timeout", type=int, default=600)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--gpu", action="store_true", help="Reserve extra GPU capacity for a functional replay capture")
    mode.add_argument("--timing", action="store_true", help="Reserve exclusive timing for a replay. Live cycles always run exclusively.")
    parser.add_argument("--no-record", dest="record", action="store_false",
                        help="disable live cycle recording for historical timing comparisons")
    parser.add_argument("--replay", metavar="FILE.rcm", help="local recording for offscreen capture")
    parser.add_argument("--stop", nargs=2, metavar=("NAME", "TICK"))
    parser.add_argument("--sequence", metavar="PLAN", help="private JSON plan with precise scenario replay cursors")
    parser.add_argument("--verify-sequence", metavar="FOLDER", help="recheck a retained sequence without Unity")
    parser.add_argument("--compare", metavar="FOLDER", help="also compare to an earlier verified sequence")
    parser.add_argument("--dry-run", action="store_true", help="check sequence inputs without launching a player")
    parser.add_argument("--inputs", type=int, help="inputs to include at that tick (default all)")
    camera = parser.add_mutually_exclusive_group()
    camera.add_argument("--camera", choices=["overview", "home"])
    camera.add_argument("--pose", type=float, nargs=6, metavar=("X", "Y", "Z", "RANGE", "PITCH", "YAW"))
    args = parser.parse_args(argv)
    if args.gpu and not args.replay:
        parser.error("GPU sharing needs a functional replay. Live timing cycles remain exclusive.")
    if bool(args.output) == bool(args.verify_sequence):
        parser.error("Choose a fresh --output directory or --verify-sequence FOLDER")
    if not (1 <= args.cycles <= 100 and 60 <= args.ticks <= 108000 and
            0 < args.timeout <= 86400 and 0 <= args.seed <= 2147483647):
        parser.error("Invalid cycle count, tick window, timeout or seed")
    if not args.sequence and (args.dry_run or args.compare and not args.verify_sequence):
        parser.error("--compare and --dry-run require --sequence")
    if args.verify_sequence and args.sequence:
        parser.error("--verify-sequence uses the retained plan")
    if (args.sequence or args.verify_sequence) and (not args.replay or any(v is not None for v in
            (args.stop, args.inputs, args.camera, args.pose, args.view))):
        parser.error("Use --sequence with --replay only. Set the cursor and camera in each shot.")
    args.view = args.view or "all"
    if args.replay is None:
        if any(v is not None for v in (args.stop, args.inputs, args.camera, args.pose)):
            parser.error("Stop and camera options require --replay")
        return args
    source = Path(args.replay).resolve()
    if source.suffix != ".rcm" or not source.is_file():
        parser.error("Choose an existing .rcm recording")
    if args.sequence or args.verify_sequence:
        args.replay, args.record = str(source), False
        if args.sequence:
            args.sequence = str(Path(args.sequence).resolve(strict=True))
        if args.compare:
            args.compare = str(Path(args.compare).resolve(strict=True))
        return args
    if not args.stop or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_-]{0,79}", args.stop[0]):
        parser.error("--replay requires --stop NAME TICK with a simple file name")
    args.stop, tick = args.stop
    if (not re.fullmatch(r"[0-9]{1,10}", tick) or int(tick) > 2147483647 or
            args.inputs is not None and not 0 <= args.inputs <= 2147483647):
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
    for key, value in config.items():
        if value is None:
            continue
        if isinstance(value, list):
            value = ",".join(map(str, value))
        env["CROSSING_WATCH_" + key.upper()] = str(int(value) if isinstance(value, bool) else value)
    return env


def resource_for(args):
    if not args.replay or args.timing:
        return "measure"
    return "gpu" if args.gpu else "player"


def main():
    args = parse_case()
    if args.verify_sequence:
        import watch_stops
        folder = Path(args.verify_sequence).resolve(strict=True)
        result = watch_stops.recheck(folder, digest(Path(args.replay)))
        if args.compare:
            result["comparison"] = watch_stops.compare(Path(args.compare), folder)
        print(json.dumps(result, indent=2))
        return
    if not args.dry_run and not (os.getenv("MERIDIAN_OWNER") or os.getenv("CROSSING_WATCH_WRAPPER")):
        raise SystemExit("Use benchmark/run-comparison.sh --watch")
    if not PLAYER.is_file() or not os.access(PLAYER, os.X_OK):
        raise SystemExit("Run Crossing/Tools/editor.sh diagnostics first")
    folder = Path(args.output).resolve()
    if ROOT in folder.parents:
        raise SystemExit("Choose a private output directory outside the checkout")
    folder.mkdir(mode=0o700, parents=True)
    args.output = str(folder)
    config = dict(vars(args))
    resource = resource_for(args)
    del config["gpu"], config["timing"]
    (folder / "case.json").write_text(json.dumps(config, indent=2))
    if args.sequence:
        import watch_stops
        try:
            plan = watch_stops.bind(folder, Path(args.sequence), digest(Path(args.replay)), PLAYER, ROOT)
            if args.compare:
                watch_stops.compatible(Path(args.compare), folder)
            if args.dry_run:
                print(folder / "sequence.json")
                return
            config = dict(config, sequence=str(folder / "sequence.json"))
        except Exception as exc:
            watch_stops.failure(folder, exc)
            raise
    environment = player_environment(folder, config)
    recording = digest(Path(args.replay)) if args.replay else None
    player = digest(PLAYER)
    def available():
        toolchain.scratch(folder, Path(args.replay).stat().st_size if args.replay else 1)
        if (not os.access(PLAYER, os.X_OK) or digest(PLAYER) != player or
                args.replay and digest(Path(args.replay)) != recording):
            raise ValueError("Recording or player changed during preparation. Start a new case.")
    available()
    if args.sequence and (folder / "inspection.json").exists():
        environment["ATLAS_INSPECTION"] = str(folder / "inspection.json")
    log = folder / "unity.log"
    try:
        with isolation.slot(resource, 5400):
            available()
            isolation.check("watch-start")
            try:
                command = [PLAYER, "-batchmode", "-force-metal", "-noaudio", "-logFile", log]
                if os.getenv("MERIDIAN_JOB_WORKERS"):
                    command.extend(["-job-worker-count", os.environ["MERIDIAN_JOB_WORKERS"]])
                if args.sequence and 'generation' in plan['shots'][0]:
                    import scale_session
                    scale_session.capture(command, environment, args.timeout, folder, plan)
                else:
                    isolation.command(command, cwd=PLAYER.parents[3], env=environment, timeout=args.timeout, check=True)
            finally:
                isolation.check("watch-exit")
        if any(fragment in log.read_text(errors="replace") for fragment in
               ("Exception:", "Assertion failed", "Failed to initialize graphics", "Shader error")):
            raise RuntimeError(f"Unity reported a failure. Inspect {log}")
        if args.sequence:
            result = watch_stops.verify(folder, digest(Path(args.replay)), plan)
            if args.compare:
                result["comparison"] = watch_stops.compare(Path(args.compare), folder)
        elif args.replay:
            result = check_stop(folder, args)
        else:
            result = analyze(folder, args.cycles, args.ticks)
            result["player"] = (folder / "player.txt").read_text().splitlines()
            if args.record:
                result["recordings"] = [digest(folder / f"cycle-{i}.rcm") for i in range(args.cycles + 1)]
    except Exception as exc:
        if args.sequence:
            watch_stops.failure(folder, exc)
        raise
    report = folder / "summary.json"
    report.write_text(json.dumps(result, indent=2))
    print(report)


if __name__ == "__main__":
    main()
