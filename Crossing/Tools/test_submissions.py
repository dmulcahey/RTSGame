"""Exercise bounded submissions without taking a live machine reservation."""
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "benchmark"))
import submissions


def simultaneous(item):
    root, name, other = item
    os.environ["CROSSING_TEST_SUBMISSION"] = name
    (root / name).touch()
    deadline = time.monotonic() + 10
    while not (root / other).exists():
        if time.monotonic() > deadline:
            raise RuntimeError("Independent calls did not overlap")
        time.sleep(.01)
    return os.getpid(), os.environ["CROSSING_TEST_SUBMISSION"]


def wait_for_cancel(path):
    path.touch()
    time.sleep(30)


def nested(path):
    return list(submissions.completed(wait_for_cancel, [path], 2))


def chain(item):
    root, name = item
    if name == 'slow':
        deadline = time.monotonic() + 10
        while not (root / 'child').exists():
            if time.monotonic() > deadline:
                raise RuntimeError('A slow peer blocked a newly eligible call')
            time.sleep(.01)
    (root / name).touch()
    return name


class Submissions(unittest.TestCase):
    def test_process_boundaries_and_indices(self):
        with tempfile.TemporaryDirectory() as tmp:
            before = os.getenv("CROSSING_TEST_SUBMISSION")
            pairs = [(Path(tmp), "a", "b"), (Path(tmp), "b", "a")]
            actual = sorted(submissions.completed(simultaneous, pairs, 2))
            self.assertEqual([(i, label) for i, (_, label) in actual], [(0, "a"), (1, "b")])
            self.assertEqual(len({os.getpid(), *(pid for _, (pid, _) in actual)}), 3)
            self.assertEqual(os.getenv("CROSSING_TEST_SUBMISSION"), before)

    def test_empty_serial_and_error(self):
        self.assertEqual(list(submissions.completed(int, [], 2)), [])
        self.assertEqual(list(submissions.completed(int, ["4", "5"], 1)), [(0, 4), (1, 5)])
        with self.assertRaises(ValueError):
            list(submissions.completed(int, ["4", "invalid"], 2))
        for invalid in ("0", "-1", "a"):
            with self.assertRaises(ValueError):
                submissions.jobs(invalid)

    def test_replenish_after_temporarily_empty_queue(self):
        for width in (2, 4):
            with self.subTest(width=width), tempfile.TemporaryDirectory() as tmp:
                ready = [(Path(tmp), name) for name in ('slow', 'parent')]
                results = []
                for index, result in submissions.completed(chain, lambda: ready.pop(0) if ready else None, width):
                    results.append((index, result))
                    if result == 'parent':
                        ready.append((Path(tmp), 'child'))
                self.assertEqual(results[0], (1, 'parent'))
                self.assertEqual(sorted(results), [(0, 'slow'), (1, 'parent'), (2, 'child')])

    def test_serial_callback_and_static_none(self):
        ready = [0]
        results = []
        for index, result in submissions.completed(int, lambda: ready.pop() if ready else None, 1):
            results.append((index, result))
            if not index:
                ready.append(1)
        self.assertEqual(results, [(0, 0), (1, 1)])
        self.assertEqual(list(submissions.completed(str, [None], 1)), [(0, 'None')])

    def test_nested_interruption_closes_all_worker_pipes(self):
        with tempfile.TemporaryDirectory() as tmp:
            ready = Path(tmp) / "started"
            script = ("import test_submissions as t,sys;"
                      "list(t.submissions.completed(t.nested,[t.Path(sys.argv[1])],2))")
            with submissions.isolation.process([sys.executable, "-B", "-c", script, str(ready)],
                                                cwd=Path(__file__).parent, stderr=subprocess.PIPE) as child:
                deadline = time.monotonic() + 10
                while not ready.exists() and child.poll() is None and time.monotonic() < deadline:
                    time.sleep(.02)
                self.assertTrue(ready.is_file())
                child.terminate()
                # The pipe cannot reach EOF while a stranded worker holds it.
                _, err = child.communicate(timeout=15)
                self.assertEqual(child.returncode, 143, err)
                self.assertNotIn(b"Traceback", err)

    def test_limits(self):
        profile = {"hardware": {"cpu_count": 16, "memory_mib": 32768},
                   "resources": {"managed": {"limit": 5}}}
        with patch.dict(os.environ, CROSSING_MAX_JOBS="6"), \
             patch.object(submissions.isolation, "_inherited", return_value=None), \
             patch.object(submissions.isolation, "load_profile", return_value=profile):
            self.assertEqual(submissions.width(None, "managed", "managed"), 5)
            self.assertEqual(submissions.width(1, "managed"), 1)
            self.assertEqual(submissions.width(9, "managed"), 5)
            with patch.dict(os.environ, CROSSING_MAX_JOBS="1"):
                self.assertEqual(submissions.width(3, "managed"), 1)
                self.assertEqual(submissions.width(None, "managed"), 1)
        for owner in ("managed", "measure", "calibration"):
            with self.subTest(owner=owner), patch.dict(os.environ, CROSSING_MAX_JOBS="4"), \
                 patch.object(submissions.isolation, "_inherited", return_value=True), \
                 patch.object(submissions.isolation, "load_profile", return_value=profile), \
                 patch.object(submissions.isolation, "_authenticate", return_value={"resource": owner}):
                self.assertEqual(submissions.width(3, "managed"), 3 if owner == "calibration" else 1)

    def test_wide_calibrated_submission_is_bounded_by_host_and_parent(self):
        large = {"cpu_count": 18, "memory_mib": 49152}
        small = {"cpu_count": 8, "memory_mib": 16384}
        with patch.dict(os.environ, clear=True), \
             patch.object(submissions.isolation, "_inherited", return_value=None), \
             patch.object(submissions.isolation, "load_profile") as load:
            self.assertEqual(submissions.jobs("25"), 25)
            load.return_value = {"hardware": large, "resources": {"light": {"limit": 25}}}
            self.assertEqual(submissions.width(1000, "light"), 25)
            load.return_value = {"hardware": large, "resources": {}}
            self.assertEqual(submissions.limit(55, host=large), 54)
            self.assertEqual(submissions.width(1000, "light"), 54)
            self.assertGreater(submissions.width(1000, "native"), 3)
            self.assertGreater(submissions.width(1000, "managed"), 4)
            self.assertEqual(submissions.width(1000, "light", "native", "managed"), 54)
            self.assertEqual(submissions.width(1000, "editor"), 2)
            self.assertEqual(submissions.width(1000, "gpu"), 1)
            load.return_value = {"hardware": small, "resources": {"light": {"limit": 12},
                                                                  "managed": {"limit": 4}}}
            self.assertEqual(submissions.width(1000, "light", "managed"), 16)
            with patch.dict(os.environ, CROSSING_MAX_JOBS="20"):
                load.return_value = {"hardware": large, "resources": {"light": {"limit": 25}}}
                self.assertEqual(submissions.width(1000, "light"), 20)

    def test_fractional_cpu_charge_preserves_exact_slot_boundary(self):
        isolation = submissions.isolation
        cost = isolation._cost("light", None)
        for cpus, ceiling in ((12, 36), (41, 123)):
            host = {"cpu_count": cpus, "memory_mib": 65536}
            profile = {"hardware": host, "resources": {}}
            with self.subTest(cpus=cpus), patch.dict(os.environ, clear=True), \
                 patch.object(isolation, "_inherited", return_value=None), \
                 patch.object(isolation, "load_profile", return_value=profile):
                self.assertEqual(submissions.width(None, "light"), ceiling)
                self.assertEqual(isolation.require_capacity("light", ceiling, 1, host), ceiling)
                with self.assertRaisesRegex(ValueError, f"maximum {ceiling}"):
                    isolation.require_capacity("light", ceiling + 1, 1, host)
                active = [{"cost": cost}] * (ceiling - 1)
                self.assertTrue(isolation._fit(active, [], cost, host, reduction=0))
                self.assertFalse(isolation._fit(active, [{"cost": cost}], cost, host, reduction=0))


if __name__ == "__main__":
    unittest.main()
