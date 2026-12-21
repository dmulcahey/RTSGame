"""Check the generated mesh probe and its compiler inputs without starting Unity."""
from pathlib import Path
import re
import shutil
import tempfile
import unittest
from unittest.mock import patch

import stage
import projections
from contract import KEYS


class Staging(unittest.TestCase):
    def test_project_includes_the_current_capacity_readers_and_builders(self):
        # Copy only source files and shader bindings into this compiler fixture.
        # The actual instrumentation and preflight still see every builder.
        def sources(base, destination):
            assets = Path('Crossing/Assets')
            def omit(directory, names):
                return [n for n in names if (Path(directory)/n).is_file() and
                        not n.endswith(('.cs', '.vfx', '.hlsl'))]
            shutil.copytree(base/assets, destination/assets, ignore=omit)

        with tempfile.TemporaryDirectory() as tmp, patch.object(stage.kit_editor, 'copy_project', sources):
            project = stage.stage(stage.ROOT, Path(tmp))
            probe = (project/'Assets/Valley/GeneratedShapes.cs').read_text()
            self.assertCountEqual(re.findall(r'\bCollect\(\s*"([^"]+)"', probe), KEYS)
            self.assertEqual(projections.check(project, cache=False)[1], 'verified')
            (project/'Diagnostics/Probe.cs').unlink()
            with self.assertRaisesRegex(ValueError, 'missing or linked reader Crossing/Diagnostics/Probe.cs'):
                projections.check(project, cache=False)


if __name__ == '__main__':
    unittest.main()
