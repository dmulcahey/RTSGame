# Authoring shared Ridge kits

The shipped scene loads ordinary Unity prefabs from `Assets/Valley/Resources/Valley/Kits`. Edit an existing design there, keeping its asset IDs, material slots, sockets and LODs. These scripts preserve the initial geometry and let an isolated authoring copy check the assets. No game build or opening scene runs the transfer.

Use the Unity revision in `ProjectSettings/ProjectVersion.txt`. In a separate working copy place the four geometry sources under `Assets/Valley` and the transfer script under `Assets/Editor`. The two source folders deliberately compile into different assemblies. Use an empty output namespace for a new edition. The transfer checks every asset and meta path before writing and refuses to replace any of them.

* In batch mode select `-executeMethod Crossing.Editor.RidgeKitTransfer.Export` once for new keys only. The existing release already contains the complete set. Do not repeat an export for existing keys.
* Open a second batch session using `-executeMethod Crossing.Editor.RidgeKitTransfer.Verify`. This is the appropriate check for the existing release. It reopens each prefab, checks materials, socket transforms, shadows, native mesh links, UV streams and bounds, and records one line per LOD.
* Review all levels from both sides at play distance, with motion, selection and the mirror enabled. Use the same camera path and native rendering counters before changing thresholds. Keep editor copies out of runtime Assets.

The CU and FS collectors at the yards are parked industrial equipment. The small moving worker remains the unit that carries a load. Court glazing has its own transparent material and layer. Articulation uses attachment transforms so a change to one instance cannot rotate another.
