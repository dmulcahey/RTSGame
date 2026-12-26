---
name: crossing-atlas-effects
description: Study, review, create or correct The Crossing's event-driven effects, water contact, weapon impacts, particles, trails, playback clocks and private visibility after crossing-atlas-mesh.
---

# The Crossing · Atlas effects

[Choose or inherit the mesh task](../crossing-atlas-mesh/SKILL.md#choose-the-task), including on direct invocation. For a study, stop at the requested reversible preview. For review, inspect authorized evidence without editing. Use recording, playback and player checks below for applicable correction or new production claims and authorized reviews.

Identify the action on the selected plate. Distinguish measured proportions from inferred timing. The published Atlas is the minimum for individual layers and their assembly. Exclude decorative people. Reuse existing shape decisions. Reopen geometry only when the affected socket, receiver surface or moving assembly warrants it.

## Start with current Watch evidence

From the project root with the [qualified environment](../../../Crossing/Tools/dependencies/README.md#python), use the matching recording and retained [sequence](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops). For an [independent batch](../../../Crossing/Tools/Watch.md#batch-independent-functional-sequences), use the original plan, recordings, all captures and a fresh private destination outside the checkout. Choose the applicable offline command.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --replay "$match" --verify-sequence "$sequence"
Crossing/Tools/python.sh Crossing/Tools/watch.py --batch "$batch" --verify-batch "$private/captures" --output "$private/rechecked"
```

Prefer the sealed batch. For standalone and interrupted sequences check `binding.scope` and the player, assembly and overlay digests against independent receipts. Treat `historical-unpinned` as replay and frame consistency only. Follow the [Watch staging boundary](../crossing-playtest/SKILL.md) before reusing a player or preparing a new one. Use an unused destination for new captures. Keep the original bundle intact.

For [settings comparisons](../../../Crossing/Tools/Watch.md#compare-player-settings), require a successful `--verify-batch` on each complete sealed batch. Match `effective.json` to the requested settings and confirm the requested path ran in each sequence. Standalone and interrupted sequences establish internal consistency only. Treat `binding.experiment.pinned=false`, an unsupported setting or a fallback as inconclusive for that comparison.

```sh
benchmark/run-comparison.sh --watch --batch "$batch" --output "$private/captures"
```

Schedule independent weapons, recordings, camera paths, visibility cases and asset families together. Keep a continuous camera move, viewpoint privacy transition or suppression and restoration in one ordered sequence. Allow the [scheduler](../../../Crossing/Tools/Scheduling.md) to admit independent work directly. Reserve exclusive runs for timing.

## Prove the event in the played view

Start before onset. **Seeking and switching views clear transient effects.** Use a switch to test clearance of outgoing cues. Compare seats with separate uninterrupted runs from before the event. Each `step` must reach the next complete tick in the same view. Unchanged pixels leave motion inconclusive. Follow aim, firing, recoil, flight, impact, particle lifetime and recovery in order. Trace muzzle and contact in all three axes through the same oblique shot. Verify repeated cues at actual speed. Test rewinding and restoring the original. A received event can still have a visible miss.

Use a [warm fit](../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player) for supported guns and tower joints. Verify displaced contact fails and the restored assembly agrees. For each seat compare hidden, absent and visible source controls in separate uninterrupted runs. Label staged or redacted controls. Keep any authorized receiver response equivalent in the hidden and absent cases. Reject leaked direction, trails or surviving pool entries from a hidden source. Use the [particle-state controls](references/lifecycle.md#pause-sight-and-ownership) for lifetime and reuse.

## Read the result and recover

Check receipt integrity, complete ordered keys, labels, actors, cameras, visible change and protected regions. Verify submitted parts in a separate [Watch sequence](../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops) with `{"draws":true}`. Match the ordinary view without callbacks. Zero draw targets leave submission unknown. Use exact comparison for unchanged controls and restoration. Diagnose the first differing tick and binding before recapture. Recheck changed analyzers on retained frames.

Use [failure-only retry](../../../Crossing/Tools/Watch.md#retry-failed-sequences) to reproduce whole failed sequences from a completed, sealed original capture without a comparison. Keep inputs and dependencies unchanged. Recapture the full experimental batch if effective settings are missing. After a fix, run a fresh batch covering every affected sequence. Run the full inventory when scope is uncertain or at integration.

Missing coverage remains unverified. Watch consistency alone cannot establish particle state, disclosure or artistic acceptance. Preserve earlier holds.

For new or perceptually changed effects, show a fresh reader an authorized crowded sequence at command distance and normal speed. Keep ordinary overlays, terrain, lighting and a similar nearby cue. Without pausing or giving the answer, ask what happened, to whom and with what consequence. Ask about source class only where knowable. “Cannot tell” may be correct. Check that shape or motion conveys the cue independently of color and leaves nearby events legible. Preserve essential signals ahead of decorative layers under [load](references/scaling.md). Record perception, disclosure and cost separately. Never expose private information for clarity. A model review cannot establish human usability.

Verify real gameplay through [offscreen playtest](../crossing-playtest/SKILL.md) and independent [assembly review](../crossing-atlas-mesh/references/assembly.md). Keep lifecycle, disclosure, cost and visual outcomes separate in the [shared history](../crossing-atlas-mesh/references/verification.md). Confirm representative performance and regressions before final reuse. Keep [joint product qualification](../crossing-atlas-mesh/references/verification.md#joint-product-qualification) separate.

## Reference by problem

- Use the [event contract](references/event-contract.md) for triggers and clocks, [layer authoring](references/layer-authoring.md) for response and [material controls](../crossing-atlas-surfaces/SKILL.md) for finishes.
- Use [playback inspection](references/playback-inspection.md) for isolation, [archived controls](references/playback-inspection.md#replay-the-archived-controls) for historical comparisons and [lifecycle](references/lifecycle.md) for reset and disclosure.
- Use [scaling](references/scaling.md) for load and distance and the [correction procedure](../crossing-atlas-mesh/references/correction.md) for a substantive rejection.
