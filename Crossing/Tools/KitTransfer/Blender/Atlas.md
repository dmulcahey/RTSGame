# Headless Atlas comparison

Run after identifying the published reference and before modeling detail. Use an isolated checkout, a trusted stage script and private output. A Blender stage executes Python. Do not run untrusted stages or publish the output. Keep the artist's master closed. The comparison never saves the Blender scene or transfers assets.

Apply the [static human rule](../../Atlas/README.md#standing-rule-for-static-humans) before fitting cameras or preparing any tier. Keep figures and their personal props out of the assembly and its anchors, component selectors, minimum counts and preflight rules. Retain the original art. Trace only their visible pixels in `static_humans` and review the covered equipment in another registered view. Treat any figure visible in a finished mesh as a defect. Use the [source marker](../README.md#before-every-mesh-build) for private reference objects.

## Inputs

Use the [isolated slot](../../Atlas/README.md#run-a-production-case) and set `caseDir` to the private case directory. From the checkout root, resolve the host Python with NumPy and Pillow. The comparator resolves Blender through the same toolchain as preflight and [export](README.md#editor-transfer). Blender uses its bundled Python, a temporary user configuration, factory startup, offline mode and disabled autoexec. Only trusted local scripts belong here. Leave user add-ons disabled.

```bash
T="$PWD/Crossing/Tools/KitTransfer/Blender"
R="${ATLAS_WRAPPER:-$PWD/benchmark/run-comparison.sh}"
V="$(Crossing/Tools/python.sh --atlas Crossing/Tools/toolchain.py atlas --path python)"
"$R" --mesh "$ATLAS_SLOT" run "$V" -B "$T/atlas_compare.py" \
  "$caseDir/config.json" "$T/heavy_stage.py" "$caseDir/first" \
  --lod 0 --fit
```

Inspect discovery with `Crossing/Tools/python.sh --atlas Crossing/Tools/toolchain.py blender --path blender`. The comparator's explicit `--blender` takes priority over `ATLAS_BLENDER`, then `BLENDER_BIN`. Set `ATLAS_PYTHON` only for an equivalent locked uv environment. [Verify or restore the Homebrew-based interpreter](../../dependencies/README.md#python) before starting a slot. Invalid explicit overrides fail. The standalone comparator propagates Blender script failures as exit code 17. The Atlas case runner records a failed check and stops dependants. Inspect the private render log for the cause.

Choose `--lod` from the [part inventory](../TRANSFER.md#transfer-a-registered-blender-master). The default is 0. The parser accepts indices from zero through `lod.read().maximum - 1`. The stage must reject a level absent from the primary part. For example, `WalkerCU_LOD3` requires a Walker stage that loads that exact mesh. Check the staged geometry at each requested level.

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
|static_humans|Optional polygons in the same native coordinates as exclude. They apply to silhouette, camera fitting and component comparisons. Supply the same registration for previous and current captures.|
|landmarks|Map stable names to objects with pixel [x,y], world [x,y,z] and role fit, check or critical. Save uncertainty if known. Keep independent anchors and do not classify a guessed point as visible.|
|ratios, angles|Arrays of four names for segment AB divided by CD, or two names for a directed segment measured clockwise in screen coordinates. Choose sufficiently long baselines. Reversed endpoint order changes the angle.|

A stage exposes `stage(root, asset, lod)`. Start with an empty scene. Link or load the relevant master, evaluate all moving attachments at known sockets and verify contacts. Leave only relevant meshes visible. Keep registration in metres. The driver replaces all materials for clay. Set an object's custom property `mask` to false for context present in clay but absent from the measured shape, such as a shop interior. This also requests a separate stage-material preview, which does not reproduce Unity lighting. Review objects that occlude the subject and exclude their image regions. The sample `heavy_stage.py` requires a declared body level and limits the turret and drum to their own last available levels. It uses native prefab sockets, ring and rise factors and the default ammunition load at author scale. Recheck it when those inputs change. Verify the live `RidgeWalkerFit` and match scale in the player. Its LOD0 markers must not be assigned to missing detail in a coarse proxy.

## Limits and validation

The optional fit holds the target, roll and lens fixed. It adjusts orbit, distance and two shifts from four or more preselected correspondences with a bounded regularized least-squares update. It does not solve general camera calibration. The independent Blender projection checks the resulting fit RMS. Review any bound hit and compare held-out errors. A new fit that improves overlap but worsens an independent mark is a sensitivity result. It cannot validate the design.

Each directory saves input and camera records, pose matrices, a copy of the stage, original at native resolution, clay, mask, overlay, silhouette differences, landmark vectors, ranked offsets, JSON metrics and Blender log. Preserve dependencies and the master revision too. Orange is missing material, cyan is excess and purple is excluded. Scores normalize by the traced reference bounding-box diagonal. A 2D ratio is a projected relationship, not an engineering measurement. The metric routine never grants acceptance.

From the [prepared Crossing directory](../../../README.md#project-checks), use the pinned check dispatcher outside any existing reservation.

```sh
Tools/check.sh targeted Tools/KitTransfer/Blender/test_atlas_compare.py \
  Tools/KitTransfer/Blender/test_atlas_metrics.py Tools/KitTransfer/Blender/test_atlas_components.py
```

These check projection, withheld data, degeneracy, synthetic overlap, missing evidence and bad comparisons. Compare with a previously approved, camera-matched case of the same kind before using numerical guides as production tolerances. Review every real result independently against the complete plate. Keep the ordinary game view and the saved Atlas view separate.

Open index.html from a completed directory to slide between the plate and study at the original aspect ratio. Select silhouette, landmark offsets, trace or exclusions to inspect the evidence. The links open the original, camera and raw measurements. The viewer needs no web service.

Set `required_parts` in each case to a dictionary of unique mesh-name prefixes and minimum counts. For example, CU-N14 near uses `{"CombatHeavyCU_LOD":1,"QuayReel_LOD":1,"Upper spar":4,"Foot crown":4}`. A missing required prefix stops preflight. Read `findings` in `preflight.json` and inspect `render.log`. Expect `parts.json` only after preflight returns. Verify the actual frame too. Prefix counts do not establish that parts are visible, correctly placed or connected. Choose corresponding proxy names for a true blockout.

The preflight report records `ignored_static_humans` and effective `required_parts`. Only exact retired identities and omitted figure objects are removed from part requirements. A prefix that also matches equipment retains its full minimum. Review mixed selectors and outdated contacts at intake. A figure cannot satisfy a missing equipment check or make an empty stage pass.

## Before paying for renders

Use [evaluated geometry preflight](Preflight.md) on the complete pose before rendering. The comparator invokes the same checks and records preflight.json. Unconfigured diagnostic operation cannot certify construction. Use the independent runtime sweep and matching mount, event and exposure tests for animated work.

## Component evidence

Add a `components` object to the same config. For example this fragment measures a loaded CU-N14 seat against the original 1536 × 1024 plate. The indicated lines are projected estimates. Check the actual registration, trace and exclusions for the approved plate before reuse.

```json
{
  "components": {
    "seat": {
      "prefixes": ["CombatHeavyCU", "QuayReel"],
      "neighbors": ["Lower tub", "Swivel base"],
      "crop": [465, 132, 885, 377],
      "section": ["y", 0],
      "outline": [[542,269],[548,227],[575,198],[655,175],[690,173],[739,178],[789,198],[805,218],[809,237],[825,244],[831,258],[825,277],[811,293],[791,302],[742,314],[687,315],[636,312],[595,306],[561,294],[547,283]],
      "exclude": [[[541,214],[552,203],[568,205],[558,230],[555,252],[541,257]]],
      "landmarks": {
        "wall_base": {"feature":"bottom","at":650,"pixel":[650,314]},
        "rim_top": {"feature":"top","at":650,"pixel":[650,175]}
      }
    }
  }
}
```

Run the original command twice in separate new directories, adding `--camera "$caseDir/first/camera.json" --previous "$caseDir/first"` on the second run in place of fitting. Use the same pose, dimensions, render configuration, naming conventions and stage-light setup. The tool rejects differences in asset ID, plate hash, native size, LOD, eye, target, focal length or lens shift. Fixed sensor width and roll are part of this tool version. Re-render both sides after a projection change. A first observation has no previous crop. Never synthesize one. If either comparison lacks a finish, both candidate crops use clay. Rerun a legacy baseline with the same selectors for local measurements.

- Keys contain ASCII letters, digits, underscores or hyphens. Each prefix selects all matching mesh object names. Optional `materials` filters faces by material name prefix. An optional `box` with two XYZ corners in world metres selects triangle centroids inside those limits. This identifies a region of a combined mesh. It does not cut the faces at the box. Confirm the selected region visually. Neighbor prefixes can also select remaining faces of that mesh.
- The crop uses native top-left pixel coordinates and an exclusive right and bottom edge. Outline, holes, exclusions and landmark pixels stay in **full plate** coordinates. Trace only visible boundaries of the selected region. Global exclusions also apply. Without a local trace the difference is unavailable. Use a different trace for a different target. Keep each feature large enough to judge at native resolution.
- A section specifies a Blender world axis and a coordinate in metres. For example ["y",0] measures XZ at Y=0. The tool intersects evaluated triangles with this plane. Coplanar faces and single-point contacts are skipped. The exact 3D segments, bounds and object names are in evaluated.json. Inspect interrupted contours, thickness and recess at the relevant station. A projected overlay alone cannot establish depth.
- `top`, `bottom`, `left` and `right` use the visible mask. Set `at` to a native column for vertical measurements or a row for horizontal ones. Otherwise the other coordinate is the median along the crop’s extremal edge. The feature must not be clipped by the crop. For construction guides use `center` for the evaluated world bounding-box center, or `min_x`, `max_z` etc. for the average of vertices within one micrometre of the requested extreme. These positions may lie behind other surfaces. Exclude inferred or hidden reference marks. A supplied whole-asset registration point is not an evaluated component measurement.
- Open **Components** in index.html. The local report links the original, candidate, previous, clay, ownership mask, neighbors, overlay, signed silhouette difference, landmark displacement and section. The mask uses Blender's accelerated triangle ray queries against the whole evaluated mesh scene at pixel centers, treating glass as opaque for ownership. It cannot measure transmission, displaced shading, hair or particles. Use equivalent explicit evaluated meshes for instanced components. Check the mask against the clay and use Unity for final appearance.
- Inspect measurements.json for pixel offsets and missing, extra and shared area in this region. Optional `reference` and `intended` metadata stay separate from actual bounds and projected observations. No threshold confers approval. If the selected component no longer exists, keep that failure. To compare its replacement, use a prior whole-asset run for context and record the change of membership.

The [scheduled checks](#limits-and-validation) include component comparisons. For evaluated geometry use the [preflight controls](Preflight.md#deliberate-controls).
