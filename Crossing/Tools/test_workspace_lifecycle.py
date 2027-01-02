"""Cheap private fixtures for ownership, failed recovery and legitimate retirement.

Workspace and scheduler owners run these with the existing Tools checks before
changing pin, process, archive, cache or policy contracts. Protect users' inputs
and historical evidence against false idleness. Exercise both refusals and
eligible neighbors. No engine, actual job registry or existing scratch trees.
"""
from contextlib import ExitStack, nullcontext
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
import stat
import subprocess
import sys
import tarfile
import tempfile
from types import SimpleNamespace
import unittest
from unittest import mock

import workspace as ws
from test_workspace import fixture_registry
import workspace_archive as archive
import workspace_lifecycle as life


class Ownership(unittest.TestCase):
    def setUp(self):
        self.directory = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.root = self.directory/'registry'
        self.dest = self.directory/'workspace'
        source_checkout = self.directory/'source-checkout'
        source_checkout.mkdir()
        self.enterContext(mock.patch.object(ws, 'ROOT', source_checkout))
        self.key = 'Crossing/Tools/worker.py'
        fixture_registry(self, self.root)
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

    def create(self, retention=None, *, path=None, cli=False, inputs=None, **options):
        def export(stage, revision):
            file = stage/self.key
            file.parent.mkdir(parents=True)
            file.write_text('sealed')
            file.chmod(0o700)
            files = {self.key: ws.sha(file)}
            for key, contents in (inputs or {}).items():
                original = stage/key
                original.parent.mkdir(parents=True, exist_ok=True)
                original.write_bytes(contents)
                files[key] = ws.sha(original)
            return files
        # This isolated one-file checkout has no game assets. Exercise the real
        # product boundary separately with a missing inventory before cloning.
        with mock.patch.object(ws, 'git', return_value=b'a'*40), mock.patch.object(ws, 'export', export), \
                mock.patch.object(ws.source_rights, 'require_products', return_value=ws.source_rights.inventory_id()):
            if cli:
                args = ['create', str(path or self.dest), '--rev', 'HEAD']
                if retention is not None:
                    args.extend(['--retention', retention])
                return ws.main(args)
            if retention is not None:
                options['retention'] = retention
            return ws.create(path or self.dest, 'HEAD', **options)

    def state(self, path=None):
        return life._load(life._record(self.root, path or self.dest))

    def test_creation_defaults_release_only_after_the_last_consumer(self):
        for cli in (False, True):
            with self.subTest(cli=cli):
                dest = self.directory/('cli' if cli else 'api')
                created = self.create(path=dest, cli=cli)
                self.assertEqual(created['retention'], 'disposable')
                self.assertEqual(self.state(dest)['retention'], 'disposable')
                first = life.attach(dest, 'light')
                second = life.attach(dest, 'light')
                life.release(first, 0)
                self.assertTrue(dest.is_dir())
                self.assertEqual(self.state(dest)['status'], 'active')
                life.release(second, 0)
                self.assertFalse(dest.exists())
                retired = self.state(dest)
                self.assertEqual(retired['status'], 'retired')
                self.assertTrue(retired['archive']['verified'])

    def test_owned_editor_test_import_requires_exact_approved_bytes_and_evidence(self):
        digest = lambda data: hashlib.sha256(data).hexdigest()
        before, after = b'sealed Unity input', b'reviewed Unity input'
        version, engine = b'project version', '6000.7.1f1 (d6f3d73be958)'
        keys = sorted(ws.EDITOR_IMPORT_WRITES)
        pairs = {key: [digest(before), digest(after)] for key in keys}
        inputs = {ws.PROJECT_VERSION: version, **dict.fromkeys(keys, before)}
        inputs.update({key.removesuffix('.meta') if key.endswith('.meta') else key+'.meta':
                       b'paired Unity input' for key in keys})
        imports = dict(schema=1, cases={'other-stage': {}}, editorTests={
            'ordinary-tests': dict(engine=engine, projectVersion=digest(version), changes=pairs)})
        reviewed = json.loads((Path(__file__).resolve().parents[2]/ws.STAGE_IMPORTS).read_bytes())
        for case in reviewed['editorTests'].values():
            accepted = case['changes']
            ws._require_import_case(reviewed, case['projectVersion'], accepted, engine=case['engine'])
            for wrong in ({key: pair[::-1] for key, pair in accepted.items()},
                          dict(list(accepted.items())[:-1])):
                with self.assertRaisesRegex(ValueError, 'Unreviewed Editor import writes'):
                    ws._require_import_case(reviewed, case['projectVersion'], wrong, engine=case['engine'])
        # A warm authoring comparison may see a subset, but it cannot
        # assemble an apparent match from two distinct reviewed imports.
        first, second = keys
        project = digest(version)
        one_write = {first: pairs[first]}
        ws._require_import_case(imports, project, one_write, engine=engine, partial=True)
        split = dict(imports, editorTests={name: dict(engine=engine, projectVersion=project,
                     changes={key: pairs[key]}) for name, key in zip(('first', 'second'), keys)})
        for policy, stamp, changed, writer in (
                (split, project, pairs, engine), (imports, project, {}, engine),
                (imports, project, {second: pairs[second][::-1]}, engine),
                (imports, digest(after), one_write, engine), (imports, project, one_write, engine+'x')):
            with self.assertRaisesRegex(ValueError, 'Unreviewed Editor import writes'):
                ws._require_import_case(policy, stamp, changed, engine=writer, partial=True)
        for fault in (None, 'alternate-writer', 'engine', 'changed', 'partial', 'extra', 'extra-file', 'evidence',
                      'revoked', 'failed', 'abandoned', 'later-editor'):
            with self.subTest(fault=fault):
                dest = self.directory/(fault or 'valid')
                with mock.patch.object(ws.source_rights, 'checked_inputs', side_effect=lambda entries:
                        (ws.source_rights.inventory_id(), {key: ws.sha(path) for key, path in entries})):
                    self.create(path=dest, inputs=inputs)
                consumer = life.attach(dest, 'editor')
                last = life.attach(dest, 'light')
                folder = dest/'Crossing/Logs/pipeline-test-fixture'
                folder.mkdir(parents=True, mode=0o700)
                logs = [folder/'editor.log', folder/'tests.xml']
                for output in logs:
                    output.write_bytes(b'Editor evidence')
                    output.chmod(0o644)
                for key in keys:
                    (dest/key).write_bytes(after)
                if fault != 'alternate-writer':
                    observed = '6000.7.2f1 (aaaaaaaaaaaa)' if fault == 'engine' else engine
                    scheduler = SimpleNamespace(owned=mock.Mock(return_value='editor'))
                    with mock.patch.dict(sys.modules, isolation=scheduler), mock.patch.dict(
                            os.environ, MERIDIAN_OWNER=str(os.getpid())):
                        life.record_editor_test_import(dest, observed, logs)
                        scheduler.owned.assert_called_once_with('editor', dest/'Crossing')
                if fault == 'changed':
                    (dest/keys[0]).write_bytes(after + b'!')
                if fault == 'partial':
                    (dest/keys[0]).write_bytes(before)
                if fault == 'extra':
                    (dest/self.key).write_bytes(b'unreviewed project source')
                if fault == 'extra-file':
                    (dest/'Crossing/Assets/unreviewed.cs').write_bytes(b'additional project source')
                if fault == 'evidence':
                    logs[0].write_bytes(b'replaced evidence')
                if fault == 'abandoned':
                    self.assertFalse(self.state(dest)['editorTestImport']['completed'])
                    consumer.pin.close()
                else:
                    life.release(consumer, int(fault == 'failed'))
                if fault == 'later-editor':
                    life.release(life.attach(dest, 'editor'), 0)
                self.assertTrue(dest.is_dir())

                def policy(*_, current=False):
                    if fault == 'revoked' and current:
                        return dict(imports, editorTests={})
                    return imports

                with mock.patch.object(ws, '_committed_stage_imports', side_effect=policy):
                    life.release(last, 0)
                    if fault == 'abandoned':
                        item = life._refresh(self.root, dest, self.state(dest))
                        self.assertEqual(item['last_result'], 'interrupted')
                        self.assertNotIn('editorTestImport', item)
                        self.assertTrue(life.recover()['protected'])
                if fault is None:
                    item = self.state(dest)
                    self.assertEqual(item['status'], 'retired')
                    archived = archive._load(self.root/'archive', item['archive']['name'])['files']
                    for key in keys:
                        self.assertEqual(archived[key]['sha256'], digest(after))
                    for output in logs:
                        self.assertEqual(archived[str(output.relative_to(dest))]['sha256'],
                                         digest(b'Editor evidence'))
                else:
                    self.assertTrue(dest.is_dir())
                    self.assertEqual(self.state(dest)['status'], 'completed')
                    self.assertIn('Editor' if fault not in ('alternate-writer', 'failed', 'abandoned', 'later-editor')
                                  else 'Unreviewed inputs', self.state(dest)['recovery'])

    def test_explicit_cli_hold_and_warm_survive_release(self):
        for mode in ('held', 'warm'):
            dest = self.directory/mode
            created = self.create(mode, path=dest, cli=True)
            self.assertEqual(created['retention'], mode)
            life.release(life.attach(dest, 'light'), 0)
            self.assertTrue(dest.is_dir())
            self.assertEqual(self.state(dest)['retention'], mode)
            self.assertTrue(life.retire(dest, created['owner'])['archive']['verified'])

    def test_explicit_hold_and_reuse(self):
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

    def test_aged_creation_waits_for_first_registered_consumer(self):
        for cli in (False, True):
            with self.subTest(cli=cli):
                dest = self.directory/('waiting-cli' if cli else 'waiting-api')
                created = self.create(path=dest, cli=cli)
                self.now += life.DEFAULTS['grace_s'] + 2 * life.DEFAULTS['retry_s']
                self.assertFalse(ws.main(['recover', str(self.directory)])['retired'])
                self.create('held', path=self.directory/('needed-' + dest.name))
                self.assertEqual(self.state(dest)['status'], 'ready')
                with self.assertRaisesRegex(ValueError, 'first consumer'):
                    life.retire(dest, created['owner'], _automatic=True)
                self.assertEqual((dest/self.key).read_text(), 'sealed')
                if cli:
                    # A cancelled launch can be withdrawn by its exact owner.
                    self.assertTrue(life.retire(dest, created['owner'])['archive']['verified'])
                else:
                    token = life.attach(dest, 'managed')
                    life.release(token, 0)
                self.assertEqual(self.state(dest)['status'], 'retired')

    def test_held_after_creator_death_and_disposable_grace(self):
        self.create()
        self.create('held', path=self.directory/'needed')
        self.assertFalse(life.recover()['retired'])
        self.now += life.DEFAULTS['grace_s']
        self.idle.side_effect = ValueError('Active consumer')
        blocked = life.release(life.attach(self.dest, 'managed'), 0)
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

    def test_watch_review_binds_optional_prepared_scale_output(self):
        self.create('held')
        saved = self.directory/'saved'
        saved.mkdir()
        (saved/'source.json').write_bytes((self.dest/ws.SEAL).read_bytes())
        marker = self.dest/ws.STAGED
        marker.parent.mkdir()
        marker.write_text('attached')
        (saved/'staged.json').write_bytes(marker.read_bytes())
        record = dict(source=ws.sha(saved/'source.json'), staged=ws.sha(marker), imports={})
        review = lambda: ws.review_watch_changes(self.dest, saved, record)
        self.assertEqual(review(), {ws.STAGED: record['staged']})
        scale = 'AtlasInspection/scale-build.json'
        prepared = self.dest/scale
        prepared.write_text('prepared')
        for wrong in (None, '0'*64):
            if wrong is not None:
                record['scaleBuild'] = wrong
            with self.assertRaisesRegex(ValueError, 'scale preparation'):
                review()
        record['scaleBuild'] = ws.sha(prepared)
        self.assertEqual(review(), {ws.STAGED:record['staged'], scale:ws.sha(prepared)})
        prepared.write_text('replaced')
        with self.assertRaisesRegex(ValueError, 'scale preparation'):
            review()
        prepared.unlink()
        with self.assertRaisesRegex(ValueError, 'scale preparation'):
            review()

    def test_unreviewed_clone_refused_before_first_copy(self):
        result = self.create('held')
        with mock.patch.object(ws, 'copy_isolated') as copy, self.assertRaisesRegex(ValueError, 'project inventory'):
            ws.clone_source(self.directory, 'a'*40, self.dest, result['owner'])
        copy.assert_not_called()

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
        record.write_bytes(private)
        record.chmod(0o600)
        with (self.dest/ws.SEAL).open('a') as stream:
            stream.write(' ')
        with self.assertRaisesRegex(ValueError, 'Changed workspace'):
            life.retire(self.dest, result['owner'])
        self.assertTrue(self.dest.exists())

    def test_seal_without_registration_cannot_bypass_consumers_or_authorize_removal(self):
        result = self.create('held')
        file = self.dest/ws.SEAL
        with self.assertRaisesRegex(ValueError, 'Wrong workspace'):
            life.retire(self.dest, '0'*32)
        seal = json.loads(file.read_bytes())
        seal.pop('lifecycle')
        file.write_text(json.dumps(seal))
        # Even an exact seal digest in a valid record cannot establish a
        # consumer's generation if the seal itself has no registration.
        life._save(self.root, dict(self.state(), seal=ws.sha(file)))
        with self.assertRaisesRegex(ValueError, 'Missing lifecycle'):
            life.attach(self.dest, 'editor')
        with self.assertRaisesRegex(ValueError, 'Missing lifecycle'):
            life.check_seal(self.dest, seal)
        with self.assertRaisesRegex(ValueError, 'Missing lifecycle'):
            life.retire(self.dest, result['owner'])
        self.assertFalse(self.state()['consumers'])
        record = life._record(self.root, self.dest)
        record.unlink()
        with self.assertRaisesRegex(ValueError, 'Missing lifecycle'):
            ws.main(['remove', str(self.dest), '--owner', result['owner']])
        self.assertFalse(record.exists())
        self.assertEqual((self.dest/self.key).read_text(), 'sealed')

    def test_links_in_generated_directories_and_bad_neighbor(self):
        result = self.create()
        needed = self.directory/'external'
        needed.write_text('safe')
        target = self.dest/'Crossing/Library/Cache'
        target.parent.mkdir()
        target.symlink_to(needed)
        with self.assertRaisesRegex(ValueError, 'Linked'):
            life.retire(self.dest, result['owner'])
        neighbor = self.directory/'neighbor'
        self.create(path=neighbor)
        with mock.patch.object(ws, 'ROOT', self.dest):
            life.release(life.attach(self.dest, 'light'), 0)
            life.release(life.attach(neighbor, 'light'), 0)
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

    def test_intervention_budget_applies_with_zero_one_and_multiple_reservations(self):
        self.create('held')
        original = self.state()
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0,
                        intervention_bytes=original['allocated'] + 10)
        with self.assertRaisesRegex(ValueError, 'Workspace intervention budget'):
            life.attach(self.dest, 'managed', 11)
        self.assertEqual(self.state(), original)

        with ExitStack() as admitted:
            for remaining, request in ((10, 3), (7, 4), (3, 3)):
                if remaining < 10:
                    with self.assertRaisesRegex(ValueError, 'defer overlapping'):
                        life.attach(self.dest, 'managed', remaining + 1)
                token = life.attach(self.dest, 'managed', request)
                admitted.callback(life.release, token, 0)
            self.assertEqual(life.budget(self.directory)['usage']['reserved_bytes'], 10)
            self.assertEqual(len(self.state()['consumers']), 3)

    def test_first_reservation_obeys_measured_minimum_free_space(self):
        self.create('held')
        self.set_policy(minimum_free_bytes=80, critical_free_bytes=40)
        with mock.patch.object(life.shutil, 'disk_usage', return_value=mock.Mock(free=100)):
            with self.assertRaisesRegex(ValueError, 'Minimum free-space reserve'):
                life.attach(self.dest, 'managed', 21)
            self.assertFalse(self.state()['consumers'])
            token = life.attach(self.dest, 'managed', 20)
            self.addCleanup(life.release, token, 0)
            self.assertEqual(life.budget(self.directory)['usage']['reserved_bytes'], 20)

    def test_workspace_budget_counts_only_the_target_volume(self):
        self.create('held')
        neighbor = self.directory/'neighbor'
        self.create('held', path=neighbor)
        token = life.attach(neighbor, 'managed', 30)
        self.addCleanup(life.release, token, 0)
        device = self.directory.stat().st_dev
        volume = 'a'*32
        home = dict(self.state(), volume_uuid=volume)
        other = dict(self.state(neighbor), device=device + 1, volume_uuid='b'*32)
        self.set_policy(minimum_free_bytes=80, critical_free_bytes=40, soft_bytes=0,
                        intervention_bytes=home['allocated'] + 20)

        with mock.patch.object(life, '_accounted', return_value=([home, other], [])), \
                mock.patch.object(life, '_volume_uuid', return_value=volume) as identity, \
                mock.patch.object(life.shutil, 'disk_usage', return_value=mock.Mock(free=100)) as disk:
            with life._gate(self.root):
                result = life._budget(self.root, self.dest, 20)
                self.assertEqual((result['free_bytes'], result['scratch_bytes'], result['reserved_bytes']),
                                 (100, home['allocated'], 0))
                disk.assert_called_once_with(self.directory)
                identity.assert_called_once_with(self.directory)

                # A stable volume UUID still identifies an existing reservation
                # if a reboot reassigned its device number.
                other['volume_uuid'] = volume
                # Both allocations count even after every live reservation ends.
                with self.assertRaisesRegex(ValueError, 'Workspace intervention budget'):
                    life._budget(self.root, self.dest, 20)
                # Leave room for the request itself so only the pending 30 bytes
                # prevent admission. Test that separately from the hard refusal.
                self.set_policy(minimum_free_bytes=80, critical_free_bytes=40, soft_bytes=0,
                                intervention_bytes=home['allocated'] + other['allocated'] + 20)
                report = life._budget(self.root, self.dest, 0)
                self.assertEqual((report['scratch_bytes'], report['reserved_bytes']),
                                 (home['allocated'] + other['allocated'] + 30, 30))
                with self.assertRaisesRegex(ValueError, 'defer overlapping'):
                    life._budget(self.root, self.dest, 20)

                # Older registrations or an unavailable UUID probe use st_dev.
                other.pop('volume_uuid')
                other['device'] = device
                identity.return_value = None
                with self.assertRaisesRegex(ValueError, 'defer overlapping'):
                    life._budget(self.root, self.dest, 20)

    def temporary_capture(self, retention='held', *, folder='crossing-example'):
        # Model a disappearing macOS scratch parent without clearing a real
        # directory or unmounting anything. Revisit with boot and pin semantics.
        scratch = self.directory/'system-temp'
        dest = scratch/folder/'project'
        dest.parent.mkdir(parents=True, mode=0o700)
        self.enterContext(mock.patch.object(life, 'SYSTEM_TEMP', scratch))
        self.boot = 'a'*32
        self.enterContext(mock.patch.object(life, '_boot', side_effect=lambda: self.boot))
        self.enterContext(mock.patch.object(life, '_process', side_effect=lambda:
                                          dict(pid=os.getpid(), start='epoch', boot=self.boot)))
        self.create(retention, path=dest)
        token = life.attach(dest, 'editor', 17)
        self.addCleanup(token.pin.close)
        return dest, token

    def test_prior_boot_missing_scratch_leaves_live_admission_and_history_intact(self):
        dest, abandoned = self.temporary_capture()
        abandoned.pin.close()
        original = self.state(dest)
        dest.parent.rename(self.directory/'preserved')
        self.boot = 'b'*32
        self.create('held')
        allocated = self.state()['allocated']
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0,
                        soft_bytes=allocated, intervention_bytes=allocated + 5)
        with life._gate(self.root):
            self.assertEqual(life._budget(self.root, self.dest, 5)['scratch_bytes'], allocated)
            with self.assertRaisesRegex(ValueError, 'Workspace intervention budget'):
                life._budget(self.root, self.dest, 6)
        with self.assertRaises(FileNotFoundError):
            life.attach(dest, 'editor', 1)

        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0,
                        soft_bytes=allocated + 10, intervention_bytes=allocated + 15)
        peer = life.attach(self.dest, 'editor', 10)
        self.addCleanup(life.release, peer, 0)
        report = life.budget(self.directory)['usage']
        self.assertEqual((report['scratch_bytes'], report['reserved_bytes']), (allocated + 10, 10))
        self.assertFalse(report['pressure'])
        next_job = life.attach(self.dest, 'editor', 5)
        self.addCleanup(life.release, next_job, 0)
        with self.assertRaisesRegex(ValueError, 'defer overlapping'):
            life.attach(self.dest, 'editor', 1)
        self.assertEqual(self.state(dest), original)
        self.assertEqual((self.directory/'preserved/project'/self.key).read_text(), 'sealed')

    def test_prior_boot_missing_nested_workspace_requires_absent_top_directory(self):
        # A private run can hold several workspaces. A reused ancestor, even
        # with no matching child, must never be treated as a reboot cleanup.
        with mock.patch.object(life, '_volume_uuid', return_value='c'*32):
            dest, token = self.temporary_capture(folder='crossing-run/paired')
            life.release(token, 0)
            item = self.state(dest)
            item.update(refresh=True, device=item['device'] + 1)
            life._save(self.root, item)
            top = dest.parent.parent
            saved = self.directory/'preserved'
            top.rename(saved)
            self.boot = 'b'*32
            self.assertEqual(life.budget(self.directory)['usage']['scratch_bytes'], 0)
            self.assertEqual(life.recover(), dict(retired=[], protected=[]))
            self.assertEqual(self.state(dest), item)
            top.mkdir(mode=0o700)
            self.assertEqual(life.budget(self.directory)['usage']['scratch_bytes'], item['allocated'])
            self.assertEqual((saved/'paired/project'/self.key).read_text(), 'sealed')

    def test_prior_boot_scratch_identity_does_not_depend_on_folder_prefix(self):
        with mock.patch.object(life, '_volume_uuid', return_value='c'*32) as volume:
            dest, token = self.temporary_capture(folder='local-run')
            life.release(token, 0)
            item = self.state(dest)
            dest.parent.rename(self.directory/'preserved')
            def charged():
                return life.budget(self.directory)['usage']['scratch_bytes']
            with mock.patch.object(life.os, 'kill', side_effect=ProcessLookupError):
                for self.boot in ('a'*32, None):
                    self.assertEqual(charged(), item['allocated'])
            self.boot = 'b'*32
            self.assertEqual(charged(), 0)
            volume.return_value = None
            self.assertEqual(charged(), item['allocated'])
            volume.return_value = 'd'*32
            self.assertEqual(charged(), 0)
            self.assertEqual(life._accounted(self.root, self.boot), ([item], []))
            volume.return_value = 'c'*32
            for key in ('volume_uuid', 'parent_inode'):
                altered = item.copy()
                del altered[key]
                life._save(self.root, altered)
                self.assertEqual(charged(), item['allocated'])

    def test_absent_temp_accounting_needs_online_storage_dead_owner_and_no_reuse(self):
        dest, token = self.temporary_capture()
        life.release(token, 0)
        original = self.state(dest)
        used = original['allocated']
        self.assertGreater(used, 0)
        def scratch():
            return life.budget(self.directory)['usage']['scratch_bytes']
        saved = self.directory/'preserved'
        dest.parent.rename(saved)
        self.assertEqual(scratch(), used)  # Temporary absence in the same boot.
        self.boot = None
        self.assertEqual(scratch(), used)
        self.boot = 'b'*32
        self.assertEqual(scratch(), 0)
        offline = self.directory/'offline'
        life.SYSTEM_TEMP.rename(offline)
        self.assertEqual(scratch(), used)
        offline.rename(life.SYSTEM_TEMP)
        dest.parent.mkdir(mode=0o700)
        self.assertEqual(scratch(), used)  # Replaced parent, even with no new project yet.
        dest.mkdir(mode=0o700)
        (dest/'foreign').write_text('untouched')
        self.assertEqual(scratch(), used)
        self.assertEqual((dest/'foreign').read_text(), 'untouched')
        self.assertEqual(self.state(dest), original)

    def test_dead_creator_missing_child_corrects_scratch_warm_logs_and_recovery(self):
        dest, token = self.temporary_capture('warm')
        logs = dest/'Crossing/Logs'
        logs.mkdir()
        (logs/'editor.log').write_bytes(b'preserved evidence')
        life.release(token, 0)
        original = self.state(dest)
        self.assertGreater(original['logs'], 0)
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, warm_bytes=0,
                        soft_bytes=0, intervention_bytes=5)
        preserved = self.directory/'preserved'
        dest.rename(preserved)
        with mock.patch.object(life.os, 'kill', side_effect=ProcessLookupError) as probe, \
                mock.patch.object(life, '_ps', side_effect=AssertionError('unexpected owner scan')):
            for self.boot in (original['creator']['boot'], None):
                report = life.budget(self.directory)['usage']
                with life._gate(self.root):
                    admission = life._budget(self.root, self.dest, 0)
                for totals in (report, admission):
                    for key in ('scratch_bytes', 'reserved_bytes', 'warm_bytes', 'logs_bytes'):
                        self.assertEqual(totals[key], 0, key)
                    self.assertFalse(totals['pressure'])
                self.assertEqual(life.recover(dest.parent), dict(retired=[], protected=[]))
                self.assertEqual(self.state(dest), original)
            self.assertTrue(probe.called)
            for call in probe.call_args_list:
                self.assertEqual(call.args, (original['creator']['pid'], 0))
            dest.parent.rename(self.directory/'missing-parent')
            self.assertEqual(life.budget(self.directory)['usage']['scratch_bytes'], 0)
        self.assertEqual((preserved/'Crossing/Logs/editor.log').read_bytes(), b'preserved evidence')

    def test_same_boot_absence_does_not_release_a_claim_or_guess_at_storage(self):
        dest, token = self.temporary_capture()
        dest.rename(self.directory/'preserved')
        active = self.state(dest)
        def scratch():
            return life.budget(self.directory)['usage']['scratch_bytes']
        with mock.patch.object(life.os, 'kill', side_effect=ProcessLookupError) as probe:
            self.assertEqual(scratch(), active['allocated'] + 17)
            token.pin.close()
            self.assertEqual(scratch(), active['allocated'] + 17)
            probe.assert_not_called()
        self.assertEqual(self.state(dest), active)

    def test_missing_child_requires_private_original_parent_and_confirmed_death(self):
        dest, token = self.temporary_capture()
        life.release(token, 0)
        original = self.state(dest)
        used = original['allocated']
        def scratch():
            return life.budget(self.directory)['usage']['scratch_bytes']
        with mock.patch.object(life.os, 'kill') as probe:
            self.assertEqual(scratch(), used)
            probe.assert_not_called()
            dest.rename(self.directory/'preserved')
            self.assertEqual(scratch(), used)  # A live or recycled PID.
            self.boot = None
            probe.side_effect = PermissionError
            self.assertEqual(scratch(), used)
            probe.side_effect = ProcessLookupError
            self.assertEqual(scratch(), 0)
            with mock.patch.object(life, '_absent', side_effect=OSError('storage offline')):
                self.assertEqual(scratch(), used)
            dest.parent.chmod(0o755)
            self.assertEqual(scratch(), used)
            dest.parent.chmod(0o700)
            replacement = self.directory/'original-parent'
            dest.parent.rename(replacement)
            dest.parent.symlink_to(replacement, target_is_directory=True)
            self.assertEqual(scratch(), used)
        self.assertEqual(self.state(dest), original)

    def test_prior_boot_scratch_never_discounts_pins_journals_or_unverified_owners(self):
        dest, token = self.temporary_capture()
        dest.parent.rename(self.directory/'preserved')
        self.boot = 'b'*32
        item = self.state(dest)
        used = item['allocated'] + 17
        def scratch():
            return life.budget(self.directory)['usage']['scratch_bytes']
        self.assertEqual(scratch(), used)
        token.pin.close()
        self.assertEqual(scratch(), 0)
        for epoch in (None, self.boot):
            item['consumers'][token.key]['process']['boot'] = epoch
            life._save(self.root, item)
            self.assertEqual(scratch(), used)
        item['consumers'][token.key]['process']['boot'] = item['creator']['boot']
        life._save(self.root, item)
        journal = life._journal(self.root, item)
        journal.write_bytes(b'pending')
        self.assertEqual(scratch(), used)
        self.assertEqual(journal.read_bytes(), b'pending')

    def test_stale_creator_and_consumer_require_bounded_process_identities(self):
        dest, token = self.temporary_capture()
        token.pin.close()
        dest.parent.rename(self.directory/'preserved')
        self.boot = 'b'*32
        item = self.state(dest)
        def scratch():
            life._save(self.root, item)
            return life.budget(self.directory)['usage']['scratch_bytes']
        with mock.patch.object(life.os, 'kill', side_effect=AssertionError('unverified PID')):
            self.assertEqual(scratch(), 0)
            for owner in (item['creator'], item['consumers'][token.key]['process']):
                for invalid in (-1, 0, True, 2**31, '1', None):
                    with self.subTest(pid=invalid):
                        owner['pid'] = invalid
                        self.assertEqual(scratch(), item['allocated'] + 17)
                owner['pid'] = 2**31 - 1
                self.assertEqual(scratch(), 0)
                owner['pid'] = os.getpid()
            item.update(status='completed', consumers={})
            self.boot = item['creator']['boot']
            item['creator']['pid'] = -1
            self.assertEqual(scratch(), item['allocated'])

    def test_absent_scratch_parent_needs_device_or_verified_prior_volume(self):
        dest, token = self.temporary_capture()
        life.release(token, 0)
        dest.parent.rename(self.directory/'preserved')
        self.boot = 'b'*32
        item = self.state(dest)
        def scratch():
            life._save(self.root, item)
            return life.budget(self.directory)['usage']['scratch_bytes']
        used = item['allocated']
        item.pop('volume_uuid', None)
        self.assertEqual(scratch(), 0)
        item['device'] += 1
        self.assertEqual(scratch(), 0)
        self.assertEqual(life._accounted(self.root, self.boot), ([item], []))
        item['volume_uuid'] = 'c'*32
        with mock.patch.object(life, '_volume_uuid') as volume:
            for observed in (None, 'd'*32):
                volume.return_value = observed
                self.assertEqual(scratch(), 0)
                self.assertEqual(life._accounted(self.root, self.boot), ([item], []))
            volume.return_value = item['volume_uuid']
            self.assertEqual(scratch(), 0)
            self.boot = item['creator']['boot']
            with mock.patch.object(life.os, 'kill', side_effect=ProcessLookupError):
                self.assertEqual(scratch(), used)  # Same boot cannot renumber a live mount.
            item['device'] -= 1
            volume.return_value = 'd'*32
            self.assertEqual(scratch(), 0)  # Its UUID identifies a different volume.
            self.assertEqual(life._accounted(self.root, self.boot), ([item], []))

    def test_displaced_system_scratch_is_neither_live_space_nor_a_recovered_owner(self):
        # Earlier held Stage work has no recorded pin identity. A recreated
        # system temp root disproves current use, never custody or recovery.
        volume = 'c'*32
        identity = self.enterContext(mock.patch.object(life, '_volume_uuid', return_value=volume))
        dest, token = self.temporary_capture()
        life.release(token, 1)
        item = self.state(dest)
        item.pop('pin')
        life._save(self.root, item)
        marker = self.root/(item['id']+'.pin')
        size = item['allocated']
        self.assertGreater(size, 0)
        preserved = self.directory/'preserved'
        dest.parent.rename(preserved)
        epoch = self.enterContext(mock.patch.object(life, '_replaced_system_temp', return_value=True))
        def charged():
            return life.budget(self.directory)['usage']['scratch_bytes']
        self.assertEqual(charged(), size)
        self.boot = 'b'*32
        self.assertEqual(charged(), 0)
        self.assertEqual(self.state(dest), item)
        self.assertEqual(item['last_result'], 1)
        with self.assertRaisesRegex(ValueError, 'registration pin'):
            life._pin(self.root, item, fcntl.LOCK_SH)
        epoch.return_value = False
        self.assertEqual(charged(), size)
        epoch.return_value = True
        with life._lock(marker, fcntl.LOCK_SH, create=False):
            self.assertEqual(charged(), size)
        for invalid in (dict(pin=None), dict(pin=[0,0]), dict(status='active'),
                        dict(parent_inode=None), dict(volume_uuid=None), dict(reserve=1)):
            with self.subTest(invalid=invalid):
                self.assertFalse(life._vanished_scratch(self.root, dict(item, **invalid), self.boot))
        journal = life._journal(self.root, item)
        journal.touch()
        self.assertEqual(charged(), size)
        journal.unlink()
        identity.return_value = None
        self.assertFalse(life._vanished_scratch(self.root, item, self.boot))
        identity.return_value = 'd'*32
        self.assertFalse(life._vanished_scratch(self.root, item, self.boot))
        identity.return_value = volume
        marker.rename(self.directory/'original-marker')
        self.assertEqual(charged(), size)
        self.assertFalse(marker.exists())
        (self.directory/'original-marker').rename(marker)
        self.assertEqual(charged(), 0)
        dest.parent.mkdir(mode=0o700)
        self.assertEqual(charged(), size)
        self.assertEqual(self.state(dest), item)

    def test_replaced_system_temp_requires_data_alias_and_previous_pin(self):
        # An arbitrary mount at /private/tmp must never qualify merely because
        # a boot changed. Model the Data volume and its alias without mounting.
        item = dict(created=10, last_activity=20, consumers={'job': dict(started=18)})
        current = SimpleNamespace(st_uid=0, st_dev=3, st_ino=7, st_mode=stat.S_IFDIR | 0o1777,
                                  st_birthtime=30)
        pin = SimpleNamespace(st_dev=3, st_birthtime=11)
        alias = SimpleNamespace(st_dev=3, st_ino=7)
        def replaced():
            with mock.patch.object(life.sys, 'platform', 'darwin'), \
                    mock.patch.object(Path, 'stat', return_value=alias):
                return life._replaced_system_temp(item, current, pin)
        self.assertTrue(replaced())
        for info, field, value in ((alias, 'st_ino', 8), (alias, 'st_dev', 4), (pin, 'st_dev', 4),
                                   (pin, 'st_birthtime', 21), (pin, 'st_birthtime', 30), (current, 'st_birthtime', 20),
                                   (current, 'st_uid', 501), (current, 'st_mode', stat.S_IFDIR | 0o777)):
            with self.subTest(field=field, value=value), mock.patch.object(info, field, value):
                self.assertFalse(replaced())

    def test_only_transient_single_held_contention_is_distinguished(self):
        # At the scratch boundary a pending reservation can clear the
        # pressure. A one-byte residual excess still requires intervention.
        self.create('held')
        neighbor = self.directory/'neighbor'
        self.create('held', path=neighbor)
        peer = life.attach(neighbor, 'editor')
        self.addCleanup(life.release, peer, 0)
        total = self.state()['allocated'] + self.state(neighbor)['allocated'] + life.DEFAULTS['editor_bytes']
        def denied(path, retryable, reason='overlapping'):
            with self.assertRaisesRegex(ValueError, reason) as caught:
                life.attach(path, 'editor')
            self.assertEqual(isinstance(caught.exception, life.ReservationOverlap), retryable)
            return caught.exception
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0, intervention_bytes=total)
        refusal = denied(self.dest, True)
        with self.assertRaises(life.ReservationOverlap):  # Same process cannot wait for itself.
            refusal.wait_needed()
        self.set_policy(minimum_free_bytes=0, critical_free_bytes=0, soft_bytes=0, intervention_bytes=total-1)
        denied(self.dest, False, 'Workspace intervention budget')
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

    def test_missing_or_replaced_pin_cannot_admit_refresh_or_retire(self):
        result = self.create('held')
        item = self.state()
        pin = self.root/(item['id']+'.pin')
        original = self.directory/'original-pin'
        pin.rename(original)
        for replaced in (False, True):
            if replaced:
                pin.touch(mode=0o600)
            for operation in (lambda: life.attach(self.dest, 'managed'),
                              lambda: life._refresh(self.root, self.dest, item),
                              lambda: life.retire(self.dest, result['owner'])):
                with self.assertRaises((OSError, ValueError)):
                    operation()
                self.assertEqual(pin.exists(), replaced)
                self.assertEqual(self.state(), item)
                self.assertTrue(self.dest.is_dir())
            blocked = life._defer(self.root, item, ValueError('work aborted'),
                                  life.policy(self.root), self.now)
            self.assertIn('reason', blocked)
            self.assertNotIn('retry', blocked)
            self.assertEqual(self.state(), item)
        pin.unlink()
        original.rename(pin)
        self.assertTrue(life.retire(self.dest, result['owner'])['archive']['verified'])

    def test_interrupted_ready_publication_recovers_only_the_dead_creators_stage(self):
        self.create('held')
        stage = self.directory/'.sealing-interrupted-ready'
        self.dest.rename(stage)
        (stage/'uncommitted').write_text('survivor')
        record = self.state()
        record.update(stage=str(stage))
        life._save(self.root, record)
        self.now += 60
        self.idle.side_effect = ValueError('Active consumer')
        self.assertTrue(life.recover()['protected'])
        self.assertTrue(stage.is_dir())
        self.idle.side_effect = None
        self.now = self.state()['retry'] + 60
        other = self.directory/'original'
        stage.rename(other)
        stage.mkdir(mode=0o700)
        self.assertTrue(life.recover()['protected'])
        self.assertTrue(stage.is_dir())
        stage.rmdir()
        other.rename(stage)
        self.now = self.state()['retry'] + 60
        result = life.recover()
        self.assertTrue(result['retired'], result)
        self.assertFalse(stage.exists())
        restored = self.directory/'recovered'
        archive.restore(self.root/'archive', self.state()['archive']['name'], restored)
        self.assertEqual((restored/'uncommitted').read_text(), 'survivor')
        self.assertEqual((restored/self.key).read_text(), 'sealed')

    def test_crash_during_creation_keeps_all_partial_inputs(self):
        stage = self.directory/'.sealing-interrupted'
        stage.mkdir(mode=0o700)
        (stage/'uncommitted').write_text('survivor')
        record = life._new(self.dest, 'b'*32, 'a'*40, stage.stat(), 'held', life._process())
        record.update(stage=str(stage), reserve=100)
        pin = self.root/(record['id']+'.pin')
        pin.touch(mode=0o600)
        record['pin'] = [pin.stat().st_dev, pin.stat().st_ino]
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
        with mock.patch.object(ws, 'ROOT', self.dest):
            life.release(life.attach(self.dest, 'light'), 0)
        self.assertEqual(self.state()['status'], 'completed')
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
        splash = 'Library/SplashScreenCache/d6/d6'+'4'*30
        compile_dir = 'Library/Bee/artifacts/200b0aE.dag/'
        nuget = 'Builds/Tools/.local/share/NuGet/http-cache/'+'a'*40+'$ps:_api.nuget.org_v3_index.json/'
        retained = ('Builds/Tools/native-host.json', 'Builds/Tools/scale-verified.json',
                    'Builds/Diagnostics/pointer.sha', 'Builds/Preflight/Release/checks/result.json',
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
                    bee+'il2cppOutput/cpp/local.cpp', symbols+'other.bundle', splash+'.png',
                    splash.replace('/d6/', '/cc/'), 'Library/Bee/repair.dag_derived',
                    'Library/Bee/buildreport.json', 'Library/Bee/tundra.log.json',
                    bee+'HashCache/local.json',
                    'Library/Bee/CachedNodeOutput/'+32*'a'+'_notes', 'Library/ShaderCache/vfx/Foo/00/custom.bin',
                    'Library/PackageManager/Cache/index-v5/00/00/notes', 'Library/BurstCache/local.hash',
                    compile_dir+'local.rsp', 'Library/Bee/MyProject.rsp', nuget+'other.dat',
                    compile_dir+'local.dll.mvfrm', compile_dir+'Unity.Collections.UnityAdditionalFile.txt.bak',
                    'Library/Bee/artifacts/mvdfrm/UnityEngine.dll_NOTAHASH.mvfrm',
                    'Library/Bee/artifacts/csharpactions/UnityEngine-FeaturesChecked.txt_aaaa.info.bak',
                    'Library/Bee/backend1.traceevents', bee+'Features/local-FeaturesChecked.txt',
                    bee+'il2cppOutput/cpp/__Generated.notes.cpp',
                    'Library/PackageManager/projectResolution.json', 'Library/PackageManager/ProjectCache.bak')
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
                    bee+'HashCache/The Crossing.app-96ff120c.json',
                    bee+'il2cppOutput/cpp/Assembly-CSharp__17.cpp',
                    bee+'as3cq/Data/Metadata/global-metadata.dat',
                    bee+'il2cppOutput/data/Metadata/global-metadata.dat',
                    bee+'as3cq/GameAssembly.dSYM/Contents/Resources/Relocations/aarch64/GameAssembly.dylib.yml',
                    backup+'GameAssembly.dSYM/Contents/Resources/DWARF/GameAssembly.dylib',
                    backup+'il2cppOutput/Assembly-CSharp__17.cpp', 'Builds/Host/CrossingServer',
                    'Builds/Preflight/Release/checks/artifacts/Checks.dll', splash, nested+splash,
                    'Library/Bee/200b0aE.dag_derived', 'Library/Bee/Playerda213009.dag_fsmtime',
                    'Library/Bee/200b0aP.dag.outputdata', 'Library/Bee/tundra.scancache',
                    'Library/Bee/CachedNodeOutput/'+32*'a'+'_out', 'Library/ShaderCache/vfx/Foo/00/'+32*'b'+'.bin',
                    'Library/BurstCache/AotSettings_StandaloneOSX.hash', 'Library/ShaderCache/EditorEncounteredVariants',
                    'Library/PackageManager/Cache/index-v5/00/00/'+60*'c',
                    'Library/PackageManager/Cache/content-v2/sha512/00/00/'+124*'d',
                    compile_dir+'Assembly-CSharp-Editor.rsp2', compile_dir+'Unity.Collections.dll.mvfrm.rsp',
                    compile_dir+'Assembly-CSharp-Editor.dll.mvfrm', compile_dir+'Crossing.Core.UnityAdditionalFile.txt',
                    'Library/Bee/artifacts/StandaloneOSX_CodeGen/Crossing.Core.UnityAdditionalFile.txt',
                    'Library/Bee/artifacts/mvdfrm/UnityEngine.dll_0123456789ABCDEF.mvfrm',
                    'Library/Bee/artifacts/csharpactions/UnityEngine-FeaturesChecked.txt_aaaa.info',
                    'Library/Bee/artifacts/csharpactions/GameAssembly.dylib_h9g4.info',
                    bee+'Features/UnityEngine-FeaturesChecked.txt', bee+'69lv9/il2cpp.objectfiles',
                    bee+'AsyncPluginsFromLinker/lib_burst_generated.bundle', bee+'69lv9/_dummy_for_header_discovery',
                    bee+'il2cppOutput/cpp/__Generated_CodeGen.c',
                    'Library/PackageManager/ProjectCache', 'Library/PackageManager/ProjectCache.md5',
                    nuget+'repository_signatures_5.0.0.dat', nuget+'service_index.dat')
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

    def test_bee_cache_names_preserve_sealed_and_reviewed_bytes(self):
        sealed = 'Crossing/Library/Bee/artifacts/200b0aE.dag/Assembly-CSharp-Editor.dll.mvfrm'
        self.create('held')
        path = self.dest/sealed
        path.parent.mkdir(parents=True)
        path.write_bytes(b'original')
        seal = json.loads((self.dest/ws.SEAL).read_bytes())
        seal['files'][sealed] = ws.sha(path)
        kept = life._selection(self.dest, seal, life._inventory(self.dest)[0], {})
        self.assertEqual(kept[sealed], ws.sha(path))
        path.write_bytes(b'edited input')
        entries = life._inventory(self.dest)[0]
        with self.assertRaisesRegex(ValueError, 'Unreviewed inputs'):
            life._selection(self.dest, seal, entries, {})
        approved = {sealed: ws.sha(path)}
        self.assertEqual(life._selection(self.dest, seal, entries, approved)[sealed], approved[sealed])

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
        module = 'com.unity.modules.uielements/package.json'
        for copy in (self.dest/'Crossing/Library/PackageCache'/module, packages/module):
            copy.parent.mkdir(parents=True, exist_ok=True)
            copy.write_text('stock')
        entries = life._inventory(self.dest)[0]
        with mock.patch.object(life, '_builtin_packages', return_value=None):
            fallback = life._selection(self.dest, seal, entries, {})
        self.assertIn(key+'stock.png', fallback)
        with mock.patch.object(life, '_builtin_packages', return_value=packages) as resolve:
            selected = life._selection(self.dest, seal, entries, {})
            resolve.assert_called_once_with(self.dest)
        self.assertEqual(set(fallback)-set(selected), {key+'stock.png', 'Crossing/Library/PackageCache/'+module})
        for name in ('edited.cs', 'local.cs', 'local.pdb', 'sealed.png'):
            self.assertEqual(selected[key+name], ws.sha(self.dest/(key+name)))

    def test_registry_package_requires_sealed_pin_and_matching_installed_tarball(self):
        # Editor package storage can change. Missing proof must retain the file.
        # The lifecycle owner compares each installed tarball once per selection.
        self.create()
        package = 'com.unity.searcher'
        builtin = self.directory/'BuiltInPackages'
        offered = self.directory/'Editor'/f'{package}-4.9.5.tgz'
        legal = ('LICENSE.md', 'Third Party Notices.md', 'copyright.txt', 'COPYING', 'Licences/data.meta',
                 'CREDITS.md', 'AUTHORS', 'Docs/LEGAL.txt', 'TERMS.md', 'CREDITS.md.meta', 'AUTHORS.meta',
                 'Docs/LEGAL.txt.meta', 'TERMS.md.meta')
        ordinary = ('stock.cs', 'Authoring.cs', 'Authors.cs', 'TermsPanel.cs', 'MyCredits.md')
        offered.parent.mkdir()
        with tarfile.open(offered, 'w:gz') as stream:
            for name in ordinary + ('edited.cs', 'sealed.cs') + legal:
                entry = tarfile.TarInfo('package/'+name)
                entry.size = len(name)
                stream.addfile(entry, io.BytesIO(name.encode()))
        fp = hashlib.sha1(offered.read_bytes(), usedforsecurity=False).hexdigest()
        prefix = 'Crossing/Library/PackageCache/'+package+'@'+fp[:12]+'/'
        for name in ordinary + ('edited.cs', 'local.cs', 'sealed.cs') + legal:
            path = self.dest/(prefix+name)
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text('different' if name == 'edited.cs' else name)
        pin = 'Crossing/Packages/packages-lock.json'
        resolution = 'Crossing/Library/PackageManager/projectResolution.json'
        for key, data in [
                (pin, dict(dependencies={package: dict(version='4.9.5', source='registry',
                                                       url='https://packages.unity.com')})),
                (resolution, dict(outputs={package+'@4.9.5': dict(name=package, source='registry',
                    version='4.9.5', fingerprint=fp, resolvedPath=str(self.dest/prefix))}))]:
            (self.dest/key).parent.mkdir(parents=True, exist_ok=True)
            (self.dest/key).write_text(json.dumps(data))
        seal = json.loads((self.dest/ws.SEAL).read_bytes())
        for k in (pin, prefix+'sealed.cs'):
            seal['files'][k] = ws.sha(self.dest/k)
        entries = life._inventory(self.dest)[0]
        self.enterContext(mock.patch.object(life, '_builtin_packages', return_value=builtin))
        self.enterContext(mock.patch.object(Path, 'home', return_value=self.directory))
        def selected():
            return life._selection(self.dest, seal, entries, {})
        selected_files = selected()
        for name in ordinary + legal:
            self.assertNotIn(prefix+name, selected_files)
        for name in ('edited.cs', 'local.cs', 'sealed.cs'):
            self.assertIn(prefix+name, selected_files)
        original = offered.read_bytes()
        offered.write_bytes(b'unverified')
        self.assertIn(prefix+'stock.cs', selected())
        cache = self.directory/'Library/Caches/Unity/upm/db/content-v2/sha1'/fp[:2]/fp[2:4]/fp[4:]
        cache.parent.mkdir(parents=True)
        offered.unlink()
        cache.write_bytes(original)
        self.assertEqual(selected(), selected_files | {prefix+k: ws.sha(self.dest/(prefix+k)) for k in legal})
        original_pin = seal['files'][pin]
        seal['files'][pin] = '0'*64
        reviewed = life._selection(self.dest, seal, entries, {pin: original_pin})
        self.assertIn(prefix+'stock.cs', reviewed)
        seal['files'][pin] = original_pin
        (self.dest/resolution).write_text('{}')
        self.assertIn(prefix+'stock.cs', selected())

    def test_live_pin_does_not_delay_cleanup_after_last_use(self):
        self.create()
        first = life.attach(self.dest, 'managed')
        last = life.attach(self.dest, 'light')
        try:
            self.now += life.DEFAULTS['grace_s'] + 1
            active = self.state()
            result = life.recover()
            self.assertFalse(result['retired'])
            self.assertIn('Workspace pin busy', result['protected'][0]['reason'])
            self.assertEqual(active, self.state())
        finally:
            with mock.patch.object(ws, 'ROOT', self.dest):
                life.release(first, 0)
                self.assertTrue(self.dest.is_dir())
                life.release(last, 0)
        self.assertEqual(self.state()['retry'], 0)
        self.assertTrue(life.recover()['retired'])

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
