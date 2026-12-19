#!/bin/bash
set -euo pipefail
cd -P "$(dirname "$0")"
python="$PWD/../Crossing/Tools/python.sh"
case "${1:-}" in
  -h|--help)
    echo 'Usage: run-comparison.sh [--preview]'
    echo '       run-comparison.sh --mesh SLOT run|measure COMMAND [ARG ...]'
    echo '       run-comparison.sh --batch|--scorecard|--verify-diagnostics|--diagnostics|--watch|--crossing [ARG ...]'
    exit 0;;
esac
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec "$python" isolation.py ./run-comparison.sh "$@"
fi
"$python" isolation.py owned
if [[ "${1:-}" == --mesh ]]; then
  # Match the isolated Atlas operator. A slot is a direct child of the
  # wrapper's project root, never a path or an alias to the live project.
  slot="${2:-}"
  mode="${3:-}"
  if [[ ! "$slot" =~ ^[a-zA-Z0-9_-]+$ || ! -d "../$slot/Crossing" ||
        -L "../$slot" || -L "../$slot/Crossing" ||
        ( "$mode" != run && "$mode" != measure ) || -z "${4:-}" ]]; then
    echo 'Usage: run-comparison.sh --mesh SLOT run|measure COMMAND [ARG ...]' >&2
    exit 2
  fi
  shift 3
  isolation="$PWD/isolation.py"
  cd -P "../$slot/Crossing"
  export DOTNET_CLI_HOME="$PWD/Builds/Tools" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_NOLOGO=1
  "$python" -B "$isolation" check start-mesh-preview
  if [[ "$mode" == measure ]]; then
    "$python" -B "$isolation" check before-offscreen
  fi
  status=0
  "$@" || status=$?
  post=0
  if [[ "$mode" == measure ]]; then
    "$python" -B "$isolation" check after-offscreen || post=$?
  fi
  "$python" -B "$isolation" check end-mesh-preview || post=$?
  exit "$((status ? status : post))"
fi
if [[ "${1:-}" == --batch || "${1:-}" == --scorecard ]]; then
  tool="${1#--}"
  shift
  exec "$python" "../Crossing/Diagnostics/$tool.py" "$@"
fi
if [[ "${1:-}" == --verify-diagnostics ]]; then
  shift
  exec "$python" ../Crossing/Diagnostics/verify.py "$@"
fi
if [[ "${1:-}" == --diagnostics ]]; then
  shift
  exec "$python" ../Crossing/Diagnostics/runner.py "$@"
fi
if [[ "${1:-}" == --watch ]]; then
  shift
  exec "$python" ../Crossing/Tools/watch.py "$@"
fi
if [[ "${1:-}" == --crossing ]]; then
  shift
  exec "$python" ../Crossing/Tools/measure.py "$@"
fi
if [[ ! -f package.json || ( $# -gt 0 && ( "$1" != --preview || $# -ne 1 ) ) ]]; then
  echo 'Usage: run-comparison.sh --crossing --help or --mesh SLOT run|measure COMMAND [ARG ...]' >&2
  exit 2
fi
mkdir -p logs matched/{three,unity,unreal}
exec > >(tee logs/matched-run) 2>&1
npm run check
cmp finish.hlsl Unity/Assets/Resources/Finish.hlsl
for source in matched.bin art/Atlas.png finish.hlsl; do shasum -a 256 "$source"; done
run_unity() {
  "$python" isolation.py check "Unity${1:-}"
  MERIDIAN_ROOT="$PWD" ./build/Meridian.app/Contents/MacOS/Meridian -batchmode -screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -logFile "$PWD/logs/parity-unity" >logs/parity-stdout 2>&1
  if grep -Eq 'Exception|Shader error' logs/parity-unity; then exit 1; fi
}
if [[ "${1:-}" == --preview ]]; then
  node run.ts --preview
  PREVIEW_ONLY=1 run_unity -preview
  ./run-unreal.sh --preview
  "$python" --benchmark compare.py --images
  exit
fi
"$python" --benchmark compare.py --images
export PREVIEW_ONLY=0
node run.ts
date -u '+%FT%TZ Three.js exited'
run_unity
grep -q 'MERIDIAN FINISHED' logs/parity-unity
date -u '+%FT%TZ Unity exited'
./run-unreal.sh
date -u '+%FT%TZ Unreal exited'
"$python" isolation.py check finished
"$python" --benchmark compare.py
node verify-viewer.mjs
"$python" isolation.py check closed-preview
cp logs/matched-run matched/run.txt
grep "MERIDIAN FRAME" logs/parity-ue >> matched/run.txt
