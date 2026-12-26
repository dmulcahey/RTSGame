# Offline scenario upgrades

`ScenarioUpgrade.Convert(string json)` returns a validated JSON script. Current v2 input passes through unchanged. The converter has no file access and never runs a game. The caller must replay the converted script against the original recording and verify the existing assertions before creating a new baseline. Keep the original inputs immutable and retain divergences for review.

## World and recording versions

Scenario script v2 works with both world layouts. Check `view.WorldScale` before asserting field dimensions. The runtime chooses the archive from the opening checkpoint. The three active layouts all carry the game revision and inherited staging flag.

| Archive | Checkpoint | Authoritative inputs |
| --- | --- | --- |
| 2 | 1 | Unscaled arenas, original physical profile, 13-byte orders |
| 3 | 2 | Original scaled Ridge profile, oriented placements and extended orders |
| 4 | 3 | Changed physical profile, extended orders, explicit physical identity and checkpoint rule digest |

Preserve the exact geometry, event windows, capacity and coordinates. A different physical profile needs the matching resolver inputs. The CLI uses the installed default and refuses mismatches. Never change a version byte or rescale old coordinates to make a recording load.

Read the combat rules separately from the survey, archive and checkpoint versions. The archive’s simulation field identifies Original (1) or District (2). Scenario summaries report this as `simulation`. The v0 script converter accepts only simulation 1. District requires a scaled world. Keep the opening, marks, archive and reports on the same rules. An [explicit comparison](SCENARIOS.md#compare-surveys-and-combat-rules) records a separate game. Never upgrade a recording by changing its combat identity.

Rules have 296 stored values in version 16. Preset text selects version 17 for expanded ranges. Export `PresetVersion` and use `WorldSetting` for new field controls. Preserve explicit lower limits. Restore the recorded rules and map before testing. Compare the same assertions, keep both copies on divergence and never write through a player save.

## Upgrade an archive or a copied save offline

The player and host refuse archive v1 and library summary v1. Use the [scenario launcher](SCENARIOS.md) from a sealed copy of `Crossing` with an existing private output directory. Use only a **copy** of a save, retaining its original filename. Keep all results outside player libraries and Git.

```sh
Tools/scenario.sh upgrade "$recording" --output "$private"
Tools/scenario.sh upgrade "$copied_save" --output "$private"
Tools/scenario.sh migrate "$script" "$recording" --baseline "$prior" --output "$private"
```

`upgrade` takes one `.rcm` or `.crossing-match` and reports both hashes, replay evidence and a fresh path under `upgraded/`. It checks the original integrity fields and replays from the opening through all recorded decisions and marks before writing. Current inputs remain byte-identical. Archive v1 becomes v2 with revision 1 and no inherited staging flag, as in the original reader. Recorded fixture edits still mark the result as staged. Library summary v1 gains an empty unsent plan. Its identifier, date, title and embedded recording remain unchanged. A damaged or unsupported input fails without a replacement. Keep the original with its matching build for investigation.

The developer commands also read v1 recordings directly. Use the original script, recording and prior baseline with `migrate` to recheck the pinned inputs and assertions. An archive upgrade alone establishes replay integrity. Only a successful script comparison authorizes a new regression baseline. Inspect `review.json` and the original failure if the assertions diverge.

## Script migration to v2

Use `migrate` to convert v1 or v0. A v1 script keeps its fields and gains
`ai: []` when omitted. This preserves its original immediate branch and
disabled controllers. A new v2 script with no intervention follows recorded
gameplay. Check the prior assertions and fingerprint before changing intent.

For scaled games the private recording can carry an `MCH1` proposal list
on the first controller input when scout duties change the planned orders.
Ordinary compatible marches use the orders themselves. Keep the original
files and matching build. An older reader may reject these blocks. Partial
clips omit any plan that crosses the end cut.

### Additional v0 conversions

| Legacy location | Conversion |
| --- | --- |
| Root `version` | Change 0 to 2. Schema and simulation versions are independent. |
| Root `simulation` | Default to simulation 1. Require both the historical and running simulation versions to match before consuming this metadata. |
| Root `restoreTick` | Rename to `tick`. A conflicting `tick` requires review. |
| Root `perspective`, `ai` | Supply `0` and `[]` only when absent. Preserve explicit seats and order. |
| `steps[].order.action` | Translate the historical numeric Maneuver ID to its exact name. New IDs may be added without reassigning existing IDs. |
| `steps[].waitUntil.timeoutSeconds` | Multiply by `Duel.Rate` to obtain `timeout` in whole positive ticks. Never round. |

All other supported values, including `expect`, `waitUntil.expect`, references and actor IDs, retain their original JSON. The current runner validates the result. Duplicate keys, removed fields, unknown IDs, incompatible simulation versions and missing conversions raise `InvalidDataException`.

For a future schema, add an explicit next conversion and preserve the historical ID table. Extend `DuelChecks.ScenarioUpgradeChecks()` with both compatible and review-required cases. Never infer an expected result from a replay.
