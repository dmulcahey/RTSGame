"""Exercise resizing against an isolated copy of the real C# catalogue."""
import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest

import scale


class ScaleEdits(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.path = Path(work.name) / scale.SOURCE.name
        self.start = scale.SOURCE.read_bytes()
        self.path.write_bytes(self.start)
        self.sheet = self.path.with_suffix(".csv")

    def invoke(self, *args):
        with contextlib.redirect_stdout(io.StringIO()) as out:
            scale.main(list(args), self.path)
            return out.getvalue()

    def refused(self, *args):
        before = self.path.read_bytes()
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as stopped:
            self.invoke(*args, "--apply")
        self.assertEqual(2, stopped.exception.code)
        self.assertEqual(before, self.path.read_bytes())

    def test_round_trip(self):
        listing = self.invoke("list")
        self.sheet.write_text(listing)
        self.assertEqual(80, len(listing.splitlines()) - 1)
        self.invoke("resize", "--all", "--by", "1.07")
        self.assertEqual(self.start, self.path.read_bytes())
        first = scale.catalogue(self.path.read_text())
        self.invoke("resize", "--all", "--by", "1.07", "--apply")
        second = scale.catalogue(self.path.read_text())
        self.assertEqual(set(first), set(second))
        for key, row in first.items():
            self.assertEqual(row["source"], second[key]["source"])
            self.assertTrue(all(b > a for a, b in zip(scale.dimensions(row), scale.dimensions(second[key]))))
        self.invoke("import", str(self.sheet), "--apply")
        self.assertEqual(self.start, self.path.read_bytes())

    def test_decorative_figures_are_archived(self):
        retired = json.loads(Path(__file__).with_name("Atlas").joinpath("retired-figures.json").read_bytes())
        active = scale.catalogue(self.path.read_text())
        for name in retired["kits"]:
            self.assertNotIn(name, active)
            self.refused("resize", name, "--by", "1.2")

    def test_pad_and_separate_heights(self):
        source = scale.catalogue(self.path.read_text())
        self.invoke("resize", "CU-Tower", "--width", "12.3455", "--height", "17", "--apply")
        final = scale.catalogue(self.path.read_text())
        for key, row in source.items():
            w, d, h = scale.dimensions(row)
            if key in ("CU-Tower", "FS-Tower"):
                w = 12346
            if key == "CU-Tower":
                h = 17000
            self.assertEqual(scale.dimensions(final[key]), (w, d, h))
        self.assertIn("Already at", self.invoke("resize", "CU-Tower", "--height", "17", "--apply"))

    def test_independent_roles(self):
        old = scale.catalogue(self.path.read_text())
        self.invoke("resize", "CU-Scout", "FS-Heavy", "Larch", "--by", "1.03", "--apply")
        new = scale.catalogue(self.path.read_text())
        self.assertEqual({"CU-Scout", "FS-Heavy", "Larch"},
                         {k for k in old if old[k]["size"] != new[k]["size"]})

    def test_reject_bad_edits(self):
        for value in ["0", "-1", "0.0001", "NaN", "inf", "2e10", "3.4m"]:
            self.refused("resize", "CU-Scout", "--height", value)
        self.refused("resize", "Unknown", "--by", "2")
        self.refused("resize", "--all", "--height", "3")
        self.refused("resize", "FS-Heavy", "--by", "2", "--width", "5")
        self.refused("resize", "CU-Scout", "CU-Scout", "--by", "2")
        for values in ["CU-Base,100,200,300\nFS-Base,200,200,300",
                       "FS-Dock,1,2,3\nFS-Dock,1,2,3", "unknown,1,2,3", "Fir,1,2,3,4"]:
            self.sheet.write_text(",".join(scale.FIELDS) + "\n" + values + "\n")
            self.refused("import", str(self.sheet))

    def test_preserve_concurrent_edit(self):
        self.path.write_bytes(self.start + b"\n")
        with self.assertRaises(ValueError):
            scale.replace(self.path, self.start, b"different")
        self.assertEqual(self.path.read_bytes(), self.start + b"\n")
        self.assertEqual([self.path], list(self.path.parent.iterdir()))


if __name__ == "__main__":
    unittest.main()
