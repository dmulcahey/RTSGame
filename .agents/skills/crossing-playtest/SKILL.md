---
name: crossing-playtest
description: Verify a specific The Crossing player interaction, AI order, fog or observer change using focused private reports, isolated offscreen captures and negative controls. Use when deciding what gameplay evidence actually establishes.
---

# Prove one player path

Use this for player interactions, AI orders, fog and observer changes. Identify the acceptance check, shipped rules and last comparable failure. For asset work or visual review start with [mesh intake](../crossing-atlas-mesh/SKILL.md).

From the root of a [disposable copy](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) with the pinned Python and .NET tools, use `Crossing/Tools/scenario.sh list --json` to find an existing fixture. For a recorded position start with the [Watch sequence](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops) or recheck a retained one below. A settled frame can prove a visible outcome. To establish real input, inspect the desk's command and acknowledgement. If setup fails, preserve the first failing log and last live simulation state before retrying.

## Choose the right proof

| Question | Minimum evidence |
|---|---|
| Can a player do this? | Use the real desk, a visible control and the actual projected pick. Compare the preview to the sent coordinates, acknowledgement, selection and resulting world state. A direct call to the simulation settles only the rules. |
| Does the opponent decide correctly? | Log its filtered observations, normal decisions and commands from a real opening. Distinguish a staged actor, idle opponent and funded setup from contested or default play. |
| Could a hidden event leak? | Compare a hidden change to a matched unchanged control. Inspect each private packet, prompts, remembered markers and effects. Exercise loss, return, pause and a perspective swap. Never send the full observer state to either AI. |
| Did a paid action work? | Record the reservation, physical access, debit, interruption, refund, completion and visible result. Recheck the last load, blocked exit and opposing order where relevant. |
| Is it fast or legible? | Inspect matched frames at player and command distance. For timing use the project benchmark wrapper with native counters. Report missing GPU data. Capture intervals and repaint counts do not measure displayed FPS. |

## Run and challenge

1. Record source revision, inputs, driver-only changes, seed or survey code, private starts, sides, tuning, camera, ticks and the intended list of cases **before** running. Check real movement, clearance, sight, required inventory and frame readiness at the trigger. Derive bounds from live rules.
2. Select a suite by name or [batch](../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch) several cases. Use the existing public order handler, driver and offscreen launchers. Follow [phase-specific scheduling](../../../Crossing/Tools/Scheduling.md) with separate projects, caches and outputs. Keep genuine measurements exclusive through `benchmark/run-comparison.sh`. Leave the foreground, cursor, keyboard and clipboard alone. Never deliver an instrumented binary.
3. Include a known refusal or broken case and a reachable positive case. Where appropriate run both seats, swap order, test empty and loaded states, then restore the original state. Capture **before, transition, after and recovery**. Compare equivalent simulation ticks. Wait for unscaled camera settling by observed pose, with a bounded timeout. Distinguish a failed setup from a failed feature.
4. Check every expected group, then inspect the raw evidence yourself. Preserve failed attempts and change a relevant condition before retrying. Put open findings on the current register. Respect a consolidation-only scope.

## Repeat a settled view

For a **retained** capture, set `match` to the original archive and `sequence` to the completed output directory. Recheck offline from the matching source root with the [project environment](../../../Crossing/Tools/dependencies/README.md#python). No Editor or player launch is needed.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --replay "$match" --verify-sequence "$sequence"
```

Add `--compare "$original"` for a matched control directory. First recheck the retained evidence and rerun only the affected analyzer. For new captures, reuse an unchanged compatible diagnostic player or [preflight changed code](../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) and rebuild in a separate copy.

For a changed driver, use the first representative offscreen case to qualify the path before expanding. Check the actual executable, history, frame labels, tick, applied count, event cutoff, effective rules, seat and settled camera. Check decoded image dimensions against the requested output. For Watch sequences the verifier checks RGB PNG at 1440 × 900. A requested resolution or submitted renderer alone leaves visibility unproved. Require an isolated pixel change on the intended subject, an unchanged guard area and a matching restored image for that comparison. Investigate `failure.json` and the last acknowledged operation in `progress.jsonl` on failure. Reuse the qualification while the relevant inputs match.

Compare West and East at one operation, then return to the first perspective. Keep hidden information out of the live seat. Reject stale effects and use contiguous steps to verify motion. Inspect the raw frames after the reader passes.

For a [warm component session](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player), check the projected pick and restored frame. On stale readback restart from the sealed input and verify the original frame. The warm comparison is development evidence only. Watch is read-only. Recorded orders belong to the original match and `progress.jsonl` acknowledges replay operations.

## Check orders with labels on

Use the separate R28 offscreen desk trial. Set `review` to the supplied private evidence root containing `accept` and `controls`. Recheck the retained run from the repository root.

```sh
Crossing/Tools/python.sh -B "$review/accept/control.py"
```

In each resolution’s `controls.log`, inspect the projected `PICK`. Match `REQUEST`, `HOST` and `HUD` by `seq` for an accepted move and a refused repair. Check the displayed decision and recovery hint in the labelled frames. The refusal stages a stale local health display while the host keeps the HQ healthy. If relevant inputs changed, use the isolated driver in `$review/controls/README.md` with a fresh output. Keep this evidence separate from the warm replay.

## Check a grouped capture

For the existing grouped siting driver, run from the repository root with the planned case list and the driver's extracted `result.log`. One case name per line.

```sh
Crossing/Tools/python.sh -B .agents/skills/crossing-playtest/scripts/check_groups.py "$plan" "$result"
```

The script checks order, entry, completion and the final driver marker. It cannot establish that actions, frames or the harness itself are correct. Never create the plan by extracting PASS lines. Reject missing groups even if the driver reached its end. As a negative control, the historical 17-case Quay capture failed both privacy groups. Its follow-up established movement but still lost particles at the held tick. The final exposure test checks positions, lifetimes and vanishing effects in the private seat. Compare the images and the event data separately.
