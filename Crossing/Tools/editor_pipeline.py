"""Operate only a sealed, owned batch Editor. Never forward untrusted commands."""
import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import re
import select
import subprocess
import sys
import time

from toolchain import CLI_ENV, PROJECT, require, resolve
import workspace


def worker_args():
    workers = os.environ.get("MERIDIAN_JOB_WORKERS")
    return ["-job-worker-count", workers] if workers else []


def package_manager(editor_pid):
    # UPM is a separate process. Its parent can exit before it releases the
    # build slot. Observe this Editor's child, never other users' processes.
    result = subprocess.run(["/usr/bin/pgrep", "-P", str(editor_pid), "-x", "UnityPackageManager"],
                            capture_output=True, text=True, timeout=5)
    require(result.returncode in (0, 1), "Unable to identify this Editor's package manager.")
    return [int(pid) for pid in result.stdout.split()]


def wait_for_exit(pids):
    for pid in pids:
        with closing(select.kqueue()) as queue:
            event = select.kevent(pid, filter=select.KQ_FILTER_PROC, flags=select.KQ_EV_ADD | select.KQ_EV_ONESHOT,
                                  fflags=select.KQ_NOTE_EXIT)
            try:
                require(queue.control([event], 1, 15), "Owned package manager did not exit.")
            except ProcessLookupError:
                pass  # Already gone.


def identity(payload, project, pid, version):
    require(payload.get("pid") == pid and payload.get("mode") == "batchmode"
            and payload.get("projectPath") == str(project) and payload.get("unityVersion") == version,
            "Foreign, interactive or stale Pipeline descriptor. No command sent.")


def ready(payload, project, pid, version):
    data = payload["data"]
    require(payload["success"] and data["count"] == len(data["instances"]) == 1 and not data.get("partial"),
            "Expected one ready Editor for this exact copy.")
    instance = data["instances"][0]
    # CLI sometimes omits batchmode in status (not in the descriptor). The
    # descriptor is checked before every request and must always be batchmode.
    require(instance.get("batchmode", True) is True and instance.get("projectPath") == str(project)
            and instance.get("pid") == pid and instance.get("editorVersion") == version
            and instance.get("role") == "main" and instance.get("state") == "ready",
            "Wrong Editor instance, version or state.")


def completed(result, test=False):
    if not test and result.get("status") == "up_to_date":
        require(not (result.get("failed") or result.get("compilationFailed") or result.get("errors")),
                "Current assemblies have compile errors.")
        return
    require(result.get("status") == "completed" and result.get("id")
            and not (result.get("failed") or result.get("compilationFailed") or result.get("errors")),
            "Incomplete, superseded or failed Editor operation.")
    if test:
        summary = result["summary"]
        require(summary["passed"] == summary["total"] > 0 and not any(
            summary.get(name, 0) for name in ("skipped", "inconclusive", "failed")),
            "Expected a nonempty, fully passing Editor test selection.")


class Editor:
    def __init__(self, project):
        tools = resolve("pipeline", project)
        self.project = project
        self.version = tools["versions"]["editor"]
        self.cli = tools["paths"]["unity"]
        self.engine = tools["paths"]["editor"]
        self.descriptor = project / "Library/Pipeline/.unity-pipeline-port"
        self.log = project / "Logs/pipeline.log"
        self.process = None
        self.helpers = []
        self.environment = dict(os.environ, **CLI_ENV)
        # Keep CLI settings, project selection and notifications local to this copy.
        home = project / "Builds/Tools/UnityCLI"
        home.mkdir(mode=0o700, parents=True, exist_ok=True)
        self.environment["HOME"] = str(home)

    def check_target(self):
        require(self.process.poll() is None and not self.descriptor.is_symlink(),
                "Owned Editor exited or descriptor is a link.")
        identity(json.loads(self.descriptor.read_bytes()), self.project, self.process.pid, self.version)

    def invoke(self, *command, timeout=30):
        require(command in (("status", "--until-ready"), ("command", "--detail", "compact"),
                            ("command", "editor", "status"), ("command", "editor", "quit"),
                            ("command", "console", "status"), ("command", "script", "recompile", "--wait"))
                or (len(command) == 10 and command[:6] == ("command", "test", "run", "--mode", "editor", "--filter")
                    and re.fullmatch(r"[A-Za-z_][.A-Za-z0-9_]*", command[6])
                    and command[7:] == ("--async-tests", "true", "--wait")),
                "Unrestricted Pipeline invocation refused.")
        self.check_target()
        # --project-path is always an existing absolute directory. Never switch to
        # a remembered instance, port scan, MCP or another project on failure.
        args = [self.cli, *command, "--project-path", self.project, "--json", "--timeout", str(timeout)]
        result = subprocess.run(args, cwd=self.project, env=self.environment, capture_output=True,
                                timeout=timeout + 10, stdin=subprocess.DEVNULL)
        if result.returncode:
            # A timeout can leave a pending operation. Never resubmit the write.
            try:
                report = json.loads(result.stdout)
                data = report.get("data") or {}
                detail = json.dumps(dict(exit=result.returncode, errors=report.get("errors") or data.get("errors"),
                                         operation=data.get("id") or data.get("operation", {}).get("id")))
            except (ValueError, AttributeError):
                detail = (result.stderr or result.stdout).decode(errors="replace")
            print(detail[:2048], file=sys.stderr)
            raise SystemExit(result.returncode)
        return json.loads(result.stdout)

    def start(self):
        require(not (self.descriptor.exists() or self.descriptor.is_symlink() or
                     (self.project / "Temp/UnityLockfile").exists()), "Editor already active or stale lock in copy.")
        self.process = subprocess.Popen([self.engine, "-batchmode", "-nographics", "-noaudio",
                                         *worker_args(), "-projectPath", self.project, "-logFile", self.log],
                                        cwd=self.project, stdin=subprocess.DEVNULL)
        # On cold import an absent descriptor is normal. Do not let CLI discovery
        # query any running instances until the child has published its identity.
        deadline = time.monotonic() + 300
        while not self.descriptor.exists():
            require(self.process.poll() is None and time.monotonic() < deadline,
                    f"Pipeline startup failed or timed out. Inspect {self.log}")
            time.sleep(.5)
        ready(self.invoke("status", "--until-ready", timeout=300), self.project, self.process.pid, self.version)
        self.helpers = package_manager(self.process.pid)
        catalogue = self.invoke("command", "--detail", "compact")["commands"]
        self.commands = {item["command"] for item in catalogue}
        require({"script recompile", "editor status", "console status", "editor quit"} <= self.commands,
                "Required Pipeline commands unavailable. Check the installed package.")
        print(json.dumps(dict(project=str(self.project), pid=self.process.pid, editor=self.version,
                              commands=len(self.commands))), flush=True)

    def run(self, selection):
        compile_result = self.invoke("command", "script", "recompile", "--wait", timeout=300)
        completed(compile_result)
        state = self.invoke("command", "editor", "status")
        require(state.get("projectPath") == str(self.project) and state.get("unityVersion") == self.version
                and state.get("status") == "ready" and not state.get("compiling") and not state.get("domainReloadInProgress"),
                "Editor did not reconnect to the same project after compilation.")
        receipt = dict(compile=compile_result["status"], operation=compile_result.get("id"),
                       generation=state["codeLoadCount"])
        if selection:
            require("test run" in self.commands, "The selected Pipeline package has no test runner.")
            test = self.invoke("command", "test", "run", "--mode", "editor", "--filter", selection,
                               "--async-tests", "true", "--wait", timeout=1200)
            completed(test, test=True)
            receipt.update(tests=test["summary"], testOperation=test["id"])
        truth = self.invoke("command", "console", "status")["groundTruth"]
        require(truth["consoleErrors"] == 0 and not truth["compilationFailed"] and not truth["compiling"],
                f"Editor reported console errors or incomplete compilation. Inspect {self.log}")
        print(json.dumps(receipt), flush=True)

    def stop(self):
        child = self.process
        if child is None:
            return
        try:
            if child.poll() is None:
                reply = self.invoke("command", "editor", "quit")
                require(reply.get("quitting") and reply.get("exitCode") == 0, "Editor refused clean shutdown.")
            require(child.wait(timeout=45) == 0, f"Editor failed. Inspect {self.log}")
        finally:
            if child.poll() is None:
                # This is exclusively the child launched above. Never signal a
                # PID obtained through discovery or copied out of a descriptor.
                child.terminate()
                try:
                    child.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait()
            wait_for_exit(self.helpers)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mode", nargs="?", choices=("serve", "check", "test"), default="serve")
    parser.add_argument("filter", nargs="?")
    args = parser.parse_args()
    if (args.mode == "test") != bool(args.filter) or (args.filter and not re.fullmatch(r"[A-Za-z_][.A-Za-z0-9_]*", args.filter)):
        parser.error("Use check, serve or test ClassName.MethodName")
    subprocess.run([sys.executable, "-B", PROJECT.parent / "benchmark/isolation.py", "owned", "editor"], check=True)
    with workspace.lease(PROJECT.parent, None) as seal:
        workspace.verify(PROJECT.parent, seal)
        editor = Editor(PROJECT)
        try:
            editor.start()
            if args.mode == "serve":
                # Compatibility mode, driven separately via the scoped CLI.
                require(editor.process.wait(timeout=1800) == 0, "Editor exited with an error.")
            else:
                editor.run(args.filter)
        finally:
            editor.stop()


if __name__ == "__main__":
    try:
        main()
    except subprocess.TimeoutExpired:
        sys.exit("Owned Editor operation timed out. Inspect Logs/pipeline.log before retrying.")
    except (KeyError, OSError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(f"Pipeline failed: {error}")
