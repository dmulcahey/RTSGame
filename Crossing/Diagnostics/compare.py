"""Compare a recorded worker case with another case or an offscreen live run."""
import argparse
import csv
import json
from pathlib import Path
import runner
import verify


def rendered(core, player):
    expected = runner.read(core / "case.json")
    actual = runner.read(player / "case.json")
    if expected["fault"] != "none" or expected["scenario"] != "live":
        raise ValueError("Only natural matches can be compared with the player")
    if type(expected.get("lobby")) is not bool or expected["lobby"] is not actual.get("lobby"):
        raise ValueError("Missing or different lobby generation mode")
    for key in ("seed", "compact", "west", "starts", "ticks"):
        if expected[key] != actual[key]:
            raise ValueError("Input differs at " + key)
    metadata = (player / "player.txt").read_text().splitlines()
    fingerprints = next(line for line in metadata if line.startswith("board="))
    fields = dict(item.split("=", 1) for item in fingerprints.split())
    view = {"all": "-1", "west": "0", "east": "1"}[actual["view"]]
    if not expected.get("rulesDigest") or fields.get("rules") != expected["rulesDigest"]:
        raise ValueError("Missing or different rendered rules digest")
    if (fields["board"] != expected["code"] or fields["pov"] != view or
            fields.get("west") != expected["west"] or fields.get("starts") != str(expected["starts"])):
        raise ValueError("Rendered board, starts, faction or viewpoint differ")
    verify.compare(core, core)
    with (core / "checkpoints.jsonl").open() as trace:
        checkpoints = {r["tick"]: r for r in map(json.loads, trace)}
    with (player / "seats.csv").open() as table:
        rows = list(csv.DictReader(table))
    if [int(row["cycle"]) for row in rows] != list(range(actual["cycles"] + 1)):
        raise ValueError("Incomplete lifecycle")
    if len(runner.read(player / "summary.json")["cycles"]) != actual["cycles"]:
        raise ValueError("Missing graphics measurements")
    for row in rows[1:]:
        tick = int(row["tick"])
        if tick != expected["ticks"] or tick not in checkpoints:
            raise ValueError(f"No matching terminal checkpoint for player tick {tick}")
        record = checkpoints[tick]
        if record["winner"] != int(row["winner"]) or record["seats"] != [row["west"], row["east"]]:
            raise ValueError(f"Private reports differ at tick {tick}, cycle {row['cycle']}")
    return len(rows) - 1


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("reference", type=Path)
    parser.add_argument("candidate", type=Path)
    parser.add_argument("--rendered", action="store_true")
    args = parser.parse_args()
    compare = rendered if args.rendered else verify.compare
    print("Matched cycles" if args.rendered else "Matched checkpoints", compare(args.reference, args.candidate))
