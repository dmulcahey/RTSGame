"""Batch planner, checkpoint and replay tests through the real runner manifest path."""
import gzip
import os
import shutil
import subprocess
from contextlib import nullcontext
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import batch
import runner
import scenario


class BatchTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve() / "sample"
        self.worker = self.root.parent / "Worker"
        self.worker.write_bytes(b"test")
        self.args = ["--out", str(self.root), "--worker", str(self.worker)]
        self.runs = []
        self.interrupt = None
        self.status = "passed"
        self.tick = 90
        for mock in (patch.object(batch, "starts_per_bank", return_value=3),
                     patch.object(runner, "supervise", side_effect=self.simulate),
                     patch.object(batch.discovery, "finish", return_value=0)):
            mock.start()
            self.addCleanup(mock.stop)
        analyze = patch.object(batch.discovery, "analyze", return_value=[])
        self.analyze = analyze.start()
        self.addCleanup(analyze.stop)

    def simulate(self, worker, out, manifest):
        self.runs.append(out)
        if len(self.runs) == self.interrupt:
            raise KeyboardInterrupt
        (out / "checkpoints.jsonl").write_bytes(b"{}\n" * 1024)
        return dict(status=self.status, kind="sample", tick=self.tick, phase="done",
                    exitCode=0, leadCount=0)

    def test_plan(self):
        options = dict(batch.DEFAULTS, count=9999, seed=2**31-1)
        cases = batch.inputs(options, 3)
        self.assertEqual(cases, batch.inputs(options, 3))
        self.assertEqual(len(cases), 9999)
        self.assertEqual(len({case["seed"] for case in cases}), 5000)
        self.assertEqual({(c["compact"], c["starts"]) for c in cases},
                         {(m, s) for m in range(2) for s in range(9)})
        for first, second in zip(cases[::2], cases[1::2]):
            self.assertEqual(first["west"], 1)
            self.assertEqual(second, dict(first, west=0))
        for option in (dict(count=0), dict(limit=float("nan")), dict(interval=0)):
            with self.assertRaises(ValueError):
                batch.inputs(dict(options, **option), 3)

    def test_long_requests_need_fresh_explicit_scope_before_admission(self):
        # No worker, scheduler, or source verification is permitted to run
        # before all effective cases and their possible replays are counted.
        import verify
        previous = self.root.parent / "original"
        previous.mkdir()
        runner.save(previous / "manifest.json", dict(args=["--ticks", "54000"], purpose="official",
                    timeout=10, limit=3600))
        with patch.dict(os.environ, CROSSING_PURPOSE="official", MERIDIAN_OWNER=""), \
                patch.object(scenario, "PROJECT", self.root.parent / "Crossing"), \
                patch.object(runner.isolation, "main", side_effect=AssertionError("queued")), \
                patch.object(batch, "starts_per_bank", side_effect=AssertionError("started worker")):
            for command, flags in (
                (batch.main, ["--count", "20", "--ticks", "126000"]),
                (batch.main, ["--count", "1"]),
                (batch.main, ["--count", "3", "--ticks", "3000", "--replay-top", "2"]),
                (runner.main, ["--", "--ticks", "27000"]),
                (runner.main, ["--replay", str(previous)]),
                (verify.main, []),
            ):
                with self.subTest(flags=flags), self.assertRaisesRegex(ValueError, "purpose official"):
                    command(self.args + flags, mode="batch")
            with self.assertRaisesRegex(ValueError, "sealed"):
                batch.main(self.args + ["--purpose", "official", "--count", "1"], mode="batch")
        self.assertFalse(self.root.exists())

    def test_wrapper_resolves_scope_before_queue_without_adding_purpose(self):
        # Intercept the first interpreter invocation. Dispatching isolation.py
        # here would already have asked for an exclusive measurement window.
        root = self.root.parent
        launcher = root / "benchmark/run-comparison.sh"
        launcher.parent.mkdir()
        shutil.copy2(Path(batch.__file__).resolve().parents[2] / "benchmark" / launcher.name, launcher)
        interpreter = root / "Crossing/Tools/python.sh"
        interpreter.parent.mkdir(parents=True)
        interpreter.write_text('#!/bin/bash\nprintf "%s\\n" "$@"\n')
        interpreter.chmod(0o700)
        for flag, file in (("--batch", "Diagnostics/batch"), ("--diagnostics", "Diagnostics/runner"),
                           ("--verify-diagnostics", "Diagnostics/verify"), ("--watch", "Tools/watch")):
            for flags in ([], ["--purpose", "official"]):
                args = [*flags, "--ticks", "27000"]
                actual = subprocess.check_output([launcher, flag, *args], text=True, timeout=5,
                                                 env={"PATH": os.defpath}).splitlines()
                self.assertEqual(actual, ["../Crossing/" + file + ".py", *args])

    def test_long_resume_cannot_borrow_original_purpose(self):
        # A sealed-source double and two interrupted, inert cases exercise
        # re-admission, offline checks and loss of a completed case.
        flags = ["--purpose", "official"]
        resume = self.args + ["--resume"]
        self.interrupt = 2
        with patch.object(scenario, "release_source", return_value=nullcontext("a"*64)):
            with self.assertRaises(KeyboardInterrupt):
                batch.main(self.args + flags + ["--count", "2"])
        with self.assertRaisesRegex(ValueError, "purpose official"):
            batch.main(resume)
        with patch.object(scenario, "release_source", return_value=nullcontext("b"*64)), \
                self.assertRaisesRegex(ValueError, "original sealed"):
            batch.main(resume + flags)
        self.assertEqual(len(self.runs), 2)
        with patch.object(scenario, "release_source", return_value=nullcontext("a"*64)):
            self.assertEqual(batch.main(resume + flags), 0)
        self.assertEqual(batch.main(resume), 0)
        (self.root / "cases/000001/complete.json").unlink()
        with self.assertRaisesRegex(ValueError, "Missing completed"):
            batch.main(resume)
        self.assertEqual(len(self.runs), 3)

    def test_short_and_official_cases_reach_only_the_isolated_launcher(self):
        import verify
        with patch.dict(os.environ, MERIDIAN_OWNER=""), \
                patch.object(scenario, "release_source", side_effect=lambda purpose:
                             nullcontext("a"*64 if purpose == "official" else None)), \
                patch.object(runner.isolation, "main", side_effect=InterruptedError) as queued:
            for mode, command, flags in (
                ("diagnostics", runner.main, ["--", "--ticks", str(scenario.FOCUSED_TICKS)]),
                ("batch", batch.main, ["--count", "2", "--ticks", "90"]),
                ("batch", batch.main, ["--purpose", "official", "--count", "20", "--ticks", "126000"]),
                ("verify-diagnostics", verify.main, ["--purpose", "official"]),
            ):
                with self.subTest(mode=mode), self.assertRaises(InterruptedError):
                    command(self.args + flags, mode=mode)
                self.assertEqual(queued.call_args.args[0][:4], ["--resource", "measure", "--wait", "1800"])
        self.assertFalse(self.root.exists())

    def test_resume_preserves_partial_and_refuses_worker_drift(self):
        self.interrupt = 2
        with self.assertRaises(KeyboardInterrupt):
            batch.main(self.args + ["--count", "2", "--ticks", "90"])
        self.assertEqual(runner.read(self.root / "progress.json")["completed"], 1)
        resume = self.args + ["--resume"]
        self.assertEqual(batch.main(resume), 0)
        self.assertEqual([str(p.relative_to(self.root)) for p in self.runs],
                         ["cases/000001/001", "cases/000002/001", "cases/000002/002"])
        self.assertTrue((self.runs[1] / "manifest.json").exists())
        self.assertFalse((self.runs[1] / "report.json").exists())
        self.worker.with_suffix(".dll").write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "Worker changed"):
            batch.main(resume)

    def test_replay_failure_deduplication_and_retention(self):
        key = "cases/000001/001"
        self.analyze.return_value = [dict(case=key, signature=s) for s in ("a", "b")]
        self.interrupt = 3
        with self.assertRaises(KeyboardInterrupt):
            batch.main(self.args + ["--count", "2", "--ticks", "90", "--keep", "compact"])
        self.tick += 1
        self.assertEqual(batch.main(self.args + ["--resume"]), 1)
        self.assertEqual(runner.read(self.root / "replays.json"), {key: "replays/000001/002"})
        self.assertFalse(runner.read(self.runs[-1] / "report.json")["reproduced"])
        self.assertTrue((self.runs[0] / "checkpoints.jsonl").exists())
        with gzip.open(self.runs[1] / "checkpoints.jsonl.gz") as archive:
            self.assertEqual(archive.read(), b"{}\n" * 1024)
        self.assertEqual(batch.main(self.args + ["--resume"]), 1)
        self.assertEqual(len(self.runs), 4)

    def test_spare_replays_check_distinct_population_examples(self):
        def analyze(root, completed, reference):
            first, second, third = [str(p.relative_to(root)) for p in completed]
            runner.save(root / "collection.json", dict(
                openingOutliers=[dict(case=second), dict(case=second)],
                paired=dict(alerts=[dict(case=first, cases=[first, third])])))
            return [dict(case=first)]

        self.analyze.side_effect = analyze
        self.assertEqual(batch.main(self.args + ["--count", "3", "--ticks", "90"]), 0)
        self.assertEqual(len(self.runs), 6)
        self.assertEqual(len(runner.read(self.root / "replays.json")), 3)
        self.assertEqual(batch.main(self.args + ["--resume"]), 0)
        self.assertEqual(len(self.runs), 6)

    def test_incident_is_not_compacted(self):
        self.status = "incident"
        batch.main(self.args + ["--count", "1", "--ticks", "90", "--keep", "compact"])
        self.assertTrue((self.runs[0] / "checkpoints.jsonl").exists())


if __name__ == "__main__":
    unittest.main()
