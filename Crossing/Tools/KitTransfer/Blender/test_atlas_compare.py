"""Independent pinhole projection, held-out separation and rejection tests."""
from contextlib import redirect_stderr
import io
import unittest
from unittest.mock import patch
from atlas_compare import fit, lod, options


class ComparisonLevels(unittest.TestCase):
    def test_comparator_accepts_every_declared_level(self):
        cli = ["config", "stage", "out"]
        book = lod.read()
        self.assertEqual(options(cli).lod, 0)
        for level in sorted({i for key in book.kits for i in book.levels(key)}):
            self.assertEqual(options(cli + ["--lod", str(level)]).lod, level)
        for args, reason in [(["--lod", "-1"], "LOD comparison"),
                             (["--lod", str(book.maximum)], "LOD comparison"),
                             (["--fit", "--camera", "cam"], "Choose fitting")]:
            with self.subTest(args=args), redirect_stderr(io.StringIO()) as errors:
                with self.assertRaises(SystemExit) as error:
                    options(cli + args)
                self.assertEqual(error.exception.code, 2)
                self.assertIn(reason, errors.getvalue())

        with patch.object(book, "maximum", 2), patch.object(lod, "read", return_value=book):
            with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                options(cli + ["--lod", "2"])


class Registration(unittest.TestCase):
    def setUp(self):
        # Observer at (0,-4,0) looking along +Y. 36mm lens and horizontal sensor.
        pts = [(-1,0,0),(1,1,0),(0,0,1),(0,1,-1),(.5,0,.3)]
        self.data = dict(camera=dict(eye=[0,-4,0],target=[0,0,0],lens=36),
                         landmarks={str(i): dict(pixel=[300+600*x/(4+y),200-600*z/(4+y)],
                                    world=[x,y,z],role='fit' if i<4 else 'critical')
                                    for i,(x,y,z) in enumerate(pts)})

    def test_exact(self):
        self.assertLess(fit(self.data,(600,400))['fit_rms_px'],1e-6)

    def test_held_out(self):
        self.data['camera']['eye'][0] = .28
        before = fit(self.data,(600,400))
        self.data['landmarks']['4']['pixel'] = [599,0]
        self.assertEqual(before,fit(self.data,(600,400)))
        self.assertLess(before['fit_rms_px'],2)

    def test_exclusion(self):
        self.data['exclude'] = [[[145,190],[155,190],[155,210],[145,210]]]
        with self.assertRaisesRegex(ValueError, 'Excluded'):
            fit(self.data,(600,400))
        self.data['static_humans'] = self.data.pop('exclude')
        with self.assertRaisesRegex(ValueError, 'Excluded'):
            fit(self.data,(600,400))

    def test_degenerate(self):
        for v in self.data['landmarks'].values():
            v['world'] = [1,1,1]
        with self.assertRaisesRegex(ValueError, 'Collinear'):
            fit(self.data,(600,400))


if __name__ == '__main__':
    unittest.main()
