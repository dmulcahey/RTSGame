"""Tests run without a player. Use a real player to validate shader compilation and behavior."""
import json
from pathlib import Path
import tempfile
import unittest

from PIL import Image

from stage import patch, stage
import hashlib
from verify import inspect, matches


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
            lines=[]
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


if __name__=='__main__':
    unittest.main()
