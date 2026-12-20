"""Stage an exact game revision with explicit, ordered changes outside the checkout.

create PATH [--rev HEAD] [--overlay PATCH.json]... [--take REPO/PATH]...
verify PATH | reset PATH --owner ID | remove PATH --owner ID

An overlay maps repository paths to {before, after, file}. Hashes are SHA-256.
Use null for absent files. Sources are relative to the overlay directory. Use
--take for an explicit file from this checkout, including additions/deletions.
"""
import argparse
from contextlib import contextmanager
import fcntl
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import uuid

ROOT = Path(__file__).resolve().parents[2]
SEAL = '.crossing-source.json'
ROOTS = ('Crossing', 'benchmark', '.agents/skills')
GENERATED = ('Crossing/Library', 'Crossing/Builds', 'Crossing/Logs', 'Crossing/Temp',
             'Crossing/obj', 'Crossing/UserSettings', 'Crossing/Recordings', 'Crossing/MemoryCaptures')
SESSION = ('Crossing/Temp', 'Crossing/Logs', 'Crossing/UserSettings', 'Crossing/Recordings')
PLUGIN = 'Crossing/Assets/Plugins/CrossingWindow.bundle'


def git(*args):
    return subprocess.check_output(['git', '-C', ROOT, *args])


def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def require(value, reason):
    if not value:
        raise ValueError(reason)


def unique(items):
    data = {}
    for key, value in items:
        require(key not in data, f'Duplicate {key}')
        data[key] = value
    return data


def relative(key):
    require(isinstance(key, str) and key and not key.startswith('/') and
            all(x not in ('', '.', '..') for x in key.split('/')) and
            not any(c in key for c in ('\\', '\x00', '\n', '\r')), f'Unsafe path {key!r}')
    return key


def input_path(directory, key):
    path = directory / relative(key)
    require(path.resolve() == path and not path.is_symlink(), f'Link in {path}')
    if path.exists():
        info = path.stat()
        require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, f'Expected regular source {path}')
    return path


def excluded(key):
    return (key in GENERATED or key.startswith(tuple(x + '/' for x in GENERATED))
            or key == PLUGIN or '__pycache__' in key.split('/')
            or key.startswith(('Crossing/Server/', 'Crossing/Tests/', 'Crossing/Diagnostics/'))
            and len(key.split('/')) >= 3 and key.split('/')[2] in ('obj', 'bin'))


def controlled(key):
    require(relative(key).startswith(tuple(p + '/' for p in ROOTS)) and not excluded(key)
            and not any(x.startswith('.') and x not in ('.agents', '.gitignore') for x in key.split('/')),
            f'Outside staged source roots: {key}')


def files(root):
    def visit(directory):
        for p in directory.iterdir():
            name = p.relative_to(root).as_posix()
            if name == SEAL:
                continue
            require(not p.is_symlink(), f'Unexpected link {name}')
            if excluded(name):
                continue
            if p.is_dir():
                yield from visit(p)
            else:
                controlled(name)
                path = input_path(root, name)
                yield name, sha(path)
    return dict(visit(root))


def validate_assets(manifest):
    folded = set()
    for path in manifest:
        require(path.casefold() not in folded, f'Case collision {path}')
        folded.add(path.casefold())
        if path.startswith('Crossing/Assets/'):
            if not path.endswith('.meta'):
                require(path + '.meta' in manifest, f'Missing Unity metadata for {path}')
            else:
                linked = path[:-5]
                require(linked == PLUGIN or linked in manifest or
                        any(k.startswith(linked + '/') for k in manifest),
                        f'Orphan Unity metadata {path}')


def source_plan(paths, take, initial):
    """Resolve all changes and hashes before copying anything from the working tree."""
    result, observed, steps = dict(initial), {}, []
    def observe(p):
        h = sha(p) if p.exists() else None
        require(observed.setdefault(p, h) == h, f'Source moved {p}')
        return h

    def change(key, source, before, after):
        controlled(key)
        require(result.get(key) == before, f'Stale overlay base for {key}')
        if after is None:
            require(before is not None and source is None, f'Missing removal target {key}')
            del result[key]
        else:
            require(source and observe(source) == after, f'Changed overlay source {key}')
            result[key] = after
        steps.append((key, source, before, after))

    for overlay in paths:
        overlay = input_path(overlay.parent.resolve(), overlay.name)
        observe(overlay)
        rows = json.loads(overlay.read_bytes(), object_pairs_hook=unique)
        require(isinstance(rows, dict) and rows, 'Expected an overlay object')
        for key, row in rows.items():
            require(isinstance(row, dict) and set(row) == {'before', 'after', 'file'}, f'Invalid entry {key}')
            source = input_path(overlay.parent, row['file']) if row['file'] is not None else None
            change(key, source, row['before'], row['after'])
    require(len(set(take)) == len(take), 'Repeated --take')
    for key in take:
        controlled(key)
        source = input_path(ROOT, key)
        h = observe(source)
        change(key, source if h else None, result.get(key), h)
    validate_assets(result)
    return steps, result, observed


def unchanged(observed):
    for p, expected in observed.items():
        require(p.resolve() == p and not p.is_symlink() and
                (sha(p) if p.exists() else None) == expected, f'Input changed during capture: {p}')


def export(folder, revision):
    listing = git('ls-tree', '-r', '-z', revision, '--', *ROOTS).decode().split('\0')
    for row in filter(None, listing):
        head, key = row.split('\t', 1)
        controlled(key)
        require(head.split()[0] in ('100644', '100755'), f'Unsupported git entry {key}')
    with subprocess.Popen(['git', '-C', ROOT, 'archive', revision, '--', *ROOTS],
                          stdout=subprocess.PIPE) as proc:
        try:
            subprocess.run(['tar', '-xf', '-', '-C', folder], stdin=proc.stdout, check=True)
            require(proc.wait() == 0, 'Unable to export revision')
        except BaseException:
            # subprocess.run already reaped tar. Don't wait for an archive
            # producer blocked on a full pipe when the owner is interrupted.
            if proc.poll() is None:
                proc.kill()
            proc.wait()
            raise
    initial = files(folder)
    require(len(initial) == len(listing) - 1 and 'Crossing/ProjectSettings/ProjectVersion.txt' in initial,
            'Incomplete Git archive')
    return initial


def create(dest, revision, overlays=(), take=()):
    require(not dest.exists() and not dest.is_symlink(), 'Destination already exists')
    require(ROOT != dest and ROOT not in dest.parents and dest.parent.is_dir(),
            'Use a private parent outside the checkout')
    commit = git('rev-parse', '--verify', '--end-of-options', revision + '^{commit}').decode().strip()
    stage = Path(tempfile.mkdtemp(dir=dest.parent, prefix='.sealing-'))
    try:
        initial = export(stage, commit)
        steps, expected, observed = source_plan(overlays, take, initial)
        for key, source, before, h in steps:
            p = input_path(stage, key)
            if h is None:
                p.unlink()
                while p.parent != stage and not any(p.parent.iterdir()):
                    p.parent.rmdir()
                    p = p.parent
            elif before != h:
                p.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, p)
                if before is None:
                    p.chmod(0o700 if source.stat().st_mode & 0o111 else 0o600)
        require(files(stage) == expected, 'Incomplete capture')
        if 'Crossing/Directory.Build.targets' in expected:
            from projections import check
            check(stage/'Crossing', cache=False)
        unchanged(observed)
        # Baseline for a precise reset. Mutable caches are never copied back.
        owner = uuid.uuid4().hex
        seal = dict(version=1, revision=commit, owner=owner, path=str(dest),
                    device=stage.stat().st_dev, inode=stage.stat().st_ino,
                    changes=[[k, b, a] for k, _, b, a in steps], files=expected,
                    executables=sorted(k for k in expected if (stage/k).stat().st_mode & 0o111))
        with (stage/SEAL).open('x') as f:
            json.dump(seal, f, sort_keys=True)
            f.flush()
            os.fsync(f.fileno())
        require(not dest.exists() and not dest.is_symlink(), 'Destination changed during capture')
        stage.rename(dest)
        return dict(path=str(dest), owner=owner, revision=commit, inputs=len(expected), changes=len(steps))
    finally:
        if stage.is_dir():
            shutil.rmtree(stage)


@contextmanager
def lease(dest, owner, *, read_only=False):
    """Share source verification only. Editors, transfer and cleanup retain exclusive access."""
    path = input_path(dest, SEAL)
    with path.open() as stream:
        mode = fcntl.LOCK_SH if read_only else fcntl.LOCK_EX
        fcntl.flock(stream, mode | fcntl.LOCK_NB)
        info = dest.stat()
        seal = json.load(stream, object_pairs_hook=unique)
        require(info.st_uid == os.getuid() and info.st_mode & 0o077 == 0
                and (owner is None or (dest != ROOT and ROOT not in dest.parents and dest not in ROOT.parents))
                and (seal['path'], seal['device'], seal['inode'], seal['version']) ==
                (str(dest), info.st_dev, info.st_ino, 1), 'Unowned workspace')
        if owner is not None:
            require(owner and owner == seal['owner'], 'Wrong workspace owner')
        yield seal


def verify(dest, seal):
    actual = files(dest)
    expected = seal['files']
    changed = sorted(k for k in actual.keys() | expected.keys() if actual.get(k) != expected.get(k))
    require(not changed, f'Staged input changed: {changed[:3]}')
    require(sorted(k for k in actual if (dest/k).stat().st_mode & 0o111) == seal['executables'],
            'Executable metadata changed')
    return dict(revision=seal['revision'], inputs=len(actual), verified=True)


def reset(dest, seal):
    """Only reset fixture state on an intact sealed project. Keep warm imports."""
    result = verify(dest, seal)
    require(not (dest/'Crossing/Temp/UnityLockfile').exists(), 'Editor still owns workspace')
    for key in SESSION:
        p = dest/key
        if p.exists():
            require(p.resolve() == p and p.is_dir(), f'Unexpected cache path {p}')
            shutil.rmtree(p)
    return result


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='action', required=True)
    for action in ('create', 'verify', 'reset', 'remove'):
        c = commands.add_parser(action)
        c.add_argument('path', type=Path)
        if action == 'create':
            c.add_argument('--rev', default='HEAD')
            c.add_argument('--overlay', type=Path, action='append', default=[])
            c.add_argument('--take', action='append', default=[])
        elif action != 'verify':
            c.add_argument('--owner', required=True)
    args = parser.parse_args(argv)
    dest = args.path.parent.resolve(strict=True) / args.path.name
    require(dest.name not in ('', '.', '..') and not dest.is_symlink(), 'Invalid workspace')
    if args.action == 'create':
        return create(dest, args.rev, args.overlay, args.take)
    with lease(dest, getattr(args, 'owner', None), read_only=args.action == 'verify') as seal:
        if args.action == 'verify':
            return verify(dest, seal)
        if args.action == 'reset':
            return reset(dest, seal)
        require(not (dest/'Crossing/Temp/UnityLockfile').exists(), 'Active editor')
        shutil.rmtree(dest)
        return dict(removed=str(dest))


if __name__ == '__main__':
    def interrupt(signum, frame):
        # Unwind through create's finally and let cleanup finish even when
        # both the launcher and its process group receive a stop request.
        for sig in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
            signal.signal(sig, signal.SIG_IGN)
        raise SystemExit(128 + signum)
    try:
        for sig in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP):
            signal.signal(sig, interrupt)
        os.umask(0o077)
        print(json.dumps(main()))
    except (OSError, ValueError, KeyError, subprocess.CalledProcessError) as error:
        sys.exit(f'Workspace: {error}')
