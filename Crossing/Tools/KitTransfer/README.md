# Authoring shared Ridge kits

Use Blender for new geometry and substantial changes. The game loads native Unity assets from `Assets/Valley/Resources/Valley/Kits`. Preserve their asset IDs, material slots, sockets and LODs. No game build or opening scene runs the transfer.

For registered kits [export the Blender master and check its exact native changes](TRANSFER.md#transfer-a-registered-blender-master). Heavy and Cutwater use their [dedicated Blender writers](TRANSFER.md#offline-walkthrough). Work on private copies and reopen accepted candidates independently. [Trace indirect kit and material consumers](TRANSFER.md#find-indirect-uses) and review the actual assembled subject in play. Use the [scale and fit tools](../Scale.md) for supported proportional changes.

For live kits, use the [inventory procedure](TRANSFER.md#transfer-a-registered-blender-master) on the selected workspace’s `RidgeLod.json`. Look up each part by name with `catalogue.keys(part)`, including every part in a shared master. Edit only affected geometry. Preserve manual overrides and verify every declared level of each affected part.

## Check product inputs

The [reviewed inventory](products.json) binds each incorporated asset to a source version and its game bytes. Registered models use their existing Blender contracts for import hashes. The three diagnostic shader transforms are inspection inputs only. An ordinary package must match the original declared products. Source code and Unity settings also remain subject to workspace sealing and the reviewed import check.

Carry forward established rights for unchanged sources. Review new or changed inputs, changed terms, revocations and uncertain lineage against the exact version before admission. The [product checker](source_rights.py) uses the reviewed inventory on the owning checkout's `refs/heads/main`. Only while that inventory is absent on the exact pre-registry base can the existing reset review pin apply. The checkout and sealed copy must match the trusted inventory. Hold admission on a mismatch or missing authority. A local draft review cannot authorize a product. For CC0 the version after the asset URL is SHA-256 of the sorted distinct file SHA-256 strings in lowercase joined with LF and no trailing line break. Keep original inputs, review evidence, any restrictions and the calculation private. Never generate an authorization merely by hashing an unreviewed import.

An explicit empty `protected` table declares no restricted dependencies. For a protected product use an opaque review key, version and applicable license. Follow [external intake](../../../.agents/skills/crossing-atlas-mesh/SKILL.md#check-external-sources). Keep a separate owner-private decision in `~/Library/Developer/Crossing/Sources/Crossing/<key>.json` alongside the private Quixel store. It binds the listing UUID, version, reviewer, current decision and SHA-256 of both the exact original review and the product inventory. See [the synthetic example](test_source_rights.py) for fields. Change the current decision on suspension or revocation and preserve the historical record. Only a current independently verified entitlement may authorize embedded use. This never permits committing restricted data.

From the repository root run `Crossing/Tools/python.sh -B Crossing/Tools/KitTransfer/test_source_rights.py`. Check the complete sealed source, package and signed-copy receipts using the [release procedure](../../../.agents/skills/crossing-release/references/qualification.md). Keep the real rights review separate from the fixture result.

## In-progress designs

The [Custodian Worker](Blender/Masters/WorkerCU.blend) and [Far Shore Worker](Blender/Masters/WorkerFS.blend) carry separate [blue](Blender/Masters/CollectorCU.blend) and [brass](Blender/Masters/CollectorFS.blend) baskets. Edit each chassis in its own master. Keep the shared joint data and the basket’s `Load` attachment. Check both empty and loaded field workers and the stowed rider on the Ferry. The [Far Shore Scout](Blender/Masters/ScoutFanFS.blend) retains its own folding linkage.

The [Custodian Patrol](Blender/Masters/PatrolCU.blend) has a dedicated deck with the shared walker joints. Check its deployed shield and the stowed unit on the Ferry. The [Custodian Depot](Blender/Masters/DepotCanopyCU.blend) and [Far Shore Depot](Blender/Masters/DepotCanopyFS.blend) have separate loading halls. Preserve their respective delivery faces. The dock canopies remain separate.

Both HQs and Depots use the same [receiving plate](Blender/Masters/IntakeShoe.blend). Preserve a flat deck at the bounding box top on every level. The +Z edge faces the Worker. [RidgeBuildingWorks](../../Assets/Client/RidgeBuildingWorks.cs) fits both the visible plate and the parcel to the slab, entry step or lift tread. Check incoming bundles on the inner and outer lanes of both banks, the direct seat switch and a stopped frame before accepting a change.

For the field headquarters, edit the [Custodian arch](Blender/Masters/CommandArchCU.blend), [stacked galleries](Blender/Masters/CommandGalleryCU.blend), [portico and climbers](Blender/Masters/CommandPorticoCU.blend) and [Far Shore kiln](Blender/Masters/CommandKilnFS.blend). The Far Shore tower retains [the compact drum](Blender/Masters/CommandDrumFS.blend). Keep their measured bearings, galleries, service points and material bindings in the assembled view. Check both entrance lights from ground level and the command angle when changing the shared terrace planting.

For field watchtowers, edit the [Custodian support](Blender/Masters/WatchPierCU.blend) below the [crown](Blender/Masters/WatchCrownCU.blend), or the [Far Shore drum](Blender/Masters/CommandDrumFS.blend) below the [radiator and moving vanes](Blender/Masters/WatchCrownFS.blend). Check the assembled lift, drive and cooling cycle at every declared level. The compact towers still provide the original signal frames and the Far Shore drive. Keep the player’s bearing, access fittings, shoulder damage mark and sockets aligned with the scaled master.

These earlier generators remain available for recovery and design comparisons in an isolated authoring copy. The tower C# candidate differs from the current native model. Keep its output separate. Stage the building authors in `Assets/Valley` and the walker author in `Assets/Walkers`. Each uses the existing mesh builders in the same assembly. Keep the editor guards. Sizes are local to the authored model and the [field catalogue](../Scale.md) controls their placement in play.

| Design | Source and entry point | Detail levels |
|---|---|---|
| Both HQ shells | [RidgeBasesAuthor.Take](RidgeBasesAuthor.cs) with `CommandArchCU` or `CommandDrumFS` | 0–2 |
| Both watch towers | [RidgeTowersAuthor.Take](RidgeTowersAuthor.cs) with `WatchTowerCU_Base`, `WatchTowerCU_Turret`, `WatchTowerFS_Base` or `WatchTowerFS_Turret` | 0–2 |
| Both depot canopies | [RidgeDepotsAuthor.Take](RidgeDepotsAuthor.cs) with `DepotCanopyCU` or `DepotCanopyFS`. The two `DockCanopy` keys remain separate controls. | 0–1 |
| Custodian Patrol body | [RidgeWalkerGeometry.TakePatrol](RidgeWalkerGeometry.cs) shares the existing leg and joint code. The original `Take` still builds the ordinary chassis. | 0–2 |

The three building methods take a key followed by a detail level. Patrol takes just the level. The [optional tower glazing](RidgeTowerAssembly.cs) uses the existing public lift glass on the head and the smaller lift glass on a separate support. Stage it only with a hollow gallery. The current solid geometry has no opening for those panes. Keep the moving head independent of the shell.

## Quay broadleaf pairs

Keep the [Wood and Leaf masters](Blender/Masters) for each of QuayParasol and QuayUpright on the same root and scale. Check both wood levels against the paired foliage. The distant Leaf level must carry its own trunk. Inspect the exposed forks, motion and soil contact in the grove and at the quay during approach and retreat. [Transfer and reopen](TRANSFER.md#transfer-a-registered-blender-master) each changed master, then check the assembled tree in Unity.

## Conifer verification

The six fir and larch [Blender masters](Blender/Masters) own the foliage. Run `Crossing/Tools/python.sh --atlas Crossing/Tools/KitTransfer/conifers.py` from the repository root. It checks the original [18 archived levels](../../SourceAssets/Conifers), current master bindings, material slots, wind and packed needle UVs. Unchanged levels must retain the archived vertex and triangle prefixes. Use `--output` with a new private folder for checked native copies.

For a conifer rebuild, use [registered transfer and clean reopen](TRANSFER.md#transfer-a-registered-blender-master). Run [masters.py verify](Blender/Masters.md#edit-a-registered-master) on the final pairs. Each entry in [REBUILT](conifers.py) is `fingerprint(row)` of that tree’s exact `results` row from the verification proof. This binds the editable file to every level by name and native stream. Register a new fingerprint only with the corresponding verified change. Preserve the archive. Run `Crossing/Tools/check.sh targeted Tools/KitTransfer/test_transfer.py` and inspect foliage coverage, wind, shadows and level transitions in the assembled player before visual approval.

See the [rendering studies](../Atlas/studies/README.md) for the earlier shader variants. Validate against the current source before reusing a study. Technical transfer and sampled player views leave complete Atlas approval open.

## Before every mesh build

Follow the [standing Atlas rule](../Atlas/README.md#standing-rule-for-static-humans). Ignore static humans throughout authoring, baking, export and every LOD. Keep display figures, attached riders, bystanders, personal props and idle crew out of rigid kits. Preserve empty seats, moving cabins, work equipment, boarding clearances and gameplay sockets. Independent human units belong in their own future assets.

In Blender, omit the figure at source. Where a private reference must remain, set boolean `ridge_static_human` on its object, figure-only parent, mesh data or direct owning collection. Keep equipment outside those hierarchies. Use [mesh_policy.parts](../Atlas/mesh_policy.py) before evaluating or merging each level, as in [Cutwater](Blender/cutwater_export.py) and [Heavy](Blender/heavy_export.py). Do this in a disposable scene. Tagged figures stay out of previews and exports. A mixed figure material or mixed collection instance requires separation. Remove fused faces, shadows and baked figure marks in the editable source before transfer. A missing tag on arbitrary fused faces cannot be detected from their vertices alone.

Keep the existing native mesh and material checks. The shared rigid transfer also counts inactive and nested renderers, checks their mesh identities and rejects undeclared attachments. Reopen the result and inspect all detail levels. Run `Crossing/Tools/python.sh --atlas Crossing/Tools/check_figures.py` in the complete checkout before delivery to check archived resource identities and dependencies.

## Earlier authoring controls

Use the Unity revision in `ProjectSettings/ProjectVersion.txt`. For these recovery checks only, put `RidgeWalkerGeometry.cs` in `Assets/Walkers`, the other `*Geometry.cs` sources in `Assets/Valley`, and the required Editor scripts in `Assets/Editor` of a disposable authoring copy. Walker and Valley sources share the client assembly. Editor scripts compile separately. Refuse source collisions and compare hashes. For CU-W01, generate the [market profile streams](Blender/Market.md) and set `MARKET_SOURCE` before the market refresh, its clean verification or a fresh full export. The editable [Cutwater scene](Blender/Cutwater.blend) owns the current hull and glass. Use the [guarded adapter](TRANSFER.md) for current-master updates.

* For historical recovery only, `-executeMethod Crossing.Editor.RidgeKitTransfer.Export` writes all four fixed families together. Every body, combat, industrial and court destination must be empty, including prefabs, meshes and their metadata. The writer cannot append one key to an existing inventory.
* For an existing inventory or after recovery, use a fresh batch session with `-executeMethod Crossing.Editor.RidgeKitTransfer.Verify`. It reopens each prefab, checks materials, socket transforms, shadows, native mesh links, UV streams and bounds, and records one line per LOD.
* Review all levels from both sides at play distance, with motion, selection and the mirror enabled. Use the same camera path and native rendering counters before changing thresholds. Keep editor copies out of runtime Assets.

Sluice and Sifter reuse the original industrial collector kits as moving field units. Their working tools, transfer and cargo are driven by the current field report. The industrial yards no longer duplicate those machines. Court glazing has its own transparent material and layer. Articulation uses attachment transforms so a change to one instance cannot rotate another.


## Checking specialist kits

The runtime loads the native prefabs. Keep the geometry masters, socket tables and editor tools in this authoring folder. For the historical recovery check, use an isolated authoring copy with the body, combat, industrial, court, civic, kiln and landmark geometry sources and the Kit and Specialist transfer editor scripts. Run `Crossing.Editor.RidgeSpecialistTransfer.Verify` to reopen 81 specialist prefabs, including nine pairs of shells and glass. This check expects the original three levels. Verify their materials, transforms and native streams. `Export` requires empty destinations.

Use the catalogue and registered Blender transfer for current designs. Preserve existing GUIDs when revising a design. Use the standard marine verification separately for docks, ships and their equipment.

## Checking the travelling shop and cargo finishes

From a fresh copy of the current assets, run each of the following checks in its own editor process. The prefab keys and existing mesh identities are part of the checks.

* `Crossing.Editor.RidgeBogieTransfer.Verify` compares the steering assembly to the two original CampusShoe levels, including the kingpin, material and vertex streams. The fixed arm and turning track share a socket. Keep the original mesh for this check.
* `Crossing.Editor.RidgeCargoFinish.Verify` reverses the tray and alloy palette in memory and checks the original mesh digests, the load socket and all six renderer links. Inspect the same alloy at the collector, depot and works.

Both migrations have already run. The bogie export creates new assets only when those names are unused. The cargo export updates six known meshes in an isolated copy of the earlier release. It rejects partially converted or otherwise modified inputs. Keep edits to the current native masters separate from these one-time migrations.
