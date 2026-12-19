# Offline scenario upgrades

`ScenarioUpgrade.Convert(string json)` returns a validated JSON script. Current v1 input passes through unchanged. The converter has no file access and never runs a game. The caller must replay the converted script against the original recording and verify the existing assertions before creating a new baseline. Keep the original inputs immutable and retain divergences for review.

## World and recording versions

Scenario script v1 works with both world layouts. Check `view.WorldScale` before asserting field dimensions. Current match archive v3 uses state v2, extended orders and oriented placements. Original archive v1 and v2 use state v1 and 13-byte orders. Keep their geometry, event windows and coordinates. Changing a version byte or multiplying old coordinates cannot recreate those histories.

Rules have 296 stored values in version 16. Preset text selects version 17 for expanded ranges. Export `PresetVersion` and use `WorldSetting` for new field controls. Preserve explicit lower limits. Restore the recorded rules and map before testing. Compare the same assertions, keep both copies on divergence and never write through a player save.

## v0 to v1

| Legacy location | Conversion |
| --- | --- |
| Root `version` | Change 0 to 1. Schema and simulation versions are independent. |
| Root `simulation` | Default to simulation 1. Require both the historical and running simulation versions to match before consuming this metadata. |
| Root `restoreTick` | Rename to `tick`. A conflicting `tick` requires review. |
| Root `perspective`, `ai` | Supply `0` and `[]` only when absent. Preserve explicit seats and order. |
| `steps[].order.action` | Translate the historical numeric Maneuver ID to its exact name. New IDs may be added without reassigning existing IDs. |
| `steps[].waitUntil.timeoutSeconds` | Multiply by `Duel.Rate` to obtain `timeout` in whole positive ticks. Never round. |

All other supported values, including `expect`, `waitUntil.expect`, references and actor IDs, retain their original JSON. The current runner validates the result. Duplicate keys, removed fields, unknown IDs, incompatible simulation versions and missing conversions raise `InvalidDataException`.

For a future schema, add an explicit next conversion and preserve the historical ID table. Extend `DuelChecks.ScenarioUpgradeChecks()` with both compatible and review-required cases. Never infer an expected result from a replay.
