#!/bin/bash
set -euo pipefail
if [[ "${1:-}" == --help || "${1:-}" == -h ]]; then
  echo 'Usage: Tools/review-hud.sh APP_PATH   (apply the local Metal HUD preference before signing)'
  exit 0
fi
plist="${1:?Review app required}/Contents/Info.plist"
if ! /usr/bin/plutil -extract LSEnvironment xml1 -o - "$plist" >/dev/null 2>&1; then
  /usr/bin/plutil -insert LSEnvironment -dictionary "$plist"
fi
/usr/bin/plutil -replace LSEnvironment.MTL_HUD_ENABLED -string 1 "$plist"
/usr/bin/plutil -lint "$plist"
test "$(/usr/bin/plutil -extract LSEnvironment.MTL_HUD_ENABLED raw "$plist")" = 1
