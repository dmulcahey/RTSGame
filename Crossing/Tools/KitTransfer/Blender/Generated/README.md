# Generated game geometry

Edit the existing Blender master for a shape change. These are the meshes outside the [native kit prefabs](../../TRANSFER.md#transfer-a-registered-blender-master) and the [two lead rigs](../Leads/README.md). The game still builds these batches at runtime. [stage.py](stage.py) creates and checks candidate Unity assets only in private copies. Preserve the runtime builders, simulation and user data. Do not install the private project, its duplicate assets, or its generated GUIDs.

| Master | Unity owner | Outputs and constraints |
|---|---|---|
| [Lab](Lab.blend) | DuelModels, DuelStage | Six models, with original nonempty slots in eight-paint palette order, plus the shared UV deck quad. Projection and deck dimensions stay live. |
| [Walkers](Walkers.blend) | WalkerFactory, WalkerMesh | Three rescue levels and the terminal carrier. LOD0 and carrier share deck, winch, bearing and four legs. Keep the separate sensor and seat, swept bounds, gait and veteran/ordinary paint bindings. |
| [Bridge](Bridge.blend) | ValleyWorks.Foundations, FieldSills | Rescue pair in one batch, four primary/bypass combinations and paired sills. Edit in local metres before fitting. The game seats each rail and traces the waterline. |
| [Sections](Sections.blend) | ValleyWorks.Span, ValleyCollapse, ValleyDebris | Fifteen sections, interlock, stubs and three broken fittings with 18 initial poses. Tracks, falling physics and field placement stay live. |
| [Relay](Relay.blend) | ValleyWorks.Relay, Aerial, Halo | Rescue and Ridge shells, observation band, aerial and garrison lights. Retain the QuayDocket link. |
| [Fixtures](Fixtures.blend) | RidgeIndustry, ValleyTerrain.PassWalls | Shared loading slab and local reflector. Footprint, cut and fill, wall stations and grade remain variable. |
| [Verge](Verge.blend) | RidgeVerge | Two drainage batches share four grate instances with shore-specific accents. Four seeded plant batches are comparisons at current settings. Keep the growth and mask rules active. |
| [Access](Access.blend) | RidgeWaterfront | Eleven batches across four public landings. Preserve movable carriers, current deck height and planting links. |
| [Wards](Wards.blend) | RidgeSettlements, RidgeWaterfront | Ten home batches and twenty dormant placements. Separate shaft, guide, stop and glazing blocks named Lift show current fit only. Size the public lift through the [scale controls](../../../Scale.md#fit-inputs-and-game-authority). |
| [East](East.blend), [West](West.blend) | RidgeEast, RidgeWest | Sixteen and eighteen dormant meshes. Keep historic districts disabled. Empty planting groups have links only. |

## Change a shape

Use an owned copy. Toggle the relevant collection in the Outliner. Hidden collections contain alternate seats, levels and collapse poses. The actual positions and origins matter. Use Edit Mode on the shared mesh data. A linked change propagates across its uses. Each object's `batch` identifies a Unity output. Repeated draw labels and suffixes on Blender objects are display names. Follow the preserved node and piece IDs for slots and pivots.

The scene text `Unity bindings.json` describes Unity transforms, material slots, native links, planting matrices, LOD groups, fit ranges and input identities. Unchanged native kits remain references. Unity metres map to Blender `(-x,-z,y)` with reversed winding. The exporter reads actual mesh points and faces. Keep `rest normal` precise and adjust it for edits that change surface orientation. Blender's visible custom split normals have lower precision. `paint` includes the shader's alpha byte or walker AO. `edges`, `joint`, `response`, `detail` and their W fields are signed data. Only the deck has a texture UV layer.

The lab palette follows DuelModels in the order Tread, Machined edge, Porcelain, Cobalt laminate, Task light, Bronze hinge, Folded gold and Regolith ceramic. Each mesh keeps only its used slots. FormationView applies Glacier or Sunburst to the same Lark LOD0. RidgeField sets a separate carrier tint and drives its terminal mount. Preserve these runtime overrides. The rig itself belongs to the separate lead master.

The guarded handoff accepts position and normal edits within the existing envelope. Preserve point order, topology, palettes, UVs, shader data and hierarchy. New topology, changed bounds, bind poses or scale-dependent construction need explicit changes to the affected builder and checks. Materials, shader uniforms, live fit, visibility, lamp and animation behavior remain owned by Unity. A Blender preview and technical round trip leave assembled Atlas review open.

## Export and reopen

Run from the repository root using the [pinned environment](../../../dependencies/README.md) and normal [scheduler](../../../Scheduling.md). The commands require process inspection. Start with just the affected master. The first example uses `--book Verge` for inspection only. Use a fresh private destination for every attempt.

```sh
G=Crossing/Tools/KitTransfer/Blender/Generated
P=Crossing/Tools/python.sh
run=$(mktemp -d /private/tmp/crossing-geometry.XXXXXXXX)
"$P" -B "$G/blend.py" export "$G" --book Verge --out "$run/inspect"
```

For a candidate, pass the directory containing the 11 masters and one `--edit KEY` per expected changed batch on **each** export, transfer and reopen. For example a shared grate edit requires `--edit Verge-00 --edit Verge-03`. Review the changed outputs. Missing or extra changes fail. A failed attempt must have no success receipt. Every `stage.py --read` and `--reopen` requires a complete export without `--book`, even for a single edit.

```sh
"$P" -B "$G/blend.py" export "$G" --out "$run/export"
"$P" -B Crossing/Tools/workspace.py create "$run/base" > "$run/seal.json"
owner=$("$P" -B -c 'import json,sys; print(json.load(open(sys.argv[1]))["owner"])' "$run/seal.json")
"$P" -B "$G/stage.py" "$run/base" --owner "$owner" --read "$run/export/meshes" --out "$run/native"
"$P" -B "$G/stage.py" "$run/base" --owner "$owner" --read "$run/export/meshes" --reopen "$run/native" --out "$run/clean"
```

Supply `--assemblies "$import/Crossing/Library/ScriptAssemblies"` to both stage commands when the checkout lacks a current matching import. The [sealed workspace](../../../workspace.py) can include selected authorized inputs. Each stage gets a new offscreen Editor project. The clean pass regenerates the current controls, checks bindings and all native readbacks, assigns imported meshes on the isolated renderers and traces bridge banks. Retain receipts privately, then retire only owned copies. On failure preserve diagnostics and recover the source or missing dependency before retrying.

To recover a lost master, run the first stage without `--read` to collect current source geometry, then `"$P" -B "$G/blend.py" author "$run/native" --book Verge --out "$run/recovery"` in fresh scratch. Compare retained improvements before replacement. Never regenerate over edited work. The [targeted check](test_generated.py) runs as `Tools/check.sh targeted Tools/KitTransfer/Blender/Generated/test_generated.py` from a prepared Crossing copy. It reopens every master and tests a shared edit, exact restoration and malformed inputs without a new Unity build.
