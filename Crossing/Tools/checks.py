"""Plan and dispatch Crossing checks. Suite names and policies come from Checks.dll."""
import argparse
from collections import deque
from contextlib import ExitStack, nullcontext
from copy import deepcopy
from dataclasses import dataclass
from importlib.machinery import PathFinder, SourceFileLoader
import hashlib
import importlib.util
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
import traceback
import unittest

import affected
import scenario
from scenario import PROJECT, atomic, discovery, isolation, runner
import coverage_registry
import submissions
import workspace
import workspace_lifecycle

TOOLS = PROJECT / "Tools"
BENCH = PROJECT.parent / "benchmark/run-comparison.sh"
ROOTS = ("Tools", "Diagnostics", "Tests")
SKILLS = affected.SKILLS
CHECKOUT_INVENTORY = "Crossing/Tools/checkout_inventory.json"
PROVIDER_SHA256 = "CROSSING_CHECK_PROVIDER_SHA256"
PROVIDER_CASES = "CROSSING_CHECK_PROVIDER_CASES"
PROVIDER_SEALED_SOURCE = "CROSSING_CHECK_PROVIDER_SEALED_SOURCE"
UNIT_COMPLETED = "CROSSING_UNIT_COMPLETED "
UNIT_RESULTS = "CROSSING_UNIT_RESULTS "
# Most modules use private fixtures. The scale resolver actually builds in
# Builds/Tools/Scale and must reserve the source project for that operation.
PROJECT_TESTS = {"Tools/test_scale.py"}
# The preflight test runs Roslyn, but writes only in its own fixture.
MANAGED_TESTS = PROJECT_TESTS | {"Tools/test_compile.py"}
# Only promote selected checks. Keep the actual guards with their owners,
# including the whole scale module that scans stack allocations in production.
# The semantic adapter check proves generated preparation helpers match their
# pinned sources. A stale fingerprint there invalidates gameplay preparation.
ADMISSION = MANAGED_TESTS | {
    "catalogue", "Tools/test_generate_semantic_adapters.py",
    "Tools/test_active_scale.py", "Tools/test_multiplayer.py",
    "Tools/test_workspace_lifecycle.py", "Tools/test_isolation_lifecycle.py",
    "ROSTER_SCHEMA", "SCRATCH", "ACTOR_COLUMNS", "ROSTER_LIFETIME",
    "EVENT_BATCH", "PUBLICATION", "WORLD_PUBLICATION", "WATCH_READBACK",
    "ACTIVE_SCALE", "SCENARIO_LIMITS", "diagnostic-build",
}
SUITE_SELECTOR = re.compile(r"[A-Z][A-Z0-9_]*")
CAP_SELECTOR = re.compile(r"cap:[A-Za-z0-9][A-Za-z0-9_-]*")
COMPILER_ERROR = re.compile(
    r"^(?:.+?\(\d+(?:,\d+)?\):\s*(?:fatal\s+)?error\s+[A-Z]{2,}\d+:\s*.+"
    r"|(?:MSBUILD|CSC|VBC|DOTNET)\s*:\s*error\s+[A-Z]{2,}\d+:\s*.+"
    r"|.+?:\d+(?::\d+)?:\s*(?:fatal\s+)?error:\s*.+)"
)
ASSERTION_FAILURE_MARKER = "SCENARIO_ASSERTION_FAILURE "


def provider_path(name):
    parts = Path(name).parts
    if {"bin", "obj", "__pycache__", ".venv"}.intersection(parts):
        return False
    if name.startswith(SKILLS):
        return len(parts) == 5 and parts[3] == "scripts" and Path(name).match("test_*.py")
    return (len(parts) > 1 and parts[0] in ROOTS and
            (Path(name).match("test_*.py") or name.endswith(".sh")))


def provider_key(name):
    workspace.relative(name)
    if not provider_path(name):
        raise ValueError(f"Unrecognized check provider {name}")
    return affected.repository_key(name)


def tracked_files(*paths):
    root = PROJECT.parent
    if not (root / ".git").exists():
        raise ValueError("Check discovery requires a Git checkout or a registered source seal")
    tracked = runner.command(["git", "--literal-pathspecs", "ls-files", "-z", "--", *paths],
                             cwd=root, timeout=15, stdout=subprocess.PIPE)
    tracked.check_returncode()
    return filter(None, os.fsdecode(tracked.stdout).split("\0"))


class ProviderImport(PathFinder):
    """Load checked-in Python modules from the current source, without cached bytecode."""

    def __init__(self, root, files, observed=None):
        self.root, self.files, self.observed = root, files, observed
        prefixes = (Path(sys.prefix).resolve(), Path(sys.base_prefix).resolve())
        paths = (Path(entry).resolve() for entry in sys.path if Path(entry).is_absolute())
        self.platform = tuple(path for path in paths if any(path.is_relative_to(base) for base in prefixes))

    def find_spec(self, fullname, path=None, target=None):
        spec = super().find_spec(fullname, path, target)
        if spec is None:
            return None
        if spec.origin is None:
            for location in spec.submodule_search_locations or ():
                directory = Path(location).absolute()
                if directory.is_relative_to(self.root):
                    key = directory.relative_to(self.root).as_posix()
                    if directory.resolve() != directory or not any(name.startswith(key + "/") for name in self.files):
                        raise ImportError(f"Undeclared or linked checkout package: {fullname}")
                elif not self.installed(directory):
                    raise ImportError(f"Import outside verified source and toolchain: {fullname}")
            return spec
        source = Path(spec.origin).absolute()
        if not source.is_relative_to(self.root):
            if not self.installed(source):
                raise ImportError(f"Import outside verified source and toolchain: {fullname}")
            return spec
        key = source.relative_to(self.root).as_posix()
        if key not in self.files or type(spec.loader) is not SourceFileLoader:
            raise ImportError(f"Undeclared checkout Python source: {key}")
        source = workspace.input_path(self.root, key)
        content = source.read_bytes()
        expected = self.files[key]
        stamp = hashlib.sha256(content).hexdigest()
        if expected is not None and stamp != expected:
            raise ImportError(f"Changed sealed Python dependency: {key}")
        if self.observed is not None:
            self.observed[key] = stamp
        spec.loader = VerifiedSource(fullname, str(source), content)
        return spec

    def installed(self, path):
        return any(path.resolve().is_relative_to(directory) for directory in self.platform)


class VerifiedSource(SourceFileLoader):
    def __init__(self, name, path, content):
        super().__init__(name, path)
        self.content = content

    def get_code(self, fullname):
        return self.source_to_code(self.content, self.path)


class UnitResult(unittest.TextTestResult):
    def __init__(self, *args):
        super().__init__(*args)
        self.started = []
        self.succeeded = []

    def startTest(self, test):
        super().startTest(test)
        self.started.append(test.id())

    def addSuccess(self, test):
        super().addSuccess(test)
        self.succeeded.append(test.id())


def case_ids(suite):
    for test in suite:
        if isinstance(test, unittest.TestSuite):
            yield from case_ids(test)
        else:
            yield test.id()


def valid_case_ids(ids):
    return (isinstance(ids, list) and bool(ids) and all(isinstance(case, str) and case for case in ids)
            and sorted(set(ids)) == ids)


def python_bootstrap(root):
    paths = {Path(module.__file__).absolute() for module in tuple(sys.modules.values())
             if isinstance(getattr(module, "__file__", None), str)}
    keys = {path.relative_to(root).as_posix() for path in paths if path.is_relative_to(root)}
    return {key: workspace.sha(workspace.input_path(root, key)) for key in sorted(keys)}


def unit_checks(path, expected=None, *, expected_cases=None, scoped=False):
    """Run the selected physical project file with its source held through completion."""
    path = path.absolute()
    root = PROJECT.parent
    if path.suffix != ".py" or not path.is_relative_to(root):
        raise ValueError("Expected a Python provider in this project")
    key = path.relative_to(root).as_posix()
    name = key.removeprefix("Crossing/")
    if provider_key(name) != key:
        raise ValueError(f"Unrecognized Python provider {key}")
    with ExitStack() as ownership:
        seal = None
        if os.path.lexists(root / workspace.SEAL):
            seal = ownership.enter_context(workspace.lease(root, None, read_only=True))
            workspace_lifecycle.check_seal(root, seal)
        if scoped and (seal is None or expected is None or expected_cases is None):
            raise ValueError("Scoped Python check requires an owned source seal and planned assertions")
        path = workspace.input_path(root, key)
        if not path.is_file():
            raise ModuleNotFoundError(f"No module named '{path.stem}'")
        if seal is None and not (root / ".git").exists():
            raise ValueError("Provider requires a Git checkout or registered source seal")
        files = seal["files"] if seal is not None else dict.fromkeys(tracked_files())
        source = path.read_bytes()
        digest = hashlib.sha256(source).hexdigest()
        if expected is not None and digest != expected:
            raise ValueError(f"Changed selected check {path}")
        if seal is not None and files.get(key) != digest:
            raise ValueError(f"Changed or undeclared sealed check {name}")
        if key not in files:
            raise ValueError(f"Undeclared checkout check {name}")
        observed = None
        if scoped:
            observed = python_bootstrap(root) | {key: digest}
            if any(files.get(path) != stamp for path, stamp in observed.items()):
                raise ValueError("Changed scoped Python startup inputs")

        spec = importlib.util.spec_from_file_location(path.stem, path)
        if spec is None or path.stem in sys.modules:
            raise ValueError(f"Cannot load unique provider {path}")
        code = compile(source, str(path), "exec", dont_inherit=True)
        module = importlib.util.module_from_spec(spec)
        original_path, original_finders = sys.path.copy(), sys.meta_path.copy()
        # Dispatcher tests run the same loader against their own sealed
        # fixtures. Replace the current guard for that verified root, then
        # restore it in finally. Never put the unrestricted finder back.
        slots = [i for i, finder in enumerate(original_finders)
                 if finder is PathFinder or type(finder) is ProviderImport]
        if len(slots) != 1:
            raise ValueError("Expected one source import finder")
        sys.path.insert(0, str(path.parent))
        sys.meta_path[slots[0]] = ProviderImport(root, files, observed)
        sys.modules[spec.name] = module
        try:
            exec(code, module.__dict__)
            if scoped:
                reader = getattr(module, "sealed_source", None)
                if not callable(reader):
                    raise ValueError(f"Missing scoped Python reader for {name}")
                reader_inputs = ownership.enter_context(reader(PROJECT, seal))
            loader = unittest.TestLoader()
            # Enumerate the module's ordinary test declarations independently
            # of a custom load_tests hook and independently of result counts.
            declared = sorted(case_ids(loader.suiteClass(
                loader.loadTestsFromTestCase(cls) for cls in vars(module).values()
                if isinstance(cls, type) and issubclass(cls, unittest.TestCase)
            )))
            if expected_cases is not None and declared != expected_cases:
                missing = sorted(set(expected_cases) - set(declared))
                extra = sorted(set(declared) - set(expected_cases))
                raise ValueError(f"Checkout Python cases differ for {name}. Missing: {missing}. Extra: {extra}.")
            suite = loader.loadTestsFromModule(module)
            if loader.errors:
                raise ValueError(f"Invalid test discovery in {name}")
            if not declared:
                raise ValueError(f"No tests in {path}")
            if len(set(declared)) != len(declared) or sorted(case_ids(suite)) != declared:
                raise ValueError(f"Missing, duplicate or substituted tests in {name}")
            result = unittest.TextTestRunner(resultclass=UnitResult).run(suite)
        except SystemExit as exc:
            raise ValueError(f"Provider exited before completing tests: {name}") from exc
        finally:
            sys.modules.pop(spec.name, None)
            sys.path[:] = original_path
            sys.meta_path[:] = original_finders
        outcomes = dict.fromkeys(result.succeeded, "passed")
        for witnesses, status in ((result.failures, "failed"), (result.errors, "error"),
                                  (result.skipped, "skipped"), (result.expectedFailures, "expected-failure")):
            for test, _ in witnesses:
                # Several failing/skipped subtests are one failed method.
                outcomes[getattr(test, "test_case", test).id()] = status
        for test in result.unexpectedSuccesses:
            outcomes[test.id()] = "unexpected-success"
        exact = (result.testsRun == len(declared) and sorted(result.started) == declared
                 and set(outcomes) == set(declared) and len(result.succeeded) == len(set(result.succeeded)))
        report = dict(provider=name, sha256=digest, declared=declared, executed=result.started,
                      results=[dict(id=case, status=outcomes.get(case, "not-run")) for case in declared])
        if scoped and result.wasSuccessful():
            if (not isinstance(reader_inputs, dict) or not reader_inputs or any(
                    files.get(path) != stamp or observed.get(path, stamp) != stamp
                    for path, stamp in reader_inputs.items())):
                raise ValueError(f"Missing or changed scoped Python reader inputs for {name}")
            report["inputs"] = observed | reader_inputs
        print(UNIT_RESULTS + json.dumps(report, separators=(",", ":")), file=sys.stderr, flush=True)
        if result.skipped or result.expectedFailures or not exact:
            raise ValueError(f"Mandatory assertions missing, skipped or expected to fail: {result.skipped}")
        if not result.wasSuccessful():
            return 1
    print(UNIT_COMPLETED + digest, file=sys.stderr, flush=True)
    return 0


def unit_report(log, name, expected, cases, *, scoped=False):
    """Read only current-invocation outcomes with an exact, unique test identity."""
    with log.open("rb") as evidence:
        prefix = UNIT_RESULTS.encode()
        rows = [line.removeprefix(prefix) for line in evidence if line.startswith(prefix)]
    if len(rows) != 1:
        return None
    try:
        row = json.loads(rows[0], object_pairs_hook=workspace.unique)
        declared, executed, results = row["declared"], row["executed"], row["results"]
        keys = {"provider", "sha256", "declared", "executed", "results"}
        if scoped:
            observed = row.get("inputs")
            if (not isinstance(observed, dict) or observed.get(provider_key(name)) != expected
                    or len(observed) < 2 or not all(map(workspace.is_digest, observed.values()))):
                return None
            keys.add("inputs")
        if (set(row) != keys
                or row["provider"] != name or row["sha256"] != expected or not declared
                or any(not isinstance(case, str) or not case for case in declared + executed)
                or sorted(set(declared)) != declared or len(set(executed)) != len(executed)
                or not set(executed).issubset(declared) or cases is not None and declared != cases
                or not isinstance(results, list) or [test["id"] for test in results] != declared
                or any(set(test) != {"id", "status"} or test["status"] not in
                       ("passed", "failed", "error", "skipped", "expected-failure", "unexpected-success", "not-run")
                       for test in results)):
            return None
    except (ValueError, TypeError, AttributeError, KeyError, UnicodeError):
        return None
    return row


def unit_completed(log, expected, offset=0):
    """Require one completion witness from the expected provider."""
    marker = (UNIT_COMPLETED + expected + "\n").encode()
    with open(log, "rb") as evidence:
        evidence.seek(offset)
        return sum(line == marker for line in evidence) == 1


def provider_files(entries, *, sealed):
    candidates = set()
    for key, expected in entries:
        if not key.startswith(("Crossing/", SKILLS)):
            continue
        name = key.removeprefix("Crossing/")
        if not provider_path(name):
            continue
        path = workspace.input_path(PROJECT.parent, provider_key(name))
        if not path.is_file():
            raise ValueError(f"Missing declared check {name}")
        if sealed and (not workspace.is_digest(expected) or workspace.sha(path) != expected):
            raise ValueError(f"Changed sealed check {name}")
        candidates.add(name)
    return sorted(candidates)


def files():
    root = PROJECT.parent
    if os.path.lexists(root / workspace.SEAL):
        # A registered workspace records explicit --take and --overlay inputs
        # in its seal and has the same authority in a Git-less export.
        with workspace.lease(root, None, read_only=True) as seal:
            workspace_lifecycle.check_seal(root, seal)
            return provider_files(seal["files"].items(), sealed=True)
    paths = [*("Crossing/" + name for name in ROOTS), SKILLS]
    return provider_files(((key, None) for key in tracked_files(*paths)), sealed=False)


def controls():
    # Command entry points only. The actual tests and assertions live with
    # their owners. Never start the editor or player during ordinary discovery.
    commands = {"figures": [sys.executable, "-B", TOOLS / "check_figures.py"],
                "spelling": [TOOLS / "check.sh", "spelling"],
                "skill-shell": [sys.executable, "-B", Path(__file__).resolve(), "_skill_shell"]}
    if (PROJECT / "Rules/RidgeScale.json").is_file():
        commands["catalogue"] = [sys.executable, "-B", TOOLS / "scale.py", "check", "--json"]
    return commands


def guide_checks(root, files):
    """Check local destinations against the sealed file list, even on a case-insensitive Mac."""
    from posixpath import normpath
    from urllib.parse import unquote, urlsplit

    docs = {name: (root/name).read_text() for name in sorted(files)
            if Path(name).suffix.lower() in affected.GUIDE_EXTENSIONS}
    folders = {str(folder) for name in files for folder in Path(name).parents}
    links = anchors = examples = skills = 0
    headings = {}
    for name, text in docs.items():
        # These guides use ATX headings and inline Markdown links.
        ids = set()
        for title in re.findall(r"^#{1,6} +(.+)$", text, re.M):
            key = re.sub(r"[^\w\- ]", "", title.strip().lower()).replace(" ", "-")
            index, unique = 0, key
            while unique in ids:
                index += 1
                unique = f"{key}-{index}"
            ids.add(unique)
        headings[name] = ids

    for name, text in docs.items():
        for link in re.findall(r"\[[^\]\n]*\]\(([^)\n]+)\)", text):
            address = urlsplit(link.strip("<>"))
            if address.scheme in ("http", "https", "mailto"):
                continue
            path = unquote(address.path)
            target = normpath(str(Path(name).parent/path)) if path else name
            if address.scheme or address.netloc or (target not in files and target not in folders):
                raise ValueError(f"Broken local link in {name}: {link}")
            links += 1
            if address.fragment and target in docs:
                if unquote(address.fragment) not in headings[target]:
                    raise ValueError(f"Missing heading in {name}: {link}")
                anchors += 1
        for shell, block in re.findall(r"^```(sh|bash|zsh)[ \t]*\n(.*?)^```[ \t]*$", text, re.M | re.S):
            parser = "zsh" if shell == "zsh" else "bash"
            if not block.strip() or runner.command([parser, "-n", "-c", block], timeout=10).returncode:
                raise ValueError(f"Invalid shell example in {name}")
            examples += 1
            skills += name.startswith(".agents/skills/crossing-")
    if not skills:
        raise ValueError("No shell examples in Crossing skills")
    print(f"Checked {len(docs)} guides, {links} local links, {anchors} headings, "
          f"{examples} shell examples including {skills} in skills")
    return 0


def skill_shell():
    """Check all committed or explicitly staged Markdown without executing examples."""
    import workspace
    root = PROJECT.parent
    if (root/workspace.SEAL).is_file():
        files = set(runner.read(root/workspace.SEAL)["files"])
    else:
        files = set(filter(None, workspace.git("ls-files", "-z").decode().split("\0")))
    return guide_checks(root, files)


def inventory(names):
    items = {key: dict(provider=row["execution"], **row) for key, row in names.items()}
    for name in files():
        path = PROJECT.parent / provider_key(name)
        provider = "python"
        if name.endswith(".sh"):
            provider = "shell"
        elif re.search(r"^\s*(import bpy|from bpy import)", path.read_text(), re.M):
            provider = "blender"
        elif path.parent.name in ("inspection", "motion", "regions", "Blender"):
            provider = "atlas"
        items[name] = dict(provider=provider)
    items.update({name: dict(provider="control") for name in controls()})
    items["scenario-examples"] = dict(provider="examples")
    items["scorecard"] = dict(provider="diagnostic")
    items["compare"] = dict(provider="diagnostic")
    return items


def checkout_python_contract(items):
    """Bind the portable Python providers to the reviewed checkout case inventory."""
    root = PROJECT.parent
    path = workspace.input_path(root, CHECKOUT_INVENTORY)
    if not path.is_file():
        raise ValueError("Missing checkout Python case inventory")
    if os.path.lexists(root / workspace.SEAL):
        with workspace.lease(root, None, read_only=True) as seal:
            workspace_lifecycle.check_seal(root, seal)
            expected = seal["files"].get(CHECKOUT_INVENTORY)
            data = path.read_bytes()
            if hashlib.sha256(data).hexdigest() != expected:
                raise ValueError("Changed or undeclared sealed checkout Python case inventory")
    else:
        if list(tracked_files(CHECKOUT_INVENTORY)) != [CHECKOUT_INVENTORY]:
            raise ValueError("Undeclared checkout Python case inventory")
        data = path.read_bytes()
    catalogue = json.loads(data, object_pairs_hook=workspace.unique)
    if (not isinstance(catalogue, dict) or type(catalogue.get("schema")) is not int or catalogue["schema"] != 1
            or not isinstance(catalogue.get("inventory"), dict)):
        raise ValueError("Invalid checkout Python provider inventory")
    declared = catalogue.get("pythonCases")
    if not isinstance(declared, dict):
        raise ValueError("Missing or invalid checkout Python case inventory")
    live = {key: row["provider"] for key, row in items.items() if row["provider"] in ("python", "atlas")}
    saved = {key: row["provider"] for key, row in catalogue["inventory"].items()
             if isinstance(row, dict) and row.get("provider") in ("python", "atlas")}
    if live != saved:
        missing = sorted(live.keys() - saved.keys())
        extra = sorted(saved.keys() - live.keys())
        changed = sorted(key for key in live.keys() & saved.keys() if live[key] != saved[key])
        raise ValueError(f"Checkout Python providers differ. Missing: {missing}. Extra: {extra}. Changed: {changed}.")
    if declared.keys() != live.keys():
        missing = sorted(live.keys() - declared.keys())
        extra = sorted(declared.keys() - live.keys())
        raise ValueError(f"Checkout Python case inventories differ. Missing: {missing}. Extra: {extra}.")
    for key, ids in declared.items():
        if not valid_case_ids(ids):
            raise ValueError(f"Invalid checkout Python case IDs for {key}")
    scoped = catalogue.get("sealedSourcePython", [])
    if (type(scoped) is not list or any(type(key) is not str or live.get(key) != "python" for key in scoped)
            or len(set(scoped)) != len(scoped)):
        raise ValueError("Invalid scoped Python reader inventory")
    return declared, set(scoped)


def select(opts, capabilities, items):
    if opts.expect:
        prior = runner.read(opts.expect)["inventory"]
        lost = sorted(prior.keys() - items.keys())
        if lost:
            raise ValueError(f"Checks disappeared since the previous plan: {lost}")
    if opts.profile == "targeted":
        selected = []
        for requested in opts.selectors:
            if requested.startswith("cap:"):
                group = capabilities.get(requested[4:])
                if not group:
                    raise ValueError(f"No compiled provider for {requested}")
                selected.extend(group)
            else:
                selected.append(requested)
    else:
        if opts.selectors:
            raise ValueError("Only targeted accepts individual selectors")
        selected = []
        for key, row in items.items():
            kind = row["provider"]
            if kind in ("atlas", "blender"):
                if opts.profile == "full" or getattr(opts, kind):
                    selected.append(key)
                continue
            if opts.profile == "quick":
                if not (kind == "shell" or row.get("recording") == "ExplicitRecorder" or
                        kind == "python" and Path(key).parent == Path("Tools") or key == "catalogue"):
                    continue
            elif opts.profile == "integration" and kind in ("native", "diagnostic"):
                continue
            selected.append(key)
    if not selected or len(set(selected)) != len(selected):
        raise ValueError("Select at least one distinct check. Duplicate dispatch is not allowed.")
    for key in selected:
        if key not in items:
            raise ValueError(f"Missing requested provider {key}")
    return selected


def options(argv):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    scenario.purpose_options(parser)
    parser.add_argument("profile", choices=("quick", "targeted", "integration", "full"))
    parser.add_argument("selectors", nargs="*", help="Suite key, cap:TAG, module path or control name")
    parser.add_argument("--changed", action="append", metavar="PATH",
                        help="Repeat for each repository-relative change. Targeted selects, full verifies coverage.")
    parser.add_argument("--audit-selection", type=Path, metavar="RUN",
                        help="On full, compare a completed affected run in this same sealed workspace")
    parser.add_argument("--reuse", type=Path, metavar="RUN",
                        help="Targeted selectors only. Verify a prior sealed targeted run and rerun unresolved checks.")
    parser.add_argument("--plan", action="store_true", help="Print inventory and selected checks as JSON")
    parser.add_argument("--expect", type=Path, help="Reject checks missing from an earlier inventory")
    parser.add_argument("--out", type=Path, help="New private evidence directory")
    parser.add_argument("--jobs", type=submissions.jobs,
                        help="Limit simultaneous checks including suite cases (default: scheduler profile, 1: serial)")
    parser.add_argument("--atlas", action="store_true", help="Also run Atlas Python checks outside full")
    parser.add_argument("--blender", action="store_true", help="Also run background Blender controls outside full")
    parser.add_argument("--worker", type=Path, help="Existing trusted local Diagnostics worker")
    parser.add_argument("--pair", type=Path, nargs=2, help="Existing diagnostic cases for compare")
    parser.add_argument("--allow-native", choices=(0, 1), type=int, default=0)
    submissions.add_wait(parser, measurements=True)
    parser.add_argument("--timeout", type=float, default=3600, help="Wall seconds per command")
    opts = parser.parse_intermixed_args(argv)
    scenario.parse_purpose(opts)
    opts.measure_wait = opts.wait if opts.wait is not None else submissions.MEASURE_WAIT
    if opts.wait is None:
        opts.wait = submissions.DEFAULT_WAIT
    if not 0 < opts.timeout <= 86400:
        parser.error("Choose a positive timeout no greater than a day")
    if opts.reuse and (opts.profile != "targeted" or not opts.selectors or opts.changed or opts.audit_selection):
        parser.error("--reuse requires explicit targeted selectors. Integration and audits run fresh.")
    if opts.audit_selection and (opts.profile != "full" or opts.changed):
        parser.error("--audit-selection requires full and takes changes from the prior run")
    if opts.changed or opts.audit_selection:
        if opts.profile not in ("targeted", "full") or opts.selectors:
            parser.error("Use targeted or full without selectors for changed paths")
        if opts.atlas or opts.blender or opts.worker or opts.pair:
            parser.error("Affected checks require the default providers, worker and comparison inputs")
        if opts.audit_selection:
            opts.changed = runner.read(opts.audit_selection / "plan.json")["affected"]["changed"]
        if not isinstance(opts.changed, list) or not opts.changed:
            raise ValueError("Missing changed paths")
        affected.changed_paths(opts.changed)
    return opts


def independent(plan):
    """One interpreter and private fixture directory per module."""
    atlas = None
    for name in plan["selected"]:
        kind = plan["inventory"][name]["provider"]
        if kind in ("managed", "native", "diagnostic", "examples"):
            continue
        if kind in ("python", "atlas"):
            if kind == "atlas" and not atlas:
                import toolchain
                atlas = toolchain.resolve("atlas")["paths"]["python"]
            yield name, [atlas if kind == "atlas" else sys.executable, "-E", "-s", "-B",
                         Path(__file__).resolve(), "_unit", PROJECT.parent / provider_key(name)], (
                             "managed" if name in MANAGED_TESTS else "light")
        elif kind == "shell":
            yield name, ["bash", "-n", PROJECT / name], "light"
        elif kind == "control":
            yield name, controls()[name], "light"
        elif kind == "blender":
            yield name, [PROJECT / name], "blender"
        else:
            raise ValueError(f"Unknown provider {kind} for {name}")


def diagnostic_worker(out, expected=None):
    """Bind the apphost and its whole runtime to this preflight's managed stamp."""
    from compile import fingerprints

    root = out / "preflight/Release/diagnostics"
    binaries = root / "artifacts/bin"
    workers = list(binaries.glob("*/*/Diagnostics"))
    if len(workers) != 1:
        raise ValueError("No unique diagnostic worker after preflight")
    worker = workers[0]
    stamp = root / "managed.json"
    proof = scenario.projections.digest(stamp)
    report = runner.read(root / "result.json")
    if (report.get("result") != "pass" or report.get("target") != "diagnostics"
            or report.get("profile") != "Release" or report.get("evidence") != proof
            or expected is not None and proof != expected):
        raise ValueError("Changed diagnostic preflight evidence")
    build = runner.read(stamp)
    files = {p for p in binaries.rglob("*") if p.is_file() or p.is_symlink()}
    required = {worker.with_suffix(ext) for ext in ("", ".dll", ".runtimeconfig.json", ".deps.json")}
    if (worker.resolve() != worker or not required <= files
            or build["source"]["profile"]["TargetPath"] != str(worker.with_suffix(".dll"))
            or build["outputs"] != fingerprints(files) or scenario.projections.digest(stamp) != proof):
        raise ValueError("Changed diagnostic worker or runtime dependencies")
    return worker, proof


def scenario_workflow(out):
    """One fixed checkout-local operation. Neither a guide nor a caller picks the program."""
    if out is not None and out.resolve().is_relative_to(PROJECT.parent):
        raise ValueError("Choose private scenario evidence outside the checkout")
    fixture = PROJECT / affected.EXAMPLES
    launcher = PROJECT / "Tools/scenario.sh"
    for path in (fixture, launcher):
        if not path.is_file() or path.resolve() != path or not path.stat().st_size:
            raise ValueError(f"Missing or linked scenario input {path}")
    if not os.access(launcher, os.X_OK):
        raise ValueError("The scenario launcher must be executable")
    return fixture


def example_assertions(row):
    """Select the required Layout families from a verified scenario reference."""
    from feature_evidence import LAYOUT_CASES

    assertions = row.get("assertions", {})
    cases = tuple((metric["CaseId"], metric["Passed"]) for metric in row.get("caseMetrics", ()))
    if set(assertions) != set(LAYOUT_CASES) or cases != tuple((key, True) for key in LAYOUT_CASES):
        raise ValueError("Missing, failed or substituted Layout example comparison case")
    return tuple(assertions[key] for key in LAYOUT_CASES)


def verify_example_comparison(cases, history, point):
    """Bind both completed runs to the requested order and recorded position."""
    replay = ["replay", str(history), "--at", "89"]
    expected = [("layout", ["suite", "LAYOUT"]), ("at-89", replay)]
    inputs = scenario.case_inputs(replay)
    original = prior = None
    for name in ("batch", "again"):
        receipt = cases / name / "receipt.json"
        data = runner.read(receipt)
        stamp, rows = scenario.reference(receipt, data["target"])
        if [(row["key"], row["args"]) for row in rows] != expected:
            raise ValueError(f"Changed scenario example comparison in {name}")
        layout, position = rows
        assertions = example_assertions(layout)
        producer = example_producer(data)
        identity = (producer, data["workload"],
                    assertions, layout["recorded"], layout["simulation"], position.get("outcome"))
        if (data["purpose"] != "local" or data["builds"] != 0 or layout["status"] or position["status"]
                or layout["native"] or layout["inputs"] or position["native"]
                or position["pass_lines"] or position["recorded"]
                or data.get("prior") != prior or name == "again" and data["jobs"] != 1
                or original is not None and original != identity or position["inputs"] != inputs
                or position.get("outcome") != position["log"]
                or runner.read(receipt.parent / "at-89/output.log") != point):
            raise ValueError(f"Changed scenario example comparison in {name}")
        original = identity
        prior = dict(path=str(receipt), sha256=stamp, mode="compare")
    return producer


def verify_example_catalogue(cases):
    """The CLI, help and schema must all describe the same checkout."""
    def catalogue(name):
        rows = json.loads((cases / name).read_bytes(), object_pairs_hook=workspace.unique)
        return coverage_registry.selectors(rows)

    admitted = catalogue("admitted.json")
    listed = catalogue("selectors.json")
    plain = (cases / "selectors.txt").read_text().splitlines()
    help_text = (cases / "compiled-help.txt").read_text()
    if (admitted != listed or plain != list(listed[0]) or "BOARD_LIBRARY" not in listed[0]
            or "Tools/scenario.sh verify MATCH" not in help_text or "BOARD_LIBRARY" not in help_text):
        raise ValueError("Compiled help, scenario selectors and admitted schema disagree")


def admit_examples(cases, assembly):
    names, _ = admit_suites(assembly)
    help_text = runner.command(["dotnet", assembly, "scenario", "help"], timeout=30,
                               stdout=subprocess.PIPE)
    help_text.check_returncode()
    (cases / "compiled-help.txt").write_bytes(help_text.stdout)
    runner.save(cases / "admitted.json", list(names.values()))
    verify_example_catalogue(cases)


def verify_examples(cases, *, complete=False):
    """A replay with the wrong audience or a failed launch cannot satisfy the exercise."""
    verify_example_catalogue(cases)
    sampled = runner.read(cases / "sampled.json")
    window = runner.read(cases / "branches/west-window/output.log")
    point = runner.read(cases / "branches/at-89/output.log")
    outputs = window["outputs"]
    cursor = point["cursor"]
    history = cases / "game.rcm"
    if (sampled["outputs"] != outputs or (outputs["seat"], outputs["from"], outputs["tick"]) != (0, 87, 89)
            or sampled["start"] != window["start"] or sampled["applied"] != window["applied"]
            or window["start"] + outputs["inputs"] != window["applied"]
            or point["Tick"] != cursor["tick"] or point["Tick"] != 89 or point["Applied"] != cursor["applied"]
            or point["Applied"] != window["applied"] or cursor["sourceSha256"] != scenario.digest(history)
            or point["fingerprint"] != outputs["final"]
            or len(sampled["allocations"]["seeks"]) != 1):
        raise ValueError("Scenario replay changed the sampled view or recording cursor")
    producer = verify_example_comparison(cases, history, point)
    verify_example_wrong_tick(cases, history, point, producer, retry_all=complete)

    if complete:
        return verify_example_commands(cases, producer)


def verify_example_wrong_tick(cases, history, point, producer, *, retry_all):
    """Bind the fired assertion to the independently replayed state and both retry modes."""
    script = cases / "wrong.json"
    if runner.read(script) != {"version": 3, "tick": 89, "steps": [{"expect": {"view.Tick": 90}}]}:
        raise ValueError("Changed wrong-tick scenario")
    command = ["run", str(script), str(history)]
    inputs = scenario.case_inputs(command)
    try:
        observations = point["observations"]
        west, = (seat for seat in observations["seats"] if type(seat["seat"]) is int and seat["seat"] == 0)
        stock, rare, winner = west["Stock"], west["Rare"], observations["Winner"]
        paused, ready = observations["Paused"], point["Ready"]
        if (type(observations["Tick"]) is not int or observations["Tick"] != 89
                or any(type(value) is not int for value in (stock, rare, winner))
                or type(paused) is not bool or type(ready) is not bool):
            raise ValueError("Wrong replay context")
    except (KeyError, TypeError, ValueError) as error:
        raise ValueError("Missing or changed replay context for wrong-tick assertion") from error
    expected = dict(Schema=1, Failure=dict(Step=1, Tick=89, Seat=0, Stock=stock, Rare=rare,
                    Paused=paused, Ready=ready, Winner=winner,
                    Mismatches=[dict(Path="view.Tick", Operator="eq", Delta=None, Expected=90, Actual=89)]))
    expected_fingerprint = scenario.fingerprint(expected)
    origin = None
    attempts = [("failed", None), ("retry", "retry-first")]
    if retry_all:
        attempts.append(("retry-all", "retry-all"))
    for name, mode in attempts:
        receipt_name = f"{name}/receipt.json"
        receipt = workspace.input_path(cases, receipt_name)
        digest, rows = scenario.reference(receipt, producer["target"])
        data = example_json(cases, receipt_name, expected_sha256=digest)
        prior = None if mode is None else dict(origin, mode=mode)
        if (data.get("prior") != prior or len(rows) != 1 or rows[0]["key"] != "wrong-tick"
                or example_producer(data) != producer
                or rows[0]["args"] != command or rows[0]["status"] != 2
                or rows[0]["inputs"] != inputs
                or retry_all and (data["purpose"] != "local" or data["builds"] != 0)):
            raise ValueError(f"Expected the original wrong-tick case and its sealed retry in {name}")
        row = rows[0]
        log = (receipt.parent / "wrong-tick/output.log").read_bytes()
        marker = b"SCENARIO_ASSERTION_FAILURE "
        try:
            event, = (line[len(marker):] for line in log.splitlines() if line.startswith(marker))
            failure = json.loads(event, object_pairs_hook=workspace.unique)
        except (ValueError, RecursionError) as error:
            raise ValueError(f"Missing or invalid wrong-tick assertion result in {name}") from error
        if (hashlib.sha256(log).hexdigest() != row["log"] or row["pass_lines"] or row["recorded"]
                or scenario.fingerprint(failure) != expected_fingerprint):
            raise ValueError(f"Changed wrong-tick failure in {name}")
        if mode is None:
            origin = dict(path=str(receipt), sha256=digest)


def example_json(cases, name, *, expected_sha256=None):
    content = workspace.input_path(cases, name).read_bytes()
    if expected_sha256 is not None and hashlib.sha256(content).hexdigest() != expected_sha256:
        raise ValueError(f"Changed scenario example evidence: {name}")
    return json.loads(content, object_pairs_hook=workspace.unique)


def example_digest(cases, name):
    path = workspace.input_path(cases, name)
    workspace.require(path.stat().st_size > 0, f"Empty scenario example evidence: {name}")
    return workspace.sha(path)


EXAMPLE_REFUSALS = {
    "invalid-suite": "unknown-suite",
    "refuse-produced-watch": "menu-recording-mismatch",
    "refuse-produced-solo": "menu-recording-mismatch",
    "refuse-menu": "menu-recording-mismatch",
    "missing-position": "position-selection-mismatch",
    "refuse-issue-steps": "issue-opening-mismatch",
    "refuse-issue-command": "issue-command-history-mismatch",
}


def verify_example_refusal(cases, name):
    expected = EXAMPLE_REFUSALS[name]
    status = example_json(cases, name + "-status.json")
    prefix = scenario.REFUSAL_MARKER.encode()
    log = workspace.input_path(cases, name + ".log").read_bytes()
    try:
        row, = (line for line in log.splitlines() if line.startswith(prefix))
        if not row.startswith(prefix + b" ") or len(row) > 256:
            raise ValueError("Invalid refusal marker")
        refusal = json.loads(row[len(prefix) + 1:], object_pairs_hook=workspace.unique)
    except (ValueError, RecursionError) as error:
        raise ValueError(f"Missing or invalid scenario example refusal: {name}") from error
    workspace.require(status == {"status": 1} and type(status["status"]) is int
                      and refusal == {"schema": 1, "code": expected} and type(refusal["schema"]) is int,
                      f"Substituted scenario example refusal: {name}")


def example_producer(report):
    return {key: report[key] for key in ("source", "assembly", "target", "harness")}


def verify_example_batch(cases, name, expected, producer):
    receipt = f"{name}/receipt.json"
    path = workspace.input_path(cases, receipt)
    stamp, rows = scenario.reference(path, producer["target"])
    report = example_json(cases, receipt, expected_sha256=stamp)
    workspace.require(report["purpose"] == "local" and type(report["builds"]) is int and report["builds"] == 0
                      and report.get("prior") is None and example_producer(report) == producer
                      and [(row["key"], row["args"], row["status"]) for row in rows]
                      == [(key, args, 0) for key, args in expected.items()],
                      f"Changed scenario example batch: {name}")
    for row in rows:
        workspace.require(row["native"] is False and row["inputs"] == scenario.case_inputs(row["args"]),
                          f"Changed scenario example inputs or worker: {name}/{row['key']}")
    return {row["key"]: row for row in rows}


def verify_example_commands(cases, producer):
    """Independently read the ordinary command evidence from this examples invocation."""
    claims = {}
    _, errors, _ = scenario.case_log(workspace.input_path(cases, "suite.log"), claims=claims)
    workspace.require(set(claims) == {"WATCH_READBACK"}
                      and not any(line.startswith(scenario.FATAL_MARKERS) for line in errors),
                      "Missing or substituted Watch readback in this workflow")
    help_text = workspace.input_path(cases, "help.txt").read_text()
    workspace.require(sum("batch --out NEW_FOLDER" in line for line in help_text.splitlines()) == 1,
                      "Missing or substituted scenario example help")
    for name in EXAMPLE_REFUSALS:
        verify_example_refusal(cases, name)

    history = cases / "game.rcm"
    branch_args = {
        "history": ["verify", str(history)],
        "at-89": ["replay", str(history), "--at", "89"],
        "west-window": ["replay", str(history), "--work-from", "87", "--at", "89", "--seat", "0"],
    }
    children = {}
    for name, policy in (("control", "recorded"), ("fresh", "both")):
        branch_args[name] = ["fork", str(history), "--at", "89", "--ticks", "90", "--ai", policy]
        children[name] = ["verify", str(cases / "branches" / name / "history.rcm")]

    branch_rows = verify_example_batch(cases, "branches", branch_args, producer)
    child_rows = verify_example_batch(cases, "children", children, producer)
    forks = verify_example_forks(cases, branch_rows, child_rows)
    example_json(cases, "menu-replay.json", expected_sha256=branch_rows["history"]["log"])

    verify_example_roster_replays(cases, producer)
    recordings = verify_example_recordings(cases)
    verify_example_why(cases)
    verify_example_positions(cases)
    return forks | recordings


def verify_example_forks(cases, branches, children):
    source = cases / "game.rcm"
    histories = {}
    for name, policy in (("control", "recorded"), ("fresh", "both")):
        branch, reopened = branches[name], children[name]
        history = cases / "branches" / name / "history.rcm"
        result = example_json(cases, f"children/{name}/output.log", expected_sha256=reopened["log"])
        expected = ["fork", str(source), "--at", "89", "--ticks", "90", "--ai", policy]
        workspace.require(branch["args"] == expected and reopened["args"] == ["verify", str(history)]
                          and reopened["log"] == branch["log"]
                          and (result["StartTick"], result["EndTick"]) == (89, 179)
                          and result["Solo"] is False and result["Staged"] is False
                          and re.fullmatch("[0-9A-F]{64}", result["FinalFingerprint"]),
                          f"Scenario example fork changed its policy or recorded continuation: {name}")
        histories[f"fork-{policy}"] = dict(first=89, last=179, final=result["FinalFingerprint"],
                                           history=example_digest(cases, history.relative_to(cases).as_posix()))

    # Legal fresh and recorded branches can converge on identical final state.
    # Their independently reopened history must still witness distinct work.
    workspace.require(len({row["history"] for row in histories.values()}) == len(histories),
                      "Scenario example branches reused the same recorded history")
    return histories


def verify_example_roster_replays(cases, producer):
    expected = {
        "active": ["verify", str(cases / "active.rcm"), "--fresh-ai", "1"],
        "combined": ["verify", str(cases / "combined.rcm"), "--combined-roster", "258", "--shares", "129,129"],
        "movement": ["verify", str(cases / "movement.rcm"), "--movement-roster", "100"],
        "renewal": ["verify", str(cases / "renewal.rcm"), "--renewal-roster", "256", "--fresh-ai", "1"],
    }
    rows = verify_example_batch(cases, "roster-replays", expected, producer)
    for name, mode, population in (("active", "fresh-ai", 256), ("combined", "combined-roster", 256),
                                    ("movement", None, 100), ("renewal", "renewal-fresh-ai", 256)):
        reference = example_json(cases, f"{name}.rcm.json")
        result = example_json(cases, f"roster-replays/{name}/output.log", expected_sha256=rows[name]["log"])
        archive = example_digest(cases, f"{name}.rcm")
        recorded = example_json(cases, f"{name}.json")
        workspace.require(recorded["Staged"] is True
                          and reference["sourceSha256"] == result["sourceSha256"] == archive
                          and (reference["seats"], reference["active"]) == (2, population)
                          and (result["verification"] == mode
                               and result["referenceSha256"] == example_digest(cases, f"{name}.rcm.json") if mode else
                               result == reference and result["kind"] == "movement"),
                          f"Scenario example roster replay changed workload or companion: {name}")
        if name in {"active", "combined"}:
            workspace.require((result["opening"], result["seats"], result["active"]) == (258, 2, population)
                              and type(result["startTick"]) is int and type(result["endTick"]) is int
                              and result["endTick"] - result["startTick"] == 3,
                              f"Scenario example crossfire workload changed: {name}")
        if name == "renewal":
            opening = example_digest(PROJECT, "Tests/Fixtures/Scenarios/watch-renewal/original.rcm")
            workspace.require(reference["kind"] == "renewal"
                              and (reference["startTick"], reference["endTick"]) == (1, 161)
                              and recorded.get("openingSourceSha256") == opening == archive
                              and recorded.get("openingFingerprint") == reference["openingFingerprint"]
                              and isinstance(reference["openingFingerprint"], str)
                              and re.fullmatch("[0-9A-F]{64}", reference["openingFingerprint"]),
                              "Scenario example renewal opening or workload changed")


def verify_example_recordings(cases):
    capacity = example_json(cases, "capacity.json")
    rules = example_json(cases, "rules.json")
    settings = example_json(cases, "effective.json")
    values = {row["key"]: row["value"] for row in settings["fields"]}
    workspace.require([row["key"] for row in capacity["fields"]] == ["capacity"]
                      and [row for row in rules["fields"] if row["key"] == "capacity"] == capacity["fields"]
                      and rules["digest"] == capacity["digest"]
                      and f'capacity={capacity["fields"][0]["value"]}' in
                      workspace.input_path(cases, "control.txt").read_text().splitlines()
                      and example_json(cases, "device.json")["batch"] is False and settings["batch"] is True
                      and (values["qualityFloor"], values["previewMs"]) == (90, 1200),
                      "Scenario example rules export or local settings differ")
    for name, end, solo, staged in (("produced-watch", 300, False, False),
                                    ("produced-solo", 3, True, False), ("staged", 15, False, True)):
        result = example_json(cases, f"{name}.json")
        workspace.require((result["StartTick"], result["EndTick"]) == (0, end)
                          and result["Solo"] is solo and result["Staged"] is staged
                          and result == example_json(cases, f"verify-{name}.json")
                          and (staged or result["rules"] == rules["digest"]),
                          f"Scenario example recording changed its mode, rules or cursor: {name}")
        if not staged:
            workspace.require(workspace.input_path(cases, f"{name}.sha256").read_text()
                              == example_digest(cases, f"{name}.rcm"),
                              f"Scenario example verified recording bytes changed: {name}")
    prior = None
    cases_checked = {}
    for name, script, source, count, first, last in (
        ("first", "clock.json", "game.rcm", 3, 89, 91),
        ("check", "clock.json", "game.rcm", 3, 89, 91),
        ("repeat", "clock.json", "game.rcm", 3, 89, 91),
        ("edited", "admin.json", "solo.rcm", 6, 0, 2),
        ("rally", "rally.json", "solo.rcm", 5, 1, 1),
        ("staged-proof", "staged-subjects.json", "staged.rcm", 3, 15, 15),
    ):
        runs = tuple((cases / name / "regressions").glob("run-*"))
        workspace.require(len(runs) == 1, f"Missing or duplicate scenario example run: {name}")
        run = runs[0]
        baseline = example_json(run, "baseline.json")
        workspace.require((baseline["assertions"], baseline["first"], baseline["last"]) == (count, first, last)
                          and baseline["script"].lower() == example_digest(run, "original.json") == example_digest(cases, script)
                          and baseline["recording"].lower() == example_digest(run, "original.rcm") == example_digest(cases, source)
                          and baseline["history"].lower() == example_digest(run, "history.rcm"),
                          f"Scenario example run changed inputs or output: {name}")
        if name in {"first", "edited", "rally"}:
            workspace.require(re.fullmatch("[0-9A-F]{64}", baseline["final"]),
                              f"Missing scenario example final fingerprint: {name}")
            cases_checked[Path(script).stem] = {key: baseline[key] for key in ("first", "last", "final", "history")}
        if name == "rally":
            evidence = baseline["evidence"]
            workspace.require(evidence["Solo"] is True and evidence["Staged"] is False
                              and evidence["InputCount"] == 1,
                              "Rally replay requires one ordinary Solo command")
        if name == "first":
            prior = baseline
        if name in {"check", "repeat"}:
            # The printed replay command names this attempt's output bundle.
            workspace.require(example_json(run, "prior.json") == prior
                              and {key: value for key, value in baseline.items() if key != "replay"}
                              == {key: value for key, value in prior.items() if key != "replay"},
                              f"Scenario example run failed its original clock regression: {name}")
    return cases_checked


def verify_example_why(cases):
    opening = example_json(cases, "rally-opening.json")
    cursor = opening["cursor"]
    base, worker = (cursor["actors"][name] for name in ("base", "worker"))
    actor, x = base["id"], worker["x"]
    workspace.require(opening["original"]["Solo"] is True and opening["original"]["Staged"] is False
                      and cursor["sourceSha256"] == example_digest(cases, "solo.rcm")
                      and opening["Applied"] == cursor["applied"] == cursor["last"]
                      and (opening["Tick"], cursor["tick"], cursor["pov"], base["kind"], base["seat"],
                           worker["kind"], worker["seat"]) == (1, 1, 0, "Base", 0, "Worker", 0)
                      and type(actor) is int and actor > 0 and type(x) is int and x != 0,
                      "Wrong Solo Rally opening cursor or actors")
    expected = dict(actor=actor, field="RallyX", at=1, change="first")
    effect = dict(Tick=1, Before=0, After=x, Phase="Command",
                  PrecedingOrder=dict(Tick=1, Action="Rally"), ConfirmedCause="Rally")
    for name, seat, change in (("why-owner", 0, effect), ("why-other-seat", 1, None),
                               ("why-before-rally", 0, None)):
        result = example_json(cases, name + ".json")
        workspace.require(result == dict(expected, seat=seat, result=change)
                          and all(type(result[key]) is int for key in ("seat", "actor", "at"))
                          and (change is None or (
                              all(type(result["result"][key]) is int for key in ("Tick", "Before", "After"))
                              and type(result["result"]["PrecedingOrder"]["Tick"]) is int)),
                          f"Wrong RallyX replay observation: {name}")
    refusal = example_json(cases, "why-invalid-status.json")
    workspace.require(refusal == {"status": 2} and type(refusal["status"]) is int
                      and not workspace.input_path(cases, "why-invalid.json").read_bytes(),
                      "Invalid replay field did not refuse without an observation")


def verify_example_positions(cases):
    history = example_digest(cases, "game.rcm")
    stop = example_json(cases, "seat-stop.json")
    cursor = stop["cursor"]
    workspace.require((stop["Tick"], cursor["tick"], cursor["pov"], cursor["sourceSha256"]) == (89, 89, 0, history)
                      and stop["Applied"] == cursor["applied"] and stop["original"]["Staged"] is False
                      and stop["fingerprint"] == example_json(cases, "branches/at-89/output.log")["fingerprint"],
                      "Scenario example seat stop changed its history, readback or viewer")
    plan = example_json(cases, "watch-plan.json")
    sequence = example_json(cases, "sequence.json")
    expected_plan = [dict(key="checkout-stop", replay=str(cases / "game.rcm"), sequence=str(cases / "sequence.json"))]
    expected_shots = [dict(name="stop", action="seek", camera="home", cursor=stop)]
    workspace.require(plan["expected"] == ["checkout-stop"] and plan["cases"] == expected_plan
                      and sequence["expected"] == ["stop"] and sequence["shots"] == expected_shots,
                      "Scenario example Watch plan omitted or substituted the recorded seat stop")
    fixture = PROJECT / "Tests/Fixtures/PositionIssue"
    for name, key, source, seat, tick, batch in (
        ("verified-position", "checkout-stop", history, 0, 89, "position-proof"),
        ("extracted-position", "checkout-stop", history, 0, 89, None),
        ("position-issue", "issue", example_digest(fixture, "match.rcm"), 0, 3, "position-issue-import"),
    ):
        result = example_json(cases, f"{name}.json")
        row, = result["positions"]
        cursor = row["cursor"]
        index = "position-issue-import/index.json" if key == "issue" else "position.json"
        workspace.require((row["key"], cursor["sourceSha256"], cursor["pov"], cursor["tick"]) == (key, source, seat, tick),
                          f"Scenario example position changed its replay, seat or tick: {name}")
        workspace.require(result["indexSha256"] == example_digest(cases, index),
                          f"Scenario example position used a different index: {name}")
        if key == "issue":
            note = example_json(fixture, "issue.json")
            subject = cursor["actors"]["subject"]
            workspace.require(row["staged"] is False and row["original"]["Solo"] is True
                              and cursor["applied"] == note["applied"] == row["original"]["InputCount"]
                              and subject["id"] == note["inspected"] and subject["seat"] == seat
                              and row["authority"] == note["finalFingerprint"]
                              and result["stepsRun"] is False and result["flight"]["frames"] == 0,
                              "Scenario example issue import changed its synthetic capture or inspected subject")
        if batch:
            path = f"{batch}/batch/receipt.json"
            expected = dict(batch=str(cases / path), sha256=example_digest(cases, path))
            workspace.require(result["verifiedReplay"] == expected,
                              f"Scenario example position is missing its verified batch: {name}")
            _, rows = scenario.reference(cases / path, example_json(cases, path)["target"])
            outcomes = [(f"verify.{key}", "verify"), (key, "replay")]
            if key == "issue":
                outcomes.append((f"report.{key}", "run"))
            workspace.require([(row["key"], row["args"][0]) for row in rows] == outcomes
                              and all(row["status"] == 0 and source in row["inputs"].values() for row in rows),
                              f"Scenario example position did not verify its replay: {name}")
        else:
            replay = result["verifiedReplay"]
            full = replay["full"]["outputs"]
            workspace.require(full == replay["extracted"]["outputs"]
                              and (full["from"], full["tick"], full["seat"]) == (87, tick, seat),
                              "Scenario example extraction changed the replay interval")


def deferred(opts, out, checks, results, proof=None):
    """The examples reuse the build. Measurements and fixtures retain their ordering."""
    if "scenario-examples" in checks:
        command = ["/bin/bash", "-p", scenario_workflow(out)]
        if opts.jobs is not None:
            command[:0] = ["env", f"CROSSING_MAX_JOBS={submissions.limit(opts.jobs)}"]
        # The nested launchers acquire their own managed and native leases.
        yield "scenario-examples", command, None
    if "scorecard" in checks:
        worker = opts.worker or diagnostic_worker(out, proof)[0]
        command = [BENCH, "--scorecard", "--purpose", opts.purpose,
                   "--worker", worker.resolve(strict=True), "--out", out / "scorecard"]
        yield "scorecard", command, "measure"
    if "compare" in checks:
        if not opts.pair and results["scorecard"]["status"]:
            raise ValueError("Scorecard failed. Its comparison was not run.")
        pair = opts.pair or [out / "scorecard" / name for name in ("none", "none-repeat")]
        yield "compare", [sys.executable, "-B", PROJECT / "Diagnostics/compare.py",
                          *(p.resolve(strict=True) for p in pair)], "light"


@dataclass
class Check:
    name: str
    argv: list
    resource: str | None
    log: Path
    project: Path
    timeout: float
    wait: float
    diagnostic_proof: str | None = None
    provider_sha256: str | None = None
    provider_cases: list | None = None
    scoped_python: bool = False
    purpose: str = "local"

    @property
    def writes_project(self):
        return self.name in PROJECT_TESTS


def admission(check, work):
    if check.resource == "measure":
        return isolation.slot("measure", check.wait)
    if not check.resource:
        # These launchers take their own leases by phase.
        return nullcontext()
    project = check.project.parent if check.writes_project else work
    return isolation.slot(check.resource, check.wait, project=project)


@dataclass
class Suites:
    keys: list
    folder: Path
    argv: list
    assembly: str
    build: str
    require_schema: bool


@dataclass(frozen=True)
class ProviderCompletion:
    status: int
    rows: list


def admit_suites(assembly):
    result = runner.command(["dotnet", assembly, "--admit-schema"], timeout=30,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    if result.returncode:
        reason = result.stderr.decode(errors="replace").strip() or f"exit {result.returncode}"
        raise ValueError(f"Match schema prerequisite failed. {reason}")
    proof = json.loads(result.stdout)
    if not isinstance(proof, dict) or type(proof.get("entries")) is not int or proof["entries"] <= 0:
        raise ValueError("Missing match schema prerequisite evidence")
    catalogue = coverage_registry.selectors(proof["suites"])
    print(f"Prerequisite match schema {proof['entries']} entries", flush=True)
    return catalogue


def suite_results(folder, rows):
    return [(r["key"], r["status"], folder / r["key"] / "output.log",
             r.get("timing", {}), r.get("error")) for r in rows]


def build_id(build):
    return scenario.fingerprint([build["source"], build["outputs"]])


def execute(check, *, schedule=None, settled=None):
    """Workers own their command environment. Only the parent publishes results."""
    if isinstance(check, Suites):
        if settled is None:
            settled = {"rows": [], "families": {}}

        def accepted(rows, families):
            settled.update(rows=deepcopy(rows), families=deepcopy(families))

        code = scenario.batch(check.argv, schedule=schedule,
                              registry=admit_suites if check.require_schema else discovery.suites, accepted=accepted)
        seal = check.folder / "receipt.sha256"
        if seal.is_symlink() or not seal.is_file():
            raise ValueError("Missing suite receipt seal")
        receipt = runner.read(check.folder / "receipt.json", expected_sha256=seal.read_text().strip())
        rows = receipt["results"]
        frozen = check.folder / "build.json"
        if (receipt["builds"] != 0 or receipt["build"] != scenario.digest(frozen)
                or build_id(runner.read(frozen)) != check.build):
            raise ValueError("Changed shared build inputs, configuration or outputs")
        if (receipt["complete"] is not True or receipt["assembly"] != check.assembly
                or rows != settled["rows"] or receipt.get("families", {}) != settled["families"]
                or [r["key"] for r in rows] != check.keys
                or [r["args"] for r in rows] != [["suite", k] for k in check.keys]
                or receipt["failures"] != sum(bool(r["status"]) for r in rows)
                or bool(code) != bool(receipt["failures"])):
            raise ValueError("Incomplete or inconsistent suite receipt")
        return suite_results(check.folder, rows)
    work = check.log.with_suffix("")
    work.mkdir(mode=0o700)
    with check.log.open("xb") as stream, ExitStack() as stack:
        argv = check.argv
        if check.scoped_python:
            # -B only disables writes. Use an empty, private cache location
            # from interpreter startup, before imports of checkout modules.
            cache = stack.enter_context(tempfile.TemporaryDirectory(prefix=".pycache-", dir=work))
            argv = [argv[0], "-X", f"pycache_prefix={cache}", *argv[1:]]
        if check.resource == "blender":
            from KitTransfer.Blender import background
            argv = stack.enter_context(background.command(*argv, work / "output"))
        # Refuse a known blocked timing before it drains functional work.
        # A clear snapshot never replaces the in-slot start and exit checks.
        if check.resource == "measure":
            try:
                busy = isolation.measurement_sessions()
            except (OSError, subprocess.SubprocessError) as exc:
                reason = f"{check.name} not run: session check unavailable before admission ({exc})"
            else:
                reason = f"{check.name} not run: blocked before admission by {', '.join(busy)}" if busy else None
            if reason:
                stream.write(f"ERROR: {reason}\n".encode())
                return [(check.name, 1, check.log, {}, reason)]
        receipt = None
        report = None
        error = None
        try:
            with admission(check, work) as receipt:
                if check.diagnostic_proof is not None:
                    # A measurement can queue for minutes after the first recheck.
                    diagnostic_worker(check.log.parent, check.diagnostic_proof)
                if receipt and check.resource != "measure":
                    receipt["scenario"] = scenario.fingerprint(["check", check.name])
                if check.resource == "blender":
                    argv = background.scheduled(argv)
                env = dict(os.environ, TMPDIR=str(work), TMP=str(work), TEMP=str(work))
                env.pop(PROVIDER_SHA256, None)
                env.pop(PROVIDER_CASES, None)
                env.pop(PROVIDER_SEALED_SOURCE, None)
                if check.provider_sha256 is not None:
                    env[PROVIDER_SHA256] = check.provider_sha256
                    if check.provider_cases is not None:
                        env[PROVIDER_CASES] = json.dumps(check.provider_cases, separators=(",", ":"))
                    if check.scoped_python:
                        env[PROVIDER_SEALED_SOURCE] = cache
                process = runner.command(argv, cwd=check.project, timeout=check.timeout, stdout=stream,
                                         stderr=subprocess.STDOUT, env=env)
                code = process.returncode
                if check.provider_sha256 is not None:
                    report = unit_report(check.log, check.name, check.provider_sha256, None, scoped=check.scoped_python)
                    if report is not None and check.provider_cases is not None and report["declared"] != check.provider_cases:
                        missing = sorted(set(check.provider_cases) - set(report["declared"]))
                        extra = sorted(set(report["declared"]) - set(check.provider_cases))
                        stream.write(f"ERROR: Checkout Python cases differ for {check.name}. "
                                     f"Missing: {missing}. Extra: {extra}.\n".encode())
                        code = 1
                    if not code and (report is None or sorted(report["executed"]) != report["declared"]
                                     or any(row["status"] != "passed" for row in report["results"])
                                     or not unit_completed(check.log, check.provider_sha256)):
                        stream.write(b"ERROR: Python provider did not report completed assertions.\n")
                        code = 1
                if check.name == "scenario-examples" and not code:
                    verify_examples(work / "examples", complete=True)
                if receipt is not None:
                    receipt["result"] = code
        except isolation.SlotWaitExpired as exc:
            info = (None if receipt is not None or check.purpose != "local" or check.resource is None
                    else isolation.queued_wait_expired(exc, resource=check.resource))
            if info is None:
                raise
            # Unstarted slot expiry is a blocked failure (status 1), never a runtime wall timeout (124).
            error = f"ERROR: {exc}"
            stream.write(f"{error}\n".encode())
            receipt = dict(queue_s=info["elapsed_s"], run_s=0, slotWaitExpired=info)
            code = 1
        except subprocess.TimeoutExpired:
            stream.write(b"\nCheck exceeded its wall limit.\n")
            code = 124
    timing = dict(receipt or {})
    if report is not None:
        timing["python"] = report
    return [(check.name, code, check.log, timing, error)]


def first_error(log):
    with log.open(errors="replace") as lines:
        for line in lines:
            if (re.match(r"^(?:.+:\d+: .+ ==> |FAIL:|ERROR:|[\w.]+(?:Exception|Error):|Expected |Check exceeded)", line)
                    or COMPILER_ERROR.match(line)):
                return line.strip()[:320]


def _wall(intervals):
    """Union on one monotonic clock. Adjacent and nested ranges count once."""
    total = 0.0
    end = -math.inf
    for left, right in sorted(intervals):
        total += max(0.0, right - max(end, left))
        end = max(end, right)
    return total


def lease_totals(rows):
    """Sum work and estimate coverage of same-host scheduler receipts separately.

    The scheduler gives a duration rather than a queue start. Place that
    interval immediately before the command. A refused or incomplete receipt
    can still supply durations, but cannot establish missing wall coverage.
    """
    def valid(value):
        return type(value) in (int, float) and math.isfinite(value) and value >= 0

    queue, run = [], []
    jobs = unplaced = 0
    queued = ran = 0.0
    for row in rows:
        jobs += 1
        wait, work = row.get("queue_s"), row.get("run_s")
        start, end = row.get("started_s"), row.get("ended_s")
        if valid(wait):
            queued += wait
        if valid(work):
            ran += work
        placed_queue = valid(wait) and valid(start)
        placed_run = (valid(work) and valid(start) and valid(end) and end >= start
                      and abs(end - start - work) <= .001)
        if placed_queue:
            queue.append((start - wait, start))
        if placed_run:
            run.append((start, end))
        if not (placed_queue and placed_run):
            unplaced += 1
    waiting, running, occupied = _wall(queue), _wall(run), _wall(queue + run)
    return dict(jobs=jobs, unplaced=unplaced, queue_s=round(queued, 4), run_s=round(ran, 4),
                queue_wall_s=round(waiting, 4), run_wall_s=round(running, 4),
                overlap_s=round(max(0.0, waiting + running - occupied), 4), occupied_s=round(occupied, 4))


def nested_leases(path):
    """Only self-scheduled providers own child leases outside the selector clock."""
    with path.open(errors="replace") as log:
        for line in log:
            if line.startswith("MERIDIAN_JOB "):
                try:
                    row = json.loads(line.removeprefix("MERIDIAN_JOB "))
                except ValueError:
                    row = None
                yield row if isinstance(row, dict) else {}


def observed_work(phases, results, prepare, dispatched, ended):
    """The main-entry to dispatch-end interval contains publication handoffs.

    Keep selector sums comparable. Include inventory and frozen-runtime
    admission once, even when admission blocks all later work. Neither
    historical reuse nor elapsed time outside known leases is a fresh job.
    """
    start = phases["started_s"]
    elapsed = ended - start
    jobs, missing = [], []
    for stage in ("inventory", "admission"):
        rows = phases[stage]
        if rows is not None:
            jobs.extend(row for row in rows if row)
            if len(rows) != 1 or not rows[0]:
                missing.append(stage)
    for key, row in results.items():
        if "origin" in row:
            continue
        if "nested" in row:
            jobs.extend(row["nested"])
            if not row["nested"]:
                missing.append(key)
        elif "queue_s" in row or "run_s" in row:
            jobs.append(row)
        else:
            missing.append(key)
    totals = lease_totals(jobs)
    return dict(**phases, ended_s=ended, elapsed_s=round(elapsed, 4),
                handoff_s=round(dispatched - start - prepare, 4) if prepare is not None else None,
                outside_leases_s=round(max(0, elapsed - totals["occupied_s"]), 4),
                leases=totals, unobserved=missing)


def summarize(out, plan, order, results, started, blocker=None, *, phases=None):
    """Totals count admitted work, never concurrent wall time or guessed nested waits."""
    failed = {}
    timed = []
    for key in order:
        if key not in results:
            continue
        row = results[key]
        if row["status"]:
            failed.setdefault(row["cause"], []).append(key)
        if "queue_s" in row and "run_s" in row:
            timed.append(row)
    missing = [k for k in order if k not in results]
    ended = time.monotonic()
    report = dict(complete=blocker is None and not missing, blocker=blocker, missing=missing,
                  passed=sum(r["status"] == 0 for r in results.values()), requested=len(order),
                  failed=sum(map(len, failed.values())), causes=failed, review="pending",
                  queue_s=round(sum(r["queue_s"] for r in timed), 4),
                  run_s=round(sum(r["run_s"] for r in timed), 4), timed=len(timed),
                  dispatch_s=round(ended - started, 4),
                  executed=sum("origin" not in r for r in results.values()),
                  reused=sum(r.get("decision") == "reused" for r in results.values()),
                  reprocessed=sum(r.get("decision") == "reprocessed" for r in results.values()),
                  prepare_s=plan.get("prepare_s"), builds=plan.get("builds"), assembly=plan.get("assembly"),
                  plan=scenario.digest(out / "plan.json"),
                  firstFailure=next((k for k in order if k in results and results[k]["status"]), None),
                  results=scenario.digest(out / "results.json") if (out / "results.json").is_file() else None)
    if phases is not None:
        report["timing"] = observed_work(phases, results, report["prepare_s"], started, ended)
    if (out / "suites/receipt.json").is_file():
        report["suiteReceipt"] = scenario.digest(out / "suites/receipt.json")
    if "affected" in plan:
        change = plan["affected"]
        projected = set(change["checks"])
        if "scorecard" in projected:
            projected.add("diagnostic-build")
        report["followup"] = change["followup"]
        report["unclassified"] = change.get("unclassified", [])
        held = projected - set(plan["selected"])
        report["heldOfficial"] = [key for key in change.get("official", []) if key in held]
        report["heldNative"] = [key for key in change["checks"] if key in held and
                                key not in report["heldOfficial"] and plan["inventory"][key]["provider"] == "native"]
        if plan["profile"] == "full":
            baseline = plan.get("baseline", {}).get("statuses", {})
            report["missedFailures"] = [k for k in order if k in results and k not in projected
                                        and results[k]["status"]]
            report["differentStatuses"] = [k for k in baseline if k in results
                                           and baseline[k] != results[k]["status"]]
    atomic(out / "summary.json", report)
    print("Check summary", out / "summary.json", flush=True)
    return int(bool(failed or missing or blocker or report.get("differentStatuses")))


def blocker(exc):
    # Child stacks travel as notes. Multiline tool output belongs in the log too.
    first = str(exc)[:320].splitlines()
    return f"{type(exc).__name__} {first[0] if first else ''}"[:320].rstrip()


def dispatch(opts, plan):
    selected = plan["selected"]
    if "scenario-examples" in selected:
        plan["scenarioWorkflow"] = scenario.digest(scenario_workflow(opts.out))
    keys = [key for key in selected if plan["inventory"][key]["provider"] in ("managed", "native")]
    if any(plan["inventory"][key]["provider"] == "native" for key in keys) and not opts.allow_native:
        raise ValueError("Native suites require a trusted helper. Supply --allow-native 1.")
    if "compare" in selected and "scorecard" not in selected and not opts.pair:
        raise ValueError("Select scorecard or supply --pair LEFT RIGHT for compare")
    if opts.out:
        out = opts.out.resolve()
        out.mkdir(parents=True, mode=0o700)
    else:
        out = Path(tempfile.mkdtemp(prefix="Crossing-checks-")).resolve()
    atomic(out / "plan.json", plan)
    print(f"Check evidence {out}", flush=True)
    order = selected.copy()
    if "scorecard" in selected and opts.worker is None:
        order.insert(order.index("scorecard"), "diagnostic-build")
    started = time.monotonic()
    phases = dict(started_s=getattr(opts, "entered", started),
                  inventory=getattr(opts, "inventory_leases", None), admission=None)
    results = dict(plan.get("reuse", {}).get("matches", {}))
    try:
        for key, row in results.items():
            print(row["decision"].upper(), key, row["evidence"], flush=True)
        if results:
            atomic(out / "results.json", {k: results[k] for k in order if k in results})
        pending = [k for k in selected if k not in results]
        if pending:
            suites = [k for k in keys if k in pending]
            with scenario.preparation_receipts() as receipts:
                if suites:
                    phases["admission"] = receipts
                execute_plan(opts, dict(plan, selected=pending), out, order, suites, results)
        if "scenarioWorkflow" in plan and scenario.digest(scenario_workflow(out)) != plan["scenarioWorkflow"]:
            raise ValueError("Scenario workflow changed during checks")
        if opts.reuse and affected.reuse(opts.reuse, plan) != plan["reuse"]:
            raise ValueError("Reuse evidence changed during checks")
        if plan.get("scopedPython"):
            observed = dict(opts.python_source)
            for key in plan["scopedPython"]:
                row = results.get(key)
                if row is None or row["status"]:
                    continue
                if not (inputs := row.get("python", {}).get("inputs")):
                    raise ValueError(f"Missing scoped Python evidence for {key}")
                for path, stamp in inputs.items():
                    if observed.setdefault(path, stamp) != stamp:
                        raise ValueError(f"Inconsistent scoped Python input {path}")
            affected.verified_python_source(observed, identity=plan["workspace"])
        if plan.get("sourceScope") == "managed":
            observed, admission, approval = opts.managed_source
            identity, _, current = affected.verified_managed_source(observed, admission, recheck=True)
            if (identity, current) != (plan["workspace"], approval):
                raise ValueError("Changed managed workspace or approval during checks")
        elif plan.get("sourceScope") != "python" and plan.get("workspace") and affected.workspace_id() != plan["workspace"]:
            raise ValueError("Changed workspace during affected checks")
        if opts.audit_selection and affected.reference(opts.audit_selection, plan) != plan["baseline"]:
            raise ValueError("Affected run changed during full checks")
    except BaseException as exc:
        # The submitter attaches the worker traceback as an exception note.
        # Keep both stacks private while the CLI reports the short cause.
        try:
            with (out / "dispatch.log").open("x", encoding="utf-8", errors="backslashreplace") as stream:
                traceback.print_exception(exc, file=stream)
        except OSError:
            pass  # A failed log write must not replace the original failure.
        summarize(out, plan, order, results, started, blocker(exc), phases=phases)
        raise
    return summarize(out, plan, order, results, started, phases=phases)


def submit_job(item):
    if not isinstance(item, Check):
        return scenario.submit(item)
    rows = execute(item)
    return ProviderCompletion(rows[0][1], rows)


def provider_rows(result, resource=None):
    if (not isinstance(result, ProviderCompletion) or type(result.status) is not int
            or len(result.rows) != 1 or type(result.rows[0][1]) is not int or result.rows[0][1] != result.status):
        raise ValueError("Missing or substituted provider exit status")
    timing = result.rows[0][3]
    if isinstance(timing, dict) and "slotWaitExpired" in timing:
        expired = timing["slotWaitExpired"]
        if (resource is None or result.status != 1
                or type(timing.get("run_s")) not in (int, float) or timing["run_s"] != 0
                or type(timing.get("queue_s")) not in (int, float) or not math.isfinite(timing["queue_s"])
                or "python" in timing
                or not isolation.valid_wait_expired(expired, resource=resource)
                or timing["queue_s"] != expired["elapsed_s"]):
            raise ValueError("Invalid or passing provider slot wait expiry")
    return result.rows


def mixed(requested, providers, cases, limit, *, official=False):
    """Share a submission budget across providers and admitted suite resources."""
    if not providers and not cases:
        return
    resources = {job.resource or "managed" for job in providers}
    if cases:
        resources.update(item[-1]["resource"] if isinstance(item, tuple) and len(item) == 8 else "native"
                         for _, item in cases)
    width = submissions.width(requested, *resources)
    # The scale resolver reserves the whole project. The preflight compiler
    # takes a descendant lease. Avoid queuing them against each other.
    shared = any(job.writes_project for job in providers) and any(job.name == "diagnostic-build" for job in providers)
    if not cases and not shared and not official:
        for index, result in submissions.completed(submit_job, providers, min(len(providers), width)):
            if type(index) is not int or not 0 <= index < len(providers):
                raise ValueError("Unexpected provider index")
            yield providers[index], provider_rows(result, providers[index].resource)
        return
    pending, ready = deque(cases), deque(providers)
    submitted = []
    active = 0
    writing = False
    stopped = False

    def pull():
        nonlocal active, writing
        if stopped:
            return
        # Reserve a lane for independent work when both groups have jobs.
        if pending and active < min(limit, max(1, width - bool(ready))):
            index, item = pending.popleft()
            submitted.append(index)
            active += 1
            return item
        if ready and not (writing and ready[0].name == "diagnostic-build"):
            job = ready.popleft()
            if job.writes_project:
                writing = True
            submitted.append(job)
            return job

    for position, result in submissions.completed(submit_job, pull, width):
        if type(position) is not int or not 0 <= position < len(submitted):
            raise ValueError("Unexpected submission index")
        key = submitted[position]
        if isinstance(key, int):
            active -= 1
            stopped = scenario.stop_submissions(result, official=official) or stopped
        else:
            rows = provider_rows(result, key.resource)
            if key.writes_project:
                writing = False
            if official:
                stopped = scenario.stop_submissions(result.status, official=True) or stopped
            result = rows
        yield key, result


def execute_plan(opts, plan, out, order, keys, results):
    selected = plan["selected"]
    settled = {"rows": [], "families": {}}

    def record(expected, rows, *, provider_log=None):
        if [row[0] for row in rows] != expected:
            raise ValueError(f"Missing or substituted results for {expected}")
        accepted = {row["key"]: row for row in settled["rows"]} if provider_log is None else {}
        changed = []
        for key, code, evidence, timing, error in rows:
            if key not in order or key in results:
                raise ValueError(f"Unexpected or duplicate execution {key}")
            if provider_log is not None and evidence != provider_log:
                raise ValueError(f"Unexpected evidence path for {key}")
            log = scenario.digest(evidence) if not evidence.is_symlink() and evidence.is_file() else None
            if provider_log is None and (log, code, error) != (accepted[key]["log"], accepted[key]["status"],
                                                               accepted[key].get("error")):
                changed.append(key)
                continue
            if type(code) is not int or log is None:
                raise ValueError(f"Invalid status or missing evidence for {key}")
            row = dict(status=code, evidence=str(evidence), log=log)
            row.update({k: timing[k] for k in ("queue_s", "run_s", "started_s", "ended_s", "nested", "python") if k in timing})
            if provider_log is not None and "slotWaitExpired" in timing:
                row["slotWaitExpired"] = timing["slotWaitExpired"]
            elif provider_log is None and "slotWaitExpired" in accepted[key]:
                row["slotWaitExpired"] = accepted[key]["slotWaitExpired"]
            if key in ("diagnostic-build", "scenario-examples"):
                row["nested"] = list(nested_leases(evidence))
            if code:
                row["cause"] = error or first_error(evidence) or f"{key} exited with status {code}"
            results[key] = row
            print("PASS" if code == 0 else "FAIL", key, evidence, flush=True)
        atomic(out / "results.json", {k: results[k] for k in order if k in results})
        if changed:
            raise ValueError(f"Changed suite evidence for {', '.join(changed)}")

    diagnostic_proof = None

    def task(index, spec):
        name, argv, resource = spec
        wait = opts.measure_wait if resource == "measure" else opts.wait
        provider = plan["inventory"].get(name, {}).get("provider")
        source = None
        if provider in ("python", "atlas"):
            source = workspace.sha(workspace.input_path(PROJECT.parent, provider_key(name)))
        return Check(name, argv, resource, out / f"check-{index:03d}.log", PROJECT, opts.timeout, wait,
                     diagnostic_proof if name == "scorecard" else None, provider_sha256=source,
                     provider_cases=plan.get("pythonCases", {}).get(name),
                     scoped_python=name in plan.get("scopedPython", ()), purpose=opts.purpose)

    providers = [task(i, spec) for i, spec in enumerate(independent(plan), 1)]
    deferred_index = len(providers) + 1
    prepare_worker = "scorecard" in selected and opts.worker is None
    if prepare_worker:
        if not (TOOLS / "compile.py").is_file():
            raise ValueError("Supply --worker or install the diagnostic preflight provider")
        # Keep evidence paths stable even though the compiler now runs early.
        build_index = deferred_index + int("scenario-examples" in selected)
        providers.append(task(build_index, ("diagnostic-build",
            [TOOLS / "check.sh", "preflight", "--target", "diagnostics", "--output", out / "preflight",
             "--wait", str(opts.wait)], None)))
    folder = out / "suites"

    def schedule(items, limit, *, checkpoint=None):
        nonlocal diagnostic_proof
        # The batch has verified and frozen its runtime before any project
        # writer starts. Return original submission positions to its verifier.
        cases = list(enumerate(items))
        for early in (True, False):
            jobs = [job for job in providers if (job.name in ADMISSION) == early]
            group = [(i, item) for i, (key, item) in cases if (key in ADMISSION) == early]
            official = opts.purpose == "official"
            for index, row in scenario.run_families(group, lambda ready: mixed(opts.jobs, jobs, ready, limit,
                                                                              official=official),
                                                     checkpoint=checkpoint):
                if isinstance(index, Check):
                    record([index.name], row, provider_log=index.log)
                else:
                    yield index, row
            if early:
                # The batch validates each yielded row before we resume here.
                # Keep partial evidence but never seal an incomplete workload.
                checked = results | {row["key"]: row for row in settled["rows"]}
                missing = [k for k in order if k in ADMISSION and k not in checked]
                failures = [k for k in order if k in checked and checked[k]["status"]]
                if missing or (failures and set(order) - checked.keys()):
                    raise ValueError(f"Admission failed: {', '.join(missing + failures)}. Remaining checks were not run.")
                if prepare_worker:
                    _, diagnostic_proof = diagnostic_worker(out)

    if keys:
        width = submissions.width(opts.jobs, "native", "managed") if opts.purpose == "official" else submissions.width(opts.jobs, "native")
        argv = ["--no-build", "--out", str(folder), "--allow-native", str(opts.allow_native),
                "--timeout", str(opts.timeout), "--wait", str(opts.wait), "--jobs", str(width),
                "--purpose", opts.purpose, *keys]
        # order includes verified reused results. An explicit schema suite
        # already owns admission and its own evidence, even on a mixed retry.
        require_schema = "ROSTER_SCHEMA" not in order and any(
            plan["inventory"][key]["provider"] == "managed" for key in keys)
        batch = Suites(keys, folder, argv, plan["assembly"], plan["build"], require_schema)
        try:
            rows = execute(batch, schedule=schedule, settled=settled)
        except BaseException as error:
            # Recheck accepted outcomes after the interruption. Keep valid
            # siblings even when another case's history or shard has changed.
            verified = {}
            for row in settled["rows"]:
                key = row["key"]
                try:
                    scenario.verify_settled_case(folder / key, settled["families"].get(key), row)
                except (OSError, ValueError) as evidence:
                    error.add_note(f"Changed suite evidence for {key}: {evidence}")
                else:
                    verified[key] = row
            completed = []
            for row in verified.values():
                opening = row.get("openings")
                if opening and opening["owner"] not in verified:
                    error.add_note(f"Changed opening prerequisite for {row['key']}: {opening['owner']}")
                else:
                    completed.append(row)
            if completed:
                try:
                    record([row["key"] for row in completed], suite_results(folder, completed))
                except Exception as publication:
                    error.add_note(f"Could not publish partial suite results: {publication}")
            raise
        record(keys, rows)
    else:
        for _ in schedule([], 0):
            raise ValueError("Unexpected suite result")
    if opts.purpose == "official" and any(r["status"] for r in results.values()) and set(order) - results.keys():
        raise ValueError("Official checks failed. Remaining checks were not run.")
    for i, spec in enumerate(deferred(opts, out, selected, results, diagnostic_proof), deferred_index):
        job = task(i + int(prepare_worker and spec[0] != "scenario-examples"), spec)
        record([job.name], provider_rows(submit_job(job), job.resource), provider_log=job.log)
    if set(results) != set(order):
        raise ValueError("Mandatory checks were not dispatched")


def retained_inventory(opts, source, prior, local, build, assembly):
    """Only skip catalogue discovery after the SDK validates this exact build."""
    previous, _, rows, _ = prior
    suites = [k for k in opts.selectors if k not in local]
    if (source[0] != previous["workspace"] or not suites or previous["timeout"] != opts.timeout
            or build["builds"] or build_id(build) != previous["build"] or assembly != previous["assembly"]
            or any(key not in rows or rows[key]["status"] or
                   previous["dependencies"].get(key, {}).get("kind") != "suite" for key in suites)):
        return None
    try:
        dependencies = affected.dependencies(dict(previous, selected=suites), source[1], build)
        if any(dependencies.get(key) != previous["dependencies"][key] for key in suites):
            return None
    except (KeyError, OSError, ValueError):
        return None
    scenario.projections.check(PROJECT, cache=False)
    return previous


def require_scope(purpose, keys, profile=None):
    scenario.require_scope(purpose, keys, profile)
    if "scorecard" in keys:
        import scorecard
        scenario.require_duration(purpose, scorecard.requested_ticks())


def _read_json(root, path, expected_sha=None):
    file = workspace.input_path(root, Path(os.path.abspath(path)).relative_to(root).as_posix())
    scenario.require_case_file(file, nonempty=False)
    digest = workspace.sha(file)
    if expected_sha is not None and digest != expected_sha:
        raise ValueError(f"Digest mismatch for {file.name}")
    data = json.loads(file.read_bytes(), object_pairs_hook=workspace.unique)
    if not isinstance(data, dict):
        raise ValueError(f"Expected JSON object in {file.name}")
    return data, digest


def _log_markers(root, path, expected_sha=None, *, suite_owner=None, case_key=None):
    log = workspace.input_path(root, Path(os.path.abspath(path)).relative_to(root).as_posix())
    if not (log.exists() or log.is_symlink()):
        raise FileNotFoundError(f"Missing evidence file: {log.name}")
    scenario.require_case_log(log)
    digest = workspace.sha(log)
    if expected_sha is not None and digest != expected_sha:
        raise ValueError(f"Log digest mismatch for {log.name}")
    primary, assertion, refusal, compiler, fatal = [], [], [], [], False
    for raw in log.read_bytes().splitlines():
        line = raw.decode("utf-8", errors="replace").rstrip("\r\n")
        if line.startswith(scenario.PRIMARY_FAILURE):
            parsed = scenario.primary_failure(line, suite_owner, case_key) if suite_owner and case_key else None
            if parsed is None:
                raise ValueError("Malformed SCENARIO_PRIMARY_FAILURE marker")
            primary.append(parsed)
        elif line.startswith(ASSERTION_FAILURE_MARKER):
            payload = json.loads(line[len(ASSERTION_FAILURE_MARKER):], object_pairs_hook=workspace.unique)
            fail = payload.get("Failure") if isinstance(payload, dict) else None
            if (not isinstance(payload, dict) or payload.get("Schema") != 1 or type(payload["Schema"]) is not int
                    or not isinstance(fail, dict) or not isinstance(fail.get("Mismatches"), list) or not fail["Mismatches"]):
                raise ValueError("Invalid SCENARIO_ASSERTION_FAILURE marker")
            assertion.append(fail)
        elif line.startswith(scenario.REFUSAL_MARKER):
            if not line.startswith(scenario.REFUSAL_MARKER + " ") or len(line) > 256:
                raise ValueError("Invalid SCENARIO_REFUSAL marker")
            row = json.loads(line[len(scenario.REFUSAL_MARKER) + 1:], object_pairs_hook=workspace.unique)
            if (not isinstance(row, dict) or set(row) != {"schema", "code"}
                    or type(row["schema"]) is not int or row["schema"] != 1
                    or not isinstance(row["code"], str) or not row["code"].strip()):
                raise ValueError("Invalid SCENARIO_REFUSAL marker")
            refusal.append(row["code"])
        fatal = fatal or line.startswith(scenario.FATAL_MARKERS)
        if COMPILER_ERROR.match(line) and len(compiler) < 5:
            compiler.append(line.strip()[:320])
    if max(len(primary), len(assertion), len(refusal)) > 1:
        raise ValueError("Ambiguous duplicate typed markers in log")
    return dict(sha256=digest, primary=primary[0] if primary else None, assertion=assertion[0] if assertion else None,
                refusal=refusal[0] if refusal else None, compiler=compiler, fatal=fatal)


def _bundle_facts(root, case_dir, case_key):
    replay = dict(bundle=None, history=None, checkpoint=None, lastKnown=None, situations=None)
    rec = dict(expected=None, actual=None, failingTick=None, assertion=None, message=None)
    failed = case_dir / "records/failed"
    if not (failed.exists() or failed.is_symlink()):
        return replay, rec
    scenario.require_case_directory(case_dir / "records")
    scenario.require_case_directory(failed)
    bundles = sorted(failed.iterdir())
    if len(bundles) > 1:
        raise ValueError("Ambiguous multiple failed bundles")
    if len(bundles) != 1:
        return replay, rec
    bundle = bundles[0]
    scenario.require_case_directory(bundle)
    cdoc = _read_json(root, bundle / "case.json")[0] if (bundle / "case.json").exists() or (bundle / "case.json").is_symlink() else None
    fdoc = _read_json(root, bundle / "failure.json")[0] if (bundle / "failure.json").exists() or (bundle / "failure.json").is_symlink() else None
    if cdoc is not None and fdoc is not None:
        for k in ("expected", "actual", "message"):
            if k in cdoc and k in fdoc and cdoc[k] != fdoc[k]:
                raise ValueError(f"Contradictory {k} between case.json and failure.json")
    if cdoc is not None:
        owner = f"{cdoc['suite']}.{cdoc['family']}" if cdoc.get("suite") and cdoc.get("family") else cdoc.get("suite")
        if case_key and owner and owner not in (case_key, cdoc.get("suite")):
            raise ValueError(f"Failed bundle owner mismatch: {owner} != {case_key}")
    replay["bundle"] = str(bundle)
    for name, field in (("history.rcm", "history"), ("checkpoint.rcm", "checkpoint")):
        if (p := bundle / name).exists() or p.is_symlink():
            scenario.require_case_file(p)
            replay[field] = str(p)
    src = fdoc if fdoc is not None else (cdoc or {})
    for k in ("expected", "actual"):
        if src.get(k) is not None:
            rec[k] = src[k]
    if type(src.get("failingTick")) is int and src["failingTick"] >= 0:
        rec["failingTick"] = src["failingTick"]
    for k, lim in (("assertion", 240), ("message", 320)):
        if isinstance(src.get(k), str) and src[k].strip():
            rec[k] = src[k].strip()[:lim]
    return replay, rec


def explain(folder, case=None):
    """Read-only JSON projection over one existing invocation's structured outcomes."""
    raw = Path(os.path.abspath(folder))
    unavailable = []
    ctx = dict(complete=None, purpose=None, profile=None, provider={}, case_info={},
               identity={}, replay={}, prior=None, batch_path=None, batch_sealed=False)

    def out(cls, phase, cause, *, valid=True, expected=None, actual=None, tick=None):
        prov = {**dict(key=None, kind=None, status=None), **ctx["provider"]}
        cinfo = {**dict(requested=case, key=None, originalId=None, originalPredicate=None,
                        owner=None, assertion=None, ticket=None), **ctx["case_info"]}
        ident = {**dict(workspace=None, build=None, assembly=None, source=None, log=None, evidence=None), **ctx["identity"]}
        rep = {**dict(bundle=None, history=None, checkpoint=None, lastKnown=None, situations=None), **ctx["replay"]}
        if not valid and cls in ("pass", "expected-negative"):
            cls, phase = "unknown", "evidence"
        if cls == "assertion-failure" and rep["bundle"] and (Path(rep["bundle"]) / "managed.json").is_file():
            step = f"Reproduce via Tools/scenario.sh regress {rep['bundle']}"
        elif cls == "assertion-failure" and rep["history"] and tick is not None:
            step = f"Inspect via Tools/scenario.sh replay {rep['history']} --at {tick}"
        elif cls == "assertion-failure" and ctx["batch_path"] and ctx["batch_sealed"]:
            step = f"Retry via Tools/scenario.sh batch --retry {ctx['batch_path']} --first --out NEW_FOLDER"
        elif cls == "incomplete" and phase == "reuse":
            step = f"Run {prov['key'] or cinfo['key']} fresh without --reuse for current acceptance."
        else:
            step = {
                "pass": "Verified current pass; no rerun needed.",
                "expected-negative": "Verified expected negative control; no action needed.",
                "assertion-failure": f"Inspect {ident['evidence'] or 'failing log'} and rerun targeted.",
                "preflight-compiler-infra": f"Fix {phase} error in {ident['evidence'] or raw} and rerun.",
                "blocked": f"Clear {phase} blocker before rerunning.",
                "incomplete": "Run a fresh invocation to completion.",
                "missing": "Verify invocation folder and --case key, then run fresh.",
                "unknown": "Do not accept this evidence; inspect unavailable details and rerun fresh.",
            }[cls]
        return dict(
            schema=1,
            invocation=dict(folder=str(raw), complete=ctx["complete"], purpose=ctx["purpose"],
                            profile=ctx["profile"], evidenceValid=valid),
            provider=prov, case=cinfo, classification=cls, phase=phase, cause=cause,
            expected=expected, actual=actual, failingTick=tick, identity=ident,
            replay=rep, prior=ctx["prior"], unavailable=list(unavailable), nextStep=step,
        )

    def refusal_out(code, status, resolved):
        if resolved in EXAMPLE_REFUSALS:
            exp = dict(refusalCode=EXAMPLE_REFUSALS[resolved], status=1)
            return out("expected-negative" if status == 1 and code == EXAMPLE_REFUSALS[resolved] else "assertion-failure",
                       "refusal", code, expected=exp, actual=dict(refusalCode=code, status=status))
        unavailable.append("Unregistered refusal is not a declared expected-negative control")
        return out("unknown", "refusal", f"Unregistered refusal: {code}",
                   actual=dict(refusalCode=code, status=status), valid=False)

    def example_refusal_out(cases_dir, name):
        ctx["provider"] = dict(key="scenario-examples", kind="examples", status=None)
        ctx["case_info"] = dict(key=name)
        if name not in EXAMPLE_REFUSALS:
            unavailable.append(f"Unregistered refusal control: {name}")
            return out("unknown", "refusal", unavailable[-1], valid=False)
        status_file, log_file = cases_dir / f"{name}-status.json", cases_dir / f"{name}.log"
        if not ((status_file.exists() or status_file.is_symlink()) and (log_file.exists() or log_file.is_symlink())):
            unavailable.append(f"Missing expected-negative control: {name}")
            return out("missing", "evidence", unavailable[-1], valid=False)
        exp = dict(refusalCode=EXAMPLE_REFUSALS[name], status=1)
        try:
            verify_example_refusal(cases_dir, name)
            ctx["provider"]["status"] = 1
            ctx["identity"].update(log=workspace.sha(log_file), evidence=str(log_file))
            return out("expected-negative", "refusal", EXAMPLE_REFUSALS[name], expected=exp, actual=exp)
        except (OSError, ValueError, KeyError, TypeError) as exc:
            try:
                st = example_json(cases_dir, name + "-status.json")
                lf = _log_markers(cases_dir, log_file)
                if isinstance(st, dict) and type(st.get("status")) is int and lf["refusal"] is not None:
                    ctx["provider"]["status"] = st["status"]
                    ctx["identity"].update(log=lf["sha256"], evidence=str(log_file))
                    return out("assertion-failure", "refusal", lf["refusal"], expected=exp,
                               actual=dict(refusalCode=lf["refusal"], status=st["status"]))
            except (OSError, ValueError, KeyError, TypeError):
                pass
            unavailable.append(str(exc))
            return out("unknown", "evidence", str(exc), valid=False)

    if not (raw.exists() or raw.is_symlink()):
        unavailable.append(f"Missing invocation folder: {raw.name}")
        return out("missing", "evidence", unavailable[-1], valid=False)
    try:
        scenario.require_case_directory(raw)
        root, checkout_inv, wrapper_plan = raw, None, None
        if (root / "inventory.json").exists() and not (root / "summary.json").exists() and not (root / "receipt.json").exists():
            checkout_inv, _ = _read_json(root, root / "inventory.json")
            if (root / "plan.json").exists() or (root / "plan.json").is_symlink():
                wrapper_plan, _ = _read_json(root, root / "plan.json")
            scenario.require_case_directory(root / "checks")
            root = root / "checks"
        plan = results = summary = batch = build_doc = batch_path = None
        batch_sealed = False
        has_checks = any((root / n).exists() or (root / n).is_symlink() for n in ("plan.json", "results.json", "summary.json"))
        has_batch = (root / "receipt.json").exists() or (root / "receipt.json").is_symlink()
        if not has_checks and not has_batch:
            if case is not None and (case in EXAMPLE_REFUSALS or (root / f"{case}-status.json").exists()
                                      or (root / f"{case}-status.json").is_symlink() or any(root.glob("*-status.json"))):
                return example_refusal_out(root, case)
            unavailable.append("No plan.json, summary.json, results.json or receipt.json found")
            return out("missing", "evidence", unavailable[-1], valid=False)
        if has_checks:
            if not ((root / "summary.json").exists() or (root / "summary.json").is_symlink()):
                raise ValueError("Missing summary.json in checks invocation")
            summary, _ = _read_json(root, root / "summary.json")
            plan, _ = _read_json(root, root / "plan.json", expected_sha=summary.get("plan"))
            if wrapper_plan is not None and (
                    wrapper_plan.get("invocation") != str(root)
                    or wrapper_plan.get("workspace") is not None and wrapper_plan["workspace"] != plan.get("workspace")):
                raise ValueError("Stale checkout wrapper plan.json")
            if summary.get("results") is not None or (root / "results.json").exists() or (root / "results.json").is_symlink():
                results, _ = _read_json(root, root / "results.json", expected_sha=summary.get("results"))
            if (root / "suites/receipt.json").exists() or (root / "suites/receipt.json").is_symlink():
                batch_path = root / "suites/receipt.json"
        else:
            batch_path = root / "receipt.json"
        if batch_path is not None:
            batch, batch_sha = _read_json(root, batch_path, expected_sha=(summary or {}).get("suiteReceipt") or None)
            seal = batch_path.parent / "receipt.sha256"
            if batch.get("complete") is True:
                scenario.require_case_file(seal)
                if seal.read_text().strip() != batch_sha:
                    raise ValueError("Batch receipt.sha256 mismatch")
                batch_sealed = True
            if (batch_path.parent / "build.json").exists() or (batch_path.parent / "build.json").is_symlink():
                build_doc, _ = _read_json(root, batch_path.parent / "build.json", expected_sha=batch.get("build"))
    except (OSError, ValueError, KeyError, TypeError) as exc:
        unavailable.append(str(exc))
        return out("unknown", "evidence", str(exc), valid=False)

    ctx.update(
        complete=(summary or batch or {}).get("complete"),
        purpose=(plan or batch or {}).get("purpose"),
        profile=(plan or {}).get("profile"), batch_path=batch_path, batch_sealed=batch_sealed,
        identity=dict(
            workspace=(plan or {}).get("workspace"),
            build=(plan or {}).get("build") or (build_id(build_doc) if build_doc and {"source", "outputs"} <= build_doc.keys() else None),
            assembly=(plan or {}).get("assembly") or (batch or {}).get("assembly"),
            source=(batch or {}).get("source"),
        ),
    )

    inv_map, selected, res_map = (plan or {}).get("inventory", {}), (plan or {}).get("selected", []), results or {}
    fams = (batch or {}).get("families", {})
    batch_rows = {r["key"]: r for r in (batch or {}).get("results", ()) if isinstance(r, dict) and isinstance(r.get("key"), str)}

    target = case or (summary or {}).get("firstFailure") or (batch or {}).get("firstFailure")
    if target is None:
        if len(selected) == 1:
            target = selected[0]
        elif len(batch_rows) == 1:
            target = next(iter(batch_rows))
        elif (summary or {}).get("blocker"):
            return out("blocked", "admission", str(summary["blocker"])[:320])
        else:
            unavailable.append("Multiple cases with no unique firstFailure; pass --case KEY")
            return out("unknown", "evidence", unavailable[-1], valid=False)

    provider_key = provider_kind = family_job = unit_case = None
    resolved = target
    if target in res_map or target in selected or target in inv_map or target == "diagnostic-build" and target in (summary or {}).get("missing", ()):
        provider_key, provider_kind = target, ("diagnostic" if target == "diagnostic-build" else inv_map.get(target, {}).get("provider"))
    elif target in batch_rows:
        provider_key, provider_kind = target, inv_map.get(target, {}).get("provider") or "batch"
    else:
        fam_hits = [(sk, j) for sk, jobs in fams.items() for j in jobs if isinstance(j, dict) and j.get("key") == target]
        py_hits = list(dict.fromkeys([pk for pk, cs in ((plan or {}).get("pythonCases") or {}).items() if target in cs]
                                     + [pk for pk, r in res_map.items() if target in ((r.get("python") or {}).get("declared") or ())]))
        if len(fam_hits) > 1 or len(py_hits) > 1:
            unavailable.append(f"Ambiguous selector {target}")
            return out("unknown", "evidence", unavailable[-1], valid=False)
        if len(fam_hits) == 1:
            provider_key, family_job = fam_hits[0]
            provider_kind = inv_map.get(provider_key, {}).get("provider") or "managed"
        elif len(py_hits) == 1:
            provider_key, unit_case = py_hits[0], target
            provider_kind = inv_map.get(provider_key, {}).get("provider") or "python"
        elif "scenario-examples" in res_map and isinstance(res_map["scenario-examples"].get("evidence"), str):
            ex_dir = Path(os.path.abspath(res_map["scenario-examples"]["evidence"])).with_suffix("") / "examples"
            if target in EXAMPLE_REFUSALS or (ex_dir / f"{target}-status.json").exists() or (ex_dir / f"{target}-status.json").is_symlink():
                try:
                    ex_dir.relative_to(root)
                    scenario.require_case_directory(ex_dir)
                except (OSError, ValueError) as exc:
                    unavailable.append(str(exc))
                    return out("unknown", "evidence", str(exc), valid=False)
                return example_refusal_out(ex_dir, target)

    if provider_key is None or (provider_key not in res_map and provider_key not in batch_rows and provider_key not in selected):
        ctx.update(provider=dict(key=provider_key or target, kind=provider_kind), case_info=dict(key=resolved))
        if target in (summary or {}).get("heldOfficial", ()):
            return out("blocked", "held-official", f"{target} requires --purpose official")
        if target in (summary or {}).get("heldNative", ()):
            ctx["provider"]["kind"] = "native"
            return out("blocked", "held-native", f"{target} requires --allow-native 1")
        ctx["provider"]["key"] = provider_key
        return out("missing", "evidence", f"{target} not recorded in this invocation")

    provider_row, suite_row = res_map.get(provider_key), batch_rows.get(provider_key)
    if family_job is None and suite_row and suite_row.get("status") and isinstance(suite_row.get("diagnosticCase"), str):
        if match := next((j for j in fams.get(provider_key, ()) if j.get("key") == suite_row["diagnosticCase"]), None):
            family_job, resolved = match, match["key"]
    ticket_row = (next((t for j, t in zip(fams[provider_key], suite_row["tickets"]) if j.get("key") == family_job["key"]), None)
                  if family_job and suite_row and isinstance(suite_row.get("tickets"), list)
                  and len(fams.get(provider_key, ())) == len(suite_row["tickets"]) else None)

    orig_id = orig_pred = None
    if isinstance(checkout_inv, dict):
        reviewed = checkout_inv.get("reviewedGameplay") or {}
        bindings = [r for g in (reviewed, reviewed.get("supplemental")) if isinstance(g, dict) for r in (g.get("caseBindings") or ()) if isinstance(r, dict)]
        hits = [r for r in bindings if resolved in (r.get("selector"), r.get("assertedWith")) or resolved in (r.get("selectors") or ())]
        if len(hits) == 1 and isinstance(hits[0].get("root"), str) and hits[0]["root"]:
            orig_id, orig_pred = hits[0]["root"], hits[0].get("predicate")
        elif len(hits) > 1:
            unavailable.append(f"Ambiguous inventory.json caseBindings for {resolved}")
        else:
            unavailable.append(f"No exact inventory.json caseBinding for {resolved}")
    else:
        unavailable.append("originalId unavailable without checkout inventory.json")

    ctx["provider"] = dict(key=provider_key, kind=provider_kind, status=None)
    ctx["case_info"] = dict(key=resolved, originalId=orig_id, originalPredicate=orig_pred,
                            owner=family_job.get("owner") if family_job else None,
                            ticket=family_job.get("ticket") if family_job else None)
    ctx["replay"] = dict(situations=(build_doc or {}).get("situations", {}).get(resolved) or (build_doc or {}).get("situations", {}).get(provider_key))
    if isinstance(provider_row, dict) and isinstance(provider_row.get("origin"), dict):
        ctx["prior"] = dict(recordedOrigin=provider_row["origin"], verified=False)
        unavailable.append("Recorded origin reference not re-verified in read-only explain")
    elif isinstance(batch, dict) and isinstance(batch.get("prior"), dict):
        ctx["prior"] = dict(recordedPrior=batch["prior"], verified=False)
        unavailable.append("Recorded batch prior reference not re-verified in read-only explain")

    if provider_row is None and suite_row is None:
        if (summary or {}).get("blocker"):
            return out("blocked", "admission", str(summary["blocker"])[:320])
        return out("incomplete" if ctx["complete"] is False else "missing",
                   "interrupted" if ctx["complete"] is False else "evidence", f"No settled result for {resolved}")

    if (isinstance(provider_row, dict) and ("origin" in provider_row or provider_row.get("decision") in ("reused", "reprocessed"))
            or isinstance(ticket_row, dict) and "reused" in ticket_row):
        src_row = ticket_row if (isinstance(ticket_row, dict) and "reused" in ticket_row) else provider_row
        ctx["provider"]["status"], ctx["identity"]["log"] = src_row.get("status"), src_row.get("log")
        return out("incomplete", "reuse", "Historical receipt reused; not fresh current acceptance")

    if suite_row is not None and (provider_kind in ("managed", "native", "batch") or not has_checks):
        suite_dir = batch_path.parent / suite_row["key"]
        case_dir = (suite_dir / "parts" / family_job["key"]) if family_job else suite_dir
        log_path = case_dir / "output.log"
        own_diag = family_job is None or suite_row.get("diagnosticCase") == family_job["key"]
        try:
            if provider_row is not None and (provider_row.get("status") != suite_row.get("status") or provider_row.get("log") != suite_row.get("log")):
                raise ValueError("results.json disagrees with suites/receipt.json")
            if family_job is not None and (not isinstance(ticket_row, dict) or ticket_row.get("ticket") != family_job["ticket"]):
                raise ValueError("Missing or mismatched family ticket")
            status = ticket_row["status"] if family_job else suite_row["status"]
            exp_log = ticket_row["log"] if family_job else suite_row["log"]
            slot_exp = ticket_row.get("slotWaitExpired") if family_job else suite_row.get("slotWaitExpired")
            suite_owner = suite_row["args"][1] if suite_row.get("args", [])[:1] == ["suite"] and len(suite_row["args"]) == 2 else None
            lf = _log_markers(root, log_path, exp_log, suite_owner=suite_owner, case_key=resolved)
            rep, b_rec = _bundle_facts(root, case_dir, resolved)
            rep["situations"] = ctx["replay"]["situations"]
            if own_diag and isinstance(suite_row.get("lastKnown"), dict):
                rep["lastKnown"] = suite_row["lastKnown"]
        except FileNotFoundError as exc:
            unavailable.append(str(exc))
            return out("missing", "evidence", str(exc), valid=False)
        except (OSError, ValueError, KeyError, TypeError) as exc:
            unavailable.append(str(exc))
            return out("unknown", "evidence", str(exc), valid=False)
        ctx["identity"].update(log=lf["sha256"], evidence=str(log_path))
        ctx["provider"]["status"], ctx["replay"] = status, rep
        if status == 0:
            if not batch_sealed:
                return out("incomplete", "interrupted", "Batch is incomplete or unsealed")
            try:
                if family_job:
                    hosts = []
                    frep, assertions = scenario.family_log(log_path, family_job, 0, exp_log, hosts=hosts)
                    scenario.family_host_evidence(case_dir, family_job, hosts, 0)
                    if (not isinstance(suite_row.get("assertions"), dict)
                            or suite_row["assertions"].get(family_job["key"]) != assertions):
                        raise ValueError("Missing or mismatched family assertion digest")
                    if "simulation" in ticket_row and not scenario.same_simulation(
                            ticket_row["simulation"], scenario.simulation(case_dir, bool(suite_row.get("native")), frep["recorded"])):
                        raise ValueError("Changed passing sibling histories")
                else:
                    scenario.verify_settled_case(suite_dir, fams.get(suite_row["key"]), suite_row)
            except (OSError, ValueError, KeyError, TypeError) as exc:
                unavailable.append(str(exc))
                return out("unknown", "unverified", str(exc), valid=False)
            return out("pass", "complete", None)
        if slot_exp is not None:
            res_cls = family_job.get("resource") if family_job else (None if "tickets" in suite_row else "native")
            if isolation.valid_wait_expired(slot_exp, resource=res_cls):
                return out("blocked", "scheduler", f"Slot wait expired ({slot_exp['resource']}: {slot_exp['reason']})", actual=dict(slotWaitExpired=slot_exp))
            unavailable.append("Invalid slotWaitExpired payload")
            return out("unknown", "evidence", unavailable[-1], valid=False)
        if suite_row.get("changedDependency"):
            return out("preflight-compiler-infra", "admission", suite_row.get("error") or "Pinned comparison input changed", actual=suite_row["changedDependency"])
        if own_diag and suite_row.get("wallTimeout") is True or status == 124:
            tick = rep["lastKnown"]["state"]["Tick"] if isinstance(rep.get("lastKnown"), dict) and isinstance(rep["lastKnown"].get("state"), dict) else None
            return out("preflight-compiler-infra", "timeout", "Wall timeout", actual=dict(status=status, wallTimeout=True), tick=tick)
        if own_diag and suite_row.get("hostEvidenceInvalid") is True:
            return out("preflight-compiler-infra", "host-evidence", suite_row.get("error") or "Invalid host evidence", actual=dict(status=status, hostEvidenceInvalid=True))
        if lf["refusal"] and not lf["primary"] and not lf["assertion"]:
            return refusal_out(lf["refusal"], status, resolved)
        if lf["assertion"]:
            af, mm = lf["assertion"], lf["assertion"]["Mismatches"]
            if len(mm) == 1 and isinstance(mm[0], dict):
                ctx["case_info"]["assertion"], exp, act = mm[0].get("Path"), mm[0].get("Expected"), mm[0].get("Actual")
            else:
                exp, act = [m.get("Expected") for m in mm if isinstance(m, dict)], [m.get("Actual") for m in mm if isinstance(m, dict)]
            return out("assertion-failure", "assertion", (suite_row.get("error") if own_diag else None) or "Assertion mismatch",
                       expected=exp, actual=act, tick=af.get("Tick") if type(af.get("Tick")) is int else b_rec["failingTick"])
        pf = lf["primary"] or (suite_row.get("primaryFailure") if own_diag and isinstance(suite_row.get("primaryFailure"), dict) else None)
        if pf is not None or rep["bundle"] is not None:
            assertion_id = (pf.get("assertion") if pf else None) or b_rec["assertion"]
            ctx["case_info"]["assertion"] = assertion_id
            if assertion_id is None:
                unavailable.append("assertion ID not recorded in typed failure evidence")
            cause = ((pf.get("message") or pf.get("assertion") or pf.get("reason")) if pf else None) or b_rec["message"] or (suite_row.get("error") if own_diag else None) or f"{resolved} failed"
            tick = pf["failingTick"] if pf and type(pf.get("failingTick")) is int else b_rec["failingTick"]
            if b_rec["expected"] is None and b_rec["actual"] is None:
                unavailable.append("expected/actual not recorded in typed failure evidence")
            return out("assertion-failure", "assertion", str(cause)[:320], expected=b_rec["expected"], actual=b_rec["actual"], tick=tick)
        if lf["compiler"]:
            return out("preflight-compiler-infra", "compile", lf["compiler"][0], actual=dict(status=status, compilerErrors=lf["compiler"]))
        if status < 0 or status >= 128:
            return out("preflight-compiler-infra", "crash", f"Process terminated with status {status}", actual=dict(status=status))
        unavailable.append("No typed failure marker recorded for non-zero suite exit")
        return out("unknown", "unknown", f"Non-zero exit ({status}) without typed failure evidence", actual=dict(status=status))

    try:
        status = provider_row["status"]
        if type(status) is not int:
            raise ValueError("Non-integer provider exit status")
        log_path = Path(provider_row["evidence"])
        lf = _log_markers(root, log_path, provider_row.get("log"))
    except FileNotFoundError as exc:
        unavailable.append(str(exc))
        return out("missing", "evidence", str(exc), valid=False)
    except (OSError, ValueError, KeyError, TypeError) as exc:
        unavailable.append(str(exc))
        return out("unknown", "evidence", str(exc), valid=False)
    ctx["identity"].update(log=lf["sha256"], evidence=str(log_path))
    ctx["provider"]["status"] = status
    if (slot_exp := provider_row.get("slotWaitExpired")) is not None:
        if isolation.valid_wait_expired(slot_exp):
            return out("blocked", "scheduler", f"Slot wait expired ({slot_exp['resource']}: {slot_exp['reason']})", actual=dict(slotWaitExpired=slot_exp))
        unavailable.append("Invalid slotWaitExpired payload")
        return out("unknown", "evidence", unavailable[-1], valid=False)
    if provider_kind in ("python", "atlas"):
        rec_py = provider_row.get("python")
        py_sha = rec_py.get("sha256") if isinstance(rec_py, dict) else None
        planned = ((plan or {}).get("pythonCases") or {}).get(provider_key)
        observed = unit_report(log_path, provider_key, py_sha, planned if status == 0 else None,
                               scoped=provider_key in ((plan or {}).get("scopedPython") or ())) if workspace.is_digest(py_sha) else None
        if rec_py is not None and observed != rec_py:
            unavailable.append("results.json python report disagrees with UNIT_RESULTS in log")
            return out("unknown", "evidence", unavailable[-1], valid=False)
        if status == 0:
            if observed is None or sorted(observed["executed"]) != observed["declared"] or any(r["status"] != "passed" for r in observed["results"]) or not unit_completed(log_path, py_sha):
                unavailable.append("Missing verified UNIT_RESULTS or UNIT_COMPLETED witness")
                return out("unknown", "evidence", unavailable[-1], valid=False)
            return out("pass", "complete", None)
        if status == 124:
            return out("preflight-compiler-infra", "timeout", "Wall timeout", actual=dict(status=status))
        if observed is not None:
            if planned is not None and observed["declared"] != planned:
                return out("preflight-compiler-infra", "admission", f"Checkout Python cases differ for {provider_key}",
                           expected=planned, actual=observed["declared"])
            chosen = unit_case or next((r["id"] for r in observed["results"] if r["status"] != "passed"), None)
            st = next((r["status"] for r in observed["results"] if r["id"] == chosen), None)
            if chosen:
                ctx["case_info"].update(key=chosen, assertion=chosen)
            if st in ("skipped", "not-run", "expected-failure", "passed"):
                return out("incomplete", "assertion", f"Python case {chosen} status={st} without completion", actual=dict(status=status, caseStatus=st))
            if st in ("failed", "unexpected-success", "error"):
                is_comp = st == "error" and bool(lf["compiler"])
                return out("preflight-compiler-infra" if is_comp else "assertion-failure", "compile" if is_comp else "assertion",
                           lf["compiler"][0] if is_comp else str(provider_row.get("cause") or f"{chosen} {st}")[:320],
                           actual=dict(status=status, caseStatus=st))
        if lf["compiler"]:
            return out("preflight-compiler-infra", "compile", lf["compiler"][0], actual=dict(status=status, compilerErrors=lf["compiler"]))
        unavailable.append("No typed Python failure evidence in log")
        return out("unknown", "unknown", f"Non-zero exit ({status}) without typed failure evidence", actual=dict(status=status))
    if provider_key == "diagnostic-build":
        if status == 0:
            try:
                diagnostic_worker(root)
            except (OSError, ValueError, KeyError, TypeError) as exc:
                unavailable.append(str(exc))
                return out("unknown", "evidence", str(exc), valid=False)
            return out("pass", "preflight", None)
        return out("preflight-compiler-infra", "compile" if lf["compiler"] else "preflight",
                   lf["compiler"][0] if lf["compiler"] else str(provider_row.get("cause") or f"diagnostic-build exited {status}")[:320],
                   actual=dict(status=status, compilerErrors=lf["compiler"]) if lf["compiler"] else dict(status=status))
    if status == 0:
        unavailable.append("Zero-exit provider has no typed pass verification")
        return out("unknown", "unverified", unavailable[-1], actual=dict(status=0), valid=False)
    if lf["refusal"]:
        return refusal_out(lf["refusal"], status, resolved)
    if status == 124:
        return out("preflight-compiler-infra", "timeout", "Wall timeout", actual=dict(status=status))
    if provider_kind == "shell" or lf["compiler"]:
        return out("preflight-compiler-infra", "compile",
                   lf["compiler"][0] if lf["compiler"] else str(provider_row.get("cause") or f"{provider_key} failed")[:320],
                   actual=dict(status=status))
    unavailable.append("No typed failure marker recorded for non-zero provider exit")
    return out("unknown", "unknown", f"Non-zero exit ({status}) without typed failure evidence", actual=dict(status=status))


def explain_cli(argv):
    parser = argparse.ArgumentParser(prog="checks.py explain", description="Explain one check or case outcome as JSON.", allow_abbrev=False)
    parser.add_argument("folder", type=Path, help="Existing invocation evidence directory")
    parser.add_argument("--case", default=None, help="Provider key, family case selector or unit case ID")
    opts = parser.parse_args(argv)
    print(json.dumps(explain(opts.folder, opts.case), indent=2))
    return 0


def main(argv):
    entered = time.monotonic()
    os.umask(0o077)
    if argv[:1] == ["_unit"]:
        if len(argv) != 2:
            raise ValueError("Expected one Python provider")
        expected = os.environ.pop(PROVIDER_SHA256, None)
        raw_cases = os.environ.pop(PROVIDER_CASES, None)
        cases = None
        if raw_cases is not None:
            cases = json.loads(raw_cases)
            if not valid_case_ids(cases):
                raise ValueError("Invalid planned Python case IDs")
        scoped = os.environ.pop(PROVIDER_SEALED_SOURCE, None)
        if scoped is not None:
            cache = Path(scoped)
            if (not sys.dont_write_bytecode or sys.pycache_prefix != scoped or not cache.is_absolute()
                    or cache.resolve() != cache or not cache.is_dir() or cache.stat().st_uid != os.getuid()
                    or cache.stat().st_mode & 0o077 or any(cache.iterdir())):
                raise ValueError("Scoped Python reader requires an empty private bytecode cache")
        return unit_checks(Path(argv[1]), expected, expected_cases=cases, scoped=scoped is not None)
    if argv == ["_skill_shell"]:
        return skill_shell()
    if argv[:1] == ["explain"]:
        return explain_cli(argv[1:])
    opts = options(argv)
    opts.entered = entered
    if not opts.plan:
        require_scope(opts.purpose, opts.selectors, opts.profile)
    with isolation.producer("checks", PROJECT) as owner, scenario.release_source("local" if opts.plan else opts.purpose) as source:
        opts.release_source = source
        owner["result"] = _dispatch(opts)
        return owner["result"]


def _dispatch(opts):
    started = time.monotonic()
    if "scenario-examples" in opts.selectors:
        scenario_workflow(opts.out)
    if opts.out and not opts.plan and (opts.out.exists() or opts.out.is_symlink()):
        raise ValueError("Choose a new evidence directory")
    if len(set(opts.selectors)) != len(opts.selectors):
        raise ValueError("Duplicate dispatch is not allowed")
    if not opts.plan and "compare" in opts.selectors and "scorecard" not in opts.selectors and not opts.pair:
        raise ValueError("Select scorecard or supply --pair LEFT RIGHT for compare")
    if not opts.plan and "scorecard" in opts.selectors and opts.worker is None and not (TOOLS / "compile.py").is_file():
        raise ValueError("Supply --worker or install the diagnostic preflight provider")
    for path in [*(opts.pair or ()), opts.worker, opts.expect]:
        if path is not None:
            path.resolve(strict=True)
    expected_checkout = {}
    if opts.expect:
        request = runner.read(opts.expect)
        if "invocation" in request:
            if opts.reuse:
                raise ValueError("Checkout execution requires current assertions and cannot reuse prior results")
            invocation = str(opts.expect.parent / "checks")
            sealed = workspace.input_path(PROJECT.parent, workspace.SEAL)
            if (request["invocation"] != invocation or not opts.plan and str(opts.out) != invocation
                    or not sealed.is_file() or workspace.sha(sealed) != request.get("workspace")):
                raise ValueError("Changed checkout invocation or source")
            if not opts.plan and affected.workspace_id() != request["workspace"]:
                raise ValueError("Changed checkout invocation or source")
            expected_checkout = dict(invocation=invocation, workspace=request["workspace"])
    source = None
    if opts.reuse:
        prior = affected.prior_run(opts.reuse)
        if prior[0].get("sourceScope") != "managed":
            source = affected.verified_source()
            if not source:
                raise ValueError("--reuse requires a verified sealed workspace")
    projection = ({} if opts.profile == "targeted" and opts.purpose == "local" and not opts.expect
                  and not opts.plan and source is None and (PROJECT.parent / workspace.SEAL).exists() else None)
    python_contract = None
    local = None
    if opts.profile == "targeted" and opts.selectors and not opts.expect and not opts.changed and not opts.plan:
        local = inventory({})
        for key in opts.selectors:
            if key not in local and not SUITE_SELECTOR.fullmatch(key) and not CAP_SELECTOR.fullmatch(key):
                raise ValueError(f"Missing requested provider {key}")
    if local and all(key in local and local[key]["provider"] in ("shell", "control", "python", "atlas", "blender")
                     for key in opts.selectors):
        # Avoid a managed build just to discover unused suite names. A
        # declared source-only reader verifies its own inputs at execution.
        if any(local[key]["provider"] in ("python", "atlas") for key in opts.selectors):
            python_contract = checkout_python_contract(local)
        if projection is None or python_contract is None or not set(opts.selectors) <= python_contract[1]:
            scenario.projections.check(PROJECT, cache=False)
        items, capabilities, build = local, {}, None
        plan = dict(inventoryScope="tools", assembly=None, builds=0, build=None)
    else:
        if not opts.plan and not opts.reuse and (opts.profile != "targeted" or any(
                k.startswith("cap:") or SUITE_SELECTOR.fullmatch(k) for k in opts.selectors)):
            isolation.require_counter_access("native")
        # MSBuild imports environment properties even when every sealed
        # file is unchanged. Validate with the same SDK path as a fresh run.
        with ExitStack() as stack:
            preparation = {}
            if projection is not None:
                root = PROJECT.parent
                seal = stack.enter_context(workspace.lease(root, None, read_only=True))
                workspace_lifecycle.check_seal(root, seal)
                projection["source_seal"] = seal
                preparation["projection_inputs"] = projection
            receipts = stack.enter_context(scenario.preparation_receipts())
            dll, build = stack.enter_context(scenario.prepare(wait=opts.wait, **preparation))
            opts.inventory_leases = receipts
            assembly = scenario.digest(dll)
            previous = retained_inventory(opts, source, prior, local, build, assembly) if source and local else None
            if previous is not None:
                items, capabilities = previous["inventory"], previous["capabilities"]
            else:
                names, capabilities = discovery.suites(dll)
                items = inventory(names)
        plan = dict(inventoryScope="verified-build" if previous is not None else "all",
                    assembly=assembly, builds=build["builds"], build=build_id(build))
    plan.update(profile=opts.profile, purpose=opts.purpose, releaseSource=opts.release_source,
                timeout=opts.timeout, wait=opts.wait, measureWait=opts.measure_wait,
                inventory=items, capabilities=capabilities)
    if opts.changed:
        plan["affected"] = affected.selection(opts.changed, capabilities, items)
        plan["allowNative"] = bool(opts.allow_native)
        if opts.profile == "targeted":
            opts.selectors = affected.authorized_checks(
                plan["affected"], items, opts.purpose, plan["allowNative"])
    plan["selected"] = select(opts, capabilities, items)
    plan.update(expected_checkout)
    if expected_checkout and workspace.sha(sealed) != expected_checkout["workspace"]:
        raise ValueError("Changed checkout invocation or source")
    if not opts.plan:
        # Recheck expanded tags and the final admitted set. Changed-path plans
        # retain held IDs; explicit scoped requests still fail at the gate.
        require_scope(opts.purpose, plan["selected"])
    sealed_python = set()
    if opts.plan or opts.profile != "targeted" or any(
            items[key]["provider"] in ("python", "atlas") for key in plan["selected"]):
        expected, sealed_python = python_contract or checkout_python_contract(items)
        plan["pythonCases"] = {key: expected[key] for key in plan["selected"] if key in expected}
    managed_scoped = projection is not None and affected.managed_scope(plan, sealed_python)
    python_scoped = projection is not None and set(plan["selected"]) <= sealed_python
    if managed_scoped or python_scoped:
        if python := [key for key in plan["selected"] if key in sealed_python]:
            root = PROJECT.parent
            inputs = [CHECKOUT_INVENTORY, *(provider_key(key) for key in python)]
            opts.python_source = python_bootstrap(root) | {
                key: workspace.sha(workspace.input_path(root, key)) for key in inputs}
            plan["workspace"] = affected.verified_python_source(opts.python_source)
            plan["scopedPython"] = python
    if managed_scoped:
        observed = affected.managed_inputs(plan, build, projection.get("inputs"))
        managed_identity, seal, approval = affected.verified_managed_source(observed, projection["admission"])
        if plan.get("workspace", managed_identity) != managed_identity:
            raise ValueError("Changed scoped workspace during preparation")
        plan["workspace"] = managed_identity
        opts.managed_source = observed, projection["admission"], approval
        plan["sourceScope"] = "managed"
        plan["dependencies"] = affected.dependencies(plan, seal, build, managed=(approval, observed))
    elif python_scoped:
        plan["sourceScope"] = "python"
    elif opts.changed and not expected_checkout and (not opts.plan or opts.audit_selection):
        plan["workspace"] = affected.workspace_id()
    if opts.audit_selection:
        plan["baseline"] = affected.reference(opts.audit_selection, plan)
    if opts.profile == "targeted" and not opts.changed and not expected_checkout and (opts.reuse or not opts.plan and any(
            affected.scope(k, items[k]) for k in plan["selected"])):
        if not (managed_scoped or python_scoped):
            source = source or affected.verified_source()
            if source:
                plan["workspace"], seal = source
                plan["dependencies"] = affected.dependencies(plan, seal, build)
        if opts.reuse:
            if not plan.get("workspace"):
                raise ValueError("--reuse requires a verified sealed workspace")
            plan["reuse"] = affected.reuse(opts.reuse, plan)
    plan["prepare_s"] = round(time.monotonic() - started, 4)
    if opts.plan:
        print(json.dumps(plan, indent=2))
        return 0
    return dispatch(opts, plan)


def cli(argv):
    try:
        return main(argv)
    except Exception as exc:
        return f"Checks failed. {blocker(exc)}"


if __name__ == "__main__":
    # The registered dispatcher test imports checks. Use this same module
    # so nested checks recognize the guard that this invocation installed.
    sys.modules.setdefault("checks", sys.modules[__name__])
    sys.exit(cli(sys.argv[1:]))
