---
name: crossing-atlas-surfaces
description: Create, bake, import, tune or review The Crossing's textures, shared materials, glass and shader response. Use after crossing-atlas-mesh to diagnose surface fidelity, mapping and lighting in the actual player.
---

# The Crossing · Surfaces

After [mesh intake](../crossing-atlas-mesh/SKILL.md), use this for a finish, mapping, lighting or shader change. The published Atlas remains the minimum. Ignore decorative people. Reuse geometry evidence while the source, assemblies and assumptions still match. Reopen shape only for affected inputs or actual faults such as gaps, inverted faces, missing draw calls or a misplaced pivot. Preserve original geometry controls.

## Find the owner and scope

Run the [consumer report](../../../Crossing/Tools/KitTransfer/TRANSFER.md#find-indirect-uses) on the changed resource from a complete private checkout with the [project environment](../../../Crossing/Tools/dependencies/README.md#python).

```sh
Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/uses.py Crossing/Assets/Valley/Resources/Valley/RidgeGlass.mat
```

Inspect `consumers`, `unknown`, `mesh_export` and `review` even after exit zero. For a STOP comparison inspect `comparison.coverage`, `misses`, `verification`, `observed` and `unobserved`. Confirm every predicted consumer is present before narrowing. “Observed draws covered” can still leave consumers in `unobserved`. The reviewed `RidgeGlass.mat` query found 24 consumers. Use the current sets for your comparison and `--full` to expand unknowns. A missing submitted part, unresolved runtime binding or absent observation prevents narrowing. Trace the indirect binding and verify the full affected assembly. Matching native files can survive an obsolete review.

For packed attributes and native UVs edit the linked [Blender master](../../../Crossing/Tools/KitTransfer/Blender/Masters.md). Keep Unity materials as the runtime reference. Check shader response on both sides of affected [level changes](../../../Crossing/Tools/KitTransfer/Blender/Masters.md#add-detail-levels). Prefabs use relative screen height. Instanced bodies use projected pixels with hysteresis. Preserve other levels and their manual overrides.

## Choose one operation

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

For a registered Walker surface edit use `--allow WalkerCU_LOD0=uv1` on that level. Detail uses `uv2`. The rigid layout has a single UV stream, `uv0`. Consult the [material library](references/material-contract.md) for a shared finish. For the conifer UV recipe `Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/conifers.py` compares native tiers in memory. Route event behavior to [effects](../crossing-atlas-effects/SKILL.md).

## Recheck the affected views

Prefer retained frames and the affected analyzer before recapturing. For configured cases use [parallel Atlas checks](../../../Crossing/Tools/Atlas/README.md#verify-independent-checks-together) with `--dry-run` first, then `--changed` on an owned branch. Run independent [Watch sequences](../../../Crossing/Tools/Watch.md#batch-independent-functional-sequences) together under [scheduled offscreen isolation](../../../Crossing/Tools/Scheduling.md). Keep each baseline, changed contribution and exact restoration together.

For shared materials check affected factions, [natural tier transitions](../../../Crossing/Tools/Atlas/inspection/README.md#inspect-natural-display-transitions), reflected and transparent layers and actual overdraw. Include a neighbour on a different binding. Inspect the resting subject in normal light and one controlled change. Reconcile failures at the binding, texture, attribute or shader owner and rerun affected consumers. Missing visibility or unexplained restoration differences leave the comparison open.

Keep private receipts with [one history](../crossing-atlas-mesh/references/verification.md). Separate technical results, costs and independent [assembled review](../crossing-atlas-mesh/references/assembly.md) at gameplay distance. Preserve holds until resolved. Require native integration, regressions and representative performance evidence for final reusable-asset approval.
