# Worker evidence and speed parity

## Prepare a diagnostic worker

Use this workflow for hangs, crashes, timing, detector experiments or cases without recordings. Start at the **root of the complete owned development checkout** (or the sealed copy for the applicable qualification). Resolve only the [required operation](../../../../Crossing/Tools/dependencies/README.md#resolve-one-operation). Let [the scheduler](../../../../Crossing/Tools/Scheduling.md) admit each phase. Leave unrelated jobs and the desktop alone. Use the benchmark wrapper for exclusive timing. Never launch the game interactively or install a diagnostic build.

```sh
root="$(pwd -P)"
umask 077
cases="$(mktemp -d /private/tmp/crossing-cases.XXXXXXXX)"
export CROSSING_RECORD_DIR="$cases/records"
Crossing/Tools/check.sh preflight --target diagnostics
worker="$(Crossing/Tools/python.sh -c 'import json, pathlib; print(pathlib.Path(json.load(open("Crossing/Builds/Preflight/Release/diagnostics/managed.json"))["source"]["profile"]["TargetPath"]).with_suffix(""))')"
test -x "$worker"
```

Keep `root`, `cases` and `worker` in the same shell. Use a fresh child directory for each run. The benchmark wrapper changes working directory. For an existing case, keep the fresh recording root, skip compilation and use the trusted original executable. Restore `CROSSING_RECORD_SNAPSHOT` and `CROSSING_RECORD_FINGERPRINT` from the recorded `reproduce` command after checking its source.

For a historical incident, inspect `report.json`, `manifest.json`, `case.json` if present, the end of `checkpoints.jsonl`, `recent.json` and `worker.log`. Validate local provenance before replaying arguments. The worker and adjacent files are fingerprinted. Preserve changed-build comparisons as new cases.

Keep the case, its private scenario store and the same worker together through replay. The board seed leaves deposit locations and yields undecided. Use `--same-opening` for a clock comparison or [paired carrier routes](gameplay.md#isolate-a-blocked-return) and `--replay` for the original arguments and outcome. A missing or altered origin invalidates the comparison.

Follow the supervisor’s `recording.json` to the private history outside its case directory. A completed run names an `archive`. On failure preserve the entire `folder` under `$CROSSING_RECORD_DIR/probe/failed`, including `invocation.json`, the last sealed `latest.rcm` checkpoint and any failure evidence. Preserve needed archives before rotation. `CROSSING_RECORD_KEEP` defaults to 16 completed histories. For a [20-case survey](../../../../Crossing/Diagnostics/README.md#screen-for-unusual-behavior), give each batch its own private recording root and allow for its replays.

## Reproduce a symptom

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/original" -- --ticks 6000 --speed 10
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/repeat" --replay "$cases/original"
```

Replace the original directory with the supplied one for replay. The first command starts a fresh case. Place supervisor options before the separator and worker options after it. Replay accepts no changed inputs. An initial exit 2 signals an incident. Preserve that output and continue to replay even if a shell would normally stop on error. Replay exit 0 means the recorded signature repeated, including when the issue remains. Check `reproduced` and `status` together. For an audited run, also compare `auditHash` and inspect the individual leads. A passing game can reproduce the same suspicious behavior. Exit 1 needs investigation. A changed worker, incomplete timeline or startup failure is not a gameplay verdict.

For a managed gameplay exception, inspect `exception.json`, `recent.json` and the last completed checkpoint. Compare type, throw site, last completed tick and history with an unchanged replay. An earlier checkpoint audit can predate the throw. Keep stack traces private. A configuration or recording error is invalid evidence and needs correction before rerunning. A missing exception stack cannot certify a reproduction.

For a freeze, compare the final completed tick, phase and exit code. The supervisor reads both the shared completed-tick counter and heartbeat during play. Only progress resets the timer. Allow enough startup and checkpoint time. The shared counter may be ahead of the last saved checkpoint. Distinguish `no-progress`, `abnormal-exit`, a powered job whose countdown stopped while ticks advanced, and the overall `--limit` expiring. Review startup cost before choosing `--timeout`. A blocked thread alone does not prove deadlock. Use [the detector scorecard](discovery.md) to verify the monitor against injected failures and legal waits.

## Test a speed claim

Reserve this long matrix for an explicitly commissioned official release. Run from the unmodified sealed release copy with its matching worker. For bounded functional checks preserve every tick, observation, input and event against a matched control. Timing claims require the actual clock.

```sh
benchmark/run-comparison.sh --diagnostics --purpose official --worker "$worker" --out "$cases/rate-1" -- --speed 1 --ticks 54000 --interval 300 --pace 0 --observe 1
for speed in 8 10 0; do
  benchmark/run-comparison.sh --diagnostics --purpose official --worker "$worker" --out "$cases/rate-$speed" --same-opening "$cases/rate-1" -- --speed "$speed" --ticks 54000 --interval 300 --pace 0 --observe 1
  Crossing/Tools/python.sh Crossing/Diagnostics/compare.py "$cases/rate-1" "$cases/rate-$speed"
done
```

These runs feed virtual elapsed intervals. The matrix requests an intermediate audience read after each advance at every speed. Without `--observe 1`, only checkpoint projections run. Speed 0 advances up to 75 ticks per group. For actual pacing use fresh cases with `--pace 1` and nonzero speeds. Check `achieved` against completed ticks divided by the product of `case.json`’s `rate` and elapsed seconds, including checkpoint overhead. Keep per-tick work separate. Match all other inputs, including starts, rules, interval, observation, audit and tracing. Compare both final winner and tick only for terminal results. The comparator also checks hidden state, both seat packets and cumulative command and event history. Require each scheduled checkpoint and the exact terminal or budget tick once, even when both traces look alike. Compare uncompressed traces. For compact archives decompress a copy of the trace into a separate analysis directory with its case and result. Preserve the original evidence. To localize hidden state changes add `--fields 1` to both worker commands after the separator. This records per-field hashes and can substantially enlarge traces. Use short windows. A reported field is the first differing path in sorted order at the first differing checkpoint. Other differences may precede its cause.

Use retained exact checkpoints, field hashes and explain queries to localize the first mismatch. Rerun both sides with smaller checkpoint spacing only if needed; the live case launcher starts at zero.

## Run the verification suite

Run this complete diagnostic matrix only within an explicitly commissioned official release. Use [focused detector controls](discovery.md#challenge-the-detectors) for a local repair.

```sh
benchmark/run-comparison.sh --verify-diagnostics --purpose official --worker "$worker" --out "$cases/matrix" --ticks 6000
```

Check `injected-exception-batch/summary.json` for one reproduced P1 control. Exclude that batch from natural statistics. Look for completed `verified.json` and inspect the individual control folders. The matrix includes injected incidents, two live surveys, staged victory and draw, and separate short paced runs. If it stops early, inspect the last case and identify a changed condition before retrying. For a natural ending increase the tick budget only when that result matters. Do not count multiple deterministic schedules as independent matches for balance.
