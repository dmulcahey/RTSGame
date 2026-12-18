import tempfile
import unittest
from pathlib import Path

import numpy as np
from PIL import Image

from atlas_registration import edge_distances
from atlas_regions import mask, measure, run


class RegionTest(unittest.TestCase):
    def setUp(self):
        self.region = dict(include=[[[1, 1], [14, 1], [14, 14], [1, 14]]])
        self.roi = mask((16, 16), self.region)
        self.rgb = np.zeros((16, 16, 3), dtype=np.uint8)

    def test_outside(self):
        self.rgb[~self.roi] = 255
        r = measure(self.rgb, self.roi, [[1, 0]])
        self.assertEqual(r["pixels"], 196)
        self.assertEqual(r["clipped_high"], 0)
        self.assertEqual(r["detail"]["3"]["rms"], 0)
        self.assertIsNone(r["shifts"]["1,0"]["correlation"])

    def test_repeat(self):
        self.rgb[:, ::2] = 255
        r = measure(self.rgb, self.roi, [[1, 0], [2, 0]])
        self.assertAlmostEqual(r["shifts"]["1,0"]["correlation"], -1)
        self.assertAlmostEqual(r["shifts"]["2,0"]["correlation"], 1)
        self.assertAlmostEqual(r["detail"]["1"]["rms"], 127.5)

    def test_registration_and_drift(self):
        with tempfile.TemporaryDirectory() as tmp:
            p = Path(tmp)
            frames = {}
            for frame, value in zip("abc", (1, 9, 1)):
                self.rgb[:] = value
                Image.fromarray(self.rgb).save(p/(frame+".png"))
                frames[frame] = dict(camera="A", image=frame+".png")
            cfg = dict(frames=frames, camera="A", registration="static", regions={"glass": self.region},
                       size=[16,16], compare=[["a","b"],["a","c"]],
                       sequences=[dict(frames=list("abc"), alignment="static, equal intervals")])
            res = run(cfg, p)
            self.assertEqual([d["regions"]["glass"]["rgb_mae"] for d in res["comparisons"]], [8,0])
            self.assertEqual(res["sequences"][0]["regions"]["glass"]["acceleration_rms"],16)
            frames["c"]["camera"] = "B"
            with self.assertRaisesRegex(ValueError,"camera"):
                run(cfg, p)
            cfg["size"] = [20,20]
            with self.assertRaisesRegex(ValueError,"capture"):
                run(cfg, p)

    def test_empty(self):
        with self.assertRaises(ValueError):
            mask((16, 16), dict(**self.region, exclude=self.region["include"]))
        with self.assertRaises(ValueError):
            mask((8, 8), self.region)

    def test_uv(self):
        q = [[[0,0,0,0,0,1,2],[1,0,0,1,0,0,2],[1,2,0,1,2,0,0],[0,2,0,0,2,1,0]]]
        self.assertEqual(edge_distances(q,.001)["along"]["max_error_m"], 0)
        q[0][3][4] += .01
        self.assertEqual(edge_distances(q,.001)["along"]["outside_tolerance"],1)
        q[0][1][3] = float("nan")
        with self.assertRaises(ValueError):
            edge_distances(q,.001)


if __name__ == "__main__":
    unittest.main()
