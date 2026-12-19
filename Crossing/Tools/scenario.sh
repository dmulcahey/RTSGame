#!/bin/bash
# Resolve paths supplied by the caller in their original working directory.
set -euo pipefail
project="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="${DOTNET_CLI_HOME:-$project/Builds/Tools}"
umask 077
exec "$project/Tools/python.sh" -B "$project/Tools/scenario.py" "$@"
