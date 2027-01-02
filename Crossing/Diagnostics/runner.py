"""Supervise one diagnostic worker. Replay only trusted local case directories."""
import argparse
from contextlib import contextmanager, nullcontext
from contextvars import ContextVar
import hashlib
import json
import math
import os
import platform
import shutil
import stat
import subprocess
import sys
import threading
import time
from pathlib import Path
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "benchmark"))
import isolation
sys.path.append(str(Path(__file__).resolve().parents[1] / "Tools"))
import watch_stops as stops
from workspace import relative


# Reuse one verified source lease for nested cases. Even nested invocations
# must supply the purpose explicitly. Saved plans and manifests never grant it.
_sealed = ContextVar("diagnostic_source", default=None)
_UNSEALED = object()


def launch(mode, entry):
    try:
        wrapper = os.environ.pop("CROSSING_DIAGNOSTIC_WRAPPER", "") == "1"
        if not wrapper and sys.argv[1:] not in (["-h"], ["--help"]):
            if not os.getenv("MERIDIAN_OWNER"):
                sys.exit(f"Use benchmark/run-comparison.sh --{mode}")
            isolation.owned("measure")
        return entry(mode=mode)
    except (OSError, KeyError, ValueError, TypeError, subprocess.SubprocessError) as error:
        sys.exit(str(error))


@contextmanager
def admission(mode, purpose, ticks, *, original=None):
    """Validate the resolved workload before the wait and again inside the measurement lease."""
    import scenario
    scenario.require_duration(purpose, ticks)
    reuse = _sealed.get() if purpose == "official" else None
    with (nullcontext(reuse) if reuse else scenario.release_source(purpose)) as source:
        if original is not None and ticks > scenario.FOCUSED_TICKS and original.get("releaseSource") != source:
            raise ValueError("Long resume needs the original sealed release inputs")
        if mode:
            if not os.getenv("MERIDIAN_OWNER") or os.getenv("MERIDIAN_OWNER") == os.getenv("MERIDIAN_WORKLOAD_PID"):
                os.environ.pop("MERIDIAN_WORKLOAD_PID", None)
                wrapper = Path(__file__).resolve().parents[2] / "benchmark/run-comparison.sh"
                sys.exit(isolation.main(["--resource", "measure", "--wait", "1800", str(wrapper),
                                         "--" + mode, *sys.argv[1:]]))
            isolation.owned("measure")
            isolation.check(mode + "-start")
        token = _sealed.set(source)
        try:
            yield source
        finally:
            _sealed.reset(token)
            if mode:
                isolation.check(mode + "-exit")


def survey_stamp(case):
    """Probe records the full production blueprint. The folded label alone can collide."""
    board = case.get("board")
    prefix, _, stamp = board.rpartition(",") if isinstance(board, str) else ("", "", "")
    if not prefix:
        raise ValueError("Missing stamped survey blueprint")
    if stops.survey_code(stamp) != case.get("code"):
        raise ValueError("Inconsistent survey blueprint and label")
    return stamp


def identity(worker):
    # A framework-dependent .NET apphost can stay unchanged when its code changes.
    files = [worker, worker.with_suffix(".dll"), worker.with_suffix(".runtimeconfig.json"),
             worker.with_suffix(".deps.json")]
    return {p.name: hashlib.sha256(p.read_bytes()).hexdigest() for p in files if p.is_file()}


def save(path, record):
    path.write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")


class OutputDirectory:
    def __init__(self, path, fd):
        self.path = path
        self.fd = fd
        self.identity = os.fstat(fd)

    def check(self):
        if (self.path.resolve() != self.path or
                not os.path.samestat(self.identity, self.path.lstat())):
            raise ValueError(f"Changed diagnostic output directory {self.path}")

    def entry(self, name):
        if "/" in relative(name):
            raise ValueError(f"Expected an output name, received {name}")
        try:
            info = os.stat(name, dir_fd=self.fd, follow_symlinks=False)
        except FileNotFoundError:
            return None
        if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
            raise ValueError(f"Link in or invalid diagnostic output {self.path / name}")
        return info

    def write(self, name, write):
        self.check()
        previous = self.entry(name)
        temporary = ".diagnostic-" + uuid4().hex
        flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW
        fd = os.open(temporary, flags, 0o600, dir_fd=self.fd)
        staged = os.fstat(fd)
        try:
            with os.fdopen(fd, "wb") as stream:
                if write(stream) is False:
                    return False
            self.check()
            current = self.entry(temporary)
            if current is None or not os.path.samestat(current, staged) or self.entry(name) != previous:
                raise ValueError(f"Changed diagnostic output {self.path / name}")
            os.replace(temporary, name, src_dir_fd=self.fd, dst_dir_fd=self.fd)
            self.check()
            return True
        finally:
            try:
                current = os.stat(temporary, dir_fd=self.fd, follow_symlinks=False)
            except FileNotFoundError:
                pass
            else:
                if os.path.samestat(current, staged):
                    os.unlink(temporary, dir_fd=self.fd)

    def publish(self, name, text):
        self.write(name, lambda stream: stream.write(text.encode("utf-8")))

    def save(self, name, record):
        self.publish(name, json.dumps(record, indent=2) + "\n")


@contextmanager
def output_directory(directory):
    path = directory.absolute()
    before = path.lstat()
    if path.resolve() != path or not stat.S_ISDIR(before.st_mode):
        raise ValueError(f"Unsafe diagnostic output directory {path}")
    flags = os.O_RDONLY | os.O_DIRECTORY | getattr(os, "O_NOFOLLOW_ANY", os.O_NOFOLLOW)
    fd = os.open(path, flags)
    try:
        output = OutputDirectory(path, fd)
        if not os.path.samestat(before, output.identity):
            raise ValueError(f"Changed diagnostic output directory {path}")
        output.check()
        yield output
    finally:
        os.close(fd)


def read(path, *, expected_sha256=_UNSEALED):
    if expected_sha256 is _UNSEALED:
        data = path.read_text(encoding="utf-8")
    else:
        raw = stops.read(path)
        if stops.sha(raw) != expected_sha256:
            raise ValueError(f"Changed diagnostic receipt {path}")
        data = raw.decode("utf-8")
    data = json.loads(data)
    if not isinstance(data, dict):
        raise ValueError(f"Invalid record in {path}")
    return data


def log_tail(stream, log):
    with stream:
        while chunk := stream.read1(65536):
            log.extend(chunk)
            del log[:-65536]


def tick(record):
    value = record.get("tick")
    if type(value) is not int or value < 0:
        raise ValueError("Invalid worker tick")
    return value


def progress_tick(path, *, initializing=False):
    try:
        with path.open("rb") as stream:
            data = stream.read(5)
    except FileNotFoundError:
        return -1
    # The worker creates a zero-length file before mapping the first Int32.
    if initializing and len(data) < 4:
        return -1
    if len(data) != 4:
        raise ValueError("Damaged progress counter")
    value = int.from_bytes(data, sys.byteorder, signed=True)
    if value < 0:
        raise ValueError("Negative progress counter")
    return value


def observe(process, out, timeout, limit, report, *, controls=False):
    started = advanced = time.monotonic()
    previous = last_beat = last_counter = -1
    heartbeat = out / "heartbeat.json"
    counter = out / "progress.bin"
    verification = out / "verification.json"
    completed = stepped = 0
    verified, sealed = 0, None
    while True:
        code = process.poll()
        now = time.monotonic()
        elapsed = now - started
        report["seconds"] = elapsed
        if heartbeat.exists():
            beat = read(heartbeat)
            current = tick(beat)
            if current < last_beat or not isinstance(beat.get("phase"), str):
                raise ValueError("Invalid heartbeat or tick regression")
            last_beat = current
            report["phase"] = beat["phase"]
            # A control batch has no shared game clock. A new name or another
            # heartbeat alone must never postpone the no-progress deadline.
            if controls:
                done = beat.get("completed")
                steps = beat.get("stepped")
                if (current != 0 or type(done) is not int or done < completed or
                        type(steps) is not int or steps < stepped):
                    raise ValueError("Invalid diagnostic control progress")
                if done > completed or steps > stepped:
                    completed, stepped, advanced = done, steps, now
                    report["lastAdvanceSeconds"] = now - started
                report.update(completedControls=completed, controlSteps=stepped)
        # Core updates this counter each step. Its 250 ms heartbeat can lag
        # behind it. Routes seal their final tick before history verification.
        current = progress_tick(counter, initializing=last_counter < 0 and code is None)
        if current < last_counter:
            raise ValueError("Progress counter regression")
        last_counter = current
        latest = max(last_beat, last_counter)
        if latest > previous:
            previous, advanced = latest, now
            report.update(tick=latest, lastAdvanceSeconds=advanced - started)
        # The measured match has stopped. A second clock can extend the
        # no-progress deadline only while replay actually consumes its prefix.
        # Never count those steps in the gameplay tick or detector signature.
        if verification.exists():
            record = read(verification)
            through, end = tick(record), record.get("end")
            # The worker may have finished its last step since the poll above.
            if (type(end) is not int or end != progress_tick(counter) or
                    (sealed is not None and end != sealed) or not verified <= through <= end):
                raise ValueError("Invalid replay progress")
            sealed = end
            if through > verified:
                verified, advanced = through, now
        if code is not None:
            if code not in (0, 2):
                if code == 3:
                    report.update(status="invalid", kind="worker-error")
                elif previous < 0:
                    report.update(status="invalid", kind="launch-error")
                else:
                    report.update(status="incident", kind="abnormal-exit")
                return
            result = read(out / "result.json")
            if (result.get("status") != ("passed" if code == 0 else "incident")
                    or not isinstance(result.get("kind"), str) or tick(result) < previous):
                raise ValueError("Inconsistent worker result")
            report.update(status=result["status"], kind=result["kind"], tick=result["tick"])
            if report["kind"] == "gameplay-exception":
                error = read(out / "exception.json")
                if tick(error) != tick(result) or not error.get("stack"):
                    raise ValueError("Missing gameplay exception evidence")
                for key in ("exceptionType", "site"):
                    if not result[key] or result[key] != error[key]:
                        raise ValueError("Inconsistent gameplay exception")
                    report[key] = result[key]
                for key in ("stateHash", "winner", "detail"):
                    report[key] = result[key]
                # Prior checkpoint audits may precede a partially executed step.
                return
            if result.get("signal"):
                report["signal"] = result["signal"]
            if result.get("denied"):
                report["denied"] = result["denied"]
            coverage = out / "coverage.json"
            if coverage.exists():
                report["coverageHash"] = hashlib.sha256(coverage.read_bytes()).hexdigest()
            audit = out / "audit.json"
            if audit.exists():
                record = read(audit)
                if tick(record) != tick(result):
                    raise ValueError("Stale gameplay audit")
                report["auditHash"] = hashlib.sha256(audit.read_bytes()).hexdigest()
                report["leadCount"] = record["leadCount"]
            for field in ("stateHash", "winner", "detail"):
                report[field] = result[field]
            return
        if elapsed >= limit:
            report.update(status="incomplete", kind="time-limit")
            return
        if now - advanced >= timeout:
            report.update(status="incident", kind="startup-timeout" if previous < 0 else "no-progress")
            return
        time.sleep(min(.05, timeout / 4))


def owned(command, *, cwd=None, env=None, stdout=None, stderr=None):
    """Share the scheduler's process group and abrupt-owner-death guard."""
    return isolation.process(command, cwd=cwd, env=env, stdin=subprocess.DEVNULL, stdout=stdout, stderr=stderr)


def command(argv, *, timeout, **options):
    """Checks have a wall bound only. A slow assertion is not a frozen match."""
    if not math.isfinite(timeout) or timeout <= 0:
        raise ValueError("Expected a finite positive command limit")
    with owned(argv, **options) as proc:
        stdout, stderr = proc.communicate(timeout=timeout)
        return subprocess.CompletedProcess(argv, proc.returncode, stdout, stderr)


def opening_key(folder, *, required=False):
    """Only local pointers. The worker revalidates the production origin itself."""
    path = folder / "opening.json"
    if not path.exists() and not path.is_symlink():
        if required or any((folder / name).exists() for name in ("route.json", "case.json")):
            raise ValueError("Missing private opening identity")
        return None
    if path.is_symlink() or not path.is_file() or path.stat().st_size > 128:
        raise ValueError("Invalid private opening reference")
    data = read(path)
    key = data.get("key")
    if (set(data) != {"key"} or not isinstance(key, str) or len(key) != 64
            or any(c not in "0123456789ABCDEF" for c in key)):
        raise ValueError("Invalid private opening identity")
    return key


def repeat_origin(folder, manifest, worker_hashes, args, *, comparison=False):
    if manifest["sha256"] != worker_hashes:
        raise ValueError("Worker changed since recording")
    if comparison:
        # A route comparison changes only the response to the cut. Both
        # arms must refer to the same seat on the same occupied opening.
        original = manifest["args"]
        if "--route" in original or "--route" in args:
            for arm in (original, args):
                if (len(arm) != 4 or arm[0] != "--route" or arm[1] not in ("detour", "blocked")
                        or arm[2] != "--seat" or arm[3] not in ("0", "1") or arm[3] != original[3]):
                    raise ValueError("Different comparison inputs")
        else:
            # Keep all non-clock inputs fixed. Batch pairs also reverse west
            # on the same survey with unchanged cadence and an explicit ordinal.
            def fixed(values):
                if len(values) % 2 or any(not arg.startswith("--") for arg in values[::2]):
                    raise ValueError("Invalid comparison arguments")
                return [(k, v) for k, v in zip(values[::2], values[1::2]) if k not in ("--speed", "--pace")]
            before, after = fixed(manifest["args"]), fixed(args)
            if before != after:
                target = list(manifest["args"])
                if ("--ordinal" not in target or target.count("--west") != 1
                        or target[target.index("--west")+1] != "1"):
                    raise ValueError("Different comparison inputs")
                target[target.index("--west")+1] = "0"
                if target != args:
                    raise ValueError("Different comparison inputs")
    key = opening_key(folder, required=comparison or "opening" in manifest)
    if key != manifest.get("opening"):
        raise ValueError("Changed private opening identity")
    return key


def control_inputs():
    # Probe.Controls calls the registered TerminalVolley case. Bind its actual
    # files to replay identity before spending time on the preceding controls.
    import scenario
    case = "RIDGE_ROLES.DuelChecks.Endings.TerminalVolley"
    recipes = scenario.situation_catalogue().get(case)
    if not recipes:
        raise ValueError("Missing TerminalVolley diagnostic control binding")
    return {path.relative_to(scenario.PROJECT).as_posix(): scenario.digest(path)
            for path in scenario.situation_files({case: recipes})}


def supervise(worker, out, manifest, origin=None):
    report = dict(status="invalid", kind="recorder-error", tick=None, phase="startup", exitCode=None)
    log = bytearray()
    try:
        launch = [str(worker)]
        dotnet = shutil.which("dotnet")
        if dotnet and worker.with_suffix(".runtimeconfig.json").exists():
            launch = [dotnet, str(worker.with_suffix(".dll"))]
        env = os.environ.copy()
        env.pop("CROSSING_PROBE_ORIGIN", None)
        if origin is not None:
            env["CROSSING_PROBE_ORIGIN"] = origin
        controls = manifest["args"] == ["--controls", "1"]
        # The benchmark wrapper starts in benchmark/. Use the ordinary scenario
        # root for controls, leaving host and incident launch paths unchanged.
        cwd = Path(__file__).resolve().parents[1] if controls else None
        with owned([*launch, "--out", str(out), *manifest["args"]], cwd=cwd, env=env,
                   stdout=subprocess.PIPE, stderr=subprocess.STDOUT) as proc:
            reader = threading.Thread(target=log_tail, args=(proc.stdout, log), daemon=True)
            reader.start()
            observe(proc, out, manifest["timeout"], manifest["limit"], report,
                    controls=controls)
        report["exitCode"] = proc.returncode
        reader.join(timeout=1)
        if report["status"] == "incident":
            final = progress_tick(out / "progress.bin")
            if final >= 0:
                if report["tick"] is not None and final < report["tick"]:
                    raise ValueError("Final progress counter regression")
                report["tick"] = final
    except (OSError, ValueError, KeyError) as exc:
        report.update(status="invalid", kind="recorder-error", error=str(exc))
    (out / "worker.log").write_bytes(log)
    return report


def main(argv=None, *, mode=None):
    import scenario
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    scenario.purpose_options(parser)
    parser.add_argument("--worker", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True, help="New case directory")
    parser.add_argument("--timeout", type=float, help="Seconds without tick progress (default 10)")
    parser.add_argument("--limit", type=float, help="Total seconds (default 3600)")
    reuse = parser.add_mutually_exclusive_group()
    reuse.add_argument("--replay", type=Path, help="Use saved arguments and check incident signature")
    reuse.add_argument("--same-opening", type=Path, help="Match a trusted local clock, faction or route comparison")
    parser.add_argument("args", nargs=argparse.REMAINDER)
    opts = parser.parse_args(argv)
    scenario.parse_purpose(opts)
    args = opts.args[1:] if opts.args[:1] == ["--"] else opts.args
    if opts.replay:
        if args or opts.timeout is not None or opts.limit is not None:
            raise ValueError("Replay requires unchanged worker arguments and timeouts")
        case = read(opts.replay / "manifest.json")
        if "--host" in case["args"]:
            raise ValueError("Host draws fresh starts, use a new measurement")
        args, opts.timeout, opts.limit = case["args"], case["timeout"], case["limit"]
    if (not isinstance(args, list) or any(not isinstance(a, str) or a.split("=")[0] in ("--out", "--purpose")
                                         or a.startswith("--ticks=")
                                         for a in args)):
        raise ValueError("Invalid worker arguments or duplicate output directory")
    # Probe consumes exact flag/value pairs. Retain its invalid zero-tick
    # control. A replay must be classified from its effective worker args.
    windows = [int(args[i+1]) for i, arg in enumerate(args) if arg == "--ticks" and i+1 < len(args)]
    if len(windows) != args.count("--ticks") or len(windows) > 1:
        raise ValueError("Missing or duplicated diagnostic tick count")
    with admission(mode, opts.purpose, windows[0] if windows else 0) as source:
        return run_case(opts, args, source, case if opts.replay else None, opts.same_opening)


def run_case(opts, args, source, original, compare_from=None):
    worker = opts.worker.resolve(strict=True)
    out = opts.out.resolve()
    hashes = identity(worker)
    if args == ["--controls", "1"]:
        hashes.update(control_inputs())
    origin = None
    if opts.replay:
        if compare_from is not None:
            raise ValueError("Cannot replace a replay opening")
        origin = repeat_origin(opts.replay, original, hashes, args)
        expected = read(opts.replay / "report.json")
    elif compare_from is not None:
        origin = repeat_origin(compare_from, read(compare_from / "manifest.json"), hashes, args, comparison=True)
    timeout = 10 if opts.timeout is None else opts.timeout
    limit = 3600 if opts.limit is None else opts.limit
    if not all(math.isfinite(n) and n > 0 for n in (timeout, limit)):
        raise ValueError("Timeout and limit must be positive and finite")
    manifest = dict(worker=str(worker), args=args, sha256=hashes, platform=platform.platform(),
                    purpose=opts.purpose, releaseSource=source,
                    timeout=timeout, limit=limit)
    out.mkdir(parents=True, exist_ok=False)
    save(out / "manifest.json", manifest)
    report = supervise(worker, out, manifest, origin)
    try:
        applied = opening_key(out, required=origin is not None)
        if applied is not None:
            if origin is not None and applied != origin:
                raise ValueError("Worker did not restore the reference opening")
            manifest["opening"] = applied
            save(out / "manifest.json", manifest)
    except (OSError, ValueError) as exc:
        # A worker refusing an origin cannot publish a validated pointer.
        # Preserve its primary failure and private log instead of reporting
        # the absent pointer as the reason the worker failed.
        if report["status"] == "invalid" and report["kind"] == "worker-error":
            report["openingValidated"] = False
        else:
            report.update(status="invalid", kind="opening-error", error=str(exc))
    if opts.replay:
        fields = ("status", "kind", "tick", "phase", "exitCode")
        if "stateHash" in expected or "stateHash" in report:
            fields += ("stateHash", "winner", "detail")
        for key in ("auditHash", "coverageHash", "exceptionType", "site", "signal", "denied"):
            if key in expected or key in report:
                fields += (key,)
        report["replayedFrom"] = str(opts.replay.resolve())
        report["reproduced"] = (report["status"] in ("incident", "passed")
                                and all(k in report and report[k] == expected.get(k) and k in expected for k in fields))
    save(out / "report.json", report)
    print(json.dumps(report))
    if opts.replay:
        return 0 if report["reproduced"] else 1
    return {"passed": 0, "incident": 2}.get(report["status"], 1)


if __name__ == "__main__":
    sys.exit(launch("diagnostics", main))
