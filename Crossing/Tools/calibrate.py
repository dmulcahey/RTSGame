"""Run matched, private scheduler trials. No profile changes without --promote.

Use Tools/python.sh Tools/calibrate.py --adapter /path/to/workload.py with
  --resource native --levels 1,2,4 --jobs 8 --workers 1 --repeats 3
  --wait 600 --timeout 120 --out /private/tmp/new-trial
or with --review /private/tmp/new-trial or --promote /private/tmp/new-trial.

Time a complete runner without changing any limits with
  --out /private/tmp/new-observation --exercise scenario batch [batch arguments]
Supported runners: scenario, check, watch and atlas. Use absolute paths.
Compare the runner's own evidence separately. An exit code cannot prove parity.

Summarize retained same-boot logs without running any jobs or changing limits with
  --timeline preflight=preflight.log dispatch=checks.log host=host.log

The trusted adapter provides command(resource, index, output) returning an
independent project Path, absolute executable argv and environment overrides.
Prepare immutable inputs per job. index cycles through the peak number of
roots in the same order at every level. digest(resource, index, output) must
recheck successful output and return a repeatable semantic SHA256. Neither
adapter call is timed. Include source, configuration and seed in the workload.
"""
import argparse
from contextlib import contextmanager
import hashlib
import importlib.util
import json
import math
import os
from pathlib import Path
import re
import signal
from statistics import median
import subprocess
import sys
import tempfile
import threading
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'benchmark'))
import isolation
import isolation_sensors

HEARTBEAT = .02
MAX_LAG = .1


def require(condition, message):
    if not condition:
        raise ValueError(message)


def finite(value):
    return type(value) in (int, float) and math.isfinite(value)


def fingerprint(path):
    with Path(path).open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()


def identity(adapter_sha256):
    return dict(adapter=adapter_sha256, driver=fingerprint(__file__),
                scheduler={p.name: fingerprint(p) for p in isolation.SOURCES},
                python=sys.version)


def adapter_source(path):
    require(path.is_absolute() and path.is_file() and path.suffix == '.py',
            'Expected an absolute path to the trusted Python workload')
    return path.read_bytes()


def require_current_adapter(path, expected):
    require(fingerprint(path) == expected, 'Calibration adapter changed during use')


def adapter(path, source):
    spec = importlib.util.spec_from_file_location('_calibration_workload', path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    # Execute the same bytes used to identify the run, without reopening the
    # source pathname or reusing bytecode from a previous adapter.
    exec(compile(source, str(path), 'exec', dont_inherit=True), module.__dict__)
    require(callable(getattr(module, 'command', None)) and callable(getattr(module, 'digest', None)),
            'Expected workload.command and workload.digest')
    return module


def controls(host, resource, levels, jobs, workers=1, repeats=3, wait=0, timeout=300):
    require(levels and all(type(n) is int for n in levels)
            and levels == sorted(set(levels)) and levels[0] == 1, 'Start at 1 and increase')
    require(type(jobs) is int and jobs >= levels[-1] and type(repeats) is int and repeats >= 1,
            'Expected at least one repeat and enough jobs for the highest level')
    require(finite(wait) and wait >= 0 and finite(timeout) and timeout > 0,
            'Invalid wait or timeout')
    isolation.require_capacity(resource, levels[-1], workers, host)
    return dict(resource=resource, levels=levels, jobs=jobs, workers=workers, repeats=repeats,
                wait=wait, timeout=timeout)


def output_root(path, create=False):
    require(path.is_absolute() and not path.is_symlink(), 'Use an absolute, unlinked trial directory')
    root = path.resolve()
    scoped = Path(tempfile.gettempdir()).resolve(strict=True)
    info = scoped.stat()
    scoped_private = scoped.is_dir() and info.st_uid == os.getuid() and not info.st_mode & 0o077
    require(Path('/tmp').resolve() in root.parents or scoped_private and scoped in root.parents,
            'Use a private trial directory under the system or owned temporary directory')
    if create:
        root.mkdir(mode=0o700)
    info = root.lstat()
    require(root.resolve(strict=True) == root and root.is_dir() and not root.is_symlink()
            and info.st_uid == os.getuid() and not info.st_mode & 0o077,
            'Expected an owned private trial directory')
    return root


def prepare(module, plan, root, level, repeat, retain):
    group = root / f'level-{level}' / f'repeat-{repeat}'
    group.mkdir(parents=True)
    projects = {}
    for pos in range(plan['jobs']):
        index = pos % plan['levels'][-1]
        output = group / str(pos)
        output.mkdir()
        project, argv, overrides = module.command(plan['resource'], index, output)
        require(project.is_absolute() and project.is_dir() and project.resolve() == project,
                'Expected a canonical project directory')
        retain(project)
        # Also catch case-insensitive aliases, symlinks and nested writers.
        keys = [(st.st_dev, st.st_ino) for st in (p.stat() for p in (project, *project.parents))]
        require(all(other == index or (keys[0] not in prior and prior[0] not in keys)
                    for other, prior in projects.items()), 'Overlapping project directories')
        projects[index] = keys
        require(isinstance(argv, list) and argv and all(isinstance(arg, str) for arg in argv)
                and Path(argv[0]).is_absolute() and isinstance(overrides, dict)
                and all(isinstance(k, str) and isinstance(v, str) and not k.startswith('MERIDIAN_')
                        for k, v in overrides.items()), 'Invalid argv or scheduler environment override')
        # Keep keys, secrets and workload arguments out of reports.
        inputs = json.dumps([argv, overrides], sort_keys=True).replace(str(output), '$OUT')
        command = hashlib.sha256(inputs.replace(str(project), '$PROJECT').encode()).hexdigest()
        yield dict(index=index, output=str(output.relative_to(root)), project=str(project),
                   command=command), argv, overrides


@contextmanager
def monitor():
    """Measure host memory (including unified GPU memory) and wakeup delay."""
    done = threading.Event()
    samples = [isolation_sensors.sample(None)]
    sampled = time.monotonic()
    lag = []
    errors = []

    def observe():
        nonlocal sampled
        due = time.monotonic() + 1
        while True:
            start = time.monotonic()
            if done.wait(HEARTBEAT):
                return
            now = time.monotonic()
            lag.append(max(0, now - start - HEARTBEAT))
            if now >= due:
                try:
                    samples.append(isolation_sensors.sample(samples[-1]))
                    sampled = time.monotonic()
                except Exception as exc:
                    errors.append(str(exc))
                    return
                due = now + 1

    thread = threading.Thread(target=observe)
    thread.start()
    data = {}
    try:
        yield data
    finally:
        done.set()
        thread.join()
        require(not errors, f'Could not sample host counters: {errors}')
        # A final interval shorter than the host counter refresh can have zero
        # ticks. Keep the closing memory/IO reading and wait for an actual CPU
        # interval rather than accepting an absent observation.
        if len(samples) == 1 or time.monotonic() - sampled >= .1:
            samples.append(isolation_sensors.sample(samples[-1]))
            for delay in (.2, .4, .8):
                if samples[-1]['ready']:
                    break
                time.sleep(delay)
                samples[-1] = isolation_sensors.sample(samples[-2])
        data.update(samples=[{k: v for k, v in row.items() if not k.startswith('_')} for row in samples],
                    wakeups=len(lag), max_lag_ms=1000 * max(lag, default=0))


def wave(plan, root, prepared):
    """All child wrappers are direct siblings. The scheduler owns process-tree timeouts."""
    processes = []
    try:
        for job, argv, overrides in prepared:
            out = root / job['output']
            command = [sys.executable, '-E', '-s', '-B', isolation.__file__,
                       '--resource', plan['resource'], '--project', job['project'],
                       '--wait', str(plan['wait']), '--timeout', str(plan['timeout']), '--', *argv]
            with (out / 'stdout.log').open('xb') as stdout, (out / 'stderr.log').open('xb') as stderr:
                processes.append(subprocess.Popen(command, cwd=job['project'], env=os.environ | overrides,
                                                  stdout=stdout, stderr=stderr, stdin=subprocess.DEVNULL))
        for process, (job, _, _) in zip(processes, prepared, strict=True):
            job['exit'] = process.wait()
    finally:
        for process in processes:
            if process.poll() is None:
                process.terminate()
        for process in processes:
            process.wait()


def evidence(module, plan, root, job):
    output = root / job['output']
    record = {}
    if job['exit'] is None:
        return dict(error='Skipped after failed wave')
    try:
        with (output / 'stderr.log').open('rb') as log:
            log.seek(max(0, os.fstat(log.fileno()).st_size - 65536))
            _, marker, tail = log.read().rpartition(b'MERIDIAN_JOB ')
        require(marker and (output / 'stdout.log').is_file(), 'Missing job logs or scheduler receipt')
        receipt = json.loads(tail.splitlines()[0])
        name = plan['resource']
        require(receipt['resource'] == name and receipt['result'] == job['exit']
                and receipt['workers'] == (plan['workers'] if name in isolation.WORKERS else None)
                and all(finite(receipt[k]) and receipt[k] >= 0 for k in ('queue_s', 'run_s')),
                'Unexpected scheduler receipt')
        record['receipt'] = receipt
        require(not job['exit'], f"Job exited {job['exit']}")
        start, end = receipt['started_s'], receipt['ended_s']
        require(finite(start) and finite(end) and end > start
                and abs(end - start - receipt['run_s']) <= .001, 'Invalid scheduler clock')
        digest = module.digest(name, job['index'], output)
        require(isinstance(digest, str) and re.fullmatch('[0-9a-fA-F]{64}', digest),
                'Expected semantic SHA256')
        record['digest'] = digest.lower()
        # The packaged adapter's manifest identifies the individual outputs.
        # Keep it independent of semantic equality across different machines/paths.
        manifest = output / 'outcome.json'
        if manifest.exists():
            require(manifest.resolve() == manifest, 'Unexpected evidence path')
            record['manifest'] = fingerprint(manifest)
    except Exception as exc:
        record['error'] = f'{type(exc).__name__}: {exc}'
    return record


def measure(module, plan, root, level, repeat, retain):
    batch = list(prepare(module, plan, root, level, repeat, retain))
    ready = time.monotonic()
    with isolation.calibration(plan['resource'], level, wait=plan['wait'], workers=plan['workers']):
        queued = time.monotonic() - ready
        with monitor() as host:
            start = time.monotonic()
            for pos in range(0, len(batch), level):
                group = batch[pos:pos + level]
                wave(plan, root, group)
                if any(job['exit'] for job, _, _ in group):
                    for job, _, _ in batch[pos + level:]:
                        job['exit'] = None
                    break
            end = time.monotonic()
    jobs = [job | evidence(module, plan, root, job) for job, _, _ in batch]
    return dict(level=level, repeat=repeat, lease_queue_s=queued, start_s=start, end_s=end,
                host=host, jobs=jobs)


def summarize(plan, runs, serial):
    """Recompute every decision from per-job receipts and per-repeat observations."""
    level = runs[0]['level']
    result = dict(level=level, repeats=len(runs), jobs=len(runs) * plan['jobs'], completed=0,
                  errors=0, timeouts=0, skipped=0, differences=0, queue_s=0, run_s=0, lease_queue_s=0,
                  wall_s=0, transport_s=0, repeat_per_min=[], peak_concurrency=[], max_lag_ms=0,
                  compressed_growth_mib=0, swap_growth_mib=0)
    pressure = False
    samples = []
    for run in runs:
        jobs = run['jobs']
        require(len(jobs) == plan['jobs'] and run['end_s'] > run['start_s'], 'Incomplete trial')
        wall = run['end_s'] - run['start_s']
        result['wall_s'] += wall
        result['lease_queue_s'] += run['lease_queue_s']
        clock = []
        done = 0
        critical = 0
        for job in jobs:
            receipt = job.get('receipt', {})
            result['queue_s'] += receipt.get('queue_s', 0)
            result['run_s'] += receipt.get('run_s', 0)
            if job['exit'] is None:
                result['skipped'] += 1
                continue
            if 'error' in job:
                result['errors'] += 1
                result['timeouts'] += int(job['exit'] == 124)
                continue
            start, end = receipt['started_s'], receipt['ended_s']
            require(run['start_s'] <= start < end <= run['end_s'], 'Job outside trial clock')
            clock.extend(((start, 1), (end, -1)))
            pressure |= receipt['limit'] != level
            if receipt.get('pressure'):
                pressure |= isolation.warm(receipt['pressure'])
            baseline = serial[job['index']]
            if (job['command'], job['digest']) != (baseline['command'], baseline.get('digest')):
                result['differences'] += 1
            else:
                done += 1
        # Exposed launcher and registry overhead is estimated per wave, since
        # startup and shutdown can overlap other jobs' admissions and execution.
        for i in range(0, len(jobs), level):
            critical += max((r['queue_s'] + r['run_s'] for j in jobs[i:i + level]
                             if (r := j.get('receipt'))), default=0)
        result['transport_s'] += max(0, wall - critical)
        peak = active = 0
        for _, change in sorted(clock):
            active += change
            peak = max(peak, active)
        result['peak_concurrency'].append(peak)
        result['completed'] += done
        result['repeat_per_min'].append(60 * done / wall)
        host = run['host']
        readings = host['samples']
        samples.extend(readings)
        result['max_lag_ms'] = max(result['max_lag_ms'], host['max_lag_ms'])
        pressure |= not host['wakeups'] or len(readings) < 2 or host['max_lag_ms'] > MAX_LAG * 1000
        for row in readings[1:]:
            pressure |= (not row['ready'] or row['degraded'] or isolation.warm(row)
                         or (isolation.COST[plan['resource']][2] > 0 and row['gpu_busy_pct'] is None))
        for k in ('compressed', 'swap'):
            field = k + '_mib'
            if readings[0][field] is not None:
                result[k + '_growth_mib'] = max(result[k + '_growth_mib'],
                    max((s[field] - readings[0][field] for s in readings if s[field] is not None)))
    for field in ('cpu_busy_pct', 'gpu_busy_pct', 'disk_busy_pct', 'used_mib', 'compressed_mib', 'swap_mib'):
        result['peak_' + field] = max((s[field] for s in samples if s[field] is not None), default=None)
    result['min_memory_free_pct'] = min(s['memory_free_pct'] for s in samples)
    rates = result['repeat_per_min']
    typical = median(rates)
    attempted = result['jobs'] - result['skipped']
    require(attempted > 0, 'Missing attempts')
    result.update(matched=result['completed'] == result['jobs'], pressure=pressure,
                  completed_per_min=60 * result['completed'] / result['wall_s'], median_per_min=typical,
                  failure_rate=(result['errors'] + result['differences']) / attempted,
                  timeout_rate=result['timeouts'] / attempted,
                  scatter=(max(rates) - min(rates)) / typical if typical else None)
    return result


def stop_reason(row, previous, complete):
    if row['errors'] or row['skipped']:
        return 'job, receipt or digest failure'
    if row['differences']:
        return 'workload or semantic output drift'
    if row['pressure']:
        return 'insufficient sensor coverage or headroom'
    if any(peak != row['level'] for peak in row['peak_concurrency']):
        return 'requested concurrency not sustained across repeats'
    if complete:
        if row['scatter'] > isolation.MAX_SCATTER:
            return 'excessive repeat scatter'
        if previous and (row['median_per_min'] < isolation.MIN_GAIN * previous['median_per_min']
                         or min(row['repeat_per_min']) <= max(previous['repeat_per_min'])):
            return 'decline or insufficient repeatable gain'


def assess(plan, runs):
    require(runs, 'No calibration results')
    levels = []
    qualified = None
    reason = None
    offset = 0
    for level in plan['levels']:
        selected = runs[offset:offset + plan['repeats']]
        if not selected:
            break
        for i, run in enumerate(selected):
            require(run['level'] == level and run['repeat'] == i, 'Missing or reordered repeats')
            require(len(run['jobs']) == plan['jobs'], 'Missing or extra calibration jobs')
            for pos, job in enumerate(run['jobs']):
                require(job['index'] == pos % plan['levels'][-1] and
                        job['output'] == f'level-{level}/repeat-{i}/{pos}' and
                        re.fullmatch('[0-9a-f]{64}', job['command']),
                        'Missing, duplicate or substituted calibration jobs')
                if offset + i:
                    require(job['project'] == runs[0]['jobs'][pos]['project'],
                            'Changed calibration workspace')
            if offset + i > 0:
                require(run['start_s'] >= runs[offset + i - 1]['end_s'], 'Overlapping trials')
        offset += len(selected)
        row = summarize(plan, selected, runs[0]['jobs'])
        complete = len(selected) == plan['repeats']
        reason = stop_reason(row, levels[-1] if levels else None, complete)
        levels.append(row)
        if reason or not complete:
            break
        if level > 1 and plan['repeats'] >= 2:
            qualified = dict(limit=level, workers=plan['workers'], matched=True,
                             serial_per_min=levels[0]['median_per_min'], parallel_per_min=row['median_per_min'])
    require(offset == len(runs), 'Unexpected trials after stop')
    finished = bool(reason) or len(runs) == plan['repeats'] * len(plan['levels'])
    return dict(levels=levels, stop=reason, finished=finished, candidate=qualified if finished else None)


def trial(path, out, **options):
    with isolation.producers('calibration-driver') as (retain, owner):
        report = _trial(path, out, retain, **options)
        owner['result'] = int(any(not row['matched'] for row in report['levels']))
        return report


def _trial(path, out, retain, **options):
    hardware = isolation.hardware()
    plan = controls(hardware, **options)
    source = adapter_source(path)
    source_sha256 = hashlib.sha256(source).hexdigest()
    fingerprints = identity(source_sha256)
    module = adapter(path, source)
    require_current_adapter(path, source_sha256)
    if hasattr(module, 'preflight'):
        module.preflight(plan['resource'], plan['levels'][-1])
        require_current_adapter(path, source_sha256)
    root = output_root(out, create=True)
    report = dict(version=1, hardware=hardware, controls=plan, fingerprints=fingerprints, runs=[])
    started = time.monotonic()
    for level in plan['levels']:
        for repeat in range(plan['repeats']):
            run = measure(module, plan, root, level, repeat, retain)
            report['runs'].append(run)
            report.update(assess(plan, report['runs']), elapsed_s=time.monotonic() - started)
            # Keep usable diagnostics after an interrupted experiment, never a
            # promotable partial run. Full CLI launches count in measured wall.
            temp = root / '.report.tmp'
            content = json.dumps(report, allow_nan=False, indent=2) + '\n'
            temp.write_text(content)
            try:
                require_current_adapter(path, source_sha256)
                temp.replace(root / 'report.json')
            finally:
                temp.unlink(missing_ok=True)
            if report['finished']:
                return report


def profile(path, directory, *, promote=False):
    """Recheck original controls, scheduler receipts and outputs before merging one class."""
    root = output_root(directory)
    content = (root / 'report.json').read_bytes()
    report = json.loads(content)
    host = isolation.hardware()
    source = adapter_source(path)
    source_sha256 = hashlib.sha256(source).hexdigest()
    require(report['version'] == 1 and report['hardware'] == host
            and report['fingerprints'] == identity(source_sha256), 'Different host, adapter, interpreter or harness')
    plan = controls(host, **report['controls'])
    decision = assess(plan, report['runs'])
    require(all(report[k] == v for k, v in decision.items()) and decision['candidate'],
            'No matching qualified repeated trials')
    module = adapter(path, source)
    require_current_adapter(path, source_sha256)
    for run in report['runs']:
        for pos, job in enumerate(run['jobs']):
            expected = f"level-{run['level']}/repeat-{run['repeat']}/{pos}"
            require(job['index'] == pos % plan['levels'][-1] and job['output'] == expected
                    and (root / expected).resolve() == root / expected, 'Unexpected job identity')
            original = {k: job[k] for k in ('receipt', 'digest', 'error', 'manifest') if k in job}
            require(original == evidence(module, plan, root, job), 'Changed job evidence')
    current = isolation.load_profile()
    name = plan['resource']
    row = decision['candidate'].copy()
    rates = {r['level']: r['repeat_per_min'] for r in decision['levels']}
    row.update(report=hashlib.sha256(content).hexdigest(), serial=rates[1], parallel=rates[row['limit']])
    row['stamp'] = isolation.calibration_stamp(name, row)
    merged = current['resources'] | {name: row}
    selected = isolation.validate_profile(dict(version=1, hardware=host, resources=merged))
    require_current_adapter(path, source_sha256)
    if promote:
        return isolation.install_profile(selected, only=name,
                                         verify_source=lambda: require_current_adapter(path, source_sha256))
    return selected


def exercise(out, exercise, wait=0, timeout=3600):
    """Measure a whole workload under ordinary admission in an exclusive window."""
    tools = Path(__file__).resolve().parent
    routes = {'scenario': [tools / 'scenario.sh'], 'check': [tools / 'check.sh'],
              'watch': [tools.parents[1] / 'benchmark/run-comparison.sh', '--watch'],
              'atlas': [tools / 'Atlas/atlas']}
    require(exercise and exercise[0] in routes and len(exercise) > 1,
            'Choose a supported runner and its arguments')
    cmd = routes[exercise[0]] + exercise[1:]
    require(cmd[0].is_file() and os.access(cmd[0], os.X_OK), 'Missing runner')
    require(finite(wait) and wait >= 0 and finite(timeout) and timeout > 0, 'Invalid wait or timeout')
    root = output_root(out, create=True)
    report = dict(runner=exercise[0], arguments=hashlib.sha256(json.dumps(exercise).encode()).hexdigest(),
                  hardware=isolation.hardware(), profile=isolation.load_profile(),
                  fingerprints=identity(fingerprint(cmd[0])))
    with (root / 'stdout.log').open('xb') as stdout, (root / 'stderr.log').open('xb') as stderr:
        with isolation.workload(wait) as lease:
            start = time.monotonic()
            env = dict(os.environ, MERIDIAN_WORKLOAD_PID=str(os.getpid()))
            with isolation.process(cmd, stdin=subprocess.DEVNULL, stdout=stdout, stderr=stderr,
                                   env=env, cwd=tools.parent) as child:
                with monitor() as host:
                    try:
                        code = child.wait(timeout)
                    except subprocess.TimeoutExpired:
                        code = 124
                    wall = time.monotonic() - start
            lease['result'] = code
    report.update(wall_s=wall, lease=lease, host=host, exit=code,
                  logs={p.name: fingerprint(p) for p in (root/'stdout.log', root/'stderr.log')})
    (root/'observation.json').write_text(json.dumps(report, allow_nan=False, indent=2) + '\n')
    print(json.dumps(dict(output=str(root), wall_s=wall, queue_s=lease['queue_s'], exit=code)))
    return code


def timeline(logs):
    """Account for one same-boot run. A queue overlapping execution is not extra wall time."""
    from checks import lease_totals
    from workspace import unique

    stages, seen, stamps, jobs = {}, set(), set(), []
    boot = None
    for entry in logs:
        name, sep, filename = entry.partition('=')
        require(sep and name and filename and name not in stages, 'Use a unique STAGE=LOG for each input')
        rows = []
        digest = hashlib.sha256()
        with Path(filename).open('rb') as stream:
            for line in stream:
                digest.update(line)
                if not line.startswith(b'MERIDIAN_JOB '):
                    continue
                job = json.loads(line[len(b'MERIDIAN_JOB '):], object_pairs_hook=unique)
                require(isinstance(job, dict) and type(job.get('result')) is int and
                        isinstance(job.get('resource'), str) and job['resource'] and
                        'started_s' in job and 'ended_s' in job and
                        all(finite(job.get(k)) and job[k] >= 0 for k in ('queue_s', 'run_s')),
                        f'Incomplete scheduler record in {name}')
                observed_boot = job.get('boot')
                require(isinstance(observed_boot, str) and re.fullmatch(r'[0-9a-f]{32}', observed_boot),
                        f'Missing or invalid scheduler boot identity in {name}. Cannot combine monotonic intervals.')
                require(boot is None or observed_boot == boot, f'Scheduler boot differs in {name}')
                boot = observed_boot
                a, b = job['started_s'], job['ended_s']
                if a is None and b is None:
                    require(job['result'] != 0 and job['run_s'] == 0, f'Missing job interval in {name}')
                else:
                    require(finite(a) and finite(b) and b >= a >= job['queue_s'] and
                            round(b - a, 4) == job['run_s'], f'Invalid job interval in {name}')
                    key = job['resource'], a, b
                    require(key not in stamps, f'Repeated scheduler interval in {name}')
                    stamps.add(key)
                rows.append(job)
        require(rows, f'No scheduler records in {name}')
        sha = digest.hexdigest()
        require(sha not in seen, f'Repeated log in {name}')
        seen.add(sha)
        stages[name] = dict(lease_totals(rows), sha256=sha)
        jobs.extend(rows)

    totals = lease_totals(jobs)
    placed = [job for job in jobs if job['started_s'] is not None]
    span = gap = None
    if placed:
        span = max(job['ended_s'] for job in placed) - min(job['started_s'] - job['queue_s'] for job in placed)
        span = round(span, 4)
        gap = round(max(0, span - totals['occupied_s']), 4)
    return dict(stages=stages, observed=totals, span_s=span, unobserved_s=gap,
                failed=sum(job['result'] != 0 for job in jobs),
                scope='Supplied same-boot reservations only. Gaps can include other work. Check outcomes separately.')


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter,
                                     argument_default=argparse.SUPPRESS)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument('--adapter', type=Path)
    source.add_argument('--exercise', nargs=argparse.REMAINDER, metavar='RUNNER')
    source.add_argument('--timeline', nargs='+', metavar='STAGE=LOG')
    mode = parser.add_mutually_exclusive_group()
    for verb in ('out', 'review', 'promote'):
        mode.add_argument('--' + verb, type=Path, metavar='DIR')
    parser.add_argument('--resource', choices=sorted(isolation.COST))
    parser.add_argument('--levels', type=lambda text: [int(n) for n in text.split(',')])
    for name in ('jobs', 'workers', 'repeats'):
        parser.add_argument('--' + name, type=int)
    for name in ('wait', 'timeout'):
        parser.add_argument('--' + name, type=float)
    options = vars(parser.parse_args(argv))
    if 'timeline' in options:
        if len(options) != 1:
            parser.error('Use --timeline alone with scheduler logs')
        print(json.dumps(timeline(options['timeline']), allow_nan=False))
        return 0
    if not {'out', 'review', 'promote'}.intersection(options):
        parser.error('Specify --out, --review or --promote')
    if 'exercise' in options:
        if 'out' not in options or set(options) - {'exercise', 'out', 'wait', 'timeout'}:
            parser.error('Use --out, optional --wait and --timeout, then --exercise RUNNER ...')
        return exercise(**options)
    path = options.pop('adapter')
    if 'out' in options:
        if not {'resource', 'levels', 'jobs'} <= options.keys():
            parser.error('Trials require --resource, --levels and --jobs')
        report = trial(path, **options)
        print(json.dumps({k: report[k] for k in ('levels', 'stop', 'candidate')}))
        return int(any(not row['matched'] for row in report['levels']))
    if len(options) != 1:
        parser.error('Review and promotion use the original trial controls')
    selected = profile(path, next(iter(options.values())), promote='promote' in options)
    print(json.dumps(selected))
    return 0


if __name__ == '__main__':
    def interrupt(signum, frame):
        raise SystemExit(128 + signum)

    for sig in (signal.SIGTERM, signal.SIGHUP):
        signal.signal(sig, interrupt)
    try:
        sys.exit(main(sys.argv[1:]))
    except (OSError, ValueError, KeyError, TypeError, IndexError) as error:
        sys.exit(f'Calibration failed: {error}')
