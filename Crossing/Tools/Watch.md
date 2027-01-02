# Offscreen Watch diagnostics

On macOS, use a [verified disposable workspace](dependencies/README.md#use-a-disposable-workspace) with the [pinned Editor](../ProjectSettings/ProjectVersion.txt) and the [project environment](dependencies/README.md). Run the isolated launchers below from its root. Use a quiet machine for [timed runs](#live-cycles). Short staged controls and ordinary replay captures share functional slots. Let the [scheduler](Scheduling.md) admit [independent functional sequences](#batch-independent-functional-sequences) concurrently with separate outputs.

## Build the diagnostic player

For `--sequence`, [stage and verify the overlay](#compare-a-sequence-of-settled-stops) before this build. Use the workspace's fresh private `evidence` directory outside the copy. The seal excludes the generated native plug-in. The Editor launcher prepares it when missing or stale. These explicit steps also retain an independent digest for playback and import reuse.

```sh
cd "${copy:?Set the verified workspace root}" || exit 1
plugin=Crossing/Assets/Plugins/CrossingWindow.bundle
packaged="Crossing/Builds/Diagnostics/The Crossing.app/Contents/PlugIns/CrossingWindow.bundle"
Crossing/Tools/pointer.sh || exit 1
shasum -a 256 "$plugin" > "${evidence:?Set the private evidence directory}/pointer.sha" || exit 1
Crossing/Tools/editor.sh diagnostics || exit 1
shasum -a 256 -c "$evidence/pointer.sha" || exit 1
cmp "$plugin" "$packaged" || exit 1
```

The build targets ARM64 IL2CPP, Metal and native Graphics Jobs. After a run, check the actual backend, device, threading mode and worker count in `unity.log`. Live runs and replays default to `--graphics native` to request native jobs explicitly. Use `--graphics build` to test unforced startup. A player packaged with native jobs can still start single-threaded in batch mode. A mismatch fails the build control. Keep that result with the actual launch arguments. For matched functional controls use `--graphics native`, `legacy`, `split`, `mt`, `st` or `direct` with the same recording and camera. Reject a different mode, a missing runtime report or a resource leak through shutdown. A single graphics submission thread still renders on Metal.

Choose `--starts` by its zero-based index on the generated survey. The player checks the offered pairs before opening a controlled match. Compare the assigned index, count and survey stamp in the opening log with `player.txt` and the recorded opening. A changed assignment invalidates a controlled comparison. Fresh menu checks let the game choose its opening and verify the actual assignment.

Keep `pointer.sha` with the player identity. Stop before any Watch run if the packaged bundle is missing or differs. Both private storage and Metal workload controls depend on it. For a sequence, continue with its plan. The following runs are separate live measurements.

```sh
benchmark/run-comparison.sh --watch --output /private/tmp/watch-overview-01 --cycles 3 --ticks 150
benchmark/run-comparison.sh --watch --output /private/tmp/watch-west-01 --cycles 3 --ticks 150 --view west
```

The development-only build lives in Crossing/Builds/Diagnostics. Never install or distribute it. Rebuild after source changes. Supply a fresh absolute output directory outside the checkout. The launcher gives the player a separate home and temporary directory under that output. Keep recordings, logs, images and receipts private. For analyzer, sequence and experiment controls, set `proof` to a fresh absolute output path and run `Crossing/Tools/check.sh targeted Tools/test_watch.py Tools/test_watch_stops.py Tools/test_watch_experiment.py --out "$proof"` outside timing. Check all three results.

## Capture a recorded position

For color comparisons, check the `Watch camera target` line in both Unity logs. Keep the output mode, gamut, transfer and grading fixed. Track hardware capability, whether a display is available, the requested mode, actual activation and the verified result separately. Batch mode can exercise linear HDR scene values and SDR export. An unavailable display in batch gives no hardware verdict. Actual HDR presentation requires a separately approved display session. Watch uses the PC camera's HDR working format where supported, then writes a display-referred sRGB PNG after grading. Older captures with an 8-bit working target can flatten bright details and change the hue of lamps. Use the same validated capture path on both sides of a lighting comparison. Retain unaffected geometry evidence. This offscreen check does not verify an HDR monitor.

With recording enabled, each completed live cycle writes `cycle-N.rcm`, including warm-up cycle 0. For ordinary matches the player rereads that file and replays from the opening before leaving the cycle. [Staged workloads](#live-cycles) check the live journal, then reread and decode each saved file against the verified source. On failure the player tries to retain and verify `failed.rcm` if a journal is available. A recovered prefix cannot establish a completed cycle. Use the first measured cycle from the ordinary overview run above, or substitute an authorized local recording from the same simulation version.

```sh
match=/private/tmp/watch-overview-01/cycle-1.rcm
benchmark/run-comparison.sh --watch --replay "$match" --stop survey 60 --view all --camera overview --output /private/tmp/watch-survey-01
benchmark/run-comparison.sh --watch --replay "$match" --stop opening 1 --inputs 0 --view west --camera home --output /private/tmp/watch-opening-01
benchmark/run-comparison.sh --watch --replay "$match" --stop bridge 60 --view east --pose 0 0 0 65 41 -24 --output /private/tmp/watch-bridge-01
```

Each invocation opens one fresh, paused Watch replay. `--stop NAME TICK` names the PNG and sets the absolute simulation tick. Use letters, digits, underscores or hyphens, starting with a letter or digit. `--inputs N` includes the first N operations **at that tick**. Zero means before those operations. Omitting it includes every operation at that tick. Invalid positions, staged fixtures and unavailable audience views fail. Use `--view all` for an authorized Full observation or `--view` with a zero-based seat ID from the recording. Only paired recordings accept the names `west` and `east`. Select a seat for recordings without a Full observation.

The default camera is `overview` for All and `home` for a seat. Home follows the opening command framing for the selected seat at the stop, or seat 0 for All. To match a specific shot, give `--pose X Y Z RANGE PITCH YAW` in Unity world metres and degrees. The first three values set the aim point. Range is the distance from the lens. Pitch looks down from horizontal between 0 and 90 degrees. Zero yaw looks along +Z and positive yaw turns toward +X.

Use `summary.json` only after a successful exit. The launcher checks the recording and image digests, position, motion clock, perspective, camera selection and custom pose against the player's `stop.json`. The fixed replay default is 1440 × 900. Use `--resolution WIDTH HEIGHT` on a stop, sequence or whole batch to request another output size. For example, use `--resolution 3472 2266` for the main M5 Max panel control. Keep scale sessions, Atlas inspection presets, LOD overlays and MetalFX trials at the reference size. Check the requested size, internal scene descriptors and PNG readback separately. In the capture result, inspect `sceneResolution.mode` (fixed, adaptive or temporal), `outcome` (native, retained-native or reduced) and the observed dimensions in `internal`. A retained-native result means a reduction request left the actual scene at output size. For a single stop, read the resolution, scenes and readback mode in `features.json`. Match the image and pixel digests in `stop.json` to the verified `summary.json`. Offscreen completion cannot establish display timing. Compare the build, board, rules, source digest and camera values before judging the images. The receipt reports absolute input positions as `first`, `applied` and `last`. The capture is a settled seek through Watch. Earlier transient cues are intentionally cleared. Matching stops do not guarantee pixel identity or continuous-motion fidelity.

## Inspect a resized unit

Use the disposable sequence overlay for a staged unit. Keep the complete replay receipt in **every** shot so Watch can check its provenance against the archive. The plan and summary retain `staged: true`. The ordinary player library, single-stop loader and practice mode cannot open these fixtures.

Start with a played recording when the subject is present. Recreate an inspection after a physical change with the new compiled dimensions. In a disposable checkout, the [scenario command](../Tests/SCENARIOS.md) can place a mobile ground unit and an optional same-faction neighbour on clear terrain. Both belong to West. Supply keys from [the catalogue](Scale.md). Leads deploy with the headquarters. Use a coastal scenario for boats.

```sh
private="$(mktemp -d /private/tmp/crossing-inspect.XXXXXXXX)" || exit 1
match="$private/units.rcm"
actor=subject0
Crossing/Tools/scenario.sh record --stage-unit CU-Cradle,CU-Ward --ticks 30 --output "$match" || exit 1
Crossing/Tools/scenario.sh verify "$match" || exit 1
cat > "$private/position.json" <<'JSON'
{"version":3,"tick":30,"perspective":0,"actors":{"subject0":{"kind":"Cradle","seat":0,"index":0},"subject1":{"kind":"Ward","seat":0,"index":0}},"steps":[{"expect":{"view.Tick":30}}]}
JSON
Crossing/Tools/scenario.sh replay "$match" --case "$private/position.json" > "$private/west.json" || exit 1
```

Expect `WorldScale`, `CanWatch` and `Staged` to be true. Check the resolved IDs and positions, especially when the starting force contains the same role. Use short actor names without hyphens and the hull name after the faction prefix as the kind. The staged recording provides evidence for presentation and restoration. Check costs, production and deployment through legal play.

Keep `private`, `match`, `actor=subject0` and the tick-30 `west.json`. [Prepare the Watch overlay](#compare-a-sequence-of-settled-stops), skip the headquarters setup and [build the sequence plan](#build-the-sequence-plan). Adjust the camera to the assembly. Compare a reverse view and an ordinary command view with fixed seed, deployment, tick, neighbour, pose and quality settings. Build the applied change in a separate clean checkout. Repeat from the original inputs after discarding the change. Compare the submitted meshes, attachment and unchanged neighbour. Protect original recordings and keep outputs separate through comparison. After final use apply [project output retention](../../AGENTS.md#project-output-retention).

## Compare a sequence of settled stops

Every `--sequence` needs the Watch overlay. Prepare it **before** sealing the workspace. Use a direct, owner-private evidence directory outside checkouts and sealed workspaces. Keep prepared inputs separate from the registered project. For [natural transition inspection](Atlas/inspection/README.md#inspect-natural-display-transitions) add `--lod` to **both** staging commands below. A normal sequence can supply the camera and recording but lacks level measurements.

Hold this copy through attachment, build and capture. Use the [workspace setup](dependencies/README.md#use-a-disposable-workspace) from the Git root through setting `ws`. Replace its create command with the following. Keep inputs, both seats' reports and outputs private. Choose the revision that matches the recording. For candidate edits add the same ordered `--overlay` options to preparation and creation, keeping the generated layer last. Preparation validates candidate layers and reads selected shaders and templates as data. Creation verifies every layer against the selected revision. Use absolute paths without links.

```sh
stage="$PWD/Crossing/Tools/Atlas/inspection/stage.py"
instrument="$evidence/instrument"
"$py" -B "$stage" "$PWD/Crossing" --watch --prepare "$instrument"
"$py" "$ws" create "$copy" --rev "$revision" --retention held --overlay "$instrument/overlay.json" > "$evidence/create.json"
```

Continue the setup from `owner` through verification and saving the seal. Check the original shaders under `$instrument/AtlasInspection` and the generated changes, including script metadata. For a compatible idle donor, [seed and verify the imports](dependencies/README.md#check-overlays-and-reuse-verified-imports) now. From the same Git root attach **only** the receipt before preflight or building.

```sh
"$py" -B "$stage" "$copy/Crossing" --watch --attach "$instrument" --owner "$owner"
cp "$copy/AtlasInspection/staged.json" "$evidence/staged.json"
```

Attachment reproduces the overlay from the original bytes and sealed templates. It checks the registered owner, seal, policy, metadata and all input and output hashes before writing only the receipt. Plain workspace `verify` and `reset` expect no attached receipt. Retain the marker hash with reviewed import changes for reuse and retirement. Keep one eligible donor idle until its final consumer releases it. Use a new destination after interruption or mismatch. Recreate the clean control from the same revision and candidate inputs without the instrumentation layer. For a [scale session](Scale.md#compare-fits-in-one-offscreen-player), keep the owner ID and continue there before the first build.

[Build the diagnostic player](#build-the-diagnostic-player) once in this copy, including the native plug-in check. Retain the overlay receipt and diagnostic build identity with the capture. Check each overlay file against `staged.json`, then match that receipt’s digest, player bundle, executable and DLLs against `identity.json` before reuse. Keep this copy separate from ordinary builds and timed runs. After shutdown and final use, follow [retirement for an attached Watch copy](dependencies/README.md#retire-an-attached-watch-copy). Include the reviewed `AtlasInspection/staged.json` digest and exact import changes in `--approve-inputs`. Keep the donor available through its last use. Leave uncertain copies in place.

The plan takes the JSON from [scenario replay](../Tests/SCENARIOS.md) directly. Resolve named actors with a case that specifies the opening tick, perspective and actor names. Keep the full replay result for independent checks of the fingerprint, map, effective rules and recorded pause. The nested `cursor` alone supplies the position and actors for earlier recordings. After a Tune command regenerate the replay receipt with the current scenario reader. Retain the original recording.

### Set up a played headquarters replay

For a [staged unit](#inspect-a-resized-unit), go directly to [plan generation](#build-the-sequence-plan). For the headquarters example set `played` to the absolute path of a played recording with the West Base deployed at tick 89. Use a fresh private directory.

```sh
private="$(mktemp -d /private/tmp/crossing-hq.XXXXXXXX)" || exit 1
match="${played:?set an absolute path to a played recording}"
actor=hq
west="$private/west.case.json"
cat > "$west" <<'JSON'
{"version":3,"tick":89,"perspective":0,"actors":{"hq":{"kind":"Base","seat":0,"index":0}},"steps":[{"expect":{"view.Tick":89}}]}
JSON
Crossing/Tools/scenario.sh replay "$match" --case "$west" > "$private/west.json" || exit 1
```

### Build the sequence plan

Use the receipt and actor from the chosen setup. Check that `subject0` resolves to the staged Cradle at tick 30 or `hq` to the played West Base at tick 89. This example builds an instrumented isolation plan and an ordinary plan. The isolation guard is a 40 × 40 pixel rectangle at the top left of this particular view. Choose one outside the projected body and shadows.

```sh
Crossing/Tools/python.sh - "$private" "${actor:?select a replay setup}" <<'PY' || exit 1
import json, sys
from pathlib import Path
out = Path(sys.argv[1])
cursor = json.loads((out / "west.json").read_text())
view = dict(cursor=cursor, actor=sys.argv[2], camera="subject", pose=[0,2,0,38,41,0])
plan = dict(version=1, shots=[
    dict(view, name="opening", action="seek", isolate="*", guard=[0,0,40,40]),
    dict(view, name="held", action="hold")],
    expected=["opening","opening-absent","opening-restored","held"],
    identical=[["opening","held"]])
(out / "plan.json").write_text(json.dumps(plan))
plan["shots"][0] = dict(view, name="opening", action="seek")
plan.update(expected=["opening","held"], draws=False)
(out / "ordinary.json").write_text(json.dumps(plan))
PY
```

For a natural level walk, [capture the seed](Atlas/inspection/README.md#inspect-natural-display-transitions) with the LOD player and skip the block below. The commands below reproduce the isolation run. For ordinary reproduction use the standard Watch overlay and substitute `ordinary.json` for both launches and the dry run. Use fresh output paths and the same verified player within each pair.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --replay "$match" --sequence "$private/plan.json" --dry-run --output "$private/check" || exit 1
benchmark/run-comparison.sh --watch --replay "$match" --sequence "$private/plan.json" --output "$private/first" || exit 1
benchmark/run-comparison.sh --watch --replay "$match" --sequence "$private/plan.json" --compare "$private/first" --output "$private/repeat" || exit 1
Crossing/Tools/python.sh Crossing/Tools/watch.py --replay "$match" --verify-sequence "$private/repeat" --compare "$private/first"
```

Pin the exact ordered `expected` labels before capture. Begin with one probe per path, including a transition for motion. A dry run checks the dependency and build inputs, preset, camera specification, cursor arithmetic and output path. It cannot prove a body is visible. The real offscreen probe checks the camera completion, readback, motion clock and actor, then decodes every image. Use a separate fresh directory for each plan. A failed probe keeps its raw evidence and `failure.json`. Check the last acknowledged operation, pending step and live position in `progress.jsonl` before retrying.

* `seek` restores a position, including a rewind. `step` advances exactly one complete tick through the ordinary replay control. `switch` changes viewpoint at the same operation. `hold` preserves both. A local playback hold is independent of a native pause in the recording.
* For a firing test, seek to the tick before the shot and step forward. Keep the same camera through the trigger. A step sizes new effects from the last settled lens before framing the new stop. Hold the discharge, then seek back to the same starting tick and operation and repeat the steps with new labels. Include the two shot labels and the hold in one `identical` group. A seek clears earlier effects and restarts particle emission. A hold preserves the visible particles, flash and tracer.
* Use `home`, `overview`, `focus` with an actor, or `pose` with the six world values above. `subject` adds the first three values as an offset to the displayed actor. Use `privacy` groups such as `[["west","east","overview"]]` for paired stops. Include all sampled perspectives at that operation. Use `identical` groups for exact recovery and `motion` groups for additional forward transitions. List motion labels in capture order with advancing ticks. Between labels, continue with steps or holds. A seek or seat switch cuts the history. For a temporal comparison, match every camera, step, hold and settlement from the same starting cut. A direct seek to the same tick can verify framing while losing the wake or recoil. Test motion on the continuous path.
* Naming an actor checks the contact and pose. For ordinary images use the standard Watch overlay and leave `draws` off. Expect `drawWitnesses.status` to be `unrequested`, zero installations and `tiers[shot].submitted` to be null. Use a separate player launch with top-level `"draws": true` for renderer callbacks. Isolation, LOD builds and scale sessions require this mode automatically. Each callback can change GPU Resident Drawer eligibility, including on pooled renderers in later shots. Treat the entire sequence as instrumented. Check the callback count, per-shot `drawTargets` and actual parts. Zero targets leaves submission unknown. Match against a separate ordinary capture before attributing an image to normal play. A hold or seat change cannot remove callbacks.
* `isolate` accepts a distinctive renderer path fragment or `*` for a live industry, specialist or fleet assembly. Instanced crowds have no individual root. Natural levels and submitted transforms appear in `frames.jsonl`. An optional `region` and a required `guard` use integer pixel rectangles `[left,top,width,height]`. Projection uses indexed faces from recognized kit levels. Generated and deformed parts without matching native geometry stay unverified. Count changed pixels as evidence of a contribution, subject to depth, shadows and transparency. Inspect actual contact and appearance separately.
* When comparing West and East at one operation, add a `privacy` group with one shot per perspective. Include All once if present. A second look from West can be a separate shot outside that group. For example, use `"privacy": [["west","east"]]` even if `west-return` follows.
* For a channel control, set `inspect` on the shot and include a top-level [inspection preset](Atlas/inspection/README.md) object as `inspection`. Match each case's `view` to the shot name. Begin and end with unchanged `final` cases, change one layer between them and append the labels `SHOT-inspect-CASE` to `expected`. Keep a fixed camera. Ordinary and through-inspection images have separate baselines.

Use a private temporary destination for routine captures. Keep whole directories through comparison, retry and final review, and while any baseline or verifier still reads them. Apply [project output retention](../../AGENTS.md#project-output-retention) after final use. For a retired sequence keep only the receipts, original inputs, representative frames or failure windows still needed. A partial capture cannot serve as an offline control.

For disposable standalone exploration, declare each still to retain with `--preview-keep LABEL` on the initial `--sequence`. Capture the full required cadence. Only the last consumer may add `--finish-preview` to `--verify-sequence` on the original private directory outside the checkout. Supply the original replay, include `--compare` if required and add any further `--preview-keep LABEL` choices then. Verification and any requested comparison precede release of unpinned images. The closed preview retains `preview.json` and can no longer serve as a Watch control. Exclude baselines, unresolved failures and any evidence with other consumers.

A failed or interrupted offline comparison leaves `preview-comparison.pending` on the disposable target. Repeat the comparison with the unchanged original control before release. Preserve the files for diagnosis if the original summary was unreadable or its identity is uncertain.

Use the current [player memory guard](Scheduling.md#player-memory-safety) for every capture, including private builds. Watch attempts to flush sparse high-water rows to `player-memory.jsonl` during capture. Check the final receipt for `trace_error` before relying on that file. Sampling continues independently of trace writes. A stalled readback queue fails the capture without advancing replay to make room. Preserve its failure and pending frame identities.

New sequence captures bind the player bundle, executable, managed assemblies, overlays, harness, recording and plan in `identity.json`. The version 2 `summary.json` pins that file, the resolution, scene descriptors and effective readback mode. Offline checks use the captured dimensions. An explicit conflicting size or a comparison across sizes fails. For asynchronous captures it also pins `readback.jsonl` in `readback.audit`. The file `summary.sha256` pins the summary. Keep retained evidence intact. Use its original reader for historical inspection and a fresh capture where current proof is needed. Keep batch members with the original parent `receipt.json` and `receipt.sha256`. Preserve these checksums independently with the review evidence. They detect changes against the retained receipts and provide no authentication if all copies are replaced.

Read `binding.scope` after `--verify-sequence` and `comparison.binding.scope` for its baseline. `sequence` and `batch` identify the original receipt used. `binding.player` is the capture-time bundle digest. Offline verification makes no claim about the installed player or current source. `historical-unpinned` means only the recording, retained instructions, frame data and assertions could be rechecked. The player and harness remain unverified even when two historical images match. Keep the originals and recapture with a qualified player when that identity matters.

Use `--compare` for exact reproduction with matching versions, source, plan and player. A shifted view, obscured subject or missing geometry cannot establish a visual pass. Keep discrepancies and changed versions for review. Never replace the prior evidence automatically. Use the [scheduled analyzer checks](#offscreen-watch-diagnostics) for fabricated controls.

## Batch independent functional sequences

Use one unchanged diagnostic player in a disposable project. Qualify a changed capture setup on one representative sequence first. Each case runs in its own player process with private output, home, temporary files and log. Keep a complete motion, perspective switch, inspection, suppression and restoration together in one sequence. Use the [scale session](Scale.md#compare-fits-in-one-offscreen-player) separately for warm edits. Keep [live cycles](#live-cycles) and timed replay outside the sequence batch.

Save a private JSON file such as `$private/batch.json`. Supply the real recordings and the two [sequence plans](#compare-a-sequence-of-settled-stops) before running. Paths in the batch are absolute or relative to that file. Pin the ordered case keys and each plan's ordered frame labels before capture. Keys start with a lowercase letter or digit and use up to 64 lowercase letters, digits, hyphens or underscores.

```json
{
  "version": 1,
  "expected": ["opening", "orbit"],
  "cases": [
    {"key":"opening", "replay":"opening.rcm", "sequence":"opening.json"},
    {"key":"orbit", "replay":"opening.rcm", "sequence":"orbit.json", "gpu":true}
  ]
}
```

From the disposable project root, use fresh output paths outside the checkout. Run the batch once and verify it offline. The [scheduler](Scheduling.md) sets capacity and worker counts. `gpu` requests a heavier graphics reservation. `--jobs` limits concurrent submissions.

```sh
batch="$private/batch.json"
captures="$private/captures"
benchmark/run-comparison.sh --watch --batch "$batch" --output "$captures" || exit 1
Crossing/Tools/python.sh Crossing/Tools/watch.py --batch "$batch" --verify-batch "$captures" --output "$private/rechecked" || exit 1
```

The final command needs the plan, original recordings and retained capture directories. Every member shares the batch resolution. Retries inherit it from the original receipt. Omit `--resolution` on a retry. It decodes the images and rechecks the original assertions without launching Unity or modifying the capture. For a separate preflight when needed, use `Crossing/Tools/python.sh Crossing/Tools/watch.py --batch "$batch" --dry-run --output "$private/ready"` to check plans, recordings, overlays and player bindings.

Only for serial reproduction, rerun with `benchmark/run-comparison.sh --watch --batch "$batch" --jobs 1 --compare "$captures" --output "$private/serial"`. A comparison also verifies the earlier images, camera, authority, visibility, effects, submitted geometry and exact pixel hashes.

Check the exit status and `receipt.json`. A successful batch has `complete: true`, zero failures, a matching `receipt.sha256` and one result per requested key in plan order. Player and analysis reservations record separate queue and execution times. Use the controlled comparison wrapper for any speed claim. Read the affected key’s `failure.json` first. A refusal before launch can leave no player logs. If the player started, inspect `progress.jsonl` and `unity.log` when present. Keep evidence needed to diagnose and reproduce the failure. An interrupted batch cannot serve as a control. Recheck completed cases with `--verify-sequence` or rerun the inventory in a fresh directory.

### Retry failed sequences

Keep the original batch, recordings, output and any `CROSSING_EXPERIMENT` file. For a completed, sealed, failed capture without a comparison, use the original plan and run directory. From the staged project root, choose two new directories outside the original run.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --batch "$batch" \
  --retry "$captures" --output "$private/retry-plan"
benchmark/run-comparison.sh --watch --batch "$private/retry-plan/retry.json" \
  --output "$private/retried"
```

The first command checks inputs and writes a plan. The second launches each failed **sequence** with all its original transitions. A retry keeps its own results and cannot replace the parent receipt. Use it for reproduction on unchanged dependencies. If the harness changes, including `benchmark/isolation.py`, run a fresh batch. After a correction, select every sequence affected by that change in a fresh batch. Use the entire inventory when scope is uncertain or at integration. A partial run, altered evidence or a retry of a retry needs the original batch. If a failed launch never produced verified effective settings, capture the full experimental batch again.

### Compare player settings

Set `CROSSING_EXPERIMENT` to an absolute path to a private JSON file for launch and retry. Offline batch verification uses the manifest stored with the batch. Use version 1 and only the factors under test. Confirm `effective.json` against the requested options and the sequence evidence. An unsupported path or fallback fails the requested comparison even when play continues.

Batch mode defaults to fixed quality. For a full-size control, use `--resolution 3472 2266` with `{"version":1,"workload":"fixed","local":{"quality":1,"dynamicResolution":0,"pacing":60}}`. Confirm the effective settings and fixed mode. Check every reported scene descriptor for native dimensions and verify each stop’s PNG at the requested size. Scene descriptors are emitted on startup or change. The output size alone cannot prove these conditions. For Metal workloads, [verify the packaged plug-in](#build-the-diagnostic-player) and run matched batches on the same player. Start with `{"version":1,"traces":"mesh","workload":"fixed"}`. Change only `workload` to `adaptive`, `memory` or `both` for the controls under test. Check the `Ridge workload` line in each `unity.log`. Both flags must be false for the fixed control and true for `both`. A successful fixed run alone leaves the native pressure monitor untested.

To exercise the actual Admin panel offscreen, use `{"version":1,"device":"verify","local":{"qualityFloor":90,"defaultPitch":3200,"previewMs":1200,"effectsDetail":1}}` on a functional sequence. Inspect the device-panel check in the player log and the complete `local-effective.txt` alongside the requested subset. Use `--verify-batch` to recheck the full profile, including settings you did not override. With `--verify-sequence`, inspect `binding.experiment.pinned`. A standalone or interrupted experiment can show internal consistency only. Matched comparisons require completed batches with verified settings. Recapture earlier device runs that lack a full profile digest. Omit `device` for timing. Use [the settings catalogue](../Tests/SCENARIOS.md#inspect-rules-and-device-settings) to validate keys and values. Supply workload through just one field.

Use `{"version":1,"issue":"verify"}` alone on a functional sequence from a played Ridge replay. Use a solo game or a finished multiplayer match. End on a player seat with a visible subject. Omit staged recordings and rematches. Run `--dry-run` first. Eligibility uses the end of the archive after all final-tick orders, even if the camera stops earlier. A matching final replay receipt avoids extra work. For an earlier or raw cursor, Watch inspects the end once per source in the batch under `issue-source`. The disposable profile exercises **Capture issue**, **Create test from here** and a refusal. Check both exports under the sequence’s `home/RidgeIssues` against the last cursor and `effective.json`. Use [the simulator](../Tests/SCENARIOS.md#investigate-a-captured-position) to import each and run the actor expectation separately. Keep recordings and exports private.

For a pose comparison choose `"walkers":"shared"` or `"walkers":"procedural"` in a version 1 manifest. Require a nonempty class 1 submission on the requested path. `--timing` uses synchronous capture even when the manifest omits `readback`. Confirm the effective path and exclude evidence capture from frame costs.

Use the same production plant renderer for a matched Watch comparison. Hold recording, authorized viewer, camera, light and quality constant except for the declared factor. Do not set plant draw or upload overrides.

Check one `Ridge plant path routed` and one completed submission total in `unity.log`. `PILOT PLANTS PACKED` records the admitted viewer rows and the indexed subset per camera. Public cube faces, casters, shared draws and private property blocks stay direct. The lobby has no gameplay grant. Separate pressure, size, device and transient queue refusals from direct plans with no eligible rows. A stale or unpublished grant, stalled queue, failed proof or unretired viewer blocks new submissions. Require at least one completion marker per indexed presentation. Reject conflicting totals and missing, failed or pending completion. A verified empty plan can face bare water. It cannot demonstrate plant coverage.

Indexed rows are submitted upper bounds. Run [RidgePlantSubmissionTests](../Assets/Editor/RidgePlantSubmissionTests.cs) with `CompletionRequiresTheDeviceCapabilities` for grants and storage. Explicitly select `SubmittedBuffersMatchAuthorizedPlantings` with the diagnostic ValleySurface variants on offscreen Metal for ordered row and command readback, including a reused page with an omitted kernel, a missing arm, malformed ranges, a cut and recovery. These controls cover the kernel fixture only. Confirm nonzero indexed work in each intended lens, then compare unedited direct and routed production frames per camera against a matched control. Check direct colour, reflections and actual shadow receivers independently with a targeted omission for each route and unchanged camera history. Keep missing or insensitive passes open. Submitted counts cannot establish visible contribution or GPU cost.

See [accepted combinations](watch_experiment.py). Keep MetalFX trials on the specifically instrumented player and a functional GPU reservation. Keep asynchronous readback trials separate from timing. Recheck the complete sequence after a reset, including captures without an experiment manifest. Match the single `Ridge readback` line in `unity.log` to `readback.mode` in `summary.json`. Exact `--compare` requires matching modes. Synchronous capture has no sidecar. For `async` and `verify`, retain `readback.jsonl` under its `readback.audit` digest. The offline check ties every entry to the ordered draw, generation, publication frame, dimensions, supported format and decoded PNG and pixel hashes. The `verify` mode also requires the synchronous control hashes. A missing, reordered or changed entry holds that capture. Offscreen runs cannot establish display latency.

For MetalFX, compare a fresh private view, a same-viewer reset and a return through a different viewer. Repeat under native and temporal rendering with the reactive mask on and off. Hold the authorized endpoint fixed and vary only the intervening private content. Match the reset inputs, including color, depth, exposure, jitter, motion and mask, before assigning a cause. Require exact private output. Prove sensitivity with a deliberately stale history and a one-pixel private marker. Trace the first divergent producer even for a single differing channel. Check frame interpolation and physical presentation separately.

Keep the linear `*.presky.rgba16f.gz` captures with the rest of the evidence. Watch samples the scene immediately after opaque draws and before the skybox. At least one submission in the sequence must show spatial variation in that color buffer. If the whole sequence is uniform, check the camera, visible geometry and pass order before drawing conclusions about MetalFX. In an omission test, verify that the omitted geometry affects the expected pixels at that stage.

For functional parity set `first` and `second` to two completed capture-batch roots. Run `Crossing/Tools/python.sh Crossing/Tools/compare_measurements.py --factor repeat --baseline "$first/receipt.json" --candidate "$second/receipt.json"`. Expect `functional` to be `matched` for identical outcomes. These receipts contain no timing metrics, so `performance` stays `missing`. Replace `repeat` with the one confirmed factor for an intentional change.

For timing use matching `.read.json` frame readouts from [isolated measurements](Scheduling.md). Keep each readout beside its original probe directory. Supply balanced independent repeats under `--baseline` and `--candidate` with `--shots BASE CANDIDATE`. Use the same shot label on both sides except for paired mirror holds. A screen requires at least two runs per side and 90 percent channel coverage. Use the current probe and reader together. Keep the CPU clock frequency, frame start, first submission and completion timestamps and GPU evidence in the raw frame file. The shot reader rechecks these fields. Older files without them cannot establish GPU timing. The same checks apply to the scale and river trials. Verify any gain on the joined build.

For recorded `--lobby` or `--workload` runs of at least 60 ticks with production walkers and no diagnostic overrides, use `Crossing/Tools/python.sh Crossing/Tools/compare_measurements.py --factor player --baseline A1/summary.json A2/summary.json --candidate B1/summary.json B2/summary.json` from the workspace root. Capture both launcher streams beside each folder, for example by appending `> A1.log 2>&1` to the first launch. Match the configuration, workers, graphics, recording and viewer outcomes. Declare the same profile in any live decision. Limit conclusions to the validated CPU, worker or fresh offscreen view metrics.

Inspect `observations[].pacing` for each measured cycle. The comparison counts every completed worker batch and tick advance, including those before the post-load cutoff. View cost divides the time between the first and last recorded camera submissions by the number of fresh publications. Repeated renders spend time without adding publications. Native CPU samples retain the post-load cutoff. Compare the first publication, the remaining interval and the post-load window before interpreting a short run. Catch-up can briefly exceed the requested speed. The observed interval excludes startup before the first sample and cannot establish display cadence.

Read the initial `classification`, `reason` and `comparison` digest before drawing conclusions. For a consequential decision, repeat the command with `--decision FILE`. Pin the comparison, metric, dependencies, control run and independent review. The [decision reader](compare_measurements.py) and [tested requests](test_compare_measurements.py) define the fields. Exploration needs a question and objective. A proposed rejection also needs a diagnosed cause, attempted correction, retest, applicable scope and conditions for reconsideration. A failed comparison leaves the technique open.

Use `Crossing/Tools/python.sh Crossing/Tools/compare_measurements.py design REQUEST.json` to rank matched Watch pairs and check changed dependencies. Supply remaining hypotheses, a budget, pairs and any holds. Use `design --help` for syntax.

## Live cycles

Use private recordings of regular gameplay for scenario tests. Choose a [staged roster](Scale.md#use-a-private-active-roster) explicitly for a controlled workload. Keep the `.rcm.json` reference beside its recording. From the sealed root set `match` to that recording and `cases` to an existing private directory. Use fresh output paths for each view. Choose `all` or a numeric seat ID.

```sh
Crossing/Tools/python.sh Crossing/Tools/watch.py --workload "$match" --dry-run --view all --cycles 1 --output "$cases/plan"
benchmark/run-comparison.sh --watch --workload "$match" --view all --cycles 1 --output "$cases/live"
```

The dry run checks the source digest, reference, counts and requested cuts. The diagnostic player replays the source at admission. Each cycle, including warm-up cycle 0, runs the full interval from the staged opening. Before writing the cycle file, the player compares the live journal’s commands, checkpoints, final state fingerprint, population, activity and damage with the verified source. After writing, it rereads and decodes the saved file. Its canonical body must match that same source before the player records the receipt. The replay at admission and the file check are outside the live clock.

For every cycle, compare `fullHash` (Full observation), `finalFingerprint`, `canonicalHash`, population and activity in `workload.csv` with `workload.json`. In `summary.json`, `activity` tracks the opening mobile cohort. [Population](Scale.md#use-a-private-active-roster) covers all seats. Compare `population.live` with `population.activeMinimum` and `population.actorTicks` over the same interval. Match each private packet hash in `seats.csv` to `seatsHash` in seat order. The launcher hashes the saved cycle file and checks `recordingSha256` in that cycle’s `workload.csv` row. Compression can differ from the source, so the cycle digest can differ from `sourceSha256`.

For an independent replay of a staged file after the run, use `Crossing/Tools/scenario.sh verify "$cases/live/cycle-1.rcm"` from the matching sealed root. Repeat for each cycle under review, including cycle 0. Compare `StartTick`, `EndTick`, `InputCount` and `FinalFingerprint` with `startTick`, `endTick`, `applied` and `finalFingerprint` in its row. This checks archive replay. Keep the original recording and reference for the separate [movement checks](Scale.md#use-a-private-active-roster).

Match `workloadKind`, recording and viewer across comparisons. For `active-roster` (version 4) require live AI decisions, displacement and positive combat damage. For `movement` (version 2 from `--movement-roster`) require human orders only. Every worker travels on all 80 steps and returns to its start, so `moved` is zero. For N workers expect 80 × N actor-steps, 4 × N orders, departures and arrivals each, and 4,000 × N millimetres at the current worker speed. Check `summary.json` → `movement` against the single `Watch movement proof=` line before validation. Its fields are player orders, ticks per leg, millimetres per step, arrivals, departures and total millimetres. This isolated movement trial leaves AI, combat, economy and sustained mixed play untested.

For functional replay stops or short functional workloads, `--metal-walkers verify` compares actual GPU-generated arguments against the CPU control. Choose a view with enrolled workers. Keep plant submission and cameras fixed for `reference`, `verify` and the deliberate `omit` control. Check the corresponding `walkers-*.json` files, completed cameras and changed pixels. The reference submits the CPU-selected control. Expect zero mismatches for `verify`. For `omit` require a recorded mismatch for every deliberate omission and a visible difference in the affected view. An argument readback alone cannot prove a visible draw. Use the default `production` for timing.

To check one mesh family in each pass, use the diagnostic player without LOD instrumentation. Add `--metal-walkers passes --walker-family PatrolCU` to an untimed replay with `--sequence`. Choose one ordinary shot with the river camera active and replace `PatrolCU` with the exact [mesh family](../Assets/Client/RidgeCompany.cs) in view. Leave draw callbacks, inspections, isolation, generation changes and other treatments off.

Read `walkerPasses.passes` in `summary.json` separately for `primary`, `river`, `primaryShadow` and `riverShadow`. Each omission keeps the generated arguments and removes one family’s contribution between restored controls. Color needs an RGB difference with the same lens’s shadow map held steady. The primary color check also needs a stable river image. Shadow checks cover the main light’s shadow map. A missing contribution, unrelated change or unstable return leaves the affected result inconclusive. Keep the entire private stop, including `walker-passes/`, `walkers-sequence.json` and `unity.log`, for `--verify-sequence`. These checks establish neither frame time nor physical display or artistic acceptance.

In `walkers-sequence.json` and live `walkers-*.json` files, `RetainedInputFrames` counts adjacent submissions that reused packed inputs. `RetainedInputRows` includes empty projection slots. Reuse requires the same published report, poses, interpolation, roster and selection, with no deck receivers or primary motion vectors. Each active lens must retain its inputs and settled detail levels. The player still evaluates each lens and submits its draws.

When all writable pages are busy, production can draw the preceding generation once more if every row is selected and asynchronous readback tracks both submissions. The commands and visible indices stay read-only until both end-of-frame markers and every other reader finish. The `verify`, `omit` and `passes` modes regenerate commands on every Metal submission. Pass omissions test fresh draws. Check redraw consumption and retirement separately.

For measured live production cycles with `active` status, read `cycles[].walkers.delta` in `summary.json`. `RedrawFrames` and `RedrawRows` count redraws within `Frames` and `Enrolled`. `Dispatches` and `Commands` count newly generated work. `Busy` counts refusals when no page is writable and no redraw qualifies. Other `Fallbacks` leave attribution unverified.

Keep the cumulative snapshots. Start from `walkers-0.json` and compare successive `Families` entries by `Id`. `RedrawPrimary`, `RedrawMirror` and `RedrawRows` are included in `Primary`, `Mirror` and `Rows`. Require zero `Pending` and `Errors` at capture.

For each production snapshot require zero `Witnesses`, `PageMarkers = Readbacks + Fences` and `BytesRead = 4 × Readbacks`. In each measured cycle’s `walkers.delta` check `LateInvalidations ≤ TailMarkers ≤ PageMarkers` and `Frames + LateInvalidations ≤ PageMarkers`. A late render needs a replacement marker. The final proof can arrive outside the end-of-frame callback. The `verify`, `omit` and `passes` modes also read command, index and position data. Completion markers alone cannot prove individual pass contributions, transfer savings or timing.

The supervised `--fresh-menu --live-desk` check uses one fresh Watch AI vs AI match at defaults, 1920 × 1080 and 1×. It requires a matching sealed CPU census, records 60 ticks and checks the audience and both seats. It takes the [guarded player reservation](Scheduling.md#player-memory-safety) and the entire GPU budget. Independent CPU jobs in other projects may run concurrently. Timing, graphics probes and deployment overrides are refused. Use this capture for functional evidence only. Signed menu and installed checks remain separate.

From the verified workspace root, set `private` to an absolute private directory outside the checkout with no existing `fresh` child. Set `census` to the direct absolute path of `current<N>a.unitylog` from the completed CPU census for this player's exact source seal. Keep `census<N>.json` and `census<N>-completed.json` alongside it with the same number. All three files must be owner-only regular files with mode `0600`.

```sh
benchmark/run-comparison.sh --watch --output "$private/fresh" --lobby --configuration defaults --cycles 1 --ticks 60 --resolution 1920 1080 --live-desk "$census" --fresh-menu
```

After a successful run, check `freshMenu` and `liveDesk` in `summary.json`. Compare `desk-0.png` for the audience, `desk-1.png` for seat 0 and `desk-2.png` for seat 1 with their corresponding `scene-*.png` images. All three views must show the same terminal tick with separate authorized packets.

A staged `--workload` shorter than 60 ticks uses a functional player slot unless you request `--timing` or live GPU clock tracing. Expect `functional: true` and no cycle timings. Other live runs including the pinned desk, staged runs of 60 ticks or more, live GPU clock traces and explicit `--timing` requests reserve an exclusive [measurement window](Scheduling.md) with the standard player thread count. A short control stays functional even in an exclusive slot. For replay, use the player budget by default, `--gpu` for a graphics-intensive capture or `--timing` for timing. Preparing a plan and verifying saved captures need no player.

### Compare clean defaults

Use one short matched pair from the workspace root. Create a private `$evidence` directory outside the checkout. Start with the same resolution for both runs. For a separate offscreen size check change both dimensions with `--resolution WIDTH HEIGHT`. A render target says nothing about physical display delivery.

```sh
for setting in fixed defaults
do
  benchmark/run-comparison.sh --watch --lobby --cycles 1 --ticks 120 \
    --resolution 1440 900 --configuration "$setting" --output "$evidence/$setting" || exit 1
done
Crossing/Tools/python.sh Crossing/Tools/watch_defaults.py "$evidence/fixed" "$evidence/defaults"
```

Inspect `configurationComparison` in each live `summary.json`. It records declared differences from the player’s own defaults, effective paths, unknowns and diagnostic overrides. Check the admitted workers, explicit graphics mode, survey and rolled seed. Keep the `walkers-*.json` evidence with each run. Use one matched pair and exclude instrumented cases from the clean comparison.

The fixed control uses a 60 fps target, disables adaptive and memory controls and excludes audio. Clean defaults use an isolated profile, automatic pacing, adaptive quality and memory management. The offline mixer runs on the main thread and keeps the speakers silent. Inspect `invocation.json`, `unity.log` and the `device` report in `summary.json`. Compare the quality preference with `high` from the active rig and `aa` from its tactical camera. Check sensor validity, requested and observed scene scale, frame budget, combat signal and overlapping source gates during a non-silent listener pull. A quiet case leaves combat mixing open. Test missing, stale and recovered CPU, GPU, thermal and memory samples separately. For GPU occlusion, verify rejected geometry and the matching view against an omission control before crediting any gain. An enabled switch alone proves neither rejection nor speed. Require matching inputs, authoritative outcomes and seat hashes. Reject an unexplained override. Keep both settings and the offscreen scope with any reported difference.

To trace combat cues, set `CROSSING_COMBAT_CUES=1` only for a short functional `--configuration defaults` workload. Omit timing and replay. In `device.combatAudio`, require isolated source and listener bindings, `status=signal` and the authorized `cueKeys` for the viewer and generation. Check `sourcePulls` and `listenerPulls` separately. A positive `overlapPulls` counts pulls with concurrent gated combat sources and non-silent listener output. It cannot establish each voice’s contribution or physical speaker output. For a private listener on a staged workload, use a numeric seat such as `--view 0`. The `west` and `east` names are for paired matches outside `--workload`. Check `pool.retirements` for a nonempty render with no playing or gated pooled source after each occupied generation. A site gate counts separately from combat. The desk command source is outside this pool. Reject retired, unbound or muted gates. Zero `mutedPulls` leaves mute untested. A cycle cut on one seat does not prove a live viewer switch. Keep the trace private.

For a live listener check at a fixed tick, set `CROSSING_COMBAT_CUES=cuts` instead. Use `--configuration defaults --workload "$match" --view 0 --cycles 1` with a short recorded volley whose combat voices are still playing at the endpoint. Watch saves each journal first. It switches private seats and back during warmup, then mutes and restores the original listener on the recorded cycle.

Check `device.listenerControl`. Both cuts must keep the final tick and input count. Only the seat switch must change grants. Require a nonempty render with no playing, gated or bound pooled source after each change and return. The desk plays outside the pool, so the full mix can still contain sound. Require nonempty `reusedSlots`, `shutdown.stopped` equal to `"True"` and `desk < reserved < regular` in `shutdown`. The interruption check simulates only the callback’s state change. Physical device resets and speaker output remain untested. Keep the trace private.

Use native resolution as the visual control. If adaptive pressure reduces scene resolution, check the Device panel for the selected filter and fallback reason. The tactical camera requests MetalFX Temporal on eligible reduced views. Look for `Watch temporal reset` with the source and output sizes when the camera starts or resets temporal history. A request alone leaves execution unverified. Returning to full scale should restore native rendering. These checks give no credit for generated presentation frames.

Review `graphicsThreading` and `hdrPresentation` under `features` in live summaries and in `features.json` at individual replay stops. Retain the target, environment, request, actual execution and evidence for each conclusion. A batch display can be unavailable on HDR hardware. Inspect high-precision scene targets and SDR exports separately. Panel presentation requires its own authorized display session. Exercise `Tools/test_feature_evidence.py`, `Tools/test_watch_graphics.py` and `Tools/test_watch.py` with the [project checks](../README.md#project-checks).

### Ordinary live matches

The remaining options apply to ordinary live matches. Staged workloads supply their own duration, roster and recording contract.

Recording is enabled by default. It adds work to the simulation and verification runs between cycles. Use `--no-record` to reproduce the older timing workload without recordings. Compare like settings.

The defaults select seed 68231, wide map, start pair 0, west FarShore, standard rules, free placement and both bots under fog. To repeat public geography use its `--seed`, combined `--starts`, `--west` and optional `--compact`. The views are `all` for the overview and `west` or `east` for an individual command camera. Fresh games draw private deposits independently. Each live comparison reuses one private opening across its cycles.

For a [worker comparison](../Diagnostics/README.md#investigate-a-case), keep the worker’s absolute `CROSSING_RECORD_DIR` and specify `--same-opening "$cases/fast"` with explicit `--seed` and `--starts`. Match the faction, map options and ticks. The player checks the private origin and initial state before play. Run `compare.py --rendered` on the two outputs for the independent packet comparison. Keep fresh menu and desk checks independent of this option.

Use `--lobby` to roll the coastal survey as **Watch AI vs AI** does. Without it the runner generates the original diagnostic board. Select `--speed` from 1.0 to 8.0 in tenths. The default is 1×. Set `--warmup-ticks` to shorten only cycle zero. Otherwise it uses `--ticks`. Each window requires at least 60 ticks. From the verified workspace root, use fresh output paths under the private evidence directory.

```sh
Crossing/Tools/host.sh
benchmark/run-comparison.sh --watch --lobby --speed 8 --warmup-ticks 120 --cycles 1 --ticks 300 --timeout 400 --verify-live-issues --output "$evidence/live-controls"
```

The preceding check exercises the controls during development. Count warmup plus all live cycles, including each staged workload’s actual duration. Above 12,600 ticks, run only for an explicitly commissioned official release. Use the launcher from the unmodified sealed release copy. Preserve reviewed Editor import writes. An offline replay check can still inspect existing evidence. Follow the current commission for joined functional qualification before tuning or raising population. For the paired command below, first create the commissioned lobby worker case in [Diagnostics](../Diagnostics/README.md#investigate-a-case) and keep its recording root.

```sh
benchmark/run-comparison.sh --watch --purpose official --lobby --seed 68231 --starts 0 --same-opening "$cases/lobby" --speed 8 --warmup-ticks 300 --cycles 1 --ticks 27000 --timeout 1200 --output "$evidence/live-8x"
```

For individual and crew March orders, substitute `--verify-field-orders` for `--verify-live-issues` in the short control with a fresh output directory. It includes the live controls. In `summary.json`, check `fieldOrders.single` and `fieldOrders.group`. Match the press, HUD preview and server receipt by sequence and unit. Use `firstSequence` to tie the first moving pose to its accepted order. Confirm that the pose belongs to the submitted camera and the current report. Orders from one gesture share a pointer delay. Send times, acceptance ticks and receipt times must each stay in sequence. Ties are valid. A socket receipt can precede the HUD preview. If the final crew receipt arrives after the poll that observes motion, its acknowledgment must wait for a later layout after readback.

The short functional control uses the matching native helper. Before recording the cycles, it tests the live issue controls and opens a historical view while the match advances. Check `history` in `summary.json` for the held tick, one-tick rewind, later live tick and return to seat zero. These are synthetic offscreen interactions. Keep the issue bundles private.

The commissioned long timing case covers 15 game minutes at 30 ticks per game second. At 8× the target is 240 simulation ticks per wall second. To investigate a late slowdown on Apple silicon, compare the same device and settings from 10:00 to 15:00 on the game clock (windows 11–15). Compare `cycles[].windows` in `summary.json` against the same game minutes and check `achievedX`, `pollsPerSecond`, `pollIntervalMs` and `ticksPerPoll` together. The first window begins after eight transition polls and the last may be partial. Compare recording digests before interpreting timing. Compare seat packet digests only within the same wire format.

Live Watch advances the match on one worker. The desk can render the last completed view while the worker runs. The worker finishes each tick. Once it has spent one simulation interval on a batch, it hands off the completed steps. The desk charges only those steps and carries unused time credit into the next batch. A slow tick can exceed that interval. Publication timing can vary between runs. Compare the recording, final state and every authorized view at the same tick and input count.

In each window, compare `pollsPerSecond` with `publicationsPerSecond` and `publicationIntervalMs`. A publication brings a new simulation tick to the desk and can include several steps. A lower publication rate is normal at 1× with 30 ticks per second. A poll crossing a minute boundary counts toward the minute in which the poll began, including the gap since the preceding publication. A missing interval means no complete pair was observed.

In `frames.csv`, `stepMs` measures polling and scheduling on the main thread. `reportMs` covers applying the view to the desk. On a new publication, `workerStepMs` covers simulation and `workerReportMs` covers creating the views. `publishMs` spans scheduling through collection by the desk, including both worker phases. Worker time can overlap main-thread work. `workerQueueMs` covers the delay before the worker starts and `readyToPollMs` covers the delay from completion to collection. These five worker columns are zero on repeated ticks. `reportAgeMs` measures time since the report was ready through camera submission, including repeated views. The synchronous opening uses −1 until a worker result exists. The panel may present the image later. Use the matching player and analyzer together.

For each new publication, `producerStepBytes` and `producerReportBytes` cover the producer thread, including inline preparation. The corresponding `nestedStepBytes` and `nestedReportBytes` cover preparation bodies on other managed threads. They exclude unrelated scheduling work. A repeated report or unavailable counter records −1. Each window’s `allocations` entry gives valid counts. Totals require complete coverage. Unity 6000.7.1f1 on IL2CPP lacks this per-thread counter. Use the managed checks for attributed bytes and the player for memory and collection trends.

The short functional control requires the matching local ARM64 server built by `Crossing/Tools/host.sh`. It checks the actual controls at the requested speed before warm-up in a fresh profile. It checks the selected rate after closing each panel and requires a measured speed sample for Full map. Keep it out of timing comparisons. It requires recording and saves three issues (Full, AI A, AI B) and one AI B test under `live-issues/RidgeIssues`. Match the verified cursor lines in `unity.log` to the folders. After the capture checks, a separate solo game saves and reloads under `live-issues/RidgeMatches`. The test rejects a missing server and checks the rescue drill’s first checkpoint and pause acknowledgement over standard input and output. The player sends the save ID to the local server through a private pipe, then plays the resumed game over loopback. A virtual mouse selects a worker and orders a move. The test discards clicks lost to focus changes and clicks on another surface. It delays a press, moves the pointer before release and checks the original destination against the accepted command, visible motion and the server’s second save. The player replays that save. Inspect `input` in `summary.json` and keep both saves private. The runner requires owner-only directories and files. This checks software input through offscreen rendering. Physical input and display latency require separate testing. [Import a seat capture and run the test](../Tests/SCENARIOS.md#investigate-a-captured-position) separately. Full can save a private issue only. For a saved replay use the [sequence check](#compare-player-settings).

In recorded ordinary runs, `ordinary.csv` binds each cycle to its recording, final state, applied input count, controller decisions, Full view and each private report. Watch checks these and measures population on the verification replay after the timed loop. Read `ordinary[].population` in `summary.json`. Compare the requested seed to `rolledSeed` because coastal survey generation can advance to a playable layout. Identical cycle lengths must produce the same endpoint. Staged runs use `workload.csv` instead.

The fixed examples use a 1440 × 900 Metal texture with audio disabled. Check the actual texture size for `--resolution` and the offline mixer receipt for `--configuration defaults`. The runner leaves the match, waits 30 lobby frames and reopens in one process. In `summary.json`, `cycles` and `memory` exclude warm-up. The `seats` and optional `recordings` lists retain cycle zero, as does the raw `memory.csv` file. The ceiling defaults to 600 seconds, adjustable via `--timeout`. Measure short windows first. Frame samples are buffered for the cycle and written outside its timing window. An early winner invalidates the requested window. The tool checks actual camera completions.

Check `device.workload.timing` for the controller’s sample counts. Inspect `cycles[].native.gpuMs.evidence` for the steady polls in each timing cycle. Repeated and older stamps cannot add coverage. Watch checks `gpuEvidence` against the source clocks in `frames.csv` and the CPU timer frequency in `player.txt`. It reports GPU timing only when consistent readings cover at least 90% of steady polls. A positive first submission timestamp before frame start contradicts the sample. A missing completion stamp or timer frequency can leave a positive reading unbounded. Keep `unboundedReadings` separate. A consistent bound alone cannot establish whole-frame GPU cost.

To trace an offscreen Watch frame, set `CROSSING_GPU_TAGS=1` on a separate live launch through the isolated comparison launcher. Keep tagging off for ordinary timings. Preserve `gpu-info.json`, `metal.csv`, `frame-gpu.csv` and `frames.csv` together.

* Check `queueFrames.status` in `summary.json`. A verified interval starts on Unity’s Metal queue before Watch update and ends after the frame’s camera requests. It includes GPU queue gaps, synchronization and diagnostic overhead. It cannot establish GPU busy time, independent queues or panel presentation. Missing counters leave the interval inconclusive. Reordered, stale or incomplete frames invalidate the trace.
* On a cold start, reflection probes can render before the first gameplay camera. Check `probeBegins` and `probeEnds` in `gpu-info.json`. They must balance. These callbacks count separately from gameplay camera pairs. Older traces without either counter cannot establish probe coverage.
* In `frame-gpu.csv` each pair of GPU samples belongs to one poll. Check the camera order (1 primary, 2 reflection), callback completion, clock calibration and witness. The closing row also records the latest available ProfilerRecorder SetPass call count, frame GC allocation and total used memory in bytes. A value of −1 means unavailable. These counters have no guaranteed source frame.
* In a separately authorized Instruments trace, filter signposts to subsystem `com.crossing.watch`, category `Metal`. Match `Watch edge to callback` by ticket. These CPU intervals include callback delay. Zero emitted edges does not establish missing hardware support.
* `taggedBuffers.observedUnionMs` merges overlapping completed camera-buffer intervals including warm-up. Check split pairs and cross-poll sharing. Only the dedicated [Metal stage timestamps](https://developer.apple.com/documentation/metal/sampling-gpu-data-into-counter-sample-buffers) and [queue ordering](https://developer.apple.com/documentation/metal/about-synchronization-events) establish the frame interval. [Paired clock samples](https://developer.apple.com/documentation/metal/converting-gpu-timestamps-into-cpu-time) convert device ticks to host time.

To check timing sensitivity, add `CROSSING_GPU_TAGS=1 CROSSING_GPU_CONTROL=triplet` to one fixed live launch using the isolated comparison launcher. Use a single cycle at 1× with at least 60 warm-up ticks and 90 measured ticks. Require `taggedBuffers.sensitivity.status` to be `verified` for the controlled command buffers and CPU work. This control omits frame probes to isolate the rotated treatments. Keep it separate from baseline timing. A missing or contradictory sample cannot establish a GPU duration.

Read `frames.csv` alongside `summary.json`. Inspect `presentWaitMs` for main-thread wait time. The raw engine timestamps `presentCalledStamp` and `completeStamp` identify the presentation call and frame completion when available. Native CPU, main thread, render thread and GPU samples are deduplicated by engine timestamp. Missing or sparse readings are unknown. Rendering counters can be unavailable in release builds. Poll frames are later than the original measured frames, so use windows rather than attributing a spike to an individual tick. Tick throughput is independent of presentation rate. No displayed FPS or player input latency is measured.

memory.csv records Unity allocated and reserved bytes, managed memory from Unity’s runtime counter and collection counts. Compare equivalent idle points over repeated runs. A persistent rise warrants a longer repeat and memory snapshot comparison. Heap reservations, warm caches and the diagnostics buffers can all affect these counters. No forced collections or automatic leak verdicts.

The first eight polls of each measured cycle are reported under `transitionCpuHitches`. This keeps expensive load and camera setup visible separately from the stable sample window. Native timings arrive late and can include the preceding lobby. Repeated spikes in this window warrant a targeted Unity Profiler capture. They do not by themselves identify the cause. A missing frame breaks a measured hitch streak.

For a measured staged workload, read `cycles[].liveLoop.simulationTicksPerSecond` for the full live loop, including the first update and last frame wait. Restore and setup, verification and saving, and the one-time `workloadClock.validationSeconds` are separate. A missing clock leaves the full-loop rate unknown. `pollSpan` spans the first through last poll. The cycle’s existing `simulationTicksPerSecond` excludes the first eight polls.

Compare `pollSpan.publishedAge` with `repeatedAge` and check measured and eligible polls. A worker batch may advance several ticks. Its age belongs to the whole publication. Read `cycles[].walkers.status` before using `delta`. An `active` cycle reports measured work. A `no-contacts` cycle confirms zero eligible contacts. An `unverified` cycle has no delta. Production submission counters do not measure camera completion. The raw walker JSON and `walkerSnapshots` include warm-up and previous cycles. Keep tagged diagnostics separate from normal offscreen timings.

Use [the diagnostic comparison command](../Diagnostics/README.md#normal-speed-verification) to check seats.csv against a worker run with matching survey generation, starts, tick and rules. Pair Watch’s `--lobby` with the worker’s `--lobby 1`. Omit both for the original diagnostic board. Failed or incomplete player runs keep their raw evidence and cannot pass that comparison.

#### Check crew orders under fire

Start with a [solo recording](../Tests/SCENARIOS.md#track-test-inputs) for West with a host-controlled opponent. Match the opening survey, factions, seats and starts. The example uses standard rules without `--lobby`, Custodians West, seed 68231 and starts 0.

For a scripted approach set `"ai": []` and issue legal East orders. Restore an unpaused, unstaged save after tick 1 with the opening West crew in the same positions and headings. Verify the recording and check West’s report independently. Choose a position that permits fresh, disclosed damage near the crew at selection and again after the drag. Earlier recorded March and pause commands belong to the verified history. Only the new West player orders count toward the gesture check.

Track required game or simulator fixtures and companions for a regression. Use a separate working copy of the `.rcm` for the run; preserve the original. Retain ordinary game captures as project evidence when needed and retire unused run output. From the sealed root with the matching diagnostic player and native helper, set `pressure` to the copy’s absolute path and choose a fresh output path.

```sh
benchmark/run-comparison.sh --watch --verify-field-orders --field-pressure "$pressure" --west Custodians --seed 68231 --starts 0 --speed 8 --warmup-ticks 120 --cycles 1 --ticks 300 --timeout 400 --output "$evidence/crew-pressure"
```

Compare `fieldOrders.group` and `fieldOrders.pressure`. The two live flights must use the same camera endpoints, crew, gesture and formation. Check the click, drag and target against their submitted camera samples and ticks. The captured press must survive the next submission. The lens and HUD must match the requested dimensions even when the batch window is smaller. `clickTraces` and `visibleTraces` count fresh damage traces whose endpoints project inside the lens and clear the HUD at selection and targeting. Only `responseTraces` describes fresh fire at the first moving pose. Inspect the paired overview and home jumps at their shared paused tick separately.

The **staged** check accepts only an exact copy of `contact.rcm` from the paired [field pressure fixture](../Tests/Fixtures/Scenarios/field-pressure/inputs.json). The simulator reuses the exact private deposits and places one East depot on supported, unoccupied ground after both seats commit. West’s existing headquarters supplies the fire. The host runs combat and movement with the original crew, rules and visibility. From the sealed root with the matching diagnostic player and a private evidence directory, run

```sh
Crossing/Tools/host.sh --field-pressure-staged
(cd Crossing && Tools/scenario.sh fixture verify Tests/Fixtures/Scenarios/field-pressure)
pressure_dir="$(mktemp -d "$evidence/pressure.XXXXXXXX")"
install -m 600 Crossing/Tests/Fixtures/Scenarios/field-pressure/contact.rcm "$pressure_dir/contact.rcm"
benchmark/run-comparison.sh --watch --verify-field-orders --field-pressure "$pressure_dir/contact.rcm" --field-pressure-staged --west Custodians --seed 68231 --starts 0 --speed 8 --warmup-ticks 120 --cycles 1 --ticks 300 --timeout 400 --output "$evidence/staged-crew-pressure"
```

This run uses the separate diagnostic host for all three trials. A true `fieldOrders.pressureStaged` and empty `pressure` identify the preparation only. Apply the same live checks above to `fieldOrders.group` and `fieldOrders.stagedPressure`. Require fresh West-visible host fire and damage at both gestures, the offscreen click and drag, and the resulting group target. Old damage alone fails. Keep unstaged field pressure, the ordinary host check and unforced native graphics startup open until each passes separately. Use `fixture prepare field-pressure --output NEW_DIRECTORY` through the [scenario workflow](../Tests/SCENARIOS.md#track-test-inputs) to regenerate the files for review after a rule change.

Use `intervalsMs` for functional diagnosis. Each arm samples one virtual gesture, with a deliberate delay before draining the captured press. Preview and acknowledgment describe HUD layout. Offscreen completion includes synchronous readback, conversion and PNG encoding. The projection checks leave pixel visibility, tactical contrast, accessibility and sound open. Test typical and peak latency, sustained combat, GPU completion and physical display separately. Omit `--timing`. The ordinary live cycles still use the exclusive measurement window.

## Use a stop as a scale fixture

Use the same local recording, West replay result and camera as the [sequence example](#compare-a-sequence-of-settled-stops). In a fresh disposable copy let [scale session preparation](Scale.md#compare-fits-in-one-offscreen-player) handle overlay staging and building. Supply one isolated opening seek with a live, complete HQ or tower owned by the selected seat. A sequence may continue with complete forward steps for that same actor. Resolve each step with its own scenario replay result. Exclude inspection cases, viewpoint changes and extra seeks from the fixture.

```sh
Crossing/Tools/python.sh - "$private" <<'PY'
from pathlib import Path
import json, sys
folder = Path(sys.argv[1])
receipt = json.loads((folder / 'west.json').read_text())
shot = dict(name='hq', action='seek', cursor=receipt, actor='hq',
            camera='subject', pose=[0,2,0,38,41,0], isolate='*', guard=[0,0,40,40])
plan = dict(version=1, shots=[shot], expected=['hq','hq-absent','hq-restored'])
(folder / 'opening.json').write_text(json.dumps(plan))
PY
```

The launcher uses the existing dry run and the ordinary Watch replay. It verifies the isolated actor's submitted geometry, suppressed pixels, unrelated rectangle and restored frame before continuing with edits. Use `watch.py --replay "$match" --verify-sequence "$private/preview/watch"` with the project Python launcher to recheck a completed capture without Unity. On failure inspect `failure.json` and `progress.jsonl` in the affected preflight or Watch output. No command is sent to a live match.
