import json
from pathlib import Path
import tempfile
import unittest

from PIL import Image
from atlas_regions import harness_config, run


class Appearance(unittest.TestCase):
    def setUp(self):
        scratch=tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root=Path(scratch.name)
        self.log=self.root/'atlas-frames.jsonl'
        self.config=dict(asset='A', coverage='gameplay',size=[12,10],
                         regions={'leg':dict(include=[[[0,0],[9,0],[9,9],[0,9]]],
                                             rgb_range=[[100,50,0],[255,100,30]],kind='brass')})
        self.rows=[]
        for level, label in enumerate(('auto','0','1')):
            name='play-'+label
            rgb=Image.new('RGB',(12,10))
            alpha=Image.new('L',rgb.size)
            rgb.save(self.root/'hidden.png')
            if level<2:
                rgb.paste((155,65,10),(4,0,6,10))
                alpha.paste(255,(4,0,6,10))
            rgb.save(self.root/(name+'.png'))
            alpha.save(self.root/(name+'-mask.png'))
            self.rows.append(dict(asset='A',name=name,view='bridge',forced=level-1,
                scope='kit',frame=4,lastDraw=4,readback=4,renders=1,
                camera=[1,2,3,0,0,0,1,45],image=name+'.png',absent='hidden.png'))

    def build(self):
        self.log.write_text(''.join(json.dumps(r)+'\n' for r in self.rows))
        return harness_config(self.config,self.log)

    def test_lost_support_and_transition(self):
        config=self.build()
        for k,frame in config['frames'].items():
            frame['silhouette']=k+'-mask.png'
        config.update(sequences=[dict(frames=list(config['frames']),alignment='stationary')],
            alerts=[dict(frame='play-1',region='leg',metric='color_coverage',min=.1),
                    dict(pair=['play-0','play-1'],region='leg',metric='silhouette.lost_pixels',max=8)])
        report=run(config,self.root)
        self.assertEqual(report['features']['leg'],'brass')
        self.assertEqual(report['frames']['play-1']['regions']['leg']['void_fraction'],1)
        self.assertEqual(report['frames']['play-0']['regions']['leg']['response_coverage'],.2)
        pair=report['comparisons'][-1]['regions']['leg']
        self.assertEqual(pair['response']['lost_pixels'],20)
        self.assertEqual(pair['silhouette']['iou'],0)
        self.assertEqual(pair['color']['lost_pixels'],20)
        self.assertEqual(report['sequences'][0]['regions']['leg']['largest_step_pair'],['play-0','play-1'])
        self.assertEqual(len(report['findings']),2)
        json.dumps(report,allow_nan=False)

    def test_static_human_occlusion_preserves_adjacent_support(self):
        config=self.build()
        for k,frame in config['frames'].items():
            frame['silhouette']=k+'-mask.png'
        config['static_humans']=[[[3,0],[4,0],[4,9],[3,9]]]
        report=run(config,self.root)
        self.assertEqual(report['frames']['play-0']['object_pixels'],10)
        self.assertEqual(report['comparisons'][-1]['regions']['leg']['color']['lost_pixels'],10)
        config['static_humans']=self.config['regions']['leg']['include']
        with self.assertRaisesRegex(ValueError,'empty material region'):
            run(config,self.root)
        self.rows[2]['renderers']=[dict(path='Cabin/HarborEast[3]',draw=-1)]
        with self.assertRaisesRegex(ValueError,'retired display figure'):
            self.build()

    def test_camera_and_level(self):
        self.rows[0]['camera'][-1]=30
        with self.assertRaises(ValueError):self.build()
        self.rows[0]['camera'][-1]=45
        self.rows[1]['forced']=1
        with self.assertRaises(ValueError):self.build()
        self.rows[1]['forced']=0
        self.rows.append(self.rows[0])
        with self.assertRaises(ValueError):self.build()

    def test_stale_sample(self):
        self.rows[0]['lastDraw']=3
        with self.assertRaisesRegex(ValueError,'frame association'):self.build()
        self.rows[0]['lastDraw']=4
        self.config['levels']=3
        with self.assertRaisesRegex(ValueError,'noncontiguous'):self.build()

    def test_coverage_registration(self):
        self.config['coverage']='fixed'
        with self.assertRaises(ValueError):self.build()
        self.config['coverage']='gameplay'
        self.config['size']=[24,20]
        with self.assertRaises(ValueError):self.build()

    def test_missing_masks(self):
        c=self.build()
        c['frames']['play-0']['silhouette']='play-0-mask.png'
        with self.assertRaises(ValueError):run(c,self.root)
        c=self.build()
        del c['frames']['play-0']['absent']
        with self.assertRaises(ValueError):run(c,self.root)

    def test_undefined_metric(self):
        c=self.build()
        c['alerts']=[dict(frame='play-0',region='leg',metric='color_coverage',min=1,max=0)]
        with self.assertRaises(ValueError):run(c,self.root)
        c['alerts']=[dict(frame='play-0',region='leg',metric='no_signal',min=1)]
        with self.assertRaises(KeyError):run(c,self.root)


if __name__=='__main__':
    unittest.main()
