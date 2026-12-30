#!/bin/bash
set -euo pipefail
if [[ "$#" -gt 0 ]]; then
  echo 'Usage: Tools/sign.sh'
  echo 'Sign the approved Stage and compare the signed copies.'
  [[ "$#" == 1 && ( "$1" == -h || "$1" == --help ) ]] && exit 0
  exit 2
fi
cd -P "$(dirname "$0")/.."
exec ./Tools/python.sh -B - <<'PY'
import os
from pathlib import Path
import subprocess
import sys

root = Path.cwd().parent
sys.path.insert(0, str(root / ".agents/skills/crossing-release/scripts"))
import release

os.umask(0o077)
try:
    lock = release.stage_guard.inherited_descriptor()
    os.environ.pop(release.stage_guard.INHERITED, None)
    release.sign_stage(root, inherited_lock=lock, receipt_stream=sys.stdout)
except (OSError, ValueError, KeyError, subprocess.SubprocessError) as error:
    raise SystemExit(f"Stage signing: {error}") from None
PY
