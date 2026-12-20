# Reproduce a reviewed Heavy or Cutwater transfer

This workflow is for the pinned Mac batch Editor and Blender. It uses the [project tools](../dependencies/README.md), a local Git history including the guarded Cutwater preimage `a366153`, and a previously licensed Editor with the project packages cached. Start in the Git root. No live game, optional bridge, add-on, signing or install is needed. Keep every case and log in private scratch. The CLI never promotes assets to the checkout.

Check the [asset intake](../../../.agents/skills/crossing-atlas-mesh/SKILL.md) and [current source inventory](../Atlas/library/README.md). A match confirms a transfer within the recorded scope. It grants no current appearance or assembly verdict. Preserve outstanding holds, including the known geometry diagnostics. Keep static human figures excluded.

The transfer keeps one writer per case and queues Blender and each Editor pass [independently](../Scheduling.md). The `--wait` bound applies per phase. Keep the request and receipt hashes for the matching reader.

## Offline walkthrough

Use a clean, reviewed revision for both sealed copies. The second copy can be prepared by another operator on the same qualified tools. Supply the same revision and any reviewed overlays. The disposable Editor always imports a new project with a fresh Library. Check available disk space before repeating a trial. Cold imports and failed attempts remain in the private case for diagnosis.

```sh
set -eu
umask 077
D="$(mktemp -d /private/tmp/crossing-transfer.XXXXXXXX)"
P="$PWD/Crossing/Tools/python.sh"
V="$("$P" --atlas --path)"
K="$PWD/Crossing/Tools/KitTransfer/transfer.py"
W="$PWD/Crossing/Tools/workspace.py"
REV="$(git rev-parse HEAD)"
"$V" -B "$W" create "$D/author" --rev "$REV" > "$D/author.json"
"$V" -B "$W" create "$D/reader" --rev "$REV" > "$D/reader.json"
"$V" -B Crossing/Tools/KitTransfer/test_transfer.py
for family in Heavy Cutwater
do
    "$V" -B "$K" inspect "$D/author" "$family" > "$D/$family.plan"
    cat "$D/$family.plan"
done
```

Inspect the master SHA, expected edits, current IDs, triangles and rest and motion bounds in each plan. The unedited control expects **no** changed output. For a reviewed candidate include the same input options on all four commands. Keep the reviewed plans and later export receipts outside the case. Don't replace these pins with values from a failed run.

```sh
for family in Heavy Cutwater
do
    request="$("$V" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))["request"])' "$D/$family.plan")"
    "$V" -B "$K" export "$D/author" "$family" "$D/$family" --expect "$request" > "$D/$family.export"
    receipt="$("$V" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))["receipt"])' "$D/$family.export")"
    "$V" -B "$K" reopen "$D/reader" "$family" "$D/$family" --receipt "$receipt" > "$D/$family.reopen"
    cat "$D/$family.reopen"
done
"$V" -B "$W" verify "$D/author"
"$V" -B "$W" verify "$D/reader"
```

Expect `reopened` for each family. Inspect the six `before` and `after` records in each `ready/receipt.json`, and the independently read levels in each `reopen-*/reopen.json`. Admission and execution are separate. Inspect each scheduled phase in the private logs. The process uses the installed local Editor licence and a private project and Bee directory. The Editor network profile allows localhost only. Blender uses its factory configuration in a temporary home, offline, with auto-execution disabled.

## Edit one master

Use `--master /absolute/private/Heavy.blend` or `--master /absolute/private/Cutwater.blend`. Pass repeated `--allow KEY=ROLE` options for **exact** expected changes relative to the sealed native meshes. For example a tint affecting only Far Shore at all three levels requires `--allow HeavyFS_LOD0=material --allow HeavyFS_LOD1=material --allow HeavyFS_LOD2=material`. Raising the highest fixed fastener on HeavyCU_LOD0 by 0.8 mm changes its tight submesh bounds even if the larger motion envelope stays fixed. That case requires both `--allow HeavyCU_LOD0=geometry --allow HeavyCU_LOD0=bounds`. Check the actual vertex extrema before changing an expectation. A topology change can also change the ordered attribute streams. Include each intended role for that key. The allowed roles are geometry (positions, normals or winding), material (including packed finish and edge channels), rig and bounds. Undeclared or missing changes block publication.

Bind a reviewed camera and replay position with `--camera FILE --position FILE` together. These bind the exact files to the request. Validate their contents and the resulting capture with the [Watch tools](../Watch.md). No transfer imports a prior verdict. A pure fit, material asset or texture change needs its owning game or surface check. Skip the mesh export in those cases.

* Heavy uses the existing [evaluated corner and envelope writer](Blender/Heavy.md). Retain all six binary and bound pairs for the fresh Editor. An independent comparison requires the native vertices and the index order after one Y/Z conversion.
* Cutwater keeps the original [guarded migration](../../../.agents/skills/crossing-atlas-mesh/references/transfer.md). Only the six historical mesh preimages enter the disposable writer. Their signed GUID and SHA guards stay intact. The postprocessor compiles before importing the FBX. The second Editor gets the reviewed native changes without the FBX. Require the six reported native digests and the marine assembly check.
* Both writers work on scratch. Only changed native meshes enter `ready/payload`. No prefab, metadata, settings, authoring scripts or temporary assets can enter the payload. The unbuilt window plug-in’s orphan metadata stays on the sealed source. Two known, exactly pinned first-import changes and new metadata for the staged inputs stay confined to scratch.

## Recover a fixture

A failure before publication leaves the source intact and the incomplete files under an attempt directory. Diagnose its private logs first. For unchanged inputs use `recover` with the original request and same inputs. It starts a fresh attempt and keeps prior work. On a completed case pass the previously recorded `--receipt` as well. This rechecks the completed batch without overwriting it or starting an engine.

```sh
family=Heavy
request="$("$V" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))["request"])' "$D/$family.plan")"
receipt="$("$V" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))["receipt"])' "$D/$family.export")"
"$V" -B "$K" recover "$D/author" "$family" "$D/$family" --expect "$request" --receipt "$receipt"
```

If the inputs or tools changed, keep the failed case, inspect again and use a new case. If the first request file is missing or corrupted, use a fresh case. Never edit receipts or loosen the historical guard. For the previous route use the [manual editor procedure](../../../.agents/skills/crossing-atlas-mesh/references/transfer.md) and [background command](Blender/README.md#editor-transfer). Without the historical Git object, restrict Cutwater to read-only native Verify. Do not run its Export on the current assets.

Keep the case, original request, receipt, inspected plans, reopened evidence, revision and authorized changes outside both workspaces. Verify each seal before retiring it with `workspace.py remove PATH --owner ID` using that copy’s creation receipt. A completed-case recheck still needs an intact compatible author workspace. Recreate the same sealed inputs first if the old workspace was retired.

## Find indirect uses

Run the [consumer reader](../Atlas/library/uses.py) for source, native or material changes. Add `--full` for file hashes, native tiers, sockets, catalogue rows and candidate code consumers. A game-owned entrance fit is selected by its exact catalogue key. For a material, optionally supply a completed STOP folder and its recording to check all submitted parts in that workload.

```sh
V="$(Crossing/Tools/python.sh --atlas --path)"
U=Crossing/Tools/Atlas/library/uses.py
"$V" -B "$U" Crossing/Tools/KitTransfer/Blender/Heavy.blend --full
"$V" -B "$U" 'Crossing/Rules/RidgeScale.json#Lift-public/entrance'
"$V" -B "$U" Crossing/Assets/Valley/Resources/Valley/RidgeGlass.mat --stop "$STOP" --recording "$RECORDING"
```

The reader follows Unity text GUIDs, local shader includes and known resource selections. The C# binding checks are deliberately scoped to these families. Unknown owners and dynamic or generated resources need full verification. A missed draw or empty observation exits nonzero and disables narrowing. Never infer complete scene coverage or current player parity from one capture. Review the assemblies, motion, visibility, materials and indirect consumers in the player before accepting any change.
