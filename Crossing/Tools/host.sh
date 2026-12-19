#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec ./Tools/python.sh ../benchmark/isolation.py ./Tools/host.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
./Tools/python.sh -B Tools/projections.py
# The selected AOT SDK must match the native compiler and static archives.
dotnet="$(./Tools/python.sh -B Tools/toolchain.py host --path dotnet)"
export DOTNET_ROOT="$(dirname "$dotnet")"
export PATH="$DOTNET_ROOT:$PATH"
mkdir -p Builds/Static
for lib in "${HOMEBREW_PREFIX:-/opt/homebrew}"/opt/{openssl@3,brotli,zstd}/lib/*.a; do
  ln -sf "$lib" Builds/Static/
done
export LIBRARY_PATH="$PWD/Builds/Static"
"$dotnet" publish Server/CrossingServer.csproj -c Release --output Builds/Host --disable-build-servers -p:NuGetAudit=false -p:UseSharedCompilation=false
file Builds/Host/CrossingServer
otool -L Builds/Host/CrossingServer
if otool -L Builds/Host/CrossingServer | grep -q '/opt/homebrew'; then exit 1; fi
