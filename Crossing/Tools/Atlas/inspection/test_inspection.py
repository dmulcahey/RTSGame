"""Tests run without a player. Use a real player to validate shader compilation and behavior."""
import json
from pathlib import Path
import tempfile
import unittest

from PIL import Image

from stage import WATCH_SHADERS, glass, patch, stage, walker
import hashlib
from verify import inspect, matches
from check_workers import check_view
from mesh_policy import KITS


class Inspection(unittest.TestCase):
    def test_preset_precision(self):
        self.assertTrue(matches([0.6000000238418579],[0.6]))
        self.assertFalse(matches([0.600001],[0.6]))
        self.assertFalse(matches([0.6,0.0],[0.6]))
        self.assertFalse(matches(True,1))

    def test_guard(self):
        for s in ['n', 'xx']:
            with self.assertRaises(AssertionError):
                patch(s,'x','y')

    def test_light_channels(self):
        # A covered walker and the reflected guide on the cobalt canopy exposed
        # false direct light and emission. Check the installed patches before
        # a player build. Revisit with the actual channels if the finishes change.
        assets = Path(__file__).resolve().parents[3] / 'Assets'
        shaders = {f: (assets / name).read_text() for name, f in WATCH_SHADERS.items()}
        sheet = glass(shaders[glass])
        distant = walker(shaders[walker])
        for term in ('atlasReturn = bounce *', 'guide + atlasReturn',
                     'atlasInternal = _LightGuide * atlasReturn * density',
                     'reflectionTerm=env*reflected*scale + atlasInternal*k;',
                     'opacity,lit-reflectionTerm-indirectTerm-glint*k'):
            self.assertTrue(term in sheet, term)
        for term in ('float3 atlasSky = ambient * RidgeSkyFill(i.world,n);',
                     'float3 tactical = f.paint * (atlasSky +',
                     'float3 atlasAmbient = f.paint * atlasSky;',
                     'tactical-atlasAmbient,atlasAmbient,0,1,0'):
            self.assertTrue(term in distant, term)
        for fn, anchor in [(glass,'guide += bounce *'), (glass,'_LightGuide * guide * density'),
                           (walker,'ambient * RidgeSkyFill(i.world,n)')]:
            with self.subTest(anchor=anchor), self.assertRaises(AssertionError):
                fn(shaders[fn].replace(anchor, '0'))

    def test_embed_refresh(self):
        with tempfile.TemporaryDirectory(dir='/private/tmp') as root:
            folder=Path(root)
            dest=folder/'Crossing'
            f=dest/'Assets/Client/AtlasInspection.cs'
            f.parent.mkdir(parents=True)
            f.write_text('first revision')
            r=folder/'AtlasInspection'
            r.mkdir()
            (r/'staged.json').write_text(json.dumps({str(f.relative_to(dest)):hashlib.sha256(f.read_bytes()).hexdigest()}))
            stage(dest,Path(__file__).with_name('benchmark.json'),refresh=True)
            self.assertIn('guideTest',f.read_text())
            for kit in KITS:
                self.assertIn(json.dumps(kit),f.read_text())
            f.write_text('unrelated change')
            with self.assertRaises(AssertionError):stage(dest,refresh=True)
            self.assertEqual(f.read_text(),'unrelated change')

    def test_presets(self):
        for name in ['market','heavy','benchmark']:
            plan=json.loads(Path(__file__).with_name(name+'.json').read_text())
            regions=json.loads(Path(__file__).with_name(name+'-regions.json').read_text())
            views=regions['regions']
            self.assertEqual(set(views),{case['view'] for case in plan['cases']})
            for view in views:
                labels=[case['name'] for case in plan['cases'] if case['view']==view]
                self.assertEqual(len(labels),len(set(labels)))
                self.assertEqual(labels[0],'baseline')
                self.assertEqual(labels[-1],'final')

    def test_local_change_and_restore(self):
        with tempfile.TemporaryDirectory() as root:
            folder=Path(root)
            names=['baseline','changed','restored']
            plan=dict(cases=[dict(view='crop',name=n) for n in names])
            regions=dict(regions=dict(crop=dict(glass=[[1,1],[4,1],[4,4],[1,4]])),
                         checks=dict(crop=dict(glass=[dict(case='changed',restore='restored')])))
            lines=['ATLASFIGURES crop renderers=15 retired=0']
            for i,name in enumerate(names):
                label='crop-inspect-'+name
                Image.new('RGB',(8,8),'red' if i==1 else 'gray').save(folder/(label+'.jpg'))
                lines.append(f'ATLASINSPECT {label} frame={10+4*i} eye=(1,1,1) sun=0')
            log=folder/'metal.log'
            log.write_text('\n'.join(lines))
            self.assertFalse(inspect(folder,plan,regions)['failed_ordering'])
            Image.new('RGB',(8,8),'red').save(folder/'crop-inspect-restored.jpg')
            self.assertTrue(inspect(folder,plan,regions)['failed_ordering'])
            log.write_text(log.read_text().replace('frame=18','frame=15'))
            with self.assertRaises(ValueError):inspect(folder,plan,regions)

    def test_market_needs_equipment_without_display_people(self):
        view = 'ward0_0-plate'
        valid = f'ATLASFIGURES {view} renderers=15 retired=0'
        check_view(valid, view)
        for bad in ('', valid+'\n'+valid, valid.replace('retired=0','retired=1'),
                    valid.replace('renderers=15','renderers=0'),
                    f'ATLASWORKERS {view} neutral renderers=2 materials=HarborEast,FreightEast'):
            with self.assertRaisesRegex(ValueError, 'inventory'):
                check_view(bad, view)


if __name__=='__main__':
    unittest.main()
