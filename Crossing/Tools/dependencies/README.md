# Development tools on Apple silicon

Run these commands from the repository root. Tool discovery works offline and checks the dependencies for one operation. A managed scenario needs the project Python environment and a stable .NET SDK matching the test project's target. It can run before importing Unity.

## Python

Install the exact Apple silicon Homebrew release of `python@3.15` (3.15.3) and, for benchmarks, `python@3.12` (3.12.16). Verify the Cellar installations under `/opt/homebrew`. Obtain [uv](https://github.com/astral-sh/uv/releases) 0.14.0 for macOS arm64 and verify its published checksum. Put the executable in `$HOME/Library/Developer/Crossing/Tools/bin/uv` or specify its absolute path in `UV_BIN`. An absolute `CROSSING_TOOLS` selects a different private tools directory.

```sh
./Crossing/Tools/python.sh --setup
./Crossing/Tools/python.sh --path
./Crossing/Tools/python.sh -c 'import numpy, PIL, codespell_lib'
./Crossing/Tools/python.sh --benchmark --setup
./Crossing/Tools/python.sh --benchmark -c 'import numpy, PIL, embreex.rtcore_scene'
```

Each setup creates a relocatable uv environment, syncs only hash-locked wheels and verifies imports before moving it into place. The project uses `$CROSSING_TOOLS/python` with [requirements.txt](requirements.txt). The benchmark uses the checkout's `benchmark/.venv` with [benchmark.txt](benchmark.txt). Append `--offline` to either setup command to require cached wheels. Supply a complete private wheel directory with `UV_FIND_LINKS=/absolute/path` and `--offline` to bypass cached index metadata. The cache defaults to `$CROSSING_TOOLS/uv-cache`. uv never downloads a Python interpreter here.

Setup verifies an existing environment and leaves it intact. For a damaged project environment choose a fresh private tools root and supply `UV_BIN`. For benchmark recovery test a fresh checkout first. After checking the replacement and releasing the final reader, remove the obsolete project environment and its stale caches. Leave installed tools alone. From the repository root use `Crossing/Tools/python.sh` for project Python, append `--atlas` for Atlas or `--benchmark` for the benchmark environment, and use `sys.executable` for same-environment children. Blender runs its own bundled Python. The launcher disables environment overrides and user site packages. No shell activation or profile changes are needed.

## Resolve one operation

```sh
./Crossing/Tools/python.sh Crossing/Tools/toolchain.py scenario
./Crossing/Tools/python.sh Crossing/Tools/toolchain.py host --path dotnet
./Crossing/Tools/python.sh Crossing/Tools/toolchain.py editor --path editor
./Crossing/Tools/python.sh Crossing/Tools/toolchain.py pipeline --path unity
./Crossing/Tools/python.sh Crossing/Tools/test_toolchain.py
```

Pass `--project /absolute/path/to/Crossing` to check another copy. `--path NAME` returns one executable or directory. Omit that flag for JSON. An invalid explicit executable fails the affected operation.

| Operation | Requirements and overrides |
| --- | --- |
| `scenario`, `check`, `host` | `DOTNET_BIN` and `DOTNET_ROOT` must agree. Check uses the project venv's codespell. Host also requires the matching Native AOT compiler, native tools and Homebrew static libraries for OpenSSL 3, Brotli and Zstandard. |
| `native`, `profile` | Apple clang and the macOS SDK from Xcode. Select with `DEVELOPER_DIR` and `CLANG`. Profile adds `XCTRACE_BIN`. |
| `editor`, `pipeline`, `preflight` | The ARM64 Editor for [ProjectVersion.txt](../../ProjectSettings/ProjectVersion.txt), with [manifest](../../Packages/manifest.json) and [lock](../../Packages/packages-lock.json) in sync. Set `UNITY_EDITOR` to the executable or use `$CROSSING_TOOLS/Unity/<version>/Unity.app` or the matching Hub installation. Pipeline adds Unity CLI 1.4.0 in `$CROSSING_TOOLS/bin/unity` or `UNITY_CLI`. Editor and Pipeline also require this Editor’s matching Mac Build Support (IL2CPP) module. Check the compiler, player architecture, runtime, core library and shader variants. Preflight needs imported assemblies from the same revision and package lock, optionally via `--assemblies /path/to/Library/ScriptAssemblies`. |
| `blender`, `atlas` | Blender 5.3.1 in the tools root or Applications. `ATLAS_BLENDER` takes precedence over `BLENDER_BIN`. Atlas defaults to the project environment. `ATLAS_PYTHON` must point to a qualified venv's absolute `bin/python`. |
| `browser` | Stable Node 20 or newer via `NODE_BIN`, and locked Playwright and Chromium. |
| `source`, `media`, `sign`, `uv` | Override executables with the upper-case name plus `_BIN`, such as `GIT_BIN`, `FFMPEG_BIN` or `UV_BIN`. Git defaults to `/usr/bin/git` with its macOS credential helper. The optional `git_local` executable is for local archives. Keep private tool binaries scoped to the invocation. |

## Browser setup

Use a fresh private installation directory. Copy both npm lock inputs together. Routine discovery reads the lock and installed browser version without fetching anything.

```sh
export PLAYWRIGHT_ROOT="${CROSSING_TOOLS:-$HOME/Library/Developer/Crossing/Tools}/browser"
export PLAYWRIGHT_BROWSERS_PATH="$PLAYWRIGHT_ROOT/browsers"
mkdir -p "$PLAYWRIGHT_ROOT"
cp Crossing/Tools/dependencies/package*.json "$PLAYWRIGHT_ROOT/"
(
  cd "$PLAYWRIGHT_ROOT" || exit
  npm ci --ignore-scripts --no-audit --no-fund
  ./node_modules/.bin/playwright install chromium --no-shell
)
./Crossing/Tools/python.sh Crossing/Tools/toolchain.py browser
```

Use the returned `paths.playwright` package and `paths.chromium` executable with a disposable headless context. Browser tests can run offline after setup.

## Use a disposable workspace

Routine development uses a complete durable owned checkout with its real Git identity, declared dependencies, toolchain and normal compile/test access. The following sealed export procedure is for an applicable disposable comparison or tracked-input qualification, not every edit.

Start a Bash session at the **Git root**. Use a trusted revision and an existing absolute private evidence directory in `retained`, outside the checkout and disposable workspace. The export includes tracked `Crossing`, `benchmark`, `.agents/skills`, `AGENTS.md` and `README.md` from that revision. This lets the [guide checks](../../README.md#project-checks) resolve local links using the same inventory that travels with the code. Git history, private studio references, prior imports and generated builds stay behind. Run Git comparisons and workspace management from the original checkout. Use explicit paths for authorized private fixtures.

```sh
set -eu
umask 077
revision="$(git rev-parse --verify 'HEAD^{commit}')"
scratch="$(mktemp -d /private/tmp/crossing-source.XXXXXXXX)"
copy="$scratch/project"
evidence="$(mktemp -d "${retained:?Set the private evidence parent}/workspace.XXXXXXXX")"
py="$PWD/Crossing/Tools/python.sh"
ws="$PWD/Crossing/Tools/workspace.py"
"$py" "$ws" create "$copy" --rev "$revision" --retention held > "$evidence/create.json"
owner="$("$py" -c 'import json,sys; print(json.load(open(sys.argv[1]))["owner"])' "$evidence/create.json")"
"$py" "$ws" verify "$copy" > "$evidence/verified.json"
cp "$copy/.crossing-source.json" "$evidence/source.json"
```

For an authorized working-tree edit append `--take Crossing/Tests/SCENARIOS.md` to the **create** command before the redirection. Repeat `--take` for each selected repository path, including required metadata. A missing tracked path stages a deletion. Use `--overlay PATCH.json` for ordered, digest-checked changes as described in [workspace.py](../workspace.py). Overlays precede working-tree files. Preserve those inputs and patches separately. A seal records identities and hashes, so a later checkout alone cannot reconstruct uncommitted bytes. For a clean release use only the frozen revision.

**Run and reuse.** Continue in the same shell. Run commands inside the verified copy. The example saves the plan and actual results separately, rechecks the seal and reuses the copy for a second operation. See [project checks](../../README.md#project-checks) for the scope of `--expect`.

```sh
(
  cd "$copy/Crossing"
  Tools/check.sh targeted BOARD_LIBRARY skill-shell --plan > "$evidence/plan.json"
  Tools/check.sh targeted BOARD_LIBRARY skill-shell --expect "$evidence/plan.json" --out "$evidence/run"
)
"$py" "$ws" verify "$copy" > "$evidence/reuse.json"
"$copy/Crossing/Tools/scenario.sh" list --json > "$evidence/suites.json"
```

Use one workspace per independent writer. For sealed exports, verify before the first import and again before reuse. Confirm the revision, selected inputs and relevant tool settings still fit the task. A seal excludes generated files. Check their own receipts before reuse. If a command fails, retain its evidence, inspect the first error and verify the copy before continuing. If source changed, stage a fresh copy.

**Choose retention at creation.** The CLI and Python API default to `disposable` for a single workload. Save and verify required evidence outside the copy. Once the last registered reader finishes, a disposable copy is eligible for retirement under the ownership and recovery checks. Preserve changed or uncertain copies for review. Use `--retention held` for a named later consumer such as the second command in the example above, then release the copy after its last use. For repeated work on the same clean revision, use `--clone-from` and `--clone-owner` with a verified, unmodified donor. This reuses file data on compatible volumes and keeps each copy writable in isolation. Reserve `--retention warm` for a planned build that can tolerate budget eviction. Release it after the last consumer. Keep the same private registry for all readers. Override its location with an absolute `CROSSING_WORKSPACE_HOME` outside scratch before creation. Keep builds and evidence you still need outside disposable copies.

From the Git root, `"$py" "$ws" budget "$scratch"` reports storage pressure. An absent local scratch copy stops counting only when the registry can establish that its owners are gone, its storage is reachable, the name is unused and no retirement is in progress. Uncertain cases remain charged. After a crash or an in-copy launch, run `"$py" "$ws" recover "$scratch"` outside timing windows to reconcile that parent and retire eligible copies. Investigate protected entries. Leave sealed copies without a matching lifecycle record untouched. When preserving reviewed input changes, pass `--approve-inputs` with a private JSON file mapping each affected relative path to its exact SHA-256 or null for a deletion. Keep the archive receipt. Use [workspace_archive.py](../workspace_archive.py) to verify or restore into a fresh directory.

**Retire after shutdown.** Stop only your own job. Apply [project output retention](../../../AGENTS.md#project-output-retention) to the copy and external outputs. Verify the logs, recordings, inputs, assertion reports and binaries still needed are safe outside the copy. Release temporary outputs after required checks and the last consumer. Optional `"$py" "$ws" reset "$copy" --owner "$owner"` clears **Temp, Logs, UserSettings and Recordings** under Crossing only on an intact seal. It retains the warm Library and cannot restore edited sources. Use the recorded identity for retirement from the Git root. A failed owner or lock check requires investigation. The following command is for the unchanged example above. For an attached Watch marker use [the reviewed input example](#retire-an-attached-watch-copy) instead.

```sh
"$py" "$ws" remove "$copy" --owner "$owner" > "$evidence/removed.json"
rmdir "$scratch"
test -s "$evidence/run/results.json"
```

### Retire an attached Watch copy

Keep a verified warm donor until its final consumer releases it. For a [pre-sealed Watch overlay](../Watch.md#compare-a-sequence-of-settled-stops) with the marker attached, use this **instead of** plain removal. Work from the original Git root with the copy’s own setup variables. Set `watch_review` to **this copy’s** independently reviewed [import receipt](#check-overlays-and-reuse-verified-imports), separate from any donor used to seed it. Require the saved seal digest in `source`, the saved marker digest in `staged` and only reviewed import changes in `imports` (use `{}` for none). For a prepared scale session, also record the reviewed `build` digest from the saved preparation output as `scaleBuild`. Omit this field on an ordinary Watch copy. Never generate approvals from a scan of the current tree.

```sh
set -eu
retirement="$(mktemp -d "${evidence:?}/retire.XXXXXXXX")"
"$py" -B - "$copy" "$evidence" "${watch_review:?}" "$retirement/approved.json" <<'PY'
import json, sys
from pathlib import Path
from Crossing.Tools import workspace as w
copy, saved, review, output = map(Path, sys.argv[1:])
record = json.loads(review.read_bytes(), object_pairs_hook=w.unique)
approved = w.review_watch_changes(copy, saved, record)
with output.open("x") as stream:
    json.dump(approved, stream)
PY
"$py" "$ws" remove "$copy" --owner "$owner" --approve-inputs "$retirement/approved.json" > "$retirement/removed.json"
```

Check the exit status, removed path and `archive.verified` in the removal receipt. Skip uncertain copies. A missing review, changed marker, unexpected import or active reader requires investigation. Keep the marker and seal intact.

### Check overlays and reuse verified imports

Before sharing compiler or Editor work, run `"$py" "$ws" plan "$copy" --overlay "$first" --overlay "$second"` on an intact base. Use the same ordered layers on `create` for a new directory. Each JSON object maps a repository path to `before` and `after` SHA-256 digests and a relative `file`. Use null for a missing side. Planning leaves the copy unchanged.

Inspect `ready` and each entry in `writes`. Combine `disjoint` edits and count identical `shared` writes once. Keep each `dependent` write after its `requires` layer. Return `stale`, `conflicting` or `out_of_order` writes to their owners and repeat the plan after correction. Stop on a failed command or a false `ready`. When `invalidated_checks` is `all`, reassess coverage before reusing evidence. Plan [affected checks](../../README.md#project-checks) for the combined `changed` paths and rerun them on the verified result. Keep full coverage for unknown changes.

For repeat diagnostic builds with unchanged packages and project settings, the `warm` pilot can seed **a fresh destination** before preflight writes `Builds`. Reuse an idle, verified donor on the same Editor pin only for planned work. Retire it when that work finishes. A resource leak or a rejected Edit Mode destruction in the diagnostics log disqualifies the import even if Unity exited successfully. Use the owners from the respective create receipts. The reviewed private donor receipt binds the SHA-256 of the source seal in `source`, the approved changed import hashes in `imports` and the diagnostics log hash in `log`. Use `{}` for empty imports.

For [Watch sequences](../Watch.md#compare-a-sequence-of-settled-stops), include the generated instrumentation overlay on `create`. Run `warm` and `verify` before attaching the marker to the new destination. For an instrumented donor include the digest of `AtlasInspection/staged.json` in `staged`. The seal must already cover every staged source at its current hash. A one-off source edit after sealing disqualifies the donor. Omit `staged` on an unstaged copy.

For a pointer-enabled donor, keep both the source plug-in and its packaged copy unchanged. Set `player["Contents/PlugIns/CrossingWindow.bundle"]` to their lowercase SHA-256. Before writing the receipt, save `pointer.sha` beside it with that digest, two spaces, `Crossing/Assets/Plugins/CrossingWindow.bundle` and a final newline. Keep those three files untouched after sealing.

Run this from the original Git root. Use the private, unsealed evidence directory outside both workspaces for scheduler admission. Scheduling either sealed copy registers a reader and prevents `warm` from taking the two exclusive owner locks. Leave a busy donor alone.

```sh
set -eu
"$py" -B benchmark/isolation.py --resource light --project "$evidence" --wait 1200 --timeout 420 \
  "$py" -B "$ws" warm "$copy" --owner "$owner" --from "$donor" \
  --from-owner "$donor_owner" --receipt "$receipt" > "$evidence/warm.json"
"$py" "$ws" verify "$copy" > "$evidence/post-warm.json"
```

Every transfer marks the imported Library for diagnostics only, including before Watch attachment and after a session reset. Use a separate clean workspace for Stage and signed verification.

Only verified import caches transfer. On the validated Editor revision, edits to existing shader programs and HLSL headers in one folder may transfer independent sibling shader directories. Exclude every changed shader and every direct, conditional or transitive reader of a changed header. Check included URP and Core files against the resolved import and pinned Editor, even in conditional code. Unknown includes, changed directives, shader metadata or edits spanning shader folders prevent partial transfer. In `warm.json`, `caches` lists the selected roots and `shader_bins` counts nonempty variant files copied per shader directory, including zero for an empty directory. Check the next Editor log for actual cache hits.

Rebuild the pointer with `Crossing/Tools/pointer.sh` in the destination when required. Run the scheduled Editor build there. Preserve refusals, locks, originals and receipts. Use a new clean copy on refusal. Compare with a clean build at integration and before delivery. Reuse a qualified player for [independent Watch sequences](../Watch.md#batch-independent-functional-sequences).

## Compile before an engine build

From `Crossing` in a disposable copy, choose the affected `Tools/check.sh preflight` targets after source changes. Repeat `--target` for several. The default `all` requires **both** the managed and Unity prerequisites. When `Library/ScriptAssemblies` exists, `Tools/editor.sh` already requests the Editor target before builds and pipeline sessions, adding the ordinary client for `build` and the diagnostic client for `diagnostics`. A first import supplies the references. Reuse matching receipts and avoid redundant manual checks.

| Target | Scope |
| --- | --- |
| `checks`, `diagnostics`, `server` | .NET projects using the selected SDK. Server compilation leaves native publication to `Tools/host.sh`. |
| `client`, `diagnostic-client`, `editor` | Unity source compilation without opening the Editor. Use the pinned Editor and package assemblies from a matching import. Both client targets define `ENABLE_IL2CPP`. Preflight checks the compiled assemblies for the Mac server launcher and rejects references to the unimplemented process-start and per-thread allocation APIs. |

```sh
Tools/check.sh preflight --target checks
Tools/check.sh preflight --target diagnostic-client --assemblies "$imported/Library/ScriptAssemblies"
```

Set `imported` to the absolute path of a trusted matching **Crossing** project for the second command, or omit `--assemblies` when this copy already has the correct import. Verify the Editor revision, manifest and package lock. For a new overlay outside Assets add `--source "Client=$fixture"` with an absolute C# path. Files already staged in Assets are included automatically. Keep diagnostic sources out of production builds.

The `editor` target compiles the Editor sources twice. `Editor` checks ordinary compilation. `EditorTests` adds `UNITY_INCLUDE_TESTS` and the pinned Editor’s NUnit reference, reuses the same project assemblies and writes its assembly and receipt under `<profile>/editor/tests/`. Guard any Editor driver that calls test-only types with the same condition. [Run the Editor tests](#editor-workflow) separately to check behavior.

Clear ambient `IL2CPP_ADDITIONAL_ARGS` before launching Unity. The project sets the compilation flags. For managed builds, check the evaluated SDK settings in the receipt. The production profile requires optimization, deterministic compilation and the project’s ordinary unchecked arithmetic. A changed input invalidates reuse even when the configuration name stays the same.

Managed preflight validates the project before restore, then records the effective SDK inputs after restore and checks them again after compilation. A clean server build includes the runtime options imported by Native AOT. If restore fails or the inputs change during compilation, resolve the reported error before retrying.

Reuse the same output root for the same copy. The default is `Builds/Preflight`. Inspect `Release/<target>/result.json` there, or choose `--profile Debug` and inspect the corresponding profile. The compiler checks relevant inputs and outputs and rebuilds affected targets. Preserve the first compiler error and logs on failure. Fix the source or mismatched references before queuing a build. A compile receipt covers the specified configuration. Follow it with focused behavior checks and any required Editor, player and independent verification.

The production `client` preflight checks emitted identifiers against the packaging list, including generic parameters. Resolve an exact, case-sensitive conflict in the source before starting IL2CPP. The diagnostic client can use the reserved identifiers. Both targets check unsupported API calls. A cached preflight still requires matching inputs and outputs. Keep the signed package checks.

## Editor workflow

For Editor work, start with a [verified disposable project](#use-a-disposable-workspace) for each independent import. Run `"$copy/Crossing/Tools/editor.sh" pipeline check` from the original Git root with the [pinned pipeline tools](#resolve-one-operation). Let the [launchers schedule each phase](../Scheduling.md).

Run `"$copy/Crossing/Tools/editor.sh" pipeline test ClassName.MethodName` in the owned checkout for one Null-graphics EditMode method (use a sealed copy when that qualification is the claim). For [role-specific checks](../../Tests/SCENARIOS.md#check-a-clean-checkout), use `pipeline test-role ROLE [ClassName.MethodName ...]`. Omit selectors for all ordinary methods in the role. Exact selectors include every parameter instance. Keep the scheduled Editor lease through offscreen child teardown. The scheduler checks memory and pressure at admission and records conditions on exit. Continuous game memory monitoring applies to the player. The launcher gives both NUnit XML and any performance results a unique directory under the copy’s `Logs/pipeline-test-*`. Never direct either to player files. Allow up to 1,200 seconds. Success requires a clean exit and all cases of exactly the requested method passing on the verified child, engine and project. Inspect the printed run directory on failure. Use `pipeline check` for scoped CLI discovery, compilation (up to 300 seconds), reload, console checks and shutdown. `pipeline` or `pipeline serve` retains the batch session for scoped CLI use for up to 30 minutes. Every CLI operation needs the exact absolute `--project-path` and a verified child identity. On a CLI timeout inspect the operation ID and the launcher’s printed log in `Logs/pipeline-editor-*`. Query the same operation if the owned session remains available. Never resubmit a pending write. No bridge or skill installation is required.

`editor.sh import` runs a batch import. `build` and `diagnostics` use Metal for shader selection. The launcher verifies the Mac plug-in for storage, pointer and workload support before either build. It runs `Tools/pointer.sh` if the plug-in is missing or stale. Run `Tools/pointer.sh --check` for a read-only check of its source hashes, binary and bindings. Direct Editor packaging requires this check to pass and verifies the packaged copy. Unity can update serialized settings on first import, so recheck the seal before reuse. Retire an altered copy through the owner-checked procedure above after saving evidence and shutting down.

For an upgrade, compare the new Editor and matching modules on unchanged packages, then resolve package changes in a second disposable copy. Keep the old installation and earlier source revision available. Restore the earlier manifest, lock and Editor pin together in a fresh checkout for rollback. Never open an upgraded Library with an older Editor.
