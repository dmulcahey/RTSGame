#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="$PWD/Builds/Tools"
crossing_spelling() {
  local spelling
  spelling="$(./Tools/python.sh -B Tools/toolchain.py check --path codespell)"
  # The library checks preserve unrelated .sav files and reject IDs with that suffix.
  # Trough names a landform or low wave. Exclude the exact Y coordinates used in pose, span and sight checks. Keep lowercase prose checked.
  "$spelling" -q 2 -L lod,inout,tread,ore,retuned,standy,firs,trough --ignore-regex '(?<=\.)sav(?=")|\b(?:[nN]ormalY|PreviousY|[sS]econdY|originalY)\b' \
    -S '*.meta,*.png,*.jpg' Assets/{Core,Link,Client,Sound,Walkers,Valley,Editor} Tests/*.cs Server/*.cs
}
case "${1:-}" in
  spelling)
    [[ $# == 1 ]] || { echo "Usage: Tools/check.sh spelling" >&2; exit 2; }
    crossing_spelling
    exit 0;;
  checkout) shift; exec ./Tools/python.sh -B Tools/checkout_checks.py "$@";;
  preflight) shift; exec ./Tools/python.sh -B Tools/compile.py "$@";;
  quick|targeted|integration|full) exec ./Tools/python.sh -B Tools/checks.py "$@";;
  --purpose)
    case "${3:-}" in
      quick|targeted|integration|full) exec ./Tools/python.sh -B Tools/checks.py "$@";;
    esac
    if [[ "${2:-}" != official || ( $# != 2 && ( $# != 4 || "${3:-}" != --openings || "${4:-}" != /* ) ) ]]; then
      echo "Stage checks require --purpose official [--openings /absolute/path/to/suites/receipt.json]" >&2
      exit 2
    fi
    shift 2;;
  -h|--help)
    cat <<'EOF'
Usage: Tools/check.sh preflight|quick|targeted|integration|full|spelling [options]
       Tools/check.sh checkout discover|quick|affected|editor|portable --revision COMMIT --run-dir OUT [options]
       Tools/check.sh --purpose official [--openings /absolute/path/to/suites/receipt.json]
Run from the project folder. Use absolute evidence paths for all profiles.
Stage, integration, full and long suites require --purpose official on a sealed release workspace.
Use --plan to inspect a profile without running it.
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
  *) echo "Select a focused check or request Stage with --purpose official. See Tools/check.sh --help." >&2
     exit 2;;
esac

exec ./Tools/python.sh -B -c '
import sys
sys.path.insert(0, "Tools")
import scenario
sys.exit(scenario.stage(sys.argv[2] if len(sys.argv) == 3 else None))
' "$@"
