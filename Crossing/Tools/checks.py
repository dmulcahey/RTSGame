"""Plan and dispatch Crossing checks. Suite names and policies come from Checks.dll."""
import argparse
from contextlib import ExitStack, nullcontext
from dataclasses import dataclass
import importlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

import scenario
from scenario import PROJECT, atomic, discovery, isolation, runner
import submissions

TOOLS = PROJECT / "Tools"
BENCH = PROJECT.parent / "benchmark/run-comparison.sh"
DOC = PROJECT / "Tests/SCENARIOS.md"
SKILLS = PROJECT.parent / ".agents/skills"
ROOTS = ("Tools", "Diagnostics", "Tests")
# Most modules use private fixtures. The scale resolver actually builds in
# Builds/Tools/Scale and must reserve the source project for that operation.
PROJECT_TESTS = {"Tools/test_scale.py": "managed"}


def unit_checks(paths):
    """Import one directory at a time. A sibling's tests cannot hide an empty module."""
    sys.path.insert(0, str(paths[0].parent))
    suite = unittest.TestSuite()
    for path in paths:
        module = importlib.import_module(path.stem)
        if Path(module.__file__).resolve() != path.resolve():
            raise ValueError(f"Imported another provider for {path}")
        tests = unittest.defaultTestLoader.loadTestsFromModule(module)
        if not tests.countTestCases():
            raise ValueError(f"No tests in {path}")
        suite.addTests(tests)
    expected = suite.countTestCases()
    result = unittest.TextTestRunner().run(suite)
    if result.skipped or result.expectedFailures or result.testsRun != expected:
        raise ValueError(f"Mandatory assertions missing, skipped or expected to fail: {result.skipped}")
    return int(not result.wasSuccessful())


def files():
    candidates = {path.relative_to(PROJECT).as_posix() for root in ROOTS
                  for pattern in ("test_*.py", "*.sh") for path in (PROJECT / root).rglob(pattern)
                  if not {"bin", "obj", "__pycache__", ".venv"}.intersection(path.parts)}
    # Also check archived workspaces with --expect PLAN. Never infer that a
    # removed test was intentionally retired just because discovery lost it.
    if (PROJECT.parent / ".git").exists():
        tracked = runner.command(["git", "ls-files", "-z", "--", *ROOTS], cwd=PROJECT,
                                 timeout=15, stdout=subprocess.PIPE)
        tracked.check_returncode()
        for path in tracked.stdout.decode().split("\0"):
            if path and (Path(path).match("test_*.py") or path.endswith(".sh")) and path not in candidates:
                raise ValueError(f"Missing tracked check {path}")
    return sorted(candidates)


def controls():
    # Command entry points only. The actual tests and assertions live with
    # their owners. Never start the editor or player during ordinary discovery.
    commands = {"figures": [sys.executable, "-B", TOOLS / "check_figures.py"],
                "spelling": [TOOLS / "check.sh", "spelling"],
                "skill-shell": [sys.executable, "-B", Path(__file__).resolve(), "_skill_shell"]}
    if (PROJECT / "Rules/RidgeScale.json").is_file():
        commands["catalogue"] = [sys.executable, "-B", TOOLS / "scale.py", "check", "--json"]
    return commands


def skill_shell():
    """Check syntax without launching examples that require an editor or an existing match."""
    count = 0
    for doc in sorted(SKILLS.glob("crossing-*/**/*.md")):
        for block in re.findall(r"^```(?:sh|bash)\n(.*?)^```$", doc.read_text(), re.M | re.S):
            if not block.strip() or runner.command(["bash", "-n", "-c", block], timeout=10).returncode:
                raise ValueError(f"Invalid shell example in {doc}")
            count += 1
    if not count:
        raise ValueError(f"No shell examples in {SKILLS}")
    print(f"Checked syntax of {count} project skill examples")
    return 0


def inventory(names):
    items = {}
    for key, row in names.items():
        if key == row["key"]:
            items[key] = dict(provider=row["execution"], **row)
    for name in files():
        path = PROJECT / name
        if path.is_symlink() or not path.is_file():
            raise ValueError(f"Missing or linked check {name}")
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


def select(opts, names, capabilities, items):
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
                selected.append(names[requested]["key"] if requested in names else requested)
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
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("profile", choices=("quick", "targeted", "integration", "full"))
    parser.add_argument("selectors", nargs="*", help="Suite, alias, cap:TAG, module path or control name")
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
    parser.add_argument("--timeout", type=float, default=3600)
    opts = parser.parse_intermixed_args(argv)
    if not 0 < opts.timeout <= 86400:
        parser.error("Choose a positive timeout no greater than a day")
    return opts


def independent(plan):
    """One interpreter and private fixture directory per module."""
    atlas = None
    for name in plan["selected"]:
        kind = plan["inventory"][name]["provider"]
        if kind in ("managed", "native", "diagnostic", "examples") or name.endswith("/test_route.py"):
            continue
        if kind in ("python", "atlas"):
            if kind == "atlas" and not atlas:
                import toolchain
                atlas = toolchain.resolve("atlas")["paths"]["python"]
            yield name, [atlas if kind == "atlas" else sys.executable, "-B",
                         Path(__file__).resolve(), "_unit", PROJECT / name], PROJECT_TESTS.get(name, "light")
        elif kind == "shell":
            yield name, ["bash", "-n", PROJECT / name], "light"
        elif kind == "control":
            yield name, controls()[name], "light"
        elif kind == "blender":
            yield name, [PROJECT / name], "blender"
        else:
            raise ValueError(f"Unknown provider {kind} for {name}")


def deferred(opts, out, checks, results):
    """The examples reuse the build. Measurements and fixtures retain their ordering."""
    if "scenario-examples" in checks:
        parts = re.findall(r"^```sh\n(.*?)^```$", DOC.read_text(), re.M | re.S)
        if not parts or not all(p.strip() for p in parts):
            raise ValueError("No scenario command examples")
        command = ["bash", "-euo", "pipefail", "-c", "\n".join(parts)]
        if opts.jobs is not None:
            # Execute the documented commands verbatim, including nested
            # batches, within the profile's submission limit.
            command[:0] = ["env", f"CROSSING_MAX_JOBS={submissions.limit(opts.jobs)}"]
        yield "scenario-examples", command, None
    for name in checks:
        if name.endswith("/test_route.py"):
            yield name, [sys.executable, "-B", Path(__file__).resolve(), "_unit", PROJECT / name], "measure"
    if "scorecard" in checks:
        worker = opts.worker
        if worker is None:
            if not (TOOLS / "compile.py").is_file():
                raise ValueError("Supply --worker or install the diagnostic preflight provider")
            build = out / "preflight"
            yield "diagnostic-build", [TOOLS / "check.sh", "preflight", "--target", "diagnostics", "--output", build], None
            if results["diagnostic-build"]["status"]:
                raise ValueError("Diagnostic preflight failed. Scorecard and dependent comparison were not run.")
            workers = list(build.glob("Release/diagnostics/artifacts/bin/*/*/Diagnostics"))
            if len(workers) != 1:
                raise ValueError("No unique diagnostic worker after preflight")
            worker = workers[0]
        yield "scorecard", [BENCH, "--scorecard", "--worker", worker.resolve(strict=True), "--out", out / "scorecard"], None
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

    @property
    def writes_project(self):
        return self.name in PROJECT_TESTS


def admission(check, work):
    if check.resource == "measure":
        return isolation.slot("measure", 1800)
    if not check.resource:
        # These launchers take their own leases by phase.
        return nullcontext()
    project = check.project.parent if check.writes_project else work
    return isolation.slot(check.resource, 600, project=project)


@dataclass
class Suites:
    keys: list
    folder: Path
    argv: list
    assembly: str


def execute(check):
    """Workers own their command environment. Only the parent publishes results."""
    if isinstance(check, Suites):
        code = scenario.batch(check.argv)
        receipt = runner.read(check.folder / "receipt.json")
        rows = receipt["results"]
        if (receipt["complete"] is not True or receipt["assembly"] != check.assembly
                or [r["key"] for r in rows] != check.keys
                or [r["args"] for r in rows] != [["suite", k] for k in check.keys]
                or receipt["failures"] != sum(bool(r["status"]) for r in rows)
                or bool(code) != bool(receipt["failures"])):
            raise ValueError("Incomplete or inconsistent suite receipt")
        return [(r["key"], r["status"], check.folder / r["key"] / "output.log") for r in rows]
    work = check.log.with_suffix("")
    work.mkdir(mode=0o700)
    with check.log.open("xb") as stream, ExitStack() as stack:
        argv = check.argv
        if check.resource == "blender":
            from KitTransfer.Blender import background
            argv = stack.enter_context(background.command(*argv, work / "output"))
        try:
            with admission(check, work) as receipt:
                if check.resource == "blender":
                    argv = background.scheduled(argv)
                env = dict(os.environ, TMPDIR=str(work), TMP=str(work), TEMP=str(work))
                process = runner.command(argv, cwd=check.project, timeout=check.timeout, stdout=stream,
                                         stderr=subprocess.STDOUT, env=env)
                code = process.returncode
                if receipt is not None:
                    receipt["result"] = code
        except subprocess.TimeoutExpired:
            stream.write(b"\nCheck exceeded its wall limit.\n")
            code = 124
    return [(check.name, code, check.log)]


def dispatch(opts, plan):
    selected = plan["selected"]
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
    results = {}
    def record(job, rows):
        expected = job.keys if isinstance(job, Suites) else [job.name]
        if [key for key, _, _ in rows] != expected:
            raise ValueError(f"Missing or substituted results for {expected}")
        for key, code, evidence in rows:
            if key not in order or key in results:
                raise ValueError(f"Unexpected or duplicate execution {key}")
            if type(code) is not int or not evidence.is_file():
                raise ValueError(f"Invalid status or missing evidence for {key}")
            results[key] = dict(status=code, evidence=str(evidence))
            print("PASS" if code == 0 else "FAIL", key, evidence, flush=True)
        atomic(out / "results.json", {k: results[k] for k in order if k in results})

    def task(index, spec):
        return Check(*spec, out / f"check-{index:03d}.log", PROJECT, opts.timeout)

    providers = [task(i, spec) for i, spec in enumerate(independent(plan), 1)]
    # Avoid racing the batch's build verification for the project lease.
    ready = [job for job in providers if not job.writes_project]
    resources = {job.resource for job in ready}
    if keys:
        resources.add("native")
    width = submissions.width(opts.jobs, *resources)
    if keys:
        # Count the cases inside the batch against the same submission limit.
        # Keep one lane for independent providers when the budget permits it.
        cases = min(len(keys), submissions.width(opts.jobs, "native"), max(1, width - 1) if ready else width)
        folder = out / "suites"
        argv = ["--no-build", "--out", str(folder), "--allow-native", str(opts.allow_native),
                "--timeout", str(opts.timeout), "--jobs", str(cases), *keys]
        ready.insert(0, Suites(keys, folder, argv, plan["assembly"]))
        width -= cases - 1
    if ready:
        for index, rows in submissions.completed(execute, ready, min(len(ready), width)):
            if type(index) is not int or not 0 <= index < len(ready):
                raise ValueError("Unexpected provider index")
            record(ready[index], rows)
    for job in providers:
        if job.writes_project:
            record(job, execute(job))
    for i, spec in enumerate(deferred(opts, out, selected, results), len(providers) + 1):
        job = task(i, spec)
        record(job, execute(job))
    if set(results) != set(order):
        raise ValueError("Mandatory checks were not dispatched")
    return int(any(row["status"] for row in results.values()))


def main(argv):
    os.umask(0o077)
    if argv[:1] == ["_unit"]:
        return unit_checks([Path(p) for p in argv[1:]])
    if argv == ["_skill_shell"]:
        return skill_shell()
    opts = options(argv)
    dll, build = scenario.prepare()
    names, capabilities = discovery.suites(dll)
    items = inventory(names)
    selected = select(opts, names, capabilities, items)
    plan = dict(profile=opts.profile, assembly=scenario.digest(dll), builds=build["builds"],
                inventory=items, selected=selected, capabilities=capabilities)
    if opts.plan:
        print(json.dumps(plan, indent=2))
        return 0
    return dispatch(opts, plan)


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (ImportError, OSError, KeyError, ValueError, subprocess.SubprocessError) as exc:
        sys.exit(f"Checks failed. {exc}")
