#!/bin/bash
set -euo pipefail
if [[ "$#" -gt 0 ]]; then
  echo 'Usage: Tools/pointer.sh'
  echo 'Build the native Mac pointer plugin.'
  [[ "$#" == 1 && ( "$1" == -h || "$1" == --help ) ]] && exit 0
  exit 2
fi
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec ./Tools/python.sh ../benchmark/isolation.py ./Tools/pointer.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned
mkdir -p Assets/Plugins
compiler="$(./Tools/python.sh -B Tools/toolchain.py native --path clang)"
# The resolved compiler runs directly, without xcrun selecting headers for it.
sdk="$(./Tools/python.sh -B Tools/toolchain.py native --path macos_sdk)"
"$compiler" -isysroot "$sdk" -Wall -Wextra -Werror -arch arm64 -mmacosx-version-min=14.0 -O2 -fobjc-arc \
  -bundle -framework AppKit Native/WindowPointer.m -o Assets/Plugins/CrossingWindow.bundle
