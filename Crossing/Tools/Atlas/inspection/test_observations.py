"""Failure controls for the observation validators. No player required."""
from pathlib import Path
import struct
import json
import tempfile
import unittest
from observations import motion, inspector_frames, natural_frames, trajectories


def sample():
    return dict(asset='A', name='first', view='front', frame=16, lastDraw=16,
                readback=16, renders=1, forced=-1,
                renderers=[dict(active=True, draw=16, path='body', group='frame',
                                tier=0, levels=2)])


class FrameTests(unittest.TestCase):
    def test_inactive_figure_still_fails_assembly(self):
        row=sample()
        part=dict(path='Harbor[0]/FreightRack[2]',mesh='FreightRack_LOD2',
                  materials=['RidgeWorks'],active=False,draw=-1)
        row['renderers'].append(part)
        self.assertFalse(inspector_frames([row])['problems'])
        for fault in [dict(path='Cabin/Lift passenger[2]/FreightWest(Clone)[0]/shirt'),
                      dict(mesh='Harbor_LOD2'), dict(materials=['FreightEast (Instance)'])]:
            row['renderers'][-1]=dict(part,**fault)
            self.assertIn('retired display figure',inspector_frames([row])['problems'][0])

    def test_frame(self):
        self.assertEqual(inspector_frames([sample()])['problems'], [])
        with self.assertRaises(ValueError):
            inspector_frames([sample(), sample()])
        for bad in [dict(renders=0),dict(lastDraw=15),dict(readback=17),dict(forced=1)]:
            self.assertTrue(inspector_frames([dict(sample(), **bad)])['problems'])

    def test_plan(self):
        cases=[sample(),dict(sample(),name='other')]
        self.assertIn([('A','other'),'missing planned capture'],inspector_frames([sample()],cases)['problems'])
        self.assertFalse(inspector_frames([sample()], cases[:1])['problems'])
        self.assertTrue(inspector_frames([dict(sample(),view='wrong')],cases[:1])['problems'])

    def test_renderer_witnesses(self):
        for field, bad in [('active',False),('draw',15),('draw',-1),('tier',3)]:
            row=sample()
            row['renderers'][0][field]=bad
            self.assertTrue(inspector_frames([row])['problems'])
        row=sample()
        row['forced']=2
        row['renderers'][0]['tier']=1
        row['renderers'].append(dict(path='occluded',active=True,draw=-1))
        report=inspector_frames([row])
        self.assertFalse(report['problems'])
        self.assertEqual(report['coverage'][0]['active_without_draw'],['occluded'])

    def test_all_stale(self):
        lines=[]
        for bank,side in enumerate(('FS','CU')):
            lines.append(f'ATLASHEAVY charge{bank}-atlas-lit id={bank+1} tick=2')
            for v in ('full','reverse','lane90','lane75','restored'):
                for d in (38,16,3,6):
                    frame=len(lines)
                    lines.append(f'NATURALHEAVY charge{bank}-{v}-{d} actor={bank+1} '
                                 f'tick=2 frame={frame} lastDraw={frame-1} mesh=Heavy{side}_LOD0 tier=-1')
        self.assertEqual(len(natural_frames(lines)['problems']),40)


class SubmissionTests(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.path=Path(temp.name)/'atlas-motion.jsonl'
        self.schedule=self.path.with_name('atlas-submissions.jsonl')
        planes=[1,0,0,1, -1,0,0,1, 0,1,0,1, 0,-1,0,1, 0,0,1,1, 0,0,-1,1]
        self.schedule.write_text(''.join(json.dumps(dict(frame=f,instances=ids,planes=planes))+'\n'
                                         for f,ids in [(1,[1,2]),(2,[]),(7,[1])]))
        pose=[1,0,0,0,0,1,0,0,0,0,1,0]
        child=dict(path='arm',bounds=[-.5]*3+[.5]*3,matrix=pose,outside=False)
        self.rows=[dict(frame=f,instance=i,kit='machine',matrix=pose,children=[child] if i==1 else [])
                   for f,i in [(1,1),(1,2),(7,1)]]

    def report(self):
        self.path.write_text(''.join(json.dumps(r)+'\n' for r in self.rows))
        return trajectories(self.path)

    def test_hidden_or_absent(self):
        result=self.report()
        self.assertFalse(result['problems'])
        self.assertEqual(result['hidden_hierarchies'],1)
        self.assertEqual(result['empty_submissions'],1)
        del self.rows[1]
        self.assertEqual(self.report()['problems'],[[(1,2),'missing active instance']])

    def test_stamps(self):
        self.rows.append(self.rows[-1])
        with self.assertRaises(ValueError):
            self.report()
        self.rows.reverse()
        self.rows.pop(0)
        with self.assertRaises(ValueError):
            self.report()

    def test_planes(self):
        part=self.rows[0]['children'][0]
        part['outside']=True
        self.assertTrue(self.report()['problems'])
        part['bounds']=[2,0,0,3,1,1]
        self.assertFalse(self.report()['problems'])
        part['bounds'][0]=1
        self.assertEqual(self.report()['near_plane_cases'],2)


class ContactTests(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.geometry=Path(temp.name)
        self.lines=[]
        vertices=[]
        for f,s in ((1,1),(1,-1),(-1,1),(-1,-1)):
            v=[0.]*22
            v[0],v[2],v[10],v[11],v[12]=s,f,4,f,s
            vertices.extend(v)
        for bank,side in enumerate(('FS','CU')):
            (self.geometry/f'Heavy{side}_LOD0.bin').write_bytes(
                struct.pack('<ii88f3H',4,3,*vertices,0,1,2))
            self.lines.append(f'ATLASHEAVY charge{bank}-atlas-lit id={bank+1} tick=2')
            for i in range(152):
                mode,index=('EVERYMARCH',i) if i<88 else ('EVERYFACE',i-88)
                count=i//20
                self.lines.append(f'{mode} charge{bank} sample={index} frame={i+200*bank} '
                                  f'xyz=({min(count,4)*.1},0,0) yaw={60*max(0,count-4)} travel=0 weight=0 id={bank+1} '
                                  f'plane=(0,0,0,{(-1)**count}) swaps={count} swing=(0,0,0,0)')

    def audit(self):
        return motion(self.lines,self.geometry,.00001)

    def test_frame_inventory(self):
        self.assertEqual(self.audit()['records'],304)
        self.assertEqual(self.audit()['problems'],[])
        self.lines[2]=self.lines[2].replace('frame=1 ','frame=0 ')
        with self.assertRaises(ValueError):
            self.audit()
        del self.lines[2]
        with self.assertRaises(ValueError):
            self.audit()

    def test_retained_support_slip(self):
        self.lines[3]=self.lines[3].replace('yaw=0','yaw=15')
        self.assertIn('FS/EVERYMARCH planted drift',self.audit()['problems'])

    def test_no_turn(self):
        self.lines=[s.replace('yaw=180 ', 'yaw=120 ') for s in self.lines]
        self.assertIn('CU/EVERYFACE incomplete stationary turn',self.audit()['problems'])

    def test_wrong_parity(self):
        self.lines[-1]=self.lines[-1].replace('swaps=7','swaps=8')
        with self.assertRaises(ValueError):
            self.audit()

    def test_repeated_support(self):
        self.lines[-1]=self.lines[-1].replace('swaps=7','swaps=9')
        self.assertIn('CU/EVERYFACE repeated transfers',self.audit()['problems'])


if __name__=='__main__':
    unittest.main()
