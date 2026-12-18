"""Exercise the actual worker, including the watchdog. One exclusive run."""
import argparse
import json
import os
from pathlib import Path
import sys

import runner

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "benchmark"))
import isolation


def compare(reference, candidate):
    """Check equal state, command/event history and both filtered reports."""
    a, b = (runner.read(d / "case.json") for d in (reference, candidate))
    for key in set(a) | set(b):
        if key not in {"pace", "speed"} and a.get(key) != b.get(key):
            raise ValueError(f"Different input {key}")
    def checkpoints(folder):
        with (folder / "checkpoints.jsonl").open() as stream:
            for line in stream:
                yield json.loads(line)
    count = 0
    for expected, actual in zip(checkpoints(reference), checkpoints(candidate), strict=True):
        for key in ("tick", "winner", "digest", "seats", "orders", "events", "missed", "history"):
            if expected[key] != actual[key]:
                raise ValueError(f"{candidate} differs at tick {expected['tick']} in {key}")
        count += 1
    if not count:
        raise ValueError("No checkpoints")
    for folder in (reference, candidate):
        result = runner.read(folder / "result.json")
        if result["status"] != "passed" or result["tick"] != expected["tick"] or result["missed"] or (
                result["stateHash"] != expected["history"] or result["winner"] != expected["winner"]):
            raise ValueError(f"Invalid completion in {folder}")
    return count


def verify(worker, root, ticks):
    root.mkdir(parents=True, exist_ok=False)

    def run(name, *args, expected=0):
        folder = root / name
        code = runner.main(["--worker", str(worker), "--out", str(folder), *map(str, args)])
        if code != expected:
            raise ValueError(f"Unexpected outcome for {name}. Inspect {folder}/worker.log")
        return folder

    run("controls", "--timeout", 60, "--", "--controls", 1)
    for fault, kind in (("freeze", "no-progress"), ("crash", "abnormal-exit"),
                        ("blocked", "invariant"), ("diverge", "invariant"), ("hold", "window")):
        case = run(fault, "--timeout", 2, "--", "--fault", fault, "--ticks", 90, "--pace", 0,
                   expected=0 if fault == "hold" else 2)
        if runner.read(case / "report.json")["kind"] != kind:
            raise ValueError(f"Wrong classification for {fault}")
        run(fault + "-repeat", "--replay", case)

    results = []
    for name, scenario, west, compact, starts, winner in [
            ("wide", "live", 1, 0, 0, None), ("compact", "live", 0, 1, 8, None),
            ("strike", "strike", 0, 0, 0, 0), ("draw", "draw", 1, 0, 0, 2)]:
        for speed in (1, 8, 10, 0):
            case = run(f"{name}-{speed}", "--", "--ticks", ticks, "--speed", speed,
                       "--pace", 0, "--scenario", scenario, "--west", west,
                       "--compact", compact, "--starts", starts)
            result = runner.read(case / "result.json")
            if winner is not None and result["winner"] != winner:
                raise ValueError(f"Wrong winner in {case}")
            baseline = root / (name + "-1")
            count = compare(baseline, case)
            results.append(dict(case=case.name, checkpoints=count, **result))
    # Separate real wall-clock pacing from the long virtual-clock comparisons.
    for speed in (1, 10):
        case = run(f"paced-{speed}", "--", "--speed", speed, "--ticks", 300, "--interval", 150)
        count = compare(root / "paced-1", case)
        results.append(dict(case=case.name, checkpoints=count, **runner.read(case / "result.json")))
    runner.save(root / "verified.json", results)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--ticks", type=int, default=900)
    options = parser.parse_args()
    if not os.getenv("MERIDIAN_OWNER"):
        parser.error("Use benchmark/run-comparison.sh --verify-diagnostics")
    isolation.check("verify-start")
    try:
        verify(options.worker, options.out, options.ticks)
    finally:
        isolation.check("verify-exit")
