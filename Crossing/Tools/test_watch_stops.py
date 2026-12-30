"""Fabricated controls for the diagnostic sequence verifier. No player or recording is opened."""
import copy
from contextlib import redirect_stdout
import io
import json
import os
import shutil
import struct
import tempfile
import unittest
from unittest.mock import patch
from pathlib import Path

from PIL import Image, ImageDraw

import watch
import watch_experiment
import watch_stops as stops
import workspace
import compare_measurements as pairs
from test_feature_evidence import BATCH
from test_watch import NATIVE, attached_sequence, scene_log
from test_watch_experiment import ROUTED_PLANTS


SURVEY = dict(BoardCode='88888888', SurveyStamp='0123456789ABCDEF')
OTHER_STAMP = '0123456689ABCDEE'  # Same label with different generated geometry.


RUNTIME = ("GfxDevice: creating device client; kGfxThreadingModeClientWorkerNativeJobs\n"
           "Watch runtime backend=Mono device=Metal graphics=NativeGraphicsJobs workers=3\n" + BATCH + ROUTED_PLANTS)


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

    def policy(self):
        return {name:stops.sha((stops.INSPECTION.parent/name).read_bytes())
                for name in ('mesh_policy.py','retired-figures.json')}

    def test_private_follow_deltas_and_loss(self):
        # Plans catch a missing seat, discontinuous acquisition or a hidden
        # target before launch. Only the player has authoritative visibility.
        enter = dict(name='command', camera='follow', actor='hq', cursor=self.cursor, action='seek')
        move = dict(enter, name='below', action='hold', navigate=[22,-26,20], under=True)
        tick = dict(self.cursor, tick=3, first=7, last=7, applied=7, inputs=0, actors={})
        lost = dict(name='loss', camera='lost', cursor=tick, action='step')
        def plan(*shots):
            return self.ready(dict(version=1, shots=shots, expected=[s['name'] for s in shots]))
        a,b,c = plan(enter,move,lost)['shots']
        self.assertEqual((b['navigate'],c['lost']), ([22,-26,20],a['actor']))
        for changes in (dict(under=True),dict(navigate=[1,0,0]),dict(cursor=dict(self.cursor,pov=-1))):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                plan(dict(enter,**changes))
        for controls in ([0,0,181],[1,2],[True,0,0],[float('nan'),0,0]):
            with self.assertRaisesRegex(ValueError, 'Follow controls'):
                plan(enter,dict(move,navigate=controls))
        for invalid in (dict(enter,camera='home'),dict(enter,camera='focus')):
            with self.assertRaisesRegex(ValueError, 'changed subject'):
                plan(invalid,move)
        with self.assertRaisesRegex(ValueError,'loss requires'):
            plan(enter,dict(lost,action='seek'))
        with self.assertRaisesRegex(ValueError,'callback-free'):
            self.ready(dict(version=1,shots=[enter],expected=['command'],draws=True))

    def test_follow_rejects_retained_fade_and_stale_pick(self):
        self.synthetic()
        check = lambda r,s: stops.check_camera(r,s,stops.SIZE)
        window = dict(x=0,y=0,z=10,w=.13)
        shot = dict(camera='follow', actor=3, under=True)
        row = dict(self.rows[0], camera='follow', focus=3, picked=3, aperture=window,
                   roof='Continuous', eyeRoof='Patchy', eyeHeightMm=1400, canopyHeightMm=7000)
        check(row,shot)
        for bad in (dict(eyeHeightMm=7000), dict(roof='Open'), dict(eyeRoof='Open'),
                    dict(focus=0), dict(picked=4), dict(aperture=dict(window,w=.9))):
            with self.assertRaises(ValueError):
                check(dict(row,**bad),shot)
        hidden = dict(camera='lost',lost=3)
        after = dict(row,camera='lost',picked=-1,focus=0,contacts=[],aperture=dict.fromkeys(window,0))
        check(after,hidden)
        for bad in (dict(contacts=[3]),dict(focus=3),dict(picked=3),dict(aperture=window)):
            with self.assertRaises(ValueError):
                check(dict(after,**bad),hidden)

    def test_actor_identity_does_not_attach_draw_callbacks(self):
        # A callback can exclude the renderer from the resident drawer and
        # change later shots. Keep this cheap contract check at plan creation
        # and readback. Revisit if the engine offers passive draw observations.
        named = {k:v for k,v in self.shot.items() if k not in ('isolate','guard')}
        spec = dict(version=1, shots=[named], expected=['west'])
        self.assertFalse(self.ready(spec)['draws'])
        self.assertTrue(self.ready(dict(spec, draws=True))['draws'])
        self.assertTrue(stops.prepare(spec, self.source, lod=True)['draws'])
        self.assertTrue(self.ready()['draws'])
        for v in (None, 0, 'false'):
            with self.assertRaisesRegex(ValueError, 'boolean draws'):
                self.ready(dict(spec, draws=v))
        with self.assertRaisesRegex(ValueError, 'require draw witnesses'):
            self.ready(dict(self.spec, draws=False))
        with self.assertRaisesRegex(ValueError, 'require draw witnesses'):
            stops.prepare(dict(spec, draws=False), self.source, lod=True)
        clean = dict(name='first', actor=3, parts=[], drawTargets=-1, drawCallbacks=0)
        later = dict(clean, name='later', actor=0)
        self.assertEqual(stops.draw_witnesses([clean,later], False)['status'], 'unrequested')
        contaminated = dict(later, drawCallbacks=1)
        for row in (contaminated, dict(later, parts=[{}]), dict(later, drawTargets=1)):
            with self.assertRaisesRegex(ValueError, 'unexpected draw witness'):
                stops.draw_witnesses([clean,row], False)
        armed = dict(clean, drawTargets=1, drawCallbacks=1, parts=[{}])
        self.assertEqual(stops.draw_witnesses([armed,dict(contaminated,drawTargets=0)], True)['status'],
                         'instrumented')
        unbound = dict(clean, drawTargets=0)
        self.assertEqual(stops.draw_witnesses([unbound], True)['status'], 'unavailable')
        for bad in (unbound, dict(armed, drawCallbacks=3), dict(armed, actor=0)):
            with self.assertRaisesRegex(ValueError, 'inconsistent draw witness'):
                stops.draw_witnesses([armed,bad], True)
        with self.assertRaisesRegex(ValueError, 'missing draw witness'):
            stops.draw_witnesses([dict(clean, drawCallbacks=False)], False)

    def test_il2cpp_requires_one_complete_watch_backend(self):
        native = self.out/'Frameworks/GameAssembly.dylib'
        metadata = self.out/'Resources/Data/il2cpp_data/Metadata/global-metadata.dat'
        native.parent.mkdir(parents=True)
        metadata.parent.mkdir(parents=True)
        native.write_bytes(b'arm64')
        payload = b'\xaf\x1b\xb1\xfaReplaySequence CheckStopAudiences WatchMetal ScaleSession StopFingerprint Assembly-CSharp Crossing.Core Crossing.Link Crossing.PlantCommands'
        for invalid in (None, payload[4:], payload.replace(b'CheckStopAudiences', b''),
                        payload.replace(b'Crossing.PlantCommands', b''),
                        payload.replace(b'WatchMetal', b''), payload.replace(b'ScaleSession', b''),
                        payload.replace(b'StopFingerprint', b''), payload.replace(b'ReplaySequence', b'')):
            if invalid is not None:
                metadata.write_bytes(invalid)
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                stops.backend_inputs(self.out)
        metadata.write_bytes(payload)
        self.assertEqual(stops.backend_inputs(self.out), [native, metadata])
        native.write_bytes(b'')
        with self.assertRaises(ValueError):
            stops.backend_inputs(self.out)
        native.write_bytes(b'arm64')
        other = self.out/'Resources/Data/Managed/Crossing.Core.dll'
        other.parent.mkdir(parents=True)
        other.write_bytes(b'StopFingerprint')
        with self.assertRaisesRegex(ValueError, 'Ambiguous'):
            stops.backend_inputs(self.out)

    def test_mono_binds_the_compiled_plant_commands_assembly(self):
        folder = self.out/'Resources/Data/Managed'
        folder.mkdir(parents=True)
        paths = [folder/name for name in ('Assembly-CSharp.dll','Crossing.Core.dll','Crossing.Link.dll',
                                          'Crossing.PlantCommands.dll')]
        for path in paths[:3]:
            path.write_bytes(b'ReplaySequence CheckStopAudiences WatchMetal ScaleSession StopFingerprint')
        with self.assertRaises(ValueError):
            stops.backend_inputs(self.out)
        paths[3].write_bytes(b'unrelated native assembly')
        with self.assertRaises(ValueError):
            stops.backend_inputs(self.out)
        paths[3].write_bytes(b'PlantCommands')
        self.assertEqual(stops.backend_inputs(self.out), paths)
        client = paths[0].read_bytes()
        for marker in (b'WatchMetal', b'ScaleSession'):
            paths[0].write_bytes(client.replace(marker, b''))
            with self.subTest(missing=marker), self.assertRaisesRegex(ValueError, 'Watch overlay'):
                stops.backend_inputs(self.out)

    def test_watch_overlay_requires_every_staged_source(self):
        from Atlas.inspection.stage import watch_paths
        expected = dict.fromkeys(watch_paths(lod=True), self.source)
        player = self.out/'player'
        player.write_bytes(b'fixture')
        receipt = self.out/'AtlasInspection/staged.json'
        receipt.parent.mkdir()
        for missing in expected:
            receipt.write_bytes(stops.canonical({k:v for k,v in expected.items() if k != missing}))
            with self.subTest(missing=missing), self.assertRaisesRegex(ValueError, 'Incomplete Watch overlay'):
                stops.bind(self.out, self.out/'request', self.source, player, self.out, self.source)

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

    def test_staged_seat_inspection_requires_a_recorded_audience(self):
        def prepare(staged, audience):
            receipt = dict(cursor=self.cursor, Tick=2, Applied=6, fingerprint='f'*64,
                           original=dict(SURVEY, Staged=staged, CanWatch=audience))
            return self.ready(dict(self.spec, shots=[dict(self.shot, cursor=receipt)]))

        with self.assertRaisesRegex(ValueError, 'requires a recorded audience'):
            prepare(True, False)
        self.assertTrue(prepare(True, True)['staged'])
        self.assertNotIn('staged', prepare(False, False))

    def test_staged_marker_requires_consistent_complete_receipts(self):
        self.assertNotIn('staged', self.ready())
        receipt = dict(cursor=self.cursor, Tick=2, Applied=6, fingerprint='f'*64,
                       original=dict(SURVEY, Staged=True))
        first = dict(self.shot, cursor=receipt)
        plan = dict(self.spec, shots=[first])
        self.assertIs(self.ready(plan)['staged'], True)
        for item in (dict(self.cursor, original=dict(SURVEY, Staged=True)),
                     dict(receipt, original=dict(SURVEY, Staged=1))):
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

    def test_only_the_requested_roster_perspectives_are_authorized(self):
        paired, maximum = stops.participant_limits()
        original = dict(SURVEY, SeatCount=maximum, paired=False, CanWatch=True, participants=[
            dict(Id=i, Bank=0) for i in range(maximum)])
        receipt = dict(cursor=dict(self.cursor, pov=maximum-1, actors={'hq':dict(
            self.cursor['actors']['hq'], seat=maximum-1)}), Tick=2, Applied=6, fingerprint='a'*64,
            original=original)
        first = dict(name='last', action='seek', cursor=receipt, actor='hq', camera='home')
        def switch(name, seat):
            return dict(name=name, action='switch', camera='home', cursor=dict(self.cursor,pov=seat,actors={}))
        shots = [first, switch('third', paired), switch('home', 0), switch('full', -1),
                 switch('return', maximum-1)]
        spec = dict(version=1, shots=shots, expected=[s['name'] for s in shots])
        names = ['last', 'third', 'home', 'full']
        for group in ([], [names[:-1]], [names[1:]], [['last','third']], [names+['return']]):
            with self.subTest(group=group), self.assertRaisesRegex(ValueError, '[Pp]rivacy'):
                self.ready(dict(spec, privacy=group))
        spec['privacy'] = [names]
        plan = self.ready(spec)
        self.assertEqual((plan['seats'], plan['paired']), (maximum, False))
        self.assertEqual(plan['privacy'], [dict(names=names)])
        self.assertEqual(plan['shots'][0]['owner'], maximum-1)
        short = dict(original, SeatCount=maximum-1, participants=original['participants'][:-1])
        for delta in (dict(original=short), dict(original=dict(original, CanWatch=False)),
                      dict(cursor=dict(receipt['cursor'], pov=maximum)),
                      dict(cursor=dict(receipt['cursor'], actors={'hq':dict(self.cursor['actors']['hq'],seat=maximum)}))):
            altered = dict(first, cursor=dict(receipt, **delta))
            with self.assertRaises(ValueError):
                self.ready(dict(spec, shots=[altered, *shots[1:]]))
        rows = {s['name']:dict(pov=s['pov'], packet=str(i)*64, contacts=[i+1], owners=[i])
                for i,s in enumerate(plan['shots'])}
        rows['full'].update(packet='', contacts=[1,2,3], owners=[0,1,2])
        stops.check_privacy(names, rows)
        with self.assertRaisesRegex(ValueError, 'Repeated packet'):
            stops.check_privacy(names, dict(rows, third=dict(rows['third'], packet=rows['last']['packet'])))
        with self.assertRaisesRegex(stops.feature_evidence.InvalidExperiment, 'outside audience') as failure:
            stops.check_privacy(names, dict(rows, last=dict(rows['last'], contacts=[12])))
        with tempfile.TemporaryDirectory() as temp:
            stops.failure(Path(temp), failure.exception)
            receipt = json.loads((Path(temp)/'failure.json').read_bytes())
            self.assertEqual((receipt['outcome'], receipt['classification']), ('failed', 'correctness failure'))
        with self.assertRaisesRegex(ValueError, 'outside audience'):
            stops.check_privacy(names, dict(rows, last=dict(rows['last'], owners=[1])))

    def test_replay_position_and_motion(self):
        shift = dict(name='move',action='step',cursor=dict(self.cursor,tick=3,first=7,applied=7,inputs=0),camera='home')
        self.spec['shots'].append(shift)
        self.spec['expected'].append('move')
        self.ready()
        for edit in (dict(tick=4),dict(pov=1),dict(last=9)):
            with self.assertRaises(ValueError):
                self.ready(dict(self.spec,shots=[self.shot,dict(shift,cursor=dict(shift['cursor'],**edit))]))

    def test_motion_requires_continuous_replay_even_between_sparse_labels(self):
        # Check before launch. A seek can reach the same authority, camera and
        # event serial without the hull travel or prior shots. Holds are legal.
        start = dict(name='start', action='seek', cursor=self.cursor, camera='home')
        move = dict(start, name='move', action='step',
                    cursor=dict(self.cursor, tick=3, first=7, applied=7, inputs=0))
        hold = dict(move, name='hold', action='hold')
        last = dict(move, name='end', cursor=dict(move['cursor'], tick=4))
        shots = [start, move, hold, last]
        spec = dict(version=1, shots=shots, expected=[s['name'] for s in shots])
        plan = self.ready(dict(spec, motion=[['start', 'end']]))
        self.assertEqual(stops.motion_history(plan['shots'], ['move', 'end']), plan['shots'])
        with self.assertRaisesRegex(ValueError, 'ordered'):
            self.ready(dict(spec, motion=[['end', 'move']]))
        for cut in (move, last):
            cut['action'] = 'seek'
            self.ready(spec)  # Still images remain legal.
            with self.assertRaisesRegex(ValueError, 'interrupts motion history'):
                self.ready(dict(spec, motion=[['start', 'end']]))
            cut['action'] = 'step'
        away = dict(hold, name='away', action='switch', cursor=dict(hold['cursor'], pov=1))
        shots.insert(2, away)
        hold['action'] = 'switch'
        spec.update(expected=[s['name'] for s in shots], privacy=[['move', 'away']])
        self.ready(spec)
        with self.assertRaisesRegex(ValueError, 'interrupts motion history'):
            self.ready(dict(spec, motion=[['start', 'end']]))

    def test_timeout_keeps_last_complete_state(self):
        state = dict(tick=2,applied=6,lastStep='west',pending='step-move',acknowledgement='seek-west')
        (self.out/'progress.jsonl').write_text(json.dumps(state)+'\n{"tick":')
        stops.failure(self.out, TimeoutError('deadline'))
        self.assertEqual(json.loads((self.out/'failure.json').read_text())['observed'],state)

    def test_event_cursors_are_nonnegative_signed_longs_only(self):
        # Exercise the display reader. A matching low word, boolean or rounded
        # float must never establish that a seat received a particular hit.
        self.synthetic()
        shot = self.ready()['shots'][0]
        row = self.rows[0]

        def check(**changes):
            stops.check_row(dict(row, **changes), shot, self.shot, row['plan'], self.source)

        maximum = 2**63 - 1
        check(serial=0, through=0, events=[], cue=[0,0,0,0])
        check(serial=maximum, through=maximum, cue=[maximum,0,0,0],
              events=[1,2**31,2**32+1,maximum])
        for value in (True, False, -1, maximum+1, 1.0, '1', None, [], {}):
            for change in (dict(serial=value, through=value, cue=[value,0,0,0], events=[]),
                           dict(serial=value), dict(through=value), dict(cue=[value,0,0,0]),
                           dict(events=[value])):
                with self.subTest(change=change), self.assertRaisesRegex(ValueError, 'event stream'):
                    check(**change)
        for change in (dict(events=[0]), dict(events=[1,1]), dict(events=[2]), dict(events=None),
                       dict(cue=[]), dict(cue=[1,2**31,0,0]), dict(cue=[1,False,0,0]),
                       dict(through=2), dict(cue=[0,0,0,0])):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, 'event stream'):
                check(**change)

    def test_tune_uses_current_rules(self):
        self.synthetic()
        item = dict(self.shot,cursor=dict(Tick=2,Applied=6,cursor=dict(self.cursor),fingerprint='f'*64,
                    original=dict(SURVEY, rate=30,rules='before'),
                    observations=dict(SURVEY, Paused=True,ConfigRevision=1)))
        plan = dict(self.spec,shots=[item])
        with self.assertRaisesRegex(stops.Inconclusive,'tuned rules'):
            self.ready(plan)
        item['cursor']['cursor']['rules']='rules'
        shot = self.ready(plan)['shots'][0]
        row = self.rows[0]
        stops.check_row(row,shot,item,row['plan'],self.source)
        with self.assertRaisesRegex(ValueError,'current rule'):
            stops.check_row(dict(row,rules='before'),shot,item,row['plan'],self.source)

    def test_full_survey_is_bound_even_on_a_short_label_collision(self):
        self.synthetic()
        self.assertEqual(stops.survey_code(OTHER_STAMP), SURVEY['BoardCode'])
        first = self.rows[0]
        for bad in (None, 1, '01234567', '0123456789abcdef', '0123456789ABCDE0', OTHER_STAMP):
            with self.subTest(stamp=bad), self.assertRaisesRegex(ValueError, 'survey'):
                self.check([dict(first, surveyStamp=bad), *self.rows[1:]])
        receipt = dict(Tick=2, Applied=6, fingerprint=first['authority'], cursor=self.cursor,
                       original=dict(SURVEY, rate=30, rules='rules'), observations=dict(SURVEY, Paused=True))
        item = dict(self.shot, cursor=receipt)
        spec = dict(self.spec, shots=[item])
        shot = self.ready(spec)['shots'][0]
        stops.check_row(first, shot, item, first['plan'], self.source)
        with self.assertRaisesRegex(ValueError, 'survey'):
            stops.check_row(dict(first, surveyStamp=OTHER_STAMP), shot, item, first['plan'], self.source)
        receipt['observations']['SurveyStamp'] = OTHER_STAMP
        with self.assertRaisesRegex(ValueError, 'survey'):
            self.ready(spec)
        del receipt['original']['SurveyStamp']
        with self.assertRaisesRegex(ValueError, 'survey'):
            self.ready(spec)

    def test_live_desk_needs_the_endpoint_geometry(self):
        import watch_desk
        endpoint = dict(cycle='0', endTick='2', applied='6', board=SURVEY['BoardCode'],
                        surveyStamp=SURVEY['SurveyStamp'], rules='r', pov='0', staged='False',
                        controller='Watch', seatHashes='a'*64)
        polls = [dict(pollFrame='3', contacts='4', events='5', tick='2')]
        row = dict(cycle=0, tick=2, poll=0, frame=3, build='b', contacts=4, events=5, applied=6,
                   board=endpoint['board'], surveyStamp=endpoint['surveyStamp'], rules='r',
                   pov=0, sight=1, control=1, width=1920, height=1080, calls=1, repaints=1, sent=0,
                   decisions=0, sheet='Watch', profile='Balanced', packet='a'*64, audience=False,
                   fog=True, submission=1, distance=10, fov=60, eye=dict(x=0,y=0,z=0),
                   rotation=dict(x=0,y=0,z=0,w=1))
        watch_desk._identity(row, 0, 2, endpoint, polls, 'b')
        with self.assertRaisesRegex(ValueError, 'survey'):
            watch_desk._identity(dict(row, surveyStamp=OTHER_STAMP), 0, 2, endpoint, polls, 'b')
        with self.assertRaisesRegex(ValueError, 'survey'):
            watch_desk._identity(row, 0, 2, dict(endpoint, surveyStamp=None), polls, 'b')

    def test_conflicting_old_arguments(self):
        from contextlib import redirect_stderr
        import io
        for arg in (['--view','west'],['--stop','old','1'],['--inputs','0'],['--camera','overview']):
            with self.assertRaises(SystemExit), redirect_stderr(io.StringIO()):
                watch.parse_case(['--sequence','plan','--output','out','--replay','sample.rcm',*arg])

    def synthetic(self, size=stops.SIZE):
        width, height = size
        plan = stops.prepare(self.spec, self.source, size)
        request, payload = stops.canonical(self.spec), stops.canonical(plan)
        identity = dict(request=stops.sha(request), sequence=stops.sha(payload), source=self.source, lod=False,
                        inputs={**self.policy(),'Assembly-CSharp.dll':'a'*64})
        (self.out/'case.json').write_bytes(stops.canonical(dict(graphics='native', configuration='fixed',
                                                              width=width, height=height)))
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
        (self.out/'unity.log').write_text(RUNTIME + scene_log(size) + 'Ridge readback sync\n')
        self.rows = []
        for i,name in enumerate(self.spec['expected'],1):
            image=Image.new('RGB',size,'black')
            draw=ImageDraw.Draw(image)
            draw.rectangle([120,150,130,160],fill='white')
            if i != 2:
                x, y = width//2, height//2
                draw.rectangle([x-20,y-30,x+20,y+30],fill='green')
            path=self.out/(name+'.png')
            image.save(path, compress_level=1)
            row=dict(name=name,build='test',unity='test',gpu='test',quality='test',rules='rules',
                     board=SURVEY['BoardCode'],surveyStamp=SURVEY['SurveyStamp'],
                     plan=identity['sequence'],sourceSha256=self.source,frameSha256=stops.sha(path.read_bytes()),
                     pixelsSha256=stops.sha(image.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes()),
                     tick=2,first=5,applied=6,last=7,pov=0,held=True,paused=True,audience=False,rate=30,
                     seats=stops.participant_limits()[0], paired=True, drawTargets=1, drawCallbacks=1,
                     seconds=2/30,actor=3,kind='Base',seat=0,x=4,y=8,heading=0,subject=zero,through=1,
                     serial=1,cue=[1,0,0,0],events=[1],contacts=[3],owners=[0],sight=[2],frame=i,readback=i,rendered=3,
                     settled=2,authority='f'*64,packet='a'*64,sky='daylight',sun=1,key=dict(zero,w=1),
                     channel=0,environment=0,camera='subject',centre=zero,distance=10,near=.1,far=100,fov=90,
                     eye=dict(x=0,y=10*v,z=-10*v),rotation=dict(x=sin(p/2),y=0,z=0,w=cos(p/2)),
                     projection=[height/width,0,0,0,0,1,0,0,0,0,-1,-.2,0,0,-1,0],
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

    def test_readback_with_no_explicit_experiment(self):
        self.synthetic()
        log = self.out/'unity.log'
        log.write_text(RUNTIME + scene_log(stops.SIZE) + 'Ridge readback async\n')
        entries = [dict(mode='async', generation=1, name=r['name'], frame=r['frame'], published=r['frame']+1,
                        width=stops.SIZE[0], height=stops.SIZE[1], format='B8G8R8A8_UNorm',
                        frameSha256=r['frameSha256'], pixelsSha256=r['pixelsSha256'],
                        controlPixels='', controlFrame='') for r in self.rows]
        def write():
            (self.out/'readback.jsonl').write_text(''.join(json.dumps(r)+'\n' for r in entries))
        write()
        report = self.check()
        watch.save_summary(self.out, report)
        self.assertEqual(stops.recheck(self.out, self.source)['readback']['mode'], 'async')
        with tempfile.TemporaryDirectory() as root:
            sync = shutil.copytree(self.out, Path(root)/"sync", ignore=shutil.ignore_patterns("summary.json", "readback.jsonl"))
            (sync/'unity.log').write_text(RUNTIME + scene_log(stops.SIZE) + 'Ridge readback sync\n')
            with self.assertRaisesRegex(stops.Inconclusive, 'Different Watch readback'):
                stops.compare(self.out, sync)
        entries[-1]['published'] += 1
        write()
        with self.assertRaisesRegex(ValueError, 'metadata changed'):
            stops.recheck(self.out, self.source)
        for edits in (dict(generation=True), dict(pixelsSha256='a'*64), dict(published=1)):
            saved = entries[-1]
            entries[-1] = dict(saved, **edits)
            write()
            with self.subTest(edits=edits), self.assertRaisesRegex(ValueError, 'readback'):
                self.check()
            entries[-1] = saved
        shots = [dict(name=r['name'],action=a) for r,a in zip(self.rows, ('seek','hold','switch'))]
        entries[-1]['generation'] = 2
        write()
        stops.readback_evidence(self.out, log.read_text(), shots, self.rows)
        entries[1]['published'] = self.rows[-1]['frame']+1
        write()
        with self.assertRaisesRegex(ValueError, 'crossed a reset'):
            stops.readback_evidence(self.out, log.read_text(), shots, self.rows)

    def test_recheck_refuses_frame_metadata_changed_during_verification(self):
        self.stored_batch()
        metadata = self.out/'frames.jsonl'
        original = metadata.read_bytes()
        self.assertEqual(stops.recheck(self.out, self.source)['metadata'], stops.sha(original))
        altered = copy.deepcopy(self.rows)
        for row in (altered[0], altered[-1]):
            row['parts'][0]['materials'] = ['synthetic revised material']
        metadata.write_text(''.join(json.dumps(row)+'\n' for row in altered))
        read = stops.read

        def read_then_restore(path):
            raw = read(path)
            if path == metadata and raw != original:
                metadata.write_bytes(original)
            return raw

        with patch.object(stops, 'read', side_effect=read_then_restore):
            with self.assertRaisesRegex(ValueError, 'metadata changed during verification'):
                stops.recheck(self.out, self.source)
        self.assertEqual(metadata.read_bytes(), original)

    def test_changed_or_forged_presentation_cannot_enter_watch_comparisons(self):
        report = self.synthetic()
        watch.save_summary(self.out, report)
        self.assertEqual(stops.recheck(self.out, self.source)['features']['hdrPresentation']['result'], 'untested')
        with tempfile.TemporaryDirectory() as root:
            other = shutil.copytree(self.out, Path(root)/'other')
            log = other/'unity.log'
            log.write_text(log.read_text().replace('requested=Auto', 'requested=Off'))
            with self.assertRaisesRegex(stops.Inconclusive, 'Different Watch graphics or display'):
                stops.compare(self.out, other)
        for feature, key, value in (('hdrPresentation', 'result', 'verified'),
                                    ('hdrPresentation', 'capability', 'unsupported'),
                                    ('graphicsThreading', 'capability', 'unsupported')):
            altered = copy.deepcopy(report)
            altered['features'][feature][key] = value
            watch.save_summary(self.out, altered)
            with self.subTest(feature=feature, key=key), self.assertRaisesRegex(ValueError, 'metadata changed'):
                stops.recheck(self.out, self.source)

    def test_decode_visibility_and_recovery(self):
        result=self.synthetic()
        self.assertEqual(result['frames'],3)
        self.assertEqual(result['coverage']['west']['changed'],41*61)
        self.assertEqual(result['coverage']['west']['onMesh'],41*61)
        self.assertEqual(result['tiers']['west']['levels'],[('hq',1)])
        for change in (dict(tick=1),dict(applied=5),dict(frame=1,readback=1),dict(through=0),
                       dict(cue=[1,1,0,0]),dict(contacts=[]),dict(owners=[1]),dict(owners=[False]),
                       dict(packet=''),dict(actor=25),
                       dict(seat=1),dict(pov=1),dict(rendered=2),dict(settled=0),dict(eye=dict(x=1,y=2,z=3)),
                       dict(sun=-1),dict(sky=''),dict(projection=[.625,0,.1,0,*self.rows[0]['projection'][4:]]),
                       dict(pixelsSha256='f'*64),dict(frameSha256='e'*64),dict(channel=12)):
            with self.subTest(change=change), self.assertRaises(ValueError):
                self.check([self.rows[0],dict(self.rows[1],**change),self.rows[2]])
        with self.assertRaisesRegex(ValueError,'Missing'):
            self.check(self.rows[:-1])

    def test_nonreference_capture_projects_in_its_own_pixels_and_rejects_mixed_evidence(self):
        # Same geometry at another aspect ratio must be tested in its own viewport.
        width, height = NATIVE
        self.shot['guard'] = [width-1, height-1, 1, 1]
        self.shot['region'] = [width//2-20, height//2-30, 41, 61]
        with self.assertRaisesRegex(ValueError, 'guard'):
            self.ready()
        for change in (dict(guard=[width, height-1, 1, 1]), dict(region=[0, 0, width, height+1])):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, 'guard'):
                stops.prepare(dict(self.spec, shots=[dict(self.shot, **change)]), self.source, NATIVE)
        for field in ('session', 'inspection'):
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'reference resolution'):
                stops.prepare({**self.spec, field:{}}, self.source, NATIVE)
        summary = self.synthetic(NATIVE)
        self.assertEqual(summary['resolution'], list(NATIVE))
        self.assertEqual(summary['coverage']['west']['onMesh'], 41*61)
        self.assertEqual(summary['coverage']['west']['region'], self.shot['region'])
        row = self.rows[0]
        projection = [stops.SIZE[1]/stops.SIZE[0], *row['projection'][1:]]
        for change, reason in ((dict(projection=projection), 'projection'), (dict(lod={'source':'test'}), 'reference')):
            with self.subTest(change=change), self.assertRaisesRegex(ValueError, reason):
                self.check([dict(row, **change), *self.rows[1:]])
        log = self.out/'unity.log'
        text = log.read_text()
        log.write_text(text.replace(scene_log(NATIVE), scene_log(stops.SIZE)))
        with self.assertRaisesRegex(ValueError, 'scene resolution'):
            self.check()
        log.write_text(text)
        image = self.out/'west.png'
        Image.new('RGB', stops.SIZE).save(image)
        with self.assertRaisesRegex(ValueError, 'size changed'):
            self.check([dict(row, frameSha256=watch.digest(image)), *self.rows[1:]])

    def test_fresh_maintenance_smoke_does_not_excuse_old_events(self):
        cut = dict(name='industrial', serial=0, through=0, contacts=[4], plumes=[4]*6, cue=[0,6,0,0])
        for action in ('seek', 'switch'):
            stops.check_cut(cut, action)
            for change in (dict(contacts=[]), dict(plumes=[4]*5+[7]), dict(plumes=[True]*6),
                           dict(plumes=[]), dict(cue=[0,7,0,0]), dict(cue=[0,6,1,0]),
                           dict(cue=[0,6,0,1]), dict(serial=1)):
                with self.subTest(change=change), self.assertRaises(ValueError):
                    stops.check_cut(dict(cut, **change), action)
        with self.assertRaises(ValueError):
            stops.check_cut(cut, 'step')

    def test_displaced_mask_hidden_draw_and_failed_restore(self):
        self.synthetic()
        rows={r['name']:r for r in self.rows}
        for change in (dict(region=[120,100,20,20]),dict(guard=[680,405,80,100])):
            with self.assertRaises(stops.Inconclusive):
                stops.visibility(self.out,dict(self.shot,**change),rows)
        absent=(self.out/'west-absent.png')
        original=absent.read_bytes()
        absent.write_bytes((self.out/'west.png').read_bytes())
        left, right = rows['west'], rows['west-absent']
        invisible = dict(right, frameSha256=left['frameSha256'], pixelsSha256=left['pixelsSha256'])
        with self.assertRaisesRegex(stops.Inconclusive,'invisible'):
            stops.visibility(self.out,self.shot,dict(rows, **{'west-absent': invisible}))
        absent.write_bytes(original)
        failed=copy.deepcopy(rows)
        failed['west-restored']['pixelsSha256']=stops.sha(original)
        with self.assertRaisesRegex(ValueError,'pixelsSha256'):
            stops.visibility(self.out,self.shot,failed)

    def test_isolation_refuses_png_changed_after_decode(self):
        report = self.synthetic()
        self.assertEqual(report['coverage']['west']['changed'], 41*61)
        absent = self.out/'west-absent.png'
        replacement = self.out/'replacement.png'
        with Image.open(absent) as image:
            image.putpixel((image.width//2, image.height//2), (0,128,0))
            image.save(replacement)
        changed = replacement.read_bytes()
        replacement.unlink()
        decode = stops.decode

        def decode_then_change(folder, row, size):
            decode(folder, row, size)
            if row['name'] == 'west-absent':
                absent.write_bytes(changed)

        with patch.object(stops, 'decode', side_effect=decode_then_change):
            with self.assertRaisesRegex(ValueError, 'west-absent incomplete or changed PNG image'):
                self.check()
        self.assertEqual(absent.read_bytes(), changed)

    def test_motion_needs_visible_transition(self):
        self.synthetic()
        shift = dict(name='move',action='step',cursor=dict(self.cursor,tick=3,first=7,applied=7,inputs=0),
                     camera='subject',actor='hq',pose=self.shot['pose'])
        self.spec['shots'].append(shift)
        self.spec['expected'].append('move')
        request, payload = stops.canonical(self.spec), stops.canonical(self.ready())
        (self.out/'request.json').write_bytes(request)
        (self.out/'sequence.json').write_bytes(payload)
        identity = self.out/'identity.json'
        identity.write_bytes(stops.canonical(dict(json.loads(identity.read_bytes()),
            request=stops.sha(request), sequence=stops.sha(payload))))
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

    def stored_batch(self, size=stops.SIZE):
        root = self.out.resolve()
        self.out = root / 'captured' / 'visibility'
        self.out.mkdir(parents=True)
        replay = root / 'game.rcm'
        replay.write_bytes(b'synthetic')
        self.cursor['sourceSha256'] = self.source = watch.digest(replay)
        result = self.synthetic(size)
        (self.out/'summary.json').write_text(json.dumps(result))
        plan = root / 'batch.json'
        spec = dict(version=1, expected=['visibility'], cases=[
            dict(key='visibility', replay='game.rcm', sequence='captured/visibility/request.json')])
        plan.write_text(json.dumps(spec))
        row = dict(key='visibility', status=0, resource='player', source=self.source,
                   labels=self.spec['expected'], frames=3, metadata=result['metadata'],
                   request=watch.digest(self.out/'request.json'), sequence=result['sequence'],
                   summary=watch.digest(self.out/'summary.json'), identity=watch.digest(self.out/'identity.json'))
        receipt = self.out.parent/'receipt.json'
        receipt.write_text(json.dumps(dict(version=1, mode='capture', complete=True, player='a'*64, resolution=list(size),
                                          failures=0, expected=spec['expected'], results=[row])))
        (self.out.parent/'receipt.sha256').write_text(watch.digest(receipt))
        return ['--batch', str(plan), '--verify-batch', str(self.out.parent), '--output']

    def exploratory(self, marked=True):
        self.out = self.out.resolve()
        replay = self.out/'game.rcm'
        replay.write_bytes(b'synthetic')
        self.cursor['sourceSha256'] = self.source = watch.digest(replay)
        self.synthetic()
        identity = self.out/'identity.json'
        identity.write_bytes(stops.canonical(dict(json.loads(identity.read_bytes()), player='a'*64)))
        argv = ['--replay', str(replay)]
        capture = watch.parse_case(argv+['--sequence', str(self.out/'request.json'), '--output', str(self.out)]
                                   + (['--preview-keep','west'] if marked else []))
        (self.out/'case.json').write_bytes(stops.canonical(vars(capture)))
        watch.save_summary(self.out, self.check())
        return argv+['--verify-sequence', str(self.out)]

    def test_final_preview_consumer_preserves_capture_and_review_pins(self):
        # Watch owns only fresh exploratory PNGs. Reuse the synthetic verifier, no player required.
        command = self.exploratory()
        with redirect_stdout(io.StringIO()):
            watch._single(watch.parse_case(command))
            self.assertEqual(len(list(self.out.glob('*.png'))), 3)
            watch._single(watch.parse_case(command+['--finish-preview','--preview-keep','west-restored']))
        receipt = json.loads((self.out/'preview.json').read_bytes())
        self.assertEqual(receipt['released'], 1)
        self.assertEqual(receipt['kept'], ['west','west-restored'])
        self.assertEqual({p.stem for p in self.out.glob('*.png')}, set(receipt['kept']))
        self.assertEqual(watch.digest(self.out/'summary.json'), receipt['summary'])
        self.assertEqual(watch.digest(self.out/'game.rcm'), self.source)
        with self.assertRaisesRegex(ValueError, 'preview'):
            stops.recheck(self.out, self.source)

    def test_ordinary_evidence_cannot_be_converted_to_a_preview(self):
        command = self.exploratory(False)+['--finish-preview']
        with self.assertRaisesRegex(ValueError,'exploratory'):
            watch._single(watch.parse_case(command))
        case = self.out/'case.json'
        case.write_bytes(stops.canonical(dict(json.loads(case.read_bytes()), preview_keep=['west'])))
        with self.assertRaisesRegex(ValueError,'Previous result'):
            watch._single(watch.parse_case(command))
        self.assertEqual(len(list(self.out.glob('*.png'))), 3)

    def test_failed_comparison_blocks_later_disposal_until_same_control_passes(self):
        command = self.exploratory()
        with tempfile.TemporaryDirectory() as root, redirect_stdout(io.StringIO()):
            old = Path(root)/'control'
            shutil.copytree(self.out, old)
            compare = command+['--compare', str(old)]
            with patch.object(stops, 'compare', side_effect=ValueError('different pixels')), \
                    self.assertRaisesRegex(ValueError, 'different pixels'):
                watch._single(watch.parse_case(compare))
            with self.assertRaisesRegex(ValueError, 'Unresolved'):
                watch._single(watch.parse_case(command+['--finish-preview']))
            other = Path(root)/'other'
            shutil.copytree(old, other)
            with self.assertRaisesRegex(ValueError, 'original preview'):
                watch._single(watch.parse_case(command+['--compare', str(other), '--finish-preview']))
            summary = old/'summary.json'
            original = summary.read_bytes()
            summary.write_bytes(original+b'\n')
            with self.assertRaisesRegex(ValueError, 'original preview'):
                watch._single(watch.parse_case(compare+['--finish-preview']))
            summary.write_bytes(original)
            self.assertEqual(len(list(self.out.glob('*.png'))), 3)
            watch._single(watch.parse_case(compare+['--finish-preview']))
            self.assertEqual(len(list(self.out.glob('*.png'))), 1)
            self.assertEqual(len(list(old.glob('*.png'))), 3)
            self.assertFalse((self.out/'preview-comparison.pending').exists())

    def test_missing_control_cannot_leave_an_exploratory_capture_disposable(self):
        self.missing_control(directory_exists=True)

    def test_absent_control_directory_blocks_disposal_before_summary_lookup(self):
        self.missing_control(directory_exists=False)

    def missing_control(self, directory_exists):
        command = self.exploratory()
        with tempfile.TemporaryDirectory() as root:
            previous = Path(root)/'missing'
            if directory_exists:
                previous.mkdir()
            with self.assertRaises((OSError, ValueError)):
                watch._single(watch.parse_case(command+['--compare', str(previous)]))
            with self.assertRaisesRegex(ValueError, 'Unresolved'):
                watch._single(watch.parse_case(command+['--finish-preview']))
            shutil.copytree(self.out, previous, dirs_exist_ok=True)
            with self.assertRaisesRegex(ValueError, 'original preview'):
                watch._single(watch.parse_case(command+['--compare', str(previous), '--finish-preview']))
            self.assertEqual(len(list(self.out.glob('*.png'))), 3)

    def test_incomplete_changed_linked_and_unverified_previews_keep_all_frames(self):
        command = self.exploratory()+['--finish-preview']
        def refuse(*extra):
            with self.assertRaises(ValueError):
                watch._single(watch.parse_case(command+list(extra)))
            self.assertFalse((self.out/'preview.json').exists())
            self.assertTrue((self.out/'west-absent.png').exists())
        refuse('--preview-keep','missing')
        purpose = self.out/'evidence-purpose.txt'
        purpose.write_text('Full motion needed for review')
        refuse()
        purpose.unlink()
        last = self.out/'west-restored.png'
        saved = last.read_bytes()
        last.unlink()
        refuse()
        last.write_bytes(saved+b'changed')
        refuse()
        last.write_bytes(saved)
        (self.out/'reference').hardlink_to(last)
        refuse()
        (self.out/'reference').unlink()
        refuse('--compare', str(self.out))
        (self.out/'summary.sha256').unlink()
        refuse()
        self.assertEqual(len(list(self.out.glob('*.png'))), 3)

    def test_retained_sequence_uses_available_batch_pins_or_marks_historical_scope(self):
        self.stored_batch()
        old = self.out.parents[1]/'old'
        shutil.copytree(self.out, old)
        self.assertEqual(stops.recheck(old, self.source)['binding'],
                         dict(scope='historical-unpinned', player=None))
        self.assertEqual(stops.recheck(self.out, self.source)['binding'], dict(scope='batch', player='a'*64))
        receipt = self.out.parent/'receipt.json'
        original = receipt.read_bytes()
        receipt.write_bytes(original+b' ')
        with self.assertRaisesRegex(ValueError, 'Changed Watch receipt'):
            stops.recheck(self.out, self.source)
        receipt.write_bytes(original)
        identity = self.out/'identity.json'
        identity.write_bytes(stops.canonical(dict(json.loads(identity.read_bytes()), inputs={'The Crossing':'a'*64})))
        with self.assertRaisesRegex(ValueError, 'Changed Watch binding'):
            stops.recheck(self.out, self.source)

    def stored_experiment(self, size=stops.SIZE):
        command = self.stored_batch(size)
        root = self.out.parents[1]
        batch = stops.batch_receipt(self.out.parent)
        row = batch['results'][0]
        harness = watch.harness()
        identity = self.out/'identity.json'
        identity.write_bytes(stops.canonical(dict(json.loads(identity.read_bytes()), player=batch['player'],
            inputs={**harness['inputs'], **self.policy(), 'Assembly-CSharp.dll':'a'*64},
            numpy=harness['numpy'], pillow=harness['pillow'])))
        summary = watch.save_summary(self.out, self.check())
        row.update(identity=watch.digest(identity), summary=watch.digest(summary))
        case = self.out/'case.json'
        case.write_bytes(stops.canonical(dict(json.loads(case.read_bytes()), replay=str(root/'game.rcm'))))
        (self.out/'unity.log').write_text(RUNTIME + scene_log(size) + 'Initialize engine version: test\n'
                                         'Initializing Metal device caps: test\nDevice panel verified 2 fields\nRidge readback sync\n')
        manifest = root/'trial.json'
        manifest.write_bytes(stops.canonical(dict(version=1,device='verify',local=dict(qualityFloor=90))))
        raw = watch_experiment.prepare([], {'CROSSING_EXPERIMENT': str(manifest)}, self.out, 'player')
        profile = self.out/'local-effective.txt'
        profile.write_text('qualityFloor=90\nthermalHigh=2\n')
        watch_experiment.confirm(self.out, raw)
        batch.update(experiment=stops.sha(raw), harness=harness, verify=None, compare=None,
                     batch=stops.sha(stops.canonical(watch.inventory(root/'batch.json'))))
        # Compute the expected pin separately from the reader under test.
        actual = dict(device='verify',local=dict(qualityFloor=90),profile=watch.digest(profile))
        row['effective'] = dict(proof=watch.digest(self.out/'effective.json'), observed=stops.sha(stops.canonical(actual)))
        self.seal(batch)
        return command, batch, profile

    def test_recheck_uses_the_sealed_size_and_rejects_conflicting_requests(self):
        command, batch, _ = self.stored_experiment(NATIVE)
        root = self.out.parents[1]
        actual = pairs.load(self.out.parent/'receipt.json')
        self.assertEqual(actual.identity['viewport'], NATIVE)
        self.assertEqual(actual.identity['cases']['visibility']['view']['viewport'], NATIVE)
        argv = ['--replay', str(root/'game.rcm'), '--verify-sequence', str(self.out)]
        with redirect_stdout(io.StringIO()) as output:
            watch._single(watch.parse_case(argv))
        self.assertEqual(json.loads(output.getvalue())['resolution'], list(NATIVE))
        conflict = ['--resolution', *map(str, stops.SIZE)]
        with self.assertRaisesRegex(ValueError, 'resolution'):
            watch._single(watch.parse_case(argv+conflict))
        with patch.object(watch.isolation, '_inherited', return_value=False), \
             patch.object(watch.submissions, 'completed') as submitted, self.assertRaisesRegex(ValueError, 'resolution'):
            watch.batch(watch.parse_case(command+[str(root/'wrong'),*conflict]))
        submitted.assert_not_called()
        self.seal(dict(batch, resolution=list(stops.SIZE)))
        with self.assertRaisesRegex(ValueError, 'Mixed Watch batch'):
            pairs.load(self.out.parent/'receipt.json')
        self.seal(batch)
        other = shutil.copytree(self.out, root/'other')
        case = other/'case.json'
        case.write_bytes(stops.canonical(dict(json.loads(case.read_bytes()), width=stops.SIZE[0])))
        with self.assertRaisesRegex(stops.Inconclusive, 'resolution'):
            stops.compare(self.out, other)
        with self.assertRaisesRegex(ValueError, 'resolution'):
            stops.recheck(other, self.source)

    def test_comparison_keeps_the_verified_harness_when_an_identity_is_replaced(self):
        self.exploratory(marked=False)
        with tempfile.TemporaryDirectory() as root:
            other = shutil.copytree(self.out, Path(root)/'other')
            self.assertEqual(stops.compare(self.out, other)['matched'], len(self.rows))
            path = other/'identity.json'
            before = path.read_bytes()
            identity = json.loads(before)
            identity['inputs']['Assembly-CSharp.dll'] = 'b'*64
            path.write_bytes(stops.canonical(identity))
            watch.save_summary(other, stops.verify(other, self.source))
            verified = stops.recheck(other, self.source)
            with self.assertRaisesRegex(stops.Inconclusive, 'harness differs'):
                stops.compare(self.out, other, verified)
            retained = stops._retained

            def replace_after_binding(folder, *args):
                snapshot = retained(folder, *args)
                if folder == other:
                    path.write_bytes(before)
                return snapshot

            with patch.object(stops, '_retained', side_effect=replace_after_binding), \
                 self.assertRaisesRegex(stops.Inconclusive, 'harness differs'):
                stops.compare(self.out, other, verified)
            self.assertEqual(path.read_bytes(), before)
            with self.assertRaisesRegex(ValueError, 'capture identity'):
                stops.recheck(other, self.source)

    def test_direct_comparison_checks_the_candidate_scene_before_pixels(self):
        result = self.synthetic()
        watch.save_summary(self.out, result)
        with tempfile.TemporaryDirectory() as root:
            other = shutil.copytree(self.out, Path(root)/'other')
            self.assertEqual(stops.compare(self.out, other)['matched'], len(self.rows))
            # Same stop, pixels and game state, different presentation settling.
            frames = other/'frames.jsonl'
            original = frames.read_bytes()
            rows = list(map(json.loads, original.splitlines()))
            rows[0]['settled'] += 1
            frames.write_text(''.join(json.dumps(row)+'\n' for row in rows))
            with self.assertRaisesRegex(ValueError, 'settled'):
                stops.compare(self.out, other)
            frames.write_bytes(original)
            log = other/'unity.log'
            log.write_text(log.read_text().replace(scene_log(stops.SIZE), scene_log(NATIVE)))
            with self.assertRaisesRegex(ValueError, 'scene resolution'):
                stops.compare(self.out, other)

    def test_isolation_requires_the_same_armed_assembly(self):
        self.synthetic()
        self.rows[1]['drawTargets'] = 0
        with self.assertRaisesRegex(ValueError, 'drawTargets'):
            self.check()

    def test_draw_witnesses_must_match_at_each_stop(self):
        # Same final installation count, identical pixels and no submitted
        # geometry at the first stop. Only one side attached a callback there.
        self.synthetic()
        shot = {k:v for k,v in self.shot.items() if k not in ('isolate','guard')}
        self.spec.update(draws=True, shots=[shot,dict(shot,name='west-restored',action='hold')],
                         expected=['west','west-restored'])
        request, payload = stops.canonical(self.spec), stops.canonical(self.ready())
        (self.out/'request.json').write_bytes(request)
        (self.out/'sequence.json').write_bytes(payload)
        identity = self.out/'identity.json'
        identity.write_bytes(stops.canonical(dict(json.loads(identity.read_bytes()),
            request=stops.sha(request), sequence=stops.sha(payload))))
        self.rows.pop(1)
        (self.out/'west-absent.png').unlink()
        self.rows[0].update(parts=[])
        for row in self.rows:
            row['plan']=stops.sha(payload)
        watch.save_summary(self.out, self.check())
        with tempfile.TemporaryDirectory() as root:
            other = shutil.copytree(self.out, Path(root)/'other')
            (other/'summary.json').unlink()
            (other/'summary.sha256').unlink(missing_ok=True)
            self.rows[0].update(drawTargets=0, drawCallbacks=0)
            (other/'frames.jsonl').write_text(''.join(json.dumps(r)+'\n' for r in self.rows))
            with self.assertRaisesRegex(ValueError, 'drawTargets'):
                stops.compare(self.out, other)

    def test_adaptation_can_reduce_the_scene_only_with_verified_gpu_pressure(self):
        # The controller can act during a paused replay. The exported PNG
        # always has the full output dimensions, even when URP renders less.
        _, batch, _ = self.stored_experiment()
        width, height = stops.SIZE
        reduced = (width*3//4, height*3//4)
        control = (self.out/'unity.log').read_text()
        pressure = ('Ridge workloadSamples frames=80 polls=1 cpu=0 gpu=80 thermal=0 memory=0 warning=0 '
                    'power=0 lowPower=0 trims=0 maxCpu=0 maxGpu=2 maxThermal=0 maxReclaim=0\n'
                    'Ridge timing fresh=80 missing=0 repeated=0 older=0 main=0 render=0 wait=0 waitExceedsMain=0 '
                    'gpu=80 gpuLongerThanReduction=0 gpuUnbounded=0 gpuConsistent=80 gpuContradictory=0 gpuInvalid=0\n')
        change = (f'Watch scene requested=0.75 scale=0.75 width={reduced[0]} height={reduced[1]} '
                  'format=R16G16B16A16_SFloat generation=2\n')
        def trial(mode, *, dynamic=1, setting=None, active=None, counters=pressure, scene=change, floor=75):
            number = watch_experiment.VALUES['workload'].index(mode)
            settings = dict(workload=number, dynamicResolution=dynamic)
            config = dict(workload=mode) if setting is None else dict(local=dict(settings, workload=setting))
            (self.out/'experiment.json').write_bytes(stops.canonical(dict(version=1, **config)))
            (self.out/'local-effective.txt').write_bytes(watch_experiment.local_rows(
                dict(settings, qualityFloor=floor, gpuSteps=3, thermalSteps=3, cpuSteps=2)))
            flags = f'Ridge workload adaptive={mode in ("adaptive","both")} memory={mode in ("memory","both")}\n'
            (self.out/'unity.log').write_text(control + (flags if active is None else active) + scene + counters)
            return self.check()

        report = trial('adaptive')
        self.assertEqual(report['resolution'], list(stops.SIZE))
        self.assertEqual(report['sceneResolution'], dict(mode='adaptive', outcome='reduced',
                                                        internal=[list(stops.SIZE), list(reduced)]))
        self.assertEqual(trial('both', setting=3)['scenes'][1]['outcome'], 'reduced')
        held = change.replace('scale=0.75', 'scale=1').replace(
            f'width={reduced[0]} height={reduced[1]}', f'width={width} height={height}')
        self.assertEqual(trial('both', scene=held)['sceneResolution']['outcome'], 'retained-native')
        self.assertEqual(trial('adaptive', dynamic=0, scene='')['sceneResolution']['outcome'], 'native')
        for mode, options in (('fixed',{}), ('memory',{}), ('both',dict(dynamic=0)),
                              ('both',dict(setting=1)), ('adaptive',dict(active='')),
                              ('adaptive',dict(active='Ridge workload adaptive=False memory=False\n')),
                              ('adaptive',dict(counters=pressure.replace('maxGpu=2', 'maxGpu=0'))),
                              ('adaptive',dict(floor=90)), ('adaptive',dict(scene=change.replace('scale=0.75','scale=0.8')))):
            with self.subTest(mode=mode, options=options), self.assertRaises(ValueError):
                trial(mode, **options)

        # A workload trial may change the actual scene. Keep the requested
        # output and every other local setting fixed across completed batches.
        template = self.out
        def capture(mode, scene):
            self.out = shutil.copytree(template, template.parents[1]/mode/template.name,
                                       ignore=shutil.ignore_patterns('local-request.txt', 'effective.json'))
            report = trial(mode, scene=scene, counters=pressure if scene else '')
            summary = watch.save_summary(self.out, report)
            raw = stops.read(self.out/'experiment.json')
            watch_experiment.confirm(self.out, raw)
            batch['experiment'] = stops.sha(raw)
            batch['results'][0].update(summary=watch.digest(summary),
                                       effective=watch_experiment.binding(self.out, batch['experiment'])['effective'])
            self.seal(batch)
            return pairs.load(self.out.parent/'receipt.json')
        left, right = capture('fixed', ''), capture('adaptive', change)
        comparison = pairs.compare([left], [right], 'workload')
        self.assertEqual(comparison['functional'], 'matched')
        self.assertEqual([arm[template.name]['sceneResolution']['outcome'] for arm in comparison['observations']],
                         ['native', 'reduced'])

    def seal(self, batch):
        path = self.out.parent/'receipt.json'
        path.write_bytes(stops.canonical(batch))
        (self.out.parent/'receipt.sha256').write_text(watch.digest(path))

    def test_experiment_profile_cannot_drift_in_sequence_batch_or_measurement(self):
        command, batch, profile = self.stored_experiment()
        receipt, root = self.out.parent/'receipt.json', self.out.parents[1]
        verify = ['watch.py', '--replay', str(root/'game.rcm'), '--verify-sequence', str(self.out)]
        with patch('sys.argv', verify), redirect_stdout(io.StringIO()) as output:
            watch.main()
        self.assertTrue(json.loads(output.getvalue())['binding']['experiment']['pinned'])
        loaded = pairs.load(receipt)
        self.assertEqual(loaded.factors['local'], {'qualityFloor':90})
        self.assertEqual(loaded.factors['readback'], 'sync')
        original = profile.read_bytes()
        with patch.object(watch.submissions, 'completed') as submit, \
             patch.object(watch.isolation, '_inherited', return_value=False):
            for before, after in ((b'thermalHigh=2', b'thermalHigh=3'), (b'qualityFloor=90', b'qualityFloor=95')):
                profile.write_bytes(original.replace(before, after))
                with self.subTest(edit=before), patch('sys.argv', verify), self.assertRaises(ValueError):
                    watch.main()
                with self.subTest(edit=before), self.assertRaises(ValueError):
                    watch.batch(watch.parse_case(command+[str(root/'bad')]))
                with self.subTest(edit=before), self.assertRaises(ValueError):
                    pairs.load(receipt)
            submit.assert_not_called()
        profile.write_bytes(original)
        for name in ('experiment.json', 'effective.json', 'local-request.txt', 'local-effective.txt', 'unity.log'):
            path = self.out/name
            saved = path.read_bytes()
            path.unlink()
            with self.subTest(removed=name), self.assertRaises(ValueError):
                stops.retained(self.out)
            path.write_bytes(saved + b' ')
            with self.subTest(stale=name), self.assertRaises(ValueError):
                stops.retained(self.out)
            path.write_bytes(saved)
        for field in ('proof', 'observed'):
            changed = copy.deepcopy(batch)
            del changed['results'][0]['effective'][field]
            self.seal(changed)
            with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'changed Watch experiment'):
                pairs.load(receipt)

    def test_standalone_and_interrupted_sequences_cannot_certify_unpinned_experiments(self):
        _, batch, _ = self.stored_experiment()
        standalone = self.out.parents[1]/'detached'
        shutil.copytree(self.out, standalone)
        batch['complete'] = False
        del batch['results'][0]['effective']
        self.seal(batch)
        (self.out.parent/'receipt.sha256').unlink()
        for folder in (standalone, self.out):
            with self.subTest(folder=folder):
                binding = stops.recheck(folder, self.source)['binding']
                self.assertEqual(binding['scope'], 'sequence')
                self.assertFalse(binding['experiment']['pinned'])
                with self.assertRaisesRegex(ValueError, 'Unpinned Watch experiment'):
                    pairs.capture(folder, self.source)
        with self.assertRaisesRegex(ValueError, 'Unpinned Watch experiment'):
            stops.compare(standalone, self.out)

    def test_independently_pinned_runs_hold_unrequested_settings_fixed(self):
        _, batch, _ = self.stored_experiment()
        left = pairs.load(self.out.parent/'receipt.json')
        self.out = shutil.copytree(self.out.parent, self.out.parents[1]/'other')/self.out.name
        raw = stops.canonical(dict(version=1,device='verify',local=dict(qualityFloor=95)))
        (self.out/'experiment.json').write_bytes(raw)
        (self.out/'local-request.txt').write_text('qualityFloor=95\n')
        batch['experiment'] = stops.sha(raw)
        for thermal in (2, 3):
            (self.out/'local-effective.txt').write_text(f'qualityFloor=95\nthermalHigh={thermal}\n')
            (self.out/'effective.json').unlink()
            watch_experiment.confirm(self.out, raw)
            batch['results'][0]['effective'] = watch_experiment.binding(self.out, batch['experiment'])['effective']
            self.seal(batch)
            right = pairs.load(self.out.parent/'receipt.json')
            if thermal == 2:
                self.assertEqual(pairs.compare([left], [right], 'local')['functional'], 'matched')
            else:
                with self.assertRaisesRegex(ValueError, 'Changed fixed input'):
                    pairs.compare([left], [right], 'local')

    def test_retry_reauthenticates_failed_experiment_profile_before_planning(self):
        _, batch, profile = self.stored_experiment()
        root = self.out.parents[1]
        stops.failure(self.out, ValueError('fixture'))
        batch['failures'] = 1
        batch['results'][0].update(status=1, error='fixture', failure=watch.digest(self.out/'failure.json'))
        self.seal(batch)
        args = (root/'batch.json', self.out.parent, root/'retry', batch['experiment'])
        plan, _ = watch.retry_plan(*args)
        self.assertEqual(plan['expected'], ['visibility'])
        profile.write_text('qualityFloor=90\nthermalHigh=3\n')
        with self.assertRaisesRegex(ValueError, 'changed Watch experiment'):
            watch.retry_plan(*args)

    def test_offline_retry_uses_retained_experiment_and_rechecks_the_whole_parent(self):
        _, batch, _ = self.stored_experiment()
        parent, root = self.out.parent, self.out.parents[1]
        successful = copy.deepcopy(batch)
        retried = shutil.copytree(self.out, root/'retried/visibility')
        kept = shutil.copytree(self.out, parent/'kept')
        plan = root/'batch.json'
        data = watch.inventory(plan)
        data['expected'].append('kept')
        data['cases'].append(dict(data['cases'][0], key='kept', sequence='captured/kept/request.json'))
        plan.write_bytes(stops.canonical(data))
        batch.update(expected=data['expected'], batch=watch.digest(plan), failures=1)
        batch['results'].append(dict(batch['results'][0], key='kept'))
        stops.failure(self.out, ValueError('fixture'))
        batch['results'][0].update(status=1, error='fixture', failure=watch.digest(self.out/'failure.json'))
        self.seal(batch)
        retry = root/'planned/retry.json'
        with patch.dict(os.environ, CROSSING_EXPERIMENT=str(root/'trial.json')), redirect_stdout(io.StringIO()):
            self.assertEqual(watch.batch(watch.parse_case([
                '--batch', str(plan), '--retry', str(parent), '--output', str(retry.parent)])), 0)
        selected = watch.inventory(retry)
        self.assertEqual(selected['expected'], ['visibility'])
        successful.update(batch=stops.sha(stops.canonical(selected)), retryOf=watch.digest(parent/'receipt.json'))
        self.out = retried
        self.seal(successful)
        command = ['--batch', str(retry), '--verify-batch', str(retried.parent), '--output']
        other = root/'other.json'
        other.write_bytes(stops.canonical(dict(version=1,device='verify')))
        with patch.dict(os.environ), patch.object(watch, 'capture', side_effect=AssertionError('no player')), \
             patch.object(watch.isolation, 'slot') as slot, patch.object(watch.isolation, 'owned', return_value='light'), \
             patch.object(watch.submissions, 'width', return_value=1), \
             patch.object(watch.isolation, '_inherited', return_value=False), redirect_stdout(io.StringIO()):
            slot.return_value.__enter__.return_value = dict(resource='light', result=0)
            os.environ.pop('CROSSING_EXPERIMENT', None)
            for name in ('absent', 'different'):
                if name == 'different':
                    os.environ['CROSSING_EXPERIMENT'] = str(other)
                with self.subTest(name=name):
                    output = root/name
                    self.assertEqual(watch.batch(watch.parse_case(command+[str(output)])), 0)
                    record = json.loads((output/'receipt.json').read_bytes())
                    self.assertEqual(record['experiment'], batch['experiment'])
                    self.assertEqual(record['retryOf'], successful['retryOf'])
                    self.assertEqual(record['results'][0]['effective'], successful['results'][0]['effective'])
            with self.assertRaisesRegex(ValueError, 'experiment'):
                watch.batch(watch.parse_case(['--batch', str(retry), '--output', str(root/'live')]))
            for folder in (kept, retried):
                profile = folder/'local-effective.txt'
                saved = profile.read_bytes()
                profile.write_bytes(saved.replace(b'thermalHigh=2', b'thermalHigh=3'))
                with self.subTest(folder=folder), self.assertRaisesRegex(ValueError, 'changed Watch experiment'):
                    watch.batch(watch.parse_case(command+[str(root/'bad')]))
                profile.write_bytes(saved)
            self.seal(dict(successful, retryOf='f'*64))
            with self.assertRaisesRegex(ValueError, 'Different Watch retry parent'):
                watch.batch(watch.parse_case(command+[str(root/'wrong-parent')]))
            # A valid retry capture of another experiment still cannot attest to this parent.
            (retried/'local-request.txt').unlink()
            (retried/'experiment.json').write_bytes(other.read_bytes())
            (retried/'effective.json').unlink()
            watch_experiment.confirm(retried, other.read_bytes())
            successful['experiment'] = watch.digest(other)
            successful['results'][0]['effective'] = watch_experiment.binding(retried, successful['experiment'])['effective']
            self.seal(successful)
            with self.assertRaisesRegex(ValueError, 'Changed Watch experiment'):
                watch.batch(watch.parse_case(command+[str(root/'wrong-experiment')]))

    def backend(self, project):
        player = project/'Diagnostics.app/Contents/MacOS/The Crossing'
        managed = player.parents[1]/'Resources/Data/Managed'
        player.parent.mkdir(parents=True)
        player.write_bytes(b'test')
        player.chmod(0o700)
        managed.mkdir(parents=True)
        for name in ('Assembly-CSharp.dll','Crossing.Core.dll','Crossing.Link.dll','Crossing.PlantCommands.dll'):
            (managed/name).write_bytes(b'ReplaySequence CheckStopAudiences WatchMetal ScaleSession StopFingerprint PlantCommands')
        return player, managed

    def test_watch_policy_matches_both_the_sealed_overlay_and_the_verifier(self):
        project = attached_sequence(self)
        player, _ = self.backend(project)
        request = self.out/'spec.json'
        request.write_bytes(stops.canonical(self.spec))
        def bind(name):
            folder = self.out/name
            folder.mkdir()
            (folder/'case.json').write_bytes(stops.canonical(dict(configuration='fixed',
                width=stops.SIZE[0], height=stops.SIZE[1])))
            stops.bind(folder,request,self.source,player,project,watch.digest(player))
            return json.loads((folder/'identity.json').read_bytes())
        first = bind('first')
        for key, digest in self.policy().items():
            self.assertEqual(first['inputs'].get(key),digest)
            staged = project/'Crossing/Tools/Atlas'/key
            original = staged.read_bytes()
            staged.write_bytes(original+b'\n')
            with self.assertRaisesRegex(ValueError,'policy'):
                bind('stale-'+key)
            staged.write_bytes(original)
            read = stops.read
            def changed(path):
                return read(path)+(b'\n' if path==stops.INSPECTION.parent/key else b'')
            with patch.object(stops,'read',side_effect=changed):
                with self.assertRaisesRegex(ValueError,'policy'):
                    bind('other-'+key)
                with self.assertRaisesRegex(ValueError,'policy'):
                    stops.bound(self.out/'first',self.source)
        (self.out/'unrelated.md').write_text('No change to the capture')
        self.assertEqual(first,bind('again'))
        self.assertEqual(stops.bound(self.out/'first', self.source)[2], first)

    def test_standalone_capture_pins_player_and_inputs_on_both_sides_of_comparison(self):
        root = self.out.resolve()
        project = attached_sequence(self)
        replay, first, repeat = root/'game.rcm', root/'first', root/'repeat'
        replay.write_bytes(b'synthetic')
        self.cursor['sourceSha256'] = self.source = watch.digest(replay)
        self.synthetic(NATIVE)
        player, managed = self.backend(project)
        # Observe custody of the attached fixture through capture and offline
        # verification using the registry created by attached_sequence.
        self.enterContext(patch.object(workspace, 'ROOT', project))

        def capture(args, folder, config, plan, available):
            available()
            for filename in ['frames.jsonl','progress.jsonl','unity.log',*(n+'.png' for n in self.spec['expected'])]:
                shutil.copyfile(root/filename, folder/filename)

        command = ['watch.py', '--replay', str(replay)]
        record = command+['--resolution', *map(str, NATIVE), '--sequence',str(root/'request.json'),'--output']
        with patch.object(watch, 'ROOT', project), patch.object(watch, 'PLAYER', player), \
             patch.object(watch, 'check_player'), patch.object(watch, 'capture', capture), \
             patch('sys.argv', record+[str(first)]), redirect_stdout(io.StringIO()):
            watch.main()
            player_hash = watch.player_stamp(contents=True)
            self.assertEqual(stops.requested_size(first), NATIVE)
            with patch('sys.argv', command+['--sequence',str(root/'request.json'), '--compare', str(first),
                                            '--output',str(root/'mismatch')]), \
                 patch.object(watch, 'capture') as launch, self.assertRaisesRegex(stops.Inconclusive, 'resolution'):
                watch.main()
            launch.assert_not_called()
            with patch('sys.argv', record+[str(root/'changed')]), \
                 patch.object(watch, 'capture', lambda *_: (managed/'Crossing.Core.dll').write_text('changed')), \
                 self.assertRaisesRegex(ValueError, 'changed during capture'):
                watch.main()
            self.assertFalse((root/'changed/summary.json').exists())
        shutil.copytree(first, repeat)
        player.unlink()
        with patch('sys.argv',command+['--verify-sequence',str(repeat),'--compare',str(first)]), \
             redirect_stdout(io.StringIO()) as output:
            watch.main()
        result = json.loads(output.getvalue())
        self.assertEqual(result['resolution'], list(NATIVE))
        self.assertEqual(result['binding'], dict(scope='sequence', player=player_hash))
        self.assertEqual(result['comparison']['binding'], result['binding'])
        original = (first/'identity.json').read_bytes()
        for name in ('The Crossing','Assembly-CSharp.dll','Crossing.PlantCommands.dll','watch.py','watch_experiment.py','WatchReadbacks.cs','WatchReadbackOrder.cs'):
            self.assertIn(name, json.loads(original)['inputs'])
            changed = json.loads(original)
            changed['inputs'][name] = 'a'*64
            for folder in (first,repeat):
                (folder/'identity.json').write_bytes(stops.canonical(changed))
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, 'capture identity'):
                stops.recheck(repeat, self.source)
            with self.assertRaisesRegex(ValueError, 'capture identity'):
                stops.compare(first, repeat)
            for folder in (first,repeat):
                (folder/'identity.json').write_bytes(original)
        (repeat/'summary.sha256').unlink()
        with self.assertRaisesRegex(ValueError, 'summary.sha256'):
            stops.recheck(repeat, self.source)

    def test_offline_batch_verifies_original_assertions_without_launching_or_writing_to_control(self):
        command = self.stored_batch()
        control = self.out
        private = control.parents[1]
        original = watch.digest(control/'summary.json')
        with patch.object(watch, 'capture', side_effect=AssertionError('must not launch a player')), \
             patch.object(watch.isolation, 'slot') as slot, patch.object(watch.isolation, 'owned', return_value='light'), \
             patch.object(watch.submissions, 'width', return_value=1), \
             patch.object(watch.isolation, '_inherited', return_value=False), redirect_stdout(io.StringIO()):
            slot.return_value.__enter__.return_value = dict(resource='light', result=0)
            self.assertEqual(watch.batch(watch.parse_case(command+[str(private/'pass')])), 0)
            slot.assert_called_once_with('light', 5400, project=private/'pass/visibility')
            (control/'west-absent.png').write_bytes((control/'west.png').read_bytes())
            self.assertEqual(watch.batch(watch.parse_case(command+[str(private/'fail')])), 1)
        self.assertTrue((private/'fail/visibility/failure.json').is_file())
        self.assertEqual(watch.digest(control/'summary.json'), original)
        self.assertFalse((control/'failure.json').exists())

    def test_incomplete_receipts_and_changed_input_fail_before_scheduling(self):
        command = self.stored_batch()
        receipt = self.out.parent/'receipt.json'
        stamp = self.out.parent/'receipt.sha256'
        root = self.out.parents[1]
        good = json.loads(receipt.read_text())
        with patch.object(watch.submissions, 'completed') as submit, \
             patch.object(watch.isolation, '_inherited', return_value=False):
            for index, edit in enumerate((dict(complete=False), dict(results=[]), dict(failures=1),
                                          dict(results=good['results']*2), dict(mode='dry-run'))):
                receipt.write_text(json.dumps(dict(good, **edit)))
                stamp.write_text(watch.digest(receipt))
                with self.assertRaises(ValueError):
                    watch.batch(watch.parse_case(command+[str(root/f'bad-{index}')]))
            receipt.write_text(json.dumps(good))
            stamp.write_text(watch.digest(receipt))
            (root/'game.rcm').write_bytes(b'other')
            with self.assertRaisesRegex(ValueError, 'cursor'):
                watch.batch(watch.parse_case(command+[str(root/'wrong-recording')]))
            submit.assert_not_called()

    def test_only_an_authenticated_mixed_workload_can_enclose_a_batch(self):
        args = watch.parse_case(['--batch', 'batch.json', '--output', 'new'])
        with patch.object(watch.isolation, '_inherited', return_value=True), \
             patch.object(watch.isolation, '_authenticate') as authenticate:
            for resource in ('measure', 'player', 'calibration'):
                authenticate.return_value = dict(resource=resource, experiment=dict(resource='player'))
                with self.assertRaisesRegex(ValueError, 'lease'):
                    watch.batch(args)


if __name__ == '__main__':
    unittest.main()
