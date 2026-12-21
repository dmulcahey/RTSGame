"""Exposure from successful Core cases. Null metadata marks gaps in known checks."""
import json
from pathlib import Path
import sys

sys.path.append(str(Path(__file__).resolve().parents[1] / "Tools"))
import feature_evidence
from workspace import require, unique


REGISTRY = json.loads(Path(__file__).with_name("registry.json").read_text())


def selectors(suites):
    """Join the compiled catalogue to the diagnostic vocabulary, never to hit counts."""
    names, capabilities = {}, {key: [] for key in REGISTRY}
    if not isinstance(suites, list) or not suites:
        raise ValueError("Empty compiled suite catalogue")
    for row in suites:
        key = row["key"]
        if (not key or type(row["host"]) is not bool or
                row["execution"] != ("native" if row["host"] else "managed") or
                not row["recording"] or not row["capabilities"]):
            raise ValueError(f"Invalid execution policy for {key}")
        if key in names or key.startswith("CROSSING_"):
            raise ValueError(f"Invalid or duplicate suite selector {key}")
        names[key] = row
        for tag in row["capabilities"]:
            if tag not in REGISTRY or key in capabilities[tag]:
                raise ValueError(f"Unknown or duplicate diagnostic key {tag} on {key}")
            capabilities[tag].append(key)
    return names, capabilities


def _counts(case):
    try:
        data = json.loads((case / "coverage.json").read_bytes(), object_pairs_hook=unique)
    except (OSError, ValueError):
        return None
    if (not isinstance(data, dict) or type(data.get("version")) is not int or
            data["version"] != 1 or data.get("complete") is not True):
        return None
    ticks, counts, first = (data.get(k) for k in ("ticks", "counts", "first"))
    if type(ticks) is not int or ticks <= 0 or not isinstance(counts, dict):
        return None
    if not isinstance(first, dict) or first.keys() != counts.keys():
        return None
    if any(type(n) is not int or n <= 0 for n in counts.values()):
        return None
    if any(type(t) is not int or t < 0 for t in first.values()):
        return None
    return counts


def summarize(cases):
    rows = [_counts(case) for case in cases]
    missing = rows.count(None)
    result = {}
    for name, meta in REGISTRY.items():
        signal = meta["signal"]
        hits = [row[signal] for row in rows if row and signal in row]
        # This registry describes Core instrumentation. An absent signal
        # says nothing about the target system or its hardware support.
        if signal is None:
            status, reason = "uninstrumented", "no Core signal"
        elif hits:
            status, reason = "exercised", "activity recorded"
        elif not rows:
            status, reason = "unknown", "no passing runs"
        elif missing:
            status, reason = "unknown", "missing or invalid coverage"
        else:
            status, reason = "unexercised", "no activity recorded"
        counted = status in ("exercised", "unexercised")
        environment = "unavailable" if signal is None else "available" if len(rows) > missing else "unknown"
        evidence = feature_evidence.record(dict(
            target="Core/" + name, capability="unknown", environment=environment, requested="unknown",
            active="observed" if hits else "unobserved" if counted else "unknown", reason=reason))
        result[name] = dict(meta, **evidence, status=status, cases=len(hits) if counted else None,
                            events=sum(hits) if counted else None, missing=missing)
    return result


def verify(root, summary):
    """Rebuild the exposure table from original cases before accepting a report."""
    from watch_stops import canonical, read, sha
    successful, seen = [], set()
    for row in summary["cases"]:
        path = (root / row["case"]).resolve()
        require(path.is_relative_to(root.resolve()) and path not in seen, "Invalid coverage case")
        seen.add(path)
        report = json.loads(read(path / "report.json"), object_pairs_hook=unique)
        require(report["status"] == row["status"], "Changed coverage case status")
        if report["status"] == "passed":
            if "coverageHash" in report:
                require(report["coverageHash"] == sha(read(path / "coverage.json")), "Changed coverage receipt")
            successful.append(path)
    require(len(seen) == summary["count"] and len(successful) == summary["passed"] and
            canonical(summary["coverage"]) == canonical(summarize(successful)),
            "Misclassified or stale Core coverage")
