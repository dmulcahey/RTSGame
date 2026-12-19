#!/bin/bash
set -euo pipefail
if [[ "$#" -gt 0 ]]; then
  echo 'Usage: Tools/build.sh'
  echo 'Build, check and sign the local Stage player.'
  [[ "$#" == 1 && ( "$1" == -h || "$1" == --help ) ]] && exit 0
  exit 2
fi
cd "$(dirname "$0")/.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  exec ./Tools/python.sh ../benchmark/isolation.py ./Tools/build.sh "$@"
fi
./Tools/python.sh ../benchmark/isolation.py check crossing-build-start-preview
mkdir -p Logs Builds/Stage
./Tools/host.sh >Logs/server-build.log
./Tools/check.sh | tee Logs/checks.log
./Tools/pointer.sh
./Tools/editor.sh build
./Tools/sign.sh
