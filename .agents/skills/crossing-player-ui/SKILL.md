---
name: crossing-player-ui
description: "Design, build, or review real-time strategy player interfaces and controls including the HUD, orders, launch and loading, lobbies, settings, accessibility and results. Skip pure simulation, diagnostics and asset work."
---

# RTS player interface and controls

Help newcomers find the next useful action and recover from mistakes. Let practiced players act quickly without unwanted orders or repeated dialogs. Keep the battlefield in view.

## Choose the scope

Start with the player, intent, pressure and costly mistake. Inspect the current player path and requirements where available. Otherwise work from the brief and identify assumptions. Treat existing behavior as evidence. Keep a narrow correction local. A design request alone authorizes no implementation, installation or external action.

Follow the target project's design guidance and authorized verification route. Preserve saves and sessions. For The Crossing, start game-asset and assembled visual reviews with $crossing-atlas-mesh. Follow [player memory safety](../../../Crossing/Tools/Scheduling.md#player-memory-safety) for hands-off, offscreen checks.

Open only what affects the decision.

- [Battlefield and controls](references/battlefield.md) covers attention, selection, camera, orders and partial outcomes.
- [Launch, lobby and results](references/session-flow.md) covers first play, loading, readiness, interruptions and replay.
- [Settings and accessibility](references/settings.md) covers preferences, rollback, input and focus.
- [Verification](references/verification.md) covers substantial changes, risky interactions and acceptance claims.

## Find → act → understand → recover

Use familiar verbs and stable positions. Show common actions before teaching shortcuts. Give essential actions visible pointer and keyboard routes where supported. Display effective bindings. Keep required actions, labels and blocked reasons accessible without relying solely on hover, color, sound or a chord.

Show who may act, how to cancel and what happens when context changes. Distinguish preview, sent, accepted and executed orders. Separate local preferences from host rules and requested, effective and saved values. Respect what each seat may know across text, summaries, audio, caches, accessible output and role changes.

## Check The Crossing’s HUD

When changing preset persistence or semantics, check save and reload for the [local presets](../../../Crossing/Assets/Client/RidgeHudSettings.cs) Balanced (default), Immersive, Command, High contrast and Custom. Exercise temporary Cinematic separately. Check how an attempt to load it from disk is handled and report any gap against the persistence requirement. Verify that leaving Cinematic restores the prior preset and preserves selection, perspective, orders and seat knowledge.

[Measure painted coverage and blocked battlefield input separately](references/verification.md#reader-and-visual-evidence) in matched moving views. Aim for 8–12% visible coverage when idle, 12–18% with normal selection, 18–25% expanded tactical and 0% in optional Cinematic. Derive drawing and hit regions from one layout. Preserve essential cues and test both gaps and controls.

## Show the result

For design, let a new reader attempt the task without explanation. Show just the affected state for a small fix. For a substantial flow, compose a screen or annotated wireframe showing hierarchy, key copy, normal state, first consequential change and relevant blockage, cancellation or recovery. Include checks. Label sketches, interactive prototypes and observed builds accurately.

Ground a substantial visual pass in a named world reference or label a proposed motif. Carry it from expressive launch art through functional menus to quiet field cues. Show what reads first and second, what protects type and what yields under pressure. For visual finish show a styled frame at intended size over representative play, with crops where useful. Leave unobserved contrast and motion unverified.

For affected interaction implementation or review, verify the actual seat, visible subject, displayed frame, click and outcome through [ordinary controls](../crossing-playtest/SKILL.md#check-orders-with-labels-on). Check [mixed Gather and partial outcomes](references/verification.md#interaction-checks), refusal and recovery. Record what was observed and what remains untested. A direct command cannot establish desk input.
