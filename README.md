# The Crossing

A real-time strategy prototype for Apple silicon Macs. Lead a rescue across a failing bridge, keep squads together and decide how to respond when a route disappears.

This source release contains a playable rescue scenario, an offline simulation and a local dedicated process. The helper communicates over standard streams. Networked PvP and opposing AI are still in development planning.

## Build on macOS

Use Unity 6000.7.0f1 installed in its standard Unity Hub location with Mac build support, the .NET 11 SDK with Native AOT support, Xcode command line tools, Python 3.11 or newer and codespell. The host build expects Homebrew's openssl@3, brotli and zstd static libraries under /opt/homebrew.

Close the editor and any running player before building. From the repository root run

```sh
./Crossing/Tools/build.sh
./Crossing/Tools/playtest.sh stage
```

The build compiles the local host, runs the checks, builds the native pointer plugin and exports a locally signed Mac player under `Crossing/Builds/Stage`. The game starts directly in the field without optional opening media.

## Explore the project

- [Controls and scenario](Crossing/README.md) cover selection, standing orders and the route failure exercise.
- [Simulation](Crossing/Assets/Core) and [command link](Crossing/Assets/Link) are shared between the player and [local server](Crossing/Server/README.md).
- [Unity project](Crossing) contains the scene, client, audio, shaders and [terrain asset credits](Crossing/Assets/Valley/SOURCES.md).
- [Checks](Crossing/Tests) include routing, formations, display layout and local server parity. To run without launching Unity, use the following commands from the repository root.

```sh
./Crossing/Tools/host.sh
./Crossing/Tools/check.sh
```

Keep generated builds and local media outside version control. Source publication does not grant an open-source license. Third-party materials retain their respective licenses.
