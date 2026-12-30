#!/bin/bash
set -euo pipefail
if [[ "$#" -gt 0 ]]; then
  echo 'Usage: Tools/sign.sh'
  echo 'Sign the approved Stage and compare the signed copies.'
  [[ "$#" == 1 && ( "$1" == -h || "$1" == --help ) ]] && exit 0
  exit 2
fi
cd "$(dirname "$0")/.."
# Refuse before copying or signing, even on standalone invocation.
./Tools/python.sh -B - <<'PY'
from pathlib import Path
import sys
root = Path.cwd().parent
sys.path.insert(0, str(root/".agents/skills/crossing-release/scripts"))
import release
release.check_unsigned_stage(root)
PY
# Code sign away from the File Provider folder. Finder can otherwise add
# metadata between the native framework and outer application signatures.
scratch="$(mktemp -d "${TMPDIR:-/tmp}/crossing-sign.XXXXXXXX")"
trap '/bin/rm -rf -- "$scratch"' EXIT
app="$scratch/The Crossing.app"
ditto --noextattr --norsrc "Builds/Stage/The Crossing.app" "$app"
mkdir -p "$app/Contents/Helpers"
cp Builds/Host/CrossingServer "$app/Contents/Helpers/"
# Local review builds opened from Finder use the macOS performance overlay.
# Apply before signing. Direct batch players do not use Launch Services.
./Tools/review-hud.sh "$(cd -P "$scratch" && pwd -P)/The Crossing.app"
for item in "$app"/Contents/Frameworks/*.dylib "$app"/Contents/PlugIns/*.bundle "$app/Contents/Helpers/CrossingServer"; do
  codesign --force --sign - "$item"
done
codesign --force --sign - "$app"
codesign --verify --strict --deep "$app"
ditto --noextattr --norsrc "$app" "Builds/Stage/The Crossing.app"
codesign --verify --deep "Builds/Stage/The Crossing.app"
./Tools/python.sh ../.agents/skills/crossing-release/scripts/release.py signed "$(cd .. && pwd -P)" "$(cd "$scratch" && pwd -P)"
file "$app/Contents/MacOS/The Crossing"
grep -E 'Crossing built|error CS|Shader error' Logs/build.log
