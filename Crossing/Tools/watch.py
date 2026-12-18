"""Analyze one private, offscreen, normal-speed Watch AI vs AI session."""
import argparse
import json
import os
from pathlib import Path
import subprocess

from measure import ROOT, isolation, summary, values

PLAYER = ROOT / "Crossing/Builds/Diagnostics/The Crossing.app/Contents/MacOS/The Crossing"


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
    seen = set()
    for c in range(1, cycles + 1):
        group = [r for r in frames if int(r["cycle"]) == c]
        if len(group) < 12 or int(group[0]["tick"]) != 1:
            raise ValueError(f"Cycle {c} lacks a full observation window")
        rendered = int(group[-1]["rendered"]) - int(group[0]["rendered"])
        if rendered < .9 * (len(group) - 1):
            raise ValueError(f"Offscreen camera missing in cycle {c}")
        elapsed = float(group[-1]["wallSeconds"]) - float(group[0]["wallSeconds"])
        samples = {}
        for row in group[8:]:
            stamp = int(row["stamp"])
            if stamp <= 0 or stamp in seen:
                continue
            sample = samples.setdefault(stamp, {})
            for name in ("cpuMs", "mainMs", "renderMs", "gpuMs"):
                value = float(row[name])
                if value > 0:
                    sample[name] = value
        seen.update(samples)
        measurements = {}
        for name in ("cpuMs", "mainMs", "renderMs", "gpuMs"):
            data = [s[name] for s in samples.values() if name in s]
            measurements[name] = dict(valid=len(data), eligiblePolls=len(group)-8,
                                      timing=summary(data) if len(data) >= .9*(len(group)-8) else None)
        for name in ("draws", "triangles"):
            data = [int(row[name]) for row in group[8:] if int(row.get(name, -1)) > 0]
            measurements[name] = dict(valid=len(data), eligiblePolls=len(group)-8,
                                      count=summary(data) if len(data) >= .9*(len(group)-8) else None)
        results.append(dict(cycle=c, native=measurements, rendered=rendered,
                            simulationTicksPerSecond=(int(group[-1]["tick"]) - 1) / elapsed,
                            collections=int(group[-1]["collections"]) - int(group[0]["collections"])))
    return dict(cycles=results, memory=counters, notes=[
        "Offscreen camera, audio disabled. No displayed FPS measurement.",
        "Null timing means under 90% positive unique coverage. Poll tick is not source tick.",
        "Persistent idle growth is a lead only. Confirm retention with snapshots."])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cycles", type=int, default=3)
    parser.add_argument("--ticks", type=int, default=150)
    parser.add_argument("--seed", type=int, default=68231)
    parser.add_argument("--starts", type=int, default=0, choices=range(9))
    parser.add_argument("--compact", action="store_true")
    parser.add_argument("--west", choices=["FarShore", "Custodians"], default="FarShore")
    parser.add_argument("--view", choices=["all", "west", "east"], default="all")
    parser.add_argument("--output", required=True)
    parser.add_argument("--timeout", type=int, default=600)
    args = parser.parse_args()
    if not os.getenv("MERIDIAN_OWNER"):
        parser.error("Use benchmark/run-comparison.sh --watch")
    if not PLAYER.is_file():
        parser.error("Run Crossing/Tools/editor.sh diagnostics first")
    if not (1 <= args.cycles <= 100 and 60 <= args.ticks <= 108000 and
            0 < args.timeout <= 86400 and 0 <= args.seed <= 2147483647):
        parser.error("Invalid cycle count, tick window, timeout or seed")
    folder = Path(args.output).resolve()
    folder.mkdir(parents=True)
    args.output = str(folder)
    config = vars(args)
    (folder / "case.json").write_text(json.dumps(config, indent=2))
    environment = os.environ.copy()
    environment.update({"CROSSING_WATCH_" + k.upper(): str(int(v) if isinstance(v, bool) else v)
                        for k, v in config.items()})
    log = folder / "unity.log"
    isolation.check("watch-start")
    try:
        subprocess.run([PLAYER, "-batchmode", "-force-metal", "-noaudio", "-logFile", log],
                       cwd=PLAYER.parents[3], env=environment, timeout=args.timeout, check=True)
    finally:
        isolation.check("watch-exit-preview")
    if any(fragment in log.read_text(errors="replace") for fragment in
           ("Exception:", "Assertion failed", "Failed to initialize graphics")):
        raise RuntimeError(f"Unity reported a failure. Inspect {log}")
    result = analyze(folder, args.cycles, args.ticks)
    result["player"] = (folder / "player.txt").read_text().splitlines()
    report = folder / "summary.json"
    report.write_text(json.dumps(result, indent=2))
    print(report)


if __name__ == "__main__":
    main()
