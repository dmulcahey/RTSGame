"""Operate only a sealed, owned batch Editor. Never forward untrusted commands."""
import argparse
from contextlib import closing
import json
import os
from pathlib import Path
import pwd
import re
import select
import subprocess
import sys
import tempfile
import time
from xml.etree import ElementTree

from toolchain import CLI_ENV, PROJECT, read, require, resolve, scratch
from unity_log import check_shutdown
import workspace


def worker_args():
    workers = os.environ.get("MERIDIAN_JOB_WORKERS")
    require(not workers or re.fullmatch(r"[1-9][0-9]*", workers), "Invalid Editor worker count.")
    return ["-job-worker-count", workers] if workers else []


def editor_player_identity(project):
    settings = workspace.input_path(project, "ProjectSettings/ProjectSettings.asset")
    source = settings.read_text(encoding="utf-8")
    lines = source.split("\n")
    header = ["%YAML 1.1", "%TAG !u! tag:unity3d.com,2011:", "--- !u!129 &1", "PlayerSettings:"]
    require(lines[:4] == header and not re.search(r"[\x00-\x09\x0b-\x1f\x7f-\x9f\u2028\u2029]", source),
            "Editor launch requires canonical Unity PlayerSettings.")
    expected = dict(companyName="Meridian", productName="The Crossing")
    identity = {}
    # Unity writes one top-level PlayerSettings mapping with plain keys.
    # Refuse alternate YAML forms here so a second identity cannot override the first.
    for line in lines[4:]:
        if not line or line.startswith(("   ", "  - ")):
            continue
        member = re.fullmatch(r"  ([A-Za-z0-9_]+(?: [A-Za-z0-9_]+)*):(?: (.*))?", line)
        require(member, "Editor launch requires canonical Unity PlayerSettings.")
        key, value = member.groups()
        if key in expected:
            require(key not in identity, f"Duplicate Editor player identity key: {key}")
            identity[key] = value
    require(identity == expected, "Editor launch requires the Meridian / The Crossing player identity.")
    return identity["companyName"], identity["productName"]


def editor_write_protection(project):
    require(sys.platform == "darwin", "Editor write protection requires macOS.")
    company, product = editor_player_identity(project)
    home = Path(pwd.getpwuid(os.getuid()).pw_dir)
    require(home.is_absolute(), "Editor write protection requires an absolute account home.")
    home = home.resolve(strict=True)
    require(home.is_dir() and home != home.parent, "Invalid Editor account home.")
    locations = (home / "Library/Application Support", home / "Library/Caches")
    roots = []
    # The Editor can read persistent data from any of these macOS locations.
    for location in locations:
        data = location / company / product
        alternate = location / f"unity.{company}.{product}"
        require(data.resolve() == data and alternate.resolve() == alternate,
                "Redirected macOS player data. Editor launch refused.")
        roots.extend((data.parent, alternate))
    profile = "(version 1)(allow default)"
    command = ["/usr/bin/sandbox-exec"]
    for index, root in enumerate(roots):
        parameter = f"PLAYER_DATA_{index}"
        command.extend(("-D", f"{parameter}={root}"))
        profile += f'(deny file-write* (subpath (param "{parameter}")))'
    return [*command, "-p", profile]


def run_folder(project, prefix):
    logs = project / "Logs"
    scratch(logs)
    require(logs.resolve(strict=True) == logs, "Redirected Editor log directory.")
    folder = Path(tempfile.mkdtemp(prefix=prefix, dir=logs))
    scratch(folder)
    require(folder.parent == logs and folder.resolve(strict=True) == folder
            and not (folder.stat().st_mode & 0o077) and not any(folder.iterdir()),
            "Expected a fresh Editor run directory inside this copy.")
    return folder


def package_manager(editor_pid=None):
    # A late UPM helper can outlive its parent. After Editor exit inspect only
    # this authenticated scheduler group, which the child and its helpers inherit.
    scope = ("-P", str(editor_pid)) if editor_pid is not None else ("-g", str(os.getpgrp()))
    result = subprocess.run(["/usr/bin/pgrep", *scope, "-x", "UnityPackageManager"],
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
    require(isinstance(payload, dict) and payload.get("pid") == pid and payload.get("mode") == "batchmode"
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


def completed(result):
    if result.get("status") == "up_to_date":
        require(not (result.get("failed") or result.get("compilationFailed") or result.get("errors")),
                "Current assemblies have compile errors.")
        return
    require(result.get("status") == "completed" and result.get("id")
            and not (result.get("failed") or result.get("compilationFailed") or result.get("errors")),
            "Incomplete, superseded or failed Editor operation.")


def test_name(value):
    # Unity interprets -testFilter as a regular expression, including exclusions.
    match = re.fullmatch(r"(?:Crossing\.Editor\.)?([A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_]*)", value)
    require(match and value != "Crossing.Editor", "Expected one Editor test ClassName.MethodName.")
    return "Crossing.Editor." + match[1]


# Declare required coverage independently of Unity's reported counts. All
# current parameterized methods exercise both sides, even on a filtered run.
FACTION_METHODS = {
    "Crossing.Editor.RidgeInstrumentTests.InstrumentFollowsTheDisplayedSample",
    "Crossing.Editor.RidgeRolesPoolTests.CollectorUsesBothLensesAndTheDisplayedSocket",
    "Crossing.Editor.RidgeRolesPoolTests.CollectorFollowsTheLastParcel",
    "Crossing.Editor.RidgeRolesPoolTests.WorkerUsesOnlyReportedCargoAndRetiresHandoffs",
}


def verify_nunit(path, selection, project, pid):
    try:
        root = ElementTree.parse(path).getroot()
    except ElementTree.ParseError as error:
        raise ValueError(f"Malformed Editor test report {path}: {error}") from error
    assemblies = root.findall(".//test-suite[@type='Assembly']")
    cases = root.findall(".//test-case")
    require(root.tag == "test-run" and len(assemblies) == 1 and cases
            and assemblies[0].findall(".//test-case") == cases, "Expected one Editor assembly with tests.")
    assembly = assemblies[0]
    require(assembly.get("fullname") == str(project / "Library/ScriptAssemblies/Assembly-CSharp-Editor.dll"),
            "Foreign Editor test assembly.")
    for name, value in (("_PID", str(pid)), ("platform", "EditMode")):
        props = assembly.findall(f"./properties/property[@name='{name}']")
        require([prop.get("value") for prop in props] == [value], f"Wrong Editor test {name}.")
    fixture, method = selection.rsplit(".", 1)
    require(all(case.get("classname") == fixture and case.get("methodname") == method for case in cases),
            "Editor executed the wrong test.")
    names = {case.get("fullname", "") for case in cases}
    groups = assembly.findall(".//test-suite[@type='ParameterizedMethod']")
    total = str(len(cases))
    if selection in FACTION_METHODS:
        expected = {selection + "(Custodians)", selection + "(FarShore)"}
        require(len(groups) == 1 and groups[0].get("fullname") == selection
                and groups[0].get("testcasecount") == total and groups[0].findall(".//test-case") == cases
                and len(names) == len(cases) and names == expected,
                "Incomplete, duplicate or unrelated parameter cases.")
    else:
        require(not groups and len(cases) == 1 and names == {selection}, "Expected exactly the requested Editor test.")
    # An assembly's testcasecount includes unselected methods. Its reported
    # outcome counts cover only the cases run and must agree with the root.
    counts = dict(total=total, passed=total, failed="0", inconclusive="0", skipped="0")
    failure = root.findtext(".//test-case/failure/message") or root.findtext(".//failure/message") or ""
    require(root.get("testcasecount") == total and all(root.get(key) == value for key, value in counts.items())
            and all(suite.get(key, value) == value for suite in root.iter("test-suite") for key, value in counts.items())
            and all(node.get("result") == "Passed" for node in (root, *root.iter("test-suite"), *cases))
            and root.find(".//failure") is None,
            f"{selection} did not pass ({root.get('result')}). {failure[:1024]} See {path}")
    return dict(total=len(cases), passed=len(cases))


def verify_writers(text, xml, perf):
    lines = text.splitlines()
    expected = [f"Saving performance results to: {perf}"] if perf.exists() else []
    require([line for line in lines if line.startswith("Saving results to:")] == [f"Saving results to: {xml}"]
            and [line for line in lines if line.startswith("Saving performance results to:")] == expected
            and "Saving result file failed." not in text and "Saving performance results file failed." not in text,
            "Unexpected Editor result destination.")
    require(not os.path.lexists(str(perf) + ".tmp"), "Unfinished performance result replacement.")
    if expected:
        data = read(perf)
        require(isinstance(data, dict) and isinstance(data.get("Results"), list) and data["Results"]
                and all(isinstance(row, dict) and isinstance(row.get("Name"), str) and row["Name"].strip()
                        for row in data["Results"]), "Invalid Editor performance result.")


def verify_editor_log(text, project, version, revision):
    lines = text.splitlines()
    engine = f"Initialize engine version: {version} ({revision})"
    directory = f"Successfully changed project path to: {project}"
    require([line for line in lines if line.startswith("Initialize engine version:")] == [engine]
            and [line for line in lines if line.startswith("Successfully changed project path to:")] == [directory]
            and [line.split() for line in lines if line.startswith("Batch mode:")] == [["Batch", "mode:", "YES"]],
            "Wrong engine, project or Editor mode.")
    return lines


class Editor:
    descriptor_name = "Library/Pipeline/.unity-pipeline-port"
    def __init__(self, project):
        tools = resolve("pipeline", project)
        require(tools["project"] == str(project), "Wrong resolved Editor project.")
        self.project = project
        self.version = tools["versions"]["editor"]
        self.revision = tools["versions"]["revision"]
        self.cli = tools["paths"]["unity"]
        self.engine = tools["paths"]["editor"]
        self.descriptor = project / self.descriptor_name
        self.process = None
        self.helpers = []
        self.environment = dict(os.environ, **CLI_ENV)

    def descriptor_path(self):
        path = workspace.input_path(self.project, self.descriptor_name)
        if path.exists():
            require(path.stat().st_uid == os.getuid(), "Foreign Pipeline descriptor. No command sent.")
        return path

    def check_target(self):
        require(self.process.poll() is None, "Owned Editor exited. No command sent.")
        identity(read(self.descriptor_path()), self.project, self.process.pid, self.version)

    def invoke(self, *command, timeout=30):
        require(command in (("status", "--until-ready"), ("command", "--detail", "compact"),
                            ("command", "editor", "status"), ("command", "editor", "quit"),
                            ("command", "console", "status"), ("command", "script", "recompile", "--wait")),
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
        reply = json.loads(result.stdout)
        require(isinstance(reply, dict), "Malformed Pipeline reply.")
        return reply

    def command(self):
        require(not (os.path.lexists(self.descriptor) or os.path.lexists(self.project / "Temp/UnityLockfile")),
                "Editor already active or stale lock in copy.")
        return [self.engine, "-batchmode", "-nographics", "-noaudio", *worker_args(),
                "-projectPath", self.project, "-logFile", self.log]

    def start(self):
        protection = editor_write_protection(self.project)
        self.descriptor_path()
        # Keep CLI settings, project selection and notifications local to this copy.
        home = self.project / "Builds/Tools/UnityCLI"
        require(home.resolve() == home, "Redirected Pipeline CLI home.")
        home.mkdir(mode=0o700, parents=True, exist_ok=True)
        self.environment["HOME"] = str(home)
        folder = run_folder(self.project, "pipeline-editor-")
        self.log = folder / "editor.log"
        self.log_owner = folder.stat()
        command = [*protection, *self.command()]
        print(f"Pipeline Editor log: {self.log}", file=sys.stderr, flush=True)
        self.started = time.time_ns()
        self.process = subprocess.Popen(command, cwd=self.project, stdin=subprocess.DEVNULL)
        # On cold import an absent descriptor is normal. Do not let CLI discovery
        # query any running instances until the child has published its identity.
        deadline = time.monotonic() + 300
        while not self.descriptor_path().exists():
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

    def run(self):
        compile_result = self.invoke("command", "script", "recompile", "--wait", timeout=300)
        completed(compile_result)
        state = self.invoke("command", "editor", "status")
        require(state.get("projectPath") == str(self.project) and state.get("unityVersion") == self.version
                and state.get("status") == "ready" and not state.get("compiling") and not state.get("domainReloadInProgress"),
                "Editor did not reconnect to the same project after compilation.")
        receipt = dict(compile=compile_result["status"], operation=compile_result.get("id"),
                       generation=state["codeLoadCount"])
        truth = self.invoke("command", "console", "status")["groundTruth"]
        require(truth["consoleErrors"] == 0 and not truth["compilationFailed"] and not truth["compiling"],
                f"Editor reported console errors or incomplete compilation. Inspect {self.log}")
        print(json.dumps(receipt), flush=True)

    def test(self, value):
        selection = test_name(value)
        protection = editor_write_protection(self.project)
        folder = run_folder(self.project, "pipeline-test-")
        self.log = folder / "editor.log"
        xml, perf = folder / "tests.xml", folder / "performance.json"
        # Both test packages register callbacks. Without -runTests AND
        # -perfTestResults the performance package uses its default saver.
        # The child inherits the write denial before Unity can run either writer.
        command = [*protection, *self.command(), "-runTests", "-testPlatform", "EditMode",
                   "-testFilter", f"^{re.escape(selection)}$", "-testResults", xml, "-perfTestResults", perf]
        print(json.dumps(dict(selection=selection, directory=str(folder))), flush=True)
        started = time.time_ns()
        self.process = subprocess.Popen(command, cwd=self.project, stdin=subprocess.DEVNULL)
        child = self.process
        try:
            deadline = time.monotonic() + 1200
            while not self.helpers and child.poll() is None and time.monotonic() < deadline:
                self.helpers = package_manager(child.pid)
                if not self.helpers:
                    time.sleep(.5)
            status = child.wait(timeout=max(0, deadline - time.monotonic()))
        finally:
            self.reap()
        try:
            # A companion process can rotate the startup log at shutdown.
            for path in (xml, perf, self.log, folder / "editor_old.log"):
                if workspace.input_path(folder, path.name).exists():
                    info = path.stat()
                    require(info.st_uid == os.getuid() and info.st_mtime_ns >= started, f"Stale or foreign {path}")
            summary = verify_nunit(xml, selection, self.project, child.pid)
            text = "\n".join(path.read_text(errors="replace") for path in (folder / "editor_old.log", self.log)
                             if path.exists())
            verify_editor_log(text, self.project, self.version, self.revision)
            verify_writers(text, xml, perf)
            check_shutdown(text)
        except (OSError, ValueError) as error:
            if not status:
                raise
            print(error, file=sys.stderr)
        if status:
            print(f"Editor exited {status}. Inspect {folder}", file=sys.stderr)
            raise SystemExit(status if status > 0 else 128 - status)
        print(json.dumps(dict(project=str(self.project), editor=self.version, revision=self.revision,
                              pid=child.pid, selection=selection, tests=summary,
                              testResults=str(xml), performanceResults=str(perf) if perf.exists() else None)), flush=True)

    def reap(self):
        child = self.process
        if child.poll() is None:
            # Only signal the launched child, never a PID obtained by discovery.
            child.terminate()
            try:
                child.wait(timeout=15)
            except subprocess.TimeoutExpired:
                child.kill()
                child.wait()
        wait_for_exit(self.helpers)

    def verify_pipeline_exit(self):
        folder = self.log.parent
        owner = folder.stat()
        require(folder.resolve(strict=True) == folder and os.path.samestat(owner, self.log_owner)
                and owner.st_uid == os.getuid() and not (owner.st_mode & 0o077),
                f"Replaced or foreign Pipeline log directory {folder}")
        logs = []
        for name in ("editor_old.log", self.log.name):
            path = workspace.input_path(folder, name)
            if path.exists():
                info = path.stat()
                require(info.st_uid == os.getuid() and info.st_mtime_ns >= self.started,
                        f"Stale or foreign Pipeline log {path}")
                logs.append(path.read_text(errors="replace"))
        require(any(logs), f"Missing fresh Pipeline shutdown log. Inspect {self.log}")
        text = "\n".join(logs)
        lines = verify_editor_log(text, self.project, self.version, self.revision)
        require([path for option, path in zip(lines, lines[1:]) if option == "-logFile"] == [str(self.log)],
                "Editor log belongs to a different invocation.")
        # Pipeline can stop for a domain reload. Native cleanup and destruction
        # of the reload manager, plus the child exit, establish real shutdown.
        milestones = (f"Initialize engine version: {self.version} ({self.revision})",
                      "[Pipeline] Pipeline stopped", "Cleanup mono", "CodeReloadManager destroyed")
        positions = {line: offset for offset, line in enumerate(lines) if line in milestones}
        started = max((offset for offset, line in enumerate(lines) if line.startswith("[Pipeline] Pipeline started (")),
                      default=-1)
        engine, stopped, cleanup, destroyed = (positions.get(marker, -1) for marker in milestones)
        require(0 <= engine < started < stopped < cleanup < destroyed,
                f"Incomplete Editor shutdown. Inspect {self.log}")
        check_shutdown(text)

    def stop(self):
        child = self.process
        if child is None:
            return
        try:
            if child.poll() is None:
                self.helpers = sorted(set(self.helpers).union(package_manager(child.pid)))
                reply = self.invoke("command", "editor", "quit")
                require(reply.get("quitting") is True and type(reply.get("exitCode")) is int and reply["exitCode"] == 0,
                        "Editor refused clean shutdown.")
            require(child.wait(timeout=45) == 0, f"Editor failed. Inspect {self.log}")
        finally:
            self.reap()
            wait_for_exit(package_manager())
        self.verify_pipeline_exit()


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("mode", nargs="?", choices=("serve", "check", "test"), default="serve")
    parser.add_argument("filter", nargs="?")
    args = parser.parse_args()
    if (args.mode == "test") != (args.filter is not None):
        parser.error("Use check, serve or test ClassName.MethodName")
    if args.mode == "test":
        try:
            test_name(args.filter)
        except ValueError as error:
            parser.error(str(error))
    subprocess.run([sys.executable, "-B", PROJECT.parent / "benchmark/isolation.py", "owned", "editor"], check=True)
    with workspace.lease(PROJECT.parent, None) as seal:
        workspace.verify(PROJECT.parent, seal)
        editor = Editor(PROJECT)
        if args.mode == "test":
            return editor.test(args.filter)
        try:
            editor.start()
            if args.mode == "serve":
                # Compatibility mode, driven separately via the scoped CLI.
                require(editor.process.wait(timeout=1800) == 0, "Editor exited with an error.")
            else:
                editor.run()
        except BaseException:
            try:
                editor.stop()
            except (KeyError, OSError, ValueError, subprocess.SubprocessError, SystemExit) as error:
                print(f"Pipeline shutdown also failed: {error}", file=sys.stderr)
            raise
        else:
            editor.stop()


if __name__ == "__main__":
    try:
        main()
    except subprocess.TimeoutExpired:
        sys.exit("Owned Editor operation timed out. Inspect the printed Editor log before retrying.")
    except (KeyError, OSError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(f"Pipeline failed: {error}")
