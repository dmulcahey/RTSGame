# Evaluated geometry before rendering

[Atlas comparator](Atlas.md) runs [atlas_preflight.py](atlas_preflight.py) immediately after staging and before lighting, clay, or camera renders. Keep the original configuration, stage, model, code version, Blender version, pose, camera and `preflight.json` together. Source edits invalidate checks on their dependents. An unchanged projection cannot prove unchanged geometry.

Use the project’s isolated Blender slot. Establish expected values from the contract, approved reference, independent construction dimensions and/or verified previous revision **before** looking at candidate measurements. Author all points in the stage's world axes after unit conversion. Keep projected image measurements and inferred proportions separate. This example describes two adjoining 2 m cubes, centered at (0,0,0) and (2,0,0). Insert the object at the top level of a comparator configuration.

```json
{
  "preflight": {
    "stage": "G2",
    "inventory": true,
    "rules": [
      {"prefix":"Support","count":1,"materials":["Steel"],"link":[0,0,0],
       "bounds":[[-1,-1,-1],[1,1,1]],"tolerance":0.0001},
      {"prefix":"Journal","count":1,"materials":["Steel"],"link":[0,0,0]}
    ],
    "links": [[0,0,0]],
    "sockets": [
      {"name":"seat","a":"Support","b":"Journal","point":[1,0,0],"tolerance":0.001,"gap":0}
    ]
  }
}
```

- Rules match **all** objects starting with the prefix. Counts are exact when specified. Bounds are the aggregate evaluated AABB. Tolerance is Euclidean per minimum/maximum corner in scene units, default 0.00001. Material names are the exact used set per matching object. Check multi-material face assignments visually in the component mask as well.
- Supply `inventory` to reject unmatched meshes. With `links`, all present rigid identifiers must belong to the list and every expected identifier must occur. Set a per-rule `link` for each specific expected assignment so a missing identifier or swap cannot pass as an unrigged part. Unrigged pieces may omit the property. Heavy sign, pivot, phase and clearance checks also require [the mechanical sweep](Heavy.md).
- Sockets name exact mesh objects, not prefixes. The checker measures nearest actual surface points and normals on both objects from an independent world-space witness point, tests both distances to the witness, then tests pair distance against expected gap. Place witnesses on the join, use several stations for long seams. Use sections to verify orientation, penetration, internal seating and thickness. Point proximity cannot prove those.
- G1 permits open, unpainted blockouts. G2–G6 flag open boundaries and unassigned material slots. Explain a legitimate opening with a precise `preflight.exceptions` entry such as `{"object":"Plane","check":"boundary","count":4,"geometry_sha256":"<actual object digest>","reason":"Single-sided construction sheet, no visible reverse at this stage"}`. After inspection, copy the exact object digest from the original report. The gate rejects changed geometry, transforms that change world vertices, changed counts, missing findings, duplicate exceptions, blank reasons and unsupported check types. Recheck when dependencies or stage change. Never whitelist an entire asset. Fix topology, nonfinite inputs, transforms, missing parts, winding or failed physical contracts at source.
- A **Hold** blocks rendering. Explicit `diagnostic:true` can retain images of nonfatal failures for defect diagnosis only. Without a preflight contract, legacy comparison is diagnostic and stays Unverified or Hold. Empty, nonfinite, singular/reflected, missing, invalid-contract or Blender-invalid inputs always stop. A **Pass** requires no unresolved findings, an explicit stage from G1 through G6 and nonempty effective rules. A clean stage with no effective rules remains Unverified. A pass covers only configured checks. Record omitted mechanical, material, contact, visual and contextual requirements as Unverified separately.

## Evidence and limits

The audit uses Blender's dependency graph at the current frame, validates a disposable evaluated mesh, and never saves or repairs the artist’s data. It records actual world bounds, transforms, material bindings, rigid IDs, socket points, normals, counts, representative findings and elapsed seconds. Match render and viewport modifier settings. Validate alternate subdivision detail, hidden geometry, unmaterialized instances, simulation states, and shader displacement independently. Apply instancing through the stage adapter if it affects the tested shape.

Use the signed triangle-to-corner normal check from the Heavy exporter, plus oriented edge use and per-connected-shell signed volume. Exact coordinate welding for the topology audit accounts for native UV/material splits. Opposite uses of the same edge should cancel. Compare flagged facets under raking light, especially on bevels. An enabled bevel with nonpositive width or invalid segments and degenerate evaluated output with an active bevel are reported. A bevel can still be visually wrong even if valid.

Blender's BVH checks nonadjacent triangle overlaps within objects. An intersection lies inside a connected surface. An interface joins distinct islands packed into one draw. Both require inspection. A crossed face invalidates the claim that a piece lies entirely inside another shell. A containment screen tests enclosed meshes and disconnected closed shells by their nearest oriented surfaces. Exact coincident triangles and whole meshes are flagged. These are investigative screens. Coplanar overlaps, near coincidences, touching faces, concavity, split or open sheets, and intersections sharing vertices can be ambiguous. Inspect suspicious sections. Separate objects can also intentionally overlap. Verify their pairwise relationship and swept contact with the mechanical checks. Do not infer a blanket watertightness or no-collision guarantee.

## Deliberate controls

From the [prepared Crossing directory](../../../README.md#project-checks), run `Tools/check.sh targeted Tools/KitTransfer/Blender/test_atlas_preflight.py`. The dispatcher schedules background Blender and supplies a fresh private output directory.

For a named scratch destination, use the [isolated slot](Atlas.md#inputs) to launch background Blender with `--background --factory-startup --offline-mode --disable-autoexec --python-exit-code 17 --python /absolute/path/test_atlas_preflight.py -- /absolute/path/new-output-directory`. Use an existing parent and a fresh child. The script builds a disposable two-part assembly, changes one condition at a time, asserts the precise rejection codes, restores the baseline and checks a stage-specific opening including changed-count and changed-geometry controls. Inspect each report. For real assets also compare a known bad project revision and its corrected successor, holding unrelated inputs fixed.
