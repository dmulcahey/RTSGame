#!/bin/bash
# Local, headless source review. This wrapper never changes a master or a player.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
cd "$here/../../../.."
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
    exec python3 -B benchmark/isolation.py /bin/bash "$here/review_cutwater.sh" "$@"
fi
dest=${1:?specify a fresh absolute output directory outside the checkout}
case "$dest" in
  /*) ;;
  *) echo 'Use an absolute output directory' >&2; exit 2;;
esac
[[ ! -e "$dest" && ! -L "$dest" && -d "$(dirname "$dest")" ]] || { echo 'Use a new output path with an existing parent directory' >&2; exit 2; }
parent=$(cd "$(dirname "$dest")" && pwd -P)
case "$parent/" in
  "$(pwd -P)/"*) echo 'Use a directory outside the checkout' >&2; exit 2;;
esac
mode=()
for option in "${@:2}"; do
  case "$option" in
    --preview|--review|--save-source) mode+=("$option");;
    *) echo 'Optional flags are --preview, --review and --save-source' >&2; exit 2;;
  esac
done
if [[ $# -eq 1 ]]; then mode+=(--review); fi
src="$PWD/Crossing/Tools/KitTransfer/Blender"
blender="${BLENDER_BIN:-/Applications/Blender.app/Contents/MacOS/Blender}"
[[ -f "$src/Cutwater.blend" && -x "$blender" ]] || { echo 'Missing Cutwater scene or Blender executable' >&2; exit 2; }
check() { python3 -B benchmark/isolation.py check "cutwater-$1-preview"; }
check before
trap 'check after' EXIT
"$blender" --background --factory-startup --disable-autoexec -t 8 "$src/Cutwater.blend" \
    --python-exit-code 17 --python "$src/cutwater_export.py" -- "$dest" "${mode[@]}"
test -s "$dest/geometry.json"
test -s "$dest/Cutwater.fbx"
