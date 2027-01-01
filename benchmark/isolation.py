"""Fair per-user scheduler for isolated builds, functional runs and exclusive timings."""
import argparse
from contextlib import ExitStack, contextmanager, nullcontext, redirect_stdout, suppress
from datetime import datetime
import errno
import fcntl
import hashlib
import json
import math
import os
from pathlib import Path
import queue
import secrets
import select
import signal
import stat
import statistics
import subprocess
import sys
import tempfile
import threading
import time

from isolation_sensors import MIB, hardware, sample, player_memory

ROOT = Path(__file__).resolve().parents[1]
TOOLS = ROOT / 'Crossing' / 'Tools'
# Shared scheduler dependencies for run receipts, including the hooks outside timing.
SOURCES = (Path(__file__).resolve(), ROOT / 'benchmark' / 'isolation_sensors.py',
           TOOLS / 'workspace_lifecycle.py', TOOLS / 'workspace.py', TOOLS / 'workspace_archive.py')


# Keep the original inode and path across checkouts, disposable homes and TMPDIRs.
def lock_path():
    if sys.platform == 'darwin':
        # Sandboxed getconf can echo a disposable TMPDIR when the directory
        # service is unavailable. Never create a second queue in that folder.
        env = os.environ.copy()
        fallback = env.pop('TMPDIR', '')
        result = subprocess.run(['/usr/bin/getconf', 'DARWIN_USER_TEMP_DIR'],
                                capture_output=True, text=True, env=env, timeout=5)
        temp = result.stdout.strip() if not result.returncode else os.getenv('MERIDIAN_USER_TEMP', fallback)
        folder = Path(temp).resolve()
        if (not temp or not folder.match('/private/var/folders/*/*/T') or not folder.is_dir()
                or folder.stat().st_uid != os.getuid() or folder.stat().st_mode & 0o077):
            raise SystemExit('Cannot verify the macOS user temporary directory. Start with the normal user TMPDIR.')
        os.environ['MERIDIAN_USER_TEMP'] = temp
    else:
        temp = '/tmp'
    return Path(temp) / f'meridian-{os.getuid()}.lock'


LOCK = lock_path()
MEASUREMENT_ONLY = {"EpicGamesLauncher", "EpicWebHelper"}
BLOCKERS = MEASUREMENT_ONLY | {"The Crossing", "CrossingServer", "Meridian", "Unity", "UnrealEditor", "UnrealEditor-Cmd", "bee_backend", "Unity Hub",
            "Blender", "ShaderCompileWorker", "UnrealBuildTool", "UnityShaderCompiler",
            "UnityPackageManager", "zenserver", "Unity Hub Helper"}

# A soft CPU charge can follow observed demand for lightweight test work.
# Memory, GPU and engine reservations remain hard, including during trials.
TEST_CLASSES = frozenset(('light', 'managed', 'native'))
SLOTS_PER_CPU = 3
CPU_TARGET = 80
ENGINE_LIMITS = dict(editor=2, player=2, blender=2, gpu=1)
EXCLUSIVE = ('measure', 'calibration')
CLASS_LIMIT = 'class limit'
TEST_LIMIT = 'host test slot limit'
WORKERS = dict(editor=3, player=1, blender=2, gpu=2)
MIN_GAIN = 1.05
MAX_SCATTER = .25
# Let successive functional commands finish between calibration batches.
# A continuous stream cannot postpone the oldest experiment indefinitely.
CALIBRATION_IDLE_S = 3
CALIBRATION_YIELD_S = 45
# CPU equivalents, working set in MiB and fraction of the functional GPU budget.
MIN_AVAILABLE_PCT = 12
PLAYER_SAMPLE_SEC = .1
# One stop in bytes for the whole game process, including resident
# pages and the Darwin footprint. Only the scheduler rounds up to MiB.
PLAYER_STOP_BYTES = 16_000_000_000
PLAYER_MIB = (PLAYER_STOP_BYTES + MIB - 1) // MIB
# A game reserves its full stop before launch. Leave a further
# 15% of physical RAM for the host. This is separate from the limit on the
# sum of scheduler reservations and the live Darwin pressure stops.
PLAYER_HOST_RESERVE_PCT = 15
COST = dict(light=(.5, 256, 0), managed=(1.5, 2048, 0), native=(.875, 1536, 0),
            editor=(3, 7680, .12), player=(1.5, PLAYER_MIB, .125),
            blender=(2, 4608, 0), gpu=(2, PLAYER_MIB, .25))


def _open(path=None):
    fd = os.open(path or LOCK, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    info = os.fstat(fd)
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid()
            or info.st_nlink != 1 or info.st_mode & 0o022):
        os.close(fd)
        raise SystemExit("Unsafe isolation file")
    if info.st_mode & 0o077:
        os.fchmod(fd, 0o600)
    return os.fdopen(fd, "r+")


def _directory():
    root = LOCK.with_name(LOCK.name + '.jobs')
    root.mkdir(mode=0o700, exist_ok=True)
    info = root.lstat()
    if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid() or info.st_mode & 0o077:
        raise SystemExit('Unsafe isolation directory')
    return root


def _read(path, default):
    if not path.exists():
        return default
    with _open(path) as stream:
        return json.load(stream)


def _save(path, value):
    # The gate serializes writers. A killed writer can leave only a disposable
    # candidate, never a half-written queue, pressure history or profile.
    temp = path.with_suffix('.pending')
    with _open(temp) as stream:
        stream.truncate(0)
        json.dump(value, stream, allow_nan=False, separators=(',', ':'))
    os.replace(temp, path)


@contextmanager
def _gate(mode):
    root = _directory()
    with _open(root/'gate') as gate:
        try:
            fcntl.flock(gate, mode)
        except BlockingIOError as exc:
            raise BlockingIOError(exc.errno, 'Scheduler queue gate busy') from exc
        try:
            yield root
        finally:
            # A guard forked by another thread can retain this file description
            # long after the queue edit. Release only the edit lock here.
            fcntl.flock(gate, fcntl.LOCK_UN)


def _queue_snapshot():
    """Observe one published queue without reaping leases or racing replacement."""
    with _gate(fcntl.LOCK_SH) as root:
        return _read(root/'queue.json', {'jobs': []})


@contextmanager
def _registry(*, nonblocking=False):
    with _gate(fcntl.LOCK_EX | (fcntl.LOCK_NB if nonblocking else 0)) as root:
        path = root/'queue.json'
        state = _read(path, {'jobs': []})
        before = json.dumps(state)
        # Death, cancellation and PID reuse cannot leave zombie reservations.
        # Probe a separate file description, never the shared measurement lock.
        live = set()
        for file in root.glob('lease-*'):
            with _open(file) as probe:
                try:
                    fcntl.flock(probe, fcntl.LOCK_EX | fcntl.LOCK_NB)
                except BlockingIOError:
                    live.add(file.name)
                else:
                    file.unlink()
        state['jobs'] = [job for job in state['jobs'] if job['lease'] in live]
        if 'calibrations' in state:
            state['calibrations'] = [p for p in state['calibrations'] if p['lease'] in live]
        try:
            yield state
        finally:
            if json.dumps(state) != before:
                _save(path, state)


def calibration_stamp(name, row):
    """Bind a reviewed result to its workload and host even after scratch retires."""
    raw = json.dumps([hardware(), name, {k: v for k, v in row.items() if k != 'stamp'}],
                     sort_keys=True, separators=(',', ':'), allow_nan=False)
    return hashlib.sha256(raw.encode()).hexdigest()


def validate_profile(profile):
    """Accept measured, equivalent workloads on this host only."""
    if not isinstance(profile, dict) or set(profile) != {'version', 'hardware', 'resources'} or (
            type(profile['version']) is not int or profile['version'] != 1
            or profile['hardware'] != hardware() or not isinstance(profile['resources'], dict)):
        raise ValueError('Invalid isolation profile version or hardware')
    for name, row in profile['resources'].items():
        if not isinstance(row, dict) or set(row) != {
                'limit', 'workers', 'serial_per_min', 'parallel_per_min', 'matched',
                'report', 'serial', 'parallel', 'stamp'}:
            raise ValueError('Incomplete isolation calibration')
        require_capacity(name, row['limit'], row['workers'], profile['hardware'])
        serial, parallel = row['serial_per_min'], row['parallel_per_min']
        if (row['matched'] is not True or any(type(rate) not in (int, float)
                or not math.isfinite(rate) or rate <= 0 for rate in (serial, parallel))
                or not isinstance(row['report'], str) or len(row['report']) != 64
                or any(c not in '0123456789abcdef' for c in row['report'])
                or row['stamp'] != calibration_stamp(name, row)):
            raise ValueError('Unverified isolation calibration or no benefit')
        for samples, median in ((row['serial'], serial), (row['parallel'], parallel)):
            if (not isinstance(samples, list) or len(samples) < 2
                    or any(type(v) not in (int, float) or not math.isfinite(v) or v <= 0 for v in samples)
                    or statistics.median(samples) != median
                    or max(samples) - min(samples) > MAX_SCATTER * median):
                raise ValueError('Missing or unstable isolation measurements')
        if (len(row['serial']) != len(row['parallel']) or parallel < MIN_GAIN * serial
                or min(row['parallel']) <= max(row['serial'])):
            raise ValueError('No repeatable isolation gain')
    return profile


def install_profile(profile, *, only=None, verify_source=None):
    with _registry():
        root = _directory()
        if only is not None:
            validate_profile(profile)
            profile = dict(profile, resources=_profile(root)['resources'] | {only: profile['resources'][only]})
        profile = validate_profile(profile)
        if verify_source is not None:
            verify_source()
        _save(root/'profile.json', profile)
        return profile


def _profile(root):
    """Caller holds the gate, exclusively when merging a selected resource."""
    try:
        return validate_profile(_read(root/'profile.json', None))
    except (ValueError, TypeError, OverflowError):
        return {'version': 1, 'hardware': hardware(), 'resources': {}}


def load_profile():
    with _gate(fcntl.LOCK_SH) as root:
        return _profile(root)


def _project(project):
    # Device/inode keys cover case-insensitive aliases as well as symlinks.
    # A root conflicts with a nested writer, but sibling snapshots can overlap.
    path = Path(project or ROOT).resolve(strict=True)
    if not path.is_dir():
        raise ValueError('Expected a project directory')
    return [[s.st_dev, s.st_ino] for s in (item.stat() for item in (path, *path.parents))]


def _overlap(left, right):
    return left[0] in right or right[0] in left


@contextmanager
def maintenance(project=None):
    """Try once. Protect an optional retiring tree without blocking unrelated jobs."""
    # The shared descriptor excludes legacy and current measurements. Calibration
    # uses a shared descriptor too, so reserve a live row in the same queue.
    # Both protections survive the loss of a launcher until its last guard exits.
    with _open() as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_SH | fcntl.LOCK_NB)
        except BlockingIOError as exc:
            raise BlockingIOError(exc.errno, 'Exclusive measurement lock busy') from exc
        pin = None
        try:
            with _registry(nonblocking=True) as state:
                jobs = state['jobs']
                if state.get('calibrations') or any(
                        job['resource'] in EXCLUSIVE or job.get('trial') for job in jobs):
                    raise BlockingIOError('Measurement or calibration reserved')
                # None cannot match a real device/inode pair.
                key = _project(project) if project is not None else [None]
                if project is not None and any(_overlap(key, job['project']) for job in jobs):
                    raise BlockingIOError('Workspace in use')
                pin = tempfile.NamedTemporaryFile(dir=_directory(), prefix='lease-', delete=False)
                fcntl.flock(pin, fcntl.LOCK_EX)
                jobs.append(dict(resource='maintenance', active=True, pid=os.getpid(),
                                 ticket=secrets.token_hex(24), lease=Path(pin.name).name,
                                 project=key, cost=[0, 0, 0]))
            yield
        finally:
            if pin is not None:
                pin.close()
                # A busy gate is harmless. The next admission reaps expired pins.
                with suppress(BlockingIOError), _registry(nonblocking=True):
                    pass


def _nearest_owner(pid, owners, parents):
    seen = set()
    while pid > 1 and pid not in seen:
        if pid in owners:
            return pid
        seen.add(pid)
        pid = parents.get(pid, 0)
    return None


def _inherited():
    return os.getenv('MERIDIAN_OWNER') or os.getenv('MERIDIAN_TICKET')


def _authenticate():
    owner = os.getenv('MERIDIAN_OWNER', '')
    ticket = os.getenv('MERIDIAN_TICKET', '')
    invalid = 'Invalid inherited isolation owner. Run the outer launcher again.'
    if (not owner.isascii() or not owner.isdecimal() or len(owner) > 10 or int(owner) <= 1
            or len(ticket) != 48 or not ticket.isascii()):
        raise SystemExit(invalid)
    pid = int(owner)
    if pid not in (os.getpid(), os.getppid()):
        try:
            rows = subprocess.check_output(['/bin/ps', '-axo', 'pid=,ppid='], text=True)
        except (OSError, subprocess.CalledProcessError):
            raise SystemExit(invalid) from None
        parents = dict(map(int, row.split()) for row in rows.splitlines() if row.strip())
        if _nearest_owner(os.getppid(), {pid}, parents) is None:
            raise SystemExit(invalid)
    with _registry() as state:
        for job in state['jobs']:
            if (job['active'] and job['resource'] != 'maintenance' and job['pid'] == pid
                    and secrets.compare_digest(job['ticket'], ticket)):
                return job
    raise SystemExit(invalid)


def _compatible(job, resource, project=None):
    held = job['resource']
    if held == 'measure':
        return
    if held == 'calibration' or (resource and resource != held):
        raise SystemExit(f'Incompatible isolation owner: {held} cannot grant {resource or "a functional job"}. '
                         'Release the outer slot before requesting a different class.')
    if job['project'][0] not in _project(project):
        raise SystemExit('Incompatible inherited isolation project')


def owned(resource=None, project=None):
    """Authenticate an active lease and, when requested, its resource class."""
    if resource is not None and resource not in (*COST, 'measure'):
        raise ValueError('Unknown isolation class')
    job = _authenticate()
    _compatible(job, resource, project)
    return job['resource']


def warm(data):
    """Default user headroom shared by admission and calibration."""
    return (data['cpu_busy_pct'] >= CPU_TARGET or data['memory_free_pct'] <= 20
            or data['compressed_growth_mib_s'] > 64 or (data['swap_growth_mib_s'] or 0) > 4
            or (data['disk_busy_pct'] or 0) >= 80 or (data['gpu_busy_pct'] or 0) >= 85
            or (data['pressure_level'] or 1) > 1)


def _observe(state, full=False):
    """One demand-driven sample per second across the queue, including waiters."""
    now = time.monotonic()
    if 0 <= now - state.get('sampled', -1) < 1 and not (full and state['sensor']['degraded']):
        return state['sensor']
    data = sample(state.get('sensor'))
    if not data['ready'] or (data['degraded'] and data.get('swap_mib') is not None
                             and data.get('swap_growth_mib_s') is None):
        # A cold counter needs two points. macOS may cache the same tick
        # reading briefly. Give the gate back to owners between later retries.
        time.sleep(.15)
        data = sample(data)
    if not data['ready']:
        state.update(sensor=data, sampled=-1)
        if now - state.setdefault('warming', now) < 5:
            return None
        state.pop('warming')
        raise OSError('No fresh CPU counter interval after 5 s')
    state.pop('warming', None)
    if data['pressure_level'] not in (1, 2, 4) and not data['degraded']:
        raise OSError('Invalid memory pressure level')
    for key in ('cpu_busy_pct', 'memory_free_pct', 'gpu_busy_pct', 'disk_busy_pct',
                'compressed_growth_mib_s', 'swap_growth_mib_s'):
        value = data.get(key)
        if value is None and (key == 'gpu_busy_pct' or data['degraded'] and key in
                              ('disk_busy_pct', 'swap_growth_mib_s')):
            continue
        if not isinstance(value, (int, float)) or not math.isfinite(value) or (
                key.endswith('_pct') and not 0 <= value <= 100):
            raise OSError('Invalid pressure counters')
    state.update(sensor=data, sampled=time.monotonic())
    # Hysteresis changes future admissions. An owned player's emergency
    # memory stop below is independent of this throughput policy.
    if warm(data):
        state.update(reduction=min(4, state.get('reduction', 0) + 1), healthy=0)
    elif state.get('reduction'):
        state['healthy'] += 1
        if state['healthy'] >= 3:
            state.update(reduction=state['reduction'] - 1, healthy=0)
    return data


def _pressure(data, resource, active):
    if data['degraded'] and (active or resource not in ('light', 'managed')):
        return 'incomplete host counters'
    if (data['pressure_level'] or 1) > 1 or data['memory_free_pct'] <= MIN_AVAILABLE_PCT:
        return 'memory pressure'
    if data['compressed_growth_mib_s'] > 192 or (data['swap_growth_mib_s'] or 0) > 16:
        return 'compression or swap growth'
    if data['cpu_busy_pct'] >= 92:
        return 'CPU pressure'
    if (data['disk_busy_pct'] or 0) >= 95:
        return 'disk pressure'
    if COST[resource][2]:
        if (data['gpu_busy_pct'] or 0) >= 95:
            return 'GPU pressure'
        if data['gpu_busy_pct'] is None and any(job['cost'][2] for job in active):
            return 'unavailable GPU counters'


def _finish(state, job, elapsed, result, scenario=None):
    """Compare completed batches only during sustained demand for this class."""
    name = job['resource']
    if name in EXCLUSIVE or job.get('trial'):
        return None
    history = state.setdefault('rates', {}).setdefault(name, {})
    now = time.monotonic()
    times = [stamp for stamp in history.get('recent', []) if 0 <= now - stamp < 60]
    if result == 0:
        times.append(now)
    history['recent'] = times
    # A user pause, sparse launches and a change of class are not slowdowns.
    busy = any(other['resource'] == name and other != job for other in state['jobs'])
    if not busy or result:
        history.pop('batch', None)
        history.pop('baseline', None)
        history.pop('commands', None)
        history.pop('baseline_commands', None)
        if not result and history.get('reduction'):
            history['reduction'] -= 1
    else:
        batch = history.setdefault('batch', [now - elapsed, 0])
        # A long match can follow cheap cursor reads on a healthy host.
        # Compare the same set of commands, including multiplicity, even
        # when independent checks finish in a different order.
        commands = history.setdefault('commands', [])
        if len(commands) != batch[1]:
            commands.clear()
        commands.append(scenario or '')
        batch[1] += 1
        if batch[1] >= 4:
            rate = 60 * batch[1] / max(.001, now - batch[0])
            commands.sort()
            # Anonymous completions count toward throughput. An empty name
            # cannot establish equal work, even in two otherwise equal mixes.
            comparable = (len(commands) == batch[1] and all(commands)
                          and commands == history.get('baseline_commands'))
            if comparable and rate < .75 * history.get('baseline', rate):
                history['reduction'] = min(4, history.get('reduction', 0) + 1)
            elif history.get('reduction'):
                history['reduction'] -= 1
            history.update(baseline=rate, baseline_commands=commands, batch=[now, 0], commands=[])
    return len(times)


def _cost(resource, workers):
    cpu, memory, gpu = COST[resource]
    if resource in TEST_CLASSES:
        # Reserve a share even between bursts. New starts additionally pay
        # the full nominal CPU estimate against the most recent reading.
        cpu = CPU_TARGET / (100 * SLOTS_PER_CPU)
    return [max(cpu, (workers or 0) if resource in WORKERS else 0), memory, gpu]


def host_slot_ceiling(host):
    return SLOTS_PER_CPU * host['cpu_count']


def _budget(host):
    return max(1, host['cpu_count'] * CPU_TARGET / 100), host['memory_mib'] * .75, 1


def capacity(host, *costs):
    """Upper bound on simultaneous leases; each additional lease still has to fit."""
    minimum = map(min, zip(*costs, strict=True))
    limits = [host_slot_ceiling(host)]
    for axis, (total, cost) in enumerate(zip(_budget(host), minimum, strict=True)):
        if cost:
            ratio = total / cost
            # A fractional CPU share can put an exact whole lease one float below the boundary.
            limits.append(math.floor(math.nextafter(ratio, math.inf) if axis == 0 else ratio))
    return min(limits)


def resource_limit(resource, host, row):
    workers = row.get('workers', WORKERS.get(resource))
    maximum = capacity(host, _cost(resource, workers))
    return min(maximum, row.get('limit', ENGINE_LIMITS.get(resource, maximum)))


def _cpu_room(active, prior, job, host, data, sampled):
    # Charge each start only once per shared sensor interval. On the next
    # reading its CPU usage is part of observed host load. Do not grow a
    # whole wave on the same cached idle sample, or starve an older waiter.
    def demand(item):
        return max(COST[item['resource']][0], item['cost'][0])

    unmeasured = math.fsum(demand(item) for item in active if item.get('admitted_sample') == sampled)
    reserved = max((demand(item) for item in prior if item['resource'] in COST), default=0)
    room = host['cpu_count'] * (CPU_TARGET - data['cpu_busy_pct']) / 100
    return unmeasured + demand(job) + reserved <= room


def require_capacity(resource, limit, workers, host):
    """Refuse impossible simultaneous targets before reserving a calibration window."""
    if (resource not in COST or type(limit) is not int or limit < 1
            or type(workers) is not int or not 1 <= workers <= host['cpu_count']
            or (resource not in WORKERS and workers != 1)):
        raise ValueError('Invalid isolation resource, concurrency or worker count')
    maximum = capacity(host, _cost(resource, workers))
    if limit > maximum:
        raise ValueError(f'{limit} simultaneous {resource} job(s) with {workers} worker(s) each '
                         f'exceed the host budget (maximum {maximum})')
    return maximum


def _fit(active, prior, cost, host, reduction):
    # Reserve enough of each budget for the oldest conflicting waiter.
    # Independent work may pass a blocked project without starving it.
    budget = _budget(host)
    for axis, maximum in enumerate(budget):
        reserved = max((job['cost'][axis] for job in prior), default=0)
        taken = math.fsum([cost[axis], reserved, *(job['cost'][axis] for job in active)])
        allowed = max(cost[axis], maximum / (2 ** reduction))
        if axis == 0:
            allowed = math.nextafter(allowed, math.inf)
        if cost[axis] > maximum or taken > allowed:
            return False
    return True


def _missing_counters(resource, data):
    missing = ', '.join(data.get('unavailable', [])) or 'required pressure counters'
    raise SystemExit(f'{resource} requires full host counters ({missing} unavailable). '
                     'Retry the same launcher with authorized access to host counters.')


def require_counter_access(resource):
    """Check permission before preparing a cohort. Admission still samples live pressure."""
    if resource in COST and resource not in ('light', 'managed') and not _inherited():
        # The first sample needs no history to identify denied Darwin counters.
        data = sample(None)
        if data['degraded']:
            _missing_counters(resource, data)


def _reservation_context(peer, relation, resource, data, active):
    # Record the waiter's simultaneous pressure check, never the peer's identity.
    # A queued peer has priority but may itself be waiting on a different gate.
    status = 'active' if peer['active'] else 'queued'
    peers = [item for item in active if item['resource'] != 'maintenance']
    pressure = _pressure(data, resource, peers) or 'no pressure reason'
    return f"{status} {peer['resource']} {relation} / {pressure}"


def _admit(state, job, lease, receipt):
    receipt.pop('waiting_on', None)
    jobs = state['jobs']
    prior = [item for item in jobs[:jobs.index(job)] if not item['active']]
    active = [item for item in jobs if item['active']]
    resource = job['resource']
    trial = job.get('trial')
    if trial:
        if not any(item['lease'] == trial for item in active):
            raise SystemExit('Calibration lease expired')
        # Outside requests queued during a calibration wait for the entire batch.
        prior = [item for item in prior if item.get('trial') == trial]
        active = [item for item in active if item.get('trial') == trial]
    if any(item['resource'] in EXCLUSIVE or item.get('trial') and not trial for item in active + prior):
        return _QueuedWait('exclusive request ahead')
    if resource in COST:
        # Only a solitary compiler or light check can use partial readings.
        # Retry a cached partial sample under this launcher's permissions
        # before making a sharing decision. Waiting cannot grant access.
        full = (resource not in ('light', 'managed') or bool(trial)
                or any(item['resource'] != 'maintenance' for item in active))
        data = _observe(state, full)
        if data is None:
            return 'waiting for fresh CPU counters'
        receipt['pressure'] = {k: v for k, v in data.items() if not k.startswith('_')}
        if full and data['degraded']:
            receipt['reason'] = 'incomplete host counters'
            _missing_counters(resource, data)
    if resource in EXCLUSIVE:
        if active or prior:
            return 'draining earlier work'
    else:
        for item in active + prior:
            if _overlap(job['project'], item['project']):
                relation = ('same' if item['project'][0] == job['project'][0] else
                            'ancestor' if item['project'][0] in job['project'] else 'descendant')
                receipt['waiting_on'] = _reservation_context(item, relation, resource, data, active)
                return _QueuedWait('project in use')
        active = [item for item in active if item['resource'] != 'maintenance']
        # Respect the first eligible peer. A waiter that cannot enter its
        # project (e.g. preflight behind its Editor) must not occupy every
        # worker of the class. Still reserve its budget below, and never pass
        # a measurement, calibration, overlapping project or ready peer.
        for i, item in enumerate(prior):
            if item['resource'] != resource:
                continue
            if trial or not any(_overlap(item['project'], earlier['project'])
                                for earlier in active + prior[:i]):
                receipt['waiting_on'] = _reservation_context(item, 'class', resource, data, active)
                return _QueuedWait('earlier request for this class')
        reduction = state.get('reduction', 0)
        slower = 0 if trial else state.get('rates', {}).get(resource, {}).get('reduction', 0)
        limit = max(1, job['limit'] >> max(reduction, slower))
        if data['degraded']:
            limit = 1
        receipt['limit'] = limit
        reason = _pressure(data, resource, active)
        if reason:
            return reason
        game_slot = resource in ('player', 'gpu') and job['cost'][1] == PLAYER_MIB
        room_reason = 'landscape headroom' if job.get('landscape') else 'player headroom'
        if game_slot and not _player_room(data, hardware()):
            return room_reason
        if sum(item['resource'] == resource for item in active) >= limit:
            return _QueuedWait(CLASS_LIMIT)
        host = hardware()
        tests = sum(item['resource'] in TEST_CLASSES for item in active)
        if resource in TEST_CLASSES and tests >= host_slot_ceiling(host):
            return _QueuedWait(TEST_LIMIT)
        if not _fit(active, prior, job['cost'], host, reduction):
            return 'aggregate CPU, memory or GPU budget'
        # The first eligible request can start on a quiet queue. A cheaper
        # class cannot repeatedly take this exception ahead of a waiter.
        has_tests = tests or resource in TEST_CLASSES or any(
            peer['resource'] in TEST_CLASSES for peer in prior)
        if has_tests and (active or prior) and not _cpu_room(
                active, prior, job, host, data, state['sampled']):
            return 'waiting for CPU headroom'
        if game_slot:
            # The queue shares a one-second reading. Catch a lost opening
            # before taking the GPU lease, on the original queue deadline.
            latest = sample(None)
            if not _player_room(latest, hardware(), fresh=True):
                return room_reason
            receipt['pressure'].update((k, latest[k]) for k in ('used_mib', 'memory_free_pct'))
    # Keep measurement exclusion backed by a real descriptor even if a
    # launcher exits abruptly. The registry orders jobs inside a trial.
    lock = fcntl.LOCK_EX if resource == 'measure' and not trial else fcntl.LOCK_SH
    try:
        fcntl.flock(lease, lock | fcntl.LOCK_NB)
    except BlockingIOError:
        return _QueuedWait('measurement lock in use')
    if resource in COST:
        job['admitted_sample'] = state['sampled']
    job['active'] = True


def _request(resource, project, trial, experiment):
    job = dict(resource=resource, pid=os.getpid(), ticket=secrets.token_hex(24),
               active=False, limit=1, workers=None)
    mixed = trial and trial['experiment']['resource'] == 'workload'
    if trial and not mixed and (trial['experiment']['resource'] != resource or project is None):
        raise SystemExit('Calibration requires the selected class and an explicit isolated project')
    if trial:
        job['trial'] = trial['lease']
    if resource == 'calibration':
        job['experiment'] = experiment
    elif resource != 'measure':
        if trial and not mixed:
            target = trial['experiment']
        else:
            target = load_profile()['resources'].get(resource, {})
        workers = target.get('workers', WORKERS.get(resource)) if resource in WORKERS else None
        job.update(project=_project(project), limit=max(1, resource_limit(resource, hardware(), target)),
                   workers=workers, cost=_cost(resource, workers))
    return job


def preflight(resource, *, descendants=False):
    # A sandbox may permit file locking while denying process inspection.
    # Do not spend a long wait on an engine check that cannot verify its owner.
    if sys.platform == 'darwin' and (descendants or resource in ('editor', 'player', 'gpu', 'blender', *EXCLUSIVE)):
        try:
            # Ask for the same view needed by the process and ownership checks.
            result = subprocess.run(['/bin/ps', '-axo', 'pid=,ppid=,comm='], text=True,
                                    capture_output=True, check=True, timeout=5)
            if not any(row.split()[:2] == [str(os.getpid()), str(os.getppid())]
                       for row in result.stdout.splitlines()):
                raise OSError('Missing owner in process survey')
        except (OSError, subprocess.SubprocessError) as exc:
            raise SystemExit('Process inspection is unavailable. Retry with access to ps before queuing.') from exc


def _calibration_ready(state, lease, wait):
    """Reserve at most one drain in the ordinary queue for all calibration drivers."""
    pending = state.setdefault('calibrations', [])
    if not any(p['lease'] == lease for p in pending):
        pending.append({'lease': lease})
    head = pending[0]
    if head['lease'] != lease or any(j['resource'] == 'calibration' for j in state['jobs']):
        return False
    now = time.monotonic()
    since = head.setdefault('eligible', now)
    quiet = not state['jobs'] and now - state.get('idle_since', -CALIBRATION_IDLE_S) >= CALIBRATION_IDLE_S
    # A trial cannot start until the current owners finish anyway. Keep
    # unrelated lanes open during that time. Freeze this set only once, so a
    # stream of new arrivals cannot perpetually move the drain boundary.
    active = {j['lease'] for j in state['jobs'] if j.get('active')}
    original = head.setdefault('owners', sorted(active))
    if (not quiet and now - since < wait / 2 and
            (now - since < CALIBRATION_YIELD_S or active.intersection(original))):
        return False
    pending.pop(0)
    return True


def _lifecycle():
    if str(TOOLS) not in sys.path:
        sys.path.insert(0, str(TOOLS))
    import workspace_lifecycle
    return workspace_lifecycle


def producer(workload, project=None):
    """Pin inputs through preparation, all child slots and final verification.

    This is a workspace reader, not a scheduler admission. An inherited timing
    or calibration window already excludes retirement for its entire duration.
    """
    if _inherited():
        owner = _authenticate()
        if owner['resource'] in EXCLUSIVE or owner.get('trial'):
            return nullcontext({})
    return _lifecycle().consumer(Path(project or ROOT), workload)


def output_producer(workload, output):
    """Pin the source and any separately managed parent before creating outputs."""
    path = Path(output).resolve()
    return producer(workload, next(p for p in (path, *path.parents) if p.exists()))


@contextmanager
def producers(workload):
    """Hold each selected project once across a multi-project run."""
    with ExitStack() as stack:
        held = {}
        def retain(project):
            path = Path(project).resolve(strict=True)
            if path not in held:
                held[path] = stack.enter_context(producer(workload, path))
            return held[path]
        outcome = retain(ROOT)
        yield retain, outcome
        for receipt in held.values():
            receipt['result'] = outcome.get('result', 0)


def _workspace(project, job, receipt, pending=None):
    if job.get('trial'):
        return nullcontext()
    consumer = pending.retry if pending else _lifecycle().consumer
    return consumer(Path(project or ROOT), job['resource'], receipt)


def _same_project(project, job, source):
    if ('project' in job and _project(project) != job['project']
            or source is not None and _lifecycle().managed_source(project) != source):
        raise SystemExit('Isolation project replaced while queued')


class _QueuedWait(str):
    """Typed refusal from _admit for genuine queued scheduler contention."""


def _restore_wait_expired(resource, elapsed, reason, wait, queued, state):
    exc = SlotWaitExpired(resource, elapsed, reason, wait=wait, queued=queued)
    exc.__dict__.update(state)
    return exc


class SlotWaitExpired(SystemExit):
    """Typed scheduler slot admission wait expiry. Subclasses SystemExit for CLI compatibility."""

    def __init__(self, resource, elapsed, reason, *, wait=None, queued=False):
        if type(queued) is not bool:
            raise TypeError('queued must be a bool')
        self.resource = resource
        self.elapsed = elapsed
        self.reason = str(reason)
        self.wait = wait
        self.queued = queued
        super().__init__(f'{resource} wait expired after {elapsed:.3f}s ({self.reason}).')

    def __reduce__(self):
        return (_restore_wait_expired,
                (self.resource, self.elapsed, self.reason, self.wait, self.queued, dict(self.__dict__)))


def valid_wait_expired(info, *, resource=None):
    """Authoritative validator for serialized queued slot-wait expiry metadata."""
    return (isinstance(info, dict) and set(info) == {'resource', 'reason', 'elapsed_s', 'wait_s'}
            and type(info['resource']) is str and info['resource'] in COST
            and (resource is None or info['resource'] == resource)
            and type(info['reason']) is str and bool(info['reason'])
            and type(info['elapsed_s']) in (int, float) and math.isfinite(info['elapsed_s'])
            and type(info['wait_s']) in (int, float) and math.isfinite(info['wait_s'])
            and info['elapsed_s'] >= info['wait_s'] >= 0)


def queued_wait_expired(exc, *, resource=None):
    """Serialize a typed queued SlotWaitExpired for local continuation, or return None."""
    if (not isinstance(exc, SlotWaitExpired) or exc.queued is not True
            or type(exc.elapsed) not in (int, float) or not math.isfinite(exc.elapsed)
            or type(exc.wait) not in (int, float) or not math.isfinite(exc.wait)
            or exc.elapsed < exc.wait):
        return None
    elapsed_s = round(exc.elapsed, 4)
    if elapsed_s < exc.wait:
        elapsed_s = exc.elapsed
    info = dict(resource=exc.resource, reason=exc.reason,
                elapsed_s=elapsed_s, wait_s=exc.wait)
    return info if valid_wait_expired(info, resource=resource) else None


def _remaining(receipt, started, wait, *, queued=False):
    now = time.monotonic()
    elapsed = now - started
    left = started + wait - now
    if left <= 0:
        raise SlotWaitExpired(receipt['resource'], elapsed, receipt['reason'],
                              wait=wait, queued=queued)
    return left


def _pause(receipt, delay, peers=()):
    """Charge only deliberate waiting to the last observed refusal."""
    start = time.monotonic()
    reason = receipt['reason']
    try:
        if peers and sys.platform == 'darwin':
            # Only the first eligible waiter sees a full class. Watch the
            # active leases, never our own queue writes. Deletion is a hint
            # to retry all admission checks, including pressure and FIFO.
            try:
                with ExitStack() as stack:
                    queue = select.kqueue()
                    stack.callback(queue.close)
                    root = _directory()
                    events = []
                    for name in peers:
                        try:
                            fd = os.open(root/name, os.O_EVTONLY | os.O_NOFOLLOW)
                        except FileNotFoundError:
                            return  # Released before registration.
                        stack.callback(os.close, fd)
                        events.append(select.kevent(fd, filter=select.KQ_FILTER_VNODE,
                                      flags=select.KQ_EV_ADD | select.KQ_EV_ONESHOT, fflags=select.KQ_NOTE_DELETE))
                    result = queue.control(events, 1, max(0, start + delay - time.monotonic()))
                    if not result or (not result[0].flags & select.KQ_EV_ERROR
                                      and result[0].fflags & select.KQ_NOTE_DELETE):
                        return
            except OSError:
                pass
            # Unavailable notifications and dead owners retain the timeout.
            delay = max(0, start + delay - time.monotonic())
        time.sleep(delay)
    finally:
        elapsed = time.monotonic() - start
        totals = receipt.setdefault('blocked_s', {})
        totals[reason] = totals.get(reason, 0) + elapsed
        context = receipt.pop('waiting_on', None)
        if context:
            detail = receipt.setdefault('reservation_s', {})
            detail[context] = detail.get(context, 0) + elapsed


@contextmanager
def _slot(resource, wait, project, trial=None, experiment=None, *, landscape=False, live_desk=False, fresh_menu=None,
          diagnostic_workers=None):
    if not math.isfinite(wait) or wait < 0:
        raise ValueError('Invalid wait')
    if live_desk and (resource != 'measure' or trial or experiment):
        raise RuntimeError('Live desk needs a fresh exclusive reservation')
    if fresh_menu is not None and (not landscape or project is not None):
        raise RuntimeError('Fresh menu needs a dedicated reservation on the player project')
    preflight(resource)
    job = _request(resource, project, trial, experiment)
    if diagnostic_workers is not None:
        if resource != 'editor' or trial or experiment or _inherited():
            raise ValueError('Worker trial needs a fresh Editor admission')
        maximum = require_capacity(resource, 1, diagnostic_workers, hardware())
        job.update(workers=diagnostic_workers, cost=_cost(resource, diagnostic_workers),
                   limit=min(job['limit'], maximum))
    if landscape:
        if resource != 'player' or trial or experiment or _inherited():
            raise RuntimeError('Need dedicated landscape admission')
        if hardware()['memory_mib'] * MIB < 3 * PLAYER_STOP_BYTES:
            raise RuntimeError('Insufficient physical memory for the landscape reservation')
        job.update(landscape=True, cost=[job['cost'][0], PLAYER_MIB, 1], limit=1)
        if fresh_menu is not None:
            job['fresh_menu'] = _menu_binding(fresh_menu)
    # Managed checks schedule independent scratch directories. Charge the
    # only sealed tree, keeping the scratch identity for exclusion and retry.
    source = (_lifecycle().managed_source(project)
              if resource == 'managed' and project is not None and wait and not trial else None)
    receipt = dict(resource=resource, result=1, limit=job['limit'], workers=job['workers'],
                   queue_s=0, run_s=0, started_s=None, ended_s=None, per_min=None, pressure=None, reason='waiting')
    saved = {key: os.getenv(key) for key in ('MERIDIAN_OWNER', 'MERIDIAN_TICKET', 'MERIDIAN_JOB_WORKERS')}
    started = begin = pin = None
    enrolled = False
    desk_owners = None
    # Attach before queueing. Release after the child group, gate and descriptor,
    # outside both the queue and execution clocks.
    try:
        with ExitStack() as stack:
            try:
                # No queue row, scheduler lock or reader pin while waiting on
                # another reservation. Back off between full registry scans.
                pending = None
                disk_wait = 0
                delay = .2
                queued_wait = False
                functional_wait = resource in COST and not trial and not landscape and not live_desk
                while True:
                    try:
                        stack.enter_context(_workspace(source.path if source else project, job, receipt, pending))
                        break
                    except _lifecycle().ReservationOverlap as overlap:
                        blocked = time.monotonic()
                        if not wait or resource not in COST:
                            raise
                        needs_wait = overlap.wait_needed()
                        if pending is None:
                            started = blocked
                            receipt['reason'] = str(overlap)
                        # Keep the latest claims for revalidation without resetting the deadline.
                        pending = overlap.with_traceback(None)
                    if needs_wait:
                        _same_project(project, job, source)
                        _pause(receipt, min(delay, _remaining(receipt, started, wait)))
                        delay = min(delay * 2, 4)
                    _same_project(project, job, source)
                    disk_wait = wait - _remaining(receipt, started, wait)
                if pending:
                    _same_project(project, job, source)
                lease = stack.enter_context(_open())
                # Successful attachment and descriptor setup remain outside both
                # clocks. Only the time blocked by storage consumes queue time.
                started = time.monotonic() - disk_wait
                contended = pending is not None
                while True:
                    with _registry() as state:
                        # A wakeup or registry lock can consume the entire remainder.
                        if contended:
                            _remaining(receipt, started, wait, queued=queued_wait)
                        if pin is None:
                            pin = tempfile.NamedTemporaryFile(dir=_directory(), prefix='lease-', delete=False)
                            fcntl.flock(pin, fcntl.LOCK_EX)
                            job['lease'] = Path(pin.name).name
                        # The supervised desk needs an idle machine, but a long
                        # owner can still share with unrelated functional work.
                        # Freeze the original leases once. Later arrivals never
                        # extend this yield. Enroll and drain normally on release.
                        if live_desk and not enrolled:
                            active = {j['lease'] for j in state['jobs']
                                      if j['active'] and j['resource'] in COST and not j.get('trial')}
                            desk_owners = active if desk_owners is None else desk_owners & active
                        if enrolled:
                            job = next(item for item in state['jobs'] if item['lease'] == job['lease'])
                        elif not desk_owners and (resource != 'calibration' or _calibration_ready(state, job['lease'], wait)):
                            state['jobs'].append(job)
                            enrolled = True
                        reason = (_admit(state, job, lease, receipt) if enrolled
                                  else 'live desk yielding to original owners' if desk_owners
                                  else 'yielding to functional work or an earlier calibration')
                    receipt['queue_s'] = round(time.monotonic() - started, 4)
                    if not reason:
                        break
                    receipt['reason'] = str(reason)
                    queued_wait = functional_wait and isinstance(reason, _QueuedWait)
                    contended = live_desk or resource in COST and not trial
                    peers = desk_owners or ()
                    if contended and reason in (CLASS_LIMIT, TEST_LIMIT):
                        classes = TEST_CLASSES if reason == TEST_LIMIT else (resource,)
                        peers = [item['lease'] for item in state['jobs']
                                 if item['active'] and item['resource'] in classes]
                    _pause(receipt, min(4 if desk_owners else .20,
                                        _remaining(receipt, started, wait, queued=queued_wait)), peers)
                _same_project(project, job, source)
                # A successful sensor pass can itself be late. Unwind the lease
                # before publishing credentials or starting the command clock.
                if contended:
                    _remaining(receipt, started, wait, queued=queued_wait)
                begin = time.monotonic()
                receipt.update(reason='admitted', result=0, started_s=begin)
                os.environ.update(MERIDIAN_OWNER=str(job['pid']), MERIDIAN_TICKET=job['ticket'])
                if job['workers'] is not None:
                    os.environ['MERIDIAN_JOB_WORKERS'] = str(job['workers'])
                else:
                    os.environ.pop('MERIDIAN_JOB_WORKERS', None)
                if wait:
                    print(f'{resource} slot acquired after {receipt["queue_s"]:.3f}s', file=sys.stderr)
                yield receipt
            except BaseException as exc:
                receipt['result'] = (exc.code if isinstance(exc, SystemExit) and isinstance(exc.code, int)
                                     else 130 if isinstance(exc, KeyboardInterrupt) else 1)
                raise
            finally:
                if begin is not None:
                    receipt['ended_s'] = time.monotonic()
                    receipt['run_s'] = round(receipt['ended_s'] - begin, 4)
                    for key, value in saved.items():
                        if value is None:
                            os.environ.pop(key, None)
                        else:
                            os.environ[key] = value
                elif started is not None:
                    receipt['queue_s'] = round(time.monotonic() - started, 4)
                if pin is not None:
                    try:
                        with _registry() as state:
                            if begin is not None:
                                receipt['per_min'] = _finish(state, job, receipt['run_s'], receipt['result'],
                                                             receipt.get('scenario'))
                            state['jobs'] = [item for item in state['jobs'] if item['lease'] != job['lease']]
                            if resource == 'calibration' and not enrolled:
                                state['calibrations'] = [p for p in state.get('calibrations', [])
                                                         if p['lease'] != job['lease']]
                            if begin is not None and not any(item['active'] for item in state['jobs']):
                                state['idle_since'] = time.monotonic()
                            Path(pin.name).unlink(missing_ok=True)
                    finally:
                        pin.close()
    finally:
        if started is not None:
            # Report after releasing the scheduler descriptor and workspace pin.
            # A failed optional boot probe must not change the command outcome.
            receipt['boot'] = None
            with suppress(Exception):
                receipt['boot'] = _lifecycle()._boot()
            for field in ('blocked_s', 'reservation_s'):
                if field in receipt:
                    receipt[field] = {k: round(v, 4) for k, v in receipt[field].items()}
            print('MERIDIAN_JOB ' + json.dumps(receipt, separators=(',', ':')), file=sys.stderr)


@contextmanager
def slot(resource='native', wait=0, project=None, *, landscape=False, live_desk=False, fresh_menu=None):
    if resource not in (*COST, 'measure'):
        raise ValueError('Unknown isolation class')
    owner = _authenticate() if _inherited() else None
    if live_desk and owner:
        raise RuntimeError('Live desk needs a fresh exclusive reservation')
    if (landscape or fresh_menu is not None) and owner:
        raise RuntimeError('Landscape needs a fresh launcher')
    if owner and owner['resource'] != 'calibration':
        _compatible(owner, resource, project)
        yield {}
        return
    with _slot(resource, wait, project, owner, landscape=landscape, live_desk=live_desk,
               fresh_menu=fresh_menu) as receipt:
        yield receipt


@contextmanager
def calibration(resource, limit, wait=0, workers=None):
    """Drain the machine. Only explicit, distinct child projects may enter a trial."""
    if _inherited():
        raise SystemExit('Calibration requires a fresh, isolated launcher')
    if workers is None:
        workers = WORKERS.get(resource, 1)
    require_capacity(resource, limit, workers, hardware())
    with _window(wait, dict(resource=resource, limit=limit, workers=workers)) as receipt:
        yield receipt


@contextmanager
def workload(wait=0):
    """Compare whole runners exclusively, retaining normal child admissions."""
    if _inherited():
        raise SystemExit('Workload comparison requires a fresh, isolated launcher')
    with _window(wait, dict(resource='workload')) as receipt:
        yield receipt


@contextmanager
def _window(wait, experiment):
    with _slot('calibration', wait, None, experiment=experiment) as receipt:
        # The registry excludes other admitted jobs. Also account for programs
        # started outside our launchers before starting the measurement clock.
        with redirect_stdout(sys.stderr):
            _check("calibration-start", False)
        try:
            yield receipt
        finally:
            _check("calibration-end-preview", False)


def _darwin_eperm(error):
    # XNU killpg1 can find the group but skip every member during reaping.
    return sys.platform == 'darwin' and error.errno == errno.EPERM


def _group_gone(group, process, denied):
    deadline = time.monotonic() + 2
    while True:
        if process is not None:
            process.poll()
        try:
            os.killpg(group, 0)
        except ProcessLookupError:
            return True
        except PermissionError as error:
            if not _darwin_eperm(error) or time.monotonic() >= deadline:
                raise
        else:
            if denied is not None:
                raise denied  # Still signalable. The original refusal was real.
            if time.monotonic() >= deadline:
                return False
        time.sleep(.04)


def _terminate(group, process=None):
    # Address only the private session we created. A shell may have already
    # exited while a grandchild is still working or ignoring TERM.
    for sig in (signal.SIGTERM, signal.SIGKILL):
        denied = None
        try:
            os.killpg(group, sig)
        except ProcessLookupError:
            break
        except PermissionError as error:
            if not _darwin_eperm(error) or (process is not None and process.poll() is None):
                raise
            # A reaped leader is insufficient. Only ESRCH for the entire
            # group can clear this refusal. Never escalate a denied signal.
            denied = error
        if _group_gone(group, process, denied):
            break
    else:
        raise OSError(errno.EBUSY, 'Owned process group still active after SIGKILL')
    if process is not None:
        process.wait()


def _watch(process):
    """An EOF guard holds the pinned files if SIGKILL bypasses Python cleanup."""
    # Popen exposes only the parent's ends of pipes it created. An inherited
    # stdin writer would keep a helper waiting for EOF after communicate().
    pipes = tuple(stream.fileno() for stream in (process.stdin, process.stdout, process.stderr)
                  if stream is not None)
    reader, writer = os.pipe()
    try:
        child = os.fork()
    except BaseException:
        os.close(reader)
        os.close(writer)
        raise
    if not child:
        try:
            os.close(writer)
            for fd in pipes:
                os.close(fd)
            os.setsid()
            for sig in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
                signal.signal(sig, signal.SIG_IGN)
            if not os.read(reader, 1):
                _terminate(process.pid)
        finally:
            os._exit(0)
    os.close(reader)
    return child, writer


def _retire_process(child, guard):
    try:
        _terminate(child.pid, child)
    finally:
        try:
            child.__exit__(None, None, None)
        finally:
            # Even refused cleanup must retire the sentinel and its
            # duplicate locks before the scheduler releases the lease.
            if guard:
                sentinel, writer = guard
                try:
                    os.write(writer, b'.')
                finally:
                    os.close(writer)
                    os.waitpid(sentinel, 0)


def _player_room(data, host, *, fresh=False):
    used = data.get('used_mib')
    available = data.get('memory_free_pct')
    if not (data.get('degraded') is False and data.get('pressure_level') == 1
            and type(available) in (int, float) and MIN_AVAILABLE_PCT < available <= 100
            and type(used) in (int, float) and 0 < used <= host['memory_mib']):
        if fresh:
            raise RuntimeError('Unsafe or unavailable player memory counters')
        return False
    limit_mib = host['memory_mib'] * (100 - PLAYER_HOST_RESERVE_PCT) // 100
    return used + PLAYER_MIB <= limit_mib


def _exclusive_preview_limit(job, regular):
    # An isolated lease excludes every other job. The supervised host
    # headroom check still charges the full game before each launch.
    if (job.get("resource") != "measure" or job.get("trial") or job.get("landscape") or
            job.get("pid") != os.getpid() or not job.get("active") or
            hardware()["memory_mib"] * MIB < 3 * PLAYER_STOP_BYTES or
            regular != PLAYER_STOP_BYTES or not _player_budget_valid()):
        raise RuntimeError("Missing exclusive preview reservation")
    return regular


def _player_budget_valid():
    return (0 < PLAYER_STOP_BYTES <= PLAYER_MIB * MIB < PLAYER_STOP_BYTES + MIB and
            COST['player'][1] == COST['gpu'][1] == PLAYER_MIB and
            0 < PLAYER_SAMPLE_SEC <= .1 and MIN_AVAILABLE_PCT >= 12)


def _landscape_limit(job):
    if (not _player_budget_valid() or job.get('resource') != 'player'
            or not job.get('landscape') or job.get('trial')
            or job.get('pid') != os.getpid() or not job.get('active')
            or job.get('cost', [])[1:] != [PLAYER_MIB, 1]
            or hardware()['memory_mib'] * MIB < 3 * PLAYER_STOP_BYTES):
        raise RuntimeError('Missing dedicated landscape reservation')
    return PLAYER_STOP_BYTES


def _menu_binding(environment, *, launch=None):
    # Validate before enrollment and again at the point of use. A hash of
    # caller-supplied flags alone cannot establish a qualified Watch case.
    if str(TOOLS) not in sys.path:
        sys.path.insert(0, str(TOOLS))
    from watch import verify_menu_reservation
    try:
        verify_menu_reservation(ROOT, environment, launch=launch)
    except (KeyError, ValueError, TypeError, OSError, SystemExit) as exc:
        raise RuntimeError(f"Invalid fresh menu controls: {exc}") from exc
    controls = sorted((key, value) for key, value in environment.items()
                      if key.startswith(("CROSSING_", "ATLAS_", "DYLD_", "METAL_", "MTL_"))
                      or key in ("HOME", "TMPDIR", "CFFIXED_USER_HOME", "DOTNET_CLI_HOME", "F17_GPU"))
    return hashlib.sha256(json.dumps(controls).encode()).hexdigest()


def _desk_limit(job, regular, environment, *, launch=None):
    if "CROSSING_WATCH_FRESH_MENU" not in environment and "fresh_menu" not in job:
        return _exclusive_preview_limit(job, regular)
    if (regular != PLAYER_STOP_BYTES or job.get("project") != _project(None) or
            job.get("fresh_menu") != _menu_binding(environment, launch=launch)):
        raise RuntimeError("Changed or unreserved fresh menu capture")
    return _landscape_limit(job)


def _game_executable(executable):
    return Path(executable).name == 'The Crossing'


def _ordinary_game_lease(job):
    # An exclusive measurement drains the host rather than sharing a
    # functional slot. Never treat a dedicated preview as a generic lease.
    if job.get('active') and not job.get('landscape'):
        if job.get('resource') == 'measure' and not job.get('trial'):
            return
        if job.get('resource') in ('player', 'gpu') and job.get('cost', [])[1:2] == [PLAYER_MIB]:
            return
    raise RuntimeError('Missing game memory reservation')


def _player_limit(argv, *, declared=False):
    # Watch, scale sessions and signed menus execute the game directly.
    # Declared non-game tool probes can impose a smaller local budget.
    game = _game_executable(argv[0])
    if not (game or declared):
        return None
    reading = player_memory(os.getpid())
    if reading['pressure'] != 1 or not MIN_AVAILABLE_PCT < reading['available_pct'] <= 100:
        raise RuntimeError('Player memory pressure before launch')
    physical = hardware()['memory_mib'] * MIB
    if not game and COST['player'][1] < PLAYER_MIB:
        return min(COST['player'][1] * MIB, physical // 4)
    if not _player_budget_valid():
        raise RuntimeError('Inconsistent game memory reservation')
    return PLAYER_STOP_BYTES if physical >= 3 * PLAYER_STOP_BYTES else physical // 4


@contextmanager
def _player_guard(child, limit, trace=None):
    """Keep watching while the owner is blocked in communicate, wait or IPC."""
    if limit is None:
        yield
        return
    stop = threading.Event()
    began = time.monotonic()
    stats = dict(limit_bytes=limit, peak_footprint=0, peak_resident=0, samples=0,
                 high_water=[])
    samples = queue.SimpleQueue()

    def persist():
        try:
            with Path(trace).open('x', encoding='utf-8') as output:
                while (point := samples.get()) is not None:
                    print(json.dumps(point, separators=(',', ':')), file=output, flush=True)
        except OSError as exc:
            stats['trace_error'] = str(exc)

    def absent():
        # Signal zero checks this PID without signalling it. Denied access
        # or any other error cannot establish that the process is gone.
        try:
            os.kill(child.pid, 0)
        except ProcessLookupError as exc:
            return exc.errno == errno.ESRCH
        except OSError:
            pass
        return False

    def record(r):
        previous = max(stats['peak_footprint'], stats['peak_resident'])
        stats['samples'] += 1
        stats['peak_footprint'] = max(stats['peak_footprint'], r['footprint'])
        stats['peak_resident'] = max(stats['peak_resident'], r['resident'])
        # Keep evidence of rapid growth without per-sample logging
        # or blocking the safety thread behind a log reader.
        step = max(1, limit // 16)
        if stats['samples'] == 1 or max(r['footprint'], r['resident']) // step > previous // step:
            stats['high_water'].append([round(time.monotonic() - began, 3),
                                        r['footprint'], r['resident']])
            if trace is not None:
                samples.put(stats['high_water'][-1])

    def observe():
        identity = None
        while not stop.is_set() and child.poll() is None:
            try:
                r = player_memory(child.pid)
                if not r['started'] or (identity is not None and r['started'] != identity):
                    raise RuntimeError('player identity changed')
                empty = not (r['footprint'] or r['resident'])
                # Terminal ledgers are still subject to both stops. Only
                # populated live readings count toward sampling coverage.
                if not empty and not r['exited']:
                    record(r)
                if max(r['footprint'], r['resident']) >= limit:
                    raise RuntimeError('player exceeded its memory reservation')
                if r['pressure'] != 1 or not MIN_AVAILABLE_PCT < r['available_pct'] <= 100:
                    raise RuntimeError('host memory pressure during player run')
                # Darwin can publish the exit or clear the ledgers before waitpid
                # observes it. Only the owned child's exit ends monitoring.
                if r['exited'] or (empty and identity is not None):
                    try:
                        child.wait(timeout=PLAYER_SAMPLE_SEC)
                        return
                    except subprocess.TimeoutExpired:
                        reason = 'reported exit' if r['exited'] else 'empty memory ledgers'
                        raise RuntimeError(f'live player has {reason}') from None
                # Allow one startup reading with empty ledgers. Pin its
                # identity so a second empty reading needs a confirmed exit.
                identity = r['started']
            except Exception as exc:
                # The owner can reap the child in waitpid before Popen
                # publishes its returncode. poll() can still report None
                # while the owner holds the wait lock. Never give a live
                # player a grace period for missing telemetry.
                gone = (sys.platform == 'darwin' and isinstance(exc, ProcessLookupError)
                        and exc.errno == errno.ESRCH and absent())
                if gone and stats['samples']:
                    if child.returncode is None:
                        stop.wait(PLAYER_SAMPLE_SEC)
                    if child.returncode == 0:
                        return
                stats['failure'] = str(exc)
                # Do not wait for a Unity render loop to handle TERM on
                # memory exhaustion. Popen owns this unreaped child only.
                if not gone and child.poll() is None:
                    child.kill()
                return
            stop.wait(PLAYER_SAMPLE_SEC)

    if trace is not None:
        writer = threading.Thread(target=persist, name='Crossing memory trace', daemon=True)
        writer.start()
    thread = threading.Thread(target=observe, name='Crossing player footprint', daemon=True)
    thread.start()
    try:
        yield
    finally:
        stop.set()
        thread.join()
        if trace is not None:
            samples.put(None)
            writer.join()
        stats['elapsed_s'] = round(time.monotonic() - began, 3)
        stats['coverage'] = 'sampled' if stats['samples'] else 'no-valid-samples'
        if not stats['samples'] and child.returncode == 0:
            stats.setdefault('failure', 'no live memory sample')
        print('MERIDIAN_PLAYER_MEMORY ' + json.dumps(stats, separators=(',', ':')),
              file=sys.stderr, flush=True)
        if 'failure' in stats:
            raise RuntimeError('Player memory stop: ' + stats['failure'])


@contextmanager
def process(argv, *, declared_player=False, memory_trace=None, **options):
    """Own a private group and keep its reservation until all its children exit."""
    if not argv:
        raise SystemExit('Expected a command')
    previous = {}
    retiring = False
    pending = None

    def interrupted(signum, _):
        nonlocal pending
        if retiring:
            # Finish the current signal/probe sequence under the lease. A
            # second termination attempt could retry a denied signal.
            pending = pending or signum
        elif signum == signal.SIGINT:
            raise KeyboardInterrupt
        else:
            raise SystemExit(128 + signum)

    game = _game_executable(argv[0]) or (declared_player and COST['player'][1] == PLAYER_MIB)
    if (game and options.get('shell') or options.get('executable') is not None and
            (game or _game_executable(options['executable']))):
        raise ValueError('Launch the game executable directly')
    limit = _player_limit(argv, declared=declared_player)
    if memory_trace is not None and limit is None:
        raise ValueError('Expected a monitored player for the memory trace')
    environment = options.get("env")
    if environment is None:
        environment = os.environ if limit is not None else {}
    desk = environment.get("CROSSING_WATCH_LIVE_DESK")
    supervised = desk is not None or 'CROSSING_WATCH_LANDSCAPE' in environment
    if supervised and (limit is None or memory_trace is None):
        raise ValueError("A supervised preview must use the monitored Watch player")
    job = _authenticate() if game or supervised or limit is not None and _inherited() else {}
    if desk is None and ("CROSSING_WATCH_FRESH_MENU" in environment or "fresh_menu" in job):
        raise RuntimeError("Missing fresh menu desk")
    if supervised:
        queue = environment.get("CROSSING_WATCH_RIVER_QUEUE")
        if desk is not None:
            if (desk != "1" or "CROSSING_WATCH_LANDSCAPE" in environment or queue is not None
                    or limit != PLAYER_STOP_BYTES or not 0 < PLAYER_SAMPLE_SEC <= .1
                    or MIN_AVAILABLE_PCT < 12 or environment.get("CROSSING_GPU_TAGS","0") != "0"):
                raise RuntimeError("Invalid supervised live desk admission")
            launch = (argv, options.get("cwd"), memory_trace, job.get("workers"))
            limit = _desk_limit(job, limit, environment, launch=launch)
        elif queue == "queue-v1":
            limit = _exclusive_preview_limit(job, limit)
        elif queue is None:
            limit = _landscape_limit(job)
        else:
            raise RuntimeError("Invalid river queue control")
        if not _player_room(sample(None), hardware(), fresh=True):
            # A healthy usage reading alone can cross the budget during
            # handoff. Revalidate once without sleeping under the lease.
            # Exclusive measurements never retry a prelaunch refusal.
            if job.get('landscape'):
                owner = _authenticate()
                limit = _desk_limit(owner, limit, environment, launch=launch) if desk is not None else _landscape_limit(owner)
            if not job.get('landscape') or not _player_room(sample(None), hardware(), fresh=True):
                raise RuntimeError('Insufficient landscape memory headroom before launch')
    elif game:
        # Stage, ordinary Watch, Atlas and measurements all run the game.
        # Recheck the held lease (including a lease inherited from a wrapper)
        # and current host usage after preparation, before creating the child.
        _ordinary_game_lease(job)
        if not _player_room(sample(None), hardware(), fresh=True):
            raise RuntimeError('Insufficient player memory headroom before launch')
    child = subprocess.Popen(argv, start_new_session=True, **options)
    guard = None
    try:
        guard = _watch(child)
        if threading.current_thread() is threading.main_thread():
            for sig in (signal.SIGTERM, signal.SIGHUP, signal.SIGINT):
                if sig == signal.SIGINT and signal.getsignal(sig) is not signal.default_int_handler:
                    continue
                previous[sig] = signal.signal(sig, interrupted)
        with _player_guard(child, limit, memory_trace):
            yield child
    finally:
        retiring = True
        try:
            _retire_process(child, guard)
        finally:
            for sig, handler in previous.items():
                signal.signal(sig, handler)
        if pending is not None:
            retiring = False
            interrupted(pending, None)


def command(argv, *, timeout=None, check=False, **options):
    """Bound the owned session, including helpers spawned by the immediate job."""
    options.setdefault('stdin', subprocess.DEVNULL)
    with process(argv, **options) as child:
        stdout, stderr = child.communicate(timeout=timeout)
        result = subprocess.CompletedProcess(argv, child.returncode, stdout, stderr)
        if check:
            result.check_returncode()
        return result


def run(command, timeout=None):
    """Reap the owned process group before releasing its capacity."""
    try:
        with ExitStack() as owners:
            options = {}
            if (len(command) == 2 and command[1] == "build" and
                    Path(command[0]).resolve() == Path.cwd() / "Tools/editor.sh"):
                _lifecycle()  # Use the same project Tools import path as admission.
                import stage_guard
                inherited = stage_guard.inherited_descriptor()
                if inherited is not None:
                    lock = owners.enter_context(stage_guard.hold(Path.cwd(), inherited=inherited))
                    options = lock.child_options()
            child = owners.enter_context(process(command, **options))
            result = child.wait(timeout=timeout)
            return result if result >= 0 else 128 - result
    except subprocess.TimeoutExpired:
        print(f'Owned job timed out after {timeout:g}s', file=sys.stderr)
        return 124


def blockers(processes):
    return [Path(line.strip()).name for line in processes.splitlines()
            if Path(line.strip()).name in BLOCKERS]


def measurement_sessions():
    """Spot user sessions a scheduler drain cannot retire. Never grant admission here."""
    rows = subprocess.check_output(['/bin/ps', '-axo', 'comm='], text=True, timeout=5)
    return sorted(MEASUREMENT_ONLY.intersection(blockers(rows)))


def _supports(resource, name):
    if name == 'Blender':
        return resource in ('blender', 'gpu')
    if name in ('The Crossing', 'Meridian', 'CrossingServer'):
        return resource in ('native', 'editor', 'player', 'gpu')
    if name in ('Unity Hub', 'Unity Hub Helper') or name in MEASUREMENT_ONLY:
        return False
    return resource in ('editor', 'gpu')


def _other_blockers(*, trial, live_desk=False):
    rows = subprocess.check_output(['/bin/ps', '-axo', 'pid=,ppid=,comm='], text=True)
    parents, tasks = {}, []
    for line in rows.splitlines():
        fields = line.split(None, 2)
        if len(fields) == 3:
            pid, ppid, command = fields
            parents[int(pid)] = int(ppid)
            name = Path(command.strip()).name
            if name in BLOCKERS and (trial or name not in MEASUREMENT_ONLY):
                tasks.append((int(pid), name))
    if live_desk and parents.get(os.getpid()) != os.getppid():
        raise RuntimeError("Missing fresh menu owner in process survey")
    with _registry() as state:
        owners = {job['pid']: job for job in state['jobs'] if job['active'] and job['resource'] in COST}
    busy = []
    for pid, name in tasks:
        # An outer peer must not hide this launcher's own exiting helpers.
        owner = owners.get(_nearest_owner(pid, owners, parents))
        if (not owner or owner['ticket'] == os.environ['MERIDIAN_TICKET'] or not _supports(owner['resource'], name)
                or live_desk and name in ('The Crossing', 'Meridian')):
            busy.append(name)
    return busy


def check(label):
    # A process survey may run in the calling checkout for an external project.
    # It grants no permission to reuse that project's lease.
    owner = _authenticate() if _inherited() else {}
    # Calibration children need peer filtering, but they are timed too.
    _check(label, owner.get('resource') in COST, trial=bool(owner.get('trial')))


def check_live_desk(label, environment):
    # A fresh menu needs its own bound, full-GPU player lease. The pinned
    # live desk still drains all jobs, checks idle and holds LOCK_EX.
    if (label not in ("watch-start", "watch-exit") or
            environment.get("CROSSING_WATCH_LIVE_DESK") != "1" or
            environment.get("CROSSING_WATCH_LOBBY") != "1" or
            environment.get("CROSSING_WATCH_RECORD") != "1" or
            environment.get("CROSSING_GPU_TAGS", "0") != "0" or
            any(key in environment for key in ("CROSSING_GPU_CONTROL", "CROSSING_EXPERIMENT",
                "CROSSING_WATCH_REPLAY", "CROSSING_WATCH_WORKLOAD", "CROSSING_WATCH_TIMING",
                "CROSSING_WATCH_LANDSCAPE", "CROSSING_WATCH_RIVER_QUEUE"))):
        raise RuntimeError("Invalid supervised live desk session")
    job = _authenticate()
    _desk_limit(job, PLAYER_STOP_BYTES, environment)
    _check(label, "fresh_menu" in job, live_desk=True)


def _check(label, functional, *, trial=False, live_desk=False):
    idle = []
    for attempt in range(90):
        if functional:
            busy = _other_blockers(trial=trial, live_desk=live_desk)
        else:
            busy = blockers(subprocess.check_output(['/bin/ps', '-axo', 'comm='], text=True))
            if live_desk:
                busy = [name for name in busy if name not in MEASUREMENT_ONLY]
        # Hold the functional Editor slot through helper teardown. Watch
        # retains its startup guard. Never retry a timing or capture here.
        draining = (functional and not trial and attempt < 2 and
                    label in ('crossing-editor-exit-preview', 'watch-start') and
                    set(busy) <= {'Unity', 'UnityShaderCompiler', 'UnityPackageManager'})
        if busy and (draining or set(busy) == {'zenserver'} or
                     (attempt < 10 and set(busy) == {'UnityPackageManager'})):
            time.sleep(2)
            continue
        if busy:
            sys.exit(f"{label} blocked by {', '.join(sorted(set(busy)))}")
        if functional or label.endswith("-preview"):
            return
        stats = subprocess.check_output(["/usr/sbin/iostat", "-C", "-w", "1", "-c", "3"], text=True)
        idle = [int(row.split()[-4]) for row in stats.splitlines()[-2:]]
        if min(idle) >= 85:
            print(datetime.now().isoformat(timespec="seconds"), label, "no blockers, CPU idle", idle, flush=True)
            return
    if busy:
        sys.exit(f"{label} blocked by {busy}")
    sys.exit(f"CPU busy before {label}. Last idle percentages {idle}")


def _diagnostic_activation(log, started_ns, receipt):
    """Unity reports queue creation separately from the requested argument."""
    if log.stat().st_mtime_ns < started_ns:
        raise ValueError('Stale diagnostic Editor log')
    prefix = 'JobSystem: Creating JobQueue using job-worker-count value '
    with log.open(errors='replace') as stream:
        counts = [line.removeprefix(prefix).strip() for line in stream if line.startswith(prefix)]
    if counts != [str(receipt['workers'])]:
        raise ValueError(f"Expected {receipt['workers']} diagnostic Editor workers, observed {counts}")
    receipt['editor_workers_active'] = receipt['workers']


def main(argv):
    if argv[:1] == ['owned-player'] and len(argv) >= 2:
        # Atlas launches here *inside* the existing mesh wrapper after it
        # switches to the private HOME. Watch the player, never env or bash.
        if owned(project=Path.cwd()) not in ('player', 'gpu', 'measure'):
            raise SystemExit('Incompatible player lease')
        result = command(argv[1:], declared_player=True)
        return result.returncode if result.returncode >= 0 else 128 - result.returncode
    if argv[:1] == ['preflight'] and len(argv) == 2 and argv[1] in (*COST, *EXCLUSIVE):
        # A shell launcher calling 'owned' from a grandchild must see the
        # process tree even when the resource itself is an ordinary compiler.
        preflight(argv[1], descendants=True)
        require_counter_access(argv[1])
        return 0
    if argv[:1] == ['owned'] and len(argv) == 4 and argv[2] == '--project':
        owned(argv[1], argv[3])
        return 0
    if argv[:1] == ['owned'] and len(argv) in (1, 2):
        owned(argv[1] if len(argv) == 2 else None)
        return 0
    if argv[:1] == ['check'] and len(argv) == 2:
        return check(argv[1])
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--resource', choices=(*COST, 'measure'), default='native')
    parser.add_argument('--diagnostic-workers', type=int, choices=(3, 6, 9, 12))
    parser.add_argument('--project', type=Path, help='isolated project directory (default: this checkout)')
    parser.add_argument('--wait', type=float, default=0, help='seconds to wait for admission')
    parser.add_argument('--timeout', type=float, help='maximum wall seconds for the owned process group')
    parser.add_argument('command', nargs=argparse.REMAINDER)
    a = parser.parse_args(argv)
    if not math.isfinite(a.wait) or a.wait < 0 or (a.timeout is not None and
            (not math.isfinite(a.timeout) or a.timeout <= 0)):
        parser.error('Invalid wait or timeout')
    if a.command[:1] == ['--']:
        a.command.pop(0)
    if not a.command:
        parser.error('Expected a command')
    if a.diagnostic_workers is not None and (a.resource != 'editor' or a.project is not None
            or _inherited() or a.command != ['./Tools/editor.sh', 'diagnostics']):
        parser.error('Worker trial requires a fresh diagnostic Editor build')

    def interrupt(signum, frame):
        raise SystemExit(128 + signum)

    old = {s: signal.signal(s, interrupt) for s in (signal.SIGTERM, signal.SIGHUP)}
    try:
        admission = (slot(a.resource, a.wait, a.project) if a.diagnostic_workers is None else
                     _slot(a.resource, a.wait, None, diagnostic_workers=a.diagnostic_workers))
        with admission as receipt:
            started_ns = time.time_ns()
            receipt['result'] = run(a.command, a.timeout)
            if a.diagnostic_workers is not None and receipt['result'] == 0:
                _diagnostic_activation(Path('Logs/diagnostics.log'), started_ns, receipt)
            return receipt['result']
    except (ValueError, OSError) as exc:
        raise SystemExit(f'Isolation failed: {exc.strerror if isinstance(exc, OSError) and exc.strerror else exc}') from None
    finally:
        for sig, handler in old.items():
            signal.signal(sig, handler)


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
