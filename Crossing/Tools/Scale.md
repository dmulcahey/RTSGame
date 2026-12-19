# Resizing a Ridge design

[Return to the player guide](../README.md) · [Physical catalogue](../Assets/Core/RidgeScale.cs) · [Resize command](scale.py)

The game and the Atlas measurement generator read one catalogue. Each key has an immutable reference size and an editable field size in millimetres. The order is **width, depth, height** in the model's own frame. Unity Y is vertical. A clockwise bearing rotates the footprint in tenths of a degree. Field dimensions can include an operating envelope such as a folding ramp. They describe a design in use, so a roof or grip may sit inside the stated limits.

## Preview and apply

Run from the project root. List one or more keys, or omit them to see all 80 active designs (41 faction roles and 39 world assemblies). Resize takes metres and rounds once to the nearest millimetre. A factor multiplies the current field size. Add `--apply` to commit an edit to the catalogue.

```sh
python3 -B Crossing/Tools/scale.py list CU-Tower FS-Tower
python3 -B Crossing/Tools/scale.py resize CU-Tower --height 16.25
python3 -B Crossing/Tools/scale.py resize CU-Scout FS-Scout --by 1.03
python3 -B Crossing/Tools/scale.py resize CU-Tower --height 16.25 --apply
```

A tower, HQ, depot or dock uses the same foundation on both sides. Changing one width or depth updates the paired foundation in the same edit. Each side keeps its own height unless requested. The preview prints every changed key. A whole-library proportional test uses `resize --all --by 1.01`.

For a batch, keep a copy of the original CSV outside the repository, edit a duplicate and import it. The header is `key,width_mm,depth_mm,height_mm`. Partial lists are valid. Duplicate keys, incompatible shared foundations, missing axes and nonpositive dimensions fail before writing.

```sh
work=$(mktemp -d)
python3 -B Crossing/Tools/scale.py list > "$work/original.csv"
cp "$work/original.csv" "$work/edited.csv"
# Edit edited.csv, then preview and apply it.
python3 -B Crossing/Tools/scale.py import "$work/edited.csv"
python3 -B Crossing/Tools/scale.py import "$work/edited.csv" --apply
# On an isolated experiment, restore the starting dimensions after review.
python3 -B Crossing/Tools/scale.py import "$work/original.csv" --apply
```

## What is outside the catalogue

The original survey also measured four decorative people. Their [source files](../SourceAssets/DeferredFigures/README.md) are preserved outside Unity. Ignore any figures shown in an Atlas scene when fitting, building or verifying an assembly. Keep doors, lift cars, controls, cargo, ramps and access clearances functional. Human units will require independent assets and orders in a future pass.

## What follows the size

* Buildings use their local foundation, surveyed grade, entrances, weapons, roof and picking surfaces. The main gun, gallery, lift and door fittings have separate joints. A cylinder's firing surface can lie inside its foundation.
* The mobile designs drive stance, travel clearance, selection, tools and cargo. The chassis, feet and weapons have separate motion. The Far Shore lead keeps the approved gameplay scale. Cinematic source artwork is untouched.
* The dock derives dry and submerged lengths from the same frame. Ferry stations, ramps and transfer paths must still accommodate the intended passengers. Construction sites do not reserve a future launch lane.
* The other catalogue entries include modular market rooms, people, vegetation, ore, wrecks, signals and support equipment. Preserve the distinction between a local socket, its parent's transform and a separately sized actor. Apply each ratio exactly once.

Keep the original imported meshes, materials and reference dimensions. Prefer a transform and a fitted socket for a change of size. If geometry cannot support the new fit, isolate that part and verify it across every detail level. A successful edit means the values were written. It does not prove that a larger machine can clear the same doorway, turn on the same deck or fit an existing map.

## Check a change

```sh
python3 -B Crossing/Tools/test_scale.py
cd Crossing
./Tools/scenario.sh suite SCALE
./Tools/scenario.sh suite SCENARIOS
./Tools/host.sh
./Tools/check.sh
```

1. Check the diff. Only the operating triple should change for each selected row. Recompile the clients and helper together. Use the same build at each seat.
2. Check upright and rotated placement, contacts, ingress, paid release, firing range and visible impact, carrying, occlusion and selection. Run the workstation checks offscreen in isolation. Compare the same cameras and replay conditions at each size. Keep a deliberate obstruction as a control.
3. Run the original scenario assertions. Retain a replay that diverges and create an independent candidate recording from the same inputs when the starting world changes. See [scenario upgrades](../Tests/SCENARIO-UPGRADES.md). Never replace an original recording, a player's save or a failing expectation.
4. Regenerate the Atlas measurements and affected notes from the compiled catalogue. Verify both banks, fitted dimensions, service clearances and controls against the reviewed schedule. Keep the source artwork and any private review material separate from the game repository. Refresh the player guide if a control or a physical rule changed.
