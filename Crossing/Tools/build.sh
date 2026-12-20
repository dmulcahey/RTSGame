#!/bin/bash
set -euo pipefail
if [[ "$#" -gt 0 ]]; then
  echo 'Usage: Tools/build.sh'
  echo 'Build, check and sign the local Stage player.'
  [[ "$#" == 1 && ( "$1" == -h || "$1" == --help ) ]] && exit 0
  exit 2
fi
cd "$(dirname "$0")/.."
# A Stage build always needs the Editor. Reject missing ownership access
# before queuing the host build or creating a staging destination.
./Tools/python.sh -B ../benchmark/isolation.py preflight editor
# Serialize this build destination while each stage queues independently.
# Exec into the pinned interpreter so interruption always releases the guard.
exec ./Tools/python.sh -B - <<'PY'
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
./Tools/check.sh | tee Logs/checks.log
./Tools/pointer.sh
./Tools/editor.sh build
./Tools/python.sh ../benchmark/isolation.py --resource light --wait 600 ./Tools/sign.sh
"""
    os.set_inheritable(lock.fileno(), True)
    os.execl('/bin/bash', 'bash', '-c', script)
PY
