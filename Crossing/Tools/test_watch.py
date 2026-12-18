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

    def test_cpu_hitches_and_missing_samples(self):
        summary = watch.hitches([(1, 12), (2, 47), (3, 0), (4, 59), (5, 38)])
        self.assertEqual(summary, dict(over33ms=3, longestRun=2, peak=dict(stamp=4, cpuMs=59)))

    def test_transition_is_reported_separately(self):
        self.frames.write_text(self.frames.read_text().replace(",104,11,5,", ",104,233,5,"))
        cycle = watch.analyze(self.folder, 3, 60)["cycles"][0]
        self.assertEqual(cycle["transitionCpuHitches"]["peak"]["cpuMs"], 233)
        self.assertEqual(cycle["cpuHitches"]["over33ms"], 0)

    def samples(self, changes):
        data = self.frames.read_text()
        for original, (stamp, ms) in changes.items():
            data = data.replace(f",{original},11,5,", f",{stamp},{ms},5,")
        self.frames.write_text(data)
        return watch.analyze(self.folder, 3, 60)["cycles"]

    def test_transition_owns_delayed_sample(self):
        cycles = self.samples({107: (107, 85), 108: (107, 85), 200: (107, 85)})
        first = cycles[0]
        self.assertEqual(first["transitionCpuHitches"]["over33ms"], 1)
        self.assertEqual(first["cpuHitches"]["over33ms"], 0)
        for metric in ("cpuMs", "mainMs", "renderMs"):
            self.assertEqual(first["native"][metric]["valid"], 50)
        self.assertIsNone(cycles[1]["transitionCpuHitches"])

    def test_transition_gaps_are_not_consecutive(self):
        for invalid in ((0, 55), (102, 55), (103, 0), (103, "inf"), (58, 55)):
            with self.subTest(invalid=invalid):
                original = self.frames.read_text()
                cycle = self.samples({102: (102, 55), 103: invalid, 104: (104, 56)})[0]
                self.frames.write_text(original)
                self.assertIsNone(cycle["transitionCpuHitches"])
                self.assertEqual(cycle["transitionCpuCoverage"], dict(valid=7, eligiblePolls=8))

    def test_steady_duplicates_break_streaks(self):
        cycle = self.samples({110: (110, 35), 111: (110, 35), 112: (112, 46)})[0]
        self.assertEqual(cycle["cpuHitches"]["over33ms"], 2)
        self.assertEqual(cycle["cpuHitches"]["longestRun"], 1)
        self.assertEqual(cycle["cpuHitches"]["peak"]["stamp"], 112)

    def test_dropped_poll_cannot_bridge_hitches(self):
        rows = self.frames.read_text().splitlines()
        self.frames.write_text("\n".join(row for row in rows if not row.startswith("1,11,")))
        with self.assertRaisesRegex(ValueError, "Missing or reordered poll"):
            watch.analyze(self.folder, 3, 60)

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
