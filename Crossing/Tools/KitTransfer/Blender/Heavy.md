# Heavy chassis

Use Heavy.blend for edits. The initial construction script is provenance only. Each collection represents one instanced mesh at a specific detail level. Keep the rotating turret, magazine and muzzle prefabs separate. The bearing seats at .744 m for CU and .679 m for FS. The decks above these seats are .765 m and .704 m respectively. Blender +Y faces forward and Z is up. All dimensions precede RidgeCompany scale.

Compare the complete machine with heavy_stage.py and the locked Atlas cameras using the workflow in Atlas.md. The registration points in heavy_body.py measure the near master. Check any edited landmark on the mesh before reusing it. The contact plane is the underside of the treads. The FS ankle terminates in two fork eyes outside a low fixed yoke. Keep the yoke, pin, sliding fork and upper barrel as separate rigid parts.

## Export

Use the [shared background export command](README.md#editor-transfer) with `Heavy "$DEST"` in place of `Cutwater "$DEST" --review`. Review the clay frame at every level. Only LOD0 gets a reverse view with materials (`_back.png`). The transfer uses evaluated per-corner normals, linear color, per-material roughness, metallic, finish and emission plus object link IDs. Preserve the current single opaque submesh. Blender FBX alone cannot convey the four-component joint and finish channels expected here.

Use [guarded transfer](../TRANSFER.md#offline-walkthrough) for production. It stages the necessary Editor scripts and verifies each paired binary and bounds record in a separate import. Follow the [vertex data contract](Channels.md) for unwraps, treatment coordinates and recovery. The [catalogue](../../../Assets/Resources/RidgeLod.json) selects the collections and motion classes per faction. Each chassis currently has three levels. Keep the complete declared inventory and inspect motion at every transition. Preserve the existing native GUIDs and metadata.

For a separate diagnostic background export, set `ATLAS_MOTION_CAPTURE` to include the recorded trace described below. Production transfer clears that variable. See [motion envelopes](../../Atlas/motion/README.md) for measured expansion and controls.

## Rig

The link property stores kind, front or rear sign and side sign. Front and right are positive. The fixed chassis uses three zeros. Each leg uses 2 for the upper link and its rotating cover, 3 for the knee and barrel, 4 for the planted foot and 5 for the piston and sliding fork. Read each level’s motion class from the catalogue. The fourth channel maps classes 0, 1 and 2 to −1, −2 and +2 respectively. The first two articulate and the last stays fixed.

WalkerFactory.HeavyPaint sets the shared rigid rig. _HeavyLink holds hip and knee heights and forward distances in Unity YZ. _HeavyFoot holds ankle height, forward distance, cycle and lift. _HeavySplay holds hip half-width, front and rear outward displacements, and toe roll. Align the knee in the vertical plane through the hip and ankle. Check each side and end independently. A straight stride changes the leg plane while the planted tread keeps its heading. The twin axes are parallel with a rest insertion of .098 m. Sweep the bend, extension, tilt and lift before changing proportions. Check the outer shoulder edge at peak swing and the FS lower eyes against their adjacent treads. Preserve engaged piston length. Verify each `KEY.bin` with its `KEY.bounds.json` motion envelope. `RidgeHeavyTransfer.ReadBounds` validates the full set before `ReadSource` applies the bounds to each mesh.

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

From the author checkout, [create and verify a held workspace](../../dependencies/README.md#use-a-disposable-workspace). Keep the same shell with `copy`, `scratch` and the returned `owner`. Use an unused archive beside the copy in that private directory. The rig, probe scripts, Unity version and Walker inputs must match the checkout. Use absolute paths without links. Run the [scheduled Editor](../../Scheduling.md) only between the two commands, after successful staging.

```sh
P="$copy/Crossing"
ARCHIVE="$scratch/heavy-probe"
Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/Blender/heavy_motion.py stage "$P" "$ARCHIVE" --owner "$owner"
# Run scheduled batch Unity on "$P" with Metal and -executeMethod Crossing.Editor.AtlasMotion.Verify
# Retain the editor log and ATLAS MOTION line, then collect before building.
Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/Blender/heavy_motion.py collect "$P" "$ARCHIVE" --owner "$owner"
```

Stage writes the Editor driver, compute kernel, sample batch and three matching Unity metadata files in `Assets/Editor`. Collect checks the same six files, trace bytes, archive name, owner and sealed inputs before moving the probe. Preserve incomplete or changed inputs for review. Use a fresh verified copy for a retry. Recheck the seal before reuse and release the held copy after the last consumer.

The compute kernel invokes production PoseWalker with WalkerFactory.HeavyPaint. It explicitly sets both contact vectors on each dispatch, including zero defaults. Thirteen synthetic states per faction cover the original stride, both diagonal supports, root turns with zero walking weight, lift, settled feet and a return to defaults. Check both ATLAS PLANES records and the ATLAS MOTION summary. The 3,120 synthetic witnesses sample all three motion classes across four legs, both factions and off-axis points. Inspect every declared geometric level and each transition separately. Joint code +2 must stay frozen.

For a production trace append `--capture "$TRACE"` to **both** stage and collect. Keep the plain or gzip log outside the workspace and unchanged until collection. For a direct capture write one ATLASPOSE line per observed state using invariant numbers and the actual submitted instance values. For example,

```text
ATLASPOSE FS stride=-0.1 weight=0 clock=1.1 serial=7 plane=(0.01,0,-0.04,-1.5) swing=(0.02,-0.03,0.06,0.09)
```

Use CU or FS and the values of `_Stride`, `_Motion`, `_FieldTime`, `_UnitSerial`, `_HeavyPlant` and `_HeavySwing` in that order. Plane and swing XY are XZ offsets before company scale. Z holds the sine of local yaw. The sign of plane W selects the supporting diagonal and its magnitude above one sets the lift fraction. Swing W carries travel since transfer. Preserve both vectors when stopped. Existing charge0 FS and charge1 CU proof logs are supported when they include ID, signed travel, weight, plane, swing and clock. The reader prefers direct ATLASPOSE rows, then EVERYMARCH and EVERYFACE, then HEAVYGAIT and FACEQA. Check capturedStates against the expected frame count. Each state adds 120 witnesses. Use complete consecutive samples to inspect handovers.

The editor rejects a peak error above 0.1 mm. Independently lengthen the default cycle by half, drop support yaw and shift airborne X by 50 mm. Each deliberate error must produce at least 10 mm discrepancy across its test set. Restore and read back again after each change, within 1 µm of baseline. From the [prepared Crossing directory](../../../README.md#project-checks), run `Tools/check.sh targeted Tools/KitTransfer/Blender/test_heavy_motion.py` for offline control and trace checks. Repeat Metal verification after relevant shader, rig, interpolation, material or script changes. This readback establishes object-space poses. Check actual instancing, world contact, stance drift, motion, attachments, tier transitions, bounds, selection and shadows separately in the player.
