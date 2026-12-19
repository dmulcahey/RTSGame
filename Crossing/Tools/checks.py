"""Plan and dispatch Crossing checks. Suite names and policies come from Checks.dll."""
import argparse
from contextlib import nullcontext
from collections import defaultdict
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

TOOLS = PROJECT / "Tools"
BENCH = PROJECT.parent / "benchmark/run-comparison.sh"
DOC = PROJECT / "Tests/SCENARIOS.md"
SKILLS = PROJECT.parent / ".agents/skills"
ROOTS = ("Tools", "Diagnostics", "Tests")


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


def jobs(opts, out, plan):
    """Group Python imports by directory and interpreter, never across providers."""
    groups = defaultdict(list)
    checks = plan["selected"]
    for name in checks:
        kind = plan["inventory"][name]["provider"]
        if kind in ("managed", "native"):
            continue
        if kind in ("python", "atlas"):
            if name.endswith("/test_route.py"):
                yield [name], [sys.executable, "-B", Path(__file__).resolve(), "_unit", PROJECT / name]
            else:
                groups[(kind, (PROJECT / name).parent)].append(name)
        elif kind == "shell":
            yield [name], ["bash", "-n", PROJECT / name]
        elif kind == "control":
            yield [name], controls()[name]
        elif kind == "examples":
            # These are the maintained, local scenario recipes. They share
            # one disposable shell context and create their own private cases.
            parts = re.findall(r"^```sh\n(.*?)^```$", DOC.read_text(), re.M | re.S)
            if not parts or not all(p.strip() for p in parts):
                raise ValueError("No scenario command examples")
            yield [name], ["bash", "-euo", "pipefail", "-c", "\n".join(parts)]
        elif kind == "blender":
            from KitTransfer.Blender import background
            with background.command(PROJECT / name, out / Path(name).stem) as command:
                yield [name], command
    for (kind, _), modules in groups.items():
        python = sys.executable
        if kind == "atlas":
            import toolchain
            python = toolchain.resolve("atlas")["paths"]["python"]
        yield modules, [python, "-B", Path(__file__).resolve(), "_unit", *(PROJECT / k for k in modules)]
    if "scorecard" in checks:
        worker = opts.worker
        if worker is None:
            if not (TOOLS / "compile.py").is_file():
                raise ValueError("Supply --worker or install the diagnostic preflight provider")
            build = out / "preflight"
            yield ["diagnostic-build"], [TOOLS / "check.sh", "preflight", "--target", "diagnostics", "--output", build]
            workers = list(build.glob("Release/diagnostics/artifacts/bin/*/*/Diagnostics"))
            if len(workers) != 1:
                raise ValueError("No unique diagnostic worker after preflight")
            worker = workers[0]
        yield ["scorecard"], [BENCH, "--scorecard", "--worker", worker.resolve(strict=True), "--out", out / "scorecard"]
    if "compare" in checks:
        pair = opts.pair or [out / "scorecard" / name for name in ("none", "none-repeat")]
        yield ["compare"], [sys.executable, "-B", PROJECT / "Diagnostics/compare.py",
                            *(p.resolve(strict=True) for p in pair)]


def admission(names, argv, plan):
    if "--background" in argv:
        return isolation.slot("blender", 600)
    if any(name.endswith("/test_route.py") for name in names):
        return isolation.slot("measure", 1800)
    # Do not let a preparation or test wrapper donate an unrelated lease to
    # simulation, preflight, or a scorecard that measures execution time.
    if (names[0] in ("diagnostic-build", "scorecard") or
            plan["inventory"].get(names[0], {}).get("provider") == "examples"):
        return nullcontext()
    # Unit modules may exercise the managed compiler against fixture inputs.
    if "_unit" in argv:
        return isolation.slot("managed", 600)
    return isolation.slot("light", 600)


def dispatch(opts, plan):
    if opts.out:
        out = opts.out.resolve()
        out.mkdir(parents=True, mode=0o700)
    else:
        out = Path(tempfile.mkdtemp(prefix="Crossing-checks-")).resolve()
    atomic(out / "plan.json", plan)
    print(f"Check evidence {out}", flush=True)
    selected = plan["selected"]
    results = {}
    def record(keys, code, evidence):
        for key in keys:
            if key in results:
                raise ValueError(f"Duplicate execution {key}")
            results[key] = dict(status=code, evidence=str(evidence))
        print("PASS" if code == 0 else "FAIL", *keys, evidence, flush=True)
        atomic(out / "results.json", results)

    keys = [key for key in selected if plan["inventory"][key]["provider"] in ("managed", "native")]
    if keys:
        folder = out / "suites"
        code = scenario.batch(["--no-build", "--out", str(folder), "--allow-native", str(opts.allow_native),
                               "--timeout", str(opts.timeout), *keys])
        receipt = runner.read(folder / "receipt.json")
        if not receipt["complete"] or [r["key"] for r in receipt["results"]] != keys:
            raise ValueError("Incomplete suite receipt")
        for row in receipt["results"]:
            record([row["key"]], row["status"], folder / row["key"] / "output.log")
        if bool(code) != bool(receipt["failures"]):
            raise ValueError("Inconsistent suite exit")
    for i, (names, argv) in enumerate(jobs(opts, out, plan), 1):
        log = out / f"check-{i:03d}.log"
        with log.open("xb") as stream:
            try:
                with admission(names, argv, plan) as receipt:
                    if "--background" in argv:
                        from KitTransfer.Blender import background
                        argv = background.scheduled(argv)
                    process = runner.command(argv, cwd=PROJECT, timeout=opts.timeout, stdout=stream,
                                             stderr=subprocess.STDOUT, env={**os.environ, "TMPDIR": str(out)})
                    code = process.returncode
                    if receipt is not None:
                        receipt["result"] = code
            except subprocess.TimeoutExpired:
                stream.write(b"\nCheck exceeded its wall limit.\n")
                code = 124
        record(names, code, log)
    if any(key not in results for key in selected):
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
