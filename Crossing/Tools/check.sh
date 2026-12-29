#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
export DOTNET_CLI_USE_MSBUILD_SERVER=0 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_HOME="$PWD/Builds/Tools"
crossing_spelling() {
  local spelling
  spelling="$(./Tools/python.sh -B Tools/toolchain.py check --path codespell)"
  # The library checks preserve unrelated .sav files and reject IDs with that suffix.
  # Trough names a landform or low wave. The Metal pose layout shares these Y rows with the shader. Keep lowercase prose checked.
  "$spelling" -q 2 -L lod,inout,tread,ore,retuned,standy,firs,trough --ignore-regex '(?<=\.)sav(?=")|\b(?:NormalY|PreviousY)\b' \
    -S '*.meta,*.png,*.jpg' Assets/{Core,Link,Client,Sound,Walkers,Valley,Editor} Tests/*.cs Server/*.cs
}
case "${1:-}" in
  spelling)
    [[ $# == 1 ]] || { echo "Usage: Tools/check.sh spelling" >&2; exit 2; }
    crossing_spelling
    exit 0;;
  preflight) shift; exec ./Tools/python.sh -B Tools/compile.py "$@";;
  quick|targeted|integration|full) exec ./Tools/python.sh -B Tools/checks.py "$@";;
  --openings)
    [[ $# == 2 && "$2" == /* ]] || { echo "Expected an absolute opening batch receipt" >&2; exit 2; };;
  "") [[ $# == 0 ]] || { echo "Unexpected empty check command" >&2; exit 2; };;
  -h|--help)
    cat <<'EOF'
Usage: Tools/check.sh [preflight|quick|targeted|integration|full|spelling] [options]
       Tools/check.sh --openings /absolute/path/to/suites/receipt.json
Run from the project folder. Use absolute evidence paths for all profiles.
  Tools/check.sh quick --plan               Show the selected checks
  Tools/check.sh targeted --help            Discover selection and output flags
  Tools/scenario.sh list --json              List suite keys and providers
  Tools/python.sh Tools/scale.py --help      Inspect the catalogue and preview a resize
  Tools/python.sh Tools/scale.py session --help
                                              Compare fits in an isolated player
  Tools/python.sh --atlas Tools/KitTransfer/transfer.py --help
                                              Inspect, export, reopen or recover
See README.md under Project checks for the offline workflow.
EOF
    [[ "$#" == 1 ]] && exit 0
    exit 2;;
  *) echo "Usage: Tools/check.sh [preflight|quick|targeted|integration|full|spelling] [options]" >&2
     exit 2;;
esac
if [[ -z "${MERIDIAN_OWNER:-}" ]]; then
  ./Tools/python.sh -B ../benchmark/isolation.py preflight native
  ./Tools/python.sh -B Tools/toolchain.py check >/dev/null
  ./Tools/python.sh -B Tools/managed.py verify-host
else
  ./Tools/python.sh ../benchmark/isolation.py owned native
fi
sdk="$(./Tools/python.sh -B Tools/toolchain.py check --path dotnet)"
export DOTNET_ROOT="$(dirname "$sdk")"
export PATH="$DOTNET_ROOT:$PATH"
# A command string keeps the multiprocessing spawn entry importable. Every
# child owns one scheduler reservation, a frozen runtime and its own scratch.
stage_checks="$(cat <<'PY'
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
sys.path.insert(0, "Tools")
import scenario
from scenario import PROJECT, isolation, managed, submissions

os.umask(0o077)
# Full Stage shards can legitimately queue behind another long default.
# Match the Editor admission window without changing any resource limit.
wait = 5400
defaults = "--stage-defaults"

worker = f"wait = {wait}\n" + """
import json, os, signal, subprocess, sys
from pathlib import Path
sys.path.insert(0, "Tools")
from scenario import isolation, digest
root, resource, ticket, files, records, *command = sys.argv[1:]
case = Path(root)
sealed = {case/name: expected for name, expected in json.loads(files).items()}
def intact():
    return all(path.resolve() == path and digest(path) == expected for path, expected in sealed.items())

isolation.require_counter_access("native")
with isolation.slot(resource, wait, project=case) as lease:
    if (lease.get("pressure") or {}).get("degraded") is not False:
        raise SystemExit("Stage checks require full host counters")
    lease["scenario"] = ticket.lower()
    if not intact():
        raise SystemExit("Changed Stage inputs before execution")
    env = dict(os.environ, TMPDIR=root, TMP=root, TEMP=root, HOME=root, DOTNET_CLI_HOME=root,
               CROSSING_RECORD_DIR=records)
    with (case/"output.log").open("xb") as log:
        code = isolation.command(command, cwd=case, env=env, stdout=log, stderr=subprocess.STDOUT).returncode
    if not intact():
        raise SystemExit("Changed Stage inputs during execution")
    lease["result"] = code if code >= 0 else 128-code
# Only a finished test, after input checks and lease release, may let
# siblings drain. .NET aborts on an unhandled assertion. Timeout, shutdown
# and other signal exits must still stop the batch immediately.
status = lease["result"]
if 0 <= code < 124 or code in (-signal.SIGABRT, 128 + signal.SIGABRT):
    with (case/"worker.result").open("x") as result:
        result.write(f"{ticket} {status}")
sys.exit(status)
"""

def inputs():
    files = [scenario.HOST, PROJECT/scenario.FIELD_RULES]
    captions = PROJECT/"Assets/StreamingAssets/Film/dialogue.vtt"
    if os.path.lexists(captions):
        files.append(captions)
    return scenario.hashes(files)

def prepare_defaults(root, dll, outputs, controls, runtime):
    jobs = json.loads(isolation.command(["dotnet", dll, defaults], cwd=PROJECT,
                      stdout=subprocess.PIPE, check=True, timeout=30).stdout)
    keys = [job["key"] for job in jobs]
    if (not keys or len(keys) != len(set(keys)) or "SCALE" not in keys
            or any(not re.fullmatch("[A-Z_]+", k) for k in keys)
            or any(j["resource"] not in ("managed", "native") or
                   not re.fullmatch("[A-F0-9]{64}", j["ticket"]) for j in jobs)):
        raise ValueError("Invalid compiled Stage defaults")
    # The checks use current-directory-relative resources, including the
    # optional caption check. Keep diagnostic records outside disposable copies.
    parent = os.environ.get("CROSSING_RECORD_DIR")
    if parent and not Path(parent).is_absolute():
        raise ValueError("CROSSING_RECORD_DIR must be absolute")
    if parent:
        target = Path(parent)
        target.mkdir(mode=0o700, parents=True, exist_ok=True)
        if target.is_symlink() or target.stat().st_mode & 0o077 or target.stat().st_uid != os.getuid():
            raise ValueError("Expected a private Stage recording directory")
    records = Path(tempfile.mkdtemp(prefix="Crossing-Stage-records-", dir=parent or None))
    print("Stage recordings", records, flush=True)
    commands = []
    for row in jobs:
        key = row["key"]
        case = root/key
        files = {**outputs, **runtime}
        if row["resource"] == "managed":
            del files[str(scenario.HOST.relative_to(PROJECT))]
        for name, expected in files.items():
            source = PROJECT/name
            scenario.freeze(source, case/name, expected, source == scenario.HOST)
        command = ["dotnet", str(case/dll.relative_to(PROJECT)), defaults, row["ticket"]]
        if key == "SCALE" and controls:
            command.append(controls)
        commands.append([sys.executable, "-B", "-c", worker, str(case), row["resource"],
                         row["ticket"], json.dumps(files), str(records/key), *command])
    return jobs, commands

def run_defaults(root, jobs, commands):
    keys = [row["key"] for row in jobs]
    width = submissions.width(None, *(r["resource"] for r in jobs))
    reports = set()
    failed = []
    sent = 0

    # Stop new submissions on the first failed suite. Raising inside the
    # loop also cancels independent workers that already own frozen inputs.
    def take():
        nonlocal sent
        if failed or sent == len(commands):
            return None
        sent += 1
        return commands[sent-1]

    for index, status in submissions.completed(isolation.run, take, width):
        if type(index) is not int or not 0 <= index < sent or index in reports:
            raise SystemExit("Invalid Stage completion")
        key = keys[index]
        log = root/key/"output.log"
        print("Stage check", key, "exit", status, flush=True)
        marker = "STAGE verified " + key + " " + jobs[index]["ticket"]
        last = None
        if log.is_file():
            with log.open("rb") as output:
                shutil.copyfileobj(output, sys.stdout.buffer)
                output.seek(max(0, output.tell() - len(marker) - 2))
                last = output.read().rstrip(b"\n").split(b"\n")[-1]
            sys.stdout.flush()
        result = root/key/"worker.result"
        if (result.is_symlink() or not result.is_file() or
                result.read_text() != f"{jobs[index]['ticket']} {status}"):
            raise SystemExit("Stage worker stopped or unverified: " + key)
        reports.add(index)
        if status or not log.is_file() or last != marker.encode():
            print("Stage check failed or incomplete: " + key, file=sys.stderr, flush=True)
            failed.append(key)
    if failed:
        raise SystemExit("Stage checks failed: " + ", ".join(failed))
    if len(reports) != len(keys):
        raise SystemExit("Missing Stage checks")

with isolation.producer("stage-checks", PROJECT) as owner, tempfile.TemporaryDirectory(prefix="crossing-defaults-") as scratch:
    root = Path(scratch).resolve()
    inherited = bool(isolation._inherited())
    with isolation.slot("native" if inherited else "managed", wait) as lease:
        if not inherited and (lease.get("pressure") or {}).get("degraded") is not False:
            raise SystemExit("Stage checks require full host counters")
        isolation.command(["./Tools/check.sh", "spelling"], check=True)
        managed.require_host(PROJECT)
        controls = None
        if len(sys.argv) == 3:
            source = scenario.inputs(restore=True)
            dll = Path(source["profile"]["TargetPath"])
            if not dll.is_relative_to(scenario.TESTS/"bin") or dll.name != "Checks.dll" or dll.resolve() != dll:
                raise ValueError("Unexpected Stage Checks target")
            controls = scenario.stage_openings(Path(sys.argv[2]), dll, source)
            if not re.fullmatch("[A-F0-9]{64}", controls):
                raise ValueError("Missing verified opening controls")
            outputs = scenario.siblings(dll)
        elif inherited:
            isolation.command(["dotnet", "run", "-c", "Release", "--project", scenario.CHECKS], check=True)
        else:
            with scenario.prepare(wait=wait) as (dll, build):
                source, outputs = build["source"], build["outputs"]
        if inherited:
            if controls:
                isolation.command(["dotnet", dll, "--stage-openings", controls], check=True)
        else:
            runtime = inputs()
            jobs, commands = prepare_defaults(root, dll, outputs, controls, runtime)
    if not inherited:
        run_defaults(root, jobs, commands)
    with isolation.slot("native", wait):
        if not inherited:
            managed.require_host(PROJECT)
            if source != scenario.inputs() or outputs != scenario.siblings(dll) or runtime != inputs():
                raise ValueError("Stage inputs or runtime changed during checks")
        for test in ("test_measure", "test_scale", "check_figures", "test_figures"):
            isolation.command(["./Tools/python.sh", "-B", "Tools/" + test + ".py"], check=True)
    owner["result"] = 0
PY
)"
exec ./Tools/python.sh -B -c "$stage_checks" "$@"
