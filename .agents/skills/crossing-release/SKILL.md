---
name: crossing-release
description: Build or verify The Crossing’s Revision 1 Mac player, perform an authorized development installation, or qualify a commissioned release and its recovery.
---

# Build and verify the Mac player

Start at the original Git root. Check `git status -sb`, `git rev-parse HEAD` and the requested inputs. Resolve [pinned tools](../../../Crossing/Tools/dependencies/README.md#resolve-one-operation) for this operation. Reuse matching build and test receipts while their dependencies still agree. Apply [player memory safety](../../../Crossing/Tools/Scheduling.md#player-memory-safety) to every player launch. Keep personal saves, installed games and active sessions intact.

| Request | Scope |
| --- | --- |
| Private landscape preview | Follow [mesh intake](../crossing-atlas-mesh/SKILL.md#create-the-landscape-first) and use offscreen development views. Skip Stage for preview selection. |
| Integrated landscape winner | Pair the [fresh menu check](#check-the-live-menu) with [both HUD perspectives](../crossing-playtest/SKILL.md#choose-the-evidence). Leave the installed game alone. |
| Ordinary Mac build | Build and inspect the signed Stage player. Leave the installed game alone. |
| Authorized development installation | Verify the candidate and exact target, replace only that application and verify the installed bytes. |
| Commissioned release | Follow [release qualification](references/qualification.md) for source, package, helper, reader, recovery and delivery checks. Publication requires explicit authority. |
| Diagnostic capture | Use [offscreen Watch](../../../Crossing/Tools/Watch.md) in a separate copy. Never install or distribute diagnostic players or overlays. |

## Build Stage

For changed art first use [mesh intake](../crossing-atlas-mesh/SKILL.md). Create a [sealed workspace](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) at the selected revision with only authorized changes. Keep it `held` through the last planned check, then release it with its owner receipt. Verify the seal before import. Keep diagnostic inputs and private materials outside the candidate.

From the copy root, use [compilation preflight](../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) for affected sources when matching references exist. For example, `Crossing/Tools/check.sh preflight --target client --target editor` checks both targets without opening Unity. The Editor launcher already requests its own preflight when imported assemblies exist. Let [scheduled launchers](../../../Crossing/Tools/Scheduling.md) reserve each phase directly. Give independent writers separate projects, caches and destinations.

For a build alone run `Crossing/Tools/build.sh`. For an install candidate, use this **instead** from the verified copy root. Set `evidence` to a fresh absolute private directory outside the copy.

```sh
CROSSING_VERIFY_PACKAGE=1 Crossing/Tools/build.sh > "${evidence:?}/build.log" 2>&1
```

For either build, when a [matching private batch](../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch) passed with exactly one `SCALE_OPENING`, use `Crossing/Tools/build.sh --openings /absolute/path/to/suites/receipt.json` in place of the bare build command. Preserve the candidate flag and log redirection for an install candidate. Keep the batch intact until verification and any planned reuse finish. The build verifies the inputs and reuses only the opening journeys. A mismatch stops the build. Omit the option to run the traditional checks afresh.

This checks Editor access, builds the host, runs the [traditional checks](../../../Crossing/README.md#project-checks), builds the Mac plug-in and packages the ARM64 IL2CPP player. It signs and verifies `Crossing/Builds/Stage/The Crossing.app`. The flag checks the native player and IL2CPP metadata for required game content and diagnostic markers and compares Stage against the signed temporary copy before cleanup. Keep the signed comparison in `sign.log` with its JSON line containing `cdhash`, `helper`, `entries` and `payloadSHA256`. A sealed workspace enables this comparison automatically. Keep the explicit flag for a candidate. The builder prints a private `Stage evidence` directory. Retain `sign.log`, `smoke/receipt.json` and `smoke/unity.log` there. The receipt binds the same signed files before and after an offscreen match, including rejected placement, combat, save, reload, replay and retirement of both servers. Check that the helper and binding controls passed and the application exited cleanly.

Require `save=confirmed refusal=reported reads=revoked closed=combined` in the smoke marker. The batch saves and leaves immediately, checks the restored position and submits an invalid title for the helper to reject. It holds real library reads across close and stages late completion, cancellation and failure. Staged write results exercise the warning for a closed issue panel and replay. The batch advances the menu handoff explicitly. The receipt verifies state and warning delivery to the menu. Avoid a second run on unchanged inputs. Full regression and independent acceptance remain separate at integration and release checkpoints.

Check the exit status. Inspect `server-build.log`, `checks.log` and `build.log` under `Crossing/Logs` for failures, including compiler and shader errors. Confirm the intended application and helper. Before [workspace retirement](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace), secure the source seal, package identity and relevant logs privately. Apply [project output retention](../../../AGENTS.md#project-output-retention) to superseded builds and menu captures after all comparisons. Preserve required signing, smoke, delivery and recovery evidence. The batch smoke uses a temporary profile, silent audio and explicit native graphics jobs. It closes its own process. The installed app, unforced graphics mode, audio output and physical presentation remain separate. Foreground testing requires permission.

On failure preserve the first diagnostic. Fix the missing prerequisite, stale input or build error before retrying. For an unexpected source change, compare the seal and prepare a fresh copy. Never promote an unexplained mismatch.

## Check the live menu

Reuse a matching signed Stage for a fresh default check. Start offscreen without pinned draws, study inputs, map selection or scenario injection. `--menu` exercises **Main Menu → Watch AI vs AI** and captures the public world. A diagnostic lobby or replay cannot substitute for this launch.

For [independent qualification](../../../AGENTS.md#world-generation) test fresh rolls, reject fallback and verify ordinary Solo and hosted games separately. Mark missing evidence unverified. From the verified copy root set `proof` to the `Stage evidence` directory printed by either sealed build. For a redirected build find it in the build log.

```sh
menu=$(mktemp -d /private/tmp/crossing-menu.XXXXXXXX)
Crossing/Tools/python.sh -B Crossing/Tools/stage_smoke.py --build-log "${proof:?}/sign.log" --menu --out "${menu:?}/ordinary"
```

Require exit zero and inspect `receipt.json`, `unity.log` and `menu/` privately. Independently compare fresh rolls and their recordings with the production contract. Check generated width and depth, relief on both axes, a dry shore approach, default settings and live commands. Verify the intended terrain layers and shader are active and visible. Test a valid roll and require rejection of wrong dimensions and fallback terrain carrying the current label. Inspect the weakest unedited views and motion across both territories, woodland, shore and overview. Check the [approach and patrol views](../../../Crossing/Assets/Client/StageSmoke.cs) at about 35 m and 5.9 m, then return to overview. Check wet contact separately in actual rain.

Use a fresh output for every run. To repeat a roll add `--draws MAP START` with the first receipt’s two `result.draws` integers. A failure may leave only `Stage menu draws=` in the Unity log. On the same survey match map, rules, settings, ticks, commands, replay fingerprint, camera and effective rendering. Across survey changes repeat the draws, compare comparable views and disclose changed terrain, poses and outcomes. Distinguish missing content, inactive features and shortcomings in active features.

After authorized delivery, pair `--installed --draws MAP START` with the signed receipt’s draws to check parity in an isolated profile. With `--installed` alone, expect a new roll. The menu check hits the real control through layout and captures the rendered world. Test HUD drawing separately. It cannot prove raw input, saved player preferences, wall-clock performance or physical presentation.

## Install only when authorized

Confirm the exact destination, current application identity and absence of active sessions using it. Leave other sessions and all personal data untouched. Before replacement, [compare the staged app and helper](references/qualification.md#compare-a-local-app-with-the-build-receipt) with the retained signed comparison. If absent, recover an equivalent verified receipt or rebuild with the flag before proceeding. Follow the [replacement and recovery steps](references/qualification.md#authorized-development-replacement) for the authorized payload. The release tool verifies packages and rehearses on replicas. It has no live installer. Repeat the same read-only comparison on the installed app.

If interrupted, identify both payloads before restoring the verified prior application within scope. Preserve failure evidence. After successful verification remove only this operation’s superseded temporary payloads. Retain the revision, required build inputs and digests for reproduction. Keep no permanent rollback copies.
