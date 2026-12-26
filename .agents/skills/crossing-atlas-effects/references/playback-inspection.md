# Reproducible playback

First [recheck a retained Watch sequence or batch](../SKILL.md#start-with-current-watch-evidence). Use the following specialist controls only for unresolved layer, lifecycle or visibility questions. The historical fixtures below do not qualify a new player.

Use the [Unity inspection tools and invocation](../../../../Crossing/Tools/Atlas/README.md) with the project rendering pipeline in an isolated copy. Follow [playtest](../../crossing-playtest/SKILL.md) for real player evidence. Use the shared benchmark wrapper and offscreen rendering. Keep staged playback, production gameplay and timing runs labeled separately.

1. Save a named preset with the [event definition](event-contract.md), dependencies, actor and receiver transforms, projection, resolution, exposure, clock, step size and initial state. Save explicit values for **source speed, travel direction, source orientation, event intensity, camera distance, environmental lighting, surface type, playback time, random seed and simultaneous event count**. Direction may differ from facing. Record units, limits and actual values read back. Use legal recorded events for game rules. Keep inspector overrides local.
2. Restore an empty initial state and the same seed for every system and procedural sampler. Advance the same production time path by identical increments. Step to before onset, first emission, peak, held response, detached trail and quiet recovery. Rewind by resetting and replaying to the requested sample. Repeat the preset unchanged. Compare ordered particle state, transforms, clocks and decoded image regions. Explain any variation before changing a parameter.
3. Record the complete image, remove one contribution, restore and verify. Repeat per relevant layer. Match pose, tick, camera, unaffected renderers and particle state. For renderer isolation hide the draw while simulation continues identically. A change to emission requires separate deterministic replay and comparison of the unaffected layers. Reject identical controls where a contribution must be visible. Check restoration against repeated baseline variation.
4. Capture uninterrupted action from use distance, closest supported inspection and opposite side. Match projection and lighting within each comparison. Manual render requests can omit one-frame instanced bodies. Confirm the same bodies, receivers, attachments, submeshes and shader paths are present before differencing. Never compare incompatible render paths. Preserve a neutral whole-assembly view for disputed sources.
5. Verify a real gameplay event after inspection. Compare the same cues against the Atlas at ordinary speed and distance with the live camera, lights, environment and authorized observer. A staged peak does not settle [lifecycle](lifecycle.md) or [load](scaling.md).

## Replay the archived controls

Archived SpectatorProof `combined9` controls apply only to their historical inputs. They require the private run, baseline, associated surveys and the [qualified benchmark environment](../../../../Crossing/Tools/dependencies/README.md#python). Run from the private project root. Use the planned group list selected before the capture. Keep case-specific speeds, actor IDs and expected counts with those fixtures. Watch can replay current gameplay and verify saved frames. Seeks and viewpoint switches clear transient cues. Use the [private preset verifier and challenge](lifecycle.md#pause-sight-and-ownership) for layer and pool records.

```sh
A=design/review/atlas-pilots
RUN="$A/runs/combined9"
Crossing/Tools/python.sh -B .agents/skills/crossing-playtest/scripts/check_groups.py "$RUN/groups.txt" "$RUN/result.log"
Crossing/Tools/python.sh --benchmark -B "$A/independent-effects/review.py" "$A/runs/baseline" "$RUN"
Crossing/Tools/python.sh --benchmark -B "$A/independent-effects/layers.py" "$RUN"
```

Read the effects and independent-effects pilot notes before interpreting their scope. In the cutter example compare full output, foam only, spray only, bare hull and restored output. Verify the same receiver and layer state, then repeat with the second stem shape and a dry event with fragments suppressed and restored. Retain the first failed frame and the historical pause failure. Missing records leave the corresponding check unverified.
