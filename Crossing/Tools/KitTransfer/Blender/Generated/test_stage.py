"""Check the generated mesh probe and its compiler inputs without starting Unity."""
import json
from pathlib import Path
import re
import shutil
import tempfile
import unittest
from unittest.mock import patch

import stage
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
            project = stage.stage(stage.ROOT, Path(tmp))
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


if __name__ == '__main__':
    unittest.main()
