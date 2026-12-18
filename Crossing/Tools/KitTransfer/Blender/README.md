# Cutwater review

## Asset and scope

Use the reviewed CU-N03 plate from the coast issue. Local X is starboard, Y goes to the bow, Z is up and the still waterline is zero, in metres. Unity maps these to X, Z, Y. Keep Cutwater, CutwaterGlass and the pre-existing CutwaterGun distinct. The turret is deliberately absent from the isolated Blender plates. Compare the assembled boat in the game for actual bearing, wake, firing and recoil.

## Editable source

Use Cutwater.blend for future edits after acceptance. The Python construction file is for the initial transfer and retains provenance. Regenerating will discard adjustments made by hand. The three source levels and three canopy layers are separate collections. The master is never saved from an export session. Export from a local, trusted source only in Blender background mode.

* Model geometry inside the ±2 m half-beam and ±5.75 m half-length. Preserve the bearing support at (0, 2.37, 1.15).
* Each material is named P_AARRGGBB_description. RGB is the visible sRGB paint. The first byte reserves the existing emission and surface codes. Use 00 on the visor. The inspected Blender material is a lighting aid. Runtime reflection and smoothness come from the game shaders.
* Use the ridge_edges property on planar opaque panels. Each four-sided plate exports distances to its four edges in two pairs for the existing game shader. Portholes and glass intentionally have no implicit frame seams.
* Inspect the lamination at both angles and all relevant levels. Check real frame thickness and shading at the leading corner. Do not use a normal map or dark paint to stand in for an opening.

## Editor transfer

Use the existing Unity Editor version, an isolated clean authoring copy and the kit transfer dependencies. Bring in only the generated FBX as Assets/Editor/Cutwater.fbx. Never ship an Editor copy of the master. Verify preserved identities, extents, color conversion, native UV and normal channels and the complete existing marine assembly. Remove the temporary transfer input from the disposable copy after export. Reopen natively before integration.


The Blender file is the source. Export its saved geometry in a background process with automatic script execution disabled. Use the project's isolation runner for the operation.

```sh
/Applications/Blender.app/Contents/MacOS/Blender --background --factory-startup --disable-autoexec -t 8 "$PWD/Cutwater.blend" --python-exit-code 17 --python "$PWD/cutwater_export.py" -- "$DEST" --review
```

Use a fresh absolute directory in DEST. The diagnostic report gives nominal dimensions, material counts, the triangle counts for each level and an FBX digest. The FBX writer can include a new creation time on every run. Verify its current transfer digest and compare the decoded geometry from the native reopen.

Restrict the one-time authoring step to a throwaway project. After the editor script has compiled, import the FBX, run Crossing.Editor.RidgeCutwaterTransfer.Export, remove the temporary file and its meta from that copy, reopen with Crossing.Editor.RidgeCutwaterTransfer.Verify and compare the six native mesh hashes. Preserve every GUID. Only the two native triplets transfer into the client. A successful import still requires a mounted review at 16 and 38 metres and a threshold-level reflected view with the live camera.

Use [the Atlas comparator](Atlas.md) for assembled geometry review before transfer.
