"""Fabricated controls for the diagnostic sequence verifier. No player or recording is opened."""
import copy
import json
import struct
import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path

from PIL import Image, ImageDraw

import watch
import watch_stops as stops


class StopTests(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.out = Path(self.tmp.name)
        self.source = 'b'*64
        self.cursor = dict(tick=2, first=5, last=7, applied=6, inputs=1, sourceSha256=self.source, pov=0,
                           actors={'hq':dict(id=3, kind='Base', seat=0, x=4, y=8, heading=0)})
        self.shot = dict(name='west',action='seek',cursor=self.cursor,actor='hq',camera='subject',
                         pose=[0,0,0,10,45,0], isolate='*', guard=[0,0,100,100])
        self.spec = dict(version=1, shots=[self.shot], expected=['west','west-absent','west-restored'])

    def ready(self, spec=None):
        return stops.prepare(spec or self.spec, self.source)

    def test_cursor_and_pinned_count(self):
        self.assertEqual(self.ready()['shots'][0]['actor'],3)
        for edit in (dict(first=6),dict(applied=8),dict(inputs=0),dict(pov=True),dict(sourceSha256='a'*64),
                     dict(actors={})):
            with self.subTest(edit=edit), self.assertRaises(ValueError):
                self.ready(dict(self.spec,shots=[dict(self.shot,cursor=dict(self.cursor,**edit))]))
        for update in (dict(inspect=True),dict(camera='missing'),dict(pose=[0]*6),
                       dict(action='step'),dict(name='../../x'),dict(guard=[0,0,10,2000])):
            with self.subTest(update=update), self.assertRaises(ValueError):
                self.ready(dict(self.spec,shots=[dict(self.shot,**update)]))
        with self.assertRaises(ValueError):
            self.ready(dict(self.spec,expected=['west']))

    def test_staged_marker_requires_consistent_complete_receipts(self):
        self.assertNotIn('staged', self.ready())
        receipt = dict(cursor=self.cursor, Tick=2, Applied=6, fingerprint='f'*64,
                       original=dict(Staged=True))
        first = dict(self.shot, cursor=receipt)
        plan = dict(self.spec, shots=[first])
        self.assertIs(self.ready(plan)['staged'], True)
        for item in (dict(self.cursor, original=dict(Staged=True)),
                     dict(receipt, original=dict(Staged=1))):
            with self.assertRaisesRegex(ValueError, 'provenance'):
                self.ready(dict(self.spec, shots=[dict(first, cursor=item)]))
        second = dict(name='held', action='hold', cursor=self.cursor, camera='home')
        with self.assertRaisesRegex(ValueError, 'provenance'):
            self.ready(dict(plan, shots=[first, second], expected=[*plan['expected'],'held']))

    def test_privacy_groups(self):
        east = dict(name='east',action='switch',cursor=dict(self.cursor,pov=1,actors={}),camera='home')
        self.spec['shots'].append(east)
        self.spec['expected'].append('east')
        with self.assertRaisesRegex(ValueError,'privacy'):
            self.ready()
        self.spec['privacy'] = [['west','east']]
        self.ready()
        east['cursor'].update(tick=3)
        with self.assertRaises(ValueError):
            self.ready()

    def test_each_paired_position_has_its_own_group(self):
        shots = [dict(name=f'{label}{n}', action='seek' if seat == 0 else 'switch',
                      cursor=dict(self.cursor, pov=seat, tick=n), camera='home')
                 for n in (2, 3) for seat, label in enumerate(('west', 'east'))]
        plan = dict(version=1, shots=shots, expected=[s['name'] for s in shots],
                    privacy=[['west2', 'east2'], ['west3', 'east3']])
        self.ready(plan)
        plan['privacy'][1] = ['west3', 'east2']
        with self.assertRaisesRegex(ValueError, 'share an operation'):
            self.ready(plan)

    def test_replay_position_and_motion(self):
        shift = dict(name='move',action='step',cursor=dict(self.cursor,tick=3,first=7,applied=7,inputs=0),camera='home')
        self.spec['shots'].append(shift)
        self.spec['expected'].append('move')
        self.ready()
        for edit in (dict(tick=4),dict(pov=1),dict(last=9)):
            with self.assertRaises(ValueError):
                self.ready(dict(self.spec,shots=[self.shot,dict(shift,cursor=dict(shift['cursor'],**edit))]))

    def test_timeout_keeps_last_complete_state(self):
        state = dict(tick=2,applied=6,lastStep='west',pending='step-move',acknowledgement='seek-west')
        (self.out/'progress.jsonl').write_text(json.dumps(state)+'\n{"tick":')
        stops.failure(self.out, TimeoutError('deadline'))
        self.assertEqual(json.loads((self.out/'failure.json').read_text())['observed'],state)

    def test_tune_uses_current_rules(self):
        self.synthetic()
        item = dict(self.shot,cursor=dict(Tick=2,Applied=6,cursor=dict(self.cursor),fingerprint='f'*64,
                    original=dict(BoardCode='map',rate=30,rules='before'),
                    observations=dict(Paused=True,ConfigRevision=1)))
        plan = dict(self.spec,shots=[item])
        with self.assertRaisesRegex(stops.Inconclusive,'tuned rules'):
            self.ready(plan)
        item['cursor']['cursor']['rules']='rules'
        shot = self.ready(plan)['shots'][0]
        row = self.rows[0]
        stops.check_row(row,shot,item,row['plan'],self.source)
        with self.assertRaisesRegex(ValueError,'current rule'):
            stops.check_row(dict(row,rules='before'),shot,item,row['plan'],self.source)

    def test_conflicting_old_arguments(self):
        from contextlib import redirect_stderr
        import io
        for arg in (['--view','west'],['--stop','old','1'],['--inputs','0'],['--camera','overview']):
            with self.assertRaises(SystemExit), redirect_stderr(io.StringIO()):
                watch.parse_case(['--sequence','plan','--output','out','--replay','sample.rcm',*arg])

    def synthetic(self):
        plan = self.ready()
        request, payload = stops.canonical(self.spec), stops.canonical(plan)
        identity = dict(request=stops.sha(request),sequence=stops.sha(payload),source=self.source)
        (self.out/'request.json').write_bytes(request)
        (self.out/'sequence.json').write_bytes(payload)
        (self.out/'identity.json').write_bytes(stops.canonical(identity))
        (self.out/'progress.jsonl').write_text(json.dumps(dict(tick=2,applied=6,lastStep='west-restored',
                                                           pending='',acknowledgement='completed')))
        from math import cos, sin, radians
        p = radians(45)
        v = sin(p)
        kits = patch('Atlas.inspection.stop_geometry.KITS',self.out)
        kits.start()
        self.addCleanup(kits.stop)
        vertices = b''.join(struct.pack('<fff32x', x,y,y) for x,y in
                            [(-1,-1),(1,-1),(1,1),(-1,1)])
        mesh = dict(m_VertexCount=4,indexCount=6,baseVertex=0,topology=0,m_IndexFormat=0,
                    m_MeshCompression=0,_typelessdata=vertices.hex(),m_IndexBuffer='000001000200000002000300')
        (self.out/'hq_LOD1.asset').write_text(''.join(f'  {k}: {value}\n' for k,value in mesh.items()))
        zero = dict(x=0,y=0,z=0)
        self.rows = []
        for i,name in enumerate(self.spec['expected'],1):
            image=Image.new('RGB',stops.SIZE,'black')
            draw=ImageDraw.Draw(image)
            draw.rectangle([120,150,130,160],fill='white')
            if i != 2:
                draw.rectangle([700,420,740,480],fill='green')
            path=self.out/(name+'.png')
            image.save(path)
            row=dict(name=name,build='test',unity='test',gpu='test',quality='test',board='map',rules='rules',
                     plan=identity['sequence'],sourceSha256=self.source,frameSha256=stops.sha(path.read_bytes()),
                     pixelsSha256=stops.sha(image.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes()),
                     tick=2,first=5,applied=6,last=7,pov=0,held=True,paused=True,audience=False,rate=30,
                     seconds=2/30,actor=3,kind='Base',seat=0,x=4,y=8,heading=0,subject=zero,through=1,
                     serial=1,cue=[1,0,0,0],events=[1],contacts=[3],sight=[2],frame=i,readback=i,rendered=3,
                     settled=2,authority='f'*64,packet='a'*64,sky='daylight',sun=1,key=dict(zero,w=1),
                     channel=0,environment=0,camera='subject',centre=zero,distance=10,near=.1,far=100,fov=90,
                     eye=dict(x=0,y=10*v,z=-10*v),rotation=dict(x=sin(p/2),y=0,z=0,w=cos(p/2)),
                     projection=[.625,0,0,0,0,1,0,0,0,0,-1,-.2,0,0,-1,0],
                     worldToCamera=[1,0,0,0,0,v,v,0,0,v,-v,-10,0,0,0,1],
                     parts=[] if i==2 else [dict(path='base',mesh='hq_LOD1',draw=i,
                                                world=[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1],bounds=[-1]*3+[1]*3,
                                                group='hq',tier=1)])
            self.rows.append(row)
        return self.check()

    def check(self, rows=None):
        rows = self.rows if rows is None else rows
        (self.out/'frames.jsonl').write_text(''.join(json.dumps(r)+'\n' for r in rows))
        return stops.verify(self.out,self.source)

    def test_decode_visibility_and_recovery(self):
        result=self.synthetic()
        self.assertEqual(result['frames'],3)
        self.assertEqual(result['coverage']['west']['changed'],41*61)
        self.assertEqual(result['coverage']['west']['onMesh'],41*61)
        self.assertEqual(result['tiers']['west']['levels'],[('hq',1)])
        for change in (dict(tick=1),dict(applied=5),dict(frame=1,readback=1),dict(through=0),
                       dict(cue=[1,1,0,0]),dict(contacts=[]),dict(packet=''),dict(actor=25),
                       dict(seat=1),dict(pov=1),dict(rendered=2),dict(settled=0),dict(eye=dict(x=1,y=2,z=3)),
                       dict(sun=-1),dict(sky=''),dict(projection=[.625,0,.1,0,*self.rows[0]['projection'][4:]]),
                       dict(pixelsSha256='f'*64),dict(frameSha256='e'*64),dict(channel=12)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.check([self.rows[0],dict(self.rows[1],**change),self.rows[2]])
        with self.assertRaisesRegex(ValueError,'Missing'):
            self.check(self.rows[:-1])

    def test_displaced_mask_hidden_draw_and_failed_restore(self):
        self.synthetic()
        rows={r['name']:r for r in self.rows}
        for change in (dict(region=[120,100,20,20]),dict(guard=[680,405,80,100])):
            with self.assertRaises(stops.Inconclusive):
                stops.visibility(self.out,dict(self.shot,**change),rows)
        absent=(self.out/'west-absent.png')
        original=absent.read_bytes()
        absent.write_bytes((self.out/'west.png').read_bytes())
        with self.assertRaisesRegex(stops.Inconclusive,'invisible'):
            stops.visibility(self.out,self.shot,rows)
        failed=copy.deepcopy(rows)
        failed['west-restored']['pixelsSha256']=stops.sha(original)
        with self.assertRaisesRegex(ValueError,'pixelsSha256'):
            stops.visibility(self.out,self.shot,failed)

    def test_motion_needs_visible_transition(self):
        self.synthetic()
        shift = dict(name='move',action='step',cursor=dict(self.cursor,tick=3,first=7,applied=7,inputs=0),
                     camera='subject',actor='hq',pose=self.shot['pose'])
        self.spec['shots'].append(shift)
        self.spec['expected'].append('move')
        request, payload = stops.canonical(self.spec), stops.canonical(self.ready())
        (self.out/'request.json').write_bytes(request)
        (self.out/'sequence.json').write_bytes(payload)
        (self.out/'identity.json').write_bytes(stops.canonical(dict(
            request=stops.sha(request),sequence=stops.sha(payload),source=self.source)))
        (self.out/'progress.jsonl').write_text(json.dumps(dict(tick=3,applied=7,lastStep='move',
                                                           pending='',acknowledgement='completed')))
        (self.out/'move.png').write_bytes((self.out/'west.png').read_bytes())
        move = copy.deepcopy(self.rows[0])
        move.update(name='move',tick=3,applied=7,first=7,seconds=3/30,frame=4,readback=4,authority='e'*64)
        move['parts'][0]['draw']=4
        self.rows.append(move)
        for row in self.rows:
            row['plan']=stops.sha(payload)
        with self.assertRaisesRegex(stops.Inconclusive,'stale motion'):
            self.check()


if __name__ == '__main__':
    unittest.main()
