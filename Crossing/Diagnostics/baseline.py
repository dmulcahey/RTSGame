"""Advisory Core tick regressions against pinned, comparable original runs."""
import hashlib
import json
import math

import runner
from watch_stops import valid_hash


VERSION = 2
SEALS = frozenset(("manifest", "report", "case", "result"))
MIN_TICKS = 3000
# Both tails must cross both their relative and absolute screening floors.
LIMITS = {"p95": (1.25, .025), "p99": (1.50, .10)}
INPUTS = ("seed", "board", "compact", "starts", "west", "rules", "rulesDigest",
          "freePlacement", "scenario", "ticks", "speed", "pace", "interval",
          "lite", "audit", "rate", "runtime")
WORK = ("tick", "stateHash", "winner", "kind", "orders", "events")


def fingerprint(case, platform):
    runner.survey_stamp(case)  # INPUTS includes the entire stamped blueprint.
    # A receipt without an observation declaration is never a matched workload for a new run.
    inputs = [platform, case.get("fields", False), case.get("observe"), *(case[k] for k in INPUTS)]
    return hashlib.sha256(json.dumps(inputs, separators=(",", ":")).encode()).hexdigest()


def costs(result):
    p95, p99 = (result["tickMs"][key] for key in ("p95", "p99"))
    if not (0 < p95 <= p99 and math.isfinite(p99)):
        raise ValueError("Invalid baseline timing samples")
    return dict(p95=p95, p99=p99)


def load(root):
    """Snapshot reference inputs once. Resume compares against the pinned copy."""
    root = root.resolve(strict=True)
    plan = runner.read(root / "plan.json")
    progress = runner.read(root / "progress.json")
    if (plan["version"] != 1 or progress["phase"] != "finished" or progress["failures"]
            or not (progress["completed"] == progress["requested"] == len(plan["cases"]))):
        raise ValueError("Baseline must be a completed batch without failed attempts")
    cases = {}
    for i, inputs in enumerate(plan["cases"], 1):
        slot = root / "cases" / f"{i:06d}"
        seal = runner.read(slot / "complete.json")
        path = slot / f"{seal['attempt']:03d}"
        if not {"manifest", "report"} <= seal.keys():
            raise ValueError(f"Missing baseline manifest or report seal in {path}")
        manifest = runner.read(path / "manifest.json", expected_sha256=seal["manifest"])
        args = [token for k, v in inputs.items() for token in ("--" + k, str(v))]
        if manifest["args"] != args or manifest["sha256"] != plan["sha256"]:
            raise ValueError(f"Baseline plan mismatch in {path}")
        report = runner.read(path / "report.json", expected_sha256=seal["report"])
        if report["status"] != "passed":
            continue
        if not {"case", "result"} <= seal.keys():
            raise ValueError(f"Missing baseline case or result seal in {path}")
        case = runner.read(path / "case.json", expected_sha256=seal["case"])
        result = runner.read(path / "result.json", expected_sha256=seal["result"])
        if (case["scenario"] != "live" or case["fault"] != "none" or (path / "injection.json").exists()
                or result["missed"] or result["kind"] not in ("terminal", "window")
                or any(report[k] != result[k] for k in ("status", "kind", "tick", "winner", "stateHash"))):
            raise ValueError(f"Inconsistent or staged baseline in {path}")
        expected = dict(inputs, west="FarShore" if inputs["west"] else "Custodians")
        if any(case[k] != v for k, v in expected.items()):
            raise ValueError(f"Baseline inputs differ in {path}")
        identity = fingerprint(case, manifest["platform"])
        if identity in cases:
            raise ValueError("Duplicate baseline workload")
        cases[identity] = dict(source=str(path.relative_to(root)), tickMs=costs(result),
                               work={k: result[k] for k in WORK},
                               seals={k: seal[k] for k in sorted(SEALS)})
    if not cases:
        raise ValueError("No passing original baseline runs")
    return dict(version=VERSION, root=str(root), sha256=plan["sha256"], cases=cases)


def require_current(reference):
    if reference.get("version") != VERSION:
        raise ValueError("Obsolete baseline snapshot. Start a new batch with a sealed reference.")


def require_seals(row):
    seals = row.get("seals")
    if not isinstance(seals, dict) or seals.keys() != SEALS or not all(map(valid_hash, seals.values())):
        raise ValueError("Missing baseline snapshot seals. Start a new batch with a sealed reference.")


def compare(record, reference):
    if reference is None:
        return "disabled", None
    require_current(reference)
    prior = reference["cases"].get(fingerprint(record["case"], record["platform"]))
    if prior is None:
        return "unmatched", None
    require_seals(prior)
    result = record["result"]
    if any(prior["work"][k] != result[k] for k in WORK):
        return "changed-workload", None
    if result["tick"] < MIN_TICKS or result["missed"] or result["status"] != "passed":
        return "insufficient", None
    before, after = prior["tickMs"], costs(result)
    for key, (factor, delta) in LIMITS.items():
        if after[key] < max(before[key] * factor, before[key] + delta):
            return "matched", None
    detail = ", ".join(f"{k} {before[k]:.4f} → {after[k]:.4f} ms" for k in LIMITS)
    return "regression", dict(kind="performance-regression", case=record["key"], tick=result["tick"],
                              detail=detail, reference=prior["source"], before=before, after=after,
                              next="Repeat both workers on the same idle machine and profile expensive ticks.")


def controls():
    """Challenge the comparison with matched and mismatched synthetic timing evidence."""
    case = {k: 1 for k in INPUTS}
    case.update(west="FarShore", board="fixture,0123456789ABCDEF", code="88888888")
    work = dict(tick=3000, stateHash="same", orders=10, events=5, winner=-1, kind="window")
    entry = dict(source="control", work=work, tickMs=dict(p95=.2, p99=.5),
                 seals={key: "a"*64 for key in SEALS})
    reference = dict(version=VERSION, cases={fingerprint(case, "test"): entry})

    def trial(p95=.25, p99=.75, platform="test", inputs=case, **changes):
        result = dict(work, status="passed", missed=0, tickMs=dict(p95=p95, p99=p99), **changes)
        return compare(dict(case=inputs, platform=platform, result=result, key="candidate"), reference)

    status, alert = trial()
    return dict(positive=status == "regression" and alert["case"] == "candidate"
                and alert["kind"] == "performance-regression" and alert["tick"] == 3000,
                quiet=trial(.2, .5) == ("matched", None),
                p95Boundary=trial(p95=.249) == ("matched", None),
                p99Boundary=trial(p99=.749) == ("matched", None),
                platform=trial(platform="other") == ("unmatched", None),
                schedule=trial(inputs=dict(case, interval=2)) == ("unmatched", None),
                swapped=trial(inputs=dict(case, west="Custodians")) == ("unmatched", None),
                workload=trial(stateHash="different") == ("changed-workload", None))
