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

    def test_patrol_chassis_support(self):
        # The scale owner checks the geometric limits used by the neutral
        # host bore against every native LOD. Recompute on a changed deck,
        # vertex layout or fitting. Deployment and gait need separate proof.
        import hashlib
        import numpy as np

        core = Path(__file__).resolve().parents[3]/'Assets/Core'
        fit = (core/'RidgeScaleData.cs').read_text()
        owner = (core/'RidgeScale.cs').read_text()
        def literal(source, name):
            value, = re.findall(r'\bconst int '+name+r' = (-?\d+);', source)
            return int(value)
        catalogue = policies.read()
        for code, body, master in (('CU', 'PatrolCU', 'Masters/PatrolCU'), ('FS', 'HeavyFS', 'Heavy')):
            folder = Path(__file__).resolve().parent
            receipt = json.loads((folder/(master+'.json')).read_text())
            self.assertEqual(hashlib.sha256((folder/(master+'.blend')).read_bytes()).hexdigest(),
                             receipt['blend_sha256'])
            seat = literal(fit, 'PatrolClipUp' if code=='CU' else 'PatrolSeatUp')
            arm = literal(fit, 'PatrolClipForward') if code=='CU' else 0
            height = seat + literal(fit, 'Patrol'+code+'Up')
            peak, slope = 0, float('inf')
            for key in catalogue.keys(body):
                path = KITS/(key+'.asset')
                raw = path.read_bytes()
                self.assertEqual(hashlib.sha256(raw).hexdigest(),
                                 receipt['inputs'][path.relative_to(core.parents[2]).as_posix()])
                # Both native chassis have the WalkerPose layout, including
                # HeavyFS which uses the dedicated Heavy transfer path.
                encoded, = re.findall(rb'_typelessdata: ([0-9a-f]+)', raw)
                vertices = np.frombuffer(bytes.fromhex(encoded.decode()), '<f4').reshape(-1,22)
                self.assertEqual(len(vertices), int(re.search(rb'm_VertexCount: (\d+)', raw)[1]))
                x, y, z = vertices[:, :3].astype(float).T*1000
                radius = np.hypot(x,z-arm)
                self.assertTrue(np.isfinite(vertices[:, :3]).all() and np.all(y < height))
                peak = max(peak, np.max(y))
                slope = min(slope, np.min((height-y[radius>0])/radius[radius>0]))
            self.assertEqual(literal(owner, 'Peak'+code), int(np.ceil(peak)))
            self.assertEqual(literal(owner, 'Drop'+code), int(np.floor(slope*1000)))

    def test_district_contacts(self):
        # Native, unscaled +Z-forward metres. Guard the mesh/socket contract
        # before an import. Revisit if a muzzle stops being a forward rim or
        # the berth acquires overhead geometry. This does not prove a pose,
        # a firing arc, clearance under motion, or simulation collision.
        import numpy as np
        import kit_buffers

        def check_ports(points, sockets, names):
            tip = points[points[:, 2] == points[:, 2].max()]
            for name, sign in names:
                rim = tip if not sign else tip[tip[:, 0] * sign > 0]
                self.assertTrue(len(rim), name + ' missing rim')
                self.assertTrue((np.ptp(rim[:, :2], axis=0) > 0).all(), name + ' degenerate rim')
                center = (rim.min(axis=0) + rim.max(axis=0)) / 2
                # Allow single-precision vertex rounding at the native extent.
                self.assertLessEqual(max(abs(center - sockets[name])), np.spacing(np.float32(abs(tip).max())),
                                     name + ' displaced from rim')

        def check_berth(triangles, sockets):
            berth, mouth = sockets['Berth'][2], sockets['Mouth'][2]
            self.assertLess(sockets['Transfer'][2], berth)
            self.assertLess(berth, mouth)
            for side in ('PortFender', 'StarboardFender'):
                self.assertEqual(sockets[side][2], berth, side)
            z = triangles[:, :, 2]
            x = triangles[(z.max(axis=1) >= berth) & (z.min(axis=1) <= mouth), :, 0]
            # Check faces, not only vertices. A triangle bridging the two
            # piers could otherwise cover a ship while its corners clear it.
            lo, hi = x.min(axis=1), x.max(axis=1)
            self.assertTrue(np.all((hi < 0) | (lo > 0)), 'crosses slip')
            for side, edge in (('PortFender', hi[hi < 0]), ('StarboardFender', lo[lo > 0])):
                self.assertTrue(len(edge), side + ' missing pier')
                self.assertEqual(edge[np.argmin(abs(edge))], sockets[side][0], side + ' clearance')

        rules = policies.read()
        single = (('Muzzle', 0),)
        ports = {'CutwaterGun': (('Muzzle', -1), ('MuzzleB', 1)), 'SundogGun': single,
                 'CombatHeavyCU': (('Muzzle', 1), ('PortB', -1)), 'CombatHeavyFS': single,
                 'CombatPatrolCU': single, 'CombatPatrolFS': single}
        for kit in (*ports, 'DockCU', 'DockFS'):
            tree = hierarchy(KITS, kit)
            root, *children = tree['nodes']
            sockets = {}
            for node in children:
                self.assertEqual(node['parent'], root['id'], kit)
                if node['mesh']:
                    self.assertEqual((node['position'], node['rotation'], node['scale']),
                                     ([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]), kit)
                else:
                    sockets[node['name']] = np.array(node['position'])
            for level, key in enumerate(rules.keys(kit)):
                with self.subTest(key=key):
                    self.assertIn(key, tree['bindings'])
                    raw = kit_buffers.native(KITS / (key + '.asset'))
                    vb, ib = kit_buffers.decode(raw, key)
                    vertices = np.frombuffer(vb, '<f4').reshape(-1, kit_buffers.stride(key)//4)[:, :3]
                    indices = np.frombuffer(ib, '<u2')
                    if kit == 'CombatPatrolCU':
                        # RidgeRigParts slides this partition independently.
                        part = rules.kits[kit]['parts'][level]
                        self.assertEqual(len(indices), part['total'])
                        indices = indices[part['start']:part['end']]
                    points = vertices[indices].astype(float)
                    if kit in ports:
                        check_ports(points, sockets, ports[kit])
                        if kit.startswith('CombatPatrol'):
                            other = 'CombatPatrolFS' if kit.endswith('CU') else 'CombatPatrolCU'
                            wrong = next(n['position'] for n in hierarchy(KITS, other)['nodes'] if n['name'] == 'Muzzle')
                            with self.assertRaisesRegex(AssertionError, 'Muzzle displaced'):
                                check_ports(points, dict(Muzzle=wrong), single)
                        if kit == 'CutwaterGun':
                            with self.assertRaisesRegex(AssertionError, 'MuzzleB displaced'):
                                check_ports(points, dict(sockets, MuzzleB=sockets['Muzzle']), ports[kit])
                    else:
                        faces = points.reshape(-1, 3, 3)
                        check_berth(faces, sockets)
                        bridge = [sockets[k] for k in ('PortFender', 'StarboardFender', 'StarboardBollard')]
                        with self.assertRaisesRegex(AssertionError, 'crosses slip'):
                            check_berth(np.vstack([faces, [bridge]]), sockets)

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
