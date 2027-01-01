"""Native half of the private KitTransfer adapter. Use transfer.py for the guarded entry point."""
from contextlib import contextmanager
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
from typing import NamedTuple

import lod
import workspace
from toolchain import resolve, CLI_ENV, EDITOR_OFFLINE
from workspace import PLUGIN, SEAL, input_path, require, sha, source_entries, source_rights, unique

KITS = 'Crossing/Assets/Valley/Resources/Valley/Kits/'
FAMILIES = {'Heavy': ('HeavyCU', 'HeavyFS'), 'Cutwater': ('Cutwater', 'CutwaterGlass')}
AUTHORS = {'Tower': 'RidgeTowersAuthor.cs'}
NATIVE = {'Tower': ('WatchTowerCU_Base','WatchTowerCU_Turret','WatchTowerFS_Base','WatchTowerFS_Turret'),
          'PublicLift': ('PublicLift','PublicLiftGlass')}
TOOLS = 'Crossing/Tools/KitTransfer/'
FBX = 'Crossing/Assets/Editor/Cutwater.fbx'


class BlenderMaster(NamedTuple):
    """One complete, reviewed prefab (or one walker), in native Unity order."""
    name: str
    levels: tuple
    changed: tuple

    def __str__(self):
        return 'Blender-'+self.name


def parts(family):
    if isinstance(family,BlenderMaster):
        return tuple(dict.fromkeys(key.rsplit('_LOD',1)[0] for key in family.levels))
    return (FAMILIES | NATIVE)[family]


def keys(family, root=lod.ROOT):
    """Use the selected workspace's kit policy, including each part of a compound prefab."""
    catalogue = lod.read(root)
    names = [key for part in parts(family) for key in catalogue.keys(part)]
    if isinstance(family,BlenderMaster):
        require(names and sorted(names)==sorted(family.levels), 'Incomplete or extra declared Blender tiers')
        return family.levels
    return names


def native_master(family, exchange):
    return family in NATIVE and (family not in AUTHORS or not (exchange/AUTHORS[family]).is_file())


def writer(family):
    if isinstance(family,BlenderMaster):
        return 'RidgeBlenderMaster'
    return 'Ridge'+('Native' if family in NATIVE else family)+'Transfer'


def scripts(family):
    yield f'Editor/{writer(family)}.cs', 'Editor'
    if family in NATIVE:
        for author in AUTHORS.values():
            yield author, 'Valley'
    if family == 'Cutwater':
        for part in ('Kit', 'Marine'):
            yield f'Editor/Ridge{part}Transfer.cs', 'Editor'
        for part in ('Body', 'Combat', 'Industrial', 'Court', 'Dock', 'Vessel'):
            yield f'Ridge{part}Geometry.cs', 'Valley'


def script_inputs(origin,family):
    selected = list(scripts(family))
    layout = 'Editor/RidgeVertexLayout.cs'
    if (origin/TOOLS/layout).is_file():
        selected.append((layout, 'Editor'))
    return {f'Crossing/Assets/{assembly}/{Path(source).name}':origin/TOOLS/source
            for source,assembly in selected}


def guard(before, after, outputs, metadata=(), *, review_imports=None):
    changed = {}
    imports = {}
    for name in sorted(before.keys() | after.keys()):
        pair = before.get(name), after.get(name)
        if pair[0] == pair[1]:
            continue
        if not ((name in outputs and all(pair)) or
                (name in metadata and pair[0] is None and pair[1])):
            require(review_imports is not None and name in workspace.EDITOR_IMPORT_WRITES and all(pair),
                    f'Unexpected editor write {name} {pair}')
            imports[name] = pair
        changed[name] = pair
    if imports:
        review_imports(imports)
    return changed


def require_reviewed_imports(origin, seal, pairs):
    """Authorize observed private imports through the committed workspace policy."""
    for name, (old, new) in pairs.items():
        require(old == seal['files'].get(name), f'Unexpected editor write {name} {(old, new)}')
    actual = {key: sha(input_path(origin, key)) for key in (workspace.PROJECT_VERSION, workspace.STAGE_IMPORTS)}
    versions = resolve('editor', origin/'Crossing')['versions']
    engine = versions['editor'] + ' (' + versions['revision'] + ')'
    workspace.require_editor_import(origin, seal, actual, {name: pair[1] for name, pair in pairs.items()},
                                    engine, partial=True)


def inspect_editor(origin, root, family=None, *, staged=None, before=None,
                   outputs=(), metadata=(), warm=False, slots=None):
    """Read a registered import or its private authoring copy, never a product.

    Compare every input against the source independently of the incremental
    phase guard. Neither an Editor log nor a warm marker authorizes new files.
    """
    seal = source_rights.registered_source(origin)
    inputs = seal['files']
    if slots is not None:
        from lod_stage import SlotReference
        require(origin != root and type(slots) is SlotReference and isinstance(family, BlenderMaster)
                and not warm and slots.added <= set(family.changed), 'Expected cold private tier transfer')
        slots.check(origin, seal, family.name)
        inputs = slots.files
    staged = staged or {}
    additions = set()
    if origin == root:
        require(family is None and not (staged or outputs or metadata or warm) and before is None,
                'Only reviewed import writes are allowed on a registered source')
        expected = inputs
    else:
        parent = root.parent.stat()
        require(family is not None and root.name == 'editor' and root.resolve(strict=True) == root
                and not os.path.lexists(root/SEAL) and not os.path.lexists(root/'.git')
                and parent.st_uid == os.getuid() and not parent.st_mode & 0o077,
                'Expected an owned private KitTransfer Editor copy')
        expected = {k:h for k,h in inputs.items() if k != PLUGIN+'.meta' and
                    k.startswith(('Crossing/Assets/', 'Crossing/Packages/', 'Crossing/ProjectSettings/'))}
        kits = {KITS+k+'.asset' for k in keys(family,root=slots.root if slots else origin)}
        if isinstance(family,BlenderMaster) and not (warm and before is None):
            kits.intersection_update(KITS+k+'.asset' for k in family.changed)
        writers = set(script_inputs(origin,family))
        imports = {FBX} if family == 'Cutwater' else set()
        additions = {name+'.meta' for name in writers | imports}
        require(set(staged) <= writers | kits | imports and set(outputs) <= kits
                and set(metadata) <= additions, 'Outside private kit scope')
        expected.update(staged)
        if warm:
            require(root == warm_path(origin,family)/'editor', 'Foreign warm project')
            additions.update(imports - staged.keys())
    with source_entries(root) as (entries, modes):
        observed = source_rights.inspect_kit(entries, seal)
        require(sorted(modes) == sorted(set(seal['executables']) & expected.keys()),
                'Editor changed an executable mode')
    changes = guard(expected, observed, outputs, additions,
                    review_imports=lambda pairs: require_reviewed_imports(origin, seal, pairs))
    if before is not None:
        def check_phase_imports(pairs):
            for name, pair in pairs.items():
                require(changes.get(name) == pair, f'Unexpected editor write {name} {pair}')

        changes = guard(before, observed, outputs, metadata, review_imports=check_phase_imports)
    elif not warm and origin != root:
        require(not changes, 'Changed inputs before private import')
    require(source_rights.registered_source(origin) == seal, 'Changed kit source registration')
    return observed, changes


@contextmanager
def phase(resource, folder, wait):
    # transfer.py loads the pinned scheduler. Atlas discovery imports just the
    # catalogue above and needs no benchmark path or live queue.
    import isolation
    preview = [sys.executable, '-B', isolation.__file__, 'check', 'transfer-preview']
    with isolation.slot(resource, wait, project=folder):
        subprocess.run(preview, check=True)
        try:
            yield
        finally:
            if resource == 'editor':
                # The package manager can outlive even a failed Editor.
                subprocess.run(preview, check=True)


def master_result(text, origin, family, mode):
    changed = set(family.changed) if mode=='Apply' else set()
    expected = []
    names = keys(family,root=origin)
    for key in names:
        meta = input_path(origin,KITS+key+'.asset.meta').read_text()
        guid, = re.findall(r'^guid: ([0-9a-f]{32})$',meta,re.M)
        expected.append(f'BLENDER MASTER {key} guid={guid} changed={int(key in changed)}')
    expected.append(f'BLENDER MASTER PASS mode={mode.lower()} meshes={len(names)} changed={len(changed)}')
    rows = [line.strip() for line in text.splitlines() if line.startswith('BLENDER MASTER ')]
    require(sorted(rows)==sorted(expected), 'Missing, extra or mismatched Blender master result')


def batch(origin, root, folder, family, exchange, mode, wait, *, slots=None):
    """Each invocation takes an Editor slot only for execution and drain."""
    import isolation
    master = isinstance(family,BlenderMaster)
    require(mode in ('Apply','Verify') if master else
            mode in ('Import', 'Export', 'Verify') and family in FAMILIES | NATIVE, 'Invalid native operation')
    reference = slots.root if slots else origin
    names = keys(family,root=reference)
    project = root / 'Crossing'
    require(not (project/'Temp/UnityLockfile').exists(), 'Active editor')
    info = resolve('editor', origin/'Crossing')
    engine = Path(info['paths']['editor'])
    identity = engine.stat()
    log = folder / f'{mode}.log'
    cmd = ['/usr/bin/sandbox-exec', '-p', EDITOR_OFFLINE, info['paths']['editor'], '-batchmode',
           '-nographics', '-noaudio', '-quit', '-projectPath', project, '-logFile', log]
    if mode != 'Import':
        cmd += ['-executeMethod', f'Crossing.Editor.{writer(family)}.{mode}']
    # Batch Unity needs the installed Editor's existing local licence. Keep
    # Bee's socket path short and .NET state local. Never start a player.
    with tempfile.TemporaryDirectory(prefix='kit-', dir='/private/tmp') as short:
        reservation = folder if root.parent == folder else root
        with log.with_suffix('.stdout').open('xb') as stdout, phase('editor', reservation, wait):
            require(not (project/'Temp/UnityLockfile').exists(), 'Active editor')
            current = engine.stat()
            require(os.path.samestat(identity, current) and current.st_mtime_ns == identity.st_mtime_ns
                    and os.access(engine, os.X_OK), 'Editor changed during admission')
            if os.getenv('MERIDIAN_JOB_WORKERS'):
                cmd += ['-job-worker-count', os.environ['MERIDIAN_JOB_WORKERS']]
            env = dict(os.environ, **CLI_ENV)
            env.update(TMPDIR=short+'/', TMP=short, TEMP=short, DOTNET_CLI_HOME=short)
            env.pop('HEAVY_SOURCE', None)
            env.pop('CROSSING_KIT_BASE', None)
            env.pop('CROSSING_KIT_ORIGIN', None)
            env.pop('RIDGE_MASTER_SOURCE', None)
            env.pop('RIDGE_MASTER_INPUT', None)
            env.pop('RIDGE_MASTER_SLOTS', None)
            if slots:
                slots.check(origin, source_rights.registered_source(origin), family.name)
                env['RIDGE_MASTER_SLOTS'] = str(slots.root)
            if master:
                env.update(RIDGE_MASTER_SOURCE=str(origin),RIDGE_MASTER_INPUT=str(exchange))
            elif family == 'Heavy':
                env['HEAVY_SOURCE'] = str(exchange)
            elif mode == 'Export':
                baseline = exchange if native_master(family,exchange) else origin/KITS
                env['CROSSING_KIT_BASE'] = ','.join(
                    k+'='+sha(baseline/(k+'.asset')) for k in names)
            if family=='Cutwater':
                env['CROSSING_KIT_ORIGIN'] = str(origin)
            if family in NATIVE:
                env['CROSSING_KIT_FAMILY'] = family
                env['CROSSING_KIT_KEYS'] = ','.join(names)
                env['CROSSING_NATIVE_MASTER'] = '1' if native_master(family,exchange) else '0'
            isolation.command(cmd, cwd=project, env=env, stdout=stdout, stderr=subprocess.STDOUT, check=True)
    require(not (project/'Temp/UnityLockfile').exists(), 'Editor did not close')
    require(not os.path.lexists(root/PLUGIN), 'Unexpected window bundle')
    text = log.read_text(errors='replace')
    if master:
        master_result(text,reference,family,mode)
    elif family == 'Heavy':
        require(sorted(re.findall(r'^HEAVY (\w+) \d+ vertices ', text, re.M)) == sorted(names),
                'Incomplete Heavy editor report')
    elif family in NATIVE:
        require(re.findall(r'^KIT UPDATE PASS mode=(\w+) family=(\w+) meshes=(\d+)\b',text,re.M)
                == [(mode.lower(),family,str(len(names)))],
                'Missing native update result')
        require(sorted(re.findall(r'^KIT UPDATE (\w+) guid=',text,re.M)) == sorted(names),
                'Incomplete native update')
    elif mode != 'Import':
        require(re.findall(r'^CUTWATER PASS mode=(\w+) meshes=(\d+)\b',text,re.M)
                == [(mode.lower(),str(len(names)))], 'Missing Cutwater result')
        if mode == 'Export':
            require('sourceSHA256='+sha(exchange/'Cutwater.fbx') in text, 'FBX digest changed')
        native = re.findall(r'^CUTWATER NATIVE (\w+) guid=\w+ sha256=(\w+)', text, re.M)
        require(len(native)==len(names) and
                dict(native) == {k: sha(root/(KITS+k+'.asset')) for k in names}, 'Native digest mismatch')
    return info['versions']


def copy_project(origin, root):
    # The compiled window bundle is intentionally absent from workspace.py
    # archives. Unity deletes its orphan .meta on import. Leave that single
    # file on the sealed source and never copy a local runtime binary.
    plugin = origin/PLUGIN
    require(not os.path.lexists(plugin), 'Use an unbuilt workspace without the window bundle')

    def omit(directory, names):
        return {plugin.name+'.meta'} if Path(directory)==plugin.parent else set()

    for name in ('Assets', 'Packages', 'ProjectSettings'):
        shutil.copytree(origin/'Crossing'/name, root/'Crossing'/name, ignore=omit)


def stage(origin, root, family, pending=None, *, slots=None):
    """Import a clean copy without a shared Library or the disposable FBX."""
    copy_project(origin,root)
    staged = {}
    for path,original in script_inputs(origin,family).items():
        target = root/path
        require(not target.exists() and not Path(str(target)+'.meta').exists(), 'Occupied '+path)
        shutil.copyfile(original, target)
        staged[path] = sha(original)
    require(not (root/FBX).exists() and not (root/(FBX+'.meta')).exists(), 'Unexpected Cutwater input')
    if slots:
        for path, stamp in slots.changes.items():
            shutil.copyfile(input_path(slots.root, path), input_path(root, path))
            require(sha(root/path) == stamp, 'Changed private slot '+path)
    for key in keys(family,root=slots.root if slots else origin):
        name = KITS+key+'.asset'
        require((root/name).is_file() and (root/(name+'.meta')).is_file(), 'Missing '+name)
        if pending is not None:
            if (pending/(key+'.asset')).exists():
                shutil.copyfile(pending/(key+'.asset'), root/name)
    return staged


def warm_path(origin, family):
    # The workspace lease owns this whole tree, including retirement.
    return origin / 'Crossing/Builds/KitTransfer' / str(family)


def warm_state(root, family, owner, manifest):
    def identity(path):
        stat = path.stat()
        require(path.is_dir() and path.resolve()==path and stat.st_uid==os.getuid(), 'Unowned warm folder')
        return [stat.st_dev,stat.st_ino]
    return dict(family=str(family), owner=owner, project=identity(root),
                library=identity(root/'Crossing/Library'),
                source=hashlib.sha256(json.dumps(manifest,sort_keys=True).encode()).hexdigest())


def check_warm(origin, family, owner):
    slot = warm_path(origin,family)
    require(slot.resolve()==slot, 'Indirect warm project')
    if not slot.exists():
        return False
    root = slot/'editor'
    marker = input_path(slot,'ready.json')
    require(marker.is_file() and not os.path.lexists(slot/'running.json') and
            not os.path.lexists(root/'Crossing/Temp/UnityLockfile'), 'Interrupted or active warm project')
    state = json.loads(marker.read_bytes(),object_pairs_hook=unique)
    staged = {name:sha(path) for name,path in script_inputs(origin,family).items()}
    writes = {KITS+k+'.asset' for k in keys(family,root=origin)}
    current, _ = inspect_editor(origin, root, family, staged=staged, outputs=writes, warm=True)
    require(state==warm_state(root,family,owner,current), 'Warm project changed or owned by another author')
    return True


def native(origin, folder, family, exchange, pending=None, *, wait, owner=None, slots=None):
    import background
    background.private_path(folder, origin)
    require(not owner or pending is None, 'Verification requires a cold import')
    require(not (slots and owner), 'Private slots require a cold import')
    private = {'slots':slots} if slots else {}
    names = keys(family,root=slots.root if slots else origin)
    slot = warm_path(origin,family) if owner else folder
    root = slot/'editor'
    reused = bool(owner and check_warm(origin,family,owner))
    if reused:
        # Any interruption leaves this cache untrusted. Recover in a clean
        # attempt. Never guess which subset of a failed Editor write survived.
        (slot/'ready.json').rename(slot/'running.json')
        staged = {name:sha(path) for name,path in script_inputs(origin,family).items()}
        for key in names:
            path = KITS+key+'.asset'
            if sha(root/path)!=sha(origin/path):
                shutil.copyfile(origin/path,root/path)
    else:
        if owner:
            slot.mkdir(mode=0o700,parents=True)
        root.mkdir()
        staged = stage(origin, root, family, pending, **private)
    direct = native_master(family,exchange)
    if family in AUTHORS:
        script = AUTHORS[family]
        name = 'Crossing/Assets/Valley/'+script
        author = origin/TOOLS/script if direct else exchange/script
        if sha(author)!=sha(root/name):
            shutil.copyfile(author,root/name)
        staged[name] = sha(author)
    if direct and pending is None:
        for key in names:
            target = root/(KITS+key+'.asset')
            if sha(target)!=sha(exchange/target.name):
                shutil.copyfile(exchange/target.name,target)
    inputs = dict(staged)
    if pending is not None or direct:
        for key in names:
            native_input = (pending or exchange)/(key+'.asset')
            if native_input.is_file():
                inputs[KITS+native_input.name] = sha(native_input)
    before, _ = inspect_editor(origin, root, family, staged=inputs, warm=reused, **private)
    require(all(before[k] == h for k, h in staged.items()), 'Staged writer mismatch')
    metas = {name+'.meta' for name in staged}
    method = 'Verify' if pending is not None else 'Export'
    if isinstance(family,BlenderMaster) and pending is None:
        method = 'Apply'
        writes = {KITS+k+'.asset' for k in family.changed}
    else:
        writes = {KITS+k+'.asset' for k in names} if method == 'Export' and not direct else set()
    imports = {}
    if family == 'Cutwater' and method == 'Export':
        if not reused:
            batch(origin, root, folder, family, exchange, 'Import', wait)
            before, imports = inspect_editor(origin, root, family, staged=inputs,
                                            before=before, metadata=metas)
        shutil.copyfile(exchange/'Cutwater.fbx', root/FBX)
        inputs[FBX] = sha(exchange/'Cutwater.fbx')
        before, _ = inspect_editor(origin, root, family, staged=inputs,
                                  before=before | {FBX:inputs[FBX]}, warm=reused)
        metas = {FBX+'.meta'}
    versions = batch(origin, root, folder, family, exchange, method, wait, **private)
    after, changes = inspect_editor(origin, root, family, staged=inputs, before=before,
                                    outputs=writes, metadata=metas, warm=reused, **private)
    result = dict(scripts=staged, versions=versions, imports=imports,
                  writes=changes, warm=reused)
    if owner:
        state = warm_state(root,family,owner,after)
        with (slot/'next.json').open('x') as stream:
            json.dump(state,stream)
            stream.flush()
            os.fsync(stream.fileno())
        if reused:
            (slot/'running.json').unlink()
        (slot/'next.json').rename(slot/'ready.json')
        result['library'] = state['library']
    return result
