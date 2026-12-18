"""Python-side checks only. The Metal readback remains a separate qualification."""
import gzip
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

import heavy_motion as motion


TRACE = ("ATLASPOSE FS stride=-0.1 weight=0 clock=1.1 serial=7 "
         "plane=(0.01,0,-0.04,-1.5) swing=(0.02,-0.03,0.06,0.09)\n")


class HeavyMotionTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.trace = self.root/'sample.log'
        self.trace.write_text(TRACE)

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
