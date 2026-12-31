"""Independent pinhole projection, held-out separation and rejection tests."""
from contextlib import redirect_stderr
import hashlib
import io
import json
import re
from pathlib import Path
import tempfile
import sys
from types import ModuleType
import unittest
from unittest.mock import patch
from atlas_compare import ROOT, fit, options
from atlas_stage import comparison_catalogue, checked_source, load_stage_code, run_stage


class ComparisonLevels(unittest.TestCase):
    def test_comparator_accepts_every_declared_level(self):
        cli = ["config", "stage", "out"]
        book, inputs = comparison_catalogue(ROOT, None)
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

        with patch.object(book, "maximum", 2), patch("atlas_compare.comparison_catalogue", return_value=(book, inputs)):
            with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                options(cli + ["--lod", "2"])


    def test_managed_catalogue_is_checked_before_options_use_it(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            policy = root/'Crossing/Tools/lod.py'
            policy.parent.mkdir(parents=True)
            original = b"def read(root): pass"
            policy.write_bytes(original + b"\nraise AssertionError('changed catalogue executed')")
            inputs = json.dumps({str(policy): hashlib.sha256(original).hexdigest()})
            with patch("atlas_compare.ROOT", root), redirect_stderr(io.StringIO()) as stderr:
                with self.assertRaises(SystemExit) as error:
                    options(["config", "stage", "out", "--stage-inputs", inputs])
            self.assertEqual(error.exception.code, 2)
            self.assertIn("Missing or changed Atlas stage", stderr.getvalue())


    def test_managed_options_precheck_nested_code_before_loading_the_catalogue(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            policy = root/'Crossing/Tools/lod.py'
            policy.parent.mkdir(parents=True)
            policy.write_text("raise AssertionError('catalogue ran before stage inputs were checked')\n")
            dependency = root/'nested.py'
            dependency.write_text("raise AssertionError('changed dependency ran')\n")
            inputs = json.dumps({
                str(policy): hashlib.sha256(policy.read_bytes()).hexdigest(),
                str(dependency): hashlib.sha256(b"reviewed nested code").hexdigest(),
            })
            with patch("atlas_compare.ROOT", root), redirect_stderr(io.StringIO()) as stderr:
                with self.assertRaises(SystemExit) as error:
                    options(["config", "stage", "out", "--stage-inputs", inputs])
            self.assertEqual(error.exception.code, 2)
            self.assertIn(f"Missing or changed Atlas stage {dependency}", stderr.getvalue())


class HeavyStageInputs(unittest.TestCase):
    def test_heavy_stage_uses_the_bound_catalogue_for_both_assets(self):
        modules = {name: ModuleType(name) for name in ("bpy", "mathutils", "mesh_policy")}
        modules["mathutils"].Vector = object()

        stage = Path(__file__).with_name("heavy_stage.py").resolve()
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve()
            policy = root/"Crossing/Tools/lod.py"
            policy.parent.mkdir(parents=True)
            policy.write_text("def read(root): raise RuntimeError(str(root))\n")
            inputs = {str(path): hashlib.sha256(path.read_bytes()).hexdigest() for path in (stage, policy)}
            source = checked_source(stage, inputs)
            original = policy.read_bytes()
            with patch.dict(sys.modules, modules), patch.object(sys, "path", sys.path.copy()):
                previous = sys.path.copy()
                # A later import in the same interpreter must not see an earlier stage's directory.
                probe = b"import sys\ndef stage(root, asset, lod): root.append(sys.path[0])"
                entries = []
                run_stage(root/"probe.py", probe, entries, "probe", 0, inputs)
                self.assertEqual(entries, [str(root)])
                self.assertEqual(sys.path, previous)
                with self.assertRaisesRegex(ValueError, "reviewed Atlas case"):
                    load_stage_code(policy)
                for asset in ("CU-N14", "FS-N12"):
                    with self.subTest(asset=asset):
                        policy.write_bytes(original + b"raise AssertionError('changed catalogue executed')\n")
                        with self.assertRaisesRegex(ValueError, "Missing or changed Atlas stage"):
                            run_stage(stage, source, root, asset, 0, inputs)
                        self.assertEqual(sys.path, previous)
                        policy.write_bytes(original)
                        with self.assertRaisesRegex(RuntimeError, re.escape(str(root))):
                            run_stage(stage, source, root, asset, 0, inputs)
                        self.assertEqual(sys.path, previous)
                        with self.assertRaisesRegex(ValueError, "reviewed Atlas case"):
                            load_stage_code(policy)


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
