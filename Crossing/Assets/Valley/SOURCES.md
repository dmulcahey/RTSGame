# The Crossing · terrain sources

The scene uses [Poly Haven](https://polyhaven.com/license) scans (CC0) in [Resources/Valley](Resources/Valley). Each surface uses the original `_Diffuse.jpg`, `_Rough.jpg` and `_nor_gl.jpg`. The thirteen source files were compared byte-for-byte with the local originals. Unity imports normal and roughness data in linear space and generates the environment’s specular mip chain.

| Source | File | Use |
| --- | --- | --- |
| [Rock Face 03](https://polyhaven.com/a/rock_face_03) | rock_face_03 | Cliff strata, submerged bed, clouds and mist |
| [Rocky Terrain 02](https://polyhaven.com/a/rocky_terrain_02) | rocky_terrain_02 | Soil and gravel |
| [Worn Asphalt](https://polyhaven.com/a/worn_asphalt) | worn_asphalt | Aprons, lanes and weathering |
| [Metal Plate 02](https://polyhaven.com/a/metal_plate_02) | metal_plate_02 | Bridge panels, structures and trim |
| [Rocky Ridge](https://polyhaven.com/a/rocky_ridge) | sky.hdr → HighRidge.hdr | HDR environment and sky |

The scene assembly, lighting and collapse motion are original to this project. The native environment geometry and materials incorporate the sources listed here. The water uses a procedurally generated texture in `Editor/WaterDetail.cs` and a bank map derived from the actual shoreline. Spray, wave contact impulses and audio timing use the same Unity physics samples.

### Bank height maps

The bank also uses the 2K grayscale `_Displacement.jpg` from each of these [Poly Haven CC0](https://polyhaven.com/license) scans. Use the provider's repeat in world metres for the native grain. The normalized height separates material layers and drives surface relief. The public survey owns ground elevation, walking and line of sight.

| Scan | Creator | Physical repeat | Height source SHA-256 |
| --- | --- | --- | --- |
| [Rock Face 03](https://polyhaven.com/a/rock_face_03) | Dario Barresi (photography), Rico Cilliers (processing) | 2.7 × 2.7 m | `5d24ec5a7f4f7333bcf9c158f63d0059d9a3ba234eeff7570a5f6cf2f4522cd5` |
| [Rocky Terrain 02](https://polyhaven.com/a/rocky_terrain_02) | Amal Kumar | 90 × 90 m | `84a544dad4d12da56962297dbc7c64813c918ca4942cc8b71b5a18799e454c24` |
| [Worn Asphalt](https://polyhaven.com/a/worn_asphalt) | Amal Kumar | 2 × 2 m | `6051d3ca6a2ed587074651536b0b50fac9974c16aa89b273f2656a19426a38e1` |

Unity imports these three maps as linear single-channel red (R8) with trilinear, repeating mips. Diffuse input is sRGB. GL normals and roughness are linear. Keep all channels registered at the same scale and orientation. Check the decoded mip samples in `ValleyResidencyTests` and compare the same camera through a material override and reset.

### Native woodland and water margins

The editable `QuayTier` and `QuayParasol` trees adapt [Island Tree 01](https://polyhaven.com/a/island_tree_01) and [Island Tree 03](https://polyhaven.com/a/island_tree_03), respectively. Rob Tuytel scanned and processed the trees and Rico Cilliers handled cleanup and processing under [Poly Haven CC0](https://polyhaven.com/license). Each reduced trunk follows its own scan. Branch and leaf clusters use the measured crown, with vertex pigments derived from diffuse, occlusion and roughness maps. Both share the native Grove atlas and retain separate wood and foliage levels. The source buffers and files matched the provider's sizes and MD5 values.

The editable `RootCluster` and `FallenTrunk` kits derive from Jenelle van Heerden and Rico Cilliers’ [Root Cluster 01](https://polyhaven.com/a/root_cluster_01) and [Dead Tree Trunk 02](https://polyhaven.com/a/dead_tree_trunk_02) under [Poly Haven CC0](https://polyhaven.com/license). Both projected levels use reduced scan geometry with the photographed colour, cavity and roughness baked into linear vertex paint. The rigid bark channel adds shared grain, relief and wet ground response. The original meshes and individual source maps are unnecessary at runtime.

Rico Cilliers’ [Grass Medium 02](https://polyhaven.com/a/grass_medium_02) from Poly Haven ([CC0](https://polyhaven.com/license)) provides five clump profiles, blade lengths, bends, widths and the green and dry pigments for the procedural sward.

The editable `CommonReed` kit derives its three projected levels from [Common Reed Clump v1 by tevy.dev](https://tevy.dev/models/common-reed) under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). Its stems, folded blades and flowering heads follow measured source arcs. Native vertex paint incorporates the source colour atlas, normal variation and vertex shading. The packed wind weight keeps buried roots still. The game uses the shared Valley vegetation material and needs no external mesh or texture decoder.

The fractured ledges use measurements from Dario Barresi’s [Rock Face 01](https://polyhaven.com/a/rock_face_01) and Dario Barresi and Rico Cilliers’ [Rock Face 02](https://polyhaven.com/a/rock_face_02) under [Poly Haven CC0](https://polyhaven.com/license). The bank generator fits sections of the 7.108 m and 4.870 m scans to the local grade and waterline. Each section carries the source relief, pigment, occlusion, roughness and normal response. Projected rock grain supplies fine detail. The editable `RockFace02` master preserves the second scan’s surface and measured texture coordinates at three levels. The buried return closes the unobserved back. Rigid native geometry carries the sampled pigment and normals. The original UVs stay in Blender.

The woodland and its clearings use [Ground 024](https://ambientcg.com/view?id=Ground024) from ambientCG ([CC0](https://docs.ambientcg.com/license/)). The 2K BankLoam pair uses a 2.4 m repeat inferred from the sticks and leaf fragments. The provider lists no physical dimensions. Worked ground uses eye-candy.xyz’s [Stony Dirt Path](https://polyhaven.com/a/stony_dirt_path) from Poly Haven ([CC0](https://polyhaven.com/license)). Its 2K BankTrackBed pair repeats at 2.170 m. Both pairs follow BankLitter’s colour, height and response packing. The OpenGL normal centring shifts in X, Y order are +4, 0 for Ground 024 and 0, +1 for Stony Dirt Path. Neither relief map alters surveyed geometry.

### Ridge Quays trees

The Quays branch sheets use the 1K CC0 texture maps from [Island Tree 02](https://polyhaven.com/a/island_tree_02) and [Pine Tree 01](https://polyhaven.com/a/pine_tree_01). The [Poly Haven license](https://polyhaven.com/license) covers the downloaded assets. No model, web preview or generator package is needed at runtime.

* The left half of `Grove.png` uses the island tree leaf pigments and veins on a locally authored, staggered branch with nine lateral shoots, side twigs and individually curled blades. Their profiles provide the cutout. The matching `Grove_nor_gl.png` tile transforms the scanned relief onto each blade with a folded midrib. The right half keeps the original pine diffuse, mask and rotated normal map. Both shoots remain rooted at the bottom centre of their tile.
* `pine_tree_01_bark_diff_1k.jpg` and `pine_tree_01_bark_nor_gl_1k.jpg` are unmodified maps on the curved tree limbs.
* The source files matched the eight published file sizes and MD5 values. Unity preserves mip coverage at a 0.45 cutoff on the two branch tiles.

The editable `QuayUprightWood` root flare uses measurements from Rob Tuytel’s [Tree Stump 01](https://polyhaven.com/a/tree_stump_01) ([Poly Haven CC0](https://polyhaven.com/license)). Both levels share the measured trunk profile. The near level carries five exposed buttresses. The original scan is unnecessary at runtime.

The 2K [Fern 02](https://polyhaven.com/a/fern_02) and [Fir Tree 01](https://polyhaven.com/a/fir_tree_01) assets are by Rico Cilliers and Rob Tuytel. Both use the [Poly Haven CC0 terms](https://polyhaven.com/license). Fern 02 also supplied measured frond geometry for the editable NurseryGreen master. Fir, FirWide and LarchWide use original local branching and a sheet derived from the photographed twigs.

* The left half of each 4096 × 2048 Understory texture holds Fern 02 and the right half holds Fir Tree 01 twigs. The unrotated diffuse RGB and corresponding alpha red channels form `Understory.png`. The two GL normal maps form `Understory_nor_gl.png`. The source channels are rounded from 16 to eight bits without a colour transform.
* The main fir shoot at texel (988, 461) in the right tile, measured from its lower left, uses a locally authored leader with ten uneven lateral stems, secondary buds and fine needles spiralling around each shoot. The bake derives pigment from the photographed fir palette, cooler wax on turning surfaces and opacity from the tapered profiles. The normals follow both individual needles and each side shoot’s curve. The other twig islands and fern half retain their original channels.
* Sources matched provider sizes and MD5 values before processing. The diffuse texture uses sRGB and preserves 0.45 cutout coverage in its mips. Normals are linear. The native leaf roles use separate UV islands, leaving the guard strips out of the visible sheets.

The woodland litter layer uses Rob Tuytel’s [Forest Leaves 02](https://polyhaven.com/a/forest_leaves_02) from Poly Haven ([CC0](https://polyhaven.com/license)). The two 2K maps share a 3.001 m repeat. `BankLitter` carries sRGB diffuse colour with linear relative height in alpha. `BankLitterResponse` packs occlusion, OpenGL normal Y, roughness and OpenGL normal X in linear RGBA order. The blend follows public ground and woodland history and does not displace the playable surface.

The service approach uses Rob Tuytel’s [Brown Mud Rocks 01](https://polyhaven.com/a/brown_mud_rocks_01) from Poly Haven ([CC0](https://polyhaven.com/license)). The two 1K maps repeat at 1.300 m. BankBallast and BankBallastResponse follow the same channel order as the woodland maps. The surveyed access and live track history remain independent of these surface details.

Center each response map’s two OpenGL normal channels before packing. Add the nearest integer to 127.5 minus the channel mean in byte space, then clamp to 0–255. In X, Y order the shifts are −1, −2 for Forest Leaves and +8, +8 for Brown Mud Rocks. Keep the original orientation, diffuse colour, height, occlusion and roughness.

The Ridge skyline and water share the unmodified 2K [Wasteland Clouds PureSky](https://polyhaven.com/a/wasteland_clouds_puresky) panorama under the same Poly Haven CC0 terms. The original file is 4,614,016 bytes. Its verified SHA-256 is `c9be5b722797528f2deae5969d6af061e75fca912675bcb11d467de5eea427c6`. The rescue sky and the existing steel environment retain Rocky Ridge.

## Ridge market and quay workers

The [archived Harbor and Freight civilian rigs](../../SourceAssets/DeferredFigures/README.md), their three distance levels and four regional wardrobe maps remain outside `Assets`. They derive from the MakeHuman community’s CC0 assets. The base mesh, targets, weights and game rig come from [MPFB](https://github.com/makehumancommunity/mpfb2/tree/232321450cb8f1090efb30dd70465c6749dc94d6). The clothing, eyes and hair use [system assets](https://files.makehumancommunity.org/asset_packs/makehuman_system_assets/makehuman_system_assets_cc0.zip) including casualsuit05, bob01, casualsuit01, short01 and eyebrow009. Skin maps derive from the [CC0 skin collection](https://files.makehumancommunity.org/asset_packs/skins02/skins02_cc0.zip).

[MarketRow](Resources/Valley/Assemblies/MarketRow.prefab) is an editable Unity prefab with 14 linked instances sourced from [Kits](Resources/Valley/Kits). Its origin sits at the central threshold. Local +Z faces the water. Pair a bay shell with its matching pane when moving it. The stands can move independently. Gameplay and lights stay with the site. Keep the cab empty and omit decorative figures. Preserve independent playable actors and passenger behavior.
