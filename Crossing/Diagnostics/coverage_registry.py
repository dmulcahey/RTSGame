"""Exposure from successful Core cases. Null metadata marks gaps in known checks."""
import json
from pathlib import Path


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
        for name in [key, *row["aliases"]]:
            if name in names:
                raise ValueError(f"Conflicting suite selector {name}")
            names[name] = row
        for tag in row["capabilities"]:
            if tag not in REGISTRY or key in capabilities[tag]:
                raise ValueError(f"Unknown or duplicate diagnostic key {tag} on {key}")
            capabilities[tag].append(key)
    return names, capabilities


def _counts(case):
    try:
        data = json.loads((case / "coverage.json").read_text())
    except (OSError, ValueError):
        return None
    if not isinstance(data, dict) or data.get("version") != 1 or data.get("complete") is not True:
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
        if signal is None:
            status = "unsupported"
        elif hits:
            status = "exercised"
        elif missing or not rows:
            status = "unknown"
        else:
            status = "unexercised"
        result[name] = dict(meta, cases=len(hits), events=sum(hits), missing=missing, status=status)
    return result
