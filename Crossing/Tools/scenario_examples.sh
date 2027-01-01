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
"$scenario" list > "$cases/selectors.txt"
# Compare the compiled catalogues before running recorded branches.
"$scenario" list --json > "$cases/selectors.json"
python="$PWD/Tools/python.sh"
"$python" -B - "$cases" <<'PY'
from pathlib import Path
import sys
sys.path.insert(0, str(Path.cwd() / "Tools"))
import checks
import scenario

with scenario.prepare(no_build=True) as (assembly, _):
    checks.admit_examples(Path(sys.argv[1]), assembly)
PY
# Exercise direct suite dispatch. BOARD_LIBRARY runs under its own provider.
"$scenario" suite WATCH_READBACK | tee "$cases/suite.log"
# The checkout reader verifies the current typed completion and delegate.
test -s "$cases/suite.log"
if "$scenario" suite UNKNOWN_WALKTHROUGH_CASE > "$cases/invalid-suite.log" 2>&1; then exit 1; fi
grep -Fq 'Unknown scenario suite' "$cases/invalid-suite.log"
"$scenario" rules --key capacity --output "$cases/control.txt" > "$cases/capacity.json"
"$scenario" rules --rules "$cases/control.txt" > "$cases/rules.json"
"$scenario" local-settings > "$cases/device.json"
printf '%s\n' 'qualityFloor=90' 'previewMs=1200' > "$cases/local.txt"
"$scenario" local-settings --batch 1 --file "$cases/local.txt" > "$cases/effective.json"
# Preserve the original production capture across periodic checkpoints.
# Subsequent forks use the exact checkout input.
"$scenario" record --seed 68231 --starts 7 --ticks 300 --rules "$cases/control.txt" --output "$cases/produced-watch.rcm" > "$cases/produced-watch.json"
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
"$scenario" record --solo 1 --rules "$cases/control.txt" --seed 68231 --starts 0 --ticks 3 --output "$cases/produced-solo.rcm" > "$cases/produced-solo.json"
"$scenario" run "$cases/admin.json" "$cases/solo.rcm" --output "$cases/edited"

# Query the effect of a single ordinary Rally command on the same checkout
# Solo recording. The original worker position supplies the expected RallyX.
cat > "$cases/rally.json" <<'JSON'
{"version":3,"tick":1,"perspective":0,
 "actors":{"base":{"kind":"Base","seat":0},"worker":{"kind":"Worker","seat":0,"index":0}},
 "steps":[{"expect":{"view.Tick":1,"base.RallyX":0}},
          {"remember":{"x":"worker.X","y":"worker.Y"}},
          {"order":{"action":"Rally","unit":"base","x":"$x","y":"$y"}},
          {"expect":{"view.Tick":1,"base.RallyX":"$x","base.RallyY":"$y"}}]}
JSON
"$scenario" replay "$cases/solo.rcm" --case "$cases/rally.json" > "$cases/rally-opening.json"
"$scenario" run "$cases/rally.json" "$cases/solo.rcm" --output "$cases/rally"
set -- "$cases/rally/regressions"/run-*/history.rcm
test "$#" -eq 1
test -f "$1"
rally_history="$1"
actor="$("$python" -B - "$cases/rally-opening.json" <<'PY'
import json
import sys

with open(sys.argv[1]) as source:
    print(json.load(source)["cursor"]["actors"]["base"]["id"])
PY
)"
replay_why() {
  "$scenario" replay "$rally_history" --why "$actor" --from 1 --at 1 --change first "$@"
}
replay_why --seat 0 --field RallyX > "$cases/why-owner.json"
replay_why --seat 1 --field RallyX > "$cases/why-other-seat.json"
replay_why --seat 0 --field RallyX --inputs 0 > "$cases/why-before-rally.json"
if replay_why --seat 0 --field InvalidField > "$cases/why-invalid.json" 2> "$cases/why-invalid.log"; then
  status=0
else
  status=$?
fi
printf '{"status":%d}\n' "$status" > "$cases/why-invalid-status.json"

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
all="$cases/retry-all"
if "$scenario" batch --retry "$receipt" --out "$all"; then exit 1; else test "$?" -eq 1; fi
for attempt in "$cases/failed" "$new" "$all"; do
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

"$scenario" --help > "$cases/help.txt"
grep -Fq 'batch --out NEW_FOLDER' "$cases/help.txt"

# 8. Exercise the staged CLI shapes with bounded ordinary workloads.
# Use the paired deployment that also exercises packed reacquisition.
# The full eight-seat crossfire control lives in ActiveRosterChecks.
for kind in active combined movement renewal; do
  case "$kind" in
    active) args=(--active-roster 256 --ticks 3 --crossfire 1) ;;
    combined) args=(--combined-roster 258 --shares 129,129 --ticks 3 --crossfire 1) ;;
    movement) args=(--movement-roster 100) ;;
    renewal) args=(--renewal-roster 256 --ticks 160) ;;
  esac
  "$scenario" record --participants 2 "${args[@]}" --output "$cases/$kind.rcm" > "$cases/$kind.json"
done
"$scenario" verify "$cases/active.rcm" --fresh-ai 1 > "$cases/verify-active.json"
"$scenario" verify "$cases/combined.rcm" --combined-roster 258 --shares 129,129 > "$cases/verify-combined.json"
"$scenario" verify "$cases/movement.rcm" --movement-roster 100 > "$cases/verify-movement.json"
"$scenario" verify "$cases/renewal.rcm" --renewal-roster 256 --fresh-ai 1 > "$cases/verify-renewal.json"
"$scenario" record --seed 68231 --starts 0 --ticks 15 --stage-unit CU-Cradle,CU-Ward --output "$cases/staged.rcm" > "$cases/staged.json"
"$scenario" verify "$cases/staged.rcm" > "$cases/verify-staged.json"
cat > "$cases/staged-subjects.json" <<'JSON'
{"version":3,"tick":15,"perspective":0,"actors":{"cradle":{"kind":"Cradle","seat":0},"ward":{"kind":"Ward","seat":0}},
 "steps":[{"expect":{"view.Tick":15,"cradle.Seat":0,"ward.Seat":0}}]}
JSON
"$scenario" run "$cases/staged-subjects.json" "$cases/staged.rcm" --output "$cases/staged-proof"

# 9. Use a real seat-0 stop of the same synthetic recording for position tools.
"$scenario" replay "$cases/game.rcm" --case "$cases/clock.json" > "$cases/seat-stop.json"
positions=("$python" -B "$PWD/Tools/positions.py")
"$python" -B - "$cases" <<'PY'
import hashlib
import json
from pathlib import Path
import subprocess
import sys

root = Path(sys.argv[1])
sys.path.insert(0, str(Path.cwd() / "Tools"))
import checks
import scenario


def read(name):
    return json.loads((root / (name + ".json")).read_bytes())


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def check(condition, message):
    if not condition:
        raise ValueError(message)


capacity, rules = read("capacity"), read("rules")
check([row["key"] for row in capacity["fields"]] == ["capacity"] and
      [row for row in rules["fields"] if row["key"] == "capacity"] == capacity["fields"] and
      rules["digest"] == capacity["digest"] == read("produced-watch")["rules"],
      "Rule selection, exported preset or recorded rules changed")
device, effective = read("device"), read("effective")
values = {row["key"]: row["value"] for row in effective["fields"]}
check(device["batch"] is False and effective["batch"] is True and
      (values["qualityFloor"], values["previewMs"]) == (90, 1200),
      "Local settings invocation lost the requested overrides")
original_path = root / "failed/receipt.json"
original = read("failed/receipt")
all_retry_path = root / "retry-all/receipt.json"
all_retry = read("retry-all/receipt")
_, rows = scenario.reference(all_retry_path, all_retry["target"])
row, = rows
original_row, = original["results"]
check(all_retry["prior"] == dict(path=str(original_path), sha256=sha(original_path), mode="retry-all") and
      all_retry["assembly"] == original["assembly"] and row["key"] == original_row["key"] == "wrong-tick" and
      row["args"] == original_row["args"] and row["status"] == original_row["status"] == 2 and
      row["error"] == original_row["error"] and "view.Tick expected eq 90, actual 89" in row["error"],
      "Retry-all changed the intended failed assertion or input")
check(read("produced-solo")["Solo"] is True and read("produced-solo")["EndTick"] == 3 and
      read("produced-watch")["Solo"] is False and read("produced-watch")["EndTick"] == 300,
      "Record and Solo reached the wrong route or cursor")
for name, mode, population in (("active", "fresh-ai", 258), ("combined", "combined-roster", 258),
                               ("movement", None, None), ("renewal", "renewal-fresh-ai", None)):
    reference = read(name + ".rcm")
    result = read("verify-" + name)
    check(read(name)["Staged"] is True and result["sourceSha256"] == reference["sourceSha256"] ==
          sha(root / (name + ".rcm")), "Wrong staged recording for " + name)
    if mode:
        check(result["verification"] == mode and
              result["referenceSha256"] == sha(root / (name + ".rcm.json")),
              "Wrong verification mode or companion for " + name)
    else:
        check(result == reference and result["kind"] == "movement" and result["active"] == 100,
              "Missing movement reference or matched replay")
    if population is not None:
        check(result["opening"] == population and result["seats"] == 2 and result["active"] == 256 and
              result["endTick"] - result["startTick"] == 3, "Wrong roster workload")
check(read("staged") == read("verify-staged") and read("staged")["Staged"] is True and
      read("staged")["EndTick"] == 15, "Wrong unit inspection recording")
stop = read("seat-stop")
check(stop["cursor"]["pov"] == 0 and stop["cursor"]["tick"] == 89 and stop["original"]["Staged"] is False,
      "Position fixture lost its permitted viewer or intended tick")
sequence = root / "sequence.json"
sequence.write_text(json.dumps(dict(version=1, expected=["stop"],
                                    shots=[dict(name="stop", action="seek", camera="home", cursor=stop)])))
item = dict(key="checkout-stop", purpose="Checkout seat replay", workload="Ticks 87–89",
            assertions=["Preserve the seat and exact cursor"], requires=["scenario replay"], replay="game.rcm", staged=False,
            receipt=sequence.name, receiptSha256=sha(sequence), shot="stop")
(root / "position.json").write_text(json.dumps(dict(version=1, positions=[item])))
(root / "game.sha256").write_text(sha(root / "game.rcm"))
for name in ("produced-watch", "produced-solo"):
    (root / (name + ".sha256")).write_text(sha(root / (name + ".rcm")))
PY
for name in produced-watch produced-solo; do
  other=produced-watch
  if [[ "$name" == "$other" ]]; then other=produced-solo; fi
  CROSSING_MENU_REPLAY_SHA256="$(cat "$cases/$name.sha256")" \
    "$scenario" verify "$cases/$name.rcm" > "$cases/verify-$name.json"
  if CROSSING_MENU_REPLAY_SHA256="$(cat "$cases/$other.sha256")" \
       "$scenario" verify "$cases/$name.rcm" > "$cases/refuse-$name.log" 2>&1; then exit 1; fi
  grep -Fq 'Changed menu recording before replay' "$cases/refuse-$name.log"
done
CROSSING_MENU_REPLAY_SHA256="$(cat "$cases/game.sha256")" \
  "$scenario" verify "$cases/game.rcm" > "$cases/menu-replay.json"
cmp -s "$cases/branches/history/output.log" "$cases/menu-replay.json"
if CROSSING_MENU_REPLAY_SHA256="$(printf '%064d' 0)" \
  "$scenario" verify "$cases/game.rcm" > "$cases/refuse-menu.log" 2>&1; then exit 1; fi
grep -Fq 'Changed menu recording before replay' "$cases/refuse-menu.log"
"${positions[@]}" "$cases/position.json" --watch-plan > "$cases/watch-plan.json"
"${positions[@]}" "$cases/position.json" --find 'seat replay' --verify "$cases/position-proof" > "$cases/verified-position.json"
"${positions[@]}" "$cases/position.json" checkout-stop --extract "$cases/extraction" --lead 2 > "$cases/extracted-position.json"
if "${positions[@]}" "$cases/position.json" --find 'not in this index' > "$cases/missing-position.log" 2>&1; then
  exit 1
fi
grep -Fq 'Unknown, repeated or unmatched position' "$cases/missing-position.log"
"$python" -B - "$cases" <<'PY'
import json
from pathlib import Path
import sys

root = Path(sys.argv[1])
plan, verified, extracted = [
    json.loads((root / (name + ".json")).read_bytes())
    for name in ("watch-plan", "verified-position", "extracted-position")
]
if (plan["expected"] != ["checkout-stop"] or plan["cases"] != [
        dict(key="checkout-stop", replay=str(root / "game.rcm"), sequence=str(root / "sequence.json"))]):
    raise ValueError("Watch planning omitted or substituted the synthetic stop")
if [row["key"] for row in verified["positions"]] != ["checkout-stop"] or not verified["verifiedReplay"]["sha256"]:
    raise ValueError("Missing exact position replay")
work = extracted["verifiedReplay"]
if (work["full"]["outputs"] != work["extracted"]["outputs"] or
        (work["full"]["outputs"]["from"], work["full"]["outputs"]["tick"], work["full"]["outputs"]["seat"]) != (87, 89, 0)):
    raise ValueError("The extracted position did not preserve the requested seat and interval")
PY
