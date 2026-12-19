# Atlas authoring tools

Use the [mesh intake](../../../.agents/skills/crossing-atlas-mesh/SKILL.md) first. Keep the original approved plate, controls, working files and QA overlays private. These tools add no game mechanics and do not publish anything. Select only the relevant check, then finish with an independent review of the complete asset in the actual player.

## Standing rule for static humans

Ignore static humans in every Atlas comparison and mesh build. This includes scale figures, posed staff, idle bystanders and display riders attached to moving equipment. Keep illustrations and archived masters intact. Trace visible people and their personal props as narrow `static_humans` polygons in the registered reference. Omit them from anchors, required parts, feature and material targets, measured outlines, proportions, motion and acceptance criteria. Check the obscured construction from another view. Keep cabins, controls, railings, seating, cargo, clearances, landmarks and their checks. Gameplay passengers and future independent human units retain their own rules.

A static person in a finished asset is a defect. Inspect every LOD, shadow, reflection and baked surface. Correct fused geometry in its editable master. Never mask a defect in the candidate. The [source selector](mesh_policy.py), [inspection overlay](inspection/README.md) and game build use [retired figure identities](retired-figures.json). See the [mesh build instructions](../KitTransfer/README.md) for tagging. Re-register affected cases against the same original. Retain old evidence separately.

## Route a correction

1. [Record the contract and defect](evidence/README.md). From the project root run `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/evidence/atlas_evidence.py init DIR ASSET REVISION` in a new private directory, fill in the real owners and inputs, then use `plan DIR`. Record the last successful check as well as failures. Missing evidence is unverified. A changed input invalidates dependent results.
2. [Build and compare](../KitTransfer/Blender/Atlas.md) using the editable master and complete linked assembly. Annotate visible regions, camera confidence and physical units. [Preflight](../KitTransfer/Blender/Preflight.md) runs before rendering. Use an explicit stage and rules. Investigate every exception. A diagnostic render of a held mesh is evidence for repair only. Use the same camera, references, level and pixel coordinates for `--previous`. Preserve both component and full-assembly reports.
3. For moving parts, use [the Heavy example](../KitTransfer/Blender/Heavy.md) for the independent kinematics, actual transformed geometry, clearance and deliberate control. Each different rig needs its own verified motion mapping. Compare with the runtime transform before relying on an offline checker. Use [paired edge measurements](../KitTransfer/Blender/Market.md) for architectural openings.
4. [Stage material inspection](inspection/README.md) and [effect playback](effects/README.md) only on the disposable, assembled QA copy. Retain its clean source and binary. Bind the presets by absolute path. Reuse one diagnostic build for all supported input changes. Source or shader code changes require compilation. Validate the controls and compare only the relevant [material regions](regions/README.md). Use the normal game camera and genuine event path as well as the isolated cases.
5. Use the [transfer process](../KitTransfer/README.md) and a clean reopen to check the identity and content of generated assets. Review a player without inspection overrides. Check performance with native counters under the project isolation wrapper. Keep displayed frame rate, simulation time and capture throughput separate. Log outcomes, timings and independent verdicts against immutable evidence. A number never approves a visual result.

## Operating boundaries

Use the project benchmark wrapper and [independent disposable projects](../Scheduling.md). Use offscreen rendering only. Apply inspection overlays after the standard private proof fixture. Preserve the exact input hash and fail on a stale patch. No inspection scripts, probes or substituted materials belong in a shipping build. For the skills' shared source of truth see [production](../../../.agents/skills/crossing-atlas-mesh/references/production-contract.md), [correction](../../../.agents/skills/crossing-atlas-mesh/references/correction.md) and [verification](../../../.agents/skills/crossing-atlas-mesh/references/verification.md).

## Run a production case

The [command](atlas) resolves ID under `ATLAS_CASES` or the private increments directory. Use `--cases DIR` to choose a separate history. Keep the working directory private. Set `ATLAS_SLOT` to the name of an existing disposable slot. The selected player must be a disposable app under /private/tmp.

The runner uses `benchmark/run-comparison.sh` or an absolute `ATLAS_WRAPPER` pointing to its isolated copy. Use `--mesh SLOT run COMMAND ...` for functional Blender jobs, `--mesh SLOT run --resource player COMMAND ...` for functional player jobs and `--mesh SLOT measure COMMAND ...` for exclusive timing. Each runs in `SLOT/Crossing` beside the wrapper's `benchmark` directory. Use a direct directory with letters, digits, underscores or hyphens. Symlinks, missing slots, unsupported modes and unknown wrapper flags fail before any legacy benchmark. Both modes check for other engines. Measurement also checks CPU availability before and after the command. Use absolute input paths.

The [tool resolver](../toolchain.py) finds Blender and the Atlas host Python. See [discovery and overrides](../KitTransfer/Blender/Atlas.md#inputs). Test the wrapper with `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/test_route.py` on an idle Mac. It uses temporary slots, the real lease and an npm tripwire. Use `Crossing/Tools/python.sh --atlas Crossing/Tools/Atlas/test_cli.py` for the offline command and receipt checks.

```sh
A=Crossing/Tools/Atlas/atlas
"$A" state CU-N01
"$A" plan CU-N01
"$A" compare CU-N01 --dry-run
"$A" verify CU-N01 --changed --check component
"$A" preview FS-N10 --effects
"$A" library bearing
"$A" usage --usage-map "$MAP" > "$PRIVATE/stage-usage.json"
```

Use [the journal](evidence/README.md) to register a contract, scopes and reviewed defects. In commands.json set source and checks keyed by scoped name. Resolve paths from that case. A compare or preflight needs config, stage and lod. Compare can bind camera and previous. For [motion](motion/README.md) bind spec for bounds or geometry and trace for Heavy bounds and motion. Use trace for frames. [Inspection](inspection/README.md) recipes use player, files including the entire app Contents, groups and assembly, optional controls, materials with regions or effects. Use playback for [events](effects/README.md). Bind each implementation and transitive inputs via tools and files including all external resources read by the stage. For [regions](regions/README.md) bind config and optional harness trace. Check declarations against actual consumers. An undeclared file cannot invalidate a result. Use trusted local scripts only.

Assign requires for prerequisites and cost for ordering. Use inspect for all inputs, review for verdicts, state for the compact current snapshot, plan to record the revision, verify for all adapters and --check for a subset. Add --force for a paid control, --full for commands and changed paths. A failed operation stops the chain. A completed diagnostic comparison can still show geometry Hold. Only preflight can gate a dependent export on a clean geometry result. Measurements cannot resolve an artistic hold. Finish with the complete player and an independent decision. Use [the component index](library/README.md) only within each entry's review limits.

For stage accounting supply --usage-map with a private mapping of worker scopes, interval, session root, and independent review dates to attach [counter totals](evidence/usage.py) to the timed JSON outcome. Never commit session records. Use nonoverlapping windows. The state.json cache is regenerable. Private focus.json can carry owner, objective, confirmed features, review path, issues and next_action. It never changes a verdict.
