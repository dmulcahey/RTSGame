# Shared production sequence and verification

Use one private history per asset lineage. Start with the [asset contract](production-contract.md) and [tool index](../../../../Crossing/Tools/Atlas/README.md). Keep the known-good player, held candidate and approved reference distinct.

Apply [the decorative figure exclusion](production-contract.md#decorative-people) to every pass. Check that no display figures survive in exported assemblies, LODs or the actual player. Inspect the scale of each working part relative to the complete model at field and close distances.

## Choose tools for the affected work

For a routine correction recheck retained proof and affected dependencies first. Preserve earlier stage decisions with verified inputs. An existing fit change needs the affected joints, operational views and restoration. A finish change needs the affected bindings, lighting and consumers. A texture change needs its bake or import, affected surfaces and restoration. Reopen earlier stages only for evidence of a defect or affected inputs. Known methods need no repeat qualification. Use the full sequence for new assets and keep final independent acceptance intact.

- **P0** Use the [component and assembly comparator](../../../../Crossing/Tools/KitTransfer/Blender/Atlas.md), [evaluated geometry preflight](../../../../Crossing/Tools/KitTransfer/Blender/Preflight.md), [mechanical preflight](mechanical-validation.md) and [Unity resource inspector](../../../../Crossing/Tools/Atlas/inspection/README.md) with [effect playback](../../../../Crossing/Tools/Atlas/effects/README.md) to identify defects before integration. When qualifying a new or materially changed tool, check a known fault and restoration. Record unsupported paths as unverified.
- **P1** Start [dependency verification and evidence recording](../../../../Crossing/Tools/Atlas/evidence/README.md) at intake. Use fingerprints to select reruns, preserve controls and measure the work through acceptance. Use both capabilities for applicable production work; the commission sets implementation order.

From the private project root, [discover the working assembly](../SKILL.md#find-the-working-assembly) by design ID.

```sh
Crossing/Tools/Atlas/atlas library --discover --asset CU-Cradle
```

Here `originals[primary]` identifies CU-U01. For April or Lintel follow `game_rigs`. The supported [component keys](../../../../Crossing/Tools/Scale.md#fit-inputs-and-game-authority) are `CU-Base/gun`, `FS-Base/gun`, `CU-Tower/gun`, `FS-Tower/gun` and `Lift-public/entrance`. Confirm the actual `fit` before editing.

Set `branch` to the owned case root. Find case IDs by `contract.json` and check `available` in the [case runner](../../../../Crossing/Tools/Atlas/README.md#verify-independent-checks-together) report for configured recipes. The FS-N10 and FS-N02 validation example requires both recipes and checks **retained captures only**. Use the current Blender pair and [Watch](../../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops) for changed assemblies.

```sh
A=Crossing/Tools/Atlas/atlas
"$A" validate FS-N10 FS-N02 --cases "${branch:?set an owned case directory}" --dry-run || exit 1
```

On an owned writable branch with those cases, run only changed checks. Independent checks overlap. Use separate qualified `--slot` assignments for independent engines. Avoid enclosing reservations.

```sh
"$A" validate FS-N10 FS-N02 --cases "${branch:?set an owned case directory}" --changed || exit 1
for id in FS-N10 FS-N02
do
    "$A" state "$id" --cases "$branch" || exit 1
done
```

Keep the same case directory. Read `geometry` and `geometry_holds` in the operation report and fresh state. A completed comparison can reject geometry. Missing verdicts prove nothing. Match `reviewed_revision` to `revision`. Check `status`, `visual_verdict`, `review_scope` and the independent `complete_review` and `unity` records. Treat `recorded_visual_verdict` as historical. Use `"$A" inspect ID --cases "$branch"` for dependencies and `open_defects`. For historical decisions consult the matching saved report or `review` check note. Keep completed evidence on retry.

## 8. Advance by evidence

1. Confirm the approved Atlas reference. Establish the contract and decompose the full plate into construction information.
2. Register the reference camera, verify independent landmarks, freeze it and measure defining relationships (G0).
3. Build the complete editable blockout with attachments in pose. Run stage-appropriate geometry and mechanical preflight before expensive renders.
4. Compare components and the whole asset. Obtain independent primary geometry approval (G1) before detail.
5. Refine secondary construction and verify component relationships (G2). Prove mechanical operation and contact where applicable (G3). Add fine detail (G4). Repeat relevant preflight, comparisons and independent reviews at each stage and for every production LOD. Verify the [staged level](../../../../Crossing/Tools/KitTransfer/Blender/Atlas.md#inputs) against the declared inventory before crediting a comparison.
6. Inspect production materials and effects in isolation using the actual rendering path. Check neutral coverage, restored controls and the assembled result.
7. Integrate in native Unity, reopen and verify reconstruction (G5). Obtain independent in-game Atlas review of the complete working asset (G6), including inspection, ordinary play, motion and context.
8. Check affected shared consumers, close and tactical views, natural LOD transitions and regressions. Use [the visual production cost policy](../../crossing-playtest/SKILL.md#interpret-the-result). At integration judge the visible improvement alongside representative per-instance and cumulative crowd cost. Repeat affected checks when prior coverage no longer applies.

Record **Pass** for supported advancement, **Hold** for an identified defect and **Unverified** for insufficient evidence. Document inapplicable conditions and why. Only advance on supporting evidence. On failure create a [correction assignment](correction.md), return to the earliest affected stage and preserve unaffected approved work. Neither a technical pass nor a favorable score can replace independent visual acceptance. Prior holds stay visible.

## Joint product qualification

Reserve joint product qualification for an explicitly commissioned official release. Require **50,000 fully active, individually playable units and buildings combined across the match**, actual **1× host progress at 30 Hz** and **60 unique natively rendered and presented FPS** with photorealistic fidelity and responsive control. Prove them together on Apple silicon and Metal in the same HUD-on workload. Keep [commissioned joined functional checks](../../crossing-playtest/SKILL.md#interpret-the-result), local delivery and asset decisions separate.

- Before capture agree on hardware, display refresh, presentation mode, camera path, actor mix, steady duration, cadence and hitch limits. Use [isolated measurements](../../../../Crossing/Tools/Scheduling.md#choose-the-operation). Run a sealed production player with current assets on an authorized active display. Match close and tactical views, assessed fidelity, visible and culled populations, natural LODs and effects in ordinary connected gameplay. [Staged rosters](../../../../Crossing/Tools/Scale.md#use-a-private-active-roster) and capacity counts establish no product pass.
- Verify individual commandability and sustained activity across the roster. Measure authoritative tick advance against elapsed time. Sample legal individual orders across seats through host acceptance to the same visible actors and responses. Measure input latency, simulation and network work, memory and rendering costs separately.
- Verify internal and drawable dimensions, actual quality, LOD and fallbacks. Disable dynamic resolution, upscaling and frame generation for native qualification. Bind frame IDs to observed presentation timestamps. Count unique native gameplay frames, reconstructed frames, generated frames and repeats separately. A fresh render can include interpolated poses. Neither repeats nor generated frames count toward native cadence.
- Derive deadlines from measured display timing and target cadence. Report coverage, rendered and presented rates, p95 and p99 gaps, missed slots, longest missed streak, worst hitch and verdict per mode. [Offscreen Watch](../../../../Crossing/Tools/Watch.md#ordinary-live-matches), callbacks and submission counts cannot prove display or input latency. Foreground testing requires explicit permission. Without limits, permission or adequate display evidence, report available measurements and leave qualification Unverified.

## 5.4 Select verification by dependencies

For a configured case start with [the asset command](../../../../Crossing/Tools/Atlas/README.md#run-a-production-case). Use `--cases "$branch"` consistently for the owned case root, or export `ATLAS_CASES="$branch"` before every operation there. Read `atlas state ID`, inspect `atlas verify ID --dry-run --check NAME` and check analyzer scope before writing. On that branch sync with `atlas plan ID`, then run `atlas verify ID --changed --check NAME`. Keep configured cases and scoped histories on the [incremental recorder](../../../../Crossing/Tools/Atlas/evidence/README.md#incremental-records). Bind human decisions, corrections and measured timing with `revisions.record_event(folder, event, revision=plan["revision"])`, using the planned content hash from before the operation. A late mismatch requires inspection before reuse. Prefer [offline sequence checks](../../../../Crossing/Tools/Watch.md#compare-a-sequence-of-settled-stops), replay and [warm fit edits](../../../../Crossing/Tools/Scale.md#compare-fits-in-one-offscreen-player) before another build. Use the scoped result and logged failures. Reuse requires intact evidence and matching inputs. Keep artistic decisions independent.

Use the [evidence recorder](../../../../Crossing/Tools/Atlas/evidence/README.md) from the project root. Bind actual input files or immutable exported snapshots to separate `inputs` keys. Include provenance and canonical values for runtime state. Use the applicable recorder schema, reusing already recorded inputs and automated metadata. Supply the required category lists for a full production contract; do not create a full asset evidence form for an unrelated local correction.

| Input | Fingerprint separately |
|---|---|
| geometry | Master, evaluated meshes, component identities, LODs |
| transforms | Component hierarchy, sockets, attachment transforms and pose |
| rig | Rig, animation, runtime interpolation and mechanical settings |
| materials | Shared materials, variants, bindings and instance overrides |
| textures | Texture inputs, masks, import settings and mips |
| shaders | Shader code, includes, variants and keywords |
| lighting | Lights, exposure and reflection setup |
| camera | Projection, lens, transform, crop, resolution and registration |
| environment | Map, terrain, receivers, weather and surrounding assets |
| simulation | Scenario, actor, observer, tick, event, seed and clocks |
| rendering | Pipeline, quality, platform, build and rendering configuration |
| tool | Verification tools, versions, fixtures and expected results |

Keep one record directory for successive revisions of the same asset. Keep a compact [contract snapshot per revision](../../../../Crossing/Tools/Atlas/evidence/README.md#incremental-records) for lineage verification. Protect linked inputs and evidence. Apply [project retention](../../../../AGENTS.md#project-output-retention) to redundant copies after final use. Changes to shared contract terms, references or tools invalidate all dependent results. Keep detailed versioned inputs separate from stable contract terms so a local edit can trigger a local check.

Map each named test in `checks` to all its direct and indirect inputs, including verifier changes. Attach reference identity and acceptance criteria to the relevant inputs. Run the plan before editing, after changes and before claiming reuse. Reuse evidence only while its scope, dependencies, outputs and assumptions remain valid. A missing input, altered checker or new conflicting observation blocks reuse for that result. Verify a related change invalidates its dependent checks and an unrelated change preserves the others. Record why each retained result remains valid.

| Change | First verification | Additional verification |
|---|---|---|
| Local geometry | Component and section comparison | Assembly, affected materials and clearance |
| Pivot | Mechanical sweep | Affected poses and attachments |
| Texture | Material region | Shared consumers and mips |
| Roughness | Lighting sweep | Final composition |
| Shader | Affected material inspection | Representative consumers and rendering cost |
| LOD geometry | Changed level | Both neighboring transitions in motion |
| Metadata | Contract and transfer | Visual verification if appearance can change |
| Effect lifetime | Lifecycle | Occupancy and overlap |
| Camera | Registration | Invalidate and repeat dependent visual comparisons and image measurements |

Take the union for combined changes. Include affected protected properties and downstream consumers. Freeze inputs through the test and record evidence against that exact revision. Always require the final complete-asset Unity review before promotion.

**Plain contracts only.** The following sequence is for a history without recipes or scoped dependencies. For a configured case stay on the branch and revision-bound route above.

```sh
tool=Crossing/Tools/Atlas/evidence/atlas_evidence.py
(
    plan_rc=0
    Crossing/Tools/python.sh --atlas "$tool" plan "$DIR" || plan_rc=$?
    [ "$plan_rc" -le 1 ] || exit "$plan_rc"
    Crossing/Tools/python.sh --atlas "$tool" record "$DIR" "$EVENT" || exit "$?"
    Crossing/Tools/python.sh --atlas "$tool" summary "$DIR"
)
```

Plan exit 1 means work remains open. Stop on exit 2 or any unexpected failure. Check the returned `status` even when the command succeeds. A summary can report a hold with exit 0. Use one event file per result following the recorder schema. A `check` event includes `check`, `status` (`pass`, `hold` or `unverified`), `reviewer`, `note` and `evidence` files. Record the independent G6 art verdict as `complete_review` including any hold. Submit the reserved `unity` sign-off last with independent reviewer evidence once all checks including cost and regressions pass and all defects are resolved. An open plan is expected during work. Resolve it with observed evidence. Keep missing coverage explicit.

## 5.5 Keep production history

Record automatically where practical. Retain asset, revision, parent revision, input changes, resolved and introduced defects, protected properties affected, previous evidence reused, new evidence generated, measured costs, independent reviewer and verdict. Record rejected attempts and failed controls as well as passes.

Reuse measured command intervals. For scoped cases add a revision-bound `time` event only if the measurement is missing and needed. For plain contracts only, use `start "$DIR" CATEGORY ID` and `stop "$DIR" ID` with the same CLI for active authoring, rendering, import, compilation, waiting, independent review and builds. Use unique interval IDs and the recorder categories `author`, `render`, `import`, `compile`, `wait`, `review` and `build`. Keep observed timestamps for first useful clay, first player view, first technical pass and independent acceptance. Report elapsed time from intake to acceptance including queues. Do not sum overlapping intervals as wall time. Keep unobserved time unknown. A held result has elapsed time to date and no acceptance time.

For an efficiency study, derive the following metrics from the history with counts, denominators and coverage. Routine edits only need the related receipts.

| Metric | Counting rule |
|---|---|
| First-pass acceptance | Use the reserved `complete_review` check for each independent complete in-game verdict. Record the first before corrections, including Hold or Unverified. Divide first-review passes by all assets receiving that review. Report missing reviews separately. A later final `unity` sign-off cannot replace the initial verdict. |
| Corrections per component | Count actual correction attempts by component, including failures |
| Defects found after integration | Count distinct defects first observed after native integration |
| Reopened accepted features | Count previously passed features reopened, with reason and regression outcome |
| Duplicate render time | Track repeated unchanged valid renders and their duration. Separate intentional repeats for controls or reproducibility. |
| Unity builds per accepted asset | Count distinct builds, including failed attempts, and report shared builds once in aggregate. Give accepted denominator and outstanding holds. |
| Time to independent acceptance | Elapsed per accepted asset, with active work, render, import, compile, queue and review times separately |

## Compare a proposed method

When a workflow change warrants a [trial](reuse.md), compare equivalent private tasks through independent acceptance. Change instructions on the same tool route first. Compare tools under identical guidance separately. Match source, model and effort, scope, budget, references, fixtures, cameras, workload and acceptance. Counterbalance order and document cache state. Trace actual skill selection, commands, failures, rework, lost diagnostics, rebuilds, queue and elapsed time, team usage when available and verified Unity results. Use compact summaries with retrievable evidence. Keep failures and full logs private.

Choose controls for the risk. Pair a clean join with broken mapping, a registered replacement with an unregistered design or seed, or an intact Walker with a changed packed stream. For process selection include an unadmitted or look-alike target without touching it, interrupted save recovery and unchanged batches. Check a camera-only change invalidates dependent views. Use independent blinded comparisons for disputed looks. Repeat a different asset class before generalizing tool benefits. Maintain privacy, ownership, quality and verified runtime acceptance. Never infer savings from a desk review.

## 9. Prove changes in three phases

Use these controls when a new production technique is being explicitly qualified. Adapt the cases to current production work. No pilot asset, held-out test, blind review or timing comparison is required for an ordinary correction. For another recurring method see [reuse](reuse.md).

1. **Challenge known defects.** Where relevant, use the documented CU-N14, FS-N12 and CU-W01 defects as negative controls against the current method. Measure troublesome relationships directly from evaluated geometry, demonstrate isolated shader inspection, challenge with known failures, confirm protected unrelated features remain unchanged and show selective revalidation. Require independent Unity acceptance for each.
2. **Prove generalization.** Select previously untested Atlas assets covering articulated machinery, complex architecture, a curved vehicle or vessel and meaningful layered particles. Record eligibility and the selection before work. Give a fresh modeler only the installed skills, project resources and tools, without private development guidance. Have an independent reviewer judge the complete results against the original Atlas. Record gaps and rerun affected checks after fixes.
3. **Measure efficiency.** Compare established and revised workflows on matched complexity, starting resources, hardware, cache conditions and acceptance criteria. Use isolated sequential runs, identical workload and independent acceptance. Report observed changes in active authoring, repeated corrections, redundant renders, reimports, builds and time to acceptance. Include wait and review costs. Missing baselines or unaccepted cases cannot establish savings. Repeat to test reproducibility. Retain demonstrated gains, simplify or retire overhead without improved outcomes and feed the evidence into the next skill revision.

Use native counters and the project benchmark isolation procedure. Distinguish CPU, GPU, presentation and elapsed time. Keep unavailable measurements unknown. Keep private evidence out of public releases.
