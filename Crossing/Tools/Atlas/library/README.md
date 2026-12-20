# Find reusable Atlas components

## Find a design, assembly or native kit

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
2. Read `consumers` by native group. Each `editable` is the owner to inspect first. `source` compares it with the frozen release. `native_state` compares individual files beneath `kit_directory`. `changed`, `missing` and `unrecorded` remain distinct. Preserve matching levels, GUIDs, sockets and untouched parts. Check `shared_sources` for other outputs from that author.
3. Use [fit editing](../../Scale.md#compare-fits-in-one-offscreen-player) only for the listed `fit` keys. For shape changes follow [the authoring guide](../../KitTransfer/README.md) or the indicated [guarded transfer](../../KitTransfer/TRANSFER.md). For example, the Scout mount and paddle share a generator. Both Tower bases and turrets have a divergent C# candidate. Use the current native levels and preserve their linked prefabs. The Campus arm and track belong to the same steering prefab. Preserve that assembly and its original control.
4. Inspect `users`, `readers` and `runtime`. The first combines known uses and measured assemblies. The others identify current source selections and the historical runtime paths. Check `changed_runtime` and `unknown` before editing. Trace [indirect uses with full hashes](../../KitTransfer/TRANSFER.md#find-indirect-uses). Dynamic selection can escape text tracing and runtime bindings can replace recorded materials. Repeat the affected views in a qualified [offscreen player](../../Watch.md#capture-a-recorded-position) using a current compatible recording. Confirm the whole assembly independently.

This lookup joins the private [Atlas map](../../../../design/review/ridge-foundry/waves/atlas12/plates/README.md), its locked release manifest and the [measured links](../../../../design/review/ridge-foundry/waves/atlas12/scale/assemblies.csv) checked against their receipt. Scale and fit values come from the current [game catalogue](../../../Rules/RidgeScale.json). A runtime-only effect may have no native groups. The map excludes retired figures and read-only rig authors. If inputs are absent in a sealed copy, run discovery in the private checkout and verify the selected files on the copy. Investigate a broken pin or ambiguous owner at the source. Never refresh historical pins to clear a discrepancy. Discovery always leaves assembly approval open.

## Find stale work without approving it

Use a plate ID or a search term to inspect the smaller reviewed-example index from the private repository root with the [project launcher](../../dependencies/README.md#python). Search terms are case insensitive and must match the same example.

```sh
A=Crossing/Tools/Atlas/atlas
"$A" library --discover
"$A" library --discover --asset CU-N14
"$A" library "gun mount" --discover --asset CU-N14
```

Inspect the [private index](../../../../design/review/atlas-pilots/complete/increments/library/examples.json) and its adjacent pins only in the original private checkout. Discovery can return unverified rows with a successful exit. An empty list means the query found no entries. A checkout missing the index cannot establish that an asset is absent.

| Evidence | Meaning |
|---|---|
| `editable` and `source` | Owner path and digest state. Inspect a changed or unknown owner before editing. |
| `levels` | Existing native tiers with dimensions, GUIDs and local IDs. A resource-loaded body can have no prefab link. |
| `matching_native` | Number of tier files with matching recorded bytes. Compare this with the expected three levels. |
| `changed_inputs` and `status` | Dependencies that need investigation. Verify the exact selection strictly before relying on a review. |
| `review` and `scope` | Historical judgment and limits. File modification time cannot establish the date of a decision. |
| `assembly` | Always unverified by discovery. Confirm runtime bindings, attachments, clearance and appearance on the destination in a fresh independent player review. |

For CU-N14 inspect the Heavy body in `Blender/Heavy.blend` under KitTransfer and its separate mount in `RidgeCombatGeometry.cs`. A changed dependency can coexist with three matching native levels. Keep the master and [trace every consumer](../../KitTransfer/TRANSFER.md#find-indirect-uses) before choosing a correction.

## Verify a selected record

Remove `--discover` to request strict verification. These examples are **expected refusals** with the stale pilot dependencies. Run individually. Exit 2 with a stale-input message means the historical record cannot establish current applicability. Missing evidence and broken bindings also return 2. Read the diagnostic and keep the original pins.

```sh
"$A" library "gun mount" --asset CU-N14
"$A" library hydraulic --asset FS-N12
"$A" library "cobalt panel"
```

A strict match still applies only to the reviewed example. This reader supports three-level, single-submesh Unity YAML kits. It reports local rest dimensions in XYZ metres from submesh bounds. Measure instance scale and motion separately. Whole-scene counters apply only to the stated views.

To extend the index collect a separate decision, approved frame and native counters. Follow the private recorder, verify actual asset bytes against the reviewed transfer inventory and bind the new entry to its source, resource, material, capture and evidence hashes. Preserve previous inventories. Never repin to clear an error. Run `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/library/test_components.py` for synthetic offline controls.
