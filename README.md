# The Crossing

A real-time strategy prototype for Apple silicon Macs. On Ridge, scout the opposing bank, bring ore home, develop your faction and cut supply routes across the river. Play solo against AI or host a private 1v1 on a trusted local network. The original bridge rescue remains a separate exercise.

## Play The Crossing · Revision 1

Open **The Crossing.app**. In **Map**, use **Roll new map**. Compare the same terrain with a larger northern region, more work sites, or both. Save each variant as a new map to keep the original. New v10 maps put a removable wood on one side of a northern approach on each bank. Existing maps keep their earlier routes.

New maps allow off-road approaches, removable groves and player-sited bridges. Select an unloaded worker, press **K** and choose **Middle**, **South** or **North**. Click between the marked banks, or use **Preview midpoint**, adjust with the arrow keys and press Enter. Keep a scout near the far landing. Once a crossing is complete, its foundations determine where it can be restored.

Standard rules allow both outer crossings. **Admin → Crossings → Outer bridge limit** sets a shared limit of one or two for the whole map. Middle is independent. Existing paid work and foundations survive a reduction, including a broken bridge awaiting repair. Earlier presets keep the old limit of one.

For a shortcut, select an armed unit and press **T** to inspect a **Blocking grove**. Destroying it opens ground. Cutting a tree screen on a rock leaves the rock in place. Orders can cross open ground directly. Roads help orient the view. Use **WASD** to pan, or hold **Shift** for faster travel.

For a live AI match, choose the western faction and board, then **Watch AI vs AI**. Use **1** for the full map, **2** for AI A and **3** for AI B. Changing views keeps the camera in place. Press **4** to visit the western base or **5** for the eastern base. In a team view only that team’s shortcut works. Drag the speed slider from **1.0× to 8.0×** in tenths. Both opponents still scout under fog at every speed. Use **↑/↓** to tilt in play or while watching, **Home** for overview, and **Esc** to leave the simulation. Dark ground is unexplored. Blue ground shows earlier observations. Revisit a position to confirm whether a structure is still there.

Choose a faction, **Skirmish vs AI**, then **Deploy**. Right-click nearby alloy with the selected workers. On a new expanded board press **V** to open the northern works. Far Shore needs to anchor its travelling shop to refine ore. The Custodians can connect civic service for free or save for independent production. Old boards keep their original bounds.

The solo opponent can now dispatch workers to northern ore, restore a disabled facility and engage exposed machinery. For an investment comparison choose **Defend** and **500 starting alloy** in setup. The default remains 220.

For human play use the same build on both Macs. Choose **Host 1v1** on the desired LAN interface, then **Copy private link**. The guest selects **Join copied link**. Both players choose **Accept rules & ready**. The game starts its own local server.

Eliminate all completed enemy HQs, depots and defensive posts to win. Northern works provide support and cannot keep a defeated player in the game. The match has no time limit.

Use **B** for the HQ, **G** for scouts, **O** for standing orders, **P** for solo planning, **J** for jobs and crews, **U** for shelter and recovery, **K** for bridges and **T** for tactics. Click the minimap to look around. **F2** opens Admin. In solo games choose **Run & inspect** to tune while playing.

## Build on macOS

Use Unity 6000.7.0f1 installed in its standard Unity Hub location with Mac build support, the .NET 11 SDK with Native AOT support, Xcode command line tools, Python 3.11 or newer and codespell. The host build expects Homebrew's openssl@3, brotli and zstd static libraries under /opt/homebrew.

Close the editor and any running player before building. From the repository root run

```sh
./Crossing/Tools/build.sh
./Crossing/Tools/playtest.sh stage
```

The build compiles the local host, runs the checks, builds the native pointer plugin and exports a locally signed Mac player under `Crossing/Builds/Stage`. Normal player launch opens the match desk. Use `-skip-film` for direct rescue entry.

## Explore the project

- [Player guide](Crossing/README.md) covers orders, scouting, commissioning, LAN play and the rescue exercise.
- [Shared mesh authoring](Crossing/Tools/KitTransfer/README.md) describes native prefabs, rig pivots and checking existing meshes in an isolated copy.
- [Simulation](Crossing/Assets/Core) and [command link](Crossing/Assets/Link) are shared between the player and [local server](Crossing/Server/README.md).
- [Unity project](Crossing) contains the scene, client, audio, shaders and [terrain asset credits](Crossing/Assets/Valley/SOURCES.md).
- [Checks](Crossing/Tests) include routing, formations, display layout and local server parity, invite rejection, rival orders, visibility and match results. To run without launching Unity, use the following commands from the repository root.

```sh
./Crossing/Tools/host.sh
./Crossing/Tools/check.sh
```

Keep generated builds and local media outside version control. Source publication does not grant an open-source license. Third-party materials retain their respective licenses.

The default checks include a short two-client TCP match. For an additional real-time base destruction test use `CROSSING_FULL_DUEL=1 ./Crossing/Tools/check.sh` after building the host. These tests bind loopback only.
