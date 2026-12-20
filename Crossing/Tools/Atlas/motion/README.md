# Animated render bounds and contact tests

Use the [pinned Atlas Python profile](../../dependencies/README.md#python) with NumPy. Keep the case and report private. All distances use metres in the selected rendering root before instance scaling. Collision and selection remain independent.

## Evaluate a sampled assembly

Run `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/motion/envelope.py SPEC.json NEW_REPORT.json`. A hold or unknown rendering bounds returns 1. Missing moving components or nonfinite coordinates invalidate the test. Use every relevant pose, including state transitions. Refine at contacts and include independently established analytical bounds to cover intervals between samples.

```json
{
  "asset": "fixture",
  "levels": {
    "LOD0": {
      "rest": {
        "floor": [[0,0,0],[2,0,0],[0,2,0]],
        "pad": [[0,0,0],[0,0,0.2]]
      },
      "moving": ["pad"],
      "frames": [
        {"frame": 1, "evaluated": {"pad": [[0,0,0],[0,0,0.2]]}},
        {"frame": 2, "matrices": {"pad": [[1,0,0,0.1],[0,1,0,0],[0,0,1,0],[0,0,0,1]]}}
      ],
      "relationships": [
        {"id":"floor-gap","type":"surface","a":"pad","b":"floor","faces":[[0,1,2]],"min":-0.00001}
      ],
      "available": [[0,0,0],[2,2,0.3]]
    }
  }
}
```

Use a level per representation. Each moving part supplies evaluated points or an affine 4×4 matrix acting on its rest points, in row order with translation in the last column. Omitted static parts retain their rest vertices. `available` gives the current render minimum and maximum. `analytical` adds a conservative motion minimum and maximum to the union. The report identifies failed levels and worst samples.

For Blender animation, replace rest and moving with `objects` mapping each logical part to its scene object name. Give a list of frames such as `[{"frame":1},{"frame":2}]`. Optionally name a moving `root` and a support `receiver` and provide a 4×4 `basis` conversion. Through the isolated wrapper invoke Blender in background mode with the disposable animated scene, automatic execution disabled, `--python-exit-code 17 --python .../blender_motion.py -- SPEC.json NEW_REPORT.json`. It reads evaluated mesh vertices after modifiers and armature deformation at each requested frame. Hidden or excluded geometry and topology-changing witnesses require explicit inspection. A Blender animation must reproduce runtime transforms before it can validate runtime motion.

- `surface` measures signed +Z distance from vertices of A to the uppermost selected triangles on B at the same XY. Set `minimum_hits` to the expected coverage. Negative distance means penetration. Use a different measurement for side contacts or undercuts.
- `clearance` measures min(A) minus max(B) along a specified unit `axis`. `engagement` measures overlap along that axis. Scope parts to the intended mating sections. Supply a lower limit `min`. Confirm lateral alignment separately. These projections cannot exclude arbitrary mesh intersections. Continue using the [geometry preflight](../../KitTransfer/Blender/Preflight.md).
- `attachment` measures separation of `vertex_a` and `vertex_b` with a `max` tolerance. Keep indices stable.
- For a planted interval set `planted` on each frame, e.g. `{"toe":["pad",0]}`, plus `to_support` transform to receiver coordinates. Blender derives the latter. Set level `require_drift` true and `max_drift` in metres. The peak measures consecutive samples of the same support ID. Omit it while airborne. Preserve the sequence to check aliasing, total drift and handovers independently.

## Heavy export

[Heavy export](../../KitTransfer/Blender/Heavy.md) writes one `.bin` and matching `.bounds.json` for every level declared for each faction in the [LOD catalogue](../../../Assets/Resources/RidgeLod.json). Check each level's motion class. The current three-level fixture yields six pairs across both factions and uses class 2 for the far rest pose.

For a diagnostic replay over frozen buffers use `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/motion/heavy_bounds.py BIN_DIR NEW_DIR --capture TRACE`. The adapter reuses the calibrated production probe's independent solution on evaluated rigid groups. For articulated levels it unions rest, synthetic and optional logged poses with analytical pad bounds. The pad proof assumes lateral and forward displacement plus 0.88 times absolute yaw in radians stays within 0.10 mesh metres under RidgeMotion. Recheck these assumptions after controller changes. Non-foot motion remains sampled.

The exporter retains the old culling minimum, adds 20 mm of margin to each measured requirement and rounds expansion outward to centimetres. Levels of a faction share the largest envelope. Unity checks the schema, body stream and three rig input hashes, extents and consistency across levels before issuing writes. On reopen verify the complete declared inventory of pairs and motion classes for both factions. Preserve input provenance for the motion trace and tool versions separately. Never use a passing bounds record as appearance approval.
