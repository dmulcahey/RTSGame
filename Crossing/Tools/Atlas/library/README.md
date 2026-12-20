# Find reusable Atlas components

## Find stale work without approving it

From the private repository root with the [project launcher](../../dependencies/README.md#python), discover prior work before replacing a master. Search terms are case insensitive and must match the same example.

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
