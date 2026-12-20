# Local reproduction

Use the repository root as the working directory. Keep all generated evidence outside the Git checkout and outside the release. Use [scheduled launchers](../../../../Crossing/Tools/Scheduling.md) with one writer per project and output. For Heavy or Cutwater use the [guarded transfer and recovery commands](../../../../Crossing/Tools/KitTransfer/TRANSFER.md) first. The historical audits below apply only to their original input revisions. The checked-in Blender file and prefabs contain no original Atlas art. Use the approved private Atlas workspace for the visual review.

## Inspect the existing master

In a terminal owned by the build process, reserve a fresh destination in the project scratch area. The destination must not exist. The following example uses the tested Blender installation on Mac. On another platform resolve the tool path first. Do not run the creation generator over an edited file.

```bash
dest="$(mktemp -d)/review"
bash .agents/skills/crossing-atlas-mesh/scripts/review_cutwater.sh "$dest"
```

Look at the five source images and the report in that directory. For a fast first look use `--preview`. File creation metadata can vary. Compare geometry, exact decoded images under fixed render settings where practical, and the native editor streams. Use `--save-source` only to write a **separate** scene-only copy for a source handoff. Inspect for unexpected paths, dependencies or embedded data, then reopen it before staging. The Cutwater export rejects linked libraries, text and images because that master uses paint swatches. Do not apply this restriction to a different design that legitimately owns textures.

## Native editor checks

Import only the intended authored change into the isolated editor. Fail on unexpected links, material bindings, changed GUIDs, geometry outside the agreed envelope or altered game rules. Reopen in another process without temporary interchange files where supported. When verification requires a separate comparison source such as MARKET_SOURCE, keep it external and verify the clean player without it. Inspect all nested kits at every level. See [Heavy](../../../../Crossing/Tools/KitTransfer/Blender/Heavy.md) and [market](../../../../Crossing/Tools/KitTransfer/Blender/Market.md) for family-specific inputs.

* Work in an isolated copy containing the actual game project. Use its pinned editor version, import settings and existing kit verification routines. The transfer scripts live in `Crossing/Tools/KitTransfer`, outside player inputs. For the historical Cutwater case stage the nine `Crossing/Tools/KitTransfer/*Geometry.cs` files in the disposable copy. Place `RidgeWalkerGeometry.cs` in `Assets/Walkers` and the other eight in `Assets/Valley`. Place all ten `Tools/KitTransfer/Editor/*.cs` in `Assets/Editor`. Refuse path collisions. Record each source, target and digest. These counts describe this transfer. If the inventory has since changed, review the new dependencies first.
* Import the scripts before the FBX so the postprocessor runs. Use the built-in FBX importer for the evaluated opaque and inner glass layers. The Cutwater helper expects `Assets/Editor/Cutwater.fbx`. Export in batch via `Crossing.Editor.RidgeCutwaterTransfer.Export`. Compare the temporary source digest to the export report. Move only the temporary interchange file and its temporary meta out of the disposable copy. Quit and reopen in a separate batch process via `Crossing.Editor.RidgeCutwaterTransfer.Verify`. Compare the actual native hashes and the full marine assembly. Compare every `CUTWATER NATIVE` SHA-256 after the export with the corresponding result after the fresh reopen. The Verify method checks that outputs differ from the original. It cannot establish that they match the reviewed revision without this separate comparison. The shot mount is intentionally separate.
* For CU-W01 export the shared profiles with `Crossing/Tools/python.sh --atlas -B Crossing/Tools/KitTransfer/Blender/market.py "$MARKET_SOURCE"` to a new absolute directory. Export MARKET_SOURCE to both editor sessions. Allow exactly the three CourtArcade meshes, three CourtArcadeGlass meshes and both corresponding prefabs for the paired LOD bounds and pendant. Preserve file IDs and metadata. Inspect each lip at the same active level in both groups and approach each transition from both directions. Transfer via `Crossing.Editor.RidgeCourtRefresh.Export` and `.Verify`. Confirm actual nested contents in both orientations, including active stand offsets, the underside and the continued aisle. A fixture with a removed pane can pass a simple box check and still fail in the assembled row.
* These are guarded migrations. To replay this exact transfer use the original reviewed preimage at `a366153`, with the scene and exporter in `Crossing/Tools/KitTransfer/Blender` from `e56066c`, in a disposable tree. On current game assets use the read-only Verify path. If a later transfer needs a new baseline, compare the actual prior commit and review the guard update before writing. Never change digests just to make an error disappear.
* Require stable materials, local IDs, original prefabs and metadata. Compare authorized changes, remove editor-only inputs and check the clean player. When revising just one part, compare the complete output to both the reviewed preimage and the last integrated version. Only the planned subset may differ from the latter. New prefab designs need their own new-ID and first-use checks.

## Replay the two-family replacement audit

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
