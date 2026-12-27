---
name: crossing-playtest
description: Verify The Crossing player interactions, AI orders, fog and observer changes using isolated offscreen captures, retained reports and negative controls.
---

# Prove a player path

Start with the acceptance question and last comparable failure. Start game-asset work and assembled visual reviews with [mesh intake](../crossing-atlas-mesh/SKILL.md#choose-the-task). For HUD and control tasks use [player UI](../crossing-player-ui/SKILL.md). Keep saves and active sessions untouched. Use offscreen drivers only. Leave the desktop, cursor, keyboard and clipboard alone.

## Choose the evidence

| Question | Evidence |
| --- | --- |
| Can the player issue the order? | Follow the visible control and projected pick through preview, request, host decision, displayed acknowledgement and world state. |
| Was it paid once? | Check reservation, access, debit, interruption, refund, blocked exit and eventual deployment. Challenge with a retry and a refusal. |
| Did the AI decide? | Trace filtered observations and autonomous commands from a real opening. Label staging, direct orders and idle opponents. |
| Does fog hold? | Compare a hidden change with an unchanged control. Inspect both seats’ packets, cues, remembered markers and effects through loss, pause, return and perspective swaps. Keep full state away from live seats and AI. |

Start from the original failure bundle, scenario record, match receipt or retained Watch output. Pair a known failure or refusal with a reachable positive control. Use a [sealed copy](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) for discovery and planning because both can compile Checks.dll. From its root, `Crossing/Tools/scenario.sh list --json` lists registered suites only. For mixed checks, `Crossing/Tools/check.sh targeted BOARD_LIBRARY skill-shell --plan` selects a suite and syntax check. [Run the intended checks](../crossing-simulation/SKILL.md) separately. Simulation alone cannot prove desk input.

During [world redesign](../crossing-atlas-mesh/SKILL.md#create-the-landscape-first) use fast private offscreen development views in the production renderer. Compare complete alternatives across fresh maps, including the weakest regions and overview. A signed build and full gameplay checks can wait. After the visual standard is met, [adapt and test gameplay](../crossing-simulation/SKILL.md). In Phase C verify **Main Menu → Watch AI vs AI** through the [signed menu path](../crossing-release/SKILL.md#check-the-live-menu) with ordinary defaults, independent rolls and approach-to-inspection motion. Keep preview, signed, installed, HUD and physical input claims separate.

For a new issue in ordinary play, use [private capture](../../../Crossing/README.md#capture-a-problem-or-make-a-test) on the paused solo desk, in a paused saved replay or while watching a live local AI match. Live Watch pauses on opening the panel. Close it to resume. Run the [live control check](../../../Crossing/Tools/Watch.md#live-cycles) separately from timed cycles. For lobby slowdowns use `--lobby` and match speed, board, starts, rules, viewer and game-minute windows. Compare actual tick rate, offscreen poll intervals and [new view intervals](../../../Crossing/Tools/Watch.md#live-cycles). A repeated tick can still have a camera update. Keep the exact viewer, tick, applied cursor, camera and recording together. Only seat views can export tests. Preserve any lead-up and recovery frames with the evidence. Check [both export controls](../../../Crossing/Tools/Watch.md#compare-player-settings) with `{"version":1,"issue":"verify"}` on a functional sequence ending on a seat of a played replay. Verify the private exports in the simulator. A test export has no frame history. Use the [position index](../../../Crossing/Tests/SCENARIOS.md#investigate-a-captured-position) with `--watch-plan` to recover complete indexed Watch sequences.

## Recheck before recapturing

Show a small, representative comparison at normal play distance first. Time the path to that comparison. Reuse only matching source, dependencies, configuration, workload, camera, audience and method. Group compatible sequences by player, resolution and settings. Start long captures early. Keep independent witnesses and ordinary callback-free runs separate. Compare the ordered work, elapsed span and overlapping queue and execution in the existing receipts.

From the matching source root use the [project environment](../../../Crossing/Tools/dependencies/README.md#python). Supply absolute paths to the original recording and sequence directory, or the [batch plan](../../../Crossing/Tools/Watch.md#batch-independent-functional-sequences), recordings and retained capture root. Set `captures` to the retained batch root. Use the archived `design/review/ridge-foundry/waves/tools17/parallel/watch` trial only with its original verifier. It pairs `close.json` with `candidate/parallel`. Its sibling `batch.json` requests a different bearings sequence. Current qualification requires fresh evidence if the old capture lacks [readback proof](../../../Crossing/Tools/Watch.md#compare-player-settings). Choose the applicable offline command and use fresh output under `private` outside the checkout.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --replay "$match" --verify-sequence "$sequence"
Crossing/Tools/python.sh Crossing/Tools/watch.py --batch "$batch" --verify-batch "$captures" --output "$private/rechecked"
```

Use temporary outputs for routine Watch, HUD and menu captures. Target stills for composition and capture full cadence when required. Keep complete sequences through comparison, retries and final review. Under [project output retention](../../../AGENTS.md#project-output-retention), preserve any baseline or sequence still needed for offline verification intact. Otherwise keep only needed receipts, replay and camera inputs, representative views and failure windows. A retained subset cannot prove a complete sequence.

Prefer the sealed batch. Check `summary.json` for the readback mode and, on asynchronous captures, the digest of `readback.jsonl`. Preserve all entries through the reset and check the full sequence. For standalone or interrupted work inspect `binding.scope` and match the retained digest, player, DLLs and overlay to independent receipts. Treat `historical-unpinned` as frame and replay consistency only. For experimental settings use `--verify-batch` and a complete receipt. A sequence with `binding.experiment.pinned=false` cannot support a comparison.

For repeat diagnostics [prepare Watch before sealing](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops). Apply its overlay last on creation, verify and save the seal, then [seed eligible imports](../../../Crossing/Tools/dependencies/README.md#check-overlays-and-reuse-verified-imports) before attaching `AtlasInspection/staged.json`. Keep one verified idle donor. A one-off overlay applied after sealing cannot donate imports. Check the exact overlay changes, build and capture identities. [Preflight](../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) and rebuild if relevant player inputs changed. Keep diagnostics out of deliveries. From the copy root, with fresh output, run independent functional sequences together.

```sh
benchmark/run-comparison.sh --watch --batch "$batch" --output "$private/captures"
```

Let the scheduler admit work directly. For batches use `--jobs N` to cap submissions or `--jobs 1` to serialize. Avoid outer reservations. Keep motion, camera transitions, privacy swaps and restoration within their [sequence](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops). Step continuously through effects. Seeking and switching views clear transient cues. Use a separate [warm session](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player) for supported fits. Verify projected picks and restored pixels. Restart stale readback from sealed input. Isolate timing with `benchmark/run-comparison.sh`. Offscreen counters cannot prove displayed FPS.

For live Watch history, use the [ordinary live controls](../../../Crossing/Tools/Watch.md#ordinary-live-matches). Verify the live match advances during review, the rewind lands on the previous tick and return restores the selected seat. Keep [multi-command copies](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) held through analysis.

Before another build [plan the ordered overlays](../../../Crossing/Tools/dependencies/README.md#check-overlays-and-reuse-verified-imports). If a clean, verified donor qualifies for the diagnostic import pilot, seed a fresh copy before preflight. Keep clean builds at integration. Reuse a qualified player for [matched settings](../../../Crossing/Tools/Watch.md#compare-player-settings). Use `{"version":1,"device":"verify","local":{"qualityFloor":90}}` on a functional sequence to exercise Admin and confirm that the override stays locked. Compare the complete `local-effective.txt` with the [device catalogue](../../../Crossing/Tests/SCENARIOS.md#inspect-rules-and-device-settings) and check `effective.json`, exact readback identities and missing channels. Use the saved manifest for offline verification. Check unrequested settings too. Include a fixed reference and the ordinary workload for changes to adaptive settings. Use `compare_measurements.py` on existing paired receipts before scheduling more work. A fallback, unsupported channel or unpresented frame cannot establish a win.

## Interpret the result

During visual production, prioritize large, visible improvements in playable scenes. Use proven, scalable techniques. Accept reasonable extra cost for clear gains. Reconsider expensive changes with little visible benefit. Investigate substantial, accumulating or disproportionate costs. Preserve a transformative candidate while testing cheaper ways to achieve it. Correct unscalable designs immediately. Leave detailed optimization and recovery to performance engineering.

Use cheap signals during iteration. Measure periodically and at meaningful integrations. A measured regression warrants judgment against the visual benefit and cumulative cost. Neither a fixed percentage nor baseline parity decides visual acceptance. Keep correctness, privacy, fidelity, activity and final qualification requirements intact.

For performance claims, pin hardware, quality, actual resolution, activity, camera, rendering path and recording. Isolate matched runs through the project launcher. Compare frame-time tails and measured simulation progress at the intended speed with repeated controls. Report geometry, CPU, valid GPU time, held views, replay advancement, live host progress and actual presentation separately. Identify missing evidence. Preserve clean builds and full coverage at integration and for unclear impact outside private landscape exploration.

For a failed batch, identify affected keys from the receipt. Group by the first failing operation. Use [failure-only retry](../../../Crossing/Tools/Watch.md#retry-failed-sequences) for a complete failed capture on unchanged inputs. Planning writes `retry.json`. Launch it separately and check the failed keys in original order with every transition. After a fix, run every sequence that depends on the change. Use a fresh batch plan and output for a subset, keep the original intact and report the subset separately. Rerun the full batch when dependencies are unclear or when qualifying the joined build.

Pin ordered keys and frame labels before launch. Capture before, transition, result and recovery. Qualify changed setups on one representative case. Check actual executable, archive, seed, rules, seat, tick, applied count, event cutoff, settled pose and decoded RGB dimensions. Match the request to `resolution`, the internal scene descriptors in `summary.json` and the PNG. Watch defaults to 1440 × 900. Use [fixed replay sizing](../../../Crossing/Tools/Watch.md) for the 3472 × 2266 offscreen control. Keep reference-only inspections at the default. Physical display performance requires separate evidence. Bound waits using observed readiness. Check `receipt.json` against `receipt.sha256` for a batch. Require completion, zero failures and exactly the planned results in order. On failure preserve `failure.json`, `unity.log` and the last live state in `progress.jsonl`. Recheck completed sequences individually after interruption.

For normal images use the standard overlay and confirm `drawWitnesses.status` is `unrequested`. Naming a subject checks identity and pose. Use a separate [draw witness run](../../../Crossing/Tools/Watch.md) for submitted parts. Renderer callbacks can change batching for later shots and pooled objects. Reproduce ordinary appearance in a fresh callback-free process.

Use `--compare "$original"` for exact reproduction with matching inputs, submitted geometry and pixels. For an intentional change, match camera and state, isolate the subject’s contribution, inspect changed pixels and protect unrelated regions. Compare restoration against the exact original. Inspect the frames at play distance. Technical consistency leaves artistic acceptance to independent Atlas review.

## Check orders with labels on

For live individual and crew March orders, run [Watch field checks](../../../Crossing/Tools/Watch.md#live-cycles) with `--verify-field-orders`. To test the same crew under fire, use a [verified private recording](../../../Crossing/Tools/Watch.md#check-crew-orders-under-fire) with `--field-pressure`. Match the captured gesture, HUD preview, server decision and first moving pose to the displayed sample. This offscreen probe does not establish labels-on dispatch, pixel legibility or display latency.

For historical labels-on desk dispatch, inspect the archived joined trial at the original repository root.

```sh
review="$PWD/design/review/ridge-foundry/waves/tools17"
cat "$review/controls-retry/joined/verify.log"
```

Inspect `tested` in the adjacent `receipt.json` and compare `source.json` for revision `85340633`. Leave the archive intact. Its `verify.py` rewrites the receipt. Six ordinary and retry runs at three resolutions recorded 93 writes, 84 decisions and nine cached replies. Check the projected `PICK`, then match `REQUEST`, `HOST` and `HUD` by sequence. Confirm two distinct charges, one deployment per ticket and a refused repair with a visible recovery hint. The refusal stages stale local health. For the older `415b078` regression use `Crossing/Tools/python.sh -B "$review/accept/control.py"`.

The joined `run.py` needs the retired `controls-joined/probe/Crossing` project, imported resource pins and matching binaries. This archive has no current rerun path. Compare relevant source and driver hashes before reusing a result. For a changed interaction, keep desk input **unverified** until a compatible offscreen driver in a sealed copy exercises the projected click through the displayed decision and world result. Replay and host assertions cannot establish that path.

## Check a grouped capture

For the grouped siting driver, supply the predeclared plan (one name per line) and extracted `result.log`.

```sh
Crossing/Tools/python.sh -B .agents/skills/crossing-playtest/scripts/check_groups.py "$plan" "$result"
```

This checks ordered entry, completion and final marker. Never derive names from pass lines. Inspect behavior, event data and images independently.
