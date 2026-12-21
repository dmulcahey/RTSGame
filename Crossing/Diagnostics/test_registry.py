import json
import tempfile
import unittest
from pathlib import Path

from coverage_registry import REGISTRY, summarize


class RegistryTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)

    def case(self, name, counts, **changes):
        folder = self.root / name
        folder.mkdir()
        data = dict(version=1, complete=True, ticks=100, counts=counts,
                    first={signal: 10 for signal in counts})
        data.update(changes)
        (folder / "coverage.json").write_text(json.dumps(data))
        return folder

    def test_hits_and_gaps(self):
        a = self.case("first", {"damage": 5, "order.Gather": 1})
        b = self.case("second", {"damage": 3, "delivery": 2})
        report = summarize([a, b])
        self.assertEqual(report["combat"]["cases"], 2)
        self.assertEqual(report["combat"]["events"], 8)
        self.assertEqual(report["alloy"]["cases"], 1)
        self.assertEqual(report["alloy"]["status"], "exercised")
        # Issuing Gather did not establish work or receipt of rare ore.
        self.assertEqual(report["harvest"]["status"], "unexercised")
        self.assertEqual(report["rare"]["status"], "unexercised")
        self.assertEqual(report["rendering"]["status"], "uninstrumented")
        self.assertEqual(report["combat"]["result"], "untested")
        self.assertEqual(report["combat"]["active"], "observed")
        self.assertEqual(report["harvest"]["events"], 0)

    def test_empty_coverage_is_not_a_capability_test(self):
        for cases in ([], [self.case("passing", {"damage":1})]):
            report = summarize(cases)
            for key in ("network", "rendering", "audio", "interface", "memory"):
                with self.subTest(key=key, cases=cases):
                    row = report[key]
                    self.assertEqual(row["status"], "uninstrumented")
                    self.assertEqual(row["target"], "Core/" + key)
                    self.assertEqual(row["reason"], "no Core signal")
                    self.assertEqual(row["capability"], "unknown")
                    self.assertEqual(row["environment"], "unavailable")
                    self.assertEqual(row["result"], "untested")
                    self.assertIsNone(row["cases"])
                    self.assertIsNone(row["events"])
            self.assertTrue(all(r["capability"] == "unknown" for r in report.values()))
        self.assertEqual(summarize([])["combat"]["reason"], "no passing runs")

    def test_missing_and_incomplete(self):
        self.assertEqual(summarize([])["combat"]["status"], "unknown")
        cases = [self.root, self.case("bad", {"damage": -1}),
                 self.case("lite", {}, complete=False),
                 self.case("partial", {"damage": 4}, first={}),
                 self.case("future", {}, version=2), self.case("bool", {}, version=True)]
        report = summarize(cases + [self.case("known", {"damage": 3})])
        self.assertEqual(report["combat"]["events"], 3)
        self.assertEqual(report["combat"]["missing"], len(cases))
        self.assertEqual(report["repair"]["status"], "unknown")
        self.assertIsNone(report["repair"]["events"])
        self.assertEqual(report["repair"]["reason"], "missing or invalid coverage")

    def test_registry_documents_checks_and_gaps(self):
        for key, meta in REGISTRY.items():
            with self.subTest(system=key):
                self.assertTrue(meta["scenario"])
                self.assertIn("detector", meta)
                if meta["signal"]:
                    self.assertTrue(meta["unit"])
                if meta["regression"]:
                    test = Path(__file__).resolve().parents[1] / "Tests" / meta["regression"]
                    self.assertTrue(test.is_file(), test)


if __name__ == "__main__":
    unittest.main()
