"""Tests run without a player. Use a real player to validate shader compilation and behavior."""
import json
from pathlib import Path
import tempfile
import unittest

from PIL import Image

from stage import WATCH_SHADERS, glass, patch, prepare_watch, walker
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
            with self.assertRaises(ValueError):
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
            with self.subTest(anchor=anchor), self.assertRaises(ValueError):
                fn(shaders[fn].replace(anchor, '0'))

    def test_policy_and_preset_guard(self):
        with tempfile.TemporaryDirectory() as root:
            here=Path(__file__).resolve().parent
            out=Path(root).resolve()/'instrument'
            with self.assertRaises(ValueError):
                prepare_watch(here.parents[2],out,embed=here/'benchmark.json')
            self.assertFalse(out.exists())
            prepare_watch(here.parents[2],out)
            code=(out/'Crossing/Assets/Client/AtlasInspection.cs').read_text()
            for kit in KITS:
                self.assertIn(json.dumps(kit),code)
            self.assertIn('const string Embedded = "";',code)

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
