# Worker evidence and speed parity

Use the variables from SKILL.md. For a historical incident, inspect `report.json`, `manifest.json`, `case.json` if present, the end of `checkpoints.jsonl`, `recent.json` and `worker.log`. Validate local provenance before replaying arguments. The worker and adjacent files are fingerprinted. Preserve changed-build comparisons as new cases.

## Reproduce a symptom

```sh
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/original" -- --ticks 6000 --speed 10
benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/repeat" --replay "$cases/original"
```

Replace the original directory with the supplied one for replay. The first command starts a fresh case. Place supervisor options before the separator and worker options after it. Replay accepts no changed inputs. An initial exit 2 signals an incident. Preserve that output and continue to replay even if a shell would normally stop on error. Replay exit 0 means the recorded signature repeated, including when the issue remains. Check `reproduced` and `status` together. For an audited run, also compare `auditHash` and inspect the individual leads. A passing game can reproduce the same suspicious behavior. Exit 1 needs investigation. A changed worker, incomplete timeline or startup failure is not a gameplay verdict.

For a freeze, compare the final completed tick, phase and exit code. The shared counter may be ahead of the last saved checkpoint. Distinguish `no-progress`, `abnormal-exit`, a powered job whose countdown stopped while ticks advanced, and the overall `--limit` expiring. Review startup cost before choosing `--timeout`. A blocked thread alone does not prove deadlock. To verify the monitor, add one of `--fault freeze`, `crash`, `blocked`, `hold` or `diverge` to a fresh short live case. Use the hold as a negative control for the powered-production check.

## Test a speed claim

```sh
for speed in 1 8 10 0; do
  benchmark/run-comparison.sh --diagnostics --worker "$worker" --out "$cases/rate-$speed" -- --speed "$speed" --ticks 54000 --interval 300 --pace 0
done
for speed in 8 10 0; do
  python3 Crossing/Diagnostics/compare.py "$cases/rate-1" "$cases/rate-$speed"
done
```

This shortens wall time by feeding virtual elapsed intervals. A speed of 0 skips intermediate audience reads. For actual pacing, run fresh cases with `--pace 1` and nonzero speeds. Check `achieved` against ticks / (30 × elapsed seconds), including checkpoint overhead. Keep per-tick work separate. Match all other inputs, especially starts, rules, interval, audit and tracing. Compare both final winner and tick only for terminal results. The comparator also checks hidden state, both seat packets and cumulative command and event history. Narrow a disagreement by rerunning both sides with smaller checkpoint spacing around the first mismatch. Each rerun starts at zero.

## Run the verification suite

```sh
benchmark/run-comparison.sh --verify-diagnostics --worker "$worker" --out "$cases/matrix" --ticks 6000
```

Look for completed `verified.json` and inspect the individual control folders. The matrix includes injected incidents, two live surveys, staged victory and draw, and separate short paced runs. If it stops early, inspect the last case and identify a changed condition before retrying. For a natural ending increase the tick budget only when that result matters. Do not count multiple deterministic schedules as independent matches for balance.
