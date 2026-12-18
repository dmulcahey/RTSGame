"""Classify ordinary observations without access to fixture inputs or receipts."""
from collections import Counter

import coverage_registry
import runner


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
            return [dict(signal, tick=tick, detail=detail, incident=True)] + leads
        # Preserve the older report format for read-only analysis only.
        for phrase, category in (("powered ticks", "production-stall"),
                                 ("exceeds maximum", "health-range"),
                                 ("pickup lanes blocked", "pickup-access"),
                                 ("delivery or stock", "ledger"),
                                 ("event serial gap", "event-gap")):
            if phrase in detail:
                kind = category
                break
    row = dict(kind=kind, tick=tick, detail=detail, incident=True)
    for key in ("phase", "exceptionType", "site", "exitCode"):
        if key in report:
            row[key] = report[key]
    return [row] + leads


def findings(path):
    report = runner.read(path / "report.json")
    audit = runner.read(path / "audit.json") if "auditHash" in report else {}
    return observations(report, audit)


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
    "no-progress": "Inspect last heartbeat and recent orders before extending the timeout.",
}


def analyze(root, cases):
    groups, outcomes, winners = {}, Counter(), Counter()
    successful, records = [], []
    omitted = 0
    for path in cases:
        report = runner.read(path / "report.json")
        outcomes[report["kind"]] += 1
        key = str(path.relative_to(root))
        records.append(dict(case=key, status=report["status"], kind=report["kind"],
                            tick=report["tick"], winner=report.get("winner"),
                            leads=report.get("leadCount")))
        if report["status"] == "passed":
            successful.append(path)
            if report["kind"] == "terminal":
                winners[str(report["winner"])] += 1
        if "auditHash" in report:
            omitted += runner.read(path / "audit.json")["omitted"]
        for row in findings(path):
            sig = signature(row)
            group = groups.setdefault(sig, dict(signature=sig, case=key, evidence=row,
                priority=1 if row.get("incident") else 2, occurrences=0, cases=[],
                next=NEXT.get(row["kind"], "Inspect the first failing tick and compare a matched control.")))
            group["occurrences"] += 1
            if not group["cases"] or group["cases"][-1] != key:
                group["cases"].append(key)
    ranked = sorted(groups.values(), key=lambda g: (g["priority"], -len(g["cases"]),
                                                    -g["occurrences"], g["signature"]))
    runner.save(root / "collection.json", dict(count=len(cases), cases=records, outcomes=outcomes, winners=winners,
                omitted=omitted, coverage=coverage_registry.summarize(successful), passed=len(successful)))
    return ranked


def finish(root, groups, repeats):
    summary = runner.read(root / "collection.json")
    outcomes = ", ".join(f"{n} {kind}" for kind, n in summary["outcomes"].items())
    winners = summary["winners"]
    lines = ["# Watch discovery", "", f"{summary['count']} original runs · {outcomes}",
             f"West wins {winners.get('0', 0)} · East wins {winners.get('1', 0)} · Draws {winners.get('2', 0)}",
             f"Omitted lead details {summary['omitted']}. Counts cover retained evidence only.",
             "", "## Investigation queue", "", "P1 incidents precede P2 leads. Replay verifies recurrence, not cause.", ""]
    if not groups:
        lines.append("No retained findings. Check run outcomes and missing coverage below.")
    for group in groups:
        key = group["case"]
        group["replay"] = repeats.get(key)
        group["result"] = "untried"
        if key in repeats:
            path = root / repeats[key]
            matched = runner.read(path / "report.json").get("reproduced") and group["evidence"] in findings(path)
            group["result"] = "reproduced" if matched else "mismatch"
        evidence = group["evidence"]
        link = "report" if evidence.get("incident") else "audit"
        count = len(group["cases"])
        details = " · ".join(f"{k} {evidence[k]}" for k in ("tick", "actor", "x", "y", "receiver")
                             if k in evidence)
        result = group["result"]
        if key in repeats:
            result = f"[{result}]({repeats[key]}/report.json)"
        lines += [f"- P{group['priority']} **{group['signature']}** · {count} affected "
                  f"{'run' if count == 1 else 'runs'} · {group['occurrences']} observations. "
                  f"[{key}]({key}/{link}.json) · {details} · {result}. {group['next']}"]
    lines += ["", "## Original runs", "", "|Case|Status|Outcome|Tick|Leads|", "|---|---|---|---:|---:|"]
    for case in summary["cases"]:
        key = case["case"]
        lines.append(f"|[{key}]({key}/report.json)|{case['status']}|{case['kind']}|{case['tick']}|"
                     f"{case['leads'] if case['leads'] is not None else '—'}|")
    lines += ["", "## Coverage", "", f"Exposure across {summary['passed']} passing runs, including windows. "
              "Exercise does not prove correctness.", "", "|System|Status|Runs|Events|Unit|Next scenario|",
              "|---|---|---:|---:|---|---|"]
    for name, row in summary["coverage"].items():
        lines.append(f"|{name}|{row['status']}|{row['cases']}|{row['events']}|{row.get('unit','—')}|{row['scenario']}|")
    runner.save(root / "summary.json", dict(summary, groups=groups, replays=repeats))
    (root / "summary.md").write_text("\n".join(lines)+"\n")
