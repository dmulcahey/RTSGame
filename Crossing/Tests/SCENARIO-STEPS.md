# Scenario steps

`ScenarioScript.Run(json, source)` takes a version 1 JSON script and a private
`RecordedMatch`. It returns a new recording. Use `result.Verify()` to replay
that branch. The original match stays available for other alternatives.
Keep recordings, private scripts and failure archives outside Git.

## Example

Start with a recorded Ridge match at tick 1, with both seats ready, an idle
funded Base for seat 0 and clear exits. This example orders one Worker. It
checks the paid queue, waits for exactly one additional Worker, then checks
for a second debit or duplicate release.

```json
{
  "version": 1,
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
An omitted `applied` includes all inputs on that tick. The branch starts
from this state and drops the original suffix.

The optional root fields `perspective`, `ai` and `actors` initialize the
branch in that order. Each step is an object with exactly one operation.

| Operation | Value and effect |
| --- | --- |
| `perspective` | Seat 0 (default) or 1. Reads use this seat's current `Duel.View` with its normal fog, filtering and redactions. |
| `ai` | Ordered array of distinct seats. Each uses `Duel.Think` before each subsequent `Duel.Step`. An empty array disables fresh decisions and is the default. |
| `actors` | Map from new names to selectors. Binds visible contacts by stable ID at this step. |
| `order` | An object containing `action` (exact `Maneuver` name), optional `seat` (defaults to perspective), and optional `unit`, `x`, `y`, `heading`, `flags`, `x2`, `y2` (default 0 or no flags). `Duel.Apply` must accept the directive. |
| `advance` | Positive tick count. Use 1 to step once. A held clock fails immediately. Pausing or authorizing a single step uses the ordinary `Pause` and `Step` orders. |
| `remember` | Map from new names to paths. Capture values from one view for later reference as `$name`. |
| `expect` | Nonempty map from paths to predicates. All must hold in the same view. |
| `waitUntil` | Object with `expect` and positive `timeout` in ticks. Check immediately and after each tick, including the last allowed tick. |

Selectors accept a positive `id`, a case-sensitive `kind` (a Hull name), or
both. Optional `seat` filters ownership. Require exactly one visible match
unless choosing by `kind` with a zero-based `index` in ascending ID order.
A selector with `id` cannot use `index`. An actor remains bound even when
it leaves sight. Use an `actors` step to name a newly deployed unit.

Each directive argument accepts a signed 32-bit integer, an actor name for
its ID, a saved integer or `Hull.<name>` for the numeric hull value. The
game's normal argument meanings and units apply, including millimetres on
Ridge. Direct fixture edits belong in explicitly staged C# tests.

## Field orders

For a scaled match, use a bearing of 0–3599 in tenths of a degree. The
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
| `view.WorldScale` | A special selector that reads `DuelView.Layout.WorldScale`. |
| `view.Stock`, `view.Tick`, `view.Paused` | A public scalar field of `DuelView`. |
| `base.State`, `base.detail.Offline` | A public scalar field of the named `Contact` or its `FieldDetail`. |
| `base.visible` | Whether this seat currently sees the bound ID. A false value alone cannot distinguish fog from destruction. |
| `base.jobs`, `base.job.Id` | Length of the reported jobs array, or a public scalar of the first `Job`. The queue is private to the owner. |
| `count.0.Worker` | Number of visible contacts matching the specified owner seat and Hull. Either segment can be `*` for any. |

Supported field types are int, byte (read as int), bool and enums. Use exact
enum names, JSON integers or booleans, or a saved value of the matching
type. A scalar predicate means equality. An object has exactly one of `eq`,
`ne`, `lt`, `le`, `gt` or `ge`. Only numbers can be ordered. The optional
integer comparison modifier `"delta":"$name"` subtracts the saved integer
from the live value. An absent contact or head job makes a field unavailable.
No comparison, even `ne`, passes on an unavailable value.

## Validation and failures

`ScenarioScript.Assertions(json)` validates the script and counts the
expected fields across `expect` and `waitUntil`. A script needs at least one.
Names use an ASCII letter followed by ASCII letters, digits or underscores,
up to 64 characters. Actor names reserve `view` and `count`. Names cannot be
rebound in their namespace. JSON is case sensitive. Unknown fields, duplicate
keys, unsupported versions, comments and trailing commas fail validation.
The script limit is 1,048,576 characters with at most 12 levels of nesting.
The sum of advance counts and timeout budgets cannot exceed the recording
entry limit (currently 1,000,000). The recording's own size limits still apply.

After validation the optional observer receives the new duel once, before
initial selection. Runtime diagnostics identify the step (setup is zero),
live tick, perspective and current state. On failure the original exception
carries the branch in `Data["ScenarioRun"]` when capture is possible. A failed
capture leaves the original failure intact and records the capture error in
`Data["ScenarioCaptureError"]`. Assertions describe the observed branch.
Replaying the archive verifies its simulation history. Rerun the script on
the original source to evaluate the assertions again.
