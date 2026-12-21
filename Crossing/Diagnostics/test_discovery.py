from functools import partial
import hashlib
import tempfile
import unittest
from pathlib import Path

import discovery
import runner
import scorecard


fixture_grade = partial(scorecard.grade, rate=30, think=60, timeout=2)


class ProofTests(unittest.TestCase):
    def test_third_participant_and_draw_are_distinct_terminal_outcomes(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            case = discovery.pairs.fixture_roster()
            third, maximum = discovery.stops.participant_limits()
            case.update(seats=maximum, paired=False)
            paths = [root / "victory", root / "draw"]
            for path, winner in zip(paths, (third, case["draw"])):
                path.mkdir()
                runner.save(path / "case.json", case)
                runner.save(path / "report.json", dict(status="passed", kind="terminal", tick=20, winner=winner))
            discovery.finish(root, discovery.analyze(root, paths), {})
            self.assertEqual(runner.read(root / "summary.json")["winners"], {str(third):1, "draw":1})
            self.assertIn(f"Seat {third} wins 1 · Draws 1", (root/"summary.md").read_text())

    def test_reports_recheck_core_coverage_against_the_passing_receipts(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            case = root / "first"
            case.mkdir()
            raw = case / "coverage.json"
            runner.save(raw, dict(version=1, complete=True, ticks=10, counts={"damage":3}, first={"damage":4}))
            runner.save(case / "report.json", dict(status="passed", kind="window", tick=10,
                                                    coverageHash=hashlib.sha256(raw.read_bytes()).hexdigest()))
            groups = discovery.analyze(root, [case])
            collection = root / "collection.json"
            original = collection.read_bytes()
            for key, field, label in (("network", "status", "unsupported"), ("audio", "capability", "unsupported"),
                                      ("rendering", "result", "verified"), ("combat", "events", 4),
                                      ("memory", "events", 0), ("repair", "events", False)):
                with self.subTest(key=key, field=field):
                    altered = runner.read(collection)
                    altered["coverage"][key][field] = label
                    runner.save(collection, altered)
                    with self.assertRaisesRegex(ValueError, "Misclassified"):
                        discovery.finish(root, groups, {})
                    self.assertFalse((root / "summary.md").exists())
                    self.assertFalse((root / "summary.json").exists())
                    collection.write_bytes(original)
            discovery.finish(root, groups, {})
            summary = runner.read(root / "summary.json")
            discovery.coverage_registry.verify(root, summary)
            text = (root / "summary.md").read_text()
            self.assertIn("|network|uninstrumented|no Core signal|—|—|", text)
            self.assertIn("|combat|exercised|activity recorded|1|3|", text)
            self.assertNotIn("unsupported", text)
            raw.write_bytes(raw.read_bytes() + b" ")
            with self.assertRaisesRegex(ValueError, "Changed coverage receipt"):
                discovery.coverage_registry.verify(root, summary)

    def test_blind_signal(self):
        alert = dict(status="incident", kind="invariant",
                     signal=dict(kind="health-range", actor=5, health=11, maximum=10), tick=18)
        rows = discovery.observations(alert, {})
        self.assertEqual(rows[0]["kind"], "health-range")
        receipt = dict(fault="diverge", tick=18, target=dict(actor=5, health=11, maximum=10))
        def outcome(report=alert, evidence=rows, trigger=receipt):
            return fixture_grade("diverge", report, evidence, trigger)["result"]
        self.assertEqual(outcome(), "detected")
        self.assertEqual(outcome(trigger=None), "not-exercised")
        self.assertEqual(outcome(trigger=dict(receipt, tick=19)), "invalid")
        self.assertEqual(outcome(trigger=dict(receipt, fault="blocked")), "invalid")
        self.assertEqual(outcome(report=dict(alert, status="invalid")), "invalid")
        self.assertEqual(outcome(evidence=[]), "missed")
        self.assertEqual(outcome(evidence=[dict(kind="abnormal-exit")]), "misclassified")
        self.assertEqual(fixture_grade("none", alert, rows, None)["result"], "false-positive")

    def test_unrelated_refusal_cannot_pass(self):
        report = dict(status="passed", kind="window", tick=600)
        lead = dict(kind="repeated-refusal", seat=0, action="Gather", actor=10, tick=220)
        score = fixture_grade("loop", report, [lead], dict(fault="loop", tick=1, target=dict(actor=2147483647, seat=0, action="March")))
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

    def test_same_class_wrong_target(self):
        report = dict(status="incident", kind="invariant", tick=15)
        rows = [dict(kind="health-range", actor=999, tick=15)]
        receipt = dict(fault="diverge", tick=15, target=dict(actor=1, health=11, maximum=10))
        self.assertEqual(fixture_grade("diverge", report, rows, receipt)["result"], "misclassified")

    def test_unproven_denial(self):
        report = dict(status="passed", kind="window", tick=600)
        receipt = dict(fault="hold", tick=1, target=dict(actor=3, job=1, seat=0))
        self.assertEqual(fixture_grade("hold", report, [], receipt)["result"], "not-exercised")
        sample = dict(receipt["target"], since=1, tick=31, remaining=1, reason="project")
        report["denied"] = [sample]
        self.assertEqual(fixture_grade("hold", report, [], receipt)["result"], "not-exercised")
        sample["reason"] = "power"
        self.assertEqual(fixture_grade("hold", report, [], receipt)["result"], "clean")
        self.assertEqual(scorecard.grade("hold", report, [], receipt)["result"], "invalid")
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            runner.save(root / "case.json", dict(rate=45, thinkTicks=90))
            runner.save(root / "manifest.json", dict(timeout=3))
            limits = scorecard.budgets(root)
            self.assertEqual(scorecard.grade("hold", report, [], receipt, **limits)["result"], "not-exercised")
            sample["tick"] = sample["since"] + limits["rate"]
            self.assertEqual(scorecard.grade("hold", report, [], receipt, **limits)["result"], "clean")

    def test_two_bad_ledgers(self):
        report = dict(status="incident", kind="invariant", tick=8,
                      detail="seat 0 delivery or stock invariant at tick 8")
        leads = [dict(kind="ledger", seat=s, tick=8) for s in range(2)]
        self.assertEqual(discovery.observations(report, dict(leads=leads)),
                         [dict(row, incident=True) for row in leads])

    def test_distinct_map_incidents(self):
        report = dict(status="incident", kind="invariant", tick=1)
        banks = [dict(condition=code, seat=seat, node=seat, issue=code)
                 for seat, code in enumerate(("no-workers", "no-return"))]
        rows = discovery.observations(report, dict(map=dict(banks=banks)))
        self.assertEqual([discovery.signature(r) for r in rows], ["no-workers/0", "no-return/1"])

    def test_distinct_exceptions(self):
        rows = [discovery.observations(dict(status="incident", tick=8, kind="gameplay-exception",
                exceptionType="System.InvalidOperationException", site=s), {})[0] for s in ("A", "B")]
        self.assertNotEqual(*map(discovery.signature, rows))

    def test_extra_signals_and_independent_deadlines(self):
        report = dict(status="incident", tick=550, seconds=2, lastAdvanceSeconds=1.995)
        for mode, target, row, start in [
                ("freeze", dict(phase="step"), dict(kind="no-progress", tick=15), 15),
                ("blocked", dict(seat=0, actor=3, job=1), dict(kind="production-stall", age=30, tick=550), 1),
                ("loop", dict(seat=0, actor=9, action="March"),
                 dict(kind="repeated-refusal", count=4, tick=550), 1)]:
            receipt = dict(fault=mode, tick=start, target=target)
            with self.subTest(mode=mode):
                self.assertEqual(fixture_grade(mode, report, [dict(row, **target)], receipt)["result"], "invalid")
        target = dict(actor=5, health=11, maximum=10)
        rows = [dict(kind="health-range", tick=15, **target), dict(kind="loaded-hold", tick=1)]
        receipt = dict(fault="diverge", tick=15, target=target)
        self.assertEqual(fixture_grade("diverge", report, rows, receipt)["result"], "false-positive")
