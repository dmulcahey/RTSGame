"""Prepare one Checks build and run bounded, independent scenario commands."""
import argparse
from contextlib import contextmanager
from contextvars import ContextVar
import fcntl
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import time

PROJECT = Path(__file__).resolve().parents[1]
TESTS = PROJECT / "Tests"
CHECKS = TESTS / "Checks.csproj"
HOST = PROJECT / "Builds/Host/CrossingServer"
FIELD_RULES = Path("Assets/StreamingAssets/field-rules.json")
sys.path.insert(0, str(PROJECT / "Diagnostics"))
sys.path.insert(0, str(PROJECT.parent / "benchmark"))
import discovery
import isolation
import submissions
import runner
import projections
import managed
import toolchain
from batch import atomic, digest


def fingerprint(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True).encode()).hexdigest()


def hashes(files):
    result = {}
    for path in sorted(files):
        if path.is_symlink() or not path.is_file():
            raise ValueError(f"Missing or linked build dependency {path}")
        result[os.path.relpath(path, PROJECT)] = digest(path)
    return result


def harness():
    return hashes([Path(__file__), PROJECT / "Tools/scenario.sh", PROJECT / "Tools/python.sh",
                   PROJECT / "Tools/dependencies/requirements.txt", PROJECT / "Tools/toolchain.py",
                   Path(managed.__file__), Path(projections.__file__), *isolation.SOURCES, Path(submissions.__file__),
                   PROJECT / "Tools/feature_evidence.py",
                   *(PROJECT / "Diagnostics" / name for name in
                     ("runner.py", "batch.py", "discovery.py", "coverage_registry.py", "registry.json"))])


def inputs(*, restore=False):
    return managed.inputs(PROJECT, CHECKS, "Release", managed.sdk(PROJECT), restore=restore)


def siblings(assembly):
    paths = {p for p in assembly.parent.rglob("*") if p.is_file() or p.is_symlink()}
    required = {assembly.with_suffix(ext) for ext in (".dll", ".deps.json", ".runtimeconfig.json")}
    if not required <= paths:
        raise ValueError("Missing Checks assembly or runtime dependencies")
    return hashes(paths)


_preparation_receipts = ContextVar("preparation_receipts", default=None)


@contextmanager
def preparation_receipts():
    """Observe only this caller's managed reservations, including failed admission."""
    rows = []
    token = _preparation_receipts.set(rows)
    try:
        yield rows
    finally:
        _preparation_receipts.reset(token)


@contextmanager
def prepare(no_build=False, *, wait=submissions.DEFAULT_WAIT):
    """Keep compilation and catalogue admission inside one managed reservation."""
    start = time.monotonic()
    obj = TESTS / "obj"
    obj.mkdir(exist_ok=True)
    stamp = obj / "scenario-build.json"
    managed.toolchain.scratch(obj)
    with isolation.slot("managed", wait) as lease, (obj / "scenario-build.lock").open("a+") as lock:
        if (rows := _preparation_receipts.get()) is not None:
            # The scheduler fills the final clocks on context exit.
            rows.append(lease)
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        if stamp.resolve() != stamp:
            raise ValueError("Expected a local Checks build stamp")
        source = inputs()
        dll = Path(source["profile"]["TargetPath"])
        if not dll.is_relative_to(TESTS / "bin") or dll.name != "Checks.dll":
            raise ValueError(f"Unexpected Checks target {dll}")
        reusable = False
        if stamp.exists():
            try:
                old = runner.read(stamp)
                reusable = old["source"] == source and old["outputs"] == siblings(dll)
            except (KeyError, OSError, ValueError):
                pass
        if not reusable:
            if no_build:
                raise ValueError("Missing or stale dependency, profile or Checks output. Remove --no-build to rebuild.")
            source = inputs(restore=True)
            if Path(source["profile"]["TargetPath"]) != dll:
                raise ValueError("Checks target changed during restore")
            runner.command(["dotnet", "build", CHECKS, "-c", "Release", "--no-restore", "--disable-build-servers",
                            "-p:NuGetAudit=false", "-t:Rebuild", "-v:q"],
                           cwd=PROJECT, timeout=300, stdout=sys.stderr).check_returncode()
            if source != inputs():
                raise ValueError("Checks sources changed during build")
            old = dict(source=source, outputs=siblings(dll))
            atomic(stamp, old)
        yield dll, dict(**old, builds=int(not reusable), setupSeconds=time.monotonic()-start)


def host_for(args, names):
    if not args:
        return False
    if args[0] == "suite":
        if len(args) != 2 or args[1] not in names:
            raise ValueError(f"Unknown scenario suite {args[1:]}")
        return names[args[1]]["host"]
    if args[0].startswith("--") and args[0] != "--help":
        raise ValueError("Put the scenario command before its options")
    return args[0] == "regress" and "--allow-native" in args


def invoke(dll, args, native, timeout=3600, wait=submissions.DEFAULT_WAIT, *, project=None, timing=None, **options):
    args = list(args)
    cwd = Path.cwd()
    if project is not None:
        # Batch cases have an already qualified, private runtime and absolute inputs.
        cwd = project
    elif args and args[0] == "suite":
        cwd = PROJECT
    elif args and args[0] == "regress":
        # The built-in rerun needs the project's helper and field rules.
        # The bundle and optional destination still belong to the caller.
        cwd = PROJECT
        i = 1
        while i < len(args):
            if args[i].startswith("--"):
                if args[i] == "--output" and i+1 < len(args):
                    args[i+1] = str(Path(args[i+1]).absolute())
                i += 2
            else:
                args[i] = str(Path(args[i]).absolute())
                i += 1
    lease = {}
    try:
        with isolation.slot("native", wait, project=project) as lease:
            if lease:
                # Group comparable completions without logging private paths.
                # The batch receipt separately checks all input bytes.
                lease["scenario"] = fingerprint(args)
            # An exclusive comparison owns the queue receipt for the entire
            # batch. Keep the nested execution window without charging it again.
            if timing is not None and not lease:
                timing.update(inherited=True, started_s=time.monotonic())
            if native and project is None:
                managed.require_host(PROJECT)
            lease["result"] = runner.command(["dotnet", dll, "scenario", *args], cwd=cwd,
                                             timeout=timeout, **options).returncode
            return lease["result"]
    finally:
        if timing is not None:
            timing.update({k: lease[k] for k in ("queue_s", "started_s", "ended_s", "run_s") if k in lease})
            if timing.get("inherited"):
                timing["ended_s"] = time.monotonic()
                timing["run_s"] = timing["ended_s"] - timing["started_s"]


def paths(args, prepare_file=None):
    """Pin caller-relative files so a retry works from a different directory."""
    args = args.copy()
    files = []
    pos = 1
    while pos < len(args):
        if args[pos].startswith("--"):
            if args[pos] not in ("--case", "--baseline", "--rules"):
                pos += 2
                continue
            pos += 1
            if pos == len(args):
                raise ValueError(f"Missing value for {args[pos-1]}")
        file = Path(args[pos]).absolute()
        args[pos] = str(prepare_file(file) if prepare_file else file)
        if args[0] == "regress":
            files.extend(file / name for name in ("managed.json", "case.json", "review.json", "failure.json",
                         "original.json", "original.rcm", "baseline.json", "prior.json") if (file / name).exists())
            if (file / "managed.json").is_file():
                for directory in (file, *file.glob("related-*")):
                    files.extend(directory / name for name in ("history.rcm", "checkpoint.rcm", "failure.json",
                                 "divergence.json", "attempt.rcm", "history.txt", "recent.json", "observation-error.json")
                                 if (directory / name).exists())
        else:
            files.append(file)
            if args[0] == "verify" and {"--movement-roster", "--renewal-roster", "--fresh-ai"}.intersection(args):
                reference = Path(str(file) + ".json")
                files.append(reference)
                if prepare_file:
                    prepare_file(reference)
        pos += 1
    return args, sorted(set(files))


def reference(path, target, retry=False):
    """Only a completed, unmodified batch can authorize a comparison or retry."""
    parent = digest(path)
    data = runner.read(path)
    rows = data["results"]
    if not rows or not isinstance(rows, list):
        raise ValueError("Empty reference")
    if data["schema"] == 2:
        build_file = path.parent / "build.json"
        build = runner.read(build_file)
        if (data.get("complete") is not True or data["requested"] != len(rows)
                or data["failures"] != sum(bool(row["status"]) for row in rows)
                or (path.parent / "receipt.sha256").read_text().strip() != parent
                or digest(build_file) != data["build"] or fingerprint(build["source"]) != data["source"]
                or data["target"] != target or build["outputs"].get(target) != data["assembly"]
                or not Path(build["source"]["profile"]["TargetPath"]).is_absolute()
                or not Path(build["source"]["profile"]["TargetPath"]).match(target)):
            raise ValueError("Incomplete, changed or incompatible batch receipt")
        if "workload" in data:
            first = next((r["key"] for r in rows if r["status"]), None)
            if workload(rows) != data["workload"] or first != data.get("firstFailure"):
                raise ValueError("Changed batch workload or failure order")
    elif data["schema"] != 1 or retry or not data.get("revision") or not data.get("stage"):
        raise ValueError("Unknown receipt schema or unsupported historical retry")
    keys = set()
    for row in rows:
        key = row["key"]
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", key) or key.casefold() in keys:
            raise ValueError("Invalid or duplicate reference case")
        keys.add(key.casefold())
        log = path.parent / key / "output.log"
        if (log.is_symlink() or log.parent.is_symlink() or digest(log) != row["log"]
                or type(row["status"]) is not int or type(row["pass_lines"]) is not int):
            raise ValueError(f"Changed log or invalid result for {key}")
        if "simulation" in row and row["simulation"] != simulation(log.parent, row["native"], row["recorded"]):
            raise ValueError(f"Changed simulated histories for {key}")
    if parent != digest(path):
        raise ValueError("Reference changed during validation")
    return parent, rows


def cohort(opts, names, prior=None):
    if opts.retry:
        if opts.keys or opts.plan or opts.compare:
            raise ValueError("--retry takes a prior receipt only")
        rows = [dict(key=r["key"], args=r["args"].copy()) for r in prior if r["status"]]
        if opts.first:
            rows = rows[:1]
    elif opts.plan:
        if opts.keys:
            raise ValueError("Choose suite selectors or --plan")
        rows = toolchain.read(opts.plan)
    else:
        rows = [dict(key=key, args=["suite", key]) for key in opts.keys]
    if not isinstance(rows, list) or not 1 <= len(rows) <= 10000:
        raise ValueError("Expected 1–10000 cases")
    keys, commands = set(), set()
    for row in rows:
        key, args = row["key"], row["args"]
        if set(row) != {"key", "args"} or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,79}", key):
            raise ValueError("Expected one safe key and one command array per case")
        if (not isinstance(args, list) or not args or not all(isinstance(a, str) and a for a in args)
                or args[0] not in ("suite", "verify", "run", "migrate", "regress", "replay", "fork", "record")
                or "--allow-native" in args or "--output" in args):
            raise ValueError(f"Unsupported command or output override for {key}")
        if args[0] != "suite":
            args, _ = paths(args)
            row["args"] = args
        if key.casefold() in keys or tuple(args) in commands:
            raise ValueError(f"Duplicate case or command {key}")
        keys.add(key.casefold())
        commands.add(tuple(args))
        if host_for(args, names) and not opts.allow_native:
            raise ValueError(f"{key} requires a trusted helper. Supply --allow-native 1.")
    if opts.compare:
        if [r["key"] for r in prior] != [r["key"] for r in rows]:
            raise ValueError("Missing, extra, duplicated or reordered cases compared with reference")
        for row, old in zip(rows, prior):
            if old.get("args", ["suite", old["key"]]) != row["args"]:
                raise ValueError(f"Different workload for {row['key']}")
    return rows


def workload(rows):
    return fingerprint([{k: r[k] for k in ("key", "args", "inputs")} for r in rows])


def simulation(folder, native, recorded):
    # .rcm includes the verified authoritative marks. Ignore random filenames
    # and preserve multiplicity. Live hosts draw fresh boards and start slots.
    root = folder / "records"
    files = list(root.glob("simulator/completed/*.rcm"))
    drills = list(root.glob("drill/completed/*.drill"))
    # A comparison of the last few files is not a comparison of the suite.
    # Count every occurrence, even when multiple runs wrote identical bytes.
    declared = 0
    for line in recorded:
        match = re.fullmatch(r"RECORDED .+ (\d+) verified, (\d+) staged", line)
        if not match or int(match[2]) > int(match[1]):
            raise ValueError(f"Invalid recording declaration {line}")
        declared += int(match[1])
    retained = len(files) + len(drills)
    if declared != retained:
        raise ValueError(f"Expected {declared} verified histories, retained {retained}")
    if not native:
        files.extend(drills)
    return dict(count=len(files), sha256=fingerprint(sorted(digest(f) for f in files)))


def freeze(source, target, expected, executable=False):
    """A rebuild in the source tree must never swap code under a running case."""
    if source.is_symlink() or not source.is_file():
        raise ValueError(f"Missing or linked runtime file {source}")
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(source, target)
    target.chmod(0o500 if executable else 0o400)
    if digest(target) != expected:
        raise ValueError(f"Runtime changed during preparation: {source}")


def case_inputs(args):
    return {} if args[0] == "suite" else hashes(paths(args)[1])


def freeze_inputs(row, folder, copies):
    """Share each read-only match or script once. Preserve original paths for retry."""
    args = row["args"]
    if args[0] in ("suite", "regress"):
        # A regression bundle must retain its actual ownership, permissions,
        # links and adjacent evidence for the CLI's provenance checks.
        row["inputs"] = case_inputs(args)
        return args
    row["inputs"] = {}
    def pin(file):
        if file not in copies:
            # The verifier opens the adjacent reference by name. Preserve
            # siblings and keep identically named files from other roots apart.
            target = folder / fingerprint(str(file.parent)) / file.name
            expected = projections.digest(file)
            freeze(file, target, expected)
            copies[file] = target, expected
        target, expected = copies[file]
        row["inputs"][os.path.relpath(file, PROJECT)] = expected
        return target
    return paths(args, pin)[0]


def automatic(args):
    return args[0] == "regress" and len(args) > 1 and (Path(args[1]) / "managed.json").is_file()


def runtime_files(args, names, allow_native):
    """Only the Drill profiles read loose rules. Other suites use compiled data."""
    suite = args[1] if args[0] == "suite" else None
    bundle = automatic(args)
    if host_for(args, names) or bundle and allow_native:
        yield HOST
    # Leave the private bundle's suite resolution to the original verifier.
    if (suite in names and names[suite]["recording"] in ("ManagedDrill", "NativeDrill")
            or bundle and (PROJECT / FIELD_RULES).exists()):
        yield PROJECT / FIELD_RULES


def run_case(dll, row, folder, opts, names, runtime=None, command=None):
    args = (command or row["args"]).copy()
    if args[0] in ("record", "fork"):
        args.extend(["--output", str(folder / "history.rcm")])
    if automatic(args) and opts.allow_native:
        args.extend(["--allow-native", "1"])
    native = host_for(args, names)
    env = {k: v for k, v in os.environ.items() if not k.startswith("CROSSING_") and k != "RIDGE_SEEDS"}
    env["CROSSING_RECORD_DIR"] = str(folder / "records")
    # Each case owns a new directory. Use the recorder's full per-case
    # allowance here, leaving rotation for ordinary sessions unchanged.
    env["CROSSING_RECORD_KEEP"] = "1000"
    log = folder / "output.log"
    started = time.monotonic()
    observed = row.get("inputs", {})
    timing = {}
    with log.open("xb") as stream:
        try:
            with tempfile.TemporaryDirectory(prefix=".work-", dir=folder) as temporary:
                project = Path(temporary)
                env.update(dict.fromkeys(("HOME", "DOTNET_CLI_HOME", "TMPDIR", "TEMP", "TMP",
                                          "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME"), temporary))
                # A server is launched relative to the case. DuelSession asks
                # the OS to bind port zero and uses private pipes and tokens.
                for path, expected in (runtime or {}).items():
                    freeze(path, project / path.relative_to(PROJECT), expected, path == HOST)
                if args[0] == "regress" and case_inputs(row["args"]) != observed:
                    raise ValueError("Inputs changed before the case")
                code = invoke(dll, args, native, opts.timeout, opts.wait, project=project, timing=timing,
                              env=env, stdout=stream, stderr=subprocess.STDOUT)
                if args[0] == "regress" and case_inputs(row["args"]) != observed:
                    raise ValueError("Inputs changed during the case")
        except subprocess.TimeoutExpired:
            code = 124
            stream.write(f"\nERROR check exceeded {opts.timeout:g}s wall bound. Simulation progress unknown.\n".encode())
        except (OSError, ValueError, SystemExit) as exc:
            if isinstance(exc, SystemExit) and not isinstance(exc.code, str):
                raise
            code = 1
            stream.write(f"\nERROR {exc}\n".encode())
    passed, recorded, errors, tail = 0, [], [], []
    with log.open(errors="replace") as lines:
        for line in lines:
            passed += line.startswith("PASS")
            if line.startswith("RECORDED "):
                recorded.append(line.strip())
            if line.startswith(("FAILED", "FAIL ", "ERROR", "Expected", "Unhandled", "Scenario failed.")):
                errors.append(line.strip()[:320])
            if line.strip():
                tail = (tail + [line.strip()[:320]])[-3:]
    if not code and args[0] == "suite" and not passed:
        code = 1
        errors.append("The requested suite produced no passing assertions")
    result = dict(row, inputs=observed, seconds=time.monotonic()-started, timing=timing, status=code, pass_lines=passed,
                  recorded=recorded, log=digest(log), native=native)
    if code:
        result["error"] = (errors or tail or [f"Exited with status {code}"])[0]
        result["bundles"] = sorted({str(p.parent) for p in folder.rglob("*.json")
                                    if p.name in ("case.json", "review.json", "rerun.json", "failure.json")})
    elif args[0] in ("replay", "verify", "record", "fork"):
        result["outcome"] = result["log"]
    elif args[0] == "suite":
        try:
            result["simulation"] = simulation(folder, native, recorded)
        except ValueError as error:
            result.update(status=1, error=str(error))
    else:
        for baseline in folder.glob("records/regressions/*/baseline.json"):
            state = runner.read(baseline)
            result["outcome"] = {k: state[k] for k in ("first", "last", "final", "assertions", "evidence")}
    return result


def submit(item):
    dll, row, out, opts, names, runtime, command = item
    folder = out / row["key"]
    folder.mkdir(mode=0o700)
    return run_case(dll, row, folder, opts, names, runtime, command)


def submission_order(rows, names, width, prior=None):
    """Start long independent cases early. Positions in the plan never change."""
    order = list(range(len(rows)))
    if width == 1 or width >= len(rows):
        return order
    # A comparison has an ordered, verified cohort. Ignore queue time and
    # only use timings for dispatch, never for outcome or coverage checks.
    if prior:
        times = [row["timing"].get("run_s") if isinstance(row.get("timing"), dict) else None for row in prior]
        if len(times) == len(rows) and all(type(t) in (int, float) and 0 < t < math.inf for t in times):
            return sorted(order, key=times.__getitem__, reverse=True)
    # The full profile's longest cases operate live hosts. Use the registered
    # policy instead of copying the suite names or timings into this runner.
    def live(index):
        args = rows[index]["args"]
        return args[0] == "suite" and names[args[1]]["recording"] == "Host"
    return sorted(order, key=live, reverse=True)


def execute(items, rows, status, receipt, prior, start, order=None, *, schedule=None):
    """Persist completed cases in planned order even on an interrupted run."""
    if order is None:
        order = list(range(len(rows)))
    results = {}
    prefix = 0
    # The check dispatcher can schedule this same frozen batch in phases
    # alongside other providers. Only this loop accepts and publishes cases.
    if schedule:
        ordered = zip((rows[i]["key"] for i in order), items, strict=True)
        completed = schedule(ordered, status["jobs"])
    else:
        completed = submissions.completed(submit, items, status["jobs"])
    for position, result in completed:
        if type(position) is not int or not 0 <= position < len(order):
            raise ValueError("Unexpected submission position")
        i = order[position]
        if (i in results
                or type(result["status"]) is not int or type(result["pass_lines"]) is not int
                or any(result[k] != v for k, v in rows[i].items())
                or result["args"][0] == "suite" and not result["status"] and result["pass_lines"] < 1):
            raise ValueError("Duplicate, unexpected or substituted case result")
        if prior:
            for field in ("status", "pass_lines", "recorded", "inputs", "outcome", "simulation"):
                if field in prior[i] and result.get(field) != prior[i][field]:
                    result.setdefault("error", f"{field} differs from reference")
                    result["status"] = result["status"] or 1
        results[i] = result
        status["results"] = [results[k] for k in sorted(results)]
        # --first always means the first failed selector, not the fastest one.
        while prefix in results:
            row = results[prefix]
            if row["status"] and "firstFailure" not in status:
                status.update(firstFailure=row["key"], firstFailureSeconds=time.monotonic()-start)
                log = receipt.parent / row["key"] / "output.log"
                print(f"First failure {row['key']}: {row['error']}\n{log}", file=sys.stderr)
            prefix += 1
        atomic(receipt, status)
        print(result["key"], result["status"], result["pass_lines"], flush=True)
    if prefix != len(rows) or workload(status["results"]) != status["workload"]:
        raise ValueError("Incomplete batch workload")
    return status["results"]


def batch(argv, *, schedule=None, registry=discovery.suites):
    parser = argparse.ArgumentParser(prog="Tools/scenario.sh batch", description=__doc__)
    parser.add_argument("--out", required=True, type=Path, help="New private results directory")
    parser.add_argument("--plan", type=Path, help="JSON array of {key, args} scenario commands")
    parser.add_argument("--retry", type=Path, help="Run failed commands from this receipt")
    parser.add_argument("--first", action="store_true", help="Retry only the first failure")
    parser.add_argument("--compare", type=Path, help="Verify the same ordered cohort and outcomes")
    parser.add_argument("--allow-native", type=int, choices=(0, 1), default=0)
    parser.add_argument("--no-build", action="store_true", help="Reject a stale or absent build")
    parser.add_argument("--jobs", type=submissions.jobs, help="Maximum concurrent submissions. Use 1 for serial order.")
    parser.add_argument("--timeout", type=float, default=3600, help="Wall seconds per command")
    submissions.add_wait(parser)
    parser.add_argument("keys", nargs="*")
    opts = parser.parse_args(argv)
    if not 0 < opts.timeout <= 86400 or opts.first and not opts.retry:
        parser.error("Invalid timeout or --first without --retry")
    with isolation.output_producer("scenario-batch", opts.out) as owner:
        owner["result"] = _batch(opts, schedule=schedule, registry=registry)
        return owner["result"]


def _batch(opts, *, schedule, registry):
    isolation.require_counter_access("native")
    start = time.monotonic()
    out = opts.out.resolve()
    out.mkdir(mode=0o700, parents=True, exist_ok=False)
    with tempfile.TemporaryDirectory(prefix=".runtime-", dir=out) as temporary:
        runtime = Path(temporary) / "checks"
        with prepare(opts.no_build, wait=opts.wait) as (dll, build):
            build["harness"] = harness()
            build["catalogue"] = projections.check(PROJECT)[0]
            for name, expected in build["outputs"].items():
                file = PROJECT / name
                freeze(file, runtime / file.relative_to(dll.parent), expected)
            frozen = runtime / dll.name
            names, _ = registry(frozen)
        return run_batch(opts, start, out, dll, build, frozen, names, schedule=schedule)


def run_batch(opts, start, out, dll, build, frozen, names, *, schedule):
    target = str(dll.relative_to(PROJECT))
    source = opts.retry or opts.compare
    parent, prior = reference(source, target, bool(opts.retry)) if source else (None, None)
    plan = digest(opts.plan) if opts.plan else None
    rows = cohort(opts, names, prior)
    copies = {}
    commands = [freeze_inputs(row, frozen.parent.parent / "inputs", copies) for row in rows]
    required = {r["key"]: tuple(runtime_files(r["args"], names, opts.allow_native)) for r in rows}
    runtime = {file for files in required.values() for file in files}
    if HOST in runtime:
        managed.require_host(PROJECT)
    build["runtime"] = hashes(runtime)
    pinned = {file: build["runtime"][str(file.relative_to(PROJECT))] for file in runtime}
    atomic(out / "build.json", build)
    receipt = out / "receipt.json"
    status = dict(schema=2, source=fingerprint(build["source"]), assembly=digest(frozen), target=target,
                  harness=digest(Path(__file__)), build=digest(out / "build.json"), builds=build["builds"],
                  setupSeconds=time.monotonic()-start, wait=opts.wait, requested=len(rows), results=[], complete=False,
                  workload=workload(rows), jobs=min(len(rows), submissions.width(opts.jobs, "native")))
    if source:
        mode = "compare" if opts.compare else "retry-first" if opts.first else "retry-all"
        status["prior"] = dict(path=str(source.resolve()), sha256=parent, mode=mode)
    if HOST in runtime:
        status["host"] = pinned[HOST]
    atomic(receipt, status)
    comparison = prior if opts.compare else None
    order = submission_order(rows, names, status["jobs"], comparison)
    items = ((frozen, rows[i], out, opts, names, {p: pinned[p] for p in required[rows[i]["key"]]}, commands[i])
             for i in order)
    results = execute(items, rows, status, receipt, comparison, start, order, schedule=schedule)
    if HOST in runtime:
        managed.require_host(PROJECT)
    if (inputs() != build["source"] or siblings(dll) != build["outputs"] or harness() != build["harness"]
            or projections.check(PROJECT)[0] != build["catalogue"]
            or source and parent != digest(source)
            or opts.plan and plan != digest(opts.plan)
            or digest(out / "build.json") != status["build"]
            or hashes(runtime) != build["runtime"]
            or any(projections.digest(file) != expected or projections.digest(copy) != expected
                   for file, (copy, expected) in copies.items())
            or any(digest(frozen.parent / (PROJECT / name).relative_to(dll.parent)) != expected
                   for name, expected in build["outputs"].items())
            or any(row["args"][0] == "regress" and case_inputs(row["args"]) != row["inputs"]
                   or "simulation" in row and row["simulation"] != simulation(out / row["key"], row["native"], row["recorded"])
                   or digest(out / row["key"] / "output.log") != row["log"] for row in results)):
        raise ValueError("Source, input, log, profile or binary changed during batch. Results remain unsealed.")
    status.update(complete=True, seconds=time.monotonic()-start,
                  failures=sum(bool(r["status"]) for r in results))
    atomic(receipt, status)
    (out / "receipt.sha256").write_text(digest(receipt) + "\n")
    # An admission failure can leave deliberate partial evidence. Offer a
    # retry command only for a complete, sealed batch.
    if "firstFailure" in status:
        print(f"Tools/scenario.sh batch --retry {shlex.quote(str(receipt))} --first --out NEW_FOLDER",
              file=sys.stderr)
        if next(row for row in results if row["key"] == status["firstFailure"])["native"]:
            print("This retry needs --allow-native 1. Review the local host and bundle before granting trust.",
                  file=sys.stderr)
    print(f"{len(results)} cases, {status['failures']} failed, {build['builds']} builds. {receipt}")
    return int(status["failures"] != 0)


def main(argv):
    os.umask(0o077)
    if argv[:1] == ["batch"]:
        return batch(argv[1:])
    command_help = len(argv) == 2 and argv[1] in ("--help", "-h")
    if not argv or argv[0] in ("help", "--help", "-h") or command_help:
        # Keep a single usage string and make help work before the first SDK build.
        text = (TESTS / "ScenarioCommand.cs").read_text()
        usage = re.search(r'const string Usage = @"((?:""|[^"])*)";', text)
        if not usage:
            raise ValueError("ScenarioCommand.Usage is missing")
        if command_help and argv[0] not in re.findall(r"^(?:Tools/scenario\.sh | +)([a-z][a-z-]*)\b", usage[1], re.M):
            raise ValueError(f"Unknown scenario command {argv[0]}")
        print(usage[1].replace('""', '"'))
        print("Tools/scenario.sh batch --out NEW_FOLDER [--jobs N] [--compare RECEIPT] SUITE... (batch --help for options)")
        return 0
    with isolation.producer("scenario", PROJECT) as owner:
        if argv[0] == "suite":
            isolation.require_counter_access("native")
        with prepare() as (dll, _):
            names = discovery.suites(dll)[0] if argv[:1] == ["suite"] else {}
        code = invoke(dll, argv, host_for(argv, names))
        owner["result"] = code if code >= 0 else 128-code
        return owner["result"]


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        sys.exit(f"Scenario failed. {exc}")
