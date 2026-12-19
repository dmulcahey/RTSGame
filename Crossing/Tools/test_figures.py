"""Positive and deliberate rejection cases for the player asset check."""
from pathlib import Path
import tempfile
import unittest

from check_figures import ROOT, check


class FigureIsolation(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.assets = self.root / "Assets"
        self.assets.mkdir()
        (self.root / "SourceAssets").symlink_to(ROOT / "SourceAssets", target_is_directory=True)

    def test_equipment_and_mobile_crews_remain(self):
        (self.assets / "FreightRack.prefab").write_text("m_Name: FreightRack")
        (self.assets / "Riders.cs").write_text('return IsAboard(crew) ? "Passenger" : "Crew";')
        self.assertGreater(check(self.root), 0)

    def test_renamed_model_rejected(self):
        rig = ROOT / "SourceAssets/DeferredFigures/People/Freight.fbx"
        (self.assets / "Rider.fbx").write_bytes(rig.read_bytes())
        with self.assertRaisesRegex(ValueError, "Copied figure"):
            check(self.root)

    def test_embedded_reference_rejected(self):
        meta = ROOT / "SourceAssets/DeferredFigures/Kits/HarborEast.prefab.meta"
        guid = next(row for row in meta.read_text().splitlines() if row.startswith("guid: "))
        (self.assets / "Landing.prefab").write_text("m_SourcePrefab: {" + guid + ", type: 3}")
        with self.assertRaisesRegex(ValueError, "Reference to an archived"):
            check(self.root)

    def test_runtime_lookups_rejected(self):
        (self.assets / "Building.cs").write_text('Resources.Load("Valley/Kits/HarborWest");')
        with self.assertRaisesRegex(ValueError, "Retired figure lookup"):
            check(self.root)


if __name__ == "__main__":
    unittest.main()
