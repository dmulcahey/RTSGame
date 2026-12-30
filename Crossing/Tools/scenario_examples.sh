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

# 1. Record once. Only the two independent fork outputs feed the second batch.
"$scenario" list
"$scenario" suite BOARD_LIBRARY
"$scenario" rules --key capacity --output "$cases/control.txt" > "$cases/capacity.json"
"$scenario" rules --rules "$cases/control.txt" > "$cases/rules.json"
"$scenario" local-settings > "$cases/device.json"
printf '%s\n' 'qualityFloor=90' 'previewMs=1200' > "$cases/local.txt"
"$scenario" local-settings --batch 1 --file "$cases/local.txt" > "$cases/effective.json"
"$scenario" record --seed 68231 --starts 7 --ticks 300 --rules "$cases/control.txt" --output "$cases/game.rcm"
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
cat > "$cases/clock.json" <<'JSON'
{
  "version": 3,
  "tick": 89,
  "steps": [
    {"expect":{"view.Tick":89}},
    {"remember":{"start":"view.Tick"}},
    {"advance":1},
    {"waitUntil":{"expect":{"view.Tick":91},"timeout":30}},
    {"expect":{"view.Tick":{"delta":"$start","eq":2}}}
  ]
}
JSON
"$scenario" run "$cases/clock.json" "$cases/game.rcm" --output "$cases/first"

# 5. A separate Solo branch authorizes the paused Admin edit.
"$scenario" record --solo 1 --rules "$cases/control.txt" --seed 68231 --starts 0 --ticks 3 --output "$cases/solo.rcm"
cat > "$cases/admin.json" <<'JSON'
{"version":3,"tick":0,"applied":0,"steps":[
  {"advance":1},{"expect":{"view.ConfigRevision":0,"view.Rule.fog":1}},
  {"order":{"action":"Pause","unit":1}},
  {"order":{"action":"Tune","unit":"Rule.fog","x":0,"y":0}},
  {"order":{"action":"Step"}},{"advance":1},
  {"expect":{"view.Tick":2,"view.Paused":true,"view.ConfigRevision":1,"view.Rule.fog":0}}]}
JSON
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
  cat > wrong.json <<'JSON'
{"version":3,"tick":89,"steps":[{"expect":{"view.Tick":90}}]}
JSON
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
