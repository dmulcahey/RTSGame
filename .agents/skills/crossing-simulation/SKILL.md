---
name: crossing-simulation
description: Record, restore, branch, migrate and verify The Crossing's authoritative scenarios. Investigate preserved failures, Watch replays, AI, gameplay and historical diagnostics in RTSGame.
---

# Investigate a simulation

Use this for simulation behavior, historical failures and replay. Inspect the existing receipt and first failure before rebuilding. Preserve the executable, neighboring libraries, runtime configuration, recordings and earlier results. Histories contain hidden information from both seats. Keep them in private storage outside the copy, Git, publications, player libraries and live client messages.

## Choose the smallest useful reproduction

In the original Git checkout check `git status -sb` and `git rev-parse HEAD`. For new runs use a [sealed copy](../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) with the project Python environment and .NET 11. From its `Crossing` directory use `Tools/scenario.sh list --json` for names, aliases and host requirements. Start with [recorded examples](../../../Crossing/Tests/SCENARIOS.md) or a named `Tools/scenario.sh suite SCALE` run. A successful replay establishes the recorded state. Rerun the actual assertions to check behavior.

1. **A failure exists.** Start with its automatic bundle. Read `case.json` and `failure.json` or `review.json`, then `recent.json` if present. Check the expected and actual observations, tick, applied input count, game version, rules, seed and build. Inspect `related-*` histories separately. If attribution is unknown, report it. Keep the last valid checkpoint even if the final history cannot be verified.
2. **A recording exists.** Use `verify` for the complete replay, then `replay` to restore the relevant tick. Include `--applied` for a particular operation boundary, including when paused. `--applied` counts from the start of the archive. Both the CLI and the [Watch camera runner](../../../Crossing/Tools/Watch.md) accept `--inputs` within one tick. Choose one boundary and verify its reported applied count. Keep those positions distinct. Check both seat views and any allowed full view when visibility matters.
3. **The question needs an alternative.** Use `fork` with recorded inputs as the control. Restore exactly the same starting position for fresh AI or no AI. Vary one choice. Use a JSON `run` case for named actors, legal orders, remembered values and bounded waits. Observe the actual simulation. Keep C# for assertions or staging that the common runner cannot express. Never present staged changes as autonomous behavior.
4. **No history exists.** Find a registered case with `list` and run it with `suite`. Tests capture histories by default. Supply a private absolute `CROSSING_RECORD_DIR` to the development host. Use `record` for a repeatable generated match. A seed alone cannot reconstruct missing commands from an old match. Use the diagnostic workflow below for freezes, timing and historical cases.
5. **A correction or schema change is ready.** Rerun `regress` against the original bundle with fresh output. For existing accepted inputs, `migrate` with the prior baseline. Apply declared defaults, aliases and exact conversions while preserving old enum IDs and assertions. Retain both versions for review on removed data, semantic changes, different outcomes, incompatible formats or changed checks. Accept a new baseline only after the original assertions, replay and applicable fingerprint comparisons pass. Review native bundle provenance before explicitly allowing a local host.

## Run a group or repeat a failure

For mixed work, see [project checks](../../../Crossing/README.md#project-checks). Use `Tools/check.sh quick --plan` for a small selection, `Tools/check.sh integration --plan` for broader coverage or `Tools/check.sh full --plan` for every provider. Inspect `inventory` and `selected`. Planning may compile Checks.dll. `Tools/check.sh targeted BOARD_LIBRARY skill-shell` runs a suite and a syntax check. Use `scenario-examples` to run the maintained recipes.

For a [batch](../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch), compare the full ordered workload and retain sealed receipts. On failure inspect `firstFailure`, its log and linked bundle. [Repeat the first failure](../../../Crossing/Tests/SCENARIOS.md#repeat-a-failed-batch-case) into fresh output, then rerun the original assertions after fixing it. The launcher reuses matching managed builds. If `--no-build` rejects a stale dependency or output, omit it to rebuild. Native providers require a matching `Tools/host.sh` build. Review the binary and commands before adding `--allow-native 1` to a batch, dispatch or regression.

For the paid-order exercise use the private `design/review/ridge-foundry/waves/tools17/case24/receipt.json` in the original checkout. Set `match` to the absolute path of `cases.solo.released`, resolved relative to `tools17`. Run `Tools/scenario.sh replay "$match" --at 671 --applied 32`. Confirm `cursor.tick` is 671 and `cursor.applied` is 32. Later commands at the same tick move past the paused save. Compare with `Tools/scenario.sh replay "$match" --at 698` and rerun the preserved assertions on payment, blocked exit and single release. Without the recording, report the missing fixture and use an available case for other claims.

Use [staged inspection](../../../Crossing/Tools/Watch.md#inspect-a-resized-unit) only for a named visual subject missing from a played match. Keep the staged marker. Record again after a physical edit. For an unchanged world, replay the same history through both private perspectives and retain the original negative result.

## Decide which evidence still applies

Keep a private receipt with the exercised source and dependency hashes, original archive and script hashes, effective rules, map, deployment and seed, harness version, build and environment, command position, assertions, result and prior comparison. Include camera and viewpoint for a visual stop. Reuse it only while the relevant dependencies and inputs match. Recheck movement-dependent cases after a movement change. Retain unaffected simulation results for a wording-only change and check the new label in the player. Run integrated regressions at release boundaries.

For performance work, feed both sides identical recorded commands, tick ranges, capture cadence and views. Verify the state and workload first. A fresh AI fork or replay of another seed changes the question. Run comparisons sequentially through `benchmark/run-comparison.sh`. Keep warm-up, measurement windows and recording overhead consistent.

## Historical cases, freezes and timing

- [Screen a population of matches](references/trends.md) for tick regressions, growth, unusual gameplay, map effects and faction or bank skew.
- [Certify or extend a detector](references/certification.md) for evidence requirements, negative controls and the limits of a pass.
- [Prove detection and discover issues](references/discovery.md) for fault controls, batch runs, interruption recovery, coverage gaps and prioritized replay.
- [Record, replay and compare](references/cases.md) for a freeze, crash, different result, speed claim, or complete verification.
- [Map, carrier, AI and economy](references/gameplay.md) for suspected unreachable resources, blocked returns, repetitive orders or missing credits.
- [Unity and host](references/performance.md) for CPU or GPU timing, frame spikes, memory cycles or multiplayer response.

## Prepare a fresh case

The linked historical examples start at the **root of the disposable copy**. Resolve only the [required operation](../../../Crossing/Tools/dependencies/README.md#resolve-one-operation). Let [the scheduler](../../../Crossing/Tools/Scheduling.md) admit each phase. Leave unrelated jobs and the desktop alone. Use the benchmark wrapper for exclusive timing. Never launch the game interactively or install a diagnostic build.

```sh
root="$(pwd -P)"
umask 077
cases="$(mktemp -d /private/tmp/crossing-cases.XXXXXXXX)"
Crossing/Tools/check.sh preflight --target diagnostics
worker="$(Crossing/Tools/python.sh -c 'import json, pathlib; print(pathlib.Path(json.load(open("Crossing/Builds/Preflight/Release/diagnostics/managed.json"))["source"]["profile"]["TargetPath"]).with_suffix(""))')"
test -x "$worker"
```

Keep `root`, `cases` and `worker` in the same shell. Use a fresh child directory for each run. The benchmark wrapper changes working directory. For an existing case, use its original trusted executable and skip compilation.

## Close the investigation

Give the case path, build, actual inputs, observed tick or interval, first failing condition and smallest successful control. Separate autonomous evidence from injected failures, synthetic maps and explicit orders. State which comparison could still change the diagnosis. A passing window can contain leads and does not imply a winner. Keep traces private and out of commits. Do not change gameplay rules to make a diagnostic pass.
