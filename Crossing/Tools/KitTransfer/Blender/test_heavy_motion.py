"""Python-side checks only. The Metal readback remains a separate qualification."""
import gzip
import io
import json
import os
from pathlib import Path
import shutil
import struct
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch
import uuid

import heavy_motion as motion
from vertex_channels import check_collections, collection_keys, heavy_joint
from lod import Catalogue
import workspace as ws
import workspace_lifecycle as life

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'Atlas/motion'))
import heavy_bounds


TRACE = ("ATLASPOSE FS stride=-0.1 weight=0 clock=1.1 serial=7 "
         "plane=(0.01,0,-0.04,-1.5) swing=(0.02,-0.03,0.06,0.09)\n")


class HeavyMotionTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.trace = self.root/'sample.log'
        self.trace.write_text(TRACE)

    @staticmethod
    def mixed_catalogue():
        profiles = []
        for ident, kinds in [('single', [0]), ('extended', [0,0,1,1,1,2,2,2])]:
            cuts = list(reversed(range(len(kinds))))
            profiles.append(dict(id=ident, units='pixels', thresholds=cuts, rise=cuts, fall=cuts,
                                 motion=kinds, shadow=0, reflection=0))
        return Catalogue(dict(version=1, maximum=8, profiles=profiles, kits=[
            dict(name=name, profile=profile) for name, profile in (
                ('HeavyCU','single'), ('HeavyFS','extended'),
                ('Cutwater','extended'), ('CutwaterGlass','single'))]))

    def test_indirect_deck_and_motion_history(self):
        import heavy_rig_check as rig
        company = (rig.root/'Crossing/Assets/Client/RidgeCompany.cs').read_text()
        surface = (rig.walk/'Resources/WalkerSurface.hlsl').read_text()

        def verify(body, shader):
            rig.check_deck(rig.roles, body, shader, rig.shader, surface)

        verify(company, rig.draw)
        for before, after in (
            ('old = history.Record(index,walker,body.Levels[level],', 'old = history.Record(index,walker,body.Levels[0],'),
            ('old.Pose,old.Gait,old.Deck', 'default,old.Pose,old.Gait,old.Deck'),
            ('old.Support,walker.Interpolation', 'default,walker.Interpolation'),
            ('walker.Interpolation,cached', 'default,cached'),
            ('gait.w = _RidgeWalkerPreviousTime;', 'gait.w = _FieldTime;'),
            ('row.PreviousDeck,row.PreviousSupport', 'row.PreviousDeck,row.PreviousSwing'),
            ('row.PreviousX,row.PreviousY,row.PreviousZ', 'row.WorldX,row.WorldY,row.WorldZ'),
        ):
            with self.subTest(binding=before):
                self.assertEqual(company.count(before) + rig.draw.count(before), 1)
                with self.assertRaises(AssertionError):
                    verify(company.replace(before, after), rig.draw.replace(before, after))

    def test_rig_preflight_survives_optimization(self):
        script = Path(__file__).with_name('heavy_rig_check.py')
        assets = motion.root/'Crossing/Assets'
        company = assets/'Client/RidgeCompany.cs'
        factory = assets/'Walkers/WalkerFactory.cs'
        read = Path.read_text
        controls = (
            (company, 'PropertyToID("_RidgeDeckPose")', 'PropertyToID("_BrokenDeckPose")',
             'CPU deck pose property mismatch'),
            (factory, 'HeavySplay(farShore));', 'HeavySplay(false));', 'Heavy splay material binding mismatch'),
            (factory, 'new Vector2(.110f,.714f)', 'new Vector2(.125f,.714f)',
             'FS material vectors disagree with signed pivots'),
        )

        for level in (0, 1, 2):
            program = compile(script.read_bytes(), str(script), 'exec', optimize=level)
            with self.subTest(optimize=level, fault=None), patch.object(sys, 'stdout', io.StringIO()) as output:
                exec(program, {'__file__': str(script)})
                for chassis in ('CU', 'FS'):
                    self.assertIn(f'{chassis} material vectors reproduce 12 signed centres', output.getvalue())
            for file, before, after, message in controls:
                with self.subTest(optimize=level, fault=message):
                    original = file.read_text()
                    self.assertEqual(original.count(before), 1)

                    def read_fault(path):
                        return original.replace(before, after) if path == file else read(path)

                    with patch.object(Path, 'read_text', read_fault), patch.object(sys, 'stdout', io.StringIO()) as output:
                        with self.assertRaisesRegex(AssertionError, message):
                            exec(program, {'__file__': str(script)})
                        self.assertEqual(output.getvalue(), '')

    def test_independent_authored_collections(self):
        catalogue = self.mixed_catalogue()
        keys = collection_keys(catalogue, ('Cutwater','CutwaterGlass'))
        self.assertEqual(keys, ('Cutwater_LOD0','CutwaterGlass_LOD0')+
                         tuple(f'Cutwater_LOD{i}' for i in range(1,8)))
        records = [SimpleNamespace(name=key) for key in keys]
        check_collections(records, keys)
        for broken in (records[:-1], records + [SimpleNamespace(name='CutwaterGlass_LOD1')],
                       records + [SimpleNamespace(name='Cutwater_LOD7.001')]):
            with self.assertRaisesRegex(ValueError,'collection mismatch'):
                check_collections(broken, keys)

    def test_variable_levels_preserve_swept_envelopes(self):
        catalogue = self.mixed_catalogue()
        self.assertEqual([heavy_joint(catalogue,k) for k in catalogue.keys('HeavyFS')],
                         [-1,-1,-2,-2,-2,2,2,2])
        with self.assertRaisesRegex(ValueError,'Undeclared'):
            heavy_joint(catalogue,'HeavyCU_LOD1')
        links = [(0,0,0)] + [(k,f,s) for k in range(2,6) for f in (-1,1) for s in (-1,1)]
        def write(key, joint):
            records = b''.join(struct.pack('<22f', *([0.]*10), *link, joint, *([0.]*8))
                               for link in links)
            (self.root/(key+'.bin')).write_bytes(struct.pack('<ii',len(links),3)+records+
                                                 struct.pack('<3H',0,1,2))
        keys = catalogue.keys('HeavyCU') + catalogue.keys('HeavyFS')
        for key in keys:
            write(key, heavy_joint(catalogue,key))
        reports = heavy_bounds.bake(self.root,self.root/'bounds',catalogue=catalogue)
        self.assertEqual(tuple(r['key'] for r in reports),keys)
        self.assertEqual([r['samples'] for r in reports],[13]*6+[1]*3)
        self.assertEqual(len({tuple(r['size']) for r in reports[1:]}),1)
        write('HeavyFS_LOD2',2)
        with self.assertRaisesRegex(ValueError,'motion class'):
            heavy_bounds.bake(self.root,self.root/'invalid',catalogue=catalogue)

    def test_synthetic_and_frozen(self):
        rows = list(motion.samples())
        self.assertEqual(len(rows), 26)
        for shore in (False, True):
            faction = [r for r in rows if r['shore']==shore]
            self.assertTrue(any(r['plane']['w']<0 for r in faction))
            self.assertTrue(any(r['plane']['w']>0 for r in faction))
            for r in (faction[0], faction[-1]):
                self.assertEqual(r['plane'], motion.vec(*motion.ZERO))
                self.assertEqual(r['swing'], motion.vec(*motion.ZERO))
        for row in rows:
            self.assertEqual(len(row['points']), 120)
            for p,j,q in zip(row['points'], row['joints'], row['expected']):
                if j['w']==2:
                    self.assertEqual(tuple(q.values()), tuple(p.values())[:3])

    def test_signed_support_witnesses(self):
        sample = list(motion.samples(self.trace))[-1]
        self.assertTrue(sample['captured'])
        self.assertTrue(sample['shore'])
        # Negative diagonal stays planted even at zero walking weight.
        for fore,side,delta in [(1,-1,0),(-1,1,0),(1,1,.025),(-1,-1,.025)]:
            toes = [(p,q) for p,j,q in zip(sample['points'],sample['joints'],sample['expected'])
                    if (j['x'],j['y'],j['z'],j['w'])==(4,fore,side,-1)]
            self.assertEqual(len(toes), 2)
            for p,q in toes:
                self.assertAlmostEqual(q['y']-p['y'], delta)
            self.assertAlmostEqual(toes[1][1]['x']-toes[0][1]['x'], -.006 if delta else .004)

    def test_player_log_prefers_each_frame(self):
        log = self.root/'player.log.gz'
        with gzip.open(log,'wt') as out:
            out.write("HEAVYGAIT charge1 sample=1\n")
            out.write("EVERYMARCH charge1 travel=-0.075 weight=0.3 clock=1.5 id=9 "
                      "plane=(0, 0, 0, 1) swaps=3 swing=(0, 0, 0, 0.02)\n")
        state, = motion.captured(log)
        self.assertFalse(state[0])
        self.assertAlmostEqual(state[1], -.1)
        self.assertEqual(state[3], 8)

    def test_bad_input_fails_closed(self):
        for text in ("", TRACE.split(" swing=")[0], TRACE.replace("-1.5", "-3"),
                     TRACE.replace("0.06", "nan"), TRACE.replace("0.06", "1.2")):
            with self.subTest(text=text):
                self.trace.write_text(text)
                with self.assertRaises(ValueError):
                    list(motion.captured(self.trace))


class HeavyProbeTests(unittest.TestCase):
    """Check the writer at its CLI boundary without running Unity or touching real leases."""
    def setUp(self):
        self.base = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        caller_registry = os.environ.get('CROSSING_WORKSPACE_HOME')
        registered_source = ws.source_rights.registered_source

        def authenticate_source(root):
            if root != motion.root:
                return registered_source(root)
            # The sealed caller and the synthetic probe have different registries.
            # Verify the real caller against the launcher's registry every time.
            with patch.dict(os.environ):
                if caller_registry is None:
                    os.environ.pop('CROSSING_WORKSPACE_HOME', None)
                else:
                    os.environ['CROSSING_WORKSPACE_HOME'] = caller_registry
                return registered_source(root)

        self.enterContext(patch.object(ws.source_rights, 'registered_source', authenticate_source))
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.base/'registry')))
        rights = self.base/'synthetic-rights'
        rights.mkdir(mode=0o700)
        self.enterContext(patch.object(ws.source_rights, 'PRIVATE', rights))
        self.trace = self.base/'sample.log'
        self.trace.write_text(TRACE)
        self.prepare('alternate workspace', 'probe')

    def prepare(self, name, archive):
        self.copy = self.base/name
        self.copy.mkdir(mode=0o700)
        self.project = self.copy/'Crossing'
        self.archive = self.base/archive
        self.editor = self.project/'Assets/Editor'
        self.owner = uuid.uuid4().hex
        for key in (*motion.INPUTS, 'Crossing/Assets/Editor/DeckLightTest.compute'):
            asset = key.startswith('Crossing/Assets/') and not key.endswith('.meta')
            for suffix in ('', '.meta') if asset else ('',):
                dest = self.copy/(key+suffix)
                dest.parent.mkdir(exist_ok=True, parents=True)
                shutil.copyfile(motion.root/(key+suffix), dest)
        self.seal()

    def seal(self):
        # Only registration is synthetic. Use the real source lease, pin,
        # lifetime checks and input verification on this minimal private copy.
        registry = life.home()
        stat = self.copy.stat()
        identity = dict(version=1, path=str(self.copy), owner=self.owner, revision='a'*40,
                        device=stat.st_dev, inode=stat.st_ino)
        token = uuid.uuid4().hex
        (registry/'gate').touch(mode=0o600)
        pin = registry/(token+'.pin')
        pin.touch(mode=0o600)
        seal = dict(identity, files=ws.files(self.copy), executables=[], privateSources=ws.source_rights.inventory_id(),
                    lifecycle=dict(home=str(registry), id=token))
        (self.copy/ws.SEAL).write_text(json.dumps(seal))
        life._save(registry, dict(identity, id=token, seal=ws.sha(self.copy/ws.SEAL),
                                 pin=[pin.stat().st_dev, pin.stat().st_ino],
                                 status='ready', retention='held', reserve=0, consumers={}))
        with ws.mutation(self.copy, self.owner) as actual:
            ws.verify(self.copy, actual)

    def invoke(self, action, *, project=None, archive=None, owner=True, trace=True):
        args = [action, str(project or self.project), str(archive or self.archive)]
        if owner:
            args += ['--owner', self.owner if owner is True else owner]
        if trace:
            args += ['--capture', str(self.trace)]
        motion.main(args)

    def snapshot(self):
        return {p.relative_to(self.base):(p.lstat().st_ino, p.lstat().st_mtime_ns,
                                         p.readlink() if p.is_symlink() else ws.sha(p) if p.is_file() else None)
                for p in (self.base, *self.base.rglob('*'))}

    def refuse(self, action='stage', error=ValueError, **kwargs):
        before = self.snapshot()
        with self.assertRaises(error), patch.object(sys, 'stderr', io.StringIO()):
            self.invoke(action, **kwargs)
        self.assertEqual(self.snapshot(), before)

    def test_production_driver_round_trip(self):
        for trace in (False, True):
            self.archive = self.base/('captured' if trace else 'synthetic')
            self.invoke('stage', trace=trace)
            payload = {p.name:p.read_bytes() for p in self.editor.glob('AtlasMotion.*')}
            self.assertEqual(set(payload), {'AtlasMotion.'+ext+meta
                             for ext in ('cs', 'compute', 'json') for meta in ('', '.meta')})
            self.assertIn(b'WalkerFactory.HeavyPaint(fs)', payload['AtlasMotion.cs'])
            self.assertIn(b'#include "Assets/Walkers/Resources/WalkerPose.hlsl"', payload['AtlasMotion.compute'])
            rows = json.loads(payload['AtlasMotion.json'])['samples']
            self.assertEqual(sum(len(r['points']) for r in rows), 3120 + 120*trace)
            self.assertEqual(sum(r['captured'] for r in rows), int(trace))
            self.refuse(trace=trace)
            self.invoke('collect', trace=trace)
            self.assertEqual(payload, {p.name:p.read_bytes() for p in self.archive.iterdir()})
            self.assertFalse(list(self.editor.glob('AtlasMotion.*')))
            with ws.lease(self.copy, self.owner) as seal:
                ws.verify(self.copy, seal)
            self.refuse('collect', trace=trace)

    def test_owner_and_exclusive_registration(self):
        self.refuse(owner=False, error=SystemExit)
        self.refuse(owner='wrong')
        with ws.lease(self.copy, None, read_only=True):
            self.refuse(error=BlockingIOError)
        with life.exclusive_mutation(self.copy, json.loads((self.copy/ws.SEAL).read_bytes())):
            self.refuse(error=BlockingIOError)
        lock = self.project/'Temp/UnityLockfile'
        lock.parent.mkdir()
        lock.touch()
        self.refuse()
        lock.unlink()
        (self.copy/ws.SEAL).rename(self.base/'seal')
        self.refuse(error=FileNotFoundError)
        (self.base/'seal').rename(self.copy/ws.SEAL)
        life._record(life.home(), self.copy).rename(self.base/'registration')
        self.refuse()

    def test_preimage_checks_even_an_independently_sealed_foreign_rig(self):
        shader = self.project/'Assets/Walkers/Resources/WalkerPose.hlsl'
        original = shader.read_bytes()
        shader.write_bytes(original+b'// new input')
        self.refuse()
        with self.assertRaisesRegex(ValueError, 'Wrong reviewed product revision'):
            self.seal()
        shader.write_bytes(original)
        # A separately approved source generation still cannot supply rig
        # code that differs from the consuming probe's own inputs.
        factory = self.project/'Assets/Walkers/WalkerFactory.cs'
        factory.write_bytes(factory.read_bytes()+b'// new input')
        self.seal()
        self.refuse()

    def test_no_external_writer_or_partial_stage(self):
        link = self.base/'alias'
        link.symlink_to(self.copy, target_is_directory=True)
        self.refuse(project=link/'Crossing')
        self.refuse(archive=self.editor/'out')
        elsewhere = self.base/'elsewhere'
        elsewhere.mkdir()
        self.refuse(archive=elsewhere/'out')
        self.archive.symlink_to(elsewhere/'absent')
        self.refuse()
        self.archive.unlink()
        last = self.editor/'AtlasMotion.json.meta'
        last.symlink_to(elsewhere/'absent')
        self.refuse()
        last.unlink()
        self.editor.rename(elsewhere/'editor')
        self.editor.symlink_to(elsewhere/'editor', target_is_directory=True)
        self.refuse()

    def test_collect_rechecks_before_moving_anything(self):
        self.invoke('stage')
        self.refuse('collect', owner='other')
        self.refuse('collect', archive=self.base/'different')
        for content in (TRACE+'unrelated log line\n', TRACE.replace('serial=7', 'serial=8')):
            self.trace.write_text(content)
            self.refuse('collect')
        self.trace.write_text(TRACE)
        sidecar = self.editor/'AtlasMotion.json.meta'
        original = sidecar.read_bytes()
        sidecar.write_bytes(original+b'changed')
        self.refuse('collect')
        sidecar.rename(self.base/'sidecar')
        sidecar.symlink_to(self.base/'sidecar')
        self.refuse('collect')
        sidecar.unlink()
        sidecar.write_bytes(original)
        self.invoke('collect')

    def test_changed_source_and_linked_trace(self):
        self.trace.write_text('invalid capture')
        self.refuse()
        self.trace.write_text(TRACE)
        self.trace.rename(self.base/'original')
        self.trace.symlink_to(self.base/'original')
        self.refuse()
        self.trace = self.base/'original'
        self.invoke('stage')
        (self.editor/'DeckLightTest.compute').write_text('changed')
        self.refuse('collect')

    def test_trace_changed_during_probe_preparation(self):
        original = motion.samples
        def changed(path):
            yield from original(path)
            path.write_text(TRACE+'added during preparation\n')
        with patch.object(motion, 'samples', changed), self.assertRaisesRegex(ValueError, 'Input changed'):
            self.invoke('stage')
        self.assertFalse(self.archive.exists())
        self.assertFalse(list(self.editor.glob('AtlasMotion.*')))
        with ws.lease(self.copy, self.owner) as seal:
            ws.verify(self.copy, seal)

    def test_interrupted_collection_requires_fresh_owned_reconstruction(self):
        self.invoke('stage')
        original = {p.name:p.read_bytes() for p in self.editor.glob('AtlasMotion.*')}
        # Preserve a partial result after the first file has left the Editor.
        rename = Path.rename
        def interrupt(path, target):
            if path.name == 'AtlasMotion.cs.meta':
                raise InterruptedError('Interrupted after driver')
            return rename(path, target)
        with patch.object(Path, 'rename', interrupt), self.assertRaises(InterruptedError):
            self.invoke('collect')
        self.assertEqual((self.archive/'AtlasMotion.cs').read_bytes(), original['AtlasMotion.cs'])
        self.refuse('collect')
        self.refuse(archive=self.base/'other')
        previous = self.snapshot()
        self.prepare('retry', 'retried')
        self.invoke('stage')
        self.invoke('collect')
        for name, data in original.items():
            rebuilt = (self.archive/name).read_bytes()
            if name == 'AtlasMotion.json':
                self.assertNotEqual(json.loads(data)['sourceSha256'], json.loads(rebuilt)['sourceSha256'])
                self.assertEqual(json.loads(data)['samples'], json.loads(rebuilt)['samples'])
            else:
                self.assertEqual(data, rebuilt)
        current = self.snapshot()
        for path, identity in previous.items():
            if path.parts and path.parts[0] in ('alternate workspace', 'probe'):
                self.assertEqual(current[path], identity)


if __name__=='__main__':
    unittest.main()
