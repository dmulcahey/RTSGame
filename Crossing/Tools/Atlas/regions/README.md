# Measure a registered material region

Use the [pinned Atlas Python profile](../../dependencies/README.md#python) with Pillow and NumPy. Keep the original capture files and run separate manifests per camera, light and view. This complements the whole-frame surface controls and geometric masks. It cannot accept a material.

Apply the [static human rule](../README.md#standing-rule-for-static-humans). For original art and historical comparisons, put visible figure footprints in a top-level `static_humans` array of native polygons. This excludes them from all regions and silhouette totals for that registration. Keep the neighboring equipment in view. An empty region fails. A retired figure in a live assembly fails even if it appears only in an inactive tier.

```sh
D=Crossing/Tools/Atlas/regions
V="$(Crossing/Tools/python.sh --atlas --path)"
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

## Compare detail levels and isolate visible features

Use one camera, one light and one coverage per manifest. Run twice. Use `fixed` for controlled geometry and appearance diagnosis, then `gameplay` at real command-scale coverage. Register separate polygons on the native frames. Do not resize a near image to stand in for play. Validate render participation with the [Unity inspection tools](../inspection/README.md). Compare the original plate independently.

For the assembly harness, supply a configuration file like this and an unused output path. The example polygon demonstrates syntax. Trace the actual region on the intended camera first.

```json
{
  "asset": "FS-N02", "coverage": "gameplay", "levels": 3, "size": [1440,900],
  "regions": {
    "rake": {"kind":"support", "include":[[[710,410],[745,410],[745,435],[710,435]]], "noise_floor":4}
  },
  "alerts":[{"frame":"play-2","region":"rake","metric":"response_coverage","min":0.12}]
}
```

```sh
"$V" -B "$D/atlas_regions.py" features.json play-report.json --harness "$RUN/atlas-frames.jsonl"
```

The importer joins `close-auto` or `play-auto` and contiguous numbered levels starting at 0. Set `levels` to detect a missing final level. It rejects inconsistent cameras, duplicate cases, missing automatic samples, stale frame associations and mismatched dimensions. Automatic vs forced and adjacent pairs are compared. Omit regions only for whole-view diagnostics. `absent` is a matched removal image. The fraction of pixels changing by more than the declared 8-bit noise floor in any channel measures visible response including cast shadows, reflections and transparency. Inspect a receiver region separately from the attachment itself. No response can indicate occlusion or an invalid test. Isolate the actual emitter or material with off/on/restored captures and compare regional `luma_delta` and `luma_mae` before attributing light changes.

Manual manifests use the frame format above. Optionally set each frame's `silhouette` to a same-size grayscale or alpha mask from the renderer or comparator. Threshold is 128. Compare signed losses and gains, intersection over union, and `void_fraction` inside outlined openings, supports and attachment regions. Provide masks for every frame in that comparison. Do not infer the object silhouette from the absent control. Add a region `rgb_range` such as `[[121,0,0],[255,255,104]]` for a calibrated visible color proxy. Use an isolated color ID pass to measure actual material coverage. Check faction cues separately. Sequences report the largest adjacent discontinuity and its two frame IDs as well as temporal averages. Actual transition checks require consecutive aligned captures, including frames on both sides of the switch.

Alerts use `frame` or `pair` (two names from compare), region, dotted metric and min and/or max. Examples are `color_coverage`, `luma_span`, `detail.3.abs_p99`, `silhouette.lost_pixels`, `response.iou`. Calibrate each bound against that view's approved evidence and a known failure. Missing metrics block evaluation. Findings are review prompts. A successful command indicates a completed measurement only.
