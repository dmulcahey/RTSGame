"""Retain selected private inputs, never remove a source or replace an archive.

pack STORE NAME SOURCE [--revision REV] [--paths PATHS.json]
verify STORE NAME [--source SOURCE]
restore STORE NAME FRESH_DEST
index STORE [--digest SHA256] [--path SUBSTRING]

The optional selection is an exact {relative_path: lowercase_sha256} object.
Without it the whole source tree is required. The retirement owner still checks
the full inventory, exclusions and leases. Restore writes an inert copy under a
private parent outside the checkout. A historical workspace seal is evidence,
not a lease on a new directory. Use the project Python on macOS.

Each immutable manifest doubles as an index. The verified commit supplies
unchanged Git blobs. Other file bytes live in objects/<sha256>.zst, one ordinary
checksummed Zstandard frame each. Retries can reuse completed objects. Only a
verified extraction permits publishing the manifest. No hard-link sharing.
"""
import argparse
import base64
from compression import zstd
from contextlib import contextmanager
import ctypes
import errno
import fcntl
import hashlib
import json
import os
from pathlib import Path, PureWindowsPath
import re
import stat
import subprocess
import sys
import tempfile
import unicodedata

import workspace as ws
from workspace import require, is_digest, unique

# The supported Darwin ABI supplies exclusive rename and fd-based attributes.
# Python's os module does not expose these APIs on this host.
libc = ctypes.CDLL(None, use_errno=True)
libc.acl_get_fd.restype = ctypes.c_void_p
libc.flistxattr.restype = libc.fgetxattr.restype = ctypes.c_ssize_t
libc.fchflags.argtypes = (ctypes.c_int, ctypes.c_uint)
RENAME_EXCL = 0x00000004  # sys/stdio.h
CLONE_NOOWNERCOPY = 0x0002  # sys/clonefile.h
READ = os.O_RDONLY | os.O_NOFOLLOW_ANY | os.O_NONBLOCK
BLOCK = 1024 * 1024
GIT_LOCAL = ('--no-lazy-fetch', '--no-replace-objects')


def _ok(result):
    if result < 0:
        error = ctypes.get_errno()
        raise OSError(error, os.strerror(error))
    return result


def _direct(path):
    path = Path(path).absolute()
    require(path == path.resolve() and not path.is_symlink(), f'Use a direct path: {path}')
    return path


def _private(path):
    st = _direct(path).lstat()
    require(stat.S_ISDIR(st.st_mode) and st.st_uid == os.getuid() and not st.st_mode & 0o077,
            f'Expected an owner-only directory: {path}')


def _key(path):
    ws.relative(path)
    require(not PureWindowsPath(path).drive and '.git' not in path.casefold().split('/'),
            f'Unsafe archive path {path!r}')
    return path


def _manifest(store, name):
    require(isinstance(name, str) and re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9._-]*', name),
            'Invalid archive name')
    return store/'manifests'/(name + '.json')


@contextmanager
def _store(path, *, write=False):
    store = _direct(path)
    if write:
        store.mkdir(mode=0o700, exist_ok=True)
    _private(store)
    fd = os.open(store, READ | os.O_DIRECTORY)
    try:
        fcntl.flock(fd, fcntl.LOCK_EX if write else fcntl.LOCK_SH)
        for part in (store/'objects', store/'manifests'):
            if write:
                part.mkdir(mode=0o700, exist_ok=True)
            _private(part)
        if write:
            os.fsync(fd)
        yield store
        require(os.path.samestat(os.fstat(fd), store.lstat()), 'Archive store replaced')
    finally:
        os.close(fd)


def _publish(stage, target):
    # os.replace and POSIX rename can silently discard an existing target.
    _ok(libc.renamex_np(os.fsencode(stage), os.fsencode(target), RENAME_EXCL))
    fd = os.open(target.parent, READ | os.O_DIRECTORY)
    try:
        os.fsync(fd)
    finally:
        os.close(fd)


@contextmanager
def _write(target):
    fd, temp = tempfile.mkstemp(dir=target.parent, prefix='.writing-')
    try:
        with os.fdopen(fd, 'wb') as stream:
            yield stream
            stream.flush()
            os.fchmod(fd, 0o400)
            os.fsync(fd)
        _publish(temp, target)
    finally:
        Path(temp).unlink(missing_ok=True)


@contextmanager
def _read(path, *, private=False):
    with os.fdopen(os.open(path, READ), 'rb') as file:
        st = os.fstat(file.fileno())
        require(stat.S_ISREG(st.st_mode) and st.st_nlink == 1 and st.st_uid == os.getuid()
                and (not private or not st.st_mode & 0o077), f'Unsafe file: {path}')
        yield file
        now = path.lstat()
        require(os.path.samestat(st, now) and st.st_ctime_ns == now.st_ctime_ns,
                f'File changed during read: {path}')


def _attributes(fd):
    ctypes.set_errno(0)
    acl = libc.acl_get_fd(fd)
    if acl:
        libc.acl_free(ctypes.c_void_p(acl))
        raise ValueError('Protect inputs with custom access control lists')
    require(ctypes.get_errno() == errno.ENOENT, 'Could not inspect access control list')
    length = _ok(libc.flistxattr(fd, None, 0, 0))
    names = ctypes.create_string_buffer(length)
    require(_ok(libc.flistxattr(fd, names, length, 0)) == length, 'Changed attribute list')
    attrs = {}
    for key in filter(None, names.raw.split(b'\0')):
        size = _ok(libc.fgetxattr(fd, key, None, 0, 0, 0))
        value = ctypes.create_string_buffer(size)
        require(_ok(libc.fgetxattr(fd, key, value, size, 0, 0)) == size, 'Changed attribute')
        attrs[os.fsdecode(key)] = base64.b64encode(value.raw).decode('ascii')
    return attrs


def _metadata(fd):
    st = os.fstat(fd)
    flags = st.st_flags
    require(st.st_uid == os.getuid() and not st.st_mode & 0o7000
            and (not flags or flags == stat.UF_HIDDEN and stat.S_ISREG(st.st_mode)),
            'Protect foreign, flagged or special-mode inputs')
    row = dict(mode=stat.S_IMODE(st.st_mode), gid=st.st_gid,
               mtime_ns=st.st_mtime_ns, attrs=_attributes(fd))
    # Omit the default to preserve the original manifest and receipt bytes.
    if flags:
        row['flags'] = flags
    return row


def _scan(root, paths=None):
    """Capture the exact selected bytes and their containing directories."""
    files, dirs = {}, {}
    if paths is not None:
        require(isinstance(paths, dict) and paths and all(is_digest(h) for h in paths.values()),
                'Expected a nonempty mapping of paths to SHA-256')
        keys = set()
        for key in paths:
            keys.update(str(p) for p in Path(_key(key)).parents)
            keys.add(key)
    def visit(key):
        path = root/key
        st = path.lstat()
        if stat.S_ISDIR(st.st_mode):
            fd = os.open(path, READ | os.O_DIRECTORY)
            try:
                dirs[key] = _metadata(fd)
                if paths is None:
                    for child in sorted(os.listdir(fd)):
                        visit(_key(str(Path(key)/child)))
            finally:
                os.close(fd)
        else:
            require(stat.S_ISREG(st.st_mode), f'Unsafe entry: {key}')
            with _read(path) as file:
                digest = hashlib.file_digest(file, 'sha256').hexdigest()
                files[key] = dict(_metadata(file.fileno()), size=st.st_size, sha256=digest)
        now = path.lstat()
        require(os.path.samestat(st, now) and st.st_ctime_ns == now.st_ctime_ns,
                f'Changed source: {key}')
    if paths is None:
        visit('.')
    else:
        for key in sorted(keys):
            visit(key)
        require({k: r['sha256'] for k, r in files.items()} == paths, 'Changed or missing selected file')
    return dict(files=files, dirs=dirs)


def _tree(revision):
    commit = ws.git(*GIT_LOCAL, 'rev-parse', '--verify', '--end-of-options',
                    revision+'^{commit}').decode().strip()
    require(re.fullmatch(r'[0-9a-f]{40}|[0-9a-f]{64}', commit), 'Missing revision')
    # A loose object that happens to exist today is not a durable source.
    refs = ws.git(*GIT_LOCAL, 'for-each-ref', '--contains='+commit, '--format=%(refname)',
                  'refs/heads', 'refs/tags', 'refs/remotes')
    require(refs.strip(), 'Unretained Git commit')
    blobs = {}
    for row in ws.git(*GIT_LOCAL, 'ls-tree', '-rz', commit).split(b'\0'):
        if row:
            head, path = row.split(b'\t', 1)
            mode, kind, blob = head.decode().split()
            if mode in ('100644', '100755') and kind == 'blob':
                blobs[os.fsdecode(path)] = blob
    return commit, blobs


@contextmanager
def _blobs(enabled):
    if not enabled:
        yield None
        return
    with subprocess.Popen(['git', '-C', ws.ROOT, *GIT_LOCAL, 'cat-file', '--batch'],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE) as git:
        try:
            yield git
            git.stdin.close()
            require(git.wait() == 0, 'Git batch failed')
        finally:
            if git.poll() is None:
                git.kill()


def _blob(git, oid, output=None):
    git.stdin.write((oid+'\n').encode())
    git.stdin.flush()
    header = git.stdout.readline().decode().split()
    require(len(header) == 3 and header[:2] == [oid, 'blob'], 'Missing Git blob')
    left = int(header[2])
    digest = hashlib.sha256()
    while left:
        data = git.stdout.read(min(left, BLOCK))
        require(data, 'Incomplete Git blob')
        digest.update(data)
        if output is not None:
            output.write(data)
        left -= len(data)
    require(git.stdout.read(1) == b'\n', 'Malformed Git contents')
    return digest.hexdigest()


def _objects(store, source, files, tree):
    refs = {}
    # Look up exact bytes before compressing anything, including renamed copies
    # present elsewhere in the selection. Never use smudged checkout bytes.
    with _blobs(bool(tree)) as git:
        for key, row in files.items():
            digest = row['sha256']
            if key in tree and digest not in refs and _blob(git, tree[key]) == digest:
                refs[digest] = dict(git=tree[key], path=key)
    for key, row in files.items():
        digest = row['sha256']
        if digest in refs:
            continue
        obj = store/'objects'/(digest+'.zst')
        if not os.path.lexists(obj):
            with _read(source/key) as file, _write(obj) as temp:
                observed = hashlib.sha256()
                with zstd.open(temp, 'wb', options={zstd.CompressionParameter.checksum_flag: 1}) as out:
                    out.write(b'')  # Empty inputs also need a valid frame.
                    while chunk := file.read(BLOCK):
                        observed.update(chunk)
                        out.write(chunk)
                require(observed.hexdigest() == digest, f'Input changed before compression: {key}')
        with _read(obj, private=True) as file:
            refs[digest] = dict(zstd=hashlib.file_digest(file, 'sha256').hexdigest())
    return refs


def _encode(data):
    return (json.dumps(data, sort_keys=True, separators=(',', ':'), allow_nan=False)+'\n').encode()


def _validate(data, name):
    require(isinstance(data, dict) and set(data) == {'name', 'version', 'source', 'identity',
            'scope', 'revision', 'files', 'dirs', 'objects'} and data['name'] == name and
            type(data['version']) is int and data['version'] == 1 and data['scope'] in ('selection', 'tree')
            and isinstance(data['source'], str) and Path(data['source']).is_absolute()
            and isinstance(data['identity'], list) and len(data['identity']) == 2
            and all(type(n) is int for n in data['identity']) and (data['revision'] is None or
            isinstance(data['revision'], str) and re.fullmatch(r'[0-9a-f]{40}|[0-9a-f]{64}', data['revision'])),
            'Invalid archive header')
    files, dirs, refs = data['files'], data['dirs'], data['objects']
    require(all(isinstance(t, dict) and all(isinstance(r, dict) for r in t.values())
                for t in (files, dirs, refs)) and '.' in dirs and
            (files or data['scope'] == 'tree') and
            not files.keys() & dirs.keys(), 'Incomplete archive')
    seen = set()
    for key, row in (files | dirs).items():
        if key != '.':
            require(str(Path(_key(key)).parent) in dirs, f'Missing directory for {key}')
        folded = unicodedata.normalize('NFD', key).casefold()
        require(folded not in seen, f'Aliased archive entry {key}')
        seen.add(folded)
        fields = {'gid', 'mode', 'mtime_ns', 'attrs'}
        if key in files:
            fields.update(('sha256', 'size'))
            require(is_digest(row.get('sha256')) and type(row.get('size')) is int
                    and row['size'] >= 0, f'Invalid file entry {key}')
            if 'flags' in row:
                require(type(row['flags']) is int and row['flags'] == stat.UF_HIDDEN,
                        f'Invalid flags for {key}')
                fields.add('flags')
        require(set(row) == fields and type(row['mode']) is int and 0 <= row['mode'] <= 0o777
                and type(row['gid']) is int and row['gid'] >= 0 and type(row['mtime_ns']) is int
                and isinstance(row['attrs'], dict) and all(isinstance(v, str) for v in row['attrs'].values()),
                f'Invalid metadata for {key}')
    require(set(refs) == {r['sha256'] for r in files.values()}, 'Incomplete object map')
    for digest, ref in refs.items():
        if 'git' in ref:
            require(set(ref) == {'git', 'path'} and isinstance(ref['path'], str) and ref['path'] in files and
                    files[ref['path']]['sha256'] == digest and data['revision'], 'Unbound Git reference')
        else:
            require(set(ref) == {'zstd'} and is_digest(ref['zstd']), 'Invalid compressed reference')


def _load(store, name):
    with _read(_manifest(store, name), private=True) as f:
        raw = f.read()
    envelope = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(envelope, dict) and set(envelope) == {'archive', 'sha256'}
            and _encode(envelope) == raw and
            hashlib.sha256(_encode(envelope['archive'])).hexdigest() == envelope['sha256'],
            'Damaged archive manifest')
    _validate(envelope['archive'], name)
    return envelope['archive']


def _apply(path, row):
    fd = os.open(path, READ)
    try:
        if os.fstat(fd).st_gid != row['gid']:
            os.fchown(fd, -1, row['gid'])
        for key, value in row['attrs'].items():
            raw = base64.b64decode(value, validate=True)
            require(key and '\0' not in key, 'Invalid attribute name')
            _ok(libc.fsetxattr(fd, os.fsencode(key), raw, len(raw), 0, 0))
        if 'flags' in row:
            # FinderInfo can already have set UF_HIDDEN. Keep its exact bytes
            # and avoid clearing unexpected flags on the fresh extraction.
            flags = os.fstat(fd).st_flags
            require(flags in (0, row['flags']), 'Unexpected flags during recovery')
            if not flags:
                _ok(libc.fchflags(fd, row['flags']))
        os.fchmod(fd, row['mode'])
        os.utime(fd, ns=(row['mtime_ns'], row['mtime_ns']))
    finally:
        os.close(fd)


def _clone_git_source(source, path, row):
    clone = getattr(libc, 'fclonefileat', None)
    if clone is None or row['attrs'] or 'flags' in row:
        return False
    with _read(source) as donor:
        fd = donor.fileno()
        metadata = _metadata(fd)
        if metadata['attrs'] or 'flags' in metadata:
            return False
        before = os.fstat(fd)
        require(before.st_size == row['size'] and
                hashlib.file_digest(donor, 'sha256').hexdigest() == row['sha256'],
                f'Changed Git-backed source: {source}')
        parent = os.open(path.parent, READ | os.O_DIRECTORY)
        try:
            try:
                _ok(clone(fd, parent, os.fsencode(path.name), CLONE_NOOWNERCOPY))
            except OSError as exc:
                if exc.errno in (errno.EXDEV, errno.ENOTSUP, errno.ENOSYS):
                    return False
                raise
        finally:
            os.close(parent)
        # The file must have independent metadata before applying the manifest.
        # fclonefileat shares data blocks, never an inode. ACLs are not copied.
        with _read(path) as output:
            metadata = _metadata(output.fileno())
            require(not os.path.samestat(before, os.fstat(output.fileno())) and
                    not metadata['attrs'] and 'flags' not in metadata, 'Unsafe Git clone')
    return True


def _extract(store, data, root, source):
    revision = data['revision']
    if revision:
        commit, tree = _tree(revision)
        require(commit == revision, 'Git revision changed')
    directories = sorted(data['dirs'], key=lambda k: len(Path(k).parts))
    for key in directories:
        (root/key).mkdir(mode=0o700)
    with _blobs(bool(revision)) as git:
        for key, row in data['files'].items():
            digest = row['sha256']
            ref = data['objects'][digest]
            path = root/key
            if 'git' in ref:
                require(tree.get(ref['path']) == ref['git'], 'Changed Git contents')
                # Check the pinned Git bytes independently even when the
                # restored file can share blocks with a checked source file.
                if source is not None and _clone_git_source(source/key, path, row):
                    observed = _blob(git, ref['git'])
                else:
                    with path.open('xb') as output:
                        observed = _blob(git, ref['git'], output)
                require(observed == digest, 'Changed Git contents')
            else:
                with path.open('xb') as output:
                    with _read(store/'objects'/(digest+'.zst'), private=True) as obj:
                        require(hashlib.file_digest(obj, 'sha256').hexdigest() == ref['zstd'],
                                'Changed compressed object')
                        obj.seek(0)
                        require(obj.read(4) == b'\x28\xb5\x2f\xfd', 'Not a Zstandard frame')
                        obj.seek(0)
                        with zstd.open(obj) as src:
                            left = row['size']
                            while chunk := src.read(min(left+1, BLOCK)):
                                left -= len(chunk)
                                require(left >= 0, 'Oversized recovered object')
                                output.write(chunk)
                            require(left == 0, 'Truncated object')
            _apply(path, row)
    for key in reversed(directories):
        _apply(root/key, data['dirs'][key])
    require(_scan(root) == dict(files=data['files'], dirs=data['dirs']),
            'Recovered file contents, paths or metadata differ')


def _source_root(data, source):
    path = _direct(source)
    st = path.stat()
    require(str(path) == data['source'] and [st.st_dev, st.st_ino] == data['identity'],
            'Different source root')
    return path


def _check_source(data, source):
    path = _source_root(data, source)
    paths = None if data['scope'] == 'tree' else {k: r['sha256'] for k, r in data['files'].items()}
    require(_scan(path, paths) == dict(files=data['files'], dirs=data['dirs']),
            'Source contents or metadata changed')


def _summary(store, data):
    git = sum('git' in r for r in data['objects'].values())
    return dict(name=data['name'], manifest=str(_manifest(store, data['name'])),
                sha256=hashlib.sha256(_encode(data)).hexdigest(), scope=data['scope'],
                files=len(data['files']), bytes=sum(r['size'] for r in data['files'].values()),
                git=git, objects=len(data['objects'])-git)


def _recover(store, data, source=None, dest=None):
    if source is not None:
        source = _source_root(data, source)
    if dest is not None:
        dest = _direct(dest)
        _private(dest.parent)
        require(not os.path.lexists(dest) and not dest.is_relative_to(ws.ROOT)
                and not dest.is_relative_to(store) and not dest.is_relative_to(data['source']),
                'Choose a fresh private destination outside the checkout, source and store')
    # Darwin inherits the containing directory's group. A /private/tmp source
    # can be wheel-owned even though the user cannot chgrp a file to wheel.
    # Prefer an assigned private directory with that group on the target volume.
    scoped = Path(tempfile.gettempdir()).resolve(strict=True)
    parent = dest.parent if dest else scoped
    volume = parent.stat()
    shared = Path('/private/tmp')
    shared_info = shared.stat()
    group = shared_info.st_gid
    if parent.is_relative_to(data['source']) or (volume.st_gid != group
            and any(r['gid'] == group for table in ('dirs', 'files') for r in data[table].values())):
        info = scoped.lstat()
        if (stat.S_ISDIR(info.st_mode) and info.st_uid == os.getuid() and not info.st_mode & 0o077
                and info.st_gid == group and (dest is None or info.st_dev == volume.st_dev)
                and not scoped.is_relative_to(data['source']) and not scoped.is_relative_to(store)):
            parent = scoped
        else:
            require(dest is None or shared_info.st_dev == volume.st_dev,
                    'No same-volume recovery directory for the archived group')
            parent = shared
    with tempfile.TemporaryDirectory(dir=parent, prefix='crossing-recover-') as tmp:
        root = Path(tmp).resolve()/'tree'
        try:
            _extract(store, data, root, source)
        except (zstd.ZstdError, EOFError, OverflowError) as exc:
            raise ValueError('Invalid compressed payload or metadata') from exc
        if source is not None:
            _check_source(data, source)
        if dest is not None:
            _publish(root, dest)
    return dict(_summary(store, data), verified=True)


def pack(store, name, source, *, revision=None, paths=None):
    """Caller holds source ownership throughout capture and the final retirement decision."""
    store, source = _direct(store), _direct(source)
    manifest = _manifest(store, name)
    require(source.is_dir() and not store.is_relative_to(source) and not source.is_relative_to(store),
            'Keep archive and input trees separate')
    with _store(store, write=True):
        commit, tree = _tree(revision) if revision is not None else (None, {})
        scope = 'selection' if paths is not None else 'tree'
        if os.path.lexists(manifest):
            data = _load(store, name)
            require(data['revision'] == commit and data['scope'] == scope and
                    (paths is None or paths == {k: r['sha256'] for k, r in data['files'].items()}),
                    'Archive name already used for different inputs')
            return _recover(store, data, source)
        st = source.stat()
        data = dict(version=1, name=name, source=str(source), identity=[st.st_dev, st.st_ino],
                    scope=scope, revision=commit, **_scan(source, paths))
        data['objects'] = _objects(store, source, data['files'], tree)
        _validate(data, name)
        result = _recover(store, data, source)
        with _write(manifest) as out:
            out.write(_encode(dict(archive=data, sha256=result['sha256'])))
        require(_load(store, name) == data, 'Manifest publication failed')
        return result


def verify(store, name, *, source=None):
    with _store(store) as root:
        return _recover(root, _load(root, name), source)


def restore(store, name, dest):
    with _store(store) as root:
        return _recover(root, _load(root, name), dest=dest)


def index(store, *, digest=None, path=None):
    """Validate index records only. Run verify to check current payload availability."""
    require(digest is None or is_digest(digest), 'Invalid SHA-256')
    results = []
    with _store(store) as root:
        for manifest in sorted((root/'manifests').iterdir()):
            if manifest.name.startswith('.writing-'):
                continue
            require(manifest.suffix == '.json', 'Unexpected manifest entry')
            data = _load(root, manifest.stem)
            summary = dict(_summary(root, data), source=data['source'], revision=data['revision'])
            if digest is not None or path is not None:
                matches = {k: dict(sha256=r['sha256'], **data['objects'][r['sha256']])
                           for k, r in data['files'].items() if (digest is None or r['sha256'] == digest)
                           and (path is None or path in k)}
                if not matches:
                    continue
                summary['matches'] = matches
            results.append(summary)
    return results


def main(argv):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(required=True)
    for action in (pack, restore, verify, index):
        command = sub.add_parser(action.__name__)
        command.set_defaults(action=action)
        command.add_argument('store', type=Path)
        if action != index:
            command.add_argument('name')
        if action == pack:
            command.add_argument('source', type=Path)
            command.add_argument('--revision')
            command.add_argument('--paths', type=Path)
        elif action == verify:
            command.add_argument('--source', type=Path)
        elif action == restore:
            command.add_argument('dest', type=Path)
        else:
            command.add_argument('--digest')
            command.add_argument('--path')
    args = vars(parser.parse_args(argv))
    action = args.pop('action')
    if args.get('paths') is not None:
        with _read(_direct(args['paths'])) as file:
            args['paths'] = json.load(file, object_pairs_hook=unique)
            require(isinstance(args['paths'], dict), 'Expected an explicit file selection')
    return action(**args)


def scheduled(argv, scheduler):
    # A calibration trial can hold a real light slot. Keep the separate
    # maintenance exclusion through the final source and manifest checks.
    with scheduler.slot('light', project=ws.ROOT):
        require(scheduler.owned('light', project=ws.ROOT) == 'light', 'No archival during measurement')
        with scheduler.maintenance():
            return main(argv)


if __name__ == '__main__':
    sys.path.insert(0, str(ws.ROOT/'benchmark'))
    import isolation
    try:
        print(json.dumps(scheduled(sys.argv[1:], isolation), sort_keys=True))
    except (OSError, ValueError, subprocess.SubprocessError, EOFError, zstd.ZstdError) as exc:
        sys.exit(f'Archive failed: {exc}')
