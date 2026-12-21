import json
import tempfile
import unittest
from pathlib import Path

import runner
from verify import compare
from compare import rendered


class ParityTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.paths = [Path(temp.name) / name for name in ("reference", "accelerated")]
        for folder in self.paths:
            folder.mkdir()

    def write(self, ticks, winner=-1, budget=85, fields=False):
        self.rows = [dict(tick=tick, winner=-1, digest="abc", seats=["one", "two"],
                          orders=1, events=2, missed=0, history="xyz") for tick in ticks]
        self.rows[-1]["winner"] = winner
        if fields:
            for row in self.rows:
                row["fieldHashes"] = {"units[0].Health": "full"}
        for folder, speed in zip(self.paths, (1, 10)):
            runner.save(folder / "case.json", dict(speed=speed, interval=30, ticks=budget, fields=fields))
            runner.save(folder / "result.json", dict(self.rows[-1], status="passed", stateHash="xyz",
                                                    kind="window" if winner == -1 else "terminal"))
            self.trace(folder)

    def trace(self, folder):
        (folder / "checkpoints.jsonl").write_text("\n".join(map(json.dumps, self.rows)))

    def test_live_control_requires_actual_rules_and_both_seats(self):
        self.write([30, 60, 85])
        core, player = self.paths
        settings = dict(seed=68231, compact=False, lobby=True, west="FarShore", starts=0, ticks=85)
        case = dict(runner.read(core / "case.json"), **settings, code="B", scenario="live", fault="none")
        runner.save(player / "case.json", dict(settings, view="all", cycles=1))
        runner.save(player / "summary.json", dict(cycles=[{}]))
        metadata = "board=B pov=-1 west=FarShore starts=0 rules=ABCD1234"
        seats = "cycle,tick,winner,west,east\n0,85,-1,one,two\n1,85,-1,one,two\n"
        (player / "player.txt").write_text(metadata)
        (player / "seats.csv").write_text(seats)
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
        runner.save(player / "case.json", dict(settings, view="all", cycles=1))
        for change in ("west=Custodians", "starts=1"):
            (player / "player.txt").write_text(metadata + " " + change)
            with self.assertRaisesRegex(ValueError, "faction"):
                rendered(core, player)
        (player / "player.txt").write_text(metadata)
        (player / "seats.csv").write_text(seats.replace("one,two", "two,one"))
        with self.assertRaisesRegex(ValueError, "Private reports"):
            rendered(core, player)

    def test_changed_trace_is_rejected(self):
        for key in ("digest", "history", "seats", "orders", "winner"):
            self.write([30, 60, 85])
            self.assertEqual(compare(*self.paths), 3)
            self.rows[0][key] = "changed"
            self.trace(self.paths[1])
            with self.assertRaisesRegex(ValueError, "tick 30 in " + key):
                compare(*self.paths)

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
            self.write(ticks, winner=2)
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
        self.rows[1]["digest"] = "different"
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
