#!/bin/bash
# One private dispatcher case. Each scenario launcher takes its own leases.
set -euo pipefail
umask 077
unset BASH_ENV ENV CDPATH
scenario="$PWD/Tools/scenario.sh"
if [[ $# != 0 || "$0" != "$PWD/Tools/scenario_examples.sh" || ! -x "$scenario" ||
      -L "$scenario" || "${TMPDIR:-}" != /* || ! -O "$TMPDIR" ||
      "$TMPDIR" != "$(cd "$TMPDIR" && pwd -P)" || "$TMPDIR/" == "$PWD/"* ]]; then
  echo 'Use Tools/check.sh targeted scenario-examples with fresh private scratch.' >&2
  exit 2
fi
cases="$TMPDIR/examples"
mkdir "$cases"
export CROSSING_RECORD_DIR="$cases/evidence"
export CROSSING_RECORD_SNAPSHOT=60 CROSSING_RECORD_FINGERPRINT=15
printf 'Private cases in %s\n' "$cases"

# 1. Admit both checkout inputs before running any test that consumes them.
"$scenario" fixture checkout --output "$cases"
"$scenario" list
# Exercise direct suite dispatch. BOARD_LIBRARY runs under its own provider.
"$scenario" suite WATCH_READBACK | tee "$cases/suite.log"
grep -Fxq 'PASS Watch readback identity, ordered publication, failure, backpressure, drain and target teardown' "$cases/suite.log"
if "$scenario" suite UNKNOWN_WALKTHROUGH_CASE > "$cases/invalid-suite.log" 2>&1; then exit 1; fi
grep -Fq 'Unknown scenario suite' "$cases/invalid-suite.log"
"$scenario" rules --key capacity --output "$cases/control.txt" > "$cases/capacity.json"
"$scenario" rules --rules "$cases/control.txt" > "$cases/rules.json"
"$scenario" local-settings > "$cases/device.json"
printf '%s\n' 'qualityFloor=90' 'previewMs=1200' > "$cases/local.txt"
"$scenario" local-settings --batch 1 --file "$cases/local.txt" > "$cases/effective.json"
# Exercise the current producer and its codec round trip through one periodic
# checkpoint. The subsequent forks use the longer, exact checkout input.
"$scenario" record --seed 68231 --starts 7 --ticks 60 --rules "$cases/control.txt" --output "$cases/produced-watch.rcm"
(
  cd "$cases"
  cat > branches.json <<'JSON'
[
  {"key":"history","args":["verify","game.rcm"]},
  {"key":"at-89","args":["replay","game.rcm","--at","89"]},
  {"key":"west-window","args":["replay","game.rcm","--work-from","87","--at","89","--seat","0"]},
  {"key":"control","args":["fork","game.rcm","--at","89","--ticks","90","--ai","recorded"]},
  {"key":"fresh","args":["fork","game.rcm","--at","89","--ticks","90","--ai","both"]}
]
JSON
  "$scenario" batch --no-build --plan branches.json --out branches
  cat > children.json <<'JSON'
[
  {"key":"control","args":["verify","branches/control/history.rcm"]},
  {"key":"fresh","args":["verify","branches/fresh/history.rcm"]}
]
JSON
  "$scenario" batch --no-build --plan children.json --out children
)
cat "$cases/branches/at-89/output.log"

# 2. Sample the same seat and window. The dispatcher compares the outputs.
"$scenario" replay "$cases/game.rcm" --work-from 87 --at 89 --seat 0 --sample-forks 1 > "$cases/sampled.json"
cat "$cases/sampled.json"

# 3. Compare the same recorded position and layout checks in both runs.
"$scenario" list --json > "$cases/selectors.json"
(
  cd "$cases"
  cat > comparison.json <<'JSON'
[
  {"key":"layout","args":["suite","LAYOUT"]},
  {"key":"at-89","args":["replay","game.rcm","--at","89"]}
]
JSON
  "$scenario" batch --no-build --plan comparison.json --out batch
  "$scenario" batch --jobs 1 --no-build --plan comparison.json --compare batch/receipt.json --out again
)

# 4. Restore, wait and check the clock against the remembered tick.
"$scenario" run "$cases/clock.json" "$cases/game.rcm" --output "$cases/first"

# 5. Exercise the current Solo host producer, then branch the exact paused
# Admin case from the checkout input.
"$scenario" record --solo 1 --rules "$cases/control.txt" --seed 68231 --starts 0 --ticks 3 --output "$cases/produced-solo.rcm"
"$scenario" run "$cases/admin.json" "$cases/solo.rcm" --output "$cases/edited"

# 6. Pin the original clock result for both regression entrypoints.
set -- "$cases/first/regressions"/run-*
test "$#" -eq 1
test -f "$1/baseline.json"
first="$1"
"$scenario" run "$cases/clock.json" "$cases/game.rcm" --baseline "$first/baseline.json" --output "$cases/check"
"$scenario" regress "$first" --output "$cases/repeat"

# 7. Require both failed batches to finish. The dispatcher checks their
# sealed logs, exact assertion, recording and matching builds together.
(
  cd "$cases"
  cat > plan.json <<'JSON'
[{"key":"wrong-tick","args":["run","wrong.json","game.rcm"]}]
JSON
  if "$scenario" batch --plan plan.json --out failed --no-build; then exit 1; else test "$?" -eq 1; fi
)
receipt="$cases/failed/receipt.json"
new="$cases/retry"
if "$scenario" batch --retry "$receipt" --first --out "$new"; then exit 1; else test "$?" -eq 1; fi
for attempt in "$cases/failed" "$new"; do
  test -s "$attempt/receipt.sha256"
  test -s "$attempt/wrong-tick/output.log"
done

# Re-import a synthetic report, then reject a substituted view and command.
issue="$PWD/Tests/Fixtures/PositionIssue"
positions=("$PWD/Tools/python.sh" -B "$PWD/Tools/positions.py")
"${positions[@]}" "$issue" --import-issue "$cases/position-issue-import" > "$cases/position-issue.json"
"$PWD/Tools/python.sh" -B - "$issue" "$cases" <<'PY'
import hashlib
import json
from pathlib import Path
import shutil
import sys

fixture, cases = map(Path, sys.argv[1:])
result = json.loads((cases / "position-issue.json").read_bytes())
row, = result["positions"]
cursor = row["cursor"]
note = json.loads((fixture / "issue.json").read_bytes())
fixture_digest = hashlib.sha256((fixture / "match.rcm").read_bytes()).hexdigest()
if (row["key"] != "issue" or row["staged"] is not False or row["original"]["Solo"] is not True or
        (cursor["pov"], cursor["tick"], note["inspected"], note["selected"], note["expectation"]) !=
        (0, 3, 3, [3], "Actor") or cursor["applied"] != row["original"]["InputCount"] or
        cursor["applied"] != note["applied"] or cursor["sourceSha256"] != fixture_digest or
        row["authority"] != note["finalFingerprint"] or
        set(cursor["actors"]) != {"subject"} or
        (cursor["actors"]["subject"]["id"], cursor["actors"]["subject"]["seat"]) != (3, 0) or
        result["stepsRun"] is not False or result["flight"]["frames"] != 0 or not result["verifiedReplay"]["sha256"]):
    raise ValueError("Wrong imported synthetic capture, cursor, audience or source")

# Tamper only with copies of the three tracked files. The first refusal must
# happen before scheduling; the second tests the actual replay comparison.
for folder_name in ("wrong-issue-steps", "wrong-issue-command"):
    folder = cases / folder_name
    folder.mkdir()
    for name in ("match.rcm", "issue.json", "steps.json"):
        shutil.copyfile(fixture / name, folder / name)
steps = cases / "wrong-issue-steps/steps.json"
script = json.loads(steps.read_bytes())
script["perspective"] = 1
steps.write_text(json.dumps(script))
report = cases / "wrong-issue-command/issue.json"
tampered = json.loads(report.read_bytes())
owner_command, = (row for row in tampered["commands"] if row["action"] == "Commit" and row["unit"] == 1)
owner_command["accepted"] = False
report.write_text(json.dumps(tampered))
PY
if "${positions[@]}" "$cases/wrong-issue-steps" --import-issue "$cases/refuse-issue-steps" > "$cases/refuse-issue-steps.log" 2>&1; then
  exit 1
fi
test ! -e "$cases/refuse-issue-steps"
grep -Fq 'Scenario opening disagrees with the issue' "$cases/refuse-issue-steps.log"
if "${positions[@]}" "$cases/wrong-issue-command" --import-issue "$cases/refuse-issue-command" > "$cases/refuse-issue-command.log" 2>&1; then
  exit 1
fi
test ! -e "$cases/refuse-issue-command/index.json"
grep -Fq 'Changed issue command history' "$cases/refuse-issue-command.log"
