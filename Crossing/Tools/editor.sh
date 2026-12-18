#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec python3 ../benchmark/isolation.py ./Tools/editor.sh "$@"
fi
mkdir -p Logs Builds
engine="/Applications/Unity/Hub/Editor/6000.7.0f1/Unity.app/Contents/MacOS/Unity"
python3 ../benchmark/isolation.py check crossing-editor-preview
# A synced Documents folder can restore old numbered copies during a build.
# Unity merges every JSON file in these generated type database directories.
# Preserve those copies outside the import path. Never touch project sources.
python3 - <<'PY'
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
  # macOS Bash 3 treats an empty array as unset under nounset.
  pipeline) opts=(-noaudio);;
  # URP tests shader level and availability of multiple colour attachments
  # when filtering depth of field. A null graphics device strips the pass.
  diagnostics) opts=(-quit -executeMethod Crossing.Editor.Package.BuildDiagnostics); graphics=(-force-metal);;
  build) opts=(-quit -executeMethod Crossing.Editor.Package.Build); graphics=(-force-metal);;
  *) echo "Usage: Tools/editor.sh import|pipeline|build|diagnostics" >&2; exit 2;;
esac
"$engine" -batchmode "${graphics[@]}" -projectPath "$PWD" -logFile "$PWD/Logs/$1.log" "${opts[@]}"
# The Pipeline quit reply precedes the package manager's own exit.
if [[ "$1" == pipeline ]]; then sleep 2; fi
python3 ../benchmark/isolation.py check crossing-editor-exit-preview
