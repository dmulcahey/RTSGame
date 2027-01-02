# Resizing a Ridge design

[Return to the player guide](../README.md) · [Editable catalogue](../Rules/RidgeScale.json) · [Core resolver](../Assets/Core/RidgeScaleSnapshot.cs) · [Resize command](scale.py)

The game and the Atlas measurement generator read one catalogue. Each key has an immutable reference size and an editable field size in millimetres. The order is **width, depth, height** in the model's own frame. Unity Y is vertical. A clockwise bearing rotates the footprint in tenths of a degree. Field dimensions can include an operating envelope such as a folding ramp. They describe a design in use, so a roof or grip may sit inside the stated limits.

## Preview and apply

Use the [project uv environment](dependencies/README.md#python). Run examples from the repository root in a disposable source copy. The generated files and their source belong in the same change.

Run from the project root in an isolated checkout with the [project Python environment](dependencies/README.md) and the project .NET SDK. List one or more keys, or omit them to see all active designs. Revision 1 migrated 41 faction roles and 39 supporting assemblies. Resize takes metres and rounds once to the nearest millimetre. A factor multiplies the current field size. Add `--apply` to write the reviewed changes. Numeric previews and imports use the same [compiled adapter](Scale/Program.cs) and Core resolver. The adapter builds incrementally under `Crossing/Builds/Tools/Scale`.

```sh
Crossing/Tools/python.sh Crossing/Tools/scale.py list CU-Tower FS-Tower
Crossing/Tools/python.sh Crossing/Tools/scale.py resize CU-Tower --height 16.25
Crossing/Tools/python.sh Crossing/Tools/scale.py resize CU-Scout FS-Scout --by 1.03
Crossing/Tools/python.sh Crossing/Tools/scale.py resize CU-Tower --height 16.25 --apply
```

Add `--json` to an edit to inspect the proposed physical and presentation revisions, changed keys and shared readers. Reuse its `sourceRevision` with `--revision HASH --apply` to reject an edit if another change landed after the preview.

A tower, HQ, depot or dock uses the same foundation on both sides. Changing one width or depth updates the paired foundation in the same edit. Each side keeps its own height unless requested. The preview prints every changed key. A whole-library proportional test uses `resize --all --by 1.01`.

For a batch, keep a copy of the original CSV outside the repository, edit a duplicate and import it. The header is `key,width_mm,depth_mm,height_mm`. Partial lists are valid. Duplicate keys, incompatible shared foundations, missing axes and nonpositive dimensions fail before writing.

```sh
work=$(mktemp -d)
Crossing/Tools/python.sh Crossing/Tools/scale.py list > "$work/original.csv"
cp "$work/original.csv" "$work/edited.csv"
# Edit edited.csv, then preview and apply it.
Crossing/Tools/python.sh Crossing/Tools/scale.py import "$work/edited.csv"
Crossing/Tools/python.sh Crossing/Tools/scale.py import "$work/edited.csv" --apply
# On an isolated experiment, restore the starting dimensions after review.
Crossing/Tools/python.sh Crossing/Tools/scale.py import "$work/original.csv" --apply
```

## Fit inputs and game authority

A design size describes the whole operating assembly. The supported component keys are `CU-Base/gun`, `FS-Base/gun`, `CU-Tower/gun`, `FS-Tower/gun` and `Lift-public/entrance`. Use an explicit axis when the source value is null. Null delegates that axis to the existing fit. Equipment width is across the bore, depth follows it and height is vertical before the CU roll. The entrance has width and clear height only.

```sh
Crossing/Tools/python.sh Crossing/Tools/scale.py resize CU-Base/gun --width 1.95 --json
Crossing/Tools/python.sh Crossing/Tools/scale.py resize CU-Tower/gun --socket-y -0.010 --json
Crossing/Tools/python.sh Crossing/Tools/scale.py resize Lift-public/entrance --width 1.26 --json
Crossing/Tools/python.sh Crossing/Tools/scale.py check --json
Crossing/Tools/python.sh Crossing/Tools/scale.py atlas > "$work/measurements.json"
```

For either tower gun, `--socket-y` moves the elevation joint relative to the normal fit. Enter signed metres in the **original tower frame**. The example lowers the joint by 10 local millimetres. The installed displacement follows the tower’s height ratio on every resize. A value of zero restores the fitted station. The same request can include a gun width, depth or height. A joint outside the tower support fails preview. Inspect the affected tower from the side, including the bearing, muzzle and recoil. The legal firing origin stays fixed.

Preview reports the previous and next local offsets in millimetres. Use the returned `sourceRevision` with `--revision` when applying. An offset adds `socketY` to that component in the catalogue. The Atlas export also reports the resolved `elevationMetres` above the finished plate. That value comes from the [player’s mounting calculation](../Assets/Client/RidgeBatteryDatum.cs) and is never persisted as another input.

The Atlas export contains resolved design and reference millimetres, local half extents, scale ratios, each design’s sweep and the role’s shared sweep, wall and service values in that order. A component entry describes its independent fit inputs. Verify fitted sockets, signed muzzle, actual geometry and motion with the production client.

The shared public entrance feeds district and service cars, the loft and market lifts and the field installation in a tower or HQ. Public cars keep their outer envelope. The field fit also uses the shaft stop. Cabin dimensions, the entry opening and the stop are independent inputs. East cars use their own datum. Direct placements of the PublicLift mesh as an observation room or booth bypass the entrance fit. Check those controls separately when changing the underlying mesh.

Every mobile role uses the maximum swept radius across both factions for shared traffic. A changed width or depth may affect another faction’s routing, service or boarding even when its mesh is unchanged. Preserve the role-specific exceptions for leads, convoys and ships. Keep the exact physical contact test separate from a conservative sweep.

For coastal maps, `RidgeScaleSnapshot.Marine` derives one turning clearance from the largest ship on either side. The original 9.5 m radius and 19.002 m spacing remain the minimum. A larger sweep moves the sailing boundary, launch positions and landing berth out by the excess radius and adds twice that excess to pair spacing. Landing and gangway checks also use the resolved beam and length. Check loaded transfers and both docks when resizing either fleet. A recording made with the former fixed clearance on an affected profile must be restaged from its inputs. Unchanged profiles retain their physical identity.

For a fixture, retain the original snapshot and create a sibling from it.

```csharp
var original = RidgeScale.Default;
var candidate = original.With(new RidgeScaleEdit("CU-Heavy", width: 1700));
var reduced = candidate.WithProfile(RidgeCapacity.Resolve(mobile: 101));
var rules = reduced.Profile.Settings();
```

Install the snapshot on an isolated survey before deployment. Recreate a physical candidate from compatible starting inputs at a stopped boundary. Keep the parent match unchanged and discard the sibling to roll back. Client fits attach through `RidgeScalePresentation.Attach(snapshot)`. A component edit changes the presentation revision. Use the physical path for geometry affecting legal fire, clearance, docking or selection authority.

## Generated files and recovery

Edit field dimensions in [RidgeScale.json](../Rules/RidgeScale.json). The catalogue schema protects native dimensions, catalogue order, key and faction mapping. Keep artist pivots and native meshes in their existing owners. The generator in [scale.py](scale.py) validates the schema and writes these projections.

| Source inputs | Generated reader | Recheck |
|---|---|---|
| Design frames, field dimensions, shared foundations and Patrol fittings | [RidgeScaleData.cs](../Assets/Core/RidgeScaleData.cs) | Server, AI, client, tests, persistence, shared bounds and measurements |
| Sparse component inputs | [RidgeScalePresentation.cs](../Assets/Client/RidgeScalePresentation.cs) | Client fit readers and measurements |
| Simulation, command, save, wire and render limits | [RidgeCapacityData.cs](../Assets/Core/RidgeCapacityData.cs) | Rules, storage, plans, commands, histories, both clients and saves |
| `capacity.render.apertures` | [RidgeCapacity.hlsl](../Assets/Valley/Resources/Valley/RidgeCapacity.hlsl) | Selection and indexed shader texture |

`check --json` reports the build dependencies and content digests. After a direct catalogue edit, run `generate` to preview changed projections and `generate --apply` to write them. Identical files and Unity metadata stay untouched. Keep an external copy of the JSON for experiments with nullable components or a storage profile. A CSV restores operating triples only.

For the two Patrols the [projection check](projections.py) verifies the registered editable masters, prefab sockets, LODs and the [world-scale fit](../Assets/Client/RidgeWalkerFit.cs). After an approved refit, check the [native rims](KitTransfer/Blender/test_prefab.py), regenerate together with the fitted source and verify both mounts in the player. Never edit the generated offsets. [TryPatrol](../Assets/Core/RidgeScale.cs) returns signed neutral millimetres from the ground anchor to the pivot and from the pivot to bore zero. Local +Z points forward and +Y points up. A reversed tube or collapsed port has no valid fit. The geometry identifier is separate from physical and presentation revisions. Grounded binds the launch fit, tread and ordered sections from [flight contacts](../Assets/Core/RidgeFlightContacts.cs). After changing how a section is interpreted, advance the Grounded model key in [the generator](scale.py), regenerate and [record the same legal orders](../Tests/SCENARIOS.md#compare-surveys-and-combat-rules) on the current survey under the new identity. Check the closed lower hull against the native triangles at every tier. Measure clearances, motion and firing permission separately.

For ordinary write errors the command restores its prior bytes. If a process was interrupted during replacement, run `Crossing/Tools/python.sh Crossing/Tools/scale.py recover` before building. The recovery file lives beside the JSON. Preserve any intervening edits separately before recovering. For a completed edit, restore the prior JSON and regenerate matching outputs together, then run `check`.

## Limits

The standard host allows 2,000 mobile crews and 64 sites per player. Change **Admin → Forces → Units per side**, **Buildings → Sites per side** or a [rules preset](../Tests/SCENARIOS.md#inspect-rules-and-device-settings). Existing crews, paid jobs, foundations and site reservations survive a lower setting. New work must fit each allowance and the combined limit. Confirm payment only on acceptance.

The production profile supports 65,534 mobile slots and 73,726 combined slots across the match, with up to 4,096 sites per player. `RidgeCapacity.CombinedPerSeat` divides the smallest combined reader allowance among participants. `MobilePerSeat` reserves the configured site allowance and checks the mobile share. Round both shares down. With two players the upper limits are 32,767 mobiles and 4,096 sites each. With eight, each has 9,215 combined slots. A 64-site rule permits up to 8,191 mobiles, and 4,096 sites leave 5,119. Verify legal admissions and the first refusal separately through the lobby, Solo, host and Watch. Storage alone cannot establish playable population, sustained activity or frame rate.

Read the generated `save`, `wire` and `render` limits beside the `capacity` catalogue. At eight seats the live site reader must admit 32,768 rows. Test counts, byte lengths and a deliberately short reader without populating the map. Keep the paired 128-site fixture for the 256-row crossing. Last observed buildings retain their identities until lawful observation updates or disproves them. Their separate signed 32-bit count must fit the issued identities and available archive or wire bytes. Exercise 254 through 257 remembered sites and growth beyond the live allowance with occupancy held steady.

The full shared plan needs 65,534 orders and the wire needs one more for Resume. These fill the unsigned 16-bit order budget. `render.apertures` covers the whole shared mobile selection. The shader searches a bounded index in a floating-point texture. `render.drawBatch` independently limits draw size.

The 100-actor reference is a workload. The same mobile profile sets the opening and maximum queue allowance per works. Each seat can plan two orders per mobile slot. Eight rows fit on one page. Every row uses at least one order from the shared budget. The private plan encodes both the row count and each order count as positive unsigned 16-bit integers. A rejected gesture leaves existing rows intact. The owner report carries a 16-bit unsigned pending-order count. [DirectiveCodec.QueueLimit](../Assets/Core/MatchDirective.cs) reserves room for every legal walker’s itinerary in the archive. Visible wrecks use a signed 32-bit row count bounded by the actor identity range and available report bytes. If the report cannot fit, refuse it. Visibility controls disclosure only. It cannot evict a physical wreck. Main, shadow and reflection submissions split dense groups at the configured draw limit.

Peer admission checks the physical revision, profile version, mobile and site capacities and wire order limit. Rebuild both peers and the helper after a physical change. A presentation-only fit leaves this identity unchanged. Keep storage and wire widths fixed throughout a session. Use a disposable history, reject incompatible identities before adoption and verify the paired and eight-seat boundaries before widening a limit.

Grounded uses 64-bit observation cursors. Check both Patrol mounts, the recorded aiming revision and geometry identity. Verify deployed supports on both factions against their fitted geometry at each level of detail. Compare both Guard hulls to the displayed incline on legal cross slopes at stock and resized dimensions, packed and deployed. Check the Far Shore feet and the yaw-only Custodian wings separately. The scale generator reads both tread diagonals from `WalkerFactory.PlantRadius`. Recheck its projection before compiling any reader. Exercise side, height and swept contact, including a near miss and a packed Guard. Check physical barrel alignment at each affected level of detail.

### Verify capacity across systems

Run `Tools/python.sh -B Tools/scale.py check --json` from `Crossing` before a build. Review `limits` and the named `readers`. Workspace creation, command-line builds and compilation preflight check these relationships automatically. Preflight checks the current reader files and generated outputs before reporting success. The verifier keeps an existing receipt only when the workspace, current inputs and result still match.

Read `limits.archiveBytes` for the byte limits on one checkpoint (`checkpoint`), the packed body of one recording segment (`body`), its decoded contents (`expanded`) and the compressed segment file (`compressed`). The original 64 MiB checkpoint budget includes 1,000 full mobile queues. Each additional mobile slot in the active capacity profile reserves a four-byte count and a full queue of `DirectiveCodec.QueueLimit` pending directives of `DirectiveCodec.Size` bytes each. The packed body allows two checkpoint budgets in total for states, marks and inputs. The compressed envelope allows another 1 MiB. The decoder separately limits the expanded body, with extra space for reconstructed checkpoints. These bounds apply to each segment regardless of the match duration. Plans, controller records, clip knowledge and the cache for later observer checkpoints keep their separate bounds. Only pending directives can spend the additional collection allowance.

For a capacity change, use the bounded `ROSTER_SCHEMA` check for byte and collection boundaries. Compute pending orders from mobile storage times queue depth. Within a segment, inputs and marks share `MatchStream.CollectionBudget` of eight million entries, including a reserved final mark. The [recording writer](../Assets/Core/MatchRecording.cs) can start a new [chained segment](../Assets/Core/MatchChain.cs) before the next top-level operation. A single controller turn must still fit. Check the final cursor and chain completion before crediting a whole match. The scenario tick budget is independent.

[The verifier](capacity_contract.py) projects `limits.owners` from the catalogue. Register each direct capacity consumer in `CHANNELS` and its source in `GROUPS`. Include indirect readers in the sealed inputs. Add a [preflight mutation](test_compile.py) that shortens the live reader while keeping a correct unused copy. A local rename must pass. A coincidentally equal literal cannot establish a dependency. Check the last legal value, first illegal value and a deliberately undersized reader in the owning game path. Include reset, restoration and a smaller live policy where applicable.

Use the survey’s actual `SpanCount` for public crossings and field sites together. The [sampler](../Assets/Core/RidgeTidalTravel.cs) can offer one crossing per heading at each relief grid point. [MaxPassages](../Assets/Core/RidgeCrossings.cs) bounds that search space across the widest supported map. Check physical support, service and separation before assigning stable slots. The host’s field permits limit how many surveyed sites can be used.

The [owner report](../Assets/Link/DuelLink.cs) carries a signed 32-bit slot ID. Valid IDs run from `0` through `SpanCount - 1`. Accept `-1` for no crossing. Reject `-2`, `SpanCount` and all other IDs outside that range. [Saved membership](../Assets/Core/MatchStream.cs) takes one 64-bit word per started group of 64 slots. Exercise empty surveys, 255 through 257 slots, the highest representable slot, padding, truncation and the first invalid value. Keep the independent gameplay check open until a deterministic production survey yields more than 255 physically legal crossing opportunities. Verify a real order at ID 255 or higher, both footings, the owning reservation, permitted seat reports, cold restore and replay on that survey.

Size uploads to visible rows within the survey and device limits. Each [reported deck](../Assets/Valley/DeckShelter.cs) can need up to `ValleyCollapse.Sections` rows of two RGBA float texels for the center, half-width, axis and half-length. Adjacent panels of equal orientation and scale can share rows. Each crossing can use up to `ValleyCollapse.CrestsPerSpan` single-texel [wake rows](../Assets/Client/RidgeInfrastructureCues.cs). Bound [light and rain](../Assets/Valley/Resources/Valley/RidgeWeather.hlsl) and [waves](../Assets/Valley/Resources/Valley/ValleyRiver.shader) by the current viewer’s reported counts. Clear bindings when no rows remain. Reject overflow explicitly and retry interrupted reports. Keep the [memory and pressure safeguards](Scheduling.md#player-memory-safety) active.

When changing the crossing layout, update the uploaders, material readers and [capacity checks](capacity_contract.py) together. Run `Tools/check.sh targeted Tools/test_compile.py Tools/test_scale.py Tools/test_valley_variants.py` from `Crossing` and run `RidgeProjectionTests.Verify` and `ValleyMeshDataTests.TidalProbeRestoresViewer` in the offscreen Editor. `VerifyManaged` alone skips Metal. Exercise the last row on Metal, overflow rejection, undersized readers, a split span, a raised leaf, viewer loss and restoration after a failed survey.

Run `Tools/python.sh -B Tools/scale.py generate` to preview a change. Inspect the result before adding `--apply`. The transaction updates the normal generated files and just the particle capacity in the existing trace graph. An ambiguous graph fails closed. Rebuild the client and helper together and rerun the native last-slot checks. A source check alone cannot verify a shader, GPU allocation or rendered result.

The local event window reserves each participant’s mobile policy plus site allowance. Paired matches preserve the independent `PairedMobileFloor` and `PairedSiteFloor` minima. Observer windows apply `observerFloor`. History and network storage separately reserve two events per contact and two per in-flight round. The trace graph uses the largest single burst among simulation contacts, wire contacts and the observer floor. Exercise the same busy recording on both sides of a storage increase.

### Use a private active roster

Use these staged workloads only after the ordinary signed game passes independent system checks. Start with the smallest useful load. Keep private trial evidence separate from product capacity, paid replacement and sustained activity. Local delivery does not require a population ramp.

Reserve `Tools/scenario.sh batch --out "$control" ACTIVE_SCALE` for an authorized full mobile stress check in a sealed copy under `Crossing`. It fills the mobile profile. Begin staged work at a small admitted count with the recording commands below. Check accepted commands, movement, restoration, per-seat report sizes and fingerprints.

The managed-only `--mobile` and `--orders` option can enlarge a smaller catalogue within the encoding limits. It cannot increase the current production maximum. Keep diagnostic overlays private. Unity rejects a headless trial profile.

This paired fixture checks both starts for disjoint legal lanes before staging workers. Inspect the printed travel distance. Larger profiles can need shorter lanes on the same board. Each worker receives an outbound order and one queued return. The control covers eight movement ticks, including a checkpoint and an authorized spectator view. Use bounded reader checks to establish technical headroom. Prove sustained play separately with longer battles, contested routing, full queues, live transport and display at the appropriate performance milestone. Official qualification runs stay separate from signed local delivery.

To prepare a private integrated trial, run `Tools/python.sh -B Tools/active_scale.py --integrated 50000 --out "$profile"` from the unmodified sealed copy with a fresh absolute path outside it. Add `--shares 30000,20000` or `--shares 8000,7000,7000,6000,6000,6000,5000,5000` for the respective uneven split. Apply `"$profile/overlay.json"` last to the same inputs using [workspace creation](dependencies/README.md#use-a-disposable-workspace). Verify the copy. Build only private checks, the helper and the diagnostic player. Ordinary packaging must refuse this profile.

The eight listed totals are presets. Supply any population within the checked capacity of the selected diagnostic profile, such as `--integrated 31500` or `--integrated 37000`. The plan includes the requested total and the eligible preset workloads below it. The staged cases currently support paired and eight-seat openings. Each share must fit the common per-seat capacity after the standard site reserve and leave room for the founding crew, HQ and front patrol.

Read `qualification.json` by `kind` and `requested`. The combined targets count units and buildings together, including one deployed HQ per seat in this fixture. Exercise 4,000 across two seats, 16,000 across eight and 50,000 across either. At 50,000 the balanced opening has 24,999 or 6,249 mobiles per seat plus each HQ. The separate `active-roster` stress control retains all 50,000 mobiles with HQs in addition. Each stress row appears only when its mobile count fits independently. The capacity verifier also checks the presentation readers. These are staged workload targets. Normal play has no prescribed unit-to-building ratio.

From the verified copy’s `Crossing` directory, use fresh filenames in an existing private directory. Keep each recording beside its `.rcm.json` reference. [Commit both and the setup recipe](../Tests/SCENARIOS.md#track-test-inputs) for every required game or simulator fixture. Retain necessary actual game data; keep unused run outputs outside Git. Recreate superseded pairs under new names.

```sh
Tools/scenario.sh record --combined-roster 100 --participants 8 --ticks 2 --output "$cases/eight.rcm"
Tools/scenario.sh verify "$cases/eight.rcm" --combined-roster 100
Tools/scenario.sh record --active-roster 100 --participants 8 --ticks 2 --output "$cases/mobile.rcm"
```

Repeat with two seats and new outputs. For an uneven combined opening supply the same `--shares` on record and verify. The version 4 AI reference includes `population`, opening mobile `activity` and `damage`. Sum positive damage from every hit after the opening tick, including hits that expired from visible history. A stopped shot or a repair contributes zero. The staged AI combat check requires a positive total over the run. The separate movement check requires zero. [Watch](Watch.md#live-cycles) checks private reports, observer state and the recording. Short controls establish correctness only. Retain the ordinary lobby control separately.

Plain `Tools/scenario.sh verify "$cases/eight.rcm"` replays recorded commands. To check current AI before launching a staged Watch player, use a short control on the same simulation sources.

```sh
Tools/scenario.sh verify "$cases/eight.rcm" --fresh-ai 1
```

This checks the adjacent reference, restores the opening before the first decision and runs the live Watch worker for the recorded interval. Expect `verification` to be `fresh-ai` only after the journal, population, activity, damage, Full observation and every private packet match. The check costs a replay and a fresh run at the supplied size. Keep a small control separate from large trials. Its result applies only to that input.

Even a refused order can change the attempted input count while leaving the final state unchanged. Compare the reported actual and expected ticks, inputs and winners. Preserve both original files. Investigate differences before explicitly recording a new pair under a fresh name. Batch verification pins both files for `--fresh-ai 1`, `--combined-roster`, `--movement-roster` and `--renewal-roster`.

Check `population.opening` and each seat against the requested split. `population.complete` counts live mobiles and finished buildings. `population.live` also includes foundations. Track arrivals, replacements, withdrawals, casualties, housed and transported actors separately. Paid jobs (`queued`) and site reservations (`reserved`) create no live actors.

`population.actorTicks` sums distinct units and buildings dispatched to work each tick. Economy dispatch includes waiting for a route or receiver. Check actual movement, deliveries and completed production before crediting sustained progress. Movement, combat, economy and production can overlap. Count each actor once per tick. `population.activeMinimum` is the smallest such count. Orders or sensing alone earn no work credit.

Read `activity` alongside the tick interval and command counts. Each of the four action categories counts distinct opening mobile actors across the interval, even if an actor later dies. Replacement actors do not inherit the old lifetime.

* `movement` counts actors that changed position during travel. `moved` separately counts survivors displaced from their opening coordinates.
* `combat` counts shooters. `economy` counts actors dispatched for economic work, including travel or waiting on a task. It does not measure output.
* `directed` counts distinct opening actors receiving accepted AI or player orders. `decisions` counts controller decisions separately.
* `actors` counts the union of those four overlapping categories. `minimum` and `maximum` bound distinct participants per tick. Divide `activity.actorTicks` by `activity.steps` for the mean among opening mobiles only. This control includes accepted orders.
* `sensing` counts surviving opening observers at the final committed sight update. Sight alone adds nothing to `actors`. For full play, verify sustained activity alongside actual progress of 30 simulation ticks per second at 1×. A roster, short burst or reduced update rate cannot establish this.

For a separate staged movement check, use a fresh private filename and run both commands from the verified copy’s `Crossing` directory.

```sh
Tools/scenario.sh record --movement-roster 100 --participants 8 --output "$cases/movement.rcm"
Tools/scenario.sh verify "$cases/movement.rcm" --movement-roster 100
```

Repeat with two seats and a different filename. For each admitted rung, substitute its total in both commands. This two-team fixture deploys human seats without shared sight or control, retains their headquarters and stages workers on clear mainland lanes. The team assignment applies only to this fixture. At standard speed each worker travels 50 mm per tick across four 20-tick legs. Player orders queue each return halfway out and renew after the first round trip. The second command checks every stride and the original `.rcm.json` reference. Plain `verify` checks the archive alone.

The movement reference uses version 2 with `kind` set to `movement`. Keep it separate from the version 4 AI reference. Check these totals for the requested population.

* `players` counts accepted player commands, four per worker. `activity.directed` counts distinct recipients. An accepted order alone cannot pass the stride check.
* `activity.minimum` and `activity.actorTicks / activity.steps` must each equal the population.
* `arrivals`, `departures` and `distanceMm` must include four arrivals, four departures and 4,000 mm of travel per worker. Every worker ends at its starting point, so `moved` is zero.

Retain the mixed AI, combat, sensing and economy checks. The worker control alone cannot establish sustained mixed play or 1× performance.

For a controlled test of repeated worker movement, run `Tools/scenario.sh record --active-roster 512 --participants 8 --ticks 61 --shuttle 1 --output "$cases/shuttle.rcm"` from the same directory. Repeat without `--shuttle 1` using a fresh output path. The normal opening orders one short march per staged actor. The shuttle opening also queues alternating returns on staged workers’ reserved lanes. It sizes each queue from speed, lane length and duration. Missing worker lanes, too few ticks for a round trip and queues beyond the actor limit fail generation. Keep crossfire separate.

Autonomous construction and gathering leave a worker on a direct march, a march with pending orders or an active appended leg, including a held waypoint. An ordinary non-direct march without a queue stays eligible. A player can stop or replace the route at any time. Require the generator’s replay check that a worker reached both endpoints without a new command. Run both 61-tick [Watch](Watch.md#live-cycles) cases in isolation with the same settings and perspective. Compare tick progress, `activity.movement`, the other roles, `minimum` and `actorTicks`. Check each recording against its own private seat results. The shuttles stress repeated movement. They do not establish sustained autonomous work or economic output.

For a staged mix of movement and gathering, run `Tools/scenario.sh record --active-roster 512 --participants 8 --ticks 61 --maneuvers 1 --output "$cases/mixed.rcm"`. Keep the command with the recording. The sidecar describes the resulting workload and omits the setup recipe. Use just one of `--maneuvers`, `--shuttle` and `--crossfire`. The mixed setup changes the distribution of roles and starting positions. Its replay must show a queued worker return, a founding worker travelling to gather on every seat and an AI-directed non-worker moving. Check the activity minimum across ticks. Travel alone cannot prove delivery or sustained work by the entire roster.

To exercise automatic targeting after a directed attack, run `Tools/scenario.sh record --active-roster 512 --participants 8 --ticks 3 --crossfire 1 --output "$cases/crossfire.rcm"` in the same directory. The staged patrols face damaged Heavies. The three-step control links each counted Heavy loss to a Guard launch and swept impact. It checks that released patrols do not switch targets during that impact step and that at least one automatically acquires a new target on the next step. Use the same [Watch workload path](Watch.md#live-cycles) with the new recording. The generator checks the packed callback. Confirm actual Burst combat work separately in the player. Ordinary directed orders can bypass automatic selection even when they deal damage.

### Check mixed worker renewals

Use this staged scenario to exercise owner commands alongside fresh AI decisions, combat and gathering. Retain the separate autonomous mixed and all-worker movement checks. This control has no live Watch admission. Its counts cannot qualify sustained activity or 1× performance.

Run from `Crossing` in a verified copy. Choose an unused filename in an existing private directory. Keep the recording and its adjacent reference together.

```sh
Tools/scenario.sh record --output "$cases/renewal-eight.rcm" --renewal-roster 512 --participants 8 --ticks 360
Tools/scenario.sh verify "$cases/renewal-eight.rcm" --renewal-roster 512
Tools/scenario.sh verify "$cases/renewal-eight.rcm" --renewal-roster 512 --fresh-ai 1
```

Repeat with two seats and a new filename. Use the same total on record and verify. Plain `verify` checks archive playback. The second command checks the original owner orders, opening, activity and audience hashes against the version 2 `renewal` reference. The third also regenerates the entire recording from the verified opening. A changed attempt can break this check even if the resulting position agrees.

Each independent human seat selects a fresh planner. At a shared tick, planners finish first. An accepted assignment removes that worker from renewal. The owner checks its own workers at both endpoints and gives another outbound and queued return order only to an idle worker home with an empty queue and no economic task. A refusal or missed endpoint ends that worker’s scheduled trips. Delays, combat and AI assignments can reduce the eligible group.

In `ACTIVE_ROSTER`, verify the staged renewal workload on the current survey with two and eight seats. Require mixed activity and at least two completed renewal rounds. If the planners take every worker before the first owner order, report the missing player workload. Keep the planner decisions and original failure. Compare timings only at the same population.

With standard rules a 200 mm leg takes four ticks. A 360-step recording starts with 280 steps of queued travel and reserves the final 80 for ten possible owner-issued round trips. Every staged lane worker starts with 69 queued turns. Active AI, combat and gathering continue before player orders begin. Choose whole round trips with at least one opening trip and at most 255 queued turns. The standard interval admits 88 through 1,104 steps in multiples of eight and rejects 89. The roster must support two completed renewal rounds, founding harvest travel on every seat, non-worker combatant travel and damage. Placement, workload and recording limits still apply.

Read the reference alongside the archive.

* `playerQuietSteps` counts steps before the first owner command. `perStep[0]` covers tick 2. Divide `activity.actorTicks` by `activity.steps` and report that mean with `activity.minimum`. Counts cover distinct opening lifetimes. Deaths, shelter and new field actors appear separately under `cohort`.
* `players` and `controllers` count attempts, including `refusedPlayers` and `refusedControllers`. `decisions` counts planner records. `assignedByAI` counts distinct opening lane workers assigned by AI. `withdrawnFromTracker` counts those still tracked when assigned.
* Each round lists the tick, accepted outbound and return pairs in `started`, and `completedEligible` for prior pairs still eligible at the post-planner sample. The same worker can finish several pairs. Check `delivered` by seat for actual credits, including zeros.

Verify harvesting independently. In the same archive follow one owner’s worker from cargo collection through a matching increase in `view.Delivered`, then check renewed work at the same node. The [scenario steps](../Tests/SCENARIO-STEPS.md#reads-and-comparisons) expose `Cargo`, `NodeId`, `State` and `WorkTicks`. Credits alone cannot establish a return to harvesting. Economic dispatch includes waiting. The reference cannot distinguish a safety hold from a route failure or an exhausted queue.

## What is outside the catalogue

The original survey also measured four decorative people. Their [source files](../SourceAssets/DeferredFigures/README.md) are preserved outside Unity. Ignore any figures shown in an Atlas scene when fitting, building or verifying an assembly. Keep doors, lift cars, controls, cargo, ramps and access clearances functional. Human units will require independent assets and orders in a future pass.

## What follows the size

* Buildings use their local foundation, surveyed grade, entrances, weapons, roof and picking surfaces. The main gun, gallery, lift and door fittings have separate joints. A cylinder's firing surface can lie inside its foundation.
* The mobile designs drive stance, travel clearance, selection, tools and cargo. The chassis, feet and weapons have separate motion. The Far Shore lead keeps the approved gameplay scale. Cinematic source artwork is untouched.
* The dock derives dry and submerged lengths from the same frame. Ferry stations, ramps and transfer paths must still accommodate the intended passengers. Construction sites do not reserve a future launch lane.
* The other catalogue entries include modular market rooms, vegetation, ore, wrecks, signals and support equipment. Preserve the distinction between a local socket, its parent's transform and a separately sized actor. Apply each ratio exactly once.

Keep the original imported meshes, materials and reference dimensions. Prefer a transform and a fitted socket for a change of size. If geometry cannot support the new fit, isolate that part and verify it across every detail level. A successful edit means the values were written. It does not prove that a larger machine can clear the same doorway, turn on the same deck or fit an existing map.

## Check a change

From a [verified copy](dependencies/README.md#use-a-disposable-workspace), set `evidence` to an existing private absolute directory with a fresh `scale` child name. For a catalogue or reader change, select the affected local checks. This example checks the catalogue and the recording envelope.

```sh
Crossing/Tools/check.sh targeted Tools/test_scale.py ROSTER_SCHEMA --out "${evidence:?}/scale"
```

Check the selected keys in `scale/plan.json`, each result in `scale/results.json` and the managed receipt in `scale/suites/receipt.json`. Reuse matching evidence. For a changed reader, include `Tools/test_compile.py` and the smallest affected behavior check.

Only an explicitly authorized official release run on sealed inputs may start `SCALE`, `SCALE_OPENING` or [full regression](../README.md#project-checks) with `--purpose official`. Keep these checks off the local delivery path. Official coverage includes admission through `DirectiveCodec.QueueLimit` pending legs and refusal of one extra leg with the queue intact in `SCALE`, plus maximum queues, checkpoints, replay and owner-only recovery in `SCENARIOS`.

1. Check the source and affected projections. A shared pad can change two keys in one edit. Recompile the clients and helper together. Use the same build at each seat.
2. Check upright and rotated placement, contacts, ingress, paid release, firing range and visible impact, carrying, occlusion and selection. Run the workstation checks offscreen in isolation. Compare the same cameras and replay conditions at each size. Keep a deliberate obstruction as a control.
3. For unchanged physical inputs, rerun the [pinned scenario](../Tests/SCENARIOS.md#carry-a-case-forward). After a physical change, record the same legal setup on the new build and run the independent assertions, including [paid release and obstruction](../Tests/SCENARIOS.md#reproduce-a-paid-order). Check the actual seat, tick and applied count on each recording. Preserve divergent evidence. Never replace an original recording, a player’s save or a failing expectation.
4. Regenerate the Atlas measurements and affected notes from the compiled catalogue. Verify both banks, fitted dimensions, service clearances and controls against the reviewed schedule. Keep the source artwork and any private review material separate from the game repository. Refresh the player guide if a control or a physical rule changed.

## Compare fits in one offscreen player

[Prepare and attach Watch](Watch.md#compare-a-sequence-of-settled-stops) on a fresh, held workspace under `/private/tmp`. Keep the recorded owner ID. Start below before building the player, from the root of that attached copy. Keep the replay, observations and outputs in a separate private folder. Preparation verifies the owner, complete source seal and Watch receipt, then checks the pinned Editor and project including `Tests/Checks.csproj`. It builds one development player and records input and binary hashes. Never install this player. Each preview needs only that prepared copy and the project Python environment. Use the `build` digest in the saved preparation output as `scaleBuild` for `AtlasInspection/scale-build.json` with the staging marker and import changes at [retirement](dependencies/README.md#retire-an-attached-watch-copy).

Use the one-shot West HQ [fixture](Watch.md#use-a-stop-as-a-scale-fixture) for this example. The edits file is an ordered list of independent alternatives. Use unique lowercase names. Width, depth and height are local metres. Use `by` instead of axes only when all three original dimensions are defined. Physical edits need a new compatible match.

```sh
Crossing/Tools/python.sh Crossing/Tools/scale.py session --prepare --owner "${owner:?}" > "${private:?}/scale-prepare.json"
cat > "$private/edits.json" <<'JSON'
[{"name":"wide","key":"CU-Base/gun","width":"1.30"},
 {"name":"narrow","key":"CU-Base/gun","width":"1.12"},
 {"name":"wide-again","key":"CU-Base/gun","width":"1.30"}]
JSON
Crossing/Tools/python.sh Crossing/Tools/scale.py session --replay "$match" \
  --fixture "$private/opening.json" --edits "$private/edits.json" --output "$private/preview"
```

Each request starts from the source fit. Watch checks the opening, keeps the same cursor and camera across alternatives and discards the temporary state. Use `"socketY":"-0.01"` on a tower gun to move its mount down 10 mm in its original local frame. The last alternative drives any additional single steps. Compare the revisions, live consumers and image references in `session.json` with `watch/frames.jsonl` and the named PNG files. For each edit, check that `responses.<edit>.picked` matches the intended actor and the frame’s `actor` and `fit.picked`. Watch projects the assembly into the camera and runs the game’s picker. The unchanged physical digest, restored pose and pixels are mandatory. An unchanged image alone cannot establish that an edit is visible. Use the [separate offscreen desk trial](../../.agents/skills/crossing-playtest/SKILL.md#check-orders-with-labels-on) for command acknowledgements.

For an explicit publication in the disposable copy, take the original `sourceRevision` from a successful preview. Use the full project with the pinned .NET SDK, `Tests/Checks.csproj` and `Tools/Scale`. The launcher checks the publishing prerequisites before starting a player and checks the adapter again after capture. The following invocation reruns the comparison and uses the compiled resolver to verify the selected fit before publishing it once.

```sh
revision=$(Crossing/Tools/python.sh -c 'import json,sys; print(json.load(open(sys.argv[1]))["sourceRevision"])' "$private/preview/session.json")
Crossing/Tools/python.sh Crossing/Tools/scale.py session --replay "$match" \
  --fixture "$private/opening.json" --edits "$private/edits.json" --output "$private/applied" \
  --apply wide --revision "$revision"
```

Keep the original JSON and the generated projection for rollback. Check `measurements.json` against the new source and reopen the same position in a fresh ordinary build before accepting it. Re-prepare from clean source after a publication or stale build. A failed capture leaves the master untouched. Keep the failure record and the last good input, correct the suspect cursor or fit and retry into a new private output.
