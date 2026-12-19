"""Pure Python checks. Stage and ray tests run separately under Blender."""
import json
from pathlib import Path
import tempfile
import unittest
import numpy as np
from PIL import Image
from atlas_components import cut,validate
from atlas_component_report import edge_pixel,check_previous,component


class Components(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.out = Path(directory.name)
        self.s = dict(crop=[1,2,6,7],prefixes=['ring'],section=['z',0],
                      outline=[[2,3],[4,3],[4,5],[2,5]],
                      landmarks={'foot':dict(feature='bottom',pixel=[3,5],at=3)})
        self.cfg = dict(asset='ring',sha256='a',lod=1,size=[8,8],components={'test':self.s})

    def test_cut(self):
        triangle = [(1,0,0),(0,1,0),(0,-1,2)]
        self.assertEqual(cut(triangle,2,1),[(0,0,1),(.5,-.5,1)])
        self.assertEqual(cut(triangle,2,0),[(0,1,0),(1,0,0)])
        self.assertIsNone(cut(triangle,2,2))
        self.assertIsNone(cut(triangle,2,3))

    def test_edge(self):
        mask = np.eye(5,dtype=bool)
        mask[3,1] = True
        self.assertEqual(edge_pixel(mask,self.s['crop'],'bottom',2),[2.,5])
        self.assertEqual(edge_pixel(mask,self.s['crop'],'left',5),[2,5.])
        self.assertIsNone(edge_pixel(mask,self.s['crop'],'top',6))

    def test_invalid(self):
        validate(self.cfg['components'],self.cfg['size'])
        with self.assertRaises(ValueError):
            validate({'../':self.s},self.cfg['size'])
        with self.assertRaises(ValueError):
            validate({'ok':dict(self.s,crop=[-1,2,6,7])},self.cfg['size'])

    def test_camera(self):
        c = dict(eye=[1,2,3],target=[0,0,0],lens=40,shift=[0,0])
        (self.out/'config.json').write_text(json.dumps(self.cfg))
        (self.out/'camera.json').write_text(json.dumps(c))
        check_previous(self.cfg,dict(c,actual_anchor_rms_px=2),self.out)
        check_previous(dict(self.cfg,size=(8,8)),c,self.out)
        with self.assertRaisesRegex(ValueError, 'static human'):
            check_previous(dict(self.cfg,static_humans=[[[0,0],[1,1],[0,1]]]), c,self.out)
        for key in c:
            with self.assertRaises(ValueError):
                check_previous(self.cfg,dict(c,**{key:123}),self.out)
        for key in ('asset','sha256','lod','size'):
            with self.assertRaises(ValueError):
                check_previous(dict(self.cfg,**{key:[8,9] if key=='size' else 123}),c,self.out)

    def test_local_difference(self):
        path = self.out/'components/test'
        path.mkdir(parents=True)
        mask = np.zeros((5,5),np.uint8)
        mask[1:3,1:4] = 1
        mask[0,0] = 1
        mask.tofile(path/'owners.raw')
        (path/'evaluated.json').write_text(json.dumps(dict(landmarks={},section=[
            [1,[0,1,0],[2,1,0]],[2,[0,1,0],[0,4,0]]])))
        for name in ['original','clay','finish']:
            Image.new('RGBA',(8,8),'white').save(self.out/(name+'.png'))
        info = component(self.out,self.cfg,'test',self.s,self.out)
        self.assertEqual(info['pixels'],dict(extra=1,missing=3,shared=6))
        self.assertEqual(info['offsets']['foot']['dy'],-1)
        self.assertEqual(info['section_bounds_m'],[[0,1],[2,1]])
        self.assertEqual(len(list(path.glob('*.png'))),10)
        self.cfg['exclude'] = [[[1,2],[5,2],[5,3],[1,3]]]
        self.assertEqual(component(self.out,self.cfg,'test',self.s,None)['pixels']['extra'],0)
        self.cfg['static_humans'] = self.cfg.pop('exclude')
        self.assertEqual(component(self.out,self.cfg,'test',self.s,None)['pixels'],
                         dict(extra=0,missing=3,shared=3))
