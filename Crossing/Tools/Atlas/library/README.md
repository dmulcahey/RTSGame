# Find reusable Atlas components

## Find a design, assembly or native kit

For `CU-Lead` and `FS-Lead`, read `game_rigs` for the [editable game masters and export route](../../KitTransfer/Blender/Leads/README.md). `read_only_game_resources` identifies the current player inputs. Check `unknown` for a stale or missing pair. The original production scenes remain separate.

Start in the private checkout with the [mesh skill](../../../../.agents/skills/crossing-atlas-mesh/SKILL.md). Use a design ID for the full assembly, including shared parts. Use a native name to narrow the search. This reads local files without launching an engine.

```sh
A=Crossing/Tools/Atlas/atlas
"$A" library --discover --asset CU-Scout
"$A" library --discover --asset CU-Heavy
"$A" library --discover --asset CU-Tower
"$A" library --discover --asset CU-Cutter
"$A" library --discover --asset Lift-public
"$A" library --discover --asset CampusTrack
```

1. Open `originals[primary]` and the full `historical_player` image. Check their states, the recorded camera, receipt, scope and limits. For shared parts, `views` identifies the designs to inspect. The single `example_context` illustrates one use. A historical camera's eye position is distinct from a Watch aim point.
2. Read `consumers` by native group. Use `editable` for the current Blender master. Inspect `source` and `master_basis` before making a copy. A refused mapping gives a null `editable` and a reason in `refusal`. Investigate the indicated input and preserve every original. Never switch to a former generator to clear a refusal.
3. Use [fit editing](../../Scale.md#compare-fits-in-one-offscreen-player) only for the listed `fit` keys. For shape changes follow [the authoring guide](../../KitTransfer/README.md) and [guarded transfer](../../KitTransfer/TRANSFER.md). Check `shared_sources` before editing. Each compact watchtower master owns its base and turret. Field towers also use the [dedicated supports and rotating assemblies](../../KitTransfer/README.md#in-progress-designs). The earlier C# candidate diverged. The Campus arm and track share the CampusBogie master. Preserve every sibling, socket, identifier and untouched level.
4. Inspect `users`, `readers` and `runtime`. The first combines known uses and measured assemblies. The others identify current source selections and the historical runtime paths. Check `changed_runtime` and `unknown` before editing. Trace [indirect uses with full hashes](../../KitTransfer/TRANSFER.md#find-indirect-uses). Dynamic selection can escape text tracing and runtime bindings can replace recorded materials. Repeat the affected views in a qualified [offscreen player](../../Watch.md#capture-a-recorded-position) using a current compatible recording. Confirm the whole assembly independently.

### Current masters and historical evidence

HeavyCU and HeavyFS retain `Blender/Heavy.blend`. Cutwater and CutwaterGlass retain `Blender/Cutwater.blend`. Their adjacent `Heavy.json` and `Cutwater.json` companions each cover the complete family. Only the absence of a companion allows these two sources to use the signed release pins. Every other converted group uses `Blender/Masters/<parent>.blend` under KitTransfer and its adjacent version 1 JSON companion. Discovery checks the owning prefab, complete level list, master bytes and every native input and metadata digest. WalkerCU and WalkerFS load their levels directly. A duplicate claim, incomplete companion or stale sibling blocks the entire shared master.

Inspect `lod` on each consumer. The [shared game catalogue](../../../Assets/Resources/RidgeLod.json) defines the profile, one to eight ordered levels, screen units, thresholds, rise and fall boundaries, motion class at each level, and shadow and reflection limits. Each group's native levels must match its own policy exactly, including when two groups share a master. For example, `lod.motion[3]` is the motion class for LOD3 on a group with at least four levels. Check both directions of natural zoom in game before accepting a transition.

In a sealed copy without private evidence, query the native name, for example `"$A" library --discover --asset ScoutMountCU`. The companion can establish current file identity there. A retained source marked `unrecorded` still needs its private baseline. Follow design IDs and visual references in the private checkout.

`historical_owner`, `historical_source` and `native_state` describe the frozen release comparison. `generator` and `candidate_only` identify earlier construction code and alternatives. Preserve a matching historical level even when its earlier generator has changed. From the private checkout root, see the Atlas map at `design/review/ridge-foundry/waves/atlas12/plates/README.md`. The lookup joins the map, its locked release manifest and the measured links in `design/review/ridge-foundry/waves/atlas12/scale/assemblies.csv` checked against their receipt. Scale and fit values come from the current [game catalogue](../../../Rules/RidgeScale.json). A runtime-only effect may have no native groups. The map excludes retired figures and read-only rig authors. Never refresh historical pins to clear a discrepancy. Discovery always leaves assembly approval open.

## Find stale work without approving it

Use a plate ID or a search term to inspect the smaller reviewed-example index from the private repository root with the [project launcher](../../dependencies/README.md#python). Search terms are case insensitive and must match the same example.

```sh
A=Crossing/Tools/Atlas/atlas
"$A" library --discover
"$A" library --discover --asset CU-N14
"$A" library "gun mount" --discover --asset CU-N14
```

From the original private checkout root inspect `design/review/atlas-pilots/complete/increments/library/examples.json` and its adjacent pins. Discovery can return unverified rows with a successful exit. An empty list means the query found no entries. A checkout missing the index cannot establish that an asset is absent.

| Evidence | Meaning |
|---|---|
| `editable` and `source` | Current Blender path and identity check. Read `refusal` when no path is offered. |
| `historical_owner` and `historical_source` | Prior author and digest state for the original decision. |
| `levels` | Existing native tiers with dimensions, GUIDs and local IDs. A resource-loaded body can have no prefab link. |
| `matching_native` | Number of tier files with matching recorded bytes. Compare this with the expected three levels. |
| `changed_inputs` and `status` | Dependencies that need investigation. Verify the exact selection strictly before relying on a review. |
| `review` and `scope` | Historical judgment and limits. File modification time cannot establish the date of a decision. |
| `assembly` | Always unverified by discovery. Confirm runtime bindings, attachments, clearance and appearance on the destination in a fresh independent player review. |

For CU-N14 inspect the Heavy body in `Blender/Heavy.blend` and check the separate mount with `"$A" library --discover --asset CombatHeavyCU`. A changed dependency can coexist with three matching native levels. Keep the master and [trace every consumer](../../KitTransfer/TRANSFER.md#find-indirect-uses) before choosing a correction.

## Verify a selected record

Remove `--discover` to request strict verification. These examples are **expected refusals** with the stale pilot dependencies. Run individually. Exit 2 with a stale-input message means the historical record cannot establish current applicability. Missing evidence and broken bindings also return 2. Read the diagnostic and keep the original pins.

```sh
"$A" library "gun mount" --asset CU-N14
"$A" library hydraulic --asset FS-N12
"$A" library "cobalt panel"
```

A strict match applies only to the historical three-level, single-submesh example. The private `examples.review.json` binds the reviewed inventory to each assembly’s revision and history. The reader checks the independent `complete_review` and `unity` results, their inputs, and the recorded review and preview digests. The returned `decision` identifies that historical result. Current assembly approval stays open. Changing the level inventory requires a new review. Local rest dimensions use submesh bounds in XYZ metres. Measure instance scale and motion separately. Whole-scene counters apply only to the stated views.

To extend the index collect a separate decision, approved frame and native counters. Follow the private recorder, verify actual asset bytes against the reviewed transfer inventory and bind the new entry to its source, resource, material, capture and evidence hashes. Preserve previous inventories. Never repin to clear an error. Run `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/test_components.py` for synthetic offline controls.
