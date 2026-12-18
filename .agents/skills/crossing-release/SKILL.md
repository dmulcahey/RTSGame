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

## Verify

Run from the clean repository root. Use the candidate's independently captured input manifest and its recorded commit.

```sh
python3 -B .agents/skills/crossing-release/scripts/check_inputs.py "$inputs" --commit "$revision"
git status --porcelain
codesign --verify --deep --strict "$app"
codesign -dv --verbose=4 "$app"
```

The checker compares each committed file under `Crossing/` and `benchmark/` to a plain or gzip JSON map of path to SHA-256. It checks neither the working tree nor the installed binaries. A useful failure control is the same manifest against a known different revision. For example, the combined Revision 1 manifest at `a27e522` must fail against `2026e04` for the changed player guide alone. Historical manifests with different root sets require a scoped verifier.

* Compare installed paths, bytes, identity, native binaries, links and release settings with the signed receipt. Verify the companion guide and exported rules. Keep a short recovery path to the previous build until the replacement is confirmed. Record what was and was not exercised, including any ad hoc signature or display limitations.
* Commit only authorized content. Verify the actual remote head via `git ls-remote` and match the source manifest again. If the remote diverged, compare the changes and preserve both sides. Stop promotion on a mismatch.
* With explicit cleanup scope, recheck every candidate's identity, ancestry, unique files and active processes immediately before retirement. Verify recovery copies. Retire only the enumerated superseded items, preferably reversibly. Preserve originals, saves, unrelated branches and retained evidence. Recheck the surviving build and repository after cleanup. Use the last verified receipt to restore a previous release if integrity fails.
