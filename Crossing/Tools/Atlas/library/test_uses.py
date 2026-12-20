"""Consumer controls. Deliberately omit a runtime attachment and force broad verification."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest

import uses as u
from Atlas.library import components, masters


class Uses(unittest.TestCase):
    def test_transitive_and_cycle(self):
        graph = {'texture':{'material'},'material':{'kit'},'kit':{'assembly'},'assembly':{'kit'}}
        self.assertEqual(u.dependent(graph,'texture'),set(graph))

    def test_material_runtime_omission_and_stale_submission(self):
        prediction = dict(source='RidgeGlass.mat',consumers={'PublicLiftGlass':
                          dict(native={'PublicLiftGlass_LOD0.asset':'pinned'})},unknown=[])
        rows = [dict(frame=4,name='slot',parts=[dict(path='Moving/PublicLiftGlass',tier=0,draw=4,
                     materials=['RidgeGlass'],mesh='PublicLiftGlass_LOD0')])]
        self.assertFalse(u.compare(prediction,rows)['misses'])
        prediction['consumers'].clear()
        result = u.compare(prediction,rows)
        self.assertEqual(result['verification'],'full assembly')
        self.assertEqual(result['misses'][0]['path'],'Moving/PublicLiftGlass')
        rows[0]['frame'] = 5
        with self.assertRaises(ValueError):
            u.compare(prediction,rows)

    def test_material_and_indirect_prefab(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp).resolve()
            assets = root/'Crossing/Assets'
            assets.mkdir(parents=True)
            for i,name in enumerate(('glass.mat','pane.prefab','kiosk.prefab')):
                (assets/(name+'.meta')).write_text(f'guid: {i+1:032x}')
                (assets/name).write_text(f'guid: {i:032x}')
            graph,_ = u.references(root)
            self.assertIn('Crossing/Assets/kiosk.prefab',u.dependent(graph,'Crossing/Assets/glass.mat'))
            (assets/'pane.prefab.meta').write_text('guid: '+f'{1:032x}')
            with self.assertRaisesRegex(ValueError,'duplicate GUID'):
                u.references(root)


class Discovery(unittest.TestCase):
    """No private files, external programs or current art required."""

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.prefab = u.KITS+'Vehicle.prefab'
        self.tier = u.KITS+'Wheel_LOD0.asset'
        self.author = 'Crossing/Tools/Build.cs'
        self.reader = 'Crossing/Assets/Load.cs'
        self.map = self.root/masters.REFERENCE
        self.manifest = self.root/'inputs.json'
        self.data = dict(schema='A2', edition=1, release='revision', reader='reader',
            plates={'AA-P01':dict(path='original', sha256=self.put('original', 'plate'))},
            roles={'AA-Car':dict(plates=['AA-P01'], world='AA-P01', anchor='AA-P01',
                best='run/test', masters=['Vehicle'], runtime=[self.reader])},
            players=dict(groups={'run':dict(directory='archive', path='log', sha256=self.put('log', 'ok'))},
                         cameraOrder=['tick'], frames={'run/test':dict(camera=[3], px=[40,10],
                                                sha256=self.put('archive/test', 'frame'))}),
            masters={'Vehicle':dict(prefab=self.prefab, owner=self.author, meshes=[[self.tier,'4300000']],
                                    users=['AA-Car'])})
        files = {self.author:'build', self.reader:'Load("Vehicle")', self.tier:'--- !u!43 &4300000\n',
                 self.tier+'.meta':'guid: '+'a'*32, self.prefab+'.meta':'guid: '+'b'*32,
                 self.prefab:'  m_Mesh: {fileID: 4300000, guid: '+'a'*32+', type: 2}\n'}
        pins = {name:self.put(name, content) for name, content in files.items()}
        self.put(u.SCALE, json.dumps(dict(designs=[dict(key='AA-Car'),dict(key='Wheel-pair')], components=[])))
        self.data['releaseInputs'] = dict(path='inputs.json', sha256=self.put('inputs.json',json.dumps(pins)))
        self.seal()

    def put(self, name, content):
        path = self.root/name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content)
        return hashlib.sha256(content.encode()).hexdigest()

    def seal(self):
        digest = self.put(masters.REFERENCE, json.dumps(self.data, sort_keys=True, separators=(',',':')))
        lock = {k:self.data[k] for k in ('schema','release','reader','edition')}
        self.map.with_name('lock.json').write_text(json.dumps(dict(lock, bindingSHA256=digest)))
        links = self.put(masters.ASSEMBLIES, 'key,measured_links\nWheel-pair,Vehicle\n')
        (self.root/masters.ASSEMBLIES).with_name('verification.json').write_text(json.dumps(
            dict(release='revision',reference=digest,outputs={'assemblies.csv':links})))

    def discover(self, key='AA-Car'):
        result, = components.search(asset=key, root=self.root, discover=True)
        return result

    def test_design_assembly_and_kit_share_one_native_group(self):
        result = self.discover('aa-car')
        self.assertEqual(result['historical_player']['camera'], {'tick':3})
        self.assertEqual(result['originals']['AA-P01']['state'], 'matches')
        self.assertEqual(result['assembly'], 'unverified')
        for key in ('AA-Car','Wheel-pair','Vehicle','Wheel'):
            with self.subTest(key=key):
                item = self.discover(key)['consumers']['Wheel']
                self.assertEqual(item['editable'], self.author)
                self.assertEqual(item['readers'], [self.reader])
                self.assertEqual(item['native_state']['Wheel_LOD0.asset'], 'matches')
                self.assertEqual(item['assembly'], 'Vehicle')
                self.assertEqual(item['source'], 'matches')
                self.assertEqual(item['users'], ['AA-Car','Wheel-pair'])
        plan = u.plan(self.root, self.author)
        self.assertEqual(list(plan['consumers']), ['Wheel'])
        self.assertEqual(plan['review'], 'full assembly required')
        self.assertFalse(components.search(asset='Unknown',root=self.root,discover=True))
        with self.assertRaisesRegex(ValueError,'unverified'):
            components.search(asset='AA-Car',root=self.root)

    def test_changed_source_missing_original_and_stale_camera(self):
        self.put(self.author,'edit')
        self.put('archive/test','different shot')
        (self.root/'original').unlink()
        result = self.discover()
        wheel = result['consumers']['Wheel']
        self.assertEqual(wheel['source'], 'changed')
        self.assertEqual(wheel['native_state']['Wheel_LOD0.asset'], 'matches')
        self.assertEqual(result['originals']['AA-P01']['state'], 'missing')
        self.assertEqual(result['historical_player']['state'], 'changed')
        self.assertEqual(result['assembly'],'unverified')

    def test_broken_link_missing_and_extra_tier(self):
        self.put(self.prefab,'unbound')
        self.assertTrue(any('missing prefab link' in x for x in self.discover()['unknown']))
        (self.root/self.tier).unlink()
        self.put(u.KITS+'Wheel_LOD1.asset','other')
        result = self.discover()
        self.assertEqual(result['consumers']['Wheel']['native_state']['Wheel_LOD0.asset'],'missing')
        self.assertEqual(result['consumers']['Wheel']['native_state']['Wheel_LOD1.asset'],'unrecorded')
        self.assertTrue(any('missing level' in x for x in result['unknown']))

    def test_ambiguous_parent_never_picks_first_master(self):
        self.data['masters']['Other'] = dict(self.data['masters']['Vehicle'],owner=self.reader)
        self.seal()
        result = self.discover('Wheel')
        self.assertIsNone(result['consumers']['Wheel']['editable'])
        self.assertTrue(any('ambiguous editable source' in x for x in result['unknown']))

    def test_divergent_tower_candidate_cannot_replace_native_master(self):
        part = 'WatchTowerCU_Base'
        path = u.KITS+part+'_LOD0.asset'
        for ext in ('','.meta'):
            (self.root/(self.tier+ext)).rename(self.root/(path+ext))
        self.data['masters']['Vehicle'].update(owner=self.prefab, meshes=[[path,'4300000']])
        author = u.KIT_TOOLS+u.AUTHORS['Tower']
        self.put(author, 'different shape')
        self.seal()
        result = self.discover()
        item = result['consumers'][part]
        self.assertEqual(item['editable'], self.prefab)
        self.assertEqual(item['candidate_only'], author)
        self.assertEqual(item['candidate_status'], 'divergent')
        self.assertEqual(item['transfer_family'], 'Tower')
        self.assertEqual(item['native_state'][part+'_LOD2.asset'], 'missing')
        self.assertIn('staged alternative only '+part, u.plan(self.root,author)['unknown'])

    def test_unavailable_private_map_and_changed_pins(self):
        for name, reason in ((self.map,'reference lock'), (self.manifest,'manifest mismatch'),
                             (self.root/masters.ASSEMBLIES,'inventory mismatch')):
            with self.subTest(name=name):
                original = name.read_text()
                name.write_text(original.replace('Vehicle','Wrong') if name != self.manifest else '{}')
                with self.assertRaisesRegex(ValueError, reason):
                    self.discover()
                name.write_text(original)
        self.map.unlink()
        self.map.with_name('lock.json').unlink()
        with self.assertRaisesRegex(ValueError,'reference map required'):
            self.discover()
        self.assertIn('unknown editable source Wheel', u.plan(self.root,self.tier)['unknown'])


if __name__=='__main__':
    unittest.main()
