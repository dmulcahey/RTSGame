# Scenario steps

`ScenarioScript.Run(json, source)` takes a version 3 JSON script and a private
`RecordedMatch`. It returns a new recording. Use `result.Verify()` to replay
that branch. The original match stays available for other alternatives.
[Track every game or simulator recording and companion used in tests](SCENARIOS.md#track-test-inputs). Keep incidental failure archives and unused scripts outside Git unless required as inputs.

## Example

Start with a current Ridge recording at tick 1, after both commitments,
with a running clock, an idle funded Base for seat 0, clear exits and
no other change to stock or the Worker count during the check. Verify the
cursor first. The [paused payment and blocked-exit controls](SCENARIOS.md#reproduce-a-paid-order)
have their own starting positions. This example orders one Worker. It
checks the paid queue, waits for exactly one additional Worker, then checks
for a second debit or duplicate release.

```json
{
  "version": 3,
  "tick": 1,
  "actors": { "base": { "kind": "Base", "seat": 0 } },
  "steps": [
    { "remember": { "workers": "count.0.Worker", "before": "view.Stock" } },
    { "order": { "action": "Train", "unit": "base", "x": "Hull.Worker" } },
    { "expect": {
      "base.jobs": 1, "base.job.Kind": "Worker", "view.Stock": { "lt": "$before" }
    } },
    { "remember": { "paid": "view.Stock", "ticket": "base.job.Id" } },
    { "advance": 1 },
    { "expect": { "base.job.Id": "$ticket" } },
    { "waitUntil": {
      "expect": { "base.jobs": 0, "count.0.Worker": { "delta": "$workers", "eq": 1 } },
      "timeout": 600
    } },
    { "advance": 15 },
    { "expect": { "view.Stock": "$paid", "count.0.Worker": { "delta": "$workers", "eq": 1 } } }
  ]
}
```

## Fork and run

The root requires `version`, `tick` and `steps`. A fork consumes the source's
recorded inputs through the chosen tick, including AI decisions. To stop
between operations on that tick, set `applied` to the **absolute number of
consumed inputs** in the source. Paused steps and refused orders count.
An omitted `applied` includes all inputs on that tick. Copy `cursor.applied`
from `replay` for this recording. Watch uses `cursor.inputs` within that tick.
When switching to a recorded branch, inspect its cursor again because the
branch counts inputs from its own opening. By default, reads
inspect this exact cursor. A wait that succeeds immediately keeps that cut.
Each tick advanced by `advance` or `waitUntil` consumes any remaining
inputs here and follows recorded gameplay through the next tick, including
its orders, decisions and clock controls. Running out of recorded ticks fails.

A new `order` or an explicit `ai` selection replaces the remaining suffix
at that cursor. The returned history starts at the chosen opening and keeps
the recorded prefix up to the intervention. An order alone leaves fresh AI
off. Compare fresh decisions with a separate recorded control at the same
position.

The optional root fields `perspective`, `ai` and `actors` initialize the
branch in that order. Each step is an object with exactly one operation.

| Operation | Value and effect |
| --- | --- |
| `perspective` | A zero-based participant ID from this recording. Defaults to seat 0. Reads use this seat's current `Duel.View` with its normal fog, filtering and redactions. |
| `ai` | Explicit branch. Use distinct seat IDs. Deployment proceeds in list order. On later eligible ticks the controllers plan from the same position and apply decisions in list order. Use `[]` for no fresh decisions. |
| `actors` | Map from new names to selectors. Binds visible contacts by stable ID at this step. |
| `order` | An object containing `action` (exact `Maneuver` name), optional `seat` (defaults to perspective), and optional `unit`, `x`, `y`, `heading`, `flags`, `x2`, `y2` (default 0 or no flags). `Duel.Apply` must accept the directive. |
| `advance` | Positive tick count. Use 1 to step once. On a branch, a held clock needs permission to advance. Pausing or authorizing a single step uses the ordinary `Pause` and `Step` orders. |
| `remember` | Map from new names to paths. Capture values from one view for later reference as `$name`. |
| `expect` | Nonempty map from paths to predicates. All must hold in the same view. |
| `waitUntil` | Object with `expect` and positive `timeout` in ticks. Check immediately and after each tick, including the last allowed tick. |

Selectors accept a positive `id`, a case-sensitive `kind` (a Hull name), or
both. Optional `seat` filters ownership. Require exactly one visible match
unless choosing by `kind` with a zero-based `index` in ascending ID order.
A selector with `id` cannot use `index`. An actor remains bound even when
it leaves sight. Use an `actors` step to name a newly deployed unit.

Each directive argument accepts a signed 32-bit integer, an actor name for
its ID, a saved 32-bit integer or `Hull.<name>` for the numeric hull value. The
game's normal argument meanings and units apply, including millimetres on
Ridge. For `Tune` and `TuneFuture`, `unit` also accepts `Rule.<key>` from
`Tools/scenario.sh rules`. Supply the setting value in `x` and the expected
configuration revision in `y`. The normal Admin authority and timing checks
apply. See [the solo example](SCENARIOS.md#declare-the-behavior-you-want-to-test).
Direct fixture edits belong in explicitly staged C# tests.

## Field orders

Use a bearing of 0–3599 in tenths of a degree. The
optional `flags` field accepts one name or an array of distinct names.
Choose either `Direct` or `Cautious` when overriding standing behavior.
`Append` queues a supported order. `AttackMove` applies to `March`,
and `Reset` to `Stop`. Use `Exact` with a second point for an angled
bridge, a landmark site, a relocation or an unload destination.
Coordinate fields use signed millimetres for positions.

This fragment uses the visible crew and values remembered in
[the wire regression](ScaleWire.cs). It appends a direct march.

```json
{"order":{"action":"March","unit":"crew","x":"$x","y":"$y","heading":"$bearing","flags":["Append","Direct"],"x2":0,"y2":0}}
```

## Reads and comparisons

| Path | Value |
| --- | --- |
| `crew.orders`, `crew.order.Heading`, `crew.order.Flags`, `crew.lab.Id` | Named contact’s queue count, first queued order fields and facility study. Recheck the other seat separately to verify privacy. |
| `view.Rule.fog`, `view.Rule.Scout.sightMm` | Integer from the seat’s active configuration. Use an exact Admin key after `view.Rule.`, including any dots. |
| `view.Stock`, `view.Tick`, `view.Paused` | Scalar facts from the current seat’s view. |
| `view.EventSerial` | Nonnegative signed 64-bit event cursor from the selected seat’s report. Use scalar equality, `eq` or `ne` only. |
| `view.GuardSpeedMmPerSecond` | Guard launch speed for this match. Check the [launch setting](SCENARIOS.md#compare-surveys-and-combat-rules) before testing an impact. |
| `base.State`, `base.detail.Offline` | A public scalar field of the named `Contact` or its `FieldDetail`. |
| `base.visible` | Whether this seat currently sees the bound ID. A false value alone cannot distinguish fog from destruction. |
| `base.jobs`, `base.job.Id` | Length of the reported jobs array, or a public scalar of the first `Job`. The queue is private to the owner. |
| `count.0.Worker` | Number of visible contacts matching the specified owner seat and Hull. Either segment can be `*` for any. |

Supported field types are int, byte (read as int), bool and enums, with an
explicit 64-bit field for the seat event cursor. Use exact
enum names, JSON integers or booleans, or a saved value of the matching
type. A scalar predicate means equality. An object has exactly one of `eq`,
`ne`, `lt`, `le`, `gt` or `ge`. Only 32-bit integer fields support ordering. The optional
32-bit integer comparison modifier `"delta":"$name"` subtracts the saved integer
from the live value. An absent contact or head job makes a field unavailable.
No comparison, even `ne`, passes on an unavailable value.

## Validation and failures

`ScenarioScript.Assertions(json)` validates the script and counts the
expected fields across `expect` and `waitUntil`. A script needs at least one.
Names use an ASCII letter followed by ASCII letters, digits or underscores,
up to 64 characters. Actor names reserve `view` and `count`. Names cannot be
rebound in their namespace. JSON is case sensitive. Unknown fields, duplicate
keys, unsupported versions, comments and trailing commas fail validation.
The file reader accepts at most 1 MiB of UTF-8. The parser allows up to
1,048,576 characters and 12 levels of nesting.
Advance counts and timeouts together allow up to 1,000,000 ticks per script.
Recording size and entry limits apply separately.

After validation the optional observer receives the opening duel before
initial selection. It also receives the replacement duel when a recorded
fixture changes the instance during an advance. Runtime diagnostics identify the step (setup is zero),
live tick, perspective and current state. On failure the original exception
carries the branch in `Data["ScenarioRun"]` when capture is possible. A failed
capture leaves the original failure intact and records the capture error in
`Data["ScenarioCaptureError"]`. Assertions describe the observed branch.
Replaying the archive verifies its simulation history. Rerun the script on
the original source to evaluate the assertions again.
