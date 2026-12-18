# Offscreen Watch AI vs AI diagnostics

On macOS with Unity 6000.7.0f1, use a clean disposable checkout. From its root, with no other editors, players or heavy jobs running, use the isolated launchers in order.

```sh
Crossing/Tools/editor.sh diagnostics
benchmark/run-comparison.sh --watch --output /private/tmp/watch-overview-01 --cycles 3 --ticks 150
benchmark/run-comparison.sh --watch --output /private/tmp/watch-west-01 --cycles 3 --ticks 150 --view west
```

The development-only build lives in Crossing/Builds/Diagnostics. Never install or distribute it. Rebuild after source changes. Supply a new absolute output path each time. Run the fabricated analyzer checks separately with `python3 -B Crossing/Tools/test_watch.py`.

The defaults select seed 68231, wide map, start pair 0, west FarShore, standard rules, free placement and both bots under fog. To repeat a case use its `--seed`, combined `--starts`, `--west` and optional `--compact`. The views are `all` for the overview and `west` or `east` for an individual command camera. Confirm the board code, starts, effective rules and player build in player.txt before comparing. A matched scenario is not proof of identical state across .NET and Unity runtimes.

The real observer updates at requested 1× and feeds a 1440 × 900 camera texture with Metal and audio off. The runner leaves the match, waits 30 lobby frames and reopens in one process. It discards one warm-up cycle from summary.json. The ceiling defaults to 600 seconds, adjustable via `--timeout`. Measure short windows first. After 32,768 frames per cycle the bounded frame buffer must flush midrun, so use longer runs only for soak investigation. An early winner invalidates the requested window. The tool checks actual camera completions.

Read frames.csv alongside summary.json. Native CPU, main thread, render thread and GPU samples are deduplicated by engine timestamp. Missing or sparse readings are unknown. Rendering counters can be unavailable in release builds. Poll frames are later than the original measured frames, so use windows rather than attributing a spike to an individual tick. Tick throughput is independent of presentation rate. No displayed FPS or player input latency is measured.

memory.csv records Unity allocated and reserved bytes, used Mono memory and collection counts. Compare equivalent idle points over repeated runs. A persistent rise warrants a longer repeat and memory snapshot comparison. Heap reservations, warm caches and the diagnostics buffers can all affect these counters. No forced collections or automatic leak verdicts.

The first eight polls of each measured cycle are reported under `transitionCpuHitches`. This keeps expensive load and camera setup visible separately from the stable sample window. Native timings arrive late and can include the preceding lobby. Repeated spikes in this window warrant a targeted Unity Profiler capture. They do not by themselves identify the cause. A missing frame breaks a measured hitch streak.

Use [the diagnostic comparison command](../Diagnostics/README.md#normal-speed-verification) to check seats.csv against a worker run with matching starts, tick and rules. Failed or incomplete player runs keep their raw evidence and cannot pass that comparison.
