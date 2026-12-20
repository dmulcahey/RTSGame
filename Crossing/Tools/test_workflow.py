"""Exercise only the documented, offscreen grouped-capture reader on private fixtures."""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


class GroupedCapture(unittest.TestCase):
    def test_planned_groups(self):
        skill = Path(__file__).resolve().parents[2] / ".agents/skills/crossing-playtest"
        reader = skill / "scripts/check_groups.py"
        self.assertIn('scripts/check_groups.py "$plan" "$result"', (skill / "SKILL.md").read_text())
        with tempfile.TemporaryDirectory() as tmp:
            plan, result = Path(tmp) / "cases.txt", Path(tmp) / "result.log"
            plan.write_text("west\neast\n")
            for names in (("west", "east"), ("west",), ("west", "west"), ("east", "west")):
                with self.subTest(names=names):
                    rows = "".join(f"ENTER {n}\nCHECK-PASS {n}\n" for n in names)
                    result.write_text(rows + "PASS siting driver 2 frames\n")
                    run = subprocess.run([sys.executable, "-B", reader, plan, result],
                                         capture_output=True, text=True, timeout=10)
                    if names == ("west", "east"):
                        self.assertEqual(run.returncode, 0, run.stderr)
                        self.assertIn("PASS 2 planned groups", run.stdout)
                    else:
                        self.assertNotEqual(run.returncode, 0)
                        self.assertIn("FAIL ", run.stderr)


if __name__ == "__main__":
    unittest.main()
