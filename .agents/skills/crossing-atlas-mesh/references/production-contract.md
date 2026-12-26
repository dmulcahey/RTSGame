# Shared Atlas production contract

Use this once per commissioned asset across mesh, surfaces and effects. Keep [studies and reviews](../SKILL.md#choose-the-task) within scope. The [published Atlas](https://the-crossing-faction-atlas.dmulcahey.chatgpt.site) is the minimum for the complete result. Bind the original selection to its asset ID, faction and revision. Check the full plate, any approved crop or addition, recorded exceptions and strongest comparable player evidence. Preserve previous rejections until the affected revision passes independent review. An illustration alone cannot authorize a gameplay change.

## Decorative people

Ignore static human figures in every Atlas comparison and every mesh build. This includes people drawn on a plate, figures fused into geometry, attached riders, lift passengers, bystanders and posed crew. A gesture, idle loop or moving parent does not make a display figure an independent unit. Preserve original plates and archived sources. Exclude the figures from required regions, correspondence, silhouette and size measurements, scores and acceptance. Never fill their absence with a placeholder or penalize an asset for omitting one.

Build and verify the equipment itself, including its controls, access, cargo, doors and clearances. Omit figures and their personal props throughout modeling, baking, export, LODs and placement. A static human visible on the actual assembly is a defect. Inspect for residual geometry, shadows, reflections and decals. Continue to test the real crew and passenger rules. Future human units need their own playable models.

## 1.1 Before authoring or changing anything

For routine edits reuse the contract, source lookup, camera and receipts. Name the defect, protected properties, change, evidence and remaining issues once. Resume at the earliest affected stage. Link unchanged records and fill only missing facts. Use one author per shared source and one integrator for shared changes. Seek independent acceptance of the actual candidate. A blind comparison is useful for disputed alternatives.

For a **new** lineage or missing initial contract use the following setup.

Use the [tool index](../../../../Crossing/Tools/Atlas/README.md) and [evidence recorder](../../../../Crossing/Tools/Atlas/evidence/README.md). From the repository root, with a new private review directory and the real IDs, generate the editable JSON template and defect form.

```sh
Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/evidence/atlas_evidence.py init "$DIR" "$ASSET" "$REVISION"
```

Complete the new `contract.json` before initial authoring. For an existing asset, retain the previous record, compare current inputs and revise only affected entries. Keep a single source of truth for each changeable property. Point to the owning file, selector, units and coordinate system. Generate dependent representations from that source. A frozen review baseline may record independent expected values. Never overwrite them from the candidate.

| Contract field | Required content |
|---|---|
| Identity | `asset`, `faction`, `revision`, `author`, `references` with authoritative files, selection and provenance |
| `purpose` | Gameplay role, expected use, closest inspection, ordinary and distant viewing ranges |
| `construction` | Major components, hierarchy, supports, attachments and relationships |
| `dimensions` | Overall proportions, relative dimensions, physical constraints, units and applicable tolerances |
| `appearance` | Defining visual features, materials, finishes and response to lighting |
| `movement` | Moving and fixed parts, travel limits, deformation, motion states and contacts |
| `dependencies` | Shared meshes, rigs, materials, textures, shaders, effects, other resources and their consumers |
| `integration` | Placement, selection, collision, animation, visibility by observer, LODs and transitions |
| `acceptance` | Required views, controls, measurements, visual criteria, workload, cost coverage and independent reviewer |
| `uncertainty` | Hidden surfaces, inferred dimensions, unresolved alternatives and what evidence could distinguish them |

Use nonempty text in descriptive fields. Give `references` as a file list. Treat paths as absolute or relative to the record directory. Keep machine inputs structured. Where contract fields summarize detailed data, point to versioned files for relationships, camera presets, poses, measurements, material and event definitions. Bind those files through `inputs` and `checks` per [verification](verification.md). Use explicit reasons for inapplicability. Unknown facts stay unknown.

## 1.2 Rank the defining features

Cover all four classes, explaining any inapplicable cue. Before detailing, add one `features` entry per defining cue. Give `name`, `class` and independent importance and observable criteria for `inspection` and `gameplay`. Record a projected size or viewing range when it changes the decision. A critical opening may read by its silhouette at command distance and by its internal return at inspection distance.

| Class | Inspect | Requirement |
|---|---|---|
| primary | Overall form, proportions, silhouette, major masses and negative spaces | Mandatory |
| secondary | Sections, construction, component relationships, transitions and articulation | Mandatory |
| tertiary | Fasteners, seams, material variation, wear and fine detail | Mandatory wherever visible |
| contextual | Supporting objects, gameplay units, terrain contact, lighting and environmental interaction | Mandatory where applicable |

Resolve visible higher-priority failures before spending significant effort on lower ones. A missing contextual support affecting the silhouette also blocks primary review.

## 1.3 Choose a production method

Reuse the existing `method` decision. Record a new decision for a new asset or changed production method.

1. Inventory approved assets, editable masters, existing tools and built-in engine options.
2. Identify reusable components and material families. Check visual compatibility with this design and faction at both distances.
3. Name what can be derived from that work and which properties must survive.
4. Identify where original authoring is necessary.
5. Select the least expensive approach capable of meeting the plate. Record the proven comparison and the smallest test for a disputed choice.
6. Explain any custom tool or runtime behavior by naming the uncovered gap and supporting evidence. Keep one editable master per design. Instance repeated authored models.

For new or identity-changing work use the existing fields to pin scale, silhouette, construction, finish, wear, lighting and protected Atlas cues. Name the focal and supporting masses, how their values separate, and a contact or light cue that conveys scale. Decide what should read first in the actual gameplay frame.

Before expensive rendering choose the cheapest preview that can settle the largest uncertainty. Compare a neutral clay silhouette and openings for form, a shared finish under changed light for response, or an authorized onset, contact and recovery sequence for an effect. Match camera and exposure to the last accepted or strongest prior view when available. Check relevant motion at normal speed. Preserve successful cues. Stop costly passes at the first consequential mismatch and correct the largest wrong relationship before adding detail.

## 1.4 Protect accepted properties

As each feature passes, add a unique text entry to `protected_properties`. Identify the component, approved property, exact baseline or range, evidence, reviewer and check that detects a regression. Protect silhouettes and section profiles, attachment coordinates, clearance, material assignments, rig and animation behavior, texture registration, collision and selection envelopes, lighting response and gameplay readability as applicable.

For [corrections](correction.md) reuse the protected properties and include any affected shared consumers. Reopen only what a change or new evidence warrants. Preserve unaffected evidence with verified dependencies. Require [asset acceptance](verification.md#8-advance-by-evidence) on the assembled result. Reserve [joint product qualification](verification.md#joint-product-qualification) for the integrated workload.
