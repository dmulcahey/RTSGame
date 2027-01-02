"""Private workspace ownership, admission and verified retirement.

A seal never doubles as an accounting ledger. The small durable record sits
outside the project. The scheduler holds a shared pin from request to child
exit (also inherited by its crash guard). Retirement takes the exclusive pin,
the scheduler's maintenance exclusion and the source lease. The accounting
gate serializes only short metadata operations, never archiving or deletion.
"""
from contextlib import ExitStack, contextmanager
from dataclasses import dataclass
import ctypes
import fcntl
import gzip
import hashlib
import json
import math
import os
from pathlib import Path
import pwd
import re
import shutil
import stat
import struct
import subprocess
import sys
import tarfile
import tempfile
import time
import uuid
import zlib

import workspace as ws
from workspace import require, unique

GIB = 1 << 30
# Private tooling policy. Override individual byte/second values in policy.json
# beside the registry. Scratch totals include estimates and can double-count
# shared APFS extents. Only the filesystem reports actual free space.
DEFAULTS = dict(soft_bytes=40*GIB, intervention_bytes=64*GIB,
                warm_bytes=12*GIB, archive_bytes=15*GIB, logs_bytes=GIB,
                minimum_free_bytes=150*GIB, critical_free_bytes=75*GIB,
                create_bytes=GIB, editor_bytes=8*GIB, managed_bytes=GIB,
                grace_s=30, retry_s=900, warn_after=3)
RETENTION = ('held', 'disposable', 'warm')
SYSTEM_TEMP = Path('/private/tmp')
_BOOT_UNSET = object()
ERRORS = (OSError, ValueError, KeyError, TypeError, subprocess.SubprocessError)
LOCKS = ('Crossing/Temp/UnityLockfile', 'Crossing/Library/Pipeline/.unity-pipeline-port',
         'Crossing/Library/DataStore/uds.db-lock', 'Crossing/Library/DataStore/uds.lock')


def _maintenance(project=None):
    if 'isolation' not in sys.modules:
        sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'benchmark'))
    import isolation
    return isolation.maintenance(project=project)


def _private(path, *, directory=False):
    info = path.lstat()
    kind = stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode) and info.st_nlink == 1
    require(kind and info.st_uid == os.getuid() and info.st_mode & 0o077 == 0
            and path.resolve(strict=True) == path, f'Unsafe lifecycle path {path}')
    return info


def home(*, create=True):
    parent = Path(pwd.getpwuid(os.getuid()).pw_dir)/'Library/Developer/Crossing'
    root = Path(os.environ.get('CROSSING_WORKSPACE_HOME', parent/'Workspaces'))
    require(root.is_absolute() and root.resolve() == root, 'Use a direct private CROSSING_WORKSPACE_HOME')
    require(not any(os.path.lexists(p/ws.SEAL) for p in (root, *root.parents)),
            'Lifecycle store inside a workspace')
    if create:
        root.mkdir(exist_ok=True, mode=0o700)
    require(root.is_dir(), "Missing workspace registry")
    _private(root, directory=True)
    return root


def _json(path):
    _private(path)
    return json.loads(path.read_bytes(), object_pairs_hook=unique)


def policy(root):
    path = root/'policy.json'
    overrides = _json(path) if os.path.lexists(path) else {}
    require(isinstance(overrides, dict) and overrides.keys() <= DEFAULTS.keys()
            and all(type(n) is int and n >= 0 for n in overrides.values()), 'Invalid storage policy')
    limits = DEFAULTS | overrides
    require(limits['soft_bytes'] <= limits['intervention_bytes']
            and limits['critical_free_bytes'] <= limits['minimum_free_bytes']
            and limits['warn_after'] and limits['retry_s'], 'Inconsistent storage policy')
    return limits


def _atomic(path, data):
    with tempfile.NamedTemporaryFile(dir=path.parent, prefix='.write-', delete=False) as out:
        tmp = Path(out.name)
        try:
            out.write(data)
            out.flush()
            os.fsync(out.fileno())
            os.replace(tmp, path)
            fd = os.open(path.parent, os.O_DIRECTORY | os.O_NOFOLLOW)
            try:
                os.fsync(fd)
            finally:
                os.close(fd)
        finally:
            tmp.unlink(missing_ok=True)


class _PinBusy(BlockingIOError):
    """An existing workspace owner still holds the guard."""


def _lock(path, mode, *, downgrade=False, create=True, fresh=False):
    flags = os.O_RDWR | os.O_NOFOLLOW | os.O_NONBLOCK
    fd = os.open(path, flags | (os.O_CREAT if create else 0) | (os.O_EXCL if fresh else 0), 0o600)
    try:
        info = _private(path)
        try:
            fcntl.flock(fd, mode)
            if downgrade:
                fcntl.flock(fd, fcntl.LOCK_SH | fcntl.LOCK_NB)
        except BlockingIOError as exc:
            if path.suffix != '.pin':
                raise
            access = 'reader' if mode & fcntl.LOCK_SH else 'exclusive'
            raise _PinBusy(exc.errno, f'Workspace pin busy ({access} access requested)') from exc
        require(os.path.samestat(info, os.fstat(fd)) and os.path.samestat(info, path.lstat()),
                'Replaced lifecycle lock')
        return os.fdopen(fd, 'r+')
    except BaseException:
        os.close(fd)
        raise


def _require_pin(root, item, opened=None):
    info = _private(root/(item['id']+'.pin'))
    require(item.get('pin') == [info.st_dev, info.st_ino] and
            (opened is None or os.path.samestat(info, os.fstat(opened.fileno()))),
            'Missing or replaced registration pin')


def _pin(root, item, mode, *, downgrade=False):
    # Creation exclusively owns the one lock file for this registration. A
    # replacement at the same name cannot arbitrate against existing handles.
    handle = _lock(root/(item['id']+'.pin'), mode | fcntl.LOCK_NB, create=False, downgrade=downgrade)
    try:
        _require_pin(root, item, handle)
        return handle
    except BaseException:
        handle.close()
        raise


@contextmanager
def _gate(root, *, create=True):
    if not create:
        require((root/'gate').is_file(), 'Missing workspace gate')
    with _lock(root/'gate', fcntl.LOCK_EX, create=create) as gate:
        try:
            yield gate
        finally:
            # A sibling's crash guard may have forked with this description.
            # Release the registry edit explicitly. Lifetime pins stay inherited.
            fcntl.flock(gate, fcntl.LOCK_UN)


def _key(dest):
    return hashlib.sha256(os.fsencode(dest)).hexdigest()


def _record(root, dest):
    return root/(_key(dest)+'.state')


def _bytes(value):
    return json.dumps(value, sort_keys=True, allow_nan=False, separators=(',', ':')).encode()


def _save(root, item):
    payload = _bytes(item)
    _atomic(_record(root, item['path']), _bytes(dict(item=item, checksum=hashlib.sha256(payload).hexdigest())))


def _load(path):
    data = _json(path)
    item = data['item']
    require(isinstance(item, dict) and isinstance(item['path'], str)
            and isinstance(item['id'], str) and isinstance(item['owner'], str)
            and data['checksum'] == hashlib.sha256(_bytes(item)).hexdigest()
            and item['version'] == 1 and _record(path.parent, item['path']) == path
            and item['retention'] in RETENTION and uuid.UUID(item['id']).hex == item['id']
            and uuid.UUID(item['owner']).hex == item['owner'] and isinstance(item['consumers'], dict),
            f'Damaged lifecycle record {path.name}')
    return item


def _records(root):
    result, blocked = [], []
    for path in sorted(root.glob('*.state')):
        try:
            result.append(_load(path))
        except ERRORS as exc:
            blocked.append(dict(record=path.name, reason=str(exc)))
    return result, blocked


def _boot():
    try:
        if sys.platform == 'darwin':
            value = subprocess.check_output(['/usr/sbin/sysctl', '-n', 'kern.bootsessionuuid'],
                                            text=True, stderr=subprocess.DEVNULL, timeout=5)
        else:
            value = Path('/proc/sys/kernel/random/boot_id').read_text()
        return uuid.UUID(value.strip()).hex
    except ERRORS:
        return None


def _ps(*args):
    return subprocess.check_output(['/bin/ps', '-ww', *args], text=True, stderr=subprocess.DEVNULL,
                                   timeout=10, env=dict(os.environ, LC_ALL='C', TZ='UTC'))


def _process(pid=None):
    pid = pid or os.getpid()
    try:
        start = _ps('-p', str(pid), '-o', 'lstart=').strip() or None
    except ERRORS:
        start = None
    return dict(pid=pid, start=start, boot=_boot())


def _live(owner, boot, starts):
    if boot and owner['boot'] and boot != owner['boot']:
        return False
    pid = owner['pid']
    if pid not in starts:
        # A missing row alone is not proof in a restricted process survey.
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            return False
        raise ValueError('Owner absent from process survey but still exists')
    return not owner['start'] or owner['start'].split() == starts[pid].split()


def _quiescent(dest, owners=()):
    """Check engine arguments, all user open files (including cwd), locks and owner epochs."""
    ws.idle(dest, stale_markers=True)
    starts = {}
    for row in _ps('-axo', 'pid=,lstart=').splitlines():
        pid, started = row.split(None, 1)
        require(len(started.split()) == 5, 'Incomplete process start time')
        starts[int(pid)] = started
    require(os.getpid() in starts and os.getppid() in starts, 'Process inspection unavailable')
    boot = _boot()
    require(not any(_live(p, boot, starts) for p in owners), 'Live workspace owner or consumer')
    # A descendant can outlive the owner with a different process name. Check
    # arbitrary commands as well as handles. Do not persist private arguments.
    aliases = {str(dest).casefold(), str(dest).removeprefix('/private').casefold()}
    for row in _ps('-axo', 'pid=,args=').splitlines():
        fields = row.split(None, 1)
        if len(fields) == 2 and int(fields[0]) != os.getpid():
            require(all(p not in fields[1].casefold() for p in aliases), 'Workspace referenced by another process')
    result = subprocess.run(['/usr/sbin/lsof', '-nP', '-F0pn', '-u', str(os.getuid())],
                            capture_output=True, timeout=30)
    require(result.returncode == 0 and not result.stderr and result.stdout,
            'Open-file inspection unavailable')
    pid = None
    self_seen = False
    for field in result.stdout.split(b'\0'):
        field = field.lstrip(b'\n')
        if field.startswith(b'p'):
            pid = int(field[1:])
            self_seen |= pid == os.getpid()
        if field.startswith(b'n'):
            path = os.fsdecode(field[1:]).casefold()
            if any(path == p or path.startswith(p+'/') for p in aliases):
                require(pid == os.getpid() and path == str(dest/ws.SEAL).casefold(), 'Open workspace handle')
    require(self_seen, 'Open-file inspection unavailable')
    for key in LOCKS:
        if os.path.lexists(dest/key):
            with ws.input_path(dest, key).open('rb') as marker:
                fcntl.flock(marker, fcntl.LOCK_EX | fcntl.LOCK_NB)


class ReservationOverlap(ValueError):
    """A new capture or held, single-tree request blocked only by live reservations."""
    reason = 'Storage pressure: defer overlapping disk reservations'

    def __init__(self, root, item, claims, creators):
        super().__init__(self.reason)
        self.path = item['path']
        self.identity = (root, item['owner'], None if item['status'] == 'creating' else item['seal'])
        self.claims = [(_record(root, r['path']), r['id'], key, c['process']) for r, key, c in claims]
        self.creators = creators

    def __reduce__(self):
        # Only the requesting worker may retry. Its parent receives the
        # refusal and submission traceback without workspace or claim state.
        return ValueError, self.args, {'__notes__': getattr(self, '__notes__', [])}

    def _creating(self, item):
        # Caller holds the lifecycle gate. Capture publishes the same staging
        # inode, or rolls back both the registration and its private directory.
        dest, stage = Path(item['path']), Path(item['stage'])
        record = _record(self.identity[0], dest)
        try:
            current = _load(record)
        except FileNotFoundError:
            for path in (record, dest, stage):
                try:
                    path.lstat()
                except FileNotFoundError:
                    continue
                raise ValueError(self.reason)
            return False
        if current == item:
            if os.path.lexists(dest):
                raise ValueError(self.reason)
            _bind(stage, dict(item, staging=True))
            if 'creator_pin' in item:
                # Only the creator can hold a shared pin before publication.
                # A retirement's exclusive pin or an idle file proves nothing.
                path = record.parent/(item['id']+'.pin')
                try:
                    info = _private(path)
                    require(item['creator_pin'] == [info.st_dev, info.st_ino, item['creator']['pid']], self.reason)
                    with _pin(record.parent, item, fcntl.LOCK_SH) as probe:
                        require(os.path.samestat(info, os.fstat(probe.fileno())), self.reason)
                        try:
                            fcntl.flock(probe, fcntl.LOCK_EX | fcntl.LOCK_NB)
                        except BlockingIOError:
                            return True
                except ERRORS as exc:
                    raise ValueError(self.reason) from exc
                raise ValueError(self.reason)
            return True
        keys = ('id', 'owner', 'creator', 'device', 'inode', 'stage', 'revision', 'retention')
        if (current['status'] not in ('ready', 'active', 'completed') or current['reserve']
                or any(current.get(k) != item[k] for k in keys)):
            raise ValueError(self.reason)
        _bind(dest, current)
        return False

    def wait_needed(self):
        # Process inspection can block. Run it outside the metadata gate and
        # only for callers prepared to wait. Never wait on our own producer.
        def live(p, pinned=False):
            return (isinstance(p, dict) and type(p.get('pid')) is int and p['pid'] > 0
                    and p['pid'] != os.getpid()
                    and (pinned or p.get('start') and p.get('boot') and _process(p['pid']) == p))
        uncertain = [(path, identity, key) for path, identity, key, p in self.claims if not live(p)]
        creators = [(item, live(item['creator'], 'creator_pin' in item)) for item in self.creators]
        if not uncertain and not creators:
            return True
        # A peer may have released and exited since the budget snapshot.
        # Only removal of that exact claim in the same workspace permits
        # another admission attempt. The next budget check sees new claims.
        with _gate(self.identity[0]):
            for path, identity, key in uncertain:
                current = _load(path)
                if current['id'] != identity or key in current['consumers']:
                    raise self
            released = bool(uncertain)
            for item, verified in creators:
                if not self._creating(item):
                    released = True
                elif not verified:
                    raise self
        return not released

    @contextmanager
    def retry(self, project, workload, receipt):
        dest, separate = _locations(project)
        require(not separate and str(dest) == self.path, 'Changed workspace ownership')
        with _using(_attach(dest, workload, 0, single=True, pending=self), receipt) as outcome:
            yield outcome


def _absent(path):
    # exists() hides permission and I/O failures. A broken link is still a path.
    try:
        path.lstat()
    except FileNotFoundError:
        return True
    return False


def _scratch_owners_gone(item, boot, *, require_previous=False):
    def epoch(value):
        return isinstance(value, str) and re.fullmatch('[a-f0-9]{32}', value) and value != '0'*32

    creator = item['creator']
    owners = [creator, *(c['process'] for c in item['consumers'].values())]
    for owner in owners:
        if (not isinstance(owner, dict) or set(owner) != {'pid', 'start', 'boot'}
                or type(owner['pid']) is not int or not 0 < owner['pid'] <= 2**31 - 1
                or owner['boot'] is not None and not epoch(owner['boot'])
                or owner['start'] is not None and
                (not isinstance(owner['start'], str) or not owner['start'].strip())):
            return False
    if boot is not None and not epoch(boot):
        return False
    if boot and all(p['boot'] and p['boot'] != boot for p in owners):
        return True
    # Never discount a claim on the basis of a missing PID alone. For an
    # already completed job, signal 0 checks existence even without ps or
    # boot telemetry. A reused PID, EPERM or uncertain identity stays charged.
    if require_previous or item['status'] != 'completed' or item['consumers']:
        return False
    try:
        os.kill(creator['pid'], 0)
    except ProcessLookupError:
        return True
    return False


def _volume_uuid(path):
    """Darwin sys/attr.h ATTR_VOL_INFO | ATTR_VOL_UUID, with no symlink traversal."""
    if sys.platform != 'darwin':
        return None
    attrs = struct.pack('=HHIIIII', 5, 0, 0, 0x80040000, 0, 0, 0)
    result = ctypes.create_string_buffer(4 + 16)
    if ctypes.CDLL(None).getattrlist(os.fsencode(path), attrs, result, ctypes.c_size_t(len(result)),
                                    0x0800) != 0:  # FSOPT_NOFOLLOW_ANY
        return None
    size, identity = struct.unpack('=I16s', result.raw)
    return identity.hex() if size == len(result) and any(identity) else None


def _replaced_system_temp(item, current, pin):
    """The Data volume's sticky temp directory postdates every recorded use."""
    if sys.platform != 'darwin' or SYSTEM_TEMP != Path('/private/tmp'):
        return False
    data = Path('/System/Volumes/Data')
    last = max(item['last_activity'], *(c['started'] for c in item['consumers'].values()),
               item['created'])
    return (current.st_uid == 0 and bool(current.st_mode & stat.S_ISVTX)
            and current.st_dev == data.stat().st_dev == pin.st_dev
            and os.path.samestat(current, (data/'private/tmp').stat())
            and 0 < item['created'] <= pin.st_birthtime <= last < current.st_birthtime)


def _vanished_scratch(root, item, boot):
    """Adjust accounting only. Keep the registration and recheck on every read."""
    dest = Path(item['path'])
    parent = dest.parent
    if (SYSTEM_TEMP not in parent.parents or '..' in dest.parts
            or item['status'] not in ('active', 'completed') or item.get('reserve')
            or item.get('staging') or 'inventory' in item or 'archive' in item
            or ('parent_inode' in item and item['parent_inode'] is None)):
        return False
    try:
        # A run may group projects below a shared scratch directory or use
        # its own temporary name. Extend accounting only for verified prior
        # boots where the whole run vanished from the same online volume.
        grouped = parent.parent != SYSTEM_TEMP or not parent.name.startswith('crossing-')
        top = SYSTEM_TEMP / parent.relative_to(SYSTEM_TEMP).parts[0]
        if grouped and (type(item.get('parent_inode')) is not int or item['parent_inode'] <= 0
                        or not item.get('volume_uuid') or not _absent(top)):
            return False
        stage = Path(item['stage'])
        if stage.parent != parent or not stage.name.startswith('.sealing-') or not _absent(dest):
            return False
        # Never infer absence from a device mismatch or a missing volume.
        # An online, canonical system scratch root must still be visible.
        current = SYSTEM_TEMP.stat()
        if (SYSTEM_TEMP.resolve(strict=True) != SYSTEM_TEMP or not stat.S_ISDIR(current.st_mode)
                or type(item['device']) is not int or item['device'] <= 0):
            return False
        changed = item['device'] != current.st_dev
        if 'pin' not in item:
            # A completed registration without pin identity can never admit a
            # reader, refresh or retirement. Its *allocation* can still be
            # disproved independently by a newer system scratch root. A loose
            # marker can veto this observation, never establish ownership.
            if (grouped or item['status'] != 'completed' or item['consumers']
                    or type(item.get('parent_inode')) is not int or item['parent_inode'] <= 0
                    or not _scratch_owners_gone(item, boot, require_previous=True)
                    or not item.get('volume_uuid') or item['volume_uuid'] != _volume_uuid(SYSTEM_TEMP)
                    or not _absent(parent) or not _absent(_journal(root, item))):
                return False
            marker = root/(item['id']+'.pin')
            with _lock(marker, fcntl.LOCK_EX | fcntl.LOCK_NB, create=False) as handle:
                info = os.fstat(handle.fileno())
                return (info.st_size == 0 and _replaced_system_temp(item, current, info)
                        and os.path.samestat(info, _private(marker))
                        and os.path.samestat(current, SYSTEM_TEMP.stat()) and _absent(parent))
        with _pin(root, item, fcntl.LOCK_EX) as pin:
            if not _absent(_journal(root, item)) or not _scratch_owners_gone(
                    item, boot, require_previous=changed or grouped):
                return False
            missing = _absent(parent)
            volume = item.get('volume_uuid')
            if volume is not None:
                if volume != _volume_uuid(SYSTEM_TEMP):
                    return False
            elif changed and not (missing and _replaced_system_temp(item, current, os.fstat(pin.fileno()))):
                return False
            if grouped:
                return missing and os.path.samestat(current, SYSTEM_TEMP.stat()) and _absent(top)
            if missing:
                return os.path.samestat(current, SYSTEM_TEMP.stat()) and _absent(parent)
            # The scratch parent can outlive a single missing child. Require
            # its original identity, private permissions and online volume.
            info = _private(parent, directory=True)
            if info.st_dev != current.st_dev or info.st_ino != item.get('parent_inode'):
                return False
            return (_absent(_tomb(dest, item)) and _absent(stage) and _absent(dest)
                    and os.path.samestat(info, parent.lstat()))
    except ERRORS:
        return False


def _accounted(root, boot):
    records, damaged = _records(root)
    return [r for r in records if r['status'] != 'retired' and not _vanished_scratch(root, r, boot)], damaged


def _same_volume(item, device, volume):
    recorded = item.get('volume_uuid')
    if volume and recorded:
        return volume == recorded
    return device == item['device']


def _budget(root, dest, estimate, *, requester=None, boot=_BOOT_UNSET):
    require(type(estimate) is int and estimate >= 0, 'Invalid disk reservation')
    limits = policy(root)
    active, damaged = _accounted(root, _boot() if boot is _BOOT_UNSET else boot)
    parent = dest.parent
    device, volume = parent.stat().st_dev, _volume_uuid(parent)
    local = [r for r in active if _same_volume(r, device, volume)]
    promised = sum(r['reserve'] + sum(c['bytes'] for c in r['consumers'].values()) for r in local)
    allocated = sum(r['allocated'] for r in local)
    scratch = allocated + promised
    # Workspace allocations are useful policy estimates. APFS clones can
    # share extents and the filesystem's free count already reflects on-disk use.
    free = shutil.disk_usage(parent).free
    projected_free = free - promised - estimate
    projected_scratch = scratch + estimate
    if estimate:
        require(projected_free >= limits['critical_free_bytes'],
                'Critical free-space reserve: delay disk-intensive work')
        require(free - estimate >= limits['minimum_free_bytes'],
                'Minimum free-space reserve: delay disk-intensive work')
        require(allocated + estimate <= limits['intervention_bytes'],
                'Workspace intervention budget: delay disk-intensive work')
        if (projected_scratch > limits['intervention_bytes']
                or projected_free < limits['minimum_free_bytes']):
            if requester and not damaged:
                claims = [(r, key, c) for r in local if r['status'] == 'active'
                          for key, c in r['consumers'].items() if c['bytes']]
                creators = [r for r in local if r['status'] == 'creating' and r['reserve'] > 0
                            and not r['consumers'] and not r.get('staging') and not r['retry']
                            and r.get('stage') and r.get('creator')]
                if sum(c['bytes'] for _, _, c in claims) + sum(r['reserve'] for r in creators) == promised:
                    raise ReservationOverlap(root, requester, claims, creators)
            raise ValueError(ReservationOverlap.reason)
    # Warm, log and archive review totals retain their registry-wide scope.
    return dict(free_bytes=free, scratch_bytes=scratch, reserved_bytes=promised,
                warm_bytes=sum(r['allocated'] for r in active if r['retention'] == 'warm'),
                logs_bytes=sum(r.get('logs', 0) for r in active),
                damaged=damaged, pressure=projected_scratch > limits['soft_bytes']
                or projected_free < limits['minimum_free_bytes'])


def _new(dest, owner, revision, info, retention, creator):
    require(retention in RETENTION and uuid.UUID(owner).hex == owner, 'Invalid workspace ownership')
    now = time.time()
    parent = dest.parent.lstat()
    private = (stat.S_ISDIR(parent.st_mode) and parent.st_uid == os.getuid()
               and not parent.st_mode & 0o077 and parent.st_dev == info.st_dev)
    return dict(version=1, id=uuid.uuid4().hex, path=str(dest), owner=owner, revision=revision,
                created=now, last_activity=now, creator=creator, device=info.st_dev, inode=info.st_ino,
                parent_inode=parent.st_ino if private else None, volume_uuid=_volume_uuid(dest.parent),
                status='creating', retention=retention, consumers={}, recovery='pending',
                attempts=0, retry=0, reserve=0, allocated=0, failures=0, workloads=0)


@contextmanager
def _creator_pin(root, item):
    # A registration creates the pin even with process telemetry. Readers
    # must never create a replacement lock for a missing generation.
    creator = item['creator']
    path = root/(item['id']+'.pin')
    with _lock(path, fcntl.LOCK_SH | fcntl.LOCK_NB, fresh=True) as pin:
        info = os.fstat(pin.fileno())
        item['pin'] = [info.st_dev, info.st_ino]
        if not creator['boot'] or not creator['start']:
            item['creator_pin'] = [info.st_dev, info.st_ino, creator['pid']]
        try:
            yield
        finally:
            if not os.path.lexists(item['path']) and os.path.samestat(info, path.lstat()):
                path.unlink()


def _reserve_creation(root, dest, stage, item, estimate, wait, guards):
    # Wait with no reservation or metadata lock. The original directory and
    # any competing creation must still have the same identity on retry.
    path = _record(root, dest)
    item['stage'] = str(stage)
    pending = started = None
    delay = .2
    def remaining():
        elapsed = time.monotonic() - started
        require(elapsed < wait, f'Workspace creation wait expired after {elapsed:.3f}s ({ReservationOverlap.reason})')
        return wait - elapsed
    while True:
        try:
            with _gate(root):
                require(not os.path.lexists(dest) and
                        (not os.path.lexists(path) or _load(path)['status'] == 'retired'),
                        'Destination already registered')
                if pending:
                    remaining()
                    _bind(stage, dict(item, staging=True))
                    for creator in pending.creators:
                        pending._creating(creator)
                item['reserve'] = policy(root)['create_bytes'] if estimate is None else estimate
                _budget(root, dest, item['reserve'], requester=item if wait else None,
                        boot=item['creator']['boot'])
                if pending:
                    item.update(storage_wait_s=round(wait - remaining(), 4), last_activity=time.time())
                guards.enter_context(_creator_pin(root, item))
                _save(root, item)
                return path
        except ReservationOverlap as overlap:
            if started is None:
                started = time.monotonic()
            pending = overlap.with_traceback(None)
        if pending.wait_needed():
            time.sleep(min(delay, remaining()))
            delay = min(delay*2, 4)


@contextmanager
def creation(dest, stage, owner, revision, retention, estimate, *, wait=0):
    require(math.isfinite(wait) and wait >= 0, 'Invalid workspace wait')
    root = home()
    require(root != dest and dest not in root.parents, 'Store overlaps workspace')
    # Recover eligible records on startup, including previous boots. A blocked
    # sibling is an exception record, not a reason to discard working inputs.
    recover()
    item = _new(dest, owner, revision, stage.stat(), retention, _process())
    require(not dest.is_relative_to(root), 'Workspace inside lifecycle store')
    with ExitStack() as guards:
        path = _reserve_creation(root, dest, stage, item, estimate, wait, guards)
        try:
            yield item
            require(item['status'] == 'ready', 'Incomplete workspace registration')
        finally:
            if not os.path.lexists(dest):
                with _gate(root):
                    if _load(path)['id'] == item['id']:
                        path.unlink()


def publish(stage, dest, item, seal, overlays):
    root = home()
    allocated = sum((stage/key).stat().st_blocks*512 for key in seal['files'])
    with _gate(root):
        require(_load(_record(root, dest))['id'] == item['id'], 'Lost creation reservation')
        _require_pin(root, item)
        item.pop('creator_pin', None)
        item.update(seal=ws.sha(stage/ws.SEAL), overlays=overlays, status='ready',
                    last_activity=time.time(), reserve=0, allocated=allocated)
        _save(root, item)
        require(not os.path.lexists(dest), 'Destination changed during capture')
        import workspace_archive
        workspace_archive._publish(stage, dest)


def _bind(dest, item):
    info = _private(dest, directory=True)
    require((info.st_dev, info.st_ino) == (item['device'], item['inode']), 'Changed workspace ownership')
    if item.get('staging'):
        require(dest.name.startswith('.sealing-') and dest.parent == Path(item['path']).parent
                and str(dest) == item['stage'], 'Unowned staging workspace')
    else:
        require(str(dest) == item['path'] and ws.sha(ws.input_path(dest, ws.SEAL)) == item['seal'],
                'Changed workspace ownership')


@dataclass
class Token:
    dest: Path
    root: Path
    key: str
    pin: object
    source: object = None


def _locations(project):
    project = Path(project or ws.ROOT).resolve(strict=True)
    dest = next((p for p in (project, *project.parents) if os.path.lexists(p/ws.SEAL)), None)
    return dest, dest != ws.ROOT and os.path.lexists(ws.ROOT/ws.SEAL)


@dataclass(frozen=True)
class ManagedSource:
    path: Path
    directory: tuple
    seal: tuple


def managed_source(project):
    """Identify the sole source behind a private, unsealed compiler output."""
    dest, separate = _locations(project)
    if separate and dest is None:
        try:
            output = _private(Path(project), directory=True)
            source = _private(ws.ROOT, directory=True)
            if output.st_dev == source.st_dev == ws.ROOT.parent.stat().st_dev:
                # _bind checks the seal digest under the gate. Across waits
                # compare its file identity and the private directory itself.
                seal = ws.input_path(ws.ROOT, ws.SEAL).lstat()
                return ManagedSource(ws.ROOT, tuple(_signature(source)), tuple(_signature(seal)))
        except (OSError, ValueError):
            return None
    return None


def attach(project, workload, estimate_bytes=0):
    """Register queued and running consumers. Unmanaged projects never create a registry."""
    dest, separate = _locations(project)
    # Watch/scenario batches may reserve a private output directory while
    # executing a player or compiler in a different sealed tree.
    source = None
    if separate:
        source = _attach(ws.ROOT, workload, None if dest else estimate_bytes)
    if dest is None:
        return source
    try:
        token = _attach(dest, workload, estimate_bytes, single=not separate)
        token.source = source
        return token
    except BaseException:
        release(source, 1)
        raise


def _registration(root, seal):
    registration = seal.get('lifecycle') if isinstance(seal, dict) else None
    require(isinstance(registration, dict) and registration.get('id'), 'Missing lifecycle metadata')
    require(registration.get('home') == str(root), 'Wrong workspace lifecycle store')
    return registration['id']


def _attach(dest, workload, estimate_bytes, *, single=False, pending=None):
    seal = json.loads(ws.input_path(dest, ws.SEAL).read_bytes(), object_pairs_hook=unique)
    root = home(create=False)
    identity = _registration(root, seal)
    require(isinstance(workload, str) and workload, 'Missing workload identity')
    estimate = 0 if estimate_bytes is None else estimate_bytes or policy(root).get(workload+'_bytes', 0)
    key = uuid.uuid4().hex
    consumer = dict(workload=workload, process=_process(), started=time.time(), bytes=estimate)
    with _gate(root, create=False):
        item = _load(_record(root, dest))
        require(item['status'] in ('ready', 'active', 'completed', 'protected')
                and item['id'] == identity, 'Workspace retirement in progress')
        _bind(dest, item)
        # _bind verifies the seal digest, which also binds its lifecycle ID.
        # A retry must still name the original held copy under this same gate.
        held = single and estimate_bytes == 0 and item['retention'] == 'held' and item['owner'] == seal['owner']
        if pending:
            require(held and pending.identity == (root, item['owner'], item['seal']),
                    'Changed workspace ownership')
            for creator in pending.creators:
                pending._creating(creator)
        _budget(root, dest, estimate, requester=item if held else None, boot=consumer['process']['boot'])
        pin = _pin(root, item, fcntl.LOCK_SH)
        try:
            item['consumers'][key] = consumer
            if workload == 'editor':
                item.pop('editorTestImport', None)
            item.update(status='active', last_activity=time.time(), retry=0)
            _save(root, item)
            return Token(dest, root, key, pin)
        except BaseException:
            pin.close()
            raise


def release(token, result):
    if token is None:
        return None
    try:
        return _release(token, result)
    finally:
        if token.source:
            _release(token.source, result)


@contextmanager
def consumer(project, workload, receipt=None):
    """Span setup, multiple scheduled operations and the last dependent read."""
    with _using(attach(project, workload), receipt) as outcome:
        yield outcome


@contextmanager
def _using(token, receipt):
    outcome = {'result': 0} if receipt is None else receipt
    try:
        yield outcome
    except BaseException as exc:
        outcome['result'] = (exc.code if isinstance(exc, SystemExit) and isinstance(exc.code, int)
                             else 130 if isinstance(exc, KeyboardInterrupt) else 1)
        raise
    finally:
        release(token, outcome.get('result', 1))


def _release(token, result):
    dest, root = token.dest, token.root
    try:
        with _gate(root):
            item = _load(_record(root, dest))
            _require_pin(root, item, token.pin)
            consumer = item['consumers'].pop(token.key)
            require(consumer['process']['pid'] == os.getpid(), 'Another process owns the workspace reservation')
            if consumer['workload'] == 'editor':
                editor_test = item.get('editorTestImport')
                if result == 0 and editor_test and editor_test['lease'] == token.key:
                    editor_test['completed'] = True
                else:
                    item.pop('editorTestImport', None)
            item['workloads'] += 1
            item['failures'] += int(result != 0)
            if consumer['bytes'] or item['retention'] == 'warm':
                item['refresh'] = True
            item.update(last_result=result, last_workload=consumer['workload'], last_activity=time.time(),
                        status='active' if item['consumers'] else 'completed')
            _save(root, item)
    finally:
        token.pin.close()
    if not item['consumers']:
        # A launcher inside the sealed tree has neither the owning Git store
        # nor a safe working directory for removal. Queue without a failure or
        # retry penalty so the next external checkpoint can reclaim it.
        if (ws.ROOT/ws.SEAL).exists() or Path.cwd().is_relative_to(dest):
            return dict(retired=[], protected=[dict(path=str(dest), reason='Await owning checkout')])
        return recover(parent=dest.parent)


def record_editor_test_import(dest, engine, results):
    """Bind completed EditMode evidence to the active owned Editor lease."""
    if 'isolation' not in sys.modules:
        sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'benchmark'))
    import isolation
    if isolation.owned('editor', dest/'Crossing') != 'editor':
        return
    root = home(create=False)
    owner_pid = int(os.environ['MERIDIAN_OWNER'])
    path = _record(root, dest)
    require(results, 'Missing Editor test import evidence')
    folder = results[0].parent
    require(folder.parent == dest/'Crossing/Logs' and folder.name.startswith('pipeline-test-'),
            'Unowned Editor test directory')
    _private(folder, directory=True)
    with _gate(root, create=False):
        item = _load(path)
        _bind(dest, item)
        if item['retention'] != 'disposable':
            return
        leases = [key for key, row in item['consumers'].items()
                  if row['workload'] == 'editor' and row['process']['pid'] == owner_pid]
        require(len(leases) == 1 and 'editorTestImport' not in item, 'Expected one owned Editor lease')
        _require_pin(root, item)
        evidence = {}
        for result in results:
            key = result.relative_to(dest).as_posix()
            require(result.parent == folder and result == ws.input_path(dest, key)
                    and result.name in ('tests.xml', 'performance.json', 'editor.log', 'editor_old.log'),
                    'Unowned Editor result')
            info = result.lstat()
            _signature(info)
            require(stat.S_ISREG(info.st_mode) and not info.st_mode & 0o022, 'Unsafe Editor result')
            evidence[key] = ws.sha(result)
        require(any(key.endswith('/tests.xml') for key in evidence)
                and any(key.endswith(('/editor.log', '/editor_old.log')) for key in evidence),
                'Missing Editor test import evidence')
        item['editorTestImport'] = dict(lease=leases[0], engine=engine, evidence=evidence, completed=False)
        _save(root, item)


def _signature(info):
    """Directories change size and timestamps as their children are retired."""
    require(info.st_uid == os.getuid(), 'Foreign workspace entry')
    identity = [info.st_dev, info.st_ino, info.st_mode]
    if stat.S_ISDIR(info.st_mode):
        return identity
    require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, 'Linked or special workspace entry')
    return identity + [info.st_size, info.st_mtime_ns, info.st_ctime_ns]


def _inventory(dest):
    entries, allocated, logs = {}, 0, 0
    device = _private(dest, directory=True).st_dev

    def scan(fd, prefix):
        nonlocal allocated, logs
        for name in sorted(os.listdir(fd)):
            key = ws.relative(prefix + name)
            info = os.stat(name, dir_fd=fd, follow_symlinks=False)
            require(info.st_dev == device, f'Mounted workspace entry {key}')
            entries[key] = _signature(info)
            allocated += info.st_blocks*512
            if key.startswith('Crossing/Logs/'):
                logs += info.st_blocks*512
            if stat.S_ISDIR(info.st_mode):
                child = os.open(name, os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
                try:
                    require(os.path.samestat(info, os.fstat(child)), 'Directory changed during inventory')
                    scan(child, key + '/')
                finally:
                    os.close(child)
    fd = os.open(dest, os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        scan(fd, '')
    finally:
        os.close(fd)
    return entries, allocated, logs


# An import exclusion is not a deletion policy. Restrict discard to known
# regeneration roots and their actual product types. Unexpected outputs,
# amendments, screenshots, receipts, build reports and recordings are escrowed.
_BUILD_PRODUCTS = (
    'Crossing/Builds/Tools/.nuget/', 'Crossing/Builds/Tools/.dotnet/', 'Crossing/Builds/Tools/.local/',
    'Crossing/Builds/Diagnostics/The Crossing.app/Contents/',
    'Crossing/Builds/Diagnostics/The Crossing_BackUpThisFolder_ButDontShipItWithYourGame/',
    'Crossing/Builds/Stage/The Crossing_BackUpThisFolder_ButDontShipItWithYourGame/',
    'Crossing/Builds/Tools/Scale/bin/', 'Crossing/Builds/Tools/Scale/obj/',
    'Crossing/Builds/Stage/The Crossing.app/Contents/', 'Crossing/Builds/Host/CrossingServer.dSYM/',
    'Crossing/Library/Bee/', 'Crossing/Library/ShaderCache/', 'Crossing/Library/BurstCache/',
    'Crossing/Library/TempArtifacts/', 'Crossing/Temp/Burst/',
    'Crossing/Library/ScriptAssemblies/', 'Crossing/Library/PlayerDataCache/', 'Crossing/obj/',
    *(f'Crossing/Builds/Preflight/Release/{target}/' for target in
      ('diagnostic-client', 'editor', 'client', 'server', 'checks', 'diagnostics')),
    *(f'Crossing/{project}/{kind}/' for project in ('Server', 'Tests', 'Diagnostics') for kind in ('bin', 'obj')))
_COMPILED = ('.a', '.o', '.obj', '.pdb', '.dylib', '.so', '.dll', '.exe', '.bc', '.cache', '.pch',
             '.nupkg', '.dwarf', '.metallib', '.resS', '.resource', '.assets', '.unity3d')


_KIT_EDITOR = re.compile(r'Crossing/Builds/KitTransfer/Blender-[A-Za-z0-9_-]+/editor/(?=Crossing/)')
_IL2CPP = (r'(?:Assembly-CSharp|Crossing\.(?:Core|Link|PlantCommands)|GenericMethods|Generics'
           r'|Il2Cpp[A-Za-z0-9]+|mscorlib|(?:Mono|System|Unity|UnityEngine)(?:\.[A-Za-z0-9]+)*)'
           r'(?:__\d+|_CodeGen)?\.(?:cpp|c)')
_RELOCATIONS = r'GameAssembly\.dSYM/Contents/Resources/Relocations/aarch64/GameAssembly\.dylib\.yml'
_BEE_ASSEMBLY = (r'(?:Assembly-CSharp(?:-Editor)?|mscorlib|System|UnityEditor|UnityEngine'
                 r'|(?:Crossing|Mono|System|Unity(?:Editor|Engine|Pipeline)?)\.[A-Za-z0-9_.-]+)')
# Bee and the exported player can share an object. Both generated references
# have to be omitted before the content-addressed archive can save space.
_BEE_PLAYER = re.compile(
    r'Crossing/Library/Bee/artifacts/MacStandalonePlayerBuildProgram/(?:'
    r'il2cppOutput/cpp/' + _IL2CPP +
    r'|HashCache/The Crossing\.app-[0-9a-f]{8}\.json'
    r'|il2cppOutput/cpp/__Generated(?:\.cpp|_CodeGen\.c)'
    r'|il2cppOutput/data/(?:Metadata/global-metadata\.dat|Resources/mscorlib\.dll-resources\.dat)'
    r'|[a-z0-9]{5}/(?:il2cpp\.objectfiles|_dummy_for_header_discovery'
    r'|Data/Resources/mscorlib\.dll-resources\.dat|GameAssembly\.dSYM/Contents/Info\.plist)'
    r'|AsyncPluginsFromLinker/lib_burst_generated\.bundle|AsyncPluginsFromLinkerSymbols/lib_burst_generated\.txt'
    r'|Data/app\.info|boot\.config'
    r'|[a-z0-9]+/(?:Data/Metadata/global-metadata\.dat|GameAssembly\.dylib\.unsigned|' + _RELOCATIONS + '))')
_CACHE = re.compile(
    r'Crossing/Library/(?:'
    r'BurstCache/(?:JIT|macOS-Arm)/(?:Hashes/[a-f0-9]{32}\.bhc|BurstCacheManifest\.cm'
    r'|([a-f0-9]{32}\.bundle)(?:\.dSYM/Contents/(?:Info\.plist|Resources/DWARF/\1))?)'
    # Unity writes the type database and a second copy of player data here.
    # Keep unrecognized neighbours and all sealed or reviewed inputs.
    r'|BuildPlayerData/(?:Editor|Player)/(?:TypeDb-All|RuntimeInitializeOnLoads)\.json'
    r'|PlayerDataCache/OSXUniversal2/(?:DataBuildDirtyInfo\.json|ScriptsOnlyCache\.yaml'
    r'|Data/(?:Resources/unity_builtin_extra|globalgamemanagers|level0|boot\.config'
    r'|(?:ScriptingAssemblies|RuntimeInitializeOnLoads)\.json))'
    r'|BurstCache/AotSettings_StandaloneOSX\.hash'
    r'|ShaderCache/(?:shader|builtin|compute|vfx)/[^/]+/[a-f0-9]{2}/[a-f0-9]{32}\.bin'
    r'|ShaderCache/EditorEncounteredVariants'
    r'|SplashScreenCache/([0-9a-f]{2})/\2[0-9a-f]{30}'
    r'|PackageManager/ProjectCache(?:\.md5)?'
    r'|PackageManager/Cache/(?:index-v5/[a-f0-9]{2}/[a-f0-9]{2}/[a-f0-9]{60}'
    r'|content-v2/sha512/[a-f0-9]{2}/[a-f0-9]{2}/[a-f0-9]{124})'
    r'|Bee/(?:[A-Za-z0-9]+(?:\.dag(?:\.json|\.payloads)?|-inputdata\.json)'
    r'|CachedNodeOutput/[a-f0-9]{32}_out'
    r'|(?:[0-9a-f]{6}[EP](?:SkipCompile)?|Player[0-9a-f]{8})\.dag(?:_derived|_fsmtime|\.outputdata)'
    r'|artifacts/(?:[0-9a-f]{6}[EP]\.dag|StandaloneOSX_CodeGen)/(?:'
    r'(?:Assembly-CSharp(?:-Editor)?|(?:Unity(?:Editor|Engine)?|Crossing)\.[A-Za-z0-9_.-]+)(?:\.dll\.mvfrm)?\.rsp2?'
    r'|' + _BEE_ASSEMBLY + r'(?:\.UnityAdditionalFile\.txt|\.dll\.mvfrm))'
    # Bee compilation intermediates. Keep logs, traces and unrecognized neighbors.
    r'|artifacts/mvdfrm/' + _BEE_ASSEMBLY + r'(?:\.ref)?\.dll_[0-9A-F]{16}\.mvfrm'
    r'|artifacts/MacStandalonePlayerBuildProgram/Features/' + _BEE_ASSEMBLY + r'-FeaturesChecked\.txt'
    r'|artifacts/csharpactions/(?:' + _BEE_ASSEMBLY + r'-FeaturesChecked\.txt'
    r'|CrossingWindow\.bundle|GameAssembly\.dylib|PrivacyInfo\.xcprivacy|The Crossing'
    r'|UnityPlayer\.dylib|boot\.config|lib_burst_generated\.bundle)_[a-z0-9]{4}\.info'
    r'|tundra\.(?:digestcache|scancache)|TundraBuildState\.state(?:\.map)?))')
_NUGET_HTTP = re.compile(
    r'Crossing/Builds/Tools/\.local/share/NuGet/http-cache/[a-f0-9]{40}\$ps:_api\.nuget\.org_v3_index\.json/'
    r'(?:service_index|repository_signatures_[0-9]+\.[0-9]+\.[0-9]+)\.dat')
_PLAYER_OUTPUT = re.compile(
    r'Crossing/Builds/(?:(?:Stage|Diagnostics)/The Crossing(?:'
    r'\.app/Contents/(?:Resources/Data/il2cpp_data/Metadata/global-metadata\.dat|Helpers/CrossingServer'
    r'|PlugIns/lib_burst_generated\.bundle)'
    r'|_BackUpThisFolder_ButDontShipItWithYourGame/(?:'
    + _RELOCATIONS + r'|il2cppOutput/' + _IL2CPP + '))'
    r'|Host/CrossingServer(?:\.dSYM/Contents/Resources/(?:DWARF/CrossingServer|Relocations/aarch64/CrossingServer\.yml))?)')
_UPM = re.compile(r'Crossing/Library/PackageCache/(com\.unity\.[a-z0-9.-]+)@[a-f0-9]{12}/(.+)')
_MODULE = re.compile(r'Crossing/Library/PackageCache/(com\.unity\.modules\.[a-z0-9.-]+)/'
                     r'(package\.(?:json|ModuleCompilationTrigger)(?:\.meta)?)')


def _product_key(key):
    # The native kit exporter embeds an Editor project inside its build output.
    return _KIT_EDITOR.sub('', key, count=1) if key.startswith('Crossing/Builds/KitTransfer/') else key


def _disposable(key):
    key = _product_key(key)
    if (_CACHE.fullmatch(key) or _PLAYER_OUTPUT.fullmatch(key) or _BEE_PLAYER.fullmatch(key)
            or _NUGET_HTTP.fullmatch(key)):
        return True
    if key in LOCKS or key in ('Crossing/Library/ArtifactDB', 'Crossing/Library/SourceAssetDB',
                               'Crossing/Library/ShaderCache.db', 'Crossing/Library/DataStore/uds.db',
                               'Crossing/Builds/Tools/MetalFX.o'):
        return True
    if re.fullmatch(r'Crossing/Library/(?:DataStore/UDSData_[0-9]+[.]bin|Artifacts/[0-9a-f]{2}/[0-9a-f]{32})', key):
        return True
    if ws.generated_bytecode(key):
        return True
    return key.startswith(_BUILD_PRODUCTS) and key.endswith(_COMPILED)


def _builtin_packages(dest):
    # A missing Editor must never prevent retirement or authorize data loss.
    try:
        import toolchain
        editor = Path(toolchain.resolve('editor', project=dest/'Crossing')['paths']['editor'])
        return editor.parents[1]/'Resources/PackageManager/BuiltInPackages'
    except ERRORS:
        return None


def _stock_package(packages, match, digest):
    if packages is None:
        return False
    try:
        original = ws.input_path(packages, '/'.join(match.groups()))
        return original.is_file() and ws.sha(original) == digest
    except ERRORS:
        return False


def _registry_package(dest, expected, packages, package, folder):
    """Match only pinned, byte-identical UPM files. Never extract or fetch packages."""
    if packages is None:
        return {}
    try:
        key = 'Crossing/Packages/packages-lock.json'
        lock = ws.input_path(dest, key)
        if expected.get(key) != ws.sha(lock):
            return {}
        pin = json.loads(lock.read_bytes(), object_pairs_hook=unique)['dependencies'][package]
        version = pin['version']
        if (pin['source'] != 'registry' or pin['url'] != 'https://packages.unity.com'
                or not re.fullmatch(r'[0-9]+\.[0-9]+\.[0-9]+', version)):
            return {}
        resolution = ws.input_path(dest, 'Crossing/Library/PackageManager/projectResolution.json')
        row = json.loads(resolution.read_bytes(), object_pairs_hook=unique)['outputs'][package+'@'+version]
        fp = row['fingerprint']
        if (row['name'] != package or row['version'] != version or row['source'] != 'registry'
                or not re.fullmatch('[0-9a-f]{40}', fp) or not folder.endswith('@'+fp[:12])
                or row['resolvedPath'] != str(dest/folder)):
            return {}
        source = ws.input_path(packages.parent, f'Editor/{package}-{version}.tgz')
        bundled = source.exists()
        if not bundled:
            cache = Path.home()/'Library/Caches/Unity/upm/db/content-v2/sha1'
            source = ws.input_path(cache, f'{fp[:2]}/{fp[2:4]}/{fp[4:]}')
        with source.open('rb') as stream:
            # Unity identifies the compressed tarball by SHA-1. Compare each member by SHA-256.
            if hashlib.file_digest(stream, lambda: hashlib.sha1(usedforsecurity=False)).hexdigest() != fp:
                return {}
            stream.seek(0)
            with tarfile.open(fileobj=stream, mode='r:gz') as archive:
                files = {}
                for entry in archive:
                    if entry.isfile() and entry.name.startswith('package/'):
                        name = ws.relative(entry.name.removeprefix('package/'))
                        # UPM can evict its download. Keep license and attribution records independently.
                        if not bundled and (
                                re.search(r'licen[sc]e|copyright|copying|notice|attribution', name, re.I)
                                or re.fullmatch(r'(?:credits|authors|legal|terms)(?:\.(?:md|txt|rst|html?))?(?:\.meta)?',
                                                Path(name).name, re.I)):
                            continue
                        require(name not in files, 'Duplicate UPM entry')
                        with archive.extractfile(entry) as content:
                            files[name] = hashlib.file_digest(content, 'sha256').hexdigest()
                return files
    except ERRORS + (EOFError, tarfile.TarError, zlib.error):
        return {}


def _selection(dest, seal, entries, approved, *, editor_test=None):
    """Never let an updated seal hide an unknown or uncommitted source."""
    expected = seal['files']
    require(isinstance(approved, dict) and all(
        ws.relative(k) and (v is None or ws.is_digest(v)) for k, v in approved.items()),
        'Invalid reviewed input mapping')
    keep, changed = {}, {}
    packages = None
    registry = {}
    resolved = False
    for key, signature in entries.items():
        if stat.S_ISDIR(signature[2]):
            continue
        generated = key not in approved and key not in expected
        if generated and _disposable(key):
            continue
        digest = ws.sha(ws.input_path(dest, key))
        if generated and (match := _UPM.fullmatch(_product_key(key)) or _MODULE.fullmatch(_product_key(key))):
            if not resolved:
                packages = _builtin_packages(dest)
                resolved = True
            if _stock_package(packages, match, digest):
                continue
            if match.re is _UPM and key == match[0]:
                folder = key[:-(len(match[2])+1)]
                if folder not in registry:
                    registry[folder] = _registry_package(dest, expected, packages, match[1], folder)
                if registry[folder].get(match[2]) == digest:
                    continue
        keep[key] = digest
        if key in expected:
            if digest != expected[key] or bool(signature[2] & 0o111) != (key in seal['executables']):
                changed[key] = digest
        elif key != ws.SEAL and not ws.excluded(key):
            changed[key] = digest
    changed.update({k: None for k in expected.keys() - keep.keys()})
    if editor_test is not None and not approved:
        require(all(keep.get(key) == value for key, value in editor_test['evidence'].items()),
                'Changed Editor test import evidence')
        if changed:
            require(changed.keys() <= ws.EDITOR_IMPORT_WRITES and all(
                digest is not None and digest != expected.get(key)
                and bool(entries[key][2] & 0o111) == (key in seal['executables'])
                for key, digest in changed.items()), 'Unreviewed inputs after Editor tests')
            ws.require_editor_import(dest, seal, keep, changed, editor_test['engine'])
            approved = changed
    mismatch = sorted(k for k in changed.keys() | approved.keys()
                      if changed.get(k, False) != approved.get(k, False))
    require(not mismatch, f'Unreviewed inputs: {mismatch[:5]}')
    return keep


def _remove(tomb, item, entries):
    """Delete only inventoried inodes, under directory descriptors. Safe to resume a subset."""
    parent = os.open(tomb.parent, os.O_DIRECTORY | os.O_NOFOLLOW)
    def remove(fd, prefix):
        for name in sorted(os.listdir(fd)):
            key = prefix + name
            info = os.stat(name, dir_fd=fd, follow_symlinks=False)
            require(_signature(info) == entries.get(key), f'Changed during retirement: {key}')
            if stat.S_ISDIR(info.st_mode):
                child = os.open(name, os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=fd)
                try:
                    require(os.path.samestat(info, os.fstat(child)), 'Directory changed during retirement')
                    remove(child, key + '/')
                finally:
                    os.close(child)
                require(os.path.samestat(info, os.stat(name, dir_fd=fd, follow_symlinks=False)),
                        'Replaced directory during retirement')
                os.rmdir(name, dir_fd=fd)
            else:
                os.unlink(name, dir_fd=fd)
    try:
        fd = os.open(tomb.name, os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
        try:
            info = os.fstat(fd)
            require((info.st_dev, info.st_ino) == (item['device'], item['inode']),
                    'Changed retirement identity')
            remove(fd, '')
        finally:
            os.close(fd)
        require(os.path.samestat(info, os.stat(tomb.name, dir_fd=parent, follow_symlinks=False)),
                'Retirement root replaced')
        os.rmdir(tomb.name, dir_fd=parent)
        os.fsync(parent)
    finally:
        os.close(parent)


def _journal(root, item):
    return root/(item['id']+'.inventory.gz')


def _tomb(dest, item):
    return dest.parent/('.retiring-'+item['id'])


def _complete(root, dest, item, entries):
    import workspace_archive as archive
    tomb = _tomb(dest, item)
    if entries is None:
        recovered = archive.verify(root/'archive', item['archive']['name'])
        require(recovered['verified'] and recovered['sha256'] == item['archive']['sha256'],
                'Changed archive during recovery')
        journal = _journal(root, item)
        _private(journal)
        require(ws.sha(journal) == item['inventory'], 'Changed retirement journal')
        entries = json.loads(gzip.decompress(journal.read_bytes()), object_pairs_hook=unique)
    if os.path.lexists(dest):
        require(not os.path.lexists(tomb), 'Retirement path already occupied')
        _bind(dest, item)
        require(_inventory(dest)[0] == entries, 'Workspace changed after archive verification')
        _quiescent(dest)
        _bind(dest, item)
        _require_pin(root, item)
        archive._publish(dest, tomb)
    if os.path.lexists(tomb):
        info = _private(tomb, directory=True)
        require((info.st_dev, info.st_ino) == (item['device'], item['inode']), 'Changed retirement root')
        remaining = _inventory(tomb)[0]
        require(all(entries.get(k) == v for k, v in remaining.items()), 'Unrecognized residual inputs')
        _quiescent(tomb)
        _require_pin(root, item)
        _remove(tomb, item, entries)
    item.update(status='retired', recovery='verified', free_after=shutil.disk_usage(dest.parent).free,
                removed=str(dest), last_activity=time.time(), consumers={}, reserve=0)
    with _gate(root):
        _require_pin(root, item)
        _save(root, item)
        _journal(root, item).unlink(missing_ok=True)
        (root/(item['id']+'.pin')).unlink()
    return dict(removed=str(dest), archive=item['archive'], allocated_bytes=item['allocated'],
                free_before=item['free_before'], free_after=item['free_after'])


def _retire(root, dest, item, seal, approved):
    import workspace_archive as archive
    _bind(dest, item)
    if item['status'] == 'retiring':
        return _complete(root, dest, item, None)
    owners = [c['process'] for c in item['consumers'].values()]
    if item.get('staging'):
        owners.append(item['creator'])
    _quiescent(dest, owners)
    before = shutil.disk_usage(dest.parent).free
    entries, size, logs = _inventory(dest)
    # An aborted export has no final seal. Protect every byte via complete
    # recovery, tied to its original private staging inode and dead owner.
    editor_test = item.get('editorTestImport')
    if item['retention'] != 'disposable' or not editor_test or editor_test.get('completed') is not True:
        editor_test = None
    keep = None if item.get('staging') else _selection(dest, seal, entries, approved, editor_test=editor_test)
    # A changed input set gets a new name on retry. Repeating an identical
    # interrupted pack verifies the same content-addressed objects.
    packed = gzip.compress(_bytes(entries), mtime=0)
    digest = hashlib.sha256(packed).hexdigest()
    name = item['id'] + '-' + digest
    result = archive.pack(root/'archive', name, dest, revision=item['revision'], paths=keep)
    require(result['verified'] and (keep is None or result['files'] == len(keep)), 'Incomplete recovery archive')
    # pack already recovers into a fresh tree and rechecks all selected
    # bytes, metadata and the published manifest. Re-extract only on resume.
    _bind(dest, item)
    _atomic(_journal(root, item), packed)
    item.update(status='retiring', inventory=digest, archive=result, allocated=size, logs=logs,
                free_before=before, recovery='verified', last_activity=time.time())
    with _gate(root):
        _save(root, item)
    return _complete(root, dest, item, entries)


def _unpublished(item, dest):
    # The ready record precedes the atomic rename. A dead publisher can
    # leave only the private staging inode, never a usable destination.
    return item['status'] == 'creating' or (
        item['status'] == 'ready' and not os.path.lexists(dest)
        and item.get('stage') and os.path.lexists(item['stage']))


def retire(dest, owner, *, approved=None, _automatic=False):
    """Explicit final release, or recovery of an already eligible owner."""
    dest = Path(dest)
    root = home()
    path = _record(root, dest)
    require(dest.is_absolute() and dest.resolve() == dest and dest != ws.ROOT
            and ws.ROOT not in dest.parents and dest not in ws.ROOT.parents
            and not root.is_relative_to(dest) and not dest.is_relative_to(root),
            'Unowned workspace')
    with _gate(root):
        require(os.path.lexists(path), 'Missing lifecycle record')
        item = _load(path)
        require(owner == item['owner'], 'Wrong workspace owner')
        if item['status'] == 'retired':
            require(not os.path.lexists(dest), 'Reused workspace path')
            return dict(removed=str(dest), archive=item['archive'], already_retired=True)
        if _unpublished(item, dest):
            item['staging'] = True
        if item.get('staging'):
            require(not os.path.lexists(dest), 'Destination reused after incomplete creation')
            dest = Path(item['stage'])
        if _automatic and item['status'] != 'retiring':
            require(item.get('staging') or item['status'] != 'ready', 'Workspace awaiting first consumer')
            require(item.get('staging') or item['retention'] == 'disposable' or
                    (item['retention'] == 'warm' and item['status'] == 'completed'),
                    'Held workspace')
        pin = _pin(root, item, fcntl.LOCK_EX)
    with pin:
        missing = not os.path.lexists(dest)
        tomb = _tomb(dest, item)
        project = tomb if missing and os.path.lexists(tomb) else None if missing else dest
        with _maintenance(project):
            if missing:
                require(item['status'] == 'retiring', 'Missing workspace')
                return _complete(root, dest, item, None)
            if item.get('staging'):
                return _retire(root, dest, item, None, {})
            with ws.lease(dest, owner) as seal:
                require(item['id'] == _registration(root, seal), 'Changed workspace ownership')
                return _retire(root, dest, item, seal, approved if approved is not None else {})


def _defer(root, item, exc, limits, now):
    with _gate(root):
        path = _record(root, item['path'])
        current = _load(path)
        if current != item:
            return None
        # An active reader is expected to deny the exclusive lock. Do not
        # charge a failed maintenance attempt or defer its last-use cleanup.
        if isinstance(exc, _PinBusy) and current['consumers']:
            return dict(path=item['path'], reason=str(exc))
        # A missing generation cannot authorize a metadata update either.
        # Preserve the prior result and surface the ownership problem in this run.
        try:
            _require_pin(root, current)
        except ERRORS as pin_error:
            return dict(path=item['path'], reason=str(pin_error))
        current['attempts'] += 1
        current.update(retry=now + limits['retry_s'], recovery=str(exc))
        _save(root, current)
        return dict(path=item['path'], reason=str(exc), retry=current['retry'],
                    warn=current['attempts'] == limits['warn_after'])


def _refresh(root, dest, item):
    # Reap dead scheduler reservations even when the owner wants to retain
    # the actual project. A still-open crash guard protects the entire cohort.
    with _gate(root):
        require(item == _load(_record(root, dest)), 'Reservation changed')
        # Check for inherited pins first. Only a held allocation scan can
        # share with new readers. Convert under the gate so retirement cannot
        # enter during conversion. Any reader changes the snapshot checked below.
        scan = item['retention'] == 'held' and item['status'] == 'completed' and not item['consumers']
        pin = _pin(root, item, fcntl.LOCK_EX, downgrade=scan)
    with pin, _maintenance(dest):
        _bind(dest, item)
        if item['consumers']:
            _quiescent(dest, [c['process'] for c in item['consumers'].values()])
        updated = dict(item, allocated=_allocation(dest), logs=_allocation(dest/'Crossing/Logs'),
                       refresh=False, retry=0)
        if item['consumers']:
            updated.update(consumers={}, status='completed', failures=item['failures'] + len(item['consumers']),
                           last_result='interrupted', recovery='abandoned workloads reconciled')
            if updated.get('editorTestImport', {}).get('lease') in item['consumers']:
                updated.pop('editorTestImport')
        with _gate(root):
            require(item == _load(_record(root, dest)), 'Reservation changed')
            _save(root, updated)
        return updated


def recover(parent=None):
    """Startup, final-consumer and checkpoint reconciliation. No age-only deletion."""
    root = home()
    limits = policy(root)
    now = time.time()
    boot = _boot()
    with _gate(root):
        records, errors = _accounted(root, boot)
    result = dict(retired=[], protected=errors)
    warm = sum(r['allocated'] for r in records if r['retention'] == 'warm')
    for item in sorted(records, key=lambda r: (r['last_activity'], r['id'])):
        dest = Path(item['path'])
        # The creation CLI can exit long before the first queued task starts.
        # Only the owner may withdraw a prepared workspace with no consumer.
        unpublished = _unpublished(item, dest)
        if (item['status'] == 'ready' and not unpublished) or parent and dest.parent != parent or item['retry'] > now:
            continue
        if item['status'] not in ('retiring', 'completed') and now - item['last_activity'] < limits['grace_s']:
            continue
        try:
            if not unpublished and item['status'] != 'retiring' and item['retention'] != 'disposable':
                if item['consumers'] or item.get('refresh'):
                    previous = item['allocated']
                    item = _refresh(root, dest, item)
                    if item['retention'] == 'warm':
                        warm += item['allocated'] - previous
                if item['retention'] == 'held' or warm <= limits['warm_bytes']:
                    continue
            outcome = retire(dest, item['owner'], _automatic=True)
            result['retired'].append(outcome)
            if item['retention'] == 'warm':
                warm -= item['allocated']
        except ERRORS as exc:
            delayed = _defer(root, item, exc, limits, now)
            if delayed:
                result['protected'].append(delayed)
    warnings = [r for r in result['protected'] if r.get('warn')]
    if warnings:
        print('Workspace recovery needs review: ' + json.dumps(warnings, separators=(',', ':')),
              file=sys.stderr)
    return result


def _watch_registration(root, dest, seal, digest, *, attaching=False):
    item = _load(_record(root, dest))
    require(item['id'] == _registration(root, seal) and item['owner'] == seal.get('owner')
            and item['status'] in ('active', 'ready', 'completed'), 'Unverified Watch workspace')
    _bind(dest, item)
    _require_pin(root, item)
    require(ws.is_digest(digest), 'Invalid staging digest')
    marker = ws.input_path(dest, ws.STAGED)
    if attaching:
        require('watch' not in item and not marker.exists() and not item['consumers']
                and item['status'] != 'active', 'Workspace already attached or in use')
    else:
        require(item.get('watch') == digest, 'No verified Watch attachment')
        require(ws.sha(marker) == digest, 'Changed staging receipt')
    return item


@contextmanager
def register_watch(dest, seal, digest):
    """Validate before the composer writes. The mutation lease spans the transaction."""
    root = home(create=False)
    with _gate(root, create=False):
        item = _watch_registration(root, dest, seal, digest, attaching=True)
        yield
        _require_pin(root, item)
        require(ws.sha(ws.input_path(dest, ws.STAGED)) == digest, 'Changed staging receipt')
        item['watch'] = digest
        _save(root, item)


def check_watch_attachment(dest, seal, digest):
    """Check an already exclusive donor without trying to lock it twice."""
    root = home(create=False)
    with _gate(root, create=False):
        _watch_registration(root, dest, seal, digest)


@contextmanager
def watch_reader(dest, seal, digest):
    """Keep the registration alive through the last preparation read."""
    root = home(create=False)
    with _gate(root, create=False):
        item = _watch_registration(root, dest, seal, digest)
        pin = _pin(root, item, fcntl.LOCK_SH)
    with pin:
        yield


def check_seal(dest, seal):
    root = home(create=False)
    with _gate(root, create=False):
        item = _load(_record(root, dest))
        require(item['id'] == _registration(root, seal) and item['owner'] == seal.get('owner')
                and item['status'] in ('active', 'ready', 'completed'),
                'Unverified clone donor')
        _bind(dest, item)
        # The registered seal and the caller's decoded copy must agree.
        # A valid lease alone cannot authenticate substituted observations.
        require(hashlib.sha256(json.dumps(seal, sort_keys=True).encode()).hexdigest() == item['seal'],
                'Changed workspace seal contents')
        _require_pin(root, item)


@contextmanager
def exclusive_mutation(dest, seal):
    """Hold the consumer pin while the caller holds the source lease.

    Take it under the registration gate so admission cannot race the check.
    Other projects can proceed during the potentially long copy or reset.
    """
    root = home(create=False)
    with _gate(root, create=False):
        try:
            item = _load(_record(root, dest))
        except FileNotFoundError as exc:
            raise ValueError('Missing workspace registration') from exc
        require(item['id'] == _registration(root, seal) and item['owner'] == seal['owner'],
                'Changed workspace ownership')
        _bind(dest, item)
        require(item['status'] in ('ready', 'completed') and not item['consumers']
                and not item['reserve'] and not item.get('staging') and _absent(_journal(root, item)),
                'Workspace not idle')
        pin = _pin(root, item, fcntl.LOCK_EX)
    with pin:
        yield


def _allocation(path):
    if not path.exists():
        return 0
    require(path.resolve() == path, 'Linked allocation root')
    data = subprocess.check_output(['/usr/bin/du', '-skx', str(path)], text=True, timeout=60)
    return int(data.split()[0])*1024


def budget(parent):
    root = home()
    limits = policy(root)
    boot = _boot()
    with _maintenance():
        with _gate(root):
            usage = _budget(root, parent/'.request', 0, boot=boot)
        usage['archive_bytes'] = _allocation(root/'archive')
    usage['review'] = [key for key in ('archive_bytes', 'warm_bytes', 'logs_bytes')
                       if usage[key] > limits[key]]
    return dict(usage=usage, limits=limits)
