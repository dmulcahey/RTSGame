# Local reproduction

Work from the repository root. Use owned scratch for temporary outputs. Retain proofs in the [private review tree](../../../../Crossing/Tools/Atlas/README.md#run-a-production-case) before cleanup. Keep evidence untracked and out of all publications and releases. Use [scheduled launchers](../../../../Crossing/Tools/Scheduling.md) with one writer per project and output. For supported families use the [guarded transfer and recovery commands](../../../../Crossing/Tools/KitTransfer/TRANSFER.md) first. The historical audits below apply only to their original input revisions. The checked-in Blender file and prefabs contain no original Atlas art. Use the approved private Atlas workspace for the visual review.

## Choose a Blender process

Use [scheduled headless Blender](../../../../Crossing/Tools/KitTransfer/Blender/Atlas.md#inputs) for batches, LODs and reproducible rebuilds. Consider the official Blender Lab MCP for targeted inspection, authorized previews or local edits only. First verify the [active scheduler reservation](../../../../Crossing/Tools/Atlas/README.md#declare-and-operate-a-branch) covers the executing Blender process, operation and task-owned target. A matching name or an admitted client alone cannot establish this. If ownership or admission is uncertain, use the scheduled headless route or hold the affected step. Never connect to a user, foreground or another worker's session. No installation or configuration changes.

Start with a compact scene summary. Confirm scene, owner, master, camera and private destination before writing. Preserve matched views, the exact editable `.blend`, supported links and modifiers, and settings needed to reproduce procedural changes. Save a separate candidate before leaving the admitted phase. After interruption inspect what actually saved before retrying. Never regenerate over a later hand edit or leave the only copy in a running process.

For [registered export](../../../../Crossing/Tools/KitTransfer/Blender/Masters.md#edit-a-registered-master) derive a separate mapped copy as needed. Apply only intended operations there. Use local evaluated geometry without pending modifiers, linked libraries, actions or scripts. Never flatten the sole editable master. Keep export and source traceable through native readback. A preview cannot establish clean transfer.

## Update a current master

Start with [the design lookup](../SKILL.md#find-the-working-assembly). Prefer a supported warm fit for an attachment. For a real geometry, UV or packed stream change, follow [guarded transfer](../../../../Crossing/Tools/KitTransfer/TRANSFER.md). Use the live source, including the current Cutwater master. Reuse a verified warm import workspace for a named, matching edit. [Release it after final use](../../../../AGENTS.md#project-output-retention). Declare changed paths and attributes. Preserve every other native ID, GUID, binding, channel, LOD, bounds relationship and socket. Open [the Blender master](../../../../Crossing/Tools/KitTransfer/Blender/Masters.md) under the reported parent. Each WatchTower owns its base and turret. The older C# candidate differs from the live model.

For new levels follow [the profile and recipe contract](../../../../Crossing/Tools/KitTransfer/Blender/Masters.md#add-detail-levels). Preserve the strongest authored geometry and make selective reductions from it. Keep the author and reader on separate clean copies of the same reviewed revision. For added levels pass the same external directory with `--draft` to export and [staging](../../../../Crossing/Tools/KitTransfer/Blender/Masters.md#stage-a-reviewed-draft). Pass the export directory with `--case` to staging for its independent cold reopen. Keep the initial slot seeds out of registered workspaces and packages. The [transition check](../../../../Crossing/Tools/Atlas/inspection/README.md#inspect-natural-display-transitions) measures actual submissions and visible contributions. An invisible tier is inconclusive. Check strategic readability, reflected views and moving mechanisms separately.

Overlap independent families only with separate writable copies, caches and destinations through the scheduler. For the chosen result do a clean independent reopen without interchange inputs. Verify all levels, assembly and affected views. Preserve the source, before and after hashes and review receipts outside scratch. On failure keep the first valid output, diagnose the difference and use the documented recovery path. Never repin an unexpected result.

## Inspect the existing master

Choose a fresh absolute output path outside the checkout. Its parent must already exist. Leave the destination itself absent. The following example uses the tested Blender installation on Mac. On another platform resolve the tool path first. Do not run the creation generator over an edited file.

```bash
dest="$(mktemp -d)/review"
bash .agents/skills/crossing-atlas-mesh/scripts/review_cutwater.sh "$dest"
```

Inspect the report and images. The default review currently produces five images. Use `--preview` alone for one starboard view. File creation metadata can vary. Compare geometry, exact decoded images under fixed render settings where practical, and the native editor streams. Use `--save-source` only to write a **separate** scene-only copy for a source handoff. Inspect for unexpected paths, dependencies or embedded data, then reopen it before staging. Only `--save-source` and the original authoring path reject linked libraries, texts and images. Ordinary Cutwater export leaves this check open. Do not apply this restriction to a different design that legitimately owns textures.

## Native editor checks

Import only the intended authored change into the isolated editor. Fail on unexpected links, material bindings, changed GUIDs, geometry outside the agreed envelope or altered game rules. Reopen in another process without temporary interchange files where supported. Keep comparison inputs external and verify the clean player without them. Inspect all nested kits at every level. See [Heavy](../../../../Crossing/Tools/KitTransfer/Blender/Heavy.md) and [market](../../../../Crossing/Tools/KitTransfer/Blender/Market.md) for family-specific inputs.

For current Cutwater updates compare the opaque and glass layers against their declared deltas and inspect the separate shot mount in the actual marine assembly. Use the transfer command for staging, import, export and clean verification. No historical checkout is required.
* For CU-W01 edit the current [CourtArcade](../../../../Crossing/Tools/KitTransfer/Blender/Masters/CourtArcade.blend) and [CourtArcadeGlass](../../../../Crossing/Tools/KitTransfer/Blender/Masters/CourtArcadeGlass.blend) masters. Run registered master transfer for each touched sibling. Check the paired levels, glass lip, illuminated pendant, underside, stand offsets, entrances and aisle together in both orientations. Use the [rejected roof shape](review.md) as a negative control. Read the current decision with [the configured case](verification.md#54-select-verification-by-dependencies) from the project root with `Crossing/Tools/Atlas/atlas state CU-W01 --cases "${branch:?set the owned case root}"`. Never repin the obsolete market writer.
* Require stable materials, local IDs, original prefabs and metadata. Compare authorized changes, remove editor-only inputs and check the clean player. When revising just one part, compare the complete output to both the current input and the last integrated version. Only the planned subset may differ from the latter. New prefab designs need their own new-ID and first-use checks.

## Replay the two-family replacement audit

Run the current [replacement guard](../scripts/check_replace.py) against these Git objects to test its accept and reject paths. This checks the guard separately from current masters.

Use the [project environment](../../../../Crossing/Tools/dependencies/README.md) with the recorded commits available. The script reads Git objects without changing the index or checkout. Bash brace expansion supplies nine exact names.

```bash
Crossing/Tools/python.sh --atlas -B .agents/skills/crossing-atlas-mesh/scripts/check_replace.py \
  a366153 141a07f {CourtArcade,Cutwater,CutwaterGlass}_LOD{0,1,2}.asset
```

For this historical pair only, expect 888 kit files, 879 untouched and nine replacements. Repeat without `CourtArcade` to confirm that the guard rejects an unreported mesh change. Never derive the expected list from the candidate. It comes from the agreed scope. The script checks existing text-serialized mesh replacements only. Do the editor, rendered and cost checks separately.

For the later interior and glazing handoff, use the already assembled preimage at `702a13e` and the recorded result at `1585764`. Compare the two groups of three LODs.

```bash
Crossing/Tools/python.sh --atlas -B .agents/skills/crossing-atlas-mesh/scripts/check_replace.py \
  702a13e 1585764 {CourtArcade,CourtArcadeGlass}_LOD{0,1,2}.asset
```

Expect 882 unchanged, three opaque updates and three glazing updates. For the glass separately check that only transom UVs changed.
