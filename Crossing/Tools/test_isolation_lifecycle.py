"""Offline scheduler controls. Use private locks, fake sensors and disposable directories.

Run before workspace retirement tests. These checks cost one short Python child
and exercise actual queue/lock semantics. Revisit when scheduler admission,
guard inheritance or workspace attachment ownership changes.
"""
from contextlib import ExitStack, redirect_stderr
import fcntl
import io
import os
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'benchmark'))
import isolation
import test_workspace
import workspace
import workspace_lifecycle as lifecycle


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
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(store)))
        self.enterContext(patch.object(lifecycle, '_process', return_value=dict(pid=os.getpid(), boot=None, start=None)))
        self.enterContext(patch.object(lifecycle.shutil, 'disk_usage', return_value=SimpleNamespace(
            free=lifecycle.DEFAULTS['minimum_free_bytes'] * 2)))
        with patch.object(workspace, 'git', return_value=revision.encode()), patch.object(workspace, 'export', export):
            sealed = workspace.create(dest, revision)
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
        def prepare():
            blocked()
            with isolation.slot('managed', project=dest / 'Crossing'):
                blocked()
            blocked()
            return dest / 'Checks.dll', {}
        def invoke(*_):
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
            with self.assertRaises(BlockingIOError), isolation.maintenance():
                self.fail('ignored the queue gate')
        with isolation._open() as old:
            fcntl.flock(old, fcntl.LOCK_EX)
            with self.assertRaises(BlockingIOError), isolation.maintenance():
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
