---
name: crossing-simulation
description: Record, restore, branch and verify The Crossing's authoritative scenarios. Investigate preserved failures, AI, gameplay and historical diagnostics in RTSGame.
---

# Investigate a simulation

For [terrain changes](../../../AGENTS.md#world-generation), regenerate affected gameplay data and controls from the same production survey. Test traversal, clearing, construction, resource access, sight and elevated fire on legal and blocked approaches. Check AI choices and opportunity for both seats, including asymmetric terrain. Compare equivalent workloads and distinguish intended rule changes from regressions. Exercise multiplayer, saves and replay.

Start with the tracked case, commands and expected outcome. [Commit every game or simulator recording and companion used by a test](../../../Crossing/Tests/SCENARIOS.md#track-test-inputs) with its verified recipe. Verify origin and decoded contents before staging, then review the exact staged change. Actual game captures are valid project inputs; keep unnecessary run output out of Git. Preserve each original failure until its regression is proved. Use the [saved preparation workflow](../../../Crossing/Tests/SCENARIOS.md#choose-and-maintain-a-saved-preparation) for each new or materially affected gameplay case with costly, repeatable setup that can be separated from the behavior under test.

Prefer recorded production gameplay for reproduction. When no history exists, use the [offscreen game and Admin recipes](../../../Crossing/Tests/SCENARIOS.md#declare-the-behavior-you-want-to-test). Verify the legal [setup, commissioning and receiver](references/gameplay.md#verify-a-working-economy), active controller, seat grants, tick and applied-command cursor before diagnosing a stall. Label staging and invalid controls. Assert outcomes independently.

For a local continuation, use [a recording checkpoint](../../../Crossing/Tests/SCENARIOS.md#run-a-first-case) to keep the seed and staging label. Fork a verified history when the test needs earlier inputs. Never infer legal play from raw state bytes.

## Choose the smallest check

Run from `Crossing` in a complete owned [development checkout](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) with project Python and .NET 11. Choose fresh absolute paths outside the copy for `out` and `new`. Batch and dispatcher output directories must be absent.

| Goal | Command |
| --- | --- |
| Find registered suite keys and host requirements | `Tools/scenario.sh list --json` |
| Run one bounded local suite | `Tools/scenario.sh suite BOARD_LIBRARY` |
| Run independent suites | `Tools/scenario.sh batch --out "$out" BOARD_LIBRARY LAYOUT` |
| Compare the recorded position and layout against a sealed receipt | `Tools/check.sh targeted scenario-examples --out "$out"` runs the [ordered workflow](../../../Crossing/Tests/SCENARIOS.md#run-a-first-case), including both schedules. |
| Retry the first failure in plan order | `Tools/scenario.sh batch --retry "$receipt" --first --out "$new"` |
| Plan mixed checks | `Tools/check.sh targeted BOARD_LIBRARY skill-shell --plan` |
| Run the `BOARD_LIBRARY` and `skill-shell` checks | `Tools/check.sh targeted BOARD_LIBRARY skill-shell --out "$out"` |
| Select by changed source | `Tools/check.sh targeted --changed Crossing/Assets/Core/RidgeFormation.cs --plan` with each repository path supplied separately |
| Exercise legal command combinations | `Tools/scenario.sh batch --out "$out" LEGAL_EXPLORE SIGHT_SHOT` |
| Inspect quick checks | `Tools/check.sh quick --plan` |
| Compile affected managed targets | `Tools/check.sh preflight --target checks --target server` |

Use exact `key` values from the suite list. Discovery lists registered suites only. Even `list`, `replay` and dispatcher planning can build Checks.dll. `skill-shell` checks local links, Markdown headings and shell syntax in tracked or explicitly staged guides without running the examples. Use the dispatcher for reviewed [scenario recipes](../../../Crossing/Tests/SCENARIOS.md). Check availability in [project checks](../../../Crossing/README.md#project-checks) and keep Markdown out of execution.

[Project checks](../../../Crossing/README.md#project-checks) and [batches](../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch) schedule independent work automatically. On `scenario.sh batch` and `check.sh` profiles, use `--jobs N` to cap submissions or `--jobs 1` for serial reproduction. An inherited ordinary reservation serializes nested work. Let launchers request admission directly. Keep dependent steps in one case. Matching builds are reused. Only `scenario.sh batch` accepts `--no-build` here. If it refuses stale inputs, omit it to rebuild. For `--compare` preserve the exact ordered cases, arguments and inputs. Resolve relative inputs from the same working directory in both runs. Use the absolute launcher path when the cases run outside `Crossing`. `BOARD_LIBRARY` draws fresh private geometry, so compare a replay on the same recording when exact outcomes must match. Check build and harness identity separately. For native suites verify the matching `Tools/host.sh` helper first. Only add `--allow-native 1` to trusted batches, dispatches or regressions.

When a measurement delays admission, set [`--wait SECONDS`](../../../Crossing/Tools/Scheduling.md#run-and-diagnose) on the profile, preflight or batch. Each request gets that wait, including build preparation. Keep `--timeout` for command execution on profiles and batches.

Review the affected owners and their authorized checks. Keep `--changed` and replace `--plan` with `--out "$run"` to execute the local selection. Report held official coverage separately. A plan, a blocked prerequisite or a missing case cannot count as a pass.

The complete Stage check suite, `integration`, `full` and [official suites](../../../Crossing/Tests/Checks.cs) including `SCALE` require an explicit official release commission, sealed release inputs and `--purpose official`. This also applies to retries. Keep them out of [local delivery](../crossing-release/SKILL.md).

For affected multiplayer contracts, inspect the recording’s participant IDs, teams, banks, factions and controllers. Verify every authorized perspective and reject a viewer outside the roster. Preserve paired behavior. Verify transfers, revoked authority, refusal and rejoin on real third and eighth peers. [Staged rosters](../../../Crossing/Tools/Scale.md#use-a-private-active-roster) alone cannot prove control. For a commissioned full roster qualification use `Tools/scenario.sh batch --out "$cases/roster" ROSTER_FFA ROSTER_TEAMS ROSTER_SITES ROSTER_AVAILABILITY ROSTER_AI_ORDERS ROSTER_WIRE`; otherwise select affected checks. For the affected claims or full qualification, check three-seat free play for third-seat victory and independent knowledge; verify eight legal starts, every private report, denied access and the refusal when only seven sites fit. Use the host’s validated deployment for successful starts. Reserve hand-authored invalid placements for rejection tests.

## Change a rule or limit

Inspect [host and device catalogues](../../../Crossing/Tests/SCENARIOS.md#inspect-rules-and-device-settings) first. Use `Tools/scenario.sh rules --key capacity` for the authoritative bounds and `Tools/scenario.sh local-settings` for local controls. Verify the exact preset digest at replay. Keep rule scope, commitments and defaults stable when increasing storage. Extend the [capacity checks](../../../Crossing/Tools/Scale.md#verify-capacity-across-systems) for every new reader. Reject a too-small consumer, exercise the last legal and first rejected slots and replay a busy control. Keep larger private `ACTIVE_SCALE` trials out of player builds.

## Start from a private position

Use [Capture issue or Create test from here](../../../Crossing/README.md#capture-a-problem-or-make-a-test) for a settled solo, saved replay or local AI Watch position. Watch freezes the local cursor for the capture. Choose a seat first for imports or tests. Full is developer evidence, not a seat-authorized observation. Keep `issue.json`, `match.rcm` and any `steps.json` together. Use the [captured position workflow](../../../Crossing/Tests/SCENARIOS.md#investigate-a-captured-position) for exact commands. Query a visible field with `replay --why` for one seat and uninterrupted sighting. Observe the linked window limits and preserve the last observer cut and applied count. Treat `PrecedingOrder` as context. Check `ConfirmedCause` before attributing the change.

Use `--import-issue` on a player-seat capture to create a verified private index. Run supplied expectations separately. For a stall, match the import’s `flight` summary to frames in `issue.json`. For local AI Watch and saved replays inspect frame gaps, distinct pressure readings and the applied cursor. Only match command intervals to the same march sequence when solo command clocks are present. With a private position index, `Tools/python.sh Tools/positions.py "$index" --find shot` checks identities. Verify a named seat position with `--verify "$new"`. Use `--extract "$clip" --lead 2` to isolate the last two ticks for a fast repeat. Compare the compact batch and original digests, then replay the original after changing code. Search results and intended assertions alone establish no behavior.

## Reproduce and correct

When several cases fail, group them by the first failing assertion and its inputs. Reproduce one instance per suspected cause. Keep each case through correction and rerun every affected case. Turn the smallest legal reproduction into a [scenario assertion](../../../Crossing/Tests/SCENARIO-STEPS.md) or focused test. Check that it fails for the original reason and passes both the fix and a nearby valid control.

1. Inspect `firstFailure` in a sealed `receipt.json`, then that case's `output.log` and [linked bundles](../../../Crossing/Tests/SCENARIOS.md#investigate-a-failed-run). Read `failure.json` or `review.json`, expected and actual observations, last live tick, applied count and recent events. Keep the last valid checkpoint. Inspect related histories separately and flag unknown attribution. Retry only sealed completed general batches. After interruption use the documented exact saved-preparation resume where supported; otherwise rerun the general batch into fresh output.
2. `verify` checks replay fingerprints. Restore with `Tools/scenario.sh replay "$match" --at "$tick"`. Choose `--applied` from archive start or `--inputs` within the tick. Confirm the returned cursor, especially while paused. Compare filtered views when visibility matters. [Watch](../../../Crossing/Tools/Watch.md) accepts the in-tick count. For [replay work](../../../Crossing/Tests/SCENARIOS.md#investigate-a-captured-position), compare `--work-from` outputs and inspect the actual load and validation counts. `RestoredTick` alone can miss earlier observation work.
3. With 90 recorded ticks remaining, use an existing private directory `$private` and a fresh filename for the control. Run `Tools/scenario.sh fork "$match" --at "$tick" --applied "$applied" --ticks 90 --ai recorded --output "$private/control.rcm"` from the restored cursor. Compare fresh AI or `--ai none` from the same state. Change one choice. With the [current steps format](../../../Crossing/Tests/SCENARIO-STEPS.md), `run` follows the recording until an order or explicit `ai` selection. Use legal commands and bounded waits. Compare compatible march preparation as well as outcomes with `SHARED_ROUTE` and `CONTROLLER_INPUTS`. Keep specialized assertions in C# and label staging. Managed tests capture automatically. Set an absolute private `CROSSING_RECORD_DIR` for development hosts. A seed alone cannot recover past commands.
4. Use `Tools/scenario.sh regress "$bundle" --output "$new"` for a pinned suite (`managed.json`) or a declarative case with `baseline.json` or `review.json`. For source errors (`failure.json` names `source`), rerun `Tools/scenario.sh verify "$bundle/original.rcm"` and inspect any verified prefix.
5. If a format or rule has been replaced, confirm the retired input is rejected without modification. Recreate the case with current gameplay and Admin operations. Keep independent expectations and check intentional rule changes before recording a fresh baseline.

For a paid order, use the actual tick and applied-command cursor from a current recording. Confirm payment once, the obstructed exit and a single deployment after release. Exercise the blocked-exit control separately when the recording lacks that condition.

Use `HISTORY_HOST` to compare an eight-seat recording with the native server. It checks the final state and each seat’s packet digest, then requires rejection of a corrupted recording. Match the server and player capacity profiles before comparing larger workloads.

Use `TIMELINE` and `ARCHIVE_ASYNC` for historical views and asynchronous save boundaries. Pair `WORLD_PUBLICATION` with `REPORT_DEMAND` to check work and perspective isolation. For live controls, follow [the Watch procedure](../../../Crossing/Tools/Watch.md#ordinary-live-matches).

For independent failures inspect `causes` in the check summary or `failureGroups` in a Watch batch. Distinguish scheduler admission (`queue_s`) from execution (`run_s`). Discard a proposed reduction if it changes the failure signature, viewer or command legality. Preserve the original input.

## Decide what passed

`--expect "$previous"` detects missing names from a prior plan’s inventory. Selections and outcomes can still differ. Compare the intended ordered `selected` list with `results.json` keys and statuses, including any documented prerequisite. Check batch results against the full planned workload. Reuse receipts only for matching exercised dependencies, build, harness, rules, map, seed, inputs and assertions. Report the first failure, smallest control and unresolved coverage.

Use [worker setup and replay](references/cases.md), [gameplay tracing](references/gameplay.md), [detector controls](references/discovery.md) or [detector certification](references/certification.md) as needed. Isolate measurements with `../benchmark/run-comparison.sh`. Follow the current commission for [joined functional qualification](../crossing-playtest/SKILL.md#interpret-the-result) before tuning or population increases. Separate [native timing](references/performance.md) from [official long surveys](references/trends.md).
