#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec python3 ../benchmark/isolation.py ./Tools/host.sh "$@"
fi
python3 ../benchmark/isolation.py owned
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
# Homebrew's .NET runtime expects these archives at native link time.
# Select static libs only. A packaged player must run without Homebrew.
mkdir -p Builds/Static
for lib in /opt/homebrew/opt/{openssl@3,brotli,zstd}/lib/*.a; do
  ln -sf "$lib" Builds/Static/
done
export LIBRARY_PATH="$PWD/Builds/Static"
dotnet publish Server/CrossingServer.csproj -c Release --output Builds/Host -p:UseSharedCompilation=false
file Builds/Host/CrossingServer
otool -L Builds/Host/CrossingServer
if otool -L Builds/Host/CrossingServer | grep -q '/opt/homebrew'; then exit 1; fi
