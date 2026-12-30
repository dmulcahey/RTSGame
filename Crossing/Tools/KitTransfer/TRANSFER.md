# Review an existing native kit transfer

Use [asset intake](../../../.agents/skills/crossing-atlas-mesh/SKILL.md) and [source discovery](../Atlas/library/README.md) first. Keep the reviewed master, current GUIDs, local file IDs, LODs, materials and sockets. Exclude static figures. A transfer checks native data. Current appearance, gameplay and assembled motion still need independent player review.

Use Blender for production edits. Heavy and Cutwater keep their [dedicated writers](#offline-walkthrough). The other registered kits use the Blender exchange below. For a supported entrance or mount fit, use [warm fit editing](../Scale.md#compare-fits-in-one-offscreen-player). Material asset and texture changes use their own surface checks.

## Transfer a registered Blender master

Choose the exact prefab name, or `WalkerCU` or `WalkerFS` for the two direct mesh sets. One master covers all linked levels. For example, `WatchTowerCU` includes both base and turret, and `CampusBogie` includes the arm and track. `PublicLift` and `PublicLiftGlass` are separate masters. The parked truck has a different owner.

Use the registered [Scout mount](Blender/Masters/ScoutMountCU.blend), [paddle](Blender/Masters/ScoutPaddleCU.blend) and [fan](Blender/Masters/ScoutFanFS.blend) for Scout verification and recovery. Check all declared levels, the mount's `Bearing` and the fan's moving partitions. The original C# Scout author is preserved in Git at `910365215ffe85036be814175bc940ca3d3f32d0` for the matching historical snapshot and evidence.

Read the [shared profile](../../Assets/Resources/RidgeLod.json) through [lod.py](../lod.py) for the selected workspace. Each part declares one to eight contiguous levels beginning at `_LOD0`. The profile also specifies screen thresholds, hysteresis, shadow and reflection limits, motion classes and any moving partitions. Use the part names for profile lookup, even when a single Blender file contains multiple parts. From the Git root, this lists the tower parts and their current transitions.

```sh
Crossing/Tools/python.sh --atlas -B - <<'PY'
from Crossing.Tools import lod
catalogue = lod.read()
for part in ("WatchTowerCU_Base", "WatchTowerCU_Turret"):
    print(catalogue.keys(part), catalogue.policy(part))
PY
```

Keep authored levels and manual overrides. For a new tier, [derive levels and seed private slots](Blender/Masters.md#add-detail-levels) before transfer. Keep the sealed copies unchanged. The [private draft transfer](Blender/Masters.md#stage-a-reviewed-draft) regenerates added slots from the reviewed original on both sides. A missing, skipped or extra level blocks it. The final overlay needs independent [product review](README.md#check-product-inputs) before workspace admission. Compare the matched views on both sides of changed transitions and check motion, shadows and reflections separately in play.

Start from the Git root at a reviewed revision with [qualified Python and Blender](../dependencies/README.md) and room for two [sealed copies](../workspace.py). Reuse intact matching copies if available. Repeat any approved overlays on both. Use absolute private paths. The following unchanged control reads the original `Blender/Masters/PublicLift.blend` and its companion `PublicLift.json` from the author copy. An approved private pair can be selected with `--manifest /absolute/path/PublicLift.json` on each transfer command and the matching original on the exporter.

```sh
set -eu
umask 077
D="$(mktemp -d /private/tmp/crossing-master.XXXXXXXX)"
V="$(Crossing/Tools/python.sh --atlas --path)"
W="$PWD/Crossing/Tools/workspace.py"
K="$PWD/Crossing/Tools/KitTransfer/transfer.py"
REV="$(git rev-parse HEAD)"
NAME=PublicLift
for role in author reader
do
    "$V" -B "$W" create "$D/$role" --rev "$REV" --retention held > "$D/$role.json"
done
B="$D/author/Crossing/Tools/KitTransfer/Blender"
"$V" -B "$B/masters.py" export "$NAME" --out "$D/bin" --proof "$D/proof.json"
master_transfer() {
    "$V" -B "$K" "$@" --exchange "$D/bin" --export-proof "$D/proof.json"
}
transfer_field() {
    "$V" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "$1" "$2"
}
master_transfer inspect "$D/author" "$NAME" > "$D/plan.json"
transfer_field "$D/plan.json" unchanged
```

Expect `True` for this control. Review the complete level inventory, registered and selected master hashes, prefab bindings, exact expected changes and proof before authorizing the request. For an edit see [Edit one master](#edit-one-master) before proceeding. A stale proof, substituted file, missing tier or undeclared attribute blocks the operation before Editor admission.

```sh
request="$(transfer_field "$D/plan.json" request)"
owner="$(transfer_field "$D/author.json" owner)"
master_transfer export "$D/author" "$NAME" "$D/case" --expect "$request" \
    --warm --owner "$owner" > "$D/export.json"
receipt="$(transfer_field "$D/export.json" receipt)"
transfer_field "$D/export.json" status
```

An unchanged export compares every native byte, produces an empty payload and skips Unity. A changed export runs the [Editor bridge](Editor/RidgeBlenderMaster.cs) in a disposable project with the shared vertex layout checker. Only explicitly changed levels can enter `case/ready/payload`. Each result retains the exact binary exchange and its proof. Keep the external proof, both Blender inputs, manifest and receipt as well.

At acceptance, use a licensed offline batch Editor. The following command imports into a fresh project, reads the retained candidate and checks the per-level identities and streams. Expect `reopened`. Preserve the separate [player review](../Watch.md) and [retire both copies](#recover-a-fixture) after the final operation.

```sh
master_transfer reopen "$D/reader" "$NAME" "$D/case" --receipt "$receipt" > "$D/reopen.json"
transfer_field "$D/reopen.json" status
```

## Dedicated writers and recovery controls

The following routes omit `--exchange`. Use Heavy and Cutwater for ongoing authoring. The native Tower and PublicLift routes preserve earlier controls and recovery cases. Use the registered Blender masters for new edits to those designs.

| Family | Input without `--exchange` | Native parts | Optional `--master` |
|---|---|---|---|
| Heavy | [Heavy.blend](Blender/Heavy.blend) | HeavyCU, HeavyFS | Reviewed `Heavy.blend` |
| Cutwater | [Cutwater.blend](Blender/Cutwater.blend) | Cutwater, CutwaterGlass | Reviewed `Cutwater.blend` |
| Tower | Current CU and FS tower prefab meshes | Each tower's base and turret | Directory of native levels, or the explicit [RidgeTowersAuthor.cs](RidgeTowersAuthor.cs) candidate |
| PublicLift | Current public car and glazing | PublicLift, PublicLiftGlass | Directory with all body and glass levels |

A native directory contains exactly the family’s `.asset` files with their current names. Keep the original metadata on the sealed project. The tower C# candidate differs from the existing base and turret meshes. Selecting it is a design change.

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
        "$V" -B "$W" create "$copy" --rev "$REV" --retention held > "$copy.json"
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

Pass one `--allow KEY=ROLE` per expected difference from the sealed native levels. Missing and undeclared changes both block publication. A topology change can also reorder attributes.

For a **registered Blender exchange**, edit a private copy with the same basename, leaving the registered pair intact. Add `--master "$D/edit/$NAME.blend"` to [masters.py](Blender/masters.py) `export` and to the `master_transfer` helper above. Use fresh output, proof, plan and case paths for each candidate. A change to geometry requires an explicit `--normals authored` or `--normals geometry` on the Blender exporter. Keep the reviewed bounds, pivots, moving partitions and joint assignments.

Declare the exact changed channels on every transfer command, including `inspect`, `recover` and `reopen`. For example, a paint-only edit on the first lift level adds `--allow PublicLift_LOD0=color` to the helper. Both layouts support `position`, `normal`, `color`, `uv0` and `indices`. Rigid `uv0` stores the packed shader data. Walkers also support `uv1` and `uv2`. Their `uv0` carries joint and tier data, `uv1` surface and `uv2` detail. Inspect the shader and motion consumers before touching these attributes. Warm imports live under `Blender-NAME` and are only created for changed exchanges.

For the **dedicated writers and recovery controls**, the roles are `geometry` for positions, normals or winding, `material` for finish and packed attributes, `rig` and `bounds`. A tint confined to the closest Cutwater glass level requires `--allow CutwaterGlass_LOD0=material`. Repeat for each other level intentionally changed. Raising the highest Heavy fastener can change tight bounds even when its motion envelope stays fixed.

* Heavy keeps the [evaluated corner and envelope writer](Blender/Heavy.md). The reader compares native vertices and winding against each declared binary and its swept bounds.
* Cutwater checks each current native digest against the sealed source before writing. The importer compiles before the FBX arrives. Only changed streams are saved. The cold reader loads no FBX and verifies the complete marine assembly.
* The explicit tower candidate uses its C# author. The reader compares regenerated and imported levels. Native Tower and PublicLift edits preserve the reviewed prefab links, materials and level inventory.

At acceptance reopen on a separately sealed reader with a fresh Library. For [draft staging](Blender/Masters.md#stage-a-reviewed-draft), pass the export directory with `--case` to `masters.py stage`. It runs the cold Verify itself. Use standalone `reopen` for verification without staging. Retain the independent verification and repeat the affected player views, assembly and motion checks. For a [registered draft](Blender/Masters.md#add-detail-levels) going to `masters.py stage`, omit both `--camera` and `--position` throughout transfer. Stage reconstructs a geometry-only request. Bind the camera and position separately in the [Watch sequence](../Watch.md#compare-a-sequence-of-settled-stops). Other transfer routes can pin `--camera FILE --position FILE` together on every step.

## Adopt a reviewed edit

The adapter produces a changed native payload and proof. Keep the editable source and its registration in sync before adoption.

- For a registered edit, [derive the revised pair](Blender/Masters.md#edit-a-registered-master) and [stage the reviewed draft](Blender/Masters.md#stage-a-reviewed-draft) even when the level count stays the same.
- For an approved Heavy or Cutwater edit, stage the exact reviewed `.blend`, independently reopened changed native files and complete version 1 `Heavy.json` or `Cutwater.json` together. Check the family name, `blend_sha256`, every declared level and all `inputs` hashes against the sealed candidate. Preserve unchanged siblings, GUIDs, metadata and both Cutwater prefab and metadata hashes. Never repin an unexplained difference.

Rerun the [full consumer check](#find-indirect-uses) with `uses.py` on the master and `--full` in that sealed candidate. Confirm every part resolves to the intended master and review its consumers. A stale companion blocks discovery.

## Recover a fixture

A failed operation retains its attempt and leaves the source intact. For an interrupted case run `recover` with the original `--expect` and input options. Omit the warm flags to retry cold. A modified or interrupted authoring project is held for investigation. Leave it alone and use a new sealed copy for further warm work. A changed master, exporter, affected dependency or missing request requires inspection and a new case.

For an already completed case supply the original receipt as well. This verifies the exact exchange, payload and current inputs without running an engine or overwriting the case. Registered Blender cases can use `--exchange "$D/case/ready/exchange"` in place of the original bin folder with the same proof and master options. For example, after the dedicated Heavy walkthrough run the following.

```sh
family=Heavy
request="$(transfer_field "$D/$family.plan" request)"
receipt="$(transfer_field "$D/$family.export" receipt)"
"$V" -B "$K" recover "$D/$family-author" "$family" "$D/$family" --expect "$request" --receipt "$receipt"
```

The full seal and scheduler fingerprints remain in `provenance`. The request's `lod` section includes the consumed kit rows and their profiles, including the marine verification dependencies for Cutwater. A changed relevant profile requires a new inspection and transfer. Unrelated profile changes can report `provenance_changed` with the same geometry and `already complete`. For a changed camera or replay position, inspect the new inputs and supply the new request and view options to completed-case recovery. `geometry only` retains the native proof and requires a fresh capture review. Stale requests and attempts to reopen the original case under a different shot are refused.

After publishing a verified export or reopen report, `transfer.py` removes the attempt’s disposable `editor` project under the case lock. Failed attempts and warm author projects stay in place. A cleanup warning identifies a retained or partially removed project and leaves the transfer result intact.

Preserve the exact editable source and authorized changes. For a case needed for recovery or verification, keep the plans, creation records, case request, complete `ready` tree including any empty payload, original receipt hashes, reopen reports and required logs outside scratch. Apply [project output retention](../../../AGENTS.md#project-output-retention) to superseded cases after checking their downstream readers. After the last scheduled operation closes, verify each copy and retire it with `workspace.py remove PATH --owner ID` using its creation record. Retirement also removes that copy’s warm Library. Recreate compatible sealed inputs to recheck a retained case.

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
