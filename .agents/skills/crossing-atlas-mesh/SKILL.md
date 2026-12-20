---
name: crossing-atlas-mesh
description: Use first on every mesh and asset production task for The Crossing. Create, revise, import or judge the design against its faction Atlas plate. Use for geometry, glass, material response, LODs, moving contacts and in-game visual approval. Skip unrelated gameplay, routine builds and illustration-only work.
---

# The Crossing · Atlas mesh production

Start every Revision 1 asset task here. The [published Atlas](https://the-crossing-faction-atlas.dmulcahey.chatgpt.site) is the minimum. [Ignore static people](references/production-contract.md#decorative-people) throughout authoring, measurements and review. Preserve the original art and exclude figures from all player geometry and bakes.

Use **Blender** for all new meshes and substantial visual rework. Keep the best existing master and shared instances. Preserve scale controls, rigs, sockets, material channels and authored LODs. Unity consumes verified runtime assets.

## Find the working assembly

From the private project root with the [qualified environment](../../../Crossing/Tools/dependencies/README.md#python), use the **design** ID.

```sh
Crossing/Tools/Atlas/atlas library --discover --asset CU-Cradle
```

Open the full `originals[primary]` (here CU-U01), approved details and strongest comparable player frame. For shared parts select each design from `views`. Treat `example_context` as one example. Check `historical_player`, camera, scope and current hashes. Read each `consumers` entry for `editable`, `source`, `native_state`, `users` and `readers`. Inspect `shared_sources`, `fit`, `changed_runtime` and `unknown`. Follow [ownership and reuse](../../../Crossing/Tools/Atlas/library/README.md) to preserve every usable level, binding and socket. For April or Lintel follow `game_rigs`. For live batches consult [generated shapes](../../../Crossing/Tools/KitTransfer/Blender/Generated/README.md). Use [existing Blender masters](../../../Crossing/Tools/KitTransfer/Blender/Masters.md) and [game rigs](../../../Crossing/Tools/KitTransfer/Blender/Leads/README.md). Older generators can differ from the live model. Verify the destination files. A plate ID or text search queries the smaller historical library. Empty results, stale reviews or missing private data warrant tracing the loader and owner. Never infer a rebuild or approval.

## Choose the smallest correction

| Defect | Change and check |
|---|---|
| Overall size | [Scale catalogue](../../../Crossing/Tools/Scale.md#preview-and-apply), readers and operating dimensions |
| Disproportionate gun or entrance | [Warm fit](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player), affected joints, operational views and exact discard |
| Socket or pivot | Attachment in its parent frame, signed axes and sweep |
| Color, material or lighting | [Surface owner](../crossing-atlas-surfaces/SKILL.md), binding and affected light |
| Mapping | Bake or native UV owner, import and restoration |
| Silhouette or construction | Existing editable master and affected levels |
| Motion | Rig, contacts, attachment or animation |
| Effect timing or placement | [Event and replay](../crossing-atlas-effects/SKILL.md) |
| Regression | Last working evidence, changed inputs and exact restoration |

The supported [component keys](../../../Crossing/Tools/Scale.md#fit-inputs-and-game-authority) are `CU-Base/gun`, `FS-Base/gun`, `CU-Tower/gun`, `FS-Tower/gun` and `Lift-public/entrance`. Keep proportions relative to the owning assembly through future scale changes.

## Iterate without losing work

Recheck retained evidence and the affected analyzer first. Try a supported fit in one prepared player or inspect the source. Generate only changed geometry or attributes. Reuse an owned warm [authoring workspace](../../../Crossing/Tools/KitTransfer/TRANSFER.md) for intermediate imports. Rebuild a diagnostic player only for changed dependencies. Independently reopen the chosen production result in a clean project and check every required level and consumer in game.

Use [scheduled offscreen work](../../../Crossing/Tools/Scheduling.md), one writer per master, project and output. Keep private evidence outside Git. The [case runner](../../../Crossing/Tools/Atlas/README.md#verify-independent-checks-together) needs configured recipes. Seven private cases exist. A design lookup does not create one. The example below checks **archived captures only**. Use the current Blender pair and Watch for a changed assembly.

```sh
A=Crossing/Tools/Atlas/atlas
"$A" validate FS-N10 FS-N02 --cases "${branch:?set an owned case directory}" --dry-run || exit 1
```

On an owned writable branch with those cases, run only changed checks. Independent checks overlap. Use separate qualified `--slot` assignments for independent engines. Avoid enclosing reservations.

```sh
"$A" validate FS-N10 FS-N02 --cases "${branch:?set an owned case directory}" --changed || exit 1
for id in FS-N10 FS-N02
do
    "$A" state "$id" --cases "$branch" || exit 1
done
```

Keep the same case directory. Read `geometry` and `geometry_holds` in the operation report and fresh state. A completed comparison can reject geometry. Missing verdicts prove nothing. Match `reviewed_revision` to `revision`. Check `status`, `visual_verdict`, `review_scope` and the independent `complete_review` and `unity` records. Treat `recorded_visual_verdict` as historical. Use `"$A" inspect ID --cases "$branch"` for dependencies and `open_defects`. For historical decisions consult the matching saved report or `review` check note. Keep completed evidence on retry.

The [LOD catalogue](../../../Crossing/Assets/Resources/RidgeLod.json) declares one to eight levels per kit. Check each consumer’s `lod`, including motion, shadow and reflection. For [matched comparisons](../../../Crossing/Tools/KitTransfer/Blender/Atlas.md#inputs), request each required level explicitly and verify the actual staged part. Use [derive and stage](../../../Crossing/Tools/KitTransfer/Blender/Masters.md#add-detail-levels) for registered additions. Preserve overrides. Verify [natural zoom](../../../Crossing/Tools/Atlas/inspection/README.md#inspect-natural-display-transitions) on approach and retreat. Leave population tuning to Wave 10.

## Decide what passes

For routine edits resume at the earliest affected stage and follow its dependencies. For a disputed cause add discriminating controls or a blind comparison. Reserve [method qualification](references/verification.md) for new techniques. New assets follow the complete [production sequence](references/production-contract.md).

- G0 [Register the plate and cameras](references/correspondence.md). G1 independently verify the [posed blockout](references/construction.md).
- G2 [Relationships](references/component-relationships.md). G3 [Operation and contact](references/mechanical-validation.md). G4 detail, reverse views and LODs.
- G5 [Transfer and clean reopen](references/transfer.md). G6 independent [assembled Unity review](references/assembly.md) at inspection and command distances including motion, lighting and context.

Only evidence advances a stage. Record defects as Hold and missing evidence as Unverified. Preserve prior decisions, nominate the next correction and use [one review history](references/review.md). Technical success leaves independent artistic acceptance open.
