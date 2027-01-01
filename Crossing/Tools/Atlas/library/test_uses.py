"""Consumer controls. Deliberately omit a runtime attachment and force broad verification."""
from contextlib import redirect_stdout
import hashlib
from io import StringIO
import json
from pathlib import Path
import re
import sys
import tempfile
import unittest
from unittest.mock import patch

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
        self.assertEqual(u.compare(prediction,rows)['mapped_draws'], 1)
        prediction['consumers']['OtherGlass'] = dict(native={})
        matched = u.compare(prediction,rows)
        self.assertEqual(matched['unobserved'], ['OtherGlass'])
        self.assertEqual(matched['coverage'], 'observed draws covered')
        rows[0]['parts'].append(dict(rows[0]['parts'][0], path='Moving/WrongTier', tier=1))
        result = u.compare(prediction,rows)
        self.assertEqual((result['matching_draws'], result['mapped_draws']), (2, 1))
        self.assertEqual(result['verification'],'full assembly')
        self.assertEqual([miss['path'] for miss in result['misses']], ['Moving/WrongTier'])
        prediction['consumers'].clear()
        result = u.compare(prediction,rows)
        self.assertEqual((result['matching_draws'], result['mapped_draws']), (2, 0))
        self.assertEqual(result['misses'][0]['path'],'Moving/PublicLiftGlass')
        rows[0]['frame'] = 5
        with self.assertRaises(ValueError):
            u.compare(prediction,rows)

    def test_material_cli_compares_the_rows_checked_by_watch(self):
        """Real --stop route: unmocked plan on a tiny repo subset and the verified synthetic STOP batch.
        Synthetic frames prove reader mapping only, never a rendered result."""
        from test_watch_stops import StopTests
        capture = StopTests()
        capture.setUp()
        self.addCleanup(capture.doCleanups)
        synthetic = capture.synthetic

        def with_material(size):
            synthetic(size)
            for row in capture.rows:
                for part in row['parts']:
                    part['materials'] = ['RidgeGlass']
            return capture.check()

        with patch.object(capture, 'synthetic', side_effect=with_material):
            capture.stored_batch()
        folder = capture.out
        recording = folder.parents[1]/'game.rcm'
        metadata = folder/'frames.jsonl'
        original = metadata.read_bytes()
        frames = [json.loads(line) for line in original.splitlines()]
        # Independent oracle read straight from the stored STOP metadata.
        draws = [(row['name'], part['path'], part['mesh'], part['tier']) for row in frames
                 for part in row['parts'] if 'RidgeGlass' in part['materials']]
        self.assertEqual({(mesh, tier) for _, _, mesh, tier in draws}, {('hq_LOD1', 1)})
        self.assertEqual(len(draws), 2)

        repo = Discovery()
        repo.setUp()
        self.addCleanup(repo.doCleanups)
        glass, smoke = u.VALLEY+'RidgeGlass.mat', u.VALLEY+'RidgeGlassSmoke.mat'
        guids = {}
        for path in (glass, smoke):
            guids[path] = repo.put(path, path)[:32]
            repo.put(path+'.meta', 'guid: '+guids[path])
        prefab = u.KITS+'hq.prefab'

        def bind(levels, material):
            for stale in (repo.root/u.KITS).glob('hq_LOD*'):
                stale.unlink()
            repo.declare(hq=len(levels))
            links = []
            for level in levels:
                key = f'hq_LOD{level}'
                guid = repo.put(u.KITS+key+'.asset', key)[:32]
                repo.put(u.KITS+key+'.asset.meta', 'guid: '+guid)
                links.append('  m_Mesh: {fileID: 4300000, guid: '+guid+', type: 2}\n')
            if material:
                links.append('  m_Materials: [{fileID: 2100000, guid: '+guids[material]+', type: 2}]\n')
            repo.put(prefab+'.meta', 'guid: '+repo.put(prefab, ''.join(links))[:32])
            repo.convert('hq', [f'hq_LOD{level}' for level in levels], prefab)

        def run(source, stop_recording=recording):
            argv = ['uses.py', source, '--stop', str(folder), '--recording', str(stop_recording), '--full']
            output = StringIO()
            with patch.object(sys, 'argv', argv), patch.object(u, 'ROOT', repo.root), redirect_stdout(output):
                code = u.main()
            return code, json.loads(output.getvalue())

        bind([0, 1], glass)
        code, report = run(glass)
        self.assertEqual(code, 0)
        self.assertEqual(report['stop']['metadata'], hashlib.sha256(original).hexdigest())
        self.assertEqual(report['stop']['source'], hashlib.sha256(recording.read_bytes()).hexdigest())
        self.assertEqual(list(report['consumers']), ['hq'])
        native = report['consumers']['hq']['native']
        self.assertEqual(native['hq_LOD1.asset'], hashlib.sha256(b'hq_LOD1').hexdigest())
        comparison = report['comparison']
        self.assertEqual((comparison['matching_draws'], comparison['mapped_draws']), (len(draws), len(draws)))
        self.assertEqual((comparison['observed'], comparison['misses'], comparison['unobserved']), (['hq'], [], []))
        self.assertEqual(comparison['coverage'], 'observed draws covered')
        # The subset omits the live selectors, so the reader must not narrow the review.
        self.assertIn('unresolved runtime selection hq', report['unknown'])
        self.assertEqual(comparison['verification'], 'full assembly')

        # The comparison uses the rows the recheck verified, even if the file changes afterwards.
        changed = [dict(row, parts=[dict(part, materials=[]) for part in row['parts']]) for row in frames]
        recheck_capture = u.watch_stops.recheck_capture

        def recheck_then_change(*args):
            result = recheck_capture(*args)
            metadata.write_text(''.join(json.dumps(row)+'\n' for row in changed))
            return result

        with patch.object(u.watch_stops, 'recheck_capture', side_effect=recheck_then_change):
            code, report = run(glass)
        self.assertEqual((code, report['comparison']['mapped_draws']), (0, len(draws)))
        self.assertEqual(report['stop']['metadata'], hashlib.sha256(original).hexdigest())
        # Altered STOP metadata, a missing recording and another recording are refused.
        with self.assertRaisesRegex(ValueError, 'Previous result or metadata changed'):
            run(glass)
        metadata.write_bytes(original)
        moved = recording.with_name('moved.rcm')
        recording.rename(moved)
        with self.assertRaises(FileNotFoundError):
            run(glass)
        moved.rename(recording)
        other = recording.with_name('other.rcm')
        other.write_bytes(b'other recording')
        with self.assertRaises(ValueError):
            run(glass, other)
        self.assertEqual(run(glass)[0], 0)

        # Real nonmatching inputs: another material, an unbound kit and a missing tier.
        code, report = run(smoke)
        self.assertEqual(code, 1)
        self.assertEqual(report['consumers'], {})
        self.assertIn('unknown reach '+smoke, report['unknown'])
        self.assertEqual(report['comparison']['matching_draws'], 0)
        self.assertEqual(report['comparison']['coverage'], 'incomplete')
        bind([0, 1], smoke)
        code, report = run(smoke)
        self.assertEqual((code, report['comparison']['unobserved']), (1, ['hq']))
        code, report = run(glass)
        self.assertEqual((code, report['consumers']), (1, {}))
        self.assertEqual([(m['frame'], m['path'], m['mesh']) for m in report['comparison']['misses']],
                         [draw[:3] for draw in draws])
        bind([0], glass)
        code, report = run(glass)
        self.assertEqual(code, 1)
        self.assertNotIn('hq_LOD1.asset', report['consumers']['hq']['native'])
        self.assertEqual(report['comparison']['mapped_draws'], 0)
        self.assertEqual({m['mesh'] for m in report['comparison']['misses']}, {'hq_LOD1'})
        self.assertEqual(report['comparison']['verification'], 'full assembly')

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
        self.counts = {}
        self.declare(Wheel=1)
        self.master, self.companion = self.convert('Vehicle', ['Wheel_LOD0'], self.prefab)

    def put(self, name, content):
        path = self.root/name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(content)
        return hashlib.sha256(content.encode()).hexdigest()

    def declare(self, **counts):
        self.counts.update(counts)
        profiles = []
        for count in set(self.counts.values()):
            stops = [i/10 for i in reversed(range(count))]
            profiles.append(dict(id=f'p{count}', units='relative', thresholds=stops,
                                 rise=stops, fall=stops, motion=[min(i,2) for i in range(count)],
                                 shadow=0, reflection=count-1))
        kits = [dict(name=k,profile=f'p{n}') for k,n in self.counts.items()]
        self.put(u.lod.SOURCE, json.dumps(dict(version=1,maximum=8,profiles=profiles,kits=kits)))

    def convert(self, name, levels, prefab=None):
        directory = masters.BLENDER if name in u.FAMILIES else masters.MASTERS
        master = directory+name+'.blend'
        paths = [u.KITS+level+'.asset' for level in levels]
        if prefab:
            paths.extend([prefab] if isinstance(prefab,str) else prefab)
        pins = {path+ext:u.sha(self.root/(path+ext)) for path in paths for ext in ('','.meta')}
        obj = dict(version=1, name=name, blend_sha256=self.put(master,'mesh'), inputs=pins, levels=levels)
        companion = directory+name+'.json'
        self.put(companion,json.dumps(obj))
        return master, self.root/companion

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

    def test_porter_bag_is_retained_until_a_real_caller_returns(self):
        self.declare(QuayBag=1)
        mesh = u.KITS+'QuayBag_LOD0.asset'
        prefab = u.KITS+'QuayBag.prefab'
        link = '  m_Mesh: {fileID: 4300000, guid: '+'c'*32+', type: 2}'
        self.put(mesh,'--- !u!43 &4300000\n')
        self.put(mesh+'.meta','guid: '+'c'*32)
        self.put(prefab,link)
        self.put(prefab+'.meta','guid: '+'d'*32)
        self.convert('QuayBag',['QuayBag_LOD0'],prefab)
        self.data['masters']['QuayBag'] = dict(prefab=prefab, owner=prefab,
            meshes=[[mesh,'4300000']], users=['AA-Car'])
        self.seal()
        self.assertNotIn('QuayBag',self.discover()['consumers'])
        bag = self.discover('QuayBag')['consumers']['QuayBag']
        self.assertEqual(bag['historical_users'],['AA-Car'])
        self.assertTrue(bag['inactive'])
        self.assertTrue(bag['editable'].endswith('/QuayBag.blend'))
        self.put(self.reader,'Load("Vehicle"); Load("QuayBag")')
        self.assertEqual(self.discover()['consumers']['QuayBag']['readers'],[self.reader])
        self.put(self.reader,'Load("Vehicle")')
        original = (self.root/self.prefab).read_text()
        for guid in ('c','d'):
            self.put(self.prefab, original+'\n  m_Link: {guid: '+guid*32+'}')
            current = self.discover()
            self.assertNotIn('inactive',current['consumers']['QuayBag'])
            self.assertIn('unresolved runtime selection QuayBag',current['unknown'])

    def put_parts(self, parts):
        self.declare(**{part:1 for part in parts})
        for part in parts:
            key = part+'_LOD0'
            path = u.KITS+key+'.asset'
            prefab = u.KITS+part+'.prefab'
            guid = self.put(path,key)[:32]
            self.put(path+'.meta','guid: '+guid)
            link = '  m_Mesh: {fileID: 4300000, guid: '+guid+', type: 2}'
            self.put(prefab+'.meta','guid: '+self.put(prefab,link)[:32])
            self.convert(part,[key],prefab)

    def test_loading_slab_and_assay_abutment_are_distinct_runtime_draws(self):
        """A missing mesh assignment must reopen the affected RidgeWorks draw."""
        source = u.VALLEY+'RidgeWorks.mat'
        industry = 'Crossing/Assets/Client/RidgeIndustry.cs'
        script = (u.ROOT/industry).read_text()
        self.put(source,'works')
        self.put(industry,script)
        plan = u.plan(self.root,source)
        labels = ('Ridge | shared loading slab','Ridge | assay abutment')
        rows = [dict(frame=3,name='yard',parts=[
            dict(path=label,mesh=label,materials=['RidgeWorks'],draw=3) for label in labels])]
        self.assertFalse(u.compare(plan,rows)['misses'])
        for name in labels:
            self.assertEqual(plan['consumers'][name]['editable'],industry)
        self.assertEqual(plan['dependencies'][industry],u.sha(self.root/industry))
        binding, = re.findall(r'\b(\w+)\s*=\s*AssayBase\s*\(',script)
        broken,n = re.subn(r'\bsharedMesh\s*=\s*'+re.escape(binding)+r'\s*;',r'/* \g<0> */ sharedMesh = slab;',script)
        self.assertEqual(n,1)
        self.put(industry,broken)
        failed = u.plan(self.root,source)
        self.assertIn('unknown generated assay abutment',failed['unknown'])
        result = u.compare(failed,rows)
        self.assertEqual([part['mesh'] for part in result['misses']],[labels[1]])
        self.assertEqual(result['verification'],'full assembly')

    def test_counter_finish_overrides_clear_and_tracks_selection(self):
        """Check the runtime override without Unity. Revisit when RidgeGlass.Finish changes."""
        self.put_parts(['WestCounterGlass','EastShopGlass'])
        source = u.VALLEY+'RidgeGlassSmoke.mat'
        self.put(source,'smoke')
        selector = 'Crossing/Assets/Valley/RidgeGlass.cs'
        kit = 'Crossing/Assets/Valley/RidgeKit.cs'
        industry = 'Crossing/Assets/Client/RidgeIndustry.cs'
        west = 'Crossing/Assets/Valley/RidgeWest.cs'
        sources = {path:(u.ROOT/path).read_text() for path in (selector,kit,industry,west)}
        for path,text in sources.items():
            self.put(path,text)
        plan = u.plan(self.root,source)
        self.assertEqual(list(plan['consumers']),['WestCounterGlass'])
        self.assertEqual(set(plan['consumers']['WestCounterGlass']['readers']),set(sources)-{kit})
        for path in sources:
            self.assertNotIn(path+' selection changed',plan['unknown'])
        unseen = u.compare(plan,[])
        self.assertEqual(unseen['unobserved'],['WestCounterGlass'])
        self.assertEqual(unseen['verification'],'full assembly')
        finish = r'RidgeGlass\s*\.\s*Finish\s*\(\s*pane\s*\)\s*;'
        counter = r'RidgeGlass\s*\.\s*Counter\b'
        self.put(industry,re.sub(finish,'RidgeGlass . Finish( pane );',sources[industry]))
        self.assertNotIn(industry+' selection changed',u.plan(self.root,source)['unknown'])
        self.put(industry,sources[industry])
        self.check_selection(source,sources,[
            (industry,finish,''), (industry,finish,r'/* \g<0> */'),
            (industry,finish,r'if (rear) \g<0>'),
            (industry,r'bool rear\s*=\s*false','bool rear = true'),
            (industry,counter,'"EastShopGlass"'),
            (kit,r'root\.name\s*=\s*asset;','root.name = "Other";'),
            (west,counter,'RidgeGlass.EastCar'),
            (selector,r'panes\s*\.\s*name\s*==\s*Counter','panes.name != Counter')])

    def test_market_overrides_linked_clear_panes_before_dressing(self):
        """Static control for RidgeWorkyards.Market. Only the arcade changes the shared panes."""
        self.put_parts(['CourtArcadeGlass','EastShopGlass'])
        source = u.VALLEY+'RidgeGlassCourt.mat'
        self.put(source,'court')
        clear = u.VALLEY+'RidgeGlass.mat'
        glass = u.KITS+'EastShopGlass.prefab'
        market = u.VALLEY+'Assemblies/MarketRow.prefab'
        link = 'guid: '+self.put(clear,'clear')[:32]
        self.put(clear+'.meta',link)
        self.put(glass,(self.root/glass).read_text()+'\n  m_Materials: [{'+link+'}]')
        self.convert('EastShopGlass',['EastShopGlass_LOD0'],glass)
        row = '  m_SourcePrefab: {'+(self.root/(glass+'.meta')).read_text()+'}'
        self.put(market+'.meta','guid: '+self.put(market,row)[:32])
        selector = 'Crossing/Assets/Valley/RidgeGlass.cs'
        kit = 'Crossing/Assets/Valley/RidgeKit.cs'
        yard = 'Crossing/Assets/Valley/RidgeWorkyards.cs'
        sources = {path:(u.ROOT/path).read_text() for path in (selector,kit,yard)}
        for path,text in sources.items():
            self.put(path,text)
        plan = u.plan(self.root,source)
        self.assertEqual(list(plan['consumers']),['CourtArcadeGlass','EastShopGlass'])
        self.assertIn('EastShopGlass',u.plan(self.root,clear)['consumers'])
        for path in (*sources,market):
            self.assertNotIn(path+' selection changed',plan['unknown'])
            self.assertEqual(plan['dependencies'][path],u.sha(self.root/path))
        # Deliberately staged draw. Losing just the nested use must force full review.
        rows = [dict(frame=4,name='arcade',parts=[dict(draw=4,path='MarketRow/02 EastShopGlass',
                materials=['RidgeGlassCourt'],mesh='EastShopGlass_LOD0',tier=0)])]
        self.assertEqual(u.compare(plan,rows)['unobserved'],['CourtArcadeGlass'])
        self.assertFalse(u.compare(plan,rows)['misses'])
        del plan['consumers']['EastShopGlass']
        missed = u.compare(plan,rows)
        self.assertEqual(missed['verification'],'full assembly')
        self.assertEqual(missed['misses'][0]['path'],'MarketRow/02 EastShopGlass')
        place = r'RidgeGlass\s*\.\s*Place\s*\(\s*arcade\s*,\s*RidgeCourtPlan\.Skylight\s*\)\s*;'
        self.check_selection(source,{**sources,market:row},[
            (yard,r'(var row\s*=\s*RidgeKit\.PlaceMarketRow[^;]+;)\s*('+place+r')',r'\2 \1'),
            (yard,place,r'/* \g<0> */'),
            (selector,r'parent\.name\s*==\s*RidgeCourtPlan\.Arcade','parent.name != RidgeCourtPlan.Arcade'),
            (selector,r'part\.sharedMaterial\s*==\s*clear','part.sharedMaterial != clear'),
            (kit,'Valley/Assemblies/MarketRow','Valley/Assemblies/Other'),
            (market,'m_SourcePrefab: .*','m_SourcePrefab: {}')])

    def check_selection(self,source,sources,changes):
        # Matching historical draws cannot clear a changed runtime binding.
        for path,old,new in changes:
            with self.subTest(path=path,replacement=new):
                changed,count = re.subn(old,new,sources[path])
                self.assertEqual(count,1)
                self.put(path,changed)
                drift = u.plan(self.root,source)
                self.put(path,sources[path])
                self.assertIn(path+' selection changed',drift['unknown'])

    def test_battery_requires_its_own_selector(self):
        self.put_parts(['CutwaterGun'])
        source = u.KITS+'CutwaterGun.prefab'
        owner = 'Crossing/Assets/Client/RidgeBatteryDatum.cs'
        former = 'Crossing/Assets/Client/RidgeBuildingFit.cs'
        actual = (u.ROOT/owner).read_text()
        self.put(former,actual)
        self.assertIn(owner+' selection changed',u.plan(self.root,source)['unknown'])
        self.put(owner,actual)
        current = u.plan(self.root,source)
        self.assertNotIn(owner+' selection changed',current['unknown'])
        self.assertEqual(current['dependencies'][owner],u.sha(self.root/owner))
        self.put(owner,actual.replace('"SundogGun"', '/* "SundogGun" */ "Other"'))
        self.assertIn(owner+' selection changed',u.plan(self.root,source)['unknown'])

    def test_shared_instruments_without_private_history(self):
        """A Scout change must reach the moving rig and its real stationary users."""
        self.map.unlink()
        self.map.with_name('lock.json').unlink()
        city = {'CU-Scout','CU-Signal','CU-Tower'}
        expected = {'ScoutPaddleCU':city, 'ScoutMountCU':city, 'ScoutFanFS':{'FS-Scout','FS-Signal'}}
        self.put_parts([*expected,'QuayReel'])
        client = 'Crossing/Assets/Client/'
        rig,collector,roles = (client+name+'.cs' for name in ('RidgeScoutRig','RidgeCollectors','RidgeRoles'))
        scripts = [rig,collector,roles,client+'RidgeBuildingFit.cs',client+'RidgeBuildingWorks.cs',
                   client+'RidgeRigParts.cs',client+'RidgeWalkerFit.cs',client+'RidgeLod.cs',
                   'Crossing/Assets/Valley/ValleyScene.cs','Crossing/Assets/Valley/RidgeKit.cs']
        for path in scripts:
            self.put(path,(u.ROOT/path).read_text())
        for part,users in expected.items():
            with self.subTest(part=part):
                path = u.KITS+part+'_LOD0.asset'
                plan = u.plan(self.root,path)
                self.assertEqual(set(plan['consumers']),{part})
                item = plan['consumers'][part]
                self.assertEqual(set(item['users']),users)
                master = masters.MASTERS+part+'.blend'
                self.assertEqual(item['editable'],master)
                self.assertIsNone(item['generator'])
                self.assertEqual(set(u.plan(self.root,master)['consumers']),{part})
                self.assertEqual(set(self.discover(part)['consumers'][part]['users']),users)
                for script in scripts:
                    if script.endswith('RidgeBuildingWorks.cs') and part=='ScoutFanFS':
                        continue
                    if script.endswith('RidgeRigParts.cs') and part!='ScoutFanFS':
                        continue
                    self.assertIn(script,item['readers'])
                    self.assertEqual(plan['dependencies'][script],u.sha(self.root/script))
                    self.assertNotIn(script+' selection changed',plan['unknown'])
                self.assertTrue(any('Private Atlas unavailable' in s for s in plan['unknown']))
                original = (self.root/path).read_text()
                self.put(path,original+' changed')
                changed = u.plan(self.root,path)['consumers'][part]
                self.assertIsNone(changed['editable'])
                self.assertEqual(set(changed['users']),users)
                self.put(path,original)

        original = (self.root/roles).read_text()
        self.put(roles,original.replace('"ScoutPaddleCU"', ' /* mount */ "ScoutPaddleCU" '))
        self.assertEqual(set(u.plan(self.root,rig)['consumers']),set(expected))
        paddle = u.KITS+'ScoutPaddleCU.prefab'
        self.assertNotIn(roles+' selection changed',u.plan(self.root,paddle)['unknown'])
        self.put(roles,original.replace('"ScoutPaddleCU"', '/*"ScoutPaddleCU"*/ "Other"'))
        self.assertIn(roles+' selection changed',u.plan(self.root,paddle)['unknown'])
        self.assertNotIn(roles+' selection changed',u.plan(self.root,u.KITS+'ScoutFanFS.prefab')['unknown'])
        self.put(roles,original)
        before = u.plan(self.root,paddle)
        self.put(collector,(self.root/collector).read_text()+'\n// dependent collector revision')
        self.assertNotEqual(before['dependencies'][collector],u.plan(self.root,paddle)['dependencies'][collector])
        self.assertNotIn(collector,u.plan(self.root,u.KITS+'QuayReel.prefab')['dependencies'])

    def test_scout_historical_source_status_is_separate_from_live_inputs(self):
        part = 'ScoutPaddleCU'
        self.put_parts([part])
        prefab = u.KITS+part+'.prefab'
        old_author = u.KIT_TOOLS+'RidgeBodyGeometry.cs'
        pins = json.loads(self.manifest.read_text())
        pins[old_author] = self.put(old_author,'historical Scout author')
        self.data['releaseInputs']['sha256'] = self.put('inputs.json',json.dumps(pins))
        self.data['masters'][part] = dict(prefab=prefab,owner=old_author,
            meshes=[[u.KITS+part+'_LOD0.asset','4300000']],users=['CU-Scout'])
        self.seal()
        plan = u.plan(self.root,prefab)
        item = plan['consumers'][part]
        self.assertEqual(item['historical_owner'],old_author)
        self.assertEqual(item['historical_source'],'matches')
        self.assertEqual(item['editable'],masters.MASTERS+part+'.blend')
        self.assertIsNone(item['generator'])
        self.assertNotIn(old_author,plan['dependencies'])
        self.assertFalse(u.plan(self.root,old_author)['consumers'])

        self.put(old_author,'collector author')
        changed = u.plan(self.root,prefab)
        self.assertEqual(changed['consumers'][part]['historical_source'],'changed')
        self.assertEqual(changed['dependencies'],plan['dependencies'])
        (self.root/old_author).unlink()
        missing = u.plan(self.root,prefab)
        self.assertEqual(missing['consumers'][part]['historical_source'],'missing')
        self.assertEqual(missing['dependencies'],plan['dependencies'])

    def test_landing_and_shaft_are_field_dependencies_without_historical_links(self):
        parts = ['CampusShaft','CampusGlazing','BluewayRamp']
        self.put_parts(parts)
        for part in parts:
            found = self.discover(part)
            users = found['consumers'][part]['users']
            self.assertTrue({'CU-Base','CU-Tower','Lift-public'}.issubset(users))
            self.assertNotIn('FS-Base',users)
            self.assertIn('Crossing/Assets/Client/RidgeBuildingWorks.cs selection changed',found['unknown'])

    def test_game_rig_checked_independently_of_original_provenance(self):
        resource = 'Crossing/Assets/Resources/RidgeFilm/April.bytes'
        src = masters.BLENDER+'Leads/April'
        fields = {p:self.put(p,p) for p in (resource,resource+'.meta')}
        self.put(src+'.json', json.dumps(dict(version=1, name='April',
                 blend_sha256=self.put(src+'.blend','lead'), inputs=fields)))
        self.assertEqual(u.lead_source(self.root, resource)['editable'], src+'.blend')
        for path in (*fields,src+'.blend'):
            f = self.root/path
            before = f.read_text()
            self.put(path, 'changed')
            with self.assertRaisesRegex(ValueError, 'Stale game rig'):
                u.lead_source(self.root, resource)
            self.put(path, before)

    def test_design_assembly_and_kit_share_one_native_group(self):
        result = self.discover('aa-car')
        self.assertEqual(result['historical_player']['camera'], {'tick':3})
        self.assertEqual(result['originals']['AA-P01']['state'], 'matches')
        self.assertEqual(result['assembly'], 'unverified')
        self.assertEqual(result['lod_source'], u.lod.SOURCE)
        for key in ('AA-Car','Wheel-pair','Vehicle','Wheel'):
            with self.subTest(key=key):
                item = self.discover(key)['consumers']['Wheel']
                self.assertEqual(item['editable'], self.master)
                self.assertEqual(item['generator'], self.author)
                self.assertEqual(item['historical_owner'], self.author)
                self.assertEqual(item['historical_source'], 'matches')
                self.assertEqual(item['readers'], [self.reader])
                self.assertEqual(item['native_state']['Wheel_LOD0.asset'], 'matches')
                self.assertEqual(item['assembly'], 'Vehicle')
                self.assertEqual(item['source'], 'matches')
                self.assertEqual(item['lod']['count'],1)
                self.assertEqual(item['users'], ['AA-Car','Wheel-pair'])
        for path in (self.master,self.author,self.tier):
            plan = u.plan(self.root, path)
            self.assertEqual(list(plan['consumers']), ['Wheel'])
            self.assertEqual(plan['consumers']['Wheel']['editable'],self.master)
            self.assertEqual(plan['review'], 'full assembly required')
            self.assertEqual(plan['dependencies'][self.master],u.sha(self.root/self.master))
            self.assertIn(masters.MASTERS+'Vehicle.json',plan['dependencies'])
            self.assertEqual(plan['dependencies'][u.lod.SOURCE],u.sha(self.root/u.lod.SOURCE))
        self.assertFalse(components.search(asset='Unknown',root=self.root,discover=True))
        with self.assertRaisesRegex(ValueError,'unverified'):
            components.search(asset='AA-Car',root=self.root)

    def test_changed_source_missing_original_and_stale_camera(self):
        self.put(self.author,'edit')
        self.put('archive/test','different shot')
        (self.root/'original').unlink()
        result = self.discover()
        wheel = result['consumers']['Wheel']
        self.assertEqual(wheel['historical_source'], 'changed')
        self.assertEqual(wheel['source'], 'matches')
        self.assertEqual(wheel['editable'], self.master)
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
        self.assertTrue(any('ambiguous historical parents' in x for x in result['unknown']))

    def test_divergent_tower_candidate_cannot_replace_native_master(self):
        part = 'WatchTowerCU_Base'
        self.declare(WatchTowerCU_Base=3)
        path = u.KITS+part+'_LOD0.asset'
        for ext in ('','.meta'):
            (self.root/(self.tier+ext)).rename(self.root/(path+ext))
        self.data['masters']['Vehicle'].update(owner=self.prefab, meshes=[[path,'4300000']])
        author = u.KIT_TOOLS+u.AUTHORS['Tower']
        self.put(author, 'different shape')
        self.seal()
        result = self.discover()
        item = result['consumers'][part]
        self.assertIsNone(item['editable'])
        self.assertEqual(item['historical_owner'], self.prefab)
        self.assertEqual(item['candidate_only'], author)
        self.assertEqual(item['candidate_status'], 'divergent')
        self.assertNotIn('transfer_family',item)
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
        self.assertIsNone(u.plan(self.root,self.tier)['consumers']['Wheel']['editable'])

    def test_reject_changed_or_missing_input_including_each_metadata_file(self):
        for name in (self.master,self.tier,self.prefab,self.tier+'.meta',self.prefab+'.meta'):
            with self.subTest(input=name):
                path = self.root/name
                original = path.read_text()
                path.write_text(original+'\n# modified')
                item = self.discover()['consumers']['Wheel']
                self.assertIsNone(item['editable'])
                self.assertEqual(item['source'],'refused')
                self.assertIn('Stale Blender input '+name,item['refusal'])
                path.write_text(original)
        self.companion.unlink()
        item = self.discover()['consumers']['Wheel']
        self.assertIsNone(item['editable'])
        self.assertIn('Missing Blender companion',item['refusal'])

    def test_reviewed_example_discovery_keeps_historical_author_separate(self):
        row = dict(kit='Wheel', asset='AA-N01', editable=self.author, prefab=self.prefab)
        self.put(components.INDEX,json.dumps([row]))
        observed, = components.search(asset='AA-N01',root=self.root,discover=True)
        self.assertEqual(observed['editable'],self.master)
        self.assertEqual(observed['historical_owner'],self.author)
        self.assertEqual(observed['status'],'unverified')
        self.put(self.master, 'unregistered edit')
        observed, = components.search(asset='AA-N01',root=self.root,discover=True)
        self.assertIsNone(observed['editable'])
        self.assertIn('Stale Blender input',observed['refusal'])

    def test_reject_wrong_identity_foreign_extra_or_duplicate_claims(self):
        valid = json.loads(self.companion.read_text())
        for changes in [dict(version=True),dict(version=2),dict(name='Other'),dict(levels=[]),
                        dict(levels=['Wheel_LOD0']*2),dict(levels=['Other_LOD0']),
                        dict(inputs={self.tier:valid['inputs'][self.tier]}),
                        dict(inputs=valid['inputs'] | {'../external': '0'*64})]:
            with self.subTest(changes=changes):
                self.companion.write_text(json.dumps(valid | changes))
                item = self.discover()['consumers']['Wheel']
                self.assertIsNone(item['editable'])
                self.assertEqual(item['source'],'refused')
        self.companion.write_text(json.dumps(valid))
        self.put(masters.MASTERS+'Other.json', json.dumps(valid | dict(name='Other')))
        item = self.discover()['consumers']['Wheel']
        self.assertIsNone(item['editable'])
        self.assertIn('Ambiguous Blender claims',item['refusal'])

    def test_split_native_assembly_and_direct_walker_without_private_map(self):
        self.map.unlink()
        self.map.with_name('lock.json').unlink()
        prefab = u.KITS+'CampusBogie.prefab'
        self.declare(CampusArm=1, CampusTrack=1, WalkerCU=1)
        names = ['CampusArm_LOD0','CampusTrack_LOD0','WalkerCU_LOD0']
        for number,name in enumerate(names,1):
            self.put(u.KITS+name+'.asset','--- !u!43 &4300000\n')
            self.put(u.KITS+name+'.asset.meta',f'guid: {number:032x}')
        self.put(prefab+'.meta','guid: '+'e'*32)
        self.put(prefab,''.join(f'  m_Mesh: {{fileID: 4300000, guid: {i:032x}, type: 2}}\n' for i in (1,2)))
        bogie,_ = self.convert('CampusBogie',names[:2],prefab)
        walker,_ = self.convert('WalkerCU',names[2:])
        self.assertEqual(self.discover('WalkerCU')['consumers']['WalkerCU']['editable'],walker)
        report = self.discover('CampusBogie')
        self.assertEqual(report['shared_sources'][bogie], ['CampusArm','CampusTrack'])
        self.assertEqual(self.discover('CampusArm')['consumers']['CampusArm']['editable'],bogie)
        self.put(u.KITS+'CampusTrack_LOD0.asset','edited')
        bad = self.discover('CampusArm')['consumers']['CampusArm']
        self.assertIsNone(bad['editable'])
        self.assertIn('CampusTrack_LOD0.asset',bad['refusal'])

    def test_new_multipart_prefab_after_reference_lock(self):
        self.check_assembly('WatchCrownCU', ('Drive','Sill'), 'CU-Tower', 1)
        self.check_assembly('CommandGalleryCU', ('Rooms','Panes'), 'CU-Base', 4)
        self.check_assembly('WatchCrownFS', ('Arm','Vane'), 'FS-Tower', 7)

    def check_assembly(self, group, parts, role, start):
        keys = [group+'_'+part for part in parts]
        self.declare(**dict.fromkeys(keys,1))
        names = [key+'_LOD0' for key in keys]
        prefab = u.KITS+group+'.prefab'
        for i,name in enumerate(names,start):
            self.put(u.KITS+name+'.asset','--- !u!43 &4300000\n')
            self.put(u.KITS+name+'.asset.meta',f'guid: {i:032x}')
        self.put(prefab+'.meta',f'guid: {start+len(names):032x}')
        self.put(prefab,''.join(f'  m_Mesh: {{fileID: 4300000, guid: {i:032x}, type: 2}}\n'
                                for i in range(start,start+len(names))))
        master,_ = self.convert(group,names,prefab)
        result = self.discover(group)['consumers']
        self.assertEqual(set(result),set(keys))
        for row in result.values():
            self.assertIn(role,row['users'])
            self.assertEqual(row['editable'],master)
        self.put(u.KITS+names[1]+'.asset','changed')
        self.assertIsNone(self.discover(keys[0])['consumers'][keys[0]]['editable'])

    def test_sealed_tower_requires_both_groups_even_when_querying_one_part(self):
        self.map.unlink()
        self.map.with_name('lock.json').unlink()
        prefab = u.KITS+'WatchTowerCU.prefab'
        self.declare(WatchTowerCU_Base=4, WatchTowerCU_Turret=8)
        names = [f'WatchTowerCU_{part}_LOD{i}' for part,n in [('Base',4),('Turret',8)] for i in range(n)]
        self.put(u.KIT_TOOLS+u.AUTHORS['Tower'],'candidate')
        for number,name in enumerate(names,1):
            self.put(u.KITS+name+'.asset','--- !u!43 &4300000\n')
            self.put(u.KITS+name+'.asset.meta',f'guid: {number:032x}')
        self.put(prefab+'.meta','guid: '+'e'*32)
        self.put(prefab,''.join(f'  m_Mesh: {{fileID: 4300000, guid: {i:032x}, type: 2}}\n'
                                for i in range(1,len(names)+1)))
        master,_ = self.convert('WatchTowerCU',names,prefab)
        assembly = self.discover('WatchTowerCU')['consumers']
        r = assembly['WatchTowerCU_Base']
        self.assertEqual(r['editable'],master)
        self.assertEqual(r['lod']['profile'],'p4')
        self.assertEqual(r['lod']['motion'],[0,1,2,2])
        self.assertEqual(assembly['WatchTowerCU_Turret']['lod']['profile'],'p8')
        self.assertEqual(assembly['WatchTowerCU_Turret']['lod']['reflection'],7)
        self.assertEqual(r['candidate_status'],'divergent')
        self.assertEqual(r['transfer_family'],'WatchTowerCU')
        self.put(u.KITS+'WatchTowerCU_Turret_LOD7.asset','changed')
        self.assertIsNone(self.discover('WatchTowerCU_Base')['consumers']['WatchTowerCU_Base']['editable'])

    def test_inventory_must_match_shared_policy_even_with_valid_companion(self):
        self.declare(Wheel=4)
        rejected = self.discover()['consumers']['Wheel']
        self.assertIsNone(rejected['editable'])
        self.assertIn('Wrong LOD inventory',rejected['refusal'])
        self.assertEqual(rejected['native_state']['Wheel_LOD3.asset'],'missing')
        self.declare(Wheel=9)
        with self.assertRaisesRegex(ValueError,'LOD level count'):
            self.discover()

    def test_retained_family_companion_takes_precedence_without_repinning(self):
        for family, members in u.FAMILIES.items():
            with self.subTest(family=family):
                self.declare(**{member:4 for member in members})
                levels, prefabs = [], []
                for member in members:
                    links = []
                    for i in range(4):
                        key = f'{member}_LOD{i}'
                        levels.append(key)
                        guid = self.put(u.KITS+key+'.asset',key)[:32]
                        self.put(u.KITS+key+'.asset.meta','guid: '+guid)
                        links.append('  m_Mesh: {fileID: 4300000, guid: '+guid+', type: 2}')
                    if member not in masters.DIRECT:
                        path = u.KITS+member+'.prefab'
                        prefabs.append(path)
                        self.put(path+'.meta','guid: '+self.put(path,'\n'.join(links))[:32])
                master, companion = self.convert(family,levels,prefabs)
                obj = json.loads(companion.read_text())
                pins = json.loads(self.manifest.read_text()) | obj['inputs'] | {master:obj['blend_sha256']}
                self.data['releaseInputs']['sha256'] = self.put('inputs.json',json.dumps(pins))
                self.seal()
                original = self.manifest.read_bytes()
                companion.unlink()
                def lookup():
                    return self.discover(members[0])['consumers'][members[0]]
                self.assertEqual(lookup()['master_basis'],'retained')
                companion.write_text('{}')
                self.assertIsNone(lookup()['editable'])  # No fallback for a bad current companion.
                obj['blend_sha256'] = self.put(master,'portable revision')
                companion.write_text(json.dumps(obj))
                self.assertEqual(lookup()['master_basis'],masters.BLENDER+family+'.json')
                self.assertEqual(lookup()['editable'],master)
                self.assertEqual(lookup()['lod']['count'],4)
                metadata = u.KITS+levels[-1]+'.asset.meta'
                self.put(metadata,(self.root/metadata).read_text()+'\n# changed')
                self.assertIn('Stale Blender input '+metadata,lookup()['refusal'])
                self.assertEqual(self.manifest.read_bytes(),original)


if __name__=='__main__':
    unittest.main()
