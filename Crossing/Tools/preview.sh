#!/bin/bash
set -euo pipefail
if [[ "${1:-}" == --help || "${1:-}" == -h ]]; then
  echo 'Usage: Tools/preview.sh [REVIEW_ARGUMENTS...]  (display required, use offscreen Watch for diagnostics)'
  exit 0
fi
cd "$(dirname "$0")/.."
app="Builds/Stage/The Crossing.app/Contents/MacOS/The Crossing"
[[ -f "$app" && ! -L "$app" && -x "$app" ]] || { echo "Missing playable build. Build this configuration first." >&2; exit 2; }
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec ./Tools/python.sh ../benchmark/isolation.py --resource player --wait 600 ./Tools/preview.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned player
./Tools/python.sh ../benchmark/isolation.py check crossing-preview
trap './Tools/python.sh ../benchmark/isolation.py check crossing-exit-preview' EXIT
if [[ -n "${MERIDIAN_JOB_WORKERS:-}" ]]; then
  set -- -job-worker-count "$MERIDIAN_JOB_WORKERS" "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned-player "$app" \
  -screen-fullscreen 0 -screen-width 1440 -screen-height 810 -logFile "$PWD/Logs/preview.log" -crossing-review -capture-sdr "$@"
if grep -E 'Exception|Shader error|Error:|timed out|stripped from the build' Logs/preview.log; then exit 1; fi
grep -E 'RESCUE VERIFIED|AUDIO VERIFIED|RIVER CAPTURE|LIGHT CHECK|ORDER PROOF acknowledged' Logs/preview.log
