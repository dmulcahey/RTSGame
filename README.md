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

* **Gather and deliver.** In [RidgeStanding.cs](Crossing/Assets/Core/RidgeStanding.cs), `Duel.SupplyKnown` checks what the seat knows and calls `RidgeStanding.WorkerGatherEligibility` for a worker. In [RidgeRules](Crossing/Assets/Core/RidgeRules.cs), `RidgeGather` tries actual pickup approaches. On return the simulation checks the receiving face and [receiver eligibility](Crossing/Assets/Core/RidgeCoastEconomy.cs) before `DeliverSeam` credits stock. [Knowledge tests](Crossing/Tests/ResourceKnowledgeChecks.cs) distinguish hidden from exhausted deposits. [Access tests](Crossing/Tests/DepositAccessChecks.cs) check reversible frontage and reject off-chart placement.
* **Replay and retry.** [MatchChainPlayback](Crossing/Assets/Core/MatchChain.cs) resolves the segment and local cursor from the tick and applied input count. [ReviewReader and MatchCursor](Crossing/Assets/Core/MatchPlayback.cs) seek and advance the replay. A failed advance invalidates the position even if both counters match on retry. [Chain tests](Crossing/Tests/RecordingChainChecks.cs) reject a foreign segment and an invalid cursor. [Watch tests](Crossing/Tests/ReplayWatchChecks.cs) reject a foreign cursor. [Host tests](Crossing/Tests/SaveHostChecks.cs) check the restored game and a refused settings change.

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
