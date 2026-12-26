# Quality under load

Define a quality policy for each effect in its [event contract](event-contract.md). Record the existing runtime selectors, thresholds with units, screen coverage measure, transition rule, simultaneous visible source count, per-layer limits and preserved cues. If the runtime has a single level, record that behavior and verify it across the same conditions. Treat an experimental budget as a proposal until measured.

| Trial | Change one cause first | Preserve |
|---|---|---|
| One source, inspection through command range | Distance, then projected coverage at fixed distance | Physical origin, direction, timing and defining silhouette |
| Quality transition | Approach and recede through every boundary while the source moves and turns | Continuity, contact, faction identity, active trail and gameplay readability |
| Dense events | Increase simultaneous and staggered events at a locked camera, then repeat across quality boundaries | Key cues and receiver visibility, no stale pooled state or sight leaks |

Test dense combinations separately from single-source quality. Include overlapping transparent layers, mixed factions and repeated interruption and recovery. Compare peak and sustained load with identical seeds, clocks, placements and conditions. Find the limiting resource before choosing a reduction. Consider lower emission frequency, particle count, geometry complexity, shading cost, resolution or lifetime individually. Verify spacing, caps, projected edges, lighting and decay after each change. Preserve source identity and timing even when detail drops. Reject popping, lost hits, capped bursts, long ghost trails and disclosure changes.

For backend, pooling or transparency changes, compare against the ordinary sorted control with identical authorized events, seeds, clocks, camera and load. [Verify the effective settings](../../../../Crossing/Tools/Watch.md#compare-player-settings) and confirm the backend actually ran. Record unsupported paths and fallback separately. Leave those comparisons inconclusive.

Under dense load, check [loss of sight](lifecycle.md#pause-sight-and-ownership) during a burst. Inspect the cut before testing a seek or reset, teardown and recovery. Check [temporal inputs](../../crossing-atlas-surfaces/references/shader-integration.md#verify-temporal-inputs) on translucent layers. Reject any residual image or buffer history from the lost sighting. Preserve essential authorized cues and verify a fresh burst after recovery.

Measure births and peak occupancy over the entire pass. Report live particles against configured capacity and lifetime by layer. A count pinned to a cap may hide dropped emission. When coverage changes, compare the screen area touched and the number of transparent layers overlapping the same pixels at matched times. Particle counts alone miss large overlapping quads. Record native draws, batches, SetPass calls, triangles, overlapping transparency, memory, CPU and GPU timing with hardware, quality, test conditions and coverage when available. Use Unity Profiler and Frame Debugger as appropriate in the isolated workflow. Leave unavailable counters unknown. Capture intervals cannot establish displayed frame rate. Keep timing isolated from import, compilation and concurrent engine work.

Restore the original state, replay the representative real event and obtain independent assembled Atlas review. Use the [shared verification record](../../crossing-atlas-mesh/references/verification.md) for changed dependencies, unaffected evidence and cost comparisons. Technical efficiency cannot waive a failed visual or lifecycle check.
