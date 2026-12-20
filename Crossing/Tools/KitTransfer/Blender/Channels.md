# Heavy and Cutwater vertex data

Edit the Blender master. Use normal texture unwraps, named materials and rigid parts. Keep the [figure exclusion](../README.md#before-every-mesh-build). Leave Unity UV slots, lightmap generation and the temporary FBX alone. A generated layer is private to the exporter.

## What the artist controls

* Both families read the evaluated mesh after modifiers. Texture layers on corners establish seams. Preserve their names and values in the master for baking. These shaders have no general texture UV input. A change to a bake-only coordinate without a seam can leave the native mesh identical. Check the bake separately. Never substitute the first UV map for the rigid link, paint, edge distances or rest position.
* On [Heavy](Heavy.md), keep the object’s three-part `link` and the material’s `finish` and `light`. The exporter computes the tier and wear. When using a lens, stencil, warning or cable treatment, supply a corner UV layer named **RidgeDetail**. The shader reads that material’s own coordinates. Other finishes ignore those coordinates. The Heavy optical crown computes its coordinates from position. A second texture layer stays independent.
* On [Cutwater](README.md), use the existing paint swatches and `ridge_edges` on measured panels. A band requires a marked opaque quad with every evaluated edge at least 0.025 m long. Recheck the shortest edge after geometry changes. Splitting a quad into triangles removes its band, so inspect the resulting panel count. Glazing keeps zero distances and zero emission. Turn a changed panel back into a continuous quad if its edge band must survive.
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

From the [prepared Crossing directory](../../../README.md#project-checks), run `Tools/check.sh targeted Tools/KitTransfer/Blender/test_vertex_channels.py` outside any reservation. The dispatcher schedules the real masters in background Blender. The fixture attaches a two-face witness, reorders points, creates a UV seam, tests treatment coordinates, triggers collisions and restores the originals. It writes no master.

For an existing qualified [private slot](../../Atlas/README.md#run-a-production-case), the following alternative starts at the root of the isolated tools copy.

```sh
R="${ATLAS_WRAPPER:-$PWD/benchmark/run-comparison.sh}"
"$R" --mesh "$ATLAS_SLOT" run "$PWD/Crossing/Tools/python.sh" --atlas \
  "$PWD/Crossing/Tools/KitTransfer/Blender/test_vertex_channels.py"
```

Use the [selected workspace’s catalogue](../TRANSFER.md#transfer-a-registered-blender-master) to list every level of each part. Heavy uses `HeavyCU` and `HeavyFS`. Cutwater uses `Cutwater` and `CutwaterGlass`. Each family currently has six meshes in total.

Use the [guarded family export and independent clean reopen](../TRANSFER.md#offline-walkthrough). Compare the native streams, bounds and digests for every declared level. Keep each Heavy binary with its swept bounds from the same checkout. Regenerate bounds with the owning exporter after rig changes. Verify the complete vertex and index buffers. For Cutwater check every current native digest against the sealed source before export. Reopen the whole marine assembly without the FBX and compare every resulting native digest with the export receipt.

On any failure hold the entire set. Preserve the failed exchange and any interrupted or modified warm project for diagnosis. [Recover](../TRANSFER.md#recover-a-fixture) from the previous complete meshes and metadata. Retry cold or use a new owned copy. Retire the original only after preserving evidence and verifying ownership. Never mix levels from two runs. Check all GUIDs, file IDs, shader passes, moving links, shadows, reflections, edge response and normal player builds after reopening. Compare native and player precision on the target platform. Player compression and stripping can differ from the editor. Keep technical transfer and Atlas approval separate.
