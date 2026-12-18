# Headless Atlas comparison

Run after identifying the published reference and before modeling detail. Use an isolated checkout, a trusted stage script and private output. A Blender stage executes Python. Do not run untrusted stages or publish the output. Keep the artist's master closed. The comparison never saves the Blender scene or transfers assets.

## Inputs

Use the existing benchmark Python with NumPy and Pillow, plus Blender in background mode. No add-ons. Use the project's existing exclusive wrapper and the private disposable project operator. Set R to the absolute copied benchmark/run-comparison.sh path, lane to its disposable project name and caseDir to the private case directory. From the checkout root run the following.

```bash
T="$PWD/Crossing/Tools/KitTransfer/Blender"
V="$PWD/benchmark/.venv/bin/python"
BINARY=/Applications/Blender.app/Contents/MacOS/Blender
"$R" --mesh "$lane" run "$V" -B "$T/atlas_compare.py" \
  "$caseDir/config.json" "$T/heavy_stage.py" "$caseDir/first" \
  --blender "$BINARY" --lod 0 --fit
```

The example loads the pre-existing complete near Heavy as a control. Use an inexpensive whole blockout for new work. Supply a new directory each time. Compare subsequent changes with `--camera "$caseDir/first/camera.json"` in place of `--fit`. Omit both options for the supplied camera, useful when architecture has too few reliable anchors. Use `--quick` only for a diagnostic matched frame. The complete comparison must include reverse and orthographic inspection.

For these private trials, inputs are in design/review/atlas-pilots under CU-N14, FS-N12 and market-match. Use the corresponding survey revision's stage.py for the market. Both layout rivals must have equal developed dimensions, opening order, height and camera. Preserve the original common frontage as a separate control.

## A new case

Provide a JSON object. Use a native unmirrored image without stretching or rotating. Keep the full original, source crop rectangle and SHA-256 alongside a detail. Native pixel coordinates start at the upper left. All 3D coordinates use Blender world metres, Z up. The stage and annotations must describe the same exact pose and level.

|Field|Meaning|
|---|---|
|asset, plate, sha256|Asset ID, path relative to checkout root or absolute private path, and expected source digest. The driver records the digest if absent.|
|camera|Object with eye and target arrays of three coordinates, lens in mm and shift as two Blender sensor offsets. Horizontal sensor 36 mm, square pixels, world up, zero roll.|
|confidence, notes|Registration confidence, evidence and limits. Record any disagreement among different perspective cues.|
|outline, holes, exclude|One outer polygon of [x,y] pairs, then two arrays of polygons. Trace genuine open space. Exclude occluders and inference. Do not mask errors.|
|landmarks|Map stable names to objects with pixel [x,y], world [x,y,z] and role fit, check or critical. Save uncertainty if known. Keep independent anchors and do not classify a guessed point as visible.|
|ratios, angles|Arrays of four names for segment AB divided by CD, or two names for a directed segment measured clockwise in screen coordinates. Choose sufficiently long baselines. Reversed endpoint order changes the angle.|

A stage exposes `stage(root, asset, lod)`. Start with an empty scene. Link or load the relevant master, evaluate all moving attachments at known sockets and verify contacts. Leave only relevant meshes visible. Keep registration in metres. The driver replaces all materials for clay. Set an object's custom property `mask` to false for context present in clay but absent from the measured shape, such as a shop interior. This also requests a separate stage-material preview, which does not reproduce Unity lighting. Review objects that occlude the subject and exclude their image regions. The sample heavy_stage.py reads native prefab offsets, runtime scale, ammunition load, turret and drum buffers. Recheck it when those inputs change. Its LOD0 markers must not be assigned to missing detail in a coarse proxy.

## Limits and validation

The optional fit holds the target, roll and lens fixed. It adjusts orbit, distance and two shifts from four or more preselected correspondences with a bounded regularized least-squares update. It does not solve general camera calibration. The independent Blender projection checks the resulting fit RMS. Review any bound hit and compare held-out errors. A new fit that improves overlap but worsens an independent mark is a sensitivity result. It cannot validate the design.

Each directory saves input and camera records, pose matrices, a copy of the stage, original at native resolution, clay, mask, overlay, silhouette differences, landmark vectors, ranked offsets, JSON metrics and Blender log. Preserve dependencies and the master revision too. Orange is missing material, cyan is excess and purple is excluded. Scores normalize by the traced reference bounding-box diagonal. A 2D ratio is a projected relationship, not an engineering measurement. The metric routine never grants acceptance.

Run the local controls with the following command.

```bash
(cd "$T" && "$V" -B -m unittest test_atlas_compare test_atlas_metrics)
```

These check projection, withheld data, degeneracy, synthetic overlap, missing evidence and bad comparisons. Compare with a previously approved, camera-matched case of the same kind before using numerical guides as production tolerances. Review every real result independently against the complete plate. Keep the ordinary game view and the saved Atlas view separate.

Open index.html from a completed directory to slide between the plate and study at the original aspect ratio. Select silhouette, landmark offsets, trace or exclusions to inspect the evidence. The links open the original, camera and raw measurements. The viewer needs no web service.

Set `required_parts` in each case to a dictionary of unique mesh-name prefixes and minimum counts. For example, CU-N14 near uses `{"CombatHeavyCU_LOD":1,"QuayReel_LOD":1,"Upper spar":4,"Foot crown":4}`. A failed count leaves parts.json and the render log, without a score. Verify the actual frame too. Prefix counts do not establish that parts are visible, correctly placed or connected. Choose corresponding proxy names for a true blockout.
