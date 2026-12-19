"""Dispatch contracts with disposable external modules and the real test loader."""
import json
from contextlib import nullcontext
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

import checks


class Dispatch(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.items = {"A": {"provider": "managed"}, "B": {"provider": "native"},
                      "Tools/test_fixture.py": {"provider": "python"}}
        self.names = {"A": {"key": "A"}, "CROSSING_A": {"key": "A"}, "B": {"key": "B"}}

    def choose(self, *argv):
        return checks.select(checks.options(argv), self.names, {"network": ["A", "B"]}, self.items)

    def test_read_the_live_selectors(self):
        self.assertEqual(self.choose("targeted", "CROSSING_A"), ["A"])
        self.assertEqual(self.choose("targeted", "cap:network"), ["A", "B"])
        for args in (("targeted",), ("targeted", "A", "CROSSING_A"), ("targeted", "cap:absent"),
                     ("targeted", "MISSING"), ("targeted", "A", "cap:network")):
            with self.assertRaises(ValueError):
                self.choose(*args)

    def test_disappeared_module_is_not_success(self):
        plan = self.root / "plan.json"
        plan.write_text(json.dumps(dict(inventory=self.items)))
        del self.items["Tools/test_fixture.py"]
        with self.assertRaisesRegex(ValueError, "disappeared"):
            self.choose("integration", "--expect", str(plan))

    def test_skill_shell_examples_are_never_executed(self):
        doc = self.root / "crossing-test/SKILL.md"
        doc.parent.mkdir()
        with patch.object(checks, "SKILLS", self.root):
            with self.assertRaisesRegex(ValueError, "No shell examples"):
                checks.skill_shell()
            doc.write_text("```sh\nexit 42\n```\n")
            self.assertEqual(checks.skill_shell(), 0)
            doc.write_text("```bash\nif :\n```\n")
            with self.assertRaisesRegex(ValueError, "Invalid shell"):
                checks.skill_shell()

    def test_same_module_name_in_isolated_directories(self):
        test = """import unittest
from helper import observed
class Cases(unittest.TestCase):
    def test_observation(self):
        self.assertEqual(observed, {})
"""
        paths = []
        for n in (1, 2):
            folder = self.root / str(n)
            folder.mkdir()
            (folder / "helper.py").write_text(f"observed = {n}")
            module = folder / "test_observed.py"
            module.write_text(test.format(n))
            paths.append(module)
        selected = [str(p.relative_to(self.root)) for p in paths]
        plan = dict(selected=selected, inventory={name: dict(provider="python") for name in selected})
        with patch.object(checks, "PROJECT", self.root), patch.object(checks, "admission", return_value=nullcontext()):
            self.assertEqual(checks.dispatch(checks.options(["integration", "--out", str(self.root / "run")]), plan), 0)
        self.assertEqual(len(list((self.root / "run").glob("check-*.log"))), 2)

    def test_empty_skipped_failed_and_missing_providers(self):
        file = self.root / "test_external.py"
        for body in (None, "pass", "import not_a_real_test_requirement",
                     "import unittest\nclass T(unittest.TestCase):\n def test_x(self): self.skipTest('missing')",
                     "import unittest\nclass T(unittest.TestCase):\n def test_x(self): self.fail('failure')"):
            if body is not None:
                file.write_text(body)
            result = subprocess.run([sys.executable, "-B", checks.__file__, "_unit", file],
                                    capture_output=True, timeout=15)
            self.assertNotEqual(result.returncode, 0, result.stdout)


if __name__ == "__main__":
    unittest.main()
