#!/bin/bash
set -euo pipefail
if [[ "${1:-}" == --help || "${1:-}" == -h ]]; then
  echo 'Usage: Tools/playtest.sh check|controls|water|water-live|verify|relay|ridge|first|stage|final  (foreground)'
  exit 0
fi
cd "$(dirname "$0")/.."
args=(-screen-fullscreen 0 -screen-height 810 -screen-width 1440)
case "${1:-}" in
  check) folder="Stage"; args=(-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -crossing-click-check);;
  controls) folder="Controls"; args=(-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -crossing-click-check);;
  water) folder="Water"; args=(-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -crossing-click-check);;
  water-live) folder="Water";;
  verify) folder="Release"; args=(-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -crossing-click-check);;
  relay) folder="Relay"; args=(-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -crossing-click-check);;
  ridge) folder="Ridge"; args=(-screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -crossing-click-check);;
  first) folder="First Play";;
  stage) folder="Stage";;
  final) folder="Release";;
  *) echo 'Choose check, controls, water, water-live, verify, relay, ridge, first, stage or final' >&2; exit 1;;
esac
[[ -x "Builds/$folder/The Crossing.app/Contents/MacOS/The Crossing" ]] || { echo "Missing playable build. Build this configuration first." >&2; exit 2; }
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec ./Tools/python.sh ../benchmark/isolation.py --resource player --wait 600 ./Tools/playtest.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned player
./Tools/python.sh ../benchmark/isolation.py check start-playing-preview
trap './Tools/python.sh ../benchmark/isolation.py check finished-playing-preview' EXIT
if [[ -n "${MERIDIAN_JOB_WORKERS:-}" ]]; then
  args+=(-job-worker-count "$MERIDIAN_JOB_WORKERS")
fi
./Tools/python.sh ../benchmark/isolation.py owned-player \
  "Builds/$folder/The Crossing.app/Contents/MacOS/The Crossing" "${args[@]}" \
  -logFile "$PWD/Logs/manual-$1.log" >"Logs/manual-$1-stdout.log" 2>&1
