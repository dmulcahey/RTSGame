"""Tests run without a player. Use a real player to validate shader compilation and behavior."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

import numpy as np
from PIL import Image

from stage import WATCH_SHADERS, glass, patch, prepare_watch, walker
from verify import matches
from check_workers import check_view
from mesh_policy import KITS

VERIFY = Path(__file__).with_name('verify.py')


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
        # Tracked synthetic reader input in the AtlasInspection.cs line format, run
        # through the standalone CLI. It is not a capture and proves no rendering.
        names=['baseline','changed','restored']
        # Plan cases in the tracked preset shape (market.json).
        plan=dict(cases=[dict(view='crop',name=n,channel='final',sun=[],camera=[],material='',
                              property='',texture='') for n in names])
        regions=dict(regions=dict(crop=dict(glass=[[1,1],[4,1],[4,4],[1,4]])),
                     checks=dict(crop=dict(glass=[dict(case='changed',restore='restored')])))
        figures='ATLASFIGURES crop renderers=15 retired=0'
        def record(i,label,case=None,**changes):
            # JsonUtility.ToJson(Case): declaration order, defaults filled, compact.
            fields=dict(view='crop',name=label,channel='final',material='',property='',texture='',
                        value=0.0,sun=[],camera=[],environment=0)|changes
            case=case or json.dumps(fields,separators=(',',':'))
            return (f'ATLASINSPECT crop-inspect-{label} frame={10+4*i} eye=(1.00000, 2.00000, 3.00000) '
                    'rotation=(0.000000, 0.000000, 0.000000, 1.000000) fov=60 '
                    f'sun=(0.000000, 0.707107, 0.000000, 0.707107) case={case}')
        lines=[figures]+[record(i,n) for i,n in enumerate(names)]
        with tempfile.TemporaryDirectory() as root:
            folder=Path(root).resolve(strict=True)
            # Non-canonical layout: a digest of re-serialized input would differ.
            written={'plan':json.dumps(plan,indent=3).encode(),'regions':json.dumps(regions,indent=1).encode()}
            files={key:folder/(key+'.json') for key in written}
            for key,raw in written.items():files[key].write_bytes(raw)
            log=folder/'metal.log'
            def run(text):
                log.write_text(text)
                return subprocess.run([sys.executable,'-B',str(VERIFY),str(folder),str(files['plan']),
                                       str(files['regions'])],capture_output=True,text=True,timeout=60)
            for i,name in enumerate(names):
                Image.new('RGB',(8,8),'red' if i==1 else 'gray').save(folder/f'crop-inspect-{name}.jpg')
            # Independent oracle: decoded uniform captures over the inclusive 4x4 polygon.
            pixels={}
            for name in names:
                decoded=np.asarray(Image.open(folder/f'crop-inspect-{name}.jpg').convert('RGB'))
                self.assertTrue((decoded==decoded[0,0]).all(),name)
                pixels[name]=decoded[0,0].astype(float)
            changed=abs(pixels['changed']-pixels['baseline']).mean()
            self.assertGreater(changed,0)

            valid=run('\n'.join(lines))
            self.assertEqual(valid.returncode,0,valid.stderr)
            result=json.loads(valid.stdout)
            for key,raw in written.items():
                self.assertEqual(result[key+'_sha256'],hashlib.sha256(raw).hexdigest())
            self.assertEqual(result['failed_ordering'],[])
            row=result['captures']['crop']
            self.assertEqual((list(row['cases']),row['frame']),(names,18))
            self.assertTrue(row['pose'].startswith('eye=(1.00000, 2.00000, 3.00000) rotation='))
            for name,expected in zip(names,(0.0,changed,0.0)):
                scores=row['cases'][name]['glass']
                self.assertEqual(scores['pixels'],16)
                self.assertAlmostEqual(scores['change'],expected,places=9)
            # Equivalent control: untagged engine lines and tag order leave the result unchanged.
            control=run('\n'.join(['Initialize engine version']+lines[::-1]+['ATLASFIGURESX other','']))
            self.assertEqual((control.returncode,control.stdout),(0,valid.stdout),control.stderr)

            restored=lines[-1]
            stalled=restored.replace('frame=18','frame=15')
            unrequested='Missing or unrequested captures'
            rejected={
                'missing record':(lines[:-1],unrequested),
                'duplicate record':(lines+[restored],'Duplicate crop-inspect-restored'),
                'unplanned record':(lines+[record(3,'extra')],unrequested),
                # Rejected before per-view ordering is reached, wherever it sits.
                'unplanned record first':([record(3,'extra')]+lines[:-1]+[stalled],unrequested),
                'record without case':(lines[:-1]+[restored.split(' case=')[0]],'Malformed'),
                'truncated unplanned':(['ATLASINSPECT crop-inspect-extra frame=30']+lines,'Malformed'),
                'swapped identity':(lines[:-1]+[record(2,'restored',name='changed')],
                                    'Preset discrepancy crop-inspect-restored name'),
                'changed channel':(lines[:-1]+[record(2,'restored',channel='base')],
                                   'Preset discrepancy crop-inspect-restored channel'),
                'duplicate case field':(lines[:-1]+[restored[:-1]+',"name":"changed"}'],'duplicate key name'),
                'bad case json':(lines[:-1]+[record(2,'restored','{"view":"crop",}')],'JSONDecodeError'),
                'duplicate inventory':([figures]+lines,'duplicate'),
                'malformed extra inventory':(lines+[figures.replace('retired=0','retired=1x')],
                                             'Unrequested or malformed renderer inventory'),
                'unrequested inventory':([figures.replace('crop','other')]+lines,
                                         'Unrequested or malformed renderer inventory'),
                'contaminated inventory':([figures.replace('retired=0','retired=1')]+lines[1:],'contaminated'),
                'missing inventory':(lines[1:],'missing'),
                'stalled progression':(lines[:-1]+[stalled],'progression'),
            }
            for name,(text,message) in rejected.items():
                with self.subTest(name):
                    bad=run('\n'.join(text))
                    self.assertNotEqual(bad.returncode,0)
                    self.assertEqual(bad.stdout,'')
                    self.assertIn(message,bad.stderr)
            # A permissive reader keeps the last duplicate, which here is the valid value.
            duplicated={'plan':b'{"cases":[],'+written['plan'][1:],
                        'regions':b'{"checks":{},'+written['regions'][1:]}
            for key,raw in duplicated.items():
                with self.subTest('duplicate '+key):
                    files[key].write_bytes(raw)
                    bad=run('\n'.join(lines))
                    files[key].write_bytes(written[key])
                    self.assertNotEqual(bad.returncode,0)
                    self.assertEqual(bad.stdout,'')
                    self.assertIn('duplicate key '+('cases' if key=='plan' else 'checks'),bad.stderr)
            self.assertEqual(run('\n'.join(lines)).stdout,valid.stdout)
            Image.new('RGB',(8,8),'red').save(folder/'crop-inspect-restored.jpg')
            failed=run('\n'.join(lines))
            self.assertEqual(failed.returncode,1)
            self.assertIn('did not differ more than their restoration',failed.stderr)
            failure,=json.loads(failed.stdout)['failed_ordering']
            self.assertEqual(failure[:3],['crop','glass',dict(case='changed',restore='restored')])
            self.assertAlmostEqual(failure[3],changed,places=9)
            self.assertAlmostEqual(failure[4],changed,places=9)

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
