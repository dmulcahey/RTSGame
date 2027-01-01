# Preparation discovery

The compiler facts index is the authority for source, symbols, callers, finite
argument domains, world boundaries and typed live-outs. It is not a test result.
The operation catalogue defines the supported semantic fixture operations;
`generate_semantic_adapters.py` emits and checks the matching typed capture/replay
implementation. There is no separate lexical conversion inventory.

## Use from a checkout

Use the [declared scenario toolchain](../dependencies/README.md#resolve-one-operation) in an owned disposable checkout. Run from its repository root and keep discovery output in private scratch.

```sh
root="$(pwd)"
out="$(mktemp -d)"
project_python=./Crossing/Tools/python.sh
scenario_sdk="$("$project_python" Crossing/Tools/toolchain.py scenario --path dotnet)"
run_discovery() {
  "$project_python" -B benchmark/isolation.py --resource managed --project "$root" --wait 600 --timeout 180 -- \
    env DOTNET_CLI_HOME="$out/dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false "$@"
}
run_discovery "$scenario_sdk" build Crossing/Tools/PreparationDiscovery/Discovery.csproj \
  -c Release --nologo --disable-build-servers --source "$out" --artifacts-path "$out/artifacts" --output "$out/compiler"
run_discovery "$scenario_sdk" "$out/compiler/Discovery.dll" "$root" > "$out/facts.json"
"$project_python" Crossing/Tools/generate_semantic_adapters.py "$root" Crossing/Tools/preparation_operations.json --check
"$project_python" Crossing/Tools/generate_preparation_markers.py "$root" "$out/facts.json" "$out/early"
"$project_python" Crossing/Tools/generate_preparation_markers.py "$root" "$out/facts.json" "$out/early" --check
git apply --check "$out/early/source.patch"
```

The manifest generator emits a **reviewable patch**, a typed registration list,
a case-selection manifest, and an explicit report of unresolved selectors.
It never writes the gameplay source. Prefer `--mode early`, the first
ordinary paired Ready or known factory-return boundary, for conversion. Use
`--mode observation` for later checkpoints when debugging a running phase.
`--site ID` restricts selection to an exact compiler site; `--exclude-case KEY`
avoids repeating previously retained original evidence. Omissions and unknown
parameterized bindings remain unqualified. Aggregate observation may be routed
through a directly registered leaf without claiming the aggregate or any
individual predicate passed.

Review the generated source changes, then follow the
[saved preparation workflow](../../Tests/SCENARIOS.md#choose-and-maintain-a-saved-preparation).
Rebuild typed operations when production signatures change. Verify the original
and restored histories and assertions before retiring the setup. The generic
`convert_preparation.py PLAN.json` previews reviewed exact compiler source
transformations; its inherited helper module is the same conversion path for
caller-owned worlds. Neither script grants independent fixture qualification.

## Independent partitions

For a frozen aggregate with a pure finite loop of independent fresh-world
calls, the partition emitter resolves the actual compiler call domain and
checks the complete ordered original predicate membership. For example, a
dry-run of the currently registered FieldDecisions aggregate is:

```sh
"$project_python" Crossing/Tools/generate_preparation_partitions.py "$root" "$out/facts.json" "$out/partition" \
  --owner case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus DuelChecks.FieldDecisions
"$project_python" Crossing/Tools/generate_preparation_partitions.py "$root" "$out/facts.json" "$out/partition" \
  --owner case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus DuelChecks.FieldDecisions --check
git apply --check "$out/partition/source.patch"
```

The emitter preserves the original aggregate method. It binds independent
leaves to canonical frozen identities, refuses shared caller state, unknown
aliases, incomplete or reordered original groups, and refuses to transfer an
existing aggregate fixture without independent qualification. Generated
dispatcher invocation bodies are checked against the immutable original
predicate dimensions in ordinary checkout validation. A static partition
still does not prove original/isolated gameplay equivalence.

## Compiler index validation

The visitor uses one syntax index and cached semantic model per tree; it
reuses invocation, declaration, argument, local and member facts and computes
dataflow only at candidate boundaries. It does not build a parallel simulation
or infer unknown delegate targets.

A single matched sequential trial on 412 identical source trees compared the
previous repeated-walk compiler to the consolidated index. The full manifest
was byte-identical (73 prefix candidates, 102 helpers, 1,628 methods, 124 loop
domains, 6,214 graph nodes, 47,545 edges, 416 diagnostic markers, 115 early
frontiers), with zero compiler errors. Elapsed time was 57.20 vs 46.40 seconds
(18.9% lower); user CPU time was 80.12 vs 67.07 seconds (16.3% lower).
This is a measurement of that source snapshot, not a guarantee for other
projects or workloads. The measured manifest SHA-256 was
`395b1d86e675e92d21684b8f613be24404a6b23d25fd540a1f427d41e1d4c2e3`.
For a new matched trial, build the previous and current compiler separately
against the same SDK. Run both against the same immutable source checkout:

```sh
/usr/bin/time -p "$scenario_sdk" "$previous_dll" "$source_checkout" > "$out/previous.json"
/usr/bin/time -p "$scenario_sdk" "$current_dll" "$source_checkout" > "$out/current.json"
cmp "$out/previous.json" "$out/current.json"
```

The previous executable is a benchmark input, not a second supported
discovery path. Do not add it to normal daily tooling.

Keep facts and generated previews in owned disposable output, not in Git.
Only qualified reusable fixture inputs and intentional tool/source changes
belong in the checkout.
