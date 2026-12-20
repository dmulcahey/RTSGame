# Mechanical preflight and contact

Establish motion envelopes during blockout. Use [assembly checks](assembly.md) and the [tool guide](../../../../Crossing/Tools/Atlas/README.md) for execution. For general assemblies, follow [sampled motion and contact tests](../../../../Crossing/Tools/Atlas/motion/README.md#evaluate-a-sampled-assembly). Use `envelope.py` for evaluated points or transforms and `blender_motion.py` for animated Blender samples. Sampled bounds need independent coverage between poses. Complete G3 before final detail. Repeat checks on any affected level, rig, transformation, interpolator or geometry change.

## Build around movement

1. List fixed and moving components, dependencies, load paths, degrees of freedom, pivot positions and axes, intentional contact surfaces, mechanical stops and expected engagement. Include partial loads, attachments and external receivers. Identify required free space in world units.
2. Use one authoritative definition for each configurable dimension, pivot and range. Derive the relevant authoring controls and runtime bindings from it. Keep independent expected results for validation. Measure swept space before shaping adjacent geometry. Allow for wall thickness, protruding hardware, recoil, terrain, path changes and manufacturing or animation clearance where specified.
3. Capture the complete assembly at rest. Check each contact, alignment, actual seating, support and penetration depth. Record the protected properties of approved interfaces. A visible gap can be deliberate, and a hidden collision can still break travel.

## Qualify the checker

Compare representative evaluated positions and orientations with production transforms at rest, moving, extrema and transitions. Include off-axis markers and both lateral sides. Verify axis order, handedness, sign, scale, local-to-world chain, interpolation, seed, clock, phase offsets and actual animation parameters including shader deformation. For GPU animation compare observable deformed geometry or a verified independent readback. CPU input values alone cannot certify GPU positions.

Use a disposable wrong parameter such as a reversed pivot, shortened link, exaggerated stroke or incorrect pitch curve. Confirm the checker rejects it for the expected reason, then restore the original and verify recovery. Preserve the negative control and measured discrepancy. Requalify after animation, rig or transform changes. If calibration is missing or contradicts the game, hold the affected claims and fix the checker first.

## Sweep and refine

Exercise minimum, maximum and intermediate travel, acceleration, deceleration, turning, reversal, recoil, deployment, loading, unloading, uneven terrain and transitions between animation states where applicable. Include combinations such as full yaw with recoil, changing loads while turning or stopping on a slope. Check functional extremes and ordinary use, every moving chain and each affected LOD. Document excluded states and why.

- At each sample measure signed gap, overlap or penetration depth, remaining engagement, axis drift, patch location and orientation, and the change against rest. State the units, sign convention and valid contact interval for each interface. Use an appropriate measurement, such as projected section depth along the interface normal or nearest surface distance for separated faces. Do not use an unsigned surface distance of zero as penetration depth.
- Refine around local minima, rapid changes, reversals and sign crossings by subdividing neighboring time or angle intervals. Stop at a stated physical and temporal precision tied to the protected clearance, or mark the unresolved range Unverified. Save worst poses, witness points, section and neighbors. Distinguish sampled from continuous guarantees.
- Record contacts that already exist at rest as carefully as newly intersecting pairs. A constant pair count can hide a deepening intrusion. Inspect aperture interiors, underside, turntable floor, recoil path and both ends of each link. Test a planted foot against its actual receiver for penetration, hover and sliding.
- Reopen the native asset and repeat the affected poses against production motion and actual terrain. Check the complete loaded and empty assembly in the player, including visible contacts, transitions, shadows and recovery. Route uncertainty or failure through [correction](correction.md).

For the two Heavy chassis see [Heavy.md](../../../../Crossing/Tools/KitTransfer/Blender/Heavy.md). Run `Crossing/Tools/python.sh --atlas -B Crossing/Tools/KitTransfer/Blender/heavy_rig_check.py` against the matching sources and use `heavy_clearance.py` with the editable master in a [scheduled background Blender job](../../../../Crossing/Tools/Scheduling.md). Use [heavy_motion.py](../../../../Crossing/Tools/KitTransfer/Blender/heavy_motion.py) to stage the production pose shader probe in a disposable copy and collect it outside the player afterward. These checks cover specific pivots, pitch and sampled near link contacts. Supplement them with measured depth, engagement, adaptive sampling, weapon sweep, lower tiers and actual player checks before claiming G3.

## Verify support in world space

The motion report measures drift between consecutive samples. For a planted support, track the same evaluated tread or pad witnesses throughout stance. Apply the actor transform and measure both signed height above the local surface and tangential displacement relative to that surface. Subtract receiver motion on moving platforms. Report peak per-step and accumulated drift, sample interval and coverage. Exclude the airborne phase using the observed contact interval. A flat height trace can conceal sliding.

Test a stationary heading order where legal, steady travel in both directions, braking into a turn and restart. Separate synthetic extremes from recorded production orders. Preserve the straight run as a control. Identify the active body, attachment and shadow tiers in captures. A camera distance alone cannot establish which nested levels rendered. Check any simplified motion at the screen size where it actually appears.
