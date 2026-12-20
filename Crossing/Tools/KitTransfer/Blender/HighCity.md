# Distant districts

[HighCity.blend](HighCity.blend) owns both fixed skylines. Open a private copy to edit. The eastern gardens follow CU-W01, the western thermal basins follow FS-W01. They always occupy the same public hills, regardless of who deploys there. Keep the stepped terrain, arch openings, paired spires, folded crowns and tilted vent banks. Exclude figures.

Each top collection produces one native mesh per level, using the [environmental catalogue](../../../Assets/Valley/Resources/Valley/Horizons/HorizonLod.json) and the [shared LOD rules](../../lod.py). Edit the district collections in basin metres. The standard [kit channels](Masters.md) use Blender XYZ for Unity XZY. A linked duplicate shares a mesh and its vertex groups. Keep object transforms to translation, rotation and positive uniform scale. Triangulate edits, preserve split points, keep the single Field works material, linear RidgePaint with zero alpha, authored RidgeNormal and the two packed edge layers. The exporter bakes local occlusion into the paint before combining the pieces. Each combined district level must have at most 65,535 vertices. Each successor must have strictly fewer triangles than its predecessor.

* Level zero uses all ordinary objects. Mark complete components in the Close vertex group for omission at lower levels. The optional numeric ridge_ratio custom property simplifies a temporary surface at level one. Further declared levels use cumulative Drop2, Drop3 and later groups, and their own ridge_ratio_2, ridge_ratio_3 and later values relative to level zero.
* To replace one component at a lower level, make an independent object in the same district. Set the string ridge_replaces to the original object's name and the integer ridge_level to the target level. Both objects export even when hidden in the viewport. Keep a single replacement per original per level. A replacement bypasses automatic reduction.
* Moving vertices or editing topology can change `ridge_shape`. Choose `--normals geometry` for normals from the edited shape or `--normals authored` to preserve revised normal vectors. The default `auto` refuses a changed shape.

Run from the repository root. The [exporter](horizons.py) schedules background Blender itself. Use an empty private destination for each check. Start with the unchanged master.

```sh
P=Crossing/Tools/python.sh
B=Crossing/Tools/KitTransfer/Blender
D="$(mktemp -d)"
"$P" --atlas -B "$B/horizons.py" --out "$D/control"
```

For example, after editing only the eastern level one treatment in a copy named HighCity.blend, use the following command with the same shell variables.

```sh
"$P" --atlas -B "$B/horizons.py" --master "$D/HighCity.blend" --edit HighGardens_LOD1 --out "$D/candidate"
```

Declare every expected changed key once. Unexpected differences, a missing tier or a failed native readback stop the export. Inspect the private log, confirm inputs, then repeat in fresh scratch. Review the candidate master and just the changed native assets in a sealed copy. Preserve existing GUIDs. The exporter leaves the working Blender scene unsaved. Once the reviewed master and changed native files are staged together, rerun that copy’s `horizons.py` with fresh output and omit `--edit`. Repeat the selected `--normals authored` or `--normals geometry` for a changed shape.

[ValleySkyline](../../../Assets/Valley/ValleySkyline.cs) uses relative projected height for the main view and the declared reflection tier on a separate camera layer. Keep these layers mutually exclusive. Native readback verifies geometry and channels. Confirm the engine import, shoreline views, normal zoom transitions, full map, reflections and independent artistic review separately.
