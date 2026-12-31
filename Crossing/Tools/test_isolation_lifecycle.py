"""Offline scheduler controls. Use private locks, fake sensors and disposable directories.

Run before workspace retirement tests. These checks use short child processes
and exercise actual queue/lock semantics. Revisit when scheduler admission,
guard inheritance or workspace attachment ownership changes.
"""
from contextlib import ExitStack, chdir, contextmanager, nullcontext, redirect_stderr
import errno
import fcntl
import io
import json
import os
from pathlib import Path
import pickle
import select
import signal
import subprocess
import sys
import tempfile
import threading
import time
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'benchmark'))
import isolation
import submissions
import test_workspace
import workspace
import workspace_lifecycle as lifecycle


def scheduler_clock():
    # Patching the shared time module also intercepts subprocess polling.
    return patch.object(isolation, 'time', SimpleNamespace(monotonic=time.monotonic, sleep=time.sleep, time_ns=time.time_ns))


def blocked_provider(request):
    """Use the real spawned check path with private locks and a simulated disk."""
    import checks
    dest, lock, disk = request
    check = checks.Check('Tools/test_scale.py', [], 'managed', dest/'worker.log', dest/'Crossing', 10, 0)
    with scheduler_clock(), patch.object(isolation, 'LOCK', lock), patch.object(workspace, 'ROOT', dest), \
            patch.object(lifecycle.shutil, 'disk_usage', return_value=disk), \
            patch.object(isolation.time, 'sleep', side_effect=AssertionError('retried zero wait')), \
            patch.object(checks.runner, 'command', side_effect=AssertionError('started a refused provider')):
        checks.execute(check)


class PlayerMemory(unittest.TestCase):
    """Offscreen player safety, independent of Unity or large allocations.

    Simulate the CPU and driver ledgers independently. Recheck the guard
    when player entry points, Darwin accounting or reservations change.
    Only tiny private children run, including one real emergency stop.
    """
    bundle = Path('/private/tmp/example.app/Contents/MacOS/The Crossing')
    healthy = dict(started=100, exited=0, pressure=1, available_pct=80,
                   resident=500, footprint=600)

    def test_guard_scope_and_admission(self):
        with patch.object(isolation, 'player_memory', return_value=self.healthy) as read, \
                patch.object(isolation, 'hardware', return_value={'memory_mib': 49152}):
            self.assertIsNone(isolation._player_limit(['other', self.bundle]))
            self.assertIsNone(isolation._player_limit([self.bundle.with_name('Unity')]))
            read.assert_not_called()
            for kind in ('-batchmode', '-screen-fullscreen'):
                self.assertEqual(isolation._player_limit([self.bundle, kind]),
                                 16_000_000_000)
            with patch.object(isolation.subprocess, 'Popen') as launch:
                read.return_value = dict(self.healthy, pressure=2)
                with self.assertRaisesRegex(RuntimeError, 'pressure before launch'):
                    isolation.command([self.bundle])
                read.side_effect = OSError('counter unavailable')
                with self.assertRaisesRegex(OSError, 'counter unavailable'):
                    isolation.command([self.bundle])
                launch.assert_not_called()

    def test_whole_game_budget_and_supervised_headroom(self):
        # Regression: exact bytes, reserved MiB and the two supervised
        # entry points diverged. Exercise all three without allocating GB.
        cap = 16_000_000_000
        host = dict(memory_mib=49152)
        desk = dict(resource='measure', active=True, pid=os.getpid())
        field = dict(resource='player', active=True, pid=os.getpid(),
                     landscape=True, cost=[1.5, 15259, 1])
        for resource in ('player', 'gpu'):
            self.assertEqual(isolation.COST[resource][1], 15259)
        with patch.object(isolation, 'hardware', return_value=host), \
                patch.object(isolation, 'player_memory', return_value=self.healthy):
            self.assertEqual(isolation._player_limit([self.bundle]), cap)
            self.assertEqual(isolation._exclusive_preview_limit(desk, cap), cap)
            self.assertEqual(isolation._landscape_limit(field), cap)
            for bad in (6 << 30, 9 << 30, cap-1, cap+1, 15259 << 20):
                with self.assertRaises(RuntimeError):
                    isolation._exclusive_preview_limit(desk, bad)
            for reserved in (6144, 9216, 15258, 15260):
                with self.assertRaises(RuntimeError):
                    isolation._landscape_limit(dict(field, cost=[1.5, reserved, 1]))
            # 48 GiB, less a rounded-up 15% host reserve and the entire
            # player allowance. The observed idle launcher case must fit.
            room = dict(degraded=False, pressure_level=1, used_mib=26520)
            self.assertFalse(isolation._player_room(room, host))
            for available in (None, 0, 12, 101):
                self.assertFalse(isolation._player_room(dict(room, memory_free_pct=available), host))
            room['memory_free_pct'] = 13
            self.assertTrue(isolation._player_room(room, host))
            self.assertTrue(isolation._player_room(dict(room, used_mib=23316), host))
            self.assertFalse(isolation._player_room(dict(room, used_mib=26521), host))
            self.assertFalse(isolation._player_room(dict(room, degraded=True), host))
            self.assertFalse(isolation._player_room(dict(room, pressure_level=2), host))
            with patch.dict(isolation.COST, player=(1.5, 2560, .125)):
                self.assertEqual(isolation._player_limit(['editor'],declared=True), 2560 << 20)
                with self.assertRaises(RuntimeError):
                    isolation._player_limit([self.bundle])

    def test_landscape_headroom_handoff(self):
        # A queue reading just 0.125 MiB inside budget once went stale
        # before launch. Exercise both sides without a lease or real child.
        host = test_workspace.Isolation.host
        room = dict(test_workspace.Isolation.quiet, used_mib=26519.875)
        busy = dict(room, used_mib=26520.125)
        job = dict(resource='player', pid=os.getpid(), active=False, limit=1,
                   landscape=True, cost=[1.5, 15259, 1])
        self.enterContext(patch.object(isolation, 'hardware', return_value=host))
        self.enterContext(patch.object(isolation.time, 'sleep', side_effect=AssertionError('slept')))
        with patch.object(isolation, '_observe', return_value=room), \
                patch.object(isolation, 'sample', side_effect=[busy, room]), \
                patch.object(isolation.fcntl, 'flock') as lock:
            state = dict(jobs=[job], sampled=1)
            self.assertEqual(isolation._admit(state, job, None, {}), 'landscape headroom')
            lock.assert_not_called()
            self.assertFalse(job['active'])
            self.assertIsNone(isolation._admit(state, job, None, {}))
            self.assertTrue(job['active'])

        class Spawn(Exception):
            pass

        def check(samples, *, launch=False, desk=False, owner=job):
            env = {'CROSSING_WATCH_LANDSCAPE':'1'}
            # The launch and any headroom retry each authenticate their lease.
            first = job
            if desk:
                first = dict(resource='measure', active=True, pid=os.getpid())
                env = {'CROSSING_WATCH_LIVE_DESK':'1'}
            with patch.object(isolation, 'player_memory', return_value=self.healthy), \
                    patch.object(isolation, '_inherited', return_value=True), \
                    patch.object(isolation, '_authenticate', side_effect=[first, owner]), \
                    patch.object(isolation, 'sample', side_effect=samples) as read, \
                    patch.object(isolation.subprocess, 'Popen', side_effect=Spawn) as start:
                with self.assertRaises(Spawn if launch else (RuntimeError, OSError)):
                    with isolation.process([self.bundle], env=env, memory_trace='unused'):
                        self.fail('unexpected launch')
                self.assertEqual(start.called, launch)
                self.assertEqual(read.call_count, len(samples))

        check([room], launch=True)
        check([busy, room], launch=True)
        check([busy, busy])
        check([busy], desk=True)
        check([busy], owner=dict(job, active=False))
        for fault in (dict(busy, degraded=True), dict(busy, pressure_level=2),
                      dict(busy, memory_free_pct=12), dict(busy, used_mib=float('nan')),
                      {}, OSError('counter unavailable')):
            check([fault])
            check([busy, fault])

    def test_actual_game_stop_on_either_ledger(self):
        # Only counters are simulated. Never allocate gigabytes in a safety test.
        self.enterContext(patch.object(isolation, '_authenticate', return_value=dict(
            active=True, resource='player', cost=[1.5, 15259, .125])))
        self.enterContext(patch.object(isolation, 'sample', return_value=test_workspace.Isolation.quiet))
        cap = 16_000_000_000
        for ledger in ('footprint', 'resident'):
            for value in (cap-1, cap):
                with self.subTest(ledger=ledger, value=value), \
                        patch.object(isolation, 'hardware', return_value=dict(memory_mib=49152)), \
                        patch.object(isolation, 'player_memory', return_value=dict(self.healthy, **{ledger:value})), \
                        redirect_stderr(io.StringIO()) as log:
                    argv = [sys.executable, '-IB', '-c', 'import time; time.sleep(.25)']
                    if value == cap:
                        with self.assertRaisesRegex(RuntimeError, 'Player memory stop'):
                            isolation.command(argv, timeout=3, declared_player=True)
                    else:
                        self.assertEqual(isolation.command(argv, timeout=3, declared_player=True).returncode, 0)
                    receipt = json.loads(log.getvalue().split(' ', 1)[1])
                    self.assertEqual(receipt['limit_bytes'], cap)
                    self.assertEqual(receipt['peak_'+ledger], value)
                    self.assertEqual('failure' in receipt, value == cap)

    def test_guard_stops_only_owned_child_and_rejects_missing_samples(self):
        for change in (dict(footprint=1024), dict(resident=1024), dict(pressure=2),
                       dict(available_pct=float('nan')), dict(available_pct=101),
                       dict(available_pct=isolation.MIN_AVAILABLE_PCT), OSError('missing sensor')):
            def read(pid):
                self.assertNotEqual(pid, os.getpid())
                if isinstance(change, Exception):
                    raise change
                return dict(self.healthy, **change)
            with self.subTest(change=change), patch.object(isolation, '_player_limit', return_value=1024), \
                    patch.object(isolation, 'player_memory', side_effect=read), \
                    redirect_stderr(io.StringIO()) as log:
                with self.assertRaisesRegex(RuntimeError, 'Player memory stop'):
                    with isolation.process([sys.executable, '-IB', '-c', 'import time; time.sleep(5)']) as child:
                        child.wait(timeout=2)
                self.assertEqual(child.returncode, -signal.SIGKILL)
                receipt = json.loads(log.getvalue().split(' ', 1)[1])
                self.assertIn('failure', receipt)
                if not isinstance(change, Exception):
                    self.assertEqual(receipt['high_water'][0][1:],
                                     [change.get('footprint', 600), change.get('resident', 500)])

    def test_live_child_cannot_disappear_from_accounting(self):
        for change, reason in ((dict(exited=123), 'reported exit'),
                               (dict(footprint=0, resident=0), 'empty memory ledgers')):
            with self.subTest(change=change), patch.object(isolation, '_player_limit', return_value=1024), \
                    patch.object(isolation, 'player_memory', return_value=dict(self.healthy, **change)), \
                    redirect_stderr(io.StringIO()) as log:
                with self.assertRaisesRegex(RuntimeError, reason):
                    with isolation.process([sys.executable, '-IB', '-c', 'import sys; sys.stdin.read()'],
                                           stdin=subprocess.PIPE) as child:
                        child.wait(timeout=2)
                self.assertEqual(child.returncode, -signal.SIGKILL)
                receipt = json.loads(log.getvalue().split(' ', 1)[1])
                self.assertEqual(receipt['coverage'], 'no-valid-samples')
                self.assertEqual(receipt['high_water'], [])

    def test_darwin_accounting_requires_reaped_success_and_prior_samples(self):
        # Force the interval between waitpid and publication of the status.
        # The observer must never take responsibility for a second reap.
        for prior, status in ((True, 0), (True, 7), (True, -signal.SIGKILL),
                              (True, None), (False, 0)):
            child = Mock(pid=123, returncode=None)
            child.poll.side_effect = lambda: child.returncode
            checked = threading.Event()

            def absent(pid, sig):
                self.assertEqual((pid, sig), (child.pid, 0))
                checked.set()
                raise ProcessLookupError(errno.ESRCH, 'already reaped')

            readings = [self.healthy] if prior else []
            readings.append(ProcessLookupError(errno.ESRCH, 'no accounting'))
            ok = prior and status == 0
            expected = nullcontext() if ok else self.assertRaisesRegex(RuntimeError, 'no accounting')
            with self.subTest(prior=prior, status=status), patch.object(sys, 'platform', 'darwin'), \
                    patch.object(isolation, 'player_memory', side_effect=readings), \
                    patch.object(os, 'kill', side_effect=absent), redirect_stderr(io.StringIO()) as log:
                with expected, isolation._player_guard(child, 1024):
                    self.assertTrue(checked.wait(2))
                    child.returncode = status
                receipt = json.loads(log.getvalue().split(' ', 1)[1])
                self.assertEqual(receipt['samples'], int(prior))
                self.assertEqual('failure' in receipt, not ok)
                child.wait.assert_not_called()
                child.kill.assert_not_called()

    def test_live_player_esrch_still_stops_the_owned_child(self):
        readings = [self.healthy, ProcessLookupError(errno.ESRCH, 'no accounting')]
        with patch.object(isolation, '_player_limit', return_value=1024), \
                patch.object(isolation, 'player_memory', side_effect=readings), \
                redirect_stderr(io.StringIO()) as log:
            with self.assertRaisesRegex(RuntimeError, 'no accounting'):
                with isolation.process([sys.executable, '-IB', '-c', 'import sys; sys.stdin.read()'],
                                       stdin=subprocess.PIPE) as child:
                    child.wait(timeout=2)
            self.assertEqual(child.returncode, -signal.SIGKILL)
            self.assertEqual(json.loads(log.getvalue().split(' ', 1)[1])['samples'], 1)

    def test_published_exit_does_not_hide_other_guard_failures(self):
        # A successful child status cannot validate an ambiguous absence,
        # identity change, high reading or pressure event already in hand.
        cap = isolation.PLAYER_STOP_BYTES
        first = dict(self.healthy, started=14)
        for final in (ProcessLookupError(errno.ESRCH, 'missing'), OSError(errno.EIO, 'unreadable'),
                      dict(started=13), dict(pressure=2), dict(footprint=cap),
                      dict(exited=15, resident=cap), dict(exited=15, footprint=cap),
                      dict(exited=15, started=13), dict(exited=15, started=0),
                      dict(exited=15, pressure=2), dict(started=13, resident=0, footprint=0)):
            child = Mock(pid=123, returncode=None)
            child.poll.side_effect = lambda: child.returncode
            child.wait.return_value = 0
            finished = threading.Event()

            def read(pid):
                if not sampled.is_set():
                    sampled.set()
                    return first
                child.returncode = 0
                finished.set()
                if isinstance(final, OSError):
                    raise final
                return dict(first, **final)

            sampled = threading.Event()
            with self.subTest(final=final), patch.object(sys, 'platform', 'darwin'), \
                    patch.object(isolation, 'player_memory', side_effect=read), \
                    patch.object(os, 'kill', side_effect=PermissionError(errno.EPERM, 'denied')), \
                    redirect_stderr(io.StringIO()):
                with self.assertRaisesRegex(RuntimeError, 'Player memory stop'):
                    with isolation._player_guard(child, cap):
                        self.assertTrue(finished.wait(2))
                child.wait.assert_not_called()

    def test_guard_credits_only_populated_ledgers_during_startup_and_exit(self):
        # Force both races independently of the host's scheduling and process lifetime.
        empty = dict(self.healthy, resident=0, footprint=0)
        exited = dict(self.healthy, exited=123)
        for readings, expected in (([], 0), ([exited], 0),
                                   ([empty, dict(self.healthy, resident=0), exited], 1),
                                   ([dict(self.healthy, footprint=0), empty], 1)):
            child = Mock(pid=123)
            finished = threading.Event()

            def poll():
                if not readings:
                    finished.set()
                    return 7
                return None

            def wait(timeout):
                finished.set()
                return 7

            child.poll.side_effect = poll
            child.wait.side_effect = wait
            with self.subTest(readings=readings), \
                    patch.object(isolation, 'player_memory', side_effect=readings) as read, \
                    redirect_stderr(io.StringIO()) as log:
                with isolation._player_guard(child, 1024):
                    self.assertTrue(finished.wait(2))
                receipt = json.loads(log.getvalue().split(' ', 1)[1])
                self.assertEqual(read.call_count, len(readings))
                self.assertEqual(receipt['samples'], expected)
                self.assertEqual(receipt['coverage'], 'sampled' if expected else 'no-valid-samples')
                self.assertNotIn('failure', receipt)
                child.kill.assert_not_called()

    def test_guard_keeps_under_limit_and_preserves_exit_status(self):
        with patch.object(isolation, '_player_limit', return_value=1024), \
                patch.object(isolation, 'player_memory', return_value=dict(self.healthy, footprint=1023)), \
                redirect_stderr(io.StringIO()) as log:
            out = isolation.command([sys.executable, '-IB', '-c',
                                     'import time; time.sleep(.12); raise SystemExit(7)'], timeout=3)
            self.assertEqual(out.returncode, 7)
            receipt = json.loads(log.getvalue().split(' ', 1)[1])
            self.assertGreater(receipt['samples'], 0)
            self.assertEqual(receipt['peak_footprint'], 1023)
            self.assertEqual(len(receipt['high_water']), 1)
            self.assertNotIn('failure', receipt)

    def test_status_zero_without_monitor_coverage_is_not_success(self):
        # A vanished process cannot establish either ledger. Preserve the
        # failure receipt without signalling a child that already exited.
        child = Mock(returncode=0)
        child.poll.return_value = 0
        with redirect_stderr(io.StringIO()) as log, self.assertRaisesRegex(
                RuntimeError, 'no live memory sample'), isolation._player_guard(child, 1024):
            pass
        child.kill.assert_not_called()
        receipt = json.loads(log.getvalue().split(' ', 1)[1])
        self.assertEqual(receipt['coverage'], 'no-valid-samples')
        self.assertIn('failure', receipt)

    def test_declared_atlas_child_needs_the_lease_and_the_guard(self):
        args = ['owned-player', sys.executable, '-IB', '-c', 'import time; time.sleep(2)']
        with patch.object(isolation, 'owned', side_effect=SystemExit('lease')), \
                patch.object(isolation.subprocess, 'Popen') as launch:
            with self.assertRaisesRegex(SystemExit, 'lease'):
                isolation.main(args)
            launch.assert_not_called()
        with patch.object(isolation, 'owned', return_value='player') as lease, \
                patch.object(isolation, '_authenticate', return_value=dict(
                    active=True, resource='player', cost=[1.5, 15259, .125])), \
                patch.object(isolation, 'sample', return_value=test_workspace.Isolation.quiet), \
                patch.object(isolation, 'hardware', return_value={'memory_mib': 49152}), \
                patch.object(isolation, 'player_memory',
                             return_value=dict(self.healthy, footprint=16_000_000_000)), \
                redirect_stderr(io.StringIO()):
            with self.assertRaisesRegex(RuntimeError, 'Player memory stop'):
                isolation.main(args)
            lease.assert_called_once_with(project=Path.cwd())

    def test_watch_flushes_growth_during_capture_and_never_overwrites(self):
        with tempfile.TemporaryDirectory() as root, \
                patch.object(isolation, '_player_limit', return_value=1024), \
                patch.object(isolation, 'player_memory', return_value=self.healthy), \
                redirect_stderr(io.StringIO()) as log:
            path = Path(root)/'player-memory.jsonl'
            cmd = [sys.executable, '-IB', '-c', 'import sys;sys.stdin.read()']
            with isolation.process(cmd, stdin=subprocess.PIPE, memory_trace=path) as child:
                deadline = time.monotonic() + 2
                while time.monotonic()<deadline and (not path.exists() or not path.stat().st_size):
                    time.sleep(.01)
                self.assertEqual(json.loads(path.read_text())[1:], [600, 500])
                self.assertIsNone(child.poll())
                child.communicate(timeout=2)
            original = path.read_bytes()
            isolation.command(cmd, memory_trace=path, timeout=2)
            self.assertEqual(path.read_bytes(), original)
            self.assertIn('trace_error', log.getvalue())


class SchedulerLifecycle(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.project = self.root / 'work'
        self.other = self.root / 'other'
        self.child = self.project / 'nested'
        self.child.mkdir(parents=True)
        self.other.mkdir()
        self.token = object()
        self.mocks = self.enterContext(ExitStack())
        self.hooks = SimpleNamespace(
            attach=self.mocks.enter_context(patch.object(lifecycle, 'attach', return_value=self.token)),
            release=self.mocks.enter_context(patch.object(lifecycle, 'release')))
        self.enterContext(patch.object(workspace, 'ROOT', self.other))
        self.enterContext(patch.dict(os.environ))
        for name in ('MERIDIAN_OWNER', 'MERIDIAN_TICKET', 'MERIDIAN_JOB_WORKERS'):
            os.environ.pop(name, None)
        self.enterContext(patch.object(isolation, 'LOCK', self.root / 'lock'))
        self.enterContext(scheduler_clock())
        self.enterContext(patch.object(isolation, 'hardware', return_value=test_workspace.Isolation.host))
        self.enterContext(patch.object(isolation, 'sample', return_value=test_workspace.Isolation.quiet))
        self.enterContext(patch.object(isolation, 'preflight'))
        self.enterContext(patch.object(isolation, '_check'))
        self.log = self.enterContext(redirect_stderr(io.StringIO()))

    def outside(self, *_):
        self.assertNotIn('MERIDIAN_OWNER', os.environ)
        with isolation._registry(nonblocking=True) as state:
            self.assertEqual(state['jobs'], [])
        with isolation._open() as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        return self.token

    def test_diagnostic_editor_workers(self):
        # Use the real shell and lease with an offline engine. Changing worker
        # routing must charge the scheduler before launch and prove activation.
        self.enterContext(chdir(self.project))
        tools = Path('Tools')
        tools.mkdir()
        launcher = tools / 'editor.sh'
        launcher.write_bytes(Path(__file__).with_name('editor.sh').read_bytes())
        launcher.chmod(0o700)
        (tools / 'pointer.sh').write_text('#!/bin/bash\nexit 0\n')
        (tools / 'pointer.sh').chmod(0o700)
        stub = tools / 'python.sh'
        stub.write_text("""#!/bin/bash
set -eu
case "$*" in
  '-B ../benchmark/isolation.py --resource editor '*) shift 2; printf '%s\\n' "$@";;
  '-B Tools/toolchain.py editor --path editor') echo "$PWD/Tools/python.sh";;
  '-batchmode '*)
    [[ "$*" == *"-job-worker-count $MERIDIAN_JOB_WORKERS" ]] || exit 17
    echo "JobSystem: Creating JobQueue using job-worker-count value $MERIDIAN_JOB_WORKERS" > Logs/diagnostics.log;;
esac
""")
        stub.chmod(0o700)
        for n in (None, 3, 6, 9, 12):
            with self.subTest(n=n):
                requested = [str(n)] if n else []
                expected = n or isolation.WORKERS['editor']
                argv = subprocess.check_output([launcher, 'diagnostics', *requested], text=True).splitlines()
                def launch(command, timeout):
                    with isolation._registry() as state:
                        job, = state['jobs']
                        self.assertTrue(job['active'])
                        self.assertEqual(job['cost'], [expected, *isolation.COST['editor'][1:]])
                    self.assertEqual(os.environ['MERIDIAN_JOB_WORKERS'], str(expected))
                    return subprocess.call(command, timeout=5)
                with patch.object(isolation, 'run', side_effect=launch):
                    self.assertEqual(isolation.main(argv), 0)
                receipt = json.loads(self.log.getvalue().rsplit('MERIDIAN_JOB ', 1)[1])
                self.assertEqual((receipt['workers'], receipt.get('editor_workers_active')), (expected, n))
                self.assertNotIn('MERIDIAN_JOB_WORKERS', os.environ)

    def test_diagnostic_editor_refusal(self):
        args = ['--resource', 'editor', '--diagnostic-workers', '6', './Tools/editor.sh', 'diagnostics']
        with patch.object(isolation, 'run') as launch:
            for bad in (args[:3] + ['8'] + args[4:], args[:-1] + ['build'], ['--resource', 'player'] + args[2:]):
                with self.assertRaises(SystemExit):
                    isolation.main(bad)
            with patch.dict(os.environ, MERIDIAN_OWNER='fixture'), self.assertRaises(SystemExit):
                isolation.main(args)
            with patch.object(isolation, 'hardware', return_value=dict(test_workspace.Isolation.host, cpu_count=6)), \
                    self.assertRaisesRegex(SystemExit, 'host budget'):
                isolation.main(args)
            with patch.object(isolation, 'sample', return_value=dict(test_workspace.Isolation.quiet, pressure_level=2)), \
                    self.assertRaisesRegex(SystemExit, 'memory pressure'):
                isolation.main(args)
            launch.assert_not_called()
        log = self.root / 'editor.log'
        for content in ('-job-worker-count\n6', 'JobSystem: Creating JobQueue using job-worker-count value 3'):
            log.write_text(content)
            with self.assertRaisesRegex(ValueError, 'Expected 6'):
                isolation._diagnostic_activation(log, 0, dict(workers=6))
        with self.assertRaisesRegex(ValueError, 'Stale'):
            isolation._diagnostic_activation(log, log.stat().st_mtime_ns + 1, dict(workers=3))

    def test_child_failure_releases_once_after_queue_and_execution(self):
        self.hooks.attach.side_effect = self.outside
        def released(*args):
            self.assertEqual(child.poll(), 7)
            self.outside()
        self.hooks.release.side_effect = released
        with isolation.slot('managed', project=self.project) as receipt:
            with isolation.slot('managed', project=self.child) as nested:
                self.assertEqual(nested, {})
                with isolation.process([sys.executable, '-IB', '-c', 'raise SystemExit(7)']) as child:
                    receipt['result'] = child.wait(timeout=5)
            self.hooks.release.assert_not_called()
        self.hooks.attach.assert_called_once_with(self.project, 'managed')
        self.hooks.release.assert_called_once_with(self.token, 7)
        self.assertEqual(self.log.getvalue().count('MERIDIAN_JOB '), 1)

    def test_job_receipt_preserves_boot_identity_and_telemetry_failure(self):
        known_boot = '1234567890abcdef1234567890abcdef'
        for boot, telemetry_error, job_error in (
                (known_boot, None, None), (None, None, None),
                (None, RuntimeError('boot lookup failed'), SystemExit(29))):
            with self.subTest(boot=boot, telemetry_error=telemetry_error):
                self.log.seek(0)
                self.log.truncate()
                self.hooks.release.reset_mock()
                result = 7 if job_error is None else job_error.code
                observed = []

                def read_boot():
                    self.outside()
                    self.hooks.release.assert_called_once_with(self.token, result)
                    observed.append(boot)
                    if telemetry_error:
                        raise telemetry_error
                    return boot

                outcome = nullcontext() if job_error is None else self.assertRaises(SystemExit)
                with patch.object(lifecycle, '_boot', side_effect=read_boot) as lookup, outcome:
                    with isolation.slot('light', project=self.project) as receipt:
                        with isolation.slot('light', project=self.child) as nested:
                            self.assertEqual(nested, {})
                            lookup.assert_not_called()
                            self.assertEqual(self.log.getvalue().count('MERIDIAN_JOB '), 0)
                            receipt['result'] = result
                            if job_error:
                                raise job_error
                if job_error:
                    self.assertEqual(outcome.exception.code, result)
                self.assertEqual(observed, [boot])
                lookup.assert_called_once_with()
                self.assertEqual(self.log.getvalue().count('MERIDIAN_JOB '), 1)
                event = json.loads(self.log.getvalue().rsplit('MERIDIAN_JOB ', 1)[1])
                self.assertEqual(event['boot'], boot)
                self.assertEqual(event['result'], result)
                self.assertEqual(event['run_s'], round(event['ended_s'] - event['started_s'], 4))

    def test_game_reservation_at_admission_and_spawn(self):
        # Stage, Watch and isolated measurements share the player monitor.
        # Exercise the actual queue and lease with a fabricated host. A stale
        # owner or changing headroom must fail before any player starts.
        self.enterContext(patch.object(isolation, 'player_memory', return_value=PlayerMemory.healthy))
        real_popen = isolation.subprocess.Popen
        player = str(PlayerMemory.bundle)
        spawn = Mock(side_effect=AssertionError('reached player creation'))

        def popen(argv, *args, **options):
            if player in (str(argv[0]), str(options.get('executable'))):
                return spawn(argv, *args, **options)
            # Let lease telemetry, including the Darwin boot query, run normally.
            return real_popen(argv, *args, **options)

        self.enterContext(patch.object(isolation.subprocess, 'Popen', side_effect=popen))
        with self.assertRaisesRegex(SystemExit, 'isolation owner'):
            isolation.command([PlayerMemory.bundle])
        with self.assertRaisesRegex(ValueError, 'directly'):
            isolation.command(['alias'], executable=PlayerMemory.bundle)
        with self.assertRaisesRegex(ValueError, 'directly'):
            isolation.command([PlayerMemory.bundle], shell=True)
        with isolation.slot('native', project=self.project), self.assertRaisesRegex(RuntimeError, 'reservation'):
            isolation.command([PlayerMemory.bundle])
        for resource in ('player', 'gpu', 'measure'):
            busy = dict(test_workspace.Isolation.quiet, used_mib=26520.125)
            if resource != 'measure':
                with patch.object(isolation, 'sample', return_value=busy), self.assertRaisesRegex(
                        SystemExit, 'headroom'), isolation.slot(resource, project=self.project):
                    self.fail('admitted a game without sufficient headroom')
                self.outside()
            with isolation.slot(resource, project=self.project):
                for bad, reason in (
                        (busy, '^Insufficient player memory headroom before launch$'),
                        (dict(busy, degraded=True), '^Unsafe or unavailable player memory counters$'),
                        (dict(busy, pressure_level=2), '^Unsafe or unavailable player memory counters$')):
                    with patch.object(isolation, 'sample', return_value=bad), self.assertRaisesRegex(
                            RuntimeError, reason):
                        isolation.command([PlayerMemory.bundle])
                if resource != 'measure':
                    with patch.object(isolation, '_authenticate', return_value=dict(
                            isolation._authenticate(), cost=[2, 15258, .125])), self.assertRaisesRegex(
                                RuntimeError, 'reservation'):
                        isolation.command([PlayerMemory.bundle])
            self.outside()
        spawn.assert_not_called()

        # A healthy lease must reach the same creation boundary and trip the
        # sentinel. An unexpected spawn in any refusal above fails the test.
        with isolation.slot('player', project=self.project):
            with self.assertRaisesRegex(AssertionError, '^reached player creation$'):
                isolation.command([PlayerMemory.bundle])
        spawn.assert_called_once()
        self.outside()

    def test_signed_game_memory_stop_releases_for_recovery(self):
        # Same direct executable shape and private environment as Stage.
        # A tiny stand-in isolates the game process from all user sessions.
        player = self.project / 'The Crossing.app/Contents/MacOS/The Crossing'
        player.parent.mkdir(parents=True)
        player.write_text('#!/bin/sh\nexec /bin/sleep 0.2\n')
        player.chmod(0o700)
        cap = 16_000_000_000
        for fault in (dict(footprint=cap), dict(resident=cap), dict(pressure=2),
                      dict(available_pct=12), OSError('missing monitor'), None):
            def read(pid):
                if pid == os.getpid():
                    return PlayerMemory.healthy
                if isinstance(fault, OSError):
                    raise fault
                return dict(PlayerMemory.healthy, **(fault or dict(footprint=cap - 1)))

            result = self.assertRaisesRegex(RuntimeError, 'Player memory stop') if fault else nullcontext()
            with self.subTest(fault=fault), patch.object(isolation, 'player_memory', side_effect=read), \
                    result, isolation.slot('player', project=self.project) as lease:
                isolation.command([player], env={'HOME':str(self.project)}, timeout=3, check=True)
            self.assertEqual(lease['result'], int(bool(fault)))
            self.outside()
        receipts = [json.loads(row.split(' ', 1)[1]) for row in self.log.getvalue().splitlines()
                    if row.startswith('MERIDIAN_PLAYER_MEMORY ')]
        self.assertEqual([r['limit_bytes'] for r in receipts], [cap] * 6)
        self.assertEqual(['failure' in r for r in receipts], [True]*5 + [False])
        self.assertEqual(receipts[-1]['peak_footprint'], cap - 1)

    def test_guard_does_not_keep_the_helpers_stdin_open(self):
        # Like --verify-history, the helper reads through EOF before replying.
        # Exercise all three owned pipes and retain the lease through cleanup.
        code = ('import sys; data=sys.stdin.buffer.read(); sys.stdout.buffer.write(data); '
                'sys.stderr.write(str(len(data)))')
        data = b'\x00history\n' * 8192
        watch = isolation._watch
        gates = [self.root / 'gate', isolation._directory() / 'gate']

        def launch_with_busy_gates(process):
            # Reproduce a sibling registering a workspace and editing the queue
            # across the fork. Only the lifetime pins should outlive these edits.
            with lifecycle._gate(self.root), isolation._gate(fcntl.LOCK_EX):
                for path in gates:
                    with path.open('r+') as stream, self.assertRaises(BlockingIOError):
                        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
                return watch(process)

        with isolation.slot('managed', project=self.project), patch.object(isolation, '_watch', launch_with_busy_gates):
            with isolation.process([sys.executable, '-IB', '-c', code], stdin=subprocess.PIPE,
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE) as child:
                for path in gates:
                    with self.subTest(path=path), path.open('r+') as stream:
                        fcntl.flock(stream, fcntl.LOCK_EX | fcntl.LOCK_NB)
                out, err = child.communicate(data, timeout=3)
                self.assertEqual((child.returncode, out, err), (0, data, str(len(data)).encode()))
            self.hooks.release.assert_not_called()
        self.hooks.release.assert_called_once_with(self.token, 0)
        self.outside()

    @unittest.skipUnless(sys.platform == 'darwin', 'Darwin process-group exit semantics')
    def test_exited_helper_after_leader_is_reaped_keeps_the_lease_until_absent(self):
        # An exiting spawn helper can remain in the group after communicate().
        # Hold a real helper unreaped until cleanup checks it. The separate
        # child must be untouched. Revisit if Darwin's group semantics change.
        with subprocess.Popen(['/bin/cat'], stdin=subprocess.PIPE, process_group=0) as peer, \
                subprocess.Popen(['/bin/cat'], stdin=subprocess.PIPE, process_group=0) as leader, \
                subprocess.Popen(['/usr/bin/true'], process_group=leader.pid) as helper:
            self.assertEqual(os.waitid(os.P_PID, helper.pid, os.WEXITED | os.WNOWAIT).si_status, 0)
            leader.communicate(timeout=3)
            self.assertEqual(leader.returncode, 0)
            def reap(_):
                self.hooks.release.assert_not_called()
                with isolation._open() as lock, self.assertRaises(BlockingIOError):
                    fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
                self.assertEqual(helper.wait(timeout=3), 0)
            with isolation.slot('light', project=self.project), patch.object(isolation.time, 'sleep', side_effect=reap):
                isolation._terminate(leader.pid, leader)
                with self.assertRaises(ProcessLookupError):
                    os.killpg(leader.pid, 0)
            self.assertIsNone(peer.poll())
            peer.communicate(timeout=3)
            self.assertEqual(peer.returncode, 0)
        self.hooks.release.assert_called_once_with(self.token, 0)
        self.outside()

    def test_process_group_refusal_requires_proof_of_exit(self):
        # Never escalate a denied signal. A live leader, live group, lost
        # inspection, persistent denial or different permission error fails.
        denied = PermissionError(errno.EPERM, 'denied')
        other = PermissionError(errno.EACCES, 'different denial')
        lost = OSError(errno.EIO, 'probe failed')
        for leader, outcomes, failure in (
                (None, [denied], denied),
                (0, [denied, None], denied),
                (0, [denied, denied], denied),
                (0, [denied, lost], lost),
                (0, [other], other)):
            process = SimpleNamespace(poll=lambda: leader, wait=lambda: leader)
            with self.subTest(leader=leader, outcomes=outcomes), \
                    patch.object(isolation.os, 'killpg', side_effect=outcomes) as send, \
                    patch.object(isolation.time, 'monotonic', side_effect=[0, 3]), \
                    patch.object(isolation.time, 'sleep'):
                with self.assertRaises(type(failure)) as caught:
                    isolation._terminate(123, process)
                self.assertIs(caught.exception, failure)
                self.assertEqual([c.args for c in send.call_args_list],
                                 [(123, signal.SIGTERM)] + ([(123, 0)] if len(outcomes) == 2 else []))

    def test_early_signal_refusal_retires_guard_and_preserves_the_result(self):
        # Never strand the guard's duplicate lock. An absent group preserves
        # the command's result. A live group must fail even a successful job.
        absent = ProcessLookupError(errno.ESRCH, 'gone')
        for code, probe, status in ((0, None, 1), (7, absent, 7), (0, absent, 0)):
            self.hooks.release.reset_mock()
            result = self.assertRaises(PermissionError) if probe is None else nullcontext()
            with self.subTest(code=code, probe=probe), ExitStack() as patches:
                with result, isolation.slot('light', project=self.project) as receipt:
                    with isolation.process([sys.executable, '-IB', '-c', f'raise SystemExit({code})']) as child:
                        receipt['result'] = child.wait(timeout=3)
                        self.assertEqual(receipt['result'], code)
                        patches.enter_context(patch.object(isolation.os, 'killpg', side_effect=[
                            PermissionError(errno.EPERM, 'denied'), probe]))
                self.hooks.release.assert_called_once_with(self.token, status)
                self.outside()

    def test_interruption_during_drain_keeps_guard_until_helper_exits(self):
        # Hold the helper on a pipe, not a timing guess. It inherits ignored
        # TERM and only exits after the cancellation handler has returned.
        code = ('import os, signal; signal.signal(signal.SIGTERM, signal.SIG_IGN); '
                'os._exit(0) if os.fork() else os.read(0, 1)')
        # Detached runners can inherit SIG_IGN. Exercise Python's default
        # Ctrl-C handling here and restore the runner's actual disposition.
        previous = signal.signal(signal.SIGINT, signal.default_int_handler)
        self.addCleanup(signal.signal, signal.SIGINT, previous)
        sleep = isolation.time.sleep
        for sig in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
            self.hooks.release.reset_mock()
            resumed = False
            def interrupt(delay):
                nonlocal resumed
                if not resumed:
                    signal.getsignal(sig)(sig, None)
                    self.hooks.release.assert_not_called()
                    child.stdin.close()
                    resumed = True
                sleep(delay)
            error = KeyboardInterrupt if sig == signal.SIGINT else SystemExit
            with self.subTest(sig=sig), ExitStack() as patches:
                original = signal.getsignal(sig)
                with self.assertRaises(error) as caught, isolation.slot('light', project=self.project):
                    with isolation.process([sys.executable, '-IB', '-c', code], stdin=subprocess.PIPE) as child:
                        self.assertEqual(child.wait(timeout=3), 0)
                        patches.enter_context(patch.object(isolation.time, 'sleep', side_effect=interrupt))
                self.assertTrue(resumed)
                self.assertEqual(signal.getsignal(sig), original)
                if sig != signal.SIGINT:
                    self.assertEqual(caught.exception.code, 128 + sig)
                self.hooks.release.assert_called_once_with(self.token, 128 + sig)
                with self.assertRaises(ProcessLookupError):
                    os.killpg(child.pid, 0)
                self.outside()

    def test_still_signalable_after_final_deadline_is_not_success(self):
        with patch.object(isolation.os, 'killpg') as send, \
                patch.object(isolation.time, 'monotonic', side_effect=[0, 3, 3, 6]), \
                self.assertRaises(OSError) as failure:
            isolation._terminate(123)
        self.assertEqual(failure.exception.errno, errno.EBUSY)
        self.assertEqual([c.args for c in send.call_args_list],
                         [(123, signal.SIGTERM), (123, 0), (123, signal.SIGKILL), (123, 0)])

    def test_failed_cancelled_and_unmanaged(self):
        for error, status in ((ValueError(), 1), (KeyboardInterrupt(), 130), (SystemExit(143), 143)):
            with self.assertRaises(type(error)), isolation.slot('managed', project=self.project):
                raise error
            self.hooks.release.assert_called_once_with(self.token, status)
            self.hooks.release.reset_mock()
            self.outside()
        self.hooks.attach.return_value = None
        with isolation.slot('managed', project=self.project):
            pass
        self.hooks.release.assert_called_once_with(None, 0)

    def held_workspace(self, name='held'):
        self.mocks.close()
        store, dest = self.root / 'registry', self.root / name
        revision = '1' * 40
        def export(folder, _):
            (folder / 'Crossing/Tools').mkdir(parents=True)
            (folder / 'Crossing/Tools/check.py').write_text('pass')
            (folder / 'Crossing/Tools/check.py').chmod(0o700)
            return workspace.files(folder)
        def state():
            return lifecycle._load(lifecycle._record(store, dest))
        test_workspace.fixture_registry(self, store)
        self.enterContext(patch.object(lifecycle, '_process', return_value=dict(pid=os.getpid(), boot=None, start=None)))
        self.enterContext(patch.object(lifecycle.shutil, 'disk_usage', return_value=SimpleNamespace(
            free=lifecycle.DEFAULTS['minimum_free_bytes'] * 2)))
        with patch.object(workspace, 'git', return_value=revision.encode()), patch.object(workspace, 'export', export), \
                patch.object(workspace.source_rights, 'require_products', return_value=workspace.source_rights.inventory_id()):
            sealed = workspace.create(dest, revision, retention='held')
        return dest, sealed, state

    def test_held_workspace_uses_one_live_reservation_across_nested_operations(self):
        dest, sealed, state = self.held_workspace()
        with isolation.slot('managed', project=dest / 'Crossing') as lease:
            with isolation.slot('managed', project=dest / 'Crossing/Tools'):
                consumer, = state()['consumers'].values()
                self.assertEqual(consumer['workload'], 'managed')
                self.assertEqual(consumer['bytes'], lifecycle.policy(lifecycle.home())['managed_bytes'])
            lease['result'] = 7
        completed = state()
        self.assertEqual((completed['status'], completed['consumers']), ('completed', {}))
        self.assertEqual((completed['workloads'], completed['failures'], completed['last_result']), (1, 1, 7))
        with workspace.lease(dest, sealed['owner']) as seal:
            self.assertTrue(workspace.verify(dest, seal)['verified'])

    def competing_retirement(self, workload):
        dest, sealed, state = self.held_workspace()
        self.enterContext(patch.object(workspace, 'ROOT', dest))
        self.enterContext(patch.object(lifecycle, '_retire', side_effect=AssertionError('reached removal')))
        def blocked(*_):
            self.assertIn(workload, {c['workload'] for c in state()['consumers'].values()})
            with patch.object(workspace, 'ROOT', self.other), self.assertRaises(BlockingIOError):
                lifecycle.retire(dest, sealed['owner'])
        return dest, blocked, state

    def test_scenario_keeps_source_while_queued_between_slots_and_during_external_execution(self):
        import scenario
        dest, blocked, state = self.competing_retirement('scenario')
        @contextmanager
        def prepare():
            blocked()
            with isolation.slot('managed', project=dest / 'Crossing'):
                blocked()
                yield dest / 'Checks.dll', {}
            blocked()
        def invoke(*_, purpose):
            self.assertEqual(purpose, 'local')
            blocked()
            admit = isolation._admit
            def queue(*args):
                return 'busy' if len(waited.mock_calls) == 0 else admit(*args)
            with patch.object(isolation.time, 'sleep', side_effect=blocked) as waited, \
                    patch.object(isolation, '_admit', side_effect=queue), \
                    isolation.slot('native', wait=30, project=self.project):
                blocked()
            waited.assert_called_once()
            blocked()
            return 7
        with patch.object(scenario, 'PROJECT', dest / 'Crossing'), patch.object(scenario, 'prepare', prepare), \
                patch.object(scenario, 'invoke', invoke), patch.object(scenario.os, 'umask'):
            self.assertEqual(scenario.main(['record']), 7)
        self.assertEqual((state()['consumers'], state()['last_result']), ({}, 7))
        self.outside()

    def test_held_allocation_scan_allows_watch_but_cannot_publish_a_stale_total(self):
        # Pause a real recovery at its disk scan. A producer can start and
        # finish before publication, so an empty consumer list is insufficient.
        dest, seal, state = self.held_workspace()
        root = lifecycle.home()
        with patch.object(workspace, 'ROOT', dest):
            lifecycle.release(lifecycle.attach(dest, 'editor'), 0)
            before = state()
            self.assertTrue(before['refresh'])
            def scan(path):
                if path == dest:
                    with patch.object(workspace, 'ROOT', self.other), \
                            self.assertRaises(BlockingIOError), \
                            patch.object(lifecycle, '_maintenance', side_effect=AssertionError('missed pin')):
                        lifecycle.retire(dest, seal['owner'])
                    with isolation.output_producer('watch', self.other/'dry'):
                        consumer, = state()['consumers'].values()
                        self.assertEqual(consumer['workload'], 'watch')
                    return before['allocated'] + 4096
                return 1024
            with patch.object(lifecycle, '_allocation', side_effect=scan):
                self.assertEqual(lifecycle.recover(), dict(retired=[], protected=[]))
            after = state()
            self.assertEqual((after['last_workload'], after['workloads'], after['consumers']), ('watch', 2, {}))
            self.assertEqual((after['allocated'], after['refresh'], after['retry']), (before['allocated'], True, 0))
            total = lifecycle.policy(root)['soft_bytes'] + 1
            with patch.object(lifecycle, '_allocation', side_effect=[total, 1024]):
                lifecycle.recover()
            self.assertEqual((state()['allocated'], state()['refresh']), (total, False))
            budget = lifecycle._budget(root, dest, 0)
            self.assertEqual((budget['scratch_bytes'], budget['logs_bytes']), (total, 1024))
            self.assertTrue(budget['pressure'])
        self.outside()

    def test_held_scan_preserves_a_new_disk_reservation(self):
        dest, _, state = self.held_workspace()
        root = lifecycle.home()
        with patch.object(workspace, 'ROOT', dest), ExitStack() as claims:
            lifecycle.release(lifecycle.attach(dest, 'managed'), 0)
            previous = state()['allocated']
            def scan(path):
                if path == dest:
                    claims.enter_context(lifecycle.consumer(dest, 'editor'))
                return 0
            with patch.object(lifecycle, '_allocation', side_effect=scan):
                lifecycle.recover()
            budget = lifecycle._budget(root, dest, 0)
            self.assertEqual(budget['reserved_bytes'], lifecycle.policy(root)['editor_bytes'])
            self.assertEqual(budget['scratch_bytes'], previous + budget['reserved_bytes'])
            self.assertTrue(state()['refresh'])
        self.outside()

    def test_held_scan_respects_inherited_pins_and_exclusive_recovery(self):
        dest, _, state = self.held_workspace()
        root = lifecycle.home()
        with patch.object(workspace, 'ROOT', dest):
            lifecycle.release(lifecycle.attach(dest, 'managed'), 0)
            item = state()
            path = root/(item['id'] + '.pin')
            with lifecycle._lock(path, fcntl.LOCK_SH), \
                    self.assertRaisesRegex(BlockingIOError, 'Workspace pin'):
                lifecycle._refresh(root, dest, item)
            with lifecycle._lock(path, fcntl.LOCK_EX), \
                    self.assertRaisesRegex(BlockingIOError, 'Workspace pin'):
                with isolation.output_producer('watch', self.other/'dry'):
                    self.fail('entered an exclusive operation')
            self.assertEqual(state(), item)
            abandoned = lifecycle.attach(dest, 'managed')
            abandoned.pin.close()
            def inspect(*args):
                with self.assertRaisesRegex(BlockingIOError, 'Workspace pin'), \
                        isolation.output_producer('watch', self.other/'dry'):
                    self.fail('entered stale-consumer recovery')
            with patch.object(lifecycle, '_quiescent', side_effect=inspect) as inspected:
                lifecycle._refresh(root, dest, state())
            inspected.assert_called_once()
            self.assertEqual(state()['last_result'], 'interrupted')
        self.outside()

    def test_watch_keeps_source_through_post_capture_analysis_failure(self):
        import watch
        output, seal, output_state = self.held_workspace('output')
        dest, blocked, state = self.competing_retirement('watch')
        player = dest / 'Crossing/Tools/check.py'
        replay = self.root / 'fixture.rcm'
        replay.write_bytes(b'fixture')
        # Parse the actual replay options, including the capture resolution
        # used to reserve frame storage before the player slot is acquired.
        case = output / 'new' / 'case'
        argv = ['watch.py', '--replay', str(replay), '--stop', 'opening', '0', '--output', str(case)]
        def pin_both():
            blocked()
            self.assertIn('watch', {c['workload'] for c in output_state()['consumers'].values()})
            with patch.object(workspace, 'ROOT', self.other), self.assertRaises(BlockingIOError):
                lifecycle.retire(output, seal['owner'])
        def prepare(_, folder, *unused):
            pin_both()
            folder.mkdir(parents=True)
            (folder / 'case.json').write_text('{}')
            return {}, None
        def capture(args, *_):
            with isolation.slot('player', project=Path(args.output)):
                pin_both()
            return {}
        def analyze(*_):
            pin_both()
            raise ValueError('analysis failed')
        with patch.object(sys, 'argv', argv), \
                patch.multiple(watch, ROOT=dest, PLAYER=player, check_player=blocked,
                            prepare_case=prepare, capture=capture, check_stop=analyze), \
                patch.object(watch.toolchain, 'scratch') as space, self.assertRaisesRegex(ValueError, 'analysis failed'):
            watch.main()
        width, height = watch.stops.SIZE
        space.assert_called_once_with(case.resolve(), replay.stat().st_size + width * height * 3)
        self.assertEqual((state()['consumers'], state()['last_result']), ({}, 1))
        self.assertEqual((output_state()['consumers'], output_state()['last_result']), ({}, 1))
        self.outside()

    def test_batch_failure_and_multi_project_retirement(self):
        import scenario
        import watch
        for runner, args in ((scenario, ['--out', str(self.other)]), (watch, SimpleNamespace(output=self.other))):
            with patch.object(runner, '_batch', return_value=3):
                self.assertEqual(runner.batch(args), 3)
            self.hooks.release.assert_called_once_with(self.token, 3)
            self.hooks.release.reset_mock()
        self.hooks.attach.reset_mock()
        with self.assertRaises(KeyboardInterrupt), isolation.producers('batch') as (retain, _):
            retain(self.other)
            retain(self.other)
            self.hooks.release.assert_not_called()
            raise KeyboardInterrupt()
        self.assertEqual(self.hooks.attach.call_count, 2)
        self.assertEqual([c.args[1] for c in self.hooks.release.call_args_list], [130, 130])

    def test_disk_refusal_and_replaced_project_never_run(self):
        self.hooks.attach.side_effect = OSError('disk reservation denied')
        with self.assertRaisesRegex(OSError, 'disk reservation'), isolation.slot('managed', project=self.project):
            self.fail('admitted without reservation')
        self.hooks.release.assert_not_called()
        self.assertFalse(self.log.getvalue())
        def replaced(*args):
            self.project.rename(self.root / 'previous')
            self.project.mkdir()
            return self.token
        self.hooks.attach.side_effect = replaced
        with self.assertRaisesRegex(SystemExit, 'replaced'), isolation.slot('managed', project=self.project):
            self.fail('admitted a replacement directory')
        self.hooks.release.assert_called_once_with(self.token, 1)
        self.outside()

    def contention(self):
        # Two real private records. Simulate the other launcher's process and
        # disk readings only. Its reservation alone takes us below minimum.
        peer, _, _ = self.held_workspace('peer')
        dest, _, state = self.held_workspace()
        owner = dict(pid=os.getpid()+1, start='peer', boot='same')
        with patch.object(lifecycle, '_process', return_value=owner):
            token = lifecycle.attach(peer, 'editor')
        self.addCleanup(token.pin.close)
        self.enterContext(patch.object(lifecycle, '_process', side_effect=lambda pid=None:
                                      owner if pid else dict(owner, pid=os.getpid())))
        limits = lifecycle.policy(lifecycle.home())
        disk = SimpleNamespace(free=limits['minimum_free_bytes'] + limits['editor_bytes'])
        self.enterContext(patch.object(lifecycle.shutil, 'disk_usage', return_value=disk))
        self.now = 100.
        self.enterContext(patch.object(isolation.time, 'monotonic', side_effect=lambda: self.now))
        return dest, state, token, disk

    def report(self):
        line, = (s for s in self.log.getvalue().splitlines() if s.startswith('MERIDIAN_JOB '))
        return json.loads(line.removeprefix('MERIDIAN_JOB '))

    def test_restricted_compiler_does_not_hold_a_reservation_waiting_for_telemetry(self):
        # A three-second compilation once spent 154 s queued behind an
        # independent job with no way to sample swap or pressure itself.
        quiet = test_workspace.Isolation.quiet
        denied = dict(quiet, degraded=True, swap_mib=None, pressure_level=None,
                      swap_growth_mib_s=None, unavailable=['swap_mib', 'pressure_level'])
        with isolation.slot('editor', project=self.other), patch.dict(os.environ):
            for name in ('MERIDIAN_OWNER', 'MERIDIAN_TICKET', 'MERIDIAN_JOB_WORKERS'):
                os.environ.pop(name, None)
            with isolation._registry() as state:
                state['sampled'] = -1
            with patch.object(isolation, 'sample', return_value=denied), \
                    patch.object(isolation, '_pause', side_effect=AssertionError('waiting on denied counters')), \
                    self.assertRaisesRegex(SystemExit, 'swap_mib, pressure_level'), \
                    isolation.slot('managed', wait=600, project=self.project):
                self.fail('shared a degraded sample')
            row = self.report()
            self.assertEqual((row['reason'], row['run_s']), ('incomplete host counters', 0))
            self.assertEqual(row['pressure']['unavailable'], denied['unavailable'])
            self.hooks.release.assert_called_once_with(self.token, 1)
            self.assertEqual([j['resource'] for j in isolation._queue_snapshot()['jobs']], ['editor'])
            # An authorized launcher must immediately replace the cached
            # degraded sample and still apply all the normal pressure gates.
            with patch.object(isolation, '_pause', side_effect=AssertionError('cached denial')), \
                    isolation.slot('managed', wait=600, project=self.project) as fresh:
                self.assertFalse(fresh['pressure']['degraded'])
        self.outside()

    def test_unavailable_gpu_is_distinct_from_load_and_still_blocks_sharing(self):
        quiet = test_workspace.Isolation.quiet
        missing = dict(quiet, gpu_busy_pct=None)
        active = [dict(cost=isolation.COST['editor'])]
        self.assertIsNone(isolation._pressure(missing, 'player', []))
        self.assertEqual(isolation._pressure(missing, 'player', active), 'unavailable GPU counters')
        self.assertEqual(isolation._pressure(dict(quiet, gpu_busy_pct=100), 'player', active), 'GPU pressure')

    @unittest.skipUnless(sys.platform == 'darwin', 'Darwin slot release notification')
    def test_full_class_rechecks_pressure_after_a_peer_releases(self):
        # A real lease deletion should wake the first eligible waiter. The
        # notification grants no capacity of its own. Recheck the live gate.
        root = isolation._directory()
        self.now = 100.
        with ExitStack() as peers:
            limit = isolation.resource_limit('native', isolation.hardware(), {})
            for i in range(limit):
                path = self.root / f'peer-{i}'
                path.mkdir()
                job = isolation._request('native', path, None, None)
                with isolation._registry() as state:
                    pin = peers.enter_context(tempfile.NamedTemporaryFile(dir=root, prefix='lease-', delete=False))
                    fcntl.flock(pin, fcntl.LOCK_EX)
                    job.update(active=True, lease=Path(pin.name).name)
                    state['jobs'].append(job)
            queue = select.kqueue()
            peers.callback(queue.close)
            def notify(events, count, timeout):
                queue.control(events, 0, 0)
                with isolation._registry(nonblocking=True) as state:
                    state['sensor']['memory_free_pct'] = 10
                    Path(pin.name).unlink()
                result = queue.control(None, count, timeout)
                self.assertTrue(result and result[0].fflags & select.KQ_NOTE_DELETE)
                self.now += .01
                return result
            def recover(delay):
                self.now += delay
                with isolation._registry(nonblocking=True) as state:
                    self.assertEqual(state['sensor']['memory_free_pct'], 10)
                    state['sensor']['memory_free_pct'] = 70
            watcher = SimpleNamespace(control=notify, close=queue.close)
            with patch.object(select, 'kqueue', return_value=watcher) as opened, \
                    patch.object(isolation.time, 'monotonic', side_effect=lambda: self.now), \
                    patch.object(isolation.time, 'sleep', side_effect=recover) as pause, \
                    isolation.slot('native', wait=3, project=self.project) as lease:
                opened.assert_called_once()
                pause.assert_called_once()
                self.assertEqual(lease['limit'], limit)
                self.assertEqual(sum(job['active'] for job in isolation._queue_snapshot()['jobs']), lease['limit'])
        self.assertEqual(self.report()['blocked_s'], {'class limit': .01, 'memory pressure': .2})
        self.assertNotIn(str(self.root), self.log.getvalue())
        self.outside()

    @unittest.skipUnless(sys.platform == 'darwin', 'Darwin slot release notification')
    def test_notification_failure_preserves_the_remaining_wait(self):
        # An unavailable watcher must neither spin nor restart the timeout.
        self.now = 1.
        def denied():
            self.now += .05
            raise OSError('notification unavailable')
        def advance(delay):
            self.now += delay
        row = {'reason': 'class limit'}
        with patch.object(select, 'kqueue', side_effect=denied) as opened, \
                patch.object(isolation.time, 'monotonic', side_effect=lambda: self.now), \
                patch.object(isolation.time, 'sleep', side_effect=advance) as pause:
            isolation._pause(row, .2, ['lease-peer'])
        opened.assert_called_once()
        pause.assert_called_once()
        self.assertAlmostEqual(pause.call_args.args[0], .15)
        self.assertAlmostEqual(row['blocked_s']['class limit'], .2)

    def creating_peer(self, existing=None, *, restricted=False):
        # A live Editor and a disposable capture share the source's volume.
        # The managed request fits exactly after the capture relinquishes its
        # reserve. Use production publication and rollback with a tiny export.
        dest, state, editor, disk = existing or self.contention()
        disk.free += lifecycle.DEFAULTS['managed_bytes']
        copy = self.root/'capture'
        stage = Path(tempfile.mkdtemp(dir=self.root, prefix='.sealing-'))
        stack = ExitStack()
        def rollback():
            stack.__exit__(RuntimeError, RuntimeError('withdrawn'), None)
            if stage.exists():
                stage.rmdir()
        self.addCleanup(rollback)
        process = lifecycle._process
        creator = dict(pid=os.getpid()+2, start='creator', boot='same')
        if restricted:
            creator.update(start=None, boot=None)
        with patch.object(lifecycle, '_process', return_value=creator):
            item = stack.enter_context(lifecycle.creation(copy, stage, '2'*32, '1'*40, 'disposable', None))
        self.enterContext(patch.object(lifecycle, '_process', side_effect=lambda pid=None:
                                      creator if pid == creator['pid'] else process(pid)))
        def publish():
            with patch.object(workspace, 'export', return_value={}), \
                    patch.object(workspace.source_rights, 'require_products', return_value=workspace.source_rights.inventory_id()):
                workspace._capture(stage, copy, item['revision'], (), (), item, None, None)
            stack.close()
        return dest, state, SimpleNamespace(item=item, path=lifecycle._record(editor.root, copy),
                                            publish=publish, rollback=rollback, disk=disk)

    def test_creator_wait_rechecks_the_budget_without_pinning_or_enrolling(self):
        dest, state, capture = self.creating_peer()
        allocate = lifecycle._allocation
        def scan(path):
            if path == dest:
                # Exercise the sleep subprocess.wait can take during du
                # without racing real child exit or reentering publish.
                job, = isolation._queue_snapshot()['jobs']
                self.assertEqual((job['resource'], job['pid']), ('maintenance', os.getpid()))
                self.assertEqual(job['project'], isolation._project(dest))
                time.sleep(0)
            return allocate(path)
        def publish(delay):
            self.outside()
            self.assertFalse(state()['consumers'])
            with lifecycle._lock(capture.path.parent/(state()['id']+'.pin'), fcntl.LOCK_EX | fcntl.LOCK_NB):
                capture.publish()
            self.now += delay
        with patch.object(lifecycle, '_allocation', side_effect=scan) as refresh, \
                patch.object(isolation.time, 'sleep', side_effect=publish) as pause, \
                isolation.slot('managed', wait=3, project=dest) as receipt:
            self.assertEqual(receipt['queue_s'], pause.call_args.args[0])
            self.assertEqual(len(state()['consumers']), 1)
        pause.assert_called_once()
        refresh.assert_any_call(dest)
        self.assertEqual((state()['workloads'], self.report()['result']), (1, 0))
        self.outside()

    def released_creator(self, action):
        dest, state, capture = self.creating_peer()
        process = lifecycle._process
        def exit_before_probe(pid=None):
            if pid == capture.item['creator']['pid']:
                getattr(capture, action)()
                return dict(pid=pid, start=None, boot='same')
            return process(pid)
        with patch.object(lifecycle, '_process', side_effect=exit_before_probe), \
                patch.object(isolation.time, 'sleep', side_effect=AssertionError('released creator')), \
                isolation.slot('managed', wait=3, project=dest) as receipt:
            self.assertEqual(receipt['queue_s'], 0)
        self.assertEqual(state()['workloads'], 1)
        self.assertEqual(capture.path.exists(), action == 'publish')
        self.outside()

    def test_creator_handoff_before_probe_needs_no_sleep(self):
        self.released_creator('publish')

    def test_creator_withdrawal_before_probe_needs_no_sleep(self):
        self.released_creator('rollback')

    def test_restricted_creator_requires_its_live_generation_pin(self):
        dest, state, capture = self.creating_peer(restricted=True)
        path = capture.path.parent/(capture.item['id']+'.pin')
        def withdraw(delay):
            self.outside()
            with self.assertRaises(BlockingIOError):
                lifecycle._lock(path, fcntl.LOCK_EX | fcntl.LOCK_NB)
            capture.rollback()
            self.now += delay
        with patch.object(isolation.time, 'sleep', side_effect=withdraw) as pause, \
                isolation.slot('managed', wait=3, project=dest):
            self.assertFalse(path.exists())
            self.assertFalse(capture.path.exists())
        pause.assert_called_once()
        self.assertEqual(state()['workloads'], 1)

    def test_vanished_or_retiring_creator_pin_does_not_prove_liveness(self):
        dest, state, capture = self.creating_peer(restricted=True)
        path = capture.path.parent/(capture.item['id']+'.pin')
        other = path.with_suffix('.saved')
        path.rename(other)
        try:
            with patch.object(isolation.time, 'sleep', side_effect=AssertionError('missing pin')):
                for mode in (None, fcntl.LOCK_SH, fcntl.LOCK_EX):
                    with (lifecycle._lock(path, mode | fcntl.LOCK_NB) if mode else nullcontext()), \
                            self.assertRaisesRegex(ValueError, 'defer overlapping'), \
                            isolation.slot('managed', wait=3, project=dest):
                        self.fail('accepted a different pin')
        finally:
            other.replace(path)
        self.assertFalse(state()['consumers'])

    def test_creator_replacement_during_later_backoff_never_admits(self):
        first = self.contention()
        dest, state, _, _ = first
        capture = None
        def advance(delay):
            nonlocal capture
            self.now += delay
            if not capture:
                _, _, capture = self.creating_peer(first)
                return
            capture.publish()
            item = lifecycle._load(capture.path)
            lifecycle._save(capture.path.parent, dict(item, owner='4'*32))
        with patch.object(isolation.time, 'sleep', side_effect=advance) as pause, \
                self.assertRaisesRegex(ValueError, 'defer overlapping'), \
                isolation.slot('managed', wait=3, project=dest):
            self.fail('replaced capture authorized admission')
        self.assertEqual(pause.call_count, 2)
        self.assertEqual((state()['workloads'], state()['consumers']), (0, {}))
        self.outside()

    def test_wait_never_accepts_stale_self_or_changed_creation(self):
        dest, state, capture = self.creating_peer()
        original = lifecycle._load(capture.path)
        creator = original['creator']
        process = lifecycle._process
        def refuse():
            with self.assertRaisesRegex(ValueError, 'defer overlapping'), \
                    isolation.slot('managed', wait=3, project=dest):
                self.fail('unverified creator')
            self.assertFalse(state()['consumers'])
        with patch.object(isolation.time, 'sleep', side_effect=AssertionError('unexpected retry')):
            with self.assertRaisesRegex(ValueError, 'defer overlapping'), isolation.slot('managed', project=dest):
                self.fail('zero wait slept')
            for update in (dict(pid=os.getpid()), dict(start=None), dict(boot=None),
                           dict(start='reused'), dict(boot='previous')):
                lifecycle._save(capture.path.parent, dict(original, creator=creator | update))
                refuse()
            lifecycle._save(capture.path.parent, original)
            for update in (dict(id='3'*32), dict(owner='4'*32), dict(status='retiring'),
                           dict(inode=original['inode'] + 1), dict(reserve=0)):
                def replace(pid=None):
                    if pid == creator['pid']:
                        lifecycle._save(capture.path.parent, original | update)
                    return process(pid)
                with patch.object(lifecycle, '_process', side_effect=replace):
                    refuse()
                lifecycle._save(capture.path.parent, original)
            def missing(pid=None):
                if pid == creator['pid']:
                    capture.path.unlink()  # A remaining stage is not a clean rollback.
                return process(pid)
            try:
                with patch.object(lifecycle, '_process', side_effect=missing):
                    refuse()
            finally:
                lifecycle._save(capture.path.parent, original)
        self.assertFalse(self.log.getvalue())

    def test_creator_wait_respects_expiry_and_fresh_pressure(self):
        dest, state, capture = self.creating_peer()
        def advance(delay):
            self.now += delay
        with patch.object(isolation.time, 'sleep', side_effect=advance), \
                self.assertRaisesRegex(SystemExit, 'wait expired'), isolation.slot('managed', wait=1, project=dest):
            self.fail('ran past deadline')
        self.assertEqual((self.report()['queue_s'], self.report()['run_s']), (1, 0))
        self.assertEqual(lifecycle._load(capture.path), capture.item)
        def insufficient(delay):
            capture.publish()
            capture.disk.free = lifecycle.DEFAULTS['critical_free_bytes']
        with patch.object(isolation.time, 'sleep', side_effect=insufficient) as pause, \
                self.assertRaisesRegex(ValueError, 'Critical free-space'), \
                isolation.slot('managed', wait=3, project=dest):
            self.fail('used a stale budget')
        pause.assert_called_once()
        self.assertEqual((state()['workloads'], state()['consumers']), (0, {}))
        self.outside()

    def test_disk_wait_is_unpinned_and_charged_once_before_queue(self):
        dest, state, peer, disk = self.contention()
        def available(delay):
            self.outside()
            self.assertEqual(state()['consumers'], {})
            with lifecycle._lock(peer.root/(state()['id']+'.pin'), fcntl.LOCK_EX | fcntl.LOCK_NB):
                pass
            with isolation.maintenance(dest):
                pass
            self.now += delay
            disk.free += lifecycle.DEFAULTS['editor_bytes']
        budget = lifecycle._budget
        def slow_setup(*args, **kwargs):
            self.now += 60
            return budget(*args, **kwargs)
        with patch.object(lifecycle, '_budget', side_effect=slow_setup), \
                patch.object(isolation.time, 'sleep', side_effect=available) as sleep, \
                isolation.slot('editor', wait=10, project=dest/'Crossing') as job:
            self.assertEqual(len(state()['consumers']), 1)
            self.assertEqual(job['queue_s'], sleep.call_args.args[0])
            self.now += 5
        sleep.assert_called_once()
        self.assertEqual((self.report()['run_s'], state()['workloads'], state()['failures']), (5, 1, 0))
        self.assertIn(peer.key, lifecycle._load(lifecycle._record(peer.root, peer.dest))['consumers'])

    def test_worker_returns_terminal_disk_refusal_without_retry_state(self):
        dest, state, peer, disk = self.contention()
        with self.assertRaises(lifecycle.ReservationOverlap) as caught:
            lifecycle.attach(dest, 'managed')
        with self.subTest('pickle'):
            refusal = pickle.loads(pickle.dumps(caught.exception))
            self.assertIs(type(refusal), ValueError)
            self.assertEqual(str(refusal), str(caught.exception))
            self.assertFalse(hasattr(refusal, 'claims'))
        # A return over the worker pipe also carries the traceback note.
        with self.assertRaises(ValueError) as sent:
            list(submissions.completed(blocked_provider, [(dest, isolation.LOCK, disk)], 2))
        self.assertIs(type(sent.exception), ValueError)
        self.assertEqual(str(sent.exception), str(caught.exception))
        self.assertIn('blocked_provider', sent.exception.__notes__[0])
        self.assertEqual((state()['consumers'], state()['workloads']), ({}, 0))
        self.assertIn(peer.key, lifecycle._load(lifecycle._record(peer.root, peer.dest))['consumers'])
        self.outside()

    def test_managed_check_waits_on_held_source_but_schedules_private_output(self):
        # The compiler runs in its own scratch directory. Preserve that
        # scheduler key and the parent's reader across disk contention.
        import checks
        dest, state, _, disk = self.contention()
        log = self.other/'check-001.log'
        work = log.with_suffix('')
        check = checks.Check('Tools/test_compile.py', [], 'managed', log, dest/'Crossing', 10, 3)
        def available(delay):
            self.outside()
            self.assertEqual([c['workload'] for c in state()['consumers'].values()], ['checks'])
            self.now += delay
            disk.free += lifecycle.DEFAULTS['managed_bytes']
        def run(*args, **kwargs):
            job, = isolation._queue_snapshot()['jobs']
            self.assertEqual(job['project'], isolation._project(work))
            self.assertEqual(kwargs['env']['TMPDIR'], str(work))
            self.assertEqual({c['workload']: c['bytes'] for c in state()['consumers'].values()},
                             dict(checks=0, managed=lifecycle.DEFAULTS['managed_bytes']))
            return SimpleNamespace(returncode=0)
        with patch.object(workspace, 'ROOT', dest), isolation.producer('checks', check.project), \
                patch.object(isolation.time, 'sleep', side_effect=available) as pause, \
                patch.object(checks.runner, 'command', side_effect=run) as command:
            row, = checks.execute(check)
            self.assertEqual((row[1], row[3]['queue_s']), (0, pause.call_args.args[0]))
        pause.assert_called_once()
        command.assert_called_once()
        self.assertEqual((state()['consumers'], state()['workloads']), ({}, 2))
        self.outside()

    def test_managed_output_does_not_extend_wait_to_untrusted_or_dual_projects(self):
        dest, state, editor, disk = self.contention()
        work = self.other/'work'
        work.mkdir(mode=0o700)
        with patch.object(workspace, 'ROOT', dest), \
                patch.object(isolation.time, 'sleep', side_effect=AssertionError('unexpected wait')):
            def refused(path, wait=3, reason='overlapping'):
                with self.assertRaisesRegex(ValueError, reason), \
                        isolation.slot('managed', wait=wait, project=path):
                    self.fail('admitted')
            refused(work, 0)
            refused(editor.dest)  # separate managed source and output
            with self.assertRaisesRegex(ValueError, 'overlapping') as direct:
                lifecycle.attach(work, 'managed')
            self.assertIs(type(direct.exception), ValueError)
            original = state()
            for retention in ('disposable', 'warm'):
                lifecycle._save(editor.root, dict(original, retention=retention))
                refused(work)
            lifecycle._save(editor.root, original)
            work.chmod(0o755)
            refused(work)
            work.chmod(0o700)
            private = lifecycle._private
            def another_device(path, **kwargs):
                info = private(path, **kwargs)
                return SimpleNamespace(st_dev=info.st_dev + 1) if path == work else info
            with patch.object(lifecycle, '_private', side_effect=another_device):
                refused(work)
            disk.free = lifecycle.DEFAULTS['minimum_free_bytes'] + lifecycle.DEFAULTS['managed_bytes'] - 1
            refused(work, reason='Minimum free-space reserve')
        self.assertFalse(state()['consumers'])
        self.outside()

    def test_managed_output_cannot_change_ownership_during_a_retry(self):
        dest, state, _, disk = self.contention()
        work = self.other/'work'
        work.mkdir(mode=0o700)
        budget = lifecycle._budget
        def available(delay):
            self.now += delay
            disk.free += lifecycle.DEFAULTS['managed_bytes']
        def race(*args, **kwargs):
            result = budget(*args, **kwargs)
            (work/workspace.SEAL).write_text('{}')
            return result
        with patch.object(workspace, 'ROOT', dest), patch.object(lifecycle, '_budget', side_effect=race), \
                patch.object(isolation.time, 'sleep', side_effect=available) as pause, \
                patch.object(isolation, '_admit', side_effect=AssertionError('enrolled a changed output')), \
                self.assertRaisesRegex(SystemExit, 'replaced'), \
                isolation.slot('managed', wait=3, project=work):
            self.fail('ownership changed')
        pause.assert_called_once()
        self.assertFalse(state()['consumers'])
        self.outside()

    def test_managed_output_keeps_original_source_through_final_admission(self):
        # The independent output inode never changes in these races. Swap
        # the source after _bind or while the scheduler is busy.
        donor, _, _ = self.held_workspace('donor')
        dest, state, _, disk = self.contention()
        work = self.other/'work'
        work.mkdir(mode=0o700)
        seal = dest/workspace.SEAL
        original = seal.read_bytes()
        saved = self.root/'saved'
        free = disk.free
        budget, admit = lifecycle._budget, isolation._admit
        for stage in ('attach', 'queue'):
            for kind in ('directory', 'permissions', 'seal'):
                with self.subTest(stage=stage, kind=kind), ExitStack() as cleanup:
                    def change():
                        if kind == 'directory':
                            dest.rename(saved)
                            cleanup.callback(saved.rename, dest)
                            donor.rename(dest)
                            cleanup.callback(dest.rename, donor)
                        elif kind == 'permissions':
                            dest.chmod(0o755)
                            cleanup.callback(dest.chmod, 0o700)
                        else:
                            seal.write_bytes(original + b' ')
                            cleanup.callback(seal.write_bytes, original)
                    def race(*args, **kwargs):
                        result = budget(*args, **kwargs)
                        if stage == 'attach':
                            change()
                        return result
                    def available(delay):
                        self.now += delay
                        if stage == 'attach':
                            disk.free += lifecycle.DEFAULTS['managed_bytes']
                        else:
                            change()
                    def schedule(*args):
                        return 'busy' if stage == 'queue' and attempts.call_count == 1 else admit(*args)
                    disk.free = free if stage == 'attach' else free + lifecycle.DEFAULTS['managed_bytes']
                    with patch.object(workspace, 'ROOT', dest), patch.object(lifecycle, '_budget', side_effect=race), \
                            patch.object(isolation.time, 'sleep', side_effect=available) as pause, \
                            patch.object(isolation, '_admit', side_effect=schedule) as attempts, \
                            patch.object(isolation, 'run', return_value=0) as command:
                        with self.assertRaisesRegex(SystemExit, 'replaced'):
                            isolation.main(['--resource', 'managed', '--project', str(work), '--wait', '3', 'fixture'])
                        command.assert_not_called()
                    pause.assert_called_once()
                    self.assertFalse(state()['consumers'])
                    self.outside()

    def test_disk_wait_and_scheduler_share_one_expiry(self):
        dest, state, _, disk = self.contention()
        def advance(delay):
            self.now += delay
            disk.free += lifecycle.DEFAULTS['editor_bytes']
        with patch.object(isolation, '_admit', return_value='busy') as admit, \
                patch.object(isolation.time, 'sleep', side_effect=advance), \
                self.assertRaisesRegex(SystemExit, 'wait expired.*busy'), \
                isolation.slot('editor', wait=2, project=dest):
            self.fail('busy')
        admit.assert_called()
        self.assertEqual((self.report()['queue_s'], self.report()['run_s'], state()['consumers']), (2, 0, {}))
        self.assertEqual(self.report()['blocked_s'], {lifecycle.ReservationOverlap.reason: .2, 'busy': 1.8})
        self.outside()

    def test_busy_then_available_must_still_fit_combined_deadline(self):
        dest, state, _, disk = self.contention()
        initial = disk.free
        admit = isolation._admit
        # First 0.2 s releases disk pressure. The first scheduler attempt is
        # busy. The next attempt would acquire a real lease, even if late.
        for name, wait, oversleep, sensor, calls, allowed in (
                ('late wake', .3, .01, 0, 1, False),
                ('exact deadline', .3, 0, 0, 1, False),
                ('slow admission', .5, 0, .101, 2, False),
                ('in time', .5, 0, .099, 2, True)):
            with self.subTest(name=name):
                self.log.seek(0)
                self.log.truncate()
                self.now = 100.
                disk.free = initial
                def advance(delay):
                    self.now += delay
                    if disk.free == initial:
                        disk.free += lifecycle.DEFAULTS['editor_bytes']
                    else:
                        self.now += oversleep
                def available(*args):
                    if attempt.call_count == 1:
                        return 'busy'
                    self.now += sensor
                    return admit(*args)
                expiry = nullcontext() if allowed else self.assertRaisesRegex(SystemExit, 'wait expired.*busy')
                with patch.object(isolation.time, 'sleep', side_effect=advance), \
                        patch.object(isolation, '_admit', side_effect=available) as attempt, \
                        patch.object(isolation, 'run', return_value=0) as command, expiry:
                    isolation.main(['--resource', 'editor', '--project', str(dest), '--wait', str(wait), 'fixture'])
                self.assertEqual((attempt.call_count, command.call_count), (calls, int(allowed)))
                report = self.report()
                self.assertEqual(report['result'], int(not allowed))
                self.assertEqual(report['started_s'] is not None, allowed)
                self.assertEqual(report['queue_s'] < wait, allowed)
                self.assertEqual((state()['consumers'], report['run_s']), ({}, 0))
                self.outside()

    def test_disk_peer_exits_between_snapshot_and_probe(self):
        dest, state, peer, _ = self.contention()
        def exited(pid=None):
            if pid is None:
                return dict(pid=os.getpid(), start='current', boot='same')
            # The real release must be able to enter the gate at this point.
            with patch.object(lifecycle.os, 'getpid', return_value=pid), patch.object(workspace, 'ROOT', peer.dest):
                lifecycle.release(peer, 0)
            return dict(pid=pid, start=None, boot='same')
        with patch.object(lifecycle, '_process', side_effect=exited), \
                patch.object(isolation.time, 'sleep', side_effect=AssertionError('peer already released')), \
                patch.object(lifecycle, '_budget', wraps=lifecycle._budget) as budget, \
                isolation.slot('editor', wait=10, project=dest):
            self.assertEqual(budget.call_count, 2)
            self.assertEqual(len(state()['consumers']), 1)
        self.assertEqual((self.report()['result'], state()['workloads']), (0, 1))
        self.outside()

    def test_disk_unverified_peer_needs_proof_of_exact_release(self):
        dest, state, peer, _ = self.contention()
        record = lifecycle._record(peer.root, peer.dest)
        original = lifecycle._load(record)
        for replaced in (False, True):
            def lost(pid=None):
                if pid and replaced:
                    lifecycle._save(peer.root, dict(original, id='1'*32, consumers={}))
                return dict(pid=pid or os.getpid(), start=None, boot=None)
            with patch.object(lifecycle, '_process', side_effect=lost), \
                    patch.object(isolation.time, 'sleep', side_effect=AssertionError('stale reservation')), \
                    patch.object(lifecycle, '_budget', wraps=lifecycle._budget) as budget, \
                    self.assertRaises(lifecycle.ReservationOverlap), isolation.slot('editor', wait=10, project=dest):
                self.fail('replaced record or stale claim authorized retry')
            budget.assert_called_once()
            self.assertEqual(state()['consumers'], {})
        self.assertFalse(self.log.getvalue())

    def test_disk_expiry_and_cancellation_never_enter_scheduler(self):
        dest, state, _, _ = self.contention()
        for cancel in (False, True):
            self.log.seek(0)
            self.log.truncate()
            started = self.now
            def advance(delay):
                self.now += delay
                if cancel:
                    raise KeyboardInterrupt
            with patch.object(isolation.time, 'sleep', side_effect=advance), \
                    patch.object(isolation, '_admit', side_effect=AssertionError('enrolled')), \
                    self.assertRaises(KeyboardInterrupt if cancel else SystemExit), \
                    isolation.slot('editor', wait=3, project=dest):
                self.fail('entered')
            job = self.report()
            self.assertIn('overlapping', job['reason'])
            self.assertEqual(job['result'], 130 if cancel else 1)
            self.assertAlmostEqual(job['queue_s'], self.now - started)
            if not cancel:
                self.assertEqual(job['queue_s'], 3)
            self.assertEqual((job['run_s'], state()['workloads']), (0, 0))
            self.outside()

    def test_disk_retry_rejects_replacement_before_and_during_last_attach(self):
        dest, state, _, disk = self.contention()
        initial = disk.free
        project = dest/'Crossing'
        saved = self.root/'saved'
        budget = lifecycle._budget
        for during in (False, True):
            disk.free = initial
            def replace():
                project.rename(saved)
                project.mkdir()
            def release(delay):
                self.now += delay
                disk.free += lifecycle.DEFAULTS['editor_bytes']
                if not during:
                    replace()
            def race(*args, **kwargs):
                result = budget(*args, **kwargs)
                if during:
                    replace()
                return result
            with patch.object(isolation.time, 'sleep', side_effect=release) as sleep, \
                    patch.object(lifecycle, '_budget', side_effect=race), \
                    patch.object(isolation, '_admit', side_effect=AssertionError('enrolled replacement')), \
                    self.assertRaisesRegex(SystemExit, 'replaced'), \
                    isolation.slot('editor', wait=10, project=project):
                self.fail('replacement ran')
            sleep.assert_called_once()
            self.assertEqual(state()['consumers'], {})
            project.rmdir()
            saved.rename(project)

    def test_disk_wait_excludes_nontransient_and_untrusted_requests(self):
        dest, _, _, disk = self.contention()
        limits = lifecycle.DEFAULTS
        with patch.object(isolation.time, 'sleep', side_effect=AssertionError('unexpected retry')):
            with self.assertRaises(lifecycle.ReservationOverlap) as refusal:
                lifecycle.attach(dest, 'editor')
            for window in (isolation.slot('measure', wait=10), isolation.workload(wait=10)):
                with patch.object(lifecycle, 'attach', side_effect=refusal.exception), \
                        self.assertRaises(lifecycle.ReservationOverlap), window:
                    self.fail('timing or calibration waited for disk')
            with patch.object(lifecycle, '_process', return_value=dict(pid=os.getpid()+1, start=None, boot=None)), \
                    self.assertRaises(lifecycle.ReservationOverlap), isolation.slot('editor', wait=10, project=dest):
                self.fail('waited for unverified owner')
            for wait, free, error in ((0, disk.free, 'overlapping'),
                                      (10, disk.free - 1, 'Minimum free-space reserve'),
                                      (10, limits['critical_free_bytes'], 'Critical')):
                disk.free = free
                with self.assertRaisesRegex(ValueError, error), isolation.slot('editor', wait=wait, project=dest):
                    self.fail('unexpected admission')
            with patch.dict(os.environ, MERIDIAN_OWNER='unknown'), self.assertRaisesRegex(SystemExit, 'Invalid inherited'), \
                    isolation.slot('editor', wait=10, project=dest):
                self.fail('unexpected owner')
            with patch.object(lifecycle, 'attach', side_effect=ValueError('defer overlapping')), \
                    self.assertRaisesRegex(ValueError, 'overlapping'), isolation.slot('editor', wait=10, project=dest):
                self.fail('matched text instead of error type')
        self.assertFalse(self.log.getvalue())

    def test_cancellation_during_admission_releases_the_pin(self):
        with isolation.maintenance(self.project), patch.object(isolation.time, 'sleep', side_effect=SystemExit(143)):
            with self.assertRaises(SystemExit), isolation.slot('managed', wait=30, project=self.child):
                self.fail('admitted during retirement')
            self.hooks.release.assert_called_once_with(self.token, 143)
        self.outside()

    def test_measurement_and_calibration_do_not_run_maintenance_or_nested_hooks(self):
        for window, resource in ((isolation.slot('measure'), 'measure'),
                                 (isolation.calibration('managed', 1), 'calibration'),
                                 (isolation.workload(), 'calibration')):
            with window:
                with self.assertRaises(BlockingIOError), isolation.maintenance():
                    self.fail('maintenance entered an exclusive window')
                with isolation.producer('batch'), isolation.slot('managed', project=self.project):
                    with self.assertRaises(BlockingIOError), isolation.maintenance(self.other):
                        self.fail('maintenance during a nested job')
                self.hooks.release.assert_not_called()
            self.hooks.attach.assert_called_once_with(isolation.ROOT, resource)
            self.hooks.release.assert_called_once_with(self.token, 0)
            self.hooks.attach.reset_mock()
            self.hooks.release.reset_mock()

    def test_retirement_blocks_timings_and_overlaps_but_not_siblings(self):
        with isolation.maintenance(self.project):
            for request in (isolation.slot('measure'), isolation.workload(),
                            isolation.slot('managed', project=self.child),
                            isolation.slot('managed', project=self.root)):
                with self.assertRaisesRegex(SystemExit, 'wait expired'), request:
                    self.fail('conflicting reservation')
            with self.assertRaises(BlockingIOError), isolation.maintenance(self.child):
                self.fail('double retirement')
            with isolation.slot('managed', project=self.other):
                with self.assertRaises(BlockingIOError), isolation.maintenance(self.other):
                    self.fail('retired an active job')
        self.outside()

    def test_gate_and_external_measurement_are_nonblocking(self):
        with isolation._gate(fcntl.LOCK_EX):
            with self.assertRaisesRegex(BlockingIOError, 'queue gate'), isolation.maintenance():
                self.fail('ignored the queue gate')
        with isolation._open() as old:
            fcntl.flock(old, fcntl.LOCK_EX)
            with self.assertRaisesRegex(BlockingIOError, 'measurement lock'), isolation.maintenance():
                self.fail('ignored the external measurement')
        self.outside()

    def test_guard_protects_queued_requests_then_expired_pin_beats_reused_pid(self):
        # A duplicated descriptor models the inherited file description held
        # by the process-group guard after abrupt termination of its owner.
        for kind, active in (('managed', False), ('managed', True), ('measure', False), ('calibration', False)):
            job = isolation._request(kind, self.project, None, None)
            job['active'] = active
            with isolation._registry() as state:
                with tempfile.NamedTemporaryFile(dir=isolation._directory(), prefix='lease-', delete=False) as pin:
                    fcntl.flock(pin, fcntl.LOCK_EX)
                    job['lease'] = Path(pin.name).name
                    guard = os.dup(pin.fileno())
                if kind == 'calibration':
                    state.setdefault('calibrations', []).append({'lease': job['lease']})
                else:
                    state['jobs'].append(job)
            try:
                with self.assertRaises(BlockingIOError), isolation.maintenance(self.project):
                    self.fail('ignored a surviving guard')
            finally:
                os.close(guard)
            if active:
                with patch.dict(os.environ, MERIDIAN_OWNER=str(os.getpid()), MERIDIAN_TICKET=job['ticket']):
                    with self.assertRaisesRegex(SystemExit, 'Invalid inherited'):
                        isolation.owned(kind, self.project)
            with isolation.maintenance(self.project):
                self.assertEqual([j['resource'] for j in isolation._queue_snapshot()['jobs']], ['maintenance'])
        self.outside()


if __name__ == '__main__':
    unittest.main()
