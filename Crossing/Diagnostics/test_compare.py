import json
import tempfile
import unittest
from pathlib import Path

import runner
from verify import compare


class ParityTests(unittest.TestCase):
    def test_changed_trace_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            a, b = (Path(directory) / name for name in ("reference", "accelerated"))
            row = dict(tick=30, winner=-1, digest="abc", seats=["one", "two"],
                       orders=1, events=2, missed=0, history="xyz")
            for folder, speed in ((a, 1), (b, 10)):
                folder.mkdir()
                runner.save(folder / "case.json", {"speed": speed})
                runner.save(folder / "result.json", dict(row, status="passed", stateHash=row["history"]))
                (folder / "checkpoints.jsonl").write_text(json.dumps(row))
            self.assertEqual(compare(a, b), 1)
            for key in ("digest", "history", "seats", "orders", "winner"):
                (b / "checkpoints.jsonl").write_text(json.dumps({**row, key: "changed"}))
                with self.assertRaisesRegex(ValueError, "tick 30 in " + key):
                    compare(a, b)


if __name__ == "__main__":
    unittest.main()
