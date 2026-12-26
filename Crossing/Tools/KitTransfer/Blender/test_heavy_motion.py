"""Python-side checks only. The Metal readback remains a separate qualification."""
import gzip
import json
from pathlib import Path
import struct
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import heavy_motion as motion
from vertex_channels import check_collections, collection_keys, heavy_joint
from lod import Catalogue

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

    def test_staging_checks_capture_identity(self):
        project = self.root/'Crossing'
        editor = project/'Assets/Editor'
        editor.mkdir(parents=True)
        (project/'ProjectSettings').mkdir()
        archive = self.root/'archive'
        def run(action):
            with patch.object(sys,'argv',['heavy_motion.py',action,str(project),str(archive),
                                         '--capture',str(self.trace)]):
                motion.main()
        run('stage')
        rows = json.loads((editor/'AtlasMotion.json').read_text())['samples']
        self.assertEqual(sum(r['captured'] for r in rows), 1)
        self.trace.write_text(TRACE.replace('serial=7', 'serial=8'))
        with self.assertRaisesRegex(ValueError,'Probe changed'):
            run('collect')
        self.trace.write_text(TRACE)
        run('collect')
        self.assertFalse(list(editor.iterdir()))
        self.assertEqual(len(list(archive.iterdir())), 3)


if __name__=='__main__':
    unittest.main()
