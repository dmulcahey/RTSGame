"""Exercise the real Atlas routes without a project build or production npm jobs."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


class AtlasRoute(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="Atlas routing ")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        bench = self.root / "benchmark"
        bench.mkdir()
        self.wrapper = bench / "run-comparison.sh"
        self.lock = bench / "isolation.py"
        for path in (self.wrapper, self.lock, bench / "isolation_sensors.py"):
            shutil.copy2(Path(__file__).resolve().parents[3] / "benchmark" / path.name, path)
        tools = self.root / "Crossing/Tools"
        (tools / "dependencies").mkdir(parents=True)
        for name in ("python.sh", "dependencies/requirements.txt"):
            shutil.copy2(Path(__file__).resolve().parents[1] / name, tools / name)
        self.project = self.root / "test_lane-1/Crossing"
        self.project.mkdir(parents=True)
        self.npm = self.root / "npm"
        self.npm.write_text('#!/bin/bash\necho "unexpected npm $*" >&2\nexit 81\n')
        self.npm.chmod(0o700)
        self.env = dict(os.environ, PATH=str(self.root) + os.pathsep + os.environ["PATH"])

    def invoke(self, *args, status=0):
        p = subprocess.run([self.wrapper, *args], cwd=self.root, env=self.env,
                           capture_output=True, text=True)
        self.assertEqual(p.returncode, status, p.stdout + p.stderr)
        self.assertNotIn("unexpected npm", p.stderr)
        return p.stdout

    def test_routes(self):
        probe = """import os, subprocess, sys
from pathlib import Path
assert Path.cwd() == Path(sys.argv[1])
assert sys.argv[3:] == ["one argument", "", "--flag", "$(echo bad)", "*"]
subprocess.run([sys.executable, "-B", sys.argv[2], "owned"], check=True)
print("probe reached", flush=True)
sys.exit(17)
"""
        for packaged in (False, True):
            if packaged:
                (self.wrapper.parent / "package.json").write_text("{}")
            for mode in ("run", "measure"):
                with self.subTest(packaged=packaged, mode=mode):
                    output = self.invoke("--mesh", "test_lane-1", mode, sys.executable, "-B",
                                         "-c", probe, self.project, self.lock, "one argument",
                                         "", "--flag", "$(echo bad)", "*", status=17)
                    self.assertEqual(output.count("probe reached"), 1)
                    if mode == "measure":
                        self.assertLess(output.index("before-offscreen"), output.index("probe reached"))
                        self.assertLess(output.index("probe reached"), output.index("after-offscreen"))
                    else:
                        self.assertNotIn("offscreen", output)
            self.invoke("--mesh", "test_lane-1", "run", "/usr/bin/true")

    def test_typed_routes(self):
        for name in ("gpu", "player", "blender"):
            args = ("--mesh", "test_lane-1", "run", "--resource", name)
            output = self.invoke(*args, sys.executable, "-c", "print('ok')")
            self.assertEqual(output.strip(), "ok")
        for name in ("", "measure", "unknown"):
            self.invoke("--mesh", "test_lane-1", "run", "--resource", name, self.npm, status=2)

    def test_reject_before_fallback(self):
        (self.wrapper.parent / "package.json").write_text("{}")
        (self.root / "link").symlink_to(self.project.parent)
        (self.root / "alias").mkdir()
        (self.root / "alias/Crossing").symlink_to(self.project)
        for slot in ("", "..", "./test_lane-1", "bad slot", "missing", "link", "alias"):
            self.invoke("--mesh", slot, "run", self.npm, status=2)
        self.invoke("--mesh", "test_lane-1", "build", self.npm, status=2)
        self.invoke("--mesh", "test_lane-1", "measure", status=2)
        self.invoke("--typo", status=2)


if __name__ == "__main__":
    unittest.main()
