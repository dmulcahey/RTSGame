"""Exercise the actual worker, including the watchdog. One exclusive run."""
import argparse
import json
from pathlib import Path
import sys

import runner
import scorecard
import batch
import coverage_registry

import watch_stops as stops


def compare(reference, candidate):
    """Check equal state, command/event history and every filtered report."""
    if runner.opening_key(reference, required=True) != runner.opening_key(candidate, required=True):
        raise ValueError("Different private opening")
    a, b = (runner.read(d / "case.json") for d in (reference, candidate))
    if runner.survey_stamp(a) != runner.survey_stamp(b):
        raise ValueError("Different survey geometry")
    seats, draw = stops.case_roster(a)
    stops.case_roster(b)
    for key in sorted((a.keys() | b.keys()) - {"pace", "speed"}):
        if key not in a or key not in b or type(a[key]) is not type(b[key]) or a[key] != b[key]:
            raise ValueError(f"Different input {key}")

    budget, interval = a.get("ticks"), a.get("interval")
    if any(type(n) is not int or n <= 0 for n in (budget, interval)):
        raise ValueError("Missing or invalid checkpoint schedule")

    def checkpoints(folder):
        result = runner.read(folder / "result.json")
        end, winner = result["tick"], result["winner"]
        stops.outcome(winner, seats, draw)
        if (result["status"] != "passed" or type(result["missed"]) is not int or result["missed"] != 0 or
                any(type(result[key]) is not int or result[key] < 0 for key in ("orders", "events")) or
                type(end) is not int or not 0 < end <= budget or
                (winner == -1 and end != budget) or
                result["kind"] != ("window" if winner == -1 else "terminal")):
            raise ValueError(f"Invalid completion in {folder}")
        with (folder / "checkpoints.jsonl").open() as stream:
            tick = 0
            counts = {"orders": 0, "events": 0}
            for line in stream:
                row = json.loads(line)
                if tick == end or type(row["tick"]) is not int or row["tick"] != min(tick + interval, end):
                    raise ValueError(f"Unexpected checkpoint after tick {tick} in {folder}")
                tick = row["tick"]
                try:
                    stops.check_packets(row.get("seats"), seats)
                except ValueError as exc:
                    raise ValueError(f"Invalid checkpoint at tick {tick} in seats: {exc}") from exc
                for key in ("digest", "history"):
                    if not stops.valid_hash(row.get(key)):
                        raise ValueError(f"Invalid checkpoint at tick {tick} in {key}: {folder}")
                for key, previous in counts.items():
                    value = row.get(key)
                    if type(value) is not int or value < previous:
                        raise ValueError(f"Invalid checkpoint at tick {tick} in {key}: {folder}")
                    counts[key] = value
                if a.get("fields") and not (isinstance(row.get("fieldHashes"), dict) and row["fieldHashes"]):
                    raise ValueError(f"Missing field hashes at tick {tick} in {folder}")
                if type(row["missed"]) is not int or row["missed"] != 0:
                    raise ValueError(f"Invalid checkpoint at tick {tick} in missed: {folder}")
                if type(row["winner"]) is not int or row["winner"] != (winner if tick == end else -1):
                    raise ValueError(f"Invalid checkpoint at tick {tick} in winner: {folder}")
                yield row
            if (tick != end or result["stateHash"] != row["history"] or
                    any(result[k] != row[k] for k in ("orders", "events"))):
                raise ValueError(f"Incomplete trace in {folder}")

    count = 0
    for expected, actual in zip(checkpoints(reference), checkpoints(candidate), strict=True):
        left, right = expected.get("fieldHashes"), actual.get("fieldHashes")
        if left != right and left and right:
            field = next(k for k in sorted(left.keys() | right.keys())
                         if k not in left or k not in right or left[k] != right[k])
            raise ValueError(f"{candidate} differs at tick {expected['tick']} in digest field {field}")
        for key in ("tick", "winner", "digest", "seats", "orders", "events", "missed", "history"):
            if expected[key] != actual[key]:
                raise ValueError(f"{candidate} differs at tick {expected['tick']} in {key}")
        count += 1
    return count


def route_receipt(route, seat, blocked):
    """No fog in this control. Check both reported cuts, including high words."""
    span, slots = route["span"], route["spanCount"]
    if (type(span) is not int or type(slots) is not int or not 0 <= span < slots or
            route["seat"] != seat or route["blocked"] is not blocked or
            route["faction"] != ("FarShore" if seat == 0 else "Custodians") or
            type(route["worksRelease"]) is not int or route["worksRelease"] <= 0):
        raise ValueError("Invalid carrier control")
    trace = route["trace"]
    if len(trace) < (6 if blocked else 4):
        raise ValueError("Incomplete carrier trace")
    first, last = trace[0], trace[-1]
    for row in trace:
        if any(type(row.get(key)) is not int for key in ("tick", "x", "y")):
            raise ValueError("Invalid carrier trace position or tick")
        for key in ("openMask", "knownMask"):
            words = row[key]
            if (not isinstance(words, list) or len(words) != (slots+63)//64 or
                    any(type(w) is not int or not 0 <= w < 1 << 64 for w in words)):
                raise ValueError("Invalid passage words")
            mask = sum(word << (64*i) for i, word in enumerate(words))
            if row["stage"] == "ready":
                if not mask or mask >> slots or mask & (1 << span):
                    raise ValueError("Invalid starting passages")
            elif mask != (0 if blocked and row["stage"] in ("cut", "safe-hold") else 1 << span):
                raise ValueError("Wrong available crossing")
        if row["openMask"] != row["knownMask"]:
            raise ValueError("No-fog crossing disagreement")
    def position(row):
        return row["x"], row["y"]

    if blocked:
        holds = [row for row in trace if row["stage"] == "safe-hold"]
        if (len(holds) != 1 or holds[0].get("held") is not True or holds[0].get("standby") != "Unsafe"
                or holds[0].get("path") != [] or position(holds[0]) != position(first)
                or holds[0]["tick"] <= first["tick"]):
            raise ValueError("Invalid carrier safety hold")
    departure, crossed = trace[-3:-1]
    if (crossed["stage"] != "crossed" or not departure["tick"] < crossed["tick"] < last["tick"]
            or position(crossed) in (position(first), position(departure))
            or position(last) in (position(first), position(crossed))):
        raise ValueError("Missing carrier movement from departure through crossing and delivery")
    if any(row["cargo"] != 7 or any(row[k] != first[k] for k in ("stock", "delivered", "rack"))
           for row in trace[:-1]):
        raise ValueError("Early depot credit or missing cargo")
    civic = min(first["rack"], route["worksRelease"]) if seat == 1 else 0
    if (last["cargo"] or first["rack"] - last["rack"] != civic or
            any(last[k] - first[k] != 7 + civic for k in ("stock", "delivered"))):
        raise ValueError("Incorrect delivered amount or civic rack debit")


def route_controls(run):
    def checked_route(case, seat, blocked):
        route = runner.read(case / "route.json")
        outcome = "blocked-return" if blocked else "detour"
        stages = [row["stage"] for row in route["trace"]]
        expected = ["ready", "cut"]
        if blocked:
            expected += ["safe-hold", "manual-recovery"]
        if stages != expected + ["crossed", outcome] or route["outcome"] != outcome:
            raise ValueError(f"Unexpected route evidence in {case}")
        holds = [lead for lead in route["leads"] if lead["kind"] == "loaded-hold"
                 and lead["actor"] == route["worker"] and lead["reason"] == "route"]
        if len(holds) != int(blocked):
            raise ValueError(f"Carrier hold misclassified in {case}")
        route_receipt(route, seat, blocked)

        ready = route["trace"][0]
        pickup = route["pickup"]
        if (route["fixture"] != "PassageHaul" or type(route["board"]) is not str or not route["board"]
                or type(route["rules"]) is not str or not route["rules"]
                or type(route["depot"]) is not int or route["depot"] <= 0
                or type(ready["receiver"]) is not int or ready["receiver"] != route["depot"]
                or type(ready["path"]) is not list or not ready["path"]
                or type(pickup) is not dict or pickup.keys() != {"X", "Y"}
                or any(type(value) is not int for value in pickup.values())):
            raise ValueError(f"Invalid paid-return opening in {case}")
        inputs = {key: route[key] for key in ("fixture", "seat", "starts", "freePlacement", "span", "spanCount",
                  "worksRelease", "faction", "west", "board", "rules", "stagedCargo", "worker", "depot", "node", "pickup")}
        # Compare the complete prefix before the first route-specific cut.
        # JSON preserves the distinction between boolean and numeric values.
        return runner.opening_key(case, required=True), json.dumps((inputs, ready), sort_keys=True, allow_nan=False)

    for seat in (0, 1):
        detour = run(f"detour-seat{seat}", "--", "--route", "detour", "--seat", seat)
        opening = checked_route(detour, seat, False)
        run(f"detour-seat{seat}-repeat", "--replay", detour)
        blocked = run(f"blocked-seat{seat}", "--", "--route", "blocked", "--seat", seat,
                      expected=2, compare_from=detour)
        compared = checked_route(blocked, seat, True)
        if opening[0] != compared[0]:
            raise ValueError(f"Different private opening in {blocked}")
        if opening[1] != compared[1]:
            raise ValueError(f"Different paid-return ready state or geometry in {blocked}")
        run(f"blocked-seat{seat}-repeat", "--replay", blocked)


def exception_batch(worker, root, *, purpose):
    """Exercise actual discovery and replay with a dedicated, non-resumable fixture."""
    root.mkdir()
    case = dict(fault="exception", trigger=15, interval=10, ticks=60, pace=0)
    plan = dict(sha256=runner.identity(worker), cases=[case], options=batch.DEFAULTS)
    runner.save(root / "fixture.json", plan)
    if batch.execute(root, worker, plan, purpose=purpose):
        raise ValueError("Exception control failed")
    summary = runner.read(root / "summary.json")
    coverage_registry.verify(root, summary)
    groups = summary["groups"]
    if len(groups) != 1:
        raise ValueError("Missing exception control")
    group = groups[0]
    evidence = group["evidence"]
    if (group["priority"] != 1 or group["result"] != "reproduced"
            or evidence["kind"] != "gameplay-exception" or evidence["tick"] != 15
            or evidence["exceptionType"] != "System.InvalidOperationException"
            or "WatchTick" not in runner.read(root / group["case"] / "exception.json")["stack"]):
        raise ValueError("Wrong gameplay exception evidence")


def verify(worker, root, ticks, *, purpose):
    root.mkdir(parents=True, exist_ok=False)

    def run(name, *args, expected=0, compare_from=None):
        folder = root / name
        origin = ["--same-opening", str(compare_from)] if compare_from else []
        code = runner.main(["--purpose", purpose, "--worker", str(worker), "--out", str(folder), *origin, *map(str, args)])
        if code != expected:
            raise ValueError(f"Unexpected outcome for {name}. Inspect {folder}/worker.log")
        return folder

    run("controls", "--timeout", 60, "--", "--controls", 1)
    if not scorecard.exercise(worker, root / "scorecard", purpose=purpose):
        raise ValueError("Inspect scorecard/scorecard.md")
    exception_batch(worker, root / "injected-exception-batch", purpose=purpose)
    bad = run("invalid-option", "--", "--ticks", 0, expected=1)
    if runner.read(bad / "report.json")["status"] != "invalid":
        raise ValueError("Bad configuration treated as gameplay failure")
    route_controls(run)
    # The standard lobby opens a paid job before its project is ready.
    # The watchdog must recognize this wait while still catching an
    # injected powered stall in the independent scorecard.
    lobby = run("lobby-wait", "--", "--lobby", 1, "--pace", 0, "--speed", 8, "--ticks", 12600)
    if runner.read(lobby / "result.json")["projection"]["Intermediate"]["Calls"]:
        raise ValueError("Unrequested intermediate observation in headless run")
    report = runner.read(lobby / "report.json")
    if report["status"] != "passed" or not any(row["reason"] == "project" and row["remaining"] > 0
                                                for row in report["denied"]):
        raise ValueError("Expected a legal powered project wait on the lobby opening")
    results = []
    # Preserve the compact sampling position when available without
    # requiring that every physical survey have the same set of openings.
    for name, scenario, west, compact, starts, winner in [
            ("wide", "live", 1, 0, 0, None), ("compact", "live", 0, 1, 8, None),
            ("strike", "strike", 0, 0, 0, 0), ("draw", "draw", 1, 0, 0, "draw")]:
        for speed in (1, 8, 10, 0):
            case = run(f"{name}-{speed}", "--", "--ticks", ticks, "--speed", speed,
                       "--pace", 0, "--observe", 1, "--scenario", scenario, "--west", west,
                       "--compact", compact, "--ordinal" if compact else "--starts", starts,
                       compare_from=root / f"{name}-1" if speed != 1 else None)
            result = runner.read(case / "result.json")
            seats, draw = stops.case_roster(runner.read(case / "case.json"))
            outcome = stops.outcome(result["winner"], seats, draw)
            if winner is not None and outcome != winner:
                raise ValueError(f"Wrong winner in {case}")
            baseline = root / (name + "-1")
            count = compare(baseline, case)
            work = result["projection"]
            if (work["Intermediate"]["Calls"] < count or work["CheckpointsIncludingSeats"]["Calls"] != count or
                    any(work[k]["Calls"] != count * seats for k in ("SeatViews", "PacketChecks"))):
                raise ValueError(f"Missing projection work in {case}")
            results.append(dict(case=case.name, checkpoints=count, **result))
    for name in ("wide", "compact"):
        audit = runner.read(root / (name+"-1") / "audit.json")
        if audit["problem"] or not all(b["complete"] for b in audit["map"]["banks"]):
            raise ValueError("No complete opening route")
        for speed in (8, 10, 0):
            if runner.read(root / f"{name}-{speed}" / "audit.json") != audit:
                raise ValueError(f"{name} audit changed with speed")
    # Separate real wall-clock pacing from the long virtual-clock comparisons.
    for speed in (1, 10):
        case = run(f"paced-{speed}", "--", "--speed", speed, "--ticks", 300, "--interval", 150, "--fields", 1,
                   "--observe", 1, compare_from=root / "paced-1" if speed != 1 else None)
        count = compare(root / "paced-1", case)
        results.append(dict(case=case.name, checkpoints=count, **runner.read(case / "result.json")))
    runner.save(root / "verified.json", results)


def main(argv=None, *, mode=None):
    import scenario
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    scenario.purpose_options(parser)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--ticks", type=int, default=900)
    options = parser.parse_args(argv)
    scenario.parse_purpose(options)
    if not 1 <= options.ticks <= 216000:
        parser.error("Choose 1–216000 ticks")
    # Even its smallest matrix includes the full lobby project wait and
    # four independent scenarios at four speeds, plus detector controls.
    with runner.admission(mode, options.purpose, 12600 + scorecard.requested_ticks() + 16*options.ticks):
        verify(options.worker, options.out, options.ticks, purpose=options.purpose)


if __name__ == "__main__":
    sys.exit(runner.launch("verify-diagnostics", main))
