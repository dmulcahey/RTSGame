"""Fabricated controls for the offscreen analyzer. These are not game measurements."""
import tempfile
import unittest
from pathlib import Path

import watch


class WatchTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.folder = Path(temp.name)
        (self.folder / "memory.csv").write_text(
            "cycle,stage,tick,allocated,reserved,monoUsed,collections\n" +
            "".join(f"{c},{stage},{tick},{100+c},200,{50 if stage == 'active' else 10},0\n"
                    for c in range(4) for stage, tick in (("open", 1), ("active", 60), ("idle", 0))))
        self.frames = self.folder / "frames.csv"
        self.frames.write_text(
            "cycle,pollFrame,tick,wallSeconds,rendered,stamp,cpuMs,mainMs,renderMs,gpuMs,collections\n" +
            "".join(f"{c},{n},{n+1},{n/30},{n},{100*c+n},11,5,4,{7 if n == 12 else 0},0\n"
                    for c in range(4) for n in range(59)))

    def test_incomplete_gpu_coverage_and_transient_memory(self):
        result = watch.analyze(self.folder, 3, 60)
        self.assertTrue(result["memory"]["allocated"]["persistentRise"])
        self.assertFalse(result["memory"]["monoUsed"]["persistentRise"])
        self.assertEqual(3, len(result["cycles"]))
        for cycle in result["cycles"]:
            self.assertEqual(11, cycle["native"]["cpuMs"]["timing"]["median"])
            self.assertEqual(1, cycle["native"]["gpuMs"]["valid"])
            self.assertIsNone(cycle["native"]["gpuMs"]["timing"])
            self.assertAlmostEqual(30, cycle["simulationTicksPerSecond"])

    def test_no_camera(self):
        rows = self.frames.read_text().splitlines()
        self.frames.write_text(rows[0] + "\n" + "".join(
            ",".join(row.split(",")[:4] + ["0"] + row.split(",")[5:]) + "\n" for row in rows[1:]))
        with self.assertRaisesRegex(ValueError, "Offscreen camera missing"):
            watch.analyze(self.folder, 3, 60)

    def test_missing_cycle(self):
        with self.assertRaisesRegex(ValueError, "Incomplete match lifecycle"):
            watch.analyze(self.folder, 4, 60)


if __name__ == "__main__":
    unittest.main()
