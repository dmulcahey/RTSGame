# Atlas authoring tools

Use the [mesh intake](../../../.agents/skills/crossing-atlas-mesh/SKILL.md) first. Keep the original approved plate, controls, working files and QA overlays private. These tools add no game mechanics and do not publish anything. Select only the relevant check, then finish with an independent review of the complete asset in the actual player.

## Standing rule for static humans

Ignore static humans in every Atlas comparison and mesh build. This includes scale figures, posed staff, idle bystanders and display riders attached to moving equipment. Keep illustrations and archived masters intact. Trace visible people and their personal props as narrow `static_humans` polygons in the registered reference. Omit them from anchors, required parts, feature and material targets, measured outlines, proportions, motion and acceptance criteria. Check the obscured construction from another view. Keep cabins, controls, railings, seating, cargo, clearances, landmarks and their checks. Gameplay passengers and future independent human units retain their own rules.

A static person in a finished asset is a defect. Inspect every LOD, shadow, reflection and baked surface. Correct fused geometry in its editable master. Never mask a defect in the candidate. The [source selector](mesh_policy.py), [inspection overlay](inspection/README.md) and game build use [retired figure identities](retired-figures.json). See the [mesh build instructions](../KitTransfer/README.md) for tagging. Re-register affected cases against the same original. Retain old evidence separately.

## Route a correction

Keep one [private history](evidence/README.md) per lineage. Use [design discovery](library/README.md#find-a-design-assembly-or-native-kit) to locate the best editable work. For an existing edit start at the earliest affected stage and follow only its dependencies and protected consumers. Reuse current evidence. Apply the full setup for a new asset. Keep independent in-game acceptance.

1. Reopen the existing contract and receipts. Only for a new or missing lineage [initialize a contract](evidence/README.md#intake) and fill in the real owners and inputs. On configured cases use [one owned branch](#run-a-production-case) throughout and bind decisions to the planned [content revision](evidence/README.md#incremental-records). Retain prior holds and verify changed dependencies. The remaining steps apply according to the change.
2. For geometry edits [build and compare](../KitTransfer/Blender/Atlas.md) using the editable master and complete linked assembly. Annotate visible regions, camera confidence and physical units. [Preflight](../KitTransfer/Blender/Preflight.md) runs before rendering. Use an explicit stage and rules. Investigate every exception. A diagnostic render of a held mesh is evidence for repair only. Use the same camera, references, level and pixel coordinates for `--previous`. Preserve both component and full-assembly reports.
3. For moving parts, use [the Heavy example](../KitTransfer/Blender/Heavy.md) for the independent kinematics, actual transformed geometry, clearance and deliberate control. Each different rig needs its own verified motion mapping. Compare with the runtime transform before relying on an offline checker. Use [paired edge measurements](../KitTransfer/Blender/Market.md) for architectural openings.
4. [Stage material inspection](inspection/README.md) and [effect playback](effects/README.md) only on the disposable, assembled QA copy. Retain its clean source and binary. Bind the presets by absolute path. Reuse one diagnostic build for all supported input changes. Source or shader code changes require compilation. Validate the controls and compare only the relevant [material regions](regions/README.md). Use the normal game camera and genuine event path as well as the isolated cases.
5. For changed native outputs use the [transfer process](../KitTransfer/README.md) and a clean reopen to check the identity and content of generated assets. Review a player without inspection overrides. Check performance with native counters under the project isolation wrapper. Keep displayed frame rate, simulation time and capture throughput separate. Log outcomes, timings and independent verdicts against immutable evidence. A number never approves a visual result.

## Operating boundaries

Use the project benchmark wrapper and [independent disposable projects](../Scheduling.md). Use offscreen rendering only. Apply inspection overlays after the standard private proof fixture. Preserve the exact input hash and fail on a stale patch. No inspection scripts, probes or substituted materials belong in a shipping build. For the skills' shared source of truth see [production](../../../.agents/skills/crossing-atlas-mesh/references/production-contract.md), [correction](../../../.agents/skills/crossing-atlas-mesh/references/correction.md) and [verification](../../../.agents/skills/crossing-atlas-mesh/references/verification.md).

## Run a production case

Start at the private repository root with the [qualified project environment](../dependencies/README.md#python). A sealed code export lacks the source art, component index, case definitions and retained evidence. [Find the assembly](library/README.md#find-a-design-assembly-or-native-kit) by design ID first. The second query looks up its [historical Heavy example](library/README.md#find-stale-work-without-approving-it).

```sh
A=Crossing/Tools/Atlas/atlas
"$A" library --discover --asset CU-Heavy
"$A" library --discover --asset CU-N14
```

Only the seven cases listed below have configured recipes here. Neither an empty result nor a new design creates a case. For these separate read-only examples set `branch` to your owned case root containing the Dock (CU-N01) and Patrol (FS-N10).

```sh
"$A" state CU-N01 --cases "${branch:?set an owned root}" || exit 1
"$A" plan CU-N01 --cases "${branch:?set an owned root}" --dry-run || exit 1
"$A" compare CU-N01 --cases "${branch:?set an owned root}" --dry-run || exit 1
"$A" validate FS-N10 --cases "${branch:?set an owned root}" --dry-run || exit 1
```

With the current private definitions, expect the dock on hold with separate preflight and component checks. The Patrol lists two archived checks. A dry run selects dependencies and reusable evidence. It does not load the stage, test a binary or grant a pass. Check the original, static figure exclusions, camera, editable owner and current assembly before using a view as evidence.

The [command](atlas) uses `--cases DIR`, then `ATLAS_CASES`, then `design/review/atlas-pilots/complete/increments/current`. Keep the same explicit root from preview through validation and state checks, with one writer per case. Preserve the parent journals and `procedures` as historical records. If the current branches are missing, use the private reconstruction instructions. For a separate read-only check with just the earlier private procedures, run the following.

```sh
P=design/review/atlas-pilots/complete/increments/procedures
"$A" state CU-N14 --cases "$P" || exit 1
"$A" compare CU-W01 --cases "$P" --dry-run || exit 1
```

| Subject | Current selectors | Evidence limit |
|---|---|---|
| CU-N01, CU-N11, FS-N02 | `compare ID --dry-run` selects preflight and component | These checks read exported Unity meshes. Export Blender edits first, then establish a matched baseline for comparisons. |
| CU-N14, FS-N12 | `validate ID --dry-run` selects frames, motion and bounds. `compare` selects the authoring stage. | Both Heavy entries use one paired recording. Count it once. |
| CU-W01 | `verify CU-W01 --check atlas --dry-run` selects an archived region. `compare` uses the historical `market.py` geometry. | For new work check both [CourtArcade and CourtArcadeGlass](../KitTransfer/Blender/Market.md) in the current assembly. The archived commands cannot verify either master. |
| FS-N02, FS-N10 | `validate ID --dry-run` selects archived driver checks. | These prove the original capture can be checked again. Use [Watch](../Watch.md#compare-a-sequence-of-settled-stops) for current gameplay. |

To recheck just one adapter on a **writable diagnostic branch**, preview its selection first. This example appends only diagnostic receipts, leaves the original run untouched and needs no player. For multiple cases use the batch below instead.

```sh
"$A" validate FS-N10 --cases "${branch:?set an owned root}" --check archived_lifecycle --dry-run || exit 1
"$A" validate FS-N10 --cases "${branch:?set an owned root}" --check archived_lifecycle --changed || exit 1
"$A" state FS-N10 --cases "${branch:?set an owned root}" || exit 1
```

Expect `run` on the first check, then `reuse` for identical intact proof and inputs. The scope stays `retained capture only`. Investigate the first failed log before expanding the workload. Correct a missing input at its source. Preserve the prior journal, captures and any rejected attempt. A technical success can leave the overall case on hold.

Check `geometry` and `geometry_holds` in the report or a fresh `state`. A comparison can complete successfully while rejecting the geometry. Both fields include verdicts from the operation and still reusable comparisons or preflights. An absent verdict means no applicable finding. Comparison results list `review_outputs` for the reviewer and flag unavailable files in `missing_review_outputs`. Missing review pages and viewing images leave technical reuse intact. Restore or regenerate the views needed for human review and bind the evidence actually used in the independent review record. Consult `review` for historical decisions. Check `visual_verdict` and `review_scope` before relying on an artistic decision.

### Verify independent checks together

Use one or more IDs with `compare`, `preflight`, `validate`, `preview` or `verify`. Set `branch` to a writable diagnostic case root before preview. These two cases select three historical checks across two assets.

```sh
"$A" validate FS-N10 FS-N02 --cases "${branch:?set an owned root}" --dry-run || exit 1
"$A" validate FS-N10 FS-N02 --cases "${branch:?set an owned root}" --changed || exit 1
```

The [scheduler](../Scheduling.md) controls admission. Independent checks run concurrently by default. Add `--jobs 1` for serial reproduction or `--jobs N` to cap submissions. A single case keeps its usual report. For multiple cases read `assets` in argument order and each `results` list in plan order. A repeated `--check NAME` selection applies to every case. Each case must support the selection.

Use immutable inputs and distinct writable branches. Only the submitting process writes each journal. Each analyzer gets a fresh run folder. The worker hashes the technical proof at completion and the writer verifies the same bytes before appending a result. Keep linked operations in the same case with explicit `requires` edges. As soon as a check passes and the journal validates its proof, its dependents can start alongside unfinished independent checks. Keep transfer, restoration and independent review in their existing order. Never batch two cases when one needs the other's new results.

Blender and player recipes default to the shared `ATLAS_SLOT` and take turns there. To use two existing [isolated slots](#declare-and-operate-a-branch), assign each case with `--slot ID=SLOT`. For example, with qualified `heavy-a/Crossing` and `market-b/Crossing` beside the wrapper's `benchmark` directory, preview the assignment on your writable branch.

```sh
"$A" preflight CU-N14 CU-W01 --cases "${branch:?set an owned root}" --slot CU-N14=heavy-a --slot CU-W01=market-b --dry-run || exit 1
```

Omit `--dry-run` after verifying each setup. Explicit slots must exist even during this preview. Jobs using the same project or the same player executable still take turns. Each new player has private preferences and temporary storage. Keep a prepared session and all dependent views together. Offline checks and reuse need no engine slot.

Each command has a one-hour limit. Set `--timeout SECONDS` to a positive value up to 86400 for a different limit. Analyzers start their clock after admission. The Blender or player wrapper includes its own queue wait. A timeout stops the owned command group, records Hold and preserves the partial log.

After a failure, let submitted checks finish. Inspect `unstarted`, the held check and its logs. Correct the cause and repeat with `--changed`. After interruption the same command revalidates recorded proof and runs outstanding checks. A partial run folder alone cannot authorize reuse. Use `--force` with `--jobs 1` only when intentionally repeating completed work.

## Declare and operate a branch

Use [the journal](evidence/README.md) to register a new private contract, scopes and reviewed defects. In `commands.json` set `source` and `checks` keyed by scoped name. Resolve paths from that case. Declare every direct and transitive input. List adapter tools in `tools` and other resources in `files`. For a `compare` or `preflight` check, list each nested Python dependency in `stage_code`. Prefer case-relative paths for portability. Absolute paths are supported. If `stage.py` and `ledge.py` sit together in the case directory, use `"stage_code": ["ledge.py"]` and call `atlas_stage.load_stage_code(Path(__file__).with_name("ledge.py"))` from the stage function. The runner verifies all declared code before resetting the scene or executing a stage. Load dependencies before changing the scene in the callback. The loader rechecks each dependency on use and refuses undeclared paths. Complete declarations remain required for verification. Rerun affected checks when input membership or content changes. Reuse intact receipts only within their verified scope. Keep disposable player paths in job-local recipes only. Preserve source, overlay, build and capture receipts outside scratch.

* For preflight and compare set `config`, `stage` and `lod`. Compare can bind `camera` and `previous`. For [motion](motion/README.md) bind `spec` for bounds, or `geometry` and `trace` for Heavy bounds and motion. Use `trace` for frames and `config` with optional harness trace for [regions](regions/README.md).
* [Inspection](inspection/README.md) and [playback](effects/README.md) use `player`, the whole app Contents under `files`, and `groups`. Include `assembly` with optional `controls`, `materials` with `regions`, or `effects` as appropriate. List **every** selected group once, including supplemental controls, comma-separated without spaces. The private SpectatorProof driver selects by membership and runs in driver order. Each entry needs its own matching pass and the driver must finish with a positive frame count. Image controls are separate assertions.
* For offline analysis set `type` to `retained`, replace `player` with the original `capture` directory under that asset's `runs` and bind `event` to its successful journal row hash. Supply the same group inventory and analyzer inputs. The reader checks the original journal and verifies the specific capture inputs the group and analyzer consume. Missing, changed or unbound inputs invalidate the claim. Unrelated logs can be absent. Preserve existing historical evidence until migration and recovery are verified.

Use `requires` for prerequisites and `cost` for ordering. Use `inspect` for inputs, `review` for verdicts, `state` for the compact snapshot and `plan` without a dry run to record a revision. Select `--check NAME` to limit execution. Unfiltered `verify` can launch engines. Use `--force` for an intentional repeat and `--full` for commands and changed paths. A failed operation stops the chain. A diagnostic comparison can still show geometry Hold. Require a clean preflight before export and finish with independent player review.

Set `ATLAS_SLOT` only for engine work. The runner uses `benchmark/run-comparison.sh` or an absolute `ATLAS_WRAPPER` pointing to an isolated copy. Use `--mesh SLOT run COMMAND ...` for functional Blender jobs, `--mesh SLOT run --resource player COMMAND ...` for offscreen players and `--mesh SLOT measure COMMAND ...` for exclusive timing. [Scheduling](../Scheduling.md) controls admission. Each slot needs its own direct `SLOT/Crossing` directory beside the wrapper's `benchmark` directory, isolated cache and output. Use letters, digits, underscores or hyphens, no symlinks. Use absolute input paths and disposable players under `/private/tmp`. Qualify one changed setup through capture, visibility, restoration and evidence reading before expanding it.

The [tool resolver](../toolchain.py) finds Blender and Atlas Python. See [discovery and overrides](../KitTransfer/Blender/Atlas.md#inputs). Run `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/test_cli.py` for offline commands and receipts. The separate `test_route.py` uses actual scheduler admissions with temporary projects and an npm tripwire.

For [wave checkpoints](../../../AGENTS.md#wave-checkpoints), use the private outcome receipt and the dates of the request, first usable result and independent verification. Include retries and waits. The `state.json` cache is regenerable.

The private `focus.json` brief points to a review. Its `recorded_visual_verdict` in fresh state is historical. A positive `visual_verdict` requires the brief's `reviewed_revision` to match the current content revision, intact independent `complete_review` proof and no open defect or geometry hold. If the brief names a `review` file, use the exact path from that proof. Check `review_scope` for the actual views and `status` for the whole case. A scoped review can pass while final Unity approval is pending.
