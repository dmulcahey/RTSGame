# Qualify a commissioned release

For a commissioned release, complete qualification, recovery and the approved distribution checks. Use individual sections for a scoped recovery or consolidation request. The [ordinary Stage build](../SKILL.md#build-stage) and an [authorized development installation](../SKILL.md#install-only-when-authorized) have separate scopes. Keep originals, saves and active sessions intact. No verifier here installs a game.

## Freeze release inputs

For requested branch consolidation only, inventory relevant branches, worktrees, ignored and untracked handoffs, upstream tips, dirty files and stashes. Coordinate a stable revision with each owner without interrupting active work. Compare overlapping paths and preserve unique work and history. A copied branch can contain integrated changes with a different history.

Check `git status -sb`, `git rev-parse HEAD` and `Crossing/Tools/python.sh Crossing/Tools/toolchain.py sign` at the original Git root. Confirm the [pinned Editor](../../../../Crossing/ProjectSettings/ProjectVersion.txt), [project checks](../../../../Crossing/README.md#project-checks) and agreed regression and independent acceptance results. For changed art begin with [mesh intake](../../crossing-atlas-mesh/SKILL.md) and confirm the actual player evidence. Keep one integration owner.

Use a disposable instrumented copy for targeted controls. Retain the pre-injection digest and overlays separately. Build a clean, ordinary player from frozen production inputs. Recheck differences or document reviewed equivalence. On contamination preserve the failure report, rebuild from clean inputs and repeat affected package, helper and offline reader checks. Resolve changed pins separately. Use scheduled launchers for each phase and isolate timing with `benchmark/run-comparison.sh`.

## Verify a disposable build

Use tools from the frozen revision. Operate from the root of that checkout. Keep source, stage, and QA evidence separate. Use physical paths from `pwd -P` and owner-only directories (mode 700) created with `mktemp -d` under `/private/tmp` or the system user temporary directory. Set `evidence` to a private destination outside the copy. No command below needs an installed application, an existing profile, an interactive browser or a publication target.

Set `revision` to the full frozen commit and `inputs` to the independently collected plain or gzip JSON map of Crossing and benchmark paths to SHA-256. Use the [workspace procedure](../../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) to create `copy` at that commit **without overlays or working changes**. Run these commands at the original Git root **before** import. Without `--copy`, the original manifest command checks Git objects only. An edited file or a mismatched copy revision must fail. A historical manifest with a different root set requires its original scope.

```sh
py=./Crossing/Tools/python.sh
rel=.agents/skills/crossing-release/scripts
"$py" "$rel/check_inputs.py" "$inputs" --commit "$revision" --copy "$copy"
"$py" "$rel/test_release.py" -v
"$py" -OO "$rel/test_release.py" -v
```

Reuse a verified equivalent signed comparison when available. Otherwise, with matching native and Editor prerequisites, run the normal build in the verified copy. Use [compilation preflight](../../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) for changed sources when matching references exist. Preserve build logs and the signed comparison in the private evidence directory. The package flag compares Stage with the signed scratch copy before cleanup. This verifier requires a local ad hoc signature and `MTL_HUD_ENABLED=1`. For external distribution, establish the commissioned channel’s signing, entitlement, notarization, packaging and delivery requirements separately and verify its final artifact against them.

```sh
CROSSING_VERIFY_PACKAGE=1 "$copy/Crossing/Tools/build.sh" > "$evidence/build.log" 2>&1
```

The [build procedure](../SKILL.md) includes an isolated offscreen smoke for the signed application. Match its receipt to the build’s `cdhash` and payload, retain the logs and check the save digest and replay endpoint. Stop on a startup, binding, deployment, recovery or shutdown failure. Follow the existing helper and release checks for their additional coverage.

To repeat the comparison with a separately prepared fixture, use the following check. `peer` is the physical parent of the scratch app. The command verifies strict ad hoc signatures, release settings, native identities, the ARM64 game library, IL2CPP metadata, directory entries, modes and digests. The signed and helper checks discover `CrossingWindow` imports from the candidate’s `Crossing/Assets` sources. Keep those sources with the build. Each import from that module needs an exact plug-in export. Ordinary `CrossingWindow` imports must also appear in both the game library and metadata. The [shared binding check](../../../../Crossing/Tools/player_native.py) keeps GPU clock and Watch inspection hooks out of ordinary player code and metadata. The comparison independently signs copies of the built host and Mac plug-in and reports the packaged helper digest. Preserve the JSON with the build receipt. The failure controls below affect new replicas only.

```sh
"$py" "$rel/release.py" signed "$copy" "$peer"
"$py" -O "$rel/test_release.py" --signed "$copy" "$peer"
```

On failure, retain both digest reports and use the read-only signature commands on the isolated build. Retire the copies after review and evidence retention.

```sh
app="$copy/Crossing/Builds/Stage/The Crossing.app"
codesign --verify --deep --strict "$app"
codesign -dv --verbose=4 "$app"
```

Use the helper digest from the signed comparison and the separately recorded SHA-256 of the trusted Release Checks.dll from this build. Run its existing ROLE_HOST, RECORDED_PAIR, SAVE_HOST and RIDGE_FOCUS suites on a byte-identical copy of the signed helper with isolated homes. The helper command requests native admission. Preserve the reported evidence directory outside the disposable project **before retirement**. Set `export` below to the retained `export` subfolder from CROSSING_RULE_REFERENCE. This test exercises the packaged helper. The normal offscreen player smoke test remains separate.

```sh
"$py" "$rel/release.py" helper "$copy" --helper-sha256 "$helperDigest" --checks-sha256 "$checksDigest"
```

Obtain separately authored `review.html` and `settings.html` for the frozen revision and its game export. These commands verify supplied pages. They read player instructions from `Crossing/README.md` and the protocol from `Crossing/Assets/Link/DuelLink.cs` in the verifier’s own checkout. If either page is missing, leave reader verification open. Set `guide` to a private directory containing only those pages and independent copies of `catalogue.tsv` and `rules.txt` from the export. Use the exact displayed commit label. The reader uses the local Node, Playwright and Chromium resolved by `Crossing/Tools/python.sh Crossing/Tools/toolchain.py browser`. Keep the dependency locks together. A missing browser fails before playback. Both pages and local links run offline in a clean temporary context with external requests blocked. Keep logs and any traces private.

```sh
"$py" "$rel/check_guide.py" "$guide" --export "$export" --commit "$label"
"$py" -O "$rel/test_release.py" --browser "$guide" "$export" "$label"
```

## Compare a local app with the build receipt

From the verified copy root use the successful [install candidate log](../SKILL.md#build-stage) in `evidence`. Set `app="$PWD/Crossing/Builds/Stage/The Crossing.app"` before replacement. After an authorized installation repeat with `app` set to the confirmed physical path of the installed app. This reads the app and helper without launching either.

```sh
Crossing/Tools/python.sh -B - "${app:?}" "${evidence:?}/build.log" <<'PY'
import hashlib, json, sys
from pathlib import Path
sys.path.insert(0, ".agents/skills/crossing-release/scripts")
import release as rel

lines = Path(sys.argv[2]).read_text().splitlines()
receipts = [json.loads(line, object_pairs_hook=rel.unique) for line in lines
            if line.startswith("{") and '"payloadSHA256"' in line]
rel.require(len(receipts) == 1, "Need exactly one signed comparison")
# Resolve ordinary imports from this frozen checkout.
files, code = rel.inspect(Path(sys.argv[1]), rel.toolchain.resolve("sign")["paths"])
actual = dict(version=1, cdhash=code, entries=len(files), helper=files["Contents/" + rel.HOST][2],
              payloadSHA256=hashlib.sha256(json.dumps(files, sort_keys=True).encode()).hexdigest())
rel.match(actual, receipts[0], "Local app")
print(json.dumps(actual, sort_keys=True))
PY
```

Require matching local signatures, helper, entries, file modes and digests. A missing receipt, unexpected owner, link or mismatch stops promotion. Keep the failure and identify both payloads before any recovery.

## Authorized development replacement

The verifier ends at the package comparison. Never run `rehearse` or its replica-only exchange code against an installed app.

1. Record the prior bundle identity, signed helper, path and payload digest outside both apps. Keep the prior payload intact. Stage the verified candidate in a private sibling folder on the target filesystem and check it again after copying.
2. Immediately recheck the exact destination, owner, prior digest and any active sessions or helpers. Preserve user data. Stop on changes or an unavailable ownership check.
3. Use an authorized atomic exchange on that filesystem, keeping the previous app at the temporary path until the installed comparison passes. For a first install, move into the confirmed vacant destination without replacement.
4. After interruption compare both paths to the retained digests before acting. If already installed correctly, finish verification. If the old app is still in place, leave it intact. On a failed replacement restore only the identified prior app after rechecking both identities and session use. Verify restoration. Preserve both on ambiguity. Remove only the operation’s temporary payload after verified success.

## Verify recovery

Use `history` against a **receipt directory** only. Pass `--staged` for the earlier staged pair or replace `--commit "$previous"` with `--build "$buildName"` for named pre-commit records. The verifier checks the saved manifest and available signature evidence. Recorded paths never select a target. Historical evidence does not attest to any current installation.

To rehearse, prepare two different disposable payload trees and their independently captured plain or gzip digest maps. Use only approved replicas and preserve private evidence on failure. The command copies both trees into new owned slots, rejects an active owner or altered payload, exchanges the slots atomically, injects an interruption and verifies restoration of the prior files and directory identity. It never updates an original. For an interrupted delivery, suspend promotion, identify both payloads and recover the approved prior version under the agreed scope. Retain temporary recovery material until the replacement or recovery is verified.

```sh
"$py" "$rel/release.py" history "$records" --commit "$previous"
"$py" "$rel/release.py" rehearse "$oldCopy" "$newCopy" "$oldManifest" "$newManifest"
```

Revert a failed tool change to the previous verified commands, pins and operator record together. Preserve the failure output. Discard only owned isolated workspaces after retaining verification evidence.

## Promotion and retirement

* Require explicit authorization for promotion, publication and distribution. Commit only authorized content. Verify the actual remote head via `git ls-remote` and match the source manifest again. If the remote diverged, compare the changes and preserve both sides. Stop promotion on a mismatch.
* With explicit cleanup scope, recheck every candidate's identity, ancestry, unique files and active processes immediately before retirement. Verify the surviving build and repository. Retire only the named, owned superseded items. Preserve originals, saves, unrelated branches and retained evidence. Remove temporary recovery payloads after verification. Retain Git identities, manifests and required inputs for reproduction.
