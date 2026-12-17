# The Crossing · terrain sources

The scene uses [Poly Haven](https://polyhaven.com/license) scans (CC0) in [Resources/Valley](Resources/Valley). Each surface uses the original `_Diffuse.jpg`, `_Rough.jpg` and `_nor_gl.jpg`. The thirteen source files were compared byte-for-byte with the local originals. Unity imports normal and roughness data in linear space and generates the environment’s specular mip chain.

| Source | File | Use |
| --- | --- | --- |
| [Rock Face 03](https://polyhaven.com/a/rock_face_03) | rock_face_03 | Cliff strata, submerged bed, clouds and mist |
| [Rocky Terrain 02](https://polyhaven.com/a/rocky_terrain_02) | rocky_terrain_02 | Soil and gravel |
| [Worn Asphalt](https://polyhaven.com/a/worn_asphalt) | worn_asphalt | Aprons, lanes and weathering |
| [Metal Plate 02](https://polyhaven.com/a/metal_plate_02) | metal_plate_02 | Bridge panels, structures and trim |
| [Rocky Ridge](https://polyhaven.com/a/rocky_ridge) | sky.hdr → HighRidge.hdr | HDR environment and sky |

The mesh construction, structures, lighting, materials and collapse motion are original to this project. The water uses a procedurally generated texture in `Editor/WaterDetail.cs` and a bank map derived from the actual shoreline. Spray, wave contact impulses and audio timing use the same Unity physics samples.
