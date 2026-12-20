# Shared correction procedure

For a routine correction use the current [review history](review.md). Link the command receipts, identify the issue, preserve controls, check the intended change and record remaining gaps. No separate experiment, duplicate form or blind comparison is needed. Formal holds still require independent resolution.

## 5.1 Record every substantive rejection

Use the structured path below for consequential defects, disputed causes and independent rejections. Reuse an open issue by ID. A fresh defect event can omit `asset`, `revision`, `status` and `protected_properties`. The [recorder](../../../../Crossing/Tools/Atlas/evidence/README.md) adds the contract identity, Hold and all registered protections. Retain explicit pins for archived or asynchronous submissions. An explicit subset must name every affected protection. Never use a new record to bypass prior failures.

Keep the [asset contract](production-contract.md), previous successful work, failed frame or measurement, current inputs and last recoverable master together in private evidence. Use the [recorder](../../../../Crossing/Tools/Atlas/evidence/README.md) and the generated `defect-template.json`. For a new issue use one stable ID. Follow the [same recorder path](verification.md#54-select-verification-by-dependencies) throughout. Scoped histories require `revisions.record_event` with the planned content revision. Keep the raw proposal and record commands for plain contracts only. Fill applicable fields, using explicit reasons where required. Keep failed attempts immutable.

| Keys | Record |
|---|---|
| `kind`, `id`, `asset`, `revision`, `component`, `stage`, `status` | Defect identity, smallest affected part and earliest failing stage. Start a confirmed rejection with kind `defect` and status `hold`. |
| `reference`, `observed_discrepancy`, `expected_relationship` | Authoritative region or sequence, exact visible defect and expected relation to its neighbors |
| `classification`, `suspected_cause` | First investigation below and reason for that choice |
| `evidence`, `measurement` | Evidence files, local observation, units, source, uncertainty, view and pose or event time. Separate reference, intended and evaluated values. |
| `protected_properties`, `affected_dependencies` | Successful properties exposed to the edit and input keys that can change, including shared consumers |
| `hypothesis`, `proposed_correction`, `falsifier` | Predicted visible change, specific edit and evidence that would disprove the cause |
| `cheapest_discriminating_test`, `required_regression_checks`, `acceptance_criteria` | Smallest distinguishing comparison, dependent test names and conditions for closure |

Use G0–G6 for `stage`, lowercase classifications and the exact protected entries from the contract. List input keys as `affected_dependencies` and declared checks as `required_regression_checks`. Use a separate named player check for a specific in-game regression. Reserve `unity` for final approval.

Assign the correction to an owner and name the independent reviewer. For missing or invalid evidence mark the affected check `unverified`, repair the evidence path and retain any prior hold. Do not diagnose art from a broken capture.

## 5.2 Classify before editing

| Classification | First investigation |
|---|---|
| perspective | Camera, projection, crop and registration confidence |
| proportion | Reference dimensions, units and ratios |
| silhouette | Primary geometry, stance and negative spaces |
| construction | Component relationships, support and sections |
| mechanical | Pivots, travel, engagement, penetration and clearance |
| surface | Material inputs, mapping and response |
| lighting | Illumination, exposure and reflection |
| rendering | Shader, depth, sorting and visibility |
| transfer | Authored versus evaluated versus imported representation |
| lifecycle | Activation, timing, recovery and reuse |
| performance | Native profiling and workload |

When several causes fit, run the least expensive test that differentiates them. For example, if a mounted collar reads too tall, compare the exposed band to the supported diameter in both local clay and lit crops under the locked camera. A discrepancy only in the lit crop challenges a geometric explanation. Verify all attached parts actually received the clay control.

## 5.3 Predict, test and recover

1. For a disputed or consequential defect, before each iteration state the defect, proposed cause, specific edit, expected visible result, falsifier and features that must remain unaffected. Record the attempt against the defect and source revision. Select [dependent checks](verification.md).
2. Freeze unaffected inputs. Compare the baseline, one changed cause and restoration. Include a known wrong input where needed to establish sensitivity. Retain the full view alongside the local evidence. Reject a test that cannot distinguish its fault, loses a renderer or changes an unrelated condition.
3. Compare actual and predicted results. Submit the completed `attempt` event with the same `id`, `hypothesis`, `method`, `test`, `prediction`, `falsifier`, `change`, `actual`, boolean `improved` and `evidence` files. Record what improved, remained or regressed, the affected protected properties and any new defect. If the intervention fails, restore the known baseline before trying another cause. Preserve failed approaches, including their evidence and costs.
4. After two attempts with the same approach and no meaningful improvement, require a changed hypothesis, construction method or verification method before retrying. Explain what will discriminate this attempt. Never start an unconstrained detailing pass.
5. Resume at the earliest affected stage. Repeat the required regression checks before resolving. Have the independent reviewer record a `resolution` for the same `id` with `reviewer`, `evidence`, actual outcome and rationale in `note`, and `status`. Retain earlier rejections. An individual resolution leaves the whole-asset Unity review and performance checks outstanding.
