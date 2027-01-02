"""Compare a recorded worker case with another case or an offscreen live run."""
import argparse
import json
import re
from pathlib import Path
import runner
import verify
import watch_stops as stops
import watch_defaults
import watch_graphics
from workspace import unique


def rendered(core, player):
    expected = runner.read(core / "case.json")
    actual = runner.read(player / "case.json")
    if expected["fault"] != "none" or expected["scenario"] != "live":
        raise ValueError("Only natural matches can be compared with the player")
    if type(expected.get("lobby")) is not bool or expected["lobby"] is not actual.get("lobby"):
        raise ValueError("Missing or different lobby generation mode")
    for key, kind in (("seed", int), ("compact", bool), ("west", str), ("ticks", int)):
        left, right = expected.get(key), actual.get(key)
        if (type(left) is not kind or type(right) is not kind or left != right or
                key == "seed" and not 0 <= left < 2**31 or
                key == "west" and left not in ("FarShore", "Custodians") or
                key == "ticks" and left <= 0):
            raise ValueError("Input differs at " + key)
    draws, requested, assigned = (expected.get(k) for k in ("pairedDraws", "requested", "starts"))
    if (any(type(v) is not int for v in (draws, requested, assigned)) or
            not (0 < draws < 2**31 and 0 <= requested < draws and 0 <= assigned < draws)):
        raise ValueError("Missing or invalid worker paired opening")
    if type(actual.get("starts")) is not int or actual["starts"] != requested:
        raise ValueError("Input differs at starts")
    metadata = (player / "player.txt").read_text().splitlines()
    board, = [line for line in metadata if line.startswith("board=")]
    lobby, = [line for line in metadata if line.startswith("lobby=")]
    fields = unique(item.split("=", 1) for line in (board, lobby) for item in line.split())
    roster = stops.live_roster(fields)
    seats, draw = stops.case_roster(roster)
    if (seats, draw) != stops.case_roster(expected) or roster["paired"] != expected["paired"]:
        raise ValueError("Different worker and player rosters")
    view = stops.viewpoint(actual["view"], True)
    if not expected.get("rulesDigest") or fields.get("rules") != expected["rulesDigest"]:
        raise ValueError("Missing or different rendered rules digest")
    if fields.get("stamp") != runner.survey_stamp(expected):
        raise ValueError("Rendered survey geometry differs")
    if (fields["board"] != expected["code"] or fields["pov"] != str(view) or view >= seats or
            not roster["paired"] and actual["view"] in ("west", "east") or
            fields.get("west") != expected["west"] or fields.get("pairedDraws") != str(draws) or
            fields.get("requested") != str(requested) or fields.get("starts") != str(assigned) or
            fields["lobby"] != str(expected["lobby"]) or fields.get("seed") != str(expected["seed"]) or
            fields.get("compact") != str(int(expected["compact"]))):
        raise ValueError("Rendered board, starts, faction, lobby settings or viewpoint differ")
    # Equal public seeds and stamps can still hold different private deposits.
    opening = runner.opening_key(core, required=True)
    if fields.get("privateOpening") != opening or actual.get("same_opening_sha256") != opening:
        raise ValueError("Missing, malformed or different rendered private opening")
    # The same opening can still start from different saved state before the first step.
    state = expected.get("initialState")
    if (type(state) is not str or len(state) != 64 or any(c not in "0123456789ABCDEF" for c in state)
            or fields.get("initialState") != state or actual.get("initial_state") != state):
        raise ValueError("Missing, malformed or different rendered initial state")
    verify.compare(core, core)
    with (core / "checkpoints.jsonl").open() as trace:
        checkpoints = {r["tick"]: r for r in map(json.loads, trace)}
    rows = stops.seat_rows(player / "seats.csv", roster, actual["cycles"], actual["ticks"], actual["warmup_ticks"])
    summary = runner.read(player / "summary.json")
    if len(summary["cycles"]) != actual["cycles"]:
        raise ValueError("Missing graphics measurements")
    for row in rows:
        tick, seat = int(row["tick"]), int(row["seat"])
        if row["cycle"] == "0" and tick not in checkpoints:
            continue  # A shortened shader warm-up can end between worker checkpoints.
        if tick not in checkpoints:
            raise ValueError(f"No matching terminal checkpoint for player tick {tick}")
        record = checkpoints[tick]
        if record["winner"] != int(row["winner"]) or record["seats"][seat] != row["hash"]:
            raise ValueError(f"Private reports differ at tick {tick}, cycle {row['cycle']}, seat {seat}")
    if summary.get("seats") != rows or summary.get("files", {}).get("seats.csv") != stops.sha(stops.read(player / "seats.csv")):
        raise ValueError("Player summary does not match its seat packets")
    log = stops.read(player / "unity.log")
    if (summary["files"].get("unity.log") != stops.sha(log) or
            any(summary["files"].get(name) != stops.sha(stops.read(player / name))
                for name in ("case.json", "player.txt"))):
        raise ValueError("Changed Watch runtime evidence")
    text = log.decode(errors="replace")
    if watch_defaults.opening(text, fields, requested) != (draws, requested, assigned):
        raise ValueError("Rendered opening log disagrees with worker opening")
    backend, = re.findall(r"^Watch runtime backend=(IL2CPP|Mono) ", text, re.M)
    observed = watch_graphics.confirm(player, argparse.Namespace(**actual), text, backend, None)
    if summary.get("features") != observed["features"]:
        raise ValueError("Misclassified Watch feature evidence")
    return actual["cycles"]


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--rendered", action="store_true")
    args = parser.parse_args()
    compare = rendered if args.rendered else verify.compare
    print("Matched cycles" if args.rendered else "Matched checkpoints", compare(args.reference, args.candidate))
