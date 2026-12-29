"""Run independent, serial Watch matches and replay representative findings."""
import argparse
import gzip
import hashlib
import math
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

import baseline
import discovery
import runner

DEFAULTS = dict(seed=68231, ticks=54000, speed=0, interval=900, timeout=10, limit=3600,
                replay_top=3, keep="all")


def starts_per_bank(worker):
    dll = worker.with_suffix(".dll")
    dotnet = shutil.which("dotnet")
    launch = [dotnet, str(dll)] if dotnet and worker.with_suffix(".runtimeconfig.json").exists() else [str(worker)]
    return int(subprocess.check_output([*launch, "--starts-per-bank"], text=True, timeout=15))


def atomic(path, record):
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as stream:
        temp = Path(stream.name)
    runner.save(temp, record)
    temp.replace(path)


def validate(options):
    if not 1 <= options["count"] <= 10000 or not 0 <= options["seed"] < 2**31:
        raise ValueError("Choose 1–10000 matches and a nonnegative 31-bit seed")
    if not (1 <= options["ticks"] <= 216000 and 1 <= options["interval"] <= 1800
            and 0 <= options["speed"] <= 10 and 0 <= options["replay_top"] <= 10000
            and options["keep"] in ("all", "compact")
            and all(0 < options[k] and math.isfinite(options[k]) for k in ("limit", "timeout"))):
        raise ValueError("Invalid batch parameters")


def inputs(options, starts_per_bank):
    """Swap factions on each survey. An odd count ends with one unpaired survey."""
    validate(options)
    if type(starts_per_bank) is not int or starts_per_bank < 1:
        raise ValueError("Invalid starting districts")
    cases = []
    for index in range(options["count"]):
        pair, swap = divmod(index, 2)
        seed = (options["seed"] + pair * 104729) % (2**31)
        cycle, starts = divmod(pair, starts_per_bank**2)
        cases.append(dict(seed=seed, compact=(cycle + starts) % 2, starts=starts,
                          west=1-swap, speed=options["speed"], interval=options["interval"],
                          ticks=options["ticks"], pace=1, audit=1))
    return cases


def digest(path):
    checksum = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            checksum.update(chunk)
    return checksum.hexdigest()


def attempt(worker, plan, slot, case, replay=None, *, purpose="local", reuse_only=False):
    """Only an atomically sealed run is reusable. Never overwrite an interrupted attempt."""
    if runner.identity(worker) != plan["sha256"]:
        raise ValueError("Worker changed since planning")
    marker = slot / "complete.json"
    args = [part for key, value in case.items() for part in ("--" + key, str(value))]
    if marker.exists():
        receipt = runner.read(marker)
        path = slot / f"{receipt['attempt']:03d}"
        for key in ("case", "result"):
            if key in receipt and receipt[key] != digest(path / (key + ".json")):
                raise ValueError(f"Changed {key} in {path}")
        if receipt["report"] != digest(path / "report.json"):
            raise ValueError(f"Report changed in {path}")
    else:
        if reuse_only:
            raise ValueError("Missing completed evidence. A long retry requires --purpose official")
        number = 1
        while (slot / f"{number:03d}").exists():
            number += 1
        path = slot / f"{number:03d}"
        options = plan["options"]
        extra = (["--replay", str(replay)] if replay else
                 ["--timeout", str(options["timeout"]), "--limit", str(options["limit"]), "--", *args])
        runner.main(["--purpose", purpose, "--worker", str(worker), "--out", str(path), *extra])
    manifest = runner.read(path / "manifest.json")
    report = runner.read(path / "report.json")
    if (manifest["args"] != args or manifest["sha256"] != plan["sha256"] or
            manifest["timeout"] != plan["options"]["timeout"] or manifest["limit"] != plan["options"]["limit"] or
            (replay and report.get("replayedFrom") != str(replay))):
        raise ValueError(f"Case no longer matches the plan in {path}")
    for key, name in (("auditHash", "audit.json"), ("coverageHash", "coverage.json")):
        if key in report and digest(path / name) != report[key]:
            raise ValueError(f"Changed {name} in {path}")
    if not marker.exists():
        seal = dict(attempt=number, report=digest(path / "report.json"))
        for name in ("case", "result"):
            if (path / (name + ".json")).exists():
                seal[name] = digest(path / (name + ".json"))
        if report["status"] == "passed" and (path / "checkpoints.jsonl").exists():
            seal["trace"] = digest(path / "checkpoints.jsonl")
        atomic(marker, seal)
    return path, report


def compact(path):
    """Losslessly retain bulky clean traces. Leave incidents and leads untouched."""
    report = runner.read(path / "report.json")
    if report["status"] != "passed" or report.get("leadCount") != 0:
        return
    for name in ("checkpoints.jsonl", "recent.json", "worker.log"):
        src = path / name
        if not src.is_file() or src.is_symlink() or src.stat().st_size < 1024:
            continue
        target = path / (name + ".gz")
        with tempfile.NamedTemporaryFile(dir=path, delete=False) as stream:
            temp = Path(stream.name)
            with gzip.GzipFile(fileobj=stream, mode="wb", compresslevel=3) as archive, src.open("rb") as source:
                shutil.copyfileobj(source, archive)
        if temp.stat().st_size < src.stat().st_size:
            temp.replace(target)
            src.unlink()
        else:
            temp.unlink()


def execute(root, worker, plan, *, purpose="local", reuse_only=False):
    """Recheck finished evidence through the same analysis without starting a worker."""
    completed = []
    failures = 0
    for i, case in enumerate(plan["cases"], 1):
        path, report = attempt(worker, plan, root / "cases" / f"{i:06d}", case,
                               purpose=purpose, reuse_only=reuse_only)
        completed.append(path)
        failures += report["status"] in ("invalid", "incomplete")
        if not reuse_only:
            atomic(root / "progress.json", dict(completed=i, requested=len(plan["cases"]), phase="collect"))
    groups = discovery.analyze(root, completed, plan.get("reference"))
    representatives = dict(zip((str(p.relative_to(root)) for p in completed), plan["cases"]))
    repeats = {}
    queue = [g["case"] for g in groups]
    collection = root / "collection.json"
    if collection.exists():
        queue.extend(discovery.population_cases(runner.read(collection)))
    for key in queue:
        if len(repeats) >= plan["options"]["replay_top"]:
            break
        if key in repeats:
            continue
        case = representatives[key]
        original = root / key
        if runner.read(original / "report.json")["status"] not in ("passed", "incident"):
            continue
        path, report = attempt(worker, plan, root / "replays" / original.parent.name, case, original,
                               purpose=purpose, reuse_only=reuse_only)
        repeats[key] = str(path.relative_to(root))
        failures += not report.get("reproduced", False)
        if not reuse_only:
            atomic(root / "replays.json", repeats)
    if reuse_only:
        stored = runner.read(root / "replays.json") if (root / "replays.json").exists() else {}
        if stored != repeats:
            raise ValueError("Changed retained replay list")
    mismatches = discovery.finish(root, groups, repeats, plan.get("reference"))
    if not failures and (mismatches or any(g.get("result") == "mismatch" for g in groups)):
        failures += 1
    if not reuse_only and plan["options"]["keep"] == "compact":
        protected = set(queue)
        for path in completed:
            if str(path.relative_to(root)) not in protected:
                compact(path)
    atomic(root / "progress.json", dict(completed=len(completed), requested=len(plan["cases"]),
                                        phase="finished", repeats=len(repeats), failures=failures))
    return 1 if failures else 0


def main(argv=None, *, mode=None):
    import scenario
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False,
                                     epilog="Use --count for a new batch. Repeat any official purpose on --resume.")
    scenario.purpose_options(parser)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--baseline", type=Path, help="Completed natural reference batch, absolute path")
    parser.add_argument("--resume", action="store_true")
    for name in ("count", *DEFAULTS):
        kind = str if name == "keep" else float if name in ("limit", "timeout") else int
        parser.add_argument("--" + name.replace("_", "-"), type=kind,
                            help=f"Default {DEFAULTS[name]}" if name in DEFAULTS else "Matches (1–10000)",
                            choices=("compact", "all") if name == "keep" else None)
    opts = parser.parse_args(argv)
    scenario.parse_purpose(opts)
    if not opts.out.is_absolute() or not opts.worker.is_absolute():
        parser.error("Use absolute worker and output paths")
    root = opts.out.resolve()
    supplied = {k: v for k, v in vars(opts).items() if k in ("count", *DEFAULTS) and v is not None}
    if opts.resume:
        if supplied or opts.baseline:
            parser.error("Resume uses the saved options")
        plan = runner.read(root / "plan.json")
        if plan["version"] != 1 or plan["cases"] != inputs(plan["options"], plan["startsPerBank"]):
            raise ValueError("Invalid batch plan")
        options = plan["options"]
        if (root / "progress.json").exists():
            progress = runner.read(root / "progress.json")
            if progress["phase"] == "finished":
                return execute(root, opts.worker.resolve(strict=True), plan, reuse_only=True)
    else:
        if "count" not in supplied:
            parser.error("Supply --count or --resume")
        options = {**DEFAULTS, **supplied}
        validate(options)
    ticks = options["ticks"] * (options["count"] + min(options["count"], options["replay_top"]))
    with runner.admission(mode, opts.purpose, ticks, original=plan if opts.resume else None) as source:
        worker = opts.worker.resolve(strict=True)
        if opts.resume:
            return execute(root, worker, plan, purpose=opts.purpose)
        starts = starts_per_bank(worker)
        plan = dict(version=1, sha256=runner.identity(worker), options=options,
                    purpose=opts.purpose, releaseSource=source, startsPerBank=starts, cases=inputs(options, starts))
        if opts.baseline:
            if not opts.baseline.is_absolute():
                parser.error("Use an absolute baseline path")
            plan["reference"] = baseline.load(opts.baseline.resolve(strict=True))
        root.mkdir(parents=True, exist_ok=False)
        atomic(root / "plan.json", plan)
        return execute(root, worker, plan, purpose=opts.purpose)


if __name__ == "__main__":
    sys.exit(runner.launch("batch", main))
