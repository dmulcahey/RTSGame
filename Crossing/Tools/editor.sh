#!/bin/bash
set -euo pipefail
cd -P "$(dirname "$0")/.."
case "${1:-}" in
  diagnostics) [[ "$#" == 1 || ( "$#" == 2 && -z "${MERIDIAN_OWNER:-}" ) ]] || { echo 'Worker trial requires a fresh diagnostic build' >&2; exit 2; };;
  import|build) [[ "$#" == 1 ]] || { echo 'Unexpected Editor arguments' >&2; exit 2; };;
  pipeline) ;;
  *)
    echo "Usage: Tools/editor.sh import|pipeline [serve|check|test FILTER|test-role ROLE [ClassName.MethodName ...]]|build|diagnostics [WORKERS]"
    [[ "${1:-}" == --help || "${1:-}" == -h ]] && exit 0
    exit 2;;
esac
if [[ "$1" == build ]]; then
  if [[ -z "${CROSSING_STAGE_LOCK_FD+x}" ]]; then
    exec ./Tools/python.sh -B Tools/stage_guard.py editor
  fi
  ./Tools/python.sh -B Tools/stage_guard.py editor
fi
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  ./Tools/python.sh -B ../benchmark/isolation.py preflight editor
  operation=editor
  if [[ "$1" == pipeline ]]; then operation=pipeline; fi
  ./Tools/python.sh -B Tools/toolchain.py "$operation" >/dev/null
  if [[ "$1" == build || "$1" == diagnostics ]]; then
    ./Tools/pointer.sh --check 2>/dev/null || ./Tools/pointer.sh
  fi
  if [[ -f Directory.Build.targets || -e Rules/RidgeScale.json ]]; then ./Tools/python.sh -B Tools/projections.py; fi
  # Reuse Roslyn receipts on an existing matching import. The first import
  # supplies these references, so it cannot depend on a previous one.
  if [[ "$1" != import && -d Library/ScriptAssemblies ]]; then
    targets=(--target editor)
    if [[ "$1" == build ]]; then targets+=(--target client); fi
    if [[ "$1" == diagnostics ]]; then targets+=(--target diagnostic-client); fi
    ./Tools/check.sh preflight --wait 5400 "${targets[@]}" >&2
  fi
  admission=(--resource editor --wait 5400 --timeout 2700)
  if [[ "$1" == diagnostics && "$#" == 2 ]]; then
    admission+=("--diagnostic-workers=$2")
    set -- diagnostics
  fi
  exec ./Tools/python.sh -B ../benchmark/isolation.py "${admission[@]}" ./Tools/editor.sh "$@"
fi
./Tools/python.sh -B ../benchmark/isolation.py owned editor
./Tools/python.sh -B ../benchmark/isolation.py check crossing-editor-preview
if [[ -f Directory.Build.targets || -e Rules/RidgeScale.json ]]; then ./Tools/python.sh -B Tools/projections.py; fi
mkdir -p Logs Builds
# Unity removes an orphaned .meta on first import. Keep the tracked GUID for a
# later native build, restoring only the file the Editor actually removed.
plugin=Assets/Plugins/CrossingWindow.bundle
if [[ ! -e "$plugin" && -f "$plugin.meta" && ! -L "$plugin.meta" ]]; then
  metadata="$(cat "$plugin.meta" && printf '.')"
  restore_plugin_meta() {
    if [[ ! -e "$plugin.meta" && ! -L "$plugin.meta" ]]; then
      (set -C; printf '%s' "${metadata%.}" > "$plugin.meta")
    fi
  }
  trap restore_plugin_meta EXIT
fi
# Survey before releasing the Editor lease, even when batchmode or the
# pipeline fails under set -e. Keep the original failure if both checks fail.
run_editor() {
  local result=0 survey=0
  "$@" || result=$?
  ./Tools/python.sh -B ../benchmark/isolation.py check crossing-editor-exit-preview || survey=$?
  if (( result )); then return "$result"; fi
  return "$survey"
}
if [[ "$1" == pipeline ]]; then
  shift
  run_editor ./Tools/python.sh -B Tools/editor_pipeline.py "$@"
  exit
fi
engine="$(./Tools/python.sh -B Tools/toolchain.py editor --path editor)"
log="Logs/$1.log"
if [[ "$1" == import && ( -L Logs || -L "$log" || ( -e "$log" && ! -f "$log" ) ) ]]; then
  echo "Editor import requires a regular log path inside the project." >&2
  exit 1
fi
# A synced Documents folder can restore old numbered copies during a build.
# Unity merges every JSON file in these generated type database directories.
# Preserve those copies outside the import path. Never touch project sources.
./Tools/python.sh - <<'PY'
import re
import tempfile
from pathlib import Path
archive = None
for suffix in ("Player", "Editor"):
    cache = Path("Library/BuildPlayerData") / suffix
    for item in cache.glob("*.json"):
        if re.fullmatch(r"(TypeDb-All|RuntimeInitializeOnLoads) \d+\.json", item.name):
            if not archive:
                archive = Path(tempfile.mkdtemp(prefix="stale-types-", dir="Logs"))
            print("Preserving duplicate cache", item, "in", archive)
            item.rename(archive / (suffix + "-" + item.name))
PY
graphics=(-nographics)
case "${1:-}" in
  import) opts=(-quit);;
  # URP tests shader level and availability of multiple colour attachments
  # when filtering depth of field. A null graphics device strips the pass.
  diagnostics) opts=(-quit -executeMethod Crossing.Editor.Package.BuildDiagnostics); graphics=(-force-metal);;
  build) opts=(-quit -executeMethod Crossing.Editor.Package.Build); graphics=(-force-metal);;
esac
if [[ -n "${MERIDIAN_JOB_WORKERS:-}" ]]; then
  opts+=(-job-worker-count "$MERIDIAN_JOB_WORKERS")
fi
args=(-batchmode "${graphics[@]}" -projectPath "$PWD" -logFile)
protected_editor() {
  # Keep the scheduler and its process surveys outside the Editor sandbox.
  run_editor ./Tools/python.sh -B -c '
import os
from pathlib import Path
import sys

project = Path.cwd()
sys.path.insert(0, str(project / "Tools"))
from editor_pipeline import editor_write_protection

try:
    mode = sys.argv.pop(1)
    protection = editor_write_protection(project, build=mode == "build")
    os.execv(protection[0], [*protection, *sys.argv[1:]])
except (OSError, ValueError) as error:
    sys.exit(f"Editor {mode} protection failed: {error}")
' "$1" "$engine" "${args[@]}" "$2" "${opts[@]}"
}
if [[ "$1" == import ]]; then
  import_log() {
    ./Tools/python.sh -B -c '
from pathlib import Path
import sys

project = Path.cwd()
sys.path.insert(0, str(project / "Tools"))
from unity_log import finish_import_log, prepare_import_log

try:
    if len(sys.argv) == 1:
        print(*prepare_import_log(project))
    else:
        finish_import_log(project, *sys.argv[1:-1], int(sys.argv[-1]))
except (OSError, ValueError) as error:
    sys.exit(str(error))
' "$@"
  }
  # Bind the fresh run and retained log location before the Editor starts.
  binding="$(import_log)"
  read -r folder parent_identity folder_identity target_identity <<< "$binding"
  run_log="$PWD/Logs/$folder/import.log"
  result=0
  protected_editor "$1" "$run_log" || result=$?
  if ! import_log "$folder" "$parent_identity" "$folder_identity" "$target_identity" "$result" && (( ! result )); then
    result=1
  fi
  exit "$result"
elif [[ "$1" == build ]]; then
  protected_editor "$1" "$PWD/$log"
else
  run_editor "$engine" "${args[@]}" "$PWD/$log" "${opts[@]}"
fi
./Tools/python.sh -B Tools/unity_log.py "$log"
