# Lifecycle and disclosure

Use the [event contract](event-contract.md) and [fixed playback](playback-inspection.md). Record the capacity and maximum lifetime before editing. Run one uninterrupted sequence through each applicable state, including a deliberate interruption. Explain any skipped state.

| State | Required observation |
|---|---|
| 1. Inactive | Empty or recorded ambient baseline, no stale source, light or trail |
| 2. Activation | One authorized trigger at the actual source with no duplicate replay |
| 3. Initial response | Correct first motion, attachment, delay and visibility |
| 4. Peak response | Expected layers, occupancy and received light without clipping or lost births |
| 5. Sustained operation | Stable spacing, emission, direction and bounded history through turns and reversal |
| 6. Deceleration or interruption | Births follow slowing or cease, attached and detached layers separate appropriately |
| 7. Dissipation | Remaining lifetimes, trail drift, fading lights and no renewed emission |
| 8. Complete recovery | Return to baseline after last allowed death, including a quiet interval |
| 9. Reactivation | Same source starts cleanly with the specified seed and fresh event serial |
| 10. Reuse by a different source | New transform, owner, material and seed, no old particles or hidden history |

Run through the actual stop deadline. Increasing lifetime to bridge a gap can leave a visible trail on a stationary hull. Retest quiet recovery after every timing change. Record per layer the peak, lifetime range, occupancy, dropped emission where observable, native rendering costs and coverage throughout, including recovery.

## Pause, sight and ownership

Hold one moving event at the same tick in uninterrupted Full, owner and opponent runs. Compare each view to its own pre-pause sample. Compare authorized views where visible. Verify positions, remaining lifetimes, counts, transform, effect time and game clock. Resume, lose sight, switch observers, change ownership when supported, and return. Check the outgoing private history clears. A newly selected view may start without a trail. Reject inherited hidden travel, replayed events or stale lighting. Compare hidden input with an otherwise identical absent-source case. Verify a real visible recovery and actual report filtering. Never supply an observer's full state to a private seat.

Watch records the cue serial, total particles, active trace count and enabled flashes in `cue`. A seek or viewpoint switch clears outgoing cues. A visible damaged building may immediately emit a fresh plume. Each entry in `plumes` must name a current contact, one ID per particle. Require `through == serial` and `cue[1:] == [len(plumes), 0, 0]`. Reject an absent owner or any unaccounted particle.

To check per-layer lifetimes and pool reuse, use the [SpectatorProof inspector](../../../../Crossing/Tools/Atlas/effects/README.md#read-the-evidence) with a compatible private driver. Without its state traces leave these observations unverified.

From the project root, set `PROOF_OUT` to the matching `example.json` capture. For the archived preset use `design/review/atlas-pilots/complete/workflow/inspection/inspect1`. Keep the [challenge](../../../../Crossing/Tools/Atlas/effects/README.md#controls-and-limits) specific to this preset.

```sh
fx=Crossing/Tools/Atlas/effects
Crossing/Tools/python.sh --atlas -B "$fx/verify.py" "$PROOF_OUT" "$fx/example.json"
Crossing/Tools/python.sh --atlas -B "$fx/challenge.py" "$PROOF_OUT"
```

Require the original to pass and all five altered copies to fail, including a changed remaining lifetime at constant count and residual occupancy after a cut. Keep the failure log. Compare ordered `ATLASFX` state digests and `ATLASPART` layer records, then inspect actual trails in the frames. Historical results cover only the captured player.

Store one row per event, seat, tick and camera with stable actor ID, source and receiver positions, velocities, effect time, per-layer live counts, capacity, remaining lifetimes and an ordered particle-state comparison. Include any view switch, reset, quality change and linked frames. Use [correction](../../crossing-atlas-mesh/references/correction.md) and [verification](../../crossing-atlas-mesh/references/verification.md) to record the failed hypothesis, unchanged inputs, elapsed and active time and independent visual verdict. Restore emitter, material and shader together after a failed correction. Recheck affected cases after plate, socket, simulation or shader contract changes.

## Verify the defining movement

For debris that should curl, roll or tumble, follow an identifiable fragment from release to disappearance. Match the source, seed, camera and initial velocity. Compare orientation, shape or projected area, displacement and disappearance order against the other layers. Include a frozen-rotation control and restore it. Check the full event in motion at ordinary distance. Matching particle counts and deterministic playback can reproduce a motionless fragment perfectly. When the plate shows only a single instant, record which shape is visible and which trajectory or lifetime was inferred.
