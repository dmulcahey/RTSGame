"""Small synthetic calibration fixtures. All images exist only in a temporary case."""
import json
from pathlib import Path
import tempfile
import unittest

from PIL import Image, ImageDraw

from atlas_metrics import score


def rectangle(left, top, right, bottom):
    return [[left, top], [right, top], [right, bottom], [left, bottom]]


class TestAtlasMetrics(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.d = Path(tmp.name)
        self.outline = rectangle(10, 10, 70, 90)  # diagonal exactly 100
        self.points = dict(zip("abcd", self.outline))
        self.points.update(e=[30, 30], f=[40, 30], g=[40, 40])
        marks = {key: {"pixel": xy, "role": "fit" if key in "abcd" else
                      "critical" if key == "g" else "check"} for key, xy in self.points.items()}
        self.config = dict(asset="synthetic", confidence="low", outline=self.outline,
                           landmarks=marks, ratios=[list("efab")], angles=[list("fg")])
        Image.new("RGB", (128, 100), "blue").save(self.d/"original.png")
        self.mask = Image.new("RGBA", (128, 100))
        ImageDraw.Draw(self.mask).polygon(list(map(tuple, self.outline)), fill="white")

    def evaluate(self):
        (self.d/"config.json").write_text(json.dumps(self.config))
        (self.d/"projected.json").write_text(json.dumps(self.points))
        self.mask.save(self.d/"mask.png")
        self.mask.save(self.d/"clay.png")
        result = score(self.d)
        self.assertEqual(json.loads((self.d/"score.json").read_text()), result)
        self.assertIsNone(result["verdict"])
        return result

    def test_identical(self):
        src = (self.d/"original.png").read_bytes()
        r = self.evaluate()
        self.assertEqual(r["iou"], 1)
        for key in ("held_out_median", "critical_max", "max_ratio_error", "max_angle_error_deg"):
            self.assertEqual(r[key], 0)
        self.assertEqual(src, (self.d/"original.png").read_bytes())
        self.assertIn("no verdict", (self.d/"summary.txt").read_text())
        for name in ("overlay", "silhouette-diff", "landmark-offsets", "reference-mask", "exclusion-mask"):
            with Image.open(self.d/(name+".png")) as im:
                self.assertEqual(im.size, (128, 100))

    def test_displacement(self):
        self.points.update(a=[10, 98], f=[50, 30], g=[60, 30])
        r = self.evaluate()
        self.assertAlmostEqual(r["held_out_median"], .1)
        self.assertAlmostEqual(r["critical_max"], 500**.5/100)
        self.assertEqual(r["landmarks"]["g"]["dy"], -10)
        self.assertAlmostEqual(r["max_ratio_error"], abs(2*60/(60**2+88**2)**.5-1))
        self.assertEqual(r["max_angle_error_deg"], 90)

    def test_figure_trace_does_not_mask_adjacent_equipment(self):
        self.config["static_humans"] = [rectangle(35,35,44,44)]
        ImageDraw.Draw(self.mask).rectangle((35,35,45,44), fill=0)
        r = self.evaluate()
        self.assertEqual(r["pixels"]["excluded_reference"], 100)
        self.assertEqual(r["pixels"]["missing"], 10)
        self.assertIsNone(r["critical_max"])
        self.assertEqual(r["held_out_count"], 2)

    def test_visible_hole_and_extra(self):
        self.config["holes"] = [rectangle(16, 16, 25, 25)]
        draw = ImageDraw.Draw(self.mask)
        draw.rectangle((80, 10, 89, 19), fill="white")
        draw.rectangle((55, 10, 59, 19), fill=0)
        r = self.evaluate()
        self.assertEqual(r["pixels"]["missing"], 50)
        self.assertEqual(r["pixels"]["extra"], 200)
        self.assertAlmostEqual(r["iou"], (61*81-150)/(61*81+100))

    def test_occlusion_and_missing(self):
        self.config["exclude"] = [rectangle(35, 35, 85, 55)]
        ImageDraw.Draw(self.mask).rectangle((35, 35, 85, 55), fill=0)
        self.points["g"] = [110, 60]
        del self.points["f"]
        r = self.evaluate()
        self.assertEqual(r["iou"], 1)
        self.assertEqual(r["held_out_count"], 1)
        self.assertIsNone(r["critical_max"])
        self.assertIsNone(r["max_angle_error_deg"])
        self.assertEqual(r["pixels"]["excluded_reference"], 36*21)

    def test_fully_excluded(self):
        self.config["exclude"] = [self.outline]
        r = self.evaluate()
        self.assertIsNone(r["iou"])
        self.assertIsNone(r["held_out_median"])

    def test_wrap_and_collapse(self):
        self.config["landmarks"]["g"]["pixel"] = [10, 31]
        self.points["g"] = [10, 29]
        self.points["e"] = self.points["f"]
        r = self.evaluate()
        self.assertAlmostEqual(r["max_angle_error_deg"], 3.818304866, places=6)
        self.assertIsNone(r["max_ratio_error"])

    def test_size(self):
        self.mask = self.mask.resize((80, 60))
        with self.assertRaises(ValueError):
            self.evaluate()


if __name__ == "__main__":
    unittest.main()
