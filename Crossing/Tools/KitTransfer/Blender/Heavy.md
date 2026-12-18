# Heavy chassis

Use Heavy.blend for edits. The initial construction script is provenance only. Do not overwrite the master. Each collection represents one instanced mesh at a specific detail level. Keep the existing rotating turret, magazine and muzzle prefabs separate. The bearing is .810 above ground in local metres. Blender +Y faces forward and Z is up.

## Export

Use the isolated benchmark slot with the Blender executable in background mode, automatic execution disabled. Supply the master, then --python-exit-code 17 --python heavy_export.py -- and an absolute, new output directory. Review the whole clay frame at every level and material reverse. The transfer uses evaluated per-corner normals, linear color, per-material roughness, metallic, finish and emission plus object link IDs. Preserve the current single opaque submesh. Blender FBX alone cannot convey the four-component joint and finish channels expected here.

Use the existing disposable editor workflow. Stage RidgeHeavyTransfer.cs in Assets/Editor. Set HEAVY_SOURCE to the absolute directory of exported binaries. Invoke Crossing.Editor.RidgeHeavyTransfer.Export then reopen without the interchange and run Crossing.Editor.RidgeHeavyTransfer.Verify. Review every mesh and GUID against the previous release before copying only the six native assets and their metadata into the project.

## Rig

The link property stores kind, front or rear sign, and side sign. The fixed chassis uses zero. Each leg uses 2 for the upper link, 3 for the knee and its sleeve, 4 for foot, and 5 for the ankle end of the sliding piston. Preserve both end stops. The fourth channel is set by export to −1 or −2 for near and middle articulation, and +2 for a distant silhouette. Use WalkerFactory.HeavyPaint. Compare the hinge positions with HeavyHip, HeavyKnee and HeavyAnkle before changing proportions. Verify both land travel and transport, including motion, recoil, full and partial supply and visibility.

## Orientation

The evaluated data swaps Blender Y and Z when packing positions and normals. That reflection changes handedness. The editor reverses each triangle once, then checks its geometric normal against the authored normals. For independent validation compare to the native WalkerCU_LOD0 positive face dot convention and inspect a lit player view. A byte-for-byte copy of the raw pre-conversion index buffer is a failure.
