"""Cheap private fixtures for ownership, failed recovery and legitimate retirement.

Workspace and scheduler owners run these with the existing Tools checks before
changing pin, process, archive, cache or policy contracts. Protect users' inputs
and historical evidence against false idleness. Exercise both refusals and
eligible neighbors. No engine, actual job registry or existing scratch trees.
"""
from contextlib import nullcontext
import fcntl
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest import mock

import workspace as ws
import workspace_archive as archive
import workspace_lifecycle as life


class Ownership(unittest.TestCase):
    def setUp(self):
        self.directory = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = self.directory/'registry'
        self.dest = self.directory/'workspace'
        self.enterContext(mock.patch.object(ws, 'ROOT', self.directory/'source-checkout'))
        self.key = 'Crossing/Tools/worker.py'
        self.enterContext(mock.patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.root)))
        self.maintenance = self.enterContext(mock.patch.object(life, '_maintenance', return_value=nullcontext()))
        self.idle = self.enterContext(mock.patch.object(life, '_quiescent'))
        self.enterContext(mock.patch.object(archive, '_tree', return_value=('a'*40, {})))
        self.enterContext(mock.patch.object(archive, '_blobs', return_value=nullcontext()))
        self.enterContext(mock.patch.object(life, '_process', side_effect=lambda:
                                            dict(pid=os.getpid(), start='epoch', boot='boot')))
        self.now = 10_000
        self.enterContext(mock.patch.object(life.time, 'time', side_effect=lambda: self.now))
        self.policy = life.home()/'policy.json'
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0)

    def set_policy(self, **values):
        self.policy.write_text(json.dumps(values))
        self.policy.chmod(0o600)

    def create(self, retention='disposable', *, path=None, **options):
        def export(stage, revision):
            file = stage/self.key
            file.parent.mkdir(parents=True)
            file.write_text('sealed')
            file.chmod(0o700)
            return {self.key: ws.sha(file)}
        with mock.patch.object(ws, 'git', return_value=b'a'*40), mock.patch.object(ws, 'export', export):
            return ws.create(path or self.dest, 'HEAD', retention=retention, **options)

    def state(self, path=None):
        return life._load(life._record(self.root, path or self.dest))

    def test_default_hold_and_reuse(self):
        self.assertIsNone(life.attach(self.directory, 'unmanaged'))
        self.assertIsNone(life.release(None, 1))
        created = self.create('held')
        token = life.attach(self.dest/'Crossing', 'editor')
        self.assertEqual(self.state()['consumers'][token.key]['workload'], 'editor')
        life.release(token, 0)
        self.now += 10_000
        self.assertFalse(life.recover()['retired'])
        self.assertTrue(self.dest.is_dir())
        self.assertEqual(self.state()['status'], 'completed')
        first = life.retire(self.dest, created['owner'])
        self.assertFalse(self.dest.exists())
        self.assertTrue(first['archive']['verified'])
        self.assertTrue(life.retire(self.dest, created['owner'])['already_retired'])

    def test_final_consumer_shipping_source_and_failed_logs(self):
        self.create()
        primary = life.attach(self.dest/'Crossing', 'managed')
        secondary = life.attach(self.dest, 'light')
        logs = self.dest/'Crossing/Logs/import.log'
        logs.parent.mkdir()
        logs.write_text('failed import')
        cache = self.dest/'Crossing/Library/ArtifactDB'
        cache.parent.mkdir()
        cache.write_text('reproducible')
        life.release(secondary, 1)
        self.assertTrue(self.dest.exists())
        with self.assertRaises(BlockingIOError):
            life.retire(self.dest, self.state()['owner'])
        result = life.release(primary, 0)
        self.assertEqual(len(result['retired']), 1, result)
        item = self.state()
        self.assertEqual((item['workloads'], item['failures'], item['status']), (2, 1, 'retired'))
        original = self.directory/'restored'
        archive.restore(self.root/'archive', item['archive']['name'], original)
        self.assertEqual((original/'Crossing/Logs/import.log').read_text(), 'failed import')
        self.assertEqual((original/self.key).read_text(), 'sealed')
        self.assertTrue((original/self.key).stat().st_mode & 0o100)
        self.assertFalse((original/'Crossing/Library').exists())

    def test_held_after_creator_death_and_disposable_grace(self):
        self.create()
        self.create('held', path=self.directory/'needed')
        self.assertFalse(life.recover()['retired'])
        self.now += life.DEFAULTS['grace_s']
        self.idle.side_effect = ValueError('Active consumer')
        blocked = life.recover()
        self.assertEqual(blocked['protected'][0]['reason'], 'Active consumer')
        self.idle.side_effect = None
        self.assertFalse(life.recover()['retired'])
        self.now += life.DEFAULTS['retry_s']
        self.assertEqual(len(life.recover()['retired']), 1)
        self.assertTrue((self.directory/'needed').is_dir())

    def test_live_crash_guard_pins_even_if_parent_disappears(self):
        self.create()
        token = life.attach(self.dest, 'managed')
        guard = os.dup(token.pin.fileno())
        token.pin.close()
        self.now += 60
        try:
            self.assertTrue(life.recover()['protected'])
            self.assertTrue(self.dest.exists())
        finally:
            os.close(guard)
        self.now += 900
        self.assertTrue(life.recover()['retired'])
        self.assertEqual(self.idle.call_args_list[0].args[1][0]['pid'], os.getpid())

    def test_readers_and_measurement_defer_reclamation(self):
        self.create()
        with ws.lease(self.dest, None, read_only=True):
            self.assertTrue(life.release(life.attach(self.dest, 'light'), 0)['protected'])
        self.now += 900
        self.maintenance.side_effect = BlockingIOError('Measurement reserved')
        self.assertIn('Measurement', life.recover()['protected'][0]['reason'])
        self.idle.assert_not_called()
        self.now += 900
        self.maintenance.side_effect = None
        self.assertTrue(life.recover()['retired'])

    def test_source_and_reviewed_changes(self):
        result = self.create('held')
        changed = self.dest/self.key
        changed.write_text('uncommitted')
        new = self.dest/'scratch.txt'
        new.write_text('preserve')
        with self.assertRaisesRegex(ValueError, 'Unreviewed'):
            life.retire(self.dest, result['owner'])
        self.assertEqual(changed.read_text(), 'uncommitted')
        approval = self.directory/'reviewed.json'
        approval.write_text(json.dumps({self.key: ws.sha(changed), new.name: ws.sha(new)}))
        outcome = ws.main(['remove', str(self.dest), '--owner', result['owner'], '--approve-inputs', str(approval)])
        restored = self.directory/'recovered'
        archive.restore(self.root/'archive', outcome['archive']['name'], restored)
        self.assertEqual((restored/self.key).read_text(), 'uncommitted')
        self.assertEqual((restored/'scratch.txt').read_text(), 'preserve')

    def test_missing_or_damaged_metadata_and_replaced_seal(self):
        result = self.create()
        record = life._record(self.root, self.dest)
        private = record.read_bytes()
        record.write_text('{}')
        self.assertTrue(life.recover()['protected'])
        record.unlink()
        with self.assertRaisesRegex(ValueError, 'Missing lifecycle'):
            life.retire(self.dest, result['owner'])
        with self.assertRaisesRegex(ValueError, 'missing lifecycle'):
            life.retire(self.dest, result['owner'], legacy_sha256=ws.sha(self.dest/ws.SEAL))
        record.write_bytes(private)
        record.chmod(0o600)
        with (self.dest/ws.SEAL).open('a') as stream:
            stream.write(' ')
        with self.assertRaisesRegex(ValueError, 'Changed workspace'):
            life.retire(self.dest, result['owner'])
        self.assertTrue(self.dest.exists())

    def test_legacy_requires_separate_seal_digest_and_exact_owner(self):
        result = self.create('held')
        file = self.dest/ws.SEAL
        legacy = json.loads(file.read_bytes())
        legacy.pop('lifecycle')
        file.write_text(json.dumps(legacy))
        life._record(self.root, self.dest).unlink()
        with self.assertRaisesRegex(ValueError, 'Wrong legacy'):
            life.retire(self.dest, result['owner'], legacy_sha256='0'*64)
        with self.assertRaisesRegex(ValueError, 'Wrong workspace'):
            life.retire(self.dest, '0'*32, legacy_sha256=ws.sha(file))
        self.assertTrue(life.retire(self.dest, result['owner'], legacy_sha256=ws.sha(file))['archive']['verified'])

    def test_links_in_generated_directories_and_bad_neighbor(self):
        result = self.create()
        needed = self.directory/'external'
        needed.write_text('safe')
        target = self.dest/'Crossing/Library/Cache'
        target.parent.mkdir()
        target.symlink_to(needed)
        with self.assertRaisesRegex(ValueError, 'Linked'):
            life.retire(self.dest, result['owner'])
        self.create(path=self.directory/'neighbor')
        self.now += 60
        summary = life.recover()
        self.assertEqual((len(summary['retired']), len(summary['protected'])), (1, 1))
        self.assertTrue(target.is_symlink())
        self.assertEqual(needed.read_text(), 'safe')

    def test_archive_failure_and_no_new_consumers_while_retiring(self):
        result = self.create('held')
        with mock.patch.object(archive, 'pack', side_effect=ValueError('damaged')):
            with self.assertRaisesRegex(ValueError, 'damaged'):
                life.retire(self.dest, result['owner'])
        self.assertTrue((self.dest/self.key).exists())
        real = archive.pack
        def interleaving(*args, **kwargs):
            with self.assertRaises(BlockingIOError):
                life.attach(self.dest, 'editor')
            with self.assertRaises(BlockingIOError):
                life.retire(self.dest, result['owner'])
            return real(*args, **kwargs)
        with mock.patch.object(archive, 'pack', side_effect=interleaving):
            life.retire(self.dest, result['owner'])
        self.assertFalse(self.dest.exists())

    def test_partial_removal_and_corrupt_recovery(self):
        result = self.create('held')
        def fail_after_one(path, *_):
            (path/ws.SEAL).unlink()
            raise InterruptedError('crash')
        with mock.patch.object(life, '_remove', side_effect=fail_after_one), self.assertRaises(InterruptedError):
            life.retire(self.dest, result['owner'])
        item = self.state()
        self.assertEqual(item['status'], 'retiring')
        tomb = life._tomb(self.dest, item)
        self.assertTrue((tomb/self.key).exists())
        obj = next((self.root/'archive/objects').glob('*.zst'))
        saved = obj.read_bytes()
        obj.chmod(0o600)
        obj.write_bytes(b'damaged')
        self.assertTrue(life.recover()['protected'])
        self.assertTrue(tomb.exists())
        obj.write_bytes(saved)
        obj.chmod(0o400)
        self.now += 900
        self.assertTrue(life.recover()['retired'])
        self.assertFalse(tomb.exists())

    def test_replaced_tomb_and_new_files_are_protected(self):
        result = self.create()
        with mock.patch.object(life, '_remove', side_effect=InterruptedError), self.assertRaises(InterruptedError):
            life.retire(self.dest, result['owner'])
        tomb = life._tomb(self.dest, self.state())
        original = self.directory/'moved'
        tomb.rename(original)
        tomb.mkdir(mode=0o700)
        self.assertTrue(life.recover()['protected'])
        tomb.rmdir()
        original.rename(tomb)
        extra = tomb/'must survive'
        extra.write_text('unexpected')
        self.now += 900
        self.assertTrue(life.recover()['protected'])
        self.assertEqual(extra.read_text(), 'unexpected')

    def test_budget_refusals_do_not_kill_live_jobs(self):
        self.create('held')
        token = life.attach(self.dest, 'managed', 20)
        self.set_policy(minimum_free_bytes=80, critical_free_bytes=40)
        with mock.patch.object(life.shutil, 'disk_usage', return_value=mock.Mock(free=100)):
            with self.assertRaisesRegex(ValueError, 'defer overlapping'):
                life.attach(self.dest, 'managed', 5)
            with self.assertRaisesRegex(ValueError, 'Critical free-space'):
                self.create(path=self.directory/'unaffordable', estimate=100)
        self.assertIn(token.key, self.state()['consumers'])
        life.release(token, 0)
        self.assertFalse(self.state()['consumers'])
        self.assertFalse(list(self.directory.glob('.sealing-*')))
        self.set_policy(retry_s=0)
        with self.assertRaises(ValueError):
            life.budget(self.directory)

    def test_only_transient_single_held_contention_is_distinguished(self):
        # At the scratch boundary a pending reservation can clear the
        # pressure. A one-byte residual excess still requires intervention.
        self.create('held')
        neighbor = self.directory/'neighbor'
        self.create('held', path=neighbor)
        peer = life.attach(neighbor, 'editor')
        self.addCleanup(life.release, peer, 0)
        total = self.state()['allocated'] + self.state(neighbor)['allocated'] + life.DEFAULTS['editor_bytes']
        def denied(path, retryable):
            with self.assertRaisesRegex(ValueError, 'overlapping') as caught:
                life.attach(path, 'editor')
            self.assertEqual(isinstance(caught.exception, life.ReservationOverlap), retryable)
            return caught.exception
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0, intervention_bytes=total)
        refusal = denied(self.dest, True)
        with self.assertRaises(life.ReservationOverlap):  # Same process cannot wait for itself.
            refusal.wait_needed()
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0, intervention_bytes=total-1)
        denied(self.dest, False)
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0, intervention_bytes=total)
        with mock.patch.object(ws, 'ROOT', neighbor):
            denied(self.dest, False)  # Separate source pin.
            denied(self.directory, False)  # External, unsealed project.
        original = self.state()
        for retention in ('warm', 'disposable'):
            life._save(self.root, dict(original, retention=retention))
            denied(self.dest, False)
        life._save(self.root, original)
        self.assertEqual(self.state()['workloads'], 0)
        self.assertEqual(list(self.state(neighbor)['consumers']), [peer.key])

    def test_creation_waits_for_live_editor_outside_gate_and_rechecks_budget(self):
        # Keep the scratch ceiling intact. The new capture fits only after
        # another process's Editor releases its growth reservation.
        self.create('held')
        editor = life.attach(self.dest, 'editor')
        child = self.directory/'capture'
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0,
                        intervention_bytes=self.state()['allocated'] + life.DEFAULTS['editor_bytes'])
        who = dict(pid=os.getpid()+1, boot='boot', start='epoch')
        item = self.state()
        item['consumers'][editor.key]['process'] = who
        life._save(self.root, item)
        ticks = [0.]
        def finish(delay):
            ticks[0] += delay
            with life._lock(self.root/'gate', fcntl.LOCK_EX | fcntl.LOCK_NB):
                self.assertFalse(life._record(self.root, child).exists())
                self.assertFalse(child.exists())
            with mock.patch.object(life.os, 'getpid', return_value=who['pid']):
                life.release(editor, 0)
        with mock.patch.object(life, '_process', side_effect=lambda pid=None: who if pid else
                               dict(pid=os.getpid(), boot='boot', start='epoch')), \
                mock.patch.object(life.time, 'monotonic', side_effect=lambda: ticks[0]), \
                mock.patch.object(life.time, 'sleep', side_effect=finish):
            result = self.create('held', path=child, wait=2)
        self.assertGreater(result['storage_wait_s'], 0)
        self.assertEqual(result['storage_wait_s'], ticks[0])
        self.assertEqual(self.state(child)['status'], 'ready')
        self.assertEqual(self.state(child)['reserve'], 0)
        self.assertFalse(self.state()['consumers'])

    def test_creation_never_waits_on_self_or_admits_after_timeout(self):
        self.create('held')
        editor = life.attach(self.dest, 'editor')
        self.addCleanup(life.release, editor, 0)
        child = self.directory/'capture'
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0,
                        intervention_bytes=self.state()['allocated'] + life.DEFAULTS['editor_bytes'])
        for wait in (0, 2):
            with mock.patch.object(life.time, 'sleep', side_effect=AssertionError('self wait')), \
                    self.assertRaisesRegex(ValueError, 'overlapping'):
                self.create('held', path=child, wait=wait)
        ticks = [0.]
        def pause(delay):
            ticks[0] += delay
        with mock.patch.object(life.ReservationOverlap, 'wait_needed', return_value=True), \
                mock.patch.object(life.time, 'monotonic', side_effect=lambda: ticks[0]), \
                mock.patch.object(life.time, 'sleep', side_effect=pause), \
                self.assertRaisesRegex(ValueError, 'wait expired'):
            self.create('held', path=child, wait=.3)
        self.assertAlmostEqual(ticks[0], .3)
        self.assertIn(editor.key, self.state()['consumers'])
        self.assertFalse(child.exists())
        self.assertFalse(life._record(self.root, child).exists())
        self.assertFalse(list(self.directory.glob('.sealing-*')))

    def test_creation_does_not_use_or_remove_replacement_stage_during_wait(self):
        self.create('held')
        editor = life.attach(self.dest, 'editor')
        self.addCleanup(life.release, editor, 0)
        child = self.directory/'capture'
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0,
                        intervention_bytes=self.state()['allocated'] + life.DEFAULTS['editor_bytes'])
        def replace():
            stage, = self.directory.glob('.sealing-*')
            stage.rename(self.directory/'original')
            stage.mkdir(mode=0o700)
            (stage/'foreign').write_text('retained')
            return False
        with mock.patch.object(life.ReservationOverlap, 'wait_needed', side_effect=replace), \
                self.assertRaisesRegex(ValueError, 'Changed workspace ownership'):
            self.create('held', path=child, wait=2)
        stage, = self.directory.glob('.sealing-*')
        self.assertEqual((stage/'foreign').read_text(), 'retained')
        self.assertFalse(child.exists())
        self.assertFalse(life._record(self.root, child).exists())

    def test_pending_attach_never_accepts_another_owner_or_missing_seal(self):
        self.create('held')
        token = life.attach(self.dest, 'editor')
        self.addCleanup(life.release, token, 0)
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0,
                        intervention_bytes=self.state()['allocated'] + life.DEFAULTS['editor_bytes'])
        with self.assertRaises(life.ReservationOverlap) as caught:
            life.attach(self.dest, 'editor')
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0)
        item = self.state()
        life._save(self.root, dict(item, owner='2'*32))
        with self.assertRaisesRegex(ValueError, 'ownership'), caught.exception.retry(self.dest, 'editor', {}):
            self.fail('accepted changed owner')
        life._save(self.root, item)
        seal = self.dest/ws.SEAL
        contents = seal.read_bytes()
        seal.unlink()
        with self.assertRaisesRegex(ValueError, 'ownership'), caught.exception.retry(self.dest, 'editor', {}):
            self.fail('retried as unmanaged')
        seal.write_bytes(contents)
        self.assertEqual(list(self.state()['consumers']), [token.key])

    def test_stale_lock_needs_process_and_open_file_proof(self):
        self.create('held')
        marker = self.dest/'Crossing/Temp/UnityLockfile'
        marker.parent.mkdir()
        marker.touch()
        pid, parent = os.getpid(), os.getppid()
        start = 'Mon Dec 21 18:45:00 2026'
        ps = f'{pid} {start}\n{parent} {start}\n'
        handles = f'p{pid}\0ncwd\0'.encode()
        with mock.patch.object(ws, 'idle'), mock.patch.object(life, '_boot', return_value='boot'), \
                mock.patch.object(life, '_ps') as survey, mock.patch.object(subprocess, 'run') as lsof:
            survey.side_effect = PermissionError()
            with self.assertRaises(PermissionError):
                self.real_quiescent(self.dest)
            survey.side_effect = lambda *args: ps if 'lstart' in args[-1] else f'{pid} Python'
            lsof.return_value = mock.Mock(returncode=0, stdout=handles, stderr=b'')
            with marker.open('rb') as lock:
                fcntl.flock(lock, fcntl.LOCK_EX)
                with self.assertRaises(BlockingIOError):
                    self.real_quiescent(self.dest)
            self.real_quiescent(self.dest)
            self.assertTrue(marker.exists())
            lsof.return_value.stdout += f'p{parent}\0n{self.dest}/Crossing\0'.encode()
            with self.assertRaisesRegex(ValueError, 'Open workspace'):
                self.real_quiescent(self.dest)
            lsof.return_value.stdout = handles
            survey.side_effect = lambda *args: ps if 'lstart' in args[-1] else f'{parent} worker {self.dest}'
            with self.assertRaisesRegex(ValueError, 'another process'):
                self.real_quiescent(self.dest)

    real_quiescent = staticmethod(life._quiescent)

    def test_boot_and_pid_reuse(self):
        identity = dict(pid=42, boot='a', start='Mon Dec 21 18:45:00 2026')
        self.assertTrue(life._live(identity, 'a', {42: identity['start']}))
        self.assertFalse(life._live(identity, 'b', {42: identity['start']}))
        self.assertFalse(life._live(identity, 'a', {42: 'Mon Dec 21 18:46:00 2026'}))
        self.assertTrue(life._live(dict(identity, start=None), None, {42: identity['start']}))
        with mock.patch.object(os, 'kill', side_effect=ProcessLookupError):
            self.assertFalse(life._live(identity, 'a', {}))

    def test_clone_and_fallback_isolate_writes(self):
        result = self.create('held')
        for attempt in ('native', 'fallback'):
            dest = self.directory/attempt
            platform = 'other' if attempt == 'fallback' else life.sys.platform
            with mock.patch.object(life.sys, 'platform', platform):
                copy = self.create('held', path=dest, clone_from=self.dest, clone_owner=result['owner'])['copy']
            self.assertEqual(copy['cloned'] + copy['copied'], 1)
            if attempt == 'fallback':
                self.assertEqual(copy['copied'], 1)
            self.assertNotEqual((dest/self.key).stat().st_ino, (self.dest/self.key).stat().st_ino)
            (dest/self.key).write_text('private')
            self.assertEqual((self.dest/self.key).read_text(), 'sealed')

    def test_crash_during_creation_keeps_all_partial_inputs(self):
        stage = self.directory/'.sealing-interrupted'
        stage.mkdir(mode=0o700)
        (stage/'uncommitted').write_text('survivor')
        record = life._new(self.dest, 'b'*32, 'a'*40, stage.stat(), 'held', life._process())
        record.update(stage=str(stage), reserve=100)
        life._save(self.root, record)
        self.now += 60
        result = life.recover()
        self.assertTrue(result['retired'], result)
        self.assertFalse(stage.exists())
        self.assertEqual(self.state()['reserve'], 0)
        restored = self.directory/'partial'
        archive.restore(self.root/'archive', self.state()['archive']['name'], restored)
        self.assertEqual((restored/'uncommitted').read_text(), 'survivor')

    def test_unexpected_reservation_exit_never_deletes_held_copy(self):
        self.create('held')
        token = life.attach(self.dest, 'editor')
        token.pin.close()
        self.now += 60
        self.assertFalse(life.recover()['retired'])
        self.assertTrue(self.dest.exists())
        self.assertFalse(self.state()['consumers'])
        self.assertEqual(self.state()['last_result'], 'interrupted')

    def test_warm_cache_budget_eviction_is_opt_in(self):
        self.create('warm')
        cache = self.dest/'Crossing/Library/ArtifactDB'
        cache.parent.mkdir()
        cache.write_bytes(b'0'*8192)
        self.assertFalse(life.release(life.attach(self.dest, 'editor'), 0)['retired'])
        stats = life.budget(self.directory)['usage']
        self.assertGreaterEqual(stats['warm_bytes'], cache.stat().st_blocks*512)
        self.set_policy(warm_bytes=0, archive_bytes=0)
        self.assertTrue(life.recover()['retired'])
        self.assertIn('archive_bytes', life.budget(self.directory)['usage']['review'])

    def test_repeated_failure_warns_once_and_read_only_does_not_delete(self):
        self.create()
        self.now += 60
        with mock.patch.object(life, '_atomic', side_effect=PermissionError('read only')):
            with self.assertRaises(PermissionError):
                life.retire(self.dest, self.state()['owner'])
        self.assertTrue(self.dest.exists())
        self.idle.side_effect = PermissionError('survey denied')
        with mock.patch('builtins.print') as warn:
            for _ in range(life.DEFAULTS['warn_after'] + 1):
                self.assertTrue(life.recover()['protected'])
                self.now += life.DEFAULTS['retry_s']
            warn.assert_called_once()
        self.assertTrue(self.dest.exists())

    def test_renamed_directory_during_archive_never_deletes_replacement(self):
        owner = self.create('held')['owner']
        displaced = self.directory/'displaced'
        real = archive.pack
        def displaced_after_pack(*args, **kwargs):
            result = real(*args, **kwargs)
            self.dest.rename(displaced)
            self.dest.mkdir(mode=0o700)
            (self.dest/'unrelated').write_text('visible')
            return result
        with mock.patch.object(archive, 'pack', side_effect=displaced_after_pack), \
                self.assertRaisesRegex(ValueError, 'Changed workspace ownership'):
            life.retire(self.dest, owner)
        self.assertEqual((self.dest/'unrelated').read_text(), 'visible')
        self.assertTrue((displaced/self.key).exists())

    def test_generated_neighbors_do_not_swallow_evidence(self):
        self.create()
        nested = 'Builds/KitTransfer/Blender-FirWide/editor/Crossing/'
        backup = 'Builds/Stage/The Crossing_BackUpThisFolder_ButDontShipItWithYourGame/'
        hashed = 'Library/BurstCache/JIT/Hashes/' + '1'*32
        bee = 'Library/Bee/artifacts/MacStandalonePlayerBuildProgram/'
        database = 'Library/BuildPlayerData/'
        player = 'Library/PlayerDataCache/OSXUniversal2/'
        bundle = 'a'*32+'.bundle'
        symbols = 'Library/BurstCache/JIT/'+bundle+'.dSYM/Contents/Resources/DWARF/'
        retained = ('Builds/Tools/native-host.json', 'Builds/Tools/scale-verified.json',
                    'Builds/Diagnostics/paired-draws.txt', 'Builds/Preflight/Release/checks/result.json',
                    'Builds/Diagnostics/unknown.bin', 'Temp/local.cs', 'Temp/screenshot.png',
                    'Library/LastBuild.buildreport', 'Library/BuildHistory/first',
                    'Library/BuildProfiles/active.asset', 'Library/Bee/annotation.txt',
                    'Library/PackageCache/local.cs', 'Logs/player.log', 'Recordings/game.rcm',
                    player+'Data/recorded-level0', player+'Data/Resources/recovery',
                    player+'ScriptsOnlyCache.yaml.bak', database+'Player/TypeDb-local.json',
                    database+'Review/TypeDb-All.json', 'Library/PlayerDataCache/notes.json',
                    'Library/BurstCache/JIT/Hashes/local.bhc', hashed+'.json',
                    nested+'Assets/Edited.cs', nested+'Logs/import.log', nested+'Library/LastBuild.buildreport',
                    backup+'il2cppOutput/artist.cpp', 'Builds/Host/CrossingServer.log',
                    'Library/ShaderCache/shader/local/00/notes.bin',
                    bee+'il2cppOutput/cpp/local.cpp', symbols+'other.bundle')
        products = ('Library/ArtifactDB', 'Library/DataStore/UDSData_0.bin',
                    database+'Editor/TypeDb-All.json', database+'Player/TypeDb-All.json',
                    database+'Player/RuntimeInitializeOnLoads.json', nested+database+'Editor/TypeDb-All.json',
                    player+'DataBuildDirtyInfo.json', player+'ScriptsOnlyCache.yaml',
                    player+'Data/Resources/unity_builtin_extra', player+'Data/globalgamemanagers',
                    player+'Data/ScriptingAssemblies.json', player+'Data/RuntimeInitializeOnLoads.json',
                    player+'Data/level0', player+'Data/boot.config',
                    hashed+'.bhc', nested+hashed+'.bhc', nested+'Library/DataStore/UDSData_0.bin',
                    'Library/ShaderCache/shader/Foliage/00/'+'a'*32+'.bin',
                    bee+'as3cq/GameAssembly.dylib.unsigned', symbols+bundle,
                    bee+'il2cppOutput/cpp/Assembly-CSharp__17.cpp',
                    bee+'as3cq/Data/Metadata/global-metadata.dat',
                    bee+'il2cppOutput/data/Metadata/global-metadata.dat',
                    bee+'as3cq/GameAssembly.dSYM/Contents/Resources/Relocations/aarch64/GameAssembly.dylib.yml',
                    backup+'GameAssembly.dSYM/Contents/Resources/DWARF/GameAssembly.dylib',
                    backup+'il2cppOutput/Assembly-CSharp__17.cpp', 'Builds/Host/CrossingServer',
                    'Builds/Preflight/Release/checks/artifacts/Checks.dll')
        for name in retained + products:
            path = self.dest/'Crossing'/name
            path.parent.mkdir(parents=True, exist_ok=True)
            # The Bee and player copies of an output can have identical bytes.
            path.write_text(Path(name).name if name in products else name)
        receipt = life.release(life.attach(self.dest, 'light'), 0)['retired'][0]
        restored = self.directory/'recovered'
        archive.restore(self.root/'archive', receipt['archive']['name'], restored)
        for name in retained:
            self.assertEqual((restored/'Crossing'/name).read_text(), name)
        for name in products:
            self.assertFalse((restored/'Crossing'/name).exists())

    def test_package_cache_requires_original_bytes_and_unsealed_input(self):
        self.create()
        packages = self.directory/'BuiltInPackages'
        package = 'com.unity.shadergraph'
        key = 'Crossing/Library/PackageCache/'+package+'@1d84b66c6adc/'
        seal = json.loads((self.dest/ws.SEAL).read_bytes())
        for name in ('stock.png', 'edited.cs', 'local.cs', 'local.pdb', 'sealed.png'):
            path = self.dest/(key+name)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(name)
            if not name.startswith('local.'):
                origin = packages/package/name
                origin.parent.mkdir(parents=True, exist_ok=True)
                origin.write_text('original' if name == 'edited.cs' else name)
        seal['files'][key+'sealed.png'] = ws.sha(self.dest/(key+'sealed.png'))
        entries = life._inventory(self.dest)[0]
        with mock.patch.object(life, '_builtin_packages', return_value=None):
            fallback = life._selection(self.dest, seal, entries, {})
        self.assertIn(key+'stock.png', fallback)
        with mock.patch.object(life, '_builtin_packages', return_value=packages) as resolve:
            selected = life._selection(self.dest, seal, entries, {})
            resolve.assert_called_once_with(self.dest)
        self.assertEqual(set(fallback)-set(selected), {key+'stock.png'})
        for name in ('edited.cs', 'local.cs', 'local.pdb', 'sealed.png'):
            self.assertEqual(selected[key+name], ws.sha(self.dest/(key+name)))

    def test_sealed_launcher_defers_until_owning_checkout(self):
        self.create()
        with mock.patch.object(ws, 'ROOT', self.dest):
            result = life.release(life.attach(self.dest, 'light'), 0)
            self.assertEqual(result['protected'][0]['reason'], 'Await owning checkout')
        self.assertTrue(self.dest.is_dir())
        self.assertEqual(self.state()['retry'], 0)
        self.assertTrue(life.recover()['retired'])

    def test_distinct_sealed_source_and_output_pin_both(self):
        self.create()
        project = self.directory/'other'
        self.create(path=project)
        with mock.patch.object(ws, 'ROOT', self.dest):
            with life.consumer(project, 'batch') as outcome:
                self.assertTrue(self.state()['consumers'])
                self.assertTrue(self.state(project)['consumers'])
                outcome['result'] = 7
            self.assertEqual(self.state()['last_result'], 7)
            self.assertEqual(self.state(project)['last_result'], 7)
            with self.assertRaises(InterruptedError), life.consumer(self.directory, 'analysis'):
                self.assertTrue(self.state()['consumers'])
                raise InterruptedError()
            self.assertEqual(self.state()['last_result'], 1)
        self.assertEqual(len(life.recover()['retired']), 2)
