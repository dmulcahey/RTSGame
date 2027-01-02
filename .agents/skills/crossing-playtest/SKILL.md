---
name: crossing-playtest
description: Verify The Crossing player interactions, AI orders, fog and observer changes using isolated offscreen captures, retained reports and negative controls.
---

# Prove a player path

Start with the acceptance question and last comparable failure. Start game-asset work and assembled visual reviews with [mesh intake](../crossing-atlas-mesh/SKILL.md#choose-the-task). For HUD and control tasks use [player UI](../crossing-player-ui/SKILL.md). Keep saves and active sessions untouched. Use offscreen drivers under [player memory safety](../../../Crossing/Tools/Scheduling.md#player-memory-safety). Leave the desktop, cursor, keyboard and clipboard alone.

## Choose the evidence

| Question | Evidence |
| --- | --- |
| Can the player issue the order? | Follow the visible control and projected pick through preview, request, host decision, displayed acknowledgement and world state. |
| Was it paid once? | Check reservation, access, debit, interruption, refund, blocked exit and eventual deployment. Challenge with a retry and a refusal. |
| Did the AI decide? | Trace filtered observations and autonomous commands from a real opening. Label staging, direct orders and idle opponents. |
| Does fog hold? | Compare a hidden change with an unchanged control. Inspect both seats’ packets, cues, remembered markers and effects through loss, pause, return and perspective swaps. Keep full state away from live seats and AI. |

Start from the original failure bundle, scenario record, match receipt or retained Watch output. Pair a known failure or refusal with a reachable positive control. Use the complete owned [development checkout](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) for discovery and planning; both can compile Checks.dll. From its root, `Crossing/Tools/scenario.sh list --json` lists registered suites only. For mixed checks, `Crossing/Tools/check.sh targeted BOARD_LIBRARY skill-shell --plan` selects a suite and syntax check. [Run the intended checks](../crossing-simulation/SKILL.md) separately. Simulation alone cannot prove desk input.

For an [integrated landscape](../../../AGENTS.md#world-generation), use the [fresh signed menu](../crossing-release/SKILL.md#check-the-live-menu) and both authorized HUD perspectives on the same default build. Verify ordinary Watch AI vs AI through return, generated survey, occupancy, opening and actual visible subjects. Reject fallback, injection, wrong habitat and obstructed shots. Keep replays, study runs, repeated draws and installed parity distinct.

For commissioned full landscape frame and control qualification, pan dense woodland to water and back, zoom and switch viewers at 3472 × 2266 and 4128 × 2586 on both map widths. Include low sun, visible reflections and an unfamiliar weak view. Use 1080p as a diagnostic control. Verify each generation’s routed vegetation, shadows, reflections, structures, fog, units, HUD, camera, input and completed output. Challenge delayed publication, a revoked viewer, omitted work and silent quality loss. Fail stale or incomplete frames even if a capture exists.

For a new issue in ordinary play, use [game capture](../../../Crossing/README.md#capture-a-problem-or-make-a-test) on the paused solo desk, in a paused saved replay or while watching a live local AI match. Live Watch pauses on opening the panel. Close it to resume. Run the [live control check](../../../Crossing/Tools/Watch.md#live-cycles) separately from timed cycles. For lobby slowdowns use `--lobby` and match speed, board, starts, rules, viewer and game-minute windows. Compare actual tick rate, offscreen poll intervals and [new view intervals](../../../Crossing/Tools/Watch.md#live-cycles). A repeated tick can still have a camera update. Keep the exact viewer, tick, applied cursor, camera and recording together. Only seat views can export tests. Preserve any lead-up and recovery frames with the evidence. Check [both export controls](../../../Crossing/Tools/Watch.md#compare-player-settings) with `{"version":1,"issue":"verify"}` on a functional sequence ending on a seat of a played replay. Verify the exports in the simulator. A test export has no frame history. Use the [position index](../../../Crossing/Tests/SCENARIOS.md#investigate-a-captured-position) with `--watch-plan` to recover complete indexed Watch sequences.

When a playtest reveals a defect, [reproduce it with tracked simulator inputs](../../../Crossing/Tests/SCENARIOS.md#track-test-inputs). Use the actual player capture as a tracked test input when needed. Verify the effect in the player separately from the automated regression.

## Recheck before recapturing

Show a small, representative comparison at normal play distance first. Time the path to that comparison. Reuse only matching source, dependencies, configuration, workload, camera, audience and method. Group compatible sequences by player, resolution and settings. Keep independent witnesses and ordinary callback-free runs separate. Compare the ordered work, elapsed span and overlapping queue and execution in the existing receipts.

From the matching source root use the [project environment](../../../Crossing/Tools/dependencies/README.md#python). Supply absolute paths to the original recording and sequence directory, or the [batch plan](../../../Crossing/Tools/Watch.md#batch-independent-functional-sequences), recordings and retained capture root. Set `captures` to the retained batch root. Recapture for qualification if the inputs differ or [readback proof](../../../Crossing/Tools/Watch.md#compare-player-settings) is missing. Choose the applicable offline command and use fresh output under `private` outside the checkout.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --replay "$match" --verify-sequence "$sequence"
Crossing/Tools/python.sh Crossing/Tools/watch.py --batch "$batch" --verify-batch "$captures" --output "$private/rechecked"
```

Use temporary outputs for routine Watch, HUD and menu captures. Target stills for composition and capture full cadence when required. Keep complete sequences through comparison, retries and final review. Under [project output retention](../../../AGENTS.md#project-output-retention), preserve any baseline or sequence still needed for offline verification intact. Otherwise keep only needed receipts, replay and camera inputs, representative views and failure windows. A retained subset cannot prove a complete sequence.

Prefer the sealed batch. Check `summary.json` for the readback mode and, on asynchronous captures, the digest of `readback.jsonl`. Preserve all entries required by the claimed sequence and check its full extent. For standalone or interrupted work inspect `binding.scope` and match the retained digest, player, DLLs and overlay to independent receipts. A sequence without a verified binding establishes only frame and replay consistency. For experimental settings use `--verify-batch` and a complete receipt. A sequence with `binding.experiment.pinned=false` cannot support a comparison.

For repeat diagnostics [prepare Watch before sealing](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops). Apply its overlay last on creation, verify and save the seal, then [seed eligible imports](../../../Crossing/Tools/dependencies/README.md#check-overlays-and-reuse-verified-imports) before attaching `AtlasInspection/staged.json`. Keep a verified donor only for a specific reuse and release it after its last consumer. A one-off overlay applied after sealing cannot donate imports. Check the exact overlay changes, build and capture identities. [Preflight](../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) and rebuild if relevant player inputs changed. Keep diagnostics out of deliveries. From the copy root, with fresh output, run independent functional sequences together.

```sh
benchmark/run-comparison.sh --watch --batch "$batch" --output "$private/captures"
```

Let the scheduler admit work directly. For batches use `--jobs N` to cap submissions or `--jobs 1` to serialize. Avoid outer reservations. Keep motion, camera transitions, privacy swaps and restoration within their [sequence](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops). Step continuously through effects. Seeking and switching views clear transient cues. Use a separate [warm session](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player) for supported fits. Verify projected picks and restored pixels. Restart stale readback from sealed input. Isolate timing with `benchmark/run-comparison.sh`. Offscreen counters cannot prove displayed FPS.

For live Watch history, use the [ordinary live controls](../../../Crossing/Tools/Watch.md#ordinary-live-matches). Verify the live match advances during review, the rewind lands on the previous tick and return restores the selected seat. Release [multi-command copies](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) after the last analysis that needs them.

Keep clean builds at integration. Reuse a qualified player for [matched settings](../../../Crossing/Tools/Watch.md#compare-player-settings). Use `{"version":1,"device":"verify","local":{"qualityFloor":90}}` on a functional sequence to exercise Admin and confirm that the override stays locked. Compare the complete `local-effective.txt` with the [device catalogue](../../../Crossing/Tests/SCENARIOS.md#inspect-rules-and-device-settings) and check `effective.json`, exact readback identities and missing channels. Use the saved manifest for offline verification. Check unrequested settings too. Include a fixed reference and the ordinary workload for changes to adaptive settings. Use `compare_measurements.py` on existing paired receipts before scheduling more work. A fallback, unsupported channel or unpresented frame cannot establish a win.

## Interpret the result

Compare the weakest occupied views against the last complete playable control. Diagnose safety, correctness and cost during visual work. Omitted work or a broken baseline cannot establish a gain. Preserve fidelity, activity, scale and control. Show matched views, cost, gap and alternatives to Dave before any proposed fidelity compromise. Adoption needs his approval.

For commissioned joined functional qualification, independently verify all required systems together on the signed default after consolidation. Include fresh Watch, Solo, host and a continuous recorded Solo 1v1 from menu to a genuine win or loss. Set a bound up front. Require a player order, fresh opposition, income, paid advancement, combat, loss, salvage and recovery. Independently restore and replay state, observations and results. No injected stock, stitched endpoints or forced result. A timeout leaves the check open. Verify [AI rare use separately](../crossing-simulation/references/gameplay.md#verify-a-working-economy).

Missing results, material defects, disabled required systems, fallback, unsafe or unusable play block tuning and population increases. An otherwise usable timing miss stays open. After the independent pass, address measured ordinary costs first, then try the smallest useful legal increase. Reopen affected checks on a regression. Keep [focused signed local delivery](../crossing-release/SKILL.md) independent. Full regression, sustained scale and whole-match certification require explicit official release scope.

For performance claims, pin hardware, quality, actual resolution, activity, camera, rendering path and recording. Isolate matched runs through the project launcher. Compare frame-time tails and measured simulation progress at the intended speed with repeated controls. Report geometry, CPU, valid GPU time, held views, replay advancement, live host progress and actual presentation separately. Identify missing evidence.

For a failed batch, identify affected keys from the receipt. Group by the first failing operation. Use [failure-only retry](../../../Crossing/Tools/Watch.md#retry-failed-sequences) for a complete failed capture on unchanged inputs. Planning writes `retry.json`. Launch it separately and check the failed keys in original order with every transition. After a fix, run every sequence that depends on the change. Use a fresh batch plan and output for a subset, keep the original intact and report the subset separately. Resolve unclear impact at the consumer and repeat affected checks. Keep the original failure and an independent control that detects it.

Pin ordered keys and frame labels before launch. Capture before, transition, result and recovery. Qualify changed setups on one representative case. Check actual executable, archive, seed, rules, seat, tick, applied count, event cutoff, settled pose and decoded RGB dimensions. Match the request to `resolution`, the internal scene descriptors in `summary.json` and the PNG. Watch defaults to 1440 × 900. Check [fixed replay sizing](../../../Crossing/Tools/Watch.md) against the requested dimensions. Keep reference-only inspections at the default. Physical display performance requires separate evidence. Bound waits using observed readiness. Check `receipt.json` against `receipt.sha256` for a batch. Require completion, zero failures and exactly the planned results in order. On failure preserve `failure.json`, `unity.log` and the last live state in `progress.jsonl`. Recheck completed sequences individually after interruption.

For normal images use the standard overlay and confirm `drawWitnesses.status` is `unrequested`. Naming a subject checks identity and pose. Use a separate [draw witness run](../../../Crossing/Tools/Watch.md) for submitted parts. Renderer callbacks can change batching for later shots and pooled objects. Reproduce ordinary appearance in a fresh callback-free process.

Use `--compare "$original"` for exact reproduction with matching inputs, submitted geometry and pixels. For an intentional change, match camera and state, isolate the subject’s contribution, inspect changed pixels and protect unrelated regions. Compare restoration against the exact original. Inspect the frames at play distance. Technical consistency leaves artistic acceptance to independent Atlas review.

## Check orders with labels on

For live individual and crew March orders, run [Watch field checks](../../../Crossing/Tools/Watch.md#live-cycles) with `--verify-field-orders`. To test the same crew under fire, use a [verified private recording](../../../Crossing/Tools/Watch.md#check-crew-orders-under-fire) with `--field-pressure`. Match the captured gesture, HUD preview, server decision and first moving pose to the displayed sample. This offscreen probe does not establish labels-on dispatch, pixel legibility or display latency.

For affected input contracts, use the visible control and projected click in fresh Solo through normal game input. Match displayed seat, view generation, camera, tick, cursor, target and selection to the request, host decision, displayed receipt and ensuing world change. Hold one visible sample while the next submission puts a different actor under that pixel. Delay then drop that submission. Check the displayed actor or a safe deferral or refusal, and test a lost confirmation. Check a [mixed Gather](../crossing-player-ui/references/verification.md#interaction-checks), refusal, cancel, retry and recovery. Separately revoke a shared grant before commit and verify no unauthorized effect. Label direct dispatch, synthetic gestures and missing desk input explicitly. Apply [project retention](../../../AGENTS.md#project-output-retention) after the last check.

## Check a grouped capture

For the grouped siting driver, supply the predeclared plan (one name per line) and extracted `result.log`.

```sh
Crossing/Tools/python.sh -B .agents/skills/crossing-playtest/scripts/check_groups.py "$plan" "$result"
```

This checks ordered entry, completion and final marker. Never derive names from pass lines. Inspect behavior, event data and images independently.
