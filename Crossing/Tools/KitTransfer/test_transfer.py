"""Guard and CLI tests without engines. Real batch reproduction is documented separately."""
from contextlib import contextmanager, nullcontext
import json
import os
from pathlib import Path
import shutil
import struct
import tempfile
import unittest
from unittest.mock import patch

import transfer as t


class Guard(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.source = self.root/'sealed'
        # A workspace is private even when the caller's shell uses umask 022.
        self.source.mkdir(mode=0o700)
        self.case = self.root/'case'
        self.kits = self.source/t.editor.KITS
        self.kits.mkdir(parents=True)
        self.master = self.source/'Crossing/Tools/KitTransfer/Blender/Cutwater.blend'
        self.master.parent.mkdir(parents=True)
        self.master.write_bytes(b'master')
        self.camera = self.root/'lens'
        self.position = self.root/'cursor'
        self.camera.write_bytes(b'camera')
        self.position.write_bytes(b'position')
        self.key = 'CutwaterGlass_LOD0'
        for author in t.editor.AUTHORS.values():
            (self.source/t.editor.TOOLS/author).write_text('source')
        for family in t.editor.FAMILIES|t.editor.NATIVE:
            for i,key in enumerate(t.editor.keys(family)):
                path = self.kits/(key+'.asset')
                size = 3*(88 if family=='Heavy' else 44)
                path.write_text(f'''--- !u!43 &4300000
  m_Name: {key}
    m_VertexCount: 3
    indexCount: 3
  m_IndexFormat: 0
    m_DataSize: {size}
    _typelessdata: {'00'*size}
  m_IndexBuffer: 000002000100y
      m_Center: {{x: 0}}
      m_Extent: {{x: 1}}
    m_Center: {{x: 0}}
    m_Extent: {{x: 1}}
''')
                (self.kits/(key+'.asset.meta')).write_text(f'guid: {i+1:032x}\n  mainObjectFileID: 4300000\n')
        self.before = t.workspace.files(self.source)
        st = self.source.stat()
        t.write(self.source/t.workspace.SEAL,dict(path=str(self.source),version=1,device=st.st_dev,
                inode=st.st_ino,revision='example',owner='fixture',files=self.before,executables=[]))
        self.inputs = ['--camera',str(self.camera),'--position',str(self.position)]
        self.edits = ['--allow',self.key+'=material']

    def invoke(self,action,*args,edits=True,case=None):
        return t.main([action,str(self.source),'Cutwater',
                       *([] if action=='inspect' else [str(case or self.case)]),
                       *self.inputs,*(self.edits if edits else []),*args])

    def command(self,script,exchange,source):
        exchange.mkdir()
        fbx = exchange/'Cutwater.fbx'
        fbx.write_bytes(b'evaluated')
        t.write(exchange/'geometry.json',dict(sha256=t.sha(fbx),metresPerUnit=1,
                payload=dict.fromkeys(t.editor.keys('Cutwater'),{})))
        return nullcontext(['fake'])

    def mock_engines(self):
        def writer(origin,attempt,family,exchange,pending=None,*,wait):
            kits = attempt/'editor'/t.editor.KITS
            shutil.copytree(origin/t.editor.KITS,kits)
            dest = kits/(self.key+'.asset')
            if pending:
                shutil.copyfile(pending/dest.name,dest)
            else:
                text = dest.read_text()
                start = text.index('_typelessdata: ')+len('_typelessdata: ')+48
                dest.write_text(text[:start]+'ff'+text[start+2:])
            return dict(engine='fixture')

        for mock in (patch.object(t.isolation,'slot',return_value=nullcontext()),
                     patch.object(t.background,'command',side_effect=self.command),
                     patch.object(t.editor,'native',side_effect=writer),patch.object(t.isolation,'command'),
                     patch.object(t.subprocess,'run')):
            mock.start()
            self.addCleanup(mock.stop)

    @contextmanager
    def simulated_engines(self, fail=None):
        # Run the real transfer, batch and publication guards. Simulated costs
        # make delays in the wrong resource visible without a timer or queue.
        spans = []
        active = []
        ticks = 0

        @contextmanager
        def slot(resource, wait, *, project):
            self.assertFalse(active)
            self.assertEqual(wait,17)
            self.assertTrue(project.is_dir() and project.resolve()==project)
            start = ticks
            steps = []
            active.append((resource,steps))
            try:
                with patch.dict(t.os.environ,TRANSFER_TEST_PHASE=resource):
                    yield
            finally:
                active.pop()
                spans.append((project,resource,steps,ticks-start))

        def outside(func):
            def call(*args,**kwargs):
                nonlocal ticks
                self.assertFalse(active)
                ticks += 100
                return func(*args,**kwargs)
            return call

        def stage(origin,root,*args):
            shutil.copytree(origin/t.editor.KITS,root/t.editor.KITS)
            (root/t.editor.FBX).parent.mkdir()
            (root/'Crossing/Library').mkdir()
            return {}

        def run(cmd,**kwargs):
            nonlocal ticks
            (resource,steps), = active
            if cmd[-2:]==['check','transfer-preview']:
                self.assertEqual(cmd[2],t.isolation.__file__)
                op = 'drain' if steps else 'check'
                ticks += 1
            else:
                self.assertEqual(kwargs['env']['TRANSFER_TEST_PHASE'],resource)
                self.assertEqual(resource,'blender' if cmd==['fake'] else 'editor')
                ticks += 7
                op = 'Blender'
                if resource=='editor':
                    log = cmd[cmd.index('-logFile')+1]
                    op = log.stem
                    root = kwargs['cwd'].parent
                    report = ''
                    if op!='Import':
                        report = f'CUTWATER PASS mode={op.lower()} meshes=6\n'
                        if op=='Export':
                            report += 'sourceSHA256='+t.sha(root/t.editor.FBX)+'\n'
                            self.assertEqual(kwargs['env']['CROSSING_KIT_BASE'],','.join(
                                k+'='+t.sha(self.kits/(k+'.asset')) for k in t.editor.keys('Cutwater')))
                        for key in t.editor.keys('Cutwater'):
                            h = t.sha(root/(t.editor.KITS+key+'.asset'))
                            report += f'CUTWATER NATIVE {key} guid=a sha256={h}\n'
                    log.write_text(report)
            steps.append(op)
            if op==fail:
                raise t.subprocess.CalledProcessError(1,cmd)

        tools = dict(paths={'editor':t.sys.executable},versions={})
        with (patch.object(t.isolation,'slot',slot), patch.object(t.subprocess,'run',run),
              patch.object(t.isolation,'command',run),
              patch.object(t.background,'command',outside(self.command)),
              patch.object(t.editor,'resolve',outside(lambda *args:tools)),
              patch.object(t.editor,'stage',outside(stage)),
              patch.object(t.editor,'files',outside(t.workspace.files)),
              patch.object(t,'exchange_files',outside(t.exchange_files)),
              patch.object(t,'cohort',outside(t.cohort)),
              patch.object(t,'validate',outside(t.validate))):
            yield spans
        self.assertFalse(active)

    def test_acquired_threads_apply_to_existing_and_new_commands(self):
        for flags in ([], ["-t", "8"]):
            args = ["blender", "--background", *flags, "--python", "export.py", "--", "-t", "input"]
            with patch.dict(os.environ, MERIDIAN_JOB_WORKERS="3"):
                self.assertEqual(t.background.scheduled(args),
                    ["blender", "--background", "-t", "3", "--python", "export.py", "--", "-t", "input"])
            self.assertEqual(args[-1], "input")

    def test_transfer_leases_only_the_running_phase(self):
        with self.simulated_engines() as spans:
            request = self.invoke('inspect',edits=False)['request']
            self.assertFalse(spans)
            out = self.invoke('export','--wait','17','--expect',request,edits=False)
            again = self.invoke('reopen','--wait','17','--receipt',out['receipt'],edits=False)
            self.invoke('recover','--expect',request,'--receipt',out['receipt'],edits=False)
        first,second = Path(out['attempt']),Path(again['attempt'])
        self.assertNotEqual(first,second)
        self.assertEqual(spans,[
            (first,'blender',['check','Blender'],8),
            (first,'editor',['check','Import','drain'],9),
            (first,'editor',['check','Export','drain'],9),
            (second,'editor',['check','Verify','drain'],9)])

    def test_failure_releases_phase_without_publication(self):
        request = self.invoke('inspect',edits=False)['request']
        for fault in ('check','Blender','Import','Export','drain'):
            case = self.root/fault
            with self.subTest(fault=fault), self.simulated_engines(fault) as spans:
                with self.assertRaises(t.subprocess.CalledProcessError):
                    self.invoke('export','--wait','17','--expect',request,edits=False,case=case)
                self.assertIn(fault,spans[-1][2])
                if fault in ('Import','Export'):
                    self.assertEqual(spans[-1][2][-1],'drain')
                self.assertFalse((case/'ready').exists())
                self.assertEqual(self.before,t.workspace.files(self.source))

    def test_failed_reopen_drains_and_preserves_completed_case(self):
        request = self.invoke('inspect',edits=False)['request']
        with self.simulated_engines('Verify') as spans:
            out = self.invoke('export','--wait','17','--expect',request,edits=False)
            with self.assertRaises(t.subprocess.CalledProcessError):
                self.invoke('reopen','--wait','17','--receipt',out['receipt'],edits=False)
            self.assertEqual(spans[-1][1:],('editor',['check','Verify','drain'],9))
            self.assertFalse(list(self.case.glob('reopen-*/reopen.json')))
            self.assertEqual(t.sha(self.case/'ready/receipt.json'),out['receipt'])

    def test_readonly_inspection_and_names(self):
        result = self.invoke('inspect')
        self.assertEqual(len(result['levels']),6)
        self.assertEqual(t.workspace.files(self.source),self.before)
        self.assertFalse(self.case.exists())
        for item in ('../Bad=material','HeavyCU_LOD2=material','Cutwater_LOD2=unknown'):
            with self.assertRaises(ValueError):
                self.invoke('inspect','--allow',item)
        with self.assertRaises(ValueError):
            self.invoke('inspect','--master',str(self.position))
        with self.assertRaises(ValueError):
            self.invoke('export','--expect','wrong')
        self.assertFalse(self.case.exists())

    def test_current_masters_and_exact_native_inventory(self):
        for family, levels in [('Scout',9),('Tower',12),('PublicLift',3)]:
            plan = t.main(['inspect',str(self.source),family])
            self.assertEqual(len(plan['levels']),levels)
            self.assertEqual(set(plan['inputs']['inputs']),{family} if family=='Scout' else
                             {k+'.asset' for k in t.editor.keys(family)})
        author = self.source/t.editor.TOOLS/t.editor.AUTHORS['Tower']
        plan = t.main(['inspect',str(self.source),'Tower','--master',str(author)])
        self.assertEqual(plan['inputs']['inputs'],{'Tower':t.sha(author)})
        other = self.root/'lift'
        other.mkdir()
        for key in t.editor.keys('PublicLift'):
            shutil.copyfile(self.kits/(key+'.asset'),other/(key+'.asset'))
        args = ['inspect',str(self.source),'PublicLift','--master',str(other)]
        self.assertEqual(len(t.main(args)['levels']),3)
        (other/'PublicLift.prefab').write_bytes(b'not allowed')
        with self.assertRaisesRegex(ValueError,'native tiers'):
            t.main(args)
        (other/'PublicLift.prefab').unlink()
        (other/'PublicLiftGlass_LOD0.asset').unlink()
        with self.assertRaisesRegex(ValueError,'native tiers'):
            t.main(args)

    def test_warm_owner_one_import_clean_reopen_and_protected_inputs(self):
        self.enterContext(patch.object(t.editor,'scripts',return_value=[]))
        plan = self.invoke('inspect',edits=False)
        expected = ['--wait','17','--expect',plan['request']]
        with self.assertRaisesRegex(ValueError,'owner'):
            self.invoke('export',*expected,'--warm','--owner','other',edits=False)
        self.assertFalse(self.case.exists())
        args = [*expected,'--warm','--owner','fixture']
        slot = t.editor.warm_path(self.source,'Cutwater')
        with self.simulated_engines() as spans:
            first = self.invoke('export',*args,edits=False)
            self.invoke('export',*args,edits=False,case=self.root/'second')
            self.invoke('reopen','--receipt',first['receipt'],'--wait','17',edits=False)
            self.assertEqual([s[2][1] for s in spans],['Blender','Import','Export','Blender','Export','Verify'])
            self.assertEqual(spans[2][0],spans[4][0])
            self.assertNotEqual(spans[-1][0],spans[4][0])
            (slot/'editor'/t.editor.KITS/(self.key+'.asset')).write_bytes(b'foreign edit')
            with self.assertRaisesRegex(ValueError,'Warm project changed'):
                self.invoke('export',*args,edits=False,case=self.root/'third')
            self.assertEqual(len(spans),6)
        self.assertEqual(self.before,t.workspace.files(self.source))

    def test_interrupted_warm_project_recovers_cold(self):
        expected = ['--wait','17','--expect',self.invoke('inspect',edits=False)['request']]
        args = [*expected,'--warm','--owner','fixture']
        with self.simulated_engines('Export'), self.assertRaises(t.subprocess.CalledProcessError):
            self.invoke('export',*args,edits=False)
        with self.simulated_engines() as spans:
            with self.assertRaisesRegex(ValueError,'Interrupted'):
                self.invoke('recover',*args,edits=False)
            self.assertFalse(spans)
            restored = self.invoke('recover',*expected,edits=False)
            self.assertEqual(restored['status'],'exported')
            self.assertEqual([s[2][1] for s in spans],['Blender','Import','Export'])
        self.assertEqual(self.before,t.workspace.files(self.source))

    def test_geometry_reuse_separates_schedule_view_and_source(self):
        self.mock_engines()
        initial = self.invoke('inspect')
        out = self.invoke('export','--expect',initial['request'])
        def changed_seal(change):
            path = self.source/change
            path.parent.mkdir(parents=True,exist_ok=True)
            path.write_text('changed')
            seal = self.source/t.workspace.SEAL
            data = t.read(seal)
            data['files'] = t.workspace.files(self.source)
            seal.write_text(json.dumps(data))

        def recover(plan):
            return self.invoke('recover','--expect',plan['request'],'--receipt',out['receipt'])

        with patch.object(t.editor,'native',side_effect=AssertionError('unexpected engine')):
            changed_seal('benchmark/isolation.py')
            changed_seal('Crossing/Assets/Core/Unrelated.cs')
            self.assertEqual(self.invoke('inspect')['request'],initial['request'])
            reused = recover(initial)
            self.assertTrue(reused['provenance_changed'])
            self.assertFalse(reused['view_changed'])
            self.camera.write_bytes(b'new angle')
            other = self.invoke('inspect')
            self.assertEqual(other['geometry'],initial['geometry'])
            self.assertNotEqual(other['request'],initial['request'])
            with self.assertRaisesRegex(ValueError,'digest'):
                recover(initial)
            with self.assertRaisesRegex(ValueError,'Different inputs'):
                self.invoke('reopen','--receipt',out['receipt'])
            proof = recover(other)
            self.assertTrue(proof['view_changed'])
            self.assertEqual(proof['status'],'geometry only')
            changed_seal('Crossing/Tools/KitTransfer/Blender/cutwater_export.py')
            stale = self.invoke('inspect')
            self.assertNotEqual(stale['geometry'],initial['geometry'])
            with self.assertRaisesRegex(ValueError,'Different geometry'):
                recover(stale)

    def test_bad_paths_and_stale_context(self):
        expected = self.invoke('inspect')['request']
        for path in (self.camera,self.position):
            old = path.read_bytes()
            path.write_bytes(b'stale')
            with self.assertRaisesRegex(ValueError,'digest'):
                self.invoke('export','--expect',expected)
            path.write_bytes(old)
        link = self.root/'alias'
        link.symlink_to(self.source)
        for path in (link/'new',self.source/'new',self.root/'..'/'escape'):
            with self.assertRaises(ValueError):
                self.invoke('export','--expect',expected,case=path)
        self.assertFalse((self.source/'new').exists())

    def test_missing_and_duplicate_tiers(self):
        first = self.kits/'Cutwater_LOD0.asset.meta'
        first.write_bytes((self.kits/'Cutwater_LOD1.asset.meta').read_bytes())
        with self.assertRaisesRegex(ValueError,'Duplicate'):
            t.cohort(self.source,'Cutwater')
        first.unlink()
        with self.assertRaises(OSError):
            t.cohort(self.source,'Cutwater')

    def test_heavy_reversed_triangle(self):
        key = 'HeavyCU_LOD0'
        binary = self.root/(key+'.bin')
        prefix = struct.pack('<ii',3,3)+bytes(3*88)
        binary.write_bytes(prefix+struct.pack('<HHH',0,1,2))
        t.native_mesh(self.source,key,'Heavy',self.root)
        binary.write_bytes(prefix+struct.pack('<HHH',0,2,1))
        with self.assertRaisesRegex(ValueError,'winding'):
            t.native_mesh(self.source,key,'Heavy',self.root)

    def test_reject_unexpected_writes(self):
        for before,after in (({}, {'unlisted':1}),({'protected':1},{}),({'protected':1},{'protected':2})):
            with self.assertRaisesRegex(ValueError,'Unexpected'):
                t.editor.guard(before,after,{'declared'})

    def test_required_non_shape_change_and_reopen(self):
        self.mock_engines()
        expected = self.invoke('inspect',edits=False)['request']
        with self.assertRaisesRegex(ValueError,'observed'):
            self.invoke('export','--expect',expected,edits=False,case=self.root/'held')
        request = self.invoke('inspect')['request']
        result = self.invoke('export','--expect',request)
        ready = self.case/'ready'
        self.assertEqual(list(t.archive_files(ready/'payload')),[self.key+'.asset'])
        ok = self.invoke('reopen','--receipt',result['receipt'])
        self.assertEqual(ok['status'],'reopened')
        path = ready/'receipt.json'
        record = t.read(path)
        record['verdict'] = 'Pass'
        path.write_text(json.dumps(record))
        with self.assertRaisesRegex(ValueError,'receipt digest'):
            self.invoke('reopen','--receipt',result['receipt'])
        with self.assertRaisesRegex(ValueError,'verdict'):
            self.invoke('reopen','--receipt',t.sha(path))
        self.assertEqual(self.before,t.workspace.files(self.source))

    def test_tight_bounds_are_separate_from_swept_bounds(self):
        key = 'HeavyCU_LOD0'
        before = t.cohort(self.source,'Heavy')
        asset = self.kits/(key+'.asset')
        text = asset.read_text()
        y = text.index('_typelessdata: ')+len('_typelessdata: ')+8
        text = text[:y]+struct.pack('<f',.0008).hex()+text[y+8:]
        asset.write_text(text.replace('m_Extent: {x: 1}', 'm_Extent: {x: 1, y: 0.0004}', 1))
        after = t.cohort(self.source,'Heavy')
        self.assertEqual(before[key]['bounds'][2:],after[key]['bounds'][2:])
        with self.assertRaisesRegex(ValueError,'observed'):
            t.difference(before,after,{key:['geometry']})
        roles = t.changes('Heavy',[key+'=geometry',key+'=bounds'])
        self.assertEqual(t.difference(before,after,roles),{key:['bounds','geometry']})

    def test_required_edit_cannot_be_skipped(self):
        levels = t.cohort(self.source,'Cutwater')
        with self.assertRaisesRegex(ValueError,'Expected edits'):
            t.difference(levels,levels,{self.key:['material']})

    def test_window_plugin_meta_is_preserved_only_on_the_source(self):
        for folder in ('Crossing/Assets/Plugins','Crossing/Packages','Crossing/ProjectSettings'):
            (self.source/folder).mkdir(parents=True)
        meta = self.source/(t.editor.PLUGIN+'.meta')
        meta.write_bytes(b'original metadata')
        neighbor = meta.parent/'other.meta'
        neighbor.write_bytes(b'protected')
        copy = self.root/'clean'
        t.editor.copy_project(self.source,copy)
        self.assertFalse((copy/(t.editor.PLUGIN+'.meta')).exists())
        self.assertEqual((copy/neighbor.relative_to(self.source)).read_bytes(),b'protected')
        self.assertEqual(meta.read_bytes(),b'original metadata')
        (self.source/t.editor.PLUGIN).write_bytes(b'local binary')
        with self.assertRaisesRegex(ValueError,'unbuilt'):
            t.editor.copy_project(self.source,self.root/'refused')

    def test_optional_layout_writer_and_collision(self):
        for folder in ('Crossing/Assets/Editor','Crossing/Packages','Crossing/ProjectSettings',
                       'Crossing/Tools/KitTransfer/Editor'):
            (self.source/folder).mkdir(parents=True)
        for script in ('RidgeHeavyTransfer.cs','RidgeVertexLayout.cs'):
            (self.source/'Crossing/Tools/KitTransfer/Editor'/script).write_text('editor only')
        scripts = t.editor.stage(self.source,self.root/'authorized','Heavy')
        self.assertIn('Crossing/Assets/Editor/RidgeVertexLayout.cs',scripts)
        (self.source/'Crossing/Assets/Editor/RidgeVertexLayout.cs').write_text('existing')
        with self.assertRaisesRegex(ValueError,'Occupied'):
            t.editor.stage(self.source,self.root/'conflict','Heavy')

    def test_contaminated_or_missing_payload(self):
        self.mock_engines()
        request = self.invoke('inspect')['request']
        result = self.invoke('export','--expect',request)
        ready = self.case/'ready'
        extra = ready/'payload/other.asset'
        extra.write_bytes(b'foreign')
        with self.assertRaisesRegex(ValueError,'payload'):
            self.invoke('reopen','--receipt',result['receipt'])
        extra.unlink()
        (ready/'payload'/(self.key+'.asset')).unlink()
        with self.assertRaisesRegex(ValueError,'payload'):
            self.invoke('reopen','--receipt',result['receipt'])

    def test_interrupted_second_batch_recovery_is_idempotent(self):
        self.mock_engines()
        request = self.invoke('inspect')['request']
        self.invoke('export','--expect',request,case=self.root/'first')
        first = self.root/'first'/'ready'/'receipt.json'
        previous = t.sha(first)
        with patch.object(Path,'rename',side_effect=KeyboardInterrupt):
            with self.assertRaises(KeyboardInterrupt):
                self.invoke('export','--expect',request)
        self.assertFalse((self.case/'ready').exists())
        self.assertEqual(self.before,t.workspace.files(self.source))
        retry = self.invoke('recover','--expect',request)
        repeated = self.invoke('recover','--expect',request,'--receipt',retry['receipt'])
        self.assertEqual(repeated['status'],'already complete')
        self.assertEqual(retry['receipt'],repeated['receipt'])
        self.assertEqual(previous,t.sha(first))
        self.assertEqual(self.before,t.workspace.files(self.source))
        self.assertEqual(len(list(self.case.glob('export-*/pending/receipt.json'))),1)


class MasterExchange(unittest.TestCase):
    """Exercise the adapter on real native levels. No Blender or Editor launch."""
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.source = self.root/'author'
        self.source.mkdir(mode=0o700)
        self.kits = self.source/t.editor.KITS
        self.kits.mkdir(parents=True)
        self.exchange = self.root/'exchange'
        self.exchange.mkdir()
        self.proof = self.root/'proof.json'
        self.case = self.root/'case'
        self.key = 'PublicLift_LOD0'
        self.master = self.root/'PublicLift.blend'
        self.master.write_bytes(b'BLENDER fixture')
        self.manifest = self.master.with_suffix('.json')
        levels = ['PublicLift_LOD0','PublicLift_LOD1']
        paths = [k+'.asset' for k in levels]+['PublicLift.prefab']
        for name in paths:
            for suffix in ('','.meta'):
                src = t.ROOT/t.editor.KITS/(name+suffix)
                shutil.copyfile(src,self.kits/src.name)
        for key in levels:
            raw = t.blend.kit_buffers.native(self.kits/(key+'.asset'))
            (self.exchange/(key+'.bin')).write_bytes(raw)
        t.write(self.manifest,dict(version=1,name='PublicLift',levels=levels,
                inputs=t.workspace.files(self.source),blend_sha256=t.sha(self.master)))
        scripts = self.source/t.editor.TOOLS/'Editor'
        scripts.mkdir(parents=True)
        for name in ('RidgeBlenderMaster.cs','RidgeVertexLayout.cs'):
            shutil.copyfile(t.HERE/'Editor'/name,scripts/name)
        for name in ('Packages','ProjectSettings','Assets/Editor'):
            (self.source/'Crossing'/name).mkdir()
        self.update_proof()
        st = self.source.stat()
        t.write(self.source/t.workspace.SEAL,dict(path=str(self.source),version=1,device=st.st_dev,
                inode=st.st_ino,revision='fixture',owner='test',files=t.workspace.files(self.source),executables=[]))

    def update_proof(self,master=None):
        self.proof.write_text(json.dumps(dict(name='PublicLift',blend_sha256=t.sha(master or self.master),
                                             files=t.archive_files(self.exchange))))

    def invoke(self,action,*args,exchange=None):
        return t.main([action,str(self.source),'PublicLift',*([str(self.case)] if action!='inspect' else []),
                       '--manifest',str(self.manifest),'--exchange',str(exchange or self.exchange),
                       '--export-proof',str(self.proof),*args])

    def edit(self):
        path = self.exchange/(self.key+'.bin')
        data = bytearray(path.read_bytes())
        data[8+24] ^= 1
        path.write_bytes(data)
        changed = self.root/'edit'/self.master.name
        changed.parent.mkdir()
        changed.write_bytes(b'edited Blender fixture')
        self.update_proof(changed)
        return ['--master',str(changed),'--allow',self.key+'=color']

    def test_noop_is_engine_free_and_recoverable(self):
        with patch.object(t.editor,'batch',side_effect=AssertionError('unexpected engine')):
            plan = self.invoke('inspect')
            self.assertTrue(plan['unchanged'])
            exported = self.invoke('export','--expect',plan['request'])
            ready = self.case/'ready'
            self.assertFalse(list((ready/'payload').iterdir()))
            self.assertEqual(t.read(ready/'receipt.json')['export'],dict(engine='none',unchanged=True))
            self.assertEqual('already complete',self.invoke('recover','--expect',plan['request'],
                    '--receipt',exported['receipt'],exchange=ready/'exchange')['status'])

    def test_missing_extra_stale_and_substituted_inputs(self):
        target = self.exchange/(self.key+'.bin')
        other = self.exchange/'Extra.bin'
        target.rename(other)
        self.update_proof()
        with self.assertRaisesRegex(ValueError,'Incomplete or extra'):
            self.invoke('inspect')
        other.rename(target)
        with self.assertRaisesRegex(ValueError,'export proof'):
            self.invoke('inspect')
        self.update_proof()
        original = self.manifest.read_bytes()
        for corrupt in ('missing','duplicate','reordered','wrong_native','wrong_master'):
            data = json.loads(original)
            if corrupt=='missing':
                data['levels'].pop()
            if corrupt=='duplicate':
                data['levels'][-1] = data['levels'][0]
            if corrupt=='reordered':
                data['levels'].reverse()
            if corrupt=='wrong_native':
                data['inputs'][t.editor.KITS+'PublicLift.prefab.meta'] = '0'*64
            if corrupt=='wrong_master':
                data['blend_sha256'] = '0'*64
            self.manifest.write_text(json.dumps(data))
            with self.subTest(corrupt=corrupt),self.assertRaises(ValueError):
                self.invoke('inspect')
        self.manifest.write_bytes(original)
        args = self.edit()
        with self.assertRaisesRegex(ValueError,'export proof'):
            self.invoke('inspect')
        with self.assertRaisesRegex(ValueError,'Expected edits'):
            self.invoke('inspect',*args[:2])
        with self.assertRaisesRegex(ValueError,'Expected edits'):
            self.invoke('inspect',*args[:2],'--allow',self.key+'=uv0')
        with self.assertRaisesRegex(ValueError,'duplicate'):
            self.invoke('inspect',*args,'--allow',self.key+'=color')
        self.assertFalse(self.case.exists())

    def test_malformed_streams_and_wrong_walker_channels(self):
        target = self.exchange/(self.key+'.bin')
        original = target.read_bytes()
        for offset,fmt,value in [(0,'i',0),(-2,'H',65535),(8+28,'f',float('nan'))]:
            data = bytearray(original)
            struct.pack_into('<'+fmt,data,offset,value)
            target.write_bytes(data)
            self.update_proof()
            with self.subTest(offset=offset),self.assertRaises(ValueError):
                self.invoke('inspect','--allow',self.key+'=uv0')
        key = 'WalkerCU_LOD2'
        vertices,indices = t.blend.kit_buffers.decode(t.blend.kit_buffers.native(
            t.ROOT/t.editor.KITS/(key+'.asset')),key)
        base = t.blend.channels(key,vertices,indices)
        for role,offset in [('position',0),('normal',12),('color',24),('uv0',40),('uv1',56),('uv2',72)]:
            changed = bytearray(vertices)
            changed[offset] ^= 1
            now = t.blend.channels(key,changed,indices)
            self.assertEqual([k for k in now if now[k]!=base[k]],[role])

    def test_changed_native_cold_reopen_and_recovery(self):
        args = self.edit()
        plan = self.invoke('inspect',*args)
        self.assertEqual(plan['changed'],{self.key:['color']})
        self.assertNotEqual(plan['inputs']['inputs']['registered'],plan['inputs']['inputs']['master'])
        seen = []
        def engine(origin,root,folder,family,exchange,mode,wait):
            self.assertTrue(all((root/'Crossing/Assets/Editor'/name).exists()
                             for name in ('RidgeBlenderMaster.cs','RidgeVertexLayout.cs')))
            seen.append((mode,root))
            path = root/t.editor.KITS/(self.key+'.asset')
            if mode=='Apply':
                old,_ = t.blend.kit_buffers.decode(t.blend.kit_buffers.native(path),self.key)
                new,_ = t.blend.kit_buffers.decode((exchange/(self.key+'.bin')).read_bytes(),self.key)
                path.write_text(path.read_text().replace(old.hex(),new.hex()))
                (root/'Crossing/Library').mkdir()
            return {}
        with patch.object(t.editor,'batch',side_effect=engine):
            out = self.invoke('export',*args,'--expect',plan['request'],'--warm','--owner','test')
            ready = self.case/'ready'
            self.assertEqual(set(t.archive_files(ready/'payload')),{self.key+'.asset'})
            with patch.object(t.editor,'batch',side_effect=ValueError('cold import failed')):
                with self.assertRaisesRegex(ValueError,'cold import failed'):
                    self.invoke('reopen',*args,'--receipt',out['receipt'])
            self.assertEqual('reopened',self.invoke('reopen',*args,'--receipt',out['receipt'])['status'])
            self.assertEqual([mode for mode,_ in seen],['Apply','Verify'])
            self.assertNotEqual(seen[0][1],seen[1][1])
            self.assertEqual(out['receipt'],t.sha(ready/'receipt.json'))

    def test_exact_editor_report(self):
        plan = self.invoke('inspect',*self.edit())
        family = t.blend.family(plan['inputs'])
        for mode in ('Apply','Verify'):
            writes = int(mode=='Apply')
            lines = [f"BLENDER MASTER {k} guid={m['guid']} changed={int(k==self.key)*writes}"
                     for k,m in plan['levels'].items()]
            lines.append(f'BLENDER MASTER PASS mode={mode.lower()} meshes={len(family.levels)} changed={writes}')
            t.editor.master_result('\n'.join(lines),self.source,family,mode)
            for bad in (lines[1:],lines+[lines[0]],[lines[1]]+lines[1:],lines[:-1]):
                with self.assertRaisesRegex(ValueError,'master result'):
                    t.editor.master_result('\n'.join(bad),self.source,family,mode)


if __name__=='__main__':
    unittest.main()
