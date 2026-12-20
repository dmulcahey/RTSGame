# April and Lintel · game rigs

Start with [Atlas mesh](../../../../../.agents/skills/crossing-atlas-mesh/SKILL.md) and the CU-Lead or FS-Lead lookup. Edit [April.blend](April.blend) for the terminal on the separately mounted carrier, or [Lintel.blend](Lintel.blend) for the walking machine. Both are independent game masters. No original production scene, external library or generation script is needed.

## Verify or export

From the checkout root use the [qualified tools](../../../dependencies/README.md). The host schedules each background Blender process independently. Choose a new output path for each attempt. Keep the output and receipts private.

```sh
work=$(mktemp -d /private/tmp/crossing-leads.XXXXXXXX)
host=Crossing/Tools/KitTransfer/Blender/Leads/leads.py
Crossing/Tools/python.sh --atlas -B "$host" April --out "$work/april"
Crossing/Tools/python.sh --atlas -B "$host" Lintel --out "$work/lintel" --exercise
```

An unchanged export must match the corresponding RFM1 game resource byte for byte. Read `verified.json` for source identities, linked data, samples and result. `--exercise` additionally checks evaluated transforms and every absolute fold, edits a **separate scratch copy**, reopens that copy and verifies the exact affected bytes. The game, original master and unrelated instances remain untouched.

For a real edit, use `--master /absolute/path/NAME.blend` with a trusted copy retaining the filename. State each intended change explicitly. For example, the Lintel exercise above produces the following test candidate.

```sh
Crossing/Tools/python.sh --atlas -B "$host" Lintel \
  --master "$work/lintel/trial/Lintel.blend" --out "$work/edited" \
  --allow 'paint=FS Gallery / Oxidised joints' \
  --allow 'pose=gaze/Lintel / central reduction' \
  --allow 'position[0]=gaze/Lintel / thread seat' \
  --allow 'position[5]=gaze/Lintel / vane 1'
```

Omit one declaration to check rejection. Never install that test candidate. A failed export has no verification receipt. Read the first mismatch and the relevant process log. If Blender retained a private browser path, use [portable.py](../portable.py) to make a clean, separately named copy in another folder. Keep the original filename for export. Correct the source or declared scope and use a fresh destination. Never change an expected result solely to clear a mismatch.

## Editing contract

- Use local metres and a unit object scale. Blender (x,y,z) maps to Unity (−x,z,−y) with reversed triangle winding. Keep the collection, ordered link names, mesh sharing, pivots and paint slots. For a shared mesh the first object in game order owns the change declaration. Its name is initially the mesh data name. Edit Mode affects all linked copies.
- `pose=OBJECT` edits one rigid pivot. April has one rest transform per link. The game applies swivel, tray travel and the seat fit. Lintel has 24 distance-driven samples on frames 1–24. Keep the location and quaternion keys on each frame. Preserve the sign masks that make adjacent rotations continuous while retaining original binary signs. The game owns planting, stride and the gameplay scale exception.
- `position[0]=OWNER` edits rest vertices. Lintel's four vanes have absolute Gather shapes 1–6. Use evaluation times 0–60 to inspect them. Each shape has a matching `Normal N` point vector attribute, declared as `normal[N]=OWNER`. Keep these editable unit vectors aligned with the reshaped surfaces. Blender's compressed viewport normals are only a preview. A pure translation preserves normals.
- `topology=OWNER` requires triangulated geometry, valid indices and the same material groups and shape keys. Declare changed positions and normals separately. Apply any required modifiers to the editable geometry before transfer. Preserve original material names. `paint=MATERIAL` reads the shared linear RGB node and Principled metallic, roughness and emission strength.
- The [game loader](../../../../Assets/Client/RidgeFilm.cs) handles each skin batch, rest channel, reduced command mesh, material overrides and animation. Recheck those results in a disposable player after an intentional change. Preserve the existing resource metadata. Match the full Atlas assembly at inspection and play distances, including motion and restoration. Technical verification leaves independent artistic acceptance open.

For recovery only, `--create` reconstructs a **new** source in scratch from the current game binary and verifies a separate reopen. Keep existing hand edits. From the [prepared Crossing directory](../../../../README.md#project-checks), run `Tools/check.sh targeted Tools/KitTransfer/Blender/Leads/test_leads.py` for the fast offline format, drift and sharing controls.
