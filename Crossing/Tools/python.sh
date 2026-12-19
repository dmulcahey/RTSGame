#!/bin/bash
# Bootstrap with shell only. Never use an ambient Python to discover or repair the venv.
set -euo pipefail
here="$(cd -P "$(dirname "$0")" && pwd)"
export CROSSING_TOOLS="${CROSSING_TOOLS:-$HOME/Library/Developer/Crossing/Tools}"
unset PYTHONPATH PYTHONHOME PYTHONUSERBASE PYTHONSTARTUP PYTHONINSPECT PYTHONPLATLIBDIR PYTHONSAFEPATH __PYVENV_LAUNCHER__ VIRTUAL_ENV
export PYTHONNOUSERSITE=1 PYTHONDONTWRITEBYTECODE=1
pin=3.15.3
uv_pin=0.14.0
root="$CROSSING_TOOLS/python"
lock="$here/dependencies/requirements.txt"
profile=project
setup="Tools/python.sh --setup in a fresh CROSSING_TOOLS directory"
fail() { printf 'Crossing Python: %s\n' "$*" >&2; exit 2; }
[[ "$CROSSING_TOOLS" = /* ]] || fail "Set CROSSING_TOOLS to an absolute project tools directory."
case "${1:-}" in
  -h|--help)
    cat <<EOF
Usage: Tools/python.sh [--benchmark|--atlas] [--path|--uv|PYTHON_ARGUMENTS...]
       Tools/python.sh [--benchmark] --setup [--offline]
Use uv $uv_pin with the pinned Homebrew interpreters. Setup verifies existing
environments without reinstalling. See Tools/dependencies/README.md.
EOF
    exit 0;;
  --benchmark)
    shift
    profile=benchmark
    root="$(cd -P "$here/../.." && pwd)/benchmark/.venv"
    [[ ! -L "${root%/*}" ]] || fail 'Use an owned benchmark directory, without a symlink.'
    pin=3.12.16
    lock="$here/dependencies/benchmark.txt"
    setup="Tools/python.sh --benchmark --setup in a fresh checkout"
    ;;
  --atlas)
    shift
    profile=atlas
    if [[ -n "${ATLAS_PYTHON:-}" ]]; then
      [[ "$ATLAS_PYTHON" == /*/bin/python && -x "$ATLAS_PYTHON" ]] || fail "Set ATLAS_PYTHON to an absolute locked venv/bin/python."
      root="${ATLAS_PYTHON%/bin/python}"
    fi
    ;;
esac
minor="${pin%.*}"
brew="/opt/homebrew/Cellar/python@$minor/$pin/bin/python$minor"
[[ -x "$brew" ]] || fail "Install Homebrew python@$minor $pin before setup."
select_uv() {
  uv="${UV_BIN:-$CROSSING_TOOLS/bin/uv}"
  [[ "$uv" == /* && -x "$uv" && "$("$uv" --version)" == "uv $uv_pin "* ]] || fail "Set UV_BIN to the verified uv $uv_pin executable."
}
if [[ "${1:-}" == --uv ]]; then
  [[ "$#" == 1 ]] || fail '--uv takes no arguments.'
  select_uv
  printf '%s\n' "$uv"
  exit 0
fi
verify() {
  local env="$1" py="$1/bin/python"
  [[ -d "$env" && ! -L "$env" && -O "$env" && -x "$py" && "$py" -ef "$brew" && -f "$env/pyvenv.cfg" && ! -L "$env/pyvenv.cfg" ]] ||
    fail "Expected a private Homebrew $pin venv at $env. Use $setup."
  [[ "$profile" == benchmark || "$(stat -f '%Lp' "$env")" == 700 ]] || fail "Project venv must be private (mode 700)."
  grep -Eq '^uv = [0-9]+\.[0-9]+\.[0-9]+$' "$env/pyvenv.cfg" || fail "Expected a uv-managed venv. Use $setup."
  grep -qx 'include-system-site-packages = false' "$env/pyvenv.cfg" || fail "System site packages are forbidden in $env."
  "$py" -I -B -c '
from pathlib import Path
import platform, site, sys
root, brew, version, lock, setup = sys.argv[1:]
if (Path(sys.prefix).resolve() != Path(root).resolve() or sys.prefix == sys.base_prefix
        or Path(sys._base_executable).resolve() != Path(brew).resolve() or site.ENABLE_USER_SITE
        or Path(root).stat().st_mode & 0o022
        or platform.python_version() != version or platform.machine() != "arm64"):
    sys.exit("Unqualified Python interpreter or environment")
packages = Path(root) / "lib" / ("python" + version.rsplit(".", 1)[0]) / "site-packages"
expected = {line.split()[0].replace("==", "-") + ".dist-info"
            for line in Path(lock).read_text().splitlines() if "==" in line and not line.startswith("#")}
if not expected or {p.name for p in packages.glob("*.dist-info")} != expected or not all(
        (packages / name / "METADATA").is_file() for name in expected):
    sys.exit(f"Packages do not match {lock}. Run {setup}.")
' "$env" "$brew" "$pin" "$lock" "$setup"
}
if [[ "${1:-}" == --setup ]]; then
  [[ "$profile" != atlas && "$#" -le 2 && "${2:---offline}" == --offline ]] || fail 'Usage: Tools/python.sh [--benchmark] --setup [--offline]'
  if [[ -e "$root" || -L "$root" ]]; then
    verify "$root"
    printf 'Already verified %s\n' "$root"
    exit 0
  fi
  select_uv
  umask 077
  mkdir -p "$(dirname "$root")"
  stage="$(mktemp -d "$(dirname "$root")/.python-setup.XXXXXXXX")"
  trap 'if [[ -d "$stage" && ! -L "$stage" ]]; then /bin/rm -rf -- "$stage"; fi' EXIT
  export UV_CACHE_DIR="${UV_CACHE_DIR:-$CROSSING_TOOLS/uv-cache}"
  export UV_NO_CONFIG=1 UV_NO_PYTHON_DOWNLOADS=1 UV_NO_MANAGED_PYTHON=1
  [[ "${2:-}" != --offline ]] || export UV_OFFLINE=1
  "$uv" venv --relocatable --no-python-downloads --python "$brew" "$stage/python"
  sync_args=(pip sync --python "$stage/python/bin/python" --require-hashes --only-binary :all: --no-python-downloads)
  # Cached index metadata can otherwise outrank a supplied offline wheel.
  if [[ "${2:-}" == --offline && -n "${UV_FIND_LINKS:-}" ]]; then sync_args+=(--no-index); fi
  "$uv" "${sync_args[@]}" "$lock"
  verify "$stage/python"
  "$stage/python/bin/python" -I -B -c '
import numpy, PIL, os, sys
src, dst, profile = sys.argv[1:]
if profile == "benchmark":
    from embreex import rtcore_scene
else:
    import codespell_lib
if os.path.lexists(dst):
    sys.exit("Expected a fresh destination")
os.rename(src, dst)
' "$stage/python" "$root" "$profile"
  verify "$root"
  printf 'Verified %s\n' "$root"
  exit 0
fi
verify "$root"
if [[ "${1:-}" == --path ]]; then
  [[ "$#" == 1 ]] || fail '--path takes no arguments.'
  printf '%s/bin/python\n' "$(cd -P "$root" && pwd)"
  exit 0
fi
exec "$root/bin/python" -E -s -B "$@"
