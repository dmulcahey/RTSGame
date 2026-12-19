"""Native half of the private KitTransfer adapter. Use transfer.py for the guarded entry point."""
from contextlib import contextmanager
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile

from toolchain import resolve, CLI_ENV
from workspace import PLUGIN, files, require, sha

KITS = 'Crossing/Assets/Valley/Resources/Valley/Kits/'
FAMILIES = {'Heavy': ('HeavyCU', 'HeavyFS'), 'Cutwater': ('Cutwater', 'CutwaterGlass')}
FBX = 'Crossing/Assets/Editor/Cutwater.fbx'
# Reproduce the original guarded Cutwater migration. The existing writer also
# checks each preimage, native ID, renderer, material and the complete assembly.
PREIMAGE = 'a3661533dd0ce6cb5eb38bd1d3a622ce3b0e7d0c'
# Two known first-import changes. Neither can enter the collected native payload.
IMPORTS = {
    'Crossing/Assets/Settings/UniversalRenderPipelineGlobalSettings.asset': (
        'cdd386f6aa662c4f5ffcf22ab4e32c957378af04584a6d51daed77e4ed13389f',
        'ddff43483244e2f8f68d4b97cf2be8f3e0106d7935215ad527f663c70634b35a'),
    'Crossing/Assets/Valley/Resources/Valley/wasteland_clouds_puresky_2k.hdr.meta': (
        '9e08a2bad38fdfa1ee3109ee7de3bc99f1112fcd8d22cd725c6d798486029072',
        '5a311780a4b4095286d280098f20e1d0bc080ee8d15d4ab058dc46c92c21a498')}
OFFLINE = '''(version 1)
(allow default)
(deny network-outbound (require-all (remote ip) (require-not (remote ip "localhost:*"))))
(deny network-inbound (require-all (remote ip) (require-not (remote ip "localhost:*"))))'''


def keys(family):
    return [f'{part}_LOD{i}' for part in FAMILIES[family] for i in range(3)]


def scripts(family):
    yield f'Editor/Ridge{family}Transfer.cs', 'Editor'
    if family == 'Cutwater':
        for part in ('Kit', 'Marine'):
            yield f'Editor/Ridge{part}Transfer.cs', 'Editor'
        for part in ('Body', 'Combat', 'Industrial', 'Court', 'Dock', 'Vessel'):
            yield f'Ridge{part}Geometry.cs', 'Valley'


def guard(before, after, outputs, metadata=()):
    changed = {}
    for name in sorted(before.keys() | after.keys()):
        pair = before.get(name), after.get(name)
        if pair[0] == pair[1]:
            continue
        require((name in outputs and all(pair)) or
                (name in metadata and pair[0] is None and pair[1]) or IMPORTS.get(name) == pair,
                f'Unexpected editor write {name} {pair}')
        changed[name] = pair
    return changed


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


def batch(origin, root, folder, family, exchange, mode, wait):
    """Each invocation takes an Editor slot only for execution and drain."""
    import isolation
    require(mode in ('Import', 'Export', 'Verify') and family in FAMILIES, 'Invalid native operation')
    project = root / 'Crossing'
    require(not (project/'Temp/UnityLockfile').exists(), 'Active editor')
    info = resolve('editor', origin/'Crossing')
    engine = Path(info['paths']['editor'])
    identity = engine.stat()
    log = folder / f'{mode}.log'
    cmd = ['/usr/bin/sandbox-exec', '-p', OFFLINE, info['paths']['editor'], '-batchmode',
           '-nographics', '-noaudio', '-quit', '-projectPath', project, '-logFile', log]
    if mode != 'Import':
        cmd += ['-executeMethod', f'Crossing.Editor.Ridge{family}Transfer.{mode}']
    # Batch Unity needs the installed Editor's existing local licence. Keep
    # Bee's socket path short and .NET state local. Never start a player.
    with tempfile.TemporaryDirectory(prefix='kit-', dir='/private/tmp') as short:
        with log.with_suffix('.stdout').open('xb') as stdout, phase('editor', folder, wait):
            require(not (project/'Temp/UnityLockfile').exists(), 'Active editor')
            current = engine.stat()
            require(os.path.samestat(identity, current) and current.st_mtime_ns == identity.st_mtime_ns
                    and os.access(engine, os.X_OK), 'Editor changed during admission')
            if os.getenv('MERIDIAN_JOB_WORKERS'):
                cmd += ['-job-worker-count', os.environ['MERIDIAN_JOB_WORKERS']]
            env = dict(os.environ, **CLI_ENV)
            env.update(TMPDIR=short+'/', TMP=short, TEMP=short, DOTNET_CLI_HOME=short)
            env.pop('HEAVY_SOURCE', None)
            if family == 'Heavy':
                env['HEAVY_SOURCE'] = str(exchange)
            isolation.command(cmd, cwd=project, env=env, stdout=stdout, stderr=subprocess.STDOUT, check=True)
    require(not (project/'Temp/UnityLockfile').exists(), 'Editor did not close')
    require(not os.path.lexists(root/PLUGIN), 'Unexpected window bundle')
    text = log.read_text(errors='replace')
    if family == 'Heavy':
        require(sorted(re.findall(r'^HEAVY (\w+) \d+ vertices ', text, re.M)) == sorted(keys(family)),
                'Incomplete Heavy editor report')
    elif mode != 'Import':
        require(f'CUTWATER PASS mode={mode.lower()} meshes=6' in text, 'Missing Cutwater result')
        if mode == 'Export':
            require('sourceSHA256='+sha(exchange/'Cutwater.fbx') in text, 'FBX digest changed')
        native = dict(re.findall(r'^CUTWATER NATIVE (\w+) guid=\w+ sha256=(\w+)', text, re.M))
        require(native == {k: sha(root/(KITS+k+'.asset')) for k in keys(family)}, 'Native digest mismatch')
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


def stage(origin, root, family, pending=None):
    """Import a clean copy without a shared Library or the disposable FBX."""
    copy_project(origin,root)
    staged = {}
    selected = list(scripts(family))
    layout = 'Editor/RidgeVertexLayout.cs'
    if (origin/'Crossing/Tools/KitTransfer'/layout).is_file():
        selected.append((layout, 'Editor'))
    for source, assembly in selected:
        path = f'Crossing/Assets/{assembly}/{Path(source).name}'
        target = root/path
        require(not target.exists() and not Path(str(target)+'.meta').exists(), 'Occupied '+path)
        original = origin/'Crossing/Tools/KitTransfer'/source
        shutil.copyfile(original, target)
        staged[path] = sha(original)
    require(not (root/FBX).exists() and not (root/(FBX+'.meta')).exists(), 'Unexpected Cutwater input')
    for key in keys(family):
        name = KITS+key+'.asset'
        require((root/name).is_file() and (root/(name+'.meta')).is_file(), 'Missing '+name)
        if pending is not None:
            if (pending/(key+'.asset')).exists():
                shutil.copyfile(pending/(key+'.asset'), root/name)
        elif family == 'Cutwater':
            data = subprocess.check_output(['git', 'show', PREIMAGE+':'+name],
                       env=dict(os.environ,GIT_NO_LAZY_FETCH='1',GIT_TERMINAL_PROMPT='0'))
            (root/name).write_bytes(data)
    return staged


def native(origin, folder, family, exchange, pending=None, *, wait):
    root = folder/'editor'
    root.mkdir()
    staged = stage(origin, root, family, pending)
    before = files(root)
    require(all(before[k] == h for k, h in staged.items()), 'Staged writer mismatch')
    metas = {name+'.meta' for name in staged}
    method = 'Verify' if pending is not None else 'Export'
    writes = {KITS+k+'.asset' for k in keys(family)} if method == 'Export' else set()
    imports = {}
    if family == 'Cutwater' and method == 'Export':
        batch(origin, root, folder, family, exchange, 'Import', wait)
        imports = guard(before, files(root), set(), metas)
        shutil.copyfile(exchange/'Cutwater.fbx', root/FBX)
        before = files(root)
        metas = {FBX+'.meta'}
    versions = batch(origin, root, folder, family, exchange, method, wait)
    after = files(root)
    return dict(scripts=staged, versions=versions, imports=imports,
                writes=guard(before, after, writes, metas))
