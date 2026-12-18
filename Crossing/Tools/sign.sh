#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
# Code sign away from the File Provider folder. Finder can otherwise add
# metadata between the native framework and outer application signatures.
scratch="$(mktemp -d "${TMPDIR:-/tmp}/crossing-sign.XXXXXXXX")"
app="$scratch/The Crossing.app"
ditto --noextattr --norsrc "Builds/Stage/The Crossing.app" "$app"
mkdir -p "$app/Contents/Helpers"
cp Builds/Host/CrossingServer "$app/Contents/Helpers/"
# Local review builds opened from Finder use the macOS performance overlay.
# Apply before signing. Direct batch players do not use Launch Services.
./Tools/review-hud.sh "$app"
for item in "$app"/Contents/Frameworks/*.dylib "$app"/Contents/PlugIns/*.bundle "$app/Contents/Helpers/CrossingServer"; do
  codesign --force --sign - "$item"
done
codesign --force --sign - "$app"
codesign --verify --strict --deep "$app"
ditto --noextattr --norsrc "$app" "Builds/Stage/The Crossing.app"
codesign --verify --deep "Builds/Stage/The Crossing.app"
file "$app/Contents/MacOS/The Crossing"
grep -E 'Crossing built|error CS|Shader error' Logs/build.log
python3 -c 'import shutil,sys; shutil.rmtree(sys.argv[1])' "$scratch"
