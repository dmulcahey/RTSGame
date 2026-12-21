import json
import unittest

import pairs


class PairsTest(unittest.TestCase):
    def test_controls(self):
        self.assertEqual([k for k, v in pairs.controls().items() if not v], [])

    def test_exchange(self):
        for winners, kind, label in [((1, 0), "faction", "Custodians"), ((0, 0), "bank", "west")]:
            result = pairs.analyze(pairs._fixture(winners))
            self.assertEqual(result[kind]["counts"][label], 8)
            self.assertAlmostEqual(result[kind]["interval95"][0], .67558, places=4)
            self.assertEqual(result["alerts"][0]["leader"], label)
            json.dumps(result, allow_nan=False)

    def test_incompatible_pairs(self):
        for field, value in (("board","other"), ("rules","new"), ("starts",1), ("ticks",72000)):
            records = pairs._fixture(size=1)
            records[1]["case"][field] = value
            self.assertEqual(pairs.analyze(records)["unpaired"], 2)
        records = pairs._fixture(size=1)
        records[1]["audit"]["map"]["banks"][0]["pad"] = 4
        self.assertEqual(pairs.analyze(records)["unpaired"], 2)

    def test_no_selection_on_outcome(self):
        more = pairs._fixture()
        for row in more:
            row["case"]["starts"] = 1
        result = pairs.analyze(more + pairs._fixture((pairs.fixture_roster()["draw"], -1)))
        self.assertEqual((result["draws"], result["windows"]), (8,8))
        self.assertFalse(result["alerts"])
        self.assertEqual(result["boards"], 8)

    def test_nonpaired_victory_is_neither_a_draw_nor_a_bank_sample(self):
        paired, maximum = pairs.stops.participant_limits()
        rows = pairs._fixture((paired, paired), size=1)
        with self.assertRaisesRegex(ValueError, "winner"):
            pairs.analyze(rows)
        for row in rows:
            row["case"].update(seats=maximum, paired=False)
        result = pairs.analyze(rows)
        self.assertEqual((result["draws"], result["boards"], result["unpaired"]), (0, 0, 0))

    def test_not_supported_after_swap(self):
        rows = pairs._fixture(trips=(2000,6000), loads=(30,300), size=1)
        rows[1]["audit"]["banks"].reverse()
        rows[1]["audit"]["map"]["banks"][1]["bestTripMm"] = None
        self.assertFalse(pairs.analyze(rows)["alerts"])

    def test_uncertain_majority(self):
        rows = pairs._fixture(size=6) + pairs._fixture((1,0))[12:]
        result = pairs.analyze(rows)
        self.assertFalse(result["alerts"])
        self.assertEqual(result["faction"]["leadingShare"], .75)
        self.assertIn("no flag", " ".join(pairs.markdown(result)))
