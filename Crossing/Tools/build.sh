#!/bin/bash
set -euo pipefail

usage() {
  echo 'Usage: Tools/build.sh [--purpose local]'
  echo '       Tools/build.sh --purpose official [--openings /absolute/path/to/suites/receipt.json]'
  echo 'From a sealed workspace, build and verify signed Stage, lifecycle and fresh Watch.'
  echo 'Only explicit --purpose official includes release suites and accepts --openings.'
}
if [[ $# == 1 && ( "$1" == --help || "$1" == -h ) ]]; then usage; exit 0; fi
purpose=local
if [[ ${1:-} == --purpose && ( ${2:-} == local || ${2:-} == official ) ]]; then
  purpose=$2
  shift 2
fi
if [[ $# != 0 && ( $purpose != official || $# != 2 || ${1:-} != --openings || ${2:-} != /* ) ]]; then
  usage >&2
  exit 2
fi
cd -P "$(dirname "$0")/.."
[[ -f ../.crossing-source.json ]] || { echo 'Stage requires a sealed source workspace.' >&2; exit 2; }

exec ./Tools/python.sh -B - "$purpose" "$@" <<'PY'
from contextlib import contextmanager, ExitStack
import fcntl
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

sys.path[:0] = ["Tools", "../benchmark"]
import isolation
import stage_guard
import workspace
from checks import unit_completed

project = Path.cwd()
root = project.parent
purpose, *openings = sys.argv[1:]
python = ["./Tools/python.sh", "-B"]
started = time.monotonic()


def verify_import(seal, source, proof):
    changes = workspace.verify_stage_import(root, seal, source)
    print("Stage import writes", json.dumps(changes, sort_keys=True), flush=True)
    (proof/"after-inputs.json").write_text(json.dumps(changes, sort_keys=True))


@contextmanager
def guard(name):
    path = workspace.input_path(project, "Builds/Tools/" + name)
    with path.open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            sys.exit(f"Another Stage build is using this project ({name})")
        yield lock.fileno()


def compile_player(log, stage):
    editor = ["./Tools/editor.sh", "build"]
    if purpose == "local":
        isolation.command(editor, check=True, **stage.child_options())
        return
    # Only overlap the mutable Editor import with fully frozen official jobs.
    # Keep draining the other branch on an ordinary failure. The launchers
    # own scheduler admission, child groups and monitor stops.
    command = ["./Tools/check.sh", "--purpose", "official", *openings]
    with isolation.process(command, stdout=subprocess.PIPE) as checks, ExitStack() as stack:
        build = None
        for line in checks.stdout:
            log.write(line)
            sys.stdout.buffer.write(line)
            sys.stdout.flush()
            if line == b"Stage inputs frozen\n":
                workspace.require(build is None, "Duplicate frozen Stage inputs")
                build = stack.enter_context(isolation.process(editor, **stage.child_options()))
        status = checks.wait()
        editor_status = build.wait() if build is not None else None
        if status:
            raise subprocess.CalledProcessError(status, command)
        workspace.require(build is not None, "Missing frozen Stage inputs")
        if editor_status:
            raise subprocess.CalledProcessError(editor_status, editor)


def build(seal):
    if purpose == "official":
        workspace.require(not seal["changes"], "Expected unmodified release inputs")
    workspace.require_stage_library(project)
    if openings:
        receipt = Path(openings[1])
        workspace.require(receipt.is_file() and receipt.resolve() == receipt, "Missing or linked opening receipt")
    isolation.preflight("editor")
    isolation.require_counter_access("editor")
    workspace.verify(root, seal)
    source = workspace.sha(root / workspace.SEAL)
    for name in ("Builds/Tools", "Builds/Stage", "Logs"):
        folder = project / name
        workspace.require(folder.resolve() == folder, f"Unexpected Stage directory {name}")
        folder.mkdir(parents=True, exist_ok=True)

    # Share the same exclusive destination custody with each Stage child.
    with guard("stage-workspace.lock"), stage_guard.hold(project) as stage:
        with workspace.input_path(project, "Logs/checks.log").open("wb", buffering=0) as log:
            with isolation.slot("light", wait=600, project=project):
                isolation.command([*python, "Tools/test_scale.py", "RosterStorage.test_roster_size_never_sets_thread_stack_size"],
                                  stdout=log, check=True)
                provider = "Tools/test_stage_smoke.py"
                offset = log.tell()
                isolation.command([*python, "Tools/checks.py", "_unit", provider], stdout=log, stderr=log, check=True)
                workspace.require(unit_completed(log.name, seal["files"]["Crossing/" + provider], offset),
                                  "Stage Python provider did not report completed assertions")
                for tool in ("editor", "sign"):
                    isolation.command([*python, "Tools/toolchain.py", tool], stdout=log, check=True)
            isolation.command(["./Tools/check.sh", "preflight", "--target", "checks"], stdout=log, check=True)
            print(f"Stage {purpose} preflight passed in {time.monotonic()-started:.1f}s, seal {source}", flush=True)
            with workspace.input_path(project, "Logs/server-build.log").open("wb") as host:
                isolation.command(["./Tools/host.sh"], stdout=host, check=True)
            helper = workspace.sha(workspace.input_path(project, "Builds/Host/CrossingServer"))
            compile_player(log, stage)

        proof = Path(tempfile.mkdtemp(prefix="crossing-stage-proof.", dir="/private/tmp"))
        print("Stage evidence", proof, flush=True)
        sign = proof / "sign.log"
        with isolation.slot("light", wait=600, project=project):
            verify_import(seal, source, proof)
            workspace.require(workspace.sha(workspace.input_path(project, "Builds/Host/CrossingServer")) == helper,
                              "Changed native helper before signing")
            with sign.open("xb") as stream:
                isolation.command(["./Tools/sign.sh"], stdout=stream, check=True, **stage.child_options())
        print(sign.read_text(), end="", flush=True)
        print(f"Stage signed in {time.monotonic()-started:.1f}s", flush=True)
        smoke = [*python, "Tools/stage_smoke.py", "--build-log", sign]
        isolation.command([*smoke, "--out", proof/"smoke"], check=True, **stage.child_options())
        isolation.command([*smoke, "--menu", "--out", proof/"menu"], check=True, **stage.child_options())
        print(f"Stage {purpose} build verified in {time.monotonic()-started:.1f}s", flush=True)


os.umask(0o077)
try:
    with isolation.producer("stage-build", root), workspace.lease(root, None, read_only=True) as seal:
        build(seal)
except subprocess.CalledProcessError as exc:
    print(f"Stage failed: {exc}", file=sys.stderr)
    sys.exit(exc.returncode if exc.returncode > 0 else 128-exc.returncode)
except (OSError, ValueError, KeyError, RuntimeError) as exc:
    sys.exit(f"Stage failed: {exc}")
PY
