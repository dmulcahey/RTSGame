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
        for invalid in ("0", "-1", "a", "9999"):
            with self.assertRaises(ValueError):
                submissions.jobs(invalid)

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
        profile = {"resources": {"managed": {"limit": 5}}}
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


if __name__ == "__main__":
    unittest.main()
