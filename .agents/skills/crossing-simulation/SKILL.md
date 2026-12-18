---
name: crossing-simulation
description: Run or interpret The Crossing's Watch AI vs AI diagnostics for fault injection and detector certification, unattended simulation batches, system coverage, replay, speed parity, gameplay outliers, memory growth, performance regressions, paired map and balance investigations in RTSGame.
---

# Investigate a simulation

First locate the requested checkout. Check `git status -sb`, `git rev-parse HEAD` and whether `Crossing/Diagnostics/README.md` exists there. Run from its repository root. If given an existing case, read its report and manifest before rebuilding. Preserve its exact executable and neighboring DLL, runtime configuration and dependencies for replay. Read-only analysis needs no build.

Choose the shortest workflow that answers the question.

- [Screen a population of matches](references/trends.md) for tick regressions, growth, unusual gameplay, map effects and faction or bank skew.
- [Certify or extend a detector](references/certification.md) for evidence requirements, negative controls and the limits of a pass.
- [Prove detection and discover issues](references/discovery.md) for fault controls, batch runs, interruption recovery, coverage gaps and prioritized replay.
- [Record, replay and compare](references/cases.md) for a freeze, crash, different result, speed claim, or complete verification.
- [Map, carrier, AI and economy](references/gameplay.md) for suspected unreachable resources, blocked returns, repetitive orders or missing credits.
- [Unity and host](references/performance.md) for CPU or GPU timing, frame spikes, memory cycles or multiplayer response.

## Prepare a fresh case

Use the existing isolated checkout or a clean disposable worktree for builds. Check available .NET 11, Python 3.10+ and any required native tools. Keep all timing sequential. Use the benchmark wrapper, leave unrelated jobs alone and wait for the isolation slot if occupied. Keep the desktop untouched. Never launch the app interactively or install a diagnostic build. Use existing evidence when remeasurement is unnecessary.

```sh
root="$(git rev-parse --show-toplevel)"
cd "$root"
cases="$(mktemp -d)"
worker="$root/Crossing/Diagnostics/bin/Release/net11.0/Diagnostics"
python3 benchmark/isolation.py dotnet build Crossing/Diagnostics -c Release
```

Keep `root`, `cases` and `worker` in the same shell or substitute their absolute values in later calls. Use a new child directory for each run. The wrapper changes working directory. For an existing case, set `worker` to its original trusted binary and skip the build. Only use interactive controls if separately requested and authorized.

## Close the investigation

Give the case path, build, actual inputs, observed tick or interval, first failing condition and smallest successful control. Separate autonomous evidence from injected failures, synthetic maps and explicit orders. State which comparison could still change the diagnosis. A passing window can contain leads and does not imply a winner. Keep traces private and out of commits. Do not change gameplay rules to make a diagnostic pass.
