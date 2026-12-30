"""Run isolated Core challenges and separate counterfactual population checks."""
from copy import deepcopy

import baseline
import pairs
import runner
import trends


EXPECTED = {"none": None, "slow": "tick-budget", "retain": "memory-growth", "drought": "opening-drought"}
WINDOW = 3600


def accepts(mode, rows, receipt):
    """Compare only after ordinary analysis. The contracts below pin this opening."""
    if mode == "none":
        return not rows and receipt is None
    if (not receipt or receipt["fault"] != mode or len(rows) != 1
            or rows[0]["kind"] != EXPECTED[mode]):
        return False
    row, target = rows[0], receipt["target"]
    trigger = receipt["tick"]
    if not 0 < trigger <= row["tick"] <= WINDOW:
        return False
    if mode == "slow":
        return (row["tick"] == trigger == 601 and row["count"] == target["count"] == 18
                and row["peakMs"] >= target["delayMs"] == 40 and target["every"] == 10)
    if mode == "retain":
        # The challenge touches 40 MiB. GC and runtime caches move independently.
        return (trigger == 600 and row["tick"] == WINDOW and target["every"] == 300
                and target["bytes"] == 4 * trends.MIB and target["count"] == 10
                and all(row["floors"][k][2] - row["floors"][k][0] >= 24 * trends.MIB
                        for k in ("managed", "workingSet")))
    return (row["seat"] == target["seat"] == 0 and row["tick"] == 2700
            and row["opponentLoads"] >= 15)


def allocations(path):
    rows = trends.read_trace(path, 300, WINDOW)
    last, deltas = 0, {}
    for row in rows:
        deltas[row["tick"]] = row["allocated"] - last
        last = row["allocated"]
    return deltas


def allocation_schedule(extra):
    # Compare independently sampled cumulative allocation deltas to a matched
    # clean process. Allow GC counter granularity and one-time receipt overhead.
    return (set(extra) == set(range(300, WINDOW + 1, 300))
            and all(abs(n - (4 * trends.MIB if 600 <= tick <= 3300 else 0))
                    <= trends.MIB // 2 for tick, n in extra.items()))


def assess(mode, path, clean):
    data = trends.record(path, mode)
    rows = trends.local(data)
    receipt = path / "injection.json"
    receipt = runner.read(receipt) if receipt.exists() else None
    result = data["result"]
    checks = dict(signal=accepts(mode, rows, receipt), window=result["tick"] == WINDOW,
                  noOtherAlerts=not data["audit"]["leadCount"])
    extra = None
    if mode == "none":
        checks["active"] = all(n > 0 for n in data["samples"][-1]["deliveries"])
    elif clean:
        checks["matchedGameplay"] = (result["stateHash"] == clean) == (mode != "drought")
        if mode == "retain":
            reference = allocations(path.with_name(path.name.replace("retain", "none")))
            extra = {t: n - reference[t] for t, n in allocations(path).items()}
            checks["allocationSchedule"] = allocation_schedule(extra)
            checks["missingChunk"] = not allocation_schedule({**extra, 2100: 0})
        checks["suppressed"] = not accepts(mode, [], receipt)
        checks["unrelated"] = not accepts(mode, [dict(kind="other")], receipt)
        if checks["signal"]:
            wrong = deepcopy(receipt)
            field = {"slow": "count", "retain": "bytes", "drought": "seat"}[mode]
            wrong["target"][field] += 1
            checks["wrongTarget"] = not accepts(mode, rows, wrong)
            checks["premature"] = not accepts(mode, [dict(rows[0], tick=receipt["tick"]-1)], receipt)
    else:
        checks["missingControl"] = False
    return dict(checks=checks, observations=rows, receipt=receipt, history=result["stateHash"],
                extraAllocatedBytes=extra,
                evaluationDelayTicks=WINDOW-receipt["tick"] if receipt else None)


def synthetic():
    """Damage only copies of measurements. Never issue orders or alter actual outcomes."""
    records = [dict(key=str(i), case=dict(board=str(i), compact=False, west="FarShore"),
                    opening=dict(tick=9000, orders=100, damageEvents=100, units=30)) for i in range(5)]
    checks = dict(neutral=not trends.outliers(records)[0])
    records[-1]["opening"]["orders"] = 150
    rows, eligible = trends.outliers(records)
    checks["outlier"] = (eligible == 5 and len(rows) == 1 and rows[0]["case"] == "4"
                         and rows[0]["metric"] == "orders" and rows[0]["direction"] == "high")
    checks["small"] = not trends.outliers(records[1:])[0]
    records[-1]["opening"]["orders"] = 149
    checks["belowThreshold"] = not trends.outliers(records)[0]
    sample = dict(deliveries=[4, 4], units=10, managed=1000, workingSet=2000, damageEvents=1, orders=1)
    data = dict(case=dict(rate=30), key="synthetic", result=dict(tickMs=dict(overBudget=2)),
                samples=[dict(sample, tick=300), dict(sample, tick=5700)])
    rows = trends.local(data)
    checks["quiet"] = len(rows) == 1 and rows[0]["kind"] == "quiet-front" and rows[0]["since"] == 300
    for field in ("units", "damageEvents", "deliveries"):
        active = deepcopy(data)
        active["samples"][-1][field] = [5, 4] if field == "deliveries" else 15
        checks["active-" + field] = not trends.local(active)
    data["samples"][-1]["tick"] -= 1
    checks["shortQuiet"] = not trends.local(data)
    checks["transient"] = not trends.memory([dict(sample, managed=i, workingSet=i)
                                             for i in [1]*3+[40*trends.MIB]*3+[1]*3])
    return dict(gameplay=checks, paired=pairs.controls(), baseline=baseline.controls())


def exercise(worker, root, *, purpose):
    root.mkdir()
    controls, clean = {}, None
    for mode in EXPECTED:
        case, repeat = root / mode, root / (mode + "-repeat")
        def run(path, args):
            return runner.main(["--purpose", purpose, "--worker", str(worker), "--out", str(path), *args])
        if run(case, ["--", "--fault", mode, "--speed", "0", "--pace", "0",
                      "--ticks", str(WINDOW), "--interval", "300"]) or run(repeat, ["--replay", str(case)]):
            controls[mode] = dict(accepted=False, reason="Inspect worker and replay reports")
            continue
        first, again = (assess(mode, path, clean) for path in (case, repeat))
        passed = all(all(item["checks"].values()) for item in (first, again))
        accepted = passed and first["receipt"] == again["receipt"]
        controls[mode] = dict(accepted=accepted, original=first, replay=again)
        if mode == "none" and accepted:
            clean = first["history"]
    counterfactual = synthetic()
    passed = (all(item["accepted"] for item in controls.values())
              and all(checks and all(checks.values()) for checks in counterfactual.values()))
    runner.save(root / "proof.json", dict(passed=passed, controls=controls, synthetic=counterfactual))
    lines = ["# Discovery controls", "", f"Overall {'PASS' if passed else 'FAIL'}", "",
             "## Isolated worker challenges", "", "The classifier reads checkpoint counters before grading.",
             "Both runs must meet the same thresholds. Timings and byte counts can differ.", ""]
    for name, outcome in controls.items():
        rows = outcome.get("original", {}).get("observations", [])
        detail = ", ".join(row["detail"] for row in rows) or outcome.get("reason", "quiet")
        lines.append(f"- [{name}]({name}/report.json) · {'PASS' if outcome['accepted'] else 'FAIL'} · {detail}")
    lines += ["", "## Synthetic measurement and population changes", "",
              "These exercise the analysis only and contribute no game wins or timing evidence.", ""]
    for name, checks in counterfactual.items():
        lines.append(f"- {name} · {sum(checks.values())}/{len(checks)} checks passed")
    (root / "proof.md").write_text("\n".join(lines)+"\n")
    return passed
