# Generated game geometry

Edit the existing Blender master for a shape change. These are the meshes outside the [native kit prefabs](../../TRANSFER.md#transfer-a-registered-blender-master) and the [two lead rigs](../Leads/README.md). The game still builds these batches at runtime. [stage.py](stage.py) creates and checks candidate Unity assets only in private copies. Preserve the runtime builders, simulation and user data. Do not install the private project, its duplicate assets, or its generated GUIDs.

| Master | Unity owner | Outputs and constraints |
|---|---|---|
| [Walkers](Walkers.blend) | WalkerFactory, WalkerMesh | Three rescue levels and the terminal carrier. LOD0 and carrier share deck, winch, bearing and four legs. Keep the separate sensor and seat, swept bounds, gait and veteran/ordinary paint bindings. |
| [Bridge](Bridge.blend) | ValleyWorks.Foundations, FieldSill | One standalone rescue batch and one shared one-metre field sill. Edit in local metres. The player seats and scales each field shoe at a surveyed bearing. |
| [Sections](Sections.blend) | ValleyWorks.Span, ValleyCollapse, ValleyDebris | Five bays each for field, surveyed, rescue and northern rescue decks, plus interlock, stubs and three broken fittings with 18 initial poses. Tracks, falling physics and field placement stay live. |
| [Relay](Relay.blend) | ValleyWorks.Relay, Aerial, Halo | Rescue and Ridge shells, observation band, aerial and garrison lights. Retain the QuayDocket link. |
| [Fixtures](Fixtures.blend) | RidgeIndustry, ValleyTerrain.PassWalls | Shared loading slab and local reflector. Footprint, cut and fill, wall stations and grade remain variable. |
| [Verge](Verge.blend) | RidgeVerge | Two drainage batches share four grate instances with shore-specific accents. Four seeded plant batches are comparisons at current settings. Keep the growth and mask rules active. |
| [Access](Access.blend) | RidgeWaterfront | Eleven batches for four landing assemblies. The public survey controls their placement and activation. Preserve movable carriers, current deck height and planting links. |
| [Wards](Wards.blend) | RidgeSettlements, RidgeWaterfront | Ten home batches and twenty dormant placements. Separate shaft, guide, stop and glazing blocks named Lift show current fit only. Size the public lift through the [scale controls](../../../Scale.md#fit-inputs-and-game-authority). |
| [East](East.blend), [West](West.blend) | RidgeEast, RidgeWest | Sixteen and eighteen dormant meshes. Keep historic districts disabled. Empty planting groups have links only. |

## Change a shape

Use an owned copy. Toggle the relevant collection in the Outliner. Hidden collections contain alternate seats, levels and collapse poses. The actual positions and origins matter. Use Edit Mode on the shared mesh data. A linked change propagates across its uses. Each object's `batch` identifies a Unity output. Repeated draw labels and suffixes on Blender objects are display names. Follow the preserved node and piece IDs for slots and pivots.

The scene text `Unity bindings.json` describes Unity transforms, material slots, native links, planting matrices, LOD groups, fit ranges and input identities. Unchanged native kits remain references. Unity metres map to Blender `(-x,-z,y)` with reversed winding. The exporter reads actual mesh points and faces. Keep `rest normal` precise and adjust it for edits that change surface orientation. Blender's visible custom split normals have lower precision. `paint` includes the shader's alpha byte or walker AO. `edges`, `joint`, `response`, `detail` and their W fields are signed data.

FormationView applies Glacier or Sunburst to the same Lark LOD0. RidgeField sets a separate carrier tint and drives its terminal mount. Preserve these runtime overrides. The rig itself belongs to the separate lead master.

The guarded handoff accepts position and normal edits within the existing envelope. Preserve point order, topology, palettes, UVs, shader data and hierarchy. New topology, changed bounds, bind poses or scale-dependent construction need explicit changes to the affected builder and checks. Materials, shader uniforms, live fit, visibility, lamp and animation behavior remain owned by Unity. A Blender preview and technical round trip leave assembled Atlas review open.

## Export and reopen

Use the [pinned Python environment](../../../dependencies/README.md#python) and [scheduled offscreen tools](../../../Scheduling.md) with process inspection. Carry forward verified rights for unchanged first-party sources. [Review changed inputs and lineage](../../README.md#check-product-inputs) before sealing. Exclude raw private originals and any protected input without a valid grant. This private check grants no promotion, signing, publication or installation.

In Bash at the original Git root, set `revision` to the authorized commit, `assemblies` to a matching absolute `Crossing/Library/ScriptAssemblies` path and `overlay` to the absolute reviewed [overlay JSON](../../../dependencies/README.md#check-overlays-and-reuse-verified-imports). For a shared grate edit, use the key `Crossing/Tools/KitTransfer/Blender/Generated/Verge.blend` with `before` and `after` SHA-256 digests and a `file` relative to the JSON directory. Keep the edited copy private.

Use the original checkout for workspace management. Run both adapters from the authorized sealed runner. Its sibling input holds all ten selected masters. Apply any approved common overlays in the same order to both before the book edit. Stop on any error.

```bash
set -euo pipefail
umask 077
run=$(mktemp -d /private/tmp/crossing-geometry.XXXXXXXX)
runner="$run/runner"
base="$run/input"
ws=("$PWD/Crossing/Tools/python.sh" -B "$PWD/Crossing/Tools/workspace.py")
common=(--rev "${revision:?}")
"${ws[@]}" create "$runner" "${common[@]}" > "$run/runner.json"
"${ws[@]}" verify "$runner"
"${ws[@]}" plan "$runner" --overlay "${overlay:?}" > "$run/plan.json"
"${ws[@]}" create "$base" "${common[@]}" --overlay "$overlay" > "$run/input.json"
"${ws[@]}" verify "$base"
P="$runner/Crossing/Tools/python.sh"
G=Crossing/Tools/KitTransfer/Blender/Generated
owner=$("$P" -B -c 'import json,sys
created, seal = (json.load(open(p)) for p in sys.argv[1:])
if not created["owner"] or any(created[k] != seal[k] for k in ("path","owner","revision")):
    raise SystemExit("Wrong input workspace")
print(created["owner"])' "$run/input.json" "$base/.crossing-source.json")
readback=("$base" --owner "$owner" --assemblies "${assemblies:?}" --read "$run/export/meshes")
"$P" -B "$runner/$G/blend.py" export "$base/$G" --edit Verge-00 --edit Verge-03 --out "$run/export"
"$P" -B "$runner/$G/stage.py" "${readback[@]}" --edit Verge-00 --edit Verge-03 --out "$run/native"
"$P" -B "$runner/$G/stage.py" "${readback[@]}" --edit Verge-00 --edit Verge-03 --reopen "$run/native" --out "$run/clean"
"${ws[@]}" verify "$runner"
"${ws[@]}" verify "$base"
```

For unchanged masters omit the book overlay, its plan command and all `--edit` flags. To inspect just an unchanged Verge, use `"$P" -B "$runner/$G/blend.py" export "$base/$G" --book Verge --out "$run/inspect"`. Each transfer requires a full export.

Until clean reopen succeeds, keep `export/{result.json,receipt.json,meshes}`, `native/receipt.json`, and these files under `native/editor/Crossing/Assets/`.

- Keep `Editor/GeneratedHandoff/` and its `.meta` file.
- Keep `Settings/UniversalRenderPipelineGlobalSettings.asset` and `Valley/Resources/Valley/wasteland_clouds_puresky_2k.hdr.meta`, including unchanged copies. Reopen checks these bytes against the recorded changes and the approved [import policy](../../../dependencies/stage-imports.json).

Check `clean/receipt.json` for the same source seal, Blender receipt digest and native hashes, `reopened: true` and the renderer binding count. Confirm the shoreline check in `clean/editor.log`.

Reject forged, stale or mismatched receipts, undeclared edits and changed sealed inputs. Preserve the first failure, correct the source, then recreate both workspaces and re-export in fresh scratch. [Retain only needed evidence](../../../../../AGENTS.md#project-output-retention) after the last consumer.

For a lost master, use a fresh verified pair and run `"$P" -B "$runner/$G/stage.py" "$base" --owner "$owner" --assemblies "$assemblies" --out "$run/capture"`, then `"$P" -B "$runner/$G/blend.py" author "$run/capture" --book Verge --out "$run/recovery"`. Compare `$run/recovery/books/Verge.blend` with retained improvements. Put the reviewed recovery candidate in the book overlay and repeat the full export, transfer and clean reopen. Keep the reviewed master, overlay and required handoff together. Never regenerate over edited work.

Run `Tools/check.sh targeted Tools/KitTransfer/Blender/Generated/test_stage.py Tools/KitTransfer/Blender/Generated/test_generated.py --out "$run/checks"` from a prepared Crossing copy with a fresh absolute output path. The [staging check](test_stage.py) verifies instrumentation and compiler inputs. The [Blender check](test_generated.py) reopens every master and tests a shared edit, exact restoration and malformed inputs without a new Unity build.
