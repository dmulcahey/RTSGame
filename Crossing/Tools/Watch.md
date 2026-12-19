# Offscreen Watch diagnostics

On macOS with Unity 6000.7.0f1, use a clean disposable checkout. From its root, with no other editors, players or heavy jobs running, use the isolated launchers in order.

```sh
Crossing/Tools/editor.sh diagnostics
benchmark/run-comparison.sh --watch --output /private/tmp/watch-overview-01 --cycles 3 --ticks 150
benchmark/run-comparison.sh --watch --output /private/tmp/watch-west-01 --cycles 3 --ticks 150 --view west
```

The development-only build lives in Crossing/Builds/Diagnostics. Never install or distribute it. Rebuild after source changes. Supply a fresh absolute output directory outside the checkout. The launcher gives the player a separate home and temporary directory under that output. Keep recordings, logs, images and receipts private. Run the fabricated analyzer checks separately with `python3 -B Crossing/Tools/test_watch.py`.

## Capture a recorded position

Each live cycle now writes `cycle-N.rcm`, including warm-up cycle 0. The player verifies the recording from its opening state before leaving that cycle. A failure during play also attempts to retain `failed.rcm`. Use the first measured cycle from the overview run above, or substitute an authorized local recording from the same simulation version.

```sh
match=/private/tmp/watch-overview-01/cycle-1.rcm
benchmark/run-comparison.sh --watch --replay "$match" --stop survey 60 --view all --camera overview --output /private/tmp/watch-survey-01
benchmark/run-comparison.sh --watch --replay "$match" --stop opening 1 --inputs 0 --view west --camera home --output /private/tmp/watch-opening-01
benchmark/run-comparison.sh --watch --replay "$match" --stop bridge 60 --view east --pose 0 0 0 65 41 -24 --output /private/tmp/watch-bridge-01
```

Each invocation opens one fresh, paused Watch replay. `--stop NAME TICK` names the PNG and sets the absolute simulation tick. Use letters, digits, underscores or hyphens, starting with a letter or digit. `--inputs N` includes the first N operations **at that tick**. Zero means before those operations. Omitting it includes every operation at that tick. Invalid positions, staged fixtures and unavailable audience views fail. Seat-only recordings require `--view west` or `--view east`.

The default camera is `overview` for All and `home` for a seat. Home follows the opening command framing for the selected seat at the stop, or West for All. To match a specific shot, give `--pose X Y Z RANGE PITCH YAW` in Unity world metres and degrees. The first three values set the aim point. Range is the distance from the lens. Pitch looks down from horizontal between 0 and 90 degrees. Zero yaw looks along +Z and positive yaw turns toward +X.

Use `summary.json` only after a successful exit. The launcher checks the recording and image digests, position, motion clock, perspective, camera selection and custom pose against the player's `stop.json`. It also checks for a 1440 × 900 PNG. Compare the build, board, rules, source digest and camera values before judging the images. The receipt reports absolute input positions as `first`, `applied` and `last`. The capture is a settled seek through Watch. Earlier transient cues are intentionally cleared. Matching stops do not guarantee pixel identity or continuous-motion fidelity.

## Live cycles

Recording is enabled by default. It adds work to the simulation and verification runs between cycles. Use `--no-record` to reproduce the older timing workload without recordings. Compare like settings.

The defaults select seed 68231, wide map, start pair 0, west FarShore, standard rules, free placement and both bots under fog. To repeat a case use its `--seed`, combined `--starts`, `--west` and optional `--compact`. The views are `all` for the overview and `west` or `east` for an individual command camera. Confirm the board code, starts, effective rules and player build in player.txt before comparing. A matched scenario is not proof of identical state across .NET and Unity runtimes.

The real observer updates at requested 1× and feeds a 1440 × 900 camera texture with Metal and audio off. The runner leaves the match, waits 30 lobby frames and reopens in one process. It discards one warm-up cycle from summary.json. The ceiling defaults to 600 seconds, adjustable via `--timeout`. Measure short windows first. After 32,768 frames per cycle the bounded frame buffer must flush midrun, so use longer runs only for soak investigation. An early winner invalidates the requested window. The tool checks actual camera completions.

Read frames.csv alongside summary.json. Native CPU, main thread, render thread and GPU samples are deduplicated by engine timestamp. Missing or sparse readings are unknown. Rendering counters can be unavailable in release builds. Poll frames are later than the original measured frames, so use windows rather than attributing a spike to an individual tick. Tick throughput is independent of presentation rate. No displayed FPS or player input latency is measured.

memory.csv records Unity allocated and reserved bytes, used Mono memory and collection counts. Compare equivalent idle points over repeated runs. A persistent rise warrants a longer repeat and memory snapshot comparison. Heap reservations, warm caches and the diagnostics buffers can all affect these counters. No forced collections or automatic leak verdicts.

The first eight polls of each measured cycle are reported under `transitionCpuHitches`. This keeps expensive load and camera setup visible separately from the stable sample window. Native timings arrive late and can include the preceding lobby. Repeated spikes in this window warrant a targeted Unity Profiler capture. They do not by themselves identify the cause. A missing frame breaks a measured hitch streak.

Use [the diagnostic comparison command](../Diagnostics/README.md#normal-speed-verification) to check seats.csv against a worker run with matching starts, tick and rules. Failed or incomplete player runs keep their raw evidence and cannot pass that comparison.
