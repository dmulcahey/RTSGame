"""Exercise private slot drafts and their actual workspace overlay contract."""
import json
from pathlib import Path
import shutil
import tempfile
import unittest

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
        self.assertEqual(set(changes), required)
        self.assertEqual({k: new.policy(k) for k in rules.kits if k not in profiles},
                         {k: rules.policy(k) for k in rules.kits if k not in profiles})
        initial = {item: sha(ROOT / item) for k in changes if (ROOT / k).is_file() for item in (k, k + '.meta')}
        overlay = self.dest / 'overlay.json'
        overlay.write_text(json.dumps(changes))
        steps, _, _ = source_plan([overlay], [], initial)
        self.assertEqual(len(steps), len(changes))
        return result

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
