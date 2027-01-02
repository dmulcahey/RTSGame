import csv
import hashlib
import json
import tempfile
import sys
import unittest
from pathlib import Path

import runner
from verify import compare
# benchmark/compare.py can be earlier on the path after importing the runner.
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Diagnostics.compare import rendered
import pairs
import watch_stops as stops
import watch_graphics
from test_feature_evidence import BATCH


class ParityTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.paths = [Path(temp.name) / name for name in ("reference", "accelerated")]
        for folder in self.paths:
            folder.mkdir()

    def write(self, ticks, winner=-1, budget=85, fields=False, roster=None):
        roster = roster or pairs.fixture_roster()
        self.hashes = [hashlib.sha256(f"packet-{i}".encode()).hexdigest().upper() for i in range(roster["seats"])]
        self.rows = [dict(tick=tick, winner=-1, digest="A"*64, seats=self.hashes.copy(),
                          orders=1, events=2, missed=0, history="B"*64) for tick in ticks]
        self.rows[-1]["winner"] = winner
        if fields:
            for row in self.rows:
                row["fieldHashes"] = {"units[0].Health": "full"}
        for folder, speed in zip(self.paths, (1, 10)):
            runner.save(folder / "opening.json", dict(key="A"*64))
            runner.save(folder / "case.json", dict(speed=speed, interval=30, ticks=budget, fields=fields,
                        board="fixture,0123456789ABCDEF", code="88888888", **roster))
            runner.save(folder / "result.json", dict(self.rows[-1], status="passed", stateHash=self.rows[-1]["history"],
                                                    kind="window" if winner == -1 else "terminal"))
            self.trace(folder)

    def test_private_deposits_must_match_on_identical_public_boards(self):
        self.write([30, 60, 85])
        self.assertEqual(compare(*self.paths), 3)
        runner.save(self.paths[1] / "opening.json", dict(key="B"*64))
        with self.assertRaisesRegex(ValueError, "Different private opening"):
            compare(*self.paths)
        (self.paths[1] / "opening.json").unlink()
        with self.assertRaisesRegex(ValueError, "Missing private opening"):
            compare(*self.paths)

    def trace(self, folder):
        (folder / "checkpoints.jsonl").write_text("\n".join(map(json.dumps, self.rows)))

    def live(self, roster, view="all", winner=-1, *, paired_draws=4, requested=0, starts=0):
        self.write([30, 60, 85], roster=roster, winner=winner)
        core, player = self.paths
        settings = dict(seed=68231, compact=False, lobby=True, west="FarShore", starts=requested, ticks=85)
        case = {**runner.read(core / "case.json"), **settings, "pairedDraws": paired_draws,
                "requested": requested, "starts": starts, "scenario": "live", "fault": "none", "initialState": "C"*64}
        runner.save(core / "case.json", dict(case, rulesDigest="ABCD1234"))
        # The worker's opening.json key, as the renderer and Watch case carry it.
        settings.update(graphics="native", metal_walkers="production", replay=None, same_opening_sha256="A"*64,
                        initial_state="C"*64)
        runner.save(player / "case.json", dict(settings, view=view, cycles=1, warmup_ticks=85))
        # Follow WatchDiagnostics.cs. Roster and ordinary lobby inputs are distinct lines.
        metadata = (f"board=88888888 stamp=0123456789ABCDEF pov={stops.viewpoint(view, True)} rules=ABCD1234 "
                    f"seats={roster['seats']} paired={roster['paired']} draw={roster['draw']} "
                    f"privateOpening={'A'*64} initialState={'C'*64}\n"
                    f"lobby=True speedTenths=10 rate=30 warmupTicks=85 survey=13 west=FarShore "
                    f"requested={requested} starts={starts} pairedDraws={paired_draws} seed=68231 compact=0\n"
                    "graphics=NativeGraphicsJobs workers=3")
        seats = "cycle,tick,winner,seat,hash\n" + "".join(
            f"{cycle},85,{winner},{seat},{digest}\n" for cycle in range(2) for seat,digest in enumerate(self.hashes))
        (player / "player.txt").write_text(metadata)
        (player / "seats.csv").write_text(seats)
        log = ("GfxDevice: creating device client; kGfxThreadingModeClientWorkerNativeJobs\n"
               "Watch runtime backend=IL2CPP device=Metal graphics=NativeGraphicsJobs workers=3\n"
               f"Watch openings pairedDraws={paired_draws} requested={requested} assigned={starts} stamp=0123456789ABCDEF\n"
               + BATCH)
        (player / "unity.log").write_text(log)
        observed = watch_graphics.runtime(log, settings["graphics"], "IL2CPP")
        runner.save(player / "summary.json", dict(cycles=[{}], seats=list(csv.DictReader(seats.splitlines())),
                    features=observed["features"],
                    files={name:stops.sha(stops.read(player / name))
                           for name in ("seats.csv", "unity.log", "case.json", "player.txt")}))
        return case, settings, metadata, seats

    def test_survey_stamp_survives_a_label_collision(self):
        _, _, metadata, _ = self.live(pairs.fixture_roster())
        core, player = self.paths
        self.assertEqual(rendered(core, player), 1)
        for replacement in ("", "stamp=0123456689ABCDEE"):
            (player / "player.txt").write_text(metadata.replace("stamp=0123456789ABCDEF", replacement))
            with self.assertRaisesRegex(ValueError, "survey"):
                rendered(core, player)
        self.write([30, 60, 85])
        other = runner.read(player / "case.json")
        for board in ("fixture", "fixture,0123456689ABCDEE", "fixture,0123456789ABCDE0"):
            runner.save(player / "case.json", dict(other, board=board))
            with self.assertRaisesRegex(ValueError, "survey"):
                compare(core, player)

    def test_rendered_private_opening_matches_the_worker(self):
        _, settings, metadata, _ = self.live(pairs.fixture_roster())
        core, player = self.paths
        case = dict(settings, view="all", cycles=1, warmup_ticks=85)
        def arm(text, opening, launch="C"*64):
            # Re-form the summary hashes so only the opening or state identity can differ.
            (player / "player.txt").write_text(text)
            launched = dict(case, same_opening_sha256=opening, initial_state=launch)
            if launch is None:
                del launched["initial_state"]
            runner.save(player / "case.json", launched)
            summary = runner.read(player / "summary.json")
            for name in ("case.json", "player.txt"):
                summary["files"][name] = stops.sha(stops.read(player / name))
            runner.save(player / "summary.json", summary)
        self.assertEqual(rendered(core, player), 1)
        field = "privateOpening=" + "A"*64
        for text, opening in ((metadata.replace(" " + field, ""), "A"*64),
                              (metadata.replace(field, field.lower()), "A"*64),
                              (metadata.replace(field, field[:-1]), "A"*64),
                              (metadata.replace(field, "privateOpening="), "A"*64),
                              (metadata, None), (metadata, "a"*64), (metadata, "A"*63), (metadata, 0)):
            arm(text, opening)
            with self.subTest(text=text[:200], opening=opening), self.assertRaisesRegex(ValueError, "private opening"):
                rendered(core, player)
        arm(metadata.replace("draw=", field + " draw="), "A"*64)
        with self.assertRaisesRegex(ValueError, "Duplicate privateOpening"):
            rendered(core, player)
        # Same seed, stamp, settings and views; only the private opening differs.
        other = metadata.replace(field, "privateOpening=" + "B"*64)
        for text, opening in ((other, "B"*64), (other, "A"*64), (metadata, "B"*64)):
            arm(text, opening)
            with self.subTest(opening=opening), self.assertRaisesRegex(ValueError, "different rendered private opening"):
                rendered(core, player)
        runner.save(core / "opening.json", dict(key="B"*64))
        arm(metadata, "A"*64)
        with self.assertRaisesRegex(ValueError, "different rendered private opening"):
            rendered(core, player)
        (core / "opening.json").unlink()
        with self.assertRaisesRegex(ValueError, "Missing private opening identity"):
            rendered(core, player)
        runner.save(core / "opening.json", dict(key="B"*64))
        arm(other, "B"*64)
        self.assertEqual(rendered(core, player), 1)
        # Same private opening, different saved state before the first step.
        worker = runner.read(core / "case.json")
        initial = "initialState=" + "C"*64
        for line, value in (("initialState=" + "D"*64, "C"*64), ("", "C"*64), ("initialState=" + "C"*64, None),
                            ("initialState=" + "c"*64, "c"*64), ("initialState=" + "C"*63, "C"*63),
                            ("initialState=0", 0), ("initialState=", "")):
            # The launch identity agrees with the worker, so it cannot cause these failures.
            arm(other.replace(" " + initial, " " + line if line else ""), "B"*64, value)
            runner.save(core / "case.json", dict(worker, initialState=value) if value is not None else
                        {k: v for k, v in worker.items() if k != "initialState"})
            with self.subTest(line=line, value=value), self.assertRaisesRegex(ValueError, "rendered initial state"):
                rendered(core, player)
        state = other.replace(initial, "initialState=" + "D"*64)
        runner.save(core / "case.json", dict(worker, initialState="D"*64))
        # Worker and player metadata agree; only the Watch launch identity is altered or absent.
        for launch in ("C"*64, "d"*64, "D"*63, None, 0):
            arm(state, "B"*64, launch)
            with self.subTest(launch=launch), self.assertRaisesRegex(ValueError, "rendered initial state"):
                rendered(core, player)
        arm(state, "B"*64, "D"*64)
        self.assertEqual(rendered(core, player), 1)

    def test_rendered_match_rechecks_feature_claims_with_raw_evidence(self):
        self.live(pairs.fixture_roster())
        core, player = self.paths
        path = player / "summary.json"
        original = path.read_bytes()
        for name, key, bad in (("hdrPresentation", "capability", "unsupported"),
                               ("hdrPresentation", "result", "verified"),
                               ("graphicsThreading", "active", "SingleThreaded")):
            altered = runner.read(path)
            altered["features"][name][key] = bad
            runner.save(path, altered)
            with self.subTest(name=name, key=key), self.assertRaisesRegex(ValueError, "Misclassified"):
                rendered(core, player)
            path.write_bytes(original)
        (player / "unity.log").write_text("DISPLAY Windowed 640x480 outputAvailable=false")
        with self.assertRaisesRegex(ValueError, "Changed Watch"):
            rendered(core, player)

    def test_live_control_requires_actual_rules_and_both_seats(self):
        case, settings, metadata, seats = self.live(pairs.fixture_roster())
        core, player = self.paths
        for wrong in (case, dict(case, rulesDigest="00000000")):
            runner.save(core / "case.json", wrong)
            with self.assertRaisesRegex(ValueError, "rules digest"):
                rendered(core, player)
        runner.save(core / "case.json", dict(case, rulesDigest="ABCD1234"))
        self.assertEqual(rendered(core, player), 1)
        for lobby in (False, 1, None):
            runner.save(player / "case.json", dict(settings, lobby=lobby, view="all", cycles=1))
            with self.assertRaisesRegex(ValueError, "lobby"):
                rendered(core, player)
        runner.save(player / "case.json", dict(settings, view="all", cycles=1, warmup_ticks=85))
        for field, changed in (("west=FarShore", "west=Custodians"), ("requested=0", "requested=1"),
                               ("starts=0", "starts=1"), ("pairedDraws=4", "pairedDraws=3"),
                               ("lobby=True", "lobby=False"), ("seed=68231", "seed=68232"), ("compact=0", "compact=1")):
            (player / "player.txt").write_text(metadata.replace(field, changed))
            with self.assertRaisesRegex(ValueError, "faction"):
                rendered(core, player)
        for malformed in (metadata.replace("lobby=", "other="), metadata + "\nlobby=True",
                          metadata.replace("board=88888888", "board=88888888 west=FarShore")):
            (player / "player.txt").write_text(malformed)
            with self.assertRaises(ValueError):
                rendered(core, player)
        (player / "player.txt").write_text(metadata)
        (player / "seats.csv").write_text(seats.replace(self.hashes[1], "C"*64))
        with self.assertRaisesRegex(ValueError, "Private reports"):
            rendered(core, player)

    def test_rendered_separates_requested_and_assigned_opening(self):
        roster = pairs.fixture_roster()
        # Same pair and a legitimately resolved different pair both pass.
        self.live(roster, paired_draws=4, requested=1, starts=1)
        core, player = self.paths
        self.assertEqual(rendered(core, player), 1)
        case, settings, metadata, _ = self.live(roster, paired_draws=4, requested=1, starts=3)
        self.assertEqual(rendered(core, player), 1)
        worker = runner.read(core / "case.json")
        watch_case = runner.read(player / "case.json")
        log = (player / "unity.log").read_text()

        def seal():
            summary = runner.read(player / "summary.json")
            for name in ("case.json", "player.txt", "unity.log"):
                summary["files"][name] = stops.sha(stops.read(player / name))
            runner.save(player / "summary.json", summary)

        # Confusing Watch requested starts with worker assigned starts must reject.
        runner.save(player / "case.json", dict(watch_case, starts=3))
        seal()
        with self.assertRaisesRegex(ValueError, "Input differs at starts"):
            rendered(core, player)
        runner.save(player / "case.json", watch_case)
        seal()

        # Missing, wrong-typed, out-of-range or mismatched worker opening fields must reject.
        for bad in ({k: v for k, v in worker.items() if k != "requested"},
                    {k: v for k, v in worker.items() if k != "pairedDraws"},
                    {k: v for k, v in worker.items() if k != "starts"},
                    dict(worker, pairedDraws=0), dict(worker, requested=4), dict(worker, starts=4),
                    dict(worker, requested=True), dict(worker, starts=False),
                    dict(worker, requested=2), dict(worker, starts=2)):
            runner.save(core / "case.json", bad)
            with self.subTest(worker=bad), self.assertRaises(ValueError):
                rendered(core, player)
        runner.save(core / "case.json", worker)

        # Missing or altered Watch openings log or player.txt opening fields must reject.
        for bad_log in (log.replace("Watch openings pairedDraws=4 requested=1 assigned=3 stamp=0123456789ABCDEF\n", ""),
                        log.replace("requested=1 assigned=3", "requested=1 assigned=1"),
                        log.replace("requested=1 assigned=3", "requested=2 assigned=3"),
                        log.replace("pairedDraws=4 requested=1", "pairedDraws=3 requested=1")):
            (player / "unity.log").write_text(bad_log)
            seal()
            with self.subTest(bad_log=bad_log[:120]), self.assertRaises(ValueError):
                rendered(core, player)
        (player / "unity.log").write_text(log)
        for drop in (" requested=1", " pairedDraws=4", " starts=3"):
            (player / "player.txt").write_text(metadata.replace(drop, ""))
            seal()
            with self.subTest(drop=drop), self.assertRaises(ValueError):
                rendered(core, player)

    def test_all_final_packets_and_last_slot_are_checked_against_the_worker(self):
        paired, maximum = stops.participant_limits()
        roster = dict(pairs.fixture_roster(), paired=False, seats=maximum)
        _, _, metadata, table = self.live(roster, view=str(maximum-1), winner=paired)
        core, player = self.paths
        self.assertEqual(rendered(core, player), 1)
        rows = table.splitlines(keepends=True)
        unknown = rows[-1].replace(f",{maximum-1},", f",{maximum},")
        for change in (rows[:-1], rows+[rows[-1]], rows[:-1]+[rows[-2]], rows[:-1]+[unknown],
                       rows[:-2]+[rows[-1], rows[-2]], rows[:-1]+[rows[-1].replace(self.hashes[-1], "bad")],
                       rows[:-1]+[rows[-1].replace(self.hashes[-1], self.hashes[0])],
                       rows[:-1]+[rows[-1].replace(f",85,{paired},", ",85,-1,")]):
            (player / "seats.csv").write_text("".join(change))
            with self.assertRaises(ValueError):
                rendered(core, player)
        for seat, digest in enumerate(self.hashes):
            altered = table.replace(digest, "B"*64)
            (player / "seats.csv").write_text(altered)
            with self.assertRaisesRegex(ValueError, f"Private reports.*seat {seat}"):
                rendered(core, player)
        (player / "seats.csv").write_text(table)
        (player / "player.txt").write_text(metadata.replace(f"seats={maximum}",f"seats={maximum-1}"))
        with self.assertRaisesRegex(ValueError, "rosters"):
            rendered(core, player)
        self.live(roster, winner=roster["draw"])
        self.assertEqual(rendered(core, player), 1)

    def test_identically_corrupted_worker_packets_and_winners_fail(self):
        paired, maximum = stops.participant_limits()
        roster = dict(pairs.fixture_roster(), paired=False, seats=maximum)
        for winner in (maximum, True, -2):
            self.write([30, 60, 85], roster=roster, winner=winner)
            with self.assertRaisesRegex(ValueError, "winner"):
                compare(*self.paths)
        self.write([30, 60, 85], roster=roster)
        for packets in (self.hashes[:-1], self.hashes+[self.hashes[0]], self.hashes[:-1]+[self.hashes[0]],
                        self.hashes[:-1]+["invalid"], self.hashes[:paired]):
            self.rows[-1]["seats"] = packets
            for path in self.paths:
                self.trace(path)
            with self.assertRaisesRegex(ValueError, "seats"):
                compare(*self.paths)

    def test_changed_trace_is_rejected(self):
        for key in ("digest", "history", "seats", "orders", "winner"):
            self.write([30, 60, 85])
            self.assertEqual(compare(*self.paths), 3)
            self.rows[0][key] = "changed"
            self.trace(self.paths[1])
            with self.assertRaisesRegex(ValueError, "tick 30 in " + key):
                compare(*self.paths)

    def test_equal_malformed_hashes_or_counters_are_rejected(self):
        for key, value in (("digest", ""), ("orders", -1), ("events", False), ("missed", False)):
            with self.subTest(key=key):
                self.write([30, 60, 85])
                self.rows[0][key] = value
                for path in self.paths:
                    self.trace(path)
                with self.assertRaisesRegex(ValueError, "tick 30 in " + key):
                    compare(*self.paths)

    def test_input_type_is_part_of_comparison(self):
        self.write([30, 60, 85])
        core, player = self.paths
        for path in self.paths:
            case = runner.read(path / "case.json")
            runner.save(path / "case.json", dict(case, compact=path == player))
        case = runner.read(player / "case.json")
        runner.save(player / "case.json", dict(case, compact=0))
        with self.assertRaisesRegex(ValueError, "input compact"):
            compare(core, player)
        _, settings, _, _ = self.live(pairs.fixture_roster())
        runner.save(player / "case.json", dict(settings, view="all", cycles=1, warmup_ticks=85, compact=0))
        with self.assertRaisesRegex(ValueError, "Input differs at compact"):
            rendered(core, player)
        # Missing or wrong-typed required inputs must fail even when both files match.
        for key, bad_values in (("seed", (None, True, -1, 2**31)), ("compact", (None, 0, "False")),
                                ("west", (None, "", "Other", 0)), ("ticks", (None, False, 0, -5))):
            for value in bad_values:
                self.live(pairs.fixture_roster())
                for folder in (core, player):
                    data = runner.read(folder / "case.json")
                    if value is None:
                        data.pop(key, None)
                    else:
                        data[key] = value
                    runner.save(folder / "case.json", data)
                with self.subTest(key=key, value=value), self.assertRaisesRegex(ValueError, "Input differs at " + key):
                    rendered(core, player)

    def test_identically_damaged_traces_are_rejected(self):
        for ticks in ([30, 85], [60, 85], [60, 30, 85], [30, 30, 60, 85], [30, 60], [30, 60, 90]):
            with self.subTest(ticks=ticks):
                self.write(ticks)
                with self.assertRaises(ValueError):
                    compare(*self.paths)

    def test_missing_final_record(self):
        for rows in (0, 2):
            self.write([30, 60, 85])
            self.rows = self.rows[:rows]
            for folder in self.paths:
                self.trace(folder)
            with self.assertRaisesRegex(ValueError, "Incomplete trace"):
                compare(*self.paths)

    def test_terminal_windows(self):
        for ticks in ([3], [30], [30, 31], [30, 60, 85]):
            self.write(ticks, winner=pairs.fixture_roster()["draw"])
            self.assertEqual(compare(*self.paths), len(ticks))
        self.write([30, 60, 85])
        self.rows[0]["winner"] = 1
        for folder in self.paths:
            self.trace(folder)
        with self.assertRaises(ValueError):
            compare(*self.paths)

    def test_actor_diagnostic_and_missing_detail(self):
        self.write([30, 60, 85], fields=True)
        self.rows[1]["fieldHashes"]["units[0].Health"] = "damaged"
        self.rows[1]["digest"] = "C"*64
        self.trace(self.paths[1])
        with self.assertRaisesRegex(ValueError, r"tick 60 in digest.*units\[0\].Health"):
            compare(*self.paths)
        del self.rows[1]["fieldHashes"]
        for folder in self.paths:
            self.trace(folder)
        with self.assertRaises(ValueError):
            compare(*self.paths)


if __name__ == "__main__":
    unittest.main()
