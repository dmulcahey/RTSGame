# Investigate performance, economy, maps and balance

Use existing summaries for diagnosis. The long surveys below require an explicitly commissioned official release. Run the launcher from the unmodified sealed release copy with the matching worker. Use [focused cases](cases.md#reproduce-a-symptom) for a local repair. Use [discovery](discovery.md) to prepare the worker and output paths. Use the batch wrapper for these screens. Single-case worker output contains measurements and the ordinary audit. The batch performs interpretation and ranking.

## Run an ordinary survey

```sh
batch="$cases/survey"
benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$batch" --count 20 --ticks 126000 --interval 900 --replay-top 5 --keep compact
```

This creates ten boards with two faction assignments each. Speed 0 runs without sleeps. Use the same speed for both sides of a comparison. A count of 20 can populate the opening comparisons. It cannot guarantee enough finished games or decisive outcomes for balance. Read progress.json before trusting summaries. Look for failures, incomplete cases, withheld metrics and omitted advisory details. Replays never contribute independent votes.

## Compare tick performance

Preserve the original worker and its neighboring files separately before a rebuild. Use a completed natural batch with no failed attempts as the baseline. Keep machine, thermal conditions, competing work, runtime, rules, starts, pacing, interval and tracing comparable. From the new checkout, substitute absolute paths for the original batch and new worker. Use the same count and seed as the baseline to maximize matches.

```sh
benchmark/run-comparison.sh --batch --purpose official --worker "$worker" --out "$cases/candidate" --baseline "$batch" --count 20 --ticks 126000 --interval 900 --replay-top 5
```

The baseline snapshot is pinned in plan.json. Resume with the worker and output directory plus `--resume` only. Compare the supplied fingerprints against each build. Older references lack checksums for timing files. Use only trusted local evidence.

- `unmatched` means no comparable inputs or platform. `changed-workload` means a different history, result, order count or event count. Investigate gameplay parity first. `insufficient` includes windows shorter than 3000 ticks. `disabled` means no baseline.
- A regression lead needs p95 step cost at least 25% and 0.025 ms higher **and** p99 at least 50% and 0.10 ms higher. Matched inputs do not prove matching hardware. Repeat both builds under isolation before attributing a change.
- The tick budget screen counts at least three steps longer than one game tick after tick 300. Check result.json for the first crossing, count and post-warm-up peak. Step times include AI and simulation work. These counters cannot establish displayed FPS. Use [native measurements](performance.md) to reproduce a view at 1×.

## Read the investigation queue

Read summary.md first, then the corresponding group and case in summary.json. P1 failures take precedence. The measured signals below are advisory. Follow the representative link and check the preceding checkpoints. `observed again` means the same noisy timing or memory condition passed its threshold on an unchanged gameplay replay. `not observed again` means the state matched but the measurement did not recur. Keep both samples. `untried` can mean the representative budget was exhausted.

- **Memory growth.** Require at least nine checkpoints. The detector compares the minimum managed bytes and working set in each chronological third. Both must grow by at least 4 MiB per transition and 16 MiB overall. Check collection counts, units, allocation volume and match phase. A missing flag does not exclude slow growth. Separate workers cannot establish retention across matches. Check repeated equivalent idle points and retained objects in the same process.
- **Opening drought.** At a sampled tick from 90 seconds onward, one bank has no deliveries while the other has at least 15. Inspect deployment, resource access, workers, routes, legal holds and receiver capacity. Compare the swap.
- **Quiet front.** After actual damage, three game minutes with unchanged sampled damage count, delivery counts and net live actor count warrant a look. Check queued orders, movement, research, defensive choices and exhausted resources. Net unit count can hide replacements. Neither a quiet interval nor a cutoff decides a winner.

## Compare groups of games

Check Population leads and Swapped factions. Open `paired.pairs` for both case paths, terminals, home trips and delivery totals. Use `openingOutliers` for the measured opening and cohort statistics. Spare replay slots recheck representative examples. A sample match does not add a vote. A population result requires new independent boards for confirmation.

- Compare the first checkpoint at or after five minutes among at least five distinct boards with the same width, west faction and checkpoint tick. Flag orders, damage events or live unit counts when distance from the median reaches the largest of six median absolute deviations, half the median and the absolute floor (50 events or orders, 10 units). Check the opposite assignment and rerun additional boards.
- A map lead requires the same bank in both swaps to have the longer home trip by at least 2 m and 1.5×, or at least twice as many deliveries with the higher count at least 100 after both games reach ten minutes. Inspect routes and combat losses before blaming geography.
- For each distinct board use the lowest paired start. Two outright wins by one faction constitute a faction sweep. Two by one bank constitute a bank sweep. Windows and draws are reported separately. For each dimension require eight or more sweep boards, at least a 75% directional share and a 95% Wilson interval lower endpoint above 50%. The denominator excludes boards without that type of sweep. This is a screening heuristic for these bots, not an overall win rate. Report both counts, interval, withheld comparisons and raw outcomes. Confirm on held-out boards and with humans before considering rule changes.

## Challenge the screens

Run the [scorecard](certification.md) and read `discovery/proof.md` and `discovery/proof.json` inside its output. Confirm a clean opening and each replay, then inspect receipts separately. Slow delays 18 steps. Retain holds ten touched 4 MiB chunks. Check the sampled allocation deltas versus the corresponding clean process, within 0.5 MiB per interval. A receipt alone cannot prove the full schedule. Drought delays western harvesting. The first two must preserve clean game history. Drought should change it. Evaluation delay is measured to the end of the 3600-tick observation window. The tick in a finding can mark an earlier symptom.

The paired, baseline, outlier and quiet-front controls use deliberately changed observation records. They establish analysis behavior only. Never include these or the injected worker cases in a natural survey. Preserve results when a check fails, identify a changed condition and repeat the affected comparison before trusting the screen.
