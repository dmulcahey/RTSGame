"""Advisory Core observations. The classifier sees counters, never challenge receipts."""
from collections import defaultdict
import gzip
import hashlib
import json
from statistics import median

import runner

MIB = 1024 * 1024
NOISY = {"tick-budget", "memory-growth", "performance-regression"}


def alert(record, kind, tick, detail, followup, **evidence):
    return dict(case=record["key"], kind=kind, tick=tick, detail=detail, next=followup, **evidence)


def read_trace(path, interval, end):
    """Validate cadence and hash uncompressed rows so resume also works after compaction."""
    file = path / "checkpoints.jsonl"
    stream = file.open("rb") if file.exists() else gzip.open(file.with_suffix(".jsonl.gz"), "rb")
    digest, last = hashlib.sha256(), 0
    with stream:
        for line in stream:
            digest.update(line)
            row = json.loads(line)
            if last == end or row["tick"] != min(last + interval, end):
                raise ValueError(f"Unexpected checkpoint in {path}")
            last = row["tick"]
            yield row
    if last != end:
        raise ValueError(f"Incomplete checkpoints in {path}")
    marker = path.parent / "complete.json"
    if marker.exists() and runner.read(marker).get("trace") != digest.hexdigest():
        raise ValueError(f"Changed checkpoint data in {path}")


def record(path, key):
    case, result, manifest = [runner.read(path / (name + ".json"))
                              for name in ("case", "result", "manifest")]
    report = runner.read(path / "report.json")
    audit = runner.read(path / "audit.json", expected_sha256=report["auditHash"])
    if (result["status"] != "passed" or result["stateHash"] != report["stateHash"]
            or audit["tick"] != result["tick"] or report["tick"] != result["tick"]):
        raise ValueError(f"Inconsistent metrics in {path}")
    runner.survey_stamp(case)  # Pairing and cohorts use this exact board.
    data = dict(key=key, case=case, result=result, audit=audit, platform=manifest["platform"])
    if case.get("measurementVersion") != 1:
        return data
    end, rate = result["tick"], case["rate"]
    # Keep only inputs needed by the detectors. No field hashes or order streams.
    samples = []
    for row in read_trace(path, case["interval"], end):
        samples.append({k: row[k] for k in ("tick", "managed", "workingSet", "collections",
                        "orders", "deliveries", "damageEvents", "units")})
    if row["history"] != result["stateHash"] or row["deliveries"] != [b["deliveries"] for b in audit["banks"]]:
        raise ValueError(f"Invalid last checkpoint in {path}")
    data["samples"] = samples
    # A common checkpoint eliminates duration as an explanation for a peer difference.
    data["opening"] = next((s for s in samples if s["tick"] >= 300 * rate), None)
    return data


def memory(samples):
    # Use low-water marks across disjoint thirds to discount transient peaks.
    # Require a rise in both counters. Growth alone never proves a retained object.
    if len(samples) < 9:
        return None
    thirds = [samples[i*len(samples)//3:(i+1)*len(samples)//3] for i in range(3)]
    floors = {k: [min(s[k] for s in part) for part in thirds] for k in ("managed", "workingSet")}
    for a, b, c in floors.values():
        if min(b-a, c-b) < 4*MIB or c-a < 16*MIB:
            return None
    return floors


def local(data):
    stats, samples = data["result"]["tickMs"], data.get("samples", [])
    if not samples:
        return []
    rate = data["case"]["rate"]
    rows = []
    if stats["overBudget"] >= 3:
        rows.append(alert(data, "tick-budget", stats["firstOverBudgetTick"],
                          f"{stats['overBudget']} steps over {1000/rate:.2f} ms after warm-up, "
                          f"peak {stats['postWarmupPeak']:.2f} ms at {stats['postWarmupPeakTick']}",
                          "Repeat in isolation and profile the affected step at 1×.",
                          count=stats["overBudget"], peakMs=stats["postWarmupPeak"]))
    floors = memory(samples)
    if floors:
        growth = {k: round((v[-1]-v[0])/MIB, 1) for k, v in floors.items()}
        rows.append(alert(data, "memory-growth", samples[-1]["tick"],
                          f"Managed floor +{growth['managed']} MiB and resident floor +{growth['workingSet']} MiB",
                          "Check GC cycles and object counts. Repeat equivalent idle points and inspect snapshots.",
                          floors=floors, collections=samples[-1]["collections"]-samples[0]["collections"],
                          initialUnits=samples[0]["units"], finalUnits=samples[-1]["units"]))
    for seat in (0, 1):
        for s in samples:
            if s["deliveries"][seat]:
                break
            if s["tick"] >= 90*rate and s["deliveries"][1-seat] >= 15:
                rows.append(alert(data, "opening-drought", s["tick"],
                                  f"Seat {seat} still has no deliveries against {s['deliveries'][1-seat]}",
                                  "Check dispatch, lane access, workers and receiver availability in the opening.",
                                  seat=seat, opponentLoads=s["deliveries"][1-seat]))
                break
    # Ignore calm openings. Track an extended interval after a real combat event.
    start = None
    for s in samples:
        if not s["damageEvents"]:
            continue
        if start is None or any(s[k] != start[k] for k in ("damageEvents", "units", "deliveries")):
            start = s
        elif s["tick"] - start["tick"] >= 180*rate:
            rows.append(alert(data, "quiet-front", s["tick"],
                              f"No damage, deliveries or net army size change since tick {start['tick']}",
                              "Inspect exhausted seams, defensive play, tech progress and legal routes.",
                              since=start["tick"], orders=s["orders"]-start["orders"]))
            break
    return rows


def outliers(records):
    """Compare fixed-age openings within the same width and west faction."""
    cohorts = defaultdict(dict)
    for data in records:
        c, s = data["case"], data.get("opening")
        if s:
            cohorts[c["compact"], c["west"], s["tick"]].setdefault(c["board"], data)
    rows, eligible = [], 0
    for cohort in cohorts.values():
        if len(cohort) < 5:
            continue
        eligible += len(cohort)
        for key, floor in (("orders", 50), ("damageEvents", 50), ("units", 10)):
            values = [r["opening"][key] for r in cohort.values()]
            center = median(values)
            deviation = median(abs(v-center) for v in values)
            threshold = max(floor, center*.5, 6*deviation)
            for r, v in zip(cohort.values(), values):
                if abs(v-center) < threshold:
                    continue
                rows.append(alert(r, "opening-outlier", r["opening"]["tick"],
                                  f"{key} {v} vs median {center:g} on {len(values)} boards, MAD {deviation:g}",
                                  "Compare terrain, faction swap and first contact at equal ticks.",
                                  metric=key, value=v, center=center, mad=deviation,
                                  direction="high" if v>center else "low", boards=len(values)))
    return rows, eligible


def identity(row):
    return tuple(row.get(k) for k in ("kind", "seat", "metric", "direction"))
