#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="$PWD/Builds/Tools"
crossing_spelling() {
  local spelling
  spelling="$(./Tools/python.sh -B Tools/toolchain.py check --path codespell)"
  # The library checks preserve unrelated .sav files and reject IDs with that suffix.
  "$spelling" -q 2 -L lod,inout,tread,ore,retuned,standy,firs --ignore-regex '(?<=\.)sav(?=")' \
    -S '*.meta,*.png,*.jpg' Assets/{Core,Link,Client,Sound,Walkers,Valley,Editor} Tests/*.cs Server/*.cs
}
case "${1:-}" in
  spelling)
    [[ $# == 1 ]] || { echo "Usage: Tools/check.sh spelling" >&2; exit 2; }
    crossing_spelling
    exit 0;;
  preflight) shift; exec ./Tools/python.sh -B Tools/compile.py "$@";;
  quick|targeted|integration|full) exec ./Tools/python.sh -B Tools/checks.py "$@";;
  "") ;;
  *) echo "Usage: Tools/check.sh [preflight|quick|targeted|integration|full|spelling] [options]" >&2
     [[ "$1" == --help || "$1" == -h ]] && exit 0
     exit 2;;
esac
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec ./Tools/python.sh ../benchmark/isolation.py ./Tools/check.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned
sdk="$(./Tools/python.sh -B Tools/toolchain.py check --path dotnet)"
export DOTNET_ROOT="$(dirname "$sdk")"
export PATH="$DOTNET_ROOT:$PATH"
./Tools/python.sh Tools/managed.py verify-host
"$sdk" run -c Release --project Tests/Checks.csproj
./Tools/python.sh -B Tools/test_measure.py
./Tools/python.sh -B Tools/test_scale.py
./Tools/python.sh -B Tools/check_figures.py
./Tools/python.sh -B Tools/test_figures.py
crossing_spelling
