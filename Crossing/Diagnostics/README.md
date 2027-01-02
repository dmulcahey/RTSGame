# Watch AI vs AI diagnostics

Private development tools for macOS. The ordinary player keeps its 1×–8× slider and original rules. No server, editor or rendering is required for the first two modes. Use the [project Python environment](../Tools/dependencies/README.md), .NET 11 and an owned [development checkout](../Tools/dependencies/README.md#use-a-disposable-workspace). Run from the checkout root with fresh absolute output directories; use a sealed copy for the specifically commissioned release proof. The benchmark wrapper runs commands from the benchmark folder.

## First run

[Prepare a diagnostic worker](../../.agents/skills/crossing-simulation/references/cases.md#prepare-a-diagnostic-worker) with the shared preflight. For an existing case reuse its trusted original worker, adjacent files and recording intervals. Keep `root`, `worker`, `cases` and the private `CROSSING_RECORD_DIR` in the same shell. Follow each live case’s `recording.json` to the separate archive or failure folder.

For local diagnosis, start with a [focused case](../../.agents/skills/crossing-simulation/references/cases.md#reproduce-a-symptom). The launcher accepts up to 12,600 ticks of requested work, counting all cases and potential automatic replays. Longer work and the complete verification matrix below require an explicit official release commission. Run the launcher from the unmodified sealed release copy with the matching worker. Supply `--purpose official` again for any long replay or interrupted run. A saved plan grants no authority. Follow the current commission for joined functional qualification and later measured tuning or population increases.

```sh
benchmark/run-comparison.sh --verify-diagnostics --purpose official --worker "$worker" --out "$cases/checks"
```

Check `verified.json` for the completed matrix. For a longer comparison change the output to `--out "$cases/checks-long"` and add `--ticks 54000`. The suite runs sequentially. For the standard lobby opening, check the `denied` rows in `$cases/checks/lobby-wait/report.json`. A row with `reason` equal to `project` and positive `remaining` records a legal wait for an unfinished project.

The suite exercises the existing observer parity, decision ordering, volley and terminal checks, compares source events with the HUD retention window, challenges the detectors with injected faults and a legal wait, and repeats those cases under the external watchdog. It then compares two live openings, a staged win and simultaneous elimination across four schedules. The strike and draw fixtures reposition guards and adjust combat rules. The independent terminal expectation is seat 0 and draw respectively.

The matrix uses the actual RidgeWatch accumulator, both AI instances and full 30 Hz ticks. It feeds synthetic elapsed time without sleeping for long comparisons. A separate ten-second opening is paced against the monotonic clock at 1× and 10×. The comparison matrix passes `--observe 1` at every speed. Each advance requests one audience read. Speed 0 groups up to 75 ticks. At the current tick rate, speeds 1, 8 and 10 group up to 1, 12 and 15 ticks respectively. Stops at checkpoints or match end can shorten a group. Costs include observation, hash and logging work in achieved speed. Per-tick times measure WatchTick including source hooks, excluding report extraction, deliberate sleeping and checkpoint writes.

## Prove detection and search for new issues

Use these complete detector and discovery runs only for an explicitly commissioned official release. Build the worker from the same sealed inputs. Each command needs a fresh output directory.

```sh
benchmark/run-comparison.sh --scorecard --purpose official --worker "$worker" --out "$cases/proof"
benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$cases/search" --count 8 --ticks 126000 --speed 0 --replay-top 3
```

* **Detector proof** — Read `scorecard.md` and `scorecard.json`. Follow the [certification gates](../../.agents/skills/crossing-simulation/references/certification.md). Require all target checks, quiet controls, edge cases and replays. The verification suite also runs a separate injected exception batch. The normal checks see gameplay or watchdog observations. The grader checks the actual injection receipt against the reported symptom and its replay. Inspect both the clean opening and a legitimate power interruption for false alarms. A missed trigger provides no evidence of detection.
* **Batch** — `plan.json` records deterministic seeds, widths, opening ordinals and faction swaps. Each survey resolves the ordinal against its own paired choices. Compare the requested and occupied openings in `case.json` before pairing results. Each case starts a fresh worker without injected faults. Speed 0 runs without sleeps. Nonzero speeds use wall pacing. An odd count leaves one unpaired case. For an interrupted batch, reuse the original worker and run `benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$cases/search" --resume` with no workload overrides. A completed resume only rechecks retained case and replay receipts. It starts no worker and cannot fill missing evidence.
* **Triage** — Start with `summary.md` or inspect `summary.json` for affected cases and representative evidence. P1 incidents precede P2 leads. Replay targets distinct representative cases. Reproducing a lead confirms recurrence, leaving its cause open. Discovery can exit successfully with incidents. Check `progress.json` for incomplete work and failures.
* **System coverage** — `registry.json` maps activity signals to units, scenarios and available checks. Coverage aggregates passing original cases including tick windows. Consult each case’s `coverage.json` for first ticks and counts. An `exercised` row records activity. An `unexercised` row has valid coverage with no activity. `unknown` means the available cases cannot settle exposure. `uninstrumented` means Core lacks a signal for this system. Use a probe that observes the relevant behavior. Only direct evidence can establish incompatibility on a named target. Activity alone cannot certify correctness. Use the [discovery workflow](../../.agents/skills/crossing-simulation/references/discovery.md) for missing coverage, retention and investigation steps.

## Screen for unusual behavior

Ordinary batches now check post-warm-up tick budget misses, persistent managed and resident growth, delivery droughts and extended quiet periods. Compare five-minute openings within each width and west faction. Review faction swaps for geography and directional sweeps. See [thresholds, sample requirements and follow-up](../../.agents/skills/crossing-simulation/references/trends.md). These screens are advisory.

The default rotation keeps 16 completed recordings. Each survey below reserves its own pool for 20 cases and up to three replays. Preserve those directories with the results.

```sh
CROSSING_RECORD_DIR="$cases/survey-records" CROSSING_RECORD_KEEP=23 \
benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$cases/survey" --count 20 --ticks 126000 --keep compact
CROSSING_RECORD_DIR="$cases/repeat-records" CROSSING_RECORD_KEEP=23 \
benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$cases/survey-repeat" --count 20 --ticks 126000 --baseline "$cases/survey"
```

A baseline pins comparable original costs and workload identities. For a different build archive its original worker first. A gameplay replay can match even if noisy measurements do not recur. Population findings appear separately because replay adds no independent sample. Current case seals bind the manifest, inputs, results and uncompressed checkpoint stream. Start a new batch with a sealed reference if a saved baseline snapshot lacks those file seals.

The scorecard includes `discovery/proof.json`. It separately runs bounded `--fault slow|retain|drought` cases with full live tracing and synthetic population checks. The [certification workflow](../../.agents/skills/crossing-simulation/references/certification.md) explains how to interpret their scope. Keep diagnostics and injected faults out of production.

## Investigate a case

The public board identifies terrain. Each new match also draws private deposit locations and yields. For a clock comparison, use `--same-opening` with the same worker and case inputs. Set `CROSSING_RECORD_DIR` to the same absolute private directory for the worker and player. `--replay` repeats the recorded arguments and checks the outcome. Keep the private scenario store available through both runs. `opening.json` references the validated production origin in `probe/openings` under the recording root. A missing or changed origin invalidates the comparison. Retain the recording and runnable comparison artifacts through the last dependent case and independent review.

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/fast" -- --ticks 150 --speed 10
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/fast-replay" --replay "$cases/fast"
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/normal" --same-opening "$cases/fast" -- --ticks 150 --speed 1
Crossing/Tools/python.sh Crossing/Diagnostics/compare.py "$cases/normal" "$cases/fast"
```

Use `--lobby 1` for the ordinary coastal roll on a live case. Without it, the worker generates the diagnostic board. Choose `--seed`, `--starts`, `--compact 0|1`, and `--west 1` for Far Shore or `--west 0` for Custodians. Defaults are 68231, 0, 0 and 1. `--starts` selects a zero-based paired draw. Values at or above `pairedDraws` fail. For batch sampling use `--ordinal` alone to cycle through this survey’s draws. Compare `requested` with the occupied `starts` in `case.json` and match the full blueprint and effective rules before comparing opening behavior. Use `--pace 0` to remove sleeps, `--interval` to select checkpoint spacing in ticks and `--lite 1` for a reduced logging comparison. Intermediate audience reads default off. Request them with `--observe 1`. Lite rejects that option and skips event and order logging. It still checks state and is not a native game benchmark. A window ending without a winner is reported as a window. The harness cutoff never decides a match.

* Read report.json first. Exit 0 means passed or reproduced, 2 means a new incident and 1 indicates invalid evidence, timeout limit or replay mismatch. Replay only trusted local cases. It verifies executable hashes before using stored arguments, then compares kind, phase, last tick, exit code and available state signature. Keep the original binary and compatible runtime. Replay starts at zero.
* `case.json` records `rate` from the simulation and the effective `observe` flag. In `result.json`, `projection` reports calls, elapsed milliseconds and calling-thread allocations for intermediate reads, private views, packet checks and complete checkpoints. `CheckpointsIncludingSeats` already includes `SeatViews` and `PacketChecks`. Avoid adding those costs twice. Even without intermediate reads, checkpoints verify all seats. Check worker behavior separately from packaged player performance.
* manifest.json identifies the worker and arguments. case.json records the resolved board, generator input, faction, start pair, rules and runtime. checkpoints.jsonl includes hashes of private reports, hidden state and the cumulative ordered command and event stream. The state hash covers instance fields including private AI memory, queues and terrain. Derived caches, transient scratch buffers and the audience queue are excluded. Event counts include multiple perspectives. Missing source serials fail verification.
* recent.json contains up to 256 recent records at the last checkpoint. worker.log keeps the last 64 KiB. Inspect the last complete checkpoint on a crash. The watchdog reads the completed-tick counter between heartbeat writes. The external watchdog remains active even if the simulation thread stops. Adjust `--timeout` (no progress) and `--limit` (whole run) before the separator. A time limit is incomplete. A freeze cannot establish its own cause.
* Diagnostic-only controls after the separator are `--fault freeze|crash|exception|blocked|hold|diverge`. Freeze blocks before tick 16. Crash exits abnormally. Exception throws inside WatchTick, preserving the last completed tick, type, site and private stack in exception.json. Setup and recording errors stay invalid. Blocked holds a paid job fixed while powered. Hold simulates grid denial. Diverge raises health above the actor’s maximum. Use `--trigger` to set the earliest eligible tick and check `injection.json` for the first actual trigger. The monitor flags a full game second without progress on the same eligible training ticket. For deliberate pauses it records the reason in `report.json` under `denied`. Only a power denial satisfies the grid control. A project prerequisite, service mode, cooling, offline time or an obstructed assembly lot can also pause production. Deployment has its own clock. The comparison command reports the first differing checkpoint and category. The comparator validates the full schedule. Add `--fields 1` on both sides for field hashes at each checkpoint. This increases disk use. Reduce both intervals for finer localization.

## Gameplay investigations

The [crossing-simulation skill](../../.agents/skills/crossing-simulation/SKILL.md) gives detailed workflows. A full live trace now writes audit.json at checkpoints. Run a matched control using `--audit 0` when checking instrumentation effects. The audit uses the resolved start pair and the game's actual decision and delivery paths. It adds no orders in a normal match. Reduced logging and the staged terminal checks disable this audit.

* **Opening map** checks each bank’s active home alloy, available pickup lanes, outbound travel and return to a receiver. The signed travel difference is east minus west in mm. Each worker is tested independently against the opening reservations. A reachable path alone cannot establish carrying capacity, long-term balance or naval access.
* **Economy** compares recovery from actual loads in hundredths against both cumulative delivery ledgers and their remainders, including civic rack material and campus deliveries. It flags negative balances. This does not reconcile every purchase, cancellation or refund.
* **AI and movement** count scheduled decisions and commands per bank. Four refusals of the same request on distinct ticks without an intervening acceptance, a loaded hold, or a stationary returning worker or skimmer warrant investigation. Stationarity uses the longer of one gather period or four decision intervals. A release restarts the stationary window. Keep the first 64 advisories, count omissions and preserve hard ledger errors separately from the advisory limit. A lead alone does not fail the match. `report.json` includes the count and a fingerprint of the full audit for replay.
* **Independent controls** include `--fault map` for a detached obstruction, `--fault loop` for an invalid recurring command and `--fault credit` for corruption after a real delivery. Use `--ticks 6000 --pace 0` with the default survey. Map and credit should produce incidents. Loop should produce a repeated-refusal lead in audit.json even with exit 0. Archive the original executable separately before rebuilding, since replay checks binary identity.

Set `seat=0` and run the detour first. Verify the occupied approach, loaded crossing, receiving face and credited delivery before running the cut. If the route premise fails or remains unresolved, preserve the opening and hold that pair without redrawing. Repeat for `seat=1` in fresh directories.

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/detour-$seat" -- --route detour --seat "$seat"
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/cut-$seat" --same-opening "$cases/detour-$seat" -- --route blocked --seat "$seat"
```

A missing or changed opening or mismatched seat invalidates the comparison. Check the occupied route and receiving face in `route.json` and compare the known and physical passage masks. An incomplete search leaves isolation unproven. The blocked control returns 2 on the expected `blocked-return` incident. Verify the safety hold and explicit recovery after reopening. The detour case must reroute automatically over the commissioned span. Both cases must deliver the seven-unit load exactly once. Account separately for any matching civic rack debit and credit. The checks stage a carrier with cargo under no fog, without autonomous enemy play. Only the normal live case measures autonomous orders.

## Normal-speed verification

Follow [the offscreen build instructions](../Tools/Watch.md). Use the Standard live worker case from [the worker comparison](#investigate-a-case). Pin the private draw and initial state before either controller acts. Compare both private seat packets at the final tick of every measured Unity cycle. Keep each declared participant, viewpoint and terminal outcome bound to the recording. Compare [private roster workloads](../Tools/Watch.md#live-cycles) to their own Full and per-seat references. Independent fresh games still draw their own deposits.

```sh
Crossing/Tools/editor.sh diagnostics
benchmark/run-comparison.sh --watch --seed 68231 --starts 0 --west FarShore --same-opening "$cases/fast" --cycles 1 --ticks 150 --output "$cases/render"
Crossing/Tools/python.sh Crossing/Diagnostics/compare.py --rendered "$cases/fast" "$cases/render"
```

For the [15-minute 8× lobby cycle](../Tools/Watch.md#live-cycles), run the commissioned worker first. Use that case for the [matching player run](../Tools/Watch.md#live-cycles) before comparing the two outputs. The worker advances with synthetic elapsed time and no sleeps. Compare final state separately from throughput.

```sh
benchmark/run-comparison.sh --diagnostics --purpose official --worker "$worker" --out "$cases/lobby" -- --lobby 1 --speed 8 --pace 0 --ticks 27000
# Run the corresponding live-8x player command in Watch.md here.
Crossing/Tools/python.sh Crossing/Diagnostics/compare.py --rendered "$cases/lobby" "$evidence/live-8x"
```

Require `rulesDigest` in the worker’s `case.json` to match `rules` in Watch’s `player.txt`. Keep historical Classic cases (50 mobile units per side, five queued per site) with their original workers and receipts. A missing or mismatched digest, tick or capture invalidates current parity. Serialized views alone cannot establish hidden cross-runtime state equality. The player has an initial warm-up then repeated load, play, leave and idle cycles. Use native CPU frame spikes over 33.33 ms and longest streak, draw counts, collection deltas and idle memory trends as investigation leads. Missing GPU coverage stays unknown. Confirm leaks using matched snapshots and retention paths, separately from timing. The offscreen player does not measure displayed FPS.

For the actual native server and two loopback clients, build with the project prerequisites and run separately.

```sh
Crossing/Tools/host.sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/host" --timeout 30 -- --host "$PWD/Crossing/Builds/Host/CrossingServer" --cycles 3
```

Read host.json for each actual starting pair, order acknowledgement intervals and host/client memory. Each host is fresh. The client process persists. Progress here counts acknowledgements. The normal server draws its own starts, so host mode is excluded from exact replay. These timings include polling and exclude presentation. No installation or network exposure beyond loopback is needed.

## Independent controls

From `Crossing` in the sealed copy, [plan the checks](../README.md#project-checks) outside timing windows.

```sh
Tools/check.sh targeted Diagnostics/test_*.py Tools/test_watch.py --plan
```

Confirm that `selected` includes every Diagnostics test module and `Tools/test_watch.py`. Repeat the command with `--out "$cases/controls"` in place of `--plan` for a fresh run. Compare the ordered selection with `$cases/controls/plan.json` and require exactly those keys with status 0 in `$cases/controls/results.json`. Run the scorecard and timed checks separately.
