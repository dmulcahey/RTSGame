# Performance investigation

Diagnose missing work promptly. Follow the current commission for [joined functional qualification](../../crossing-playtest/SKILL.md#interpret-the-result) before tuning or population increases. Use the root and fresh case directories from [diagnostic worker setup](cases.md#prepare-a-diagnostic-worker). Use separate runs for Core, the native host and Unity. Do not run compilers, editors, profilers or other heavy workloads alongside timed comparisons. Check that owned processes exit afterward and preserve unrelated sessions.

## Measure a rendered problem

On a clean isolated checkout with the [pinned Editor](../../../../Crossing/ProjectSettings/ProjectVersion.txt) and Metal, build the dedicated batch player. The build may regenerate project assets. Never replace the installed game or reuse the release player.

```sh
Crossing/Tools/editor.sh diagnostics
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/core" -- --ticks 150 --speed 10
benchmark/run-comparison.sh --watch --cycles 3 --ticks 150 --view all --output "$cases/render"
Crossing/Tools/python.sh Crossing/Diagnostics/compare.py --rendered "$cases/core" "$cases/render"
```

Repeat with `--view west` or `east` for a command view in another directory. Keep the same seed, start pair, board width, quality and resolution. Unity uses `--west FarShore` or `Custodians` and a presence-only `--compact` flag. The worker uses numeric flags. Match the actual terminal tick and both seat reports in seats.csv. An overshoot or missing camera invalidates the comparison. Match the board code, west faction, viewpoint and start pair in `player.txt`. Check the [effective rules](../../../../Crossing/Diagnostics/README.md#normal-speed-verification), survey identity and occupied layout. Require the worker’s `case.json` field `rulesDigest` to match `rules` in `player.txt`. The comparator rejects missing or different rules digests. A matching packet pair cannot establish hidden cross-runtime equality.

- Read player.txt, unity.log and summary.json. Match the actual ARM64 backend, Metal device, graphics threading mode, worker count and output configuration. A fixed run leaves ordinary settings untested. Compare clean defaults on the same inputs using the [Watch configuration check](../../../../Crossing/Tools/Watch.md#compare-clean-defaults). Keep the [staged roster checks](../../../../Crossing/Tools/Watch.md#live-cycles) separate from ordinary lobby evidence. Check actual camera completions and positive unique timing coverage. Under 90 percent coverage, leave the reported metric unknown. Use Unity Profiler and Frame Debugger for attribution and Instruments or a Metal capture where needed. Profile separately from the baseline.
- Compare transition CPU hitches during the first eight polls with steady-frame medians, tails, longest streak and peaks. Check `transitionCpuCoverage` separately. All eight transition polls must be valid to clear 90%. A missing or duplicate timestamp breaks a streak. Reject traces with missing, duplicate or reordered pollFrame rows inside a measured cycle. Each timestamp is credited only once, including warm-up. Frame timings arrive late. An opening spike may include lobby work. Inspect the native timestamp and adjacent frames in frames.csv. Do not assign a delayed spike to the current tick. A 33.33 ms crossing is a diagnostic lead. Offscreen runs cannot prove displayed FPS.
- Read memory.csv at equivalent idle stages after warm-up. Compare allocated, reserved and managed bytes reported by Unity separately. Look for sustained increases across repeated cycles and compare fresh processes with longer real-time sessions. Check collection counts and checkpoint allocations separately. A rise or plateau alone cannot establish or exclude a leak. Confirm retained objects with matched snapshots outside timed runs.

## Separate network response from rendering

To check individual and group orders in a real offscreen player, follow the [Watch field controls](../../../../Crossing/Tools/Watch.md#ordinary-live-matches) with `--verify-field-orders`. Keep preview, server acknowledgement and offscreen completion separate.

```sh
Crossing/Tools/host.sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/host" --timeout 30 -- --host "$root/Crossing/Builds/Host/CrossingServer" --cycles 3
```

Inspect host.json for actual pads, matching reserve values, tick progression, dispatch-to-report time and resident bytes. The client process persists across fresh hosts. Progress counts acknowledgements. Latency includes polling and excludes physical input and presentation. Hosts draw their own starts. Measure a fresh repeat instead of exact replay.
