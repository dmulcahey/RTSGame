# Define the finish before authoring

Attach one record per reusable material to the [shared asset contract](../../crossing-atlas-mesh/references/production-contract.md). Keep changing values in their owning material, shader or import settings. Resolve references for the run and save the observed values with their source revision. Use machine-readable entries for automated checks. Explain every inapplicable field.

| Record | Required detail |
|---|---|
| Identity | Stable ID, revision, family, faction use, approved plate region, design owner, shared parent, approval scope and evidence |
| Physical construction | Substrate, layers, coating and thickness, joints, exposed edges, relief source and amplitude |
| Light response | Base color and color space, metallic response, roughness or smoothness and conversion, reflectance, transparency or transmission and thickness dependency, emission and any receiver lighting |
| Wear | Cause, direction, affected layer, protected areas, masks, expected appearance at inspection and gameplay scales |
| Mapping | Physical texture scale in both axes, UV or local frame, registration landmarks, channel and importer contracts, macro, medium and micro dimensions |
| Integration | Shader, pipeline, passes, variants, rendering path, material slots, instance overrides, all shared consumers and LODs |
| Diagnosis | Which defining cues depend on geometry, material, illumination, reflection and environmental context, plus the cheapest comparison separating plausible causes |

## Reuse the existing library

The reviewed `RidgeGlass.mat` query found 24 consumers. This is a historical example. [Trace current bindings](../SKILL.md#find-the-owner-and-scope) for each changed resource.

Index **approved** entries by physical family and faction use, pointing to the shared resource and its exact acceptance record. Keep candidates and rejections visibly separate. Use painted metal, glazed ceramic, oxidized metal, machined metal, glass, rubber, stone, concrete, fabric, wood, soil and water as starting search categories. Add a family only when existing resources or URP Lit cannot reproduce the response efficiently. Record the limitation, compatibility check and cost. Preserve approved bases. Derive controlled variants through parameters, masks, material variants or instance data. Never make a material clone per actor to vary a shared finish.

These lookup entries identify project implementations to inspect. Their presence establishes no approval. Paths below start at [Crossing/Assets](../../../../Crossing/Assets).

| Family and use | Shared source and intended scope | Protect and test |
|---|---|---|
| Painted metal and glazed ceramic · CU-N14 | Walkers/WalkerFactory.cs HeavyPaint → Walkers/Resources/WalkerSurface.hlsl | Continuous ivory, restrained primer at rubbed corners, clean broad faces, enclosed cobalt slot |
| Oxidized metal, machined metal and rubber · FS-N12 | Same walker reader, finish selectors, local wear and pad masks | Dark layered armor, warm articulated sleeves, legible pad contact and lens under shadow |
| Bronze and winding · FS-N12 | Client/RidgeRoles.cs pooled RidgeWorks derivatives → ValleySurface.shader, _BronzeFinish 1 and 2 | Distinguish ring from winding. Keep industrial reel and other factions unchanged as load changes |
| Rolled ivory · CU-W01 | Valley/ValleyScene.cs shared shell and apron → ValleySurface.shader, _CourtFinish | Pale panel relief, localized runoff, dark ribs and trim, other RidgeWorks consumers |
| Laminated glass · CU-W01 | Valley/Resources/Valley/RidgeGlassCourt.mat and RidgeGlass.shader with court overrides | Interior visibility, rib depth, restrained cobalt reflection, lift and other glass consumers |
| Stone, soil and paving · shared terrain | ValleyScene texture setup → ValleySurface.shader | Verify channel meanings, physical scale, natural transitions and foliage coverage. Check actual route edges after gameplay adaptation |
| Water · shared river | Valley/Resources/Valley/ValleyRiver.shader | Reflections, shore contact and moving wake interaction. Test events with effects |

For a new consumer compare its reference at both distances with the library evidence, inspect its actual bindings and record whether it inherits the same physical response. Repeat on a second compatible asset before generalizing a workflow. Track consumers before modifying a master.
