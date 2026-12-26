---
name: crossing-atlas-surfaces
description: Study, review, create or correct The Crossing's textures, shared materials, glass, mapping and shader response. Use after crossing-atlas-mesh for baking, import and in-game lighting checks.
---

# The Crossing · Surfaces

[Choose or inherit the mesh task](../crossing-atlas-mesh/SKILL.md#choose-the-task), including on direct invocation. For a study, stop at the requested reversible comparison. For review, inspect authorized evidence without editing. Use the consumer and player checks below for applicable correction or new production claims and authorized reviews. The published Atlas remains the minimum. Ignore decorative people.

Reuse geometry evidence while the source, assemblies and assumptions still match. Reopen shape only for affected inputs or actual faults such as gaps, inverted faces, missing draw calls or a misplaced pivot. Preserve original geometry controls.

## Find the owner and scope

Run the [consumer report](../../../Crossing/Tools/KitTransfer/TRANSFER.md#find-indirect-uses) on the changed resource from a complete private checkout with the [project environment](../../../Crossing/Tools/dependencies/README.md#python).

```sh
Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/uses.py Crossing/Assets/Valley/Resources/Valley/RidgeGlass.mat
```

Inspect `consumers`, `unknown`, `mesh_export` and `review` even after exit zero. For a STOP binding comparison use a [separate Watch run](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops) with `{"draws":true}`. Renderer callbacks can change GPU eligibility. Match the ordinary view with callbacks off. Inspect `comparison.coverage`, `misses`, `verification`, `observed` and `unobserved`. Confirm every predicted consumer is present before narrowing. “Observed draws covered” can still leave consumers in `unobserved`. Use the current sets and `--full` to expand unknowns. The [glass example](references/material-contract.md#reuse-the-existing-library) illustrates the scope of one query. A missing submitted part, unresolved runtime binding or absent observation prevents narrowing. Trace the indirect binding and verify the full affected assembly. Matching native files can survive an obsolete review.

For packed attributes and native UVs edit the linked [Blender master](../../../Crossing/Tools/KitTransfer/Blender/Masters.md). Keep Unity materials as the runtime reference. Check shader response on both sides of affected [level changes](../../../Crossing/Tools/KitTransfer/Blender/Masters.md#add-detail-levels). Prefabs use relative screen height. Instanced bodies use projected pixels with hysteresis. Preserve other levels and their manual overrides.

## Isolate changed owners and verify the combined result

| Change | First operation and evidence |
|---|---|
| Material parameter | [Isolate in the player](references/material-inspection.md) where supported, then restore the original response |
| Material assignment | Verify renderer, slot and appearance with original mesh hashes |
| Texture contents | [Reimport the mapped texture](references/texture-authoring.md), inspect settings, mips and seams |
| Bake-only UV | Rebake, preserve original geometry as a control and compare native streams |
| Native UV | Regenerate affected levels and inspect split corners. Use [registered channels](../../../Crossing/Tools/KitTransfer/TRANSFER.md#edit-one-master) or [dedicated Heavy and Cutwater writers](../../../Crossing/Tools/KitTransfer/Blender/Channels.md) |
| Vertex tint | [Transfer changed attributes](../../../Crossing/Tools/KitTransfer/TRANSFER.md#edit-one-master) even with identical positions |
| Shader or include | Compile affected player variants and verify [shader inputs](references/shader-integration.md) |
| Lighting | Compare [matched lighting and restoration](references/lighting-response.md) with a neighbouring control |

For coupled changes combine all applicable rows. Trace the union of shared bindings, shaders, includes and planned consumers. A new material with no readers can use a widely shared shader. Isolate each cause, then test the combined result on the most exposed gameplay views first and cover every dependency.

Check [Walker, rigid and conifer channels](references/texture-authoring.md#preserve-native-channels) before changing mapping. Consult the [material library](references/material-contract.md) for a shared finish, [relight uncertain surfaces](references/lighting-response.md#check-material-coherence) and [compare foliage cards with selective volume](../crossing-atlas-mesh/references/assembly.md#inspect-the-assembled-view) when the result could affect the choice. Route event behavior to [effects](../crossing-atlas-effects/SKILL.md).

## Recheck the affected views

Prefer retained frames and the affected analyzer before recapturing. For configured cases use [parallel Atlas checks](../../../Crossing/Tools/Atlas/README.md#verify-independent-checks-together) with `--dry-run` first, then `--changed` on an owned branch. Use [playtest](../crossing-playtest/SKILL.md#recheck-before-recapturing) for Watch staging, batching and recovery. Keep baseline, changed contribution and exact restoration together.

On stable terrain, derive scatter from water, grade, occupancy and exclusions with stable seeds and local regeneration where appropriate. Check scale, substrate, wetness and shade before detail. Finish sky, shadows, indirect light, water, reflection and atmosphere together against actual occluders. Compare neutral and adverse light, motion, gameplay and held-out views early and on promotion. Correct the earliest affected owner. Check exposure and contact before repainting.

For shared materials check affected factions, [natural tier transitions](../../../Crossing/Tools/Atlas/inspection/README.md#inspect-natural-display-transitions), reflected and transparent layers and actual overdraw. Keep the geometry control and a neighbour on a different binding. Inspect the resting subject in normal light and one controlled change. Where families must remain distinct, compare the closest look-alike under matched production and neutral light. Hold a loss of tactical readability. Physically expected convergence alone is no defect. Reconcile failures at the binding, texture, attribute or shader owner and rerun affected consumers. Missing visibility or unexplained restoration differences leave the comparison open.

Keep private receipts with [one history](../crossing-atlas-mesh/references/verification.md). Separate technical results, costs and independent [assembled review](../crossing-atlas-mesh/references/assembly.md) at gameplay distance. Preserve holds until resolved. Require native integration, regressions and representative performance evidence for final reusable-asset approval. Keep [joint product qualification](../crossing-atlas-mesh/references/verification.md#joint-product-qualification) separate.
