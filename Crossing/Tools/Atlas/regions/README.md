# Measure a registered material region

Use the existing benchmark Python environment, Pillow and NumPy. Keep the original capture files and run separate manifests per camera, light and view. This complements the whole-frame surface controls and geometric masks. It cannot accept a material.

```sh
D=Crossing/Tools/Atlas/regions
V=benchmark/.venv/bin/python
"$V" -B "$D/test_regions.py"
"$V" -B "$D/atlas_regions.py" inspection.json report.json
```

Supply an unused output path. Paths in the manifest are relative to the manifest directory. Example for three native 640 × 360 RGB frames follows.

```json
{
  "camera": "frozen-camera-v1",
  "size": [640,360],
  "registration": "Same crop and pose, inner pane between ribs. Verify against saved camera and visible markers.",
  "regions": {
    "glass": {"include": [[[100,60],[155,60],[155,92],[100,92]]], "exclude": [[[120,60],[124,60],[124,92],[120,92]]], "shifts": [[8,0],[0,8]]},
    "receiver": {"include": [[[200,60],[240,60],[240,88],[200,88]]]}
  },
  "frames": {
    "a": {"image": "a.png", "camera": "frozen-camera-v1"},
    "b": {"image": "b.png", "camera": "frozen-camera-v1"},
    "c": {"image": "c.png", "camera": "frozen-camera-v1"}
  },
  "compare": [["a","b"],["a","c"]],
  "sequences": [{"frames":["a","b","c"],"alignment":"same surfaces and time step, no edits, poses frozen"}]
}
```

For a changed-input and restored-input trial omit sequences. Use sequences solely for equal-time samples of an unchanged setup, with independently verified alignment. The tool rejects mismatched camera identities, dimensions and empty regions. Camera identity is caller-supplied. Check projection, geometry, lighting and registration independently. Include polygons are unioned before exclusions, using integer pixel centers from top left and inclusive outlines. Preserve original color encoding. Alpha is ignored. Use a separate exported opacity channel to investigate transparency.

- Inspect individual decoded RGB medians, median max-minus-min channel range, fraction hitting 0 or 255 on any channel, and Rec.709 weighted display luma spread. Inspect explicit grayscale diagnostic outputs for roughness, lighting or opacity. An endpoint can be intended saturation. Rendered color cannot reconstruct physical material properties.
- Detail is the signed luma residual against the mean of four axial samples at one or three native pixels. Only complete five-point samples inside the mask contribute. Check RMS and the 99th percentile magnitude together. A few bright flecks can dominate the tail. Missing detail keys mean insufficient area. Compare like encoding, footprint and resolution. Preserve the plate at native size.
- Optional shifts measure luma correlation between overlapping region pixels at declared nonnegative integer offsets. Choose a suspected repeat period and adjacent periods as controls. Constant regions and fewer than three pairs yield null. Structural repetition and a moving light can mimic defects.
- Pairwise comparisons give RGB mean absolute difference, 95th percentile absolute channel difference and changed-pixel fraction. Include an adjacent receiver and restore the original material. Preserve wrong bindings separately from visibility controls. Test channel masks, clipping and depth with the appropriate isolated captures, including the reverse. Calibrate against failure and ordinary restoration noise per material.
- A sequence reports first absolute and second RMS temporal differences per frame interval, in 8-bit RGB codes. Shimmer increases second differences. Moving objects, reflections, exposure changes and compression also affect the result. Do not infer shimmer from stills.

## Registration

Use `atlas_registration.edge_distances(quads, tolerance)` on native or evaluated panel strips using paired edge-distance attributes. Supply separate bottom-left, bottom-right, top-right and top-left corners in each quad. Each corner carries XYZ in metres and left, bottom, right and top edge distances in metres. Specify tolerance in metres from known export precision. Compare all four physical edge lengths against increments of both paired channels, count reset corners against independently surveyed panel counts, and inject a known scale or offset error. Reject stale or displaced origins separately. Equal increments alone cannot exclude constant offsets. This test is specific to metre-distance mappings. For other projections verify the equivalent rest-space anchors and sampled physical footprint. Recheck masks and bindings after geometry or LOD changes. Compare actual rendered motion, transitions and shared consumers before approval.
