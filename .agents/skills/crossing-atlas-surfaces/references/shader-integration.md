# Trace bindings and keep features registered

For each input record source ID, license, import settings, units per repeat, UV or rest projection, channel meanings and range, color interpretation, normal convention, compression and mips. Follow the actual binding code, vertex channels, submesh, shader reader, keyword path and scene instances. Pin the expected cue and observable failure before editing. Include every live LOD, shared consumer and platform path. Preserve instancing, depth and depth normals, shadow, motion, fog, clipping, visibility and per-instance variation. Keep exact masks and identifiers lossless across all affected variants.

## Preserve the spatial contract

- Inventory every procedurally positioned texture, wear mask and shader feature. Store its owning design, mesh revision, coordinate frame, axis convention, anchor, dimensions, scale, origin, selector, transform and intended sample regions, including an unaffected neighbor. Prefer stable local coordinates, authored attributes, object-space anchors and normalized dimensions.
- On geometry, rig or LOD change, identify dependent mappings before editing. Recompute them from the owning definition. Verify the **actual** samples on evaluated and transferred surfaces against independent marks. Inspect a mask-only view or sampled channel at the target and a negative control. A valid property or unchanged configuration cannot establish registration.
- Hold camera, pose, seed, lighting and exposure. Compare previous and revised results, then watch the registered detail through movement, reversal, halt, load changes and LOD transitions. Preserve unaffected consumers. Reopen the affected check if the map drifts, vanishes or crosses a material boundary.

## Verify temporal inputs

Inspect the actual velocity texture against the current and previous rendered transforms and deformation for the same viewer, camera and sighting. Include moving parts on a stationary body and camera motion across LOD changes. For reactive masks, check that the opaque and post-transparency textures have matching dimensions. Confirm URP produced the mask at the intended size and the upscaler consumed it. Where translucent layers use explicit history rejection, verify it directly. Reject stale history after sight loss, camera cuts or replay seeks, including in reflections and generated frames. Leave missing evidence unverified.

Use the [Watch settings comparison](../../../../Crossing/Tools/Watch.md#compare-player-settings) with the instrumented MetalFX player and a functional GPU reservation. Supply only `arm`, `opaque` and `mask` together in the version 1 manifest. For `mask=on` use `opaque=full` and `arm=temporal` or `arm=combined`. In `metal/evidence.jsonl`, require `reset=true` on the first row. Verify the selected arm and opaque size on every row and match `requested`, `produced` and `contextMask` to the requested mask state. These fields establish production and context binding. Verify actual use, image quality and display presentation separately.

## Existing contracts to check first

- RidgePatina reads UV0 as rest data plus a selector and roughness in red. A conventional unwrap destroys that mapping.
- WalkerFactory binds metal_plate_02_Diffuse to _Wear. WalkerSurface uses green for coarse triplanar film and red at a different scale for fine variation, with a directional adjustment on machined parts. The similarly named linear roughness asset saturates the signals. Check decoded samples. Re-register the CU deck and FS optical center after shape edits.
- ValleySurface branches use alpha cutout for foliage but parcel alpha contains data. Check leaf coverage at distance separately from terrain weights. The market finish is gated to its shared material and intended vertex regions. Preserve other consumers.
- The Heavy chassis, mounted weapon and winding use separate readers. Include all of them in [inspection](material-inspection.md). Preserve depth and receiver behavior when isolating transparent layers.
