# Review an existing native kit transfer

Use [asset intake](../../../.agents/skills/crossing-atlas-mesh/SKILL.md) and [source discovery](../Atlas/library/README.md) first. Keep the reviewed master, current GUIDs, local file IDs, LODs, materials and sockets. Exclude static figures. A transfer checks native data. Current appearance, gameplay and assembled motion still need independent player review.

| Family | Default editable input | Native levels | Optional `--master` |
|---|---|---:|---|
| Heavy | [Heavy.blend](Blender/Heavy.blend) | 6 | Reviewed `Heavy.blend` |
| Cutwater | [Cutwater.blend](Blender/Cutwater.blend) | 6 | Reviewed `Cutwater.blend` |
| Scout | [RidgeBodyGeometry.cs](RidgeBodyGeometry.cs) | 9 | Trusted `RidgeBodyGeometry.cs` for the mount, paddle and fan |
| Tower | Current CU and FS tower prefab meshes | 12 | Directory of native levels, or the explicit [RidgeTowersAuthor.cs](RidgeTowersAuthor.cs) candidate |
| PublicLift | Current public car and glazing | 3 | Directory with both body levels and the single glass level |

Use absolute paths. A native directory contains exactly the family’s `.asset` files with their current names. Keep the original metadata on the sealed project. The tower C# candidate differs from the existing base and turret meshes. Selecting it is a design change. The public lift is distinct from the parked truck authored by `RidgeLiftGeometry.cs`. Use [warm fit editing](../Scale.md#compare-fits-in-one-offscreen-player) for supported entrance and mount changes. Material asset and texture changes use their own surface checks.

## Offline walkthrough

Start in the Git root with the [qualified project tools](../dependencies/README.md), a licensed batch Editor, its offline package cache and sufficient private scratch space for the copies and imports. The Blender families also need the qualified Blender installation. Use a reviewed revision and repeat any approved [workspace overlays](../workspace.py) on each copy. An existing sealed source needs no historical Git objects for transfer. Do not point the command at a live Unity project.

This example submits two independent families. Use just the required family for one edit. Assign each its own source, reader, outputs and working Library. The [scheduler](../Scheduling.md) admits Blender and each Editor pass separately. `--wait` applies per phase. Never wrap the whole sequence in an engine reservation.

```sh
set -eu
umask 077
D="$(mktemp -d /private/tmp/crossing-transfer.XXXXXXXX)"
P="$PWD/Crossing/Tools/python.sh"
V="$("$P" --atlas --path)"
K="$PWD/Crossing/Tools/KitTransfer/transfer.py"
W="$PWD/Crossing/Tools/workspace.py"
REV="$(git rev-parse HEAD)"
transfer_field() {
    "$V" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "$1" "$2"
}
for family in Heavy Cutwater
do
    for role in author reader
    do
        copy="$D/$family-$role"
        "$V" -B "$W" create "$copy" --rev "$REV" > "$copy.json"
    done
    "$V" -B "$K" inspect "$D/$family-author" "$family" > "$D/$family.plan"
    transfer_field "$D/$family.plan" request
done
```

Review each plan’s master hash, expected edits, native IDs, triangles and bounds. The control requires zero changed output. Supply the same input options for all steps of a candidate. Keep the plans and hashes outside each case. Never infer permission from an unexpected result.

```sh
transfer_family() (
    set -eu
    family="$1"
    author="$D/$family-author"
    reader="$D/$family-reader"
    owner="$(transfer_field "$author.json" owner)"
    request="$(transfer_field "$D/$family.plan" request)"
    "$V" -B "$K" export "$author" "$family" "$D/$family" --expect "$request" \
        --warm --owner "$owner" > "$D/$family.export" 2> "$D/$family.export.log"
    receipt="$(transfer_field "$D/$family.export" receipt)"
    "$V" -B "$K" reopen "$reader" "$family" "$D/$family" --receipt "$receipt" \
        > "$D/$family.reopen" 2> "$D/$family.reopen.log"
    transfer_field "$D/$family.reopen" status
    "$V" -B "$W" verify "$author"
    "$V" -B "$W" verify "$reader"
)
transfer_family Heavy &
heavy_pid=$!
transfer_family Cutwater &
cutwater_pid=$!
failed=0
wait "$heavy_pid" || failed=1
wait "$cutwater_pid" || failed=1
test "$failed" -eq 0
```

Expect `reopened` for both. Compare the `before` and `after` records in each `ready/receipt.json` with the independently read levels in `reopen-*/reopen.json`. Each phase log retains admission and execution separately. The writer never publishes to the checkout. Only changed meshes enter `ready/payload`. The standalone Editor uses a private project with localhost-only networking. Blender uses factory settings, a temporary home and disabled auto-execution.

## Edit one master

Inspect each candidate, freeze its exact expected changes and export to a **new case**. Reuse the same author copy and `--warm --owner "$owner"` for that family. The first pass prepares `COPY/Crossing/Builds/KitTransfer/FAMILY/editor`. Later passes verify its contents, restore the native control tiers and import the new candidate using the same Library. Omit both options for a fresh authoring import. The source seal remains unchanged. Never edit the cached project directly.

Pass one `--allow KEY=ROLE` per expected difference from the sealed native levels. The roles are `geometry` for positions, normals or winding, `material` for finish and packed attributes, `rig` and `bounds`. A topology change can also reorder attributes. Missing and undeclared changes both block publication. For example, a tint confined to the three glass levels requires `--allow CutwaterGlass_LOD0=material --allow CutwaterGlass_LOD1=material --allow CutwaterGlass_LOD2=material`. Raising the highest Heavy fastener can change tight bounds even when its motion envelope stays fixed.

* Heavy keeps the [evaluated corner and envelope writer](Blender/Heavy.md). The reader compares native vertices and winding against the original six binaries and swept bounds.
* Cutwater checks all six current native digests against the sealed source before writing. The importer compiles before the FBX arrives. Only changed streams are saved. The cold reader loads no FBX and verifies the complete marine assembly.
* Scout and the explicit tower candidate use their original C# builders. The reader compares the regenerated and imported levels. Native Tower and PublicLift edits preserve the reviewed prefab links, materials and level inventory without regenerating a different design.

At acceptance run `reopen` on a separately sealed reader. It always imports a fresh Library. Retain the independent verification and repeat the affected player views, assembly and motion checks. Bind reviewed shot inputs with `--camera FILE --position FILE` together and validate the capture with [Watch](../Watch.md).

## Recover a fixture

A failed operation retains its attempt and leaves the source intact. For an interrupted case run `recover` with the original `--expect` and input options. Omit the warm flags to retry cold. A modified or interrupted authoring project is held for investigation. Leave it alone and use a new sealed copy for further warm work. A changed master, exporter, affected dependency or missing request requires inspection and a new case.

For an already completed case supply the original receipt as well. This verifies the exact exchange, payload and current inputs without running an engine or overwriting the case.

```sh
family=Heavy
request="$(transfer_field "$D/$family.plan" request)"
receipt="$(transfer_field "$D/$family.export" receipt)"
"$V" -B "$K" recover "$D/$family-author" "$family" "$D/$family" --expect "$request" --receipt "$receipt"
```

The full seal and scheduler fingerprints remain in `provenance`. Unrelated changes can report `provenance_changed` with the same geometry and `already complete`. For a changed camera or replay position, inspect the new inputs and supply the new request and view options to completed-case recovery. `geometry only` retains the native proof and requires a fresh capture review. Stale requests and attempts to reopen the original case under a different shot are refused.

Archive the plans, creation records, case request, complete `ready` tree including the empty payload when present, original receipt hashes, reopen reports and private logs independently. Retain the exact editable source and authorized changes. After the last scheduled operation closes, verify each copy and retire it with `workspace.py remove PATH --owner ID` using its creation record. Retirement also removes that copy’s warm Library. Recreate compatible sealed inputs to recheck a retained case.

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
