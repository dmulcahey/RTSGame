# Watch AI vs AI diagnostics

Private development tools for macOS. The ordinary player keeps its 1×–8× slider and original rules. No server, editor or rendering is required for the first two modes. Use Python 3.10+, .NET 11 and a clean checkout. From the repository root, use new absolute output directories. The benchmark wrapper runs commands from the benchmark folder.

## First run

```sh
python3 benchmark/isolation.py dotnet build Crossing/Diagnostics -c Release
worker="$PWD/Crossing/Diagnostics/bin/Release/net11.0/Diagnostics"
cases="$(mktemp -d)"
benchmark/run-comparison.sh --verify-diagnostics --worker "$worker" --out "$cases/checks"
```

Check `verified.json` for the completed matrix. For longer comparisons add `--ticks 54000` to the last command. The suite runs sequentially. It exercises the existing observer parity, decision ordering, volley and terminal checks, compares source events with the HUD retention window, injects four failures and one legal wait, and repeats each case under the external watchdog. It then compares two live openings, a staged win and simultaneous elimination across four schedules. The strike and draw fixtures reposition guards and adjust combat rules. The independent terminal expectation is seat 0 and draw respectively.

The matrix uses the actual RidgeWatch accumulator, both AI instances and full 30 Hz ticks. It feeds synthetic elapsed time without sleeping for long comparisons. A separate ten-second opening is paced against the monotonic clock at 1× and 10×. The virtual schedules vary observation frequency. Speed 0 runs without intermediate audience reads, in groups of up to 75 steps. Speed 1 uses one tick per read, 8 uses 12, and 10 uses 15. Costs include observation, hash and logging work in achieved speed. Per-tick times measure WatchTick including source hooks, excluding report extraction, deliberate sleeping and checkpoint writes.

## Investigate a case

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/fast" -- --ticks 150 --speed 10
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/repeat" --replay "$cases/fast"
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/normal" -- --ticks 150 --speed 1
python3 Crossing/Diagnostics/compare.py "$cases/normal" "$cases/fast"
```

Choose `--seed`, combined `--starts` (west index + starts per bank × east index), `--compact 0|1`, and `--west 1` for Far Shore or `--west 0` for Custodians. Defaults are 68231, 0, 0 and 1. Standard fog rules and free placement apply. Use `--pace 0` to remove sleeps, `--interval` to select checkpoint spacing in ticks and `--lite 1` for a reduced logging comparison. Lite excludes event and order logging and intermediate report reads. It still checks state and is not a native game benchmark. A window ending without a winner is reported as a window. The harness cutoff never decides a match.

* Read report.json first. Exit 0 means passed or reproduced, 2 means a new incident and 1 indicates invalid evidence, timeout limit or replay mismatch. Replay only trusted local cases. It verifies executable hashes before using stored arguments, then compares kind, phase, last tick, exit code and available state signature. Keep the original binary and compatible runtime. Replay starts at zero.
* manifest.json identifies the worker and arguments. case.json records the resolved board, generator input, faction, start pair, rules and runtime. checkpoints.jsonl includes hashes of private reports, hidden state and the cumulative ordered command and event stream. The state hash covers instance fields including private AI memory, queues and terrain. Derived caches, transient scratch buffers and the audience queue are excluded. Event counts include multiple perspectives. Missing source serials fail verification.
* recent.json contains up to 256 recent records at the last checkpoint. worker.log keeps the last 64 KiB. Inspect the last complete checkpoint on a crash. The mapped counter records completed ticks between heartbeat writes. The external watchdog remains active even if the simulation thread stops. Adjust `--timeout` (no progress) and `--limit` (whole run) before the separator. A time limit is incomplete. A freeze cannot establish its own cause.
* Diagnostic-only controls after the separator are `--fault freeze|crash|blocked|hold|diverge`. Freeze blocks before tick 16. Crash exits abnormally. Blocked holds a paid job fixed while powered. Hold simulates grid denial. Diverge mutates health and compares field hashes before and after. The normal monitor checks for one game second without progress on the same powered training ticket. It ignores deployment waits. The comparison command reports the first differing checkpoint and category. Reduce both intervals for finer localization.

## Gameplay investigations

The [crossing-simulation skill](../../.agents/skills/crossing-simulation/SKILL.md) gives detailed workflows. A full live trace now writes audit.json at checkpoints. Run a matched control using `--audit 0` when checking instrumentation effects. The audit uses the resolved start pair and the game's actual decision and delivery paths. It adds no orders in a normal match. Reduced logging and the staged terminal checks disable this audit.

* **Opening map** checks each bank’s active home alloy, available pickup lanes, outbound travel and return to a receiver. The signed travel difference is east minus west in mm. Each worker is tested independently against the opening reservations. A reachable path alone cannot establish carrying capacity, long-term balance or naval access.
* **Economy** compares recovery from actual loads in hundredths against both cumulative delivery ledgers and their remainders, including civic rack material and campus deliveries. It flags negative balances. This does not reconcile every purchase, cancellation or refund.
* **AI and movement** count scheduled decisions and commands per bank. Four consecutive refusals of the same request, a loaded hold, or a stationary returning worker or skimmer warrant investigation. Stationarity uses the longer of one gather period or four decision intervals. The first 64 leads are retained with an omitted count. A lead alone does not fail the match. `report.json` includes the count and a fingerprint of the full audit for replay.
* **Independent controls** include `--fault map` for a detached obstruction, `--fault loop` for an invalid recurring command and `--fault credit` for corruption after a real delivery. Use `--ticks 6000 --pace 0` with the default survey. Confirm the expected cause in audit.json before interpreting exit 2. Archive the original executable separately before rebuilding, since replay checks binary identity.

For a staged ground crossing comparison on the fixed reference survey, issue each command separately. Repeat with seat 1.

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/detour" -- --route detour --seat 0
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/cut" -- --route blocked --seat 0
```

Inspect route.json. The blocked control intentionally returns 2 for the loss of every link. Verify the hold, explicit recovery after reopening and a single seven-unit delivery. The detour control requires automatic routing through the remaining middle span. The checks stage a carrier with cargo under no fog, without autonomous enemy play. Only the normal live case measures autonomous orders.

## Normal-speed verification

Follow [the offscreen build instructions](../Tools/Watch.md). For the default case these commands compare both ordinary private seat packets at the final tick of every measured Unity cycle to the fast worker above.

```sh
Crossing/Tools/editor.sh diagnostics
benchmark/run-comparison.sh --watch --cycles 3 --ticks 150 --output "$cases/render"
python3 Crossing/Diagnostics/compare.py --rendered "$cases/fast" "$cases/render"
```

A mismatched tick or missing capture invalidates the comparison. Serialized views alone cannot establish hidden cross-runtime state equality. The player has an initial warm-up then repeated load, play, leave and idle cycles. Use native CPU frame spikes over 33.33 ms and longest streak, draw counts, collection deltas and idle memory trends as investigation leads. Missing GPU coverage stays unknown. Confirm leaks using matched snapshots and retention paths, separately from timing. The offscreen player does not measure displayed FPS.

For the actual native server and two loopback clients, build with the project prerequisites and run separately.

```sh
Crossing/Tools/host.sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/host" --timeout 30 -- --host "$PWD/Crossing/Builds/Host/CrossingServer" --cycles 3
```

Read host.json for each actual starting pair, order acknowledgement intervals and host/client memory. Each host is fresh. The client process persists. Progress here counts acknowledgements. The normal server draws its own starts, so host mode is excluded from exact replay. These timings include polling and exclude presentation. No installation or network exposure beyond loopback is needed.

For the independent controls run `python3 -B -m unittest discover -s Crossing/Diagnostics` and `python3 -B Crossing/Tools/test_watch.py` outside timing windows.
