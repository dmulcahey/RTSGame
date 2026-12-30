# Atlas evidence recorder

Run this tool through the [project launcher](../../dependencies/README.md) from the repository root. Use a private directory for each asset lineage. Keep records and source paths out of player content. The tool extends the SHA-256 manifest convention in [check_inputs.py](../../../../.agents/skills/crossing-release/scripts/check_inputs.py) with per-check input selection and a linked JSON-lines history. It consumes evidence from existing tools such as the [Blender comparison](../../KitTransfer/Blender/Atlas.md) and [planned group verifier](../../../../.agents/skills/crossing-playtest/scripts/check_groups.py). It never builds, profiles, edits models, interprets images or grants permission to promote.

## Intake

Use `init` only for a new or missing lineage. For an existing asset reopen its own record. For a configured case or scoped history go to [incremental records](#incremental-records). Use the same owned case root with `--cases "$branch"` or `ATLAS_CASES` for the whole operation. The plain examples below describe contracts without `commands.json`, `dependencies.json` or any prior scoped revision.

```sh
tool=Crossing/Tools/Atlas/evidence/atlas_evidence.py
Crossing/Tools/python.sh --atlas "$tool" init "$DIR" "$ASSET" "$REVISION"
# Complete contract.json before starting work.
Crossing/Tools/python.sh --atlas "$tool" snapshot "$DIR"
Crossing/Tools/python.sh --atlas "$tool" plan "$DIR"
Crossing/Tools/python.sh --atlas "$tool" start "$DIR" author blockout-1
Crossing/Tools/python.sh --atlas "$tool" stop "$DIR" blockout-1
```

The generated templates are deliberately incomplete. Follow the [production contract](../../../../.agents/skills/crossing-atlas-mesh/references/production-contract.md), [correction process](../../../../.agents/skills/crossing-atlas-mesh/references/correction.md) and [verification sequence](../../../../.agents/skills/crossing-atlas-mesh/references/verification.md). Fill in the text fields, four classes of features and both distance readings. Explain any inapplicable feature. Use unique text labels for protected properties. Additional JSON fields are allowed for quantities, grouped relationships and links to the source of truth. Freeze contract snapshots alongside each revision. Reference files, inputs and evidence must exist, have content and remain readable. Paths may be absolute or relative to the private directory.

List separate files per category in `inputs`. Bind geometry, transforms, rig, materials, textures, shaders, lighting, camera, environment, simulation, rendering and tool versions. Use small authoritative manifests or stable exports for inputs that cannot be hashed directly. Verify their freshness against the actual files or state before reuse. Use `"N/A: reason"` only when an entire category is inapplicable. Geometry, camera, rendering and tool always require files. For an initial study, name the actual baseline geometry and settings. Keep later outputs separate from inputs until the next revision.

Declare the dependency map under `checks` before testing. Replace the starter checks with the actual stage, component and shared-consumer checks. Include native transfer, gameplay and cost. For example, a material control sensitive to reflections needs environment and rendering dependencies in addition to the shader, texture, material, pose, geometry, light and camera inputs. Include all affected files, import settings, pose and observation state. Subdivide input data into separate asset lineages where appropriate. A missing dependency can allow false reuse. Review the map independently.

- `snapshot` prints category fingerprints. Reference files, contract terms and tool versions including the CLI itself apply to every check. Input lists are hashed by path and bytes. Shared name changes or file relocation can require a rerun.
- `plan` returns 1 while review is open, 2 for invalid or missing inputs and 0 only when all declared checks plus `complete_review` and `unity` have current pass records. A fresh plan with missing results is expected. Preserve unfinished states. The `changed` list is relative to the last event. The `states`, `run` and `reuse` results compare the latest actual evidence per check, including retained artifact bytes. Each reserved check depends on all inputs, revision and test definitions.
- Check reuse after each edit, before a render and again before promotion. Later component decisions invalidate a previous final review. Never clear a hold by deleting a requirement, changing a name, silently replacing an input manifest or overwriting old controls. Keep regressions declared for the full lineage.

## Record decisions and corrections

Write each event as a JSON object in a separate private file. Record via `Crossing/Tools/python.sh --atlas "$tool" record "$DIR" "$EVENT"`. The command returns a receipt on successful append, even for a hold. A receipt verifies storage. Use `plan` for current status.

```json
{
  "kind": "check",
  "check": "component",
  "status": "hold",
  "reviewer": "second-reader",
  "evidence": ["r1/plate.png", "r1/section.json"],
  "note": "The projected bearing is taller than the reviewed seam."
}
```

Use `pass`, `hold` or `unverified`. Include all views, controls, native logs and independent written decisions needed to substantiate the particular claim. Name the real reviewer. An independent reviewer must record `complete_review`, final `unity` review and defect resolution. The name comparison is a guard against mistakes. The project owner still verifies reviewer independence, actual images and supporting evidence. Every recorded check, including failure, requires a file. For a missing capture, attach the diagnostic report and use `unverified`.

Link routine changes to their existing receipts. For a new substantive rejection use `defect-template.json` once, with `kind` of `defect`, unique `id`, G0 through G6 stage and lowercase classification from the correction process. Both recorders fill omitted `asset` and `revision` from the contract, `status` with `hold` and `protected_properties` with all registered protections. Explicit values are validated. For asynchronous work keep the explicit identity and bind the expected content revision in `record_event` before submission. Reuse an existing defect ID for its follow-up attempts. Identify protected properties at risk, affected input keys and named regressions excluding the automatic final check. Include original reference and measurement where available. For earlier failures, preserve provenance with `origin_revision` and attach archived evidence. Current hashes describe only the inputs supplied at recording time.

For an attempt against a recorded defect, save a prediction with the same defect ID. Check eligibility with `Crossing/Tools/python.sh --atlas "$tool" propose "$DIR" "$ATTEMPT"`. This reads the proposal without appending. Then complete the proposal with measured `actual`, `improved` and `evidence` and record it. Two consecutive misses with the same hypothesis, method and test block another identical approach. Keep meaningful differences explicit.

```json
{
  "kind":"attempt", "id":"bearing-1",
  "hypothesis":"The lip exposes the rotating boot.",
  "method":"Adjust the radial section below the swept envelope.",
  "test":"Compare local sections with the frozen camera.",
  "change":"Raise only the fixed return.",
  "prediction":"The exposed dark band narrows.",
  "falsifier":"The mismatch persists in neutral clay.",
  "actual":"The band narrowed but the muzzle crosses the lip.",
  "improved":false, "evidence":["r2/sweep.log","r2/section.json"]
}
```

Each attempt reopens its declared regressions. Record fresh results before independent resolution. Protect rejected proof files referenced by the history or a verifier alongside their original reports. Close with a `resolution` object containing the same `id`, `status`, `reviewer`, `note` and `evidence`. A changed resolution file reopens the defect. Record the independent in-game judgment with `{"kind":"check","check":"complete_review","status":"hold","reviewer":"reader","evidence":["review.md"],"note":"Describe the finding"}` using actual evidence, reviewer and verdict. Record the first decision before repairs, including holds or unverified results. Repeat after correction. Submit final `unity` as a check only after all other results pass and defects close. Its evidence must include independent whole-asset Unity acceptance against the published reference.

## History and efficiency

```sh
Crossing/Tools/python.sh --atlas "$tool" summary "$DIR"
Crossing/Tools/python.sh --atlas "$tool" report "$DIR" "$OTHER_DIR"
Crossing/Tools/python.sh --atlas -m unittest discover -s Crossing/Tools/Atlas/evidence -v
```

Every append records UTC, asset, revision, event, fingerprint set, prior reusable tests, result evidence hashes and preceding receipt. Keep the latest receipt independently to detect trailing deletion. The chain detects interior edits, without authenticating a user. Use one writer at a time. If interrupted, verify the last complete entry and the archived receipt before retiring a stale private `.recording` marker. Keep failed inputs and evidence at distinct paths. Preserve files linked from the history, reports or verifiers. Apply [project output retention](../../../../AGENTS.md#project-output-retention) to redundant copies only after checks and final use. Record observed reuse in the event note because eligibility alone cannot establish that a test was skipped.

Use unique interval IDs with `start` and `stop` for `author`, `render`, `import`, `compile`, `wait`, `review` and `build`. For known intervals measured by other tools use a time event such as `{"kind":"time","category":"render","seconds":7.21,"note":"unchanged rerun from saved elapsed.txt","duplicate":true}`. Flag redundant renders explicitly. Record a shared build once per involved asset with the same `build_id` on each time event, including failed builds. Mark defects reopening accepted features with `"reopened":true`. Keep deliberate control repeats separate. Record first clay, first player view and first independent review as named checks or notes.

The reporting window starts with the first recorded event. For a new time study start the author timer at intake. Reuse captured tool timings without entering a second interval. Logs imported after the fact cannot establish original elapsed acceptance time. `seconds_to_first_acceptance` is historical, while `accepted_seconds` is empty for a current hold. `report` combines distinct assets, first `complete_review` pass rate over reviewed cases (missing reviews excluded, later sign-off never overwrites the first judgment) and deduplicated build count per currently accepted asset if build coverage exists. Corrections by component, opened integration defects, reopened defects, duplicate time and open timers remain visible per case. Track omitted measurements as unknown. Do not sum overlapping intervals or infer displayed frame rate. Only compare matched conditions and comparable complexity, separating the established and revised cohorts.

## Incremental records

Use [revisions.py](revisions.py) through the Atlas command or import it alongside the recorder. Keep one private folder per asset. `sync(folder, write=False)` plans without writes. `sync(folder)` appends the current contract, content revision, dependency membership, file hashes, changed paths, open defects and reusable checks to the linked history only when the manifest changes. The human revision label stays separate from the content hash. Call it at intake, before changing a source and after producing a revision. An unsaved earlier state cannot be recovered. Store actual sources in version control or immutable snapshots.

A private `dependencies.json` optionally narrows or adds a check. Supply every consumed input and verifier. In this example the three files are relative to the private folder.

```json
{
  "resources": {
    "body.lod0": ["exports/body0.bin"],
    "body.lod2": ["exports/body2.bin"],
    "section.tool": ["tools/measure.py"]
  },
  "checks": {
    "component": ["body.lod0", "section.tool", "transforms", "camera"],
    "component.far": ["body.lod2", "section.tool", "transforms", "camera"]
  }
}
```

An override replaces the named dependency list. References and shared contract terms always apply. Include the master and extraction code in generation checks. Regenerate affected outputs before reusing checks on their bytes. The example assumes the measurements read only those exported streams. If an operation reads the master, include it directly. Keep a separate per-component file for independently evaluated sections, sockets and material bindings when those change independently. Unmodified legacy checks retain their broad tool dependency. Narrowing a dependency requires new evidence once. Component-only reuse never approves the full assembly.

The matching `commands.json` check adds its own recipe and the content of its file-valued `config`, `stage`, `camera`, `previous`, `effects`, `materials`, `regions`, `assembly`, `spec`, `trace` and `geometry` fields. Follow the [stage dependency rules](../README.md#declare-and-operate-a-branch). List nested Python stage dependencies in `stage_code`, adapter tools in `tools` and all other inputs in `files`. Prefer paths relative to the asset folder so recipes travel with the case. Absolute paths are supported. The stage readers verify the complete declared code set before resetting the scene or running code, then recheck each dependency when loaded. An omitted path is refused when requested through the loader. Point directories at immutable inputs only. Ordinary declared input trees are checked recursively, including additions and deletions. A `retained` recipe verifies the required capture files against its original journal event. A comparison's `previous` recipe field pins the current prior configuration, camera and any candidate image the comparison can use into the new run's signature. An assertion about an earlier verdict still requires its original proof. Keep structured analyzer output when it carries the verdict. Keep output, history and cache directories outside them.

From the repository root set `DIR` to the absolute path of the owned asset folder containing `contract.json`, such as `$branch/FS-N10`. Preview the revision without writing.

```sh
Crossing/Tools/python.sh --atlas - "${DIR:?set the owned asset folder}" <<'PY'
import sys
from pathlib import Path
from Crossing.Tools.Atlas.evidence.revisions import sync, record_result, record_event

folder = Path(sys.argv[1]).resolve(strict=True)
print(sync(folder, write=False)["revision"])
PY
```

Inside a component check, use the same imports and folder. Pin the revision before running the check. Record a pass only after verifying its actual output.

```python
plan = sync(folder)
# After a successful execution on this revision, retain the real output.
updated = record_result(folder, "component", "pass", ["runs/a/section.json"],
                        "Verified the measured section", revision=plan["revision"])
```

Use a new evidence path per attempt and always supply the planned revision at completion. The Atlas worker fingerprints required technical outputs and the journal writer checks those bytes before appending. Changed inputs reject late results. Altered or missing technical proof invalidates the check. Keep generated review pages and viewing images for their intended review. Technical reuse is independent of their availability. Name the proof actually used for independent visual acceptance in that review's event. A deliberate failure must be recorded as `hold` or `unverified`. Use `record_event(folder, event, revision=...)` for the independent written `complete_review`, defect, attempt, resolution, timing and final `unity` events described above. Always retain a separate defect record for an artistic hold. No automatic result can close a defect or sign off a reserved check. Continue using the scoped planner for scoped histories. The raw recorder routes read-only `plan`, `summary` and `snapshot` to the scoped planner when it detects recipes, dependencies or a prior scoped revision. It refuses raw writes and proposals on that history. Use revision-bound `record_event` for human actions and measured `time` events. Keep the original independent `complete_review` verdict and final `unity` sign-off.

A recipe's `requires` entries must identify other named recipes. Their signatures propagate through the prerequisite chain. Missing prerequisite evidence blocks dependent reuse until restored or verified again. Player actions require an explicit `player` executable. Include the rest of the deployed data and assemblies in `files`, for example the complete Unity app's `Contents` directory.
