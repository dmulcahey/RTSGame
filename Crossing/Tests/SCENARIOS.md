# Reproduce a Ridge match

Reproduce a failure at its last known good cursor. Start from the tracked input and its commands, or use the game and Admin to author a legal state. Test the production transition against a separate expectation. Label staged setups and deliberately invalid controls. A filtered report cannot restore a match.

## Track test inputs

Commit every game or simulator recording used by a test or required control. Keep the recording, required companions, versioned setup and independent expectations together under `Tests/Fixtures/Scenarios/<case-id>/` or `Tests/Fixtures/Situations/<recipe>/`, as applicable. Share inputs only when their state and scope match. Preserve the commands, seat, cursor and original assertions. Regenerate stale checkpoints from their recipes. Routine run outputs are not test inputs: keep them in the run directory and retain only needed diagnoses.

Use `Tools/scenario.sh fixture verify Tests/Fixtures/Scenarios/watch-clock` or the `solo-admin` folder to verify either scenario. Run `Tools/check.sh targeted SYNTHETIC_INPUT scenario-examples --out "$run"` with a fresh absolute output path. The same run exercises the issue reader’s three-file format in [PositionIssue](Fixtures/PositionIssue). [PositionIssueFixture.cs](PositionIssueFixture.cs) produces that synthetic Solo capture through the game recorder. Keep its `match.rcm`, `issue.json` and `steps.json` together. The checks require the recorded West headquarters and reject a changed perspective or command.

Check schema, origin, decoded content and the rights and data allowlist automatically before staging, sharing or writing CI artifacts. Apply those checks to every companion, even opaque files. Include deliberately invalid synthetic inputs only as explicit rejection controls. Review the exact staged bundle with the change. No additional per-record approval or synthetic replacement is needed for ordinary game data, including actual player incidents. Reject unknown or secret-bearing inputs. Preserve the original incident and its independent regression assertions; keep in-game seat disclosure correct.

Run ordinary tests with checkout-relative inputs and declared tools. A current assertion determines the result. A prior run, private archive or installed game cannot be a prerequisite. Keep routine outputs in the run directory and retain only needed diagnoses. Genuine historical playback and official qualification keep their own authorization.

## Choose and maintain a saved preparation

Use a saved preparation for each new or materially affected gameplay case with costly, repeatable setup that can be separated from the behavior under test. The ordinary test restores the exact situation, executes the behavior through current game code and evaluates independent assertions. Keep inexpensive pure logic, schemas and validation checks direct. Exercise fresh generation, fresh AI decisions, networking, save/load, replay, rendering and performance through the live paths those claims require.

### Create or convert a case

1. Reach a legal state through the [production game, Admin or simulator](#declare-the-behavior-you-want-to-test). Label deliberate test staging. For an existing case, use [compiler discovery](../Tools/PreparationDiscovery/README.md) to identify the exact independent owner, source boundary and typed live-out values before the behavior under test. Preserve every independent assertion and the original draw.
2. Register the exact preparation and owning case in the saved-situation catalogue. Run the original and restored case with the scheduled launcher from `Crossing` in an owned, writable [development checkout](../Tools/dependencies/README.md#use-a-disposable-workspace). Use fresh absolute output paths outside the checkout. Test a representative case after changing capture or runner interfaces before submitting a larger independent cohort.

   ```bash
   Tools/scenario.sh fixture convert-batch SUITE.CASE [SUITE.CASE ...] --output "$run_root/conversion"
   ```

   Use the exact independent case IDs, not repeated aliases. This captures the actual original execution, installs its exact generated preparation companions and executes the restored case and deterministic comparator. Inspect the per-case original, restored and proof outcomes. A red original with a matching restored failure is a qualified **red** conversion, not a passing regression. A cut not reached, missing evidence or an infrastructure failure must remain unqualified. Preserve the original failure and fix gameplay separately; do not redraw for a pass.

3. Retire the procedural setup only when its replacement is proved for every affected case and variant. Remove unused author code, duplicate bindings and fallback paths in the same change. Keep an original path only while an unresolved case genuinely requires it. After removing superseded setup, run the affected ordinary tests from the tracked inputs in a [clean checkout](#check-a-clean-checkout).

### Keep preparations current

A saved situation contains `original.rcm`, `inputs.json`, `expected.json` and `source.json`. Commit the exact four companions, case-to-recipe binding, typed recipe and affected tests together. Inputs describe the original opening, semantic operations and typed values; the recording retains the verified boundary. Preserve the independent gameplay assertions in the test body; a matching fixture boundary is not a gameplay result.

When production signatures change, refresh the typed operations against [current compiler facts](../Tools/PreparationDiscovery/README.md) before rebuilding. Use the registered recipe to rebuild against current simulation, state, terrain and rules. Verify the result before replacing tracked inputs.

```bash
Tools/scenario.sh fixture prepare RECIPE --output "$run_root/recreated"
Tools/scenario.sh fixture verify BUNDLE
```

Use the exact prepared bundle directory printed by the first command as `BUNDLE`. Recheck the owning cases and independent negative controls. Do not change assertions or expected values solely to accommodate a failed reproduction, edit recorded version fields to force playback, or retain obsolete game readers for routine fixtures. Review a deliberate gameplay change separately.

### Recover or inspect a conversion

Capture one raw observation archive per world from the actual original execution. Reuse it for each applicable marker selection. Preserve the draw and leave unsupported or unreached cuts unresolved. Use a private JSON manifest of exact owning cases and registered markers.

```json
{"SUITE.CASE":{"fixed":["named-marker"],"occurrences":["repeated-site"]}}
```

```bash
Tools/scenario.sh fixture capture-marker-group MANIFEST --output "$run_root/observed"
```

Use the absolute manifest path. Fixed markers have one identity; repeated sites record separate zero-based occurrences. Read the actual per-owner marker index and statuses: accepted observations identify the world, tick, applied inputs, typed locals and assertion cursor; rejected or unreached markers are not substitute checkpoints.

To inspect a raw observed point, use the exact owner directory containing `markers.json` as `INDEX`, and that owner's corresponding `worker-evidence/<case>/records` directory as `RECORDS`:

```bash
Tools/scenario.sh fixture fork-marker SITE INDEX --records RECORDS --occurrence N --output "$run_root/cut.rcm"
```

Omit `--occurrence` for a fixed marker. Supply both `--at T --applied N` for an earlier verified cursor; the recorded typed locals belong only to the exact observed cut.

To materialize selected points as ordinary preparation candidates, first register the exact typed recipe and compiler-described source/case binding. Supply an absolute selection JSON file (array of rows), such as:

```json
[{"Site":"repeated-site","Occurrence":0,"Recipe":"prepared-case","Tick":null,"Applied":null}]
```

```bash
Tools/scenario.sh fixture promote-observations OWNER INDEX --records RECORDS --selection SELECTION --output "$run_root/candidates"
```

Use null tick and applied fields for the exact named cut; an earlier cursor requires both exact numbers and a registered recipe that does not depend on unavailable marker locals. Use `"Occurrence":null` for a fixed site. Promotion reconstructs the preparation with the current recorder and emits candidate companions in the output directory under `<site>@<occurrence>/<recipe>/` (or `<site>/<recipe>/` for a fixed marker). It does not prove the original test's suffix or convert an assertion; install only verified candidates, bind their owning case and run the ordinary replacement and deterministic equivalence checks before retiring setup.

For a promoted observation from a passing original case, qualify the ordinary replacement using an absolute JSON manifest (array of cases). Each row has `case`, `original` (the actual owner evidence directory), `cuts` (the parent of the exact promoted recipe directories), `markerIndex` (actual `markers.json`), `group` (the original owner's marker selection) and `markers`. Each marker binding gives `recipe`, exact reached `token` (site or site@occurrence), zero-based assertion slice bounds `start` (inclusive) and `end` (exclusive), and boolean `earlier`. The launcher derives the required assertion slices from the actual retained sequence and binds the complete original histories automatically. Do not create a separate projected evidence folder, synthesize a passing declaration or substitute another run's history. This raw qualification path requires an actually passing original; keep red observations visible and use the direct conversion path when its equivalent-red proof is applicable.

```bash
Tools/scenario.sh fixture qualify-observed QUALIFICATION --output "$run_root/restored"
```

Do not rerun a valid original capture because restored verification was interrupted. For a direct conversion, continue from its intact original capture root:

```bash
Tools/scenario.sh fixture finish-captured ORIGINAL_ROOT SUITE.CASE [SUITE.CASE ...] --output "$run_root/restored"
```

For either qualification, rerun the same command with the same exact prior output directory to resume an interruption. The launcher verifies the case, build, inputs and retained ordinary evidence before continuing an unfinished proof; it does not rerun a completed, unchanged ordinary execution. Preserve incomplete or unpinned results as unresolved rather than redraw silently. Use fresh directories for independent attempts. Keep actual run logs, private operational recovery state and proof output outside Git unless an artifact is explicitly needed as a tracked test input. Ordinary tests depend only on checkout fixtures and the current test code.

### Completion

When qualifying the workflow, fork the exact marker and an earlier cursor in the same history, promote a retained marker, and resume an interrupted batch in the same output directory. Substitute a different case or marker selector against the retained evidence and require refusal before accepting a result.

When bulk conversion is explicitly commissioned, reconcile every due gameplay predicate with its ordinary executable case, fixtures, current assertion result and any unresolved conversion. Count a matched red, blocked case and unexecuted cut separately from passing results. Measure equivalent end-to-end work, including preparation, compilation, queueing, execution and retries; record ordinary test speed separately. A larger fixture count, a saved marker or a green comparator alone does not establish the required coverage or speedup.

After qualified replacement, remove migration-only authors, partial conversion branches and temporary family-specific migration helpers when their last consumer is gone. Compiler discovery and conversion-patch generation are tools for converting existing source, not runtime dependencies or prerequisites for routine test execution. Retain the reusable discovery, typed capture, restore, regeneration and deterministic verification paths; retire temporary plans, one-off family generators and redundant migration evidence after their final consumer.

## Check a clean checkout

For this specific sealed qualification (not routine development), start at the root of an isolated Apple silicon checkout. Supply a direct `.git` directory, local objects, no remotes, no hidden index entries and only the exact candidate’s tracked files. For this qualification, when applicable, the [rights reader](../Tools/KitTransfer/source_rights.py) requires the approved `refs/heads/main` and, when that base predates the product registry, `refs/crossing/reviewed-products`. Missing reviewed inputs block the run. Never assign those refs to the candidate to satisfy a check.

Use the [locked toolchain](../Tools/dependencies/README.md). With approved wheels cached and setup authorized, run `./Crossing/Tools/python.sh --setup --offline`. Supply the selected SDK, runtime and other [runner prerequisites](../Tools/checkout_inventory.json). Keep credentials, prior outputs and private sources outside the runner. Set `run_root` to a new, direct, absolute directory with mode 700 outside the checkout. Each selection needs a fresh output path.

```bash
revision="$(git rev-parse --verify HEAD)"
./Crossing/Tools/check.sh checkout discover --revision "$revision" --run-dir "$run_root/discover"
./Crossing/Tools/check.sh checkout quick --revision "$revision" --run-dir "$run_root/quick"
./Crossing/Tools/check.sh checkout affected --revision "$revision" --run-dir "$run_root/affected" \
  --changed Crossing/Assets/Core/FormationSlots.cs
./Crossing/Tools/check.sh checkout editor --revision "$revision" --run-dir "$run_root/editor" \
  --editor-role unity-editmode
./Crossing/Tools/check.sh checkout editor --revision "$revision" --run-dir "$run_root/host" \
  --editor-role unity-editmode-host --allow-native
./Crossing/Tools/check.sh checkout portable --revision "$revision" --run-dir "$run_root/portable" \
  --allow-native --editor-role unity-editmode --editor-role unity-editmode-metal \
  --editor-role unity-editmode-host
```

`discover` reconciles discovery and lists unresolved bindings without running the cases. `quick` and `affected` cover only the selected ordinary providers. Read `checks/summary.json` for separate Editor work, other follow-ups and held official checks. `portable` requires all ordinary bindings and runner roles. Missing prerequisites, incomplete results or unresolved bindings block acceptance.

The three Editor roles require the pinned Editor, modules, packages and a test entitlement. `unity-editmode` and `unity-editmode-host` use Null graphics. The host role and native checks require `--allow-native`, the same-source native helper, its AOT and Xcode dependencies and isolated local links. `unity-editmode-metal` requires Metal activation and readback. Run only authorized offscreen checks.

Inspect `inventory.json`, `checks/` and each `<role>.log` under `$run_root/<selection>/`. The launcher creates a disposable export under `project/` unless invoked in an exact registered export. Find NUnit XML under the export’s `Crossing/Logs/pipeline-test-*/tests.xml`. Keep generated evidence private.

The [CI workflow](../../.github/workflows/crossing-checkout.yml) uses the same commands. Exercise its parsed shell step offline with matching isolation and both success and failure controls. This verifies local behavior only. Provisioning, qualification and dispatch of the protected-main runner group require separate authority.

## Run a first case

From `Crossing` in an owned [development checkout](../Tools/dependencies/README.md#use-a-disposable-workspace), run `Tools/check.sh targeted scenario-examples`. The dispatcher runs one [reviewed workflow](../Tools/scenario_examples.sh) in a private Bash session. It executes the seven stages in order and never runs this guide or the [optional private capture recipes](#investigate-a-captured-position). Add `--jobs 1` to serialize nested batches. For a previous failure go directly to [investigation](#investigate-a-failed-run).

The launcher builds the .NET 11 checks and resolves arguments from the caller's directory. Choose a new private folder outside the checkout for `--out`, or use the temporary default. The check log identifies the private cases folder. The workflow calls it `$cases`. It holds the generated recording, rules, device settings, branch outputs and retry receipts. The recording includes all game perspectives. Do not leak hidden game state to a live seat or modify a player save or original recording.

The first stage exercises discovery, runs `WATCH_READBACK` through the direct suite command and checks rejection of an unknown selector. Run the separate `BOARD_LIBRARY` provider for its board, shore and carrying assertions. The walkthrough round-trips the capacity preset, validates local settings and records 60 ticks on seed 68231 with starting draw 7. It requests snapshots every 60 ticks and fingerprints every 15. The later branches use the tracked 300-tick recording. Independent batch cases use their own recording settings.

`record` starts a generated Ridge AI match. Use `--solo 1` for West with a host-controlled opponent. The game loads the same preset format as Admin. A positive tick count records both solo commitments. Use `--ticks 0` for an uncommitted start. The requested cover count applies when generating the survey. A known survey seed must agree with the recorded seed. `verify` replays the full history and checks authoritative fingerprints. `RestoredTick` identifies the checkpoint selected by `replay`. Reconstructing a seat’s observations can start earlier. Check the resulting tick, `Applied` count and observations. To stop among orders issued at the same tick, give `replay` or `fork` an absolute `--applied` count from the beginning of this archive, including earlier ticks. Omit it for the position after that tick's recorded inputs.

The five independent commands read the same recording. The two-tick window checks both the authoritative state and West’s report. Each fork writes its own `history.rcm`. Verify both branches together once those files exist. For a single replay use `Tools/scenario.sh replay "$cases/game.rcm" --at 89`. For a single fork use `Tools/scenario.sh fork "$cases/game.rcm" --at 89 --ticks 90 --ai recorded --output "$cases/one.rcm"`.

The second stage samples one fork for seat 0. It opens before the orders at tick 87 and includes every order through tick 89. The dispatcher compares `outputs` in `$cases/sampled.json` and `$cases/branches/west-window/output.log` and checks the final state and cursor against the separate replay at tick 89.

See [replay work](#investigate-a-captured-position) for the difference between a cold seek and a warm sample.

The `recorded` fork retains the original decisions inside a recorded interval. For fresh decisions choose `all` or a comma-separated list of distinct seat IDs in decision order. Deployment proceeds in order. On later eligible ticks controllers read their authorized views at the same point and apply decisions in the specified order. Use `none` for no new AI orders. Paired matches also accept `west`, `east` and the paired Watch step `both`. A held clock needs a legal resume before it can advance. For a standalone fork, use a new filename in an existing private directory. Keep the parent immutable.

In a replay case that needs only a perspective, omit the optional `actors` field. An empty object is invalid.

For private multiplayer checks, start with a production match and use [staged rosters](../Tools/Scale.md#use-a-private-active-roster) for explicit controls. A staged recording includes all perspectives and stays outside player libraries. Compare the roster and every authorized projection after restore. A Full observation and a private seat on the same team have different access. Use the recorded result and participant directory to interpret the winner. Seat 2 can win.

To continue locally from a live test match, call `game.CaptureCheckpoint()` and restore with `checkpoint.Restore()`. This carries the scale, seed and staging label with the state. Start a new recording on the restored match. Raw state bytes alone cannot establish the origin and cannot be recorded. To keep earlier inputs or request an exact tick and applied count, fork a verified recording.

Scope deliberate changes with `Scenario.Edit`. Finish the edit before publishing or capturing the attached recorder. A clock jump seals the previous stream at the pre-edit position and starts a staged stream at the new tick. Keep both histories for diagnosis.

When a test replaces an actor with the same ID, record the edit through the scenario fixture boundary. A new attachment ends the old sighting even if the serialized actor fields match. Use current scripts and recordings only. When a format or rule changes, record a fresh control through production setup and reapply the independent assertions. Keep original inputs and any evidence needed to explain a divergence.

## Inspect rules and device settings

From `Crossing`, `Tools/scenario.sh rules` reports each preset field with its exact key, label, range, step, unit and scope. Check `live`, `actor` and `future` before requesting an edit. Use `--key capacity` for one field. With a preset field filter, `--output` still writes the entire editable preset to a new path. The match-only Guard launch key is separate. Inspect it without `--rules` or `--output` as described below. Edit a copy and validate with `rules --rules FILE`. Pass that same file to `record --rules FILE` and compare the returned digest with the replay cursor. AI recordings require fog enabled. Staged units use a separate setup. In a batch, include the preset as an input and keep it unchanged.

`Tools/scenario.sh local-settings` lists the keys, bounds and displayed values of the player's device controls without reading personal preferences. Use `--batch 1` to see the fixed capture defaults. The local `hdr` preference accepts 0 for Auto, 1 for On and 2 for Off. Set `pacing` to 0 for Auto or select an allowed whole frame rate. Use 0 or 1 for `quality` (Performance or High) and `dynamicResolution` (Off or Auto). Automatic scaling needs adaptive workload. A preference only describes the request. Validate a session with `--file FILE`. Use one ASCII `key=number` per line and a regular file of 1–8,192 bytes. Supply unsigned whole numbers. Each key may appear once. Check `locked` and `effective` before comparing runs. Use [Watch settings](../Tools/Watch.md#compare-player-settings) to verify what the player consumed.

## Investigate a captured position

These optional commands require a private capture or a populated index. From the owned checkout's `Crossing` directory, point `issue` at the complete private folder reported by [Capture issue](../README.md#capture-a-problem-or-make-a-test). Check `issue.json` for the viewer and exact tick and operation. Preserve the complete `match.rcm` even if you selected one seat; it is valid developer test input. For **Create test from here** run `Tools/scenario.sh run "$issue/steps.json" "$issue/match.rcm" --output "$new"`. Only test exports have steps. Arrival, queue completion and loss of sight predictions explicitly use `"ai":[]` to advance beyond the capture without fresh decisions. For solo West recordings, inspect `admin` in `issue.json` for each administrative operation’s scope, applied position and accepted or refused outcome. Replay the archive to verify it. The recent `commands` list is bounded. In solo play, `receipts` contain recent decisions and ticket updates. Saved replay and local AI Watch captures leave them empty. Both use the recording cursor (`replay=true`). A live Watch capture pauses the observer independently of the simulation’s `paused` flag. Confirm the predicate and actual result.

Keep a Full-view export for developer investigation. To create a test or import a position, select a seat before capture. Choose AI A or AI B in live Watch and West or East in a saved replay. To add a player-seat capture to the private index, run `Tools/python.sh -B Tools/positions.py "$issue" --import-issue "$new"` with a fresh absolute directory outside the capture. Use `"$new/index.json"` with key `issue`. Import checks the archived recording, settings, cursor, recent commands and any test opening. It leaves the supplied steps unexecuted. Keep the original files with the index.

The import result’s `flight` section summarizes local diagnostic frames. With retained Watch frames, `liveWatch` distinguishes a local AI match from playback. `requestedX` lists the observed slider rates and `lowestAchievedX` is the lowest completed positive speed reading in the retained frames. A zero in a raw frame means the reading was unavailable or the observer was paused. Inspect nearby ticks and frame gaps for a complete stall. `hitchFrame` is −1 when no stall triggered a capture. `pressurePolls` counts distinct hardware readings. Each entry in `localMaxima` includes its own march sequence and source frame. Compare the same sequence in `issue.json` to follow a single command. For a direct pointer march, `pointerQueueMs` runs from the input event to the start of field dispatch. The preview, decision, acceptance and first visible movement clocks each begin at order submission. Hit testing between those two stages is outside the intervals. An absent interval is `null` in the summary and −1 on a sampled march. A frame without a march has no command clocks. A replay retains its applied cursor without live command timings. These values cannot establish display latency.

For a visible actor, start at or after the last observer cut within its current sighting. Choose the recorded seat, actor ID, field and absolute applied count. Use `--from-applied` for a cut within the first tick.

For `--why`, `--work-from` and position extraction, limit each window to 180 ticks and 4,096 inputs. From the last retained checkpoint at or before the opening cursor to the end, allow at most 3,600 ticks and 16,384 inputs. On refusal, shorten the window near a retained checkpoint while preserving the viewer boundary. Extraction includes the opening tick’s inputs, so check that the whole tick is in scope.

Reuse a result only for the same build, rules, recording, branch, seat and exact window. Match each tick with its absolute input count. Compare `outputs` before interpreting work. Retain the report with its exact authority digests.

* `seek.loadedTick` and `seek.loadedApplied` identify the state actually loaded. `seek.validation` covers the advance to `seek.checkpointTick` and `seek.checkpointApplied`, counting the loaded mark too. This prefix can precede the checkpoint limit above.
* `seek.suffix` covers the remaining advance to the opening. `catchupTicks` and `catchupInputs` include both parts. `windowMarks` counts subsequent mark checks. `restores` and `restoredBytes` count installed state payloads through the end, including staged fixture data. Archive decoding is separate.
* `allocations.seeks` gives each sampled cursor after warm-up. A fresh process can repeat earlier validation. For example, reaching tick 4,100 through checkpoint 3,600 can require 4,100 ticks from a cold start or 500 with verified observations.

```bash
Tools/scenario.sh replay "$match" --at "$tick" --applied "$applied" \
  --seat "$seat" --why "$actor" --field Health --from "$start" --change first
```

To diagnose travel at this exact cursor, run `Tools/scenario.sh replay "$match" --at "$tick" --applied "$applied" --explain-travel "$actor"`. Retain the output as needed. Compare `Participant` with the authoritative `Physical` facts and inspect `Witness` for a clear alternative. An unknown result leaves reachability unresolved. Check the before and after state hashes agree.

Use `--change last` for the latest change. A null `result` means no reportable change. `result.PrecedingOrder` gives context. Attribute the change only when `result.ConfirmedCause` names a cause. Private state digests and host traces must stay out of player reports.

For repeatable cases use a private [position index](../Tools/positions.py). Its version 1 format binds a recording and a hashed replay receipt or Watch stop to a purpose, workload, requirements, assertions and staging flag. Search first, then use exact keys from your index. These examples use a seat position named `natural-shot` at least two ticks into the match. Use a fresh absolute output directory for each operation.

```bash
Tools/python.sh Tools/positions.py "$index" --find shot
Tools/python.sh Tools/positions.py "$index" natural-shot --verify "$new"
Tools/python.sh Tools/positions.py "$index" natural-shot --extract "$clip" --lead 2
Tools/scenario.sh batch --plan "$clip/compact/plan.json" \
  --compare "$clip/compact/batch/receipt.json" --out "$repeat"
Tools/python.sh Tools/compare_measurements.py --factor repeat \
  --baseline "$clip/compact/batch/receipt.json" --candidate "$repeat/receipt.json"
```

A matched functional result with missing performance measurements confirms replay parity only. Isolate timing separately. Verification checks archive and cursor identity. Run behavioral assertions separately. Extraction includes all operations from the opening tick through the selected operation. It compares authoritative and seat digests with full replay. Recheck the original after a correction. Use `--watch-plan` for indexed Watch stops to retain their full sequences. To exercise seeded command combinations run `Tools/scenario.sh batch --out "$new" LEGAL_EXPLORE SIGHT_SHOT`. Preserve failing histories and promote the smallest legal reproduction that retains the original failure.

## Run a verified batch

Use the [project Python environment](../Tools/dependencies/README.md). Pick canonical keys and check host requirements with `Tools/scenario.sh list --json`. For a local control run `Tools/scenario.sh suite BOARD_LIBRARY`. Use the same case-sensitive key for direct runs, batches and targeted checks.

Local is the default. The [official suite list](Checks.cs) includes `SCALE`, `SCALE_OPENING`, `DUEL_MANAGED`, `NETWORK` and `STANDARD`. Running these requires a commissioned official release, sealed inputs and `--purpose official` after `Tools/scenario.sh`. This also applies to batch plans, retries and automatic regression bundles that would start those suites. Local builds and installations use focused cases and never wait for them.

Only `suite RIDGE_FOCUS` selects the abbreviated network coverage on a fresh run. An inherited `CROSSING_RIDGE_FOCUS` cannot shorten `suite NETWORK`. Reproducing a recorded failure restores its original switches.

Run `Tools/scenario.sh suite REPORT_DEMAND` to exercise a slow private reader, cancellation and loss of shared command. A late acknowledgment for the revoked view must leave the writer without a baseline. The next authorized view starts with a full report. The test also assigns a fresh connection to the same seat after restoring the recording. It does not exercise a public reconnect flow. The suite includes staged controls and checks queue and write durations internally in local `Stopwatch` ticks. The reported history and row copy counts measure logical bytes and cannot establish allocation size.

The batch launcher prepares one Checks build, freezes the executable and submits independent cases to the [scheduler](../Tools/Scheduling.md). Each case gets a separate process, working directory, temporary files, home, recordings and log. The scheduler sets the default concurrency. Use `--jobs N` to cap submissions or `--jobs 1` to reproduce the plan serially. Choose a new output directory that does not yet exist. Stage 1 of the [ordered workflow](#run-a-first-case) checks a fresh private draw with `BOARD_LIBRARY`. Stage 3 writes `$cases/comparison.json` and runs it twice from `$cases`. Both runs check `LAYOUT` and replay tick 89 of the same `game.rcm`. The second uses `--jobs 1` and compares against the first sealed receipt. Check the recorded run intervals before reporting that the first pair ran concurrently.

Use the same selectors in the same order to compare outcomes. To mix commands, pass `--plan FILE` with a JSON array of objects. For example, `[{"key":"opening","args":["suite","BOARD_LIBRARY"]}]` names one output. All inputs must exist before launch and stay unchanged. Finish a recording in one batch before using it in another. Keep actions that share state in one scenario.

When independent work exceeds the available slots, concurrent comparisons start the longest measured cases first. Without usable timings the runner gives live host suites priority. Console output can arrive out of order. The sealed `receipt.json` and first failed selector always follow plan order. Check `complete`, every expected key and command, and `failures`. Each row links its log by hash and reports admission and execution times under `timing` when it owns a reservation.

Compare only a sealed current batch with the same `workload` hash, ordered commands and input hashes. Check status, pass counts and recorded outcomes. Each isolated case uses the full recording allowance. A mismatch between the declared and retained history counts fails verification. Suite receipts compare all simulator and managed Drill histories by content and preserve duplicate counts. Live network boards and native Drill timing vary, so use a fixed recording for exact replay comparisons. Review the dependencies in `build.json` and the relevant script, recording, scenario, seed and configuration before reusing evidence.

In a commissioned official batch, `Tools/scenario.sh --purpose official batch --out "$new" SCALE_OPENING SCALE` shares [OpeningDeliveries](ScaleOpenings.cs) across the two suites, including the survey journeys on both widths. The `SCALE` row links that evidence under `openings` and still runs `ScaleOpenings` and its other probes. Verify `openingPair` lists the `SCALE_OPENING` case key first and the `SCALE` key second, regardless of dispatch order. Require identical controls and both successful results. A failed owner also fails `SCALE`. The seed 615 blocked patrol remains a separate `SiteTrial` control.

A direct suite or single-case retry runs that selector in full. Retrying both failed selectors together shares `OpeningDeliveries` again. For a comparison, retain the exact pair and workload. A missing dependency invalidates the comparison.

For official Stage qualification after a passing batch with exactly one `SCALE_OPENING`, use `Tools/build.sh --purpose official --openings /absolute/path/to/suites/receipt.json` with the matching private receipt and retained records. The build verifies the compiled inputs, runtime files, harness, recording controls and outcomes before sharing just those opening journeys. A mismatch stops the build. Omit `--openings` to run the official opening checks afresh. Local Stage rejects this option and skips the sweep. Landscape previews need neither a Stage build nor a survey sweep.

`--no-build` refuses stale managed inputs or outputs. Omit it to rebuild. A native selector also needs a matching helper built with `Tools/host.sh`. Review the local binary and inputs and pass `--allow-native 1` explicitly on each trusted batch. Set `--wait SECONDS` to bound [each queue request](../Tools/Scheduling.md#run-and-diagnose) for preparation and individual cases. Set `--timeout SECONDS` to limit each case after admission. For an interrupted ticket, see [Reproduce a paid order](#reproduce-a-paid-order).

For an exact paused boundary in `replay` or `fork`, supply `--at T` and either `--inputs N` within T or `--applied N` from the start of the archive. If both counts are omitted, the position includes all commands at that tick. `replay --case CASE` resolves the opening actors without applying the script. Watch uses the same in-tick count.

## Compare surveys and combat rules

Use `record` for a fresh match. Match the seed, starting draw, rules digest and controllers. Record `BoardVersion`, `BoardCode` and `SurveyStamp` with the source, build and effective dimensions. For a terrain change, compare the same requested setup on each build and record any difference in orders, movement or visibility. Matching seeds or map codes alone cannot prove identical terrain or decisions. Never relabel a saved state for a new survey.

Use `Tools/scenario.sh rules --key guardProjectileSpeed` for the launch range and step in millimetres per second. On a fresh Solo or AI Watch recording, pass `--guard-projectile-speed N` to `record`. Omit it for the standard speed. Check `guardSpeedMmPerSecond`, `aimRevision` and `patrolGeometry` in the verified recording. For a player’s next Solo match, **Admin → Solo Guard speed** offers **Standard** or **Custom**. Saved games restore their recorded speed. This setting has no live Tune index.

Use the same accepted player orders through the comparison point. Compare tick, seat, recipient, order, receipt and actual outcomes in both authorized views. Check the [aiming revision and geometry](../Assets/Core/RidgeScale.cs) before replay. When those identities change, make a fresh recording and preserve the original input. Keep a changed refusal visible as a separate outcome.

* `FLIGHT_CONTACTS` includes a [paid Guard exchange](FlightTransitChecks.cs) and separate [staged contact checks](FlightContactChecks.cs). Check port and starboard approaches, first contact, near misses, deployed supports, packed hulls and cross slopes at both standard and resized dimensions. The Far Shore feet follow the slope while Custodian wings remain level. Check actual hull fit at each affected detail level.
* `COMBAT_ARCHIVE` exercises an in-flight cut. `COMBAT_WIRE` checks the observation stream. Verify the owner’s cover and each seat’s visible damage. Keep service events private to the servicing seat and authorized Full view. `IMPACT_PILOT` distinguishes zero hull damage from actual loss. Use `FLIGHT_SWEEP` for geometry.
* Fork from verified support damage, then compare repair against withholding the order. Check stock, the specific support, restored deployed cover and the next hit. Check insufficient stock, worker assignment, persistence after packing, an independent seek and deployment after repair. Use [Duel.Apply](../Assets/Core/Duel.cs) for an expected refusal. A scripted `order` requires acceptance.

## Test field scale

Keep bounded capacity and safety controls separate from tuning and population ramps. Begin those experiments only after commissioned independent functional acceptance of the joined signed default. Address measured ordinary costs before increasing load. Sustained qualification belongs to official release. For staged active population checks use [ACTIVE_SCALE](../Tools/Scale.md#use-a-private-active-roster). Distinguish opening mobiles, active units and buildings combined, and rendering loads.

For a mixed rehearsal with follow-on worker orders, use the [private renewal recording](../Tools/Scale.md#check-mixed-worker-renewals). Run `Tools/scenario.sh suite ACTIVE_ROSTER` for the opening, ownership and return checks. Keep the `.rcm` and adjacent `.rcm.json` together. Repeat `--renewal-roster TOTAL` on `verify` to check the staged workload. Add `--fresh-ai 1` to regenerate every planner decision and owner order from that opening.

For a size edit, follow [Resizing a Ridge design](../Tools/Scale.md) and repeat the dependent player checks. Use the native host and two peers to verify a live rematch. A staged order round trip alone cannot establish how another seat sees it. Only for a commissioned official release, use `Tools/scenario.sh --purpose official suite SCALE` to exercise both banks, rotated foundations, deliberate obstruction, contact, transport, field bridges and the [current directive format](../Assets/Link/DuelLink.cs).

Record on the current geometry. Verify [field orders and private views](SCENARIO-STEPS.md#field-orders) on the matching build before accepting the result.

## Declare the behavior you want to test

In stage 4 the clock script opens at tick 89, remembers that tick, advances once, waits for tick 91 and checks the two-tick difference.

[Scenario steps](SCENARIO-STEPS.md) follow the recorded game through each reached tick. Start at an exact `applied` count to inspect a partial tick. Reads and waits keep the original orders. The first `order` or explicit `ai` selection branches at the current cursor. The result keeps the replayed prefix. Set `ai` to an ordered list of seat IDs to test fresh decisions or `[]` to continue without them. Never infer AI quality from recorded orders.

For a legal Admin change, capture a solo start. Restore before deployment, follow both commitments, then pause as West, edit the fog rule at revision zero and authorize one step. Check the reported fog value, revision and held clock independently. The parent remains available for a control.

Stage 5 uses the same preset on a separate Solo recording. Check ticks 1 and 2 in the [Admin script](../Tools/scenario_examples.sh).

Live and replayed orders use the same submission path, including refused attempts and compatible scout march preparation. Preserve order, tick, seat, origin, decision boundaries and the exact cut. Compare work counters as well as receipts, final state and authorized views. `SHARED_ROUTE` compares recorded dispatch against a cut after every attempt. `CONTROLLER_INPUTS` covers changed crossing duties, cancellation and damaged plans. Use [isolated benchmarks](../../benchmark/run-comparison.sh) for timings.

[ScenarioScriptChecks.cs](ScenarioScriptChecks.cs) exercises actors, production, visibility and bounded waits. [ScaleWire.cs](ScaleWire.cs) exercises a queued `March` with a remembered bearing. Add a shared operation only when more than one case needs it. Keep specialized C# assertions in a named suite. Use `Scenario.Edit` only for deliberate test staging and retain provenance. The ordinary player rejects staged histories.

## Reproduce a paid order

Run `Tools/scenario.sh suite SCENARIOS` for the [payment, release and cancellation checks](ScenarioScriptChecks.cs). The recorded setup begins after both commitments. At tick 1 with **one input applied**, the pause has taken effect and the recorded resume is still pending. The recorded control consumes that resume. The scripted branch steps once, resumes and trains one Worker. At tick 2 with **three inputs applied in that branch**, check the price, stock and ticket. The release control requires exactly one new Worker without another debit. A separate fork cancels that ticket at tick 2 for one refund. These positions belong to this control only.

The official `SCALE` suite includes [BlockedCircuit](PowerSettlementChecks.cs). The staged setup deliberately fills the exits. Check the same paid ticket through a power interruption and an exit blockage. Move one occupant and verify a single departure, unchanged stock and refusal of a late refund.

For a current game capture, read the actual tick and applied count from its receipt or `issue.json`. Use `Tools/scenario.sh replay MATCH --at T --applied N` to confirm `cursor.tick`, `cursor.applied` and the authorized observation. In a [script](SCENARIO-STEPS.md#example), remember the producer’s `job.Id` and the seat’s `view.Stock`, then follow that ticket to release or cancellation. For a Watch stop use `cursor.inputs`, the count within that tick. Keep the two counts distinct.

## Carry a case forward

Stage 6 requires exactly one clock baseline. It runs the clock case against that baseline, then repeats it from the regression bundle.

Use `run CASE MATCH --baseline PRIOR` with the exact current script and recording or `regress BUNDLE` with their complete bundle. Each attempt writes a fresh directory with `original.json` and `original.rcm`. A successful case writes `history.rcm` and `baseline.json`. The [regression runner](ScenarioCase.cs) checks the input hashes, assertion count, verified branch history and final fingerprint. A matching endpoint can hide a changed command or intermediate checkpoint.

On failure, inspect `review.json` and any available history. For a failed pinned comparison, `prior.json` and its hash must still match. Keep the original failure and its expected result. Never regenerate a baseline to hide a mismatch. If the current reader rejects an input, rebuild the case through current game and Admin controls and review the outcome separately.

## Repeat a failed batch case

Use `Tools/scenario.sh batch --retry "$receipt" --first --out "$new"` for a **completed, sealed** failed batch. The first failure is the earliest failed case in plan order. Omit `--first` to retry every failed command. Preserve the original directory, logs, histories and referenced inputs. Review the commands before running them. The retry reads the original paths and uses the current build. Check both input and build hashes. Choose the [reproduction command by bundle type](#investigate-a-failed-run). After interruption, inspect the partial receipt and logs, then run the approved general batch again in a fresh directory. Only a sealed batch supports this retry or comparison. For supported saved-preparation qualification, use the exact retained resume procedure above instead.

Stage 7 uses the first case’s recording. The original attempt, first-failure retry and full retry must each report the same typed mismatch. Seat 0 expects tick 90 at step 1 and observes tick 89. The dispatcher compares the failure context with the replay, checks each sealed result and build, and verifies that both retries reference the original inputs and run.

## Investigate a failed run

1. For a batch, find `firstFailure` in `receipt.json` and inspect that key's `output.log` and linked bundles. Read `failure.json` or `review.json`, the build, configuration, last good checkpoint, observed predicate and nearby commands and events. On timeout inspect the last live tick and applied count. Keep unknown progress explicit. Inspect related histories separately. A failure involving multiple games can lack an attributable tick.
2. Reuse the verified original failure when it establishes the necessary baseline; otherwise reproduce with the original build before changing code. When `failure.json` names `source`, run `Tools/scenario.sh verify "$bundle/original.rcm"`. Inspect any verified prefix in `history.rcm` and its last `checkpoint.rcm`. Damaged sources can lack a trustworthy tick. For intact histories, verify and replay at the failing position.
3. Use `Tools/scenario.sh regress "$bundle" --output "$new"` only for a pinned suite (`managed.json`) or a declarative case with the original inputs and `baseline.json` or `review.json`. Keep the output in a fresh sibling directory. For a built-in suite, this checks the pinned evidence and reruns the original assertions. For trusted native suites verify the local helper and add `--allow-native 1`. If a changed build requires review, keep the refusal and run the identified suite separately. An unverified change must stay visible.
4. Keep the bundle intact through diagnosis, correction and verification, and while any control or reader needs it. Preserve the first failure, the smallest passing control and the result of the original assertions. Use the [diagnostic runner](../Diagnostics/README.md) for hangs, process crashes or cases without a usable recording.

Managed checks attach histories automatically. Set `CROSSING_RECORD_DIR` to an absolute owner-only directory outside the checkout for standalone tests and development hosts. Protect its `failed` directory through the checks above. Batch cases use their own `records` roots and clear inherited recording settings. `CROSSING_RECORD_KEEP` bounds the regular completed pool, default 16. Restore the recorded intervals for reproduction. `CROSSING_RECORD_SNAPSHOT` defaults to 900 ticks and `CROSSING_RECORD_FINGERPRINT` to 120. Review failed cases separately under [project output retention](../../AGENTS.md#project-output-retention). Explicit archives and player saves stay outside routine rotation. Keep private archives, incidental recordings, logs and run receipts out of Git. [Track every required test input](#track-test-inputs).

## Verify in the player or compare runs

Use [offscreen Watch](../Tools/Watch.md) for a recorded camera stop. Its `--inputs` argument is local to the selected tick. Record the archive fingerprint, tick and command position, viewpoint, pose, build, resolution and frame result. The player-facing [Saves & replays](../README.md#save-and-replay-a-match) menu works with private player entries.

For commissioned joined functional qualification, record one continuous fresh [signed menu](../../.agents/skills/crossing-release/SKILL.md#check-the-live-menu) Solo 1v1 through a genuine win or loss. Set a bounded observation window before play. A timeout leaves the result open. Verify a player order and its visible effect, fresh opposing decisions, income, paid advancement, combat, losses, salvage and recovery. Independently restore and replay the recording, checking state, authorized observations and outcome. No staging, stitched checkpoints or forced result. Check AI spending of rare resources separately on the agreed natural opportunity. The short Solo control proves only the opening. This functional journey never gates a local build or installation.

Follow the [functional clock and equivalence checks](../Tools/Scheduling.md#account-for-the-whole-run) when accelerating gameplay. Retain every event and tick.

For timing, run sequentially via `benchmark/run-comparison.sh`. Compare the same history, range, decisions, views, capture settings, build options and measurement windows. Check matching fingerprints first. A fresh AI branch is a separate experiment. Keep evidence for the actual exercise, including the scenario and seed, source and dependencies, rules and map digests, runner and platform, settings and outcome. Reuse a result only when the inputs and exercised dependencies still agree. A simulation match alone cannot certify rendering or multiplayer behavior.
