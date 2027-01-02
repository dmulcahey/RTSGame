"""Watchdog controls using an owned fixture process, independent of game logic."""
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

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

if mode == '--ticks':
    # Second run requires an explicit inherited identity. A poisoned parent
    # environment must never set it on the fresh control.
    key = os.environ.get('CROSSING_PROBE_ORIGIN')
    if '--speed' in sys.argv and sys.argv[sys.argv.index('--speed')+1] == "10":
        assert key == 'A'*64
    else:
        assert key in (None, 'A'*64)
    send('opening', dict(key=key or 'A'*64))
if mode == '--route':
    route, flag, seat = sys.argv[4:]
    assert route in ('detour', 'blocked') and flag == '--seat' and seat in ('0', '1')
    key = os.environ.get('CROSSING_PROBE_ORIGIN')
    opening = ('C' if seat == '0' else 'D')*64
    assert key in (None, opening)
    send('route-observed', dict(route=route, seat=seat, origin=key))
    send('opening', dict(key=key or opening))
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
incident = mode == 'blocked' or (mode == '--route' and route == 'blocked')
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

    def observe_samples(self, counters, heartbeats, verification=None, *, controls=False):
        # 25 ms polls, no real sleeps. The worker can complete multiple ticks
        # before the next heartbeat, or be caught creating the shared file.
        samples = iter(zip(counters, heartbeats, verification or [None] * len(counters), strict=True))
        def poll():
            value, beat, replay = next(samples)
            counter = self.root / "progress.bin"
            if value is not None:
                counter.write_bytes(value if isinstance(value, bytes) else value.to_bytes(4, sys.byteorder))
            if beat is not None:
                runner.save(self.root / "heartbeat.json", beat if isinstance(beat, dict) else dict(tick=beat, phase="step"))
            if replay is not None:
                runner.save(self.root / "verification.json", replay)
            return 23 if value == 30 else None

        report = {}
        with patch.object(runner.time, "sleep"), patch.object(
                runner.time, "monotonic", side_effect=[0] + [i / 40 for i in range(len(counters))]):
            runner.observe(Mock(poll=poll), self.root, .1, 1, report, controls=controls)
        return report

    def test_batch_controls_advance_only_on_completion(self):
        import scenario
        inputs = runner.control_inputs()
        self.assertTrue(any(key.endswith("/original.rcm") for key in inputs))
        with patch.object(scenario, "situation_catalogue", return_value={}):
            with self.assertRaisesRegex(ValueError, "TerminalVolley"):
                runner.control_inputs()
        with patch.object(scenario, "situation_catalogue", return_value=scenario.situation_catalogue()), \
                patch.object(scenario, "PROJECT", self.root):
            with self.assertRaisesRegex(ValueError, "Missing or linked case directory"):
                runner.control_inputs()
        def beats(values):
            return [dict(tick=0, phase=str(i), completed=v, stepped=0) for i, v in enumerate(values)]

        trace = beats([0, 0, 0, 1, 1, 1, 1, 1, 1])
        report = self.observe_samples([None]*len(trace), trace, controls=True)
        self.assertEqual((report["kind"], report["tick"], report["completedControls"]), ("no-progress", 0, 1))
        self.assertGreater(report["seconds"], .1)
        ordinary = self.observe_samples([None]*len(trace), trace)
        self.assertEqual((ordinary["kind"], ordinary["seconds"]), ("no-progress", .1))
        # Multiple real steps can finish while the same check remains open.
        streamed = [dict(tick=0, phase="WatchParity", completed=12, stepped=n)
                    for n in (0, 1, 2, 2, 3, 3, 3, 3, 3, 3)]
        held = self.observe_samples([None]*len(streamed), streamed, controls=True)
        self.assertEqual((held["kind"], held["tick"], held["controlSteps"]), ("no-progress", 0, 3))
        self.assertEqual(held["lastAdvanceSeconds"], .1)
        self.assertGreaterEqual(held["seconds"] - held["lastAdvanceSeconds"], .1)
        for field in ("completed", "stepped"):
            for invalid in (False, None, 0):
                bad = [dict(row) for row in streamed[1:3]]
                bad[1][field] = invalid
                with self.assertRaisesRegex(ValueError, "control progress"):
                    self.observe_samples([None]*2, bad, controls=True)

    def test_progress_between_heartbeats(self):
        result = self.observe_samples([None, b"", 1, 2, 4, 5, 6, 30], [0, 0, 0, 0, 0, 1, 1, 1])
        self.assertEqual((result["kind"], result["tick"]), ("abnormal-exit", 30))

    def test_lagging_heartbeat_does_not_extend_stall(self):
        result = self.observe_samples([12] * 5, [0, 1, 2, 3, 4])
        self.assertEqual((result["kind"], result["tick"]), ("no-progress", 12))

    def test_replay_must_keep_advancing(self):
        # Six advancing polls outlast the original 100 ms deadline. Rewriting
        # the same replay position afterward must still produce a timeout.
        samples = [dict(tick=min(i, 6), end=12) for i in range(12)]
        result = self.observe_samples([12] * 12, [12] * 12, samples)
        self.assertEqual((result["kind"], result["tick"]), ("no-progress", 12))
        self.assertGreaterEqual(result["seconds"], .25)
        self.assertEqual(result["lastAdvanceSeconds"], 0)

    def test_replay_cannot_regress_or_outlive_sealed_match(self):
        for through, end in [(4, 12), (13, 12), (6, 13), (6, 11)]:
            with self.assertRaisesRegex(ValueError, "replay progress"):
                self.observe_samples([12, 12], [12, 12], [dict(tick=5, end=12), dict(tick=through, end=end)])
        with self.assertRaisesRegex(ValueError, "replay progress"):
            self.observe_samples([12, 13], [12, 13], [dict(tick=5, end=12), dict(tick=6, end=13)])

    def test_damaged_counter(self):
        with self.assertRaisesRegex(ValueError, "Damaged"):
            self.observe_samples([12, b"x"], [0, 0])
        with self.assertRaisesRegex(ValueError, "Negative"):
            self.observe_samples([b"\xff" * 4], [0])

    def test_progress_regression(self):
        with self.assertRaisesRegex(ValueError, "regression"):
            self.observe_samples([12, 10], [0, 0])
        with self.assertRaisesRegex(ValueError, "regression"):
            self.observe_samples([12, 14], [9, 8])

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

    def test_matched_and_changed_private_origin(self):
        case = self.root / "fresh"
        with patch.dict(runner.os.environ, CROSSING_PROBE_ORIGIN="B"*64):
            self.run_case("fresh", "--", "--ticks", "30", "--speed", "1")
        self.run_case("other-speed", "--same-opening", str(case), "--", "--ticks", "30", "--speed", "10")
        self.assertTrue(self.run_case("exact", "--replay", str(case))["reproduced"])
        with self.assertRaisesRegex(ValueError, "Different comparison"):
            self.run_case("changed", "--same-opening", str(case), "--", "--ticks", "31", "--speed", "10")
        self.assertFalse((self.root / "changed").exists())
        for seat, original_route, opposite, key in (("0", "detour", "blocked", "C" * 64),
                                                   ("1", "blocked", "detour", "D" * 64)):
            original = f"route-{seat}"
            matched = f"matched-route-{seat}"
            self.run_case(original, "--", "--route", original_route, "--seat", seat,
                          code=2 if original_route == "blocked" else 0)
            self.assertEqual(runner.read(self.root / original / "route-observed.json"),
                             dict(route=original_route, seat=seat, origin=None))
            self.run_case(matched, "--same-opening", str(self.root / original),
                          "--", "--route", opposite, "--seat", seat, code=2 if opposite == "blocked" else 0)
            self.assertEqual(runner.read(self.root / matched / "route-observed.json"),
                             dict(route=opposite, seat=seat, origin=key))
            self.assertEqual(runner.read(self.root / matched / "manifest.json")["opening"], key)
            self.assertTrue(self.run_case(f"replayed-{matched}", "--replay", str(self.root / matched))["reproduced"])
        original = self.root / "route-0"
        for args in (("--route", "blocked", "--seat", "1"),
                     ("--route", "blocked", "--seat", "2"),
                     ("--route", "blocked", "--seat", "0", "--speed", "10"),
                     ("--route", "detour", "--seat", "0", "--speed", "10"),
                     ("--seat", "0", "--route", "blocked"),
                     ("--route", "other", "--seat", "0")):
            with self.subTest(args=args), patch.object(runner, "owned", wraps=runner.owned) as launch:
                with self.assertRaisesRegex(ValueError, "Different comparison"):
                    self.run_case("refused-route", "--same-opening", str(original), "--", *args)
                launch.assert_not_called()
                self.assertFalse((self.root / "refused-route").exists())
        for key in ("A"*63, "../linked", "B"*64):
            runner.save(case / "opening.json", dict(key=key))
            with self.assertRaisesRegex(ValueError, "private opening"):
                self.run_case("forged", "--replay", str(case))
        (case / "opening.json").unlink()
        with self.assertRaisesRegex(ValueError, "Missing private opening"):
            self.run_case("missing", "--replay", str(case))
        self.assertFalse((self.root / "forged").exists())

    def test_audit_replay(self):
        first = self.run_case("audited", "--", "audited")
        self.assertEqual(first["leadCount"], 3)
        original = self.root / "audited"
        runner.save(original / "report.json", dict(first, auditHash="wrong"))
        self.assertFalse(self.run_case("retry", "--replay", str(original), code=1)["reproduced"])
        self.assertEqual(self.run_case("stale", "--", "stale", code=1)["status"], "invalid")

    def test_refused_origin_preserves_the_primary_worker_failure(self):
        self.run_case("source", "--", "--ticks", "30", "--speed", "1")
        error = dict(status="invalid", kind="worker-error", exitCode=3)
        with patch.object(runner, "supervise", return_value=error):
            report = self.run_case("refused", "--replay", str(self.root / "source"), code=1)
        self.assertEqual(report["kind"], "worker-error")
        self.assertFalse(report["openingValidated"])
        self.assertFalse(report["reproduced"])

    def test_corrupt_and_incomplete(self):
        for mode in ("missing", "regression", "bad-case"):
            self.assertEqual(self.run_case(mode, "--", mode, code=1)["status"], "invalid")
        cut = self.run_case("cut", "--limit", ".2", "--", "startup", code=1)
        self.assertEqual(cut["status"], "incomplete")


if __name__ == "__main__":
    unittest.main()
