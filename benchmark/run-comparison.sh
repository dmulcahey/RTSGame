#!/bin/bash
set -euo pipefail
cd -P "$(dirname "$0")"
python="$PWD/../Crossing/Tools/python.sh"
case "${1:-}" in
  -h|--help)
    echo 'Usage: run-comparison.sh [--preview]'
    echo '       run-comparison.sh --calibrate --help'
    echo '       run-comparison.sh --mesh SLOT run|measure COMMAND [ARG ...]'
    echo '       run-comparison.sh --mesh SLOT run --resource CLASS COMMAND [ARG ...]'
    echo '       run-comparison.sh --batch|--scorecard|--verify-diagnostics|--diagnostics|--watch|--crossing [ARG ...]'
    echo 'Long diagnostics need --purpose official after the mode on sealed release inputs.'
    exit 0;;
esac
if [[ "${1:-}" == --calibrate ]]; then
  shift
  exec "$python" ../Crossing/Tools/calibrate.py "$@"
fi
# Watch prepares and verifies the case outside the player reservation.
if [[ "${1:-}" == --watch ]]; then
  shift
  export CROSSING_WATCH_WRAPPER=1
  exec "$python" ../Crossing/Tools/watch.py "$@"
fi
case "${1:-}" in
  --batch|--diagnostics|--verify-diagnostics)
    # Resolve saved plans, worker arguments and release purpose before
    # requesting the exclusive measurement window. Never infer a commission.
    case "$1" in
      --batch) tool=batch ;;
      --diagnostics) tool=runner ;;
      --verify-diagnostics) tool=verify ;;
    esac
    shift
    export CROSSING_DIAGNOSTIC_WRAPPER=1
    exec "$python" "../Crossing/Diagnostics/$tool.py" "$@";;
esac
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
  resource=measure
  if [[ "$mode" == run ]]; then
    resource=blender
    if [[ "${4:-}" == --resource ]]; then
      resource="${5:-}"
      case "$resource" in
        light|managed|native|editor|player|blender|gpu) ;;
        *) echo 'Unknown functional mesh resource' >&2; exit 2;;
      esac
      [[ -n "${6:-}" ]] || { echo 'Expected mesh command' >&2; exit 2; }
    fi
  fi
  if [[ -z "${MERIDIAN_OWNER:-}" || "${MERIDIAN_OWNER:-}" == "${MERIDIAN_WORKLOAD_PID:-}" ]]; then
    unset MERIDIAN_WORKLOAD_PID
    exec "$python" isolation.py --resource "$resource" --wait 1800 --project "$(cd -P "../$slot" && pwd)" ./run-comparison.sh "$@"
  fi
  "$python" isolation.py owned "$resource" --project "$(cd -P "../$slot" && pwd)"
  shift 3
  if [[ "$mode" == run && "${1:-}" == --resource ]]; then shift 2; fi
  isolation="$PWD/isolation.py"
  cd -P "../$slot/Crossing"
  export DOTNET_CLI_HOME="$PWD/Builds/Tools" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_NOLOGO=1
  "$python" -B "$isolation" check start-mesh-preview
  if [[ "$mode" == measure ]]; then
    "$python" -B "$isolation" check before-offscreen
  fi
  status=0
  if [[ -n "${MERIDIAN_JOB_WORKERS:-}" && ( "$resource" == player || "$resource" == gpu ) ]]; then
    for option in "$@"; do
      if [[ "$option" == -batchmode ]]; then
        set -- "$@" -job-worker-count "$MERIDIAN_JOB_WORKERS"
        break
      fi
    done
  elif [[ -n "${MERIDIAN_JOB_WORKERS:-}" && "$resource" == blender ]]; then
    # Atlas preflight prepares its Blender argv before acquiring this slot.
    # Only change engine options, never the Python script's arguments.
    background=0
    for ((i=1; i<=$#; i++)); do
      case "${!i}" in
        --background) background=1 ;;
        -t|--threads)
          if (( background )); then
            set -- "${@:1:i}" "$MERIDIAN_JOB_WORKERS" "${@:i+2}"
            break
          fi ;;
        --python)
          if (( background )); then
            set -- "${@:1:i-1}" -t "$MERIDIAN_JOB_WORKERS" "${@:i}"
          fi
          break ;;
      esac
    done
  fi
  # A mesh reservation alone does not sample the child. Atlas already
  # uses owned-player inside its private HOME. A direct game needs the
  # same monitor, including when this is an exclusive measurement.
  if [[ "${1##*/}" == "The Crossing" ]]; then
    set -- "$python" -B "$isolation" owned-player "$@"
  fi
  "$@" || status=$?
  post=0
  if [[ "$mode" == measure ]]; then
    "$python" -B "$isolation" check after-offscreen || post=$?
  fi
  "$python" -B "$isolation" check end-mesh-preview || post=$?
  exit "$((status ? status : post))"
fi
# Timing, diagnostics and benchmark scorecards get the whole measurement window.
# Preview renders without timing still share the GPU budget.
resource=measure
if [[ "${1:-}" == --preview ]]; then resource=gpu; fi
if [[ -z "${MERIDIAN_OWNER:-}" || "${MERIDIAN_OWNER:-}" == "${MERIDIAN_WORKLOAD_PID:-}" ]]; then
  # A comparison window reserves the machine. Its timing children still
  # need a measurement lease that drains any independent functional jobs.
  unset MERIDIAN_WORKLOAD_PID
  exec "$python" isolation.py --resource "$resource" --wait 1800 ./run-comparison.sh "$@"
fi
"$python" isolation.py owned "$resource"
if [[ "${1:-}" == --scorecard ]]; then
  shift
  exec "$python" ../Crossing/Diagnostics/scorecard.py "$@"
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
  set -- -batchmode -screen-fullscreen 0 -screen-width 1920 -screen-height 1080 -logFile "$PWD/logs/parity-unity"
  if [[ "$resource" == gpu && -n "${MERIDIAN_JOB_WORKERS:-}" ]]; then
    set -- "$@" -job-worker-count "$MERIDIAN_JOB_WORKERS"
  fi
  MERIDIAN_ROOT="$PWD" ./build/Meridian.app/Contents/MacOS/Meridian "$@" >logs/parity-stdout 2>&1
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
