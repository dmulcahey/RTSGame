#!/bin/bash
set -euo pipefail
cd -P "$(dirname "$0")/.."
if [[ "$#" == 1 && "$1" == --check ]]; then
  exec ./Tools/python.sh -B Tools/player_native.py
fi
if [[ "$#" -gt 0 ]]; then
  echo 'Usage: Tools/pointer.sh [--check]'
  echo 'Build or verify the Mac server, private storage, pointer and workload plugin.'
  [[ "$#" == 1 && ( "$1" == -h || "$1" == --help ) ]] && exit 0
  exit 2
fi
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  ./Tools/python.sh -B ../benchmark/isolation.py preflight managed
  ./Tools/python.sh -B Tools/toolchain.py native >/dev/null
  [[ -f Native/WindowPointer.m ]] || { echo 'Missing native pointer source' >&2; exit 2; }
  [[ -f Native/ServerProcess.c ]] || { echo 'Missing native server launcher' >&2; exit 2; }
  [[ -f Native/PrivateMatch.c ]] || { echo 'Missing private match writer' >&2; exit 2; }
  exec ./Tools/python.sh ../benchmark/isolation.py --resource managed --wait 5400 ./Tools/pointer.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned managed
mkdir -p Assets/Plugins Builds/Tools
compiler="$(./Tools/python.sh -B Tools/toolchain.py native --path clang)"
# The resolved compiler runs directly, without xcrun selecting headers for it.
sdk="$(./Tools/python.sh -B Tools/toolchain.py native --path macos_sdk)"
editor="$(./Tools/python.sh -B Tools/toolchain.py editor --path editor)"
plugin_api="$(cd "$(dirname "$editor")/../Resources/PluginAPI" && pwd -P)"
"$compiler" -isysroot "$sdk" -Wall -Wextra -Werror -arch arm64 -mmacosx-version-min=14.0 -O2 -fobjc-arc \
  -std=c++17 -I"$plugin_api" -c Native/MetalFX.mm -o Builds/Tools/MetalFX.o
"$compiler" -isysroot "$sdk" -Wall -Wextra -Werror -arch arm64 -mmacosx-version-min=14.0 -O2 -fobjc-arc \
  -bundle -framework AppKit -framework Metal -weak_framework MetalFX -lc++ Builds/Tools/MetalFX.o \
  Native/WindowPointer.m Native/PrivateMatch.c Native/ServerProcess.c -o Assets/Plugins/CrossingWindow.bundle
./Tools/python.sh -B Tools/player_native.py --record
