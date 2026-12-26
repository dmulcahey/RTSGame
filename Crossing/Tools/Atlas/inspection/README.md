# Atlas Unity inspection overlay

Use in an isolated, offscreen proof copy only. The existing player already renders the real production resources with URP, exposure, shadows, district lights, probes, command and registered inspection cameras. Its built-in debug modes cannot separate all contributions in the custom fragment shaders. This overlay inserts display taps into those specific production expressions and reuses the driver's own submission and readback. No new runtime settings, permanent shader keywords or player UI. Use the separate clean player for acceptance and cost measurements.

Use [Watch](../../Watch.md#compare-a-sequence-of-settled-stops) for current sequence captures and retained-frame checks. The following private SpectatorProof recipes require the corresponding staged driver. A Watch-only build cannot run those group filters.

## Inspect natural display transitions

For this example choose a played recording with a West Custodian Base deployed at tick 89. For inexpensive overlay and request controls see [test_lod_views.py](test_lod_views.py). Follow the [Watch seal and overlay checks](../../Watch.md#compare-a-sequence-of-settled-stops) through verification of a fresh disposable copy with the current [RidgeLod resource](../../../Assets/Resources/RidgeLod.json). Save the pristine seal and verification result outside the copy. Stage once with `--watch --lod` in place of the ordinary Watch command.

```sh
cd "${copy:?Set the verified workspace root}" || exit 1
I=Crossing/Tools/Atlas/inspection
Crossing/Tools/python.sh -B "$I/stage.py" "$PWD/Crossing" --watch --lod || exit 1
```

Before building, compare all changes against the saved seal and match paths and hashes to `AtlasInspection/staged.json`. Check the extra `WatchLod.cs`, `RidgeCompany.cs`, `RidgeCollectors.cs` and `RidgeRoles.cs` changes. Stop on any discrepancy. [Build and verify the Watch player](../../Watch.md#build-the-diagnostic-player) once in this copy. Retain the overlay receipt and diagnostic build identity with the seed capture and check them against `identity.json`.

Set `played` to the recording's absolute path. Use the [headquarters setup](../../Watch.md#set-up-a-played-headquarters-replay) and [plan generation](../../Watch.md#build-the-sequence-plan) through the Python block that writes `$private/plan.json`. Keep `match` and `private` from that setup. Skip the ordinary Watch capture block. The `opening` subject shot may omit `isolate`. In that case omit its `guard` and `region` and remove `opening-absent` and `opening-restored` from `expected`.

For a tray inspection, resolve a visible land Worker in the played recording before generating the seed. In the linked case, replace the Base selector with the Worker’s kind, seat and index. Set both tick values and the perspective for the chosen stop. Use the Worker’s alias for `actor` and check the replay result. Omit `isolate` and its associated controls as above. After the seed, replace `CommandArchCU` in both walk commands with the matching tray kit only if `lod.usesCollector` is true.

```sh
benchmark/run-comparison.sh --watch --replay "$match" --sequence "$private/plan.json" --output "$private/seed" || exit 1
```

Use this same player for the seed and walk. The additional probes read the active camera, actual group bindings, fitted vertices and split triangles, plus the selected actor's instanced body submissions. Reserve `lod-*-hide-body`, `lod-*-hide-collector` and `lod-*-hide-scout*` for explicit suppression of the observed actor’s primary body, tray or instrument group in this build.

The LOD overlay requests renderer callbacks for the whole sequence. Confirm the [Watch draw evidence](../../Watch.md) and check the actual level and body records. The overlay forces fresh equipment enrollment on held frames and takes the observed chassis off its normal GPU path. A callback can also change GPU Resident Drawer eligibility. Use a separate ordinary Watch player without the LOD overlay or draw witnesses to check normal appearance, retained frames and GPU activation at the same position and pose.

For a scaled Worker on land, capture a subject seed without `isolate` and check `lod.usesCollector`. An empty tray and an undisclosed load must look identical. Disclosed loads, reels, active handoffs and riders use direct fittings. A delivery can remain direct through its release frame and receipt window. The direct group also covers unavailable instancing.

When `lod.usesCollector` is true, choose `CollectorCU` or `CollectorFS`. The shared tray has no per-Worker renderer callback. The walk checks `lod.collector`, suppresses the primary colour and caster together, then restores them. It verifies indexed faces, changed pixels and the unrelated guard. It does not isolate shadow pixels, verify GPU retirement or evaluate `lod.reflectedCollector`. For pass acceptance, independently omit and restore the tray in each of four passes. Check primary colour, primary shadows, reflected colour and reflected shadows. Match the recording, authorized view, cursor, camera, lighting and motion history within each comparison. Verify the affected pixels and an unchanged guard, then require exact restoration. The walk cannot supply these independent controls. Leave a pass unverified if its contribution cannot be isolated.

For a scaled land Scout, follow the Worker seed steps with the Scout’s kind, seat, index and alias. Check `lod.usesInstruments` before choosing the walk. Riders, unscaled actors and clients without instancing use direct fittings. When the flag is true, run separate walks for `ScoutMountCU` and `ScoutPaddleCU` on a Custodian Scout. On a Far Shore Scout, use `ScoutFanFS` for the seat, arm and foil together. Set the kit in both commands and give each kit a distinct request file, output directory and levels report. Change all three example paths, `dolly.json`, `walk` and `levels.json`, before starting the next walk.

The reader checks the primary commands in `lod.instruments` against the selected group and its indexed geometry. Each control suppresses that group’s primary colour and caster together, then restores them. On Custodian walks, a change to the other group fails the control. Far Shore requires every seat, arm and foil slice in that order. A missing, repeated or reordered slice fails the control. The walk cannot certify individual shadow and reflection passes, `lod.reflectedInstruments`, motion vectors or retirement. Apply the separate four-pass controls above to the selected instrument group. Before acceptance, verify the ordinary player runs the intended producer and consumes its completed pose. Check continuous lighting, camera motion and grounded mechanical motion through LOD and streaming changes. Check held frames separately and reset invalid history on cuts. Confirm each resource retires after its last reader.

Pick the native kit name, such as `CommandArchCU` on the Custodian Base, from the submitted parts or `lod.groups[].levels[].meshes` in `frames.jsonl`. For repeated kits supply the exact `--group` path in both commands. Only for a body walk, use the instanced body key, such as `HeavyFS`, without a group. The default guard is the top-left 40 × 40 pixels. Choose a separate unchanged patch with `--guard X Y W H` in both commands if needed.

```sh
Crossing/Tools/python.sh --atlas "$I/lod_views.py" "$private/seed" opening CommandArchCU --plan "$private/dolly.json"
benchmark/run-comparison.sh --watch --replay "$match" --sequence "$private/dolly.json" --output "$private/walk"
Crossing/Tools/python.sh --atlas "$I/lod_views.py" "$private/seed" opening CommandArchCU --verify "$private/walk" > "$private/levels.json"
```

Keep each ordered walk together. Independent kits can share the [Watch batch](../../Watch.md#batch-independent-functional-sequences). The verifier reconstructs every expected stop from the seed and policy, holds the same actor, replay operation, light and camera angles, and samples both sides of each threshold while retreating and approaching. Relative groups use the measured scaled size, eye distance and quality bias. Instanced bodies use depth and pixel height with per-actor hysteresis, articulation and detail assists. A tier equal to the level count means culling. A single uncullable level has near and far controls with zero expected switches.

Inspect `transitions[].shots` and the PNGs for visible jumps. `normalizedAreaDelta` compares the suppressed pixel contribution divided by squared projected extent. Occlusion, shadows and transparency affect it. Native masks use indexed faces, including the live rig or landing fit when recorded. Animated bodies use a coarser swept box plus actual main-camera and shadow submissions. This does not measure reflection visibility, motion continuity, frame time or artistic quality. A successful technical read leaves `visual_verdict` unverified.

Keep the original run after a failure. Check the named group, camera clipping, guard, missing levels, suppressed pixels and returned control first. A different policy, unsupported live override, unavailable subject or unreachable threshold leaves a gap. Recheck retained frames before recapturing. Old Watch images without the overlay, the three-level NATURALHEAVY fixture and the forced SpectatorProof presets below retain only their historical scope.

## Stage once

Use a disposable Crossing project under /private/tmp after the project's assembled proof overlay (Market SHOPSTAMP and the Coil ordinary camera). The stage script requires exact source anchors. If another proof project has a different driver, keep the same AtlasInspection.Run call signature and pass the settled production camera, a tick-preserving step, render submission, paint, and screenshot delegate. Record the reference pose, active levels, materials and simulation state separately. Record actual camera matrices for asymmetric or cropped views.

From the repository root, with P pointing at that copy and a fresh parent directory for AtlasInspection backups, run

```sh
I="$PWD/Crossing/Tools/Atlas/inspection"
Crossing/Tools/python.sh --atlas "$I/stage.py" "$P"
```

Check the four diffs against the originals saved alongside staged.json under the disposable parent. Use the existing isolated build path once. Never stage the changes back to production. Keep the uninstrumented build, its logs and published plate. The signed installation is out of scope.

## Replay without recompiling

Through the existing isolation wrapper set the following for the offscreen QA process. The preset path must be absolute. Choose a new output directory each time. Finish the build for this project before launching its player. Let [the scheduler](../../Scheduling.md) admit separate functional and timing jobs.

| Preset | PROOF_FILTER | Supported views |
|---|---|---|
| market.json | Market | ward0_0-plate, ward1_1-plate or any captured named market photo |
| heavy.json | Coil0,Coil1 | charge0-ordinary, charge1-ordinary |

```sh
export ATLAS_INSPECTION="$I/market.json"
export PROOF_FILTER=Market
# Launch the same isolated QA binary with PROOF_OUT pointing to a fresh directory.
Crossing/Tools/python.sh --atlas "$I/verify.py" "$PROOF_OUT" "$ATLAS_INSPECTION" "$I/market-regions.json" > "$PROOF_OUT/local.json"
```

Switch to heavy.json and heavy-regions.json for the mounted assemblies. A case is one JSON object in cases. Each view starts with name baseline and channel final. The hook takes four frame submissions per case. Use distinct alphanumeric or hyphenated names. Copy the plan and alter only one field family per case.

* Supply material by exact unique loaded name, property by shader ID string and value for an existing float, or texture for a replacement Texture2D path relative to Resources without extension. The live shared material changes across all its consumers during that case. Supplying a new texture outside the built Resources set needs a new inspection build.
* Use sun [pitch,yaw] in degrees for directional light sweeps. Use environment -1 for black reflected radiance, 1 for a neutral 18 percent field or 0 for production. This tests the reflection contribution, leaving actual bounce, shadow and probe-derived diffuse terms active. A neutral channel uses an achromatic fixed world key for shape separation.
* Use camera [eyeX,eyeY,eyeZ,targetX,targetY,targetZ,verticalFOV] in Unity world metres and degrees for a recentered perspective view. Leave camera empty to retain the registered or gameplay projection. Use a new comparison region for different framing. Capture clips and distance changes separately from matched input tests.
* The existing market tier walk submits paired 0,1,2,1,0 and automatic choices. Keep its restoration, glass, light and texture tests. The Coil driver retains actual movement, recoil and tactical views. Use the existing assembled neutral camera to verify every intended submesh, attached turret and magazine. Verify the four fixed mount patches and compare visually. A missing part or unsupported shader keeps that channel unverified.

## Read the outputs

Every diagnostic channel applies to ValleySurface, RidgeGlass and WalkerSurface. The transparent pass outputs an opaque debug sheet for individual values, so hidden contents must be evaluated separately using the driver’s pane-off and restored pairs. Apply the [static human rule](../README.md#standing-rule-for-static-humans). The overlay checks the renderer inventory, including inactive levels, against the retired figure materials before capturing each view. Keep independent actors and their materials untouched. Water and sky retain their normal response. Isolate only covered materials. Use coverage (white) and the corresponding production captures to confirm the region. This mask combines covered shader paths.

| Channel | Value before camera color management |
|---|---|
| final | Production composition with the selected intervention |
| base | Evaluated albedo or glass tint |
| geometry, normal | Interpolated mesh shading normal at fragment input and final surface normal, world vectors remapped to 0–1. Lens crown is already applied at the vertex stage |
| metal, rough | Final metallic and filtered roughness. Dielectric glazing uses zero metal |
| ao | Walker authored visibility times contact. Constant one where there is no independent AO input |
| direct | Direct and local illumination, including the sheet glint |
| indirect | Diffuse environment or sheet fill including its authored key fill |
| reflection | BRDF-weighted environment, separately from direct glints |
| transparency | One minus effective opacity before blending |
| emission | Self-light prior to aerial perspective |
| neutral | Fixed diffuse gray key independent of material |
| coverage | White wherever a covered shader writes the diagnostic fragment |

The tactical walker path has diffuse lighting only. Its absent channels use neutral constants. Postprocessing, depth, blending and JPEG encoding make these diagnostic frames unsuitable for recovering raw linear PBR coefficients. Check material bindings separately. The verifier checks the inventory, progression, repeated pose and local response ordering using the shared region tool. Review local delta magnitude, drift, highlights, temporal consistency, actual restoration and other consumers against the plate and historical failed controls. Passing the ordering check alone cannot establish adequate restoration or art acceptance.

For the canopy, compare guideOff with baseline, restored and final in both districts. Inspect reflection and emission independently. Compare the wrong plate binding with roof restoration. A missing response may indicate an unbound input or incorrect region. Confirm visible content, ribs and lower band without a high-frequency pattern. Re-run with a different float or binding on the same binary. Apply the selected intervention in source and repeat the complete independent review on an ordinary uninstrumented build.


## Controlled build comparison

Use benchmark.json and benchmark-regions.json for the two market orientations. For a one-time build with an embedded preset add `--embed "$I/benchmark.json"` to stage.py. To compare an edited source preset in the same disposable project, use `--refresh --embed "$I/benchmark.json"` after changing the preset. This checks the prior C# digest and rewrites only the inspection class. Keep editor and build times separate from play and wait times. Use the scheduled Editor launcher for the isolated project. Select the source constant only with `ATLAS_INSPECTION=embedded`. With no setting there is no inspection.

Replay with the same plan by absolute path. Keep the signed test binary fixed, switch the single parameter in the external plan, and run again. Use separate output directories and preserve all actual JSON inputs with their fingerprints. Compare the same altered value and restoration in a separately rebuilt constant trial. These paired trials demonstrate the cost of the input-binding loop. An unchanged source rebuild does not measure the cost of editing a constant. Neither method establishes the time to artistic acceptance. The constant path is only a control.

Each inspected view requires one `ATLASFIGURES` inventory with renderers present and zero retired bindings. The normal verifier checks this along with the captures, pose, regional changes and restoration. The paired market inventory can also be checked with `Crossing/Tools/python.sh --atlas "$I/check_workers.py" "$PROOF_OUT"`. Inspect the exposed counter and display fittings. Archive the old clothing controls with their original builds. Run `Crossing/Tools/python.sh --atlas "$I/test_inspection.py"` for staging and evidence tests independent of Unity. Do not compare benchmark timings under concurrent activity.

## Reusable assembly, surface and event harness

Use the existing offscreen proof fixture under the isolation wrapper. Run the following before compiling in a disposable checkout with the standard assembled proof driver. Replace P, B and OUT with absolute paths under the private temporary workspace. Keep the checked-in production project and signed installation untouched.

```sh
I="$PWD/Crossing/Tools/Atlas/inspection"
Crossing/Tools/python.sh --atlas "$I/harness.py" stage "$P" "$B/originals" --effects
# Perform the existing isolated build. Set these variables on the offscreen measure process.
export ATLAS_ASSEMBLY="$I/assemblies.json"
export ATLAS_EFFECTS="/absolute/path/to/selected/patrol.json"
export PROOF_FILTER=Wharf1,FerryTrip1,Harvest0,PatrolFX
export PROOF_OUT="$OUT"
# After the measured process exits, run the binding and observation checks.
Crossing/Tools/python.sh --atlas "$I/assembly_check.py" "$OUT" "$ATLAS_ASSEMBLY" --controls "$I/patrol-controls.json"
Crossing/Tools/python.sh --atlas "$I/harness.py" restore "$P" "$B/originals"
```

Compose once. The staging command first exercises the existing surface and optional event adapters against temporary source copies. It adds the assembly hooks at proof startup, frame submission and the existing image save boundary. Staging records original files and before/after digests. Restoration checks every changed file first and refuses to overwrite later edits. No runtime script is installed in normal project sources. After the first build, change the plan and use a fresh output directory on the same binary. The original `ATLAS_INSPECTION` and [effect presets](../effects/README.md) remain available. Verify effects separately and include the appropriate groups for the selected preset. Omit `--effects` for material or vessel-only builds and remove PatrolFX and associated cases.

The [example plan](assemblies.json) chooses active production kits inside actual gameplay groups. Each case identifies an existing driver `view`, a unique `asset` and `name` pair, and the `kit` hierarchy closest to the main camera center. Use `forced: -1` for natural selection or an available zero-based level for controlled tests. This historical plan uses levels 0 through 2. Nested groups clamp to their last available tier. `only` filters by renderer path substring. The Patrol has an instanced body outside the mount hierarchy. Its visible mount is covered by the tier and absence controls. Do not treat this as a whole Patrol mask. To test a single linked kit at the actor location, specify `standalone` with a Valley/Kits prefab key. This hides the anchor hierarchy and uses its first mesh material. A replacement omitting special glazing, attachments or contextual materials is a diagnostic only.

A saved `camera` contains seven numbers, Unity eye XYZ, target XYZ and vertical FOV degrees. Set `local: true` for kit-relative coordinates. Optional `shift` contains two normalized projection offsets in Unity image width units. For a centered camera, supply neither shift nor projection adjustments. To change a material provide `material`, `property` and either `value` or a Resources `texture` path. Make one causal change at a time. Keep a natural baseline and returned control. Registered images and ordinary coverage serve different purposes. Do not infer a correct pose or accurate registration from an accepted plan.

Each shot makes a synchronous URP submission and saves a PNG plus a matched hidden-assembly PNG. The end-camera callback and readback must occur in the same frame. Per-renderer witnesses observe that lens only. Inspect renderer activity, group memberships, bindings and contributed pixels together. A callback is insufficient to establish visible coverage. The hidden-assembly difference can include changed shadows and transparent receivers. The native CSV contains the existing profiler recorders' most recent counters, which may precede the synchronous repeat. Measure actual cost in ordinary, unchanged player groups. Do not infer per-shot GPU timing.

The motion log follows submitted proof frames of the current project orders, recording transforms and world bounds for active children. Verify submission inventory and frustum classification via [observations.py](observations.py). This does not cover skin deformation inside the bounds, submissions from other callees or every native display interval. Missing renders, empty controls, absent bindings or unverified motions cannot establish approval. Keep recovery diagnostics and independent visual review separate.

Schedule expensive readbacks after transient events have recovered. A live fixture reported no muzzle or chip particles after sixteen PNG captures just before firing. The extra readback time may have delayed the next player frame beyond their lifetime. Keep that failed trial, inspect the live receipt and recovery checks, and repeat with the readbacks outside the event. The Patrol preset uses the recovered state. Its close camera is a diagnostic derived from the measured mount position. Its play camera is the original order fixture at 7 m. Neither establishes registration to the plate or acceptance at normal army distance.

Compare the driver image with the natural control before interpreting the tier series. In the first Patrol run the instanced bodies were absent on synchronous re-renders, even though the mount rendered. A single submission also missed bodies on subsequent cameras in the same frame. Queue the production company batch immediately before every render request, including the mount-absent controls. Check its presence through the entire series. A changed lens leaves that batch's prior selection intact. Only the explicitly recorded LODGroup tiers are measured. The validator rejects captures where every observed mesh center lies outside the image, including the original narrow Patrol crop. Inspect edge clipping and missing supporting geometry separately. Run `Crossing/Tools/python.sh --atlas "$I/test_harness.py"` for the staging, restoration, coverage and crop controls.


The optional [Patrol controls](patrol-controls.json) compare two lower-body patches to the registered driver image in all four play cases and their hidden-mount controls. The initial missing-body run changed these by 23.88 and 30.77 RGB levels on average. The 10-level diagnostic limit allows compression noise and must be revalidated for new framing or lighting. Omit or replace the controls for other presets. Inspect the close camera separately.
