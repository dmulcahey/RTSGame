# Qualify a commissioned release

Start official jobs only for an explicit official release commission. Use individual sections for scoped recovery, comparison or consolidation. The [signed local build](../SKILL.md#build-stage) and an [authorized development installation](../SKILL.md#install-only-when-authorized) never depend on the official jobs. Keep originals, saves and active sessions intact. No verifier here installs a game.

## Freeze release inputs

For requested branch consolidation only, inventory relevant branches, worktrees, ignored and untracked handoffs, upstream tips, dirty files and stashes. Coordinate a stable revision with each owner without interrupting active work. Compare overlapping paths and preserve unique work and history. A copied branch can contain integrated changes with a different history.

Check `git status -sb`, `git rev-parse HEAD` and `Crossing/Tools/python.sh Crossing/Tools/toolchain.py sign` at the original Git root. Confirm the [pinned Editor](../../../../Crossing/ProjectSettings/ProjectVersion.txt), [project checks](../../../../Crossing/README.md#project-checks) and agreed regression and independent acceptance results. For changed art begin with [mesh intake](../../crossing-atlas-mesh/SKILL.md) and confirm the actual player evidence. Keep one integration owner.

Use a disposable instrumented copy for targeted controls. Retain the pre-injection digest and overlays separately. Build a clean, ordinary player from frozen production inputs. Recheck differences or document reviewed equivalence. On contamination preserve the failure report, rebuild from clean inputs and repeat affected package, helper and offline reader checks. Resolve changed pins separately. Use scheduled launchers for each phase and isolate timing with `benchmark/run-comparison.sh`.

## Verify a disposable build

Use tools from the frozen revision. Operate from the root of that checkout. Keep source, stage, and QA evidence separate. Use physical paths from `pwd -P` and owner-only directories (mode 700) created with `mktemp -d` under `/private/tmp` or the system user temporary directory. Set `evidence` to a private destination outside the copy. No command below needs an installed application, an existing profile, an interactive browser or a publication target.

Set `revision` to the full frozen commit and `inputs` to the independently collected plain or gzip JSON map of Crossing and benchmark paths to SHA-256. Use the [workspace procedure](../../../../Crossing/Tools/dependencies/README.md#use-a-disposable-workspace) to create `copy` at that commit with `--retention held` **without overlays or working changes**. Keep it through package, lifecycle and recovery checks, then release it after the last consumer. Run these commands at the original Git root **before** import. Without `--copy`, the original manifest command checks Git objects only. An edited file or a mismatched copy revision must fail. A historical manifest with a different root set requires its original scope.

```sh
py=./Crossing/Tools/python.sh
rel=.agents/skills/crossing-release/scripts
"$py" "$rel/check_inputs.py" "$inputs" --commit "$revision" --copy "$copy"
"$py" -OO "$rel/test_release.py" -v
```

Run the [ordinary release-tool tests](../SKILL.md#build-and-verify-the-mac-player) through the central runner. The separate optimized interpreter control above checks that enforcement survives removal of assertions and docstrings. Reuse exact signed evidence only for unchanged dependencies. For a new official build, use [compilation preflight](../../../../Crossing/Tools/dependencies/README.md#compile-before-an-engine-build) for changed sources with matching references. The official launcher freezes the Stage suite inputs before overlapping independent checks with the Editor build. Both must succeed before signing. Preserve build logs and the signed comparison. This verifier requires a local ad hoc signature and `MTL_HUD_ENABLED=1`. Establish the commissioned channel’s signing, entitlement, notarization, packaging and delivery requirements separately and verify its final artifact against them.

```sh
"$copy/Crossing/Tools/build.sh" --purpose official > "${evidence:?}/build.log" 2>&1
```

For a qualifying [opening batch](../../../../Crossing/Tests/SCENARIOS.md#run-a-verified-batch), append `--openings /absolute/path/to/suites/receipt.json` after `--purpose official` and before redirection. Otherwise Stage runs those journeys. Reconcile each frozen ticket against completed checks, including both siege cases and the supplemental layout checks. Reject a siege variant missing before discovery and a lost result after dispatch. Accept a reviewed addition and a legitimate rename. Compare serial and partitioned coverage, assertions and outcomes with the independent trace. Resolve cancellations, failures and missing evidence before qualification.

Verify the [lifecycle and fresh menu receipts](../SKILL.md#check-the-live-menu) against the signed payload. Check the save digest, replay endpoint and affected paths. Stop on startup, binding, deployment, recovery or shutdown failure. Official Stage alone leaves independent [full regression](../../../../Crossing/README.md#project-checks), packaged helper, offline reader, recovery rehearsal, whole-match and sustained performance evidence open.

Verify the exact approved content and rights against the sealed import, payload and outgoing files, even for unchanged art. Require a lawful control. Reject a renamed raw source, a private receipt and an unapproved reusable derivative in the same path. A signature alone cannot prove permission. If that proof is absent, keep restricted content out.

Verify the [project inventory and current decision](../../../../Crossing/Tools/KitTransfer/README.md#check-product-inputs) against the source seal before signing. Match the product review digest again on the signed copy. For Quixel, keep the [private listing inventory](../../crossing-atlas-mesh/SKILL.md#check-external-sources) available from sealing through export. Run `Crossing/Tools/python.sh -B Crossing/Tools/KitTransfer/test_source_rights.py` for the [intake and export controls](../../../../Crossing/Tools/KitTransfer/source_rights.py). Check transformed content against the permitted uses separately. Matching intact source bytes cannot identify every reusable conversion.

### Compare the signed release package

Compare the frozen signed package with a separately prepared signed fixture. `peer` is the physical parent of the scratch app. The command verifies strict ad hoc signatures, release settings, native identities, the ARM64 game library, IL2CPP metadata, directory entries, modes and digests. The signed and helper checks discover `CrossingWindow` imports from the candidate’s `Crossing/Assets` sources. Keep those sources with the build. Each import from that module needs an exact plug-in export. Ordinary `CrossingWindow` imports must also appear in both the game library and metadata. The [shared binding check](../../../../Crossing/Tools/player_native.py) keeps GPU clock and Watch inspection hooks out of ordinary player code and metadata. The `signed` comparison and its `--signed` fixture controls invoke ad hoc signing on disposable copies of the built host and Mac plug-in. Disposable ad hoc signing is part of an authorized local build/check; official signing, installation and distribution remain separately scoped. Preserve the comparison JSON, including its packaged helper digest, with the build receipt.

```sh
"$py" "$rel/release.py" signed "$copy" "$peer"
"$py" -O "$rel/test_release.py" --signed "$copy" "$peer"
```

The `signed` and `helper` commands hold custody of the named Stage in `copy` while they read it. The custody coordinates with Stage builders and signers for that command and ends when the command returns. Establish the separately supplied peer's identity and custody independently.

Preserve the first failed command, its output and any available receipts and digests. If Stage is busy, retry the guarded command only after its owner records clean completion for the intended project, source seal and signed payload. Hold when custody is unknown or a Stage exchange is unfinished. Preserve both payloads and the exchange journal for authorized recovery.

Limit raw `codesign` diagnostics to a fixed candidate or replica acquired under verified custody. Independently check its identity and captured payload digest against the evidence under investigation, and preserve those bytes through diagnosis. If no such copy is available, keep signature diagnosis open.

### Verify the packaged helper and guide

Set `helperDigest` to the `helper` field from the [signed release package comparison](#compare-the-signed-release-package). Set `checksDigest` to the independently recorded SHA-256 of this build’s Release Checks.dll. Run the packaged helper checks from outside any reservation. They require an unmodified sealed release copy with only reviewed import writes. ROLE_HOST, RECORDED_PAIR, SAVE_HOST and RIDGE_FOCUS each use an independent native reservation, isolated home and byte-identical helper copy. The command writes the official helper receipt to `${evidence}/helper.json`. Keep that receipt and its export private and outside the project. Keep the signed player smoke evidence separate.

```sh
helperReceipt="${evidence:?}/helper.json"
"$py" "$rel/release.py" helper "$copy" --purpose official --helper-sha256 "$helperDigest" \
  --checks-sha256 "$checksDigest" > "$helperReceipt"
```

Independently review `${evidence}/helper.json` against the full frozen revision, the SHA-256 of the exact source seal, the [signed release package comparison](#compare-the-signed-release-package) and the separately recorded Checks.dll digest. Verify all four suite results. In the run directory named by the receipt’s `evidence` field, locate the `export/` subfolder and verify `reference.json`, `catalogue.tsv` and `rules.txt` against the expected hashes in the receipt. Record the SHA-256 of the reviewed `helper.json` separately. Set `export` to that `export/` path and set `helperReceiptSHA256` to the digest from the independent review record. A missing or mismatched receipt, independently recorded digest or export file holds guide verification. The reader checks the rules version, peer label and settings count against the reviewed export.

Obtain separately authored `review.html` and `settings.html`. Set `label` to the full frozen revision or its unambiguous prefix of at least seven hex characters as displayed on both pages. Show the compiled peer label on the player guide. Set `guide` to a private directory containing only those pages and independent copies of `catalogue.tsv` and `rules.txt`. Verify the rendered navigation, controls and settings summary. Check **Practice · P1** against the [replay control](../../../../Crossing/Assets/Client/RidgeReplay.cs). If either page or the pinned browser is missing, leave reader verification open. The reader uses the local Node, Playwright and Chromium resolved by `Crossing/Tools/python.sh Crossing/Tools/toolchain.py browser` and runs both pages and local links offline in a clean temporary context. Keep the dependency locks together and retain logs and traces privately.

Use one visible `p` with a `data-crossing-rule` key for each required rule. Put one `outerLimit` on each page outside the settings catalogue. In the review page’s **Build on the ground you choose** section (`build-on-the-ground-you-choose`), put one `capacity` and one `siteLimit`. Take each count from the `value` column of `catalogue.tsv`, which records the compiled standard setting. The `max` column records the configurable upper bound. The counts below are examples of the format.

```html
<p data-crossing-rule="outerLimit">Standard allows up to 27 outer bridge permits per match.</p>
<p data-crossing-rule="capacity">Standard allows up to 2,000 mobile crews per player.</p>
<p data-crossing-rule="siteLimit">Standard allows up to 64 ground sites per player.</p>
```

Keep each marked claim complete, with a standard inclusive limit, quantity, unit and scope. Equivalent wording includes “at most,” “no more than,” and “standard maximum,” with “across the map” for permits and “per side” for per-player allowances. Independently review surrounding prose for accuracy and consistency, including separate profile ceilings and effective match allowances.

Run the guide reader, then run its browser controls with Python optimizations enabled.

```sh
"$py" "$rel/check_guide.py" "$guide" --export "$export" --commit "$label" \
  --helper-receipt "$helperReceipt" --helper-receipt-sha256 "$helperReceiptSHA256"
"$py" -O "$rel/test_release.py" --browser "$guide" "$export" "$label" "$helperReceipt" "$helperReceiptSHA256"
```

## Compare a local app with the build receipt

From the verified copy root set `proof` to the [Stage evidence](../SKILL.md#build-stage) directory for this payload. Set `app="$(pwd -P)/Crossing/Builds/Stage/The Crossing.app"` before replacement. After an authorized installation repeat with `app` set to the confirmed physical path of the installed app. This reads the app and helper without launching either. The command holds shared custody of the named Stage in the verifier’s own project, including equivalent path spellings. For a positively identified independent or installed copy, supply its confirmed physical path and establish custody separately.

```sh
Crossing/Tools/python.sh -B .agents/skills/crossing-release/scripts/release.py \
  compare-local-app "${app:?}" "${proof:?}/sign.log"
```

Require matching local signatures, helper, entries, file modes and digests. A missing receipt, unexpected owner, link or mismatch stops promotion. Keep the failure and identify both payloads before any recovery. Recheck candidate identity and custody for [authorized replacement](#authorized-development-replacement) after the comparison returns.

## Authorized development replacement

The verifier ends at the package comparison. Never run `rehearse` or its replica-only exchange code against an installed app.

1. Confirm current authority for the action and target. Record the prior bundle identity, signed helper, path and payload digest outside both apps. Preserve a usable verified recovery copy or prove exact recreation and recovery before replacement. Stage the verified candidate in a private sibling folder on the target filesystem and check it again after copying.
2. Immediately recheck the exact destination, owner, prior digest and any active sessions or helpers. Preserve user data. Stop on changes or an unavailable ownership check.
3. Use an authorized atomic exchange on that filesystem, keeping the previous app at the temporary path until the installed comparison passes. For a first install, move into the confirmed vacant destination without replacement.
4. After interruption compare both paths to the retained digests. If the new app is in place, finish verification. If the prior app is still in place, leave it intact. Preserve both on ambiguity. For any failed replacement stop promotion, notify Dave and require explicit authority before rollback or reinstall. Recheck identities and sessions before acting and verify any authorized restoration. Retire only superseded temporary material after parity and recovery are secured.

## Verify recovery

Use `history` against a **receipt directory** only. Pass `--staged` for the earlier staged pair or replace `--commit "$previous"` with `--build "$buildName"` for named pre-commit records. The verifier checks the saved manifest and available signature evidence. Recorded paths never select a target. Historical evidence does not attest to any current installation.

To rehearse, prepare two different disposable payload trees and their independently captured plain or gzip digest maps. Use only approved replicas and preserve private evidence on failure. The command copies both trees into new owned slots, rejects an active owner or altered payload, exchanges the slots atomically, injects an interruption and verifies restoration of the prior files and directory identity. It never updates an original. For an interrupted delivery follow [the replacement safety steps](#authorized-development-replacement). Retain recovery material until the replacement or recovery is verified.

```sh
"$py" "$rel/release.py" history "$records" --commit "$previous"
"$py" "$rel/release.py" rehearse "$oldCopy" "$newCopy" "$oldManifest" "$newManifest"
```

When delivery rules change, exercise warm and cold local build and replacement on disposable targets with official jobs unavailable. Detect any attempt to start or await them. Require local signing, safe replacement and parity to work. Verify a bad signature, mismatched helper, unsafe target or failed smoke stops replacement. A missing required official result must block the official verdict. Preserve the failure and repeat affected controls after correction.

## Promotion and retirement

* Require the joined functional decision before performance tuning or population ramps. For official qualification, verify whole matches, the six sustained scale runs, contention and response coverage with full visual and audio work, independent regression and interrupted recovery on replicas. Keep actual clocks for timing and separate authorization for physical presentation. Missing proof holds the official verdict.
* Require explicit authorization for promotion, publication and distribution. Commit only authorized content. Verify the actual remote head via `git ls-remote` and match the source manifest again. If the remote diverged, compare the changes and preserve both sides. Stop promotion on a mismatch. Verify the exact released bytes.
* With explicit cleanup scope, recheck every candidate's identity, ancestry, unique files and active processes immediately before retirement. Verify the surviving build and repository. Retire only the named, owned superseded items. Preserve originals, saves, unrelated branches, required evidence and tested recovery. Retain Git identities, manifests and required inputs for reproduction.
