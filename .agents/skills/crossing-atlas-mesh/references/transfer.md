# Local reproduction

Use the repository root as the working directory. Keep all generated evidence outside the Git checkout and outside the release. Use [scheduled launchers](../../../../Crossing/Tools/Scheduling.md) with one writer per project and output. For supported families use the [guarded transfer and recovery commands](../../../../Crossing/Tools/KitTransfer/TRANSFER.md) first. The historical audits below apply only to their original input revisions. The checked-in Blender file and prefabs contain no original Atlas art. Use the approved private Atlas workspace for the visual review.

## Update a current master

Start with [the design lookup](../SKILL.md#find-the-working-assembly). Prefer a supported warm fit for an attachment. For a real geometry, UV or packed stream change, follow [guarded transfer](../../../../Crossing/Tools/KitTransfer/TRANSFER.md). Use the live source, including the current Cutwater master. Keep one owned warm import workspace per family for intermediate edits. Declare changed paths and attributes. Preserve every other native ID, GUID, binding, channel, LOD, bounds relationship and socket. The Tower authoring candidate differs from the live resource. Start with the native master.

Overlap independent families only with separate writable copies, caches and destinations through the scheduler. For the chosen result do a clean independent reopen without interchange inputs. Verify all levels, assembly and affected views. Preserve the source, before and after hashes and review receipts outside scratch. On failure keep the first valid output, diagnose the difference and use the documented recovery path. Never repin an unexpected result.

## Inspect the existing master

In a terminal owned by the build process, reserve a fresh destination in the project scratch area. The destination must not exist. The following example uses the tested Blender installation on Mac. On another platform resolve the tool path first. Do not run the creation generator over an edited file.

```bash
dest="$(mktemp -d)/review"
bash .agents/skills/crossing-atlas-mesh/scripts/review_cutwater.sh "$dest"
```

Look at the five source images and the report in that directory. For a fast first look use `--preview`. File creation metadata can vary. Compare geometry, exact decoded images under fixed render settings where practical, and the native editor streams. Use `--save-source` only to write a **separate** scene-only copy for a source handoff. Inspect for unexpected paths, dependencies or embedded data, then reopen it before staging. The Cutwater export rejects linked libraries, text and images because that master uses paint swatches. Do not apply this restriction to a different design that legitimately owns textures.

## Native editor checks

Import only the intended authored change into the isolated editor. Fail on unexpected links, material bindings, changed GUIDs, geometry outside the agreed envelope or altered game rules. Reopen in another process without temporary interchange files where supported. When verification requires a separate comparison source such as MARKET_SOURCE, keep it external and verify the clean player without it. Inspect all nested kits at every level. See [Heavy](../../../../Crossing/Tools/KitTransfer/Blender/Heavy.md) and [market](../../../../Crossing/Tools/KitTransfer/Blender/Market.md) for family-specific inputs.

For current Cutwater updates compare the opaque and glass layers against their declared deltas and inspect the separate shot mount in the actual marine assembly. Use the transfer command for staging, import, export and clean verification. No historical checkout is required.
* For CU-W01 export the shared profiles with `Crossing/Tools/python.sh --atlas -B Crossing/Tools/KitTransfer/Blender/market.py "$MARKET_SOURCE"` to a new absolute directory. Export MARKET_SOURCE to both editor sessions. Allow exactly the three CourtArcade meshes, three CourtArcadeGlass meshes and both corresponding prefabs for the paired LOD bounds and pendant. Preserve file IDs and metadata. Inspect each lip at the same active level in both groups and approach each transition from both directions. Transfer via `Crossing.Editor.RidgeCourtRefresh.Export` and `.Verify`. Confirm actual nested contents in both orientations, including active stand offsets, the underside and the continued aisle. A fixture with a removed pane can pass a simple box check and still fail in the assembled row.
* Require stable materials, local IDs, original prefabs and metadata. Compare authorized changes, remove editor-only inputs and check the clean player. When revising just one part, compare the complete output to both the current input and the last integrated version. Only the planned subset may differ from the latter. New prefab designs need their own new-ID and first-use checks.

## Replay the two-family replacement audit

**Archived regression control only.** This optional historical audit reads old Git objects. It is separate from editing or verifying the current masters.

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

Expect 882 unchanged, three opaque updates and three glazing updates. For the glass separately check that only transom UVs changed. The roof shape remains an open rejection. Reproduction uses the scripts from the matching historical input, including its preimage guards.
