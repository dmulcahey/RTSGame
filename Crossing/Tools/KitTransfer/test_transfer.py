"""Guard and CLI tests without engines. Real batch reproduction is documented separately."""
from contextlib import contextmanager, nullcontext
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import tempfile
import unittest
from unittest.mock import patch

import transfer as t
import conifers
from Blender import masters


def copy_lod(root,source=t.ROOT):
    dest = root/t.lod.SOURCE
    dest.parent.mkdir(exist_ok=True,parents=True)
    shutil.copyfile(source/t.lod.SOURCE,dest)


def fixture_source(case, owner, revision):
    """Pin reviewed synthetic inputs independently from their private Editor copies."""
    rights = t.workspace.source_rights
    case.product_file = case.source/rights.PRODUCT_KEY
    case.product_file.parent.mkdir(exist_ok=True,parents=True)
    case.enterContext(patch.object(rights, 'PRODUCTS', case.product_file))
    case.review = case.enterContext(patch.object(rights, '_reviewed_digest'))
    case.fixture_identity = owner, revision

    def check_fixture(root, seal):
        case.assertEqual(root,case.source)
        case.assertEqual(t.sha(root/t.workspace.SEAL),case.registration)

    case.enterContext(patch('workspace_lifecycle.check_seal',check_fixture))
    return reseal(case)


def reseal(case):
    source = case.source
    products = {p.relative_to(source).as_posix(): [t.sha(p), 'fixture']
                for p in (source/'Crossing/Assets').rglob('*') if p.is_file()}
    case.product_file.write_text(json.dumps(dict(schema=1,project='Crossing',masters={},inspection={},
        protected={},products=products,sources={'fixture':dict(status='current',terms='Crossing',version='f'*40)})))
    case.review.return_value = t.sha(case.product_file)
    inputs = t.workspace.files(source)
    st, author = source.stat(), case.root.stat()
    owner, revision = case.fixture_identity
    data = dict(path=str(source),version=1,device=st.st_dev,inode=st.st_ino,revision=revision,
                owner=owner,files=inputs,executables=[],privateSources=t.workspace.source_rights.inventory_id(),
                sourceCheckout=dict(path=str(case.root),device=author.st_dev,inode=author.st_ino))
    path = source/t.workspace.SEAL
    path.write_text(json.dumps(data))
    path.chmod(0o600)
    case.registration = t.sha(path)
    return inputs


def fixture_import_policy(case, changes=None):
    workspace = t.workspace
    version = case.source/workspace.PROJECT_VERSION
    version.parent.mkdir(parents=True, exist_ok=True)
    version.write_bytes((t.ROOT/workspace.PROJECT_VERSION).read_bytes())
    policy_path = case.source/workspace.STAGE_IMPORTS
    policy_path.parent.mkdir(parents=True, exist_ok=True)
    policy = json.loads((t.ROOT/workspace.STAGE_IMPORTS).read_bytes())
    engine, = [line.split(': ', 1)[1] for line in version.read_text().splitlines()
               if line.startswith('m_EditorVersionWithRevision: ')]
    project = t.sha(version)
    # Include a legitimate earlier case for the same Editor and project.
    # Its preimages or scope must never select the checkout's control.
    key = min(workspace.EDITOR_IMPORT_WRITES)
    other = dict(engine=engine, projectVersion=project,
                 changes={key: [t.sha(version), hashlib.sha256(b'first import').hexdigest()]})
    cases = {'fixture-other-source': other, **policy['editorTests']}
    preimages = {name: t.sha(t.ROOT/name) for name in workspace.EDITOR_IMPORT_WRITES}
    entries = [entry for entry in cases.values()
               if entry['engine'] == engine and entry['projectVersion'] == project
               and {name: pair[0] for name, pair in entry['changes'].items()} == preimages]
    case.assertTrue(entries, 'Missing reviewed editor import for the checkout settings')
    entry = min(entries, key=lambda row: json.dumps(row['changes'], sort_keys=True))
    policy['editorTests'] = cases
    if changes is not None:
        cases['fixture-new-import'] = dict(entry, changes=changes)
    body = json.dumps(policy).encode()
    policy_path.write_bytes(body)
    current = case.enterContext(patch.object(workspace, '_committed_import_blob', return_value=body))
    editor, revision = engine.rstrip(')').split(' (')
    case.enterContext(patch.object(t.editor, 'resolve',
                                  return_value={'versions': {'editor': editor, 'revision': revision}}))
    return reseal(case), entry, current


def set_count(source,name,count):
    """Use an independent fixture profile to resize just one part."""
    path = source/t.lod.SOURCE
    data = t.read(path)
    row, = [r for r in data['kits'] if r['name']==name]
    profile, = [p for p in data['profiles'] if p['id']==row['profile']]
    steps = [i/count for i in reversed(range(count))]
    row['profile'] = 'test-'+name
    data['profiles'] = [p for p in data['profiles'] if p['id']!=row['profile']]
    data['profiles'].append(dict(profile,id=row['profile'],thresholds=steps,rise=steps,fall=steps,
                                 shadow=count-1,reflection=count-1,motion=[0]*count))
    path.write_text(json.dumps(data))


class Guard(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.source = self.root/'sealed'
        # A workspace is private even when the caller's shell uses umask 022.
        self.source.mkdir(mode=0o700)
        copy_lod(self.source)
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
            for i,key in enumerate(t.editor.keys(family,root=self.source)):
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
        self.before = fixture_source(self,'fixture','example')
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
                payload=dict.fromkeys(t.editor.keys('Cutwater',root=self.source),{})))
        return nullcontext(['fake'])

    def mock_engines(self):
        def writer(origin,attempt,family,exchange,pending=None,*,wait):
            kits = attempt/'editor'/t.editor.KITS
            shutil.copytree(origin/t.editor.KITS,kits)
            copy_lod(attempt/'editor',origin)
            dest = kits/(self.key+'.asset')
            if pending:
                shutil.copyfile(pending/dest.name,dest)
            else:
                text = dest.read_text()
                start = text.index('_typelessdata: ')+len('_typelessdata: ')+48
                dest.write_text(text[:start]+'ff'+text[start+2:])
            return dict(engine='fixture')

        for mock in (patch.object(t.isolation,'slot',return_value=nullcontext()),
                     patch.object(t.workspace,'idle'),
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
            copy_lod(root,origin)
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
                        names = t.editor.keys('Cutwater',root=self.source)
                        self.assertEqual(kwargs['env']['CROSSING_KIT_ORIGIN'],str(self.source))
                        report = f'CUTWATER PASS mode={op.lower()} meshes={len(names)}\n'
                        if op=='Export':
                            report += 'sourceSHA256='+t.sha(root/t.editor.FBX)+'\n'
                            self.assertEqual(kwargs['env']['CROSSING_KIT_BASE'],','.join(
                                k+'='+t.sha(self.kits/(k+'.asset')) for k in names))
                        for key in names:
                            h = t.sha(root/(t.editor.KITS+key+'.asset'))
                            report += f'CUTWATER NATIVE {key} guid=a sha256={h}\n'
                    log.write_text(report)
            steps.append(op)
            if op==fail:
                raise t.subprocess.CalledProcessError(1,cmd)

        tools = dict(paths={'editor':t.sys.executable},versions={})
        with (patch.object(t.isolation,'slot',slot), patch.object(t.subprocess,'run',run),
              patch.object(t.workspace,'idle',outside(lambda root: None)),
              patch.object(t.isolation,'command',run),
              patch.object(t.background,'command',outside(self.command)),
              patch.object(t.editor,'resolve',outside(lambda *args:tools)),
              patch.object(t.editor,'stage',outside(stage)),
              patch.object(t.editor,'inspect_editor',outside(t.editor.inspect_editor)),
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
        self.assertFalse((first/'editor').exists())
        self.assertFalse((second/'editor').exists())
        self.assertTrue((first/'Export.log').is_file())
        self.assertTrue((second/'Verify.log').is_file())
        self.assertEqual(t.read(second/'reopen.json')['receipt'],out['receipt'])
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
            self.assertTrue(next(self.case.glob('reopen-*/editor')).is_dir())
            self.assertEqual(t.sha(self.case/'ready/receipt.json'),out['receipt'])

    def test_cold_release_protects_busy_or_replaced_attempt(self):
        # The transfer owns a fresh cold copy only until publication. A later
        # reader or a replacement tree must survive even when its name matches.
        self.mock_engines()
        request = self.invoke('inspect')['request']
        with patch.object(t.workspace,'idle',side_effect=ValueError('busy')), \
                patch('sys.stderr') as error:
            out = self.invoke('export','--expect',request)
            self.assertIn('busy',str(error.write.call_args_list))
        attempt = Path(out['attempt'])
        self.assertTrue((attempt/'editor').is_dir())
        self.assertEqual(t.sha(self.case/'ready/receipt.json'),out['receipt'])
        def replace(root):
            root.rename(attempt/'old')
            (root/'Crossing').mkdir(parents=True)
        with patch.object(t.workspace,'idle',side_effect=replace), patch('sys.stderr') as error:
            t.retire_editor(attempt,attempt.stat(),(attempt/'editor').stat())
            self.assertIn('changed',str(error.write.call_args_list))
        self.assertTrue((attempt/'old').is_dir())
        self.assertTrue((attempt/'editor'/'Crossing').is_dir())
        recording = attempt/'editor'/'Crossing'/'Recordings'
        recording.mkdir()
        with patch('sys.stderr') as error:
            t.retire_editor(attempt,attempt.stat(),(attempt/'editor').stat())
            self.assertIn('Unrecognized',str(error.write.call_args_list))
        self.assertTrue(recording.is_dir())

    def test_readonly_inspection_and_names(self):
        result = self.invoke('inspect')
        self.assertEqual(set(result['levels']),set(t.editor.keys('Cutwater')))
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
        catalogue = t.lod.read(self.source)
        self.assertEqual(set(t.editor.NATIVE),{'Tower','PublicLift'})
        for family,parts in t.editor.NATIVE.items():
            plan = t.main(['inspect',str(self.source),family])
            self.assertEqual(set(plan['levels']),{k for p in parts for k in catalogue.keys(p)})
            self.assertEqual(set(plan['inputs']['inputs']),{k+'.asset' for k in t.editor.keys(family)})
        author = self.source/t.editor.TOOLS/t.editor.AUTHORS['Tower']
        plan = t.main(['inspect',str(self.source),'Tower','--master',str(author)])
        self.assertEqual(plan['inputs']['inputs'],{'Tower':t.sha(author)})
        other = self.root/'lift'
        other.mkdir()
        for key in t.editor.keys('PublicLift'):
            shutil.copyfile(self.kits/(key+'.asset'),other/(key+'.asset'))
        args = ['inspect',str(self.source),'PublicLift','--master',str(other)]
        self.assertEqual(set(t.main(args)['levels']),set(t.editor.keys('PublicLift')))
        (other/'PublicLift.prefab').write_bytes(b'not allowed')
        with self.assertRaisesRegex(ValueError,'native tiers'):
            t.main(args)
        (other/'PublicLift.prefab').unlink()
        (other/'PublicLiftGlass_LOD0.asset').unlink()
        with self.assertRaisesRegex(ValueError,'native tiers'):
            t.main(args)

    def test_retired_scout_author_is_refused_before_lease(self):
        author = self.root/'RidgeBodyGeometry.cs'
        author.write_text('historical control')
        actions = {'inspect':[], 'export':['--expect','reviewed'],
                   'recover':['--expect','reviewed','--receipt','complete'],
                   'reopen':['--receipt','complete']}
        with patch.object(t.workspace,'lease',side_effect=AssertionError('unexpected source lease')):
            for action,options in actions.items():
                case = [] if action=='inspect' else [str(self.case)]
                for master in ([],['--master',str(author)]):
                    with self.subTest(action=action,master=bool(master)):
                        with self.assertRaisesRegex(ValueError,'requires --exchange'):
                            t.main([action,str(self.source),'Scout',*case,*options,*master])
        self.assertFalse(self.case.exists())
        self.assertEqual(t.workspace.files(self.source),self.before)

    def resize(self,part,count):
        set_count(self.source,part,count)
        first = part+'_LOD0'
        template = (self.kits/(first+'.asset')).read_text()
        for path in self.kits.glob(part+'_LOD*.asset*'):
            path.unlink()
        for i in range(count):
            key = f'{part}_LOD{i}'
            (self.kits/(key+'.asset')).write_text(template.replace(first,key))
            (self.kits/(key+'.asset.meta')).write_text(f'guid: {i+100:032x}\n  mainObjectFileID: 4300000\n')

    def test_workspace_profiles_one_through_eight_and_omissions(self):
        self.master.with_name('Heavy.blend').write_bytes(b'master')
        original = t.editor.keys('Cutwater')
        for count in range(1,9):
            for family,part in [('Heavy','HeavyCU'),('Cutwater','Cutwater'),('PublicLift','PublicLift')]:
                self.resize(part,count)
                reseal(self)
                with self.subTest(family=family,count=count):
                    plan = t.main(['inspect',str(self.source),family])
                    expected = {f'{part}_LOD{i}' for i in range(count)}
                    expected.update(k for k in t.editor.keys(family) if not k.startswith(part+'_LOD'))
                    self.assertEqual(set(plan['levels']),expected)
                    self.assertEqual(set(t.editor.keys(family,root=self.source)),expected)
                    self.assertEqual(len(plan['inputs']['lod']['profiles']['test-'+part]['thresholds']),count)
            set_count(self.source,'WalkerCU',count)
            levels = tuple(f'WalkerCU_LOD{i}' for i in range(count))
            master = t.editor.BlenderMaster('WalkerCU',levels,())
            self.assertEqual(t.editor.keys(master,root=self.source),levels)
            for wrong in (levels[:-1],levels+levels[-1:],levels+('WalkerCU_LOD8',)):
                with self.assertRaisesRegex(ValueError,'tiers'):
                    t.editor.keys(master._replace(levels=wrong),root=self.source)
        self.assertEqual(t.editor.keys('Cutwater'),original)
        reseal(self)
        extra = self.kits/'Cutwater_LOD8.asset'
        extra.write_text('undeclared')
        reseal(self)
        with self.assertRaisesRegex(ValueError,'LOD inventory mismatch'):
            self.invoke('inspect')
        extra.unlink()
        (self.kits/'Cutwater_LOD6.asset').unlink()
        reseal(self)
        with self.assertRaisesRegex(ValueError,'LOD inventory mismatch'):
            self.invoke('inspect')

    def test_cutwater_binds_marine_clearances(self):
        self.mock_engines()
        path = 'Crossing/Assets/Core/RidgeCoast.cs'
        coast = self.source/path
        coast.parent.mkdir(parents=True,exist_ok=True)
        coast.write_text('class RidgeCoast { public const int FerryDistance=10250; }')
        reseal(self)
        plan = self.invoke('inspect')
        self.assertEqual(plan['inputs']['dependencies'][path],t.sha(coast))
        exported = self.invoke('export','--expect',plan['request'])
        coast.write_text('class RidgeCoast { public const int FerryDistance=10000; }')
        reseal(self)
        current = self.invoke('inspect')
        self.assertNotEqual(current['geometry'],plan['geometry'])
        with self.assertRaisesRegex(ValueError,'Wrong request digest'):
            self.invoke('recover','--expect',plan['request'],'--receipt',exported['receipt'])
        with self.assertRaisesRegex(ValueError,'Different geometry'):
            self.invoke('recover','--expect',current['request'],'--receipt',exported['receipt'])

    def test_mixed_count_cutwater_recovery_and_profile_scope(self):
        self.resize('Cutwater',8)
        reseal(self)
        plan = self.invoke('inspect',edits=False)
        request = plan['request']
        options = ['--expect',request,'--wait','17']
        with self.simulated_engines('Export'),self.assertRaises(t.subprocess.CalledProcessError):
            self.invoke('export',*options,edits=False)
        with self.simulated_engines(),patch.dict(os.environ,CROSSING_KIT_ORIGIN='/wrong'):
            export = self.invoke('recover',*options,edits=False)
            receipt = ['--receipt',export['receipt']]
            self.assertEqual(self.invoke('reopen',*receipt,'--wait','17',edits=False)['status'],'reopened')
        # An unrelated valid profile may change while the original proof still applies.
        set_count(self.source,'WalkerCU',4)
        reseal(self)
        self.assertEqual(self.invoke('inspect',edits=False)['request'],request)
        self.assertTrue(self.invoke('recover',*options,*receipt,edits=False)['provenance_changed'])
        path = self.source/t.lod.SOURCE
        data = t.read(path)
        profile, = [r for r in data['profiles'] if r['id']=='test-Cutwater']
        profile['reflection'] = 0
        path.write_text(json.dumps(data))
        reseal(self)
        current = self.invoke('inspect',edits=False)
        self.assertNotEqual(current['geometry'],plan['geometry'])
        with self.assertRaisesRegex(ValueError,'Different geometry'):
            self.invoke('recover','--expect',current['request'],*receipt,edits=False)

    def test_exchange_requires_each_declared_level_of_each_part(self):
        # Give paired kits opposing counts. A count-only or longest-prefix
        # check would accept one part's tier in place of its sibling's.
        for family in ('Heavy','Cutwater','Tower'):
            parts = t.editor.parts(family)
            set_count(self.source,parts[0],8)
            set_count(self.source,parts[1],1)
            names = t.editor.keys(family,root=self.source)
            folder = self.root/family
            folder.mkdir()
            original = parts[0]+'_LOD7'
            other = parts[1]+'_LOD7'
            if family=='Heavy':
                for key in names:
                    binary = folder/(key+'.bin')
                    binary.write_bytes(b'vertex stream')
                    t.write(folder/(key+'.bounds.json'),dict(key=key,sha256=t.sha(binary)))
                    (folder/(key+'.png')).touch()
                    if key.endswith('_LOD0'):
                        (folder/(key+'_back.png')).touch()
            elif family=='Cutwater':
                mesh = folder/'Cutwater.fbx'
                mesh.write_bytes(b'fixture')
                payload = dict.fromkeys(names,{})
                t.write(folder/'geometry.json',dict(sha256=t.sha(mesh),payload=payload,metresPerUnit=1))
            else:
                for key in names:
                    (folder/(key+'.asset')).touch()
            t.exchange_files(folder,family,root=self.source)
            if family=='Cutwater':
                payload[other] = payload.pop(original)
                (folder/'geometry.json').write_text(json.dumps(dict(sha256=t.sha(mesh),payload=payload,
                                                                   metresPerUnit=1)))
            else:
                for path in folder.glob(original+'.*'):
                    path.rename(folder/path.name.replace(original,other))
            with self.subTest(family=family),self.assertRaises(ValueError):
                t.exchange_files(folder,family,root=self.source)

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
            reseal(self)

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

    def test_clean_import_starts_at_current_settings_and_rejects_other_writes(self):
        for key in t.workspace.EDITOR_IMPORT_WRITES:
            target = self.source/key
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes((t.ROOT/key).read_bytes())
        _, entry, _ = fixture_import_policy(self)
        before={key:t.sha(self.source/key) for key in entry['changes']}
        after={key:pair[1] for key,pair in entry['changes'].items()}
        alternative = {key:hashlib.sha256(key.encode()).hexdigest() for key in before}
        fixture_import_policy(self, {key:[value,alternative[key]] for key,value in before.items()})
        seal = t.workspace.source_rights.registered_source(self.source)

        def review(pairs):
            t.editor.require_reviewed_imports(self.source, seal, pairs)

        expected = {key:tuple(pair) for key,pair in entry['changes'].items()}
        self.assertEqual(t.editor.guard(before,after,set(),review_imports=review), expected)
        self.assertEqual(t.editor.guard(before,alternative,set(),review_imports=review),
                         {key:(value,alternative[key]) for key,value in before.items()})
        first, second = sorted(before)
        with self.assertRaisesRegex(ValueError,'Unreviewed Editor import'):
            t.editor.guard(before,{first:after[first],second:alternative[second]},set(),review_imports=review)
        for key in before:
            self.assertEqual(t.editor.guard(before,before | {key:after[key]},set(),review_imports=review),
                             {key:expected[key]})
        for key in before:
            for side in (before,after):
                with self.subTest(key=key), patch.dict(side,{key:'0'*64}):
                    with self.assertRaisesRegex(ValueError,'Unexpected editor write|Unreviewed Editor import'):
                        t.editor.guard(before,after,set(),review_imports=review)

    def test_reject_unexpected_writes(self):
        for before,after in (({}, {'unlisted':1}),({'protected':1},{}),({'protected':1},{'protected':2})):
            with self.assertRaisesRegex(ValueError,'Unexpected'):
                t.editor.guard(before,after,{'declared'})

    def test_incomplete_scan_cannot_commit_a_partial_observation(self):
        for close_early in (False, True):
            with self.subTest(close=close_early), self.assertRaisesRegex(ValueError,'Incomplete source'):
                with t.workspace.source_entries(self.source) as (rows, _):
                    next(rows)
                    if close_early:
                        rows.close()
            self.assertIsNone(next(rows,None))
        self.assertEqual(self.before,t.workspace.files(self.source))

    def test_private_first_import_cannot_approve_packaged_content(self):
        # Exercise real reads of a temporary settings pair. The production
        # import pairs are checked separately against the current checkout.
        key = next(k for k in t.workspace.EDITOR_IMPORT_WRITES if k.endswith('.asset'))
        value = self.source/key
        value.parent.mkdir(parents=True)
        value.write_bytes(b'fixture settings')
        imported = b'fixture import'
        pair = t.sha(value), hashlib.sha256(imported).hexdigest()
        original, _, committed = fixture_import_policy(self, {key:pair})
        value.write_bytes(imported)
        observed, changed = t.editor.inspect_editor(self.source,self.source)
        self.assertEqual(changed,{key:pair})
        self.assertEqual(observed,original|{key:pair[1]})
        committed.side_effect = lambda _, path, current: (
            (t.ROOT/path).read_bytes() if current else committed.return_value)
        with self.assertRaisesRegex(ValueError,'Unreviewed Editor import'):
            t.editor.inspect_editor(self.source,self.source)
        with self.assertRaisesRegex(ValueError,'Only reviewed import'):
            t.editor.inspect_editor(self.source,self.source,outputs={key})
        with self.assertRaisesRegex(ValueError,'reviewed product'):
            t.workspace.files(self.source)
        with self.assertRaisesRegex(ValueError,'packaged product'):
            t.workspace.source_rights.require_products(observed)
        with self.assertRaisesRegex(ValueError,'reviewed product'):
            t.workspace.source_rights.check_exports([(key,pair[1],value)])
        committed.side_effect = None
        value.write_bytes(b'foreign')
        with self.assertRaisesRegex(ValueError,'Unreviewed Editor import'):
            t.editor.inspect_editor(self.source,self.source)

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


class ConiferStudy(unittest.TestCase):
    """Cheap KitTransfer controls. Revisit on packed format or study changes.
    A refreshed companion alone must never excuse an unrelated replacement.
    """

    def test_bound_inventory_and_immutable_history(self):
        originals = conifers.PROJECT/'SourceAssets/Conifers'
        retained = conifers.study(originals, originals)
        self.assertEqual(18, len(retained))
        self.assertEqual(set(conifers.current()), {key+'.asset' for tree in conifers.TREES
                                                  for key in t.lod.read().keys(tree)})
        with tempfile.TemporaryDirectory() as folder:
            archive = Path(folder)/'SourceAssets/Conifers'
            shutil.copytree(originals, archive)
            tree = conifers.TREES[0]
            path = archive/(tree+'_LOD0.asset')
            path.write_bytes(path.read_bytes()+b'\n')
            with patch.object(conifers, 'PROJECT', Path(folder)):
                with self.assertRaisesRegex(ValueError, 'Changed historical'):
                    conifers.current()
                path.unlink()
                with self.assertRaisesRegex(ValueError, 'Incomplete historical'):
                    conifers.current()

    def test_unrelated_prefix_stale_master_and_unverified_replacement(self):
        # Substitute one valid stream after binding to exercise the independent
        # prefix and replacement checks on otherwise consistent registrations.
        native = t.blend.kit_buffers.native
        def replace(key, other):
            path = conifers.KITS/(key+'.asset')
            wrong = native(conifers.KITS/(other+'.asset'))
            return patch.object(t.blend.kit_buffers, 'native',
                    side_effect=lambda p: wrong if p == path else native(p))
        with replace('FirSlim_LOD0', 'Larch_LOD0'):
            with self.assertRaisesRegex(ValueError, 'Needle study changed: FirSlim_LOD0'):
                conifers.current()
        # Same bark role, wrong master. A material failure would leave
        # the independent proof check untested.
        for tree, other in (('Fir', 'FirWide'), ('FirWide', 'Fir'), ('LarchWide', 'FirWide')):
            key = tree+'_LOD0'
            with replace(key, other+'_LOD0'):
                with self.assertRaisesRegex(ValueError, 'Unverified conifer replacement: '+tree+'$'):
                    conifers.current()
        with patch.dict(conifers.REBUILT, {'Unrelated': 'invalid'}):
            with self.assertRaisesRegex(ValueError, 'Unknown conifer replacement'):
                conifers.current()
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder).resolve()
            shutil.copyfile(masters.MASTERS/'Fir.json', path/'Fir.json')
            shutil.copyfile(masters.MASTERS/'FirWide.blend', path/'Fir.blend')
            with patch.object(masters, 'MASTERS', path):
                with self.assertRaisesRegex(ValueError, 'Fir companion is stale'):
                    conifers.current()

    def test_bark_and_needle_channels_by_family(self):
        buffers = t.blend.kit_buffers
        policies = t.lod.read()
        for tree in conifers.TREES:
            bark, needle = (3, 5) if tree in ('Fir', 'FirWide', 'LarchWide') else (0, 2)
            for key in policies.keys(tree):
                vertices, faces = buffers.decode(buffers.native(conifers.KITS/(key+'.asset')), key)
                kinds = [v for v, in struct.iter_unpack('<40xf', vertices)]
                self.assertEqual(set(kinds), {bark, needle}, key)
                conifers.foliage(key, vertices, faces)
                root = kinds.index(bark)*buffers.stride(key)
                # Legacy bark must stay untagged. The scanned bark cannot
                # inherit wind, needle UVs or a field-works alpha selector.
                for offset, value in ((27, 3), (28, .5), (32, .5), (36, .5), (40, 3-bark)):
                    with self.subTest(key=key, offset=offset):
                        bad = bytearray(vertices)
                        struct.pack_into('B' if offset == 27 else '<f', bad, root+offset, value)
                        with self.assertRaisesRegex(ValueError, 'Invalid packed'):
                            conifers.foliage(key, bad, faces)
                # Opposite signs and swapping the two foliage samplers
                # must fail even when the four packed values are finite.
                leaf = kinds.index(needle)*buffers.stride(key)
                for value in (-needle, 2 if needle == 5 else 5):
                    bad = bytearray(vertices)
                    struct.pack_into('<f', bad, leaf+40, value)
                    with self.assertRaisesRegex(ValueError, 'Invalid packed'):
                        conifers.foliage(key, bad, faces)
                if needle == 5:
                    # One texel beyond each actual chart extremum still
                    # lies inside [0,1]. Test both axes at every level.
                    for lane in (32, 36):
                        values = [struct.unpack_from('<f', vertices, i*buffers.stride(key)+lane)[0]
                                  for i, kind in enumerate(kinds) if kind == needle]
                        for value in (min(values)-1/2048, max(values)+1/2048):
                            bad = bytearray(vertices)
                            struct.pack_into('<f', bad, leaf+lane, value)
                            with self.assertRaisesRegex(ValueError, 'Outside native twig UV'):
                                conifers.foliage(key, bad, faces)

    def test_packed_needle_controls(self):
        key = 'Fir_LOD0'
        buffers = t.blend.kit_buffers
        vertices, faces = buffers.decode(buffers.native(conifers.KITS/(key+'.asset')), key)
        conifers.foliage(key, vertices, faces)
        first = next(i for i, (kind,) in enumerate(struct.iter_unpack('<40xf', vertices)) if kind == 5)
        for offset, value in [(28, float('nan')), (32, -1), (36, 2), (40, 1)]:
            bad = bytearray(vertices)
            struct.pack_into('<f', bad, first*buffers.stride(key)+offset, value)
            with self.assertRaisesRegex(ValueError, 'Invalid packed'):
                conifers.foliage(key, bad, faces)
        with self.assertRaisesRegex(ValueError, 'Invalid conifer index'):
            conifers.foliage(key, vertices, b'\xff'*6)
        with self.assertRaisesRegex(ValueError, 'Collapsed needle UV'):
            conifers.foliage(key, vertices, struct.pack('<3H', first, first, first))
        bark = next(i for i, (kind,) in enumerate(struct.iter_unpack('<40xf', vertices)) if kind == 3)
        with self.assertRaisesRegex(ValueError, 'Mixed bark and needle'):
            conifers.foliage(key, vertices, struct.pack('<3H', first, first, bark))
        still = bytearray(vertices)
        for offset in range(28, len(still), buffers.stride(key)):
            struct.pack_into('<f', still, offset, 0)
        with self.assertRaisesRegex(ValueError, 'Missing bark, needles or wind'):
            conifers.foliage(key, still, faces)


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
        levels = list(t.lod.read().keys('PublicLift'))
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
        copy_lod(self.source)
        scripts = self.source/t.editor.TOOLS/'Editor'
        scripts.mkdir(parents=True)
        for name in ('RidgeBlenderMaster.cs','RidgeVertexLayout.cs'):
            shutil.copyfile(t.HERE/'Editor'/name,scripts/name)
        for name in ('Packages','ProjectSettings','Assets/Editor'):
            (self.source/'Crossing'/name).mkdir()
        self.update_proof()
        fixture_source(self,'test','fixture')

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
        # Give the checkout a real policy source. A no-op never consults it.
        policy = self.source/t.workspace.STAGE_IMPORTS
        policy.parent.mkdir(parents=True, exist_ok=True)
        policy.write_bytes((t.ROOT/t.workspace.STAGE_IMPORTS).read_bytes())
        reseal(self)
        with patch.object(t.editor,'batch',side_effect=AssertionError('unexpected engine')):
            plan = self.invoke('inspect')
            self.assertTrue(plan['unchanged'])
            exported = self.invoke('export','--expect',plan['request'])
            ready = self.case/'ready'
            self.assertFalse(list((ready/'payload').iterdir()))
            result = t.read(ready/'receipt.json')
            self.assertEqual(result['export'],dict(engine='none',unchanged=True))
            self.assertNotIn(t.workspace.STAGE_IMPORTS, result['request']['dependencies'])
            self.assertNotIn('workspace.py', result['request']['adapter'])
            self.assertEqual('already complete',self.invoke('recover','--expect',plan['request'],
                    '--receipt',exported['receipt'],exchange=ready/'exchange')['status'])

    def test_registered_scout_mount_refuses_changed_bearing(self):
        original_kits = masters.KITS
        name = 'ScoutMountCU'
        for path in original_kits.glob(name+'*'):
            shutil.copyfile(path,self.kits/path.name)
        for path in original_kits.parent.glob('RidgeWorks.mat*'):
            shutil.copyfile(path,self.kits.parent/path.name)
        prefab = self.kits/(name+'.prefab')
        original = prefab.read_text()
        policies = t.lod.read(self.source)
        with patch.object(masters,'ROOT',self.source), patch.object(masters,'KITS',self.kits):
            plan = masters.setup(name,policies)
            masters.bind(plan,masters.MASTERS)
            bearing, = [node for node in plan['nodes'] if node['name']=='Bearing']
            self.assertEqual(bearing['position'],[0,.10306035,-.008940203])
            self.assertEqual(bearing['rotation'],[0,0,0,1])
            self.assertEqual(bearing['scale'],[1,1,1])
            changed = original.replace('y: 0.10306035','y: 0.15306035')
            self.assertNotEqual(changed,original)
            prefab.write_text(changed)
            with self.assertRaisesRegex(ValueError,'companion is stale'):
                masters.bind(masters.setup(name,policies),masters.MASTERS)

    def test_private_changed_kit_cannot_redefine_the_source_or_siblings(self):
        root = self.root/'editor'
        family = t.editor.BlenderMaster('PublicLift',tuple(t.lod.read(self.source).keys('PublicLift')),
                                        (self.key,))
        current = t.editor.KITS+self.key+'.asset'
        t.editor.copy_project(self.source,root)
        before, _ = t.editor.inspect_editor(self.source,root,family)
        path = root/current
        path.write_bytes(path.read_bytes()+b'\n')
        observed, changes = t.editor.inspect_editor(self.source,root,family,before=before,outputs={current})
        self.assertEqual(changes,{current:(before[current],t.sha(path))})
        with self.assertRaisesRegex(ValueError,'reviewed product'):
            t.workspace.files(root)
        with self.assertRaisesRegex(ValueError,'Unexpected editor write'):
            t.editor.inspect_editor(self.source,root,family,before=observed)
        with self.assertRaisesRegex(ValueError,'Outside private kit scope'):
            t.editor.inspect_editor(self.source,root,family,before=before,outputs={t.lod.SOURCE})
        with self.assertRaisesRegex(ValueError,'Outside private kit scope'):
            t.editor.inspect_editor(self.source,root,family._replace(changed=()),before=before,outputs={current})
        (root/t.lod.SOURCE).write_bytes(b'unapproved')
        with self.assertRaisesRegex(ValueError,'Unexpected editor write'):
            t.editor.inspect_editor(self.source,root,family,before=before,outputs={current})

    def test_registered_prefab_requires_matching_policy_and_exact_transitions(self):
        plan = self.invoke('inspect')
        self.assertEqual(set(plan['inputs']['lod']['kits']),{'PublicLift'})
        self.assertNotIn(t.lod.SOURCE,plan['inputs']['dependencies'])
        path = self.source/t.lod.SOURCE
        data = t.read(path)
        ident = t.lod.read(self.source).policy('PublicLift')['id']
        profile, = [r for r in data['profiles'] if r['id']==ident]
        profile['motion'][0] = (profile['motion'][0]+1)%3
        path.write_text(json.dumps(data))
        reseal(self)
        self.assertNotEqual(self.invoke('inspect')['geometry'],plan['geometry'])
        for item in ('thresholds','rise','fall'):
            profile[item][0] = .99
        path.write_text(json.dumps(data))
        reseal(self)
        with self.assertRaisesRegex(ValueError,'Changed LOD binding'):
            self.invoke('inspect')

    def test_registered_walker_variable_manifest_and_payload(self):
        name = 'WalkerFS'
        original = t.lod.read().keys(name)[-1]
        source = t.ROOT/t.editor.KITS
        asset = (source/(original+'.asset')).read_text()
        meta = (source/(original+'.asset.meta')).read_text()
        guid = next(line.split()[1] for line in meta.splitlines() if line.startswith('guid:'))
        master = self.root/(name+'.blend')
        master.write_bytes(b'BLENDER variable test fixture')
        manifest = master.with_suffix('.json')
        exchange = self.root/name
        exchange.mkdir()
        command = ['inspect',str(self.source),name,'--manifest',str(manifest),'--exchange',str(exchange),
                   '--export-proof',str(self.proof)]
        for count in range(1,9):
            set_count(self.source,name,count)
            key = f'{name}_LOD{count-1}'
            path = self.kits/(key+'.asset')
            path.write_text(asset.replace(original,key))
            (self.kits/(key+'.asset.meta')).write_text(meta.replace(guid,f'{count:032x}'))
            (exchange/(key+'.bin')).write_bytes(t.blend.kit_buffers.native(path))
            reseal(self)
            files = t.read(self.source/t.workspace.SEAL)['files']
            inputs = {p:h for p,h in files.items() if p.startswith(t.editor.KITS+name+'_LOD')}
            levels = list(t.lod.read(self.source).keys(name))
            manifest.write_text(json.dumps(dict(version=1,name=name,levels=levels,inputs=inputs,
                                                blend_sha256=t.sha(master))))
            self.proof.write_text(json.dumps(dict(name=name,blend_sha256=t.sha(master),
                                                  files=t.archive_files(exchange))))
            with self.subTest(count=count):
                self.assertEqual(list(t.main(command)['levels']),levels)
        (exchange/(levels[3]+'.bin')).unlink()
        with self.assertRaisesRegex(ValueError,'Incomplete or extra'):
            t.main(command)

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
