"""Fabricated transition controls. Retained Watch runs go through the unmocked reader."""
from contextlib import redirect_stderr, redirect_stdout
from copy import deepcopy
import base64
import io
import json
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

import numpy as np

import lod_views as views
import lod
import watch_stops as stops
from stage import prepare_watch
from Atlas.inspection import stop_geometry as geometry


SOURCE = 'a'*64
GUARD = [0,0,40,40]
ZERO = dict(x=0,y=0,z=0)
GROUP = 'Root/Kinematic[0]'


def book(n, cull=False, kits=('A','B')):
    edges = [.4/(i+1) for i in range(n)]
    if not cull:
        edges[-1] = 0
    p = dict(id='profile', units='relative', thresholds=edges, rise=edges,
             fall=[v*.92 for v in edges], shadow=0, reflection=0, motion=[min(i,2) for i in range(n)])
    return lod.Catalogue(dict(version=1,maximum=8,profiles=[p],
                             kits=[dict(name=k,profile=p['id']) for k in kits]))


def fixture(n, cull=False):
    catalogue = book(n,cull)
    levels = [dict(meshes=[f'A_LOD{i}'],paths=[f'{GROUP}/A_LOD{i}[{i}]'],available=[True],threshold=v)
              for i,v in enumerate(catalogue.policy('A')['thresholds'])]
    group = dict(path=GROUP, levels=levels, centre=ZERO, scale=dict(x=1,y=.5,z=.3), size=2, active=True)
    actor = dict(id=4, kind='Base', seat=0, x=0,y=1,heading=0)
    cursor = dict(tick=5,first=1,last=2,applied=2,inputs=1,pov=0,sourceSha256='b'*64,actors=dict(hq=actor))
    item = dict(cursor=cursor,actor='hq',camera='subject',pose=[0,0,0,10,40,0])
    seed = {k:1 for k in stops.CAMERA+stops.POSITION+stops.PRIVATE+stops.SUBJECT+stops.LIGHT}
    seed.update(name='seed',build='watch', quality='pc',unity='6000',gpu='g', cue=[],
                actor=4,pov=0,subject=ZERO,sourceSha256=cursor['sourceSha256'],projection=[1]*16,
                eye=dict(ZERO,z=-10),lod=dict(bias=1,maximumLODLevel=0,source=SOURCE,groups=[group]))
    args = catalogue,'A',None,SOURCE,GUARD
    expected = views.plan(seed,item,*args)
    spec,walk,_ = expected
    records, coverage = [], {}
    for leg,index,target in walk:
        name = f'lod-{leg}-{index}'
        tier = catalogue.select('A',target)
        if tier < n:
            coverage[name] = dict(parts=1, onMesh=12, unverified=[], triangles=100-tier,
                                  sources={f'A_LOD{tier}':'digest'})
        for suffix in (['','-absent','-restored'] if tier < n else ['']):
            row = deepcopy(seed)
            frame = len(records)+1
            row.update(name=name+suffix,frame=frame,eye=dict(ZERO,z=-1/target),parts=[],
                       pixelsSha256='g' if suffix == '-absent' else 'h')
            if tier < n:
                if suffix == '-absent':
                    row['lod']['groups'][0]['levels'][tier]['available']=[False]
                else:
                    row['parts'].append(dict(mesh=f'A_LOD{tier}',tier=tier,group=GROUP,draw=frame,
                                            path=levels[tier]['paths'][0]))
            records.append(row)
    result = dict(coverage=coverage,metadata='digest')
    return [None,deepcopy(spec),records,result,seed,expected,*args]


def run_cli(*argv):
    """Run the actual lod_views entry point and return its exit code and streams."""
    out, err = io.StringIO(), io.StringIO()
    code = 0
    with patch.object(sys,'argv',['lod_views.py',*map(str,argv)]), redirect_stdout(out), redirect_stderr(err):
        try:
            views.main()
        except SystemExit as exit:
            code = exit.code
    return code, out.getvalue(), err.getvalue()


class Views(unittest.TestCase):
    def test_complete_watch_readback(self):
        self._readback(False, cli=True)

    def test_collector_indexed_readback(self):
        self._readback(True)

    def test_instrument_indexed_readback(self):
        self._readback(True, instrument=True)

    def _readback(self, shared, instrument=False, cli=False):
        # Reuse Watch's fabricated cursor, images, meshes and camera. Exercise
        # the real PNG/face reader and the additional LOD checks together.
        from test_watch_stops import StopTests
        capture = StopTests()
        capture.setUp()
        self.addCleanup(capture.doCleanups)
        capture.synthetic()
        args = fixture(2)
        seed, item = deepcopy(capture.rows[0]), deepcopy(capture.spec['shots'][0])
        seed['lod'] = args[4]['lod']
        call = args[6:]
        subject='A'
        if cli:
            # Bind the tracked RidgeLod catalogue and seal the seed as a LOD
            # overlay capture so lod_views.main rechecks it from disk.
            catalogue, subject = lod.read(), 'QuayDolly'
            digest = stops.sha((lod.ROOT/lod.SOURCE).read_bytes())
            thresholds = catalogue.policy(subject)['thresholds']
            self.assertEqual((catalogue.count(subject),thresholds[-1]),(2,0))
            call = catalogue,subject,None,digest,GUARD
            info = seed['lod']
            info['source'] = digest
            for i,(level,threshold) in enumerate(zip(info['groups'][0]['levels'],thresholds,strict=True)):
                level.update(meshes=[f'{subject}_LOD{i}'],paths=[f'{GROUP}/{subject}_LOD{i}[{i}]'],
                             threshold=threshold)
            for row in capture.rows:
                row['lod'] = deepcopy(info)
            seal = capture.out/'identity.json'
            seal.write_bytes(stops.canonical(dict(json.loads(seal.read_bytes()),lod=True)))
            (capture.out/'summary.json').write_bytes(stops.canonical(capture.check()))
            seed = deepcopy(capture.rows[0])
        if instrument:
            names=('ScoutMountCU','ScoutPaddleCU')
            subject=names[1]
            call=(book(2,kits=names),subject,*args[8:])
            template=seed['lod']['groups'][0]
            groups=[]
            for key in names:
                group=deepcopy(template)
                group['path']=key
                for i,level in enumerate(group['levels']):
                    level.update(meshes=[f'{key}_LOD{i}'],paths=[f'{key}/{key}_LOD{i}'])
                groups.append(group)
            seed['lod']['groups']=groups

        def batch(row,tier,hidden):
            group = row['lod']['groups'][-1]
            level = group['levels'][tier]
            level['available'] = [not hidden]
            source = capture.rows[0]['parts'][0]
            command = dict(actor=row['actor'],frame=row['frame'],group=group['path'],path=level['paths'][0],
                           eye=row['eye'],focal=.5*abs(row['projection'][5]),orthographic=False,mirror=False,
                           visible=True,tier=tier,suppressed=hidden,submitted=int(not hidden),shadows=int(not hidden),
                           layer=8,draw=-1 if hidden else row['frame'],mesh='' if hidden else level['meshes'][0],
                           materials=['RidgeWorks'],world=source['world'],bounds=source['bounds'])
            row.update(kind='Scout' if instrument else 'Worker',parts=[],drawTargets=0,drawCallbacks=0)
            if instrument:
                mount=row['lod']['groups'][0]
                other=mount['levels'][tier]
                sibling=dict(command,group=mount['path'],path=other['paths'][0],mesh=other['meshes'][0],
                             draw=row['frame'],suppressed=False,submitted=1,shadows=1)
                row['lod'].update(instruments=[sibling,command],usesInstruments=True)
            else:
                row['lod'].update(collector=command,usesCollector=True)

        if shared:
            item['cursor']['actors'][item['actor']]['kind']='Scout' if instrument else 'Worker'
            batch(seed,call[0].select(subject,.1),False)
        expected = views.plan(seed,item,*call)
        spec, walk, data = expected
        target = capture.out/'walk'
        target.mkdir()
        request = stops.canonical(spec)
        if cli:
            scratch = Path(self.enterContext(tempfile.TemporaryDirectory()))
            planned = scratch/'request.json'
            self.assertEqual(run_cli(capture.out,'west',subject,'--plan',planned),
                             (0,json.dumps(dict(kit=subject,samples=4,frames=12))+'\n',''))
            request = planned.read_bytes()
            self.assertEqual(request,stops.canonical(spec))
            # Independent oracle: one boundary at 0.06 bracketed by 4%, and the
            # seed lens, group size and bias give unit projected extent.
            focal = .5*abs(seed['projection'][5])
            extent = 2*1*1*focal
            sizes = [thresholds[0]*1.04,thresholds[0]*.96]
            steps = [('retreat',0,0),('retreat',1,1),('approach',1,1),('approach',0,0)]
            written = json.loads(request)
            self.assertEqual(written['expected'],[f'lod-{leg}-{i}'+suffix for leg,i,_ in steps
                                                  for suffix in ('','-absent','-restored')])
            self.assertEqual(written['identical'],[])
            for shot,(leg,i,tier) in zip(written['shots'],steps,strict=True):
                self.assertEqual((shot['name'],shot['action'],shot['isolate'],shot['guard'],shot['pose'][:3],
                                  shot['pose'][4:],shot['cursor']),
                                 (f'lod-{leg}-{i}','seek' if shot is written['shots'][0] else 'hold',
                                  f'{GROUP}/{subject}_LOD{tier}[{tier}]',GUARD,[0,0,0],item['pose'][4:],
                                  item['cursor']))
                self.assertAlmostEqual(shot['pose'][3],extent/sizes[i],places=9)
            code, _, err = run_cli(capture.out,'west',subject,'--plan',planned)
            self.assertEqual((code,planned.read_bytes()),(2,request))
            self.assertRegex(err,'^LOD inspection failed: .*File exists')
        sequence = stops.canonical(stops.prepare(spec,capture.source,lod=shared or cli))
        identity = json.loads((capture.out/'identity.json').read_bytes())
        identity.update(request=stops.sha(request), sequence=stops.sha(sequence), lod=shared or cli)
        files = {'request.json':request, 'sequence.json':sequence,
                 'case.json':(capture.out/'case.json').read_bytes(),
                 'unity.log':(capture.out/'unity.log').read_bytes(),
                 'identity.json':stops.canonical(identity),
                 'progress.jsonl':stops.canonical(dict(acknowledgement='completed',pending='',
                                                      lastStep=spec['expected'][-1], tick=2,applied=6))}
        for name,contents in files.items():
            (target/name).write_bytes(contents)
        for kit in call[0].keys(subject):
            (capture.out/(kit+'.asset')).write_bytes((capture.out/'hq_LOD1.asset').read_bytes())
        rows = []
        main = spec['shots'][::3] if shared else spec['shots']
        for shot,(_,_,size) in zip(main, walk, strict=True):
            tier = call[0].select(subject,size)
            hidden = '-hide-scoutpaddlecu' if instrument else '-hide-collector' if shared else '-absent'
            for src,suffix in zip(capture.rows,('',hidden,'-restored')):
                name = shot['name'] + suffix
                (target/(name+'.png')).write_bytes((capture.out/(src['name']+'.png')).read_bytes())
                frame = len(rows)+1
                row = deepcopy(src)
                row.update(name=name,frame=frame,readback=frame,plan=stops.sha(sequence),
                           lod=deepcopy(seed['lod']), distance=shot['pose'][3])
                row['worldToCamera'][11] = -row['distance']
                row['eye'] = {k:v*row['distance']/10 for k,v in seed['eye'].items()}
                if shared:
                    batch(row,tier,suffix==hidden)
                elif row['parts']:
                    row['parts'][0].update(path=data['selected'][tier],group=GROUP,mesh=f'{subject}_LOD{tier}',
                                           tier=tier,draw=frame)
                else:
                    row['lod']['groups'][0]['levels'][tier]['available']=[False]
                rows.append(row)
        (target/'frames.jsonl').write_text(''.join(json.dumps(r)+'\n' for r in rows))
        (target/'summary.json').write_bytes(stops.canonical(stops.verify(target,capture.source)))
        summary, request, frames, _ = stops.recheck_capture(target)
        inputs = request, frames, summary
        result = views.inspect(target,*inputs,seed,expected,*call)
        self.assertEqual([t['levels'] for t in result['transitions']],[[0,1],[1,0]])
        if cli:
            code, out, err = run_cli(capture.out,'west',subject,'--verify',target)
            self.assertEqual((code,err),(0,''))
            report = json.loads(out)
            self.assertEqual(report,json.loads(json.dumps(result)))
            self.assertEqual({k:report[k] for k in ('kit','profile','source','actor','recording','seed','group',
                                                     'levels','guard','evidence','visual_verdict','metadata')},
                             dict(kit=subject,profile=catalogue.kits[subject]['profile'],source=digest,
                                  actor=seed['actor'],recording=capture.source,seed='west',group=GROUP,levels=2,
                                  guard=GUARD,evidence='indexed native faces',visual_verdict='unverified',
                                  metadata=summary['metadata']))
            self.assertEqual([(r['name'],r['tier']) for r in report['samples']],
                             [(f'lod-{leg}-{i}',tier) for leg,i,tier in steps])
            for sample,(_,i,_) in zip(report['samples'],steps,strict=True):
                self.assertAlmostEqual(sample['projected'],sizes[i],delta=5e-5*sizes[i])
                self.assertGreater(sample['contribution'],0)
            self.assertEqual([(t['leg'],t['levels'],t['shots']) for t in report['transitions']],
                             [('retreat',[0,1],['lod-retreat-0','lod-retreat-1']),
                              ('approach',[1,0],['lod-approach-1','lod-approach-0'])])

            def altered(edit, seal=True):
                copy = scratch/f'walk-{len(list(scratch.iterdir()))}'
                shutil.copytree(target,copy)
                stored = [json.loads(line) for line in (copy/'frames.jsonl').read_text().splitlines()]
                edit(copy,{r['name']:r for r in stored})
                (copy/'frames.jsonl').write_text(''.join(json.dumps(r)+'\n' for r in stored))
                if seal:
                    (copy/'summary.json').write_bytes(stops.canonical(stops.verify(copy,capture.source)))
                return copy

            def substitute(_, rows):
                for label in ('lod-retreat-0','lod-retreat-0-restored'):
                    rows[label]['parts'][0].update(mesh=f'{subject}_LOD1',tier=1)

            def unbind(_, rows):
                for suffix in ('','-absent','-restored'):
                    rows['lod-approach-0'+suffix]['lod']['groups'] = []

            def stale(_, rows):
                for row in rows.values():
                    row['lod']['source'] = 'c'*64

            def harness(folder, _):
                seal = folder/'identity.json'
                current = json.loads(seal.read_bytes())
                current['inputs']['Assembly-CSharp.dll'] = 'c'*64
                seal.write_bytes(stops.canonical(current))

            def unrestored(folder, _):
                (folder/'lod-approach-0-restored.png').unlink()

            for edit,seal,pattern in ((substitute,True,'failed: .*substituted'),
                                      (unbind,True,'failed: .*one live group'),
                                      (stale,True,'inconclusive: .*stale RidgeLod'),
                                      (harness,False,'failed: Seed and walk used different'),
                                      (unrestored,False,'failed: Missing, reordered or unexpected frame')):
                with self.subTest(control=edit.__name__):
                    code, out, err = run_cli(capture.out,'west',subject,'--verify',altered(edit,seal))
                    self.assertEqual((code,out),(2,''))
                    self.assertRegex(err,'^LOD inspection '+pattern)
        if instrument:
            self.assertEqual(result['evidence'],'indexed instrument commands')
            self.assertTrue(all(r['contribution']>0 and r['triangles']>0 for r in result['samples']))
            for i,part,key,value in ((0,1,'submitted',2),(1,1,'suppressed',False),(2,1,'actor',0),
                                     (0,1,'mirror',True),(1,0,'world',[1]*16),(2,1,'frame',0)):
                altered=deepcopy(inputs)
                altered[1][i]['lod']['instruments'][part][key]=value
                with self.subTest(frame=i,part=part,field=key),self.assertRaises(ValueError):
                    views.inspect(target,*altered,seed,expected,*call)
        elif shared:
            self.assertEqual(result['evidence'],'indexed collector command')
            self.assertTrue(all(r['contribution'] > 0 and r['triangles'] > 0 for r in result['samples']))
            # Swapping bounds can still project the same eight corners.
            # Validate the command before using pixel coverage as evidence.
            inverted = deepcopy(inputs)
            for row in inverted[1]:
                command = row['lod']['collector']
                if not command['suppressed']:
                    bounds = command['bounds']
                    command['bounds'] = bounds[3:]+bounds[:3]
            with self.assertRaisesRegex(ValueError,'collector command'):
                views.inspect(target,*inverted,seed,expected,*call)
            for i, field, value in ((0,'submitted',2),(1,'submitted',1),(2,'world',[1]*16)):
                altered = deepcopy(inputs)
                altered[1][i]['lod']['collector'][field] = value
                with self.subTest(control=field,index=i), self.assertRaises(ValueError):
                    views.inspect(target,*altered,seed,expected,*call)
        log = target/'unity.log'
        log.write_bytes(files['unity.log'] + b'Ridge readback sync\n')
        with self.assertRaisesRegex(ValueError, 'ambiguous Watch readback'):
            stops.recheck_capture(target)
        log.write_bytes(files['unity.log'])
        (target/(spec['expected'][1]+'.png')).unlink()
        with self.assertRaisesRegex(ValueError,'Missing'):
            stops.recheck_capture(target)

    def test_every_inventory_and_cull(self):
        for n in range(1,9):
            for cull in (True,False):
                with self.subTest(levels=n,cull=cull):
                    result = views.inspect(*fixture(n,cull))
                    self.assertEqual(result['levels'],n)
                    self.assertEqual(len(result['transitions']),2*(n-1+int(cull)))
                    self.assertEqual(result['visual_verdict'],'unverified')

    def test_exact_cases_and_controls(self):
        args = fixture(3)
        records = args[2]
        for rows in [[], records[:-3], [records[0],*records], records[3:]+records[:3],
                     [dict(records[0],name='invented'),*records[1:]], records[:1]+records[2:]]:
            with self.assertRaisesRegex(ValueError,'transition'):
                views.inspect(*[None,args[1],rows,*args[3:]])
        args[1]['shots'][0]['pose'][3] *= 2
        with self.assertRaisesRegex(ValueError,'substituted'):
            views.inspect(*args)

    def test_actual_tier_subject_and_authority(self):
        args = fixture(3)
        row = args[2][0]
        part = row['parts'][0]
        for parts in ([],[part,part],[dict(part,mesh='B_LOD0')],[dict(part,group='swap')],
                      [part,dict(part,tier=1,mesh='A_LOD1')],[dict(part,draw=-1)]):
            with self.subTest(parts=parts),self.assertRaises(ValueError):
                with patch.dict(row,parts=parts):
                    views.inspect(*args)
        for changes in (dict(actor=3),dict(authority='other'),dict(applied=0),dict(pov=1),dict(build='wrong'),
                        dict(eye=dict(ZERO,z=-8)), dict(subject=dict(ZERO,y=3)),dict(lod=None)):
            with self.subTest(changes=changes),self.assertRaises(ValueError),patch.dict(row,changes):
                views.inspect(*args)
        args[7] = 'B'
        with self.assertRaises(ValueError):
            views.inspect(*args)

    def test_binding_inventory_and_restore(self):
        args = fixture(3)
        info = args[2][0]['lod']
        group = info['groups'][0]
        levels = group['levels']
        for update in (dict(groups=[]),dict(groups=[group,group]),dict(maximumLODLevel=1),dict(source='x')):
            with self.assertRaises(ValueError),patch.dict(info,update):
                views.inspect(*args)
        for update in (dict(levels=levels[:2]),dict(active=False),dict(levels=levels[::-1])):
            with self.assertRaises(ValueError),patch.dict(group,update):
                views.inspect(*args)
        for update in (dict(meshes=['B_LOD2']),dict(threshold=.02),dict(available=[False])):
            with self.assertRaises(ValueError),patch.dict(levels[2],update):
                views.inspect(*args)
        args[2][2]['pixelsSha256']='different'
        with self.assertRaises(ValueError):
            views.inspect(*args)

    def test_instanced_hysteresis_assist_and_shadow(self):
        kit = 'Body'
        profile = dict(id='active', units='pixels',thresholds=[168,14,0],rise=[168,17,0],
                       fall=[144,14,0],shadow=0,reflection=0,motion=[0,1,2])
        catalogue = lod.Catalogue(dict(version=1,maximum=8,profiles=[profile],kits=[dict(name=kit,profile='active')]))
        keys = catalogue.keys(kit)
        profile = catalogue.policy(kit)
        body = dict(tier=1,prior=1,selected=1,articulated=19.8,detail=48,height=1,breadth=1,
                    assist=.85,motion=profile['motion'][1],submitted=1,mesh=keys[1],shadow=keys[1],shadows=1,
                    suppressed=False)
        row = dict(lod=dict(body=body),name='body')
        self.assertEqual(views.body_draw(row,catalogue,kit,15,False),1)
        for edit in (dict(tier=0),dict(motion=2),dict(submitted=2),dict(shadow=keys[0]),
                     dict(mesh='HeavyCU_LOD1'),dict(selected=0),dict(prior=2)):
            with self.assertRaises(ValueError),patch.dict(body,edit):
                views.body_draw(row,catalogue,kit,15,False)
        with patch.dict(body,tier=0,prior=0,mesh=keys[0],shadow=keys[0],motion=profile['motion'][0]):
            self.assertEqual(views.body_draw(row,catalogue,kit,60,False),0)
        with patch.dict(body,tier=2,prior=2,selected=2,mesh=keys[2],shadow=keys[2],motion=profile['motion'][2]):
            self.assertEqual(views.body_draw(row,catalogue,kit,15,False,previous=2),2)
            with self.assertRaises(ValueError):
                views.body_draw(row,catalogue,kit,15,False,previous=1)
            with patch.dict(profile,shadow=2),patch.dict(body,prior=1,tier=1,mesh=keys[1],selected=1,motion=1):
                self.assertEqual(views.body_draw(row,catalogue,kit,15,False,previous=1),1)

    def test_lod_consumers_require_verified_frame_inputs(self):
        from test_watch_stops import StopTests
        capture = StopTests()
        capture.setUp()
        self.addCleanup(capture.doCleanups)
        capture.stored_batch()
        baseline = stops.recheck_capture(capture.out)
        summary, request, rows, identity = baseline
        self.assertEqual(summary, stops.recheck(capture.out, capture.source))
        main, hidden, _ = rows
        data = dict(centre=ZERO, extent=dict(x=1,y=1,z=1))
        self.assertEqual(views.body_visibility(capture.out, main, hidden, data, GUARD), 41*61)

        spec_file, identity_file = capture.out/'request.json', capture.out/'identity.json'
        spec_bytes, identity_bytes = spec_file.read_bytes(), identity_file.read_bytes()
        next_request, next_identity = deepcopy(request), deepcopy(identity)
        next_request['shots'][0]['pose'][-2:] = [55,7]
        next_identity['inputs']['Assembly-CSharp.dll'] = 'b'*64
        decode = stops.decode

        def decode_then_change(folder, row, size):
            decode(folder, row, size)
            if row['name'] == 'west-restored':
                spec_file.write_bytes(stops.canonical(next_request))
                identity_file.write_bytes(stops.canonical(next_identity))

        with patch.object(stops, 'decode', side_effect=decode_then_change):
            self.assertEqual(stops.recheck_capture(capture.out), baseline)
        spec_file.write_bytes(spec_bytes)
        with self.assertRaisesRegex(ValueError, 'Changed Watch binding'):
            stops.recheck_capture(capture.out)
        identity_file.write_bytes(identity_bytes)
        spec_file.write_bytes(stops.canonical(next_request))
        with self.assertRaisesRegex(ValueError, 'Changed capture inputs'):
            stops.recheck_capture(capture.out)
        spec_file.write_bytes(spec_bytes)

        (capture.out/'west-absent.png').write_bytes((capture.out/'west.png').read_bytes())
        with self.assertRaisesRegex(ValueError, 'west-absent incomplete or changed PNG image'):
            views.body_visibility(capture.out, main, hidden, data, GUARD)

    def test_body_zoom_and_absence(self):
        seed = fixture(1)[4]
        item = fixture(1)[1]['shots'][0]
        catalogue = lod.read()
        kit = 'HeavyCU'
        keys = catalogue.keys(kit)
        profile = catalogue.policy(kit)
        body = dict(actor=4,frame=1,meshes=list(keys),centre=ZERO,extent=dict(x=.5,y=.5,z=.5),
                    height=1,breadth=1,assist=.85,detail=48,articulated=19.8,pixels=45)
        seed.update(frame=1,parts=[],near=.1,projection=[.625,0,0,0,0,1,0,0,0,0,-1,-.2,0,0,-1,0],
                    worldToCamera=[1,0,0,0,0,1,0,0,0,0,-1,-10,0,0,0,1])
        seed['lod'].update(body=body)
        args = catalogue,kit,None,SOURCE,GUARD
        expected = views.plan(seed,item,*args)
        spec,walk,_ = expected
        records, previous = [], None
        for leg,index,size in walk:
            tier = catalogue.select(kit,size,previous)
            for suffix in ('','-hide-body','-restored'):
                absent = suffix == '-hide-body'
                frame = len(records)+1
                row = deepcopy(seed)
                row.update(name=f'lod-{leg}-{index}'+suffix, frame=frame,pixelsSha256='hidden' if absent else 'pass')
                row['worldToCamera'][11] = -450/size
                row['lod']['body'].update(tier=tier,prior=tier,selected=tier,pixels=size,frame=frame,
                    motion=profile['motion'][tier],mesh='' if absent else keys[tier],submitted=int(not absent),
                    shadow='' if absent else keys[max(tier,profile['shadow'])],shadows=int(not absent),suppressed=absent)
                records.append(row)
            previous = tier
        delta = np.zeros(stops.SIZE[::-1],dtype=np.uint8)
        delta[450,720] = 1
        call = None,spec,records,dict(metadata='fixture'),seed,expected,*args
        with patch.object(stops,'delta',return_value=delta):
            self.assertEqual(len(views.inspect(*call)['transitions']),2*(len(keys)-1))
            for edit in (dict(pixels=12),dict(actor=8),dict(submitted=2),dict(shadows=0),dict(mesh='HeavyFS_LOD0')):
                with patch.dict(records[0]['lod']['body'],edit), self.assertRaises(ValueError):
                    views.inspect(*call)
            delta[10,10] = 1
            with self.assertRaisesRegex(ValueError,'guard'):
                views.inspect(*call)
            delta.fill(0)
            with self.assertRaisesRegex(ValueError,'visible'):
                views.inspect(*call)

    def test_live_partitions_and_fitted_positions(self):
        catalogue = lod.read()
        matrix = np.eye(4).ravel().tolist()
        def encoded(a):
            return base64.b64encode(a.tobytes()).decode()
        for kit in ('ScoutFanFS','CombatPatrolCU','PublicLift'):
            for tier,name in enumerate(catalogue.keys(kit)):
                source = dict(mesh=name,tier=tier,world=matrix)
                points, faces, _ = geometry.indexed(source)
                points, faces = points.astype('<f4'),faces.astype('<i4').ravel()
                if kit=='PublicLift':
                    points[:,1] *= .98
                    parts = {' | Field landing':faces}
                else:
                    cut = catalogue.kits[kit]['parts'][tier]
                    a,b = cut['start'],cut['end']
                    if kit=='ScoutFanFS':
                        x,y = cut.get('axle',a),cut.get('stop',a)
                        parts = {' seat':np.r_[faces[:a],faces[x:y]],' arm':np.r_[faces[a:x],faces[y:b]],
                                 ' foil':faces[b:]}
                    else:
                        parts = {' seat':np.r_[faces[:a],faces[b:]],' barrel':faces[a:b]}
                for suffix,indices in parts.items():
                    part = dict(source,mesh=name+suffix,liveIndices=encoded(indices),livePositions=encoded(points))
                    actual, triangles, _ = geometry.indexed(part)
                    self.assertTrue(np.array_equal(actual,points))
                    self.assertTrue(np.array_equal(triangles.ravel(),indices))
                    with self.assertRaises(ValueError):
                        geometry.indexed(dict(part,liveIndices=encoded(indices[:-3])))
                    self.assertIsNone(geometry.indexed(dict(part,livePositions='')))

    def test_instrument_partition_order(self):
        # Fixture metadata uses the live tier inventory. The adjacent
        # partition test verifies the actual indices of each native slice.
        seed=fixture(3)[4]
        seed.update(kind='Scout',frame=11,parts=[])
        catalogue=lod.read()
        key='ScoutFanFS'
        group=seed['lod']['groups'][0]
        group['path']=key
        for level,mesh,threshold in zip(group['levels'],catalogue.keys(key),
                                        catalogue.policy(key)['thresholds'],strict=True):
            names=[mesh+suffix for suffix in (' seat',' arm',' foil')]
            level.update(meshes=names,paths=[key+'/'+name for name in names],
                         threshold=threshold,available=[True]*len(names))
        tier=catalogue.select(key,.1)
        active=group['levels'][tier]
        parts=[dict(actor=seed['actor'],frame=11,group=key,path=path,eye=seed['eye'],focal=.5,
                    orthographic=False,mirror=False,visible=True,tier=tier,suppressed=False,submitted=1,
                    shadows=1,layer=8,draw=11,mesh=mesh,materials=['RidgeWorks'],world=[1]*16,bounds=[1]*6)
               for path,mesh in zip(active['paths'],active['meshes'],strict=True)]
        seed['lod'].update(usesInstruments=True,instruments=parts)
        args=(catalogue,key,None,SOURCE)
        data,_,_=views.measure(seed,*args)
        views.group_draw(views.collector_row(seed),data,key,tier,False)
        for wrong in (parts[:2],parts[::-1],[parts[0],parts[0],parts[2]]):
            seed['lod']['instruments']=wrong
            with self.assertRaises(ValueError):
                views.measure(seed,*args)

    def test_collector_uses_actual_submitted_slot(self):
        # Deliberately staged command. A native callback count cannot prove
        # an instanced tray, nor can a declared membership prove submission.
        _, _, _, _, seed, old, catalogue, kit, group, digest, guard = fixture(3)
        args = catalogue,kit,group,digest,guard
        item = deepcopy(old[0]['shots'][0])
        seed.update(kind='Worker',frame=12,parts=[])
        tier = catalogue.select(kit,.1)
        part = seed['lod']['groups'][0]['levels'][tier]
        command = dict(actor=seed['actor'], frame=12, group=GROUP, path=part['paths'][0],
                       eye=seed['eye'],focal=.5,orthographic=False,mirror=False,visible=True,
                       tier=tier,suppressed=False,submitted=1,shadows=1,layer=8,draw=12,
                       mesh=part['meshes'][0],materials=['RidgeWorks'],world=[1]*16,bounds=[1]*6)
        seed['lod'].update(collector=command,usesCollector=True)
        spec, _, data = views.plan(seed,item,*args)
        self.assertIn('-hide-collector',spec['expected'][1])
        self.assertNotIn('isolate',spec['shots'][0])
        views.group_draw(views.collector_row(seed),data,kit,tier,False)
        for key,value in dict(frame=11,actor=10,mirror=True,visible=False,submitted=0,shadows=2,
                              mesh='B_LOD0',draw=11,layer=0,materials=['Wrong'],world=[True]*16,
                              bounds=[1,0,0,-1,1,1]).items():
            invalid = deepcopy(seed)
            invalid['lod']['collector'][key]=value
            with self.subTest(key=key), self.assertRaises(ValueError):
                views.measure(invalid,*args[:-1])
        command.update(submitted=0,shadows=0,draw=-1,suppressed=True,mesh='')
        part['available']=[False]
        views.measure(seed,*args[:-1],suppressed=True)
        views.group_draw(views.collector_row(seed),data,kit,tier,True)
        self.assertEqual(seed['parts'],[])

    def test_pinned_watch_overlay(self):
        here = Path(__file__).resolve().parent
        with tempfile.TemporaryDirectory() as scratch:
            # The product requires a direct private parent. Resolve the OS
            # temporary root, which may be reached through a symlink.
            instrument = Path(scratch).resolve(strict=True)/'prepared'
            prepare_watch(here.parents[2], instrument, lod=True)
            project = instrument/'Crossing'
            code = (project/'Assets/Client/RidgeCompany.cs').read_text()
            self.assertIn('WatchLod.Submitted',code)
            self.assertIn('var chassis = rows.Current[index].Body;',code)
            self.assertIn('var profile = chassis.Policy;',code)
            self.assertIn('selected,chassis.Levels);',code)
            self.assertFalse(code.startswith('#if'))
            trays = (project/'Assets/Client/RidgeCollectors.cs').read_text()
            self.assertFalse(trays.startswith('#if'))
            self.assertLess(trays.index('Graphics.RenderMeshInstanced('),trays.index('WatchLod.TraySubmitted('))
            self.assertLess(trays.index('WatchLod.Tray('),trays.index('batch.Add('))
            self.assertLess(trays.index('WatchLod.Instrument('),trays.rindex('batch.Add('))
            self.assertIn('batch.Observe(item)',trays)
            # Omitted CU paddles and full batches must not reorder siblings.
            # Place every record on visit, then fill only its own submission.
            hook = (project/'Assets/Client/WatchLod.cs').read_text()
            visit = hook[hook.index('Collector Instrument('):hook.index('bool Tray(')]
            self.assertIn('\n            (command.mirror ? riverParts : primaryParts).Add(command);',visit)
            flush = hook[hook.index('void TraySubmitted('):hook.index('void Submitted(')]
            self.assertIn('current.submitted++',flush)
            self.assertNotIn('.Add(current)',flush)
            sequence = (project/'Assets/Client/WatchSequence.cs').read_text()
            enqueue = sequence.index('captures.Capture(')
            self.assertLess(sequence.index('row.lod = WatchLod.Capture(root)'), enqueue)
            probe = sequence.index('session.Probe(folder, planHash)')
            self.assertIn('captures.Drain()', sequence[enqueue:probe])
            end = sequence.index('acknowledgement = "completed"')
            self.assertIn('captures.Drain()', sequence[probe:end])
            for name in ['WatchLod','WatchSequence']:
                self.assertTrue((project/f'Assets/Client/{name}.cs').read_text().startswith('#if CROSSING_DIAGNOSTICS'))


if __name__ == '__main__':
    unittest.main()
