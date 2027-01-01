"""Operate only a sealed, owned batch Editor. Never forward untrusted commands."""
import argparse
from contextlib import closing
import hashlib
import json
import os
from pathlib import Path
import pwd
import re
import select
import stat
import subprocess
import sys
import tempfile
import time
from xml.etree import ElementTree

from toolchain import CLI_ENV, EDITOR_OFFLINE, PROJECT, read, require, resolve, scratch
from unity_log import check_shutdown, verify_editor_log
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


def editor_write_protection(project, *, build=False):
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
    if build:
        # The generic IP exclusion alone rejects the package manager's local
        # TCP handshake on macOS. Only allow endpoints on the loopback host.
        profile = (EDITOR_OFFLINE + '(allow network-outbound (remote tcp "localhost:*"))'
                   '(allow network-inbound (local tcp "localhost:*"))')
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


EDITOR_ROLES = ("unity-editmode", "unity-editmode-metal", "unity-editmode-host")
EDITOR_COLUMNS = ["originalId", "selector", "sourceFile", "runner", "explicitFactionArguments", "classification"]
FOCUSED_TEST_SECONDS = 1200
# The full catalogue can outlast a focused run. Leave five minutes for verification
# and teardown within editor.sh's existing 2700-second owned process limit.
COMPLETE_ROLE_TEST_SECONDS = 2400


def editor_cases(path):
    """Validate the complete tracked denominator before choosing one runner's cases."""
    root = path.parents[2]
    catalogue = json.loads(path.read_bytes(), object_pairs_hook=workspace.unique)
    require(catalogue["schema"] == 1 and catalogue["editorColumns"] == EDITOR_COLUMNS,
            "Unknown Editor case inventory format.")
    portable = set(catalogue["scope"]["portable"])
    held = set(catalogue["scope"]["held"])
    require(portable and not portable & held, "Ambiguous Editor classifications.")
    known, declared, sources = set(), {}, set()
    count = 0
    for key, selector, source, runner, args, classification in catalogue["editorTests"]:
        require(test_name(selector) == selector and key.startswith("tool:public/test/nunit/")
                and key not in known and selector not in declared and runner in EDITOR_ROLES
                and classification in portable | held, "Duplicate or unsupported Editor inventory entry.")
        require(source.startswith("Crossing/Assets/Editor/") and source.endswith(".cs"),
                "Unexpected Editor test source.")
        sources.add(source)
        require(args in ([], ["Custodians", "FarShore"]), "Unsupported Editor parameter inventory.")
        known.add(key)
        declared[selector] = (key, tuple(args), runner, classification in portable)
        count += max(1, len(args))
    require(all(workspace.input_path(root, source).is_file() for source in sorted(sources)),
            "Missing tracked Editor source.")
    return declared, count


def editor_selection(project, role, requested=()):
    require(role in EDITOR_ROLES, f"Unknown Editor runner: {role}.")
    declared, count = editor_cases(workspace.input_path(project, "Tools/checkout_inventory.json"))
    selected = {selector: (key, arguments) for selector, (key, arguments, runner, portable) in declared.items()
                if runner == role and portable}
    if requested:
        exact = [test_name(value) for value in requested]
        require(len(set(exact)) == len(exact) and set(exact) <= selected.keys(),
                "Duplicate, held, unknown or wrong-runner Editor case.")
        selected = {selector: selected[selector] for selector in exact}
    require(selected, f"No ordinary Editor cases on {role}.")
    return selected, count


def editor_static_routes(catalogue):
    """Resolve the original static checks to already registered NUnit leaves."""
    originals = {key for key, category in catalogue["originalR4ModeIds"].items() if category == "staticEditor"}
    registered = {row[0] for row in catalogue["editorTests"]}
    require(originals and all(key.startswith("tool:public/test/editor-static/") for key in originals),
            "Missing or invalid original static Editor inventory.")
    routes = {}
    for original, cases in catalogue["editorStaticRoutes"]:
        require(original in originals and original not in routes and isinstance(cases, list) and cases
                and all(isinstance(case, str) and case in registered for case in cases)
                and len(cases) == len(set(cases)), "Duplicate or unsupported static Editor binding.")
        routes[original] = tuple(cases)
    require(routes.keys() == originals, "Missing original static Editor bindings.")
    return routes


def editor_static_outcomes(catalogue, role_outcomes):
    """Join original obligations to actual verified NUnit completions without extra execution."""
    routes = editor_static_routes(catalogue)
    portable = set(catalogue["scope"]["portable"])
    by_role = {role: [] for role in EDITOR_ROLES}
    for case, _, _, role, _, classification in catalogue["editorTests"]:
        if classification in portable:
            by_role[role].append(case)
    passed = set()
    for role, result in role_outcomes.items():
        require(role in by_role and result.get("selection") == role and by_role[role]
                and result.get("caseIds") == by_role[role] and not passed.intersection(by_role[role]),
                f"Missing, duplicate or foreign Editor completions for {role}.")
        passed.update(by_role[role])
    return {original: ("passed" if passed.issuperset(cases) else "blocked")
            for original, cases in routes.items()}


def verify_nunit(path, selection, project, pid, *, inventory=None, denominator=None):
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
    if inventory is None:
        inventory = {selection: (selection, ())}
    if denominator is not None:
        # Unity's Assembly suite reports the compiled, unfiltered count even
        # for exact filters. All role runs must see the same full denominator.
        require(assembly.get("testcasecount") == str(denominator),
                "Compiled Editor test count differs from the tracked inventory.")
    expected = {}
    for method, (_, arguments) in inventory.items():
        names = tuple(f"{method}({argument})" for argument in arguments) or (method,)
        expected.update((name, method) for name in names)
    actual = {}
    for case in cases:
        name = case.get("fullname")
        method = f'{case.get("classname")}.{case.get("methodname")}'
        require(name not in actual and expected.get(name) == method,
                "Duplicate, unrelated or incomplete Editor parameter cases.")
        actual[name] = method
    require(actual == expected, "Missing Editor methods or parameter cases.")

    groups = assembly.findall(".//test-suite[@type='ParameterizedMethod']")
    grouped = {group.get("fullname"): group for group in groups}
    parameters = {method: arguments for method, (_, arguments) in inventory.items() if arguments}
    require(len(grouped) == len(groups) and grouped.keys() == parameters.keys(),
            "Incomplete, duplicate or unrelated parameter cases.")
    for method, arguments in parameters.items():
        group = grouped[method]
        names = {f"{method}({argument})" for argument in arguments}
        leaves = group.findall(".//test-case")
        require(group.get("testcasecount") == str(len(arguments))
                and {leaf.get("fullname") for leaf in leaves} == names,
                "Incomplete, duplicate or unrelated parameter cases.")

    # Unfiltered testcasecount differs from actual totals for assembly and
    # enclosing suites. Every reported outcome must match its own leaves.
    def valid_outcome(node, leaves, *, required):
        total = str(leaves)
        counts = dict(total=total, passed=total, failed="0", inconclusive="0", skipped="0")
        return node.get("result") == "Passed" and all(
            (node.get(key) if required else node.get(key, value)) == value for key, value in counts.items())

    failure = root.findtext(".//test-case/failure/message") or root.findtext(".//failure/message") or ""
    require(root.get("testcasecount") == str(len(cases)) and valid_outcome(root, len(cases), required=True)
            and all(valid_outcome(suite, len(suite.findall(".//test-case")), required=False)
                    for suite in root.iter("test-suite"))
            and all(case.get("result") == "Passed" for case in cases)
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


def verify_test_results(folder, project, selection, pid, engine, started, *,
                        inventory=None, denominator=None, owner=None, require_log=True):
    """Verify one completed batch Editor test run's files, NUnit report, device, writers and shutdown."""
    folder = Path(folder)
    project = Path(project)
    require(type(pid) is int and pid > 0 and type(started) is int and started >= 0
            and isinstance(engine, str) and bool(engine.strip()),
            "Invalid Editor test verification identity.")
    if selection in EDITOR_ROLES:
        require(isinstance(inventory, dict) and bool(inventory) and type(denominator) is int and denominator > 0,
                f"Editor role verification requires inventory and denominator for {selection}.")
    else:
        require(test_name(selection) == selection and denominator is None,
                f"Invalid Editor test selection: {selection}.")
    folder_info = folder.lstat()
    require(folder.is_absolute() and folder.parent == project / "Logs" and folder.name.startswith("pipeline-test-")
            and folder.resolve(strict=True) == folder and stat.S_ISDIR(folder_info.st_mode)
            and folder_info.st_uid == os.getuid() and not (folder_info.st_mode & 0o077)
            and (owner is None or os.path.samestat(owner, folder_info)),
            f"Replaced or foreign Editor test run directory {folder}.")
    xml, perf, log, old_log = (folder / name for name in
                               ("tests.xml", "performance.json", "editor.log", "editor_old.log"))
    # A companion process can rotate the startup log at shutdown.
    for path in (xml, perf, log, old_log):
        checked = workspace.input_path(folder, path.name)
        if os.path.lexists(checked):
            info = checked.lstat()
            require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1
                    and info.st_uid == os.getuid() and info.st_mtime_ns >= started,
                    f"Stale or foreign {path}")
    summary = verify_nunit(xml, selection, project, pid, inventory=inventory, denominator=denominator)
    logs = [path for path in (old_log, log) if path.exists()]
    require(logs, f"Missing fresh Editor test log in {folder}.")
    text = "\n".join(path.read_text(errors="replace") for path in logs)
    lines = verify_editor_log(text, project, log=log if require_log else None, engine=engine)
    if selection in EDITOR_ROLES:
        metal = selection == "unity-editmode-metal"
        device = "Metal" if metal else "Null"
        devices = [line for line in lines if line.startswith("Forcing GfxDevice:")]
        metal_caps = [line for line in lines if line.startswith("Initializing Metal device caps:")]
        require(devices == [f"Forcing GfxDevice: {device}"]
                and (bool(metal_caps) and all(re.fullmatch(r"Initializing Metal device caps: .*\S.*", line)
                                              for line in metal_caps) if metal else not metal_caps),
                f"Editor did not activate the required {device} device.")
    verify_writers(text, xml, perf)
    check_shutdown(text)
    return summary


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

    def command(self, *, metal=False):
        require(not (os.path.lexists(self.descriptor) or os.path.lexists(self.project / "Temp/UnityLockfile")),
                "Editor already active or stale lock in copy.")
        return [self.engine, "-batchmode", "-force-metal" if metal else "-nographics", "-noaudio", *worker_args(),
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
        inventory = None
        path = workspace.input_path(self.project, "Tools/checkout_inventory.json")
        if path.exists():
            declared, _ = editor_cases(path)
            if selection in declared:
                key, arguments, runner, portable = declared[selection]
                require(portable and runner == "unity-editmode",
                        f"Use the authorized {runner} checkout runner for {selection}.")
                inventory = {selection: (key, arguments)}
        return self.run_tests(selection, inventory=inventory)

    def test_role(self, role, methods, *, source_seal=None):
        inventory, denominator = editor_selection(self.project, role, methods)
        if role == "unity-editmode-host":
            from managed import require_host
            require_host(self.project)
        timeout = FOCUSED_TEST_SECONDS if methods else COMPLETE_ROLE_TEST_SECONDS
        return self.run_tests(role, inventory=inventory, denominator=denominator, timeout=timeout,
                              restore_seal=None if methods else source_seal)

    def run_tests(self, selection, *, inventory=None, denominator=None, timeout=FOCUSED_TEST_SECONDS,
                  restore_seal=None):
        metal = selection == "unity-editmode-metal"
        root = self.project.parent
        sealed = workspace.input_path(root, workspace.SEAL).is_file()
        bundle = root / workspace.PLUGIN
        meta_key = workspace.PLUGIN + ".meta"
        orphan = None
        if sealed and restore_seal is not None and not os.path.lexists(bundle) and meta_key in restore_seal["files"]:
            # Cold Unity imports can remove metadata for the absent generated plugin.
            # Keep its sealed preimage so the strict test readback can precede shell exit.
            with workspace.input_path(root, meta_key).open("rb") as stream:
                body = stream.read(workspace.MAX_IMPORT_BLOB_BYTES + 1)
                info = os.fstat(stream.fileno())
            require(len(body) <= workspace.MAX_IMPORT_BLOB_BYTES
                    and hashlib.sha256(body).hexdigest() == restore_seal["files"][meta_key],
                    "Changed tracked plugin metadata before Editor launch.")
            orphan = body, stat.S_IMODE(info.st_mode)
        protection = editor_write_protection(self.project)
        folder = run_folder(self.project, "pipeline-test-")
        self.log = folder / "editor.log"
        owner = folder.stat()
        xml, perf = folder / "tests.xml", folder / "performance.json"
        # Both test packages register callbacks. Without -runTests AND
        # -perfTestResults the performance package uses its default saver.
        # The child inherits the write denial before Unity can run either writer.
        names = inventory if inventory is not None else (selection,)
        filters = ";".join(f"^{re.escape(name)}$" for name in names)
        assembly = ["-assemblyNames", "Assembly-CSharp-Editor"] if denominator is not None else []
        command = [*protection, *self.command(metal=metal), "-runTests", "-testPlatform", "EditMode",
                   *assembly, "-testFilter", filters, "-testResults", xml, "-perfTestResults", perf]
        print(json.dumps(dict(selection=selection, directory=str(folder))), flush=True)
        started = time.time_ns()
        self.process = subprocess.Popen(command, cwd=self.project, stdin=subprocess.DEVNULL)
        child = self.process
        try:
            deadline = time.monotonic() + timeout
            while not self.helpers and child.poll() is None and time.monotonic() < deadline:
                self.helpers = package_manager(child.pid)
                if not self.helpers:
                    time.sleep(.5)
            status = child.wait(timeout=max(0, deadline - time.monotonic()))
        finally:
            self.reap()
        try:
            summary = verify_test_results(
                folder, self.project, selection, child.pid, f"{self.version} ({self.revision})", started,
                inventory=inventory, denominator=denominator, owner=owner, require_log=sealed)
        except (OSError, ValueError) as error:
            if not status:
                raise
            print(error, file=sys.stderr)
        if status:
            print(f"Editor exited {status}. Inspect {folder}", file=sys.stderr)
            raise SystemExit(status if status > 0 else 128 - status)
        restored = {}
        if sealed and restore_seal is not None:
            if orphan is not None and not os.path.lexists(bundle) and not os.path.lexists(root / meta_key):
                from workspace_archive import _publish
                target = workspace.input_path(root, meta_key)
                body, mode = orphan
                with tempfile.NamedTemporaryFile(dir=target.parent, prefix=".crossing-editor-",
                                                 delete=False) as stream:
                    stage = Path(stream.name)
                    try:
                        stream.write(body)
                        stream.flush()
                        os.fchmod(stream.fileno(), mode)
                        os.fsync(stream.fileno())
                        _publish(stage, target)
                    finally:
                        stage.unlink(missing_ok=True)
            restored = workspace.restore_editor_import(root, restore_seal, f"{self.version} ({self.revision})")
            workspace.verify(root, restore_seal)
        if sealed:
            import workspace_lifecycle
            workspace_lifecycle.record_editor_test_import(
                self.project.parent, f"{self.version} ({self.revision})",
                [path for path in (xml, perf, self.log, folder/"editor_old.log") if path.exists()])
        outcome = dict(project=str(self.project), editor=self.version, revision=self.revision,
                       pid=child.pid, selection=selection, tests=summary, testResults=str(xml),
                       performanceResults=str(perf) if perf.exists() else None)
        if denominator is not None:
            outcome.update(assemblyCases=denominator, caseIds=[value[0] for value in inventory.values()])
        if restored:
            outcome["editorImportChanges"] = restored
        print(json.dumps(outcome), flush=True)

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
        lines = verify_editor_log(text, self.project, log=self.log, engine=f"{self.version} ({self.revision})")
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
    parser.add_argument("mode", nargs="?", choices=("serve", "check", "test", "test-role"), default="serve")
    parser.add_argument("selection", nargs="*")
    args = parser.parse_args()
    try:
        if args.mode == "test" and len(args.selection) == 1:
            test_name(args.selection[0])
        elif args.mode == "test-role" and args.selection and args.selection[0] in EDITOR_ROLES:
            for method in args.selection[1:]:
                test_name(method)
        elif args.mode not in ("serve", "check") or args.selection:
            parser.error("Use check, serve, test ClassName.MethodName, or test-role ROLE [ClassName.MethodName ...]")
    except ValueError as error:
        parser.error(str(error))
    subprocess.run([sys.executable, "-B", PROJECT.parent / "benchmark/isolation.py", "owned", "editor"], check=True)
    with workspace.lease(PROJECT.parent, None) as seal:
        workspace.verify(PROJECT.parent, seal)
        editor = Editor(PROJECT)
        if args.mode == "test":
            return editor.test(args.selection[0])
        if args.mode == "test-role":
            return editor.test_role(args.selection[0], args.selection[1:], source_seal=seal)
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
