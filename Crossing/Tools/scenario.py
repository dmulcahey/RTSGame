"""Prepare one Checks build and run bounded, independent scenario commands."""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import sys
import time

PROJECT = Path(__file__).resolve().parents[1]
TESTS = PROJECT / "Tests"
CHECKS = TESTS / "Checks.csproj"
HOST = PROJECT / "Builds/Host/CrossingServer"
sys.path.insert(0, str(PROJECT / "Diagnostics"))
sys.path.insert(0, str(PROJECT.parent / "benchmark"))
import discovery
import isolation
import runner
import projections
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
    return hashes([Path(__file__), PROJECT / "Tools/scenario.sh", Path(isolation.__file__),
                   *(PROJECT / "Diagnostics" / name for name in
                     ("runner.py", "batch.py", "discovery.py", "coverage_registry.py", "registry.json"))])


def inputs():
    # Ask MSBuild for its expanded item set. A changed glob or imported
    # CheckSources.props must invalidate a build even when timestamps match.
    result = runner.command(["dotnet", "msbuild", CHECKS, "-nologo", "-p:Configuration=Release",
        "-getProperty:TargetPath,Configuration,TargetFramework,NETCoreSdkVersion,DefineConstants,LangVersion",
        "-getItem:Compile,EmbeddedResource,AdditionalFiles,Analyzer,ProjectReference,PackageReference"],
        cwd=PROJECT, timeout=60, stdout=subprocess.PIPE)
    result.check_returncode()
    data = json.loads(result.stdout)
    items = data["Items"]
    if items.pop("ProjectReference") or items.pop("PackageReference"):
        raise ValueError("Checks gained an external dependency. Extend validation before reusing this build.")
    files = {CHECKS, *(Path(i["FullPath"]) for group in items.values() for i in group)}
    for folder in (TESTS, PROJECT, PROJECT.parent):
        for pattern in ("*.props", "*.targets", "global.json", ".editorconfig"):
            files.update(folder.glob(pattern))
    # Validate the catalogue as a whole, but compile Checks only against its
    # actual generated inputs. A gun trim cannot change a headless assembly.
    proof, _ = projections.check(PROJECT)
    for output, row in proof['outputs'].items():
        if "tests" in row['consumers'] and PROJECT.parent / output not in files:
            raise ValueError(f"Checks is missing its projected dependency {output}")
    return dict(profile=data["Properties"], files=hashes(files))


def siblings(assembly):
    paths = {p for p in assembly.parent.rglob("*") if p.is_file() or p.is_symlink()}
    required = {assembly.with_suffix(ext) for ext in (".dll", ".deps.json", ".runtimeconfig.json")}
    if not required <= paths:
        raise ValueError("Missing Checks assembly or runtime dependencies")
    return hashes(paths)


def prepare(no_build=False):
    start = time.monotonic()
    obj = TESTS / "obj"
    obj.mkdir(exist_ok=True)
    stamp = obj / "scenario-build.json"
    with (obj / "scenario-build.lock").open("a+") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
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
            runner.command(["dotnet", "build", CHECKS, "-c", "Release", "--disable-build-servers",
                            "-p:NuGetAudit=false", "-t:Rebuild", "-v:q"],
                           cwd=PROJECT, timeout=300, stdout=sys.stderr).check_returncode()
            if source != inputs():
                raise ValueError("Checks sources changed during build")
            old = dict(source=source, outputs=siblings(dll))
            atomic(stamp, old)
    return dll, dict(**old, builds=int(not reusable), setupSeconds=time.monotonic()-start)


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


def invoke(dll, args, native, timeout=3600, wait=0, **options):
    args = list(args)
    cwd = Path.cwd()
    if args and args[0] == "suite":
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
    with isolation.slot("native" if native else "managed", wait):
        return runner.command(["dotnet", dll, "scenario", *args], cwd=cwd,
                              timeout=timeout, **options).returncode


def paths(args):
    """Pin caller-relative files so a retry works from a different directory."""
    args = args.copy()
    files = []
    pos = 1
    while pos < len(args):
        if args[pos].startswith("--"):
            if args[pos] not in ("--case", "--baseline"):
                pos += 2
                continue
            pos += 1
            if pos == len(args):
                raise ValueError(f"Missing value for {args[pos-1]}")
        file = Path(args[pos]).absolute()
        args[pos] = str(file)
        if args[0] == "regress":
            files.extend(file / name for name in ("managed.json", "case.json", "review.json", "failure.json",
                         "original.json", "original.rcm", "baseline.json", "prior.json") if (file / name).exists())
        else:
            files.append(file)
        pos += 1
    return args, files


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
        rows = json.loads(opts.plan.read_text())
    else:
        rows = []
        for key in opts.keys:
            host_for(["suite", key], names)
            name = names[key]["key"]
            rows.append(dict(key=name, args=["suite", name]))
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
        if args[0] == "suite":
            host_for(args, names)
            args[1] = names[args[1]]["key"]
        else:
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


def run_case(dll, row, folder, opts, names):
    args = row["args"].copy()
    if args[0] in ("record", "fork"):
        args.extend(["--output", str(folder / "history.rcm")])
    if args[0] == "regress" and opts.allow_native and len(args) > 1 and (Path(args[1]) / "managed.json").is_file():
        args.extend(["--allow-native", "1"])
    native = host_for(args, names)
    env = {k: v for k, v in os.environ.items() if not k.startswith("CROSSING_") and k != "RIDGE_SEEDS"}
    env["CROSSING_RECORD_DIR"] = str(folder / "records")
    log = folder / "output.log"
    started = time.monotonic()
    observed = {}
    with log.open("xb") as stream:
        try:
            files = paths(row["args"])[1] if args[0] != "suite" else []
            observed = hashes(files)
            code = invoke(dll, args, native, opts.timeout, opts.wait, env=env,
                          stdout=stream, stderr=subprocess.STDOUT)
            if observed != hashes(files):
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
    result = dict(**row, inputs=observed, seconds=time.monotonic()-started, status=code, pass_lines=passed,
                  recorded=recorded, log=digest(log), native=native)
    if code:
        result["error"] = (errors or tail or [f"Exited with status {code}"])[0]
        result["bundles"] = sorted({str(p.parent) for p in folder.rglob("*.json")
                                    if p.name in ("case.json", "review.json", "rerun.json", "failure.json")})
    elif args[0] in ("replay", "verify", "record", "fork"):
        result["outcome"] = result["log"]
    else:
        for baseline in folder.glob("records/regressions/*/baseline.json"):
            state = runner.read(baseline)
            result["outcome"] = {k: state[k] for k in ("first", "last", "final", "assertions", "evidence")}
    return result


def batch(argv):
    parser = argparse.ArgumentParser(prog="Tools/scenario.sh batch", description=__doc__)
    parser.add_argument("--out", required=True, type=Path, help="New private results directory")
    parser.add_argument("--plan", type=Path, help="JSON array of {key, args} scenario commands")
    parser.add_argument("--retry", type=Path, help="Run failed commands from this receipt")
    parser.add_argument("--first", action="store_true", help="Retry only the first failure")
    parser.add_argument("--compare", type=Path, help="Verify the same ordered cohort and outcomes")
    parser.add_argument("--allow-native", type=int, choices=(0, 1), default=0)
    parser.add_argument("--no-build", action="store_true", help="Reject a stale or absent build")
    parser.add_argument("--timeout", type=float, default=3600, help="Wall seconds per command")
    parser.add_argument("--wait", type=float, default=0, help="Maximum native slot wait in seconds")
    parser.add_argument("keys", nargs="*")
    opts = parser.parse_args(argv)
    if (not 0 < opts.timeout <= 86400 or not 0 <= opts.wait <= 86400 or opts.first and not opts.retry):
        parser.error("Invalid timeout, wait or --first without --retry")
    start = time.monotonic()
    out = opts.out.resolve()
    out.mkdir(mode=0o700, parents=True, exist_ok=False)
    dll, build = prepare(opts.no_build)
    build["harness"] = harness()
    build["catalogue"] = projections.check(PROJECT)[0]
    atomic(out / "build.json", build)
    names, _ = discovery.suites(dll)
    target = str(dll.relative_to(PROJECT))
    source = opts.retry or opts.compare
    parent, prior = reference(source, target, bool(opts.retry)) if source else (None, None)
    rows = cohort(opts, names, prior)
    results = []
    receipt = out / "receipt.json"
    status = dict(schema=2, source=fingerprint(build["source"]), assembly=digest(dll), target=target,
                  harness=digest(Path(__file__)), build=digest(out / "build.json"), builds=build["builds"],
                  setupSeconds=time.monotonic()-start, requested=len(rows), results=results, complete=False)
    if source:
        mode = "compare" if opts.compare else "retry-first" if opts.first else "retry-all"
        status["prior"] = dict(path=str(source.resolve()), sha256=parent, mode=mode)
    if any(host_for(r["args"], names) or r["args"][0] == "regress" and opts.allow_native for r in rows):
        if HOST.exists():
            status["host"] = digest(HOST)
    atomic(receipt, status)
    for i, row in enumerate(rows):
        if siblings(dll) != build["outputs"] or "host" in status and digest(HOST) != status["host"]:
            raise ValueError("Build output changed during batch")
        folder = out / row["key"]
        folder.mkdir(mode=0o700)
        result = run_case(dll, row, folder, opts, names)
        if opts.compare:
            for field in ("status", "pass_lines", "recorded", "inputs", "outcome"):
                if field in prior[i] and result.get(field) != prior[i][field]:
                    result.setdefault("error", f"{field} differs from reference")
                    result["status"] = result["status"] or 1
        results.append(result)
        if result["status"] and "firstFailure" not in status:
            status.update(firstFailure=row["key"], firstFailureSeconds=time.monotonic()-start)
            print(f"First failure {row['key']}: {result['error']}\n{folder / 'output.log'}", file=sys.stderr)
            print(f"Tools/scenario.sh batch --retry {shlex.quote(str(receipt))} --first --out NEW_FOLDER",
                  file=sys.stderr)
            if result["native"]:
                print("This retry needs --allow-native 1. Review the local host and bundle before granting trust.",
                      file=sys.stderr)
        atomic(receipt, status)
        print(row["key"], result["status"], result["pass_lines"], flush=True)
    if (inputs() != build["source"] or siblings(dll) != build["outputs"] or harness() != build["harness"]
            or projections.check(PROJECT)[0] != build["catalogue"]
            or source and parent != digest(source)
            or "host" in status and digest(HOST) != status["host"]):
        raise ValueError("Source, profile or binary changed during batch. Results remain unsealed.")
    status.update(complete=True, seconds=time.monotonic()-start,
                  failures=sum(bool(r["status"]) for r in results))
    atomic(receipt, status)
    (out / "receipt.sha256").write_text(digest(receipt) + "\n")
    print(f"{len(results)} cases, {status['failures']} failed, {build['builds']} builds. {receipt}")
    return int(status["failures"] != 0)


def main(argv):
    os.umask(0o077)
    if argv[:1] == ["batch"]:
        return batch(argv[1:])
    if not argv or argv[0] in ("help", "--help", "-h"):
        # Keep a single usage string and make help work before the first SDK build.
        text = (TESTS / "ScenarioCommand.cs").read_text()
        usage = re.search(r'const string Usage = @"((?:""|[^"])*)";', text)
        if not usage:
            raise ValueError("ScenarioCommand.Usage is missing")
        print(usage[1].replace('""', '"'))
        print("Tools/scenario.sh batch --out NEW_FOLDER [--compare RECEIPT] SUITE... (batch --help for options)")
        return 0
    dll, _ = prepare()
    names = discovery.suites(dll)[0] if argv[:1] == ["suite"] else {}
    code = invoke(dll, argv, host_for(argv, names))
    return code if code >= 0 else 128-code


if __name__ == "__main__":
    try:
        sys.exit(main(sys.argv[1:]))
    except (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError) as exc:
        sys.exit(f"Scenario failed. {exc}")
