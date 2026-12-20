---
name: crossing-playtest
description: Verify The Crossing player interactions, AI orders, fog and observer changes using isolated offscreen captures, retained reports and negative controls.
---

# Prove a player path

Start with the acceptance question and last comparable failure. For asset work or visual review begin with [mesh intake](../crossing-atlas-mesh/SKILL.md). Keep saves and active sessions untouched. Use offscreen drivers only. Leave the desktop, cursor, keyboard and clipboard alone.

## Choose the evidence

| Question | Evidence |
| --- | --- |
| Can the player issue the order? | Follow the visible control and projected pick through preview, request, host decision, displayed acknowledgement and world state. |
| Was it paid once? | Check reservation, access, debit, interruption, refund, blocked exit and eventual deployment. Challenge with a retry and a refusal. |
| Did the AI decide? | Trace filtered observations and autonomous commands from a real opening. Label staging, direct orders and idle opponents. |
| Does fog hold? | Compare a hidden change with an unchanged control. Inspect both seats’ packets, cues, remembered markers and effects through loss, pause, return and perspective swaps. Keep full state away from live seats and AI. |

Start from the original failure bundle, scenario record, match receipt or retained Watch output. Pair a known failure or refusal with a reachable positive control. Use a [sealed copy](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) for discovery and planning because both can compile Checks.dll. From its root, `Crossing/Tools/scenario.sh list --json` lists registered suites only. For mixed checks, `Crossing/Tools/check.sh targeted BOARD_LIBRARY skill-shell --plan` selects a suite and syntax check. [Run the intended checks](../crossing-simulation/SKILL.md) separately. Simulation alone cannot prove desk input.

## Recheck before recapturing

From the matching source root use the [project environment](../../../Crossing/Tools/dependencies/README.md#python). Supply absolute paths to the original recording and sequence directory, or the [batch plan](../../../Crossing/Tools/Watch.md#batch-independent-functional-sequences), recordings and retained capture root. Set `captures` to the retained batch root. For the archived `design/review/ridge-foundry/waves/tools17/parallel/watch` trial use `close.json` with `candidate/parallel` under that directory. Its sibling `batch.json` requests a different bearings sequence. Choose the applicable offline command and use fresh output under `private` outside the checkout.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --replay "$match" --verify-sequence "$sequence"
Crossing/Tools/python.sh Crossing/Tools/watch.py --batch "$batch" --verify-batch "$captures" --output "$private/rechecked"
```

Prefer the sealed batch. For standalone or interrupted work inspect `binding.scope` and match the retained digest, player, DLLs and overlay to independent receipts. Treat `historical-unpinned` as frame and replay consistency only.

Verify and save the [pristine seal](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops) before staging Watch in a dedicated copy. Once staged, check the exact overlay changes, `AtlasInspection/staged.json`, build and capture identities. The original seal records provenance. Never reset the overlay into an ordinary build. [Preflight](../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) and rebuild if relevant player inputs changed. Keep diagnostics out of deliveries. From the copy root, with fresh output, run independent functional sequences together.

```sh
benchmark/run-comparison.sh --watch --batch "$batch" --output "$private/captures"
```

Let the scheduler admit work directly. For batches use `--jobs N` to cap submissions or `--jobs 1` to serialize. Avoid outer reservations. Keep motion, camera transitions, privacy swaps and restoration within their [sequence](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops). Step continuously through effects. Seeking and switching views clear transient cues. Use a separate [warm session](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player) for supported fits. Verify projected picks and restored pixels. Restart stale readback from sealed input. Isolate timing with `benchmark/run-comparison.sh`. Offscreen counters cannot prove displayed FPS.

## Interpret the result

Pin ordered keys and frame labels before launch. Capture before, transition, result and recovery. Qualify changed setups on one representative case. Check actual executable, archive, seed, rules, seat, tick, applied count, event cutoff, settled pose and decoded dimensions (Watch sequences use 1440 × 900 RGB). Bound waits using observed readiness. Check `receipt.json` against `receipt.sha256` for a batch. Require completion, zero failures and exactly the planned results in order. On failure preserve `failure.json`, `unity.log` and the last live state in `progress.jsonl`. Recheck completed sequences individually after interruption.

Use `--compare "$original"` for exact reproduction with matching inputs, submitted geometry and pixels. For an intentional change, match camera and state, isolate the subject’s contribution, inspect changed pixels and protect unrelated regions. Compare restoration against the exact original. Inspect the frames at play distance. Technical consistency leaves artistic acceptance to independent Atlas review.

## Check orders with labels on

Watch acknowledges replay operations only. For historical desk dispatch inspect the archived joined trial at the original repository root.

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
