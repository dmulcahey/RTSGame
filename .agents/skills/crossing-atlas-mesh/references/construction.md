# Editable construction and preflight

Use after [reference decomposition](correspondence.md). Start with visually compatible approved masters and modular kits. Choose the cheapest technique that directly controls the defining shape. Record the source and reason for any custom work.

| Form | Preferred method and control |
|---|---|
| Continuous curved shell | Loft controlled cross sections or subdivide supporting topology. Inspect curvature across stations in raking light. |
| Mechanical housing | Extrude a profile, inset openings, size bevels from the narrowest land. |
| Swept structure | Sweep an authored profile along a curve, controlling roll, taper and end transitions. |
| Architectural roof | Use sections, shared boundary curves and continuous returns into the supports. |
| Recessed opening | Build the inset, wall thickness, internal return and visible back or void. A painted shadow cannot supply depth. |
| Repeated mechanical part | Link one editable component and instance it with explicit transforms. |
| Articulated mechanism | Separate rigid assemblies at real pivots with mechanical limits. |
| Flexible part | Use curves, deformation rigs or skinning. Test slack and extension. |
| Organic volume | Sculpt or subdivide, then retopologize as needed for deformation and silhouette. |
| Fine relief | Use geometry for visible profile or parallax, otherwise choose baked normals or height by projected size and cost. |

Keep one authoritative editable Blender master per design. Start new work and substantial edits there. Tag removable components and keep manual lower-detail overrides. Preserve motion partitions and verify the complete declared tier range. Identify generated output and historical construction scripts separately. Prefer Blender modifiers, curves, linked components, shape controls, Geometry Nodes or a maintainable offline authoring procedure. Never regenerate over later hand edits. Runtime code must not reconstruct repeated authored models.

Expose meaningful parameters with units, ranges and dependent features. Include width, height, depth, section dimensions, curvature radii, taper, thickness, edge treatment, openings, relative positions, attachment offsets, joint angles, travel, overlap and clearance as applicable. Derive both sides of a join and its reduction levels from the same stations. Vary a major dimension on a scratch copy, check propagation through dependent geometry and sockets, restore it and check the original. Avoid rebuilding unrelated components.

## First reviewable assembly

Establish [motion envelopes](mechanical-validation.md) first. Assemble in the reference pose. Inventory everything affecting silhouette, mass, negative space, mechanics, occlusion, support and balance. Proxies must preserve actual dimensions, position, orientation and socket hierarchy. Include optics, recoil hardware, tools, cargo and supports. Review the complete assembly even when correcting a single part. Primitives are useful during blockout. Replace unrelated primitive approximations with appropriate construction topology before accepting detailed geometry. Hold production textures, extensive detail, final bevels, fasteners and production LODs until independent primary approval.

## Before full rendering

Run the [Blender checks](../../../../Crossing/Tools/KitTransfer/Blender/Atlas.md) on evaluated geometry in its actual pose. Use the case’s `required_parts` and `preflight` settings. The comparator invokes [atlas_preflight.py](../../../../Crossing/Tools/KitTransfer/Blender/atlas_preflight.py) before the render. Read `preflight.json`, including any exceptions, even if the process exits successfully. Compare against the prior [contract](production-contract.md). Supplement uncovered checks with targeted measurements in the authoring tool and record their source. Record check coverage per component and level. Missing coverage stays Unverified. Stop on an unexplained defect.

1. Validate finite coordinates, transforms, orientation, determinant, unit scale and expected bounds. Account explicitly for mirror and axis changes. Check missing, unassigned, duplicated and unintentionally hidden parts and coincident geometry against the planned inventory.
2. Check topology, indices, degenerate triangles, winding, outward faces and corner normal consistency. Find unintended open boundaries, nonmanifold edges, self-intersections and hidden internal duplicate faces or solids. Inspect intersecting triangle pairs to distinguish deliberate joins from intrusions. Evaluate bevels for pinching, crossed faces, collapsed lips and normal flips.
3. Check exact material assignments and valid shader channels, link identifiers, socket axes and attachment positions against independent expected values. A valid socket alone cannot establish that its attachment exists. Trace shader inputs and movement or breakage through all consumers.
4. Record each intentional exception with object, stage, scope, rationale and evidence. Allow an intentionally open study surface during blockout. Recheck final enclosure, internal returns, culling and thickness at detail and transfer. Avoid blanket exclusions.
5. Compare [actual relationships](component-relationships.md) and moving clearance. Repeat on changed levels and their neighbors. Preserve holes, sections, shoulders, folds and silhouette breaks through reduction. Verify both factions still read distinctly in clay.
