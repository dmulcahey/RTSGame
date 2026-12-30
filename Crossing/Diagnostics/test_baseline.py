"""Small sealed references, independent of any local recordings."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

import baseline
import runner


class BaselineTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.path = self.root / "cases" / "000001" / "002"
        self.path.mkdir(parents=True)
        inputs = dict(seed=77, compact=0, starts=1, west=1, speed=0, interval=900, ticks=3000, pace=1, audit=1)
        case = dict(inputs, board="fixture,0123456789ABCDEF", code="88888888", rules="default", rulesDigest="xyz", west="FarShore",
                    fault="none", scenario="live", rate=30, runtime="11", lite=False, observe=False, freePlacement=True)
        report = dict(status="passed", tick=3000, kind="window", stateHash="history", winner=-1)
        result = dict(report, events=10, orders=32, missed=0, tickMs=dict(p95=.02, p99=.1))
        self.record = dict(case=case, result=result, key="case", platform="platform")
        runner.save(self.root / "progress.json", dict(phase="finished", completed=1, requested=1, failures=0))
        runner.save(self.root / "plan.json", dict(version=1, cases=[inputs], sha256={"worker": "old"}))
        args = [token for k, v in inputs.items() for token in ("--" + k, str(v))]
        manifest = dict(platform="platform", sha256={"worker": "old"}, args=args)
        marker = dict(attempt=2)
        for name, data in (("case", case), ("result", result), ("report", report), ("manifest", manifest)):
            file = self.path / (name + ".json")
            runner.save(file, data)
            marker[name] = hashlib.sha256(file.read_bytes()).hexdigest()
        runner.save(self.path.parent / "complete.json", marker)

    def test_absolute_floors_and_snapshot(self):
        reference = json.loads(json.dumps(baseline.load(self.root)))
        self.assertEqual(reference["root"], str(self.root.resolve()))
        self.record["case"].update(thinkTicks=60, fields=False)
        result = self.record["result"]
        result["tickMs"] = dict(p95=.03, p99=.16)
        self.assertEqual(baseline.compare(self.record, reference), ("matched", None))
        result["tickMs"] = dict(p95=.06, p99=.25)
        status, alert = baseline.compare(self.record, reference)
        self.assertEqual(status, "regression")
        self.assertEqual(alert["reference"], "cases/000001/002")
        result["orders"] += 1
        self.assertEqual(baseline.compare(self.record, reference), ("changed-workload", None))

    def test_reference_integrity(self):
        for name in ("case", "result", "report", "manifest"):
            file = self.path / (name + ".json")
            data = file.read_bytes()
            file.write_bytes(data + b" ")
            with self.assertRaisesRegex(ValueError, "Changed diagnostic receipt"):
                baseline.load(self.root)
            file.write_bytes(data)
        runner.save(self.path / "injection.json", {})
        with self.assertRaisesRegex(ValueError, "staged baseline"):
            baseline.load(self.root)

    def test_missing_baseline_seals_and_obsolete_snapshot_are_refused(self):
        marker = self.path.parent / "complete.json"
        complete = runner.read(marker)
        for name in ("manifest", "report", "case", "result"):
            with self.subTest(name=name):
                runner.save(marker, {k: v for k, v in complete.items() if k != name})
                with self.assertRaisesRegex(ValueError, "Missing baseline"):
                    baseline.load(self.root)
        runner.save(marker, complete)
        reference = baseline.load(self.root)
        with self.assertRaisesRegex(ValueError, "Obsolete baseline snapshot"):
            baseline.compare(self.record, dict(reference, version=1))
        next(iter(reference["cases"].values())).pop("seals")
        with self.assertRaisesRegex(ValueError, "Missing baseline snapshot seals"):
            baseline.compare(self.record, reference)

    def test_short_or_incompatible(self):
        reference = baseline.load(self.root)
        self.record["result"]["tick"] = 200
        next(iter(reference["cases"].values()))["work"]["tick"] = 200
        self.assertEqual(baseline.compare(self.record, reference), ("insufficient", None))
        self.record["case"]["board"] = "fixture,0123456689ABCDEE"
        self.assertEqual(baseline.compare(self.record, reference), ("unmatched", None))

    def test_missing_survey_stamp_is_not_a_baseline(self):
        self.record["case"]["board"] = "fixture"
        with self.assertRaisesRegex(ValueError, "survey"):
            baseline.fingerprint(self.record["case"], "platform")

    def test_controls(self):
        reference = baseline.load(self.root)
        self.record["case"]["observe"] = True
        self.assertEqual(baseline.compare(self.record, reference), ("unmatched", None))
        del self.record["case"]["observe"]
        self.assertEqual(baseline.compare(self.record, reference), ("unmatched", None))
        for key, passed in baseline.controls().items():
            with self.subTest(key=key):
                self.assertTrue(passed)
