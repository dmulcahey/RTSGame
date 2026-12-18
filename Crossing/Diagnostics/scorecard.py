"""Run controlled challenges, then compare blind observations with receipts."""
import argparse
import os
from pathlib import Path
import sys

import discovery
import runner

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "benchmark"))
import isolation

# Acceptance contract belongs to the grader only. All use the same opening.
EXPECTED = dict(none=None, hold=None, freeze="no-progress", crash="abnormal-exit",
                blocked="production-stall", diverge="health-range", credit="ledger",
                map="pickup-access", loop="repeated-refusal")


WINDOW = 600


def grade(mode, report, rows, receipt):
    expected = EXPECTED[mode]
    verdict = dict(expected=expected, observed=rows, trigger=None, latencyTicks=None)
    if report["status"] not in ("passed", "incident"):
        return dict(verdict, result="invalid")
    if mode != "none" and receipt is None:
        return dict(verdict, result="not-exercised")
    if receipt is not None:
        if (mode == "none" or receipt.get("fault") != mode or
                type(receipt.get("tick")) is not int or receipt["tick"] < 1):
            return dict(verdict, result="invalid")
        verdict["trigger"] = receipt["tick"]
    if expected is None:
        return dict(verdict, result="false-positive" if rows or report["status"] != "passed" else "clean")
    if not rows:
        return dict(verdict, result="missed")
    row = rows[0]
    if row["kind"] != expected or (mode == "loop" and
            (row.get("action") != "March" or row.get("seat") != 0 or row.get("actor") != 2147483647)):
        return dict(verdict, result="misclassified")
    if mode in ("freeze", "crash"):
        # Before() fires between steps, at the last completed tick.
        if row["tick"] != receipt["tick"] or (mode == "crash" and report["exitCode"] != 17):
            return dict(verdict, result="invalid")
        verdict["sinceHeartbeatSeconds"] = report["seconds"] - report["lastAdvanceSeconds"]
    else:
        if not receipt["tick"] <= row["tick"] <= report["tick"]:
            return dict(verdict, result="invalid")
        verdict["latencyTicks"] = row["tick"] - receipt["tick"]
    return dict(verdict, result="detected")


def evaluate(mode, path):
    report = runner.read(path / "report.json")
    rows = discovery.findings(path)
    receipt = path / "injection.json"
    score = grade(mode, report, rows, runner.read(receipt) if receipt.exists() else None)
    if score["result"] not in ("clean", "detected") or mode in ("freeze", "crash"):
        return score
    # Verify the challenge actually exercised its intended condition on both runs.
    if "auditHash" not in report or "coverageHash" not in report:
        return dict(score, result="invalid")
    audit = runner.read(path / "audit.json")
    if mode in ("none", "hold", "loop") and (
            report["kind"] != "window" or report["tick"] != WINDOW):
        return dict(score, result="invalid")
    if mode == "map":
        west, east = audit["map"]["banks"]
        if west["openPickupLanes"] or not east["complete"]:
            return dict(score, result="invalid")
    if mode == "credit" and not audit["banks"][0]["deliveries"]:
        return dict(score, result="invalid")
    if mode in ("blocked", "hold"):
        counts = runner.read(path / "coverage.json")["counts"]
        if counts.get("queue", 0) < runner.read(path / "case.json")["rate"]:
            return dict(score, result="invalid")
    return score


def exercise(worker, root):
    root.mkdir(parents=True, exist_ok=False)
    scores = {}
    for mode, expected in EXPECTED.items():
        case, repeat = root / mode, root / (mode + "-repeat")
        runner.main(["--worker", str(worker), "--out", str(case), "--timeout", "2",
                     "--", "--ticks", str(WINDOW), "--pace", "0", "--fault", mode])
        score = evaluate(mode, case)
        code = runner.main(["--worker", str(worker), "--out", str(repeat), "--replay", str(case)])
        again = evaluate(mode, repeat)
        score["reproduced"] = code == 0 and all(score[k] == again[k] for k in
                                                  ("result", "trigger", "observed"))
        score["accepted"] = score["reproduced"] and score["result"] == ("detected" if expected else "clean")
        scores[mode] = score
    passed = all(s["accepted"] for s in scores.values())
    runner.save(root / "scorecard.json", dict(passed=passed, scores=scores))
    lines = ["# Detector controls", "", f"Overall {'PASS' if passed else 'FAIL'}", "",
             "|Fixture|Expected|Observed|Verdict|Trigger|Delay (ticks)|Replay|",
             "|---|---|---|---|---:|---:|---|"]
    for mode, score in scores.items():
        observed = ", ".join(row["kind"] for row in score["observed"])
        delay = score["latencyTicks"]
        lines.append(f"|[{mode}]({mode}/report.json)|{score['expected'] or 'quiet'}|{observed or 'quiet'}|"
                     f"{score['result']}|{score['trigger'] or '—'}|{delay if delay is not None else '—'}|"
                     f"{score['reproduced']}|")
    (root / "scorecard.md").write_text("\n".join(lines)+"\n")
    return passed


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    options = parser.parse_args()
    if not os.getenv("MERIDIAN_OWNER"):
        parser.error("Use benchmark/run-comparison.sh --scorecard")
    isolation.check("scorecard-start")
    try:
        sys.exit(0 if exercise(options.worker, options.out) else 1)
    finally:
        isolation.check("scorecard-exit")
