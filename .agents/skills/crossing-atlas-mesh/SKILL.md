---
name: crossing-atlas-mesh
description: Start here for The Crossing landscape redesign, game assets, assembled Unity views, surfaces and effects. Study, review, correct or create against the published Atlas. Skip routine builds, unrelated gameplay and reader or illustration work without game-asset evaluation.
---

# The Crossing · Atlas mesh production

For Revision 1 the [published Atlas](https://the-crossing-faction-atlas.dmulcahey.chatgpt.site) is the production minimum. [Ignore static people](references/production-contract.md#decorative-people) throughout authoring, measurements and review. Preserve original art and exclude figures from player geometry and bakes.

## Choose the task

Skip mesh intake for [reader editions](../crossing-atlas-edition/SKILL.md) or illustrations without game-asset evaluation. Choose one scope below and carry it into surfaces and effects.

- **Study** a specific question with private, reversible previews. Preserve approved sources and masters. Use a disposable runtime preview only if explicitly requested. Stop at the requested comparison. No registration, production transfer, gate approval or publication. A commissioned result starts production intake.
- **Review** existing authorized design evidence first. Capture new offscreen views only within scope. Give a scoped Pass, Hold or Unverified. Never install, author, promote or publish during review.
- **World redesign** compares [different geographies](#create-the-landscape-first) from the single production generator. Keep study selectors private. For a material, lighting or effect comparison freeze the generated ground, occupied state, audience and camera. Neither comparison grants asset approval.
- **Local correction** starts at the earliest affected stage. Protect approved properties, recheck retained evidence and run the affected owner's controls and dependent consumers.
- **New production** needs the [shared contract](references/production-contract.md) and G0–G6. Establish role, defining cues, plate and cameras. Use an accepted peer with a similar role as a control. Never invent a before image, ID, source or approval. Follow [first registration and native import](../../../Crossing/Tools/KitTransfer/Blender/Masters.md#new-designs) through the first runtime consumer and independent readback before using a replacement updater.

Studies and reviews use discovery as needed. Reserve production checks for commissioned work. If scope is unclear, inspect existing evidence and ask only about consequential unresolved choices. For unseen forms compare plausible alternatives against faction designs, mechanics and approved peers. Label inferences, hold disputed defining cues at promotion and continue independent work.

Use [scheduled offscreen work](../../../Crossing/Tools/Scheduling.md) with one writer per master, project and output. Before rendering at a new scale, verify bounds on submissions, outstanding work and resource lifetimes under [player memory safety](../../../Crossing/Tools/Scheduling.md#player-memory-safety). Keep evidence private outside Git. Use **Blender** for new authored meshes and substantial rework of authored assets. Keep runtime geometry and landform generation in production code. Keep the best editable master, instances, scale controls, rigs, sockets, material channels and authored LODs. Use scheduled headless recipes for repeatable work. Use [Blender Lab MCP](references/transfer.md#choose-a-blender-process) only with proven phase admission and ownership of both the actual process and exact target. Never attach to a foreground or user session.

Return the requested artifact or finding, strongest relevant views, evidence, status, unresolved limits and next correction. Identify what remains unaccepted.

When successive attempts miss the same visual target, check source quality, real consumer constraints, rendering, gameplay coupling and production method before another variation. Keep proven protections.

## Check external sources

Use free sources, tools and comparisons. Reuse verified grants for the exact files. For CC0 and free, source-entitled Quixel assets, confirm Unity game use, modification, distribution and attribution. Keep the official receipt, version, size and digest. Compare provider hashes where available. No new terms, accounts, payments, installations, uploads or third-party code.

For Quixel, keep each reviewed, unpacked listing in `~/Library/Developer/Crossing/Sources/Quixel/<listing-uuid>`. Use the [record example](../../../Crossing/Tools/KitTransfer/test_source_rights.py) for `rights.json`, `entitlement.txt` and `license.txt`. From the repository root run `Crossing/Tools/python.sh -B Crossing/Tools/KitTransfer/source_rights.py "$HOME/Library/Developer/Crossing/Sources/Quixel/$listing"` with the Fab UUID in `listing`. The [checker](../../../Crossing/Tools/KitTransfer/source_rights.py) checks consistency with those records. Verify the actual entitlement separately. Bind approved inputs and current restrictions to the [product inventory](../../../Crossing/Tools/KitTransfer/README.md#check-product-inputs). Keep the historical receipt unchanged.

Quarantine data outside imports. Check paths, links, expansion and dependencies. Reject embedded code, callbacks, plugins and remote loads. Inspect in isolation with auto-execution disabled. Keep originals, receipts, reusable derivatives and extractable equivalents private, outside Git, LFS, Atlas and public exports. Before restricted integration, prove clean reconstruction and challenge each real export with permitted and prohibited inputs. Only permitted incorporated content may enter the game package. [Check the reader separately](../crossing-atlas-edition/SKILL.md#check-export-contents).

## Find the working assembly

From the private project root and [qualified environment](../../../Crossing/Tools/dependencies/README.md#python), [query by design ID](references/verification.md#choose-tools-for-the-affected-work).

Open the full `originals[primary]`, approved details and strongest comparable player frame. For shared parts select each design from `views`. Treat `example_context` as one example. Check `historical_player`, camera, scope and current hashes. Check `consumers` for `editable`, `source`, `master_basis`, `native_state`, `users` and `readers`. Resolve any `refusal` before editing. Inspect `shared_sources`, `fit`, `changed_runtime` and `unknown`. Follow [ownership and reuse](../../../Crossing/Tools/Atlas/library/README.md) to preserve every usable level, binding and socket. Check `game_rigs` for [live rigs](../../../Crossing/Tools/KitTransfer/Blender/Leads/README.md), [generated shapes](../../../Crossing/Tools/KitTransfer/Blender/Generated/README.md) for live batches and [existing Blender masters](../../../Crossing/Tools/KitTransfer/Blender/Masters.md) for authored kits. Verify the editable source, generated outputs and destinations against the current loader before making changes.

A plate or text query covers only the indexed designs. Trace missing or stale results to the current owner. Never infer a rebuild or approval.

## Create the landscape first

For [world generation](../../../AGENTS.md#world-generation), compare contrasting private offscreen previews from the production generator. Connect mountains, cliffs and valleys to branching rivers, wetlands and irregular shores. Vary forest structure and ground cover across natural transitions. Remove artificial grids, symmetry and superseded [placement rules](../../../AGENTS.md#replace-superseded-systems) at source. Apply [project output retention](../../../AGENTS.md#project-output-retention) to previews, transfers and reviews.

If terrain or planting differs between the survey and play, [trace the first divergence](references/assembly.md#trace-a-landscape-defect).

Compare independent seeds at equivalent scale and light. Require different landforms, drainage, water boundaries, ecology and strategic opportunities. Count changed mixes on the same ground as treatments only. Judge the weakest occupied command, close and strategic views in the [assembled review](references/assembly.md#inspect-the-assembled-view). Match each resulting survey to its [ordinary play](../crossing-playtest/SKILL.md#choose-the-evidence) and verify the intended subject appears.

## Locate a local defect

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

Use the [supported fit keys](references/verification.md#choose-tools-for-the-affected-work). Keep proportions relative to the owning assembly through future scale changes.

## Iterate without losing work

Judge the full assembly at command distance. Reject a weak composition even if each part passes. Anchor concepts to playable views and keep them separate from unedited captures. For district reviews use the [two-pass comparison](references/assembly.md#inspect-the-assembled-view) and leave the first reviewer unprimed. Compare quality and coherence while allowing original compositions.

For a district, lock matched views, exposure and a neutral reference with representative shadows, weather, atmosphere, water and reflections. Include units and HUD when judging playable gains. Block in landforms, major occluders and canopy together. Vary reusable woodland, exposed rock, wet margin and settlement arrangements with the terrain. Prove representative density, contact and materials across woodland, open ground and shore before [finishing light and surfaces](../crossing-atlas-surfaces/SKILL.md#recheck-the-affected-views). Keep independent masters moving under a single shared shader owner.

Recheck retained evidence and the affected analyzer first. Try a supported fit in one prepared player or inspect the source. Generate only changed geometry or attributes. Follow [native KitTransfer](references/transfer.md#update-a-current-master) with declared changes and the dedicated Heavy and Cutwater routes. Reuse a verified workspace for matching intermediate imports while needed. Rebuild a diagnostic player only for changed dependencies. Independently reopen the chosen production result in a clean project and check every required level and consumer in game.

The [case runner](../../../Crossing/Tools/Atlas/README.md#verify-independent-checks-together) needs configured recipes. A design lookup does not create one. Missing recipes do not imply missing art. Choose [checks by dependency](references/verification.md#choose-tools-for-the-affected-work) and verify current input receipts. Use the current Blender pair and [Watch](../../../Crossing/Tools/Watch.md) for a changed assembly. A completed comparison can reject geometry.

The [LOD catalogue](../../../Crossing/Assets/Resources/RidgeLod.json) declares one to eight levels per kit. Check each consumer’s `lod`, including motion, shadow and reflection. For [matched comparisons](../../../Crossing/Tools/KitTransfer/Blender/Atlas.md#inputs), request each required level explicitly and verify the actual staged part. Use [derive and stage](../../../Crossing/Tools/KitTransfer/Blender/Masters.md#add-detail-levels) for registered additions. Preserve overrides. Verify [natural zoom](../../../Crossing/Tools/Atlas/inspection/README.md#inspect-natural-display-transitions) on approach and retreat. Keep population tuning separate.

## Decide what passes

For disputed causes use discriminating controls or a blind comparison. Reserve [method qualification](references/verification.md#compare-a-proposed-method) for new techniques. New assets follow the complete [production sequence](references/verification.md#8-advance-by-evidence).

- G0 [Register the plate and cameras](references/correspondence.md). G1 independently verify the [posed blockout](references/construction.md).
- G2 [Relationships](references/component-relationships.md). G3 [Operation and contact](references/mechanical-validation.md). G4 detail, reverse views and LODs.
- G5 [Transfer and clean reopen](references/transfer.md). G6 independent [assembled Unity review](references/assembly.md) at inspection and command distances including motion, lighting and context.

Advance a stage only with evidence. Record defects as Hold and missing evidence as Unverified. Preserve prior decisions, nominate the next correction and use [one review history](references/review.md). Technical success leaves independent artistic acceptance open.
