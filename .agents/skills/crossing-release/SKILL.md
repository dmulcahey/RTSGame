---
name: crossing-release
description: Build or verify The Crossing’s signed Revision 1 Mac player, perform a separately authorized local installation, or qualify a commissioned official release. Use mesh intake for private visual previews.
---

# Build and verify the Mac player

For automated release-tool tests, use the ordinary runner in an owned checkout with a fresh absolute output path. These tests grant no release or installation authority.

```sh
Crossing/Tools/check.sh targeted .agents/skills/crossing-release/scripts/test_release.py --out "$run"
```

Start at the original Git root. Check `git status -sb`, `git rev-parse HEAD`, the requested inputs and authority. Resolve [pinned tools](../../../Crossing/Tools/dependencies/README.md#resolve-one-operation). Use hands-off, offscreen checks with [player memory safety](../../../Crossing/Tools/Scheduling.md#player-memory-safety) on every launch. Protect personal saves, active sessions and the installed game. Foreground testing needs its own permission.

| Request | Scope |
| --- | --- |
| Private landscape preview | Use [mesh intake](../crossing-atlas-mesh/SKILL.md#create-the-landscape-first) and development views. Keep [diagnostic Watch](../../../Crossing/Tools/Watch.md) and overlays in a separate copy. Never install or distribute them. |
| Local build | [Build Stage](#build-stage), check the [fresh menu](#check-the-live-menu) and exercise the affected path. Stop before installation. |
| Integrated landscape winner | Also verify fairness, visible results and [both HUD perspectives](../crossing-playtest/SKILL.md#choose-the-evidence) on the same default. Preserve separate artistic and gameplay approvals. |
| Authorized local installation | Use the same checked signed copy. Verify [target, recovery and installed parity](#install-only-when-authorized). |
| Explicit official release commission | Follow [release qualification](references/qualification.md). Installation, rollback and publication each require separate authority. |

Local delivery never starts or waits for official work, even in the background. Independent whole-game functional acceptance (Step 6) gates tuning and population increases. Neither that decision nor later qualification gates local delivery. Hold an unsafe candidate and investigate uncertain impact with bounded checks.

## Build Stage

For changed art first use [mesh intake](../crossing-atlas-mesh/SKILL.md). Create a [sealed workspace](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) at the selected revision with only authorized changes. Keep it `held` through the last comparison. Verify the seal before import. Exclude diagnostic inputs, private materials and diagnostic import caches. For every package, including unchanged art, [verify the outbound contents](references/qualification.md) against approved sources and rights. Reuse only matching inputs and proof. Refuse unreviewed originals, private receipts and reusable restricted derivatives.

From the copy root choose [focused checks](../../../Crossing/README.md#project-checks) for changed consumers. Use [compilation preflight](../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) with matching references, for example `Crossing/Tools/check.sh preflight --target client --target editor`. The Editor requests its own preflight when imported assemblies exist. Reuse unchanged verified evidence. Let scheduled launchers reserve phases directly. Give independent writers separate projects, caches and destinations.

For a local build or install candidate, run this once from the verified copy root.

```sh
umask 077
evidence=$(mktemp -d /private/tmp/crossing-local.XXXXXXXX)
Crossing/Tools/build.sh --purpose local > "${evidence:?}/build.log" 2>&1
```

Local is the default. The launcher checks the source, stack allocation and smoke fixtures, toolchain and compilation before building the helper and ARM64 IL2CPP player. It rechecks the imported inputs and helper, signs `Crossing/Builds/Stage/The Crossing.app` and compares the package, plug-in exports, ordinary bindings and metadata. It then runs lifecycle and fresh Watch checks on the signed bytes. No package flag or opening receipt is needed.

Require exit zero. Set `proof` to the absolute `Stage evidence` directory printed in `build.log`. Inspect the following before accepting the build.

* Match the preflight seal to `freshSurvey.sourceSealSHA256` in `menu/receipt.json` and check the reviewed import changes in `after-inputs.json`. Match `sign.log` (`cdhash`, `helper`, `entries`, `payloadSHA256`) to `signed` in both `smoke/receipt.json` and `menu/receipt.json`. Check the associated logs and clean shutdown.
* Require `save=confirmed refusal=reported reads=revoked closed=combined` in the lifecycle marker. This run covers rejected placement, combat, save and reload, replay, revocation of pending reads, late warnings and retirement of both servers.
* Review the [menu result](#check-the-live-menu) and verify the changed behavior, including a control that would catch the original failure. A signed bundle alone is insufficient.

On failure preserve the first diagnostic, including relevant `Crossing/Logs/{server-build,checks,build}.log` output. Correct the cause before retrying. Prepare a fresh copy for unexplained source changes. Keep required private inputs, receipts and recovery evidence before [workspace retirement](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace). Apply [project output retention](../../../AGENTS.md#project-output-retention) after the last consumer.

## Check the live menu

Reuse the build’s fresh **Main Menu → Watch AI vs AI** evidence. Require normal defaults without pinned draws, study inputs, map selection or scenario injection. Check the survey stamp, dimensions, relief on both axes, dry shore approach, commands, independent recording verification and lobby return. Reject incorrect dimensions and fallback terrain even under the current label. Compare a valid roll with those failure controls when changing verification.

Inspect the actual subject, terrain layers and weakest unedited views in `menu/menu/` under `proof`. Check both territories, woodland, shore, approach and patrol at about 35 m and 5.9 m, motion and return to overview. Test wet contact separately in actual rain. With `pixels=unknown`, visible contribution remains unverified. Distinguish missing content, inactive features and visually weak active features.

For a fresh repeat or another affected route, use the sealed copy’s launcher with a new absolute private output outside the checkout. This example checks Solo control with normal workers and audio enabled.

```sh
run=$(mktemp -d /private/tmp/crossing-menu.XXXXXXXX)
Crossing/Tools/python.sh -B Crossing/Tools/stage_smoke.py --build-log "${proof:?}/sign.log" --solo --realtime 3472x2266 --out "${run:?}/solo"
```

* Choose exactly one menu route. `--menu` uses Watch, `--solo` deploys and orders a worker and `--host` uses a fresh private loopback guest. Inspect each receipt, Unity log and recording. Prove movement and the visible result of a Solo order. Test ordinary Solo and hosting separately for [world qualification](../../../AGENTS.md#world-generation).
* For frame or control repairs exercise fresh Watch and Solo separately at each size (`--realtime 3472x2266` or `--realtime 4128x2586`). Check the woodland-to-water pan, reverse, zoom, both seat views, routed vegetation, actors, fog, HUD, complete submissions, committed ticks, effective dimensions and memory trace. Report submission intervals and observed progress. Missing frames or unexpected refusals fail the run. Real-time checks exclude pinned draws, installed checks and hosting.
* Without `--realtime`, the short checks use silent audio and a worker override. For a controlled repeat use `--menu --draws MAP START` or `--solo --draws MAP` from `result.draws`. Match survey, rules, settings, ticks, commands, replay fingerprint, poses and effective rendering. Disclose changed geography or outcomes. Repeats cannot establish a fresh roll.
* These offscreen checks explicitly select native graphics jobs. Verify physical input, audio output, display latency, presented FPS and installed parity separately under the relevant authority.

## Install only when authorized

Record the exact grant, target, action and consumption. A prior installation grants no further permission. Verify the target and current payload against the retained receipt before reuse. Require a tested, usable recovery package or prove exact recreation and recovery before replacement. An empty rollback field supplies no recovery.

[Compare the staged app and helper](references/qualification.md#compare-a-local-app-with-the-build-receipt) with the retained signed comparison. Stop on a missing receipt, failed check, live session, uncertain ownership, changed target or unsafe recovery. Follow the [atomic replacement procedure](references/qualification.md#authorized-development-replacement). Confirm installed identity with the same read-only comparison. Only if the authorized target is `~/Library/Application Support/The Crossing/Current/The Crossing.app`, use `--menu --installed` for fresh play and add `--draws MAP START` on a separate run for matched parity. Check the changed behavior and report the installed identity, outcome and open claims.

On interruption or late failure preserve both identities and the evidence. Stop promotion, reopen affected decisions and notify Dave of the impact and tested recovery. Obtain explicit authority before rollback or reinstall. Retire only superseded owned temporary copies after verified success and final use. Preserve the necessary recovery inputs.
