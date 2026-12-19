# Heavy and Cutwater vertex data

Edit the Blender master. Use normal texture unwraps, named materials and rigid parts. Keep the [figure exclusion](../README.md#before-every-mesh-build). Leave Unity UV slots, lightmap generation and the temporary FBX alone. A generated layer is private to the exporter.

## What the artist controls

* Both families read the evaluated mesh after modifiers. Texture layers on corners establish seams. Preserve their names and values in the master for baking. These shaders have no general texture UV input. A change to a bake-only coordinate without a seam can leave the native mesh identical. Check the bake separately. Never substitute the first UV map for the rigid link, paint, edge distances or rest position.
* On [Heavy](Heavy.md), keep the object’s three-part `link` and the material’s `finish` and `light`. The exporter computes the tier and wear. When using a lens, stencil, warning or cable treatment, supply a corner UV layer named **RidgeDetail**. The shader reads that material’s own coordinates. Other finishes ignore those coordinates. The Heavy optical crown computes its coordinates from position. A second texture layer stays independent.
* On [Cutwater](README.md), use the existing paint swatches and `ridge_edges` on measured panels. Distances come from the four evaluated sides in metres. Recheck them after topology changes. Splitting a quad into triangles removes its band, so inspect the resulting panel count. Glazing keeps zero distances and zero emission. Turn a changed panel back into a continuous quad if its edge band must survive.
* Resolve a reserved name by renaming the ordinary texture layer in the **source**. The writer reserves `joint`, `surface`, `detail`, `edges`, `rest`, `TEXCOORD0`–`TEXCOORD7` and the temporary FBX names `PlateNear` and `PlateFar`. It rejects invalid or missing required attributes. Avoid using `RidgeDetail` as a generic paint map.

## Transfer contract

Stage [RidgeVertexLayout.cs](../Editor/RidgeVertexLayout.cs) in the disposable `Assets/Editor` beside either transfer script. Its named fields set and verify the native attributes. The same descriptors check the actual input structs of WalkerPose, ValleySurface and RidgeGlass. The following values are for debugging. No artist needs to recreate a numbered slot.

| Family | Source domain and meaning | Native destination |
|---|---|---|
| Both | Evaluated point in object metres, split corner normal | POSITION and NORMAL, Float32 × 3 each |
| Heavy | Material linear albedo and alpha | COLOR, Float32 × 4 |
| Heavy | Object link, fore sign, side sign and collection tier | joint, TEXCOORD0, Float32 × 4 |
| Heavy | Material roughness, metal, stripe weight and emission | surface, TEXCOORD1, Float32 × 4 |
| Heavy | Corner wear, material treatment and two local treatment coordinates | detail, TEXCOORD2, Float32 × 4 |
| Cutwater | Face swatch converted to linear paint, code in alpha | COLOR, UNorm8 × 4 |
| Cutwater | Evaluated corner distances, paired layers on the temporary FBX | edges, TEXCOORD0, Float32 × 4 |

The native strides are 88 and 44 bytes, one submesh per asset. The editor reverses Heavy triangle winding after the Y–Z reflection. Cutwater uses the calibrated FBX transform and determinant. Compare the expanded triangle corners when point indices change. The two intermediate FBX layers are float pairs. Never swap them or generate a secondary lightmap unwrap. Unity UV1 and UV2 on these walkers already carry surface and detail data. A baked-lighting or texture-layout proposal needs a separately tested writer, importer and all matching shader passes together.

WalkerSurface derives the rest normal and height while posing the vertex. Its varying semantics are separate from mesh inputs. Similarly, ValleySurface passes its input edges on a different interpolator. The separate RidgePatina family uses TEXCOORD0 for rest xyz and classification. Its reducer remaps the same values through the retained source points. Keep that family out of this transfer.

## Checks and recovery

From the root of the isolated tools copy, with the existing [private slot](../../Atlas/README.md#run-a-production-case), run the real masters in memory. The fixture attaches a two-face witness, reorders points, creates a UV seam, tests treatment coordinates, triggers collisions and restores the originals. It writes no master.

```sh
R="${ATLAS_WRAPPER:-$PWD/benchmark/run-comparison.sh}"
"$R" --mesh "$ATLAS_SLOT" run "$PWD/Crossing/Tools/python.sh" --atlas \
  "$PWD/Crossing/Tools/KitTransfer/Blender/test_vertex_channels.py"
```

Use the existing family export and independent reopen. Keep all six Heavy streams and swept bounds from the same checkout. Verification reads them again and compares the complete native vertex and index buffers. If a rig input changed, regenerate the bounds with the owning exporter. For Cutwater retain the reviewed preimage guard, remove the temporary FBX and its metadata before the second session, and compare all six native digests with the export and the approved candidate. Reopen the whole marine assembly.

On any failure hold the entire set. Preserve the failed exchange for diagnosis, discard the disposable authoring copy and retry from the previous complete meshes and metadata. Never mix levels from two runs. Check all GUIDs, file IDs, shader passes, moving links, shadows, reflections, edge response and normal player builds after reopening. Compare native and player precision on the target platform. Player compression and stripping can differ from the editor. Keep technical transfer and Atlas approval separate.
