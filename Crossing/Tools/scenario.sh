#!/bin/bash
# Resolve paths supplied by the caller in their original working directory.
set -euo pipefail
project="$(cd "$(dirname "$0")/.." && pwd)"
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="${DOTNET_CLI_HOME:-$project/Builds/Tools}"
dotnet build "$project/Tests/Checks.csproj" -c Release --disable-build-servers -p:NuGetAudit=false -v:q >&2
exec dotnet "$project/Tests/bin/Release/net11.0/Checks.dll" scenario "$@"
