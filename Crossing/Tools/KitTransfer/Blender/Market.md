# CU-W01 · Market arcade

**CU-W01 remains rejected.** From the private project root, open the published plate at `studio/factions/guide/CU/CU-W01.png`. Compare the supplied crop `design/review/ridge-foundry/reference/atlas-shop.png` with the rejected detail `design/review/ridge-foundry/reference/game-shop.png`. Keep the earlier study and camera in `design/review/atlas-pilots/complete/market` as historical controls.

Use the [mesh workflow](../../../../.agents/skills/crossing-atlas-mesh/SKILL.md) and [camera comparison](Atlas.md) before transferring a revision. The cropped plate leaves the exact floor plan, back wall, side elevation and dimensions uncertain. Review the assembly as well as the near detail.

Edit [CourtArcade.blend](Masters/CourtArcade.blend) and [CourtArcadeGlass.blend](Masters/CourtArcadeGlass.blend). Use [registered master transfer](../TRANSFER.md#transfer-a-registered-blender-master), then check both layers, level changes, the nested stands and the hanging fitting at both sites. Require independent [matched review](../../../../.agents/skills/crossing-atlas-mesh/references/review.md#silhouette-and-angle-review) against the original and the supplied crop.

## Geometry

Use Unity metres. The CourtArcade origin coincides with the Counter socket. Positive Z points toward the road. Positive X points toward the loader. The [registered masters](kit_scene.py) map Unity positions to Blender (X,Z,Y) and reverse face order. For example, the Unity node at (−2.4,3.28,2.27) sits at (−2.4,2.27,3.28) in Blender. Leave the existing local transforms intact. Register the whole court before fitting the camera. RidgeWorkyards and its runtime partners control placement, shelves, loading equipment and handover.

The two unequal openings cut a continuous surface. Keep their pier, returns, lip and soffit on common station lines. Follow the changing curvature of the roof down into the pier. Reject the straight posts with ledges seen in the failed transfer. The overhead window is a real framed aperture. The cobalt insert has a recessed opaque lining. Pressure bars follow the actual canopy and UV0 measures distance in metres to each physical frame, across tessellation boundaries. The four values give opposing horizontal and vertical distances in the order left, bottom, right, top. Clear panes have transparent white vertex colour and cobalt has linear bytes (6,32,159,255). Keep the pendant names and diffuser signal compatible with RidgeMarketLighting. Check the 1.53 m service aisle from the front to the rear and inspect the side display against both planted lots.

## Native transfer

**Historical reproduction only.** The profile in [market.py](market.py) and the refresh writer below target earlier archived inputs. They reject changes to the current market. Never reset their guards to force a current transfer. Use the Blender sources above for new work.

From the repository root, prepare the streams in an empty temporary directory and preserve the environment for both editor processes.

```sh
export MARKET_SOURCE="$(mktemp -d)"
Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/Blender/market.py "$MARKET_SOURCE"
```

Use the [isolated kit transfer](../README.md) procedure. With the matching runtime and kit scripts staged, run `Crossing.Editor.RidgeCourtRefresh.Export` in batch, quit, then run `Crossing.Editor.RidgeCourtRefresh.Verify` in a fresh batch process. Compare both logs and the serialized asset manifest. Keep the binary streams outside Assets. Record the SHA-256 of approved inputs before updating any pinned prior version. The native writer refuses mixed or unknown inputs. A fully current kit should verify without rewriting files.

The allowed transfer set comprises the three CourtArcade meshes, the three CourtArcadeGlass meshes and their two existing prefabs. Retain all meta files and local object IDs. Check every renderer, material, socket, UV stream and the LOD parameters. Both prefabs use the shell's size and local reference point. Nearby levels sample different sets of stations, so independent switches can expose a strip of daylight at the lip. In a new empty kit generation, save the shell before the glazing.

Finish by checking the native player in both districts. Include the full lift, service arch, paired delivery doors, illuminated counter, blue vault, side return and rear wall. Inspect close views, ordinary play, each LOD boundary, wet and dry lighting and the unfavourable reverse angle. Technical transfer does not grant visual acceptance.
