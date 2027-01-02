"""Offline contracts for staged sources and private per-user scheduling."""
from contextlib import redirect_stdout
import ctypes
import errno
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
import py_compile
import signal
import stat
import subprocess
import sys
import tarfile
import tempfile
import time
import unittest
from unittest import mock

import workspace as ws
import workspace_lifecycle as life
import toolchain
sys.path.insert(0, str(ws.ROOT/'benchmark'))
import isolation


def fixture_registry(test, directory):
    # Resolve the verified runner's source before selecting the isolated
    # registry used by this test. Product contents are still checked normally.
    reviewed = ws.source_rights._reviewed_digest()
    test.enterContext(mock.patch.object(ws.source_rights, '_reviewed_digest', return_value=reviewed))
    test.enterContext(mock.patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(directory)))
    return reviewed


class Fixture(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix="owned fixture ")
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.reviewed = fixture_registry(self, self.root/'registry')
        self.dest = self.root/'isolated copy'
        self.original = self.root/'source'
        self.original.write_text('original')
        self.key = 'Crossing/Assets/X.cs'
        self.baseline = {self.key: ws.sha(self.original), self.key+'.meta': ws.sha(self.original)}
        self.h = ws.sha(self.original)
        self.rev = '1' * 40

    def export(self, dest, rev):
        for key in self.baseline:
            (dest/key).parent.mkdir(parents=True, exist_ok=True)
            (dest/key).write_text('original')
        return dict(self.baseline)

    def overlay(self, name, entries):
        path = self.root/name
        path.write_text(json.dumps({k: dict(before=a, after=ws.sha(b) if b else None,
                                            file=b.name if b else None) for k, a, b in entries}))
        return path

    def build(self, *layers, take=()):
        with mock.patch.object(ws, 'git', return_value=self.rev.encode()), mock.patch.object(ws, 'export', self.export), \
                mock.patch.object(ws.source_rights, 'require_products', return_value=ws.source_rights.inventory_id()):
            return ws.create(self.dest, self.rev, layers, take)

    def git_checkout(self):
        checkout = self.root/'checkout'
        checkout.mkdir()
        env = dict(PATH=os.defpath, GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL=os.devnull, GIT_ALLOW_PROTOCOL='')

        def git(*args):
            return subprocess.check_output(['/usr/bin/git', '-C', checkout, *args], env=env)

        git('init', '-q', '--template=')
        return checkout, git

    def commit(self, git):
        git('add', '-f', '--all')
        git('-c', 'user.name=Checkout Fixture', '-c', 'user.email=fixture@example.invalid',
            'commit', '-qm', 'Checkout fixture')
        return git('rev-parse', 'HEAD').decode().strip()

    def test_only_explicit_root_files_may_join_the_source_roots(self):
        for path in ('AGENTS.md', 'README.md', '.gitignore', '.github/workflows/crossing-checkout.yml'):
            ws.controlled(path)
        for path in ('private.md', '.gitignore/local', 'AGENTS.md/private', '../README.md', 'design/notes.md',
                     '.agents/private.md', '.github/private.yml', '.github/workflows/other.yml',
                     '.github/workflows/crossing-checkout.yml/private'):
            with self.subTest(path=path), self.assertRaises(ValueError):
                ws.controlled(path)

    def test_git_export_contains_only_approved_tracked_checkout_files(self):
        checkout, git = self.git_checkout()
        expected = {
            '.gitignore', 'AGENTS.md', 'README.md', '.github/workflows/crossing-checkout.yml',
            '.agents/skills/crossing-release/SKILL.md', 'Crossing/ProjectSettings/ProjectVersion.txt',
            'benchmark/isolation.py',
        }
        bundle = 'Crossing/Tests/Fixtures/Situations/queued-intent/'
        catalogue = 'Crossing/Tests/Fixtures/Situations/catalogue.json'
        situation = {bundle+'source.json', bundle+'original.rcm', bundle+'inputs.json', bundle+'expected.json'}
        examples = {'Crossing/Tests/Fixtures/Scenarios/watch-clock/original.rcm',
                    'Crossing/Tests/Fixtures/Scenarios/flight/contact.rcm',
                    'Crossing/Tests/Fixtures/PositionIssue/match.rcm'}
        expected.update(situation | examples | {catalogue})
        withheld = {'.agents/private.md', '.github/workflows/other.yml', 'design/private.md'}
        for key in expected | withheld:
            file = checkout/key
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_text(key)
        (checkout/catalogue).write_text('{"version":1,"cases":{"SCENARIOS.DuelChecks.QueuedIntentBoundary":["queued-intent"]}}')
        revision = self.commit(git)
        (checkout/'Crossing'/'untracked.txt').write_text('local')
        # Product lineage has its own tests. Check the actual export and seal
        # scanner with a tiny Git tree and independently expected path set.
        approved = {key: ws.sha(checkout/key) for key in expected}
        with mock.patch.object(ws, 'ROOT', checkout), \
                mock.patch.object(ws.source_rights, 'checked_inputs',
                                  side_effect=lambda entries: (self.reviewed, {key: ws.sha(path)
                                                                               for key, path in entries})), \
                mock.patch.object(ws.source_rights, 'require_products'):
            self.dest.mkdir()
            self.assertEqual(ws.export(self.dest, revision), approved)
            cold = self.root/'cold-export'
            cold.mkdir()
            with mock.patch.object(ws, '_checkout_candidates', return_value=set()):
                self.assertEqual(ws.export(cold, revision), approved)
            for kind, key in (('Unlisted recording', 'Crossing/Tests/capture.rcm'),
                              ('Unlisted recording', 'Crossing/Tests/Fixtures/Scenarios/flight/capture.rcm'),
                              ('Unexpected saved situation', bundle+'extra.json'),
                              ('Unexpected saved situation', bundle+'nested/original.rcm'),
                              ('Incomplete or unlisted', bundle.replace('queued-intent/', 'wrong-id/')+'source.json')):
                with self.subTest(key=key):
                    file = checkout/key
                    file.parent.mkdir(parents=True, exist_ok=True)
                    file.write_text('unlisted data')
                    invalid = self.commit(git)
                    with self.assertRaisesRegex(ValueError, kind):
                        ws.export(cold, invalid)
                    file.unlink()
            expected_json = checkout/(bundle+'expected.json')
            expected_json.unlink()
            invalid = self.commit(git)
            with self.assertRaisesRegex(ValueError, 'Incomplete or unlisted'):
                ws.export(cold, invalid)
            expected_json.write_text(bundle+'expected.json')
            workflow = checkout/'.github/workflows/crossing-checkout.yml'
            workflow.unlink()
            workflow.symlink_to('other.yml')
            unsafe = self.commit(git)
            with self.assertRaisesRegex(ValueError, 'Unsupported git entry'):
                ws.export(self.dest, unsafe)

    def test_managed_source_admits_selected_inputs_without_asset_scan(self):
        bounds = 'Crossing/Assets/Valley/Resources/Valley/Kits/CombatPatrolCU_LOD0.asset'
        unrelated = 'Crossing/Assets/Valley/Unrelated.cs'
        self.baseline.update({key: self.h for key in (unrelated, unrelated+'.meta')})
        approved = []
        for key in (bounds, bounds+'.meta', ws.source_rights.PRODUCT_KEY):
            file = self.root/Path(key).name
            file.write_bytes((ws.ROOT/key).read_bytes())
            approved.append((key, None, file))
        self.build(self.overlay('physical sources', approved))
        source = self.dest/self.key
        physical = self.dest/bounds
        (self.dest/unrelated).write_text('changed rendering input')
        # This isolated lifecycle registry has no copy of the runner's
        # checkout registration. The live origin test uses a real local ref.
        active = json.loads(ws.source_rights.PRODUCTS.read_bytes())
        with ws.lease(self.dest, None, read_only=True) as seal, \
                mock.patch.object(ws.source_rights, '_current_registry', return_value=(active, self.reviewed)), \
                mock.patch.object(ws.source_rights, 'checked_inputs',
                                  side_effect=AssertionError('unrelated assets read')):
            observed = {self.key: ws.sha(source), bounds: ws.sha(physical)}
            identity = ws.verify_managed_inputs(self.dest, seal, observed)
            self.assertEqual(identity, seal['privateSources'])
            # A forged dictionary may keep the correct lifecycle id,
            # workspace inode and owner. Reject it even when the file is intact.
            forged = seal | {'files': seal['files'] | {bounds: self.h}}
            with self.assertRaisesRegex(ValueError, 'Changed workspace seal contents'):
                ws.verify_managed_inputs(self.dest, forged, observed | {bounds: self.h})
            (self.dest/unrelated).unlink()
            self.assertEqual(ws.verify_managed_inputs(self.dest, seal, observed), identity)
            registry = self.dest/ws.source_rights.PRODUCT_KEY
            approved_registry = registry.read_bytes()
            registry.write_bytes(approved_registry + b'\n')
            with self.assertRaisesRegex(ValueError, 'Changed managed asset approval'):
                ws.verify_managed_inputs(self.dest, seal, observed)
            registry.write_bytes(approved_registry)
            original = physical.read_bytes()
            changed = original.replace(b'm_Extent: {x: 0.39974892,', b'm_Extent: {x: 0.49974892,')
            self.assertNotEqual(changed, original)
            physical.write_bytes(changed)
            with self.assertRaisesRegex(ValueError, 'Changed or undeclared managed input'):
                ws.verify_managed_inputs(self.dest, seal, observed | {bounds: ws.sha(physical)})
            with self.assertRaisesRegex(ValueError, 'Changed or undeclared managed input'):
                ws.verify_managed_inputs(self.dest, seal, observed | {'Crossing/Assets/Unlisted.asset': self.h})
            source.chmod(0o700)
            with self.assertRaisesRegex(ValueError, 'changed executable metadata'):
                ws.verify_managed_inputs(self.dest, seal, {self.key: ws.sha(source)})
            source.unlink()
            source.symlink_to(self.original)
            with self.assertRaisesRegex(ValueError, 'Link in'):
                ws.verify_managed_inputs(self.dest, seal, {self.key: self.h})

    def test_live_managed_reuse_checks_current_origins_on_the_same_seal(self):
        import affected
        rights = ws.source_rights
        checkout, git = self.git_checkout()
        git('symbolic-ref', 'HEAD', 'refs/heads/main')
        registry = checkout/rights.PRODUCT_KEY
        registry.parent.mkdir(parents=True)
        original = rights.PRODUCTS.read_bytes()
        registry.write_bytes(original)
        self.commit(git)
        contract = 'Blender/Masters/CombatPatrolCU.json'
        bounds = 'Crossing/Assets/Valley/Resources/Valley/Kits/CombatPatrolCU_LOD0.asset'
        direct = 'Crossing/Assets/Resources/RidgeLod.json'
        products = json.loads(original)
        source = products['masters'][contract][1]
        self.assertIn(direct, products['products'])
        approved = []
        for name in (rights.PRODUCT_KEY, direct, bounds, bounds+'.meta', direct+'.meta'):
            copy = self.root/Path(name).name
            copy.write_bytes((ws.ROOT/name).read_bytes())
            approved.append((name, None, copy))
        with mock.patch.object(ws, 'ROOT', checkout):
            self.build(self.overlay('reviewed inputs', approved))
        # Execute the same live readers as targeted dispatch. Only the
        # installation path and this reduced projection list are synthetic.
        observed = {k: ws.sha(self.dest/k) for k in (bounds, direct)}
        with mock.patch.object(rights, '__file__', str(self.dest/'Crossing/Tools/KitTransfer/source_rights.py')), \
                mock.patch.object(rights, 'PRODUCTS', self.dest/rights.PRODUCT_KEY), \
                mock.patch.object(affected, 'PROJECT', self.dest/'Crossing'), \
                mock.patch.object(affected.scenario.projections, 'patrol_inputs',
                                  return_value=[self.dest/k for k in observed]), \
                mock.patch.object(rights, '_scope', side_effect=AssertionError('full asset rescan')):
            def admit(recheck=False):
                identity, _, approval = affected.verified_managed_source(observed, {}, recheck=recheck)
                return identity, approval

            expected = admit()
            self.assertEqual(admit(True), expected)
            # Changing the source hold alone must invalidate admission even
            # when the earlier review and the measured bytes are unchanged.
            revised = json.loads(original)
            revised['sources'][source]['status'] = 'held'
            registry.write_text(json.dumps(revised))
            with self.assertRaisesRegex(ValueError, 'Changed managed asset origin'):
                admit(True)
            self.commit(git)
            registry.write_bytes(original)
            with self.assertRaisesRegex(ValueError, 'Changed managed asset origin'):
                admit()
            self.commit(git)
            self.assertEqual(admit(), expected)
            revised = json.loads(original)
            revised['masters'][contract][0] = '0'*64
            registry.write_text(json.dumps(revised))
            self.commit(git)
            with self.assertRaisesRegex(ValueError, 'Changed managed asset lineage'):
                admit()
            revised = json.loads(original)
            del revised['products'][direct]
            registry.write_text(json.dumps(revised))
            self.commit(git)
            with self.assertRaisesRegex(ValueError, 'Changed managed asset lineage'):
                admit()
            revised = json.loads(original)
            revised['masters']['Blender/Cutwater.json'][0] = '1'*64
            registry.write_text(json.dumps(revised))
            self.commit(git)
            self.assertEqual(admit(True), expected)
            registry.write_bytes(original)
            self.commit(git)
            self.assertEqual(admit(), expected)

    def test_reviewed_stage_case_matches_the_signed_build_imports(self):
        imports = json.loads((ws.ROOT/ws.STAGE_IMPORTS).read_bytes())
        case = imports['cases']['unity-6000.7.1f1-stage']
        pairs = case['changes']
        # Independent reference: both build 20a457ef and 823968a9 recorded
        # this exact import fingerprint before Stage policy was data driven.
        self.assertEqual(
            hashlib.sha256(json.dumps(pairs, sort_keys=True).encode()).hexdigest(),
            '7e7d86fdbb061d47206144fc7f25b211acab7dacfce559ddb6d80350b0bcb64d')
        version = 'ae20ba5acb5f301326dbc63334f1ce9a837a1da36c4ed2f2d85079646468a166'
        ws._require_stage_import(imports, version, pairs)
        key = 'Crossing/ProjectSettings/ProjectSettings.asset'
        with self.assertRaisesRegex(ValueError, 'Unreviewed Stage import writes'):
            ws._require_stage_import(imports, version, pairs | {key: [pairs[key][0], self.h]})
        with self.assertRaisesRegex(ValueError, 'Unreviewed Stage import writes'):
            ws._require_stage_import(imports, self.h, pairs)

    def test_stage_imports_require_exact_bytes_and_a_committed_case(self):
        checkout, git = self.git_checkout()
        policy = checkout/ws.STAGE_IMPORTS
        policy.parent.mkdir(parents=True)
        import_file = self.root/'stage-imports.json'
        key = 'Crossing/ProjectSettings/ProjectSettings.asset'
        self.baseline.update({key: self.h, ws.PROJECT_VERSION: self.h})
        import_changes = self.dest/key

        def stage(payload, *, commit):
            text = json.dumps(payload)
            if commit:
                policy.write_text(text)
                self.rev = self.commit(git)
            import_file.write_text(text)
            layer = self.overlay('policy', [(ws.STAGE_IMPORTS, None, import_file)])
            with mock.patch.object(ws, 'ROOT', checkout):
                self.build(layer)
            marker = self.dest/ws.SEAL
            return json.loads(marker.read_bytes()), ws.sha(marker)

        first = dict(projectVersion=self.h, changes={key: [self.h, hashlib.sha256(b'unity import').hexdigest()]})
        payload = dict(schema=1, cases={'initial-case': first})
        seal, stamp = stage(payload, commit=True)
        import_changes.write_bytes(b'unity import')
        with mock.patch.object(ws.source_rights, 'registered_source', return_value=seal):
            self.assertEqual(ws.verify_stage_import(self.dest, seal, stamp), {key: ws.sha(import_changes)})
            import_changes.write_bytes(b'unity import\n')
            with self.assertRaisesRegex(ValueError, 'Unreviewed Stage import writes'):
                ws.verify_stage_import(self.dest, seal, stamp)

        second_data = b'new supported import'
        second = dict(projectVersion=self.h, changes={key: [self.h, hashlib.sha256(second_data).hexdigest()]})
        payload['cases']['next-reviewed-case'] = second
        for committed in (False, True):
            with self.subTest(committed=committed):
                self.dest = self.root/f'candidate-{committed}'
                seal, stamp = stage(payload, commit=committed)
                (self.dest/key).write_bytes(second_data)
                with mock.patch.object(ws.source_rights, 'registered_source', return_value=seal):
                    if committed:
                        self.assertEqual(ws.verify_stage_import(self.dest, seal, stamp),
                                         {key: ws.sha(self.dest/key)})
                        (self.dest/self.key).write_text('changed non-import source')
                        with self.assertRaisesRegex(ValueError, 'Staged input changed'):
                            ws.verify_stage_import(self.dest, seal, stamp)
                    else:
                        with self.assertRaisesRegex(ValueError, 'must match the registered source commit'):
                            ws.verify_stage_import(self.dest, seal, stamp)

    def test_only_generated_tool_bytecode_and_regular_plugin_are_excluded(self):
        # A cache-shaped directory in Unity inputs must never hide a source
        # from either the scanner or the lifecycle classification.
        module = self.dest/'Crossing/Tools/fixture.py'
        module.parent.mkdir(parents=True)
        module.write_text('VALUE = 3\n')
        compiled = Path(py_compile.compile(str(module),doraise=True))
        key = compiled.relative_to(self.dest).as_posix()
        self.assertTrue(ws.excluded(key))
        self.assertTrue(life._disposable(key))
        plugin = self.dest/ws.PLUGIN
        plugin.parent.mkdir(parents=True)
        plugin.write_bytes(b'generated plugin fixture')
        self.assertEqual(ws.files(self.dest),{'Crossing/Tools/fixture.py':ws.sha(module)})
        for path in ('Crossing/Tools/__pycache__/private.pyc',
                     'Crossing/Tools/__pycache__/project.bytes',
                     'Crossing/Assets/Resources/__pycache__/'+compiled.name,
                     'Crossing/Assets/StreamingAssets/__pycache__/'+compiled.name,
                     'Crossing/Packages/local/__pycache__/'+compiled.name,
                     'Crossing/ProjectSettings/__pycache__/'+compiled.name):
            with self.subTest(path=path):
                self.assertFalse(ws.excluded(path))
                self.assertFalse(life._disposable(path))
                with self.assertRaises(ValueError):
                    ws.controlled(path)
        plugin.unlink()
        plugin.mkdir()
        (plugin/'hidden.bytes').write_bytes(b'foreign')
        with self.assertRaises(ValueError):
            ws.files(self.dest)
        with self.assertRaises(ValueError):
            ws.controlled(ws.PLUGIN+'/hidden.bytes')

    def test_ordered_change_add_remove_and_reuse(self):
        new = self.root/'candidate'
        new.write_text('new')
        key = 'Crossing/Assets/Y.cs'
        a = self.overlay('a', [(self.key, self.h, new), (key, None, new),
                               (key+'.meta', None, self.original)])
        b = self.overlay('b', [(self.key, ws.sha(new), None), (self.key+'.meta', self.h, None)])
        result = self.build(a, b)
        self.assertEqual((result['inputs'], result['changes']), (2, 5))
        self.assertFalse((self.dest/self.key).exists())
        self.assertEqual(self.original.read_text(), 'original')
        inode = (self.dest/key).stat().st_ino
        for folder in ['Temp', 'Logs', 'Library', 'UserSettings']:
            (self.dest/'Crossing'/folder).mkdir()
        owner = ['--owner', result['owner']]
        self.enterContext(mock.patch.object(life, '_maintenance', return_value=mock.MagicMock()))
        self.enterContext(mock.patch.object(life, '_quiescent'))
        with mock.patch.object(ws, 'ROOT', self.dest):
            self.assertTrue(ws.main(['verify', str(self.dest)])['verified'])
            with self.assertRaisesRegex(ValueError, 'Unowned workspace'):
                ws.main(['remove', str(self.dest), *owner])
        for _ in range(2):
            self.assertTrue(ws.main(['reset', str(self.dest), *owner])['verified'])
            self.assertEqual((self.dest/key).stat().st_ino, inode)
        self.assertTrue((self.dest/'Crossing/Library').is_dir())
        self.assertFalse((self.dest/'Crossing/Temp').exists())
        with self.assertRaises(ValueError):
            ws.main(['remove', str(self.dest), '--owner', 'stale'])
        with ws.lease(self.dest, result['owner']):
            with self.assertRaises(BlockingIOError):
                ws.main(['remove', str(self.dest), *owner])
            with self.assertRaises(BlockingIOError):
                ws.main(['verify', str(self.dest)])
        with ws.lease(self.dest, None, read_only=True):
            self.assertTrue(ws.main(['verify', str(self.dest)])['verified'])
            for action in ('reset', 'remove'):
                with self.assertRaises(BlockingIOError):
                    ws.main([action, str(self.dest), *owner])
            with self.assertRaises(BlockingIOError), ws.lease(self.dest, None):
                self.fail('A writer overlapped verification')
        (self.dest/key).write_text('invalid')
        with self.assertRaisesRegex(ValueError, 'Staged input changed'):
            ws.main(['verify', str(self.dest)])
        with self.assertRaisesRegex(ValueError, 'Unreviewed inputs'):
            ws.main(['remove', str(self.dest), *owner])
        (self.dest/key).write_text('new')
        # This fixture uses a synthetic commit. Exercise actual archival and
        # extraction with the Git lookup stubbed only for its synthetic tree.
        import workspace_archive as archive
        with mock.patch.object(archive, '_tree', return_value=(self.rev, {})), \
                mock.patch.object(archive, '_blobs', return_value=mock.MagicMock()):
            ws.main(['remove', str(self.dest), *owner])
        self.assertFalse(self.dest.exists())

    def test_staged_revision_owns_projection_contract(self):
        contract = self.root/'contract'
        contract.write_text("def check(root, cache=None):\n"
                            "    if cache is not False or (root/'Assets/X.cs').read_text()!='original':\n"
                            "        raise ValueError('wrong staged input')\n")
        def candidate():
            return self.overlay('staged', [('Crossing/Directory.Build.targets', None, self.original),
                                           ('Crossing/Tools/projections.py', None, contract)])
        safe = contract.read_text()
        contract.write_text("def check(root, cache=None): raise ValueError('reader mismatch')\n")
        with self.assertRaisesRegex(ValueError, 'reader mismatch'):
            self.build(candidate())
        self.assertFalse(self.dest.exists())
        for action in ("write_text('tampered')", "chmod(0o700)"):
            contract.write_text(safe + f"    (root/'Assets/X.cs').{action}\n")
            with self.subTest(action=action), self.assertRaisesRegex(ValueError, 'changed during projection'):
                self.build(candidate())
            self.assertFalse(self.dest.exists())
        contract.write_text(safe)
        self.assertEqual(self.build(candidate())['inputs'], len(self.baseline)+2)
        self.assertFalse((self.dest/'Crossing/Builds').exists())

    def test_verification_shares_one_read_only_within_each_check(self):
        # Tiny fixture through both package boundaries. Count actual data
        # hashes independently of manifest, registration, and policy reads.
        key = 'Crossing/ProjectSettings/ProjectSettings.asset'
        self.baseline[key] = self.h
        self.build()
        seal = json.loads((self.dest/ws.SEAL).read_bytes())
        info = ws.ROOT.stat()
        self.assertEqual(seal['sourceCheckout'], dict(path=str(ws.ROOT), device=info.st_dev, inode=info.st_ino))
        counts = {(self.dest/k).stat().st_ino:0 for k in self.baseline}
        digest = ws.hashlib.file_digest
        def count(stream, *args, **kwargs):
            inode = os.fstat(stream.fileno()).st_ino
            if inode in counts:
                counts[inode] += 1
            return digest(stream, *args, **kwargs)
        # Only this fixture's complete-product membership is synthetic.
        with mock.patch.object(ws.hashlib, 'file_digest', count), \
                mock.patch.object(ws.source_rights, 'require_products', return_value=seal['privateSources']):
            for i in (1, 2):
                self.assertTrue(ws.main(['verify', str(self.dest)])['verified'])
                self.assertEqual(set(counts.values()), {i})
            with ws.package_inputs(self.dest) as approved:
                self.assertEqual(approved, seal['privateSources'])
                self.assertEqual(set(counts.values()), {3})
            self.assertEqual(set(counts.values()), {4})
            with self.assertRaisesRegex(ValueError, 'Unreviewed Stage import'):
                with ws.package_inputs(self.dest):
                    (self.dest/key).write_text('tampered')
            (self.dest/key).write_text('original')
            with ws.package_inputs(self.dest):
                pass

    def test_verification_refuses_swaps_and_recovers_after_interrupt(self):
        self.build()
        path = self.dest/self.key
        check = ['verify', str(self.dest)]
        previous = path.stat()
        path.write_text('tampered')
        os.utime(path, ns=(previous.st_atime_ns, previous.st_mtime_ns))
        self.assertEqual(previous.st_size, path.stat().st_size)
        with self.assertRaisesRegex(ValueError, 'Staged input changed'):
            ws.main(check)
        path.write_text('original')
        real = ws.source_rights.checked_inputs
        def replace(entries):
            checked = real(entries)
            other = self.root/'other'
            other.write_bytes(path.read_bytes())
            other.replace(path)
            return checked
        with mock.patch.object(ws.source_rights, 'checked_inputs', replace), \
                self.assertRaisesRegex(ValueError, 'changed during verification'):
            ws.main(check)
        with mock.patch.object(ws.source_rights, 'checked_inputs', side_effect=KeyboardInterrupt), \
                self.assertRaises(KeyboardInterrupt):
            ws.main(check)
        self.assertTrue(ws.main(check)['verified'])

    def test_verification_requires_its_registered_seal(self):
        self.build()
        first = self.dest
        self.dest = self.root/'second'
        self.build()
        path = first/ws.SEAL
        original = path.read_bytes()
        seal = json.loads(original)
        forged = dict(seal, sourceCheckout=dict(seal['sourceCheckout'], path=str(self.root)))
        for data in ((self.dest/ws.SEAL).read_bytes(), json.dumps(dict(seal, owner='0'*32)).encode(),
                     json.dumps(forged).encode()):
            path.write_bytes(data)
            for action in ('verify', 'plan'):
                with self.subTest(action=action), self.assertRaisesRegex(ValueError, 'workspace|clone donor'):
                    ws.main([action, str(first)])
        path.write_bytes(original)
        self.assertTrue(ws.main(['verify', str(first)])['verified'])
        with self.assertRaisesRegex(ValueError, 'Changed workspace seal during read'):
            with ws.lease(first, None, read_only=True):
                path.write_bytes(json.dumps(forged).encode())
        path.write_bytes(original)
        self.assertTrue(ws.main(['verify', str(first)])['verified'])

    def test_concurrent_checks_share_a_lease_without_sharing_stale_results(self):
        from concurrent.futures import ThreadPoolExecutor
        from threading import Barrier
        owner = self.build()['owner']
        readers = Barrier(2, timeout=10)
        check = ['verify', str(self.dest)]
        real = ws.source_rights.checked_inputs
        def read(entries):
            readers.wait()
            with self.assertRaises(BlockingIOError), ws.mutation(self.dest, owner):
                self.fail('Writer admitted over shared verification')
            return real(entries)
        with mock.patch.object(ws.source_rights, 'checked_inputs', read), ThreadPoolExecutor(2) as pool:
            results = list(pool.map(ws.main, (check, check)))
        self.assertEqual([r['verified'] for r in results], [True, True])
        with ws.mutation(self.dest, owner):
            (self.dest/self.key).write_text('tampered')
        with self.assertRaisesRegex(ValueError, 'Staged input changed'):
            ws.main(check)

    def test_invalid_sources(self):
        link = self.root/'link'
        link.symlink_to(self.original)
        for row in [[(self.key, 'wrong', self.original)], [('Crossing/Assets/Y.cs', None, self.original)],
                    [('Crossing/../z', None, self.original)], [('other/file', None, self.original)],
                    [(self.key, self.h, link)], [(self.key, self.h, None)]]:
            with self.subTest(row=row), self.assertRaises(ValueError):
                self.build(self.overlay('bad', row))
            self.assertFalse(self.dest.exists())
        self.assertFalse(list(self.root.glob('.sealing-*')))

    def test_read_only_stack_matches_merged_capture(self):
        self.build()
        changed = self.root/'candidate'
        changed.write_text('worker')
        merged = self.root/'merged'
        merged.write_text('reviewed registration')
        key = 'Crossing/Tools/entry.py'
        a = self.overlay('a', [(self.key, self.h, changed)])
        b = self.overlay('b', [(self.key, self.h, changed), (key, None, changed)])
        c = self.overlay('c', [(self.key, ws.sha(changed), merged)])
        report = ws.main(['plan', str(self.dest), '--overlay', str(a),
                          '--overlay', str(b), '--overlay', str(c)])
        self.assertTrue(report['ready'])
        self.assertEqual([r['kind'] for r in report['writes']], ['disjoint','shared','disjoint','dependent'])
        self.assertEqual([r.get('requires') for r in report['writes']], [None,1,None,1])
        self.assertEqual(report['changed'], [self.key, key])
        self.assertEqual(report['invalidated_checks'], 'all')
        self.assertEqual(ws.files(self.dest), self.baseline)
        self.dest = self.root/'merged copy'
        self.assertEqual(self.build(a, b, c)['changes'], 3)
        self.assertEqual((self.dest/self.key).read_bytes(), merged.read_bytes())
        self.assertEqual((self.dest/key).read_bytes(), changed.read_bytes())

    def test_plan_reports_all_conflicts_and_rejects_stale_creation(self):
        self.build()
        changed = self.root/'candidate'
        changed.write_text('worker')
        conflict = self.root/'other'
        conflict.write_text('other')
        key = 'Crossing/Tools/entry.py'
        a = self.overlay('a', [(self.key, self.h, changed), (key, ws.sha(changed), conflict)])
        b = self.overlay('b', [(self.key, self.h, conflict), (key, None, changed),
                               (self.key+'.meta', ws.sha(conflict), changed)])
        flags = ['plan', str(self.dest), '--overlay', str(a), '--overlay', str(b)]
        # Keep the sealed runner's trusted product identity while exercising
        # the same CLI parser, validator, JSON output and refusal exit code.
        with redirect_stdout(io.StringIO()) as output:
            self.assertEqual(ws.command(flags), 1)
        report = json.loads(output.getvalue())
        self.assertFalse(report['ready'])
        self.assertEqual([r['kind'] for r in report['writes']],
                         ['disjoint','out_of_order','conflicting','disjoint','stale'])
        self.assertEqual(report['writes'][1]['requires'], 2)
        self.assertEqual(ws.files(self.dest), self.baseline)
        with self.assertRaisesRegex(ValueError, 'Stale overlay base'):
            ws.source_plan([a,b], [], self.baseline)

    def test_shared_removals_and_duplicate_payload_validation(self):
        gone = self.overlay('delete', [(self.key, self.h, None), (self.key+'.meta', self.h, None)])
        steps, result, _ = ws.source_plan([gone, gone], [], self.baseline)
        self.assertEqual((len(steps), result), (2, {}))
        changed = self.root/'candidate'
        changed.write_text('worker')
        copy = self.root/'duplicate'
        copy.write_bytes(changed.read_bytes())
        a = self.overlay('a', [(self.key, self.h, changed)])
        b = self.overlay('b', [(self.key, self.h, copy)])
        copy.write_text('tampered')
        with self.assertRaisesRegex(ValueError, 'Changed overlay source'):
            ws.source_plan([a,b], [], self.baseline, report={})

    def test_equal_contents_cannot_mask_different_executable_additions(self):
        executable = self.root/'executable'
        executable.write_bytes(self.original.read_bytes())
        executable.chmod(0o700)
        key = 'Crossing/Tools/launcher.sh'
        a = self.overlay('a', [(key, None, self.original)])
        b = self.overlay('b', [(key, None, executable)])
        report = {}
        ws.source_plan([a, b], [], self.baseline, report=report)
        self.assertFalse(report['ready'])
        self.assertEqual(report['writes'][1]['kind'], 'conflicting')
        with self.assertRaisesRegex(ValueError, 'Stale overlay base'):
            ws.source_plan([a, b], [], self.baseline)

    def test_clean_plan_and_explicit_take(self):
        self.build()
        plan = ['plan', str(self.dest)]
        clean = ws.main(plan)
        self.assertTrue(clean['ready'] and clean['base_verified'])
        self.assertEqual(clean['invalidated_checks'], 'none')
        with mock.patch.object(ws, 'ROOT', self.root):
            edited = self.root/self.key
            edited.parent.mkdir(parents=True)
            edited.write_text('authorized')
            result = ws.main([*plan, '--take', self.key])
            self.assertEqual((result['take'], result['changed']), ([self.key], [self.key]))
            self.assertEqual(ws.files(self.dest), self.baseline)
            with self.assertRaisesRegex(ValueError, 'Repeated --take'):
                ws.main([*plan, '--take', self.key, '--take', self.key])

    def candidate_inputs(self, name, changes=None):
        folder = self.root/name
        applied = folder/'applied'
        target = applied/self.key
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text('candidate')
        out = folder/'evidence'
        out.mkdir(exist_ok=True)
        reviewed = folder/'reviewed.json'
        changes = changes or {self.key: dict(before=self.h, after=ws.sha(target))}
        reviewed.write_text(json.dumps(dict(base=self.rev, changes=changes)))
        return reviewed, applied, out

    def candidate_git(self, head):
        # Synthetic commit: HEAD and base blobs are the fixture baseline.
        def git(*args):
            args = [a for a in args if a != '--literal-pathspecs']
            if args[0] == 'rev-parse':
                return ((head if 'HEAD^{commit}' in args else self.rev) + '\n').encode()
            if args[0] == 'ls-tree':
                return b''.join(f'100644 blob {"a"*40}\t{k}\0'.encode()
                                for k in args[args.index('--')+1:] if k in self.baseline)
            if args[:2] == ['cat-file', 'blob']:
                return self.original.read_bytes()
            raise AssertionError(f'Unexpected Git access {args}')
        return mock.patch.object(ws, 'git', git)

    def test_candidate_refuses_stale_base_and_ineligible_changes_before_staging(self):
        reviewed, applied, out = self.candidate_inputs('refused')
        def attempt(reason, *, head=self.rev, permitted=(self.key,)):
            with self.subTest(reason=reason), self.candidate_git(head), \
                    mock.patch.object(ws, 'create', side_effect=AssertionError('materialized')), \
                    self.assertRaisesRegex((ValueError, AssertionError), reason):
                ws.candidate(self.dest, reviewed, applied, list(permitted), out)
            self.assertFalse(self.dest.exists())
            self.assertEqual(list(out.iterdir()), [])
        attempt('Stale base', head='2'*40)
        attempt('outside permitted', permitted=())
        self.candidate_inputs('refused', {self.key: dict(before='f'*64, after=ws.sha(applied/self.key))})
        attempt('Stale reviewed base')
        self.candidate_inputs('refused', {'.git/config': dict(before=None, after=self.h)})
        attempt('Outside staged source roots', permitted=('.git/config',))
        self.candidate_inputs('refused')
        extra = applied/'Crossing/Assets/Extra.cs'
        extra.write_text('unreviewed')
        attempt('Unexpected candidate sources')
        extra.unlink()
        (applied/self.key).unlink()
        (applied/self.key).symlink_to(self.original)
        attempt('Non-ordinary candidate source')
        (applied/self.key).unlink()
        self.candidate_inputs('refused')
        # Valid control: every check passes and only then does capture begin.
        attempt('materialized')
        self.assertEqual(self.original.read_text(), 'original')

    def test_candidate_runs_targeted_checks_and_preserves_failure_evidence(self):
        import workspace_archive as archive
        for patch in (mock.patch.object(life, '_maintenance', return_value=mock.MagicMock()),
                      mock.patch.object(life, '_quiescent'),
                      mock.patch.object(archive, '_tree', return_value=(self.rev, {})),
                      mock.patch.object(archive, '_blobs', return_value=mock.MagicMock()),
                      mock.patch.object(ws, 'export', self.export),
                      mock.patch.object(ws.source_rights, 'require_products',
                                        return_value=ws.source_rights.inventory_id()),
                      self.candidate_git(self.rev)):
            self.enterContext(patch)
        real = subprocess.run
        # Fields written by checks.summarize for one requested check.
        passed = dict(complete=True, blocker=None, missing=[], passed=1, requested=1, failed=0, causes={})
        failing = dict(passed, passed=0, failed=1, causes={'Check failed': ['Tools/test_workspace.py']})
        def launcher(status, tamper, summary):
            # Stand in for the candidate's check.sh only. It holds the same
            # lifecycle lease a real sealed-tree launcher takes.
            def run(command, *args, cwd=None, stdout=None, **kwargs):
                if not str(command[0]).endswith('/Crossing/Tools/check.sh'):
                    return real(command, *args, cwd=cwd, stdout=stdout, **kwargs)
                self.assertNotIn('timeout', kwargs)
                project = Path(cwd)
                self.assertEqual((project/'Assets/X.cs').read_text(), 'candidate')
                with mock.patch.object(ws, 'ROOT', project.parent), life.consumer(project.parent, 'light'):
                    if tamper:
                        (project/'Assets/X.cs').write_text('changed by check')
                evidence = Path(command[command.index('--out')+1])
                evidence.mkdir()
                if summary is not None:
                    (evidence/'summary.json').write_bytes(
                        summary if isinstance(summary, bytes) else json.dumps(summary).encode())
                stdout.write(b'launcher output\n')
                return mock.Mock(returncode=status)
            return mock.patch.object(ws.subprocess, 'run', run)

        def limits(out):
            return ['--out', str(out/'checks'), '--timeout', '600.0', '--wait', '30.0']

        reviewed, applied, out = self.candidate_inputs('valid')
        with launcher(0, False, passed):
            result = ws.candidate(self.dest, reviewed, applied, [self.key], out, wait=30., timeout=600.)
        self.assertEqual((result['base'], result['changed'], result['status'], result['error']),
                         (self.rev, [self.key], 0, None))
        self.assertEqual(result['command'], ['targeted', '--changed', self.key, *limits(out)])
        self.assertEqual(result['summary'], passed)
        self.assertEqual(result['retirement']['removed'], str(self.dest))
        self.assertFalse(self.dest.exists())
        self.assertEqual(sorted(p.name for p in out.iterdir()), ['checks', 'launcher.log'])

        # A zero exit alone never passes. Fail closed on absent or unusable results.
        for name, summary, reason in (('missing', None, 'Missing check summary'),
                                      ('malformed', b'{"complete": true', 'Malformed check summary'),
                                      ('inconsistent', dict(passed, passed=0), 'complete pass'),
                                      ('incomplete', dict(passed, complete=False, missing=['x']), 'complete pass')):
            with self.subTest(summary=name):
                reviewed, applied, out = self.candidate_inputs(name)
                with launcher(0, False, summary):
                    result = ws.candidate(self.root/(name+' copy'), reviewed, applied, [self.key], out,
                                          wait=30., timeout=600.)
                self.assertEqual((result['status'], result['exit']), (1, 0))
                self.assertIn(reason, result['error'])
                self.assertIn('launcher output', (out/'launcher.log').read_text())

        failed = self.root/'failed copy'
        reviewed, applied, out = self.candidate_inputs('failed')
        with launcher(3, True, failing):
            result = ws.candidate(failed, reviewed, applied, [self.key], out, selectors=['Tools/test_workspace.py'],
                                  wait=30., timeout=600.)
        self.assertEqual((result['status'], result['exit'], result['error']), (3, 3, None))
        self.assertEqual(result['command'], ['targeted', 'Tools/test_workspace.py', *limits(out)])
        self.assertEqual(result['summary'], failing)
        self.assertIn('launcher output', (out/'launcher.log').read_text())
        # A copy changed by its consumer is never retired automatically.
        self.assertIn('Unreviewed inputs', result['retirement']['reason'])
        self.assertEqual((failed/self.key).read_text(), 'changed by check')
        self.assertEqual(self.original.read_text(), 'original')

    def test_take_cannot_implicitly_replace_an_overlay(self):
        # A diagnostic edit was silently lost when a bulk --take happened
        # to cover the same production path. Exercise both planner and writer.
        checkout = self.root/'checkout'
        edit = checkout/self.key
        edit.parent.mkdir(parents=True)
        edit.write_text('working change')
        instrumented = self.root/'instrumented'
        instrumented.write_text('diagnostic change')
        layer = self.overlay('diagnostic', [(self.key, self.h, instrumented)])
        with mock.patch.object(ws, 'ROOT', checkout):
            self.build()
            plan = ['plan', str(self.dest), '--overlay', str(layer)]
            report = ws.main([*plan, '--take', self.key])
            self.assertFalse(report['ready'])
            self.assertEqual(report['invalidated_checks'], 'all')
            self.assertEqual(report['writes'][-1], dict(layer=2, path=self.key, kind='conflicting',
                             requires=1, expected=ws.sha(instrumented), actual=ws.sha(edit)))
            self.assertEqual(ws.files(self.dest), self.baseline)
            self.dest = self.root/'conflict'
            with mock.patch.object(ws.shutil, 'copyfile') as copy:
                with self.assertRaisesRegex(ValueError, 'Conflicting --take'):
                    self.build(layer, take=[self.key])
                copy.assert_not_called()
            self.assertFalse(self.dest.exists())

            # Explicitly depend on the diagnostic change. An identical take
            # shares the final write, while another file can still be added.
            merged = self.root/'merged'
            merged.write_bytes(edit.read_bytes())
            follow = self.overlay('dependent', [(self.key, ws.sha(instrumented), merged)])
            other = 'Crossing/Tools/independent.py'
            (checkout/other).parent.mkdir(parents=True)
            (checkout/other).write_text('separate change')
            good = ws.main([*plan, '--overlay', str(follow), '--take', self.key, '--take', other])
            self.assertTrue(good['ready'])
            self.assertEqual([row['kind'] for row in good['writes']],
                             ['disjoint', 'dependent', 'shared', 'disjoint'])
            self.assertEqual(good['writes'][2]['requires'], 2)
            self.assertEqual(self.build(layer, follow, take=[self.key, other])['changes'], 3)
            self.assertEqual(ws.sha(self.dest/self.key), ws.sha(merged))
            self.assertEqual(ws.sha(self.dest/other), ws.sha(checkout/other))
            self.assertTrue(ws.main(['verify', str(self.dest)])['verified'])

    def test_take_collisions_include_creation_deletion_and_return_to_base(self):
        key = 'Crossing/Tools/script.py'
        add = self.overlay('add', [(key, None, self.original)])
        delete = self.overlay('delete', [(key, self.h, None)])
        noop = self.overlay('noop', [(key, self.h, self.original)])
        file = self.root/key
        file.parent.mkdir(parents=True)

        def check(layers, base, expected):
            report = {}
            steps, result, _ = ws.source_plan(layers, [key], base, report=report)
            self.assertEqual(report['writes'][-1]['kind'], expected)
            if expected == 'shared':
                self.assertTrue(report['ready'])
                self.assertEqual(len(steps), 1)
            else:
                self.assertEqual((report['ready'], steps, result), (False, [], {}))
                with self.assertRaisesRegex(ValueError, 'Conflicting --take'):
                    ws.source_plan(layers, [key], base)

        with mock.patch.object(ws, 'ROOT', self.root):
            check([add], {}, 'conflicting')
            check([delete], {key:self.h}, 'shared')
            file.write_bytes(self.original.read_bytes())
            check([delete], {key:self.h}, 'conflicting')
            check([add], {}, 'shared')
            file.chmod(0o700)
            check([add], {}, 'conflicting')
            file.write_text('different')
            check([noop], {key:self.h}, 'conflicting')
            check([delete, add], {key:self.h}, 'conflicting')

    def prepare_warm(self, *, change=None, watch=None, fixture=None, shaders=None):
        self.donor = self.dest
        self.setting = 'Crossing/ProjectSettings/ProjectSettings.asset'
        package = self.root/'package'
        package.write_text('{"dependencies":{}}')
        sources = [(self.setting, None, self.original), ('Crossing/Packages/packages-lock.json', None, package)]
        changes = []
        if shaders:
            sources.extend(shaders[0])
            changes.extend(shaders[1])
        if fixture:
            key, before, after = fixture
            old_source, new_source = self.root/'before', self.root/'after'
            old_source.write_text(before)
            new_source.write_text(after)
            sources.extend([(key, None, old_source), (key+'.meta', None, self.original)])
            changes.append((key, ws.sha(old_source), new_source))
        base = self.overlay('base', sources)
        old = self.build(base, *(watch[0] if watch else ()))
        self.dest = self.donor.parent/'next'
        edit = self.root/'new'
        edit.write_text('updated')
        changes.append((self.key, self.h, edit))
        if change:
            changes.append((change, None, edit))
            if change.startswith('Crossing/Assets/'):
                changes.append((change+'.meta', None, self.original))
        new = self.build(base, *(watch[1] if watch else ()), self.overlay('update', changes))
        if watch:
            from Atlas.inspection.stage import attach_watch
            attach_watch(self.donor/'Crossing', watch[0][-1].parent, old['owner'])
        setting = self.donor/self.setting
        setting.write_text('reviewed')
        self.log = self.donor/'Crossing/Logs/diagnostics.log'
        self.log.parent.mkdir()
        self.log.write_text(f'-projectPath\n{self.donor}/Crossing\nInitialize engine version: 6 (abc)\n'
                            '-force-metal\n-executeMethod\nCrossing.Editor.Package.BuildDiagnostics\n'
                            'Exiting batchmode successfully now!\n')
        self.receipt = self.root/'receipt.json'
        self.marker = self.donor/ws.STAGED
        if not watch:
            self.marker.parent.mkdir()
            payload = json.dumps({'Assets/X.cs':self.h}).encode()
            import hashlib
            with ws.mutation(self.donor, old['owner']) as source, \
                    life.register_watch(self.donor, source, hashlib.sha256(payload).hexdigest()):
                self.marker.write_bytes(payload)
        self.proof = dict(source=ws.sha(self.donor/ws.SEAL), imports={self.setting:ws.sha(setting)},
                          log=ws.sha(self.log), staged=ws.sha(self.marker))
        self.library = self.donor/'Crossing/Library'
        self.target = self.dest/'Crossing/Library'
        for path in ('DataStore/UDSData_0.bin', 'DataStore/uds.db', 'DataStore/uds.lock',
                     'DataStore/uds.db-lock', 'ArtifactDB', 'SourceAssetDB', 'ShaderCache/shader', 'ShaderCache.db',
                     'ScriptAssemblies/stale.dll', 'Bee/stale', 'PackageManager/projectResolution.json'):
            file = self.library/path
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_text(path)
        (self.library/'DataStore/ac').mkdir()
        self.resolution = self.library/'PackageManager/projectResolution.json'
        self.resolution.write_text('{"context":{"unityVersion":"6"},"outputs":{}}')
        self.receipt.write_text(json.dumps(self.proof))
        self.cmd = ['warm', str(self.dest), '--owner', new['owner'], '--from', str(self.donor),
                    '--from-owner', old['owner'], '--receipt', str(self.receipt)]
        self.processes = mock.Mock(return_value=f'{os.getpid()} Python\n')
        check_output = subprocess.check_output
        def process_list(command, *args, **kwargs):
            run = self.processes if command[0] == '/bin/ps' else check_output
            return run(command, *args, **kwargs)
        self.enterContext(mock.patch.object(subprocess, 'check_output', process_list))
        self.enterContext(mock.patch.object(toolchain, 'resolve',
                                            return_value=dict(versions=dict(editor='6', revision='abc'))))

    # The seal alone cannot exclude a queued scheduler client. Keep these
    # cheap fixtures in step with all standalone writers and pin lifetimes.
    def test_reset_requires_a_registered_idle_workspace_through_deletion(self):
        # Use an independent source checkout beside the synthetic target.
        # Otherwise running this suite from a sealed player tree tries to
        # register the real source in the fixture's private registry.
        source = self.root/'checkout'
        source.mkdir()
        self.enterContext(mock.patch.object(ws, 'ROOT', source))
        result = self.build()
        owner = result['owner']
        folder = self.dest/'Crossing/Logs'
        folder.mkdir()
        record = life._record(life.home(), self.dest)
        hidden = record.with_suffix('.unavailable')
        record.rename(hidden)
        with self.assertRaisesRegex(ValueError, 'Missing workspace registration'):
            ws.reset(self.dest, owner)
        hidden.rename(record)
        with life.consumer(self.dest, 'light'):
            with self.assertRaisesRegex(ValueError, 'not idle'):
                ws.reset(self.dest, owner)
        self.assertTrue(folder.is_dir())
        remove = ws.shutil.rmtree
        def during(path):
            with self.assertRaisesRegex(BlockingIOError, 'pin busy'):
                with life.consumer(self.dest, 'light'):
                    self.fail('reader admitted during reset')
            remove(path)
        with mock.patch.object(ws.shutil, 'rmtree', side_effect=during):
            self.assertTrue(ws.reset(self.dest, owner)['verified'])
        self.assertFalse(folder.exists())
        with life.consumer(self.dest, 'light'):
            pass

    def test_warm_requires_both_registrations_and_both_exclusive_pins(self):
        self.prepare_warm()
        for root in (self.donor, self.dest):
            record = life._record(life.home(), root)
            hidden = record.with_suffix('.unavailable')
            record.rename(hidden)
            with self.assertRaisesRegex(ValueError, 'Missing workspace registration'):
                ws.main(self.cmd)
            hidden.rename(record)
            pin = life.home()/(life._load(record)['id']+'.pin')
            with life._lock(pin, fcntl.LOCK_SH), self.assertRaisesRegex(BlockingIOError, 'pin busy'):
                ws.main(self.cmd)
            self.assertFalse(self.target.exists())
        self.assertTrue(ws.main(self.cmd))
        self.assertTrue(self.target.is_dir())

    def test_warm_rejects_a_verified_log_with_failed_cleanup(self):
        # A matching hash and successful exit do not prove clean shutdown.
        self.prepare_warm()
        ok = self.log.read_text()
        for error, reason in (("LOD0 seat: Destroy may not be called from edit mode!", "Edit Mode"),
                              ("Leak Detected: native array", "shutdown")):
            with self.subTest(error=error):
                self.log.write_text(error + "\n" + ok)
                self.receipt.write_text(json.dumps(dict(self.proof, log=ws.sha(self.log))))
                with self.assertRaisesRegex(ValueError, reason):
                    ws.main(self.cmd)
                self.assertFalse(self.target.exists())

    def test_warm_transfers_only_verified_artifacts(self):
        self.prepare_warm()
        before = ws.files(self.donor, staged=self.proof['staged'])
        baseline = ws.files(self.dest)
        report = ws.main(self.cmd)
        self.assertEqual((report['files'], report['changed']), (6, [self.key]))
        self.assertEqual(report['source'], self.proof['source'])
        self.assertEqual(report['target'], ws.sha(self.dest/ws.SEAL))
        self.assertEqual(set(p.name for p in self.target.iterdir()),
                         {'ArtifactDB', 'SourceAssetDB', 'DataStore', 'ShaderCache', 'ShaderCache.db', ws.WARM_MARKER})
        self.assertEqual((self.target/ws.WARM_MARKER).read_text().strip(), report['target'])
        self.assertEqual({f.name for f in (self.target/'DataStore').iterdir()}, {'UDSData_0.bin', 'uds.db', 'ac'})
        (self.target/'ArtifactDB').write_text('reimported')
        self.assertEqual((self.library/'ArtifactDB').read_text(), 'ArtifactDB')
        self.assertEqual((ws.files(self.donor, staged=self.proof['staged']), ws.files(self.dest)), (before, baseline))
        self.assertTrue(ws.main(['verify', str(self.dest)])['verified'])
        with self.assertRaisesRegex(ValueError, 'fresh target'):
            ws.main(self.cmd)

    def test_warm_stage_guard_accepts_ordinary_library_and_rejects_reuse_through_reset(self):
        self.prepare_warm()
        # A clean workspace may already have a local Library. Only imported
        # diagnostic state must remain outside the production Stage path.
        with mock.patch.object(ws, 'ROOT', self.donor):
            self.assertTrue(ws.main(['check-stage-library'])['stage_library'])
        with mock.patch.object(ws, 'ROOT', self.dest):
            self.assertTrue(ws.main(['check-stage-library'])['stage_library'])
        ws.main(self.cmd)
        with mock.patch.object(ws, 'ROOT', self.dest), self.assertRaisesRegex(ValueError, 'Diagnostic import reuse'):
            ws.main(['check-stage-library'])
        ws.reset(self.dest, json.loads((self.dest/ws.SEAL).read_bytes())['owner'])
        with mock.patch.object(ws, 'ROOT', self.dest), self.assertRaisesRegex(ValueError, 'Diagnostic import reuse'):
            ws.main(['check-stage-library'])

    def test_warm_preserves_rotated_store(self):
        self.prepare_warm()
        store = self.library/'DataStore'
        (store/'UDSData_0.bin').rename(store/'UDSData_1.bin')
        newer = store/'UDSData_2.bin'
        newer.write_bytes(b'updated')
        self.receipt.write_text(json.dumps(self.proof))
        report = ws.main(self.cmd)
        self.assertEqual(report['files'], 7)
        self.assertEqual((self.target/'DataStore/UDSData_2.bin').read_bytes(), b'updated')
        self.assertEqual(ws.sha(self.target/'DataStore/UDSData_1.bin'), ws.sha(store/'UDSData_1.bin'))
        self.assertTrue(report['clean_comparison_required'])

    def test_warm_rejects_lost_segment_after_receipt(self):
        self.prepare_warm()
        store = self.library/'DataStore'
        old = store/'UDSData_0.bin'
        (store/'UDSData_1.bin').write_bytes(b'other')
        self.receipt.write_text(json.dumps(self.proof))
        time.sleep(.01)
        old.unlink()
        with self.assertRaisesRegex(ValueError, 'Cache modified after build receipt'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_rejects_missing_empty_and_misnamed_store(self):
        self.prepare_warm()
        store = self.library/'DataStore'
        (store/'UDSData_0.bin').unlink()
        for name, data in [('ac/UDSData_1.bin', b'wrong folder'), ('UDSData_bad.bin', b'invalid'),
                           ('UDSData_1.bin', b'')]:
            with self.subTest(name=name):
                counterfeit = store/name
                counterfeit.write_bytes(data)
                self.receipt.write_text(json.dumps(self.proof))
                with self.assertRaisesRegex(ValueError, 'Incomplete import cache'):
                    ws.main(self.cmd)
                self.assertFalse(self.target.exists())
                counterfeit.unlink()

    def test_warm_shader_changes_exclude_compiled_shader_cache(self):
        self.prepare_warm(change='Crossing/Tools/fixture.hlsl')
        self.assertEqual(ws.main(self.cmd)['files'], 4)
        self.assertFalse((self.target/'ShaderCache').exists())

    def shader_fixture(self, edits=('Blade.shader',), **companions):
        # Tiny private cache model. A blade edit used to discard the terrain
        # pass too. Keep a clean Editor build as the separate integration oracle.
        before, after = [], []
        self.edit = 'Crossing/Assets/Blade.shader'
        def write(key, text):
            source = self.root/Path(key).name
            source.write_text(text)
            before.append((key, None, source))
            if source.name in edits:
                update = self.root/('candidate-'+source.name)
                update.write_text(text.replace('1;', '2;'))
                self.assertNotEqual(ws.sha(source), ws.sha(update))
                after.append((key, ws.sha(source), update))
        includes = {'Blade': '#if FOLIAGE\n#include_with_pragmas "Cloud.hlsl"\n#endif',
                    'Rock': '#include "Sun.hlsl"', 'Mist': '#include "Sky.hlsl"'}
        for name, token in (('Blade', 'a'), ('Rock', 'b'), ('Mist', 'c')):
            key = f'Crossing/Assets/{name}.shader'
            write(key, f'Shader "Crossing/{name}"\n{{\nHLSLPROGRAM\n{includes[name]}\n'
                       'float shade() { return 1; }\nENDHLSL\n}\n')
            write(key+'.meta', f'fileFormatVersion: 2\nguid: {token*32}\nShaderImporter:\n'
                               '  externalObjects: {}\n  defaultTextures: []\n  nonModifiableTextures: []\n'
                               '  ignoreFastBuildMode: 0\n')
        for name, header in (('Sun', ''), ('Sky', '#include "Sun.hlsl"\n'), ('Cloud', '#include "Sky.hlsl"\n')):
            write(f'Crossing/Assets/{name}.hlsl', header+f'float {name}=1;')
            write(f'Crossing/Assets/{name}.hlsl.meta', 'header')
        self.assertEqual(len(after), len(edits))
        self.prepare_warm(shaders=(before, after), **companions)
        self.enterContext(mock.patch.object(ws, 'SHADER_LAYOUT_EDITOR', '6 (abc)'))
        (self.library/'ShaderCache/shader').unlink()
        for name in ('Bladeaaaa', 'Rockbbbb', 'Unknownbbbb'):
            cache = self.library/'ShaderCache/shader'/name/'00'
            cache.mkdir(parents=True)
            (cache/('1'*32+'.bin')).write_text(name)
        (self.library/'ShaderCache/shader/Mistcccc').mkdir()
        self.receipt.touch()

    def test_shader_program_copies_only_independent_sibling_bins(self):
        self.shader_fixture()
        result = ws.main(self.cmd)
        kept = 'ShaderCache/shader/Rockbbbb'
        empty = 'ShaderCache/shader/Mistcccc'
        self.assertEqual(result['caches'][3:], [empty, kept])
        self.assertEqual(result['shader_bins'], {empty: 0, kept: 1})
        self.assertTrue(result['clean_comparison_required'])
        copied = [f for f in (self.target/'ShaderCache').rglob('*') if f.is_file()]
        self.assertEqual([f.read_text() for f in copied], ['Rockbbbb'])
        self.assertFalse((self.target/'ShaderCache.db').exists())

    # The dependency boundary is a single source folder. Keep the transfer
    # test cheap and independent of the Editor. Recheck compiler and visual
    # parity separately when changing include resolution or Editor versions.
    def test_shader_header_excludes_direct_and_conditional_transitive_readers(self):
        self.shader_fixture(('Sky.hlsl',))
        result = ws.main(self.cmd)
        self.assertEqual(result['shader_bins'], {'ShaderCache/shader/Rockbbbb': 1})
        self.assertTrue(result['clean_comparison_required'])
        self.assertFalse((self.target/'ShaderCache/shader/Bladeaaaa').exists())
        self.assertFalse((self.target/'ShaderCache.db').exists())

    def test_shader_program_multiple_edits_transfer_only_independent_bins(self):
        self.shader_fixture(('Blade.shader', 'Mist.shader', 'Sky.hlsl', 'Cloud.hlsl'))
        self.assertEqual(ws.main(self.cmd)['shader_bins'], {'ShaderCache/shader/Rockbbbb': 1})

    def test_shader_header_all_readers_invalidated_retains_only_import_cache(self):
        self.shader_fixture(('Sun.hlsl',))
        result = ws.main(self.cmd)
        self.assertEqual(result['shader_bins'], {})
        self.assertEqual(result['caches'], ['ArtifactDB', 'SourceAssetDB', 'DataStore'])
        self.assertFalse((self.target/'ShaderCache').exists())
        with self.assertRaisesRegex(ValueError, 'Diagnostic import reuse'):
            ws.require_stage_library(self.target.parent)

    def test_shader_conditional_package_header_requires_import_and_editor_identity(self):
        self.shader_fixture()
        files = json.loads((self.donor/ws.SEAL).read_bytes())['files']
        packages = self.root/'Editor/Resources/PackageManager/BuiltInPackages'
        self.enterContext(mock.patch.object(life, '_builtin_packages', return_value=packages))
        shader = self.donor/'Crossing/Assets/Rock.shader'
        saved = shader.read_text()
        for family in ('universal', 'core'):
            package = 'com.unity.render-pipelines.'+family
            folder = self.library/'PackageCache'/(package+'@'+'c'*12)
            header = 'ShaderLibrary/Light.hlsl'
            imported, original = folder/header, packages/package/header
            for path in (original, imported):
                path.parent.mkdir(parents=True)
                path.write_text('float light = 1;')
            lock = {package: {'version': '1', 'source': 'builtin'}}
            entry = dict(lock[package], name=package, resolvedPath=str(folder))
            (self.donor/'Crossing/Packages/packages-lock.json').write_text(json.dumps({'dependencies': lock}))
            self.resolution.write_text(json.dumps({'outputs': {package+'@1': entry}}))
            def selected(name=header, proof=None):
                shader.write_text(f'#if RAIN\n#include "Packages/{package}/{name}"\n#endif\n'+saved)
                return ws.shader_caches([self.edit], self.donor, self.dest, files, ws.SHADER_LAYOUT_EDITOR, proof=proof)
            proof = {}
            self.assertIn('ShaderCache/shader/Rockbbbb', selected(proof=proof))
            self.assertEqual(set(proof), {imported, original})
            self.assertFalse(selected('ShaderLibrary/DefinitelyMissing97.hlsl'))
            original.write_text('changed')
            self.assertFalse(selected())
            with self.assertRaises(ValueError):
                ws.unchanged(proof)
            original.write_bytes(imported.read_bytes())
            imported.unlink()
            self.assertFalse(selected())

    def test_shader_header_rejects_directive_or_dependency_changes_on_either_side(self):
        self.shader_fixture(('Cloud.hlsl',))
        files = json.loads((self.donor/ws.SEAL).read_text())['files']
        header = 'Crossing/Assets/Cloud.hlsl'
        def selected(*extra):
            return ws.shader_caches([header, self.key, *extra], self.donor, self.dest, files, ws.SHADER_LAYOUT_EDITOR)
        self.assertTrue(selected())
        for key in ('Crossing/Assets/Other/Extra.hlsl', header+'.meta', 'Crossing/Assets/Plant.compute'):
            self.assertFalse(selected(key))
        for root in (self.donor, self.dest):
            path = root/header
            saved = path.read_text()
            for directive in ('#pragma multi_compile _ EXTRA', '#include "Sun.hlsl"', '#include FILE',
                              '#include "../Other/Extra.hlsl"', '#include "Missing.hlsl"'):
                with self.subTest(root=root, directive=directive):
                    path.write_text(directive+'\n'+saved)
                    self.assertFalse(selected())
            path.write_text(saved)
        self.assertTrue(selected())

    def test_shader_program_accepts_fixed_editor_literals_and_tool_guidance(self):
        # A probe body and a Tools guide used to discard an unrelated shader.
        # Only the body may vary. Keep all Editor declarations byte-identical.
        key, before, _ = self.mirror_fixture()
        before = before.replace('using System;', 'using System;\nusing UnityEditor;').replace(
            '#if UNITY_INCLUDE_TESTS', '''        private const int Size=257;
        private const float Radius=1f;
        private const string Count="_Count", Data="_Data";
        private static T Empty<T>() where T:class => (T)Create(typeof(T));
        private static void Exercise(int width) { Measure(width); }
#if UNITY_INCLUDE_TESTS''')
        after = before.replace('Measure(width);', 'Measure(width); Measure(Size);')
        self.shader_fixture(fixture=(key, before, after), change='Crossing/Tools/dependencies/README.md')
        result = ws.main(self.cmd)
        self.assertEqual(result['shader_bins']['ShaderCache/shader/Rockbbbb'], 1)
        for root, source in ((self.donor, before), (self.dest, after)):
            for old, new in (('using UnityEditor;', ''), ('Size=257', 'Size=513'), ('Radius=1f', 'Radius=2f'),
                             ('"_Data"', '"_Other"'), ('Create(typeof(T))', 'Other(typeof(T))'),
                             ('Empty<T>()', 'Empty<T>(T item)'), ('Exercise(int width)', 'Exercise(float width)'),
                             ('const int Size', 'static int Size'), ('Measure(width);', '#if UNITY_EDITOR\n#endif')):
                with self.subTest(root=root, replacement=new):
                    (root/key).write_text(source.replace(old, new))
                    self.assertFalse(ws.shader_compatible([key], self.donor, self.dest))
                    (root/key).write_text(source)
        for token in ('Data=$"{Read()}"', 'Data=Load()', 'Data="_Data"; [InitializeOnLoadMethod] static void Run() {}'):
            with self.subTest(token=token):
                self.assertIsNone(ws.editor_fixture(key, before.replace('Data="_Data"', token)))

    def test_shader_warm_scheduler_must_not_pin_either_sealed_copy(self):
        # Rehearse the light launcher's lifecycle attachment in isolation.
        # Scheduling the sealed target used to block the transfer itself.
        source = self.root/'checkout'
        source.mkdir()
        self.enterContext(mock.patch.object(ws, 'ROOT', source))
        evidence = self.root/'evidence'
        evidence.mkdir()
        self.shader_fixture()
        def launch(project):
            with isolation._workspace(project, {'resource': 'light'}, {'result': 0}):
                return ws.main(self.cmd)
        with self.assertRaisesRegex(ValueError, 'Workspace not idle'):
            launch(self.dest)
        self.assertFalse(self.target.exists())
        with life.consumer(self.donor, 'light'), self.assertRaisesRegex(ValueError, 'Workspace not idle'):
            launch(evidence)
        self.assertFalse(self.target.exists())
        self.assertEqual(launch(evidence)['shader_bins']['ShaderCache/shader/Rockbbbb'], 1)

    def test_shader_program_refuses_unknown_inputs_and_indirect_readers(self):
        self.shader_fixture()
        files, target = [json.loads((root/ws.SEAL).read_text())['files'] for root in (self.donor, self.dest)]
        changed = sorted(k for k in files.keys() | target.keys() if files.get(k) != target.get(k))
        self.assertCountEqual(changed, (self.edit, self.key))
        def selected(*extra, editor=ws.SHADER_LAYOUT_EDITOR):
            return ws.shader_caches([*changed, *extra], self.donor, self.dest, files, editor)
        self.assertTrue(selected())
        self.assertFalse(selected(editor='other'))
        for blocked in ('Assets/Rock.shader', 'Assets/Blade.shader.meta', 'Assets/Sun.hlsl', 'Assets/Import.asmdef',
                        'Assets/Editor/Import.cs', 'Assets/Settings/PC.asset', 'Packages/packages-lock.json',
                        'Assets/Importer.py', 'Assets/README.md', 'Tools/dependencies/README.md.meta'):
            self.assertFalse(selected('Crossing/'+blocked))
        for root, key, edit in ((self.dest, self.edit, '#pragma multi_compile _ EXTRA'),
                                (self.donor, self.edit, '#define OTHER'),
                                (self.donor, 'Crossing/Assets/Rock.shader', 'UsePass "Crossing/Blade/PASS"'),
                                (self.donor, 'Crossing/Assets/Rock.shader', 'FallBack "Crossing/Blade"'),
                                (self.donor, 'Crossing/Assets/Sun.hlsl', '#include "Blade.shader"'),
                                (self.donor, 'Crossing/Assets/Sun.hlsl', '#include FILE'),
                                (self.donor, self.edit+'.meta', '  custom: true'),
                                (self.donor, self.key, 'class Hook : AssetPostprocessor {}'),
                                (self.dest, self.key, '#if UNITY_EDITOR\nclass Hook : IPreprocessShaders {}\n#endif')):
            path = root/key
            saved = path.read_text()
            path.write_text(saved.replace('ENDHLSL', edit+'\nENDHLSL') if key == self.edit else saved+'\n'+edit+'\n')
            with self.subTest(edit=edit):
                self.assertFalse(selected())
                if key == self.key:
                    self.assertFalse(ws.shader_compatible([key], self.donor, self.dest))
            path.write_text(saved)
        self.assertTrue(selected())

    def test_shader_program_rejects_an_unexpected_cache_payload(self):
        self.shader_fixture()
        root = self.library/'ShaderCache/shader/Rockbbbb'
        (root/'unrelated.bin').write_bytes(b'not a compiled shader variant')
        self.receipt.touch()
        with self.assertRaisesRegex(ValueError, 'Unexpected partial shader cache'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_shader_program_partial_copy_still_checks_unfinished_writes(self):
        self.shader_fixture()
        temp = self.library/'ShaderCache/temp'
        temp.mkdir()
        (temp/'pending').write_text('not a completed cache')
        self.receipt.touch()
        with self.assertRaisesRegex(ValueError, 'Unfinished cache writes'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_shader_program_refuses_linked_partial_tree(self):
        self.shader_fixture()
        root = self.library/'ShaderCache/shader'
        root.rename(self.root/'outside')
        root.symlink_to(self.root/'outside')
        self.receipt.touch()
        with self.assertRaisesRegex(ValueError, 'Invalid shader cache'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    # A test edit alone once discarded all Metal variants. Exercise the real
    # fixture shape and tiny import copies here, leaving rendering parity to
    # the clean diagnostic comparison. Revisit if the Editor starts invoking
    # test methods during import or packaging.
    def mirror_fixture(self):
        key = 'Crossing/Assets/Editor/RiverMirrorFormatTests.cs'
        before = """#nullable enable
using System;
using UnityEngine;
namespace Crossing.Editor
{
    public static class RiverMirrorFormatTests
    {
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyDryBank() { }
    }
}
"""
        after = before.replace('VerifyDryBank() { }', 'VerifyDryBank() { Extra(); }\n'
                               '        private static void Extra() { if (true) { Debug.Log("ok"); } }')
        return key, before, after

    def test_private_numeric_test_constant_never_allows_an_initializer(self):
        key, before, _ = self.mirror_fixture()
        def parts(field):
            return ws.editor_fixture(key, before.replace('#if UNITY_INCLUDE_TESTS',field+'\n#if UNITY_INCLUDE_TESTS'))
        self.assertEqual(parts('private const float Field=39,Aspect=16f/9;'),ws.editor_fixture(key,before))
        for invalid in ('private static float Field=Run();','private const float Field=Run();',
                        'private const float Field=0; static RiverMirrorFormatTests() { }'):
            self.assertIsNone(parts(invalid))

    def test_warm_editor_test_helper_preserves_compiled_shader_cache(self):
        self.prepare_warm(fixture=self.mirror_fixture())
        report = ws.main(self.cmd)
        self.assertTrue(report['clean_comparison_required'])
        for key in ('ShaderCache/shader', 'ShaderCache.db'):
            self.assertEqual(ws.sha(self.library/key), ws.sha(self.target/key))

    def test_explicit_native_plant_fixture_only_allows_body_edits(self):
        # Plant grants use native collections and an explicit graphics test.
        # Exercise the cache decision on both sealed inputs without a GPU.
        key, before, _ = self.mirror_fixture()
        explicit = '[NUnit.Framework.Explicit("Requires a graphics device.")]'
        before = before.replace('using System;', 'using System;\nusing Unity.Collections;').replace(
            '[NUnit.Framework.Test]', '[NUnit.Framework.Test]\n        ' + explicit).replace(
            'VerifyDryBank() { }', 'VerifyDryBank() { CheckGrant(); }\n'
            '        private static void CheckGrant(Plane[][]? planes=null, int edge=-3) { }')
        after = before.replace('edge=-3) { }', 'edge=-3) { if (edge > 0) throw new Exception(); }')
        self.assertNotEqual(before, after)
        self.prepare_warm(fixture=(key, before, after))
        self.assertIn('ShaderCache', ws.main(self.cmd)['caches'])
        for root, source in ((self.donor, before), (self.dest, after)):
            for old, new in ((explicit, ''), ('Requires', 'Needs'), ('edge=-3', 'edge=3'),
                             ('Plane[][]?', 'Plane[]?'), ('Unity.Collections;', 'UnityEditor;'),
                             ('private static void', 'private static void Added() { } private static void')):
                with self.subTest(root=root, old=old):
                    self.assertIn(old, source)
                    (root/key).write_text(source.replace(old, new))
                    self.assertFalse(ws.shader_compatible([key], self.donor, self.dest))
                    (root/key).write_text(source)
        for bad in ('[UnityEditor.InitializeOnLoadMethod]', explicit + '\n        [BuildHook]',
                    '#else\n        [NUnit.Framework.Test]'):
            self.assertIsNone(ws.editor_fixture(key, before.replace(explicit, bad)))
        self.assertFalse(ws.shader_compatible([key, 'Crossing/Assets/Valley/SurfaceWear.hlsl'],
                                              self.donor, self.dest))

    def test_shader_cache_accepts_only_method_helpers_on_both_sides(self):
        # The tidal probe edit was inside a test. Its *unchanged* helpers
        # returned named tuples and accepted nullable callbacks and charts.
        key, before, _ = self.mirror_fixture()
        before = before.replace('public static class', 'public sealed class').replace(
            'public static void VerifyDryBank() { }', """public void VerifyDryBank() { }
        internal static (int x,int y) Site(int x,Func<int,bool>? accept=null)
        {
            return (x,accept==null || accept(x) ? 1 : 0);
        }
        private static (Vector2 Bank,(string Name,Mesh Geometry,bool Shadows)[] Scenery)
            CheckedBank(Camera? chart=null) { return default; }""")
        after = before.replace('VerifyDryBank() { }', 'VerifyDryBank() { Site(1); }')
        self.prepare_warm(fixture=(key, before, after))
        self.assertIn('ShaderCache', ws.main(self.cmd)['caches'])
        hook = '[UnityEditor.InitializeOnLoadMethod] static void Hook() { }'
        changes = [('bool>?', 'bool?'), ('[] Scenery)', '[] Scenery'),
                   ('{ return default; }', ';'), ('return default;', '\0return default;'),
                   ('internal static', hook + '\n        internal static'),
                   ('VerifyDryBank() {', 'VerifyDryBank() { ' + hook),
                   ('private static', 'private static int counter; private static')]
        for root, source in ((self.donor, before), (self.dest, after)):
            for original, replacement in changes:
                with self.subTest(root=root, change=original):
                    self.assertIn(original, source)
                    (root/key).write_text(source.replace(original, replacement))
                    self.assertFalse(ws.shader_compatible([key], self.donor, self.dest))
            (root/key).write_text(source)

    # Warm pilot depends on sealed Editor sources on both sides. These
    # in-memory cases cover the actual fixture constructs without another
    # player build. Revisit if build code starts invoking test helpers.
    def test_warm_keeps_identical_fixture_scaffolding_and_rejects_changed_declarations(self):
        key, before, _ = self.mirror_fixture()
        before = before.replace('using System;', 'using System;\nusing Cause=Crossing.Field.Cause;').replace(
            'public static class', 'public sealed class').replace(
            'public static void VerifyDryBank() { }', '''public static void VerifyDryBank()
        {
            var text=$"→{string.Join(",", Array.Empty<int>())} ×";
        }
        public static void Other() { }
        private static readonly Map Chart=Map.Reference;
        private const int Tick=Clock.Rate;
        private static T Empty<T>() where T:class => Get<T>();
        private static Plane[] Box() => new[] { new Plane() };
        private static void Survey(Func<string,(Bounds[] boxes,Vector3 factor)> read) { }
        private sealed class Lens : IDisposable
        {
            internal Lens(int size) { }
            public void Dispose() { }
        }''')
        after = before.replace('var text=', 'Probe(); var text=').replace(
            'private const', 'private static void Probe() { if (true) { Debug.Log("test"); } }\n        private const')
        self.prepare_warm(fixture=(key, before, after))
        report = ws.main(self.cmd)
        self.assertIn('ShaderCache', report['caches'])
        self.assertTrue(report['clean_comparison_required'])
        for old, new in [('Field.Cause', 'Other.Cause'), ('Map.Reference', 'Map.Other'),
                         ('Clock.Rate', 'Clock.Next'), ('Get<T>()', 'Load<T>()'),
                         ('Other() { }', 'Other() { Setup(); }'),
                         ('new Plane()', 'new Plane(1)'), ('int size', 'float size'),
                         ('IDisposable', 'UnityEditor.AssetPostprocessor'),
                         ('public void Dispose()', '[InitializeOnLoadMethod] static void Import() { } public void Dispose()'),
                         ('private const', 'static RiverMirrorFormatTests() { } private const'),
                         ('var text=', '[UnityEditor.InitializeOnLoadMethod] static void Import() { } var text='),
                         ('var text=', '#if UNITY_EDITOR\n#endif\nvar text='),
                         ('[NUnit.Framework.Test]', '[NUnit.Framework.Test, NUnit.Framework.Explicit("skip")]'),
                         ('using Cause=', 'using IDisposable='),
                         ('→', '\u2028'), ('var text=', 'var broken=";\nvar text=')]:
            for root, source in ((self.donor, before), (self.dest, after)):
                with self.subTest(root=root, replacement=new):
                    self.assertIn(old, source)
                    (root/key).write_text(source.replace(old, new))
                    self.assertFalse(ws.shader_compatible([key], self.donor, self.dest))
                    (root/key).write_text(source)
        for extra in ('Assets/Editor/Import.cs', 'Assets/Settings/Settings.asset',
                      'Assets/Editor/Case.asmdef', 'Assets/Editor/Case.asmref.meta', 'Assets/Editor/other.rsp',
                      'Assets/Field.shader', 'Assets/Field.hlsl', 'Assets/Field.cginc.meta',
                      'Packages/manifest.json', 'ProjectSettings/ProjectSettings.asset'):
            with self.subTest(extra=extra):
                self.assertFalse(ws.shader_compatible([key, 'Crossing/'+extra], self.donor, self.dest))

    def test_shader_cache_rejects_matching_unsafe_scaffolding(self):
        key, before, after = self.mirror_fixture()
        self.prepare_warm(fixture=(key, before, after))
        for hook in ('private static readonly object Item=Load();',
                     'private static int Changed=0;', '[InitializeOnLoadMethod] static void Import() { }',
                     'private sealed class Lens : IDisposable { static Lens() { } }',
                     'private sealed class Lens : IDisposable { class Hook : AssetPostprocessor { } }',
                     'private sealed class Lens : AssetPostprocessor { }'):
            for root, source in ((self.donor, before), (self.dest, after)):
                (root/key).write_text(source.replace('#if', hook+'\n#if'))
            with self.subTest(hook=hook):
                self.assertFalse(ws.shader_compatible([key], self.donor, self.dest))

    def test_warm_editor_test_cannot_hide_an_import_change(self):
        self.prepare_warm(fixture=self.mirror_fixture(), change='Crossing/Assets/Editor/ValleyImport.cs')
        self.assertNotIn('ShaderCache', ws.main(self.cmd)['caches'])
        self.assertFalse((self.target/'ShaderCache.db').exists())

    def test_warm_editor_test_requires_inert_sources_on_both_sides(self):
        key, before, after = self.mirror_fixture()
        hook = '[UnityEditor.InitializeOnLoadMethod]\n        private static void Hook() { }\n        '
        for declaration in (hook, '[UnityEditor.Callbacks.PostProcessBuild]', 'static RiverMirrorFormatTests() { }',
                            'public static int data = 0;', 'public static void Broken() {',
                            'class Import : UnityEditor.AssetPostprocessor { }',
                            '#if UNITY_EDITOR\n' + hook + '\n#endif\n'):
            unsafe = after.replace('private static void Extra()', declaration + 'private static void Extra()')
            with self.subTest(declaration=declaration):
                self.assertNotEqual(unsafe, after)
                self.assertFalse(ws.editor_fixture(key, unsafe))
        hooked = after.replace('private static void Extra()', hook + 'private static void Extra()')
        self.prepare_warm(fixture=(key, hooked, before))
        self.assertNotIn('ShaderCache', ws.main(self.cmd)['caches'])

    def test_shader_cache_accepts_a_whole_guarded_fixture_only_without_hooks(self):
        key, before, _ = self.mirror_fixture()
        source = '#if UNITY_INCLUDE_TESTS\n' + before.replace(
            '#if UNITY_INCLUDE_TESTS\n        [NUnit.Framework.Test]\n#endif', '        [Test]').replace(
            'using System;', 'using NUnit.Framework;') + '#endif\n'
        self.assertTrue(ws.editor_fixture(key, source))
        self.assertFalse(ws.editor_fixture(key, source.replace('[Test]', '[Test]\n        [InitializeOnLoad]')))
        self.assertFalse(ws.editor_fixture(key, source.replace('#endif', '#else\nclass Build { }\n#endif')))

    def test_shader_cache_keeps_real_dependency_invalidation(self):
        key, before, _ = self.mirror_fixture()
        self.assertFalse(ws.editor_fixture(key, before.replace('NUnit.Framework.Test', 'Test')))
        self.assertFalse(ws.editor_fixture(key, before.replace('RiverMirrorFormatTests', 'OtherTests')))
        for suffix in ('Editor/Package.cs', 'Editor/NewTests.cs', 'Editor/RiverMirrorFormatTests.cs.meta',
                       'Special/Editor/Import.cs', 'Settings/PC_RPAsset.asset', 'Settings.meta',
                       'Shaders/Core.HLSL.meta', 'Deck/Test.compute', 'Valley/Plant.asmdef'):
            with self.subTest(suffix=suffix):
                self.assertFalse(ws.shader_compatible(['Crossing/Assets/'+suffix], self.root, self.root))

    def warm_watch(self, edit):
        # A post-seal probe disqualifies the next import. Exercise the real staging
        # recipe on a small project with fake caches. Leave Unity output parity
        # to the integrated clean comparison when changing the import policy.
        from Atlas.inspection.stage import prepare_watch, watch_inputs
        self.dest = self.root/'donor'
        shaders, templates, policy = watch_inputs(False)
        inputs = []
        for key in (*shaders, *(k+'.meta' for k in shaders), *templates.values(), *policy):
            target = self.root/str(len(inputs))
            target.write_bytes((ws.ROOT/key).read_bytes())
            inputs.append((key,None,target))
        base = self.overlay('sources',inputs)
        changed = self.root/'edited'
        changed.write_bytes((ws.ROOT/edit).read_bytes()+b'\n// candidate\n')
        patch = self.overlay('patch', [(edit,ws.sha(ws.ROOT/edit),changed)])
        old = prepare_watch(ws.ROOT/'Crossing',self.root/'old')
        if edit.endswith('.hlsl'):
            # Independent synthetic approval for the edited fixture and its instrumented form.
            # Production authority never includes these two test-only revisions.
            import hashlib
            authority = ws.source_rights
            scope = authority._scope()
            with self.assertRaisesRegex(ValueError, 'Wrong reviewed product revision'):
                prepare_watch(ws.ROOT/'Crossing',self.root/'unreviewed',[patch])
            self.assertFalse((self.root/'unreviewed').exists())
            inspected = (old.parent/edit).read_bytes()+b'\n// candidate\n'
            scope.inspection[edit].extend((ws.sha(changed), hashlib.sha256(inspected).hexdigest()))
            self.enterContext(mock.patch.object(authority, '_scope', return_value=scope))
        new = prepare_watch(ws.ROOT/'Crossing',self.root/'new-watch',[patch])
        self.prepare_warm(watch=((base,old),(base,patch,new)))
        return new.parent

    def test_watch_preseal_reuses_shader_cache_across_script_edit(self):
        from Atlas.inspection.stage import attach_watch, watch_paths
        prepared = self.warm_watch('Crossing/Tools/Atlas/inspection/WatchSequence.cs')
        report = ws.main(self.cmd)
        self.assertIn('ShaderCache',report['caches'])
        self.assertEqual(ws.sha(self.library/'ShaderCache/shader'),ws.sha(self.target/'ShaderCache/shader'))
        self.assertIn('Crossing/Assets/Client/WatchSequence.cs',report['changed'])
        seal = json.loads((self.dest/ws.SEAL).read_bytes())
        project = self.dest/'Crossing'
        with self.assertRaisesRegex(ValueError,'Stale Watch template|Unsealed Watch input'):
            attach_watch(project,self.root/'old',seal['owner'])
        self.assertFalse((self.dest/ws.STAGED).exists())
        with self.assertRaisesRegex(ValueError, 'Diagnostic import reuse'):
            ws.require_stage_library(project)
        marker = attach_watch(project,prepared,seal['owner'])
        self.assertEqual(set(json.loads(marker.read_bytes())),watch_paths())
        self.assertTrue(ws.verify(self.dest,seal,staged=ws.sha(marker))['verified'])
        with self.assertRaisesRegex(ValueError, 'Diagnostic import reuse'):
            ws.require_stage_library(project)

    def test_watch_preseal_invalidates_compiled_cache_on_real_include_edit(self):
        from Atlas.inspection.stage import attach_watch
        shader = 'Crossing/Assets/Walkers/Resources/WalkerSurface.hlsl'
        prepared = self.warm_watch(shader)
        report = ws.main(self.cmd)
        self.assertIn(shader,report['changed'])
        self.assertNotIn('ShaderCache',report['caches'])
        self.assertFalse((self.target/'ShaderCache.db').exists())
        self.assertIn('// candidate',(self.dest/shader).read_text())
        marker = prepared/ws.STAGED
        marker.write_text('{}')
        with self.assertRaisesRegex(ValueError,'Incomplete or incompatible'):
            attach_watch(self.dest/'Crossing',prepared,json.loads((self.dest/ws.SEAL).read_bytes())['owner'])
        self.assertFalse((self.dest/ws.STAGED).exists())

    def prepare_pointer(self):
        self.prepare_warm()
        self.plugin = self.donor/ws.PLUGIN
        self.built = self.donor/ws.BUILT_PLUGIN
        self.pointer = self.receipt.parent/'pointer.sha'
        for path in (self.plugin, self.built):
            path.parent.mkdir(parents=True)
            path.write_bytes(b'pointer binary')
        digest = ws.sha(self.plugin)
        self.pointer.write_text(f'{digest}  {ws.PLUGIN}\n')
        self.proof['player'] = {ws.PLAYER_PLUGIN:digest}
        self.receipt.write_text(json.dumps(self.proof))
        return self.plugin, self.built, self.pointer

    def test_warm_pointer_rebuild_never_transfers_generated_outputs(self):
        paths = self.prepare_pointer()
        before = {p:ws.sha(p) for p in paths}
        report = ws.main(self.cmd)
        self.assertTrue(report['pointer_rebuild_required'])
        self.assertEqual({p:ws.sha(p) for p in paths}, before)
        self.assertFalse((self.dest/'Crossing/Builds').exists())
        self.assertFalse(any(self.dest.rglob('CrossingWindow.bundle')))
        self.assertEqual(report['files'], 6)
        self.assertTrue(ws.main(['verify', str(self.dest)])['verified'])

    def test_warm_pointer_rejects_missing_linked_and_stale_inputs(self):
        for path in self.prepare_pointer():
            with self.subTest(path=path):
                backup = path.with_suffix('.saved')
                path.rename(backup)
                with self.assertRaisesRegex(ValueError, 'Missing pointer'):
                    ws.main(self.cmd)
                path.symlink_to(backup)
                with self.assertRaisesRegex(ValueError, 'Link in'):
                    ws.main(self.cmd)
                path.unlink()
                path.write_bytes(b'stale')
                self.receipt.touch()
                with self.assertRaisesRegex(ValueError, 'changed pointer'):
                    ws.main(self.cmd)
                backup.replace(path)
                self.receipt.touch()
        self.assertFalse(self.target.exists())

    def test_warm_pointer_requires_manifest_and_clean_destination(self):
        self.prepare_pointer()
        for player in ({}, {ws.PLAYER_PLUGIN:None}, {ws.PLAYER_PLUGIN:'f'*64}):
            self.receipt.write_text(json.dumps(self.proof | dict(player=player)))
            with self.subTest(player=player), self.assertRaisesRegex(ValueError, 'pointer'):
                ws.main(self.cmd)
        self.receipt.write_text(json.dumps(self.proof))
        target = self.dest/ws.PLUGIN
        target.parent.mkdir(parents=True)
        target.write_bytes(self.plugin.read_bytes())
        with self.assertRaisesRegex(ValueError, 'fresh target'):
            ws.main(self.cmd)
        self.assertEqual(target.read_bytes(), self.plugin.read_bytes())
        self.assertFalse(self.target.exists())

    def test_warm_pointer_race_never_publishes(self):
        copy = ws.copy_isolated
        for path in self.prepare_pointer():
            def race(source, dest, **kwargs):
                cloned = copy(source, dest, **kwargs)
                if source.name == 'ArtifactDB':
                    replacement = path.with_suffix('.replacement')
                    replacement.write_bytes(path.read_bytes())
                    replacement.replace(path)
                return cloned
            self.receipt.touch()
            with self.subTest(path=path), mock.patch.object(ws, 'copy_isolated', race):
                with self.assertRaisesRegex(ValueError, 'changed pointer|Pointer inputs replaced'):
                    ws.main(self.cmd)
            self.assertFalse(self.target.exists())
            self.assertFalse(list(self.root.glob('.warming-*')))

    def test_warm_package_drift(self):
        self.prepare_warm(change='Crossing/Packages/other.json')
        with self.assertRaisesRegex(ValueError, 'Package or project settings'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_rejects_unowned_active_and_dirty(self):
        self.prepare_warm()
        for root, index in ((self.donor, 7), (self.dest, 3)):
            with self.subTest(root=root):
                bad = list(self.cmd)
                bad[index] = 'another owner'
                with self.assertRaisesRegex(ValueError, 'Wrong workspace owner'):
                    ws.main(bad)
                with ws.lease(root, None, read_only=True), self.assertRaises(BlockingIOError):
                    ws.main(self.cmd)
                lock = root/'Crossing/Temp/UnityLockfile'
                lock.parent.mkdir()
                lock.symlink_to('absent')
                with self.assertRaisesRegex(ValueError, 'Editor lock'):
                    ws.main(self.cmd)
                lock.unlink()
                lock.parent.rmdir()
        self.processes.side_effect = [f'{os.getpid()} Python\n456 Unity\n',
                                      f'Unity -projectPath {self.donor}/Crossing']
        with self.assertRaisesRegex(ValueError, 'Active engine'):
            ws.main(self.cmd)
        self.processes.side_effect = None
        self.processes.return_value = ''
        with self.assertRaisesRegex(ValueError, 'Process inspection unavailable'):
            ws.main(self.cmd)
        self.processes.return_value = f'{os.getpid()} Python\n'
        for file in (self.donor/self.key, self.dest/self.key, self.donor/self.setting, self.log):
            prior = file.read_bytes()
            file.write_text('drift')
            with self.subTest(path=file), self.assertRaisesRegex(ValueError, 'input changed|diagnostics log'):
                ws.main(self.cmd)
            file.write_bytes(prior)
        self.assertFalse(self.target.exists())

    def test_warm_requires_explicit_import_and_editor_identity(self):
        self.prepare_warm()
        for altered in (dict(source='foreign'), dict(imports={}), dict(imports={self.setting:None}),
                        dict(imports={self.key:self.h}), dict(imports={self.setting:self.h})):
            self.receipt.write_text(json.dumps(self.proof | altered))
            with self.subTest(altered=altered), self.assertRaisesRegex(ValueError, 'import changes|input changed'):
                ws.main(self.cmd)
        self.receipt.write_text(json.dumps(self.proof))
        self.resolution.write_text('{"context":{"unityVersion":"other"},"outputs":{}}')
        with self.assertRaisesRegex(ValueError, 'Stale Editor import'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_rejects_changed_cache_even_with_restored_mtime(self):
        self.prepare_warm()
        database = self.library/'ArtifactDB'
        old = database.stat()
        database.write_text('tampered')
        os.utime(database, ns=(old.st_atime_ns, old.st_mtime_ns))
        with self.assertRaisesRegex(ValueError, 'Cache modified'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_rejects_removed_artifact(self):
        self.prepare_warm()
        another = self.library/'DataStore/ac/extra'
        another.write_text('another asset')
        self.receipt.touch()
        another.unlink()
        with self.assertRaisesRegex(ValueError, 'Cache modified'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_refuses_linked_and_incomplete_caches(self):
        self.prepare_warm()
        link = self.library/'DataStore/ac/external'
        link.symlink_to(self.original)
        with self.assertRaisesRegex(ValueError, 'linked cache'):
            ws.main(self.cmd)
        link.unlink()
        link.hardlink_to(self.original)
        with self.assertRaisesRegex(ValueError, 'Unsafe cache file'):
            ws.main(self.cmd)
        link.unlink()
        (self.library/'SourceAssetDB').write_text('')
        with self.assertRaisesRegex(ValueError, 'Incomplete import cache'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_requires_attachment_even_with_matching_marker(self):
        self.prepare_warm()
        root = life.home()
        record = life._load(life._record(root, self.donor))
        record.pop('watch')
        life._save(root, record)
        with self.assertRaisesRegex(ValueError, 'verified Watch attachment'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_staging_and_datastore_lock(self):
        self.prepare_warm()
        with (self.library/'DataStore/uds.lock').open('rb') as lock:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            with self.assertRaises(BlockingIOError):
                ws.main(self.cmd)
        with self.assertRaisesRegex(ValueError, 'Outside staged'):
            ws.files(self.donor)
        self.marker.write_text(json.dumps({'Assets/X.cs':'f'*64}))
        with self.assertRaisesRegex(ValueError, 'Unverified staging'):
            ws.main(self.cmd)
        self.receipt.write_text(json.dumps(self.proof | dict(staged=ws.sha(self.marker))))
        with self.assertRaisesRegex(ValueError, 'Unsealed staging'):
            ws.main(self.cmd)
        self.assertFalse(self.target.exists())

    def test_warm_interruption_and_transfer_races_never_publish(self):
        self.prepare_warm()
        copy = ws.copy_isolated
        for mutation, failure in [('interrupt', KeyboardInterrupt), ('output', ValueError),
                                  ('input', ValueError), ('cache', ValueError)]:
            def race(source, dest, **kwargs):
                cloned = copy(source, dest, **kwargs)
                if mutation == 'interrupt':
                    raise KeyboardInterrupt
                if mutation == 'output':
                    dest.write_text('corrupt')
                if mutation == 'input':
                    (self.dest/self.key).write_text('drift')
                if mutation == 'cache':
                    source.write_text('external writer')
                return cloned
            with self.subTest(mutation=mutation), mock.patch.object(ws, 'copy_isolated', race):
                with self.assertRaises(failure):
                    ws.main(self.cmd)
                self.assertFalse(self.target.exists())
                self.assertFalse(list(self.root.glob('.warming-*')))
            (self.dest/self.key).write_text('updated')

    def test_capture_race_and_interrupted_copy(self):
        other = self.root/'other'
        other.write_text('new')
        layer = self.overlay('edit', [(self.key, self.h, other)])
        copy = ws.shutil.copyfile
        def race(a, b):
            copy(a, b)
            a.write_text('moved')
        with mock.patch.object(ws.shutil, 'copyfile', race), self.assertRaisesRegex(ValueError, 'during capture'):
            self.build(layer)
        other.write_text('new')
        with mock.patch.object(ws.shutil, 'copyfile', side_effect=KeyboardInterrupt), self.assertRaises(KeyboardInterrupt):
            self.build(layer)
        self.assertFalse(self.dest.exists())
        self.assertFalse(list(self.root.glob('.sealing-*')))
        self.build(layer)

    def test_real_stop_during_archive(self):
        # Stall both ends of the pipe. A stop to the parent alone must reap
        # both children, even when git cannot make progress writing to tar.
        binary = self.root/'bin'
        binary.mkdir()
        git = binary/'git'
        tar = binary/'tar'
        git.write_text("""#!/bin/sh
case "$3" in
    rev-parse) echo 1111111111111111111111111111111111111111 ;;
    ls-tree) exit 0 ;;
    archive) echo $$ > "$PROBE/archive"; exec /bin/sleep 12 ;;
    *) exit 2 ;;
esac
""")
        tar.write_text('#!/bin/sh\necho $$ > "$PROBE/consumer"\nexec /bin/sleep 12\n')
        for script in (git, tar):
            script.chmod(0o700)
        env = dict(os.environ, PATH=str(binary)+os.pathsep+os.environ['PATH'], PROBE=str(self.root))
        launch = '''
from pathlib import Path
import runpy, sys
from unittest.mock import patch
reviewed, script, *args = sys.argv[1:]
sys.path.insert(0, str(Path(script).parent))
from KitTransfer import source_rights
sys.argv = [script, *args]
with patch.object(source_rights, '_reviewed_digest', return_value=reviewed):
    runpy.run_path(script, run_name='__main__')
'''
        for sig, group in ((signal.SIGTERM, False), (signal.SIGHUP, True)):
            with self.subTest(sig=sig, group=group):
                files = [self.root/'archive', self.root/'consumer']
                with subprocess.Popen([sys.executable, '-B', '-c', launch, self.reviewed, ws.__file__, 'create', self.dest],
                                      env=env, start_new_session=True) as parent:
                    deadline = time.monotonic()+5
                    while not all(p.is_file() and p.stat().st_size for p in files) and time.monotonic()<deadline:
                        if parent.poll() is not None:
                            self.fail('Archive did not reach the stop fixture')
                        time.sleep(.03)
                    (os.killpg if group else os.kill)(parent.pid, sig)
                    self.assertEqual(parent.wait(timeout=6), 128+sig)
                for path in files:
                    with self.assertRaises(ProcessLookupError):
                        os.kill(int(path.read_text()), 0)
                    path.unlink()
                self.assertEqual(self.original.read_text(), 'original')
                self.assertFalse(self.dest.exists())
                self.assertFalse(list(self.root.glob('.sealing-*')))


class StreamingExport(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix='crossing-export-test-')
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name).resolve()
        self.checkout = self.root/'checkout'
        self.target = self.root/'target'
        self.target.mkdir()
        (self.checkout/'Crossing').mkdir(parents=True)
        self.key = 'Crossing/example.sh'
        self.source = self.checkout/self.key
        self.binary = b'0123456789' * 7
        self.source.write_bytes(self.binary)
        self.source.chmod(0o755)
        self.enterContext(mock.patch.object(ws, 'ROOT', self.checkout))

    def archive(self, data, *, mode=0o775):
        spool = io.BytesIO()
        with tarfile.open(fileobj=spool, mode='w', format=tarfile.PAX_FORMAT,
                          pax_headers={'comment': 'synthetic pinned revision'}) as tar:
            directory = tarfile.TarInfo('Crossing/')
            directory.type = tarfile.DIRTYPE
            directory.mode = 0o775
            directory.mtime = 1234567890
            tar.addfile(directory)
            entry = tarfile.TarInfo(self.key)
            entry.size = len(data)
            entry.mode = mode
            entry.mtime = 1234567890
            tar.addfile(entry, io.BytesIO(data))
        spool.seek(0)
        return spool

    def test_only_matching_tracked_index_entries_supply_checkout_bytes(self):
        oid = '1'*40
        other = '2'*40
        tree = {self.key: ('100755', oid), 'Crossing/untracked': ('100644', oid),
                'Crossing/changed': ('100644', oid), 'Crossing/mode': ('100755', oid)}
        records = (f'100755 {oid} 0\t{self.key}\0'
                   f'100644 {other} 0\tCrossing/changed\0'
                   f'100644 {oid} 0\tCrossing/mode\0').encode()
        with mock.patch.object(ws, 'git', return_value=records):
            self.assertEqual(ws._checkout_candidates(self.target, tree), {self.key})

    def test_matching_clone_reads_the_archive_without_copying_payload(self):
        def clone(api, source, output, entry):
            self.assertEqual(source, self.source)
            self.assertEqual(entry.mode, 0o775)
            # Model a successful inode-isolating native clone. The Darwin
            # primitive and its refusal paths are exercised separately.
            output.write_bytes(source.read_bytes())
            output.chmod(0o700)
            return True

        cold = self.root/'cold'
        cold.mkdir()
        payload = self.archive(self.binary)
        subprocess.run(['tar', '-xf', '-', '-C', cold], input=payload.getvalue(), check=True)
        tree = {self.key: ('100755', '1'*40)}
        with mock.patch.object(ws, '_checkout_clone', side_effect=clone), \
             mock.patch.object(ws.shutil, 'copyfileobj', side_effect=AssertionError('Unexpected payload copy')):
            ws._stream_archive(payload, self.target, tree, {self.key}, None)
        for key in ('Crossing', self.key):
            got, expected = (self.target/key).stat(), (cold/key).stat()
            self.assertEqual(stat.S_IMODE(got.st_mode), stat.S_IMODE(expected.st_mode))
            self.assertEqual(got.st_mtime_ns, expected.st_mtime_ns)
        self.assertEqual((self.target/self.key).read_bytes(), self.binary)
        (self.target/self.key).write_bytes(b'mutated destination')
        self.assertEqual(self.source.read_bytes(), self.binary)

    def test_changed_clone_and_unsupported_clone_stream_exact_archive_bytes(self):
        data = self.binary[:40] + b'different from checkout bytes!'
        tree = {self.key: ('100755', '1'*40)}
        def clone(api, source, output, entry):
            output.write_bytes(self.binary)
            return True
        for name, action in (('diverged', clone), ('unsupported', lambda *args: False)):
            with self.subTest(name=name):
                target = self.root/name
                target.mkdir()
                with mock.patch.object(ws, 'ARCHIVE_BLOCK', 16), \
                     mock.patch.object(ws, '_checkout_clone', side_effect=action):
                    ws._stream_archive(self.archive(data), target, tree, {self.key}, None)
                self.assertEqual((target/self.key).read_bytes(), data)
        self.assertEqual(self.source.read_bytes(), self.binary)

    def test_export_preserves_real_git_attributes_and_archive_modes(self):
        version = self.checkout/'Crossing/ProjectSettings/ProjectVersion.txt'
        skill = self.checkout/'.agents/skills/probe/SKILL.md'
        bench = self.checkout/'benchmark/probe.py'
        for path in (version, skill, bench):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text('fixture\n')
        (self.checkout/'.gitattributes').write_text(f'{self.key} export-subst\n')
        self.source.write_text('$Format:%H$\n')
        subprocess.run(['git', '-C', self.checkout, 'init', '-q'], check=True)
        ws.git('add', '.')
        ws.git('-c', 'user.name=Export Test', '-c', 'user.email=example@example.invalid',
               '-c', 'commit.gpgsign=false', 'commit', '-qm', 'Synthetic archive fixture')
        revision = ws.git('rev-parse', 'HEAD').decode().strip()
        cold = self.root/'cold'
        cold.mkdir()
        with mock.patch.object(ws.source_rights, 'require_products'):
            actual = ws.export(self.target, revision)
            with mock.patch.object(ws, '_checkout_candidates', return_value=set()):
                self.assertEqual(ws.export(cold, revision), actual)
        exported = self.target/self.key
        self.assertEqual(exported.read_text(), revision+'\n')
        self.assertEqual(stat.S_IMODE(exported.stat().st_mode), stat.S_IMODE((cold/self.key).stat().st_mode))
        self.assertEqual(self.source.read_text(), '$Format:%H$\n')

    def test_native_clone_rejects_wrong_mode_links_and_source_drift(self):
        output = self.target/'exported'
        entry = tarfile.TarInfo(self.key)
        entry.size = len(self.binary)
        entry.mode = 0o775
        api = ctypes.CDLL(None, use_errno=True)
        if ws._checkout_clone(api, self.source, output, entry):
            self.assertNotEqual(output.stat().st_ino, self.source.stat().st_ino)
            output.write_bytes(b'independent')
            self.assertEqual(self.source.read_bytes(), self.binary)
            output.unlink()
        entry.mode = 0o664
        self.assertFalse(ws._checkout_clone(api, self.source, output, entry))
        entry.mode = 0o775
        link = self.checkout/'alias'
        link.symlink_to(self.source)
        self.assertFalse(ws._checkout_clone(api, link, output, entry))
        link.unlink()
        link.hardlink_to(self.source)
        self.assertFalse(ws._checkout_clone(api, self.source, output, entry))
        link.unlink()

        def replaced(fd, parent, name, flags):
            output.write_bytes(self.binary)
            self.source.write_bytes(b'replaced after cloning')
            return 0
        with mock.patch.object(api, 'fclonefileat', side_effect=replaced):
            self.assertFalse(ws._checkout_clone(api, self.source, output, entry))
            self.assertFalse(output.exists())
        self.source.write_bytes(self.binary)
        def unsupported(*args):
            ctypes.set_errno(errno.ENOTSUP)
            return -1
        with mock.patch.object(api, 'fclonefileat', side_effect=unsupported):
            self.assertFalse(ws._checkout_clone(api, self.source, output, entry))
            self.assertFalse(output.exists())


class Isolation(unittest.TestCase):
    host = dict(cpu_count=18, memory_mib=49152, model='fixture')
    quiet = dict(ready=True, degraded=False, cpu_busy_pct=10, memory_free_pct=70, used_mib=20000,
                 compressed_growth_mib_s=0, swap_growth_mib_s=0, disk_busy_pct=4,
                 gpu_busy_pct=10, pressure_level=1)

    def setUp(self):
        scratch = tempfile.TemporaryDirectory(prefix='isolation-rehearsal-')
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.lock = self.root/'lock'
        # Running this suite inside a sealed project must not enroll its
        # real lifecycle registry. The launcher and child interpreter each
        # resolve both the default project and the implicit source reader.
        for patch in (mock.patch.object(isolation, 'LOCK', self.lock),
                      mock.patch.object(isolation, 'ROOT', self.root.resolve()),
                      mock.patch.object(ws, 'ROOT', self.root.resolve()),
                      mock.patch.object(isolation, 'hardware', return_value=self.host),
                      mock.patch.object(isolation, 'sample', return_value=self.quiet),
                      mock.patch.dict(os.environ)):
            patch.start()
            self.addCleanup(patch.stop)
        for key in ('MERIDIAN_OWNER', 'MERIDIAN_TICKET', 'MERIDIAN_JOB_WORKERS'):
            os.environ.pop(key, None)
        self.prologue = (
            'import sys,json; from pathlib import Path; sys.path.insert(0,sys.argv[1]); import isolation as m; '
            'm.LOCK=Path(sys.argv[2]); sys.path.insert(0,str(m.TOOLS)); import workspace as w; '
            'w.ROOT=m.ROOT=m.LOCK.parent.resolve(); m.hardware=lambda:json.loads(sys.argv[3]); '
            'm.sample=lambda previous:json.loads(sys.argv[4]); ')
        self.settings = [str(Path(isolation.__file__).parent), str(self.lock),
                         json.dumps(self.host), json.dumps(self.quiet)]
        self.start = [sys.executable, '-B', '-c',
                      self.prologue + 'sys.exit(m.main(sys.argv[5:]))', *self.settings]
        self.env = os.environ.copy()

    def project(self, name):
        path = self.root/name
        path.mkdir(exist_ok=True)
        return str(path)

    def invoke(self, *args, env=None):
        return subprocess.run([*self.start, *args], env=self.env if env is None else env,
                              capture_output=True, text=True, timeout=10)

    def until(self, condition, seconds=6):
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            if condition():
                return
            time.sleep(.02)
        self.fail('Timed out waiting for private fixture')

    def jobs(self):
        return isolation._queue_snapshot()['jobs']

    def test_outer_slot_retires_disposable_copy_after_release(self):
        import workspace_archive as archive
        folder = self.root.resolve()
        source_checkout = folder/'source-checkout'
        source_checkout.mkdir()
        self.enterContext(mock.patch.object(ws, 'ROOT', source_checkout))
        fixture_registry(self, folder/'registry')
        self.enterContext(mock.patch.object(life, '_quiescent'))
        self.enterContext(mock.patch.object(archive, '_tree', return_value=('a'*40, {})))
        self.enterContext(mock.patch.object(archive, '_blobs', return_value=mock.MagicMock()))
        self.enterContext(mock.patch.object(life.shutil, 'disk_usage', return_value=mock.Mock(
            free=life.DEFAULTS['minimum_free_bytes']*2)))
        def export(stage, revision):
            (stage/'Crossing').mkdir()
            (stage/'Crossing/fixture').write_text('original')
            return ws.files(stage)
        dest = folder/'disposable'
        with mock.patch.object(ws, 'git', return_value=b'a'*40), mock.patch.object(ws, 'export', export), \
                mock.patch.object(ws.source_rights, 'require_products', return_value=ws.source_rights.inventory_id()):
            ws.create(dest, 'HEAD', retention='disposable')
        with isolation.slot('light', project=dest/'Crossing'):
            self.assertTrue(dest.is_dir())
        self.assertFalse(dest.exists())
        self.assertFalse(self.jobs())
        receipt = life._load(life._record(life.home(), dest))
        self.assertTrue(receipt['archive']['verified'])

    def test_snapshots_exclude_replacement_between_open_and_fstat(self):
        root = isolation._directory()
        original = os.open
        # Keep an unleased row. An observer must not perform scheduler cleanup.
        queue = dict(jobs=[dict(lease='expired', active=True)], calibrations=[dict(lease='expired')])
        profile = dict(version=1, hardware=self.host, resources={})
        for name, data, read, expected in (
                ('queue.json', queue, self.jobs, queue['jobs']),
                ('queue.json', queue, isolation._queue_snapshot, queue),
                ('profile.json', profile, isolation.load_profile, profile)):
            with self.subTest(reader=read.__name__):
                target = root/name
                with isolation._gate(fcntl.LOCK_EX):
                    isolation._save(target, data)
                links = []
                def interleave(path, *args, **kwargs):
                    fd = original(path, *args, **kwargs)
                    if path == target:
                        # Force the writer into the precise interval that used to
                        # leave an opened but unlinked queue file. No timing race.
                        with isolation._open(root/'gate') as writer:
                            try:
                                fcntl.flock(writer, fcntl.LOCK_EX | fcntl.LOCK_NB)
                            except BlockingIOError:
                                pass
                            else:
                                isolation._save(target, data)
                        links.append(os.fstat(fd).st_nlink)
                    return fd
                with mock.patch.object(os, 'open', interleave):
                    # A direct unguarded open must still fail its safety check.
                    with self.assertRaisesRegex(SystemExit, 'Unsafe isolation file'):
                        with isolation._open(target):
                            self.fail('Accepted an unlinked registry file')
                    self.assertEqual(read(), expected)
                self.assertEqual(links, [0, 1])

    def launch(self, name, resource, wait=8, env=None):
        path = self.project(name)
        marker = Path(path)/'started'
        done = Path(path)/'done'
        log = self.root/(name + '.log')
        with log.open('w') as stream:
            task = subprocess.Popen([*self.start, '--resource', resource, '--project', path,
                '--wait', str(wait), '--timeout', '18', sys.executable, '-B', '-c',
                'import sys,os,time,pathlib; root=pathlib.Path(sys.argv[1]); '
                '(root/"started").write_text(str(os.getpid()))\n'
                'while not (root/"done").exists(): time.sleep(.025)', path],
                stderr=stream, env=self.env if env is None else env)

        def finish():
            done.touch()
            if task.poll() is None:
                task.terminate()
            task.wait(timeout=8)

        self.addCleanup(finish)
        self.until(lambda: task.poll() is not None or any(j['pid'] == task.pid for j in self.jobs()))
        self.assertIsNone(task.poll(), log.read_text())
        return task, marker, done

    def release(self, group):
        task, _, done = group
        done.touch()
        self.assertEqual(task.wait(timeout=6), 0)

    @unittest.skipUnless(sys.platform == 'darwin', 'macOS user directory')
    def test_disposable_tmpdir_never_opens_another_registry(self):
        directory = Path(self.project('private-tmp'))
        ordinary = isolation.lock_path()
        with mock.patch.dict(os.environ, TMPDIR=str(directory)):
            self.assertTrue(ordinary.parent.samefile(isolation.lock_path().parent))
            with mock.patch.object(isolation.subprocess, 'run',
                                   return_value=mock.Mock(returncode=1)):
                os.environ.pop('MERIDIAN_USER_TEMP', None)
                with self.assertRaisesRegex(SystemExit, 'user temporary directory'):
                    isolation.lock_path()
        self.assertFalse(list(directory.iterdir()))

    def test_comparison_preserves_isolation_and_nested_measurement(self):
        with mock.patch.object(isolation, '_check'), isolation.workload():
            env = os.environ.copy()
            self.assertIn('wait expired', self.invoke('--resource', 'managed', 'true').stderr)
            a = self.launch('first', 'native', env=env)
            b = self.launch('second', 'light', env=env)
            self.until(lambda: a[1].exists() and b[1].exists())
            self.assertIn('project in use', self.invoke('--resource', 'managed', '--project',
                          self.project('first'), 'true', env=env).stderr)
            timing = self.launch('timer', 'measure', env=env)
            self.assertFalse(timing[1].exists())
            self.release(a)
            self.assertFalse(timing[1].exists())
            self.release(b)
            self.until(timing[1].exists)
            self.assertIn('exclusive request', self.invoke('--resource', 'managed', 'true', env=env).stderr)
            with isolation._open() as old, self.assertRaises(BlockingIOError):
                fcntl.flock(old, fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.release(timing)
            self.assertEqual(self.invoke('--resource', 'managed', 'true', env=env).returncode, 0)
        self.assertFalse(self.jobs())
        self.assertEqual(self.invoke('--resource', 'measure', 'true').returncode, 0)

    def test_epic_launcher_exemption_requires_a_functional_lease(self):
        # Keep functional checks usable with a user's launcher open. Revisit
        # these cheap survey controls when lease classes or process names change.
        epic = ['/apps/EpicGamesLauncher', '/apps/EpicWebHelper']
        for app in epic:
            self.assertFalse(isolation._supports('editor', Path(app).name))
        with mock.patch.dict(os.environ, MERIDIAN_TICKET='fixture'), \
                mock.patch.object(isolation, '_authenticate') as auth, \
                mock.patch.object(isolation.subprocess, 'check_output') as ps:
            for resource in isolation.COST:
                auth.return_value = dict(resource=resource)
                ps.return_value = '11 1 ' + epic[0] + '\n12 11 ' + epic[1]
                with self.subTest(resource=resource):
                    isolation.check('crossing-editor-preview')
                    isolation.check('watch-start')
                    # Functional children still share a measured trial with
                    # their peers. A mid-trial launch must invalidate it.
                    auth.return_value = dict(resource=resource, trial='experiment')
                    with self.assertRaisesRegex(SystemExit, 'blocked by EpicGamesLauncher, EpicWebHelper$'):
                        isolation.check('watch-start')
                    auth.return_value = dict(resource=resource)
                    ps.return_value += '\n13 11 /apps/UnrealEditor'
                    with self.assertRaisesRegex(SystemExit, 'blocked by UnrealEditor$'):
                        isolation.check('watch-exit')
            for resource in (*isolation.EXCLUSIVE, None):
                auth.return_value = dict(resource=resource)
                if resource is None:
                    os.environ.pop('MERIDIAN_TICKET')
                for app in epic:
                    ps.return_value = app
                    for label in ('start-mesh-preview', 'scorecard-start', 'watch-exit'):
                        with self.subTest(resource=resource, app=app, label=label), \
                                self.assertRaisesRegex(SystemExit, 'blocked by ' + Path(app).name):
                            isolation.check(label)

    def test_editor_exit_check_runs_even_on_engine_failure(self):
        # Keep the real launcher's set -e and exit status handling. Stub only
        # the tools inside this empty project so no Editor or build can start.
        tools = self.root / 'Tools'
        tools.mkdir()
        launcher = tools / 'editor.sh'
        launcher.write_bytes(Path(__file__).with_name('editor.sh').read_bytes())
        stub = tools / 'python.sh'
        stub.write_text("""#!/bin/bash
set -eu
case "$*" in
  '-B Tools/stage_guard.py editor') echo lock;;
  '-B ../benchmark/isolation.py owned editor') echo owned;;
  '-B ../benchmark/isolation.py check crossing-editor-preview') echo preview;;
  '-') ;;
  '-B Tools/toolchain.py editor --path editor') echo "$PWD/Tools/python.sh";;
  '-B -c '*) exec "$TEST_PYTHON" "$@";;
  '-batchmode '*)
    echo engine
    while [[ "$1" != -logFile ]]; do shift; done
    if [[ -n "${IMPORT_LOG:-}" ]]; then
      # The batch and invocation markers follow the protected Unity import log.
      printf '%s\\n' "$IMPORT_LOG" 'Batch mode:              YES' 'COMMAND LINE ARGUMENTS:' \
        -batchmode -nographics -projectPath "$PWD" -logFile "$2" -quit \
        "Successfully changed project path to: $PWD" > "$2"
    fi
    case "${IMPORT_FAULT:-}" in
      empty) : > "$2";;
      repeat-log) printf '%s\\n' -logFile "$2" >> "$2";;
      conflicting-log) printf '%s\\n' -logFile "$PWD/other.log" >> "$2";;
      dangling-log) printf '%s\\n' -logFile >> "$2";;
      repeat-project) printf '%s\\n' "Successfully changed project path to: $PWD" >> "$2";;
      conflicting-project) printf '%s\\n' "Successfully changed project path to: $PWD/other" >> "$2";;
    esac
    printf '%s\\n' "$2" > .fixture-import-log
    exit "$ENGINE_RESULT";;
  '-B Tools/editor_pipeline.py') echo engine; exit "$ENGINE_RESULT";;
  '-B ../benchmark/isolation.py check crossing-editor-exit-preview')
    echo survey
    case "${IMPORT_FAULT:-}" in
      parent) mv Logs prior-logs; ln -s "$PWD/other-logs" Logs;;
      target) mv Logs/import.log prior-log; ln -s "$PWD/other-logs/import.log" Logs/import.log;;
      target-file) mv Logs/import.log prior-log; cp other-logs/import.log Logs/import.log;;
      output) read -r active < .fixture-import-log; mv "$active" saved-output; ln -s "$PWD/other-logs/import.log" "$active";;
      output-file) read -r active < .fixture-import-log; mv "$active" saved-output; cp other-logs/import.log "$active";;
    esac
    exit "$SURVEY_RESULT";;
  '-B Tools/unity_log.py Logs/build.log') exit 0;;
  '-B Tools/unity_log.py '*) exec "$TEST_PYTHON" "$@";;
  *) echo "Unexpected tool $*" >&2; exit 2;;
esac
""")
        stub.chmod(0o700)
        log_reader = Path(__file__).with_name('unity_log.py')
        (tools / log_reader.name).write_text(log_reader.read_text() + '''

original_shutdown_check = check_shutdown

def check_shutdown(text):
    import os
    if os.environ.get("IMPORT_FAULT") == "verify-output":
        active = Path(Path(".fixture-import-log").read_text().strip())
        active.rename("saved-output")
        active.symlink_to(Path.cwd() / "other-logs/import.log")
    return original_shutdown_check(text)
''')
        (tools / 'editor_pipeline.py').write_text('''
from os import environ
from pathlib import Path

def editor_write_protection(project, *, build=False):
    if build != (environ.get("EDITOR_TEST_MODE") == "build"):
        raise ValueError("Incorrect build sandbox")
    if project != Path.cwd() or environ['PROTECTION'] == 'invalid':
        raise ValueError('Invalid protection fixture')
    return [str(project / 'Tools' / environ['PROTECTION'])]
''')
        protector = tools / 'protect'
        protector.write_text('#!/bin/bash\necho protected\nexec "$@"\n')
        protector.chmod(0o700)
        admitted = dict(self.env, MERIDIAN_OWNER='fixture', TEST_PYTHON=sys.executable,
                        PROTECTION='protect', IMPORT_LOG='fresh child log')
        for mode in ('import', 'pipeline', 'build'):
            for engine, survey in ((0, 0), (0, 17), (13, 0), (13, 17)):
                with self.subTest(mode=mode, engine=engine, survey=survey):
                    env = dict(admitted, ENGINE_RESULT=str(engine), SURVEY_RESULT=str(survey),
                               EDITOR_TEST_MODE=mode, CROSSING_STAGE_LOCK_FD='fixture')
                    result = subprocess.run(['/bin/bash', launcher, mode], env=env,
                                            text=True, capture_output=True, timeout=10)
                    self.assertEqual(result.returncode, engine or survey, result.stderr)
                    expected = (['lock'] if mode == 'build' else []) + ['owned', 'preview']
                    if mode in ('import', 'build'):
                        expected.append('protected')
                    expected.extend(('engine', 'survey'))
                    self.assertEqual(result.stdout.splitlines(), expected)

        canonical = self.root / 'Logs/import.log'
        self.assertEqual(canonical.read_text().splitlines()[0], 'fresh child log')
        failure = dict(admitted, ENGINE_RESULT='13', SURVEY_RESULT='17', IMPORT_LOG='unique failed child diagnostic')
        result = subprocess.run(['/bin/bash', launcher, 'import'], env=failure,
                                text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 13, result.stderr)
        self.assertEqual(result.stdout.splitlines(), ['owned', 'preview', 'protected', 'engine', 'survey'])
        self.assertEqual(canonical.read_text().splitlines()[0], 'unique failed child diagnostic')
        canonical.write_text('clean earlier import\n')
        quiet = dict(admitted, ENGINE_RESULT='0', SURVEY_RESULT='0', IMPORT_LOG='')
        result = subprocess.run(['/bin/bash', launcher, 'import'], env=quiet,
                                text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn('Editor import produced no fresh log.', result.stderr)
        self.assertEqual(result.stdout.splitlines(), ['owned', 'preview', 'protected', 'engine', 'survey'])
        self.assertEqual(canonical.read_text(), 'clean earlier import\n')

        result = subprocess.run(['/bin/bash', launcher, 'import'], env=dict(quiet, IMPORT_FAULT='empty'),
                                text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn('Editor import produced no fresh log.', result.stderr)
        self.assertEqual(canonical.read_text(), 'clean earlier import\n')

        for fault, diagnosis in (('repeat-log', 'different invocation'),
                                 ('conflicting-log', 'different invocation'),
                                 ('dangling-log', 'different invocation'),
                                 ('repeat-project', 'Wrong engine, project or Editor mode.'),
                                 ('conflicting-project', 'Wrong engine, project or Editor mode.')):
            with self.subTest(import_fault=fault):
                changed = dict(quiet, IMPORT_FAULT=fault, IMPORT_LOG='fresh child log')
                result = subprocess.run(['/bin/bash', launcher, 'import'], env=changed,
                                        text=True, capture_output=True, timeout=10)
                self.assertEqual(result.returncode, 1, result.stderr)
                self.assertIn(diagnosis, result.stderr)
                self.assertEqual(canonical.read_text(), 'clean earlier import\n')

        leak = 'A Native Collection has not been disposed'
        result = subprocess.run(['/bin/bash', launcher, 'import'], env=dict(quiet, IMPORT_LOG=leak),
                                text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn('Unity reported an outstanding resource at shutdown.', result.stderr)
        self.assertEqual(canonical.read_text().splitlines()[0], leak)

        held = self.root / 'retained.log'
        canonical.rename(held)
        canonical.symlink_to(held)
        result = subprocess.run(['/bin/bash', launcher, 'import'], env=quiet,
                                text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertIn('Editor import requires a regular log path inside the project.', result.stderr)
        self.assertEqual(result.stdout.splitlines(), ['owned', 'preview'])
        self.assertEqual(held.read_text().splitlines()[0], leak)
        canonical.unlink()

        alternate = self.root / 'other-logs'
        alternate.mkdir()
        untouched = alternate / 'import.log'
        untouched.write_text('different retained log\n')
        logs = canonical.parent
        prior_logs = self.root / 'prior-logs'
        logs.rename(prior_logs)
        logs.symlink_to(alternate, target_is_directory=True)
        result = subprocess.run(['/bin/bash', launcher, 'import'], env=quiet,
                                text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 1, result.stderr)
        self.assertEqual(result.stdout.splitlines(), ['owned', 'preview'])
        self.assertEqual(untouched.read_text(), 'different retained log\n')
        logs.unlink()
        prior_logs.rename(logs)

        for fault in ('parent', 'target', 'target-file', 'output', 'output-file', 'verify-output'):
            with self.subTest(import_fault=fault):
                canonical.write_text('original owned log\n')
                changed = dict(quiet, IMPORT_FAULT=fault, IMPORT_LOG='fresh child log')
                result = subprocess.run(['/bin/bash', launcher, 'import'], env=changed,
                                        text=True, capture_output=True, timeout=10)
                self.assertEqual(result.returncode, 1, result.stderr)
                self.assertEqual(result.stdout.splitlines(), ['owned', 'preview', 'protected', 'engine', 'survey'])
                self.assertEqual(untouched.read_text(), 'different retained log\n')
                if fault == 'parent':
                    logs.unlink()
                    prior_logs.rename(logs)
                if fault in ('target', 'target-file'):
                    canonical.unlink()
                    (self.root / 'prior-log').rename(canonical)
                self.assertEqual(canonical.read_text(), 'original owned log\n')

        for protection in ('missing-protector', 'invalid'):
            with self.subTest(protection=protection):
                env = dict(admitted, PROTECTION=protection, ENGINE_RESULT='0', SURVEY_RESULT='17')
                result = subprocess.run(['/bin/bash', launcher, 'import'], env=env,
                                        text=True, capture_output=True, timeout=10)
                self.assertEqual(result.returncode, 1, result.stderr)
                self.assertIn('Editor import protection failed:', result.stderr)
                self.assertEqual(result.stdout.splitlines(), ['owned', 'preview', 'survey'])
                env.update(EDITOR_TEST_MODE='build', CROSSING_STAGE_LOCK_FD='fixture')
                result = subprocess.run(['/bin/bash', launcher, 'build'], env=env,
                                        text=True, capture_output=True, timeout=10)
                self.assertEqual(result.returncode, 1, result.stderr)
                self.assertIn('Editor build protection failed:', result.stderr)
                self.assertEqual(result.stdout.splitlines(), ['lock', 'owned', 'preview', 'survey'])

    def test_editor_exit_drains_own_helpers_without_waiting_for_a_peer(self):
        # A failed launch can outlive the shell child. Keep the lease until
        # a clean survey. A registered ancestor must never hide our own child.
        owner, ticket = os.getpid(), 'a' * 48
        jobs = [dict(pid=21, ticket='b' * 48, active=True, resource='editor'),
                dict(pid=owner, ticket=ticket, active=True, resource='editor')]
        peer = '21 1 /python\n77 21 /engine/Unity\n'
        own = f'{owner} 21 /python\n88 {owner} /engine/UnityShaderCompiler\n'
        orphan = '88 1 /engine/UnityShaderCompiler\n'
        with mock.patch.dict(os.environ, MERIDIAN_OWNER=str(owner), MERIDIAN_TICKET=ticket), \
                mock.patch.object(isolation, '_registry') as registry, \
                mock.patch.object(isolation.subprocess, 'check_output',
                                  side_effect=[peer + own, peer + orphan, peer]) as scan, \
                mock.patch.object(isolation.time, 'sleep') as wait:
            registry.return_value.__enter__.return_value = dict(jobs=jobs)
            isolation.check('crossing-editor-exit-preview')
            self.assertEqual((scan.call_count, wait.call_count), (3, 2))

    def test_only_functional_editor_exit_and_watch_start_recheck_transient_helpers(self):
        # A failed Editor can briefly leave Unity and its shader workers visible
        # after their lease ends. No Watch process may start until both are gone.
        exiting = ['Unity', 'UnityShaderCompiler']
        with mock.patch.object(isolation, '_other_blockers', side_effect=[exiting, exiting[1:], []]) as scan, \
                mock.patch.object(isolation.time, 'sleep') as wait:
            isolation._check('watch-start', True)
            self.assertEqual((scan.call_count, wait.call_count), (3, 2))
        for phase, busy, delay in [('crossing-editor-exit-preview', exiting, 2),
                                   ('crossing-editor-exit-preview', ['Unity', 'UnrealEditor'], 0),
                                   ('crossing-editor-preview', exiting, 0),
                                   ('watch-start', exiting, 2), ('watch-start', ['Blender'], 0),
                                   ('watch-start', ['Unity', 'The Crossing'], 0), ('watch-exit', exiting, 0)]:
            with self.subTest(phase=phase, busy=busy), mock.patch.object(isolation, '_other_blockers', return_value=busy), \
                    mock.patch.object(isolation.time, 'sleep') as wait:
                with self.assertRaisesRegex(SystemExit, 'blocked by'):
                    isolation._check(phase, True)
                self.assertEqual(wait.call_count, delay)
        with mock.patch.object(isolation.subprocess, 'check_output', return_value='/engine/Unity'), \
                mock.patch.object(isolation.time, 'sleep') as wait:
            for phase in ('watch-start', 'scorecard-start', 'scorecard-exit', 'crossing-editor-exit-preview'):
                with self.assertRaisesRegex(SystemExit, 'blocked by Unity'):
                    isolation._check(phase, False)
            wait.assert_not_called()
        with mock.patch.object(isolation, '_other_blockers', return_value=exiting), \
                mock.patch.object(isolation.time, 'sleep') as wait:
            with self.assertRaisesRegex(SystemExit, 'blocked by Unity'):
                isolation._check('crossing-editor-exit-preview', True, trial=True)
            wait.assert_not_called()

    def test_preview_waits_only_for_the_package_manager_to_exit(self):
        package='/engine/UnityPackageManager'
        with mock.patch.object(isolation,'owned'), mock.patch.object(isolation.time,'sleep') as wait, \
                mock.patch.object(isolation.subprocess,'check_output',side_effect=[package,'']):
            isolation.check('editor-preview')
            wait.assert_called_once_with(2)
        for processes, waits in [(package,10),(package+'\n/engine/Unity',0)]:
            with self.subTest(processes=processes), mock.patch.object(isolation,'owned'), \
                    mock.patch.object(isolation.time,'sleep') as wait, \
                    mock.patch.object(isolation.subprocess,'check_output',return_value=processes):
                with self.assertRaisesRegex(SystemExit,'blocked by .*UnityPackageManager'):
                    isolation.check('editor-preview')
                self.assertEqual(wait.call_count,waits)

    def test_inheritance(self):
        result = subprocess.run(self.start + ['--resource','editor'] + self.start + ['--resource','editor']
                                + self.start + ['owned', 'editor'],
                                env=self.env, capture_output=True, text=True, timeout=12)
        self.assertEqual(result.returncode, 0, result.stderr)
        invalid = subprocess.run(self.start + ['--resource','player','true'],
                                 env=dict(self.env, MERIDIAN_OWNER=str(os.getpid()), MERIDIAN_TICKET='a'*48),
                                 capture_output=True, text=True, timeout=12)
        self.assertIn('Invalid inherited', invalid.stderr)
        self.assertNotEqual(invalid.returncode, 0)
        managed = self.invoke('--resource', 'managed', *self.start, 'owned', 'managed')
        self.assertEqual(managed.returncode, 0, managed.stderr)
        for args in (['owned', 'editor'], ['--resource', 'editor', 'true'],
                     ['owned', 'measure'], ['--resource', 'measure', 'true']):
            denied = self.invoke('--resource', 'managed', *self.start, *args)
            self.assertNotEqual(denied.returncode, 0)
            self.assertIn('Incompatible', denied.stderr)
        allowed = self.invoke('--resource', 'measure', *self.start, '--resource', 'editor',
                              *self.start, 'owned', 'player')
        self.assertEqual(allowed.returncode, 0, allowed.stderr)

    def test_nested_project_and_worker_scope(self):
        one, two = self.project('first'), self.project('second')
        with isolation.slot('editor', project=one):
            env = os.environ.copy()
            for args in (('owned', 'editor'), ('--resource', 'editor', 'true'),
                         ('owned', 'editor', '--project', str(two))):
                denied = self.invoke(*args, env=env)
                self.assertIn('Incompatible inherited isolation project', denied.stderr)
                self.assertNotEqual(denied.returncode, 0)
            accepted = self.invoke('owned', 'editor', '--project', str(one), env=env)
            self.assertEqual(accepted.returncode, 0, accepted.stderr)
            for path in (one, self.project('first/Crossing')):
                accepted = self.invoke('--resource', 'editor', '--project', path, 'true', env=env)
                self.assertEqual(accepted.returncode, 0, accepted.stderr)
            for path in (two, self.root):
                denied = self.invoke('--resource', 'editor', '--project', path, 'true', env=env)
                self.assertIn('Incompatible inherited isolation project', denied.stderr)
                self.assertNotEqual(denied.returncode, 0)
        os.environ['MERIDIAN_JOB_WORKERS'] = 'untrusted'
        with isolation.slot('measure'):
            self.assertNotIn('MERIDIAN_JOB_WORKERS', os.environ)
        self.assertEqual(os.environ['MERIDIAN_JOB_WORKERS'], 'untrusted')

    def test_stall_excludes_competitors_then_releases(self):
        marker = self.root/'ready'
        other = subprocess.Popen(['/bin/sleep', '30'])
        def finish():
            if other.poll() is None:
                other.terminate()
            other.wait()
        self.addCleanup(finish)
        task = self.start + ['--timeout','1.5',sys.executable,'-c',
            'import sys,time,pathlib; pathlib.Path(sys.argv[1]).touch(); time.sleep(40)', str(marker)]
        with subprocess.Popen(task, env=self.env, stderr=subprocess.PIPE) as current:
            end = time.monotonic()+4
            while not marker.exists() and time.monotonic()<end and current.poll() is None:
                time.sleep(.04)
            self.assertTrue(marker.exists())
            rival = subprocess.run(self.start+['--resource','measure','--wait','.1','true'],
                                   env=self.env, capture_output=True, timeout=4)
            self.assertIn(b'wait expired', rival.stderr)
            self.assertNotEqual(rival.returncode, 0)
            subprocess.run(self.start+['--wait','6','true'], env=self.env, check=True, timeout=9)
            self.assertEqual(current.wait(timeout=2), 124)
            self.assertIsNone(other.poll())

    def test_owner_interruption(self):
        marker = self.root/'child'
        with subprocess.Popen(self.start+[sys.executable,'-c',
                'import os,pathlib,sys,time;pathlib.Path(sys.argv[1]).write_text(str(os.getpid()));time.sleep(30)',
                str(marker)], env=self.env) as proc:
            end = time.monotonic()+4
            while not marker.exists() and time.monotonic()<end and proc.poll() is None:
                time.sleep(.04)
            proc.terminate()
            self.assertEqual(proc.wait(timeout=8), 128+signal.SIGTERM)
        with self.assertRaises(ProcessLookupError):
            os.kill(int(marker.read_text()), 0)
        subprocess.run(self.start+['true'], env=self.env, check=True, timeout=4)

    def test_caps_and_cross_class_exclusion(self):
        # Exercise the real CLI and locks with a small, explicitly matched
        # profile. The uncalibrated 54-slot boundary uses dry leases below.
        rows = {}
        for name in ('light', 'managed', 'native'):
            row = dict(limit=5, workers=1, serial_per_min=10, parallel_per_min=20,
                       serial=[10, 10], parallel=[20, 20], report='b'*64, matched=True)
            row['stamp'] = isolation.calibration_stamp(name, row)
            rows[name] = row
        isolation.install_profile(dict(version=1, hardware=self.host, resources=rows))
        self.assertEqual(isolation.ENGINE_LIMITS, dict(editor=2, player=2, blender=2, gpu=1))
        for resource in isolation.COST:
            count = 5 if resource in rows else isolation.ENGINE_LIMITS[resource]
            with self.subTest(resource=resource):
                tasks = [self.launch(f'{resource}-{i}', resource) for i in range(count)]
                self.until(lambda: all(marker.exists() for _, marker, _ in tasks))
                self.assertEqual(len([job for job in self.jobs() if job['active']]), count)
                denied = self.invoke('--resource', resource, '--project', self.project('extra'), 'true')
                self.assertIn('class limit', denied.stderr)
                self.assertNotEqual(denied.returncode, 0)
                self.assertIn('wait expired', self.invoke('--resource', 'measure', 'true').stderr)
                for group in tasks:
                    self.release(group)
        self.assertEqual(self.jobs(), [])

    def test_siblings_overlap_but_aliases_and_nested_directories_conflict(self):
        first = self.launch('primary', 'editor')
        self.until(first[1].exists)
        (self.root/'alias').symlink_to(self.root/'primary')
        for path in (self.root/'alias', self.root, self.project('primary/build')):
            denied = self.invoke('--resource', 'light', '--project', str(path), 'true')
            self.assertIn('project in use', denied.stderr)
        second = self.launch('sibling', 'player')
        self.until(second[1].exists)
        self.assertEqual(sum(job['active'] for job in self.jobs()), 2)
        self.release(second)
        self.release(first)

    def test_blocked_project_leaves_unrelated_workers_available(self):
        # A managed compile waiting for its own Editor must not reserve all
        # managed slots on other projects. Preserve priority once eligible.
        def request(name, resource):
            return isolation._request(resource, self.project(name), None, None)

        editor = request('importing', 'editor')
        queued = request('importing', 'managed')
        other = request('ready', 'managed')
        next_in_line = request('also-ready', 'managed')
        state = dict(jobs=[editor, queued, other, next_in_line])
        with tempfile.TemporaryFile() as first, tempfile.TemporaryFile() as second:
            def admit(job, stream=first):
                return isolation._admit(state, job, stream, {})

            self.assertEqual(admit(queued), 'project in use')
            self.assertEqual(admit(next_in_line), 'earlier request for this class')
            self.assertIsNone(admit(other))
            editor['active'] = True
            self.assertEqual(admit(queued), 'project in use')
            self.assertIsNone(admit(next_in_line, second))
            state['jobs'].remove(editor)
            after = request('arriving', 'managed')
            state['jobs'].append(after)
            self.assertEqual(admit(after), 'earlier request for this class')
            state['jobs'].insert(0, isolation._request('measure', None, None, None))
            self.assertEqual(admit(queued), 'exclusive request ahead')

    def test_wait_accounting_separates_project_hold_and_pressure(self):
        # A queued root once masked pressure on descendant Watch output
        # for minutes. No live leases or sensor calls are needed for replay.
        root = self.project('private-root')
        child = self.project('private-root/frames')
        peer = isolation._request('light', root, None, None)
        job = isolation._request('player', child, None, None)
        receipt = {}
        state = dict(jobs=[peer, job], sampled=1)
        with tempfile.TemporaryFile() as lease, mock.patch.object(isolation, '_observe') as observe:
            def check(reason, pressure, duration):
                observe.return_value = dict(self.quiet, pressure_level=pressure)
                result = isolation._admit(state, job, lease, receipt)
                self.assertEqual(result, reason)
                self.assertFalse(job['active'])
                receipt['reason'] = result
                with mock.patch.object(time, 'sleep'), mock.patch.object(
                        time, 'monotonic', side_effect=[0., duration]):
                    isolation._pause(receipt, duration)
            check('project in use', 2, .25)
            peer['active'] = True
            check('project in use', 1, .125)
            state['jobs'] = [job]
            check('memory pressure', 2, .5)
            self.assertEqual(receipt['blocked_s'], {'project in use': .375, 'memory pressure': .5})
            self.assertEqual(receipt['reservation_s'], {'queued light ancestor / memory pressure': .25,
                                                        'active light ancestor / no pressure reason': .125})
            self.assertEqual(observe.call_count, 3)
            self.assertNotIn('private-root', json.dumps(receipt))
            self.assertNotIn(peer['ticket'], json.dumps(receipt))
            observe.return_value = self.quiet
            self.assertIsNone(isolation._admit(state, job, lease, receipt))
            self.assertTrue(job['active'])

    def test_wait_accounting_keeps_fifo_and_exclusive_precedence(self):
        peer = isolation._request('player', self.project('earlier'), None, None)
        job = isolation._request('player', self.project('later'), None, None)
        state = dict(jobs=[peer, job])
        receipt = {}
        with tempfile.TemporaryFile() as lease, mock.patch.object(
                isolation, '_observe', return_value=dict(self.quiet, pressure_level=2)) as observe:
            self.assertEqual(isolation._admit(state, job, lease, receipt), 'earlier request for this class')
            self.assertEqual(receipt['waiting_on'], 'queued player class / memory pressure')
            state['jobs'].insert(0, isolation._request('measure', None, None, None))
            self.assertEqual(isolation._admit(state, job, lease, receipt), 'exclusive request ahead')
            self.assertNotIn('waiting_on', receipt)
            self.assertEqual(observe.call_count, 1)
            self.assertFalse(job['active'])

    def test_measured_lightweight_admission(self):
        # A cold idle observation is not a license for a full-host burst.
        # Simulate lease admission on the real queue code without starting 54 processes.
        # At an idle handoff a younger, cheap request can repeatedly
        # steal the only start from the first, costlier eligible waiter.
        older = isolation._request('managed', self.project('older'), None, None)
        younger = isolation._request('light', self.project('younger'), None, None)
        queue = {'jobs': [older, younger]}
        isolation.sample.return_value = dict(self.quiet, cpu_busy_pct=75)
        with tempfile.TemporaryFile() as lease:
            for _ in range(3):
                self.assertEqual(isolation._admit(queue, younger, lease, {}), 'waiting for CPU headroom')
                self.assertFalse(younger['active'])
            self.assertIsNone(isolation._admit(queue, older, lease, {}))
            self.assertEqual(isolation._admit(queue, younger, lease, {}), 'waiting for CPU headroom')
            queue['jobs'].remove(older)
            self.assertIsNone(isolation._admit(queue, younger, lease, {}))
        isolation.sample.reset_mock()
        isolation.sample.return_value = self.quiet
        now = 100.
        state = {'jobs': []}
        with tempfile.TemporaryFile() as lease, mock.patch.object(isolation.time, 'monotonic') as clock:
            def admit(job):
                clock.return_value = now
                return isolation._admit(state, job, lease, {})

            def request(kind):
                job = isolation._request(kind, self.project(f'dry-{len(state["jobs"])}'), None, None)
                state['jobs'].append(job)
                return job

            self.assertEqual(isolation.host_slot_ceiling(self.host), 54)
            for name, slots in [('native', 24), ('managed', 18), ('light', 54)]:
                self.assertEqual(isolation.resource_limit(name, self.host, {}), slots)
            for _ in range(5):
                self.assertIsNone(admit(request('native')))
            for _ in range(5):
                self.assertIsNone(admit(request('managed')))
            self.assertIsNone(admit(request('light')))
            blocked = request('native')
            self.assertEqual(admit(blocked), 'waiting for CPU headroom')
            # Repeated queue visits must not advance the ramp, nor bypass
            # an earlier eligible peer of the same class.
            later = request('native')
            self.assertEqual(admit(later), 'earlier request for this class')
            self.assertEqual(admit(blocked), 'waiting for CPU headroom')
            self.assertEqual(isolation.sample.call_count, 1)
            now += 2
            isolation.sample.return_value = dict(self.quiet, cpu_busy_pct=83)
            self.assertIsNotNone(admit(blocked))
            self.assertEqual(sum(j['active'] for j in state['jobs']), 11)
            isolation.sample.return_value = self.quiet
            for _ in range(3):
                now += 2
                clock.return_value = now
                isolation._observe(state)
            self.assertEqual(state['reduction'], 0)
            self.assertIsNone(admit(blocked))
            self.assertIsNone(admit(later))
            for _ in range(41):
                job = request('light')
                result = admit(job)
                if result == 'waiting for CPU headroom':
                    now += 2
                    result = admit(job)
                self.assertIsNone(result)
            self.assertEqual(sum(j['active'] for j in state['jobs']), 54)
            extra = request('managed')
            self.assertEqual(admit(extra), 'host test slot limit')
            state['jobs'].pop(0)
            now += 2
            isolation.sample.return_value = dict(self.quiet, pressure_level=2)
            self.assertEqual(admit(extra), 'memory pressure')
            self.assertFalse(extra['active'])

    def test_mixed_budget_and_adaptive_feedback(self):
        def fits(rows, extra, host=self.host):
            return isolation._fit([{'cost': row} for row in rows], [], extra, host, 0)
        self.assertTrue(fits([(3, 7680, .12)], (2, 3072, .125)))
        for cost in ((14.1, 1, 0), (1, 36500, 0), (1, 1, .95)):
            self.assertFalse(fits([cost], (1, 500, .1)))
        state = {}
        with mock.patch.object(isolation.time, 'monotonic', return_value=4):
            isolation.sample.return_value = dict(self.quiet, cpu_busy_pct=81)
            isolation._observe(state)
            isolation._observe(state)
            self.assertEqual(isolation.sample.call_count, 1)
            self.assertEqual(state['reduction'], 1)
            isolation.sample.return_value = self.quiet
            for _ in range(3):
                state.pop('sampled')
                isolation._observe(state)
            self.assertEqual(state['reduction'], 0)
        task = dict(resource='native', pid=1)
        state = {'jobs': [task, dict(task, pid=2)]}
        with mock.patch.object(isolation.time, 'monotonic',
                               side_effect=[1,2,3,4, 8,12,16,20, 21,22,23,24]):
            for _ in range(8):
                isolation._finish(state, task, 1, 0, 'same')
            self.assertEqual(state['rates']['native']['reduction'], 1)
            for _ in range(4):
                isolation._finish(state, task, 1, 0, 'same')
            self.assertEqual(state['rates']['native']['reduction'], 0)

    def test_compare_only_like_scenario_completions(self):
        # A short query waited behind a full network match, then the mixed
        # queue was throttled again. Exercise real feedback with a synthetic
        # clock. Revisit if batch width or scheduling policy changes.
        job = dict(resource='native', pid=1)
        state = {'jobs': [job, dict(job, pid=2)]}
        now = 0
        def complete(kinds, seconds):
            nonlocal now
            for key in kinds:
                now += seconds
                with mock.patch.object(isolation.time, 'monotonic', return_value=now):
                    isolation._finish(state, job, seconds, 0, key)
            return state['rates']['native'].get('reduction', 0)

        self.assertEqual(complete('aaaa', 1), 0)
        self.assertEqual(complete('aabb', 8), 0)
        # The same operations completed out of order still count as a
        # comparable batch. A real slowdown must reduce new admissions.
        self.assertEqual(complete('abab', 16), 1)
        self.assertEqual(complete('baba', 8), 0)
        self.assertEqual(complete('abbb', 64), 0)
        self.assertEqual(complete('bbbb', 1), 0)
        self.assertEqual(complete('bbbb', 2), 1)
        self.assertEqual(complete('cccc', 6), 0)
        # The shared queue can contain earlier completions with no
        # command identity. Wait for two complete comparable batches.
        state['rates']['native'] = {'batch': [now, 3], 'baseline': 60}
        self.assertEqual(complete('c', 8), 0)
        self.assertEqual(complete('cccc', 16), 0)
        self.assertEqual(complete('cccc', 32), 1)

    def test_unknown_checks_cannot_establish_comparable_batches(self):
        # Different light providers can take milliseconds or many seconds.
        # Exercise the real admission limit without a live queue or timings.
        # Revisit with changes to completion windows, identity or host limits.
        for identity, expected in ((None, 54), ('', 54), ('same', 27)):
            with self.subTest(identity=identity), tempfile.TemporaryFile() as lease:
                task = isolation._request('light', self.project('running'), None, None)
                peer = isolation._request('light', self.project('next'), None, None)
                task['active'] = True
                state = {'jobs': [task, peer]}
                with mock.patch.object(isolation.time, 'monotonic', side_effect=[1,2,3,4, 8,12,16,20]):
                    for name in ('a', 'b', identity, identity):
                        isolation._finish(state, task, 1, 0, name)
                    for name in (identity, identity, 'b', 'a'):
                        isolation._finish(state, task, 4, 0, name)
                receipt = {}
                self.assertIsNone(isolation._admit(state, peer, lease, receipt))
                self.assertEqual(receipt['limit'], expected)

    def test_live_pressure_blocks_and_degraded_scope(self):
        for key, bad in [('cpu_busy_pct', 98), ('memory_free_pct', 8), ('disk_busy_pct', 98),
                         ('compressed_growth_mib_s', 400), ('swap_growth_mib_s', 64),
                         ('pressure_level', 2), ('gpu_busy_pct', 99)]:
            data = dict(self.quiet, **{key: bad})
            self.assertTrue(isolation.warm(data))
            self.assertTrue(isolation._pressure(data, 'player', []))
        partial = dict(self.quiet, degraded=True, swap_growth_mib_s=None)
        self.assertIsNone(isolation._pressure(partial, 'managed', []))
        self.assertTrue(isolation._pressure(partial, 'managed', [{}]))
        self.assertTrue(isolation._pressure(partial, 'native', []))
        self.assertTrue(isolation._pressure(dict(self.quiet, gpu_busy_pct=None), 'player',
                                             [{'cost': (2, 2048, .25)}]))
        isolation.sample.return_value = dict(self.quiet, pressure_level=4)
        with self.assertRaisesRegex(SystemExit, 'memory pressure'):
            with isolation.slot('editor'):
                self.fail('Admitted under critical pressure')
        self.assertEqual(self.jobs(), [])

    def test_cached_cpu_sample_waits_without_admitting_or_starving_owners(self):
        stale = dict(self.quiet, ready=False, cpu_busy_pct=None)
        isolation.sample.side_effect = [stale, stale, stale, self.quiet]
        with isolation.slot('managed', wait=3) as receipt:
            self.assertTrue(receipt['pressure']['ready'])
            self.assertEqual(isolation.sample.call_count, 4)
        self.assertEqual(self.jobs(), [])

    def test_counter_access_before_cohort_preparation_never_reserves(self):
        denied = dict(self.quiet, ready=False, degraded=True, unavailable=['swap_mib', 'pressure_level'])
        isolation.sample.return_value = denied
        with mock.patch.object(isolation, '_open') as opened:
            for resource in ('managed', 'light'):
                isolation.require_counter_access(resource)
            isolation.sample.assert_not_called()
            with self.assertRaisesRegex(SystemExit, 'full host counters .*swap_mib, pressure_level'):
                isolation.require_counter_access('native')
            isolation.sample.return_value = dict(self.quiet, ready=False)
            isolation.require_counter_access('native')
            opened.assert_not_called()
        # An accessible bootstrap sample grants no subsequent admission.
        isolation.sample.return_value = denied | dict(ready=True)
        with self.assertRaisesRegex(SystemExit, 'full host counters'):
            with isolation.slot('native'):
                self.fail('Admitted with stale counter permissions')

    def test_missing_counters_refuse_immediately_and_recheck_on_next_host(self):
        partial = dict(self.quiet, degraded=True, pressure_level=None, unavailable=['pressure_level'])
        isolation.sample.return_value = partial
        with self.assertRaisesRegex(SystemExit, 'full host counters'):
            with isolation.slot('native', wait=1):
                self.fail('Admitted with incomplete counters')
        self.assertEqual(self.jobs(), [])
        isolation.sample.return_value = self.quiet
        with isolation.slot('native'):
            self.assertEqual(isolation.owned('native'), 'native')

    def test_failed_shell_reaps_resistant_descendant_without_leaking_command(self):
        marker = self.root/'grandchild'
        code = ('import os,sys,signal,pathlib,time; signal.signal(signal.SIGTERM,signal.SIG_IGN); '
                'pathlib.Path(sys.argv[1]).write_text(str(os.getpid())); time.sleep(14)')
        result = self.invoke('--resource', 'managed', '--timeout', '5', '/bin/sh', '-c',
                             '"$1" -B -c "$2" "$3" & while [ ! -s "$3" ]; do sleep .02; done; exit 9',
                             'secret-argument', sys.executable, code, str(marker))
        self.assertEqual(result.returncode, 9, result.stderr)
        self.assertNotIn('secret-argument', result.stderr)
        self.assertNotIn(str(self.root), result.stderr)
        self.assertIn('"result":9', result.stderr)
        with self.assertRaises(ProcessLookupError):
            os.kill(int(marker.read_text()), 0)
        self.assertEqual(self.jobs(), [])

    def test_timings_require_blockers_and_cpu_to_clear(self):
        busy_cpu = '0 0 84 1 2 3\n' * 2
        idle_cpu = '0 0 85 1 2 3\n' * 2
        with isolation.slot('measure'), mock.patch.object(isolation.time, 'sleep'):
            with mock.patch.object(isolation.subprocess, 'check_output', return_value='/engine/Unity'):
                with self.assertRaisesRegex(SystemExit, 'blocked by Unity'):
                    isolation.check('before-timing')
            with mock.patch.object(isolation.subprocess, 'check_output',
                                   side_effect=['', busy_cpu, '', idle_cpu]) as call:
                isolation.check('before-timing')
                self.assertEqual(call.call_count, 4)
            with mock.patch.object(isolation.subprocess, 'check_output', side_effect=['', busy_cpu] * 90):
                with self.assertRaisesRegex(SystemExit, 'CPU busy'):
                    isolation.check('before-timing')

    def test_fifo_measurement_drains_then_reopens(self):
        first = self.launch('before', 'managed')
        self.until(first[1].exists)
        measure = self.launch('timings', 'measure')
        later = self.launch('later', 'light')
        self.assertFalse(measure[1].exists() or later[1].exists())
        self.release(first)
        self.until(measure[1].exists)
        self.assertFalse(later[1].exists())
        with isolation._open() as other, self.assertRaises(BlockingIOError):
            fcntl.flock(other, fcntl.LOCK_SH | fcntl.LOCK_NB)
        self.release(measure)
        self.until(later[1].exists)
        self.release(later)
        events = [json.loads(line.removeprefix('MERIDIAN_JOB ')) for line in
                  (self.root/'later.log').read_text().splitlines() if line.startswith('MERIDIAN_JOB ')]
        self.assertEqual(len(events), 1)
        event = events[0]
        self.assertGreater(event['queue_s'], 0)
        self.assertGreater(event['run_s'], 0)
        self.assertAlmostEqual(event['ended_s'] - event['started_s'], event['run_s'], places=3)
        self.assertEqual((event['result'], event['per_min']), (0, 1))
        self.assertNotIn(str(self.root), json.dumps(event))

    def test_live_desk_yields_to_original_owners_only_then_drains_exclusively(self):
        # A long managed run once blocked unrelated controls behind the desk.
        # Use actual private leases and LOCK_EX, without a player or a timing.
        original = self.launch('reach', 'managed')
        self.until(original[1].exists)
        owner = self.jobs()[0]['lease']
        pause = isolation._pause
        later = None
        def progress(receipt, delay, peers):
            nonlocal later
            self.assertGreater(delay, 0)
            if later is None:
                self.assertEqual(set(peers), {owner})
                self.assertEqual(len(self.jobs()), 1)
                later = self.launch('independent', 'light')
                self.until(later[1].exists)
                self.release(original)
            else:
                # The later control is still running. The desk must have
                # joined FIFO by now, keeping new work behind its drain.
                self.assertFalse(peers)
                self.assertEqual(receipt['reason'], 'draining earlier work')
                self.assertIn('exclusive request ahead', self.invoke('--resource', 'managed', 'true').stderr)
                self.release(later)
            pause(receipt, min(.02, delay))
        with mock.patch.object(isolation, '_pause', side_effect=progress), \
                isolation.slot('measure', 12, live_desk=True) as receipt:
            self.assertEqual([(j['resource'], j['active']) for j in self.jobs()], [('measure', True)])
            with isolation._open() as other, self.assertRaises(BlockingIOError):
                fcntl.flock(other, fcntl.LOCK_SH | fcntl.LOCK_NB)
            self.assertEqual(set(receipt['blocked_s']), {'live desk yielding to original owners',
                                                        'draining earlier work'})
            self.assertGreaterEqual(receipt['queue_s'], sum(receipt['blocked_s'].values()))
            with self.assertRaisesRegex(RuntimeError, 'fresh exclusive'):
                with isolation.slot('measure', live_desk=True):
                    self.fail('Inherited a desk reservation')
        self.assertFalse(self.jobs())
        with self.assertRaisesRegex(RuntimeError, 'fresh exclusive'):
            with isolation.slot('player', live_desk=True):
                self.fail('Admitted a nonexclusive desk')

    def test_live_desk_queue_deadline_includes_yield(self):
        original = self.launch('active', 'managed')
        self.until(original[1].exists)
        owners = self.jobs()
        with mock.patch.object(isolation, '_pause', wraps=isolation._pause) as paused, \
                self.assertRaisesRegex(SystemExit, 'wait expired .*live desk yielding'):
            with isolation.slot('measure', .2, live_desk=True):
                self.fail('Launched while the initial owner was active')
        self.assertEqual(self.jobs(), owners)
        receipt, _, peers = paused.call_args.args
        self.assertEqual(set(peers), {owners[0]['lease']})
        self.assertGreaterEqual(receipt['queue_s'], .2)
        self.assertIsNone(receipt['started_s'])
        self.assertEqual(receipt['run_s'], 0)
        self.release(original)
        self.assertFalse(self.jobs())

    def test_calibration_yields_between_batches_with_bounded_fifo_drain(self):
        state = {'jobs': [{'resource': 'native'}]}
        def ready(name, at):
            with mock.patch.object(isolation.time, 'monotonic', return_value=at):
                return isolation._calibration_ready(state, name, 600)
        self.assertFalse(ready('first', 0))
        self.assertFalse(ready('second', 1))
        # Sustained traffic eventually grants one drain. A later experiment
        # cannot line up a second barrier blocking everyone behind it.
        edge = isolation.CALIBRATION_YIELD_S
        self.assertFalse(ready('first', edge - .1))
        self.assertTrue(ready('first', edge))
        state['jobs'].append({'resource': 'calibration'})
        self.assertFalse(ready('second', 2 * edge))
        state.update(jobs=[], idle_since=2 * edge)
        self.assertFalse(ready('second', 2 * edge + .1))
        self.assertTrue(ready('second', 2 * edge + isolation.CALIBRATION_IDLE_S))
        self.assertEqual(state['calibrations'], [])

    def test_trial_backfills_a_long_build_but_new_arrivals_cannot_extend_its_wait(self):
        old = dict(resource='editor', lease='long', active=True)
        new = dict(resource='managed', lease='new', active=True)
        state = {'jobs': [old]}
        def ready(at):
            with mock.patch.object(isolation.time, 'monotonic', return_value=at):
                return isolation._calibration_ready(state, 'experiment', 600)
        self.assertFalse(ready(0))
        state['jobs'].append(new)
        self.assertFalse(ready(isolation.CALIBRATION_YIELD_S + 1))
        state['jobs'].remove(old)
        self.assertTrue(ready(isolation.CALIBRATION_YIELD_S + 2))
        self.assertEqual(state['calibrations'], [])
        self.assertFalse(ready(100))
        self.assertTrue(ready(400))

    def test_live_calibration_queue_allows_followup_work_and_cleans_dead_waiters(self):
        def pending():
            return isolation._queue_snapshot().get('calibrations', [])
        script = self.prologue + """
import time
m.CALIBRATION_IDLE_S = .5
with m._slot('calibration', 24, None, experiment=dict(resource='light',limit=1,workers=1)):
    assert len([j for j in m._queue_snapshot()['jobs'] if j['active']]) == 1
    Path(sys.argv[5]).touch()
"""
        def request(name):
            marker = self.root/name
            p = subprocess.Popen([sys.executable, '-B', '-c', script, *self.settings, marker],
                                 stderr=subprocess.DEVNULL, env=self.env)
            def finish():
                if p.poll() is None:
                    p.terminate()
                p.wait(timeout=5)
            self.addCleanup(finish)
            return p, marker
        first = self.launch('compile', 'managed')
        self.until(first[1].exists)
        cancelled, absent = request('cancelled')
        self.until(lambda: len(pending()) == 1)
        trial, marker = request('admitted')
        self.until(lambda: len(pending()) == 2)
        followup = self.launch('next', 'native')
        self.until(followup[1].exists)
        cancelled.kill()
        cancelled.wait(timeout=5)
        self.until(lambda: len(pending()) == 1)
        self.release(first)
        self.assertFalse(marker.exists() or absent.exists())
        self.release(followup)
        self.assertEqual(trial.wait(timeout=6), 0)
        self.assertTrue(marker.exists())
        final = isolation._queue_snapshot()
        self.assertEqual((final.get('calibrations', []), final['jobs']), ([], []))

    def test_waiter_cancel_and_abrupt_owner_death(self):
        first = self.launch('active', 'managed')
        self.until(lambda: first[1].exists() and first[1].read_text())
        for name, sig in [('cancel', signal.SIGTERM), ('abrupt', signal.SIGKILL)]:
            queued = self.launch(name, 'measure')
            queued[0].send_signal(sig)
            result = queued[0].wait(timeout=6)
            self.assertIn(result, (128 + sig, -sig))
            self.assertFalse(queued[1].exists())
            sibling = self.invoke('--resource', 'player', '--project', self.project('other'), 'true')
            self.assertEqual(sibling.returncode, 0, sibling.stderr)
        child = int(first[1].read_text())
        first[0].kill()
        first[0].wait(timeout=6)
        recovered = self.invoke('--resource', 'measure', '--wait', '5', 'true')
        self.assertEqual(recovered.returncode, 0, recovered.stderr)
        with self.assertRaises(ProcessLookupError):
            os.kill(child, 0)
        self.assertEqual(self.jobs(), [])

    def test_diagnostic_runner_survives_abrupt_scheduler_owner_death(self):
        marker = self.root / 'runner-child'
        child = ('import os,sys,time;from pathlib import Path;'
                 'Path(sys.argv[1]).write_text(str(os.getpid()));time.sleep(15)')
        setup = self.start[3].split('sys.exit(m.main(')[0]
        code = setup + """
sys.path.insert(0, sys.argv[5])
import runner
with m.slot('native'):
    runner.command([sys.executable, '-B', '-c', sys.argv[6], sys.argv[7]], timeout=20)
"""
        diag = Path(__file__).resolve().parents[1] / 'Diagnostics'
        with subprocess.Popen([*self.start[:3], code, *self.start[4:], diag, child, marker],
                              env=self.env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL) as owner:
            try:
                self.until(lambda: marker.exists() and marker.read_text())
                pid = int(marker.read_text())
            finally:
                owner.kill()
                owner.wait(timeout=6)
        recovered = self.invoke('--resource', 'measure', '--wait', '5', 'true')
        self.assertEqual(recovered.returncode, 0, recovered.stderr)
        with self.assertRaises(ProcessLookupError):
            os.kill(pid, 0)
        self.assertEqual(self.jobs(), [])

    def test_unregistered_ticket_never_authorizes_jobs(self):
        ticket = 'a' * 48
        env = dict(self.env, MERIDIAN_OWNER=str(os.getpid()), MERIDIAN_TICKET=ticket)
        with isolation._open() as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            lock.write(f'{os.getpid()} {ticket}\n')
            lock.flush()
            self.assertIn('Invalid inherited', self.invoke('owned', 'editor', env=env).stderr)
            self.assertIn('measurement lock in use', self.invoke('--resource', 'managed', 'true').stderr)
            waiting = self.launch('queued', 'player')
            self.assertFalse(waiting[1].exists())
            fcntl.flock(lock, fcntl.LOCK_UN)
            self.until(waiting[1].exists)
            self.assertIn('Invalid inherited', self.invoke('owned', env=env).stderr)
            with self.assertRaises(BlockingIOError):
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.release(waiting)
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)

    def test_unrelated_owner_and_blocker_drain(self):
        editor = self.launch('editor', 'editor')
        self.until(editor[1].exists)
        row = next(j for j in self.jobs() if j['pid'] == editor[0].pid)
        stolen = dict(self.env, MERIDIAN_OWNER=str(row['pid']), MERIDIAN_TICKET=row['ticket'])
        self.assertIn('Invalid inherited', self.invoke('owned', 'editor', env=stolen).stderr)
        with isolation.slot('native', project=self.project('native')):
            known = f'{editor[0].pid} 1 /python\n77 {editor[0].pid} /shell\n88 77 /engine/Unity\n'
            with mock.patch.object(isolation.subprocess, 'check_output', return_value=known):
                isolation.check('other-active')
            for name in ('Unity', 'Blender'):
                with mock.patch.object(isolation.subprocess, 'check_output',
                                       return_value=known + f'99 1 /engine/{name}\n'):
                    with self.assertRaisesRegex(SystemExit, 'blocked by ' + name):
                        isolation.check('unowned')
            with mock.patch.object(isolation.subprocess, 'check_output',
                                   return_value=known + f'99 {editor[0].pid} /engine/Blender\n'):
                with self.assertRaisesRegex(SystemExit, 'blocked by Blender'):
                    isolation.check('incompatible')
        self.release(editor)

    def test_no_engine_wait_without_process_visibility(self):
        with mock.patch.object(sys, 'platform', 'darwin'), \
             mock.patch.object(subprocess, 'run', side_effect=PermissionError()), \
             mock.patch.object(isolation, '_open') as opened:
            with self.assertRaisesRegex(SystemExit, 'access to ps'):
                with isolation.slot('editor', 600):
                    self.fail('Editor started without process inspection')
            opened.assert_not_called()

    def test_nested_launcher_needs_process_tree_before_admission(self):
        with mock.patch.object(sys, 'platform', 'darwin'), \
             mock.patch.object(subprocess, 'run', side_effect=PermissionError()) as ps, \
             mock.patch.object(isolation, '_open') as opened:
            for resource in ('managed', 'native'):
                with self.subTest(resource=resource):
                    # A plain in-process operation has no descendant to check.
                    isolation.preflight(resource)
                    with self.assertRaisesRegex(SystemExit, 'access to ps'):
                        isolation.main(['preflight', resource])
            self.assertEqual(ps.call_count, 2)
            opened.assert_not_called()

    def test_impossible_trial_fails_before_the_queue(self):
        import calibrate
        with mock.patch.object(isolation, '_window') as window:
            for host, workers in ((self.host, 15), (self.host, 18),
                                  (dict(self.host, memory_mib=8192), 1)):
                with mock.patch.object(isolation, 'hardware', return_value=host):
                    with self.assertRaisesRegex(ValueError, 'host budget'):
                        calibrate.controls(host, 'editor', [1, 2], 2, workers)
                    with self.assertRaisesRegex(ValueError, 'host budget'):
                        with isolation.calibration('editor', 2, workers=workers):
                            self.fail('entered an impossible trial')
            window.assert_not_called()
        calibrate.controls(self.host, 'editor', [1, 4], 4, 3)
        calibrate.controls(self.host, 'editor', [1], 1, 14)
        with self.assertRaisesRegex(ValueError, 'maximum 1'):
            calibrate.controls(self.host, 'editor', [1, 4], 4, 14)

    def test_calibration_capacity_uses_cpu_ram_and_gpu(self):
        import calibrate
        wide = dict(self.host, cpu_count=32, memory_mib=65536)
        self.assertEqual(calibrate.controls(wide, 'light', [1, 25], 25)['levels'], [1, 25])
        for host, resource, workers, maximum in (
                (dict(wide, cpu_count=8), 'light', 1, 24),
                (dict(wide, memory_mib=4096), 'light', 1, 12),
                (dict(wide, memory_mib=262144), 'gpu', 2, 4)):
            with self.subTest(resource=resource, host=host):
                calibrate.controls(host, resource, [1, maximum], maximum, workers)
                with self.assertRaisesRegex(ValueError, f'maximum {maximum}'):
                    calibrate.controls(host, resource, [1, maximum + 1], maximum + 1, workers)

    def test_wide_profile_requires_same_host_and_repeatable_gain(self):
        wide = dict(self.host, cpu_count=32, memory_mib=65536)
        isolation.hardware.return_value = wide
        row = dict(limit=25, workers=1, matched=True, serial_per_min=60,
                   parallel_per_min=600, serial=[60, 60], parallel=[600, 600], report='a' * 64)
        row['stamp'] = isolation.calibration_stamp('light', row)
        profile = dict(version=1, hardware=wide, resources={'light': row})
        self.assertEqual(isolation.validate_profile(profile), profile)
        for updates, error in ((dict(limit=97), 'host budget'),
                               (dict(parallel=[60, 60], parallel_per_min=60), 'repeatable isolation gain')):
            bad = dict(row, **updates)
            bad['stamp'] = isolation.calibration_stamp('light', bad)
            with self.assertRaisesRegex(ValueError, error):
                isolation.validate_profile(dict(profile, resources={'light': bad}))
        isolation.hardware.return_value = self.host
        with self.assertRaisesRegex(ValueError, 'hardware'):
            isolation.validate_profile(profile)

    def test_wide_calibration_admission_honors_live_pressure_and_exclusivity(self):
        isolation.hardware.return_value = dict(self.host, cpu_count=32, memory_mib=65536)
        owner = dict(resource='calibration', active=True, lease='trial',
                     experiment=dict(resource='light', workers=1, limit=25))
        jobs = [isolation._request('light', self.project(f'trial-{i}'), owner, None)
                for i in range(26)]
        for job in jobs[:24]:
            job['active'] = True
        state = dict(jobs=[owner, *jobs], sampled=1)
        with tempfile.TemporaryFile() as lease, mock.patch.object(isolation, '_observe') as observe:
            observe.return_value = dict(self.quiet, pressure_level=2)
            self.assertEqual(isolation._admit(state, jobs[24], lease, {}), 'memory pressure')
            self.assertFalse(jobs[24]['active'])
            observe.return_value = self.quiet
            self.assertIsNone(isolation._admit(state, jobs[24], lease, {}))
            self.assertTrue(jobs[24]['active'])
            self.assertEqual(isolation._admit(state, jobs[25], lease, {}), 'class limit')
            outsider = isolation._request('managed', self.project('outside'), None, None)
            state['jobs'].append(outsider)
            self.assertEqual(isolation._admit(state, outsider, lease, {}), 'exclusive request ahead')

    def test_profile_and_exclusive_trial(self):
        row = dict(limit=5, workers=1, serial_per_min=11., parallel_per_min=25., matched=True)
        profile = dict(version=1, hardware=self.host, resources={'managed':row})
        with self.assertRaisesRegex(ValueError, 'Incomplete'):
            isolation.install_profile(profile)
        row.update(report='a' * 64, serial=[11, 11], parallel=[25, 25])
        row['stamp'] = isolation.calibration_stamp('managed', row)
        for changed in [dict(row, serial=[11]), dict(row, parallel=[10, 40]),
                        dict(row, parallel=[11, 11], parallel_per_min=11)]:
            changed['stamp'] = isolation.calibration_stamp('managed', changed)
            with self.assertRaises(ValueError):
                isolation.install_profile(dict(profile, resources={'managed': changed}))
        with isolation._gate(fcntl.LOCK_EX) as root:
            isolation._save(root/'profile.json', dict(profile, resources={'managed':dict(row, limit=6)}))
        self.assertEqual(isolation.load_profile()['resources'], {})
        for bad in [dict(row, limit=10), dict(row, workers=0), dict(row, matched=False),
                    dict(row, parallel_per_min=10), dict(row, serial_per_min=float('nan'))]:
            with self.assertRaises(ValueError):
                isolation.install_profile(dict(profile, resources={'managed':bad}))
        with self.assertRaises(ValueError):
            isolation.validate_profile(dict(profile, hardware=dict(self.host, cpu_count=8)))
        with mock.patch.object(isolation, '_check') as check, isolation.calibration('managed', 5):
            self.assertIn('wait expired', self.invoke('--resource', 'managed', 'true').stderr)
            env = os.environ.copy()
            self.assertNotEqual(self.invoke('--resource', 'editor', 'true', env=env).returncode, 0)
            self.assertNotEqual(self.invoke('--resource', 'measure', 'true', env=env).returncode, 0)
            tasks = [self.launch(f'trial{i}', 'managed', env=env) for i in range(5)]
            self.until(lambda: all(task[1].exists() for task in tasks))
            self.assertIn('class limit', self.invoke('--resource', 'managed', '--project',
                          self.project('extra'), 'true', env=env).stderr)
            for task in tasks:
                self.release(task)
        self.assertEqual(check.call_args_list, [mock.call('calibration-start', False),
                                                mock.call('calibration-end-preview', False)])
        self.assertEqual(isolation.load_profile()['resources'], {})
        isolation.install_profile(profile)
        self.assertEqual(isolation.load_profile(), profile)
        with mock.patch.object(isolation, 'load_profile', side_effect=AssertionError('Nested gate')):
            self.assertEqual(isolation.install_profile(profile, only='managed'), profile)
        with isolation.slot('managed') as result:
            self.assertEqual(result['limit'], 5)
        with isolation.slot('player'):
            self.assertEqual(os.getenv('MERIDIAN_JOB_WORKERS'), '1')
        self.assertNotIn('MERIDIAN_JOB_WORKERS', os.environ)
        with isolation.slot('measure'):
            self.assertNotIn('MERIDIAN_JOB_WORKERS', os.environ)

    def test_unsafe_lock_and_directory_rejected(self):
        self.lock.symlink_to(self.root/'victim')
        with self.assertRaises(OSError):
            with isolation.slot('managed'):
                self.fail('Unsafe lock')
        self.lock.unlink()
        root = isolation._directory()
        root.chmod(0o755)
        with self.assertRaisesRegex(SystemExit, 'Unsafe isolation directory'):
            with isolation.slot('managed'):
                self.fail('Unsafe directory')


if __name__ == '__main__':
    unittest.main()
