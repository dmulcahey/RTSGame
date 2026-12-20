---
name: crossing-atlas-mesh
description: Use first on every mesh and asset production task for The Crossing. Create, revise, import or judge the design against its faction Atlas plate. Use for geometry, glass, material response, LODs, moving contacts and in-game visual approval. Skip unrelated gameplay, routine builds and illustration-only work.
---

# The Crossing · Atlas mesh production

A successful handoff gives the next artist one editable source and a reproducible way to see the working asset in the game. The signed player and the original art are the comparison. A successful transfer only establishes that the geometry survived.

From the private project root start with `Crossing/Tools/Atlas/atlas library --discover --asset CU-N14`, substituting the requested ID. Follow the [owner and native levels](../../../Crossing/Tools/Atlas/library/README.md) and [current case](../../../Crossing/Tools/Atlas/README.md#run-a-production-case). A matching master or native tier can survive a stale dependency. Preserve that work. Check strict applicability before relying on a historical review. If the private index is missing or no record matches, trace the game loader and editable source directly. Keep appearance unverified until independent assembled review.

## Before editing

Apply the [standing exclusion for decorative people](references/production-contract.md#decorative-people) at intake, construction, transfer and verification. Check the proportions of individual parts against their parent from normal command distance. A correct outside dimension alone cannot establish the size of a turret, door, bearing or tool.

1. Read the project agreement and current game decisions, including the user's latest correction. Stay on the requested revision. Separate the project root containing the private Atlas and review evidence from the working Git checkout of the client. Do not commit private material.
2. Open the full original plate, any reference crop supplied by the user, and the strongest existing player frame at a comparable angle. Use the approved selection and evidence to resolve identity. An unselected variation cannot silently become the target. If an input is missing, inventory what exists and identify the exact missing reference before approval. Never replace the standard with a rendering of the candidate.
3. Find the current editable source, shared meshes, prefab identities, materials, sockets, animation, collision and every consumer. Record the baseline commit, actual player setup, camera and the details that fail. Reuse built-in engine and Blender features first. State any remaining gap before adding tooling. Prefer fixing the relevant shared master. Put site-specific changes on the instance.
4. Assign one source owner and a separate reviewer. Give each disposable project, cache and output one writer. Use [scheduled launchers](../../../Crossing/Tools/Scheduling.md) for Editor, player and Blender work. Reserve exclusive measurement for actual timings. Keep the user's desktop untouched. No foreground launches, clipboard access, uploads, add-on installs or changes to user settings.

After intake use [surfaces](../crossing-atlas-surfaces/SKILL.md) for textures, materials and shader response, and [effects](../crossing-atlas-effects/SKILL.md) for event timing, particles, contact and visibility. Keep one assembled review. Recheck retained evidence first. Qualify a changed setup with one visible subject, a challenged control and restoration before expanding to shared consumers. A proven workflow never grants automatic approval to a new resource.

## Find the design and choose a change

In the private project, use the [pinned uv launcher](../../../Crossing/Tools/dependencies/README.md#python) from the repository root. For example, follow the design ID to the selected plate, then look up the plate and each listed kit. The result includes the original, best recorded camera, editable owner, earlier owner digest, runtime readers and native levels.

```sh
plates=design/review/ridge-foundry/waves/atlas12/plates/check.py
Crossing/Tools/python.sh --atlas "$plates" --show CU-Cradle
Crossing/Tools/python.sh --atlas "$plates" --show CU-U01 CradleCU
```

The lookup authenticates the frozen map only. Check the original file and current owner against those hashes. Verify the reader selection with [edition](../crossing-atlas-edition/SKILL.md). Follow [discovery](../../../Crossing/Tools/Atlas/library/README.md#find-stale-work-without-approving-it) and [consumer tracing](../../../Crossing/Tools/KitTransfer/TRANSFER.md#find-indirect-uses) on the checkout being changed. A changed owner, stale camera, unresolved consumer or historical illustration requires direct review. Keep the original pins.

- **Overall size.** Use [one catalogue](../../../Crossing/Tools/Scale.md#preview-and-apply) on a sealed disposable copy. Preview the requested axes, compare both foundations and inspect the affected readers. Apply once against the preview revision. Verify projections, compiled measurements and [a resized subject beside a control](../../../Crossing/Tools/Watch.md#inspect-a-resized-unit). Rebuild from clean source with only the verified changes listed by the operator. Preserve unchanged native files. Return to the original source and repeat the control.
- **Component fit.** Use [the HQ gun, shared lift and tower socket examples](../../../Crossing/Tools/Scale.md#fit-inputs-and-game-authority). All three use game-owned inputs without exporting the mesh. Keep mount offsets in the original assembly frame. Use [one prepared player](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player) for alternatives. Check authoring axes, joints, recoil, service stops, natural transitions and an exact discard. Prove the selection again on a clean build.
- **Authored defect.** Preserve the best master. Freeze the unaffected features and compare one bounded adjustment with hand fitting and the original on identical cameras. Compare the reverse and held-out views. A tie gives no improvement. The same visible defect can keep both alternatives on hold. Use [guarded transfer](../../../Crossing/Tools/KitTransfer/TRANSFER.md) for changed geometry or packed vertex attributes, including a tint with unchanged positions. An interrupted batch must retain the first completed case and reproduce the missing one. Keep tier identities, materials, sockets and metadata intact.

Use the three assignment templates from the private art brief. The author names the frozen relationships and competing explanations. The reviewer seals a blind verdict, strongest contrary detail and any regression before seeing the key. The integrator checks fingerprints, restores the fixture and repeats affected consumers. Record a preference separately from clearance of the defect.

## Route by the earliest affected decision

Use the [shared production contract](references/production-contract.md) before authoring. Record the [review sheet](references/review.md) privately. Name an assembly owner across geometry, finishes, effects, occupants and surroundings. Use [correction](references/correction.md) for each rejection and [verification](references/verification.md) for changed inputs, protected properties, history and selective reruns. Use the [tool guide](../../../Crossing/Tools/Atlas/README.md) and [Blender comparator](../../../Crossing/Tools/KitTransfer/Blender/Atlas.md). Read only the procedures needed at this stage.

Give each stage exactly one verdict. **Pass** requires supporting evidence. **Hold** requires an identified defect and a specific correction assignment before proceeding. **Unverified** means insufficient evidence. Only Pass advances. Before reading the owner's conclusion, the independent reviewer compares the original with the actual candidate and writes a verdict, the strongest contrary evidence and the reason for each decision. A score, import or isolated pass never confers Atlas acceptance.

| Stage | Evidence required to advance |
|---|---|
| G0 | [Decompose the published reference and freeze cameras](references/correspondence.md). Record annotated features, ratios, uncertainties and withheld checks. |
| G1 | [Build the complete editable blockout](references/construction.md) in pose. Preflight geometry and movement, compare components and whole in neutral clay, reverse and orthographic views. Obtain independent primary shape approval before detailed work. |
| G2 | Verify [relationships and secondary construction](references/component-relationships.md) against evaluated sections, tangencies, recesses and overlaps. Repeat preflight and independent comparison. |
| G3 | Verify [operation and contact](references/mechanical-validation.md) through the actual motion envelope. For stationary assets check grounding and interacting parts and justify omitted motion. |
| G4 | Establish detailed geometry. Recheck each detail scale and LOD, including lit three-quarter, reverse and reduced silhouettes at intended coverage. Require independent geometry approval, then inspect production surfaces and effects in isolation and assembled. |
| G5 | [Transfer and reopen](references/transfer.md). Verify native reconstruction, bindings and every nested level before testing the clean player. |
| G6 | Independently accept the [complete assembly](references/assembly.md) in Unity under registered and ordinary conditions. Finish performance and regression verification before promoting a reusable asset. |

Apply [assembly checks](references/assembly.md) at intake, export and first light. Before expanding a kit compare the first assembled player view, unchanged control, one changed feature and its restoration. Return to the earliest affected stage on failure. Preserve prior evidence only where dependencies still match. Keep the same acceptance bar for each visible resource.

## Finish or hold

Record time to first useful shape, first lit player view and accepted result separately. Keep corrections and rejected attempts in the record. Report native rendering counters with coverage and conditions. Run timing only through the existing benchmark wrapper. Leave missing GPU or presentation data unknown.

Compare the review sheet with an independent reading of the actual images. Scope, transfer, appearance, interaction, visibility, and cost each have separate outcomes. An unresolved failure keeps that asset open. Deliver the best verified playable revision separately when appropriate. Update the private burndown and link the evidence. Commit and verify the authorized Git branch, preserve the last known good version and remove only owned scratch after checking recovery.

For recurring work in other disciplines, use the [reuse decision](references/reuse.md). Keep an approach provisional until a second case and a fresh handoff reproduce its benefit.
