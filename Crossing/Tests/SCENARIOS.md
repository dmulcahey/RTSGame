# Reproduce a Ridge match

Default to a private recording of production gameplay. For a failure preserve the original bundle, executable, configuration and receipt. Otherwise record one legal offscreen setup with the game and Admin rules. Verify it once before sharing it across independent cases. Restore the exact checkpoint and input position, then assert the intended effect with a separate expectation. A filtered report cannot restore the match. Reserve staged edits for named controls and label deliberate invalid calls.

## Run a first case

Run the generated match exercise in one Bash session. Skip the [optional private capture recipes](#investigate-a-captured-position). Run the remaining shell blocks in order from `Crossing` in a [disposable workspace](../Tools/dependencies/README.md#use-a-disposable-workspace), or use `Tools/check.sh targeted scenario-examples` to execute the generated match exercise. For an existing failure go directly to [investigation](#investigate-a-failed-run). For mixed checks or a previous inventory, use [project checks](../README.md#project-checks).

The launcher builds the .NET 11 checks and resolves arguments from the caller's directory. Use a new owner-only, physical folder outside the checkout. Recordings contain both banks' private information. Never distribute them through a live connection or place them in a player library. Leave saves and previous evidence in place.

```sh
set -eu
umask 077
cases="$(mktemp -d "${TMPDIR:-/tmp}/crossing-examples.XXXXXXXX")"
cases="$(cd "$cases" && pwd -P)"
export CROSSING_RECORD_DIR="$cases/evidence"
export CROSSING_RECORD_SNAPSHOT=60 CROSSING_RECORD_FINGERPRINT=15
printf 'Private cases in %s\n' "$cases"
Tools/scenario.sh list
Tools/scenario.sh suite BOARD_LIBRARY
Tools/scenario.sh rules --key capacity --output "$cases/control.txt" > "$cases/capacity.json"
Tools/scenario.sh rules --rules "$cases/control.txt" > "$cases/rules.json"
Tools/scenario.sh local-settings > "$cases/device.json"
printf '%s\n' 'qualityFloor=90' 'previewMs=1200' > "$cases/local.txt"
Tools/scenario.sh local-settings --batch 1 --file "$cases/local.txt" > "$cases/effective.json"
Tools/scenario.sh record --seed 68231 --starts 7 --ticks 300 --rules "$cases/control.txt" --output "$cases/game.rcm"
scenario="$PWD/Tools/scenario.sh"
(
  cd "$cases"
  cat > branches.json <<'JSON'
[
  {"key":"history","args":["verify","game.rcm"]},
  {"key":"at-89","args":["replay","game.rcm","--at","89"]},
  {"key":"west-window","args":["replay","game.rcm","--work-from","87","--at","89","--seat","0"]},
  {"key":"control","args":["fork","game.rcm","--at","89","--ticks","90","--ai","recorded"]},
  {"key":"fresh","args":["fork","game.rcm","--at","89","--ticks","90","--ai","both"]}
]
JSON
  "$scenario" batch --no-build --plan branches.json --out branches
  cat > children.json <<'JSON'
[
  {"key":"control","args":["verify","branches/control/history.rcm"]},
  {"key":"fresh","args":["verify","branches/fresh/history.rcm"]}
]
JSON
  "$scenario" batch --no-build --plan children.json --out children
)
cat "$cases/branches/at-89/output.log"
```

`record` starts a generated Ridge AI match. Use `--solo 1` for West with a host-controlled opponent. The game loads the same preset format as Admin. A positive tick count records both solo commitments. Use `--ticks 0` for an uncommitted start. The requested cover count applies when generating the survey. A known survey seed must agree with the recorded seed. `verify` replays the full history and checks authoritative fingerprints. `RestoredTick` identifies the checkpoint selected by `replay`. Reconstructing a seat’s observations can start earlier. Check the resulting tick, `Applied` count and observations. To stop among orders issued at the same tick, give `replay` or `fork` an absolute `--applied` count from the beginning of this archive, including earlier ticks. Omit it for the position after that tick's recorded inputs.

The five independent commands read the same recording. The two-tick window checks both the authoritative state and West’s report. Each fork writes its own `history.rcm`. Verify both branches together once those files exist. For a single replay use `Tools/scenario.sh replay "$cases/game.rcm" --at 89`. For a single fork use `Tools/scenario.sh fork "$cases/game.rcm" --at 89 --ticks 90 --ai recorded --output "$cases/one.rcm"`.

To check replay work in the same Bash session, compare `outputs` in `$cases/sampled.json` with `$cases/branches/west-window/output.log`. This example opens before the orders at tick 87 and includes every order through tick 89.

```sh
Tools/scenario.sh replay "$cases/game.rcm" --work-from 87 --at 89 --seat 0 --sample-forks 1 > "$cases/sampled.json"
cat "$cases/sampled.json"
```

See [replay work](#investigate-a-captured-position) for the difference between a cold seek and a warm sample.

The `recorded` fork retains the original decisions inside a recorded interval. For fresh decisions choose `all` or a comma-separated list of distinct seat IDs in decision order. Deployment proceeds in order. On later eligible ticks controllers read their authorized views at the same point and apply decisions in the specified order. Use `none` for no new AI orders. Paired matches also accept `west`, `east` and the paired Watch step `both`. A held clock needs a legal resume before it can advance. For a standalone fork, use a new filename in an existing private directory. Keep the parent immutable.

In a replay case that needs only a perspective, omit the optional `actors` field. An empty object is invalid.

For private multiplayer checks, start with the [active roster instructions](../Tools/Scale.md#use-a-private-active-roster). A staged recording includes all perspectives and stays outside player libraries. Compare the roster and every authorized projection after restore. A Full observation and a private seat on the same team have different access. Use the recorded result and participant directory to interpret the winner. Seat 2 can win.

To continue locally from a live test match, call `game.CaptureCheckpoint()` and restore with `checkpoint.Restore()`. This carries the scale, seed and staging label with the state. Start a new recording on the restored match. Raw state bytes alone cannot establish the origin and cannot be recorded. To keep earlier inputs or request an exact tick and applied count, fork a verified recording.

Scope deliberate changes with `Scenario.Edit`. Finish the edit before publishing or capturing the attached recorder. A clock jump seals the previous stream at the pre-edit position and starts a staged stream at the new tick. Keep both histories for diagnosis.

When a test replaces an actor with the same ID, record the edit through the scenario fixture boundary. A new attachment ends the old sighting even if the serialized actor fields match. Preserve earlier fixture histories with their original executable. Regenerate recordings containing fixture edits for the new reader. Ordinary command recordings and saves keep their existing formats.

## Inspect rules and device settings

From `Crossing`, `Tools/scenario.sh rules` reports each preset field with its exact key, label, range, step, unit and scope. Check `live`, `actor` and `future` before requesting an edit. Use `--key capacity` for one field. With a preset field filter, `--output` still writes the entire editable preset to a new path. The match-only Guard launch key is separate. Inspect it without `--rules` or `--output` as described below. Edit a copy and validate with `rules --rules FILE`. Pass that same file to `record --rules FILE` and compare the returned digest with the replay cursor. AI recordings require fog enabled. Staged units use a separate setup. In a batch, include the preset as an input and keep it unchanged.

`Tools/scenario.sh local-settings` lists the keys, bounds and displayed values of the player's device controls without reading personal preferences. Use `--batch 1` to see the fixed capture defaults. The local `hdr` preference accepts 0 for Auto, 1 for On and 2 for Off. Set `pacing` to 0 for Auto or select an allowed whole frame rate. Use 0 or 1 for `quality` (Performance or High) and `dynamicResolution` (Off or Auto). Automatic scaling needs adaptive workload. A preference only describes the request. Validate a session with `--file FILE`. Use one ASCII `key=number` per line and a regular file of 1–8,192 bytes. Supply unsigned whole numbers. Each key may appear once. Check `locked` and `effective` before comparing runs. Use [Watch settings](../Tools/Watch.md#compare-player-settings) to verify what the player consumed.

## Investigate a captured position

These optional commands require a private capture or a populated index. From the sealed copy's `Crossing` directory, point `issue` at the complete private folder reported by [Capture issue](../README.md#capture-a-problem-or-make-a-test). Check `issue.json` for the viewer and exact tick and operation. Keep `match.rcm` private even if you selected one seat. For **Create test from here** run `Tools/scenario.sh run "$issue/steps.json" "$issue/match.rcm" --output "$new"`. Only test exports have steps. Arrival, queue completion and loss of sight predictions explicitly use `"ai":[]` to advance beyond the capture without fresh decisions. Use [offline migration](SCENARIO-UPGRADES.md) for older scripts. For solo West recordings, inspect `admin` in `issue.json` for each administrative operation’s scope, applied position and accepted or refused outcome. Replay the archive to verify it. The recent `commands` list is bounded. In solo play, `receipts` contain recent decisions and ticket updates. Saved replay and local AI Watch captures leave them empty. Both use the recording cursor (`replay=true`). A live Watch capture pauses the observer independently of the simulation’s `paused` flag. Confirm the predicate and actual result.

Keep a Full-view export for private investigation. To create a test or import a position, select a seat before capture. Choose AI A or AI B in live Watch and West or East in a saved replay. To add a player-seat capture to the private index, run `Tools/python.sh -B Tools/positions.py "$issue" --import-issue "$new"` with a fresh absolute directory outside the capture. Use `"$new/index.json"` with key `issue`. Import checks the archived recording, settings, cursor, recent commands and any test opening. It leaves the supplied steps unexecuted. Keep the original files with the index.

The import result’s `flight` section summarizes local diagnostic frames. With retained Watch frames, `liveWatch` distinguishes a local AI match from playback. `requestedX` lists the observed slider rates and `lowestAchievedX` is the lowest completed positive speed reading in the retained frames. A zero in a raw frame means the reading was unavailable or the observer was paused. Inspect nearby ticks and frame gaps for a complete stall. `hitchFrame` is −1 when no stall triggered a capture. `pressurePolls` counts distinct hardware readings. Each entry in `localMaxima` includes its own march sequence and source frame. Compare the same sequence in `issue.json` to follow a single command. For a direct pointer march, `pointerQueueMs` runs from the input event to the start of field dispatch. The preview, decision, acceptance and first visible movement clocks each begin at order submission. Hit testing between those two stages is outside the intervals. An absent interval is `null` in the summary and −1 on a sampled march. A frame without a march has no command clocks. A replay retains its applied cursor without live command timings. These values cannot establish display latency.

For a visible actor, start at or after the last observer cut within its current sighting. Choose the recorded seat, actor ID, field and absolute applied count. Use `--from-applied` for a cut within the first tick.

For `--why`, `--work-from` and position extraction, limit each window to 180 ticks and 4,096 inputs. From the last retained checkpoint at or before the opening cursor to the end, allow at most 3,600 ticks and 16,384 inputs. On refusal, shorten the window near a retained checkpoint while preserving the viewer boundary. Extraction includes the opening tick’s inputs, so check that the whole tick is in scope.

Reuse a result only for the same build, rules, recording, branch, seat and exact window. Match each tick with its absolute input count. Compare `outputs` before interpreting work. Keep the report private because it includes authority digests.

* `seek.loadedTick` and `seek.loadedApplied` identify the state actually loaded. `seek.validation` covers the advance to `seek.checkpointTick` and `seek.checkpointApplied`, counting the loaded mark too. This prefix can precede the checkpoint limit above.
* `seek.suffix` covers the remaining advance to the opening. `catchupTicks` and `catchupInputs` include both parts. `windowMarks` counts subsequent mark checks. `restores` and `restoredBytes` count installed state payloads through the end, including staged fixture data. Archive decoding is separate.
* `allocations.seeks` gives each sampled cursor after warm-up. A fresh process can repeat earlier validation. For example, reaching tick 4,100 through checkpoint 3,600 can require 4,100 ticks from a cold start or 500 with verified observations.

```bash
Tools/scenario.sh replay "$match" --at "$tick" --applied "$applied" \
  --seat "$seat" --why "$actor" --field Health --from "$start" --change first
```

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

Use the [project Python environment](../Tools/dependencies/README.md). Pick canonical keys and check host requirements with `Tools/scenario.sh list --json`. For example, run `Tools/scenario.sh suite SCALE_OPENING`. Keys are case-sensitive. Use the same key for direct runs, batches and targeted checks. Prefixed suite selectors and environment-only entry points have been retired.

Only `suite RIDGE_FOCUS` selects the abbreviated network coverage on a fresh run. An inherited `CROSSING_RIDGE_FOCUS` cannot shorten `suite NETWORK`. Reproducing a recorded failure restores its original switches.

Run `Tools/scenario.sh suite REPORT_DEMAND` to exercise a slow private reader, cancellation and loss of shared command. A late acknowledgment for the revoked view must leave the writer without a baseline. The next authorized view starts with a full report. The test also assigns a fresh connection to the same seat after restoring the recording. It does not exercise a public reconnect flow. The suite includes staged controls and checks queue and write durations internally in local `Stopwatch` ticks. The reported history and row copy counts measure logical bytes and cannot establish allocation size.

The batch launcher prepares one Checks build, freezes the executable and submits independent cases to the [scheduler](../Tools/Scheduling.md). Each case gets a separate process, working directory, temporary files, home, recordings and log. The scheduler sets the default concurrency. Use `--jobs N` to cap submissions or `--jobs 1` to reproduce the plan serially. Choose a new output directory that does not yet exist. Run these examples in the same shell as the first case.

```sh
Tools/scenario.sh list --json >"$cases/selectors.json"
Tools/scenario.sh batch --out "$cases/batch" BOARD_LIBRARY LAYOUT
Tools/scenario.sh batch --jobs 1 --out "$cases/again" --no-build --compare "$cases/batch/receipt.json" BOARD_LIBRARY LAYOUT
```

Use the same selectors in the same order to compare outcomes. To mix commands, pass `--plan FILE` with a JSON array of objects. For example, `[{"key":"opening","args":["suite","BOARD_LIBRARY"]}]` names one output. All inputs must exist before launch and stay unchanged. Finish a recording in one batch before using it in another. Keep actions that share state in one scenario.

When independent work exceeds the available slots, concurrent comparisons start the longest measured cases first. Without usable timings the runner gives live host suites priority. Console output can arrive out of order. The sealed `receipt.json` and first failed selector always follow plan order. Check `complete`, every expected key and command, and `failures`. Each row links its log by hash and reports admission and execution times under `timing` when it owns a reservation.

The comparison checks ordered commands, input hashes, status, pass counts and recorded outcomes. Each isolated case uses the full recording allowance. A mismatch between the declared and retained history counts fails verification. Suite receipts compare all simulator and managed Drill histories by content and preserve duplicate counts. Live network boards and native Drill timing vary, so use a fixed recording for exact replay comparisons. Review the dependencies in `build.json` and the relevant script, recording, scenario, seed and configuration before reusing evidence.

`--no-build` refuses stale managed inputs or outputs. Omit it to rebuild. A native selector also needs a matching helper built with `Tools/host.sh`. Review the local binary and inputs and pass `--allow-native 1` explicitly on each trusted batch. Set `--wait SECONDS` to bound [each queue request](../Tools/Scheduling.md#run-and-diagnose) for preparation and individual cases. Set `--timeout SECONDS` to limit each case after admission. For an interrupted paid order, run the registered `SCALE` suite and inspect its power settlement history. A completed but blocked ticket remains paid until release or cancellation.

For an exact paused boundary in `replay` or `fork`, supply `--at T` and either `--inputs N` within T or `--applied N` from the start of the archive. If both counts are omitted, the position includes all commands at that tick. `replay --case CASE` resolves the opening actors without applying the script. Watch uses the same in-tick count.

## Compare surveys and combat rules

Change one input at a time. Use a complete private recording of a scaled, paired Original match from tick zero with its seed, player orders and no staged edits. Keep the original immutable. Run from `Crossing` in the disposable copy. For a multi-step survey review, keep the earlier branch points and supply the final script at its original tick and applied count.

* To compare terrain, use `record MATCH --output FILE --relief 1 --case SCRIPT --at T --applied N` with `Tools/scenario.sh`. Supply the original v13 coastal game with free placement and public replay enabled. The CLI tick and applied count mark the end of the recorded prefix. Start the script at `tick: 0` and `applied: 0` so it retains the whole opening. Use observations and waits to follow the prefix before issuing any new orders. For an intervention at the opening, use `--at 0 --applied 0`. Reproduce the original orders exactly. The second run uses the corresponding playable v14 survey.
* To compare the v14 coast with the v15 headlands, use `Tools/scenario.sh record MATCH --output FILE --capes 1 --case SCRIPT --at T --applied N`. Start with a paired v14 coastal game under Original combat rules. Use the same placement, replay, prefix and script requirements as above. The control must reproduce the v14 archive byte for byte. This private comparison leaves ordinary rolls, inland maps and `--relief 1` unchanged.
* To compare the raised banks, use `Tools/scenario.sh record MATCH --output FILE --headlands 1 --case SCRIPT --at T --applied N` with the verified v15 Original. Keep the same script and prefix. Require exact v15 reproduction before comparing v16 on the same quay and shoreline.
* To compare gullies, run `Tools/scenario.sh record MATCH --output FILE --gullies 1 --case SCRIPT --at T --applied N` on the verified v16 coastal Original. Keep the same script, cut, free placement and public replay settings. The tool must reproduce v16 byte for byte before replaying those commands on v17. Check the new board code and version in the summary. Earlier surveys, v17 itself and combat variants cannot serve as this control.
* To compare outcrops, use `Tools/scenario.sh record MATCH --output FILE --outcrops 1 --case SCRIPT --at T --applied N` with the verified v17 coastal Original. Preserve the script, prefix and observer settings. The first run must reproduce v17 exactly. Check that the second run reports v18 and a distinct board code. Compare the same approach from each seat before extending the trial.
* To compare Foreland, run `Tools/scenario.sh record MATCH --output FILE --foreland 1 --case SCRIPT --at T --applied N` on the verified v18 coastal Original. Keep the same player script and cut. Require exact v18 reproduction, a new v19 board code and matched outward and return views for both seats. Keep v17 and v18 archives intact.
* To compare Terraces, run `Tools/scenario.sh record MATCH --output FILE --terraces 1 --case SCRIPT --at T --applied N` on the verified v19 coastal Original. Use a new output, reproduce the source exactly with its player script and cut, then compare the v20 code, roads, service and build access, slopes, grazing shots and return views for each seat. Keep v19 intact.
* To compare folded slopes, start with the verified v20 Terraces Original. Run `Tools/scenario.sh record MATCH --output FILE --folds 1 --case SCRIPT --at T --applied N` with the same script and cut, writing a new file. Confirm v21 and replay both recordings. Check that both seats can reach resources, high ground, build sites and service points. Compare routes, sight, grazing fire and support contact. Report `Tools/scenario.sh suite SCALE` opening checks and `Tools/scenario.sh suite ESTUARY` terrain probes separately from recorded events. Heights and legal visibility can change. Protect v20 and report differences. Apply any combat profile separately to each Original.
* To compare combat, use `Tools/scenario.sh record MATCH --output FILE --district 1`. This keeps the survey and replays the player orders under District rules. It does not convert a save. Use a different output file for each comparison.
* To test physical Guard fire, run `Tools/scenario.sh record MATCH --output FILE --transit 1` on a scaled relief Original. For breakable supports, repeat from that same Original with `--braced 1` for the original fit or `--grounded 1` for the terrain fit. Use one mode and a new output file per run. Preserve all earlier recordings. For a coastal comparison, use the verified Original from a separate `--capes 1`, `--headlands 1`, `--gullies 1`, `--outcrops 1`, `--foreland 1`, `--terraces 1` or `--folds 1` run. Combining these options is invalid. The rerun checks the original bytes, keeps the exact survey and repeats the same player orders.
* Inspect the launch setting with `Tools/scenario.sh rules --key guardProjectileSpeed`. The optional `--guard-projectile-speed N` on a flight recording sets millimetres per second for that match. Read `patrolGeometry` from the matching `profiles` entry by simulation number and name. Compare it with the recording summary alongside the board version and code, aiming revision and speed. Transit and Braced retain the common launch geometry. Grounded also binds the tread and contact sections. Keep the Original, District, Transit, Braced and Grounded archives separate.
* When the [aiming revision or geometry identity](../Assets/Core/RidgeScale.cs) changes, preserve each earlier flight recording with its matching build. The current tools reject a different revision or identity, including earlier Grounded trials. Record again from the verified scaled relief Original with the same launch setting. Keep prior saves and receipts intact and check both seats for changed outcomes.

Each comparison first reproduces the Original archive byte for byte and checks the new command stream, timing, recipients and acceptance. Any change in an order or its acceptance fails the pair. Matching refusals are preserved. Compare actual outcomes separately in both authorized views. Use `COMBAT_ARCHIVE`, `COMBAT_WIRE` and `IMPACT_PILOT` for rule identity, receipts and the distinction between zero hull damage and actual loss. `FLIGHT_SWEEP` checks contact geometry only.

The paid exchange in `FLIGHT_CONTACTS` uses Transit. Treat section probes as staged. For gameplay evidence, record legal approaches to port and starboard under both support profiles. Compare the same orders on level ground and across a slope. In Grounded, check both Guard hulls against the displayed incline while packed and deployed. Check both deployed Far Shore feet against the surveyed slope and verify that Custodian wings stay level as the hull inclines. Follow the shot through the first surface it reaches. Check the closed Custodian bow at each detail level, including a ray that crosses it before reaching the saddle and a near miss through open space. Distinguish changes in first contact from differences in orders or aim. Compare deployed and packed Guards. Distinguish a support hit from a miss, a zero hull hit and hull damage. Check personal cover from the owner’s seat and visible support condition from both authorized views. Keep the service event private to the servicing seat and the authorized Full view.

Keep the same orders through the comparison cut. Branch from verified support damage in the same profile with [`RecordedMatch.Fork`](../Assets/Core/MatchPlayback.cs). Compare a paid repair with the order withheld. Check stock, the named support, restored cover when deployed and the next hit. Read the alert with insufficient stock and with a worker already assigned. A posted repair does not guarantee payment or completion. Verify across a checkpoint and an independent seek. On a separate recorded branch, pack the Guard, check the damage persists and attempt deployment with [`Duel.Apply`](../Assets/Core/Duel.cs). Require a recorded refusal before repair and acceptance with an eligible repaired control. A scripted order expects success. Do not put a changed acceptance into the paired run.

For a fresh Solo test, open **Admin → Solo pilot** at the match desk before launch. Select a relief map or choose **Prepare relief map** to change the map draft. Choose **Transit**, **Braced** or **Grounded**, set the Guard speed, then return to the desk and choose **Skirmish vs AI**. This uses a new starting draw. Only the next fresh Solo launch uses the setting. During play use **Admin → Categories** to inspect the speed. There is no live Tune index.

Run `Tools/scenario.sh suite FLIGHT_CONTACTS` for the legal paid Guard exchange and separate staged contact controls. Use `COMBAT_ARCHIVE` for an in-flight cut and `COMBAT_WIRE` for the observation stream.

## Test field scale

For staged active population checks use [ACTIVE_SCALE](../Tools/Scale.md#use-a-private-active-roster). Keep active counts separate from rendering loads.

For a mixed rehearsal with follow-on worker orders, use the [private renewal recording](../Tools/Scale.md#check-mixed-worker-renewals). Run `Tools/scenario.sh suite ACTIVE_ROSTER` for the opening, ownership and return checks. Keep the `.rcm` and adjacent `.rcm.json` together. Repeat `--renewal-roster TOTAL` on `verify` to check the staged workload. Add `--fresh-ai 1` to regenerate every planner decision and owner order from that opening.

Use `Tools/scenario.sh suite SCALE` to exercise both banks, rotated foundations, deliberate obstruction, contact, transport, field bridges and the directive format used by DL34. For a size edit, follow [Resizing a Ridge design](../Tools/Scale.md) and repeat the dependent player checks. Use the native host and two peers to verify a live rematch. A staged order round trip alone cannot establish how another seat sees it.

A new recording uses the current geometry. Keep an original archive with its own world version, then fork at the recorded tick. Inspect [extended orders and private views](SCENARIO-STEPS.md#field-orders) and [version compatibility](SCENARIO-UPGRADES.md#world-and-recording-versions) before promoting a regression.

## Declare the behavior you want to test

```sh
cat > "$cases/clock.json" <<'JSON'
{
  "version": 2,
  "tick": 89,
  "steps": [
    {"expect":{"view.Tick":89}},
    {"remember":{"start":"view.Tick"}},
    {"advance":1},
    {"waitUntil":{"expect":{"view.Tick":91},"timeout":30}},
    {"expect":{"view.Tick":{"delta":"$start","eq":2}}}
  ]
}
JSON
Tools/scenario.sh run "$cases/clock.json" "$cases/game.rcm" --output "$cases/first"
```

[Version 2 steps](SCENARIO-STEPS.md) follow the recorded game through each reached tick. Start at an exact `applied` count to inspect a partial tick. Reads and waits keep the original orders. The first `order` or explicit `ai` selection branches at the current cursor. The result keeps the replayed prefix. Set `ai` to an ordered list of seat IDs to test fresh decisions or `[]` to continue without them. Never infer AI quality from recorded orders.

For a legal Admin change, capture a solo start. Restore before deployment, follow both commitments, then pause as West, edit the fog rule at revision zero and authorize one step. Check the reported fog value, revision and held clock independently. The parent remains available for a control.

```sh
Tools/scenario.sh record --solo 1 --rules "$cases/control.txt" --seed 68231 --starts 0 --ticks 3 --output "$cases/solo.rcm"
cat > "$cases/admin.json" <<'JSON'
{"version":2,"tick":0,"applied":0,"steps":[
  {"advance":1},{"expect":{"view.WorldScale":true,"view.ConfigRevision":0,"view.Rule.fog":1}},
  {"order":{"action":"Pause","unit":1}},
  {"order":{"action":"Tune","unit":"Rule.fog","x":0,"y":0}},
  {"order":{"action":"Step"}},{"advance":1},
  {"expect":{"view.Tick":2,"view.Paused":true,"view.ConfigRevision":1,"view.Rule.fog":0}}]}
JSON
Tools/scenario.sh run "$cases/admin.json" "$cases/solo.rcm" --output "$cases/edited"
```

Live and replayed orders use the same submission path, including refused attempts and compatible scout march preparation. Preserve order, tick, seat, origin, decision boundaries and the exact cut. Compare work counters as well as receipts, final state and authorized views. `SHARED_ROUTE` compares recorded dispatch against a cut after every attempt. `CONTROLLER_INPUTS` covers changed crossing duties, cancellation and damaged plans. Use [isolated benchmarks](../../benchmark/run-comparison.sh) for timings.

[ScenarioScriptChecks.cs](ScenarioScriptChecks.cs) exercises actors, production, visibility and bounded waits. [ScaleWire.cs](ScaleWire.cs) exercises a queued `March` with a remembered bearing. Add a shared operation only when more than one case needs it. Keep specialized C# assertions in a named suite. Use `Scenario.Edit` only for deliberate test staging and retain provenance. The ordinary player rejects staged histories.

## Carry a case forward

```sh
set -- "$cases/first/regressions"/run-*
test "$#" -eq 1
test -f "$1/baseline.json"
first="$1"
Tools/scenario.sh migrate "$cases/clock.json" "$cases/game.rcm" --baseline "$first/baseline.json" --output "$cases/check"
Tools/scenario.sh regress "$first" --output "$cases/repeat"
```

`run` and `replay --case` require current scripts. Use `migrate` for offline script conversion. For an existing accepted case supply its original bytes and its previous `baseline.json`. `regress` repeats the recorded execution or migration mode. For an older bundle without that field, use `migrate` with the original script, recording and any prior baseline. Each attempt goes into a new folder. It retains the originals, writes the converted data, runs the old assertions and verifies the resulting history. A supplied prior fingerprint must also agree before a new baseline is written. A missing, changed or unsupported input needs review.

This separate example exercises an older schema with a declared tick alias, default perspective and a seconds-to-ticks conversion. No expectations are inferred from the result.

```sh
cat > "$cases/v0.json" <<'JSON'
{"version":0,"restoreTick":89,"steps":[
  {"expect":{"view.Tick":89}},
  {"waitUntil":{"expect":{"view.Tick":91},"timeoutSeconds":1}}
]}
JSON
Tools/scenario.sh migrate "$cases/v0.json" "$cases/game.rcm" --output "$cases/upgrade"
```

Change the current schema, writers, readers, fixtures and assertions together. Restrict historical field translation to [offline developer migrations](SCENARIO-UPGRADES.md). For scripts, declare the supported versions, additions, defaults and exact conversions in [ScenarioUpgrade.cs](ScenarioUpgrade.cs). Keep aliases out of live readers. Preserve every existing enum ID. Test unknown values, conflicts, removed fields, unsupported versions and changed semantics. Keep the old recording and candidate together on divergence. Use `review.json` to identify the phase and compare expected and actual results. Never regenerate the previous expected answer to hide a difference.

## Repeat a failed batch case

Use `Tools/scenario.sh batch --retry "$receipt" --first --out "$new"` for a **completed, sealed** failed batch. The first failure is the earliest failed case in plan order. Omit `--first` to retry every failed command. Preserve the original directory, logs, histories and referenced inputs. Review the commands before running them. The retry reads the original paths and uses the current build. Check both input and build hashes. Choose the [reproduction command by bundle type](#investigate-a-failed-run). After interruption, inspect the partial receipt and logs, then run the approved plan again in a fresh directory. Only a sealed batch can authorize a retry or comparison.

This deliberate negative control expects tick 90 at tick 89. Both attempts must fail on that exact assertion. Use only the disposable recording from the first example.

```sh
(
  cd "$cases"
  cat > wrong.json <<'JSON'
{"version":2,"tick":89,"steps":[{"expect":{"view.Tick":90}}]}
JSON
  cat > plan.json <<'JSON'
[{"key":"wrong-tick","args":["run","wrong.json","game.rcm"]}]
JSON
  if "$scenario" batch --plan plan.json --out failed --no-build; then exit 1; fi
)
receipt="$cases/failed/receipt.json"
new="$cases/retry"
if Tools/scenario.sh batch --retry "$receipt" --first --out "$new"; then exit 1; fi
for attempt in "$cases/failed" "$new"; do
  test -s "$attempt/receipt.sha256"
  grep -F 'view.Tick expected eq 90, actual 89' "$attempt/wrong-tick/output.log"
done
```

## Investigate a failed run

1. For a batch, find `firstFailure` in `receipt.json` and inspect that key's `output.log` and linked bundles. Read `failure.json` or `review.json`, the build, configuration, last good checkpoint, observed predicate and nearby commands and events. On timeout inspect the last live tick and applied count. Keep unknown progress explicit. Inspect related histories separately. A failure involving multiple games can lack an attributable tick.
2. Reproduce with the original build before changing code. When `failure.json` names `source`, run `Tools/scenario.sh verify "$bundle/original.rcm"`. Inspect any verified prefix in `history.rcm` and its last `checkpoint.rcm`. Damaged sources can lack a trustworthy tick. For intact histories, verify and replay at the failing position.
3. Use `Tools/scenario.sh regress "$bundle" --output "$new"` only for a pinned suite (`managed.json`) or a declarative case with the original inputs and `baseline.json` or `review.json`. Keep the output in a fresh sibling directory. For a built-in suite, this checks the pinned evidence and reruns the original assertions. For trusted native suites verify the local helper and add `--allow-native 1`. If a changed build requires review, keep the refusal and run the identified suite separately. An unverified change must stay visible.
4. Preserve the bundle after correction. Keep the first failure, the smallest passing control and the result of the original assertions. Use the [diagnostic runner](../Diagnostics/README.md) for hangs, process crashes or cases without a usable recording.

Managed checks attach histories automatically. Set `CROSSING_RECORD_DIR` to an absolute owner-only directory outside the checkout for standalone tests and development hosts. Keep its `failed` directory. Batch cases use their own `records` roots and clear inherited recording settings. `CROSSING_RECORD_KEEP` bounds the regular completed pool, default 16. Restore the recorded intervals for reproduction. `CROSSING_RECORD_SNAPSHOT` defaults to 900 ticks and `CROSSING_RECORD_FINGERPRINT` to 120. Failed cases require separate retention. Explicit archives and player saves stay outside routine rotation. Keep recordings, reviews, logs and receipts out of Git.

## Verify in the player or compare runs

Use [offscreen Watch](../Tools/Watch.md) for a recorded camera stop. Its `--inputs` argument is local to the selected tick. Record the archive fingerprint, tick and command position, viewpoint, pose, build, resolution and frame result. The player-facing [Saves & replays](../README.md#save-and-replay-a-match) menu works with private player entries.

For timing, run sequentially via `benchmark/run-comparison.sh`. Compare the same history, range, decisions, views, capture settings, build options and measurement windows. Check matching fingerprints first. A fresh AI branch is a separate experiment. Keep evidence for the actual exercise, including the scenario and seed, source and dependencies, rules and map digests, runner and platform, settings and outcome. Reuse a result only when the inputs and exercised dependencies still agree. A simulation match alone cannot certify rendering or multiplayer behavior.
