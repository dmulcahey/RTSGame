---
name: crossing-playtest
description: Verify a specific The Crossing player interaction, AI order, fog or observer change using focused private reports, isolated offscreen captures and negative controls. Use when deciding what gameplay evidence actually establishes.
---

# Prove one player path

Start with the live instruction, acceptance check, shipped rules and the last comparable failure. Decide which fact would change the verdict. Reuse the public order handler, existing fixture, Unity batch mode and capture driver before building a new harness.

## Choose the right proof

| Question | Minimum evidence |
|---|---|
| Can a player do this? | Use the real desk, a visible control and the actual projected pick. Compare the preview to the sent coordinates, acknowledgement, selection and resulting world state. A direct call to the simulation settles only the rules. |
| Does the opponent decide correctly? | Log its filtered observations, normal decisions and commands from a real opening. Distinguish a staged actor, idle opponent and funded setup from contested or default play. |
| Could a hidden event leak? | Compare a hidden change to a matched unchanged control. Inspect each private packet, prompts, remembered markers and effects. Exercise loss, return, pause and a perspective swap. Never send the full observer state to either AI. |
| Did a paid action work? | Record the reservation, physical access, debit, interruption, refund, completion and visible result. Recheck the last load, blocked exit and opposing order where relevant. |
| Is it fast or legible? | Inspect matched frames at player and command distance. For timing reserve the exclusive slot and use the project benchmark wrapper with native counters. Report missing GPU data. Capture intervals and repaint counts do not measure displayed FPS. |

## Run and challenge

1. Record source revision, inputs, driver-only changes, seed or survey code, private starts, sides, tuning, camera, ticks and the intended list of cases **before** running. Check real movement, clearance, sight, required inventory and frame readiness at the trigger. Derive bounds from live rules.
2. Use a disposable copy. Use the [project uv environment](../../../Crossing/Tools/dependencies/README.md) and `Crossing/Tools/scenario.sh list --json` from the repository root. Select a suite by name. For multiple cases use [batch](../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch). Use the recorded isolated operator for native, loopback and offscreen work. Leave the foreground, actual cursor, keyboard and clipboard alone. Keep profiling and all heavy tools sequential. Never deliver the instrumented binary.
3. Include a known refusal or broken case and a reachable positive case. Where appropriate run both seats, swap order, test empty and loaded states, then restore the original state. Capture **before, transition, after and recovery**. Compare equivalent simulation ticks. Wait for unscaled camera settling by observed pose, with a bounded timeout. Distinguish a failed setup from a failed feature.
4. Check every expected group, then inspect the raw evidence yourself. Preserve failed attempts and change a relevant condition before retrying. Put open findings on the current register. Respect a consolidation-only scope.

## Repeat a settled view

Follow the [offscreen sequence](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops) on a disposable build. It works without an Editor connection. Match the camera, seat, tick, exact applied operation and event cutoff. After a paused rules change compare the effective rules at that operation. Reject an earlier step or a repeated pose that still has old effects. Repeat an unchanged view and verify both saved sequences before counting a visual difference. Report an obscured subject as inconclusive. For actual pick or command feedback, pair the sequence with a real desk run and its issuer receipt.

For an offline handoff, start with the [pinned local tools](../../../Crossing/Tools/dependencies/README.md#resolve-one-operation), the [scenario batch](../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch) and [recorded positions](../../../Crossing/Tools/Watch.md#capture-a-recorded-position). These commands run without an MCP connection. Use [phase-specific scheduling](../../../Crossing/Tools/Scheduling.md) for independent Editor and player jobs. Keep genuine measurements exclusive and retain queue time separately. Compare West and East at one operation, then return to the first perspective. Keep hidden information out of the live seat.

For a [component session](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player), require the isolated subject to contribute pixels, an unaffected guard region and exact recovery before expanding the run. A submitted but obscured subject is inconclusive. Check the actual pick, an accepted order and a refused order with their acknowledgements. Inspect the saved progress, last simulation tick, event cutoff, camera and failure record on timeout. Reject a stale readback, restart from the sealed input and verify the original frame. A warm comparison provides development evidence only.

## Check a grouped capture

For the existing grouped siting driver, run from the repository root with the planned case list and the driver's extracted `result.log`. One case name per line.

```sh
Crossing/Tools/python.sh -B .agents/skills/crossing-playtest/scripts/check_groups.py "$plan" "$result"
```

The script checks order, entry, completion and the final driver marker. It cannot establish that actions, frames or the harness itself are correct. Never create the plan by extracting PASS lines. Reject missing groups even if the driver reached its end. As a negative control, the historical 17-case Quay capture failed both privacy groups. Its follow-up established movement but still lost particles at the held tick. The final exposure test checks positions, lifetimes and vanishing effects in the private seat. Compare the images and the event data separately.
