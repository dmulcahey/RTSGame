# Heavy chassis

Use Heavy.blend for edits. The initial construction script is provenance only. Each collection represents one instanced mesh at a specific detail level. Keep the rotating turret, magazine and muzzle prefabs separate. The bearing seats at .744 m for CU and .679 m for FS. The decks above these seats are .765 m and .704 m respectively. Blender +Y faces forward and Z is up. All dimensions precede RidgeCompany scale.

Compare the complete machine with heavy_stage.py and the locked Atlas cameras using the workflow in Atlas.md. The registration points in heavy_body.py measure the near master. Check any edited landmark on the mesh before reusing it. The contact plane is the underside of the treads. The FS ankle terminates in two fork eyes outside a low fixed yoke. Keep the yoke, pin, sliding fork and upper barrel as separate rigid parts.

## Export

Use the [shared background export command](README.md#editor-transfer) with `Heavy "$DEST"` in place of `Cutwater "$DEST" --review`. Review the whole clay frame at every level and material reverse. The transfer uses evaluated per-corner normals, linear color, per-material roughness, metallic, finish and emission plus object link IDs. Preserve the current single opaque submesh. Blender FBX alone cannot convey the four-component joint and finish channels expected here.

Use the existing disposable editor workflow. Stage RidgeHeavyTransfer.cs and RidgeVertexLayout.cs in Assets/Editor. Follow the [vertex data contract](Channels.md) for unwraps, treatment coordinates and recovery. Set HEAVY_SOURCE to the absolute directory of exported binaries. Invoke Crossing.Editor.RidgeHeavyTransfer.Export then reopen with the same signed-off input folder and run Crossing.Editor.RidgeHeavyTransfer.Verify. Review every mesh and GUID against the previous release before copying only the six native assets and their metadata into the project.

Set ATLAS_MOTION_CAPTURE before Blender export to include the recorded trace described below. Each binary requires its matching .bounds.json from the same export. Keep all six pairs for the independent reopen. See [motion envelopes](../../Atlas/motion/README.md) for measured expansion and controls.

## Rig

The link property stores kind, front or rear sign and side sign. Front and right are positive. The fixed chassis uses three zeros. Each leg uses 2 for the upper link and its rotating cover, 3 for the knee and barrel, 4 for the planted foot and 5 for the piston and sliding fork. The fourth channel is set by export to −1 or −2 for near and middle articulation, and +2 for a distant silhouette.

WalkerFactory.HeavyPaint sets the shared rigid rig. _HeavyLink holds hip and knee heights and forward distances in Unity YZ. _HeavyFoot holds ankle height, forward distance, cycle and lift. _HeavySplay holds hip half-width, front and rear outward displacements, and toe roll. Align the knee in the vertical plane through the hip and ankle. Check each side and end independently. A straight stride changes the leg plane while the planted tread keeps its heading. The twin axes are parallel with a rest insertion of .098 m. Sweep the bend, extension, tilt and lift before changing proportions. Check the outer shoulder edge at peak swing and the FS lower eyes against their adjacent treads. Preserve engaged piston length and verify the full motion envelope inside RidgeHeavyTransfer.MotionBounds.

Verify both land travel and transport, including motion, recoil, full and partial supply and visibility. Registration and mesh transfer alone do not establish visual approval.

## Orientation

The evaluated data swaps Blender Y and Z when packing positions and normals. That reflection changes handedness. The editor reverses each triangle once, then checks its geometric normal against the authored normals. For independent validation compare to the native WalkerCU_LOD0 positive face dot convention and inspect a lit player view. A byte-for-byte copy of the raw pre-conversion index buffer is a failure.

## Recheck articulation before transfer

In the isolated Blender slot run the edited master with `--background --factory-startup --offline-mode --disable-autoexec` and `--python-exit-code 17 --python heavy_clearance.py`. The adjacent heavy_rig_check.py checks the independent expected pivots and pitch against the runtime sources. Run it from the normal project tree. A different stride, tilt, articulation or material binding requires a fresh comparison of the equations.

The check uses evaluated triangles for the near chassis, both sides and sixteen initial loaded phases per leg. It reports existing contacts and stops on additional link pairs. Inspect the rest list against the previous candidate. A pair already touching at rest can still clip further during travel. Check lower tiers, steering, weapon sweep, reel and muzzle travel, terrain and rendered contact separately. A missing or extra link code also invalidates the audit.

### Adaptive contact measurements

The near rig starts with the planted pose. Three bisection rounds sample both sides of each extreme in measured floor height, pin clearance, engagement and bottom clearance. The narrowest phase step is 1/128 cycle. Check METRICS JSON lines, one per leg. Each reports loaded minima, maxima, signed change from rest and critical phase, plus minima including quarter, half and three-quarter motion weights. Idle is zero in this geometry pass. For each of the two evaluated piston meshes the signed axial overlap with its evaluated barrel is measured independently. Fail if either loses engagement or bottoms out. Require the old 0.60 m cycle to produce negative overlap on this rig. Recalibrate this known-bad case with independently observed evidence if the design changes.

The oriented pin probe samples moving axle vertices, edge midpoints and face centroids against the evaluated fixed housing. Negative pin_to_housing measures insertion at the deepest sampled point. A more negative worst_inward_change identifies movement farther into that surface. Inspect any change relative to the intended bearing seating and previous accepted assembly. Local nearest-face signs can be ambiguous at concave or open edges. This is a sampled diagnostic, not an exact minimum translation vector. Flat floor penetration greater than 0.1 mm invalidates the check. Also verify sampled positions against actual terrain and player contacts. Do not infer that unrelated rest overlaps are safe from the absence of new pairs.

For another mechanism, use the interval, signed_probe, adaptive and summary functions in heavy_motion_metrics.py with measured surfaces, poses and physical limits for that mechanism. The phase sampler assumes a periodic motion. For nonperiodic travel sample both endpoints and refine inside the interval without wrapping. Keep acceleration, reversing, idle motion, loading, firing, attachment travel and changes of state explicit in the case list. Unknown cases remain open.

### Compare offline poses to the production shader

Use a disposable Unity checkout containing the same WalkerFactory and WalkerPose sources as the author checkout. This command stages only in Assets/Editor. Give the archive an unused path outside the player. Keep both the editor and Blender inside the project isolation wrapper.

```sh
Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/Blender/heavy_motion.py stage "$P" "$ARCHIVE"
# Run batch Unity with graphics and -executeMethod Crossing.Editor.AtlasMotion.Verify
# Retain the editor log and ATLAS MOTION line, then collect before building.
Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/Blender/heavy_motion.py collect "$P" "$ARCHIVE"
```

The compute kernel invokes production PoseWalker with WalkerFactory.HeavyPaint. It explicitly sets both contact vectors on each dispatch, including zero defaults. Thirteen synthetic states per faction cover the original stride, both diagonal supports, root turns with zero walking weight, lift, settled feet and a return to defaults. Check both ATLAS PLANES records and the ATLAS MOTION summary. There are 3,120 synthetic witnesses across four legs, both sides, all three tiers and off-axis points. Joint code +2 must stay frozen.

For a production trace append `--capture "$TRACE"` to **both** stage and collect. Keep the trace unchanged until collection. Provide a plain or gzip log. For a direct capture write one ATLASPOSE line per observed state using invariant numbers and the actual submitted instance values. For example,

```text
ATLASPOSE FS stride=-0.1 weight=0 clock=1.1 serial=7 plane=(0.01,0,-0.04,-1.5) swing=(0.02,-0.03,0.06,0.09)
```

Use CU or FS and the values of `_Stride`, `_Motion`, `_FieldTime`, `_UnitSerial`, `_HeavyPlant` and `_HeavySwing` in that order. Plane and swing XY are XZ offsets before company scale. Z holds the sine of local yaw. The sign of plane W selects the supporting diagonal and its magnitude above one sets the lift fraction. Swing W carries travel since transfer. Preserve both vectors when stopped. Existing charge0 FS and charge1 CU proof logs are supported when they include ID, signed travel, weight, plane, swing and clock. The reader prefers direct ATLASPOSE rows, then EVERYMARCH and EVERYFACE, then HEAVYGAIT and FACEQA. Check capturedStates against the expected frame count. Each state adds 120 witnesses. Use complete consecutive samples to inspect handovers.

The editor rejects a peak error above 0.1 mm. Independently lengthen the default cycle by half, drop support yaw and shift airborne X by 50 mm. Each deliberate error must produce at least 10 mm discrepancy across its test set. Restore and read back again after each change, within 1 µm of baseline. Run `Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/Blender/test_heavy_motion.py` for offline control and trace checks. Repeat Metal verification after relevant shader, rig, interpolation, material or script changes. This readback establishes object-space poses. Check actual instancing, world contact, stance drift, motion, attachments, tier transitions, bounds, selection and shadows separately in the player.
