"""Exercise the real diagnostic transforms and ownership checks without a player.

The Atlas owner keeps this small source fixture with the shader and Watch tests.
Revisit when the SDK changes workspace registration or adds a diagnostic reader.
No acquisition, Unity run or historical driver execution.
"""
from contextlib import redirect_stderr
from hashlib import sha256
from io import StringIO
import fcntl
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
from uuid import uuid4

if __package__:
    from . import stage
else:
    import stage
import workspace as ws
import workspace_lifecycle as life

HERE = Path(__file__).resolve().parent

# Public search tokens for the text transforms. This deliberately uncompilable
# input has no historical script, capture data or usable diagnostic behavior.
SPECTATOR_TOKENS = b'''#error Synthetic text-transform fixture
            Save("menu");
                File.WriteAllBytes(root+"/"+label+".jpg",image.EncodeToJPG(95));
if(photo.Item1=="plate"){
            foreach(var c in cameras)if(c.enabled&&c.targetTexture!=null)
var originalMap=Resources.Load<Texture2D>("Valley/metal_plate_02_Diffuse");
                Debug.Log($"PASS transit {tag} hull #{gun} retained; open water, exact stop and moving wake");
                int flyPeak=0;
            IEnumerator Battle(){
foreach(int seat in new[]{0,1})
new[]{false,true}
d.ShotTestHeavy(seat,ox+side*3450,y,false,false)
d.ShotTestHeavy(1-seat,ox-side*3450,y,false,lethal)
string scene=(lethal?"loss":"hit")+seat;
                var v=desk.Report!;
                if(lethal){
("Battle",Battle())
'''


def snapshot(root):
    return {str(p.relative_to(root)): (p.lstat().st_ino, p.lstat().st_mtime_ns,
                                     sha256(p.read_bytes()).digest() if p.is_file() and not p.is_symlink() else None)
            for p in root.rglob('*')}


class Overlay(unittest.TestCase):
    def setUp(self):
        self.base = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.source = HERE.parents[2]
        source_root = self.source.parent
        if os.path.lexists(source_root/ws.SEAL):
            source_registry = life.home(create=False)
            registered_source = ws.source_rights.registered_source

            def authenticate_source(root):
                if root != source_root:
                    return registered_source(root)
                # Read the launcher's registration for its own source only.
                with patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(source_registry)):
                    return registered_source(root)

            self.enterContext(patch.object(ws.source_rights, 'registered_source', authenticate_source))
        self.registry = self.base/'registry'
        self.registry.mkdir(mode=0o700)
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.registry)))
        self.prepared = self.base/'prepared'
        self.root = self.base/'other-owned-project'
        self.owner = uuid4().hex
        self.external = self.base/'sensitive'
        self.external.write_bytes(b'untouched')

    def layer(self, filename, entries):
        layer = self.base/filename
        layer.write_text(json.dumps({key:dict(before=before,after=ws.sha(data),file=data.name)
                                     for key,before,data in entries}))
        return layer

    def seal(self, mode='watch', lod=False, layers=()):
        # Select the same production input bytes as workspace creation, without a Git
        # checkout, Editor, scheduler, system process inspection or private registry.
        sources, templates, policy = stage.watch_inputs(lod,mode)
        keys = {*sources,*templates.values(),*policy,*stage.dependencies(mode)}
        keys.update(stage.ASSETS+'Client/'+name+'.cs' for name in
                    ('WatchDiagnostics','WatchReplayDiagnostics','WatchReadbacks','WatchReadbackOrder'))
        keys.update(k+'.meta' for k in tuple(keys) if k.startswith(stage.ASSETS))
        initial = {k:ws.sha(ws.ROOT/k) for k in keys if (ws.ROOT/k).is_file()}
        steps, files, _ = ws.source_plan([*layers,self.prepared/'overlay.json'],(),initial)
        paths = {k:ws.ROOT/k for k in initial}
        paths.update({k:p for k,p,_,_ in steps})
        self.root.mkdir(mode=0o700)
        for key in files:
            dst = self.root/key
            dst.parent.mkdir(exist_ok=True,parents=True)
            dst.write_bytes(paths[key].read_bytes())
        self.identity = uuid4().hex
        info = self.root.stat()
        record = dict(version=1, owner=self.owner, path=str(self.root), device=info.st_dev, inode=info.st_ino)
        seal = dict(**record, files=files, revision='1'*40, executables=[],
                    changes=[[k,b,a] for k,_,b,a in steps],
                    lifecycle=dict(home=str(self.registry),id=self.identity))
        seal['privateSources'] = ws.source_rights.inventory_id()
        (self.root/ws.SEAL).write_text(json.dumps(seal))
        allocated = sum((self.root/key).stat().st_blocks * 512 for key in files)
        self.state = dict(**record, id=self.identity, retention='held', consumers={}, reserve=0,
                          allocated=allocated, failures=0, workloads=0,
                          status='ready',seal=ws.sha(self.root/ws.SEAL))
        (self.registry/'gate').touch(mode=0o600)
        pin = self.registry/(self.identity+'.pin')
        pin.touch(mode=0o600)
        self.state['pin'] = [pin.stat().st_dev,pin.stat().st_ino]
        life._save(self.registry,self.state)
        self.sealed = seal

    def prepare(self, *, lod=False, mode='watch', layers=(), embed=None):
        stage.prepare_watch(self.source,self.prepared,layers,mode=mode,lod=lod,embed=embed)
        self.seal(mode,lod,layers)

    def attach(self, **args):
        return stage.attach_watch(self.root/'Crossing',self.prepared,self.owner,**args)

    def refuse(self, action, reason=None):
        before = snapshot(self.base)
        if reason is None:
            error = self.assertRaises((ValueError, OSError, SystemExit))
        else:
            error = self.assertRaisesRegex(ValueError, reason)
        with error:
            action()
        self.assertEqual(snapshot(self.base),before)
        self.assertEqual(self.external.read_bytes(),b'untouched')

    def test_watch_recreation_and_owned_scale_input(self):
        self.prepare()
        before = snapshot(self.root)
        out = self.attach()
        self.assertEqual(out, self.root/ws.STAGED)
        self.assertEqual(out.read_bytes(),(self.prepared/ws.STAGED).read_bytes())
        self.assertEqual(set(json.loads(out.read_bytes())),stage.watch_paths())
        self.assertEqual({k:v for k,v in snapshot(self.root).items() if k in before},before)
        self.assertTrue(ws.verify(self.root,self.sealed,staged=ws.sha(out))['verified'])
        self.refuse(self.attach)
        project = self.root/'Crossing'
        with patch.object(ws,'ROOT',self.root):
            with stage.attached_watch(project,self.owner):
                self.assertTrue((project/'Assets/Client/WatchScale.cs').is_file())
            self.refuse(lambda: self.enterContext(stage.attached_watch(project,'x')))
            self.state['owner'] = uuid4().hex
            life._save(self.registry,self.state)
            self.refuse(lambda: self.enterContext(stage.attached_watch(project,self.owner)))
            self.state['owner'] = self.owner
            life._save(self.registry,self.state)
            out.write_text('{}')
            self.refuse(lambda: self.enterContext(stage.attached_watch(project,self.owner)))
        again = self.base/'again'
        stage.prepare_watch(self.source,again)
        for p in self.prepared.rglob('*'):
            if p.is_file():
                self.assertEqual(p.read_bytes(),(again/p.relative_to(self.prepared)).read_bytes())

    def test_live_sequence_checks_registration_and_imported_metadata(self):
        import watch_stops
        self.prepare()
        player = self.base/'player'
        player.write_bytes(b'test backend')
        folder = self.base/'output'
        folder.mkdir()
        def bind():
            return watch_stops.bind(folder,self.base/'request','b'*64,player,self.root,ws.sha(player))
        marker = self.root/ws.STAGED
        with patch.object(watch_stops, '_bind_sequence',return_value='validated') as begin:
            marker.parent.mkdir(mode=0o700)
            marker.write_bytes((self.prepared/ws.STAGED).read_bytes())
            self.refuse(bind)
            begin.assert_not_called()
            marker.unlink()
            marker.parent.rmdir()
            self.attach()
            self.assertEqual(bind(),'validated')
            begin.assert_called_once()
            begin.reset_mock()
            meta = self.root/'Crossing/Assets/Client/WatchSequence.cs.meta'
            meta.write_bytes(meta.read_bytes()+b'\n')
            self.refuse(bind)
            begin.assert_not_called()
            self.assertFalse(list(folder.iterdir()))

    def test_shader_preimage_and_diagnostic_layers(self):
        # Inspect independent production anchors and their live diagnostic consumers.
        # The source receipt by itself cannot establish that the hook took effect.
        self.prepare()
        changes = json.loads((self.prepared/'overlay.json').read_bytes())
        channels = {
            'Valley/Resources/Valley/ValleySurface.shader':
                (b'half4 Fragment(Varying i)',b'float3 atlasIrradiance=lit;'),
            'Valley/Resources/Valley/RidgeGlass.shader':
                (b'guide += bounce *',b'float3 reflectionTerm=env*reflected*scale + atlasInternal*k;'),
            'Walkers/Resources/WalkerSurface.hlsl':
                (b'half4 WalkerFragment(WalkerVarying i)',b'float3 atlasAmbient = f.paint * atlasSky;'),
        }
        for rel,(anchor,hook) in channels.items():
            key = 'Crossing/Assets/'+rel
            original = (ws.ROOT/key).read_bytes()
            instrumented = (self.root/key).read_bytes()
            self.assertEqual(original.count(anchor),1)
            self.assertNotIn(hook,original)
            self.assertEqual(instrumented.count(hook),1)
            self.assertIn(b'return AtlasDebug(',instrumented)
            self.assertEqual((self.prepared/'AtlasInspection'/Path(key).name).read_bytes(),original)
            self.assertEqual(changes[key],dict(before=sha256(original).hexdigest(),
                                               after=sha256(instrumented).hexdigest(),file=key))
        self.attach()

    def test_lod_and_mismatched_modes(self):
        self.prepare(lod=True)
        self.refuse(self.attach)
        self.refuse(lambda: self.attach(mode='effects'))
        marker = self.attach(lod=True)
        self.assertEqual(set(json.loads(marker.read_bytes())), stage.watch_paths(True))
        self.assertIn('WatchLod.Submitted', (self.root/stage.ASSETS/stage.LOD_COMPANY).read_text())

    def test_wrong_identity_and_occupied_destination(self):
        self.prepare()
        self.refuse(lambda: stage.attach_watch(self.root/'Crossing',self.prepared,'another'))
        self.refuse(lambda: stage.attach_watch(self.root/'Crossing',self.prepared,''))
        self.state['owner'] = uuid4().hex
        life._save(self.registry,self.state)
        self.refuse(self.attach)
        self.state.update(owner=self.owner,consumers={'busy':{}})
        life._save(self.registry,self.state)
        self.refuse(self.attach)
        self.state.update(consumers={})
        life._save(self.registry,self.state)
        directory = self.root/'AtlasInspection'
        directory.mkdir()
        (directory/'staged.json').hardlink_to(self.external)
        self.refuse(self.attach)

    def test_wrong_layer_or_configuration(self):
        key = stage.ASSETS+next(iter(stage.WATCH_SHADERS))
        bad = self.layer('old.json',[(key,'0'*64,self.external)])
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,[bad]))
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,mode='assembly',lod=True))
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,mode='unused'))
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,mode='effects',embed=self.external))
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,mode='inspection'))
        self.refuse(lambda: stage.patch('unchanged','absent','new'))
        self.refuse(lambda: stage.patch('a a','a','new'))
        with patch.object(ws.source_rights,'check_exports',side_effect=ValueError('protected')) as rights:
            self.refuse(lambda: stage.prepare_watch(self.source,self.prepared))
            rights.assert_called_once()
        with redirect_stderr(StringIO()):
            for argv in [[],['--watch'],['--refresh'],['--watch','--prepare',str(self.prepared),'--owner','x'],
                         ['--watch','--effects','--prepare',str(self.prepared)],
                         ['--watch','--attach',str(self.prepared)],
                         ['--watch','--prepare',str(self.prepared),'--prepare',str(self.base/'other')]]:
                with self.subTest(args=argv):
                    self.refuse(lambda: stage.main([str(self.source),*argv]))

    def test_links_and_escape_on_preparation(self):
        up = self.base/'directory'
        up.mkdir(mode=0o700)
        alias = self.base/'alias'
        alias.symlink_to(up,target_is_directory=True)
        for dest in (alias/'output',up/'..'/'output',self.external):
            self.refuse(lambda: stage.prepare_watch(self.source,dest))
        key = stage.TOOLS+'inspection/WatchSequence.cs'
        source = self.base/'candidate'
        source.write_bytes((ws.ROOT/key).read_bytes())
        overlay = self.layer('inputs.json',[(key,ws.sha(ws.ROOT/key),source)])
        link = self.base/'duplicate'
        link.hardlink_to(source)
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,[overlay]))
        source.unlink()
        source.symlink_to(link)
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,[overlay]))
        rows = json.loads(overlay.read_bytes())
        rows[key]['file'] = 'directory/../duplicate'
        overlay.write_text(json.dumps(rows))
        self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,[overlay]))

    def test_linked_target_or_prepared_bytes(self):
        self.prepare()
        for name,dest in [('source', self.root), ('input',self.prepared)]:
            alias = self.base/name
            alias.symlink_to(dest,target_is_directory=True)
            if name == 'source':
                self.refuse(lambda: stage.attach_watch(alias/'Crossing',self.prepared,self.owner))
            else:
                self.refuse(lambda: stage.attach_watch(self.root/'Crossing',alias,self.owner))
        marker = self.prepared/ws.STAGED
        original = self.base/'marker'
        marker.rename(original)
        marker.symlink_to(original)
        self.refuse(self.attach)
        marker.unlink()
        marker.hardlink_to(original)
        self.refuse(self.attach)
        marker.unlink()
        original.rename(marker)
        target = self.root/'AtlasInspection'
        target.symlink_to(self.base,target_is_directory=True)
        self.refuse(self.attach)
        target.unlink()
        source = self.root/'Crossing/Assets/Client/WatchScale.cs'
        (self.base/'hardlink').hardlink_to(source)
        self.refuse(self.attach)

    def test_changed_archive_or_sealed_inputs(self):
        self.prepare()
        for path in [self.prepared/'AtlasInspection/WalkerSurface.hlsl', self.prepared/'overlay.json',
                     self.prepared/'inputs.json',self.prepared/'Crossing/Assets/Client/WatchScale.cs',
                     self.root/'Crossing/Tools/Atlas/inspection/WatchScale.cs']:
            with self.subTest(path=path):
                before = path.read_bytes()
                path.write_bytes(before+b'\n')
                self.refuse(self.attach)
                path.write_bytes(before)
        self.attach()

    def test_cli_and_alternate_owned_root(self):
        key = stage.TOOLS+'inspection/WatchSequence.cs'
        candidate = self.base/'candidate'
        candidate.write_bytes((ws.ROOT/key).read_bytes()+b'\n// reviewed overlay\n')
        patch_file = self.layer('candidate.json',[(key,ws.sha(ws.ROOT/key),candidate)])
        out = stage.main([str(self.source),'--watch','--prepare',str(self.prepared),'--overlay',str(patch_file)])
        self.assertEqual(out,self.prepared/'overlay.json')
        self.seal(layers=[patch_file])
        marker = stage.main([str(self.root/'Crossing'),'--watch','--attach',str(self.prepared),'--owner',self.owner])
        self.assertEqual(marker,self.root/ws.STAGED)
        self.assertIn('// reviewed overlay', (self.root/stage.ASSETS/'Client/WatchSequence.cs').read_text())
        self.assertNotIn('// reviewed overlay',(ws.ROOT/key).read_text())

    def test_seal_cannot_bless_a_different_transform(self):
        stage.prepare_watch(self.source,self.prepared)
        # Keep every sender digest internally consistent, including the real project
        # seal. The independently regenerated overlay must still detect the substitution.
        k = 'Crossing/Assets/Client/WatchSequence.cs'
        target = self.prepared/k
        target.write_bytes(target.read_bytes()+b'\n// substituted after preparation\n')
        for filename in ('overlay.json',ws.STAGED):
            path = self.prepared/filename
            rows = json.loads(path.read_bytes())
            if filename == ws.STAGED:
                rows[k.removeprefix('Crossing/')] = ws.sha(target)
            else:
                rows[k]['after'] = ws.sha(target)
            path.write_text(json.dumps(rows,indent=2))
        self.seal()
        self.refuse(self.attach)
        self.assertFalse((self.root/ws.STAGED).exists())

        (self.root/'AtlasInspection').mkdir(mode=0o700)
        (self.root/ws.STAGED).write_bytes((self.prepared/ws.STAGED).read_bytes())
        with patch.object(ws,'ROOT',self.root):
            self.refuse(lambda: self.enterContext(stage.attached_watch(self.root/'Crossing',self.owner)))

    def test_lost_marker_requires_a_fresh_owner_before_writing(self):
        self.prepare()
        marker = self.attach()
        marker.unlink()
        marker.parent.rmdir()
        self.refuse(self.attach)
        record = life._load(life._record(self.registry, self.root))
        record['watch'] = '0'*64
        life._save(self.registry, record)
        self.refuse(self.attach)
        self.assertFalse(marker.parent.exists())

    def test_pin_lifetime_and_replaced_pin(self):
        self.prepare()
        pin = self.registry/(self.identity+'.pin')
        displaced = self.base/'held'
        with pin.open('rb') as reader:
            fcntl.flock(reader, fcntl.LOCK_SH | fcntl.LOCK_NB)
            self.refuse(self.attach)
            pin.rename(displaced)
            pin.touch(mode=0o600)
            self.refuse(self.attach)
            pin.unlink()
            displaced.rename(pin)
        self.attach()
        with patch.object(ws,'ROOT',self.root), pin.open('rb') as writer:
            fcntl.flock(writer, fcntl.LOCK_EX | fcntl.LOCK_NB)
            self.refuse(lambda: self.enterContext(stage.attached_watch(self.root/'Crossing',self.owner)))
            fcntl.flock(writer, fcntl.LOCK_UN)
            with stage.attached_watch(self.root/'Crossing', self.owner):
                with self.assertRaises(BlockingIOError):
                    fcntl.flock(writer, fcntl.LOCK_EX | fcntl.LOCK_NB)
            fcntl.flock(writer, fcntl.LOCK_EX | fcntl.LOCK_NB)

    def test_swapped_identity_and_lost_registration(self):
        self.prepare()
        live = self.root
        self.root = self.base/'relocated'
        live.rename(self.root)
        self.refuse(self.attach)
        self.root.rename(live)
        self.root = live
        with patch.dict(os.environ,CROSSING_WORKSPACE_HOME=str(self.base/'unrelated-store')):
            self.refuse(self.attach)
        for path in (self.registry/'gate',self.registry/(self.identity+'.pin'),self.registry):
            with self.subTest(path=path):
                missing = self.base/'absent'
                path.rename(missing)
                self.refuse(self.attach)
                missing.rename(path)
        record = life._record(self.registry,self.root)
        record.rename(self.base/'detached')
        self.refuse(self.attach)

    def spectator_layer(self, path):
        key = stage.ASSETS+stage.DRIVER
        meta = self.base/'driver.meta'
        meta.write_text('fileFormatVersion: 2\nguid: 8f1916cbbf1c4c478ac11e12d927a146')
        return self.layer('fixture.json', [(key, None, path), (key+'.meta', None, meta)])

    def check_spectator_compositions(self, path):
        original = stage._read(path)
        driver = self.base/'driver'
        driver.write_bytes(original)
        key = stage.ASSETS+stage.DRIVER
        fixture = self.spectator_layer(driver)
        for mode in ['effects','inspection','assembly','assembly-effects']:
            with self.subTest(mode=mode):
                self.prepared = self.base/(mode+'-prepared')
                self.root = self.base/(mode+'-owned')
                if mode == 'inspection':
                    self.refuse(lambda: stage.prepare_watch(self.source,self.prepared,[fixture],
                                                           mode=mode,embed=self.external))
                preset = HERE/'benchmark.json' if mode == 'inspection' else None
                self.prepare(mode=mode,layers=[fixture],embed=preset)
                before = snapshot(self.root)
                out = self.attach(mode=mode)
                self.assertTrue(ws.verify(self.root,self.sealed,staged=ws.sha(out))['verified'])
                self.assertEqual({k:v for k,v in snapshot(self.root).items() if k in before},before)
                self.assertEqual((self.prepared/'AtlasInspection/SpectatorProof.cs').read_bytes(),original)
                proof = (self.root/key).read_text()
                self.assertEqual('PatrolFX' in proof,mode.endswith('effects'))
                self.assertEqual('AtlasAssembly.Capture' in proof,mode.startswith('assembly'))
                self.assertEqual('AtlasInspection.Run' in proof,mode!='effects')
                if preset:
                    self.assertIn('guideTest',(self.root/stage.ASSETS/'Client/AtlasInspection.cs').read_text())
                self.assertEqual(driver.read_bytes(),original)
                self.assertEqual(path.read_bytes(),original)

    def test_spectator_compositions(self):
        path = self.base/'synthetic-proof'
        path.write_bytes(SPECTATOR_TOKENS)
        # Supply one test pin in this process only. Both stage operations still
        # hash the supplied bytes, check rights and recreate the real overlay.
        with patch.object(stage, 'PROOFS', frozenset({sha256(SPECTATOR_TOKENS).hexdigest()})):
            self.check_spectator_compositions(path)

    def test_spectator_proof_refuses_unapproved_input(self):
        path = self.base/'proof'
        for contents in (b'unrecognized proof', SPECTATOR_TOKENS):
            with self.subTest(synthetic=contents == SPECTATOR_TOKENS):
                path.write_bytes(contents)
                fixture = self.spectator_layer(path)
                self.refuse(lambda: stage.prepare_watch(self.source, self.prepared, [fixture], mode='effects'),
                            'Expected a pinned private SpectatorProof fixture')
        # Even a sealed workspace with a matching receipt cannot attach a synthetic
        # preimage under the actual production allowlist.
        path.write_bytes(SPECTATOR_TOKENS)
        fixture = self.spectator_layer(path)
        with patch.object(stage, 'PROOFS', frozenset({sha256(SPECTATOR_TOKENS).hexdigest()})):
            self.prepare(mode='effects', layers=[fixture])
        self.refuse(lambda: self.attach(mode='effects'), 'Expected a pinned private SpectatorProof fixture')

    def review_pinned_private_input(self):
        path = self.private_spectator_proof
        self.assertEqual(ws.sha(path),'0ca6e525fcf89ed00f25179f2d32eeacf9a7999debfb690ac827fd18cbf724fa')
        self.check_spectator_compositions(path)


class Harness(unittest.TestCase):
    def setUp(self):
        d=tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.p=Path(d.name)

    def test_instanced_context(self):
        from assembly_check import check_controls
        from PIL import Image
        control=dict(labels=['play'],baseline='base.png',size=[8,8],
                     regions={'support':[0,4,8,8]},max_rgb_mae=10)
        image=Image.new('RGB',(8,8),'white')
        image.save(self.p/'base.png')
        image.save(self.p/'play.png')
        image.paste('black',(0,4,8,8))
        image.save(self.p/'play-absent.png')
        issues=[]
        check_controls(self.p,[control],{'play':None},issues)
        self.assertEqual([x[:2] for x in issues],[['play-absent.png','support']])

    def test_clipped_mount(self):
        from assembly_check import centered
        camera=[0,4.5924,-5.283,.350207,0,0,.936672,23]
        mount=[-2.54,.795,-.334,-1.846,1.177,.324]
        self.assertFalse(centered(camera,[3.072,4.915,0,0],mount))
        self.assertTrue(centered(camera,[1.765,2.824,0,0],mount))

    def test_kit_coverage(self):
        cases=json.loads((HERE/'assemblies.json').read_text())['cases']
        self.assertEqual(len(cases),32)
        self.assertEqual(len({(c['asset'],c['name']) for c in cases}),32)
        for c in cases:
            self.assertTrue((HERE.parents[2]/'Assets/Valley/Resources/Valley/Kits'/(c['kit']+'.prefab')).is_file())
            self.assertIn(c['forced'],(-1,0,1,2))

if __name__ == '__main__':
    if sys.argv[1:2] == ['--private-spectator-proof']:
        from argparse import ArgumentParser
        parser = ArgumentParser(description='Check authorized historical CU-W01 composition without running the driver.')
        parser.add_argument('--private-spectator-proof', type=Path, required=True)
        review = Overlay('review_pinned_private_input')
        review.private_spectator_proof = parser.parse_args().private_spectator_proof
        sys.exit(not unittest.TextTestRunner(verbosity=2).run(review).wasSuccessful())
    unittest.main()
