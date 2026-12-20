# One review record per master

For routine work link the existing command evidence. Supply only facts it lacks about the problem, protected properties, actual change, proof and remaining issues. Use this list for reference on the affected stages and in full for final independent review. Never transcribe receipts into a second report.

Attach this record to the [shared contract](production-contract.md) in private review evidence. For G0 through G6 record the stage, revision, reviewer, actual evidence and verdict. Use [verification](verification.md) to select dependencies and [correction](correction.md) for any formal rejection. Keep approved player images in their original size with their camera and run metadata. Never use screenshots as geometry.

## Inputs and review order

| Keep | Evidence for the reviewer |
|---|---|
| Identity | Faction and plate ID, original path, revision or SHA-256, approved selection, variants, explicit departures and inferred surfaces |
| Known good | Git revision, prefab and mesh IDs, game build, map code, start, seat, actor, angle, field of view, distance, resolution, light, tick, motion and detail setting |
| Expected shape | Three distinctive landmarks, openings, cutbacks, layer thickness, visible joins, court or hull datum, reference metres, attachment axes |
| Source | One editable master and hash, evaluated transforms, material and channel contract, preview and corrections, full and reduced levels |
| Transfer | Tool versions, intended changed paths, pre/post kit inventory, original GUIDs, native re-open proof, exact bounds, contacts, no duplicate renderer or collider |
| Player | Same-lens before and after, motion or real use, selection, opposing seat, obscured view, paused and resumed result, mirror or light controls |
| Cost | Native CPU, GPU coverage, calls, triangles, SetPass, memory and test conditions. Report missing counters explicitly |
| Outcome | For each applicable check give Pass, Hold or Unverified with a reason. Explain exclusions separately. Record first useful preview, first corrected player view, acceptance time, reviewer, remaining defect, recoverable source revision and next useful check |

## Silhouette and angle review

Before materials, mark the visible outer edges and voids on the original. For each critical junction, record the adjoining faces, break line or tangent, turn direction, overhang and thickness. Check both nearest and farthest outlines at a matching pose. Resolve mirrored reference orientation and camera elevation first. Compare perspective-correct projections or corresponding image landmarks. Do not infer precise real-world angles from a single illustration. Label hidden faces as unverified. A pass from one viewpoint cannot cancel a conflicting second view.

**CU-W01 is the negative control.** The historical rejected transfer preserves the shop floor and glass but still leaves ledges over straight posts. The reference shell changes curvature as it descends into the pier. Compare the original arch to the same side with a complete opening, eave and foot visible. Reject a displaced spring line or an added collar even if the lighting is convincing. Repeat the test using that asset's own joints on a vessel, walker, turret or prop. Preserve legitimate hard edges where the plate calls for them.

## Concrete regression cases

**CU-N03 Cutwater** uses the selected plate in `studio/factions/guide-r1/coast/CU/CU-N03.png` and the existing player gun. The split forefoot, downward-sloping cockpit, triangular recessed service opening with visible side glazing, deep intake, low rotating bearing and stern grille are distinct checks. At 11.5 × 4 metres, retain the waterline and the original weapon and wake sockets. Check full slew, recoil, the source of each flash, stationary and moving bow contact, stern foam, stop, reverse and paused contact loss. Request the same projected approach at 16 and 38 metres. Use both sides of the ship and a low angle. Set the final pose before reflecting and compare the published eye to the actual eye. A stale mirror test is not a glass failure.

**CU-W01 market** uses the original plate in `studio/factions/guide/CU/CU-W01.png`. Open the supplied crop as well. Check the two unequal rolls, substantial ivory pier, segmented cap over cobalt soffit, lit products, glass frontage, the loader silhouette, empty cab, fittings and visible shelving, threshold and flooring. Walk the sightline through the opening at eye height. Verify the whole approach between the jambs, through the door and past all child stands at every LOD. Compare both courtyard orientations, street reverse and command height. Check unchanged shared stand users and the nursery. Turn only the named panes off and back on. Repeat for the three real luminaires. Confirm actual counter lighting and equipment contacts. Apply the [decorative people exclusion](production-contract.md#decorative-people). The market needs no display crew. For independently playable units only, compare contacts when the fixture includes the unit and the observer can see it. A valid aisle or nonzero light count can coexist with a failed image.

**Generalize only the method.** Carry reference dimensions, fusing constraints and gates from the asset under review. The Cutwater envelope, market aperture and specific camera offsets above are not defaults for new assets. Mark any intentional game-scale exception explicitly.
