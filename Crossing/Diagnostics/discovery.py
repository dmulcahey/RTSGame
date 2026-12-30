"""Classify ordinary observations without access to fixture inputs or receipts."""
from collections import Counter
from contextlib import nullcontext

import baseline
import coverage_registry
import pairs
import trends
import runner
import watch_stops as stops
from workspace import input_path


def suites(assembly, *, env=None):
    """Read suite keys and recording policies from the checked executable."""
    import json
    import subprocess
    result = runner.command(["dotnet", assembly, "scenario", "list", "--json"],
                            timeout=30, stdout=subprocess.PIPE, env=env)
    result.check_returncode()
    return coverage_registry.selectors(json.loads(result.stdout))


def observations(report, audit):
    leads = audit.get("leads", [])
    if report["status"] != "incident":
        return list(leads)
    tick, kind = report["tick"], report["kind"]
    detail = report.get("detail", "")
    if kind == "invariant":
        banks = (audit.get("map") or {}).get("banks", [])
        issues = [dict(kind=b["condition"], seat=b["seat"], node=b["node"], tick=tick,
                       detail=b["issue"], incident=True) for b in banks if b.get("condition")]
        if issues:
            return issues + leads
        ledger = [dict(lead, incident=True) for lead in leads if lead["kind"] == "ledger"]
        if ledger:
            return ledger + [lead for lead in leads if lead["kind"] != "ledger"]
        signal = report.get("signal")
        if signal:
            if signal.get("kind") == "event-gap":
                mismatches = signal.get("serialMismatches")
                if type(mismatches) is not int or mismatches <= 0:
                    raise ValueError("Invalid event serial mismatch count")
            return [dict(signal, tick=tick, detail=detail, incident=True)] + leads
    row = dict(kind=kind, tick=tick, detail=detail, incident=True)
    for key in ("phase", "exceptionType", "site", "exitCode"):
        if key in report:
            row[key] = report[key]
    return [row] + leads


def audit_receipt(path, report):
    return (runner.read(path / "audit.json", expected_sha256=report["auditHash"])
            if "auditHash" in report else {})


def findings(path):
    report = runner.read(path / "report.json")
    return observations(report, audit_receipt(path, report))


def signature(row):
    return "/".join(str(row[k]) for k in ("kind", "action", "reason", "seat", "exceptionType", "site", "phase", "exitCode") if row.get(k) is not None)


NEXT = {
    "gameplay-exception": "Inspect exception.json and the last completed step before the throw.",
    "no-workers": "Check initial deployment and worker ownership.",
    "no-alloy": "Check the home node and remaining alloy.",
    "no-pickup-route": "Inspect outbound corners for each worker.",
    "no-return": "Inspect reachable receivers and the return path.",
    "repeated-refusal": "Check order legality and seat visibility at the first refusal.",
    "loaded-hold": "Check receiver availability and the carrier route against the detour control.",
    "stationary-return": "Inspect nearby congestion and whether this carrier eventually unloaded.",
    "ledger": "Reconcile raw deliveries, rate and fractional carry.",
    "production-stall": "Check queue progress across powered ticks and compare with the hold control.",
    "pickup-access": "Inspect opening lanes and compare the swapped seats.",
    "event-gap": "Compare each view's event serials against the source trace.",
    "no-progress": "Inspect last heartbeat and recent orders before extending the timeout.",
}


def measured(record, reference):
    status, regression = baseline.compare(record, reference)
    alerts = trends.local(record)
    if regression:
        alerts.append(regression)
    return status, alerts


def analyze(root, cases, reference=None, *, output=None):
    with runner.output_directory(root) if output is None else nullcontext(output) as destination:
        return _analyze(root, cases, reference, destination)


def _analyze(root, cases, reference, output):
    groups, outcomes, winners = {}, Counter(), Counter()
    successful, records, measured_cases = [], [], []
    comparisons = Counter()
    omitted = 0
    for path in cases:
        report = runner.read(path / "report.json")
        outcomes[report["kind"]] += 1
        key = str(path.relative_to(root))
        records.append(dict(case=key, status=report["status"], kind=report["kind"],
                            tick=report["tick"], winner=report.get("winner"),
                            leads=report.get("leadCount")))
        measured_case = (report["status"] == "passed" and "auditHash" in report and
                         (path / "case.json").exists())
        data = trends.record(path, key) if measured_case else None
        audit = data["audit"] if data is not None else audit_receipt(path, report)
        observed = observations(report, audit)
        if report["status"] == "passed":
            successful.append(path)
            if data is not None:
                status, alerts = measured(data, reference)
                comparisons[status] += 1
                records[-1]["comparison"] = status
                records[-1]["signals"] = alerts
                records[-1]["samples"] = len(data.pop("samples", []))
                records[-1]["tickMs"] = data["result"]["tickMs"]
                # Only the paired bank fields and fixed-age sample survive collection.
                audit = data["audit"]
                data["audit"] = dict(banks=audit["banks"], map=dict(banks=[
                    dict(pad=b["pad"], bestTripMm=b.get("bestTripMm")) for b in audit["map"]["banks"]]))
                measured_cases.append(data)
                for row in alerts:
                    observed.append(dict(row, measured=True))
            if report["kind"] == "terminal":
                case = runner.read(path / "case.json")
                winner = stops.outcome(report["winner"], *stops.case_roster(case))
                if winner == -1:
                    raise ValueError("Missing terminal outcome")
                winners[str(winner)] += 1
        if "auditHash" in report:
            omitted += audit["omitted"]
        for row in observed:
            sig = signature(row)
            group = groups.setdefault(sig, dict(signature=sig, case=key, evidence=row,
                priority=1 if row.get("incident") else 2, occurrences=0, cases=[],
                next=row.get("next") or NEXT.get(row["kind"], "Inspect the first failing tick and compare a matched control.")))
            group["occurrences"] += 1
            if not group["cases"] or group["cases"][-1] != key:
                group["cases"].append(key)
    paired = pairs.analyze(measured_cases)
    peer_alerts, eligible = trends.outliers(measured_cases)
    # These depend on a population. A single replay cannot confirm them.
    cohort = paired["alerts"] + peer_alerts
    sampling = Counter()
    for r in records:
        if r["status"] == "passed":
            sampling["measured"] += bool(r.get("samples"))
            sampling["memory"] += r.get("samples", 0) >= 9
            sampling["budget"] += r.get("samples", 0) > 0 and r["tick"] > 300
    ranked = sorted(groups.values(), key=lambda g: (g["priority"], -len(g["cases"]),
                                                    -g["occurrences"], g["signature"]))
    collection = dict(count=len(cases), cases=records, outcomes=outcomes, winners=winners,
                omitted=omitted, paired=paired, openingOutliers=peer_alerts, eligibleOpenings=eligible,
                cohortCount=len(cohort), comparisons=comparisons, sampling=sampling,
                baseline=reference["root"] if reference else None,
                coverage=coverage_registry.summarize(successful), passed=len(successful))
    output.save("collection.json", collection)
    return ranked


def population_cases(summary):
    """Spend spare replay slots on examples without adding votes to the population."""
    for row in summary["openingOutliers"] + summary["paired"]["alerts"]:
        yield from row.get("cases", [row["case"]])[:2]


def finish(root, groups, repeats, reference=None, *, output=None):
    with runner.output_directory(root) if output is None else nullcontext(output) as destination:
        return _finish(destination, groups, repeats, reference)


def _finish(output, groups, repeats, reference):
    output.check()
    root = output.path
    summary = runner.read(input_path(root, "collection.json"))
    output.entry("summary.json")
    output.entry("summary.md")
    coverage_registry.verify(root, summary)
    outcomes = ", ".join(f"{n} {kind}" for kind, n in summary["outcomes"].items())
    winners = summary["winners"]
    wins = [f"Seat {seat} wins {winners[seat]}" for seat in sorted(winners) if seat != "draw"]
    lines = ["# Watch discovery", "", f"{summary['count']} original runs · {outcomes}",
             " · ".join([*wins, f"Draws {winners.get('draw', 0)}"]),
             f"Omitted lead details {summary['omitted']}. Counts cover retained evidence only.",
             "", "## Investigation queue", "", "P1 incidents precede P2 leads. Replay verifies recurrence, not cause.", ""]
    if not groups and not summary["cohortCount"]:
        lines.append("No retained findings. Check run outcomes and missing coverage below.")
    for group in groups:
        key = group["case"]
        group["replay"] = repeats.get(key)
        group["result"] = "untried"
        if key in repeats:
            path = root / repeats[key]
            matched = runner.read(path / "report.json").get("reproduced")
            signal = group["evidence"]
            if matched and signal.get("measured"):
                _, candidates = measured(trends.record(path, key), reference)
                hit = next((r for r in candidates if trends.identity(r) == trends.identity(signal)), None)
                group["repeatObservation"] = hit
                if signal["kind"] in trends.NOISY:
                    group["result"] = "observed again" if hit else "not observed again"
                else:
                    group["result"] = "reproduced" if hit and hit["tick"] == signal["tick"] else "mismatch"
            else:
                group["result"] = "reproduced" if matched and signal in findings(path) else "mismatch"
        evidence = group["evidence"]
        link = "result" if evidence.get("measured") else "report" if evidence.get("incident") else "audit"
        count = len(group["cases"])
        details = " · ".join(f"{k} {evidence[k]}" for k in ("tick", "actor", "x", "y", "receiver")
                             if k in evidence)
        if evidence.get("measured"):
            details += " · " + evidence["detail"]
        result = group["result"]
        if key in repeats:
            result = f"[{result}]({repeats[key]}/report.json)"
        lines += [f"- P{group['priority']} **{group['signature']}** · {count} affected "
                  f"{'run' if count == 1 else 'runs'} · {group['occurrences']} observations. "
                  f"[{key}]({key}/{link}.json) · {details} · {result}. {group['next']}"]
    lines += ["", "## Core measurements", "",
              "Tick timing and process growth are leads. Replays check recurrence, not displayed FPS or leaks.",
              f"Memory screening · {summary['sampling'].get('memory',0)} runs with nine or more samples. "
              f"Tick budget · {summary['sampling'].get('budget',0)} runs beyond the first 300 ticks.",
              f"Reference batch {summary['baseline'] or 'disabled'} · " +
              ", ".join(f"{k} {v}" for k, v in summary["comparisons"].items()), ""]
    lines += pairs.markdown(summary["paired"])
    lines += ["## Population leads", "",
              f"{summary['eligibleOpenings']} eligible openings · five boards required per width, west faction and checkpoint.",
              "Recheck on fresh paired boards. A single replay cannot confirm a population finding.", ""]
    for row in summary["paired"]["alerts"] + summary["openingOutliers"]:
        examples = []
        row["sampleReplays"] = {}
        for key in row.get("cases", [row["case"]])[:2]:
            examples.append(f"[{key}]({key}/audit.json)")
            if key not in repeats:
                continue
            path = root / repeats[key]
            matched = runner.read(path / "report.json").get("reproduced")
            if matched and row["kind"] == "opening-outlier":
                opening = trends.record(path, key)["opening"]
                matched = opening["tick"] == row["tick"] and opening[row["metric"]] == row["value"]
            label = "sample matched" if matched else "mismatch"
            row["sampleReplays"][key] = label
            examples.append(f"[{label}]({repeats[key]}/report.json)")
        lines.append(f"- **{row['kind']}** · {' · '.join(examples)} · tick {row['tick']} · "
                     f"{row['detail']} · {row['next']}")
    if not summary["cohortCount"]:
        lines.append("No population flags in eligible samples.")
    lines += ["", "## Original runs", "", "|Case|Status|Outcome|Tick|Audit leads|Core leads|p99 ms|Comparison|", "|---|---|---|---:|---:|---:|---:|---|"]
    for case in summary["cases"]:
        key = case["case"]
        lines.append(f"|[{key}]({key}/report.json)|{case['status']}|{case['kind']}|{case['tick']}|"
                     f"{case['leads'] if case['leads'] is not None else '—'}|"
                     f"{len(case['signals']) if case.get('samples') else '—'}|"
                     f"{case.get('tickMs',{}).get('p99','—')}|{case.get('comparison','—')}|")
    lines += ["", "## Coverage", "", f"Exposure across {summary['passed']} passing runs, including windows. "
              "These counts describe Core activity only. Capability and correctness remain unverified.",
              "", "|System|Exposure|Reason|Runs|Events|Missing receipts|Unit|Next scenario|",
              "|---|---|---|---:|---:|---:|---|---|"]
    for name, row in summary["coverage"].items():
        runs, events = ("—" if row[key] is None else row[key] for key in ("cases", "events"))
        lines.append(f"|{name}|{row['status']}|{row['reason']}|{runs}|{events}|{row['missing']}|"
                     f"{row.get('unit','—')}|{row['scenario']}|")
    output.save("summary.json", dict(summary, groups=groups, replays=repeats))
    output.publish("summary.md", "\n".join(lines) + "\n")
    return sum("mismatch" in row["sampleReplays"].values()
               for row in summary["paired"]["alerts"] + summary["openingOutliers"])
