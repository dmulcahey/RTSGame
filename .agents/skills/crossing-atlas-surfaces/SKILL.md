---
name: crossing-atlas-surfaces
description: Create, bake, import, tune or review The Crossing's textures, shared materials, glass and shader response. Use after crossing-atlas-mesh to diagnose surface fidelity, mapping and lighting in the actual player.
---

# The Crossing · Surfaces

Use the Atlas mesh intake first. Preserve the accepted silhouette and inspect the outward-facing assembled geometry under neutral light before polishing. A missing render batch or inward mesh invalidates a surface comparison.

## Identify the consumer

Trace the actual source through import settings, binding code, vertex channels, shader reads and scene instances. Record the license, dimensions, units per repeat, UV or rest projection, channel meanings, color interpretation, range, normal convention, compression and mip policy. Check neighboring uses before changing a shared input.

* RidgePatina interprets UV0 as rest data with a selector. It reads roughness in red. A conventional unwrap destroys this mapping.
* WalkerFactory binds metal plate diffuse to _Wear. WalkerSurface samples green and red at different scales. Feeding the similarly named linear roughness map saturates both signals. Inspect the actual sampled response, even if the file loads and the property exists.
* ValleySurface uses a cutout on branch alpha and data in parcel alpha. Check coverage at distance on the leaves without altering terrain weights.

## Build a reusable finish

Start from a shared finish or URP Lit. Keep silhouettes, deep returns and open seams in geometry. Use tiles or trims where appropriate, unique relief for fitted detail and local masks for contact. For a bake retain the evaluated high and low sources, triangulation, split normals, tangent convention, cage and padding. Check bleeding across parts and at reduced mips. Avoid baked highlights. Use sRGB for painted color and linear data for scalar masks where the reader expects it. Verify conversions at black, mid and white, including roughness inversion. Keep moving surfaces fixed to their local frame.

Inspect at the real pixel footprint. Rotate the light over a broad face and chamfer. Distinguish relief from roughness and reflection, emission from illumination of a receiver. Inspect the reverse and grazing angles. For glass isolate only the pane and then only the lamp. Watch for wrong depth, static highlights, stale reflection cameras and disappearing occupants. Preserve per-instance variation, depth, shadow, fog and motion paths.

## Prove the difference

In the isolated offscreen player use the same geometry, pose, framing, exposure, weather, tick and visibility for base material, revised finish, one deliberately bad binding and restoration. Submit all instanced bodies every frame. Match the restored view within observed variation, verify the affected area actually changed, then give unlabeled frames to an independent reviewer. Keep normal play and selection views separate. Check the finish in motion, at a stop, through each LOD and across shared consumers. Reject sliding grain, repetitive damage, missing apertures, disappearing trim or loss of faction identity.

For the Heavy example compare CU-N14's continuous ivory glaze with FS-N12's weathered plates and exposed warm joints. A slope alone is not evidence of wear. Preserve clean broad panels between local chips. Use design/review/atlas-pilots/surfaces in the private workspace for the two bindings, reach check and control recipe. Restore the original shared material, texture metadata and shader together on a failed experiment. Keep native rendering costs, acceptance time, technical checks and independent art verdict separate.

## Repeat a comparison

Use [the assembled review](../crossing-atlas-mesh/references/assembly.md). Leave modeling to the mesh workflow and particle behavior to effects. Start from the existing player fixture. For each case write one row per input with source ID, binding, interpretation, repeat size, reader, intended cue and an observable failure. Pin the baseline before changing anything. Stop at the first lit frame if the important surfaces are absent or inside out.

For example, hold both Heavy shells and all fittings fixed. Swap only the chassis material to the previous paint, then apply the new paint, substitute plate roughness for plate diffuse on the new paint and finally restore the correct texture. Capture on separate complete frames with simulation held. Check a crop of the affected body and a separate unchanged object. Randomize three labels per case, keep the key private until the reader commits, and ask which best matches the plate, which is faulty and why. An indistinguishable fault invalidates the test. Rotate the key light independently and restore it. Check the mount separately because RidgeWorks has a different reader. A chassis result cannot validate the reel.

Hand off the exact replay path, control key, first failing view, accepted cue and remaining defects. Record elapsed and hands-on time, rejected passes, cache state, shared draws and unique memory when available. Repeat on a second asset before generalizing. Recheck after any source, import, shader or plate change.

### Known rejection

A blind reader can identify every binding correctly while all three finishes fail the plate. CU-N14 showed this under direct light. The initial ivory lost the shoulder, then a stronger edge mask drew two continuous dark stripes. Inspect the reverse under a moving light. Keep long clean stretches with intermittent exposed primer at rubbed corners. Restrict any positional mask to its owning design and record its dependency on the master. Re-register it when geometry changes. For FS-N12 follow the spool through a change of load and inspect its copper turns separately from chassis paint. A material shared with an industrial reel needs a scoped override at the equipment pool, never a clone per actor.
