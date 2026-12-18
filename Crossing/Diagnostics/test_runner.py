"""Watchdog controls using an owned fixture process, independent of game logic."""
import sys
import tempfile
import unittest
from pathlib import Path

import runner


WORKER = """
import json, os, sys, time
from pathlib import Path

assert os.getsid(0) == os.getpid()
out = Path(sys.argv[2])
mode = sys.argv[3]
def send(name, record):
    temp = out / 'next'
    temp.write_text(json.dumps(record))
    temp.replace(out / (name + '.json'))

if mode == 'startup':
    time.sleep(30)
send('heartbeat', dict(tick=15, phase='attack'))
if mode == 'freeze':
    for _ in range(200):
        send('heartbeat', dict(tick=15, phase='attack'))
        time.sleep(.01)
if mode == 'bad-case':
    sys.exit(3)
if mode == 'crash':
    print('x' * 150000, 'failure')
    sys.exit(23)
if mode == 'missing':
    sys.exit(0)
if mode == 'stale':
    send('audit', dict(tick=12,leadCount=0))
if mode == 'audited':
    send('audit', dict(tick=30,leadCount=3))
if mode == 'regression':
    send('result', dict(status='passed', kind='ok', tick=0))
    sys.exit(0)
incident = mode == 'blocked'
send('result', dict(status='incident' if incident else 'passed',
                    kind='blocked' if incident else 'ok', tick=30, stateHash='123', winner=-1, detail='fixture'))
sys.exit(2 if incident else 0)
"""


class WatchdogTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.exe = self.root / "worker"
        self.exe.write_text(f"#!{sys.executable}\n" + WORKER)
        self.exe.chmod(0o700)

    def run_case(self, name, *args, code=0):
        out = self.root / name
        self.assertEqual(runner.main(["--worker", str(self.exe), "--out", str(out), *args]), code)
        return runner.read(out / "report.json")

    def test_startup_and_freeze(self):
        for mode, kind in (("startup", "startup-timeout"), ("freeze", "no-progress")):
            result = self.run_case(mode, "--timeout", ".5", "--", mode, code=2)
            self.assertEqual(result["kind"], kind)
        self.assertEqual((result["tick"], result["phase"]), (15, "attack"))
        retry = self.run_case("again", "--replay", str(self.root / "freeze"))
        self.assertTrue(retry["reproduced"])

    def test_crash_then_recovery(self):
        result = self.run_case("crash", "--", "crash", code=2)
        self.assertEqual(result["exitCode"], 23)
        log = (self.root / "crash" / "worker.log").read_bytes()
        self.assertLessEqual(len(log), 65536)
        self.assertTrue(log.endswith(b"failure\n"))
        self.assertEqual(self.run_case("good", "--", "hold")["status"], "passed")

    def test_replay_and_mismatch(self):
        self.run_case("first", "--", "blocked", code=2)
        first = self.root / "first"
        self.assertTrue(self.run_case("second", "--replay", str(first))["reproduced"])
        report = runner.read(first / "report.json")
        runner.save(first / "report.json", dict(report, stateHash='124'))
        self.assertFalse(self.run_case("third", "--replay", str(first), code=1)["reproduced"])
        self.exe.with_suffix(".dll").write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "Worker changed"):
            self.run_case("fourth", "--replay", str(first))

    def test_audit_replay(self):
        first = self.run_case("audited", "--", "audited")
        self.assertEqual(first["leadCount"], 3)
        original = self.root / "audited"
        runner.save(original / "report.json", dict(first, auditHash="wrong"))
        self.assertFalse(self.run_case("retry", "--replay", str(original), code=1)["reproduced"])
        self.assertEqual(self.run_case("stale", "--", "stale", code=1)["status"], "invalid")

    def test_corrupt_and_incomplete(self):
        for mode in ("missing", "regression", "bad-case"):
            self.assertEqual(self.run_case(mode, "--", mode, code=1)["status"], "invalid")
        cut = self.run_case("cut", "--limit", ".2", "--", "startup", code=1)
        self.assertEqual(cut["status"], "incomplete")


if __name__ == "__main__":
    unittest.main()
