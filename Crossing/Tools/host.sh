#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
# --field-pressure-staged publishes the separate diagnostic host in
# Builds/PressureHost. The player host in Builds/Host never carries it.
if [[ "$#" -gt 0 && ! ( "$#" == 1 && "$1" == --field-pressure-staged ) ]]; then
  echo "Usage: Tools/host.sh [--field-pressure-staged]"
  [[ "$#" == 1 && ( "$1" == --help || "$1" == -h ) ]] && exit 0
  exit 2
fi
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  ./Tools/python.sh -B ../benchmark/isolation.py preflight managed
  ./Tools/python.sh -B Tools/toolchain.py host >/dev/null
  [[ -f Server/CrossingServer.csproj ]] || { echo 'Missing server project' >&2; exit 2; }
  exec ./Tools/python.sh ../benchmark/isolation.py --resource managed --wait 5400 ./Tools/host.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned managed
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_CLI_HOME="${DOTNET_CLI_HOME:-$PWD/Builds/Tools}"
exec ./Tools/python.sh -B Tools/managed.py publish-host "$@"
