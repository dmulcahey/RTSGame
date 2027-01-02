# From a plate to a shared asset

## Register the reference

Record the published edition, plate ID, approval or exception, full plate and detail, source revision, visible state and actual use. Inventory [every significant relationship](component-relationships.md), including supports, hidden connections and moving interfaces. Prioritize those that define the first read at each distance, then check the full inventory. Label uncertain depth, hidden construction and inferred dimensions. Use an approved alternate view if available. Never resolve uncertainty by quietly adopting a generated replacement.

Record projection, lens or field of view, eye and target, roll, resolution and crop. Align several separated landmarks across the near and far edges. If parallax prevents registration, keep the comparison qualitative and obtain a better camera before measuring image error. Preserve a separate ordinary play view.

## Reject the first wrong section

Trace outer contour, negative spaces and the inside return. Inspect a section across each change of curvature or plane. On CU-W01 compare both unequal openings through crown, shoulder, pier and underside. Follow the ivory skin into its support. A square post with a collar fails even if the outline aligns. Check the cobalt lining in depth, the route between the jambs and the reverse. For a hull check the prow, chine, glazing recess and waterline instead. Use neutral clay and raking light to expose pinching. Preserve rejected views.

## Protect the runtime representation

Keep linked parts editable in the master. Record units, transforms, attribute names, dimensions, channel meanings, readers, material slots, normals, tangent convention, sockets, rig, bounds, collision and LOD for each exported group. Before changing geometry, mapping or normals trace the actual importer, [vertex layout](../../../../Crossing/Tools/KitTransfer/Editor/RidgeVertexLayout.cs) and shader passes. Preserve corner normals, winding, pivots and every LOD. Under [native KitTransfer](../../../../Crossing/Tools/KitTransfer/TRANSFER.md#edit-one-master) rigid UV0 can encode rest coordinates or selectors. [Walker](../../../../Crossing/Assets/Walkers/Resources/WalkerPose.hlsl) UV0, UV1 and UV2 carry joint and tier, surface and detail respectively. [Cutwater](../../../../Crossing/Tools/KitTransfer/Blender/Channels.md#transfer-contract) packs measured edge distances and imports without tangents. Never substitute generic glTF/GLB, auto-unwrap or repack these data. Match tangents and bakes only where consumed. Compare evaluated export and independently reopened native streams against the editable master, including mirrored seams and moving extremes. Verify the live shader through moving LOD transitions.

Test handedness after all axis and mirror conversions. Compare the signed dot of each triangle cross product with the authored normals to a known outward-facing native mesh. Flag degenerate faces and inconsistent signs. In the Heavy pilot the Y/Z exchange preserved the exact buffers while reversing every face. Reverse index order once for a handedness flip, verify the reopened mesh and inspect with production backface culling. Keep a deliberately reversed triangle as a negative control. Never make an unintended inside-out shell double-sided to pass review.

Group opaque static pieces only when material, visibility, movement, culling and LOD agree. Preserve transparent sorting, articulation, destruction and selection boundaries. Compare draws, bounds and culling before accepting a merge. Check every reuse at the LOD transitions.

For costs that multiply, compare prior and candidate on the same representative crowd and camera path at matched fidelity. Trace affected contributors by natural LOD, batches per material and submesh, fallbacks, [shadow, reflection and motion submissions](../../../../Crossing/Assets/Client/RidgeMetalWalkers.cs), resident mip and mesh bytes, transparent coverage or layer occupancy as applicable. Inspect camera edges, transitions in motion and transient loading. Profile a separate repeat. Check actual [adaptive settings](../../../../Crossing/Assets/Client/RidgeWorkload.cs) and draw paths. A smaller reflection target or instrumentation that changes submissions invalidates a like-for-like comparison.

## Inspect the assembled view

For [landscape comparisons](../SKILL.md#create-the-landscape-first) compare complete alternatives in the production renderer before isolating causes. Start with the weakest command views. Inspect the whole map and both territories across fresh seeds, including starts, forest interiors, open approaches, shore, long transitions and held-out angles in motion. Include strategic and close views, neutral light and adverse weather. Reject visible grid structure, mirrored geography and quality confined to chosen locations. Label development views and missing coverage.

Have an independent reviewer judge the labelled development views. Compare different maps at similar scales and conditions. For attribution, replay the control on each new survey, fixing occupancy, audience, clock and camera. Check the actual subject and visible contribution with matched source on/off evidence or equivalent. A cliff cannot stand in for woodland. Trace losses through footprints, crown fitting, service access, authorized sight and ordinary framing.

Check each candidate in [fresh play](../../crossing-playtest/SKILL.md#choose-the-evidence). Before promoting geography, require the world owner and an independent gameplay reviewer to verify timely, affordable responses, useful water access and recovery across swapped starts and factions on fixed terrain. Keep unresolved fairness private. Record Dave’s landform decision separately. For the full independent review use ordinary HUD gameplay and motion in two passes with the existing record.

1. Give a fresh reviewer only the unedited gameplay and questions. Check prior exposure first. Withhold reference images and descriptions, scores, preferred treatments and other assessments. Include ordinary HUD play and motion through varied terrain, distances, weather, transitions and held-out views. Record first impressions before revealing references. Does this look photorealistic? Would it impress in a contemporary AAA strategy game? Does it feel naturally formed and inhabited? What looks artificial or repetitive? Does it invite exploration? Identify model impressions separately from human observations.
2. Reveal the private hillside road and wet patrol slope gameplay references, Boards 2 and 3, the published Atlas and stronger applicable references. Require at least that gameplay quality throughout ordinary play. Judge realism, richness, light, geology, vegetation and coherence against the boards at comparable scale. They set qualitative minimums with creative freedom over composition. Preserve Atlas designs. Broad adoption requires the applicable commissioned artistic and gameplay presentation approvals. Combat rollout needs its own approval.

For playable evidence use matched recorded cameras at the working waterfront and woodland. Include industrial and ground detail. Mark generated targets and their approval scope. Use real geography, scale, actors, routes and permitted sight. Show a held-out direction and motion with and without the HUD. Keep references, recordings and measurements private.

For a diagnostic comparison include adjacent materials, actual gameplay units, a light receiver, floor and a moving contact. Record camera, clock, pose, weather, exposure, visibility, seed and build. Restore a single isolated change under those same conditions. If vegetation, lighting, framing or simulation state changed unintentionally, repair the comparison. Capture normal use, reverse, close and command distance. Check shadows, depth and motion as well as color.

For a local repair compare the same pixel rectangle at unchanged resolution, framing, light and color transform. Confirm it in matched full Unity frames. A crop cannot establish composition, readability or cost.

For joined modules, terrain edges and landmarks cross a representative join on an ordinary legal Unity camera path, including an angle unused during authoring. Compare geometry, seams, material scale and mapping, light and sightlines against the editable source and native readback. After a shared master edit include an intended dependent instance and an unrelated control alongside affected consumers. An isolated pass can hide a broken join.

When vegetation geometry affects the decision, compare cards with selective volume. For that control match palette, seed, coverage, density, wind, visible terrain and camera paths at tactical and close range. Judge silhouette, shimmer in motion, shadows and unit readability. Reuse instances and controlled variation. At integration weigh visible gains against overdraw, pass costs, residency and valid GPU measurements where available under the [visual cost policy](../../crossing-playtest/SKILL.md#interpret-the-result).

### Trace a landscape defect

Trace [survey generation](../../../../Crossing/Assets/Core/RidgeLayout.cs) and [terrain layers](../../../../Crossing/Assets/Core/MatchTerrain.cs) through [parcels](../../../../Crossing/Assets/Valley/ValleyParcels.cs) into [scene assembly](../../../../Crossing/Assets/Valley/ValleyScene.cs) and [planting](../../../../Crossing/Assets/Valley/RidgePlanting.cs). For ground seams or missing materials start with the [composite tests](../../../../Crossing/Assets/Editor/ValleyCompositeTests.cs). Follow current callers and identify the failing assertion or view before changing the owner.

### Test the intended read

For new or identity-changing work define the ordinary tactical view, crowded comparison and any necessary motion sequence up front. Keep the normal HUD, faction colors and accessibility cues intact. Ask a fresh reader a neutral question before revealing the answer. Show only the candidate view or sequence. Allow “cannot tell” and ask which visible feature led to the answer.

- For units, compare plausible look-alikes in formation. Grade identity, faction, role and action only where the observer should know them.
- For architecture, distinguish traversable space, landmark and backdrop. [HighCity](../../../../Crossing/Tools/KitTransfer/Blender/HighCity.md) occupies fixed public hills regardless of deploying faction. Avoid implying ownership.
- For finishes, isolate the changed response on the real owner.

For a targeted material or silhouette diagnosis, pair the ordinary view with a separate matched diagnostic free of answer-revealing nameplates and debug labels.

Record confusion by distance and cue. Distinguish a model proxy, independent artist and observed player. Use a fresh model for early diagnosis when human review is unavailable. Investigate misses without treating a simulated response as a human result or a universal cutoff. Reuse valid evidence for unchanged cues.

Judge photographic realism separately from Atlas fidelity. Compare construction, material scale, highlights, lighting response and moving contact against a known-scale physical analogue or observations in comparable light. Use a registered player view and brief motion or lighting change. Identify direct evidence and inference. Synthetic images alone cannot verify physical plausibility. Preserve canon.

Record evidence and a separate Pass, Hold or Unverified for shape, construction, transfer, finish, light, motion and contact, readability, visibility and cost. State why any item is inapplicable. An unresolved defining cue holds the asset. Keep the last accepted source recoverable. Record time to first clay, first player view and independent acceptance separately.

### Check the moving assembly before a player build

Use [mechanical validation](mechanical-validation.md) for motion and [component comparisons](component-relationships.md) for measured sections. Preserve plausible materials, localized wear, gasket thickness, inner glass faces and received light behind glazing. Avoid baked highlights that should move with the view. Keep optics, tools, recoil and cargo in their operating poses. Never erase a failure with a different angle, timing, fog or LOD threshold. Resolve evidence setup issues separately.

- At authoring time compare the **exact** set of rigid link identifiers with the runtime contract at every LOD. A fixed socket with a limb index can disappear from both the fixed and moving audit even when all expected moving links exist. Count unclassified pieces and fail on any.
- Test extension, compression and the stop transition against the production transforms. Record minimum engagement, contact patches and swept clearances in world units. Separate designed bearing overlap at rest from new intersections during motion. Include the turret, recoil, magazine, attachments and terrain in their respective sweeps. Label sampled phases and test both sides or establish symmetry. A rest overlap can still expose a collision under load.
- For curved sections intersect evaluated faces at the same stations and heights on every LOD. Picking nearby vertices changes the test when tessellation changes. Keep physical thresholds constant.
- In the player verify the locked projection independently, then inspect live contacts and the whole composition. A projected marker checks camera math. It cannot establish where the modeled feature actually landed. Keep ordinary camera framing and idle motion in a separate capture. Restore each wrong-input control and compare decoded frames, accounting for animated surroundings.
