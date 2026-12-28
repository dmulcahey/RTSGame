#!/bin/bash
set -euo pipefail
if [[ $# -gt 0 && ( $# != 2 || "${1:-}" != --openings || "${2:-}" != /* ) ]]; then
  echo 'Usage: Tools/build.sh [--openings /absolute/path/to/suites/receipt.json]'
  echo 'Build, check and sign Stage. Verified private packages include the offscreen lifecycle test.'
  [[ "$#" == 1 && ( "$1" == -h || "$1" == --help ) ]] && exit 0
  exit 2
fi
cd "$(dirname "$0")/.."
./Tools/python.sh -B Tools/workspace.py check-stage-library >/dev/null
# A Stage build always needs the Editor. Reject missing ownership access
# before queuing the host build or creating a staging destination.
./Tools/python.sh -B ../benchmark/isolation.py preflight editor
./Tools/python.sh -B Tools/toolchain.py editor >/dev/null
# Serialize this build destination while each stage queues independently.
# Exec into the pinned interpreter so interruption always releases the guard.
exec ./Tools/python.sh -B - "$@" <<'PY'
import fcntl
import os
from pathlib import Path
import sys

for folder in ('Logs', 'Builds/Stage', 'Builds/Tools'):
    Path(folder).mkdir(parents=True, exist_ok=True)
with open('Builds/Tools/stage.lock', 'a') as lock:
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        sys.exit("Another Stage build is using this project")
    script = """set -euo pipefail
./Tools/host.sh >Logs/server-build.log
./Tools/check.sh "$@" | tee Logs/checks.log
./Tools/editor.sh build
if [[ "${CROSSING_VERIFY_PACKAGE:-0}" == 1 || -f ../.crossing-source.json ]]; then
  proof="$(mktemp -d /private/tmp/crossing-stage-proof.XXXXXXXX)"
  echo "Stage evidence $proof"
  CROSSING_VERIFY_PACKAGE=1 ./Tools/python.sh ../benchmark/isolation.py --resource light --wait 600 ./Tools/sign.sh | tee "$proof/sign.log"
  ./Tools/python.sh -B Tools/stage_smoke.py --build-log "$proof/sign.log" --out "$proof/smoke"
else
  ./Tools/python.sh ../benchmark/isolation.py --resource light --wait 600 ./Tools/sign.sh
fi
"""
    os.set_inheritable(lock.fileno(), True)
    os.execl('/bin/bash', 'bash', '-c', script, 'stage', *sys.argv[1:])
PY
