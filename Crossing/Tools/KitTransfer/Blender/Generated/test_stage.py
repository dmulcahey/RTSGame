"""Check the generated mesh probe and its compiler inputs without starting Unity."""
import hashlib
import json
from pathlib import Path
import re
import shutil
import tempfile
import unittest
from unittest.mock import patch

import stage
import blend
import projections
from contract import KEYS, read_group


class Staging(unittest.TestCase):
    # The live player has no second fixed foundation. Reject a stale
    # handoff before scheduling Unity, even when its mesh list is complete.
    def test_survey_and_field_mesh_contract(self):
        self.assertEqual(KEYS['Bridge'],['Rescue','Sill'])
        self.assertEqual([k for k in KEYS['Sections'] if k.startswith('Survey-')],
                         [f'Survey-{i}' for i in range(5)])
        with tempfile.TemporaryDirectory() as tmp:
            folder=Path(tmp)
            doc=dict(id='Bridge',shapes=[dict(key=k) for k in ('Bridge-Rescue','Bridge-Sill')],
                     nodes=[dict(parent=-1,binding='')])
            manifest=folder/'Bridge.json'
            manifest.write_text(json.dumps(doc))
            with self.assertRaisesRegex(ValueError,'Bridge binding inventory'):
                read_group(folder,'Bridge')
            doc['shapes'].append(dict(key='Bridge-ExtraFixedDeck'))
            manifest.write_text(json.dumps(doc))
            with self.assertRaisesRegex(ValueError,'Bridge output inventory'):
                read_group(folder,'Bridge')

    def test_project_includes_the_current_capacity_readers_and_builders(self):
        # Copy only source files and shader bindings into this compiler fixture.
        # The actual instrumentation and preflight still see every builder.
        def sources(base, destination):
            assets = Path('Crossing/Assets')
            def omit(directory, names):
                return [n for n in names if (Path(directory)/n).is_file() and
                        not n.endswith(('.cs', '.vfx', '.hlsl', '.shader'))]
            shutil.copytree(base/assets, destination/assets, ignore=omit)

        with tempfile.TemporaryDirectory() as tmp, patch.object(stage.kit_editor, 'copy_project', sources):
            project,extras,instrumented = stage.stage(stage.ROOT, Path(tmp))
            self.assertEqual(instrumented,{k:stage.sha(Path(tmp)/k) for k in instrumented})
            self.assertIn('Crossing/Server/HostCadence.cs',extras)
            probe = (project/'Assets/Valley/GeneratedShapes.cs').read_text()
            self.assertCountEqual(re.findall(r'\bCollect\(\s*"([^"]+)"', probe), KEYS)
            self.assertEqual(projections.check(project, cache=False)[1], 'verified')
            for name in ('Server/HostCadence.cs', 'Diagnostics/Probe.cs',
                         'Assets/Valley/Resources/Valley/ValleyRiver.shader'):
                with self.subTest(reader=name):
                    reader = project/name
                    data = (stage.ROOT/'Crossing'/name).read_bytes()
                    self.assertEqual(reader.read_bytes(), data)
                    reader.unlink()
                    with self.assertRaisesRegex(ValueError, re.escape('missing or linked reader Crossing/'+name)):
                        projections.check(project, cache=False)
                    reader.write_bytes(data)
            self.assertEqual(projections.check(project, cache=False)[1], 'verified')


class GeneratedImport(unittest.TestCase):
    # Exercise private writes with small files. The shared rights fixture pins the
    # original product, while the actual Editor and clean mesh reader own byte parity.
    def setUp(self):
        from test_transfer import fixture_import_policy, fixture_source
        self.root=Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.source=self.root/'source'
        self.source.mkdir(mode=0o700)
        self.setting=next(k for k in stage.kit_editor.workspace.EDITOR_IMPORT_WRITES if k.endswith('.asset'))
        self.unchanged_setting, = stage.workspace.EDITOR_IMPORT_WRITES - {self.setting}
        original=self.source/self.setting
        original.parent.mkdir(parents=True)
        original.write_bytes(b'sealed settings')
        unchanged=self.source/self.unchanged_setting
        unchanged.parent.mkdir(parents=True)
        unchanged.write_bytes(b'unchanged settings')
        self.generated=self.source/Path(stage.BUILDER).parent
        self.generated.mkdir(parents=True)
        for book in stage.BOOKS:
            (self.generated/(book+'.blend')).write_text(book)
        for path in stage.EXPORT_SCRIPTS.values():
            shutil.copyfile(stage.ROOT/path,self.source/path)
        fixture_source(self,'fixture','example')
        self.imported=b'imported'
        pair=stage.sha(original),hashlib.sha256(self.imported).hexdigest()
        _, _, self.committed=fixture_import_policy(self,{self.setting:pair})
        self.seal=stage.source_rights.registered_source(self.source)
        self.folder=self.root/'native'
        self.folder.mkdir(mode=0o700)
        self.job=self.folder/'editor'
        for name,data in ((self.setting,original.read_bytes()),(self.unchanged_setting,unchanged.read_bytes()),
                          (stage.PROBE,b'probe')):
            (self.job/name).parent.mkdir(parents=True,exist_ok=True)
            (self.job/name).write_bytes(data)
        self.initial={name:stage.sha(self.job/name) for name in (self.setting,self.unchanged_setting,stage.PROBE)}
        self.meta=stage.PROBE+'.meta'

    def inspect(self,**options):
        return stage.inspect_job(self.source,self.seal,self.job,self.initial,**options)

    def test_exact_import_only_after_admission(self):
        self.assertEqual(self.inspect(),self.initial)
        setting=self.job/self.setting
        setting.write_bytes(self.imported)
        with self.assertRaisesRegex(ValueError,'before generated import'):
            self.inspect()
        with self.assertRaisesRegex(ValueError,'Missing generated'):
            self.inspect(imported=True)
        (self.job/self.meta).write_bytes(b'probe metadata')
        self.assertEqual(self.inspect(imported=True)[self.setting],stage.sha(setting))
        setting.write_bytes(b'unreviewed')
        with self.assertRaisesRegex(ValueError,'Unreviewed Editor import'):
            self.inspect(imported=True)
        with self.assertRaisesRegex(ValueError,'registration'):
            stage.inspect_job(self.source,dict(self.seal,owner='wrong'),self.job,self.initial)
        with self.assertRaisesRegex(ValueError,'private path'):
            stage.background.private_path(self.source/'out')

    def test_complete_native_import_and_unchanged_reopen(self):
        clean=self.root/'clean'/'editor'
        clean.parent.mkdir(mode=0o700)
        shutil.copytree(self.job,clean)
        (self.job/self.setting).write_bytes(self.imported)
        (self.job/self.meta).write_bytes(b'probe metadata')
        (self.job/stage.HANDOFF).mkdir(parents=True)
        for name in stage.HANDOFF_FILES:
            (self.job/name).write_text(name)
        observed=self.inspect(imported=True,create_native=True)
        handoff={p:observed[p] for p in stage.HANDOFF_FILES}
        files = {Path(path).relative_to(stage.ROOT).as_posix():stage.sha(Path(path)) for path in (
            stage.__file__,stage.kit_editor.__file__,stage.source_rights.__file__,stage.background.__file__,
            stage.portable.__file__,stage.contract.__file__,stage.toolchain.__file__,*stage.isolation.SOURCES)}
        adapter = stage.adapter_identity(dict(files=files))
        for key in files:
            with self.subTest(reader=key), self.assertRaisesRegex(ValueError,'Unbound generated shape reader'):
                stage.adapter_identity(dict(files=files | {key:'0'*64}))
        producer=dict(adapter=adapter,probe='builder',versions={'editor':'current'})
        proof=dict(**producer,blender='export',source=self.initial,sourceSeal=self.registration,reopened=False,
                   imports=stage.import_pairs(self.initial,observed),handoff=handoff,
                   native={k:observed[p] for k,p in stage.NATIVE.items()})
        receipt=self.folder/'receipt.json'
        receipt.write_text(json.dumps(proof))
        name=stage.NATIVE['Bridge-Sill']
        extra=self.job/stage.HANDOFF/'extra.asset'
        extra.write_bytes(b'extra')
        with self.assertRaisesRegex(ValueError,'Unexpected editor write'):
            self.inspect(imported=True,create_native=True)
        extra.unlink()
        metadata=self.job/(name+'.meta')
        retained_metadata=metadata.read_bytes()
        metadata.unlink()
        with self.assertRaisesRegex(ValueError,'Missing generated'):
            self.inspect(imported=True,create_native=True)
        metadata.write_bytes(retained_metadata)

        # Retire fixture inputs unrelated to the handoff, leaving only the
        # imported settings and native files and their corresponding receipt.
        (self.job/stage.PROBE).unlink()
        (self.job/self.meta).unlink()
        self.assertEqual({p.relative_to(self.folder).as_posix() for p in self.folder.rglob('*') if p.is_file()},
                         {'receipt.json'} | {'editor/'+path for path in
                                            stage.HANDOFF_FILES | stage.workspace.EDITOR_IMPORT_WRITES})

        def reopen(stamp, identity, details):
            return stage.bring_native(self.folder,clean,identity,self.initial,stamp,
                                      base=self.source,seal=self.seal,**details)

        for stamp,identity in ((self.registration,'other'),('wrong','export')):
            with self.assertRaisesRegex(ValueError,'Different or incomplete'):
                reopen(stamp,identity,producer)
        for key in producer:
            with self.subTest(stale=key), self.assertRaisesRegex(ValueError,'Different or incomplete'):
                reopen(self.registration,'export',producer|{key:'stale'})
        setting=self.job/self.setting
        setting.write_bytes(b'changed after export')
        with self.assertRaisesRegex(ValueError,'Changed prior generated Editor imports'):
            reopen(self.registration,'export',producer)
        setting.write_bytes(self.imported)
        unchanged=self.job/self.unchanged_setting
        unchanged_data=unchanged.read_bytes()
        unchanged.unlink()
        with self.assertRaises(FileNotFoundError) as missing:
            reopen(self.registration,'export',producer)
        self.assertEqual(Path(missing.exception.filename),unchanged)
        unchanged.write_bytes(unchanged_data)
        receipt.write_text(json.dumps(proof | {'imports':{}}))
        with self.assertRaisesRegex(ValueError,'Changed prior generated Editor imports'):
            reopen(self.registration,'export',producer)
        receipt.write_text(json.dumps(proof | {'imports':{self.setting:[self.initial[self.setting],'0'*64]}}))
        with self.assertRaisesRegex(ValueError,'Changed prior generated Editor imports'):
            reopen(self.registration,'export',producer)
        receipt.write_text(json.dumps(proof))
        self.committed.side_effect = lambda _, path, current: (
            (stage.ROOT/path).read_bytes() if current else self.committed.return_value)
        with self.assertRaisesRegex(ValueError,'Unreviewed Editor import'):
            reopen(self.registration,'export',producer)
        self.committed.side_effect = None
        self.assertFalse((clean/stage.HANDOFF).exists())
        staged=reopen(self.registration,'export',producer)
        self.assertEqual(staged,handoff)
        before=self.initial|staged
        stage.inspect_job(self.source,self.seal,clean,before)
        (clean/self.meta).write_bytes(b'new probe metadata')
        stage.inspect_job(self.source,self.seal,clean,before,imported=True)
        (clean/name).write_bytes(b'changed')
        with self.assertRaisesRegex(ValueError,'Unexpected editor write'):
            stage.inspect_job(self.source,self.seal,clean,before,imported=True)

    def test_output_containment_before_any_write_or_launch(self):
        # Both modes share the same boundary, including unsealed recovery inputs.
        root=Path(self.enterContext(tempfile.TemporaryDirectory(dir='/private/tmp')))
        source=root/'capture'
        source.mkdir()
        link=root/'alias'
        link.symlink_to(root,target_is_directory=True)
        for mode in ('author','export'):
            argv=['blend.py',mode,str(source),'--out']
            with patch.object(blend.isolation,'preflight',side_effect=RuntimeError('eligible')), \
                    patch.object(Path,'mkdir',side_effect=AssertionError('unexpected write')):
                for parent in (source,self.source,self.generated,stage.ROOT,link):
                    dest=parent/'forbidden'
                    with self.subTest(mode=mode,parent=parent), patch.object(blend.sys,'argv',argv+[str(dest)]):
                        with self.assertRaisesRegex(ValueError,'private path'):
                            blend.main()
                with patch.object(blend.sys,'argv',argv+[str(root/'sibling')]), self.assertRaisesRegex(RuntimeError,'eligible'):
                    blend.main()

    def test_selected_masters_scripts_groups_and_actual_edits(self):
        # Ten private stand-ins exercise the actual registered input and exchange readers.
        folder=self.root/'meshes'
        folder.mkdir()
        from test_transfer import reseal
        # Minimal one-line binding records in the pinned Blender block layout.
        def block(code,data,count=1):
            return stage.portable.BLOCK.pack(code,0,len(data),count)+data
        self.enterContext(patch.object(stage.portable,'DNA',stage.digest(b'fixture')))
        self.enterContext(patch.object(stage.toolchain,'resolve',return_value=dict(versions=dict(blender='fixture'))))
        scripts={key:stage.sha(self.source/path) for key,path in stage.EXPORT_SCRIPTS.items()}
        books={}
        for book,groups in stage.BOOKS.items():
            records=[]
            count=0
            for group in groups:
                shapes=[]
                for part in KEYS[group]:
                    key=group+'-'+part
                    path=folder/(key+'.mesh')
                    path.write_bytes(key.encode())
                    shapes.append(dict(key=key,vertices=3,counts=[3],label=part,parts=[],fits=[],source=stage.sha(path)))
                doc=dict(id=group,shapes=shapes,nodes=[dict(binding=m['key']) for m in shapes])
                (folder/(group+'.json')).write_text(json.dumps(doc))
                count+=len(shapes)
                for shape in shapes:
                    # Two instances of the linked grate contribute just one mesh.
                    link=stage.digest(b'grate') if shape['key'] in ('Verge-00','Verge-03') else shape['source']
                    shape['blocks']=[dict(link=link)]
                records.append(doc)
            scene=(stage.portable.HEADER+block(b'TX\0\0',b'TXUnity bindings.json\0')+
                   block(b'DATA',json.dumps(records).encode()+b'\0')+block(b'DNA1',b'fixture')+block(b'ENDB',b'',0))
            (self.generated/(book+'.blend')).write_bytes(scene)
            unique=count-1 if book=='Verge' else count
            books[book]=dict(objects=2*count,geometry=unique,points=3*unique,triangles=unique)
        reseal(self)
        self.seal=stage.source_rights.registered_source(self.source)
        inputs=blend.inputs('export',self.generated,stage.BOOKS)
        stamp=blend.source_stamp(self.generated,inputs)
        self.assertEqual(stamp,self.registration)
        self.assertIsNone(blend.source_stamp(self.generated,{'Bridge':inputs['Bridge']}))
        result=dict(books=books,edited=[],blender='fixture')
        outputs={p.name:stage.sha(p) for p in folder.iterdir()}
        proof=dict(mode='export',sourceSeal=stamp,inputs=inputs,scripts=scripts,edits=[],result=result,outputs=outputs)

        def check(record,edits=()):
            (self.root/'result.json').write_text(json.dumps(record['result']))
            (self.root/'receipt.json').write_text(json.dumps(record))
            return stage.exchange(folder,edits,self.source,self.seal)

        self.assertEqual(check(proof),stage.sha(self.root/'receipt.json'))
        for field in ('inputs','scripts'):
            for value in (None, dict(proof[field],unexpected='0'*64),
                          proof[field]|{next(iter(proof[field])):'0'*64}):
                bad=proof.copy()
                if value is None:
                    del bad[field]
                else:
                    bad[field]=value
                with self.subTest(field=field), self.assertRaisesRegex(ValueError,'stale Blender '+field):
                    check(bad)
        # Mutate both copies of the report together, with genuine outputs.
        with self.assertRaisesRegex(ValueError,'Wrong Blender result'):
            check(proof|dict(result=result|dict(blender='bogus')))
        for field in ('objects','geometry','points','triangles'):
            false=books|{'Bridge':books['Bridge']|{field:1}}
            with self.subTest(field=field), self.assertRaisesRegex(ValueError,'Invalid Blender book result Bridge'):
                check(proof|dict(result=result|dict(books=false)))
        original=self.generated/'Wards.blend'
        original.write_bytes(stage.zstd.compress(original.read_bytes()))
        with self.assertRaisesRegex(ValueError,'stale Blender inputs'):
            check(proof)
        # A private edited copy becomes authoritative only in the next reviewed seal.
        inputs['Wards']=stage.sha(original)
        with self.assertRaisesRegex(ValueError,'stale Blender inputs'):
            check(proof)
        with self.assertRaisesRegex(ValueError,'Changed generated source master'):
            blend.source_stamp(self.generated,inputs)
        reseal(self)
        self.seal=stage.source_rights.registered_source(self.source)
        with self.assertRaisesRegex(ValueError,'Wrong Blender source workspace'):
            check(proof)
        proof['sourceSeal']=blend.source_stamp(self.generated,inputs)
        check(proof)
        script=self.generated/'geometry.py'
        script.write_bytes(b'changed')
        with self.assertRaisesRegex(ValueError,'stale Blender scripts'):
            check(proof)
        shutil.copyfile(stage.HERE/'geometry.py',script)
        group=folder/'Quays.json'
        saved=group.read_bytes()
        group.write_bytes((folder/'Homes.json').read_bytes())
        outputs[group.name]=stage.sha(group)
        with self.assertRaisesRegex(ValueError,'group inventory Quays'):
            check(proof)
        group.write_bytes(saved)
        outputs[group.name]=stage.sha(group)
        missing=books.copy()
        del missing['Wards']
        with self.assertRaisesRegex(ValueError,'Incomplete Blender books'):
            check(proof|dict(result=result|dict(books=missing)))
        with self.assertRaisesRegex(ValueError,'Invalid Blender book result Wards'):
            check(proof|dict(result=result|dict(books=books|{'Wards':books['West']})))
        key='Bridge-Sill'
        declared=proof|dict(edits=[key],result=result|dict(edited=[key]))
        with self.assertRaisesRegex(ValueError,'mesh changes'):
            check(declared,[key])
        mesh=folder/(key+'.mesh')
        original=mesh.read_bytes()
        mesh.write_bytes(b'edit')
        with self.assertRaisesRegex(ValueError,'Modified exchange'):
            check(proof)
        outputs[mesh.name]=stage.sha(mesh)
        with self.assertRaisesRegex(ValueError,'mesh changes'):
            check(proof)
        with self.assertRaisesRegex(ValueError,'declared edits'):
            check(declared)
        check(declared,[key])
        # Restore the independent Bridge control before editing only the two linked outputs.
        mesh.write_bytes(original)
        outputs[mesh.name]=stage.sha(mesh)
        linked=['Verge-00','Verge-03']
        paired=proof|dict(edits=linked,result=result|dict(edited=linked))
        with self.assertRaisesRegex(ValueError,'mesh changes'):
            check(paired,linked)
        for grate in linked:
            mesh=folder/(grate+'.mesh')
            mesh.write_bytes(b'edited shared grate')
            outputs[mesh.name]=stage.sha(mesh)
        check(paired,linked)

    def test_capture_and_stale_blender_return(self):
        # Use the real stream/layout and binding reader on one small group.
        folder=self.root/'capture'
        folder.mkdir()
        export=self.root/'export'/'meshes'
        export.parent.mkdir(mode=0o700)
        export.mkdir()
        keys=['Bridge-Rescue','Bridge-Sill']
        attrs=[dict(name=n,width=w,offset=o,stream=0,format=f) for n,w,o,f in
               [('Position',3,0,'Float32'),('Normal',3,12,'Float32'),
                ('Color',4,24,'UNorm8'),('TexCoord0',4,28,'Float32')]]
        shapes=[dict(key=k,strides=[44],indexSize=2,counts=[3],materials=['paint'],
                     attributes=attrs,vertices=3,fits=[]) for k in keys]
        doc=dict(id='Bridge',shapes=shapes,nodes=[dict(parent=i-1,binding=k) for i,k in enumerate(keys)])
        (folder/'Bridge.json').write_text(json.dumps(doc))
        for k in keys:
            (folder/(k+'.mesh')).write_bytes(bytes(3*44+6))
        names={p.name for p in folder.iterdir()}
        with patch.dict(KEYS,{'Bridge':['Rescue','Sill']},clear=True), patch.object(stage,'EXCHANGE',names):
            outputs,bindings=stage.capture(folder,None)
            self.assertEqual(bindings,2)
            self.assertEqual(outputs,{p.name:stage.sha(p) for p in folder.iterdir()})
            for p in folder.glob('*.mesh'):
                shutil.copyfile(p,export/p.name)
            (export/'Bridge.json').write_text(json.dumps(read_group(folder,'Bridge')))
            self.assertEqual(stage.capture(folder,export),(outputs,bindings))
            (export/'Bridge.json').write_text('{}')
            with self.assertRaisesRegex(ValueError,'stale Unity bindings'):
                stage.capture(folder,export)
            extra=folder/'unlisted.mesh'
            extra.write_bytes(b'unlisted')
            with self.assertRaisesRegex(ValueError,'extra capture'):
                stage.capture(folder,None)
            extra.unlink()
            (folder/'Bridge-Sill.mesh').unlink()
            with self.assertRaisesRegex(ValueError,'Incomplete'):
                stage.capture(folder,None)


if __name__ == '__main__':
    unittest.main()
