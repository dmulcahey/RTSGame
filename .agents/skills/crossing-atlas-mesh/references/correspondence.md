# Camera and geometry procedure

Use the [headless comparator](../../../../Crossing/Tools/KitTransfer/Blender/Atlas.md) through [scheduled Blender admission](../../../../Crossing/Tools/Scheduling.md). Keep source art, measurements, working scripts and comparison directories in private review storage. The tool builds a neutral review scene and has no production export step.

## 1. Extract the design

Pin the plate, selection, hash, full frame and native crop bounds. Trace the outside, actual holes and obscured regions separately. Mark reliable correspondences in original pixels before seeing a candidate. Record uncertainties, including the ground plane, hidden connections, apparent symmetry and any pose ambiguity. Record which landmarks are fit anchors, independent checks and critical checks. Do not move them to rescue a failing model.

For walkers include turret diameter versus body span, belly clearance, nose taper, stance, ankle and hip centers, toe contact and pad size. For an arcade follow the tower, paving seams, receding roof edges, inner and outer arch, spring line, glazing, support foot and unequal openings. Write down rival plans before choosing one. With clear panes distinguish an opening from a hole through the entire asset.

Before modeling, save an annotation layer in native pixel coordinates with a legend linked to component IDs. Trace internal silhouettes and negative spaces, primary axes, component boundaries, curvature changes, surface direction breaks, recesses, protrusions, attachments, load paths, structural supports, ground or water contacts, apparent thickness and material boundaries that indicate actual geometry. Distinguish paint changes. Draw a section through each disputed transition before editing. A verbal description alone cannot support detailed modeling.

For every defining component record numerator, consistent datum, denominator, units, projected view and confidence. Use dimensionless width / overall width, height / overall height, attachment distance from origin / overall length, opening area / panel area, clearance / overall height or visible bearing height / supported diameter. Keep projected measurements, inferred 3D relationships and confirmed physical dimensions distinct. Do not convert an apparent width to metres without an independent scale.

## 2. Register separate views

Maintain individual presets for Atlas correspondence, ordinary gameplay, closest supported inspection, orthographic construction (front, side and plan), reverse and other unrepresented views. Label inferred sides. For each save projection type, focal length, sensor dimensions and fit where applicable, FOV or orthographic span, world position, orientation including roll, projection shifts, crop origin and bounds, output resolution, pose, framing and units. Preserve the uncropped plate. Record any unknown original intrinsics as estimates.

Use vanishing points, repeated elements, known dimensions and contact planes alongside the cues below. Classify registration as high, medium or low and justify it with independent checks. When materially uncertain, bound plausible lens, distance, elevation, orientation and shift from those cues. Save alternative configurations and the same withheld errors in each. Rank discrepancies that persist across plausible projections first. Leave ambiguous dimensions open. Freeze the selected camera before comparing revisions. Changing it invalidates dependent image-space measurements. Rerender both candidates against the new registration and preserve the former series.

Use credible parallel edges, projected circles, symmetry and near and far contacts to seed position, orientation, lens, sensor and shift. Record resolution and confidence. A single ellipse does not uniquely recover lens and distance. Inspect the projected lines and withheld landmarks. A constrained fit with a large residual, contradictory vanishing directions or a bound hit remains uncertain. Never warp the art, mirror it or let a new camera hide a design change. Compare revisions under a locked camera. A separately labeled refit can test sensitivity. Keep the actual Unity eye, target, FOV, range and pose separately.

## 3. Compare cheap complete assemblies

Prefer linked components, curves, editable modifiers and parametric cross sections. Use the existing editable master and true socket transforms. For a new design use simple proxies dimensioned from the reference. Show every major volume before authoring bolts, dense bevels, UVs or wear. Use a simplified preview of an existing master only after checking missing parts. Check silhouette, sections, stance, clearances, reverse and plan. On a Heavy seat the weapon, magazine and collar before judging mass. Inspect full leg chains, piston ends and all four contacts. For the market compare the existing facade with the corrected order on a straight facade and a plausible return at common spacing. Keep the tower and paving visible. Do not infer an exact corner angle from a single crop.

Run [geometry preflight](construction.md) and applicable [mechanical checks](mechanical-validation.md) before full renders.

## 4. Measure and independently review

Produce the [component comparisons](component-relationships.md) alongside each whole-asset comparison. Inspect actual landmark locations on the evaluated result, including after a LOD or pose change.

Keep the original, clay, masks, overlay, silhouette difference, landmark offsets, reverse, plan, side and front views. Register the actual staged version of every landmark. Remove missing features from the evidence and flag the gap. Never borrow high-detail marks for an absent proxy. Exclude occluded and inferred areas and state the extent of exclusions. Report fit residuals separately from withheld checks. Rank the largest disagreements and trace them back to the master.

Provisional diagnostics only for reliable registration are silhouette intersection over union at least 95%, held-out median displacement at most 1.5% of the reference object diagonal, maximum critical displacement at most 3%, defining ratio error at most 3% and projected angle error at most 3 degrees. Recheck with known accepted examples and real rejections for the same class before treating these as useful tolerances. A positive synthetic control checks the calculation only. No score gives a verdict.

Give an independent reviewer the original, the candidate and the capture conditions. Withhold the author's preference and verdict until the reviewer has written the strongest contradiction and a separate Pass, Hold or Unverified for each defining relationship. Preserve that initial record alongside any later reconciliation. If the evidence is weak, find another approved view or keep the disputed dimension open. Stop surface work on rejected shapes.

## 5. Advance one scale at a time

Once primary forms pass, add returns, inset depth, overlaps, hinges and construction. Repeat under the locked pose before adding fine geometry, bakes or finishes. Inspect the shared source again at each level and in silhouette at its intended screen coverage. Preserve failed candidates, elapsed and hands-on time per change, count of revisions and Unity builds, and time to independent geometry acceptance. Leave that time open on a hold.

## 6. Transfer and use

Verify the sign of the final winding, bounds, GUIDs, links and sockets after native reopen. Check the complete matched Unity view, ordinary play, transitions, reflection, lighting, motion and contact under load. Recheck targeting, gameplay clearance, selection, visibility and native costs. Keep the last accepted asset until the replacement passes. Do not export a study whose leg positions, socket paths, bearings or building layout disagree with the live rig or map.

## What invalidates a comparison

Declare required part prefixes and minimum visible counts in the case before fitting. Inspect the image for actual visibility even when the counts agree. In the CU-N14 control, removing the turret and reel improved projected overlap because the assembly stood too tall. Reject missing volumes before reading a score. A mounting socket can survive after its mesh disappears. Restore the complete control and verify the decoded clay and projections before continuing. Keep projection failures and the original control even if a later study looks better.

On a repeated asset start by reusing the private case, replaying the first matched image and checking its source and pose. Spend the next render on the first disputed relationship. Hold forms whose ranking changes with a plausible re-registration. Keep concept studies out of the live kit while the camera or design remains uncertain.
