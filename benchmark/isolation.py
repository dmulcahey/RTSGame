"""Serialize engine, host and timing jobs per user. Never terminate other sessions."""
import argparse
from contextlib import contextmanager
from datetime import datetime
import fcntl
import math
import os
from pathlib import Path
import secrets
import signal
import stat
import subprocess
import sys
import time

# A child may have a disposable TMPDIR. Use the same location as the original
# launcher, even across editor, player and verification homes.
def lock_path():
    if sys.platform == 'darwin':
        temp = subprocess.check_output(['/usr/bin/getconf', 'DARWIN_USER_TEMP_DIR'], text=True).strip()
    else:
        temp = '/tmp'
    return Path(temp) / f'meridian-{os.getuid()}.lock'


LOCK = lock_path()
BLOCKERS = {"The Crossing", "CrossingServer", "Meridian", "Unity", "UnrealEditor", "UnrealEditor-Cmd", "bee_backend", "Unity Hub", "EpicGamesLauncher",
            "Blender", "ShaderCompileWorker", "UnrealBuildTool", "UnityShaderCompiler",
            "UnityPackageManager", "zenserver", "EpicWebHelper", "Unity Hub Helper"}
HEAVY = ('native', 'editor', 'player', 'blender', 'measure')


def _open():
    fd = os.open(LOCK, os.O_RDWR | os.O_CREAT | os.O_NOFOLLOW | os.O_NONBLOCK, 0o600)
    info = os.fstat(fd)
    if (not stat.S_ISREG(info.st_mode) or info.st_uid != os.getuid()
            or info.st_nlink != 1 or info.st_mode & 0o022):
        os.close(fd)
        raise SystemExit("Unsafe isolation file")
    os.fchmod(fd, 0o600)
    return os.fdopen(fd, "r+")


def owned():
    """A stale environment or copied PID must not grant the heavy slot."""
    owner = os.environ.get('MERIDIAN_OWNER', '')
    ticket = os.environ.get('MERIDIAN_TICKET', '')
    if owner.isdecimal() and len(ticket) == 48:
        with _open() as lease:
            try:
                fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                if lease.readline(160).strip() == owner + ' ' + ticket:
                    # Wrappers can be nested behind a shell, python or dotnet.
                    rows = subprocess.check_output(['/bin/ps', '-axo', 'pid=,ppid='], text=True)
                    parents = dict(row.split() for row in rows.splitlines() if row.strip())
                    pid = str(os.getppid())
                    while pid in parents and pid not in ('0', '1'):
                        if pid == owner:
                            return
                        pid = parents.pop(pid)
    raise SystemExit('Invalid inherited isolation owner. Run the outer launcher again.')


@contextmanager
def slot(resource='native', wait=0):
    if os.getenv('MERIDIAN_OWNER') or os.getenv('MERIDIAN_TICKET'):
        owned()
        yield
        return
    if resource == 'managed':
        # Compilation and isolated headless jobs cannot grant a native lease.
        yield
        return
    if resource not in HEAVY:
        raise ValueError("Unknown isolation class")
    started = time.monotonic()
    deadline = started + wait
    with _open() as lease:
        while True:
            try:
                fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
                break
            except BlockingIOError:
                left = deadline - time.monotonic()
                if left <= 0:
                    raise SystemExit(f'Another Meridian operation is running. {resource} wait expired.')
                time.sleep(min(0.25, left))
        owner, ticket = str(os.getpid()), secrets.token_hex(24)
        lease.truncate(0)
        lease.write(f'{owner} {ticket}\n')
        lease.flush()
        os.environ.update(MERIDIAN_OWNER=owner, MERIDIAN_TICKET=ticket)
        try:
            if wait:
                print(f'{resource} slot acquired after {time.monotonic()-started:.3f}s', file=sys.stderr)
            yield
        finally:
            os.environ.pop('MERIDIAN_OWNER', None)
            os.environ.pop('MERIDIAN_TICKET', None)
            lease.truncate(0)


def run(command, timeout=None):
    """Reap just our process group before releasing the lease, including on interruption."""
    if not command:
        raise SystemExit('Expected a command')
    process = subprocess.Popen(command, start_new_session=True)
    def interrupt(signum, frame):
        raise SystemExit(128 + signum)
    old = {s: signal.signal(s, interrupt) for s in (signal.SIGTERM, signal.SIGHUP)}
    try:
        try:
            result = process.wait(timeout=timeout)
            return result if result >= 0 else 128 - result
        except subprocess.TimeoutExpired:
            print(f'Owned job timed out after {timeout:g}s: {Path(command[0]).name}', file=sys.stderr)
            return 124
    finally:
        for sig, handler in old.items():
            signal.signal(sig, handler)
        if process.returncode is None:
            for sig in (signal.SIGTERM, signal.SIGKILL):
                try:
                    os.killpg(process.pid, sig)
                except ProcessLookupError:
                    break
                try:
                    process.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    continue
                try:
                    os.killpg(process.pid, 0)
                except ProcessLookupError:
                    break
            process.wait()


def blockers(processes):
    return [Path(line.strip()).name for line in processes.splitlines()
            if Path(line.strip()).name in BLOCKERS]


def check(label):
    if os.getenv("MERIDIAN_OWNER") or os.getenv("MERIDIAN_TICKET"):
        owned()
    idle = []
    for attempt in range(90):
        processes = subprocess.check_output(["/bin/ps", "-axo", "comm="], text=True)
        busy = blockers(processes)
        # Unity can return the editor lease a few seconds before its package
        # manager exits. Require an empty slot even after that short drain.
        if busy and (set(busy)=={'zenserver'} or
                     (attempt < 10 and set(busy)=={'UnityPackageManager'})):
            time.sleep(2)
            continue
        if busy:
            sys.exit(f"{label} blocked by {', '.join(sorted(set(busy)))}")
        if label.endswith("-preview"):
            return
        sample = subprocess.check_output(["/usr/sbin/iostat", "-C", "-w", "1", "-c", "3"], text=True)
        idle = [int(row.split()[-4]) for row in sample.splitlines()[-2:]]
        if min(idle) >= 85:
            print(datetime.now().isoformat(timespec="seconds"), label, "no blockers, CPU idle", idle, flush=True)
            return
    if busy:
        sys.exit(f"{label} blocked by {busy}")
    sys.exit(f"CPU busy before {label}. Last idle percentages {idle}")


def main(argv):
    if argv[:1] == ['owned'] and len(argv) == 1:
        return owned()
    if argv[:1] == ['check'] and len(argv) == 2:
        return check(argv[1])
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--resource', choices=HEAVY+('managed',), default='native')
    parser.add_argument('--wait', type=float, default=0, help='seconds to wait for the shared slot')
    parser.add_argument('--timeout', type=float, help='maximum wall seconds for the owned process group')
    parser.add_argument('command', nargs=argparse.REMAINDER)
    a = parser.parse_args(argv)
    if not math.isfinite(a.wait) or a.wait < 0 or (a.timeout is not None and
            (not math.isfinite(a.timeout) or a.timeout <= 0)):
        parser.error('Invalid wait or timeout')
    if a.command[:1] == ['--']:
        a.command.pop(0)
    with slot(a.resource, a.wait):
        return run(a.command, a.timeout)


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
