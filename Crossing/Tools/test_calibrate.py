"""Disposable fake scheduler and counters only. No hardware trials or live registry."""
from contextlib import contextmanager, nullcontext, redirect_stdout
import copy
import importlib.util
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import types
import unittest
from unittest.mock import Mock, patch


# Load independently even in a process which has already imported the live queue.
queue = types.SimpleNamespace()
sensors = types.SimpleNamespace()
spec = importlib.util.spec_from_file_location('isolated_calibration', Path(__file__).with_name('calibrate.py'))
cal = importlib.util.module_from_spec(spec)
with patch.dict(sys.modules, isolation=queue, isolation_sensors=sensors), patch.object(sys, 'path', sys.path[:]):
    spec.loader.exec_module(cal)

WORKLOAD = """
from pathlib import Path
import hashlib
def command(resource, index, output):
    assert not list(output.iterdir())
    project = Path(__file__).parent / str(index)
    return project, ['/bin/echo', str(index), str(output)], {'SLOT': str(index)}
def digest(resource, index, output):
    result = (output / 'stdout.log').read_bytes()
    return hashlib.sha256(result.split()[0]).hexdigest()
"""
CLI = """
import json, os, subprocess, sys, time
from pathlib import Path
def arg(name): return sys.argv[sys.argv.index('--' + name) + 1]
start = time.monotonic()
assert os.environ['FAKE_TRIAL'] == 'ok' and os.environ['SLOT'] == Path.cwd().name
assert arg('project') == str(Path.cwd()) and float(arg('timeout')) == 123
level = int(os.environ['FAKE_LEVEL'])
if level > 1:
    (Path.cwd() / 'ready').touch()
    while len(list(Path.cwd().parent.glob('*/ready'))) != level:
        if time.monotonic() > start + 2:
            sys.exit(88)
        time.sleep(.01)
time.sleep(.04)
result = subprocess.run(sys.argv[sys.argv.index('--')+1:]).returncode
end = time.monotonic()
print('MERIDIAN_JOB ' + json.dumps(dict(resource=arg('resource'), result=result,
    workers=None, limit=level, queue_s=0, run_s=end-start, started_s=start, ended_s=end)), file=sys.stderr)
sys.exit(result)
"""


@contextmanager
def lease(resource, level, wait, workers):
    with patch.dict(os.environ, FAKE_TRIAL='ok', FAKE_LEVEL=str(level)):
        yield


def sample(previous):
    return dict(ready=previous is not None, degraded=False, cpu_busy_pct=50, memory_free_pct=50,
                used_mib=400, compressed_mib=32, swap_mib=0, gpu_busy_pct=None, disk_busy_pct=3)


class Calibration(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.base = Path(directory.name).resolve()
        self.out = self.base / 'trial'
        self.path = self.base / 'work.py'
        self.path.write_text(WORKLOAD)
        for index in range(4):
            (self.base / str(index)).mkdir()
        wrapper = self.base / 'isolate.py'
        wrapper.write_text(CLI)
        sensors.__file__ = __file__
        sensors.sample = sample
        queue.__file__ = str(wrapper)
        self.lifecycle = self.base / 'workspace_lifecycle.py'
        self.lifecycle.write_text('original')
        queue.SOURCES = (wrapper, Path(sensors.__file__), self.lifecycle)
        queue.hardware = lambda: dict(cpu_count=4, model='test')
        queue.MIN_GAIN, queue.MAX_SCATTER = 1.05, .25
        queue.calibration_stamp = lambda name, row: 'fake-proof'
        queue.WORKERS = {}
        queue.COST = dict(light=(1, 20, 0))
        def capacity(resource, limit, workers, host):
            if resource != 'light' or workers != 1 or limit > host['cpu_count']:
                raise ValueError('Invalid fixture reservation')
        queue.require_capacity = Mock(side_effect=capacity)
        queue.warm = lambda data: data['cpu_busy_pct'] > 80
        queue.calibration = lease
        self.held = set()
        queue.producers = lambda _: nullcontext((self.held.add, {}))
        def install(profile, only, verify_source):
            verify_source()
            return profile
        queue.install_profile = Mock(side_effect=install)
        queue.load_profile = lambda: dict(resources={'other': {'preserved': True}})
        queue.validate_profile = Mock(side_effect=lambda profile: profile)
        self.args = ['--adapter', str(self.path)]
        self.now = 10
        self.elapsed = lambda *_: 1
        self.modify = lambda *_: None

    def cli(self, *args):
        with redirect_stdout(io.StringIO()):
            return cal.main([*self.args, *args])

    # The handoff from inventory to dispatch once hid a 72 s managed wait.
    # Keep the real queue clock and overlap conventions in sync with isolation.
    def test_timeline_accounts_for_preparation_and_overlap(self):
        boot = '1234567890abcdef1234567890abcdef'
        def job(resource, start, stop, wait, *, identity=boot):
            row = dict(resource=resource, result=0, started_s=start, ended_s=stop,
                       queue_s=wait, run_s=round(stop - start, 4))
            if identity is not None:
                row['boot'] = identity
            return 'MERIDIAN_JOB ' + json.dumps(row) + '\n'

        first = self.base / 'prepare.log'
        second = self.base / 'dispatch.log'
        first.write_text('prepare\n' + job('managed', 73, 74, 72))
        second.write_text(job('native', 75, 78, 5) + job('editor', 81, 82, 1))
        args = ['--timeline', 'prepare=' + str(first), 'dispatch=' + str(second)]
        with redirect_stdout(io.StringIO()) as out:
            self.assertEqual(cal.main(args), 0)
        result = json.loads(out.getvalue())
        items = result['observed']
        self.assertEqual((items['jobs'], items['queue_s'], items['run_s']), (3, 78, 5))
        self.assertEqual((items['queue_wall_s'], items['overlap_s'], items['occupied_s']), (75, 1, 79))
        self.assertEqual((result['span_s'], result['unobserved_s']), (81, 2))
        ordered_editor = json.loads(job('editor', 81, 82, 1).removeprefix('MERIDIAN_JOB '))
        second.write_text('MERIDIAN_JOB ' + json.dumps(ordered_editor, sort_keys=True) + '\n'
                          + job('native', 75, 78, 5))
        equivalent = cal.timeline([args[2], args[1]])
        for key in ('observed', 'span_s', 'unobserved_s', 'failed'):
            self.assertEqual(equivalent[key], result[key])
        with self.assertRaisesRegex(ValueError, 'Repeated'):
            cal.main(args + ['copy=' + str(first)])
        for bad in ('', 'MERIDIAN_JOB {}', 'MERIDIAN_JOB {', job('light', 5, 4, 0),
                    job('', 5, 6, 0), job('light', 1, 2, 5)):
            second.write_text(bad)
            with self.assertRaises(ValueError):
                cal.main(args)
        for identity in (None, 'malformed'):
            second.write_text(job('native', 75, 78, 5, identity=identity))
            with self.assertRaisesRegex(ValueError, 'Missing or invalid scheduler boot identity'):
                cal.main(args)
        other_boot = 'abcdef1234567890abcdef1234567890'
        for duplicate in (boot, other_boot):
            record = job('native', 75, 78, 5)
            second.write_text(record.replace('MERIDIAN_JOB {', 'MERIDIAN_JOB {"boot": ' + json.dumps(duplicate) + ', ', 1))
            with self.subTest(duplicate=duplicate), self.assertRaisesRegex(ValueError, 'Duplicate boot'):
                cal.main(args)
        second.write_text(job('native', 75, 78, 5) + job('editor', 81, 82, 1, identity=other_boot))
        with self.assertRaisesRegex(ValueError, 'Scheduler boot differs in dispatch'):
            cal.main(args)
        second.write_text(job('editor', 81, 82, 1, identity=other_boot))
        with self.assertRaisesRegex(ValueError, 'Scheduler boot differs in dispatch'):
            cal.main(args)
        second.write_text('MERIDIAN_JOB ' + json.dumps(dict(resource='managed', result=1, boot=boot,
                            started_s=None, ended_s=None, queue_s=7, run_s=0)))
        failed = cal.timeline(['blocked=' + str(second)])
        self.assertEqual((failed['observed']['unplaced'], failed['observed']['queue_s'], failed['failed']),
                         (1, 7, 1))
        self.assertIsNone(failed['span_s'])
        queue.install_profile.assert_not_called()

    def test_launch_fake_cli_and_no_implicit_install(self):
        self.assertEqual(self.cli('--out', str(self.out), '--resource', 'light', '--levels', '1,2',
                                  '--jobs', '2', '--repeats', '1', '--timeout', '123'), 0)
        report = self.read()
        self.assertEqual([r['peak_concurrency'] for r in report['levels']], [[1], [2]])
        row = report['levels'][0]
        self.assertTrue(row['matched'])
        self.assertGreater(row['wall_s'], row['run_s'])
        self.assertGreater(row['run_s'], 0)
        self.assertIsNone(report['candidate'])
        self.assertIsNone(row['peak_gpu_busy_pct'])
        with self.assertRaises(ValueError):
            self.cli('--promote', str(self.out))
        queue.install_profile.assert_not_called()

    def read(self):
        return json.loads((self.out / 'report.json').read_text())

    def simulate(self, plan, root, batch):
        start = self.now
        self.assertTrue(all(Path(job['project']) in self.held for job, _, _ in batch))
        repeat = int(Path(batch[0][0]['output']).parent.name.split('-')[1])
        level = len(batch)
        self.now += self.elapsed(level, repeat)
        for job, argv, _ in batch:
            output = root / job['output']
            job['exit'] = 0
            receipt = dict(started_s=start + .05, ended_s=self.now - .05, workers=None, resource='light',
                           result=0, limit=level, run_s=self.now - start - .1, queue_s=.04)
            self.modify(job, receipt, output)
            (output / 'stdout.log').write_text(argv[1])
            (output / 'stderr.log').write_text('MERIDIAN_JOB ' + json.dumps(receipt) + '\n')

    @contextmanager
    def monitor(self):
        yield dict(samples=[sample(None), sample(True) | dict(used_mib=440, compressed_mib=35)],
                   wakeups=7, max_lag_ms=2)

    def trial(self, levels=(1, 2), repeats=2):
        clock = types.SimpleNamespace(monotonic=lambda: self.now)
        with (patch.object(cal, 'wave', self.simulate), patch.object(cal, 'time', clock),
              patch.object(cal, 'monitor', self.monitor)):
            return cal.trial(self.path, self.out, resource='light', levels=list(levels), repeats=repeats,
                             jobs=max(levels), workers=1)

    def test_qualify_review_promote_and_preserve_other_classes(self):
        report = self.trial()
        self.assertEqual(report['fingerprints']['adapter'], cal.fingerprint(self.path))
        self.assertIsNone(report['stop'])
        self.assertEqual(report['candidate'], dict(matched=True, workers=1, limit=2,
                                                  serial_per_min=60, parallel_per_min=120))
        parallel = report['levels'][1]
        self.assertEqual(parallel['peak_used_mib'], 440)
        self.assertEqual(parallel['compressed_growth_mib'], 3)
        self.assertEqual(parallel['peak_concurrency'], [2, 2])
        self.assertAlmostEqual(parallel['transport_s'], .12)
        load = cal.adapter
        def replace_equivalently(path, source):
            replacement = path.with_name('equivalent.py')
            replacement.write_bytes(source)
            replacement.replace(path)
            return load(path, source)
        with patch.object(cal, 'adapter', side_effect=replace_equivalently):
            self.assertEqual(self.cli('--review', str(self.out)), 0)
        queue.install_profile.assert_not_called()
        self.assertEqual(self.cli('--promote', str(self.out)), 0)
        current = queue.install_profile.call_args.args[0]
        self.assertEqual(current['resources']['other'], {'preserved': True})
        row = current['resources']['light']
        self.assertEqual({k: row[k] for k in report['candidate']}, report['candidate'])
        self.assertEqual(row['serial'], [60, 60])
        self.assertEqual(row['parallel'], [120, 120])
        self.assertEqual(queue.install_profile.call_args.kwargs['only'], 'light')
        self.assertTrue(callable(queue.install_profile.call_args.kwargs['verify_source']))
        self.assertEqual(current['hardware'], queue.hardware())

    def test_wide_candidate_still_requires_equivalence_and_measured_overlap(self):
        scheduler_path = str(Path(__file__).resolve().parents[2] / 'benchmark')
        with patch.object(sys, 'path', [scheduler_path, *sys.path]):
            import isolation as scheduler
        host = dict(cpu_count=18, memory_mib=49152)
        with patch.object(cal, 'isolation', scheduler):
            self.assertEqual(cal.controls(host, 'light', [1, 54], 54)['levels'], [1, 54])
            with self.assertRaisesRegex(ValueError, 'maximum 54'):
                cal.controls(host, 'light', [1, 55], 55)

        queue.hardware = lambda: dict(cpu_count=32, model='test')
        for index in range(4, 25):
            (self.base / str(index)).mkdir()
        report = self.trial((1, 25))
        queue.require_capacity.assert_called_once_with('light', 25, 1, queue.hardware())
        self.assertEqual(report['candidate']['limit'], 25)
        self.assertEqual(report['levels'][-1]['peak_concurrency'], [25, 25])
        altered = copy.deepcopy(report['runs'])
        altered[-1]['jobs'][0]['digest'] = 'b' * 64
        decision = cal.assess(report['controls'], altered)
        self.assertIn('drift', decision['stop'])
        self.assertIsNone(decision['candidate'])
        queue.install_profile.assert_not_called()

    def test_review_rechecks_provenance_raw_jobs_and_summary(self):
        report = self.trial()
        for change in (lambda r: r['hardware'].update(cpu_count=9), lambda r: r['runs'].pop(),
                       lambda r: r['candidate'].update(limit=4),
                       lambda r: r['runs'][1]['jobs'][0].update(output='../victim'),
                       lambda r: r['runs'][2]['jobs'][0].update(digest='b' * 64),
                       lambda r: r['runs'][2]['jobs'][0]['receipt'].update(queue_s=.3)):
            altered = copy.deepcopy(report)
            change(altered)
            (self.out / 'report.json').write_text(json.dumps(altered))
            with self.assertRaises(ValueError):
                self.cli('--promote', str(self.out))
        (self.out / 'report.json').write_text(json.dumps(report))
        self.path.write_text(WORKLOAD + '\n# different workload')
        with self.assertRaisesRegex(ValueError, 'Different host'):
            self.cli('--promote', str(self.out))
        self.path.write_text(WORKLOAD)
        load = cal.adapter
        def replace_during_import(path, source):
            path.write_text("raise AssertionError('substituted source ran')\n")
            return load(path, source)
        with patch.object(cal, 'adapter', side_effect=replace_during_import):
            with self.assertRaisesRegex(ValueError, 'adapter changed during use'):
                self.cli('--promote', str(self.out))
        self.path.write_text(WORKLOAD)

        evidence = cal.evidence
        def change_during_review(*args):
            result = evidence(*args)
            self.path.write_text(WORKLOAD + '\n# changed during review')
            return result
        with patch.object(cal, 'evidence', side_effect=change_during_review):
            with self.assertRaisesRegex(ValueError, 'adapter changed during use'):
                self.cli('--promote', str(self.out))
        self.path.write_text(WORKLOAD)

        scheduler_path = str(Path(__file__).resolve().parents[2] / 'benchmark')
        with patch.object(sys, 'path', [scheduler_path, *sys.path]):
            import isolation as scheduler

        @contextmanager
        def registry_after_wait():
            self.path.write_text(WORKLOAD + '\n# changed while waiting for the registry')
            yield

        with (patch.object(queue, 'install_profile', scheduler.install_profile),
              patch.object(scheduler, '_registry', registry_after_wait),
              patch.object(scheduler, '_directory', return_value=self.base),
              patch.object(scheduler, '_profile', return_value=queue.load_profile()),
              patch.object(scheduler, 'validate_profile', side_effect=lambda value: value),
              patch.object(scheduler, '_save') as save):
            with self.assertRaisesRegex(ValueError, 'adapter changed during use'):
                self.cli('--promote', str(self.out))
        save.assert_not_called()
        self.path.write_text(WORKLOAD)

        self.path.write_text(f"from pathlib import Path\nPath(__file__).write_text({WORKLOAD!r})\n" + WORKLOAD)
        invalid = self.base / 'import-drift'
        with patch.object(cal, 'measure') as measure:
            with self.assertRaisesRegex(ValueError, 'adapter changed during use'):
                cal.trial(self.path, invalid, resource='light', levels=[1], jobs=1)
        measure.assert_not_called()
        self.assertFalse(invalid.exists())

        unpublished = self.base / 'unpublished-drift'
        write = Path.write_text
        def change_after_staging(path, text, *args, **kwargs):
            result = write(path, text, *args, **kwargs)
            if path == unpublished / '.report.tmp':
                write(self.path, WORKLOAD + '\n# changed after report staging')
            return result
        with patch.object(self, 'out', unpublished), patch.object(Path, 'write_text', change_after_staging):
            with self.assertRaisesRegex(ValueError, 'adapter changed during use'):
                self.trial()
        self.assertFalse((unpublished / 'report.json').exists())
        self.assertFalse((unpublished / '.report.tmp').exists())
        self.path.write_text(WORKLOAD)
        self.lifecycle.write_text('changed')
        with self.assertRaisesRegex(ValueError, 'Different host'):
            self.cli('--promote', str(self.out))
        self.lifecycle.write_text('original')
        (self.out / report['runs'][2]['jobs'][0]['output'] / 'stdout.log').write_text('changed')
        with self.assertRaisesRegex(ValueError, 'Changed job'):
            self.cli('--promote', str(self.out))
        queue.install_profile.assert_not_called()

    def test_review_rejects_changed_manifest_even_with_identical_semantics(self):
        self.modify = lambda _, __, output: (output / 'outcome.json').write_text('{"files":["proof"]}')
        report = self.trial()
        self.cli('--review', str(self.out))
        path = self.out / report['runs'][0]['jobs'][0]['output'] / 'outcome.json'
        path.write_text('{"files":[]}')
        with self.assertRaisesRegex(ValueError, 'Changed job'):
            self.cli('--promote', str(self.out))
        path.unlink()
        with self.assertRaisesRegex(ValueError, 'Changed job'):
            self.cli('--promote', str(self.out))
        queue.install_profile.assert_not_called()

    def test_timeout_backoff(self):
        def expire(job, receipt, _):
            if receipt['limit'] == 2:
                job['exit'] = receipt['result'] = 124
        self.modify = expire
        report = self.trial((1, 2, 4))
        self.assertEqual(len(report['runs']), 3)
        self.assertEqual(report['levels'][-1]['timeouts'], 2)
        self.assertEqual(report['levels'][-1]['skipped'], 2)
        self.assertEqual(report['levels'][-1]['timeout_rate'], 1)
        self.assertIsNone(report['candidate'])

    def test_missing_and_substituted_work_cannot_qualify(self):
        report = self.trial()
        with self.assertRaisesRegex(ValueError, 'No calibration'):
            cal.assess(report['controls'], [])
        for change in (lambda jobs: jobs.clear(), lambda jobs: jobs.pop(),
                       lambda jobs: jobs.reverse(), lambda jobs: jobs.append(jobs[0]),
                       lambda jobs: jobs[0].update(jobs[1]),
                       lambda jobs: jobs[1].update(index=0),
                       lambda jobs: jobs[1].update(project=jobs[0]['project'])):
            altered = copy.deepcopy(report['runs'])
            change(altered[-1]['jobs'])
            with self.assertRaises(ValueError):
                cal.assess(report['controls'], altered)

    def test_invalid_receipts_and_worker_controls(self):
        def unknown_worker(job, receipt, _):
            receipt.update(workers=1)
        self.modify = unknown_worker
        report = self.trial()
        self.assertEqual(report['levels'][0]['errors'], 2)
        self.assertIn('Unexpected scheduler receipt', report['runs'][0]['jobs'][0]['error'])
        self.out = self.base / 'missing'
        queue.WORKERS = dict(light=1)
        report = self.trial()
        self.assertIsNotNone(report['candidate'])
        (self.out / report['runs'][0]['jobs'][0]['output'] / 'stderr.log').write_text('')
        with self.assertRaisesRegex(ValueError, 'Changed job'):
            self.cli('--promote', str(self.out))
        queue.install_profile.assert_not_called()

    def test_output_drift_stops_increases(self):
        self.path.write_text(WORKLOAD.replace("return hashlib", "if 'level-2' in str(output): return 'a'*64\n    return hashlib"))
        report = self.trial((1, 2, 4))
        self.assertIn('drift', report['stop'])
        self.assertEqual(report['levels'][-1]['differences'], 4)
        self.assertIsNone(report['candidate'])

    def test_headroom_and_overlap(self):
        report = self.trial()
        plan, runs = report['controls'], report['runs']
        for update in (dict(cpu_busy_pct=95), dict(ready=False), dict(degraded=True)):
            altered = copy.deepcopy(runs[:3])
            altered[-1]['host']['samples'][-1].update(update)
            self.assertIn('headroom', cal.assess(plan, altered)['stop'])
        midpoint = runs[2]['start_s'] + .5
        runs[2]['jobs'][0]['receipt'].update(ended_s=midpoint, run_s=.45)
        runs[2]['jobs'][1]['receipt'].update(started_s=midpoint, run_s=.45)
        self.assertIn('concurrency', cal.assess(plan, runs[:3])['stop'])

    def test_scatter_and_flat_throughput(self):
        self.elapsed = lambda level, repeat: 2 if level == 4 else 1
        report = self.trial((1, 2, 4))
        self.assertIn('gain', report['stop'])
        self.assertEqual(report['candidate']['limit'], 2)
        self.out = self.base / 'scatter'
        self.elapsed = lambda level, repeat: 1 + .8 * repeat if level == 2 else 1
        self.assertIn('scatter', self.trial()['stop'])

    def test_reject_invalid_controls_reused_output_and_aliases(self):
        opts = dict(resource='light', levels=[1, 2], jobs=2)
        for change in (dict(levels=[2]), dict(levels=[1, 2, 2]), dict(levels=[1, 3, 2]), dict(levels=[1, 5]),
                       dict(jobs=1), dict(wait=-1), dict(timeout=float('nan')), dict(workers=2),
                       dict(workers=5), dict(repeats=0)):
            with self.assertRaises(ValueError):
                cal.controls(queue.hardware(), **(opts | change))
        with self.assertRaises(FileExistsError):
            cal.output_root(self.base, create=True)
        output = cal.output_root(self.out, create=True)
        self.assertEqual(output, self.out)
        self.assertEqual(cal.output_root(output), output)
        alias = self.base / 'alias'
        alias.symlink_to(output, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, 'unlinked trial directory'):
            cal.output_root(alias)
        output.chmod(0o755)
        with self.assertRaisesRegex(ValueError, 'owned private trial directory'):
            cal.output_root(output)
        self.out = self.base / 'overlap'
        self.path.write_text(WORKLOAD.replace('parent / str(index)', "parent / '0'"))
        with self.assertRaisesRegex(ValueError, 'Overlapping'):
            self.trial()


if __name__ == '__main__':
    unittest.main()
