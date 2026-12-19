#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec ./Tools/python.sh ../benchmark/isolation.py ./Tools/pointer.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py owned
mkdir -p Assets/Plugins
compiler="$(./Tools/python.sh -B Tools/toolchain.py native --path clang)"
"$compiler" -Wall -Wextra -Werror -arch arm64 -mmacosx-version-min=14.0 -O2 -fobjc-arc \
  -bundle -framework AppKit Native/WindowPointer.m -o Assets/Plugins/CrossingWindow.bundle
