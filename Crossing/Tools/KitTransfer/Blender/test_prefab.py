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


def plate_components(vertices, faces):
    """Weld position seams and keep each connected part separate."""
    import numpy as np
    points, index = np.unique(vertices[faces].reshape(-1, 3), axis=0, return_inverse=True)
    index = index.reshape(-1, 3)
    roots = np.arange(len(points))
    while True:
        links = roots[index]
        first = links.min(axis=1, keepdims=True)
        if (links == first).all():
            break
        np.minimum.at(roots, links, first)
        roots = roots[roots]
    low = np.full_like(points, np.inf)
    high = np.full_like(points, -np.inf)
    np.minimum.at(low, roots, points)
    np.maximum.at(high, roots, points)
    return points, index, first[:, 0], low, high


def plate_inside(parts, box, arch=False):
    """Require a single receiver. Empty space between components cannot count."""
    import numpy as np
    points, faces, labels, low, high = parts
    lo, hi = box
    mid, half = (lo+hi)/2, (hi-lo)/2
    for tag in np.flatnonzero(((low <= lo) & (high >= hi)).all(axis=1)):
        indices = faces[labels == tag]
        triangles = points[indices]
        # Triangle/box separating axes: box axes, triangle normal, edge crosses.
        test = triangles[((triangles.min(axis=1) <= hi) & (triangles.max(axis=1) >= lo)).all(axis=1)] - mid
        if len(test):
            edges = np.roll(test, -1, axis=1) - test
            normal = np.cross(edges[:, 0], edges[:, 1])[:, None]
            axes = np.concatenate([normal, *(np.cross(edges, axis) for axis in np.eye(3))], axis=1)
            radius = abs(axes) @ half
            dots = test @ axes.transpose(0, 2, 1)
            if ((dots.min(axis=1) <= radius) & (dots.max(axis=1) >= -radius)).all(axis=1).any():
                continue

        # Intersections with the supporting part, excluding parallel triangles.
        a, b, c = triangles.transpose(1, 0, 2)
        def crossings(origin, direction):
            p = np.cross(direction, c-a)
            det = (p * (b-a)).sum(axis=1)
            q = np.cross(origin-a, b-a)
            with np.errstate(divide='ignore', invalid='ignore'):
                u = (p * (origin-a)).sum(axis=1) / det
                v = (q @ direction) / det
                t = (q * (c-a)).sum(axis=1) / det
                return t[(det != 0) & (u >= 0) & (v >= 0) & (u+v <= 1)]

        if arch:
            # The CU arch is open underneath. Require both side skins at
            # the corners and centre of its section, on this side of the lane.
            def bracket(f, u):
                r = mid[0] + crossings([mid[0], f, u], [1., 0., 0.])
                same = r[np.sign(r) == np.sign(mid[0])]
                return (same < lo[0]).any() and (same > hi[0]).any()
            if all(bracket(f, u) for f in (lo[1], mid[1], hi[1]) for u in (lo[2], mid[2], hi[2])):
                return True
        else:
            # A closed shell and an interior witness plus no surface
            # intersection establish the whole box. Skew rays avoid seams.
            edges = indices[:, [[0, 1], [1, 2], [2, 0]]].reshape(-1, 2)
            _, counts = np.unique(np.sort(edges, axis=1), axis=0, return_counts=True)
            if (counts == 2).all() and all(np.count_nonzero(crossings(mid, d) > 0) % 2
                                          for d in ([1., np.sqrt(2), np.sqrt(3)], [np.sqrt(5), -1., np.sqrt(2)])):
                return True
    return False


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

    def _patrol_mesh(self, key, receipt):
        import hashlib
        import numpy as np
        path = KITS/(key+'.asset')
        raw = path.read_bytes()
        root = Path(__file__).resolve().parents[4]
        self.assertEqual(hashlib.sha256(raw).hexdigest(), receipt['inputs'][path.relative_to(root).as_posix()])
        # Both native chassis have the WalkerPose layout, including
        # HeavyFS which uses the dedicated Heavy transfer path.
        def buffer(name, kind, width):
            encoded, = re.findall(name + rb': ([0-9a-f]+)', raw)
            return np.frombuffer(bytes.fromhex(encoded.decode()), kind).reshape(-1, width)
        vertices = buffer(b'_typelessdata', '<f4', 22)
        faces = buffer(b'm_IndexBuffer', '<u2', 3)
        self.assertEqual(len(vertices), int(re.search(rb'm_VertexCount: (\d+)', raw)[1]))
        self.assertEqual(faces.size, int(re.search(rb'indexCount: (\d+)', raw)[1]))
        return vertices, faces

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
                vertices, _ = self._patrol_mesh(key, receipt)
                x, y, z = vertices[:, :3].astype(float).T*1000
                radius = np.hypot(x,z-arm)
                self.assertTrue(np.isfinite(vertices[:, :3]).all() and np.all(y < height))
                peak = max(peak, np.max(y))
                slope = min(slope, np.min((height-y[radius>0])/radius[radius>0]))
            self.assertEqual(literal(owner, 'Peak'+code), int(np.ceil(peak)))
            self.assertEqual(literal(owner, 'Drop'+code), int(np.floor(slope*1000)))

    def test_grounded_patrol_shell(self):
        # An internal plate can pass the containment check below despite
        # missing the first visible contact. Guard the closed bow and each
        # diagonal before transfer. Revisit with the next native refit.
        from collections import Counter
        import numpy as np

        folder = Path(__file__).resolve().parent
        receipt = json.loads((folder/'Masters/PatrolCU.json').read_text())
        contact = (folder.parents[2]/'Assets/Core/RidgeFlightContacts.cs').read_text()
        table, = re.findall(r'Station\[\]\s+PatrolShellCU\s*=\s*\{([^{}]+)\};', contact)
        rows = re.findall(r'new\s+Station\(([^()]+)\)', table)
        points = []
        for row in rows:
            f, width, keel, bottom, low, high, top, roof = map(float, row.split(','))
            points.extend((r, f, u) for r, u in (
                (-width, low), (-keel, bottom), (keel, bottom), (width, low),
                (width, high), (top, roof), (-top, roof), (-width, high)))
        # Compare native coordinates at the precision of the measured fit.
        index = {tuple(p): i for i, p in enumerate(np.rint(np.array(points)*100).astype(int))}
        self.assertEqual(len(index), len(points))
        self.assertGreaterEqual(len(rows), 2)

        def cyclic(i, j, k):
            return min((i, j, k), (j, k, i), (k, i, j))

        last = len(points)-8
        expected = Counter()
        for start in range(0, last, 8):
            for corner in range(8):
                i, j = start+corner, start+(corner+1)%8
                expected[cyclic(i, j, j+8)] += 1
                expected[cyclic(i, j+8, i+8)] += 1
        for corner in range(5, 11):
            i, j = corner%8, (corner+1)%8
            expected[cyclic(4, j, i)] += 1
            expected[cyclic(4+last, i+last, j+last)] += 1

        def triangles(v, faces):
            fixed = faces[(v[faces, 10] == 0).all(axis=1)]
            xyz = np.rint(v[:, [0, 2, 1]].astype(float)*100000).astype(int)
            mapped = np.array([index.get(tuple(p), -1) for p in xyz])[fixed]
            return Counter(cyclic(*f) for f in mapped[(mapped >= 0).all(axis=1)])

        for key in policies.read().keys('PatrolCU'):
            with self.subTest(key=key):
                v, faces = self._patrol_mesh(key, receipt)
                self.assertEqual(triangles(v, faces), expected)
                # A missing strip or a rotating mount masquerading as hull
                # must fail even with unchanged mesh bounds.
                fixed = v[:, 10] == 0
                v = v.copy()
                v[fixed, 10] = 1
                self.assertFalse(triangles(v, faces))

    def test_flight_plates(self):
        # The flight and kit owners share this pre-import check. Revisit
        # when a fixed section, pose channel, rack placement or LOD changes.
        # Compare native millimetres before the common positive scale and
        # rotation. Flight timing, disclosure and gameplay are tested in Core.
        import numpy as np
        import kit_buffers

        folder = Path(__file__).resolve().parent
        assets = folder.parents[2]/'Assets'
        source = (assets/'Core/RidgeFlightContacts.cs').read_text()
        code = re.sub(r'//[^\n]*|/\*.*?\*/|\s+', '', source, flags=re.S)
        table, = code.split('classRidgeFlightPlate')[1:]
        def plates(name, count):
            rows, = re.findall(r'privatestaticreadonlyPlate\[\]'+name+r'=\{([^{}]+)\};', table)
            terms = 7 if name == 'WardWingCU' else 6
            values = re.findall(r'newPlate\((-?\d+(?:,-?\d+){'+str(terms-1)+r'})\)', rows)
            self.assertEqual(rows.removesuffix(','), ','.join('newPlate('+v+')' for v in values), name)
            self.assertEqual((len(values), len(set(values))), (count, count), name)
            records = np.array([v.split(',') for v in values], dtype=float)
            boxes = records[:, :6].reshape(count, 2, 3)
            self.assertTrue((boxes[:, 0] < boxes[:, 1]).all(), name)
            return boxes, records[:, 6]*.001 if terms == 7 else np.zeros(count)

        # Planted Guard receivers have independent frames. A replacement
        # mesh, socket, rig, turn or scale needs new swept pose witnesses.
        def compact(name):
            return re.sub(r'\s+', '', (assets/('Client/'+name+'.cs')).read_text())
        self.assertIn('Shank="SweepShinFS"', compact('RidgeKilnModel'))
        self.assertIn('Wing="WardWingCU"', compact('RidgeCivicModel'))
        self.assertIn('Stock*(size.WidthM+.32f)/1.17619f', compact('RidgeWalkerFit'))
        roles = compact('RidgeRoles')
        for pose in ('support.SetPositionAndRotation(position,heading)',
                     'newVector3(side*.322f,.440f,0)', 'newVector3(side*.665f,.07f,end*.338f)',
                     'Quaternion.LookRotation(run,Vector3.Cross(Vector3.forward,run))',
                     'run.magnitude/link.Find("Ankle").localPosition.z',
                     'newVector3(gauge,gauge,length)', 'newVector3(Fit.Support.x,Fit.Support.y,Fit.Support.x)',
                     'constfloatangle=27;', '.38f*post.localScale.x-.30f*Fit.Body.x',
                     '.433f*Fit.Body.z-offset*Mathf.Tan(angle*Mathf.Deg2Rad)',
                     'newVector3(s*.38f,.875f,depth/post.localScale.z)',
                     'Quaternion.Euler(0,s*angle,0)', 'anchor+turn*newVector3(0,.36f,.068f)',
                     'cheek.localRotation=turn*Quaternion.Euler(0,-90,-90);',
                     'cheek.localScale=Vector3.one*.254f;'):
            self.assertIn(pose, roles)
        ankle, = [n for n in hierarchy(KITS, 'SweepShinFS')['nodes'] if n['name'] == 'Ankle']
        self.assertEqual(ankle['position'], [0., 0., .613])

        # Both racks inherit commissioning scale and touch the bank at the
        # minimum Y of the native frame. Leave the centre loading lane empty.
        fleet = re.sub(r'\s+', '', (assets/'Client/RidgeFleetView.cs').read_text())
        (right, forward), = re.findall(r'Rack\(intsign\)=>newVector3\(sign\*(\d+),Deck,(-?\d+)\)', fleet)
        bank, = re.findall(r'BankHeight\s*=\s*Water\s*\+\s*(\d+)', (assets/'Core/RidgeCoast.cs').read_text())
        self.assertIn("Deck=(RidgeCoast.BankHeight-RidgeCoast.Water)*.001f;", fleet)
        display = re.sub(r'\s+', '', (assets/'Client/RidgeVessels.cs').read_text())
        self.assertIn('commissioning.localPosition=shell.localPosition;', display)
        self.assertIn('commissioning.localScale=RidgeKit.Factor(scale.For(faction,kind));', display)
        self.assertIn('RidgeKit.Place(commissioning,"FreightRack",Rack(sign),works)', display)
        self.assertIn('rack.localPosition-=Vector3.up*frame.sharedMesh.bounds.min.y;', display)
        rack = np.array([int(right)*1000, int(forward)*1000, int(bank)])
        catalogue = policies.read()
        for name, kit, count in (('PatrolFS', 'HeavyFS', 5), ('PatrolCU', 'PatrolCU', 3),
                                 ('DockCU', 'DockCU', 6), ('DockFS', 'DockFS', 6),
                                 ('DockRacks', 'FreightRack', 6),
                                 ('SweepShinFS', 'SweepShinFS', 4), ('WardWingCU', 'WardWingCU', 5)):
            rows, slopes = plates(name, count)
            master = folder/('Heavy' if kit == 'HeavyFS' else 'Masters/'+kit)
            receipt = json.loads(master.with_suffix('.json').read_text())
            self.assertEqual(kit_buffers.digest(master.with_suffix('.blend').read_bytes()), receipt['blend_sha256'])
            patrol = name.startswith('Patrol')
            if not patrol:
                path = KITS/(kit+'.prefab')
                self.assertEqual(kit_buffers.digest(path.read_bytes()),
                                 receipt['inputs'][path.relative_to(assets.parents[1]).as_posix()])
                for node in hierarchy(KITS, kit)['nodes']:
                    if node['mesh'] or node['parent'] is None:
                        self.assertEqual((node['position'], node['rotation'], node['scale']),
                                         ([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]), kit)
            self.assertGreaterEqual(catalogue.count(kit), 2 if kit == 'FreightRack' else 3)
            for level, key in enumerate(catalogue.keys(kit)):
                with self.subTest(key=key):
                    boxes = rows.copy()
                    if patrol:
                        v, faces = self._patrol_mesh(key, receipt)
                        # Only the fixed chassis. Never infer armour between legs.
                        faces = faces[(v[faces, 10] == 0).all(axis=1)]
                    else:
                        path = KITS/(key+'.asset')
                        self.assertEqual(kit_buffers.digest(path.read_bytes()),
                                         receipt['inputs'][path.relative_to(assets.parents[1]).as_posix()])
                        vb, ib = kit_buffers.decode(kit_buffers.native(path), key)
                        v = np.frombuffer(vb, '<f4').reshape(-1, kit_buffers.stride(key)//4)
                        faces = np.frombuffer(ib, '<u2').reshape(-1, 3)
                    points = v[:, [0, 2, 1]].astype(float)*1000
                    if kit == 'FreightRack':
                        points[:, 2] -= points[:, 2].min()
                        boxes[:3] -= rack*[-1, 1, 1]
                        boxes[3:] -= rack
                    self.assertTrue(np.isfinite(points).all())
                    parts = plate_components(points, faces)
                    for i, box in enumerate(boxes):
                        # Shearing preserves connectedness and containment.
                        # Compare each folded strip in its own native frame.
                        if slopes[i]:
                            levelled = points.copy()
                            levelled[:, 2] -= slopes[i]*points[:, 0]
                            parts = plate_components(levelled, faces)
                        arch = kit == 'DockCU' and i < 4
                        self.assertTrue(plate_inside(parts, box, arch), (key, i, box.tolist()))
                    bad = boxes[-1].copy()
                    if patrol:
                        bad[0, 2] = 0  # Extend the plate through the leg gap.
                    elif kit == 'SweepShinFS':
                        bad[0, 1] = boxes[2, 0, 1]  # Bridge ankle and pin.
                    elif kit == 'WardWingCU':
                        bad[0, 0] = boxes[0, 0, 0]  # Flatten the folded cheek.
                    elif kit == 'FreightRack':
                        bad[0, 0] = boxes[3, 0, 0]  # Merge neighbouring bins.
                    else:
                        self.assertLess(boxes[-1, 1, 0], 0)
                        self.assertGreater(boxes[-2, 0, 0], 0)
                        bad[1, 0] = boxes[-2, 1, 0]  # Bridge the working slip.
                    self.assertFalse(plate_inside(parts, bad), key+' admitted empty space')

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
