# Authoring shared Ridge kits

The shipped scene loads ordinary Unity prefabs from `Assets/Valley/Resources/Valley/Kits`. Edit an existing design there, keeping its asset IDs, material slots, sockets and LODs. These scripts preserve the initial geometry and let an isolated authoring copy check the assets. No game build or opening scene runs the transfer.

Use the Unity revision in `ProjectSettings/ProjectVersion.txt`. In a disposable authoring copy, put `RidgeWalkerGeometry.cs` in `Assets/Walkers`, the other `*Geometry.cs` sources in `Assets/Valley`, and the Editor scripts in `Assets/Editor`. These folders target different assemblies. Refuse source collisions and compare hashes. Follow the [project mesh workflow](../../../.agents/skills/crossing-atlas-mesh/references/transfer.md) for the guarded market and Cutwater transfers. For CU-W01, generate the [market profile streams](Blender/Market.md) and set `MARKET_SOURCE` before the market refresh, its clean verification or a fresh full export. The editable [Cutwater scene](Blender/Cutwater.blend) owns the current hull and glass. Older construction code records the first version. For a new edition, the initial export requires empty destination paths for prefabs, meshes and their metadata.

* In batch mode select `-executeMethod Crossing.Editor.RidgeKitTransfer.Export` once for new keys only. The existing release already contains the complete set. Do not repeat an export for existing keys.
* Open a second batch session using `-executeMethod Crossing.Editor.RidgeKitTransfer.Verify`. This is the appropriate check for the existing release. It reopens each prefab, checks materials, socket transforms, shadows, native mesh links, UV streams and bounds, and records one line per LOD.
* Review all levels from both sides at play distance, with motion, selection and the mirror enabled. Use the same camera path and native rendering counters before changing thresholds. Keep editor copies out of runtime Assets.

Sluice and Sifter reuse the original industrial collector kits as moving field units. Their working tools, transfer and cargo are driven by the current field report. The industrial yards no longer duplicate those machines. Court glazing has its own transparent material and layer. Articulation uses attachment transforms so a change to one instance cannot rotate another.


## Checking specialist kits

The runtime loads the native prefabs. Keep the geometry masters, socket tables and editor tools in this authoring folder. Use an isolated authoring copy with the body, combat, industrial, court, civic, kiln and landmark geometry sources and the Kit and Specialist transfer editor scripts. Run `Crossing.Editor.RidgeSpecialistTransfer.Verify` to reopen 81 specialist prefabs, including nine pairs of shells and glass. Verify all three detail levels, materials, transforms and native streams. `Export` requires empty destinations. Preserve existing GUIDs when revising a design. Use the standard marine verification separately for docks, ships and their equipment.

## Checking the travelling shop and cargo finishes

From a fresh copy of the shipped assets, run each of the following checks in its own editor process. The prefab keys and existing mesh identities are part of the checks.

* `Crossing.Editor.RidgeBogieTransfer.Verify` compares the steering assembly to the two original CampusShoe levels, including the kingpin, material and vertex streams. The fixed arm and turning track share a socket. Keep the original mesh for this check.
* `Crossing.Editor.RidgeCargoFinish.Verify` reverses the tray and alloy palette in memory and checks the original mesh digests, the load socket and all six renderer links. Inspect the same alloy at the collector, depot and works.

Both migrations have already run. The bogie export creates new assets only when those names are unused. The cargo export updates six known meshes in an isolated copy of the earlier release. It rejects partially converted or otherwise modified inputs. Keep edits to the current native masters separate from these one-time migrations.
