"""Exercise the real Atlas routes without a project build or production npm jobs."""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


# Exercise the real shell, lease acquisition and survey policy under a single
# light test job. These are routing probes, never timings. Only this disposable
# project gets a private scheduler and synthetic sensors. Keep process ancestry
# real so a broken handoff fails before the probe. Recheck on launcher changes.
FIXTURE = """\
import os, sys
from pathlib import Path
sys.path.insert(0, {tools!r})
from test_workspace import Isolation, isolation, ws
isolation.LOCK = Path(__file__).with_name('fixture.lock')
ws.ROOT = isolation.ROOT = isolation.LOCK.parent.parent.resolve()
isolation.hardware = lambda: Isolation.host
isolation.sample = lambda previous: Isolation.quiet.copy()
real = isolation.subprocess.check_output
def survey(args, **kwargs):
    if args == ['/bin/ps', '-axo', 'pid=,ppid=,comm=']:
        return '15 1 /apps/EpicGamesLauncher' if os.getenv('FIXTURE_EPIC') else ''
    if args == ['/bin/ps', '-axo', 'comm=']:
        return '/apps/EpicGamesLauncher' if os.getenv('FIXTURE_EPIC') else ''
    if args == ['/usr/sbin/iostat', '-C', '-w', '1', '-c', '3']:
        return '100 0 0 0\\n100 0 0 0'
    return real(args, **kwargs)
isolation.subprocess.check_output = survey
sys.exit(isolation.main(sys.argv[1:]))
"""


class AtlasRoute(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="Atlas routing ")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        bench = self.root / "benchmark"
        bench.mkdir()
        self.wrapper = bench / "run-comparison.sh"
        self.lock = bench / "isolation.py"
        shutil.copy2(Path(__file__).resolve().parents[3] / "benchmark" / self.wrapper.name, self.wrapper)
        self.lock.write_text(FIXTURE.format(tools=str(Path(__file__).resolve().parents[1])))
        tools = self.root / "Crossing/Tools"
        (tools / "dependencies").mkdir(parents=True)
        for name in ("python.sh", "dependencies/requirements.txt"):
            shutil.copy2(Path(__file__).resolve().parents[1] / name, tools / name)
        self.project = self.root / "test_lane-1/Crossing"
        self.project.mkdir(parents=True)
        self.npm = self.root / "npm"
        self.npm.write_text('#!/bin/bash\necho "unexpected npm $*" >&2\nexit 81\n')
        self.npm.chmod(0o700)
        self.env = dict(os.environ, PATH=str(self.root) + os.pathsep + os.environ["PATH"],
                        CROSSING_WORKSPACE_HOME=str(self.root / "registry"))
        for key in ("MERIDIAN_OWNER", "MERIDIAN_TICKET", "MERIDIAN_JOB_WORKERS", "MERIDIAN_WORKLOAD_PID", "FIXTURE_EPIC"):
            self.env.pop(key, None)

    def invoke(self, *args, status=0, epic=True):
        env = dict(self.env, FIXTURE_EPIC="1" if epic else "")
        p = subprocess.run([self.wrapper, *args], cwd=self.root, env=env,
                           capture_output=True, text=True)
        self.assertEqual(p.returncode, status, p.stdout + p.stderr)
        self.assertNotIn("unexpected npm", p.stderr)
        return p.stdout

    def test_routes(self):
        probe = """import os, subprocess, sys
from pathlib import Path
assert Path.cwd() == Path(sys.argv[1])
assert sys.argv[4:] == ["one argument", "", "--flag", "$(echo bad)", "*"]
subprocess.run([sys.executable, "-B", sys.argv[2], "owned", sys.argv[3],
                "--project", Path.cwd().parent], check=True)
print("probe reached", flush=True)
sys.exit(17)
"""
        for packaged in (False, True):
            if packaged:
                (self.wrapper.parent / "package.json").write_text("{}")
            for mode in ("run", "measure"):
                with self.subTest(packaged=packaged, mode=mode):
                    output = self.invoke("--mesh", "test_lane-1", mode, sys.executable, "-B",
                                         "-c", probe, self.project, self.lock,
                                         "measure" if mode == "measure" else "blender",
                                         "one argument", "", "--flag", "$(echo bad)", "*",
                                         status=17, epic=mode == "run")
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

    def test_launcher_blocks_measurement_before_probe(self):
        self.env["FIXTURE_EPIC"] = "1"
        p = subprocess.run([self.wrapper, "--mesh", "test_lane-1", "measure", self.npm],
                           cwd=self.root, env=self.env, capture_output=True, text=True)
        self.assertEqual(p.returncode, 1, p.stdout + p.stderr)
        self.assertIn("start-mesh-preview blocked by EpicGamesLauncher", p.stderr)
        self.assertNotIn("unexpected npm", p.stderr)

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
