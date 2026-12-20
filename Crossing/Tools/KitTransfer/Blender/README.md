# Cutwater review

For other assets use [Blender masters and level editing](Masters.md), [lead rigs](Leads/README.md) or [generated geometry](Generated/README.md).

## Asset and scope

Use the reviewed CU-N03 plate from the coast issue. Local X is starboard, Y goes to the bow, Z is up and the still waterline is zero, in metres. Unity maps these to X, Z, Y. Keep Cutwater, CutwaterGlass and the pre-existing CutwaterGun distinct. The turret is deliberately absent from the isolated Blender plates. Compare the assembled boat in the game for actual bearing, wake, firing and recoil.

## Editable source

Use [Cutwater.blend](Cutwater.blend) for edits. Regenerating from the original Python construction file discards hand adjustments. The current hull and canopy each have three source collections. Their counts and thresholds come from [RidgeLod.json](../../../Assets/Resources/RidgeLod.json). Keep each collection name aligned with its part and level. The master is never saved from an export session. Export trusted local sources in Blender background mode.

* Model geometry inside the ±2 m half-beam and ±5.75 m half-length. Preserve the bearing support at (0, 2.37, 1.15).
* Each material is named P_AARRGGBB_description. RGB is the visible sRGB paint. The first byte reserves the existing emission and surface codes. Use 00 on the visor. The inspected Blender material is a lighting aid. Runtime reflection and smoothness come from the game shaders.
* Mark planar opaque panels with `ridge_edges`. Only a marked quad with all four evaluated edges at least 0.025 m long exports the two distance pairs for the shader. Shorter edges or triangulated panels lose the band. Portholes and glass intentionally have no implicit frame seams.
* Inspect the lamination at both angles and all relevant levels. Check real frame thickness and shading at the leading corner. Do not use a normal map or dark paint to stand in for an opening.

## Editor transfer

Use the [guarded transfer adapter](../TRANSFER.md) to inspect and update the six current levels in an isolated project. It checks the reviewed source digests and stages the importer before the FBX. Follow the [vertex data contract](Channels.md). Reuse the private authoring Library for alternatives and require an independent native reopen without the FBX before integration.


The Blender file is the source. For inspection without export use Atlas preflight. A diagnostic comparison can render held geometry. It never approves a transfer. To export the reviewed file from a disposable checkout use the [isolated slot](../../Atlas/README.md#run-a-production-case) and the [shared background launcher](background.py). It resolves [the Blender executable](Atlas.md#inputs) and the matching trusted exporter. It never runs the authoring generator.

```sh
R="${ATLAS_WRAPPER:-$PWD/benchmark/run-comparison.sh}"
"$R" --mesh "$ATLAS_SLOT" run "$PWD/Crossing/Tools/python.sh" --atlas "$PWD/Crossing/Tools/KitTransfer/Blender/background.py" Cutwater "$DEST" --review
```

Set DEST to a fresh absolute path outside the checkout under an existing parent. The diagnostic report gives nominal dimensions, material counts, the triangle counts for each level and an FBX digest. The FBX writer can include a new creation time on every run. Verify its current transfer digest and compare the decoded geometry from the native reopen.

Preserve every GUID. Only changed native meshes enter the client payload. Follow [source adoption](../TRANSFER.md#adopt-a-reviewed-edit) to keep the reviewed `Cutwater.blend` and complete `Cutwater.json` together. A successful import still requires a mounted review at 16 and 38 metres and a threshold-level reflected view with the live camera.

Use [the Atlas comparator](Atlas.md) for assembled geometry review before transfer.
