#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec python3 ../benchmark/isolation.py ./Tools/check.sh "$@"
fi
python3 ../benchmark/isolation.py owned
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="$PWD/Builds/Tools"
dotnet run -c Release --project Tests/Checks.csproj
python3 -B Tools/test_measure.py
python3 -B Tools/test_scale.py
python3 -B Tools/check_figures.py
python3 -B Tools/test_figures.py
# The library checks preserve unrelated .sav files and reject IDs with that suffix.
codespell -q 2 -L lod,inout,tread,ore,retuned,standy,firs --ignore-regex '(?<=\.)sav(?=")' \
  -S '*.meta,*.png,*.jpg' Assets/{Core,Link,Client,Sound,Walkers,Valley,Editor} Tests/*.cs Server/*.cs
