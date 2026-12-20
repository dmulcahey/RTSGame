# Diagnose gameplay

Use the worker and output root from [diagnostic worker setup](cases.md#prepare-a-diagnostic-worker). Start with the supplied case or a matched live pair. Check `scenario`, `fault`, `audit`, board, west faction and resolved start index before interpreting the evidence.

## Trace a suspected resource problem

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/live" -- --seed 68231 --compact 0 --starts 0 --west 1 --speed 10 --pace 0 --ticks 6000 --audit 1
Crossing/Tools/python.sh -m json.tool "$cases/live/audit.json"
```

The default live full trace enables the audit. A reduced trace or staged terminal fixture omits it. A short opening can finish before the first delivery. For the same board and positions, swap `--west 1` (Far Shore) to `--west 0` (Custodians) to separate a bank-specific clue from faction behavior. Changing `--compact` changes geography. Changing `--starts` changes deployment. Vary one input per comparison.

1. Check `map.banks` by seat. Follow the home node and available alloy through open lanes, workers with outbound paths and workers with a complete return. Inspect individual attempts for worker, slot, coordinates and receiver. A null best trip means no completed candidate. The signed length difference is east minus west in millimetres. The probe checks workers separately at deployment. It cannot establish simultaneous lane capacity, later obstructions, naval access or map balance.
2. Check `banks` for actual decision counts, rejected and accepted commands, deliveries and last delivery tick. Compare cumulative expected credits in hundredths with the ledger evidence. Fractional carry, civic rack material and rare resources matter. A credit mismatch is stronger evidence than flat stock during active spending. Credits alone do not audit every purchase or refund.
3. Inspect `leads` even after a pass. Four repeated refusals can signal a bot retrying an impossible order. Use the action, actor, seat, target and last visible contact count alongside recent commands. A contact count cannot establish whether a particular enemy was visible. A legal hold, release, missing sample, receiver or cargo change restarts the eligible return interval. Motion resets the stationary timer. For a stationary loaded carrier, check receiver availability, strategic holds, disabled works and the observed interval before diagnosing path failure. `omitted` counts evidence beyond the bounded list. The last 256 records can age out. The refusal lead marks the fourth rejection on a distinct tick. Orders are issued before the next step. For a focused follow-up, copy the original inputs and end at least one tick after the lead. In a historical worker trace with seed 68231, starts 0, wide, west 1 and speed 0, actor 39 had three refusals at a 28921-tick cutoff. At 28922 the trace included the fourth refusal at 28921. Derive the actor and cutoff anew for current Standard runs. Keep this shorter case separate from unchanged replay.
4. For a read-only review, compare the saved report and repeat, including the state and audit hashes when available. Otherwise replay the original unchanged. Recheck the same case with a different schedule via [the comparison workflow](cases.md). Keep synthetic and natural results separate. To challenge the detectors, repeat the example with a fresh output and one of `--fault map` (detached west pickup obstruction), `--fault credit` (corrupt the first west delivery) or `--fault loop` (invalid repeated order). Expect a repeated-refusal lead for the loop even with a passing status. Check the [trigger receipt and scorecard](discovery.md) before counting a detection.

## Isolate a blocked return

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/detour" -- --route detour --seat 0
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/cut" -- --route blocked --seat 0
```

The blocked control intentionally exits 2. Read `route.json` before calling it a bug. Repeat on seat 1 in new directories. These are fixed-pad, no-fog controls with staged cargo and no autonomous opponent. Compare the route trace at ready, cut, crossing and delivery. For the complete cut verify the safe hold and manual recovery stages. A loaded worker should keep seven cargo, avoid early credit and deliver exactly once. The detour case must reroute automatically. The complete cut requires an explicit gather after reopening. A successful manual recovery cannot establish autonomous AI recovery. Compare the known and physical passage masks. These controls isolate link loss, not a user-supplied survey.
