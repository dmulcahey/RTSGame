"""Exercise private slot drafts and the reviewed workspace boundary."""
from argparse import Namespace
from contextlib import nullcontext
from io import StringIO
import hashlib
import json
import sys
from pathlib import Path
import shutil
import tempfile
import unittest
from unittest.mock import patch

from lod_stage import KITS, MASTERS, _bindings, extend, kit_buffers, lod, masters, prefab
from workspace import sha, source_plan


ROOT = masters.ROOT


def profile(count, ident='trial', units='relative'):
    steps = [i * 30 if units == 'pixels' else i / 10 for i in reversed(range(count))]
    return dict(id=ident, units=units, thresholds=steps, rise=steps, fall=steps,
                shadow=1, reflection=count - 1, motion=[min(i, 2) for i in range(count)])


class DraftTests(unittest.TestCase):
    def test_target_bindings_must_still_match(self):
        paths = ('surface.mat', 'surface.mat.meta', 'twin.prefab', 'twin.prefab.meta')
        for name in paths:
            (self.tmp/name).write_text(name)
        pins = {name:sha(self.tmp/name) for name in paths}
        _bindings(self.tmp, pins)
        for name in paths:
            target = self.tmp/name
            target.write_text('later edit')
            with self.assertRaisesRegex(ValueError, 'Changed material or assembly'):
                _bindings(self.tmp, pins)
            target.write_text(name)
        target.unlink()
        with self.assertRaisesRegex(ValueError, 'Changed material or assembly'):
            _bindings(self.tmp, pins)

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.tmp = Path(tmp.name).resolve()
        self.dest = self.tmp / 'draft'
        self.dest.mkdir()

    def check_draft(self, name, profiles):
        rules = lod.read(ROOT)
        result = extend(ROOT, self.dest, name, profiles)
        changes = result['changes']
        self.assertEqual({str(p.relative_to(self.dest)) for p in self.dest.rglob('*') if p.is_file()},
                         {c['file'] for c in changes.values()})
        required = {lod.SOURCE}
        if name not in kit_buffers.WALKERS:
            required.add(str(KITS / (name + '.prefab')))
        new = lod.read(self.dest)
        for part, policy in profiles.items():
            self.assertEqual(new.policy(part), policy)
            seed = ROOT / KITS / (rules.keys(part)[-1] + '.asset')
            for stem in new.keys(part)[rules.count(part):]:
                file = KITS / (stem + '.asset')
                required.update((str(file), str(file) + '.meta'))
                self.assertEqual(kit_buffers.native(self.dest / file), kit_buffers.native(seed))
                self.assertNotEqual(prefab._metadata(self.dest / file), prefab._metadata(seed))
        self.assertEqual(changes, {
            key: dict(file=key, before=sha(ROOT / key) if (ROOT / key).is_file() else None,
                      after=sha(self.dest / key))
            for key in required
        })
        self.assertEqual({k: new.policy(k) for k in rules.kits if k not in profiles},
                         {k: rules.policy(k) for k in rules.kits if k not in profiles})
        return result

    def test_workspace_requires_reviewed_catalogue(self):
        key = lod.SOURCE
        production = sha(ROOT / key)
        initial = {name: sha(ROOT / name) for name in (key, key + '.meta')}
        steps, selected, _ = source_plan([], [key], initial)
        self.assertEqual(steps, [(key, ROOT / key, production, production)])
        self.assertEqual(selected, initial)

        changes = self.check_draft('CampusGlazing', {'CampusGlazing': profile(8)})['changes']
        overlay = self.dest / 'overlay.json'
        overlay.write_text(json.dumps(changes))
        with self.assertRaises(ValueError) as refused:
            source_plan([overlay], [], initial)
        self.assertEqual(str(refused.exception), 'Wrong reviewed product revision: ' + key)

    def test_private_added_tier_transfer_and_reopen(self):
        """Run actual transfer guards with a synthetic exchange and an inert batch writer."""
        with patch.object(sys, 'path', [str(masters.HERE.parent), *sys.path]):
            import transfer as t
        name = 'CombatHeavyFS'
        key = name+'_LOD3'
        draft = self.dest
        case = self.tmp/'case'
        author, reader = self.tmp/'author', self.tmp/'reader'
        author.mkdir(mode=0o700)
        registration = MASTERS/(name+'.json')
        contract = t.read(ROOT/registration)
        paths = [registration, registration.with_suffix('.blend'), lod.SOURCE, lod.SOURCE+'.meta',
                 *contract['inputs'], *t.editor.script_inputs(ROOT, t.editor.BlenderMaster(name, (), ())).values()]
        paths += list((ROOT/KITS.parent).glob('*.mat*')) + list((ROOT/KITS.parent/'Assemblies').glob('*.prefab*'))
        for path in paths:
            relative = (ROOT/path).relative_to(ROOT)
            (author/relative).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT/relative, author/relative)
        for folder in ('Packages', 'ProjectSettings', 'Assets/Editor'):
            (author/'Crossing'/folder).mkdir()
        rights = t.workspace.source_rights
        registry = author/rights.PRODUCT_KEY
        products = {p.relative_to(author).as_posix(): [sha(p), 'fixture']
                    for p in (author/'Crossing/Assets').rglob('*')
                    if p.is_file() and p.relative_to(author).as_posix() not in contract['inputs']}
        t.write(registry, dict(schema=1, project='Crossing', sources={'fixture':dict(
            terms='Crossing', status='current', version='e'*40)}, protected={}, inspection={}, products=products,
            masters={'Blender/Masters/'+name+'.json':[sha(author/registration), 'fixture']}))
        self.enterContext(patch.object(rights, 'PRODUCTS', registry))
        self.enterContext(patch.object(rights, '_reviewed_digest', return_value=sha(registry)))
        shutil.copytree(author, reader)
        registered = {}
        for root in (author, reader):
            files = t.workspace.files(root)
            st, base = root.stat(), self.tmp.stat()
            seal = root/t.workspace.SEAL
            t.write(seal, dict(path=str(root),version=1,device=st.st_dev,inode=st.st_ino,revision='fixture',
                    owner='fixture',files=files,executables=[],privateSources=rights.inventory_id(),
                    sourceCheckout=dict(path=str(self.tmp),device=base.st_dev,inode=base.st_ino)))
            seal.chmod(0o600)
            registered[root] = sha(seal)
        self.enterContext(patch('workspace_lifecycle.check_seal', side_effect=lambda root, seal:
                               self.assertEqual(registered[root], sha(root/t.workspace.SEAL))))
        changes = self.check_draft(name, {name:profile(4)})['changes']
        t.write(draft/'overlay.json', changes)
        master = draft/(name+'.blend')
        master.write_bytes(b'inert Blender draft')
        levels = contract['levels']+[key]
        inputs = contract['inputs'] | {k:r['after'] for k,r in changes.items() if k != lod.SOURCE}
        t.write(draft/(name+'.json'), dict(contract, levels=levels, inputs=inputs, blend_sha256=sha(master)))
        bins = draft/'bin'
        bins.mkdir()
        for level in levels:
            mesh = (draft if level == key else author)/KITS/(level+'.asset')
            data = bytearray(kit_buffers.native(mesh))
            if level == key:
                data[kit_buffers.HEADER.size+24] ^= 1
            (bins/(level+'.bin')).write_bytes(data)
        t.write(draft/'proof.json', dict(name=name, blend_sha256=sha(master), files=t.archive_files(bins)))
        calls = []
        folders = []
        fault = None
        def engine(origin, root, folder, family, exchange, mode, wait, *, slots):
            calls.append((origin, mode))
            folders.append(folder)
            self.assertNotEqual(sha(origin/lod.SOURCE), sha(root/lod.SOURCE))
            records = sorted((p.relative_to(slots.root).as_posix(), sha(p))
                             for p in slots.root.rglob('*') if p.is_file())
            digest = hashlib.sha256()
            for filename, stamp in records:
                digest.update(filename.encode()+b'\0'+stamp.encode()+b'\n')
            self.assertEqual(slots.root.name, digest.hexdigest())
            with self.assertRaisesRegex(ValueError, 'Foreign private tier reference'):
                slots.check(reader if origin == author else author, slots.seal, name)
            reference = slots.root/lod.SOURCE
            prior = reference.read_bytes()
            reference.write_bytes(prior+b' ')
            with self.assertRaisesRegex(ValueError, 'Changed private tier reference'):
                slots.check(origin, slots.seal, name)
            reference.write_bytes(prior)
            path = root/KITS/(key+'.asset')
            if mode == 'Apply':
                old, _ = kit_buffers.decode(kit_buffers.native(path), key)
                new, _ = kit_buffers.decode((exchange/(key+'.bin')).read_bytes(), key)
                path.write_text(path.read_text().replace(old.hex(), new.hex()))
            else:
                self.assertEqual(mode, 'Verify')
                rows = []
                for k in levels:
                    guid = prefab._metadata(root/KITS/(k+'.asset'))
                    rows.append(f'BLENDER MASTER {k} guid={guid} changed=0')
                if fault != 'incomplete':
                    rows.append(f'BLENDER MASTER PASS mode=verify meshes={len(levels)} changed=0')
                (folder/'Verify.log').write_text('\n'.join(rows)+'\n')
            return dict(editor='fixture', revision='other' if fault == 'version' else 'fixture-r1')
        self.enterContext(patch.object(t.editor, 'batch', engine))
        self.enterContext(patch.object(t.workspace, 'idle'))
        def invoke(action, root, *options):
            return t.main([action, str(root), name, *([str(case)] if action != 'inspect' else []),
                           '--draft', str(draft), '--allow', key+'=color', *options])
        with self.assertRaisesRegex(ValueError, 'Every new slot'):
            t.main(['inspect', str(author), name, '--draft', str(draft)])
        plan = invoke('inspect', author)
        self.assertEqual(plan['inputs']['slots'], {k:r['after'] for k,r in changes.items()})
        with self.assertRaisesRegex(ValueError, 'cold draft'):
            invoke('export', author, '--expect', plan['request'], '--warm', '--owner', 'fixture')
        exported = invoke('export', author, '--expect', plan['request'])
        receipt = exported['receipt']
        with self.assertRaisesRegex(ValueError, 'separate tier reader'):
            invoke('reopen', author, '--receipt', receipt)
        changes['Crossing/Assets/Resources/Extra.asset'] = changes[lod.SOURCE]
        (draft/'overlay.json').write_text(json.dumps(changes))
        with self.assertRaisesRegex(ValueError, 'regenerated slots'):
            invoke('reopen', reader, '--receipt', receipt)
        del changes['Crossing/Assets/Resources/Extra.asset']
        seed = draft/KITS/(key+'.asset')
        original = seed.read_bytes()
        seed.write_bytes(original+b' ')
        changes[str(KITS/seed.name)]['after'] = sha(seed)
        (draft/'overlay.json').write_text(json.dumps(changes))
        with self.assertRaisesRegex(ValueError, 'regenerated slots'):
            invoke('reopen', reader, '--receipt', receipt)
        seed.write_bytes(original)
        changes[str(KITS/seed.name)]['after'] = sha(seed)
        (draft/'overlay.json').write_text(json.dumps(changes))
        params = dict(action='stage', name=name, draft=draft, reader=reader, case=case,
                      receipt=receipt, out=self.tmp/'reviewed')
        fake = case/'reopen-fabricated'
        fake.mkdir()
        t.write(fake/'reopen.json', dict(receipt=receipt, levels=t.read(case/'ready/receipt.json')['after']))
        summary = self.tmp/'summary.json'
        t.write(summary, dict(status='reopened', attempt=str(fake), receipt=receipt))
        with self.assertRaisesRegex(ValueError, 'export case'):
            masters.execute(Namespace(**{k:v for k,v in params.items() if k != 'case'}, reopened=summary))
        with patch.object(tempfile, 'TemporaryDirectory', side_effect=AssertionError('premature scratch')):
            for origin in (reader, author):
                target = origin/'Crossing/Assets/Resources/draft'
                with self.assertRaisesRegex(ValueError, 'private path'):
                    masters.execute(Namespace(**dict(params, out=target)))
                with self.assertRaisesRegex(ValueError, 'private path'):
                    t.execute(Namespace(action='export', copy=reader, case=target), {})
                self.assertFalse(target.exists())
        self.assertEqual(calls, [(author, 'Apply')])
        late = {'approval':registry, 'reader':reader/lod.SOURCE, 'master':master, 'seed':seed,
                'draft':draft/'overlay.json', 'request':case/'request.json'}
        def clean(src, dst):
            shutil.copyfile(src, dst)
            if fault in late:
                path = late[fault]
                path.write_bytes(b'{}' if fault == 'request' else path.read_bytes()+b' ')
            if fault == 'replacement':
                path = case/'request.json'
                shutil.copyfile(path, case/'duplicate')
                (case/'duplicate').replace(path)
            if fault == 'extra':
                (dst.parent/'unexpected').write_bytes(b'unlisted')
            if fault == 'output':
                (dst.parents[len(MASTERS.parts)]/KITS/(key+'.asset')).write_bytes(b'changed')
            if fault in ('copy', 'mutation'):
                attempt = folders[-1]
                if fault == 'copy':
                    proof = attempt/'reopen.json'
                    shutil.copyfile(proof, attempt/'duplicate')
                    (attempt/'duplicate').replace(proof)
                else:
                    with (attempt/'Verify.log').open('a') as log:
                        log.write('after Verify\n')
            return 0
        with patch('portable.clean', side_effect=clean):
            refusals = dict(version='mismatched cold', incomplete='Blender master result',
                            copy='reader evidence', mutation='reader evidence',
                            approval='reviewed product inventory', reader='Wrong reviewed product',
                            master='registered Blender master', seed='Changed draft slot',
                            draft='Changed draft manifest', request='Changed registered reader',
                            replacement='Changed registered reader',
                            extra='Unexpected candidate content', output='Changed candidate output')
            for fault, error in refusals.items():
                if fault in late:
                    original = late[fault].read_bytes()
                try:
                    with self.subTest(fault=fault), self.assertRaisesRegex(ValueError, error):
                        masters.execute(Namespace(**params))
                    self.assertFalse(params['out'].exists())
                finally:
                    if fault in late:
                        late[fault].write_bytes(original)
            fault = None
            argv = ['masters.py', 'stage', name, '--draft', str(draft), '--reader', str(reader),
                    '--receipt', receipt, '--case', str(case), '--out', str(params['out'])]
            with patch.object(sys, 'argv', argv), patch.object(sys, 'stdout', StringIO()) as stdout, \
                    patch.object(masters.isolation, 'producer', return_value=nullcontext()):
                masters.main()
            stage = json.loads(stdout.getvalue())
        self.assertEqual(calls, [(author, 'Apply')]+[(reader, 'Verify')]*(len(refusals)+1))
        attempt = Path(stage['attempt'])
        self.assertNotEqual(attempt, fake)
        self.assertEqual(sha(attempt/'reopen.json'), stage['verified'])
        completion = t.read(attempt/'reopen.json')['completion']
        self.assertEqual(completion['sha256'], sha(attempt/'Verify.log'))
        self.assertEqual(completion['output'], str(params['out']))
        self.assertEqual(stage['sha256'], sha(Path(stage['overlay'])))
        self.assertEqual(stage['added'], [key])
        payload = self.tmp/'reviewed'/KITS/seed.name
        self.assertEqual(kit_buffers.native(payload), (bins/(key+'.bin')).read_bytes())
        self.assertNotEqual(sha(payload), sha(seed))
        with self.assertRaisesRegex(ValueError, 'reviewed product|Unreviewed asset'):
            source_plan([Path(stage['overlay'])], [], files)
        self.assertEqual(t.workspace.files(author), files)
        self.assertEqual(t.workspace.files(reader), files)

    def test_private_authoring_paths(self):
        for marker in ('.git', '.crossing-source.json'):
            parent = self.tmp/marker[1:]
            parent.mkdir()
            (parent/marker).touch()
            nested = parent/'copies'
            nested.mkdir()
            target = nested/'new'
            with self.assertRaisesRegex(ValueError, 'private path'):
                masters.execute(Namespace(action='export', out=self.tmp/'out', proof=target))
            with self.assertRaisesRegex(ValueError, 'private path'):
                extend(ROOT, target, 'CombatHeavyFS', {})
            with self.assertRaisesRegex(ValueError, 'private path'):
                masters.new_path(target)
            self.assertFalse(target.exists())

    def test_one_to_eight_and_unchanged_turret(self):
        result = self.check_draft('CampusGlazing', {'CampusGlazing': profile(8)})
        self.assertEqual(len(result['bindings']), 8)
        self.dest = self.tmp / 'tower'
        self.dest.mkdir()
        tower = 'WatchTowerFS'
        old = prefab.hierarchy(ROOT / KITS, tower)
        result = self.check_draft(tower, {tower + '_Base': profile(4)})
        self.assertEqual([n for n in result['nodes'] if n['mesh'] != tower + '_Base_LOD3'], old['nodes'])
        for key, binding in old['bindings'].items():
            if '_Turret_' in key:
                self.assertEqual(result['bindings'][key], binding)

    def test_campus_shared_renderers_keep_local_poses(self):
        draft = self.check_draft('CampusBogie', dict.fromkeys(('CampusArm', 'CampusTrack'), profile(5)))
        nodes = {n['name']: n for n in draft['nodes']}
        for i in range(5):
            track, arm = f'CampusTrack_LOD{i}', f'CampusArm_LOD{i}'
            self.assertEqual(nodes[track]['parent'], nodes['Steering']['id'])
            self.assertEqual(nodes[track]['position'], [.32, -1.57, 0])
            expected = [draft['bindings'][key]['renderer'] for key in (arm, track)]
            self.assertEqual(draft['bindings'][track]['lod']['renderers'], expected)

    def test_direct_resources(self):
        rules = lod.read(ROOT)
        for name in kit_buffers.WALKERS:
            with self.subTest(walker=name):
                self.dest = self.tmp / name
                self.dest.mkdir()
                count = rules.count(name)
                same = dict(rules.policy(name), id='trial')
                with self.assertRaisesRegex(ValueError, 'Can only add levels'):
                    extend(ROOT, self.dest, name, {name: same})
                self.assertFalse(list(self.dest.iterdir()))
                next_level = profile(count + 1, units='pixels')
                if count == rules.maximum:
                    with self.assertRaisesRegex(ValueError, 'level count'):
                        extend(ROOT, self.dest, name, {name: next_level})
                    self.assertFalse(list(self.dest.iterdir()))
                    continue
                draft = self.check_draft(name, {name: next_level})
                draft.pop('changes')
                self.assertEqual(draft, masters.tree(name, lod.read(self.dest)))

    def test_refusals_leave_no_files(self):
        part = 'ScoutMountCU'
        bad = [
            ('CampusBogie', {'CampusArm': profile(4)}),
            ('CampusBogie', {'CampusArm': profile(4), 'CampusTrack': profile(4, 'other')}),
            ('CampusBogie', {'CampusArm': profile(4), 'CampusTrack': profile(5)}),
            ('WalkerCU', {'WalkerCU': profile(4)}), (part, {}), (part, {'PublicLift': profile(4)}),
        ]
        for name in ('ScoutFanFS', 'CombatPatrolCU', 'Cutwater', 'HeavyCU', '../ScoutMountCU'):
            bad.append((name, {name: profile(4)}))
        collapsed = [.3, .2, .199999999, 0]
        for row in (profile(3), profile(9), profile(4, 'CollectorCU'), dict(profile(4), shadow=4),
                    dict(profile(4), thresholds=collapsed, rise=collapsed, fall=collapsed),
                    dict(profile(4), thresholds=[.3, .2, .2, 0]), dict(profile(4), motion=None)):
            bad.append((part, {part: row}))
        for name, assignment in bad:
            with self.subTest(name=name, assignment=assignment), self.assertRaises(ValueError):
                extend(ROOT, self.dest, name, assignment)
            self.assertFalse(list(self.dest.iterdir()))

    def test_stale_master_and_native_inputs(self):
        root = self.tmp / 'copy'
        name = 'ScoutMountCU'
        manifest = MASTERS / (name + '.json')
        files = [manifest, manifest.with_suffix('.blend'), Path(lod.SOURCE)]
        files += [Path(k) for k in json.loads((ROOT / manifest).read_bytes())['inputs']]
        files += [p.relative_to(ROOT) for p in (ROOT / KITS.parent).glob('RidgeWorks.mat*')]
        for file in files:
            (root / file).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(ROOT / file, root / file)
        for path in (manifest.with_suffix('.blend'), KITS / (name + '_LOD1.asset'),
                     KITS / (name + '.prefab'), KITS / (name + '_LOD3.asset.meta')):
            target = root / path
            with target.open('ab') as stream:
                stream.write(b' ')
            with self.subTest(path=path), self.assertRaises(ValueError):
                extend(root, self.dest, name, {name: profile(4)})
            self.assertFalse(list(self.dest.iterdir()))
            if (ROOT / path).is_file():
                shutil.copyfile(ROOT / path, target)
            else:
                target.unlink()
        # A matching registration cannot turn an extra serialized document
        # into a safe single-mesh template.
        seed = KITS / (name + '_LOD2.asset')
        with (root / seed).open('ab') as stream:
            stream.write(b'--- !u!43 &4300001\nMesh:\n')
        record = json.loads((root / manifest).read_bytes())
        record['inputs'][str(seed)] = sha(root / seed)
        (root / manifest).write_text(json.dumps(record))
        with self.assertRaisesRegex(ValueError, 'Unsupported native format'):
            extend(root, self.dest, name, {name: profile(4)})
        self.assertFalse(list(self.dest.iterdir()))
        for path in (seed, manifest):
            shutil.copyfile(ROOT / path, root / path)
        extend(root, self.dest, name, {name: profile(4)})
        with self.assertRaisesRegex(ValueError, 'empty private'):
            extend(root, self.dest, name, {name: profile(4)})


if __name__ == '__main__':
    unittest.main()
