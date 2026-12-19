#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")"
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec python3 isolation.py ./run-comparison.sh "$@"
fi
python3 isolation.py owned
if [[ "${1:-}" == --batch || "${1:-}" == --scorecard ]]; then
  tool="${1#--}"
  shift
  exec python3 "../Crossing/Diagnostics/$tool.py" "$@"
fi
if [[ "${1:-}" == --verify-diagnostics ]]; then
  shift
  exec python3 ../Crossing/Diagnostics/verify.py "$@"
fi
if [[ "${1:-}" == --diagnostics ]]; then
  shift
  exec python3 ../Crossing/Diagnostics/runner.py "$@"
fi
if [[ "${1:-}" == --watch ]]; then
  shift
  exec python3 ../Crossing/Tools/watch.py "$@"
fi
if [[ "${1:-}" == --crossing ]]; then
  shift
  exec python3 ../Crossing/Tools/measure.py "$@"
fi
if [[ ! -f package.json ]]; then
  echo 'Usage: ./benchmark/run-comparison.sh --crossing --help' >&2
  exit 2
fi
mkdir -p logs matched/{three,unity,unreal}
exec > >(tee logs/matched-run) 2>&1
npm run check
cmp finish.hlsl Unity/Assets/Resources/Finish.hlsl
for source in matched.bin art/Atlas.png finish.hlsl; do shasum -a 256 "$source"; done
run_unity() {
  python3 isolation.py check "Unity${1:-}"
  MERIDIAN_ROOT="$PWD" ./build/Meridian.app/Contents/MacOS/Meridian -batchmode -screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -logFile "$PWD/logs/parity-unity" >logs/parity-stdout 2>&1
  if grep -Eq 'Exception|Shader error' logs/parity-unity; then exit 1; fi
}
if [[ "${1:-}" == --preview ]]; then
  node run.ts --preview
  PREVIEW_ONLY=1 run_unity -preview
  ./run-unreal.sh --preview
  .venv/bin/python compare.py --images
  exit
fi
.venv/bin/python compare.py --images
export PREVIEW_ONLY=0
node run.ts
date -u '+%FT%TZ Three.js exited'
run_unity
grep -q 'MERIDIAN FINISHED' logs/parity-unity
date -u '+%FT%TZ Unity exited'
./run-unreal.sh
date -u '+%FT%TZ Unreal exited'
python3 isolation.py check finished
.venv/bin/python compare.py
node verify-viewer.mjs
python3 isolation.py check closed-preview
cp logs/matched-run matched/run.txt
grep "MERIDIAN FRAME" logs/parity-ue >> matched/run.txt
