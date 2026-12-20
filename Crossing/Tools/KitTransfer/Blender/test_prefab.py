"""Check the actual kit links without opening an Editor or editing source."""
import json
from pathlib import Path
import re
import shutil
import sys
import tempfile
import unittest

from prefab import hierarchy
sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import lod as policies


KITS = Path(__file__).resolve().parents[3] / 'Assets/Valley/Resources/Valley/Kits'


def reference(link):
    return '{fileID: %d, guid: %s, type: %d}' % (link['fileID'], link['guid'], link['type'])


class PrefabTests(unittest.TestCase):
    def test_complete_native_inventory(self):
        prefabs = sorted(KITS.glob('*.prefab'))
        self.assertTrue(prefabs)
        rules = policies.read()
        levels, guids = set(), set()
        anchors = groups = 0
        for path in prefabs:
            result = hierarchy(KITS, path.stem)
            self.assertEqual(json.loads(json.dumps(result, allow_nan=False)), result)
            nodes, bindings = result['nodes'], result['bindings']
            # Check the reader against raw documents in serialization order.
            source = path.read_text()
            raw = dict(re.findall(r'^--- !u!\d+ &(\d+)\n(.*?)(?=^---|\Z)', source, re.M | re.S))
            self.assertEqual({n['id'] for n in nodes}, set(re.findall(r'!u!4 &(\d+)', source)))
            self.assertEqual({n['mesh'] for n in nodes if n['mesh']}, bindings.keys())
            self.assertEqual({b['lod']['group'] for b in bindings.values()}, set(re.findall(r'!u!205 &(\d+)', source)))
            groups += source.count('LODGroup:')
            seen = {None}
            for n in nodes:
                self.assertIn(n['parent'], seen)
                seen.add(n['id'])
                body = raw[n['id']]
                self.assertIn('  m_Name: ' + n['name'] + '\n', raw[n['gameObject']])
                self.assertIn('m_GameObject: {fileID: %s}' % n['gameObject'], body)
                self.assertIn('m_Father: {fileID: %s}' % (n['parent'] or '0'), body)
                self.assertEqual([c['id'] for c in nodes if c['parent'] == n['id']],
                                 re.findall(r'^  - \{fileID: (\d+)\}', body, re.M))
                for field in ('rotation', 'position', 'scale'):
                    values = re.search('m_Local' + field.title() + r': \{(.+)\}', body)[1]
                    self.assertEqual(n[field], [float(pair.split(': ')[1]) for pair in values.split(', ')])
                if n['mesh'] is None and n['parent'] is not None:
                    anchors += 1
            for stem, binding in bindings.items():
                self.assertNotIn(stem, levels)
                self.assertNotIn(binding['guid'], guids)
                levels.add(stem)
                guids.add(binding['guid'])
                self.assertIn('m_Mesh: ' + reference(binding), raw[binding['filter']])
                material, = binding['materials']
                self.assertIn('m_Materials:\n  - ' + reference(material), raw[binding['renderer']])
                lod = binding['lod']
                self.assertEqual(lod['screenRelativeHeight'],
                                 rules.policy(stem.rsplit('_LOD',1)[0])['thresholds'][lod['level']])
                row = raw[lod['group']].split('  - screenRelativeHeight: ')[lod['level'] + 1]
                self.assertEqual(float(row.splitlines()[0]), lod['screenRelativeHeight'])
                self.assertEqual(re.findall(r'- renderer: \{fileID: (\d+)\}', row), lod['renderers'])
                self.assertEqual(lod['renderers'][lod['index']], binding['renderer'])
        self.assertGreaterEqual(anchors, 278)
        self.assertGreaterEqual(groups, 203)
        resources = {k for name in rules.kits if rules.policy(name)['units']=='pixels' for k in rules.keys(name)}
        self.assertEqual(levels | resources, {k for name in rules.kits for k in rules.keys(name)})
        self.assertEqual(levels, {p.stem for p in KITS.glob('*.asset')} - resources)

    def test_articulated_frames_and_shared_lod(self):
        for tower in ('WatchTowerCU', 'WatchTowerFS'):
            result = hierarchy(KITS, tower)
            nodes = {n['name']: n for n in result['nodes']}
            self.assertEqual(nodes['Turret']['position'], [0, 2.36, 0])
            self.assertEqual(nodes['Muzzle']['parent'], nodes['Turret']['id'])
            self.assertEqual(nodes['Muzzle']['position'], [0, .48, 1.03])
            for part in ('Base', 'Turret'):
                for i in policies.read().levels(tower+'_'+part):
                    lod = result['bindings'][f'{tower}_{part}_LOD{i}']['lod']
                    self.assertEqual(lod['transform'], nodes[part]['id'])
        result = hierarchy(KITS, 'CampusBogie')
        root, pivot, *tracks = result['nodes']
        self.assertEqual((pivot['name'], pivot['position']), ('Steering', [-.32, 1.57, 0]))
        for i, track in enumerate(tracks[:policies.read().count('CampusTrack')]):
            self.assertEqual((track['name'], track['parent']), (f'CampusTrack_LOD{i}', pivot['id']))
            self.assertEqual(track['position'], [.32, -1.57, 0])
            lod = result['bindings'][track['mesh']]['lod']
            self.assertEqual((lod['transform'], lod['level'], lod['index']), (root['id'], i, 1))
            self.assertEqual(lod['renderers'][0], result['bindings'][f'CampusArm_LOD{i}']['renderer'])

    def test_malformed_links_fail_closed(self):
        with tempfile.TemporaryDirectory() as tmp:
            kits = Path(tmp) / 'Kits'
            kits.mkdir()
            for file in [*KITS.glob('ScoutMountCU*'), *KITS.parent.glob('RidgeWorks.mat*')]:
                shutil.copyfile(file, kits / file.name if file.parent == KITS else kits.parent / file.name)
            file = kits / 'ScoutMountCU.prefab'
            original = file.read_text()
            result = hierarchy(kits, file.stem)
            # The current kit rotations and scales are all identity. Guard
            # against code that bakes them in or flattens a scaled parent.
            posed = original.replace('m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}',
                                     'm_LocalRotation: {x: 0, y: -0.6, z: 0, w: 0.8}')
            file.write_text(posed.replace('m_LocalScale: {x: 1, y: 1, z: 1}',
                                          'm_LocalScale: {x: 0.5, y: 2, z: 3}'))
            bearing = hierarchy(kits, file.stem)['nodes'][1]
            self.assertEqual(bearing['rotation'], [0, -.6, 0, .8])
            self.assertEqual(bearing['scale'], [.5, 2, 3])
            self.assertEqual(bearing['position'], [0, .10306035, -.008940203])
            first, second = [result['bindings'][f'ScoutMountCU_LOD{i}'] for i in (0, 1)]
            a, b = ['renderer: {fileID: %s}' % x['renderer'] for x in (first, second)]
            child = '  - {fileID: %s}\n' % result['nodes'][1]['id']
            variants = {
                'duplicate document': original + original[original.rindex('--- !u!'):],
                'duplicate child': original.replace(child, child * 2),
                'orphan socket': original.replace(child, ''),
                'changed mesh': original.replace(first['guid'], second['guid']),
                'bad material': original.replace(first['materials'][0]['guid'], '0' * 32),
                'duplicate renderer': original.replace(a, b),
                'wrong level': original.replace(a, 'tmp').replace(b, a).replace('tmp', b),
                'nonfinite': original.replace('m_LocalPosition: {x: 0,', 'm_LocalPosition: {x: nan,'),
            }
            for case, text in variants.items():
                with self.subTest(case=case):
                    file.write_text(text)
                    with self.assertRaises(ValueError):
                        hierarchy(kits, file.stem)
            file.write_text(original)
            meta = kits / 'ScoutMountCU_LOD0.asset.meta'
            meta.write_text(meta.read_text().replace('4300000', '4300001'))
            with self.assertRaisesRegex(ValueError, 'native identity'):
                hierarchy(kits, file.stem)


if __name__ == '__main__':
    unittest.main()
