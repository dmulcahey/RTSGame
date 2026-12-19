#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec python3 ../benchmark/isolation.py ./Tools/pointer.sh "$@"
fi
python3 ../benchmark/isolation.py owned
mkdir -p Assets/Plugins
clang -Wall -Wextra -Werror -arch arm64 -mmacosx-version-min=14.0 -O2 -fobjc-arc \
  -bundle -framework AppKit Native/WindowPointer.m -o Assets/Plugins/CrossingWindow.bundle
