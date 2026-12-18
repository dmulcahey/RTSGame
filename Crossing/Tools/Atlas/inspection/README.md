# Atlas Unity inspection overlay

Use in an isolated, offscreen proof copy only. The existing player already renders the real production resources with URP, exposure, shadows, district lights, probes, command and registered inspection cameras. Its built-in debug modes cannot separate all contributions in the custom fragment shaders. This overlay inserts display taps into those specific production expressions and reuses the driver's own submission and readback. No new runtime settings, permanent shader keywords or player UI. Use the separate clean player for acceptance and cost measurements.

## Stage once

Use a disposable Crossing project under /private/tmp after the project's assembled proof overlay (Market SHOPSTAMP and the Coil ordinary camera). The stage script requires exact source anchors. If another proof project has a different driver, keep the same AtlasInspection.Run call signature and pass the settled production camera, a tick-preserving step, render submission, paint, and screenshot delegate. Record the reference pose, active levels, materials and simulation state separately. Record actual camera matrices for asymmetric or cropped views.

From the repository root, with P pointing at that copy and a fresh parent directory for AtlasInspection backups, run

```sh
I="$PWD/Crossing/Tools/Atlas/inspection"
python3 -B "$I/stage.py" "$P"
```

Check the four diffs against the originals saved alongside staged.json under the disposable parent. Use the existing isolated build path once. Never stage the changes back to production. Keep the uninstrumented build, its logs and published plate. The signed installation is out of scope.

## Replay without recompiling

Through the existing isolation wrapper set the following for the offscreen QA process. The preset path must be absolute. Choose a new output directory each time. Keep one owner and let all editors close before launching the player.

| Preset | PROOF_FILTER | Supported views |
|---|---|---|
| market.json | Market | ward0_0-plate, ward1_1-plate or any captured named market photo |
| heavy.json | Coil0,Coil1 | charge0-ordinary, charge1-ordinary |

```sh
export ATLAS_INSPECTION="$I/market.json"
export PROOF_FILTER=Market
# Launch the same isolated QA binary with PROOF_OUT pointing to a fresh directory.
benchmark/.venv/bin/python -B "$I/verify.py" "$PROOF_OUT" "$ATLAS_INSPECTION" "$I/market-regions.json" > "$PROOF_OUT/local.json"
```

Switch to heavy.json and heavy-regions.json for the mounted assemblies. A case is one JSON object in cases. Each view starts with name baseline and channel final. The hook takes four frame submissions per case. Use distinct alphanumeric or hyphenated names. Copy the plan and alter only one field family per case.

* Supply material by exact unique loaded name, property by shader ID string and value for an existing float, or texture for a replacement Texture2D path relative to Resources without extension. The live shared material changes across all its consumers during that case. Supplying a new texture outside the built Resources set needs a new inspection build.
* Use sun [pitch,yaw] in degrees for directional light sweeps. Use environment -1 for black reflected radiance, 1 for a neutral 18 percent field or 0 for production. This tests the reflection contribution, leaving actual bounce, shadow and probe-derived diffuse terms active. A neutral channel uses an achromatic fixed world key for shape separation.
* Use camera [eyeX,eyeY,eyeZ,targetX,targetY,targetZ,verticalFOV] in Unity world metres and degrees for a recentered perspective view. Leave camera empty to retain the registered or gameplay projection. Use a new comparison region for different framing. Capture clips and distance changes separately from matched input tests.
* The existing market tier walk submits paired 0,1,2,1,0 and automatic choices. Keep its restoration, glass, light and texture tests. The Coil driver retains actual movement, recoil and tactical views. Use the existing assembled neutral camera to verify every intended submesh, attached turret and magazine. Verify the four fixed mount patches and compare visually. A missing part or unsupported shader keeps that channel unverified.

## Read the outputs

Every diagnostic channel applies to ValleySurface, RidgeGlass and WalkerSurface. The transparent pass outputs an opaque debug sheet for individual values, so hidden contents must be evaluated separately using the driver’s pane-off and restored pairs. Harbor and Freight workers normally use URP Lit. For neutral and coverage the overlay routes all of their skinned slots through the diagnostic ValleySurface material, restores the original slot arrays in finally and prints ATLASWORKERS. The other channels leave their URP Lit appearance intact. Water and sky retain their normal response. Isolate only covered materials. Use coverage (white) and the corresponding production captures to confirm the region. This is a combined path mask, not an object ID.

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

Use benchmark.json and benchmark-regions.json for the two market orientations. For a one-time build with an embedded preset add `--embed "$I/benchmark.json"` to stage.py. To compare an edited source preset in the same disposable project, use `--refresh --embed "$I/benchmark.json"` after changing the preset. This checks the prior C# digest and rewrites only the inspection class. Keep editor and build times separate from play and wait times. Build under the shared lock. Select the source constant only with `ATLAS_INSPECTION=embedded`. With no setting there is no inspection.

Replay with the same plan by absolute path. Keep the signed test binary fixed, switch the single parameter in the external plan, and run again. Use separate output directories and preserve all actual JSON inputs with their fingerprints. Compare the same altered value and restoration in a separately rebuilt constant trial. These paired trials demonstrate the cost of the input-binding loop. An unchanged source rebuild does not measure the cost of editing a constant. Neither method establishes the time to artistic acceptance. The constant path is only a control.

For each market neutral shot check ATLASWORKERS names and count, inspect every visible worker against the final restoration, and check representative jacket patches for loss and recovery of chroma. Isolate unsupported paths rather than accepting a partial neutral frame. Do not compare benchmark timings under concurrent activity.

Run `benchmark/.venv/bin/python -B "$I/check_workers.py" "$PROOF_OUT"` on the paired 1440 × 900 market inspections. Three preselected patches test the pier, customer and display worker. Inspect the occluded seller manually. The control with a color worker in a gray scene must fail. Run `benchmark/.venv/bin/python -B "$I/test_inspection.py"` for staging and evidence tests independent of Unity.
