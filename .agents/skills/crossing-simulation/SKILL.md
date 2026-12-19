---
name: crossing-simulation
description: Record, restore, branch, migrate and verify The Crossing's authoritative scenarios. Investigate preserved failures, Watch replays, AI, gameplay and historical diagnostics in RTSGame.
---

# Investigate a simulation

Locate the intended checkout with `git status -sb` and `git rev-parse HEAD`. Check for `Crossing/Tools/scenario.sh`, `Crossing/Tests/SCENARIOS.md` and `Crossing/Diagnostics/README.md`. Read any supplied report and receipt before rebuilding. Keep the existing executable, neighboring libraries, runtime configuration, recordings and earlier results intact. Use a private folder outside the checkout. An authoritative history contains hidden information from both seats. Keep it out of Git, publications, player libraries and live client messages.

## Choose the smallest useful reproduction

Start with the [scenario recipes](../../../Crossing/Tests/SCENARIOS.md). Start with the [uv-managed project environment](../../../Crossing/Tools/dependencies/README.md). The recipes cover a recorded run, a batch, a declarative case and a compatible upgrade. Run those shell blocks from `Crossing` in one disposable checkout. The older diagnostic commands below run from the repository root.

1. **A failure exists.** Start with its automatic bundle. Read `case.json` and `failure.json` or `review.json`, then `recent.json` if present. Check the expected and actual observations, tick, applied input count, game version, rules, seed and build. Inspect `related-*` histories separately. If attribution is unknown, report it. Keep the last valid checkpoint even if the final history cannot be verified.
2. **A recording exists.** Use `verify` for the complete replay, then `replay` to restore the relevant tick. Include `--applied` for a particular operation boundary, including when paused. `--applied` counts from the start of the archive. Both the CLI and the [Watch camera runner](../../../Crossing/Tools/Watch.md) accept `--inputs` within one tick. Choose one boundary and verify its reported applied count. Keep those positions distinct. Check both seat views and any allowed full view when visibility matters.
3. **The question needs an alternative.** Use `fork` with recorded inputs as the control. Restore exactly the same starting position for fresh AI or no AI. Vary one choice. Use a JSON `run` case for named actors, legal orders, remembered values and bounded waits. Observe the actual simulation. Keep C# for assertions or staging that the common runner cannot express. Never present staged changes as autonomous behavior.
4. **No history exists.** Find a registered case with `list` and run it with `suite`. Tests capture histories by default. Supply a private absolute `CROSSING_RECORD_DIR` to the development host. Use `record` for a repeatable generated match. A seed alone cannot reconstruct missing commands from an old match. Use the diagnostic workflow below for freezes, timing and historical cases.
5. **A correction or schema change is ready.** Rerun `regress` against the original bundle with fresh output. For existing accepted inputs, `migrate` with the prior baseline. Apply declared defaults, aliases and exact conversions while preserving old enum IDs and assertions. Retain both versions for review on removed data, semantic changes, different outcomes, incompatible formats or changed checks. Accept a new baseline only after the original assertions, replay and applicable fingerprint comparisons pass. Review native bundle provenance before explicitly allowing a local host.

## Run a group or repeat a failure

Use `Tools/scenario.sh list --json` for canonical selectors and host requirements. Follow the [batch example](../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch) for the ordered group and comparison. `Tools/check.sh targeted` also accepts tools and catalogue checks. Prefer a named group over an environment flag.

On a failed command, preserve the sealed receipt and the first affected folder. Use `batch --retry RECEIPT --first --out NEW_DIRECTORY` through the same launcher. A trusted native rerun also needs an explicit `--allow-native 1` after verifying the helper. For a missing or stale helper, run `Tools/host.sh` on the same revision. Rebuild stale managed outputs by dropping `--no-build`. Reproduce the original assertion before deciding to update data.

For the interrupted paid-order exercise, use the private solo released recording from `design/review/ridge-foundry/waves/tools17/case24/README.md` as `$match`. From Crossing, run `Tools/scenario.sh replay "$match" --at 671 --applied 32`. At tick 671 the archive has operations on either side of the paused save. Resuming after every command at that tick tests a different position. Compare with `Tools/scenario.sh replay "$match" --at 698` and rerun the preserved assertions on payment, blocked exit and single release. A fingerprint alone cannot check those assertions.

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

Prefer a disposable source snapshot for builds. Reuse the existing isolated checkout when its inputs match. Verify .NET 11 and the tools for the selected operation with the [offline tool check](../../../Crossing/Tools/dependencies/README.md#resolve-one-operation). Keep all timing sequential. Use the benchmark wrapper, leave unrelated jobs alone and wait for the isolation slot if occupied. Keep the desktop untouched. Never launch the app interactively or install a diagnostic build. Use existing evidence when remeasurement is unnecessary.

```sh
root="$(git rev-parse --show-toplevel)"
cd "$root"
umask 077
cases="$(mktemp -d)"
cases="$(cd "$cases" && pwd -P)"
worker="$root/Crossing/Diagnostics/bin/Release/net11.0/Diagnostics"
Crossing/Tools/python.sh benchmark/isolation.py --resource managed --wait 600 dotnet build Crossing/Diagnostics -c Release
```

Keep `root`, `cases` and `worker` in the same shell or substitute their absolute values in later calls. Use a new child directory for each run. The wrapper changes working directory. For an existing case, set `worker` to its original trusted binary and skip the build.

## Close the investigation

Give the case path, build, actual inputs, observed tick or interval, first failing condition and smallest successful control. Separate autonomous evidence from injected failures, synthetic maps and explicit orders. State which comparison could still change the diagnosis. A passing window can contain leads and does not imply a winner. Keep traces private and out of commits. Do not change gameplay rules to make a diagnostic pass.
