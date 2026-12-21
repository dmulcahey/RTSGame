"""Run controlled challenges, then compare blind observations with receipts."""
import argparse
import math
import os
from pathlib import Path
import sys

import discovery
import discovery_proof
import runner

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "benchmark"))
import isolation

# Acceptance contract belongs to the grader only. All use the same opening.
EXPECTED = dict(none=None, hold=None, freeze="no-progress", crash="abnormal-exit",
                exception="gameplay-exception", blocked="production-stall", diverge="health-range", credit="ledger",
                map="pickup-access", loop="repeated-refusal")


WINDOW = 600


# A receipt is ground truth for grading only. Detectors never receive it.
TARGET = {
    "freeze": ("phase",), "crash": ("phase",), "exception": ("exceptionType", "site"),
    "hold": ("seat", "actor", "job"), "blocked": ("seat", "actor", "job"),
    "diverge": ("actor", "health", "maximum"), "credit": ("seat", "deltaAlloy"),
    "map": ("seat", "node"), "loop": ("actor", "seat", "action"),
}


def matches(row, target):
    return all(row.get(k) == v for k, v in target.items())


def budgets(path):
    case = runner.read(path / "case.json")
    return dict(rate=case["rate"], think=case["thinkTicks"],
                timeout=runner.read(path / "manifest.json")["timeout"])


def expected_delay(mode, rate, think):
    # Production first samples the new job one step after staging. The fourth
    # rejection follows three decision intervals after the first order.
    return {"blocked": rate + 1, "loop": 3 * think}.get(mode, 0)


def grade(mode, report, rows, receipt, *, rate=None, think=None, timeout=None):
    expected = EXPECTED[mode]
    verdict = dict(expected=expected, observed=rows, trigger=None, target=None, latencyTicks=None)
    if (report["status"] not in ("passed", "incident") or
            any(type(n) is not int or n <= 0 for n in (rate, think)) or
            type(timeout) not in (int, float) or not math.isfinite(timeout) or timeout <= 0):
        return dict(verdict, result="invalid")
    if mode == "none":
        if receipt is not None:
            return dict(verdict, result="invalid")
        return dict(verdict, result="false-positive" if rows or report["status"] != "passed" else "clean")
    if receipt is None:
        return dict(verdict, result="not-exercised")
    target, tick = receipt.get("target"), receipt.get("tick")
    if (receipt.get("fault") != mode or type(tick) is not int or tick < 1
            or not isinstance(target, dict) or set(target) != set(TARGET[mode])
            or any(v is None for v in target.values())):
        return dict(verdict, result="invalid")
    verdict.update(trigger=tick, target=target)
    if mode == "hold":
        if rows or report["status"] != "passed":
            return dict(verdict, result="false-positive")
        for sample in report.get("denied", []):
            if (matches(sample, target) and sample.get("reason") == "power"
                    and sample["remaining"] > 0 and tick <= sample["since"]
                    and sample["since"] + rate <= sample["tick"] <= report["tick"]):
                return dict(verdict, result="clean", denial=sample)
        return dict(verdict, result="not-exercised")
    if not rows:
        return dict(verdict, result="missed")
    if len(rows) != 1:
        return dict(verdict, result="false-positive")
    row = rows[0]
    if row["kind"] != expected or not matches(row, target):
        return dict(verdict, result="misclassified")
    if not tick <= row["tick"] <= report["tick"]:
        return dict(verdict, result="invalid")
    if mode in ("freeze", "crash"):
        if row["tick"] != tick or (mode == "crash" and report["exitCode"] != 17):
            return dict(verdict, result="invalid")
        elapsed = report["seconds"] - report["lastAdvanceSeconds"]
        if not math.isfinite(elapsed) or elapsed < 0 or (mode == "freeze" and elapsed < timeout):
            return dict(verdict, result="invalid")
        verdict["sinceProgressSeconds"] = elapsed
    else:
        delay = row["tick"] - tick
        if ((delay != expected_delay(mode, rate, think))
                or (mode == "blocked" and row.get("age") != rate)
                or (mode == "loop" and row.get("count") != 4)):
            return dict(verdict, result="invalid")
        verdict["latencyTicks"] = delay
    return dict(verdict, result="detected")


def challenges(mode, path, score):
    """Mutate copies of observations only. An unchanged replay cannot excuse a failed control."""
    report = runner.read(path / "report.json")
    receipt = path / "injection.json"
    receipt = runner.read(receipt) if receipt.exists() else None
    rows = score["observed"]
    limits = budgets(path)

    def check(data, evidence, expected):
        return grade(mode, data, evidence, receipt, **limits)["result"] == expected

    if mode in ("none", "hold"):
        results = dict(falseAlarm=check(report, [dict(kind="production-stall")], "false-positive"))
        if mode == "hold":
            results["missingDenial"] = check(dict(report, denied=[]), [], "not-exercised")
        return results
    if not rows or not score["target"]:
        return dict(exercised=False)
    checks = dict(suppressed=check(report, [], "missed"),
                  unrelated=check(report, [dict(kind="unrelated")], "misclassified"),
                  premature=check(report, [dict(rows[0], tick=score["trigger"]-1)], "invalid"))
    checks["extraAlert"] = check(report, rows + [dict(kind="unrelated", tick=0)], "false-positive")
    if mode == "freeze":
        early = dict(report, seconds=report["lastAdvanceSeconds"] + limits["timeout"] / 2)
        checks["earlyTimeout"] = check(early, rows, "invalid")
    if mode in ("blocked", "loop"):
        late = rows[0]["tick"] + 1
        checks["late"] = check(dict(report, tick=max(report["tick"], late)),
                               [dict(rows[0], tick=late)], "invalid")
    for key in TARGET[mode]:
        wrong = dict(rows[0])
        value = wrong[key]
        wrong[key] = value + 1 if type(value) is int else value + "-other"
        checks["wrong-" + key] = check(report, [wrong], "misclassified")
    return checks


def evaluate(mode, path):
    report = runner.read(path / "report.json")
    rows = discovery.findings(path)
    receipt = path / "injection.json"
    if report["status"] not in ("passed", "incident"):
        return grade(mode, report, rows, None)
    score = grade(mode, report, rows, runner.read(receipt) if receipt.exists() else None,
                  **budgets(path))
    if score["result"] not in ("clean", "detected") or mode in ("freeze", "crash", "exception"):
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


def boundary(worker, root, mode, score):
    """End immediately before observation on the pinned training opening."""
    if mode == "map":
        # The detached west obstruction must leave the other bank usable.
        banks = runner.read(root / mode / "audit.json")["map"]["banks"]
        return bool(banks[1]["complete"] and not banks[1]["issue"])
    limits = budgets(root / mode)
    due = score["trigger"] + expected_delay(mode, limits["rate"], limits["think"])
    end = due if mode == "loop" else due - 1
    if end < 1:
        return False
    edge = root / (mode + "-boundary")
    code = runner.main(["--worker", str(worker), "--out", str(edge), "--timeout", "2",
                        "--", "--ticks", str(end), "--pace", "0", "--fault", mode])
    if code or discovery.findings(edge) or runner.read(edge / "report.json")["tick"] != end:
        return False
    receipt = edge / "injection.json"
    if mode in ("loop", "blocked"):
        return receipt.exists() and runner.read(receipt) == runner.read(root / mode / "injection.json")
    return not receipt.exists()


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
                                                  ("result", "trigger", "target", "observed", "latencyTicks"))
        score["checks"] = challenges(mode, case, score) if score["result"] in ("clean", "detected") else {}
        if expected and score["result"] == "detected":
            score["checks"]["edge"] = boundary(worker, root, mode, score)
        score["accepted"] = (score["reproduced"] and score["result"] == ("detected" if expected else "clean")
                             and bool(score["checks"]) and all(score["checks"].values()))
        scores[mode] = score
    for mode, expected in EXPECTED.items():
        if expected:
            scores[mode]["accepted"] &= scores["none"]["accepted"] and scores["hold"]["accepted"]
    discovery_passed = discovery_proof.exercise(worker, root / "discovery")
    passed = discovery_passed and all(s["accepted"] for s in scores.values())
    runner.save(root / "scorecard.json", dict(passed=passed, scores=scores, discoveryPassed=discovery_passed))
    lines = ["# Detector controls", "", f"Overall {'PASS' if passed else 'FAIL'}", "",
             "|Fixture|Expected|Observed|Verdict|Trigger|Delay (ticks)|Replay|Accepted|",
             "|---|---|---|---|---:|---:|---|---|"]
    for mode, score in scores.items():
        observed = ", ".join(row["kind"] for row in score["observed"])
        delay = score["latencyTicks"]
        lines.append(f"|[{mode}]({mode}/report.json)|{score['expected'] or 'quiet'}|{observed or 'quiet'}|"
                     f"{score['result']}|{score['trigger'] or '—'}|{delay if delay is not None else '—'}|"
                     f"{score['reproduced']}|{score['accepted']}|")
    lines += ["", f"[Discovery proof](discovery/proof.md) · {'PASS' if discovery_passed else 'FAIL'}", "",
              "Scope limited to this worker, opening and targets. Both quiet controls must pass.",
              "See scorecard.json for target, independent control checks and seconds since last observed progress.",
              "Replay alone does not establish correct attribution. Other systems remain unverified."]
    (root / "scorecard.md").write_text("\n".join(lines)+"\n")
    return passed


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    options = parser.parse_args()
    if not os.getenv("MERIDIAN_OWNER"):
        parser.error("Use benchmark/run-comparison.sh --scorecard")
    isolation.owned("measure")
    isolation.check("scorecard-start")
    try:
        sys.exit(0 if exercise(options.worker, options.out) else 1)
    finally:
        isolation.check("scorecard-exit")
