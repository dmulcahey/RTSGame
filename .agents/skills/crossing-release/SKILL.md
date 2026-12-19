---
name: crossing-release
description: Assemble or verify a Revision 1 Mac game release, including branch intake, exact source and installed payloads, recovery and retirement. Use for release work and consolidation of The Crossing.
---

# Release The Crossing

Separate the player, the instrumented test copy, and private evidence. Keep one integration owner and one exclusive build slot.

## Intake

1. Inventory the actual repository, current branch, worktrees, ignored and untracked handoffs, upstream tips, dirty files and stashes. Distinguish project branches from unrelated work. Ask owners to stop writing at explicit digests. Compare overlapping paths individually. A copied branch can contain integrated work with a different history. Check the tree and preserve the source history before retiring it.
2. Read the build instructions in the root README and `Crossing/Tools`. Check `ProjectSettings/ProjectVersion.txt` under Crossing. Reuse the isolated wrapper and signed-build operator record from the latest verified release where available. Reserve one slot for heavy operations. Use `benchmark/run-comparison.sh` for any measurement, with the project's isolation checks before and after. Keep the main checkout, personal saves, desktop and active applications untouched during trials.
3. For changed art use `$crossing-atlas-mesh` before export and again in the actual player. Stage only reviewed deltas. Verify in a fresh editor session. Keep generated project caches, tool state, private scripts and editor-only overlays outside shipping inputs.
4. Freeze a commit and manifest. Run targeted controls in a disposable instrumented copy. Retain the pre-injection digest and every overlay separately. Build the normal uninstrumented player in an isolated checkout. Check the actual packaged helper and player path. A test executable alone cannot prove the delivery. A difference in production inputs requires a new comparison or a documented, reviewed equivalence.

Resolve [the pinned tools for each operation](../../../Crossing/Tools/dependencies/README.md#resolve-one-operation) before importing. Use the project uv environments. Rebuild the isolated tool directory from the verified pins if resolution changes. Keep the installed game and saves separate. Diagnostic players, session overlays and the warm fit cache never belong in a candidate. Retain the rejected contaminated package, rebuild from the clean revision and repeat the helper, signature and offline reader checks. Rehearse recovery only in temporary directories. Retire the rehearsal copies after verification.

## Verify a disposable build

Operate from the root of the checkout containing these tools. Keep source, stage, and QA evidence separate. Use canonical, owner-only temporary directories created with `mktemp -d` and physical paths from `pwd -P`. No command below needs an installed application, an existing profile, an interactive browser or a publication target.

Set `revision` to the full frozen commit, `inputs` to the independently collected plain or gzip JSON map of Crossing and benchmark paths to SHA-256, and `copy` to a matching clean workspace created by `Crossing/Tools/workspace.py`. Check the sealed files **before** Unity import or overlays. Without `--copy`, the original manifest command checks Git objects only. A different commit or edited file must fail. A historical manifest with a different root set requires its original scope.

```sh
py=./Crossing/Tools/python.sh
rel=.agents/skills/crossing-release/scripts
"$py" "$rel/check_inputs.py" "$inputs" --commit "$revision" --copy "$copy"
"$py" "$rel/test_release.py" -v
"$py" -OO "$rel/test_release.py" -v
```

Use the [qualified tools](../../../Crossing/Tools/dependencies/README.md) in the disposable build. Set `CROSSING_VERIFY_PACKAGE=1` for `Crossing/Tools/build.sh` to compare Stage with the signed scratch directory before that directory is removed. To repeat the comparison with a separately prepared fixture, use the following check. `peer` is the physical parent of the scratch app. The command verifies strict ad hoc signatures, release settings, native identities, managed content, directory entries, modes and digests. It independently signs copies of the built host and pointer plugin and reports the packaged helper digest. Preserve the JSON with the build receipt. The failure controls below affect new replicas only.

```sh
"$py" "$rel/release.py" signed "$copy" "$peer"
"$py" -O "$rel/test_release.py" --signed "$copy" "$peer"
```

On failure, retain both digest reports and use the original read-only signature commands inside the isolated build. Remove the disposable copies at the end of review.

```sh
app="$copy/Crossing/Builds/Stage/The Crossing.app"
codesign --verify --deep --strict "$app"
codesign -dv --verbose=4 "$app"
```

Use the helper digest from the signed comparison and the separately recorded SHA-256 of the trusted Release Checks.dll from this build. Run its existing ROLE_HOST, RECORDED_PAIR, SAVE_HOST and RIDGE_FOCUS suites on a byte-identical copy of the signed helper with isolated homes. The native slot is exclusive. Save the reported evidence directory privately. `export` below points to its `export` subfolder from CROSSING_RULE_REFERENCE. This test exercises the packaged helper. The normal offscreen player smoke test remains separate.

```sh
"$py" "$rel/release.py" helper "$copy" --helper-sha256 "$helperDigest" --checks-sha256 "$checksDigest"
```

Generate the companion files from that game export and the same checkout’s player instructions. Set `guide` to a private copy containing only review.html, settings.html, catalogue.tsv and rules.txt. Use the exact displayed commit label. The reader uses the local Node, Playwright and Chromium resolved by `Crossing/Tools/toolchain.py browser`. Keep the dependency locks together. A missing browser fails before playback. Both pages and local links run offline in a clean temporary context with external requests blocked. Keep logs and any traces private.

```sh
"$py" "$rel/check_guide.py" "$guide" --export "$export" --commit "$label"
"$py" -O "$rel/test_release.py" --browser "$guide" "$export" "$label"
```

## Verify recovery

Use `history` against a **receipt directory** only. Pass `--staged` for the earlier staged pair or replace `--commit "$previous"` with `--build "$buildName"` for named pre-commit records. The verifier checks the saved manifest and available signature evidence. Recorded paths never select a target. Historical evidence does not attest to any current installation.

To rehearse, prepare two different disposable payload trees and their independently captured plain or gzip digest maps. Use only approved replicas and preserve private evidence on failure. The command copies both trees into new owned slots, rejects an active owner or altered payload, exchanges the slots atomically, injects an interruption and verifies restoration of the prior files and directory identity. It never updates an original. For a real interrupted delivery, stop promotion, preserve both versions, audit their identities and recover the approved prior version under the agreed release scope.

```sh
"$py" "$rel/release.py" history "$records" --commit "$previous"
"$py" "$rel/release.py" rehearse "$oldCopy" "$newCopy" "$oldManifest" "$newManifest"
```

Revert a failed tool change to the previous verified commands, pins and operator record together. Preserve the failure output. Discard only owned isolated workspaces after retaining verification evidence.

## Promotion and retirement

* Commit only authorized content. Verify the actual remote head via `git ls-remote` and match the source manifest again. If the remote diverged, compare the changes and preserve both sides. Stop promotion on a mismatch.
* With explicit cleanup scope, recheck every candidate's identity, ancestry, unique files and active processes immediately before retirement. Verify recovery copies. Retire only the enumerated superseded items, preferably reversibly. Preserve originals, saves, unrelated branches and retained evidence. Recheck the surviving build and repository after cleanup. Use the last verified receipt to restore a previous release if integrity fails.
