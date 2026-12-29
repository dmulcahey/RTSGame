#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="$PWD/Builds/Tools"
crossing_spelling() {
  local spelling
  spelling="$(./Tools/python.sh -B Tools/toolchain.py check --path codespell)"
  # The library checks preserve unrelated .sav files and reject IDs with that suffix.
  # Trough names a landform or low wave. The Metal pose layout shares these Y rows with the shader. Keep lowercase prose checked.
  "$spelling" -q 2 -L lod,inout,tread,ore,retuned,standy,firs,trough --ignore-regex '(?<=\.)sav(?=")|\b(?:NormalY|PreviousY)\b' \
    -S '*.meta,*.png,*.jpg' Assets/{Core,Link,Client,Sound,Walkers,Valley,Editor} Tests/*.cs Server/*.cs
}
case "${1:-}" in
  spelling)
    [[ $# == 1 ]] || { echo "Usage: Tools/check.sh spelling" >&2; exit 2; }
    crossing_spelling
    exit 0;;
  preflight) shift; exec ./Tools/python.sh -B Tools/compile.py "$@";;
  quick|targeted|integration|full) exec ./Tools/python.sh -B Tools/checks.py "$@";;
  --openings)
    [[ $# == 2 && "$2" == /* ]] || { echo "Expected an absolute opening batch receipt" >&2; exit 2; };;
  "") ;;
  -h|--help)
    cat <<'EOF'
Usage: Tools/check.sh [preflight|quick|targeted|integration|full|spelling] [options]
       Tools/check.sh --openings /absolute/path/to/suites/receipt.json
Run from the project folder. Use absolute evidence paths for all profiles.
  Tools/check.sh quick --plan               Show the selected checks
  Tools/check.sh targeted --help            Discover selection and output flags
  Tools/scenario.sh list --json              List suite keys and providers
  Tools/python.sh Tools/scale.py --help      Inspect the catalogue and preview a resize
  Tools/python.sh Tools/scale.py session --help
                                              Compare fits in an isolated player
  Tools/python.sh --atlas Tools/KitTransfer/transfer.py --help
                                              Inspect, export, reopen or recover
See README.md under Project checks for the offline workflow.
EOF
    [[ "$#" == 1 ]] && exit 0
    exit 2;;
  *) echo "Usage: Tools/check.sh [preflight|quick|targeted|integration|full|spelling] [options]" >&2
     exit 2;;
esac
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  ./Tools/python.sh -B ../benchmark/isolation.py preflight native
  ./Tools/python.sh -B Tools/toolchain.py check >/dev/null
  ./Tools/python.sh -B Tools/managed.py verify-host
  exec ./Tools/python.sh ../benchmark/isolation.py --resource native --wait 600 ./Tools/check.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned native
crossing_spelling
sdk="$(./Tools/python.sh -B Tools/toolchain.py check --path dotnet)"
export DOTNET_ROOT="$(dirname "$sdk")"
export PATH="$DOTNET_ROOT:$PATH"
./Tools/python.sh Tools/managed.py verify-host
if [[ "${1:-}" == --openings ]]; then
  ./Tools/python.sh -B - "$2" <<'PY'
import os
from pathlib import Path
import sys
sys.path.insert(0, "Tools")
import scenario

source = scenario.inputs(restore=True)
dll = Path(source["profile"]["TargetPath"])
controls = scenario.stage_openings(Path(sys.argv[1]), dll, source)
os.execvp("dotnet", ["dotnet", str(dll), "--stage-openings", controls])
PY
else
  "$sdk" run -c Release --project Tests/Checks.csproj
fi
./Tools/python.sh -B Tools/test_measure.py
./Tools/python.sh -B Tools/test_scale.py
./Tools/python.sh -B Tools/check_figures.py
./Tools/python.sh -B Tools/test_figures.py
