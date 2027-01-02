"""Stage an exact game revision with explicit, ordered changes outside the checkout.

create PATH [--rev HEAD] [--overlay PATCH.json]... [--take REPO/PATH]...
            [--retention held|disposable|warm] [--reserve-bytes SIZE] [--wait SECONDS]
            [--clone-from SEALED --clone-owner ID]
recover PARENT | budget PARENT
plan SEALED_BASE [--overlay PATCH.json]... [--take REPO/PATH]...
warm FRESH_DEST --owner ID --from IMPORTED_SOURCE --from-owner ID --receipt REVIEWED.json
verify PATH | reset PATH --owner ID
remove PATH --owner ID [--approve-inputs REVIEWED.json]
candidate FRESH_DEST --reviewed CHANGES.json --sources APPLIED --permit REPO/PATH... --out EMPTY
          [--check SELECTOR]... [--wait SECONDS] [--timeout SECONDS]

Candidate stages one reviewed change on the current HEAD and runs its targeted
checks. CHANGES.json is {"base": FULL_SHA, "changes": {PATH: {"before", "after"}}}
with SHA-256 values or null. APPLIED holds exactly the regular after files.
Without --check it runs affected checks for the changed paths. Evidence stays
in --out. The disposable copy is retired afterwards unless lifecycle holds it.

Disposable is the default for a single scheduled workload, including any
concurrently enrolled readers. Use held for a named later consumer and
release it explicitly after its last use. Warm copies are eligible for
budget eviction after successful use. Use an
absolute, private CROSSING_WORKSPACE_HOME outside all scratch trees to
override ~/Library/Developer/Crossing/Workspaces. Reviewed changes map exact
relative paths to current SHA-256 values or null for approved deletions.

An overlay maps repository paths to {before, after, file}. Hashes are SHA-256.
Use null for absent files. Sources are relative to the overlay directory. Use
--take for an explicit file from this checkout, including additions/deletions.
Plan reads an intact base without writing. Layers are numbered from 1. A take
can share an identical overlay result. To replace it, use another overlay with
that result as its before hash. Conflicting writes or stale bases fail the plan.
Warm imports are for diagnostics. Schedule from the original checkout with
an independent unsealed evidence directory as --project. Warm takes both
workspace pins exclusively. Supply a reviewed build receipt with the donor
seal SHA-256 (source), explicit changed import hashes (imports), and diagnostics
log SHA-256 (log). Run a fresh scheduled Editor build afterwards and compare
with a clean control. No compiled player, assemblies or session state is reused.
For a pointer-enabled donor, retain pointer.sha next to the receipt and the
diagnostic app in the donor. Rebuild the target plugin with Tools/pointer.sh.
"""
import argparse
import ctypes
import errno
from contextlib import contextmanager
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import signal
import stat
import subprocess
import sys
import tarfile
import tempfile
import uuid

if __package__:
    from .KitTransfer import source_rights
else:
    from KitTransfer import source_rights

ROOT = Path(__file__).resolve().parents[2]
SEAL = '.crossing-source.json'
# Keep longer-lived copies only when a caller declares a future consumer.
DEFAULT_RETENTION = 'disposable'
ROOTS = ('Crossing', 'benchmark', '.agents/skills')
ROOT_GUIDES = ('AGENTS.md', 'README.md')
CHECKOUT_FILES = (*ROOT_GUIDES, '.gitignore', '.github/workflows/crossing-checkout.yml')
SITUATIONS = 'Crossing/Tests/Fixtures/Situations/'
SITUATION_CATALOGUE = SITUATIONS + 'catalogue.json'
SITUATION_FILES = ('source.json', 'original.rcm', 'inputs.json', 'expected.json')
SITUATION_ID = re.compile(r'[a-z][a-z0-9]*(?:-[a-z0-9]+)*')
GENERATED = ('Crossing/Library', 'Crossing/Builds', 'Crossing/Logs', 'Crossing/Temp',
             'Crossing/obj', 'Crossing/UserSettings', 'Crossing/Recordings', 'Crossing/MemoryCaptures')
SESSION = ('Crossing/Temp', 'Crossing/Logs', 'Crossing/UserSettings', 'Crossing/Recordings')
PLUGIN = source_rights.GENERATED_PLUGIN
PLAYER_PLUGIN = 'Contents/PlugIns/' + Path(PLUGIN).name
BUILT_PLUGIN = 'Crossing/Builds/Diagnostics/The Crossing.app/' + PLAYER_PLUGIN
STAGED = 'AtlasInspection/staged.json'
WARM_MARKER = '.crossing-diagnostic-import'
PROJECT_VERSION = 'Crossing/ProjectSettings/ProjectVersion.txt'
STAGE_IMPORTS = 'Crossing/Tools/dependencies/stage-imports.json'
IMPORT_WRITES = {'Crossing/ProjectSettings/ProjectSettings.asset',
                 'Crossing/Assets/Settings/PC_RPAsset.asset',
                 'Crossing/Assets/Valley/Resources/Valley/wasteland_clouds_puresky_2k.hdr.meta'}
EDITOR_IMPORT_WRITES = {'Crossing/Assets/Settings/UniversalRenderPipelineGlobalSettings.asset',
                        'Crossing/Assets/Valley/Resources/Valley/wasteland_clouds_puresky_2k.hdr.meta'}
MAX_IMPORT_BLOB_BYTES = 64 * 1024
CLONE_UNAVAILABLE = (errno.EXDEV, errno.ENOTSUP, errno.ENOSYS, errno.EINVAL)
ARCHIVE_BLOCK = 1024 * 1024


def git(*args):
    return subprocess.check_output(['git', '-C', ROOT, *args])


def sha(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').hexdigest()


def is_digest(value):
    return isinstance(value, str) and len(value) == 64 and all(c in '0123456789abcdef' for c in value)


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


def review_watch_changes(root, saved, record):
    """Translate independent Watch and optional scale approval into exact input changes."""
    imports = record.get("imports")
    require(isinstance(imports, dict) and imports.keys() <= IMPORT_WRITES and all(map(is_digest, imports.values()))
            and record.get("source") == sha(input_path(saved, 'source.json')) == sha(input_path(root, SEAL))
            and record.get("staged") == sha(input_path(saved, 'staged.json')) == sha(input_path(root, STAGED)),
            'Check saved Watch and import evidence')
    changes = imports | {STAGED: record["staged"]}
    scale = 'AtlasInspection/scale-build.json'
    path = input_path(root, scale)
    if path.exists() or 'scaleBuild' in record:
        require(path.is_file() and is_digest(record.get('scaleBuild')) and sha(path) == record['scaleBuild'],
                'Expected reviewed scale preparation output')
        changes[scale] = record['scaleBuild']
    return changes


def generated_bytecode(key):
    # Only Python tools create these caches. A directory called __pycache__
    # inside a Unity project can still contribute real package inputs.
    return (key.startswith(('Crossing/Tools/', 'Crossing/Diagnostics/', 'benchmark/', '.agents/skills/'))
            and key.split('/').count('__pycache__') == 1
            and re.search(r'/__pycache__/[A-Za-z_][A-Za-z0-9_-]*\.cpython-\d{2,3}t?(?:\.opt-[12])?\.pyc\Z', key)
            is not None)


def excluded(key):
    return (key in GENERATED or key.startswith(tuple(x + '/' for x in GENERATED))
            or key == PLUGIN or generated_bytecode(key)
            or key.startswith(('Crossing/Server/', 'Crossing/Tests/', 'Crossing/Diagnostics/'))
            and len(key.split('/')) >= 3 and key.split('/')[2] in ('obj', 'bin'))


def controlled(key):
    relative(key)
    require(key != SITUATIONS.rstrip('/'), f'Expected a saved situation directory: {key}')
    if key.startswith(SITUATIONS):
        parts = key.removeprefix(SITUATIONS).split('/')
        require(key == SITUATION_CATALOGUE or
                (len(parts) == 2 and situation_id(parts[0]) and parts[1] in SITUATION_FILES),
                f'Unexpected saved situation input: {key}')
    elif key.lower().endswith('.rcm'):
        require(key == 'Crossing/Tests/Fixtures/PositionIssue/match.rcm' or
                re.fullmatch(r'Crossing/Tests/Fixtures/Scenarios/[^/]+/(?:original|contact)\.rcm', key),
                f'Unlisted recording input: {key}')
    require(key in CHECKOUT_FILES or (
                key.startswith(tuple(p + '/' for p in ROOTS)) and not excluded(key)
                and not key.startswith(PLUGIN + '/') and '__pycache__' not in key.casefold().split('/')
                and not any(x.startswith('.') and x not in ('.agents', '.gitignore') for x in key.split('/'))),
            f'Outside staged source roots: {key}')


def situation_id(value):
    return isinstance(value, str) and len(value) <= 64 and SITUATION_ID.fullmatch(value) is not None


def situation_catalogue(raw):
    """Read the one versioned catalogue used by checkout and scenario selection."""
    data = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(data, dict) and data.keys() == {'version', 'cases'}
            and type(data['version']) is int and data['version'] == 1
            and isinstance(data['cases'], dict), 'Malformed saved situation catalogue')
    for case, ids in data['cases'].items():
        require(re.fullmatch(r'[A-Za-z0-9][A-Za-z0-9_.-]{0,79}', case) and '.' in case
                and isinstance(ids, list) and ids and all(situation_id(key) for key in ids)
                and len(ids) == len(set(ids)), f'Invalid saved situation binding: {case}')
    return {case: tuple(ids) for case, ids in data['cases'].items()}


def verify_situation_members(keys, read_catalogue):
    inputs = {key for key in keys if key.startswith(SITUATIONS)}
    if not inputs:
        return
    require(SITUATION_CATALOGUE in inputs, 'Missing saved situation catalogue')
    cases = situation_catalogue(read_catalogue())
    expected = {SITUATION_CATALOGUE}
    expected.update(f'{SITUATIONS}{key}/{leaf}'
                    for ids in cases.values() for key in ids for leaf in SITUATION_FILES)
    require(inputs == expected, 'Incomplete or unlisted saved situation inputs: '
            f'missing {sorted(expected - inputs)[:3]}, extra {sorted(inputs - expected)[:3]}')


def _sealed_catalogue(root, expected):
    require(root is not None, 'Missing base directory for saved situation verification')
    contents = input_path(root, SITUATION_CATALOGUE).read_bytes()
    require(hashlib.sha256(contents).hexdigest() == expected, 'Changed saved situation catalogue')
    return contents


def _entry_state(info):
    return (info.st_dev, info.st_ino, info.st_mode, info.st_nlink, info.st_size,
            info.st_mtime_ns, info.st_ctime_ns)


@contextmanager
def source_entries(root, *, staged=None):
    """Traverse the whole tree once, with file and directory lifetime checks.

    A lease excludes cooperating writers, but cannot freeze an owner's files.
    Metadata may veto a scan that raced a change. It never authorizes skipping
    a read, even on a repeated check of a registered workspace.
    """
    entries, executables = {}, []

    def record(path):
        info = path.lstat()
        entries[path] = _entry_state(info)
        return info.st_mode

    def visit(directory):
        require(stat.S_ISDIR(record(directory)), f'Unexpected directory {directory}')
        for p in directory.iterdir():
            name = p.relative_to(root).as_posix()
            if name == SEAL:
                continue
            if name == STAGED and staged is not None:
                record(p)
                require(sha(input_path(root, name)) == staged, 'Changed staging receipt')
                continue
            require(not p.is_symlink(), f'Unexpected link {name}')
            if excluded(name):
                if name == PLUGIN:
                    # Generated outside the source seal, but imported by Unity.
                    path = input_path(root, name)
                    record(path)
                    yield name, path
                elif generated_bytecode(name):
                    record(input_path(root, name))
                continue
            if p.is_dir():
                yield from visit(p)
            else:
                controlled(name)
                path = input_path(root, name)
                if record(path) & 0o111:
                    executables.append(name)
                yield name, path

    complete = False
    def consume():
        nonlocal complete
        yield from visit(root)
        complete = True

    rows = consume()
    try:
        yield rows, executables
        require(complete, 'Incomplete source inspection')
    finally:
        rows.close()
    for path, before in entries.items():
        require(before == _entry_state(path.lstat()), f'Input changed during verification: {path}')


def _checked_files(root, *, staged=None, private_sources=None, managed_policy=None):
    with source_entries(root, staged=staged) as (entries, executables):
        if managed_policy is None:
            authority, result = source_rights.checked_inputs(entries)
        else:
            authority, result = source_rights.checked_inputs(entries, managed_policy=managed_policy)
        require(is_digest(authority) and (private_sources is None or authority == private_sources),
                'Missing or changed private source inventory')
        verify_situation_members(result, lambda: _sealed_catalogue(root, result[SITUATION_CATALOGUE]))
    return result, sorted(executables)


def files(root, *, staged=None):
    return _checked_files(root, staged=staged)[0]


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


def source_plan(paths, take, initial, *, base=None, report=None):
    """Resolve all changes and hashes before copying anything from the working tree."""
    result, observed, steps, pending = dict(initial), {}, [], []
    def observe(p, contents=None):
        if contents is None:
            h = sha(p) if p.exists() else None
        else:
            h = hashlib.sha256(contents).hexdigest()
        require(observed.setdefault(p, h) == h, f'Source moved {p}')
        return h

    for layer, overlay in enumerate(paths, 1):
        overlay = input_path(overlay.parent.resolve(), overlay.name)
        contents = overlay.read_bytes()
        observe(overlay, contents)
        rows = json.loads(contents, object_pairs_hook=unique)
        require(isinstance(rows, dict) and rows, 'Expected an overlay object')
        for key, row in rows.items():
            controlled(key)
            require(isinstance(row, dict) and set(row) == {'before', 'after', 'file'}, f'Invalid entry {key}')
            source = input_path(overlay.parent, row['file']) if row['file'] is not None else None
            before, after = row['before'], row['after']
            require(before is None or is_digest(before), f'Invalid base hash {key}')
            if after is None:
                require(before is not None and source is None, f'Missing removal target {key}')
            else:
                require(source and source.is_file() and observe(source) == after, f'Changed overlay source {key}')
            pending.append((layer, key, source, before, after))
    require(len(set(take)) == len(take), 'Repeated --take')
    for key in take:
        controlled(key)
        source = input_path(ROOT, key)
        h = observe(source)
        pending.append((len(paths)+1, key, source if h else None, initial.get(key), h))

    # Even a superseded overlay is copied into staging before the next
    # layer replaces it. Inspect every source before the first write.
    if pending:
        source_rights.check_exports((key, after, source) for _, key, source, _, after in pending)

    # Resolve in exactly the order create will apply. Never reorder or choose a
    # winner on collision. Validate even the sources of identical writes above.
    writers, history, rows = {}, {}, []
    for index, (layer, key, source, before, after) in enumerate(pending):
        actual = result.get(key)
        checkout = layer > len(paths)
        prior = writers.get(key)
        row = dict(layer=layer, path=key, kind='disjoint')
        rows.append(row)
        if prior:
            row.update(kind='dependent', requires=prior[0])
            if after == prior[2] and (checkout or before == prior[1]) and (prior[1] is not None or
                    bool(source.stat().st_mode & 0o111) == bool(prior[3].stat().st_mode & 0o111)):
                row['kind'] = 'shared'
                continue
            # A take carries no parent hash. Never infer consent to overwrite
            # a selected layer, even when a chain returned to the base bytes.
            if checkout:
                require(report is not None, f'Conflicting --take for {key} after overlay {prior[0]}. '
                        'Use an overlay with an explicit before hash.')
                row.update(kind='conflicting', expected=actual, actual=after)
                continue
        require(before is not None or after is not None, f'Missing removal target {key}')
        if before != actual:
            require(report is not None, f'Stale overlay base for {key}')
            row.update(kind='conflicting' if before in history.get(key, ()) else 'stale',
                       expected=before, actual=actual)
            for later, name, _, _, output in pending[index+1:]:
                if key == name and output == before:
                    row.update(kind='out_of_order', requires=later)
                    break
            continue
        if before != after or not prior:
            writers[key] = layer, before, after, source
            history.setdefault(key, set()).add(before)
        if after is None:
            del result[key]
        else:
            result[key] = after
        steps.append((key, source, before, after))
    if report is not None:
        ready = all(row['kind'] in ('disjoint', 'dependent', 'shared') for row in rows)
        changed = sorted(k for k in writers if result.get(k) != initial.get(k))
        report.update(ready=ready, overlays=[str(path) for path in paths], take=list(take), writes=rows,
                      changed=changed, invalidated_checks='all' if changed or not ready else 'none')
        if not ready:
            return [], {}, observed
    def planned_catalogue():
        if SITUATION_CATALOGUE not in writers:
            return _sealed_catalogue(base, result[SITUATION_CATALOGUE])
        source = writers[SITUATION_CATALOGUE][3]
        contents = source.read_bytes()
        require(observe(source, contents) == result[SITUATION_CATALOGUE], 'Changed saved situation catalogue')
        return contents

    validate_assets(result)
    verify_situation_members(result, planned_catalogue)
    return steps, result, observed


def unchanged(observed):
    for p, expected in observed.items():
        require(p.resolve() == p and not p.is_symlink() and
                (sha(p) if p.exists() else None) == expected, f'Input changed during capture: {p}')


def _checkout_candidates(folder, tree):
    if not tree or sys.platform != 'darwin' or ROOT.stat().st_dev != folder.stat().st_dev:
        return set()
    try:
        index = git('ls-files', '--stage', '-z', '--', *ROOTS, *CHECKOUT_FILES).decode().split('\0')
    except subprocess.CalledProcessError:
        return set()
    candidates = set()
    for row in filter(None, index):
        head, key = row.split('\t', 1)
        mode, oid, stage = head.split()
        if stage == '0' and tree.get(key) == (mode, oid):
            candidates.add(key)
    return candidates


def _checkout_clone(api, source, output, entry):
    # Open first so swapping a source path cannot change the file we clone.
    # A private clone is only a candidate until compared with the archive.
    try:
        if source.resolve(strict=True) != source:
            return False
        fd = os.open(source, os.O_RDONLY | os.O_NOFOLLOW_ANY | os.O_NONBLOCK)
    except OSError as error:
        if error.errno in (errno.ENOENT, errno.ENOTDIR, errno.ELOOP, errno.EACCES, errno.EPERM):
            return False
        raise
    try:
        info = os.fstat(fd)
        canonical = fcntl.fcntl(fd, fcntl.F_GETPATH, bytes(1024)).split(b'\0', 1)[0]
        if (canonical != os.fsencode(source) or not stat.S_ISREG(info.st_mode)
                or info.st_nlink != 1 or info.st_uid != os.getuid()
                or info.st_size != entry.size or info.st_flags or info.st_mode & 0o7000
                or bool(info.st_mode & stat.S_IXUSR) != bool(entry.mode & stat.S_IXUSR)
                or api.flistxattr(fd, None, 0, 0) != 0):
            return False
        parent = os.open(output.parent, os.O_RDONLY | os.O_DIRECTORY | os.O_NOFOLLOW_ANY)
        try:
            # CLONE_NOOWNERCOPY. The fd anchors the source and we omit CLONE_ACL.
            if api.fclonefileat(fd, parent, os.fsencode(output.name), 0x0002) != 0:
                error = ctypes.get_errno()
                if error in CLONE_UNAVAILABLE:
                    return False
                raise OSError(error, os.strerror(error))
        finally:
            os.close(parent)
        copied = output.lstat()
        require(stat.S_ISREG(copied.st_mode) and copied.st_nlink == 1 and
                not os.path.samestat(copied, info), 'Unexpected writable sharing')
        try:
            stable = (_entry_state(info) == _entry_state(os.fstat(fd)) == _entry_state(source.lstat()))
        except (FileNotFoundError, NotADirectoryError):
            stable = False
        with output.open('rb') as cloned:
            if stable and api.flistxattr(cloned.fileno(), None, 0, 0) == 0:
                # A Git checkout can be read-only. The private temporary
                # copy needs write permission if the archive differs.
                if not copied.st_mode & stat.S_IWUSR:
                    output.chmod(stat.S_IMODE(copied.st_mode) | stat.S_IWUSR)
                return True
        output.unlink()
        return False
    finally:
        os.close(fd)


def _archive_contents(archive, entry, output, cloned):
    with archive.extractfile(entry) as payload, output.open('r+b' if cloned else 'xb') as target:
        if cloned:
            offset = 0
            while chunk := payload.read(ARCHIVE_BLOCK):
                if target.read(len(chunk)) != chunk:
                    # The prefix is already equal byte for byte. Replace the
                    # rest from the authoritative stream without staging it.
                    target.seek(offset)
                    target.truncate()
                    target.write(chunk)
                    break
                offset += len(chunk)
            else:
                require(offset == entry.size and not target.read(1), 'Incomplete Git archive member')
                return
        shutil.copyfileobj(payload, target, ARCHIVE_BLOCK)
        require(target.tell() == entry.size, 'Incomplete Git archive member')


def _stream_archive(stream, folder, tree, candidates, api):
    directories = {p.as_posix() for key in tree for p in Path(key).parents}
    clock = {}
    # Observe the creation mask without reading or changing the process umask.
    probe = folder/'.archive-mode'
    fd = os.open(probe, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o777)
    try:
        allowed = stat.S_IMODE(os.fstat(fd).st_mode)
    finally:
        os.close(fd)
        probe.unlink()
    with tarfile.open(fileobj=stream, mode='r|', bufsize=ARCHIVE_BLOCK) as archive:
        seen = set()
        for entry in archive:
            key = relative(entry.name)
            require(key not in seen and not entry.sparse and entry.mode & ~0o777 == 0,
                    f'Unsupported Git archive member: {key}')
            seen.add(key)
            output = folder/key
            stamp = int(entry.mtime * 1_000_000_000)
            if entry.isdir():
                require(key in directories, f'Unexpected Git archive directory: {key}')
                output.mkdir(mode=entry.mode)
                clock[output] = stamp
                continue
            require(entry.isreg() and key in tree, f'Unexpected Git archive member: {key}')
            cloned = key in candidates and _checkout_clone(api, ROOT/key, output, entry)
            _archive_contents(archive, entry, output, cloned)
            output.chmod(entry.mode & allowed)
            os.utime(output, ns=(stamp, stamp))
        # Tar writers pad to a record boundary. Drain the remainder so the
        # producer can finish even when those trailing bytes fill the pipe.
        while stream.read(ARCHIVE_BLOCK):
            pass
    for path, stamp in reversed(clock.items()):
        os.utime(path, ns=(stamp, stamp))


def export(folder, revision):
    listing = git('ls-tree', '-r', '-z', revision, '--', *ROOTS, *CHECKOUT_FILES).decode().split('\0')
    exports = list(ROOTS)
    tree = {}
    for row in filter(None, listing):
        head, key = row.split('\t', 1)
        controlled(key)
        if key in CHECKOUT_FILES:
            exports.append(key)
        mode, kind, oid = head.split()
        require(mode in ('100644', '100755') and kind == 'blob', f'Unsupported git entry {key}')
        tree[key] = (mode, oid)
    verify_situation_members(tree, lambda: git('cat-file', 'blob', tree[SITUATION_CATALOGUE][1]))
    candidates = _checkout_candidates(folder, tree)
    api = ctypes.CDLL(None, use_errno=True) if candidates else None
    with subprocess.Popen(['git', '-C', ROOT, 'archive', revision, '--', *exports],
                          stdout=subprocess.PIPE) as proc:
        try:
            if api is not None and hasattr(api, 'fclonefileat'):
                _stream_archive(proc.stdout, folder, tree, candidates, api)
            else:
                subprocess.run(['tar', '-xf', '-', '-C', folder], stdin=proc.stdout, check=True)
            require(proc.wait() == 0, 'Unable to export revision')
        except BaseException:
            # If launched, subprocess.run already reaped tar. Don't wait for
            # an archive producer blocked on a full pipe during interruption.
            if proc.poll() is None:
                proc.kill()
            proc.wait()
            raise
    initial = files(folder)
    require(initial.keys() == tree.keys() and PROJECT_VERSION in initial,
            'Incomplete Git archive')
    source_rights.require_products(initial)
    return initial


def copy_isolated(source, output):
    """Use Apple's clonefile on compatible filesystems, never writable links."""
    if sys.platform == 'darwin' and source.stat().st_dev == output.parent.stat().st_dev:
        api = ctypes.CDLL(None, use_errno=True)
        # sys/clonefile.h CLONE_NOFOLLOW_ANY and CLONE_NOOWNERCOPY
        if api.clonefile(os.fsencode(source), os.fsencode(output), 0x0008 | 0x0002) == 0:
            require(output.stat().st_ino != source.stat().st_ino and output.stat().st_nlink == 1,
                    'Unexpected writable sharing')
            return True
        error = ctypes.get_errno()
        if error not in CLONE_UNAVAILABLE:
            raise OSError(error, os.strerror(error))
    shutil.copy2(source, output, follow_symlinks=False)
    return False


def clone_source(stage, commit, donor, owner):
    """Reuse only a verified, unmodified revision. Never clone generated state."""
    import workspace_lifecycle as life
    require(owner and donor.resolve(strict=True) == donor, 'Expected a direct sealed clone source')
    with lease(donor, owner, read_only=True) as seal:
        require(seal['revision'] == commit and not seal['changes'], 'Incompatible clone source')
        life.check_seal(donor, seal)
        require(source_rights.require_products(seal['files']) == seal['privateSources'], 'Incomplete clone products')
        verify(donor, seal)
        before = shutil.disk_usage(stage).free
        count = total = 0
        for key in seal['files']:
            target = stage/key
            target.parent.mkdir(parents=True, exist_ok=True)
            count += int(copy_isolated(input_path(donor, key), target))
            total += target.stat().st_size
        verify(stage, seal)
        verify(donor, seal)
        return seal['files'], dict(cloned=count, copied=len(seal['files'])-count, logical_bytes=total,
                                   free_before=before, free_after=shutil.disk_usage(stage).free)


def create(dest, revision, overlays=(), take=(), *, retention=DEFAULT_RETENTION, estimate=None,
           clone_from=None, clone_owner=None, wait=0):
    import workspace_lifecycle as life
    require(bool(clone_from) == bool(clone_owner), 'Supply both clone source and owner')
    require(dest.is_absolute() and dest.resolve() == dest, 'Use a direct workspace path')
    require(not dest.exists() and not dest.is_symlink(), 'Destination already exists')
    require(ROOT != dest and ROOT not in dest.parents and dest.parent.is_dir(),
            'Use a private parent outside the checkout')
    commit = git('rev-parse', '--verify', '--end-of-options', revision + '^{commit}').decode().strip()
    stage = Path(tempfile.mkdtemp(dir=dest.parent, prefix='.sealing-'))
    owned = stage.lstat()
    owner = uuid.uuid4().hex
    try:
        with life.creation(dest, stage, owner, commit, retention, estimate, wait=wait) as item:
            result = _capture(stage, dest, commit, overlays, take, item, clone_from, clone_owner)
            result['storage_wait_s'] = item.get('storage_wait_s', 0)
            return result
    finally:
        if stage.is_dir() and os.path.samestat(owned, stage.lstat()):
            shutil.rmtree(stage)


def _capture(stage, dest, commit, overlays, take, item, clone_from, clone_owner):
    import workspace_lifecycle as life
    checkout = ROOT.stat()
    private_sources = source_rights.inventory_id()
    copy = None
    if clone_from is None:
        initial = export(stage, commit)
    else:
        initial, copy = clone_source(stage, commit, clone_from, clone_owner)
    steps, expected, observed = source_plan(overlays, take, initial, base=stage)
    require(source_rights.require_products(expected, prepared=True) == private_sources, "Changed project approval")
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
    # Record physical ownership once, including public sources whose review
    # can change independently of the frozen workspace.
    registry = expected.get(source_rights.PRODUCT_KEY)
    managed_policy = {} if registry else None
    actual, executables = _checked_files(stage, private_sources=private_sources, managed_policy=managed_policy)
    require(actual == expected, 'Incomplete capture')
    if 'Crossing/Directory.Build.targets' in expected:
        # Run the projection contract of the staged revision. Importing
        # this checkout's verifier would mix schemas across controls.
        command = ("from pathlib import Path; from runpy import run_path; "
                   "run_path('Tools/projections.py')['check'](Path.cwd(), cache=False)")
        result = subprocess.run([sys.executable, '-I', '-B', '-c', command],
                                cwd=stage/'Crossing', capture_output=True, text=True, timeout=90)
        require(result.returncode == 0, 'Staged projection validation failed: ' + result.stderr.strip())
        actual, modes = _checked_files(stage, private_sources=private_sources)
        require(actual == expected and modes == executables, 'Source changed during projection validation')
    unchanged(observed)
    # Baseline for a precise reset. Mutable caches are never copied back.
    require(ROOT.resolve(strict=True) == ROOT and os.path.samestat(checkout, ROOT.stat()),
            'Changed source checkout')
    seal = dict(version=1, revision=commit, owner=item['owner'], path=str(dest),
                sourceCheckout=dict(path=str(ROOT), device=checkout.st_dev, inode=checkout.st_ino),
                lifecycle=dict(id=item['id'], home=str(life.home())),
                device=stage.stat().st_dev, inode=stage.stat().st_ino,
                changes=[[k, b, a] for k, _, b, a in steps], files=expected,
                executables=executables)
    require(private_sources == source_rights.inventory_id(), 'Private sources changed during capture')
    seal['privateSources'] = private_sources
    if managed_policy is not None:
        require(managed_policy.get('manifest') == registry, 'Missing managed source authority')
        seal['managedAuthority'] = managed_policy
    with (stage/SEAL).open('x') as f:
        os.fchmod(f.fileno(), 0o600)
        json.dump(seal, f, sort_keys=True)
        f.flush()
        os.fsync(f.fileno())
    life.publish(stage, dest, item, seal, [dict(path=str(p.resolve()), sha256=observed[p.resolve()])
                                          for p in overlays] + [dict(take=k, sha256=expected.get(k)) for k in take])
    result = dict(path=str(dest), owner=item['owner'], revision=commit, inputs=len(expected),
                  changes=len(steps), lifecycle=seal['lifecycle'], retention=item['retention'])
    if copy is not None:
        result['copy'] = copy
    return result


@contextmanager
def lease(dest, owner, *, read_only=False):
    """Share source verification only. Editors, transfer and cleanup retain exclusive access."""
    path = input_path(dest, SEAL)
    with path.open() as stream:
        mode = fcntl.LOCK_SH if read_only else fcntl.LOCK_EX
        fcntl.flock(stream, mode | fcntl.LOCK_NB)
        info = dest.stat()
        before = _entry_state(os.fstat(stream.fileno()))
        require(before == _entry_state(path.lstat()), 'Replaced workspace seal')
        seal = json.load(stream, object_pairs_hook=unique)
        require(info.st_uid == os.getuid() and info.st_mode & 0o077 == 0
                and (owner is None or (dest != ROOT and ROOT not in dest.parents and dest not in ROOT.parents))
                and (seal['path'], seal['device'], seal['inode'], seal['version']) ==
                (str(dest), info.st_dev, info.st_ino, 1), 'Unowned workspace')
        if owner is not None:
            require(owner and owner == seal['owner'], 'Wrong workspace owner')
        yield seal
        if read_only:
            require(before == _entry_state(os.fstat(stream.fileno())) == _entry_state(path.lstat()),
                    'Changed workspace seal during read')


def verify_managed_inputs(root, seal, observed):
    """Admit freshly read managed dependencies under the caller's read-only lease.

    The owning reader measures this invocation's inputs before and after the
    consuming operation. This binds those bytes and modes to the registered
    source seal without reopening unrelated assets or repeating the hashes.
    """
    import workspace_lifecycle as life
    life.check_seal(root, seal)
    require(isinstance(observed, dict) and observed, "Missing managed inputs")
    executables = set(seal['executables'])
    physical = {}
    for key, digest in observed.items():
        controlled(key)
        require(is_digest(digest) and seal['files'].get(key) == digest,
                f'Changed or undeclared managed input: {key}')
        path = input_path(root, key)
        require(path.is_file() and bool(path.stat().st_mode & 0o111) == (key in executables),
                f'Missing managed input or changed executable metadata: {key}')
        if (key.startswith(source_rights.ASSETS) and not key.endswith('.cs')
                or key.startswith('Crossing/Tools/KitTransfer/Blender/') and key.endswith(('.blend', '.json'))):
            physical[key] = path
    if not physical:
        return hashlib.sha256(b'no managed physical inputs').hexdigest()
    manifest = seal['files'].get(source_rights.PRODUCT_KEY)
    # The seal authenticates capture. Live admission also checks the
    # selected origins against current authority before and after dispatch.
    require(is_digest(manifest) and manifest == sha(input_path(root, source_rights.PRODUCT_KEY)),
            'Changed managed asset approval')
    policy = seal.get('managedAuthority')
    require(isinstance(policy, dict) and policy.get('manifest') == manifest, 'Missing managed source authority')
    policy = policy | {'files': seal['files']}
    public_inventory = hashlib.sha256(bytes.fromhex(manifest)).hexdigest()
    if seal['privateSources'] == public_inventory:
        # The caller already measured these files under the lease. Only a
        # private entitlement needs additional inspection of the actual bytes.
        source_rights.checked_managed_lineage(physical, policy)
        return public_inventory
    authority, verified = source_rights.checked_managed_inputs(physical.items(), policy)
    require(is_digest(authority) and verified == {key: observed[key] for key in physical},
            'Changed managed asset rights or bytes')
    return authority


def _committed_import_blob(registered, path, *, current=False):
    revision = registered['revision']
    require(re.fullmatch(r'[0-9a-f]{40}|[0-9a-f]{64}', revision), 'Invalid committed import revision')
    origin = Path(registered['sourceCheckout']['path'])
    repo = origin/'.git'
    info = repo.lstat()
    require(stat.S_ISDIR(info.st_mode) and repo.resolve(strict=True) == repo
            and info.st_uid == os.getuid() and not info.st_mode & 0o022,
            'Unsafe import source origin')
    args = ['/usr/bin/git', '--git-dir=' + str(repo), '--no-optional-locks',
            '--no-lazy-fetch', '--no-replace-objects']
    env = {'PATH': os.defpath, 'GIT_CONFIG_NOSYSTEM': '1',
           'GIT_CONFIG_GLOBAL': os.devnull, 'GIT_ALLOW_PROTOCOL': ''}
    try:
        if current:
            revision = subprocess.check_output([*args, 'rev-parse', '--verify', 'HEAD'], cwd=origin,
                                               stderr=subprocess.DEVNULL, env=env, timeout=10).decode().strip()
            require(re.fullmatch(r'[0-9a-f]{40}|[0-9a-f]{64}', revision), 'Invalid current import revision')
        key = revision + ':' + path
        size = int(subprocess.check_output([*args, 'cat-file', '-s', key], cwd=origin,
                                           stderr=subprocess.DEVNULL, env=env, timeout=10))
        require(0 < size <= MAX_IMPORT_BLOB_BYTES, 'Invalid committed import input size')
        data = subprocess.check_output([*args, 'cat-file', 'blob', key], cwd=origin,
                                       stderr=subprocess.DEVNULL, env=env, timeout=10)
    except subprocess.SubprocessError as error:
        raise ValueError('Missing committed import input: ' + path) from error
    require(len(data) == size, 'Changed committed import input')
    return data


def _committed_stage_imports(root, seal, actual, *, current=False):
    # An explicit overlay can stage arbitrary reviewed development changes.
    # Only the commit behind this registered copy owns its Stage import rule.
    expected = seal['files'].get(STAGE_IMPORTS)
    require(is_digest(expected) and expected == actual.get(STAGE_IMPORTS),
            'Unreviewed Stage import writes: missing or changed policy')
    registered = source_rights.registered_source(root)
    require(registered['revision'] == seal['revision'] and expected == registered['files'].get(STAGE_IMPORTS),
            'Unreviewed Stage import writes: policy registration mismatch')
    data = _committed_import_blob(registered, STAGE_IMPORTS, current=current)
    require(current or hashlib.sha256(data).hexdigest() == expected,
            'Stage import policy must match the registered source commit')
    return json.loads(data, object_pairs_hook=unique)


def _require_import_case(imports, version, pairs, *, engine=None, partial=False):
    require(isinstance(imports, dict) and imports.keys() in
            ({'schema', 'cases'}, {'schema', 'cases', 'editorTests'})
            and type(imports['schema']) is int and imports['schema'] == 1
            and isinstance(imports['cases'], dict) and imports['cases'], 'Invalid Stage import policy')
    candidates = imports.get('editorTests', {}) if engine is not None else imports['cases']
    fields = {'projectVersion', 'changes'} | ({'engine'} if engine is not None else set())
    writes = EDITOR_IMPORT_WRITES if engine is not None else IMPORT_WRITES
    require(isinstance(candidates, dict), 'Invalid Editor import policy')
    approved = set()
    for name, case in candidates.items():
        require(re.fullmatch(r'[a-z0-9][a-z0-9.-]*', name) and isinstance(case, dict)
                and case.keys() == fields and is_digest(case['projectVersion'])
                and (engine is None or isinstance(case['engine'], str) and
                     re.fullmatch(r'[0-9]+\.[0-9]+\.[0-9]+f[0-9]+ \([a-f0-9]+\)', case['engine']))
                and isinstance(case['changes'], dict) and case['changes']
                and case['changes'].keys() <= writes
                and all(isinstance(pair, list) and len(pair) == 2 and all(map(is_digest, pair))
                        and pair[0] != pair[1] for pair in case['changes'].values()),
                'Invalid Stage import case')
        signature = case.get('engine'), case['projectVersion'], tuple(
            sorted((key, *pair) for key, pair in case['changes'].items()))
        require(signature not in approved, 'Duplicate Stage import case')
        approved.add(signature)
    signature = engine, version, tuple(sorted((key, *pair) for key, pair in pairs.items()))
    # A warm authoring pass can leave some reviewed files untouched. Every
    # change must still belong to one case on the same engine and project.
    if partial:
        require(engine is not None and partial is True and pairs and any(
            signature[:2] == candidate[:2] and set(signature[2]).issubset(candidate[2])
            for candidate in approved), 'Unreviewed Editor import writes')
        return
    require(signature in approved, 'Unreviewed Editor import writes' if engine is not None
            else 'Unreviewed Stage import writes')


def _require_stage_import(imports, version, pairs):
    _require_import_case(imports, version, pairs)


def require_editor_import(root, seal, actual, changes, engine, *, partial=False):
    version = seal['files'].get(PROJECT_VERSION)
    require(isinstance(engine, str) and engine and is_digest(version)
            and actual.get(PROJECT_VERSION) == version, 'Changed Editor project version or engine')
    require(source_rights.inventory_id() == seal['privateSources'], 'Changed Editor asset approval')
    pairs = {key: [seal['files'][key], value] for key, value in changes.items()}
    for current in (False, True):
        imports = _committed_stage_imports(root, seal, actual, current=current)
        _require_import_case(imports, version, pairs, engine=engine, partial=partial)


def restore_editor_import(root, seal, engine):
    """Restore approved import writes while the verified Editor still owns the source lease."""
    expected = seal['files']
    changes = {}
    for key in sorted(EDITOR_IMPORT_WRITES):
        if key not in expected:
            continue
        path = input_path(root, key)
        info = path.lstat()
        with path.open('rb') as source:
            imported = source.read(MAX_IMPORT_BLOB_BYTES + 1)
            opened = os.fstat(source.fileno())
        require(_entry_state(info) == _entry_state(opened) == _entry_state(path.lstat())
                and info.st_uid == os.getuid()
                and bool(info.st_mode & 0o111) == (key in seal['executables']),
                'Changed Editor import input during readback: ' + key)
        require(len(imported) <= MAX_IMPORT_BLOB_BYTES, 'Oversized Editor import input: ' + key)
        digest = hashlib.sha256(imported).hexdigest()
        if digest != expected[key]:
            changes[key] = (path, info, digest, imported)
    if not changes:
        return {}

    actual = {key: sha(input_path(root, key)) for key in (PROJECT_VERSION, STAGE_IMPORTS)}
    observed = {key: digest for key, (_, _, digest, _) in changes.items()}
    registered = source_rights.registered_source(root)
    require(registered == seal, 'Changed Editor import source registration')
    repo = Path(registered['sourceCheckout']['path']) / '.git'
    require(not any(os.path.lexists(repo / key) for key in ('objects/info/alternates', 'commondir')),
            'Expected a self-contained Editor import object store')
    require_editor_import(root, seal, actual, observed, engine)
    idle(root)
    outputs, rollback, replacement_info = {}, {}, {}

    def stage(destination, key, directory, mode, body):
        with tempfile.NamedTemporaryFile(dir=directory, prefix='.crossing-editor-', delete=False) as staged:
            destination[key] = Path(staged.name)
            staged.write(body)
            staged.flush()
            os.fchmod(staged.fileno(), stat.S_IMODE(mode))
            os.fsync(staged.fileno())

    try:
        for key, (path, info, _, imported) in changes.items():
            body = _committed_import_blob(registered, key)
            require(hashlib.sha256(body).hexdigest() == expected[key],
                    'Editor import preimage does not match the seal: ' + key)
            stage(outputs, key, path.parent, info.st_mode, body)
            stage(rollback, key, path.parent, info.st_mode, imported)
            replacement_info[key] = outputs[key].lstat()
        for key, (path, info, _, _) in changes.items():
            require(input_path(root, key) == path and _entry_state(path.lstat()) == _entry_state(info),
                    'Changed Editor import input before restoration: ' + key)
        try:
            for key, (path, _, _, _) in changes.items():
                os.replace(outputs[key], path)
                require(sha(input_path(root, key)) == expected[key], 'Editor import restoration failed: ' + key)
        except BaseException:
            try:
                for key in reversed(changes):
                    if outputs[key].exists():
                        continue
                    path = input_path(root, key)
                    require(os.path.samestat(path.lstat(), replacement_info[key])
                            and sha(path) == expected[key], 'Editor import replacement changed: ' + key)
                    os.replace(rollback[key], path)
                    require(sha(path) == observed[key], 'Editor import rollback failed: ' + key)
            except (OSError, ValueError) as error:
                raise ValueError('Interrupted Editor import restoration. Use a fresh sealed checkout.') from error
            raise
    finally:
        for path in (*outputs.values(), *rollback.values()):
            path.unlink(missing_ok=True)
    return observed


def _verified(dest, seal, *, staged=None, imported=False):
    require(is_digest(seal.get('privateSources')), 'Missing or changed private source inventory')
    actual, modes = _checked_files(dest, staged=staged, private_sources=seal['privateSources'])
    expected = seal['files']
    changes = {}
    if imported:
        changes = {key: actual[key] for key in IMPORT_WRITES & expected.keys() & actual.keys()
                   if actual[key] != expected[key]}
        if changes:
            pairs = {key: [expected[key], value] for key, value in changes.items()}
            imports = _committed_stage_imports(dest, seal, actual)
            _require_stage_import(imports, expected.get(PROJECT_VERSION), pairs)
            expected = expected | changes
    changed = sorted(k for k in actual.keys() | expected.keys()
                     if k not in actual or k not in expected or actual[k] != expected[k])
    require(not changed, f'Staged input changed: {changed[:3]}')
    require(modes == seal['executables'], 'Executable metadata changed')
    return changes


def verify(dest, seal, *, staged=None):
    _verified(dest, seal, staged=staged)
    return dict(revision=seal['revision'], inputs=len(seal['files']), verified=True)


def verify_stage_import(root, seal, source):
    """Accept only the reviewed Unity import writes for signing and packaged helper tests."""
    require(sha(input_path(root, SEAL)) == source, "Changed Stage seal")
    return _verified(root, seal, imported=True)


@contextmanager
def package_inputs(root):
    """Check the same registered source before signing and comparing its copies."""
    import workspace_lifecycle as life
    with lease(root, None, read_only=True) as seal:
        life.check_seal(root, seal)
        source = sha(input_path(root, SEAL))
        verify_stage_import(root, seal, source)
        rights = source_rights.require_products(seal["files"])
        require(not os.path.lexists(root/STAGED) and rights == seal["privateSources"],
                "Expected approved product inputs")
        yield rights
        verify_stage_import(root, seal, source)
        life.check_seal(root, seal)


@contextmanager
def mutation(dest, owner):
    """For standalone writers, exclude both source users and scheduled readers."""
    import workspace_lifecycle as life
    require(owner, 'Missing workspace owner')
    with lease(dest, owner) as seal, life.exclusive_mutation(dest, seal):
        yield seal


def reset(dest, owner):
    """Only reset fixture state on an intact sealed project. Keep warm imports."""
    with mutation(dest, owner) as seal:
        result = verify(dest, seal)
        require(not os.path.lexists(dest/'Crossing/Temp/UnityLockfile'), 'Editor still owns workspace')
        folders = [dest/key for key in SESSION if os.path.lexists(dest/key)]
        for path in folders:
            require(path.resolve() == path and path.is_dir(), f'Unexpected cache path {path}')
        for path in folders:
            shutil.rmtree(path)
        return result


def idle(*roots, stale_markers=False):
    """Do not wait out a live writer or assume that a missing lock means idle."""
    for root in roots:
        for lock in ('Crossing/Temp/UnityLockfile', 'Crossing/Library/Pipeline/.unity-pipeline-port'):
            require(stale_markers or not os.path.lexists(root/lock), f'Active or stale Editor lock in {root}')
    rows = subprocess.check_output(['/bin/ps', '-axo', 'pid=,comm='], text=True, timeout=10).splitlines()
    processes = {int(pid):Path(name).name for pid, name in (row.split(None, 1) for row in rows)}
    require(os.getpid() in processes, 'Process inspection unavailable')
    engines = {'Unity', 'UnityPackageManager', 'UnityShaderCompiler', 'bee_backend',
               'The Crossing', 'Meridian', 'CrossingServer'}
    pids = [str(pid) for pid, name in processes.items() if name in engines]
    if pids:
        args = subprocess.check_output(['/bin/ps', '-ww', '-p', ','.join(pids), '-o', 'args='],
                                       text=True, timeout=10).casefold()
        for root in roots:
            path = str(root/'Crossing').casefold()
            require(path not in args and path.removeprefix('/private') not in args,
                    f'Active engine in {root}')


def cache_inventory(library, names):
    """Only regular, privately owned import artifacts. Never follow links."""
    manifest = {}
    directories = set()
    latest = 0
    def visit(path):
        nonlocal latest
        info = path.lstat()
        require(info.st_uid == os.getuid() and not path.is_symlink(), f'Unowned or linked cache {path}')
        key = path.relative_to(library).as_posix()
        if key in ('DataStore/uds.db-lock', 'DataStore/uds.lock'):
            require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, 'Unexpected DataStore lock')
            with path.open('rb') as lock:
                fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
            return
        latest = max(latest, info.st_ctime_ns)
        if stat.S_ISDIR(info.st_mode):
            directories.add(key)
            if key in ('DataStore/Temp', 'ShaderCache/temp'):
                require(not any(path.iterdir()), f'Unfinished cache writes in {key}')
            for child in path.iterdir():
                visit(child)
        else:
            require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1, f'Unsafe cache file {path}')
            manifest[key] = (info.st_dev, info.st_ino, info.st_ctime_ns, info.st_size)
    require(library.resolve() == library and library.is_dir() and library.stat().st_uid == os.getuid(),
            'Unowned Library')
    if any(name.startswith('ShaderCache/') for name in names):
        # A partial tree skips its ancestors. Check ownership, links and
        # freshness there too, and never transfer across an unfinished write.
        for parent in (library/'ShaderCache', library/'ShaderCache/shader'):
            info = parent.lstat()
            require(stat.S_ISDIR(info.st_mode) and info.st_uid == os.getuid(), f'Invalid shader cache {parent}')
            latest = max(latest, info.st_ctime_ns)
        temp = library/'ShaderCache/temp'
        if os.path.lexists(temp):
            require(stat.S_ISDIR(temp.lstat().st_mode), f'Invalid shader cache {temp}')
            visit(temp)
    for name in names:
        visit(library/name)
    # Unity can retire segment zero during a successful import. Verify the
    # entire numbered set in the store root. Directory change times above
    # also catch removal or replacement after the reviewed build receipt.
    segments = [key for key in manifest if key.startswith('DataStore/UDSData_')]
    require(all(k in manifest and manifest[k][-1] for k in ('ArtifactDB', 'SourceAssetDB', 'DataStore/uds.db'))
            and segments and all(re.fullmatch(r'DataStore/UDSData_(?:0|[1-9][0-9]*)\.bin', k) and manifest[k][-1]
                                 for k in segments), 'Incomplete import cache')
    return manifest, directories, latest


def pointer_state(donor, receipt, player):
    """Bind the excluded input, the emitted bundle and the prebuild digest. Never copy them."""
    require(isinstance(player, dict), 'Expected a diagnostic player manifest')
    paths = (input_path(receipt.parent, 'pointer.sha'), input_path(donor, PLUGIN),
             input_path(donor, BUILT_PLUGIN))
    if PLAYER_PLUGIN not in player:
        require(not any(os.path.lexists(p) for p in paths), 'Unsealed pointer plugin')
        return None
    digest = player[PLAYER_PLUGIN]
    require(is_digest(digest), 'Invalid pointer plugin digest')
    expected = hashlib.sha256(f'{digest}  {PLUGIN}\n'.encode()).hexdigest()
    cutoff = receipt.stat().st_mtime_ns
    state = []
    for path, value in zip(paths, (expected, digest, digest)):
        require(path.is_file(), f'Missing pointer input {path}')
        info = path.stat()
        require(info.st_uid == os.getuid() and info.st_ctime_ns <= cutoff and sha(path) == value,
                f'Stale or changed pointer input {path}')
        state.append((info.st_dev, info.st_ino, info.st_ctime_ns))
    return state


def editor_fixture(key, source):
    """Return the fixed parts of a standalone NUnit fixture, or None.
    Only test bodies, private static void helpers and literal float constants
    may differ. Test attributes alone can be conditional, so check the whole file.
    """
    name = Path(key).stem
    if not re.fullmatch(r'Crossing/Assets/Editor/[a-zA-Z_]\w*Tests\.cs', key, re.ASCII):
        return None
    # Preserve offsets into the original file. Allow Unicode in single-line
    # captions, but no C# escapes, extra line separators or ambiguous literals.
    if any(t in source for t in ('\0', '\\', '@', '"""', '/*', '\r', '\x85', '\u2028', '\u2029', '\ufffd')):
        return None
    def mask(match):
        return ' ' * len(match[0])
    literal = r'"[^"\n]*"'
    interpolation = r'\$"(?:[^"{}\n]|\{(?:[^"{}\n]|"[^"{}\n]*")+\})*"'
    text = re.sub(rf'//[^\n]*|{interpolation}|{literal}',
                  lambda m: mask(m) if m[0].startswith('/') else '""' + mask(m)[2:], source)
    if not text.isascii() or '$' in text:
        return None
    space = re.compile(r'\s*')
    tests = {}
    def test(match):
        start = space.match(match.string, match.end()).end()
        tests[start] = source[slice(*match.span())].strip()
        return mask(match)
    guarded = re.fullmatch(r'#if UNITY_INCLUDE_TESTS\n(.*)\n#endif\s*', text, re.DOTALL)
    if guarded:
        source = source[slice(*guarded.span(1))]
        text = re.sub(r'(?m)^\s*\[Test\](?=\s+public )', test, guarded[1])
    else:
        # NUnit's Explicit can occupy the next line of the same guard.
        # Keep both attribute forms and the exact caption in the fixed parts.
        text = re.sub(
            r'(?m)^#if UNITY_INCLUDE_TESTS\s+\[NUnit\.Framework\.Test'
            r'(?:(?:, |\]\n[ \t]*\[)NUnit\.Framework\.Explicit\("" *\))?\]'
            r'\s+#endif[ \t]*$(?=\s+public )', test, text)
    if not tests or re.search(r'[#"\']', text.removeprefix('#nullable enable').replace('""', '')):
        return None
    ident = r'[a-zA-Z_]\w*'
    simple = rf'{ident}(?:\.{ident})*'
    alias = rf'using (?!(?:IDisposable|IReadOnlyCollection|NUnit|System|Crossing|UnityEngine)\b){ident} *= *Crossing\.{simple};'
    body = re.fullmatch(
        rf'#nullable enable\s+(?:(?:using (?:Object = )?(?:System|UnityEngine|NUnit\.Framework)(?:\.\w+)*;'
        rf'|using UnityEditor;|using Unity\.Collections;|{alias})\s+)*'
        r'namespace Crossing\.Editor\s*\{\s*public (?:static|sealed) class ' + name +
        r'\s*\{(.*)\}\s*\}\s*', text, re.DOTALL)
    if not body:
        return None
    fixed = [bool(guarded), source[:body.start(1)]]
    # Limit Editor and Unity collection fixtures to body edits, including
    # helpers. Keep every declaration and literal constant fixed.
    header = text[:body.start(1)]
    pin_members = 'using UnityEditor;' in header or 'using Unity.Collections;' in header
    # Only array types, indexing and numeric dictionary initializers remain.
    # Attributes on locals, members and nested types must never be hidden.
    members = body[1]
    if re.search(r'(?<![\w!\])>])\[(?!\]|\d+\]\s*=)|\[[^[\]]+\]\s*static\b', members):
        return None
    # Only balanced bodies can generate '#'. Keep each complete original
    # span available when deciding whether declarations are identical.
    while '{' in members:
        members, count = re.subn(r'\{[^{}]*\}', lambda m: mask(m)[1:] + '#', members)
        if not count:
            return None
    # Bound the signature grammar to the fixture helpers we use. A named
    # tuple can include one nested tuple array.
    result = simple
    for _ in range(2):
        field = rf'{result}(?:\[\])?\s+{ident}'
        result = rf'(?:{simple}|\({field}(?:,\s*{field})+\))'
    arrays = r'(?:\[\]){0,2}' if pin_members else r'(?:\[\])?'
    integer = r'-?\d+' if pin_members else r'\d+'
    arg = rf'{result}(?:<{result}(?:,\s*{result})*>)?{arrays}\??'
    param = rf'(?:(?:params|ref|in|out) )?{arg}\s+{ident}(?:\s*=\s*(?:{simple}|{integer}|""))?'
    signature = (rf'(?:private|internal|public) (?:static )?{result}(?:\[\])?\s+{ident}(?:<T>)?'
                 rf'\(\s*(?:{param}(?:,\s*{param})*)?\s*\)(?: where T\s*:\s*{ident})?')
    method = re.compile(signature + r'\s*#')
    # A private numeric constant cannot install or run a hook. Never
    # generalize this to fields, named expressions or initializers.
    number = r'\d+(?:\.\d+)?f?(?:/[1-9]\d*)?'
    definition = rf'{ident}\s*=\s*{number}'
    constant = re.compile(rf'private const float {definition}(?:,\s*{definition})*;')
    # Only allow unchanged read-only references, expression helpers and
    # private collection / disposal stubs. No custom bases or import hooks.
    string_item = rf'{ident}\s*=\s*""\s*'
    stable = re.compile(
        rf'private (?:const|static readonly) {ident} {ident}\s*=\s*{ident}\.{ident};'
        rf'|private const int {ident}\s*=\s*\d+;'
        rf'|private const string {string_item}(?:,\s*{string_item})*;'
        rf'|{signature}\s*=>[\w\s.,()\[\]<>#]+;'
        rf'|private sealed class {ident} : (?:IDisposable|IReadOnlyCollection<int>)\s*#')
    start = space.match(members).end()
    while start < len(members):
        match = method.match(members, start) or stable.match(members, start) or constant.match(members, start)
        if not match:
            return None
        offset = body.start(1)+start
        block = source[offset:body.start(1)+match.end()]
        # Masking leaves the same two quotes for interpolation. Only plain
        # literals are eligible, and their original text must match exactly.
        if block.startswith('private const string ') and '$' in block:
            return None
        if block.startswith('private sealed class') and re.search(
                r'\b(?:static|class|struct|interface)\b', block.partition('{')[2]):
            return None
        marked = tests.pop(offset, None)
        if marked:
            if not re.match(r'public (?:static )?void ', block):
                return None
            fixed.append(marked)
        helper = match.re is method and block.startswith('private static void ')
        if match.re is method and (marked or pin_members and helper):
            fixed.append(block[:len(match[0][:-1].rstrip())])
        elif not helper and (match.re is not constant or pin_members):
            fixed.append(block)
        start = space.match(members, match.end()).end()
    return tuple(fixed) if not tests else None


def import_input(key):
    return key.lower().startswith(('crossing/packages/', 'crossing/projectsettings/')) or key in IMPORT_WRITES


def shader_compatible(changed, donor, dest):
    for key in changed:
        asset = key.lower().removesuffix('.meta')
        if asset.endswith(('.shader', '.hlsl', '.hlsli', '.cginc', '.compute', '.shadergraph',
                           '.shadersubgraph', '.metal', '.asmdef', '.asmref', '.rsp')):
            return False
        if import_input(key):
            return False
        if not asset.startswith('crossing/assets/'):
            continue
        if asset.startswith('crossing/assets/settings/') or asset == 'crossing/assets/settings':
            return False
        if '/editor/' in asset or asset.endswith('/editor'):
            if not key.endswith('Tests.cs'):
                return False
            declarations = []
            for root in (donor, dest):
                source = input_path(root, key)
                if not source.exists():
                    return False
                declarations.append(editor_fixture(key, source.read_text(errors='replace')))
            if declarations[0] is None or declarations[0] != declarations[1]:
                return False
        elif key.lower().endswith('.cs'):
            # Editor hooks can be conditionally compiled even outside Editor/.
            # An added or removed hook invalidates both whole and partial copies.
            for root in (donor, dest):
                source = input_path(root, key)
                if not source.is_file() or re.search(
                        r'UnityEditor|ScriptedImporter|AssetPostprocessor|IPreprocess|\bInitializeOnLoad|\\[uU]|\ufffd',
                        source.read_text(errors='replace')):
                    return False
    return True


# Recheck the observed GUID-prefix layout before admitting another Editor.
SHADER_LAYOUT_EDITOR = '6000.7.1f1 (d6f3d73be958)'


def shader_headers(donor, headers, proof):
    """A plausible package include is insufficient, even under #if. Bind the
    resolved import to the pinned Editor's installed header through publication.
    """
    if not headers:
        return True
    import workspace_lifecycle as life
    observed = {}
    try:
        packages = life._builtin_packages(donor)
        if packages is None:
            return False
        lock = json.loads(input_path(donor, 'Crossing/Packages/packages-lock.json').read_bytes(),
                          object_pairs_hook=unique)['dependencies']
        resolution = input_path(donor, 'Crossing/Library/PackageManager/projectResolution.json')
        outputs = json.loads(resolution.read_bytes(), object_pairs_hook=unique)['outputs']
        for header in sorted(headers):
            if header == 'UnityIndirect.cginc':
                path = input_path(packages.parents[1], 'CGIncludes/'+header)
                digest = sha(path)
            else:
                package, _, name = header.removeprefix('Packages/').partition('/')
                entry = outputs[package+'@'+lock[package]['version']]
                key = (Path(entry['resolvedPath'])/name).relative_to(donor).as_posix()
                match = life._UPM.fullmatch(key)
                if (entry['source'] != 'builtin' or entry['name'] != package or
                        not match or match.groups() != (package, name)):
                    return False
                path = input_path(donor, key)
                digest = sha(path)
                if not life._stock_package(packages, match, digest):
                    return False
                observed[packages/package/name] = digest
            if not path.stat().st_size:
                return False
            observed[path] = digest
    except life.ERRORS:
        return False
    if proof is not None:
        proof.update(observed)
    return True


def shader_caches(changed, donor, dest, files, editor, *, proof=None):
    """Full cache for the normal path. Local program and header edits can
    carry only independent sibling bins, never global state or any reader
    of a changed header. This layout is empirical for this diagnostic Editor.
    Unity still chooses each variant key. Require clean build comparison.
    """
    if shader_compatible(changed, donor, dest):
        return ['ShaderCache', 'ShaderCache.db']
    edits = {k for k in changed if k.endswith(('.shader', '.hlsl'))}
    other = [k for k in changed if k not in edits]
    folders = {Path(k).parent for k in edits}
    if (editor != SHADER_LAYOUT_EDITOR or len(folders) != 1 or
            not all(k.startswith('Crossing/Assets/') and k in files and input_path(dest, k).is_file()
                    for k in edits) or
            not all(k.endswith('.cs') or k.startswith('Crossing/Tools/') and k.endswith(('.py', '.md'))
                    for k in other) or
            not shader_compatible(other, donor, dest)):
        return []
    folder, = folders
    if {'editor', 'settings'} & set(folder.as_posix().lower().split('/')):
        return []
    # Admit only a closed folder of literal local HLSL includes and pinned
    # engine/URP headers. Conditional and transitive includes count too.
    def source(root, key):
        return input_path(root, key).read_text(errors='replace')
    program = re.compile(r'(?ms)^ *HLSLPROGRAM *$.*?^ *ENDHLSL *$')
    directives = re.compile(r'(?m)^[ \t]*#.*$')
    def layout(text):
        return program.sub(lambda m: '\n'.join(directives.findall(m[0])) + '\0', text)
    keys = [key for key in files if key.endswith(('.hlsl', '.shader')) and Path(key).parent == folder]
    bins, guids, readers, headers = {}, set(), {}, set()
    stems = [Path(k).stem.lower() for k in files if k.lower().endswith('.shader')]
    for key in keys:
        stem = Path(key).stem
        sources = [source(donor, key)]
        if key in edits:
            sources.append(source(dest, key))
            old, new = sources
            if old == new or directives.findall(old) != directives.findall(new):
                return []
            if key.endswith('.shader') and (not program.search(old) or layout(old) != layout(new)):
                return []
        for text in sources:
            code = re.sub(r'//[^\n]*', '', text)
            if (re.search(r'[^\t\n -~]', code) or '\\' in text or '/*' in text or '\0' in text or
                    re.search(r'(?i)\b(?:UsePass|Dependency|CustomEditor\w*|CGPROGRAM|CGINCLUDE)\b|\bFallback\s*(?:"|off\b)', code)):
                return []
            for directive in re.findall(r'#[ \t]*(?:include\w*|import).*', code, re.I):
                header = re.fullmatch(r'#include(?:_with_pragmas)? "([^"]+)"', directive.strip())
                if not header:
                    return []
                if re.fullmatch(r'Packages/com\.unity\.render-pipelines\.(?:universal|core)/'
                                r'ShaderLibrary/\w+\.hlsl|UnityIndirect\.cginc', header[1]):
                    headers.add(header[1])
                    continue
                target = str(folder/header[1])
                if not re.fullmatch(r'\w+\.hlsl', header[1]) or target not in keys:
                    return []
                readers.setdefault(target, set()).add(key)
        if key.endswith('.shader'):
            meta = key+'.meta'
            if (meta not in files or stems.count(stem.lower()) != 1 or not re.fullmatch(r'[A-Za-z][A-Za-z0-9_]*', stem) or
                    re.findall(r'(?i)\bShader\s*"([^"]*)"', code) != ['Crossing/'+stem]):
                return []
            guid = re.fullmatch(r'fileFormatVersion: 2\nguid: ([a-f0-9]{32})\nShaderImporter:\n'
                                r'  externalObjects: \{\}\n  defaultTextures: \[\]\n  nonModifiableTextures: \[\]\n'
                                r'  ignoreFastBuildMode: 0\n(?:  userData: *\n  assetBundleName: *\n  assetBundleVariant: *\n)?',
                                source(donor, meta))
            if not guid or guid[1] in guids:
                return []
            guids.add(guid[1])
            bins[key] = 'ShaderCache/shader/'+stem+guid[1][:4]
    if not shader_headers(donor, headers, proof):
        return []
    # Follow every conditional branch, including guarded include cycles.
    invalid = set(edits)
    pending = list(edits)
    while pending:
        for reader in readers.get(pending.pop(), ()):
            if reader not in invalid:
                invalid.add(reader)
                pending.append(reader)
    return sorted(path for key, path in bins.items()
                  if key not in invalid and os.path.lexists(donor/'Crossing/Library'/path))


def require_stage_library(project):
    """Warm imports are diagnostic even before attaching Watch and after reset."""
    try:
        (project/'Library'/WARM_MARKER).lstat()
    except FileNotFoundError:
        return
    raise ValueError('Diagnostic import reuse. Build Stage in a separate clean workspace.')


def warm(dest, owner, donor, donor_owner, receipt):
    """Populate a new project atomically without changing either source seal."""
    import toolchain
    from unity_log import check_shutdown
    require(dest != donor and dest not in donor.parents and donor not in dest.parents
            and donor.resolve() == donor, 'Use separate, direct workspaces')
    receipt = input_path(receipt.parent.resolve(), receipt.name)
    with mutation(donor, donor_owner) as old, mutation(dest, owner) as new:
        idle(donor, dest)
        proof = {p:sha(p) for p in (receipt, donor/SEAL, dest/SEAL)}
        record = json.loads(receipt.read_bytes(), object_pairs_hook=unique)
        imports = record['imports']
        require(record['source'] == proof[donor/SEAL] and isinstance(imports, dict)
                and imports.keys() <= IMPORT_WRITES
                and all(is_digest(v) and k in old['files'] and old['files'][k] != v for k, v in imports.items()),
                'Unapproved import changes or wrong source receipt')
        imported = dict(old, files=old['files'] | imports)
        staged = record.get('staged')
        if staged is not None:
            marker = input_path(donor, STAGED)
            require(is_digest(staged) and sha(marker) == staged, 'Unverified staging receipt')
            proof[marker] = staged
            entries = json.loads(marker.read_bytes(), object_pairs_hook=unique)
            require(isinstance(entries, dict) and entries and all(
                relative(k).startswith('Assets/') and is_digest(v) and old['files'].get('Crossing/'+k) == v
                for k, v in entries.items()), 'Unsealed staging entries')
            import workspace_lifecycle
            workspace_lifecycle.check_watch_attachment(donor, old, staged)
        player = record.get('player', {})
        pointer = pointer_state(donor, receipt, player)
        def fresh():
            require(not any(os.path.lexists(dest/key) for key in (*GENERATED, PLUGIN)),
                    'Expected fresh target without generated inputs')
        def validate():
            verify(donor, imported, staged=staged)
            verify(dest, new)
            fresh()
        validate()
        changed = sorted(k for k in old['files'].keys() | new['files'].keys()
                         if old['files'].get(k) != new['files'].get(k))
        require(not any(map(import_input, changed)), 'Package or project settings changed')
        versions = toolchain.resolve('editor', dest/'Crossing')['versions']
        editor = versions['editor'] + ' (' + versions['revision'] + ')'
        log = input_path(donor, 'Crossing/Logs/diagnostics.log')
        proof[log] = record['log']
        text = log.read_text(errors='replace')
        require(sha(log) == record['log'] and f'-projectPath\n{donor}/Crossing\n' in text
                and f'Initialize engine version: {editor}\n' in text
                and '-executeMethod\nCrossing.Editor.Package.BuildDiagnostics\n' in text
                and '-force-metal\n' in text
                and 'Exiting batchmode successfully now!' in text, 'Unverified diagnostics log')
        check_shutdown(text)
        library = donor/'Crossing/Library'
        resolution = input_path(library, 'PackageManager/projectResolution.json')
        proof[resolution] = sha(resolution)
        lock = json.loads((dest/'Crossing/Packages/packages-lock.json').read_bytes())
        toolchain.check_import(library, versions['editor'], lock['dependencies'])
        names = ['ArtifactDB', 'SourceAssetDB', 'DataStore']
        if os.path.lexists(library/'ShaderCache'):
            names.extend(shader_caches(changed, donor, dest, old['files'], editor, proof=proof))
        prior, directories, latest = cache_inventory(library, names)
        # Selected directories can be empty. Count verified variant files,
        # leaving actual reuse to the next Editor's compilation log.
        partial = any(name.startswith('ShaderCache/') for name in names)
        shader_bins = {key: 0 for key in sorted(directories) if re.fullmatch(r'ShaderCache/shader/[^/]+', key)}
        for key, entry in prior.items():
            if not key.startswith('ShaderCache/'):
                continue
            match = re.fullmatch(r'(ShaderCache/shader/[^/]+)/[a-f0-9]{2}/[a-f0-9]{32}\.bin', key)
            if match and entry[-1]:
                shader_bins[match[1]] += 1
            else:
                require(not partial, 'Unexpected partial shader cache')
        # A retained build predates the cache digest. Refuse files touched after
        # its reviewed receipt, then compare the copy byte for byte. Only a clean
        # control can qualify the resulting player.
        require(latest <= receipt.stat().st_mtime_ns, 'Cache modified after build receipt')
        size = sum(entry[-1] for entry in prior.values())
        toolchain.scratch(dest, size)
        with tempfile.TemporaryDirectory(dir=dest.parent, prefix='.warming-') as tmp:
            stage = Path(tmp)/'Library'
            for key in sorted(directories):
                (stage/key).mkdir(parents=True, exist_ok=True)
            digests = {}
            cloned = 0
            free_before = shutil.disk_usage(stage).free
            for key in prior:
                source, output = library/key, stage/key
                output.parent.mkdir(parents=True, exist_ok=True)
                digests[key] = sha(source)
                cloned += int(copy_isolated(source, output))
            copied, folders, _ = cache_inventory(stage, names)
            require(folders == directories and copied.keys() == digests.keys()
                    and all(sha(stage/k) == h for k, h in digests.items()),
                    'Incomplete or changed import copy')
            validate()
            require(cache_inventory(library, names) == (prior, directories, latest),
                    'Import cache changed during transfer')
            idle(donor, dest)
            require(pointer_state(donor, receipt, player) == pointer, 'Pointer inputs replaced during transfer')
            unchanged(proof)
            fresh()
            # Publish the restriction atomically with the imported Library.
            with (stage/WARM_MARKER).open('x') as marker:
                marker.write(proof[dest/SEAL]+'\n')
            stage.rename(dest/'Crossing/Library')
        digest = hashlib.sha256(json.dumps(digests, sort_keys=True).encode()).hexdigest()
        return dict(pilot=True, source=proof[donor/SEAL], target=proof[dest/SEAL], receipt=proof[receipt],
                    editor=editor, changed=changed, caches=names, shader_bins=shader_bins, files=len(prior), bytes=size,
                    sha256=digest, cloned=cloned, free_before=free_before, free_after=shutil.disk_usage(dest).free,
                    pointer_rebuild_required=pointer is not None, clean_comparison_required=True)


def _candidate_request(reviewed, permitted):
    raw = input_path(reviewed.parent.resolve(), reviewed.name).read_bytes()
    data = json.loads(raw, object_pairs_hook=unique)
    require(isinstance(data, dict) and set(data) == {'base', 'changes'} and isinstance(data['base'], str)
            and re.fullmatch(r'[0-9a-f]{40}|[0-9a-f]{64}', data['base'])
            and isinstance(data['changes'], dict) and data['changes'], 'Invalid reviewed change manifest')
    changes = {}
    for key, row in data['changes'].items():
        controlled(key)
        require(key in permitted, f'Change outside permitted paths: {key}')
        require(isinstance(row, dict) and set(row) == {'before', 'after'} and row['before'] != row['after']
                and all(v is None or is_digest(v) for v in row.values()), f'Invalid reviewed change {key}')
        changes[key] = row['before'], row['after']
    return data['base'], changes, hashlib.sha256(raw).hexdigest()


def _candidate_base(base, changes):
    """Bind every before hash to the exact current commit before anything is written."""
    current = git('rev-parse', '--verify', '--end-of-options', 'HEAD^{commit}').decode().strip()
    require(current == base, f'Stale base {base}. Current HEAD is {current}')
    tree = {}
    listing = git('--literal-pathspecs', 'ls-tree', '-z', base, '--', *changes).decode().split('\0')
    for row in filter(None, listing):
        head, key = row.split('\t', 1)
        mode, kind, oid = head.split()
        require(key in changes and kind == 'blob' and mode in ('100644', '100755'), f'Non-ordinary base entry {key}')
        tree[key] = mode, oid
    for key, (before, _) in changes.items():
        actual = hashlib.sha256(git('cat-file', 'blob', tree[key][1])).hexdigest() if key in tree else None
        require(actual == before, f'Stale reviewed base for {key}')
    return tree


def _candidate_sources(sources, changes, tree):
    """Accept exactly the reviewed after files. Links, special files and extras refuse."""
    sources = sources.resolve(strict=True)
    require(sources.is_dir() and sources != ROOT and ROOT not in sources.parents and sources not in ROOT.parents,
            'Use an applied source directory outside the checkout')
    found = set()
    for folder, directories, names in os.walk(sources):
        for name in directories + names:
            path = Path(folder)/name
            mode = path.lstat().st_mode
            key = path.relative_to(sources).as_posix()
            require(stat.S_ISDIR(mode) or stat.S_ISREG(mode), f'Non-ordinary candidate source {key}')
            if stat.S_ISREG(mode):
                found.add(key)
    expected = {key for key, (_, after) in changes.items() if after is not None}
    require(found == expected, 'Unexpected candidate sources: '
            f'missing {sorted(expected - found)[:3]}, extra {sorted(found - expected)[:3]}')
    payload = {}
    for key in sorted(expected):
        path = input_path(sources, key)
        data = path.read_bytes()
        require(hashlib.sha256(data).hexdigest() == changes[key][1], f'Changed candidate source {key}')
        executable = bool(path.stat().st_mode & stat.S_IXUSR)
        require(key not in tree or executable == (tree[key][0] == '100755'), f'Unreviewed mode change {key}')
        payload[key] = data, executable
    return payload


def _candidate_overlay(folder, changes, payload):
    rows = {}
    for index, key in enumerate(sorted(changes)):
        before, after = changes[key]
        name = None
        if after is not None:
            name = str(index)
            data, executable = payload[key]
            fd = os.open(folder/name, os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW,
                         0o700 if executable else 0o600)
            with os.fdopen(fd, 'wb') as stream:
                stream.write(data)
        rows[key] = dict(before=before, after=after, file=name)
    overlay = folder/'overlay.json'
    overlay.write_text(json.dumps(rows, sort_keys=True))
    return overlay


def candidate(dest, reviewed, sources, permitted, out, *, selectors=(), wait=0, timeout=3600):
    """Create one disposable sealed candidate from reviewed hashes, run its targeted checks, then retire it."""
    import workspace_lifecycle as life
    out = out.resolve(strict=True)
    require(dest.is_absolute() and not os.path.lexists(dest) and out.is_dir() and not any(out.iterdir())
            and ROOT not in out.parents and out not in ROOT.parents and out != ROOT
            and out not in dest.parents and dest not in out.parents, 'Use a new candidate and an empty private --out')
    require(0 < timeout <= 86400 and len(set(selectors)) == len(selectors)
            and all(isinstance(s, str) and s and not s.startswith('-') for s in selectors), 'Invalid check request')
    base, changes, manifest = _candidate_request(reviewed, set(permitted))
    tree = _candidate_base(base, changes)
    payload = _candidate_sources(sources, changes, tree)
    with tempfile.TemporaryDirectory(dir=out, prefix='.overlay-') as folder:
        created = create(dest, base, [_candidate_overlay(Path(folder), changes, payload)],
                         retention='disposable', wait=wait)
    with lease(dest, None, read_only=True) as seal:
        life.check_seal(dest, seal)
        verify(dest, seal)
        require(seal['revision'] == base and {k: (b, a) for k, b, a in seal['changes']} == changes,
                'Candidate differs from the reviewed changes')
    # Only the targeted profile. Affected selection keeps held and native work held.
    command = [str(dest/'Crossing/Tools/check.sh'), 'targeted', *selectors]
    for key in () if selectors else sorted(changes):
        command += ['--changed', key]
    # The runner owns its per-command wall limit, queue wait and child retirement.
    command += ['--out', str(out/'checks'), '--timeout', str(timeout), '--wait', str(wait)]
    with (out/'launcher.log').open('xb') as stream:
        exit_status = subprocess.run(command, cwd=dest/'Crossing', stdin=subprocess.DEVNULL, stdout=stream,
                                     stderr=subprocess.STDOUT).returncode
    summary, error = _candidate_summary(out/'checks/summary.json')
    status = exit_status
    if exit_status == 0 and error:
        status = 1
    elif exit_status == 0 and not _summary_passed(summary):
        status, error = 1, 'Check summary does not record a complete pass'
    # Lifecycle refuses held, unused, changed or busy copies. Report and keep them.
    try:
        retirement = life.retire(dest, created['owner'], _automatic=True)
    except life.ERRORS as exc:
        retirement = dict(retained=str(dest), owner=created['owner'], reason=str(exc))
    return dict(base=base, changed=sorted(changes), reviewed=manifest, workspace=str(dest),
                command=command[1:], status=status, exit=exit_status, error=error, summary=summary,
                evidence=str(out), retirement=retirement)


def _candidate_summary(report):
    """Read the runner's own summary. The evidence folder is new, so it belongs to this run."""
    if not report.is_file() or report.is_symlink():
        return None, 'Missing check summary'
    try:
        summary = json.loads(report.read_bytes(), object_pairs_hook=unique)
    except ValueError:
        return None, 'Malformed check summary'
    return (summary, None) if isinstance(summary, dict) else (None, 'Malformed check summary')


def _summary_passed(summary):
    counts = [summary.get(k) for k in ('requested', 'passed', 'failed')]
    return (summary.get('complete') is True and summary.get('blocker') is None
            and summary.get('missing') == [] and summary.get('causes') == {}
            and all(type(n) is int for n in counts) and counts[0] > 0
            and counts[1] == counts[0] and counts[2] == 0)


def main(argv=None):
    import workspace_lifecycle as life
    sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'benchmark'))
    import submissions
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest='action', required=True)
    commands.add_parser('check-stage-library', help='Refuse diagnostic import reuse for Stage')
    for action in ('create', 'plan', 'warm', 'verify', 'reset', 'remove', 'recover', 'budget'):
        c = commands.add_parser(action)
        c.add_argument('path', type=Path)
        if action == 'create':
            submissions.add_wait(c)
            c.add_argument('--rev', default='HEAD')
            c.add_argument('--retention', choices=life.RETENTION, default=DEFAULT_RETENTION,
                           help='One workload by default. Use held for a named later consumer or warm for reusable imports.')
            c.add_argument('--reserve-bytes', type=int)
            c.add_argument('--clone-from', type=Path)
            c.add_argument('--clone-owner')
        if action in ('create', 'plan'):
            c.add_argument('--overlay', type=Path, action='append', default=[])
            c.add_argument('--take', action='append', default=[])
        elif action not in ('verify', 'recover', 'budget'):
            c.add_argument('--owner', required=True)
        if action == 'remove':
            c.add_argument('--approve-inputs', type=Path)
        if action == 'warm':
            c.add_argument('--from', dest='donor', type=Path, required=True)
            c.add_argument('--from-owner', required=True)
            c.add_argument('--receipt', type=Path, required=True)
    c = commands.add_parser('candidate')
    c.add_argument('path', type=Path)
    submissions.add_wait(c)
    c.add_argument('--reviewed', type=Path, required=True)
    c.add_argument('--sources', type=Path, required=True)
    c.add_argument('--permit', action='append', required=True)
    c.add_argument('--out', type=Path, required=True)
    c.add_argument('--check', action='append', default=[])
    c.add_argument('--timeout', type=float, default=3600)
    args = parser.parse_args(argv)
    if args.action == 'check-stage-library':
        require_stage_library(ROOT/'Crossing')
        return {'stage_library': True}
    dest = args.path.parent.resolve(strict=True) / args.path.name
    require(dest.name not in ('', '.', '..') and not dest.is_symlink(), 'Invalid workspace')
    if args.action == 'create':
        return create(dest, args.rev, args.overlay, args.take, retention=args.retention,
                      estimate=args.reserve_bytes, clone_from=args.clone_from, clone_owner=args.clone_owner,
                      wait=args.wait)
    if args.action == 'candidate':
        return candidate(dest, args.reviewed, args.sources, args.permit, args.out, selectors=args.check,
                         wait=args.wait, timeout=args.timeout)
    if args.action == 'remove':
        approved = (json.loads(input_path(args.approve_inputs.parent.resolve(), args.approve_inputs.name)
                               .read_bytes(), object_pairs_hook=unique) if args.approve_inputs else None)
        return life.retire(dest, args.owner, approved=approved)
    if args.action == 'recover':
        return life.recover(dest)
    if args.action == 'budget':
        return life.budget(dest)
    if args.action == 'warm':
        return warm(dest, args.owner, args.donor.absolute(), args.from_owner, args.receipt)
    if args.action == 'reset':
        return reset(dest, args.owner)
    with lease(dest, None, read_only=True) as seal:
        life.check_seal(dest, seal)
        if args.action == 'plan':
            result = verify(dest, seal)
            result['base_verified'] = result.pop('verified')
            result['base'] = sha(dest/SEAL)
            _, _, observed = source_plan(args.overlay, args.take, seal['files'], base=dest, report=result)
            unchanged(observed)
            return result
        if args.action == 'verify':
            return verify(dest, seal)
        raise ValueError('Unknown workspace action')


def command(argv=None):
    outcome = main(argv)
    print(json.dumps(outcome))
    return 1 if outcome.get('ready') is False or outcome.get('status', 0) != 0 else 0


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
        sys.exit(command())
    except (OSError, ValueError, KeyError, subprocess.SubprocessError, tarfile.TarError) as error:
        sys.exit(f'Workspace: {error}')
