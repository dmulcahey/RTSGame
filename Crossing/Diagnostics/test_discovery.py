from functools import partial
import hashlib
import tempfile
import unittest
from contextlib import nullcontext
from unittest.mock import patch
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

    def test_typed_event_gap_survives_changed_report_prose(self):
        report = dict(status="incident", kind="invariant", tick=18,
                      signal=dict(kind="event-gap", serialMismatches=2))
        for detail in ("event serial gap", "Publication continuity failed", ""):
            with self.subTest(detail=detail):
                rows = discovery.observations(dict(report, detail=detail), {})
                self.assertEqual(rows, [dict(kind="event-gap", serialMismatches=2, tick=18,
                                             detail=detail, incident=True)])
        self.assertEqual(discovery.observations(dict(report, status="passed"), {}), [])

    def test_invariant_prose_does_not_classify_the_incident(self):
        report = dict(status="incident", kind="invariant", tick=18)
        for detail in ("event serial gap", "powered ticks", "exceeds maximum",
                       "pickup lanes blocked", "delivery or stock"):
            with self.subTest(detail=detail):
                self.assertEqual(discovery.observations(dict(report, detail=detail), {}),
                                 [dict(kind="invariant", detail=detail, tick=18, incident=True)])

    def test_event_gap_requires_a_positive_integer_mismatch_count(self):
        report = dict(status="incident", kind="invariant", tick=18)
        for count in (None, 0, -1, True, "2"):
            with self.subTest(count=count):
                signal = dict(kind="event-gap", serialMismatches=count)
                with self.assertRaisesRegex(ValueError, "serial mismatch count"):
                    discovery.observations(dict(report, signal=signal), {})

    def test_complete_scorecard_requires_explicit_sealed_scope(self):
        import scenario
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            args = ["--worker", str(root / "worker"), "--out", str(root / "out")]
            with patch.dict("os.environ", CROSSING_PURPOSE="official"),                     patch.object(scorecard, "exercise", return_value=True) as exercise,                     patch.object(scenario, "release_source", return_value=nullcontext("a"*64)) as source:
                with self.assertRaisesRegex(ValueError, "purpose official"):
                    scorecard.main(args)
                source.assert_not_called()
                exercise.assert_not_called()
                self.assertEqual(scorecard.main(args + ["--purpose", "official"]), 0)
                source.assert_called_once_with("official")
                exercise.assert_called_once_with(root / "worker", root / "out", purpose="official")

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
                            auditHash=hashlib.sha256((path / "audit.json").read_bytes()).hexdigest(),
                            reproduced=True))
            groups = discovery.analyze(root, paths[:3])
            self.assertEqual([g["priority"] for g in groups], [1, 2])
            self.assertEqual(groups[1]["cases"], ["first", "second"])
            self.assertEqual(groups[1]["occurrences"], 4)
            discovery.finish(root, groups, {"first": "repeat"})
            self.assertEqual(groups[1]["result"], "mismatch")
            self.assertEqual(runner.read(root / "summary.json")["omitted"], 2)

    def test_scorecard_checks_the_bytes_behind_audit_and_coverage_receipts(self):
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)
            target = dict(actor=3, job=1, seat=0)
            runner.save(path / "case.json", dict(rate=30, thinkTicks=60))
            runner.save(path / "manifest.json", dict(timeout=2))
            runner.save(path / "injection.json", dict(fault="hold", tick=1, target=target))
            audit = path / "audit.json"
            coverage = path / "coverage.json"
            runner.save(audit, dict(leads=[], omitted=0, tick=600))
            runner.save(coverage, dict(counts=dict(queue=30)))
            report = dict(status="passed", kind="window", tick=600,
                          auditHash=hashlib.sha256(audit.read_bytes()).hexdigest(),
                          coverageHash=hashlib.sha256(coverage.read_bytes()).hexdigest(),
                          denied=[dict(target, since=1, tick=31, remaining=1, reason="power")])
            runner.save(path / "report.json", report)
            self.assertEqual(scorecard.evaluate("hold", path)["result"], "clean")
            for evidence, changes in ((audit, dict(omitted=1)), (coverage, dict(counts=dict(queue=31)))):
                with self.subTest(evidence=evidence.name):
                    original = evidence.read_bytes()
                    runner.save(evidence, dict(runner.read(evidence), **changes))
                    with self.assertRaisesRegex(ValueError, f"Changed diagnostic receipt .*{evidence.name}"):
                        scorecard.evaluate("hold", path)
                    evidence.write_bytes(original)
            runner.save(path / "report.json", dict(report, detail="Different prose for the same denial"))
            self.assertEqual(scorecard.evaluate("hold", path)["result"], "clean")

    def test_publishers_refuse_linked_collection_and_summary(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory).resolve()
            batch = root / "batch"
            case = batch / "case"
            case.mkdir(parents=True)
            runner.save(case / "report.json", dict(status="passed", kind="window", tick=10))
            sibling = root / "sibling"
            sibling.write_text("unchanged\n")
            collection = batch / "collection.json"
            collection.symlink_to(sibling)
            with self.assertRaisesRegex(ValueError, "Link in .*collection.json"):
                discovery.analyze(batch, [case])
            self.assertEqual(sibling.read_text(), "unchanged\n")
            collection.unlink()

            groups = discovery.analyze(batch, [case])
            summary = batch / "summary.json"
            markdown = batch / "summary.md"
            summary.write_text("{}\n")
            markdown.symlink_to(sibling)
            with self.assertRaisesRegex(ValueError, "Link in .*summary.md"):
                discovery.finish(batch, groups, {})
            self.assertEqual(summary.read_text(), "{}\n")
            self.assertEqual(sibling.read_text(), "unchanged\n")
            markdown.unlink()
            self.assertEqual(discovery.finish(batch, groups, {}), 0)
            self.assertEqual(runner.read(summary)["passed"], 1)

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
