# Authoring shared Ridge kits

The shipped scene loads ordinary Unity prefabs from `Assets/Valley/Resources/Valley/Kits`. Edit an existing design there, keeping its asset IDs, material slots, sockets and LODs. These scripts preserve the initial geometry and let an isolated authoring copy check the assets. No game build or opening scene runs the transfer.

Use the Unity revision in `ProjectSettings/ProjectVersion.txt`. In a separate working copy place the four geometry sources under `Assets/Valley` and the three scripts from the Editor directory under `Assets/Editor`. The two source folders deliberately compile into different assemblies. For a new edition, the initial export requires empty destination paths for prefabs, meshes and their metadata.

* In batch mode select `-executeMethod Crossing.Editor.RidgeKitTransfer.Export` once for new keys only. The existing release already contains the complete set. Do not repeat an export for existing keys.
* Open a second batch session using `-executeMethod Crossing.Editor.RidgeKitTransfer.Verify`. This is the appropriate check for the existing release. It reopens each prefab, checks materials, socket transforms, shadows, native mesh links, UV streams and bounds, and records one line per LOD.
* Review all levels from both sides at play distance, with motion, selection and the mirror enabled. Use the same camera path and native rendering counters before changing thresholds. Keep editor copies out of runtime Assets.

The CU and FS collectors at the yards are parked industrial equipment. The small moving worker remains the unit that carries a load. Court glazing has its own transparent material and layer. Articulation uses attachment transforms so a change to one instance cannot rotate another.


## Checking the travelling shop and cargo finishes

From a fresh copy of the shipped assets, run each of the following checks in its own editor process. The prefab keys and existing mesh identities are part of the checks.

* `Crossing.Editor.RidgeBogieTransfer.Verify` compares the steering assembly to the two original CampusShoe levels, including the kingpin, material and vertex streams. The fixed arm and turning track share a socket. Keep the original mesh for this check.
* `Crossing.Editor.RidgeCargoFinish.Verify` reverses the tray and alloy palette in memory and checks the original mesh digests, the load socket and all six renderer links. Inspect the same alloy at the collector, depot and works.

Both migrations have already run. The bogie export creates new assets only when those names are unused. The cargo export updates six known meshes in an isolated copy of the earlier release. It rejects partially converted or otherwise modified inputs. Keep edits to the current native masters separate from these one-time migrations.
