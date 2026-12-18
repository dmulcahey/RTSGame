"""Batch planner, checkpoint and replay tests through the real runner manifest path."""
import gzip
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import batch
import runner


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

    def test_resume_preserves_partial_and_refuses_worker_drift(self):
        self.interrupt = 2
        with self.assertRaises(KeyboardInterrupt):
            batch.main(self.args + ["--count", "2"])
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
            batch.main(self.args + ["--count", "2", "--keep", "compact"])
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
        self.assertEqual(batch.main(self.args + ["--count", "3"]), 0)
        self.assertEqual(len(self.runs), 6)
        self.assertEqual(len(runner.read(self.root / "replays.json")), 3)
        self.assertEqual(batch.main(self.args + ["--resume"]), 0)
        self.assertEqual(len(self.runs), 6)

    def test_incident_is_not_compacted(self):
        self.status = "incident"
        batch.main(self.args + ["--count", "1", "--keep", "compact"])
        self.assertTrue((self.runs[0] / "checkpoints.jsonl").exists())


if __name__ == "__main__":
    unittest.main()
