# Verify detection and search for issues

Use the absolute `worker` and `cases` paths from [diagnostic worker setup](cases.md#prepare-a-diagnostic-worker). For saved results, start at the relevant report below. Keep injected controls separate from ordinary matches, including in totals.

## Challenge the detectors

Run the complete scorecard only for an explicitly commissioned official release using its sealed inputs, and use the bounded trigger pair below for local diagnosis.

```sh
benchmark/run-comparison.sh --scorecard --purpose official --worker "$worker" --out "$cases/proof"
```

Read `scorecard.md` and `scorecard.json`. Apply the [certification gates](certification.md). Check overall `passed`, then each fixture’s `accepted`, `checks`, target, delay and replay. A positive verdict by itself is insufficient. Check the shared clean opening and legal power hold for false alarms. Inspect each original and replay independently. Start with the symptom in `report.json` or `audit.json`, then open `injection.json` to verify the actual fault and tick. The requested trigger in `case.json` alone proves nothing.

| Fixture | Evidence to require |
| --- | --- |
| freeze | External watchdog sees no progress. Compare its wall time and last completed tick. |
| crash | Watchdog records an abnormal exit. Check exit code and tick. |
| exception | Check the last completed tick, exception type, throw site and stack. The official diagnostics matrix must prioritize and replay this case. |
| blocked | Same powered training job stays unchanged for a game second. |
| hold | Require a `denied` sample for the specific seat, producer and job with a positive countdown unchanged through a full second. The powered stall detector stays quiet. |
| diverge | An actor exceeds maximum health. |
| map | West home pickup lanes close on the detached opening map. Check east independently. |
| credit | A real delivery precedes disagreement with the independent ledger. |
| loop | Repeated rejected March orders produce a refusal lead. A passing window is expected. |

A missing receipt for a requested injection leaves the challenge unproven. A fired fault without a finding is a miss. Check for a wrong symptom, a preexisting alarm, a recorder error or an expired budget before crediting detection. Require the same symptom on [unchanged replay](cases.md). Reproducing a miss still leaves a miss.

To isolate a trigger boundary, compare two otherwise identical cases. This example ends one case before the requested fault. The longer one should contain the receipt and health incident and exit 2. Run it separately if the shell stops on errors.

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/before" -- --ticks 89 --pace 0 --fault diverge --trigger 90
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/after" -- --ticks 91 --pace 0 --fault diverge --trigger 90
```

`--trigger` sets the earliest eligible tick. Credit needs an actual delivery, loop waits for a decision and map requires tick 1. Use a full live trace. Leave enough time after injection for the detector's observation window.

## Run N ordinary simulations

Use the long survey below only for an explicitly commissioned official release. Run from the unmodified sealed release copy. Resume an authorized interrupted long survey with the same sealed inputs when its scope and permission remain current. A completed resume checks retained results without launching a worker. For a local fault use the [smallest matching case](cases.md#reproduce-a-symptom) and its control.

```sh
batch="$cases/search"
benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$batch" --count 8 --seed 68231 --ticks 126000 --speed 0 --replay-top 3 --keep compact
```

- Choose `--count` from 1 to 10000. Each pair shares a survey and starts, swapping factions on the west bank. An odd final case is unpaired. Check actual inputs in `plan.json` and the resolved board in each `case.json`. Do not count automatic replays as independent matches.
- Speed 0 removes sleeps and skips intermediate audience reads. Use `--speed 10` for paced 10×. Budget each match separately with `--ticks` (up to 216000), `--timeout` for no progress and `--limit` for total wall seconds. At 30 Hz a 54000-tick opening needs at least 1800 seconds at 1×. Choose a limit with headroom.
- `--keep compact` compresses selected bulky clean traces when smaller, preserving representative evidence. Read compressed files with `gzip -dc`. Use the default `--keep all` for direct checkpoint comparisons.
- Check `progress.json` for phase and completion. On interruption preserve the entire tree. Resume only a trusted plan with the original worker. Omit every override. Sealed attempts are reused and interrupted attempts remain in place. Follow each slot's `complete.json` to the chosen attempt. To change a budget or build, start a new batch.

```sh
benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$batch" --resume
```

Use the [survey and baseline workflow](trends.md) for measured signals, comparison statuses, population leads and evidence limits. The optional `--baseline` takes a completed batch directory on a new run.

## Review and follow up

1. Read `summary.md` and `summary.json`. Check requested versus completed counts and separate terminal games, tick windows, incidents and unusable evidence. A successful batch exit can include incidents. An incomplete case or replay mismatch needs investigation even if most matches passed.
2. Investigate P1 incidents first, then P2 leads. Within each priority, compare distinct affected cases before total occurrences. Counts exclude omitted details. Open the representative path for each signature. Check the first tick, actor, seat, target and omitted evidence where available. A group can contain several causes. Separate opening conditions by seat and code. Inspect all ledger rows for simultaneous violations. Match the evidence against the opposite faction placement on the same survey before drawing conclusions about the map.
3. `--replay-top` limits distinct representative cases, with zero disabling automatic replay. For each recorded repeat check the original signature, replay report and matching evidence. Read the group result. `untried` means no replay, `mismatch` means verification failed and `reproduced` requires both the replay signature and representative observation to match. Use [gameplay checks](gameplay.md) to isolate a cause. Confirm timing leads separately in [native measurements](performance.md). A recurring AI behavior can be legal. A handful of outcomes cannot establish human balance.
4. Read coverage across passing original cases, including windows. In `Crossing/Diagnostics/registry.json`, look up the signal, unit, suggested scenario, detector and regression. Inspect the per-case `coverage.json` counts and first ticks. An accepted order does not establish completion. One actor active for 200 ticks can generate 200 actor-ticks. Missing detector or regression entries indicate gaps.
5. For an exercised system, name the behavior observed and what the detector actually checks. For unexercised systems, select a scenario that reaches the missing condition. For unknown coverage, recover missing or invalid evidence first. An `uninstrumented` row has no Core signal. Use another probe such as Unity for rendering or loopback for networking. Keep hardware capability open until checked directly. Keep targeted checks separate from ordinary batch exposure.
