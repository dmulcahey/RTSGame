import tempfile
import unittest
from pathlib import Path

import discovery
import runner
import scorecard


class ProofTests(unittest.TestCase):
    def test_blind_signal(self):
        alert = dict(status="incident", kind="invariant",
                     detail="actor 5 health 11 exceeds maximum 10", tick=18)
        rows = discovery.observations(alert, {})
        self.assertEqual(rows[0]["kind"], "health-range")
        receipt = dict(fault="diverge", tick=17)
        def outcome(report=alert, evidence=rows, trigger=receipt):
            return scorecard.grade("diverge", report, evidence, trigger)["result"]
        self.assertEqual(outcome(), "detected")
        self.assertEqual(outcome(trigger=None), "not-exercised")
        self.assertEqual(outcome(trigger=dict(receipt, tick=19)), "invalid")
        self.assertEqual(outcome(trigger=dict(receipt, fault="blocked")), "invalid")
        self.assertEqual(outcome(report=dict(alert, status="invalid")), "invalid")
        self.assertEqual(outcome(evidence=[]), "missed")
        self.assertEqual(outcome(evidence=[dict(kind="abnormal-exit")]), "misclassified")
        self.assertEqual(scorecard.grade("none", alert, rows, None)["result"], "false-positive")

    def test_unrelated_refusal_cannot_pass(self):
        report = dict(status="passed", kind="window", tick=600)
        lead = dict(kind="repeated-refusal", seat=0, action="Gather", actor=10, tick=220)
        score = scorecard.grade("loop", report, [lead], dict(fault="loop", tick=1))
        self.assertEqual(score["result"], "misclassified")

    def test_ranking_recurrence_and_replay(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            paths = [root / name for name in ("first", "second", "crash", "repeat")]
            for i, path in enumerate(paths):
                path.mkdir()
                if i == 2:
                    runner.save(path / "report.json", dict(status="incident", kind="abnormal-exit", tick=51))
                    continue
                lead = dict(kind="loaded-hold", seat=1, actor=i, tick=50)
                runner.save(path / "audit.json", dict(leads=[lead, dict(lead, tick=60)], omitted=1))
                runner.save(path / "report.json", dict(status="passed", kind="window", tick=80,
                            auditHash="fixture", reproduced=True))
            groups = discovery.analyze(root, paths[:3])
            self.assertEqual([g["priority"] for g in groups], [1, 2])
            self.assertEqual(groups[1]["cases"], ["first", "second"])
            self.assertEqual(groups[1]["occurrences"], 4)
            discovery.finish(root, groups, {"first": "repeat"})
            self.assertEqual(groups[1]["result"], "mismatch")
            self.assertEqual(runner.read(root / "summary.json")["omitted"], 2)
