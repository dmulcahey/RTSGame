# Edit a Crossing mesh in Blender

Start with the [Atlas design lookup](../../../../.agents/skills/crossing-atlas-mesh/SKILL.md#find-the-working-assembly) and the strongest existing assembled view. Use Blender for every new mesh and substantial visual change. Keep one editable design with shared instances. Ignore people in references and exclude static figures from geometry, bakes and review. Do not replace working details with an older construction script.

| Requested change | Source to use |
|---|---|
| Overall scale, supported gun or public entrance | [Scale and warm fits](../../Scale.md). Preserve local dimensions and sockets. |
| Shared kit, tower base or turret, hull fixture, glass, Scout or Walker | [Registered masters](Masters). Open the parent named by discovery. `WatchTowerCU` owns both parts. `CombatHeavyFS` is a separate mount. |
| Heavy chassis, Cutwater hull and canopy | [Heavy](Heavy.md) or [Cutwater](README.md). Retain their original construction, materials, rigs and [dedicated exporters](../TRANSFER.md#offline-walkthrough). |
| April or Lintel | [Lead rigs](Leads/README.md). Preserve the linked parts, moving poses and deformation. |
| Additional game shapes and site-dependent batches | [Generated geometry](Generated/README.md). Preserve live placement, fit and simulation. |
| Material or texture | [Surface inspection](../../../../.agents/skills/crossing-atlas-surfaces/SKILL.md). Identify the source of the affected attribute first. |

## Edit a registered master

Work from the repository root. Use the [qualified launcher](../../dependencies/README.md#python) and an owned private directory outside the checkout. Keep the original companion JSON and Blender file together. For example, to open a working copy of the Far Shore Heavy weapon, start with the following control. Use a fresh temporary directory and change `NAME` to the exact registered assembly.

```sh
set -eu
umask 077
D="$(mktemp -d /private/tmp/crossing-lod.XXXXXXXX)"
REV="$(git rev-parse HEAD)"
V="$(Crossing/Tools/python.sh --atlas --path)"
B="$PWD/Crossing/Tools/KitTransfer/Blender"
NAME=CombatHeavyFS
mkdir "$D/edit"
cp "$B/Masters/$NAME.blend" "$D/edit/$NAME.blend"
"$V" -B "$B/masters.py" verify "$NAME" --out "$D/control" --proof "$D/control.json"
```

A successful control means the registered Blender source reconstructs the current Unity streams exactly. Stale companions require comparing the changed inputs with the last accepted result. Preserve both versions privately until reconciled. `extract` recovers existing native geometry into new private files when no better master survives. Never use it to reset an edited source.

Use Edit Mode in local metres. Show the appropriate LOD collection and hide other variants. Keep object and mesh names, material slots, binding properties, pivot empties, hierarchy and object transforms intact. Apply intended modeling operations to the export mesh on the working copy. Leave no pending modifier, linked library, action or script on this route. Retain every original level, including hidden overrides.

- Unity XYZ maps to Blender XZY and triangle winding reverses on export. Work in triangles. Split vertices at hard edges and UV seams. Leave loose points and their `Loose.` attributes intact.
- Edit `RidgePaint` with the original alpha. `Packed.xy` and `Packed.zw` are shader inputs. Walkers use `Joint`, `Surface` and `Detail` pairs. Paint and Link groups aid selection. Inspect the [channel contract](Channels.md) before editing.
- Preserve rigid selections and moving index ranges. Changing the topology of a split mechanism requires an explicit repartition and motion review. Keep sockets in the parent frame so whole-design scaling still works.
- For changed shapes choose `--normals authored` to use the full-precision `RidgeNormal` point vectors or `--normals geometry` for Blender vertex normals on changed surfaces. The default stops on an unexplained shape change.

For an ordinary edit use [the existing transfer path](../TRANSFER.md#edit-one-master). To refresh derived geometry or stage a revised registered pair, use `derive` on your private master. It saves and reopens a separate copy, preserves the original source and reports which existing levels changed.

```sh
"$V" -B "$B/masters.py" derive "$NAME" --master "$D/edit/$NAME.blend" \
    --normals authored --out "$D/draft"
```

## Add detail levels

Start from [RidgeLod.json](../../../Assets/Resources/RidgeLod.json). The shared [catalogue](../../lod.py) supports one to eight contiguous geometric levels per part. Choose cuts from measured scaled coverage. Preserve good geometry. A small prop can keep a single level. There is no five-level or eight-level quota.

* Native prefab groups use the declared relative screen heights, with Unity's lens, quality and shadow handling. Keep the prefab and the catalogue in sync. A fitted group can override the local size. A nonzero final cut culls it.
* Instanced bodies use projected pixels, per-camera history, separate rise and fall cuts, detail promotion and a final zero cut. The body renderer uses the profile's shadow and reflection floors and per-level motion classes. These controls do not force native prefab groups. Keep simulation independent of rendering.

For an additional tier save the following JSON as `$D/levels.json` and add `--plan "$D/levels.json"` to the `derive` invocation above. Choose this before creating the draft. This example adds a fourth tier for the existing three-level weapon. Check the actual masks and distances before choosing it. Set `profiles` by native part, with one new policy ID per changed group. Supply every renderer of a shared group. Provide exactly one recipe per appended level. The registered draft route excludes split mechanisms and dedicated family writers.

```json
{
  "profiles": {
    "CombatHeavyFS": {
      "id": "weapon-distance", "units": "relative",
      "thresholds": [0.15, 0.085, 0.03, 0],
      "rise": [0.15, 0.085, 0.03, 0],
      "fall": [0.135, 0.0765, 0.027, 0],
      "motion": [0, 1, 2, 2], "shadow": 0, "reflection": 0
    }
  },
  "generate": {
    "CombatHeavyFS_LOD3": {
      "from": "CombatHeavyFS_LOD2", "omit": ["Paint 11161C00"], "ratio": 0.55
    }
  }
}
```

Omit complete components by vertex group, simplify a temporary mesh using a ratio, or combine the two. Preserve silhouette, attachments, paint and all moving links. The `ridge_derived` object property holds the recipe and dependency hashes. A parent, group selection or recipe change requires a refresh. To keep a manual override, remove that one object's `ridge_derived` property deliberately before editing it. An unexpected change to a generated surface stops the refresh. Never silence that protection by replacing a hash.

## Stage a reviewed draft

Continue in the same shell with the original `D`, `B`, `NAME`, `V` and `REV`. This example assumes the fourth-level plan above was supplied to `derive`. Create two clean, sealed copies of the reviewed original revision. Use an owned private parent for the draft, case and candidate outside every checkout and sealed copy. On each cold transfer, `--draft` recreates the new slots from the last original mesh and checks the catalogue, prefab and IDs against the draft. Never apply the seeded overlay to a workspace or install it.

For a refresh without added tiers replace `--draft "$D/draft"` in the transfer helper with `--manifest "$D/draft/$NAME.json" --exchange "$D/draft/bin" --export-proof "$D/draft/proof.json"`. Replace the five `--allow` entries with the [actual expected channel changes](../TRANSFER.md#edit-one-master). Keep camera and position bindings in the separate Watch receipt. Supplying `--camera` and `--position` to the geometry transfer would change the request that staging checks.

```sh
for role in author reader
do
    "$V" -B Crossing/Tools/workspace.py create "$D/$role" --rev "$REV" --retention held > "$D/$role.json"
done
draft_transfer() {
    "$V" -B "$B/../transfer.py" "$@" --draft "$D/draft" \
        --allow "${NAME}_LOD3=position" --allow "${NAME}_LOD3=normal" \
        --allow "${NAME}_LOD3=color" --allow "${NAME}_LOD3=uv0" --allow "${NAME}_LOD3=indices"
}
draft_field() {
    "$V" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "$1" "$2"
}
draft_transfer inspect "$D/author" "$NAME" > "$D/plan.json"
draft_field "$D/plan.json" changed
```

Review the request and declared edits in `$D/plan.json`. Keep both copies, draft and case until staging has succeeded. A no-change control needs no candidate. For the changed draft continue with a separate, clean reader.

```sh
request="$(draft_field "$D/plan.json" request)"
draft_transfer export "$D/author" "$NAME" "$D/case" --expect "$request" > "$D/export.json"
receipt="$(draft_field "$D/export.json" receipt)"
"$V" -B "$B/masters.py" stage "$NAME" --draft "$D/draft" \
    --reader "$D/reader" --receipt "$receipt" --case "$D/case" --out "$D/reviewed" > "$D/staged.json"
```

Staging runs its own cold Verify on the reader. A saved summary cannot authorize staging. Keep the attempt path and the verified digest of its `reopen.json` from `$D/staged.json`. Staging leaves a private candidate containing the independently reopened native bytes, revised Blender pair and any new level bindings. Keep the checkout unchanged. A successful transfer does not authorize product changes. Check the original file hashes and obtain independent [product review](../README.md#check-product-inputs) of the exact candidate, including any changed sources and rights. Keep restricted material private. Hold workspace admission until the reviewed revision contains the approved changes and the matching inventory.

Have the integrator confirm the exact inventory through the [product review authority](../README.md#check-product-inputs) in the owning checkout. Hold if that authority is unavailable. Never move refs or weaken admission to make a draft pass.

Set `REVIEWED` to the authorized revision and create a clean candidate. After verification, match each `after` digest in `$D/reviewed/overlay.json` by path against `files` in `$D/candidate/.crossing-source.json`. The command prints a summary. Stop on any difference before reopening the master.

```sh
"$V" -B Crossing/Tools/workspace.py create "$D/candidate" --rev "${REVIEWED:?reviewed revision required}" --retention held > "$D/candidate.json"
"$V" -B Crossing/Tools/workspace.py verify "$D/candidate"
```

After that comparison, reopen the approved pair.

```sh
"$V" -B "$D/candidate/Crossing/Tools/KitTransfer/Blender/masters.py" verify "$NAME" \
    --out "$D/checked" --proof "$D/verified.json"
```

Compare the affected assembly in [Watch](../../Watch.md) and inspect [natural transitions](../../Atlas/inspection/README.md#inspect-natural-display-transitions) in both directions. Check operation, shadows, reflection, restoration and affected consumers. Keep final artistic acceptance independent. Keep private receipts outside Git and [retire the copies](../TRANSFER.md#recover-a-fixture).

## New designs

Reuse related parts and the existing Blender scene conventions. Register the authored part, initial Unity IDs, scale, materials, attachments, level policy and first runtime consumer together. Establish first-use evidence for every new channel or binding. The existing-master updater requires registered inputs. A new design needs an initial import and independent readback before later edits can use that updater.
