# The Crossing

A real-time strategy prototype for Apple silicon Macs. On Ridge, scout the terrain, bring ore home, develop your faction and cut enemy supply routes. Play solo against AI or host a private 1v1 on a trusted local network. The original bridge rescue remains a separate exercise.

## Play The Crossing · Revision 1

Open **The Crossing.app**. Open **Map** and choose **Random each game** or **Roll new map**. Compare **Compact** and **Standard** using the displayed dimensions. A named map stores the terrain and optionally the ore settings. Each new match has its own starting choices.

Choose a faction and **Skirmish vs AI**. **Deploy** uses the proposed HQ. **HQ and crew** lets you position your base and each starting unit before you commit. Right-click nearby alloy with workers selected. When northern works are enabled, press **V**. Far Shore needs to anchor its shop to refine ore. Custodians can connect civic supply or fund independent works.

* **Build and travel.** Select an empty worker and choose a building. Turn the outline with comma or period and place it on suitable ground. You can close a road or seal your own exits. Blocked crews and paid jobs wait for access. Shift-right-click to queue orders.
* **Develop your faction.** Press **L** to see what the selected crew or site can do. Choose a worker for specialist buildings or a producer for new crews. Research a doctrine at a depot and work toward the [Procession or House mover](Crossing/README.md#field-operations).
* **Build a bridge.** Press **K** with an unloaded worker. If a crossing is available, choose it and select both landings. The footing and deck must fit. A completed bridge retains its footing after a breach.
* **Work the coast.** Match a dock to a supported shoreline. Leave its slip clear for launches. Use a skimmer to recover alloy, a cutter to fight or a ferry to move troops. Board or unload at a legal landing.
* **Watch a simulation.** Choose **Watch AI vs AI**. Press **1** for the full map, **2** for AI A or **3** for AI B. The slider runs from **1.0× to 8.0×** in tenths. Both opponents scout under fog and use the same simulation clock at every speed.
* **Move the camera.** Use **WASD**, hold **Shift** to move faster, tilt with **↑/↓** and use **Home** for an overview. Press **F2** in solo play to inspect or tune the rules.

In the current 1v1 rules, losing your last completed HQ, depot or tower eliminates you. A dock or unfinished foundation cannot keep you in play. There is no time limit. For private play, use the same build on both Macs on a trusted local network. See the [player guide](Crossing/README.md) for detailed orders, invitations and controls.

## Trace a game rule

Check the [current scope and review hold](AGENTS.md#current-authority) before coordinated work.

* **Order a pickup.** [WorkerGatherEligibility](Crossing/Assets/Core/RidgeStanding.cs) checks the worker and the seat’s reading of the deposit. [RidgeGather](Crossing/Assets/Core/RidgeRules.cs) tries actual pickup approaches. A [tactical grant](Crossing/Tests/ActiveRosterChecks.cs) permits movement but cannot assign an ally’s worker to gather. [Knowledge tests](Crossing/Tests/ResourceKnowledgeChecks.cs) distinguish hidden from exhausted deposits. [Access tests](Crossing/Tests/DepositAccessChecks.cs) check reversible frontage and reject off-chart placement.
* **Settle a delivery.** A worker returning to a freely placed yard must reach an [open stand](Crossing/Assets/Core/RidgeReceiving.cs) on its [current footprint](Crossing/Assets/Core/RidgeSites.cs). Each carrier checks its own approach. [DeliverSeam](Crossing/Assets/Core/RidgeCoastEconomy.cs) resolves both actors, checks the owner, receiver, phase and load, then credits the delivery and clears the cargo. [RecordedSupply](Crossing/Tests/HarvestLaneChecks.cs) checks the last unpaid step, the credit, cancellation, a stale destination, retry and replay.
* **Assemble a landmark.** [RidgeDesigns](Crossing/Assets/Core/RidgeDesigns.cs) pairs each landmark with its support plant and assembly stations. [SetupExclusions](Crossing/Assets/Core/RidgeAdvance.cs) checks whether the rules allow those sites to coexist. The [live quote](Crossing/Assets/Core/RidgeActions.cs) checks the faction, doctrine and available sites. [Assembly tests](Crossing/Tests/PrerequisiteChecks.cs) cover capacity, power and payment.
* **Replay and retry.** [MatchChainPlayback](Crossing/Assets/Core/MatchChain.cs) resolves the segment and local cursor from the tick and applied input count. [ReviewReader and MatchCursor](Crossing/Assets/Core/MatchPlayback.cs) seek and advance the replay. A failed advance invalidates the position even if both counters match on retry. [Chain tests](Crossing/Tests/RecordingChainChecks.cs) reject a foreign segment and an invalid cursor. [Watch tests](Crossing/Tests/ReplayWatchChecks.cs) reject a foreign cursor. [Host tests](Crossing/Tests/SaveHostChecks.cs) check the restored game and a refused settings change.

### How a supply order uses the world

A seat can know about a deposit without knowing its balance. A worker can fit on a road while its receiving bay is occupied. The host checks both the order and the arrival before crediting a delivery.

| Product | Producer and identity | Readers and lifetime |
| --- | --- | --- |
| Board intent | [Board presets and blueprints](Crossing/Assets/Core/RidgeBoard.cs) store the versioned public plan, district count, survey stamp and optional deposit settings. The blueprint fixes the plan. There are no separate author annotations or feature locks in this format. | The [board menu](Crossing/Assets/Client/RidgeBoardMenu.cs) rolls or selects a board. `Resite` changes station, cover or compactness on a new copy. [Private deposits](Crossing/Assets/Core/RidgeFrontier.cs), occupied homes and stock belong to the match. |
| Physical survey | `RidgeMap.StampSurvey` binds the plan, physical scale revision, [continuous relief](Crossing/Assets/Core/RidgeRelief.cs), [drainage](Crossing/Assets/Core/RidgeRiver.cs), coast, footings, resource proposals and individual trees to a 64-bit `SurveyStamp`. | [Coast](Crossing/Assets/Core/RidgeCoast.cs) and inland samples use signed millimetres and round height ties away from zero. [Terrace](Crossing/Assets/Core/RidgeShelf.cs) rounds metre offsets to even before checked translation. A revised survey leaves its predecessor intact. |
| Physical capability | [Convoy walls](Crossing/Assets/Core/RidgeConvoy.cs) share clearance for equal footprint and turn grade on one map. [Directed crossings](Crossing/Assets/Core/RidgeServiceRoutes.cs) use the survey and both footings for identity. Breach and repair preserve the parent deck. Moving a footing changes the feature. | A direction is valid only on its own portal layer. [Siting](Crossing/Assets/Core/RidgeSiting.cs) checks work faces. [Receiving](Crossing/Assets/Core/RidgeReceiving.cs) reuses a proven terrain miss only for the same map, site, origin, endpoint and probe. Traffic and interrupted searches cannot establish such a miss. |
| Strategic opportunities | `LandRegion` names a dry district by survey and corner. [SupplyMap](Crossing/Assets/Core/RidgeAIPlacement.cs) ranks pickups and receivers from one seat's decision report, including crew access, safe service and haul cost. | Estimates affect ranking. An interrupted search defers the bid. Unchecked long trips stay unknown. The [AI](Crossing/Assets/Core/RidgeAI.cs) submits an ordinary order. Neither a district label nor a bid grants passage or payment. |
| Live state and seat knowledge | The [match writer](Crossing/Assets/Core/RidgeAuthority.cs) owns bodies, sites, claims and stock. [RuleSurface](Crossing/Assets/Core/RidgeRuleQuery.cs) borrows one seat's disclosed map for a phase and revision, checking sensor, passage and actor changes. [SeamObservation](Crossing/Assets/Core/RidgeRules.cs) distinguishes unknown or located deposits from starter, remembered and observed balances. | [Harvest queries](Crossing/Assets/Core/RidgeHarvestFacts.cs) share the disclosed map and warnings. A write can expire the live query within the same tick. A published report retains its own generation. [Restore](Crossing/Assets/Core/MatchState.cs) validates format and rules and rebuilds live dependencies. |
| Presentation | [DuelWire](Crossing/Assets/Link/DuelLink.cs) carries the authorized report. The [inset](Crossing/Assets/Client/RidgeInset.cs) keys neutral ground by survey, deployment mode and cleared groves. [Shroud](Crossing/Assets/Client/RidgeShroud.cs) supplies coverage to the [survey shader](Crossing/Assets/Valley/Resources/Valley/RidgeSurveyOverlay.shader). | [Selection](Crossing/Assets/Client/RidgeSelection.cs), [orders](Crossing/Assets/Client/RidgeOrders.cs) and [Admin](Crossing/Assets/Client/RidgeAdmin.cs) read the selected report. A new audience or replay cursor needs its own observations. Pixels never determine visibility or order acceptance. |

The [native history reader](Crossing/Server/Program.cs) and [managed supply check](Crossing/Tests/HarvestLaneChecks.cs) can compare the same recording, final state, applied command count and each seat's wire bytes. The [travel diagnostic](Crossing/Tests/ScenarioCommand.cs) separates the participant preview, physical access and route witness at one replay cursor.

## Build on macOS

For coordinated development, check the [project rules and scope](AGENTS.md#current-authority) before using these workflows. A build request alone grants no permission to install tools or replace the game.

Follow the [development tools setup](Crossing/Tools/dependencies/README.md) for the pinned Homebrew Python versions, uv, and separate project and benchmark virtual environments. Use the [project's Unity revision](Crossing/ProjectSettings/ProjectVersion.txt) with Mac build support, the .NET 11 SDK with Native AOT support, Xcode and the Homebrew static libraries for openssl@3, brotli and zstd. The project environment includes codespell.

After installing the prerequisites, run these commands from the repository root. The launcher verifies the project environment on each invocation. Benchmark setup is separate and only needed for benchmark work.

```sh
./Crossing/Tools/python.sh --setup
./Crossing/Tools/python.sh Crossing/Tools/toolchain.py editor --path editor
./Crossing/Tools/python.sh Crossing/Tools/toolchain.py host --path dotnet
```

### Unattended build and verification

Choose the [checks for your change](Crossing/README.md#project-checks). For a normal signed build, use a [sealed copy](Crossing/Tools/dependencies/README.md#use-a-disposable-workspace). If later verification or an authorized playtest requires this exact copy, create it with `--retention held` and release it after that use. Keep delivered builds and required evidence outside disposable copies. Run this from the copy's root after checking the source seal and prerequisites. Leave other sessions and the installed game alone.

```sh
./Crossing/Tools/build.sh --purpose local
```

Local is the default. The launcher checks the sealed inputs, builds the host, native plug-in and Mac player, then signs and verifies `Crossing/Builds/Stage/The Crossing.app`. It exercises the signed app offscreen with temporary profiles, including a fresh **Main Menu → Watch AI vs AI**. Require a successful exit. Inspect `sign.log`, `smoke/receipt.json` and `menu/receipt.json` under the printed `Stage evidence` directory. [Verify the changed path](.agents/skills/crossing-release/SKILL.md#check-the-live-menu) on that copy. Stop here for a build request.

Installation needs separate authorization and tested recovery. Local work never runs or waits for the [official release suites](.agents/skills/crossing-release/references/qualification.md). Only an explicit release commission permits those jobs. Keep [diagnostic Watch](Crossing/Tools/Watch.md) in a separate copy.

### Interactive playtest

Only with explicit foreground permission, run `./Crossing/Tools/playtest.sh stage` from the built copy’s root. This opens a game window on the desktop under the [player memory safeguards](Crossing/Tools/Scheduling.md#player-memory-safety). Use the offscreen signed menu checks for unattended verification.

## Project workflows

Start game-asset work and assembled visual reviews with the [Atlas mesh workflow](.agents/skills/crossing-atlas-mesh/SKILL.md#choose-the-task). The published Atlas sets the minimum quality. Match the original silhouette, working part proportions and angular transitions before judging surface treatment. Follow the [decorative people exclusion](.agents/skills/crossing-atlas-mesh/references/production-contract.md#decorative-people) when building or verifying assets. Keep failed comparisons open even after a successful import.

After mesh intake, use the [scale guide](Crossing/Tools/Scale.md) to resize an existing design. The same catalogue supplies the game's dimensions and the Atlas measurement tables. Changes are previewed before writing.

Use [surfaces](.agents/skills/crossing-atlas-surfaces/SKILL.md) for materials and [effects](.agents/skills/crossing-atlas-effects/SKILL.md) for event timing, visibility and contact. The [coastal trial](Crossing/Tools/Atlas/studies/README.md) is an optional inspection fixture for a disposable project.

The normal player uses the revised Custodian landing and ferry, Beachcomb and Far Shore patrol mount. The original [landing and ramp](https://github.com/dmulcahey/RTSGame/commit/47a13c2a97c04cff8da8d2f80e90c587100a9f1d) and [apron and bow lights](https://github.com/dmulcahey/RTSGame/commit/93b92826e5f95534175760d28068654642551e47) remain in history. Check shared model sources and native asset bindings in [KitTransfer](Crossing/Tools/KitTransfer/README.md).

Use [simulation diagnostics](.agents/skills/crossing-simulation/SKILL.md) for Watch controls, replay and discovery. Use [player UI](.agents/skills/crossing-player-ui/SKILL.md) for the HUD, orders and input. The other local workflows cover [player validation](.agents/skills/crossing-playtest/SKILL.md), [source and release verification](.agents/skills/crossing-release/SKILL.md) and [Atlas edition checks](.agents/skills/crossing-atlas-edition/SKILL.md). The private studio references and audit files stay in the original workspace.

## Explore the project

- [Simulation diagnostics](Crossing/Diagnostics/README.md) compares accelerated AI matches at equal ticks, reproduces failures and profiles the offscreen player and loopback server.
- [Player guide](Crossing/README.md) covers orders, scouting, commissioning, LAN play and the rescue exercise.
- [Shared mesh authoring](Crossing/Tools/KitTransfer/README.md) describes native prefabs, rig pivots and checking existing meshes in an isolated copy.
- [Simulation](Crossing/Assets/Core) and [command link](Crossing/Assets/Link) are shared between the player and [local server](Crossing/Server/README.md).
- [Unity project](Crossing) contains the scene, client, audio, shaders and [terrain asset credits](Crossing/Assets/Valley/SOURCES.md).
- [Project checks](Crossing/README.md#project-checks) covers focused checks, compilation, native helper requirements and official qualification.

Keep generated builds and local media outside version control. Source publication does not grant an open-source license. Third-party materials retain their respective licenses.
