# Preparation discovery

The compiler facts index is the authority for source, symbols, callers, finite
argument domains, world boundaries and typed live-outs. It is not a test result.
The operation catalogue defines the supported semantic fixture operations;
`generate_semantic_adapters.py` emits and checks the matching typed capture/replay
implementation. There is no separate lexical conversion inventory.

## Use from a checkout

With the same .NET SDK used by the Checks project, from the repository root:

```sh
root="$(pwd)"
out="$(mktemp -d)"
dotnet build Crossing/Tools/PreparationDiscovery/Discovery.csproj -c Release --nologo
dotnet Crossing/Tools/PreparationDiscovery/bin/Release/net11.0/Discovery.dll "$root" > "$out/facts.json"
python3 Crossing/Tools/generate_semantic_adapters.py "$root" Crossing/Tools/preparation_operations.json --check
python3 Crossing/Tools/generate_preparation_markers.py "$root" "$out/facts.json" "$out/early"
python3 Crossing/Tools/generate_preparation_markers.py "$root" "$out/facts.json" "$out/early" --check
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

After authorizing the generated source changes, use the ordinary scenario
runner's marker-observation and capture/restore qualification commands (see
`Crossing/Tools/scenario.sh` help). The original assertions must execute; a
marker is not a converted test. Regenerate an ordinary scenario from the
actual supported preparation journal and verify the original and restored
complete histories before retiring the authoring prefix. The generic
`convert_preparation.py PLAN.json` previews reviewed exact compiler source
transformations; its inherited helper module is the same conversion path for
caller-owned worlds. Neither script grants independent fixture qualification.

## Independent partitions

For a frozen aggregate with a pure finite loop of independent fresh-world
calls, the partition emitter resolves the actual compiler call domain and
checks the complete ordered original predicate membership. For example, a
dry-run of the currently registered FieldDecisions aggregate is:

```sh
python3 Crossing/Tools/generate_preparation_partitions.py "$root" "$out/facts.json" "$out/partition" \
  --owner case:public/RIDGE_SCENARIOS/DuelChecks.RidgeFocus DuelChecks.FieldDecisions
python3 Crossing/Tools/generate_preparation_partitions.py "$root" "$out/facts.json" "$out/partition" \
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
/usr/bin/time -p dotnet "$previous_dll" "$source_checkout" > "$out/previous.json"
/usr/bin/time -p dotnet "$current_dll" "$source_checkout" > "$out/current.json"
cmp "$out/previous.json" "$out/current.json"
```

The previous executable is a benchmark input, not a second supported
discovery path. Do not add it to normal daily tooling.

Keep facts and generated previews in owned disposable output, not in Git.
Only qualified reusable fixture inputs and intentional tool/source changes
belong in the checkout.
