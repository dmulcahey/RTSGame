"""Inspect or reproduce a reviewed kit in disposable copies. No checkout writes or visual verdicts.

inspect COPY FAMILY [inputs]                              # read-only. Save request SHA externally
export COPY FAMILY CASE --expect SHA [--warm --owner ID] [inputs]
recover COPY FAMILY CASE --expect SHA [inputs]            # preserve interrupted attempt, retry
reopen COPY FAMILY CASE --receipt SHA [inputs]            # fresh COPY of the same inputs

COPY is a sealed workspace.py export. Use absolute private paths and a fresh CASE.
For registered kits pass NAME as FAMILY with --exchange DIR --export-proof JSON.
Use --draft DIR instead for new levels from masters.py derive.
Heavy and Cutwater have dedicated writers. See TRANSFER.md for recovery controls.
"""
import argparse
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path[:0] = [str(HERE.parent), str(HERE/'Blender'), str(ROOT/'benchmark')]
import background
import isolation
import kit_editor as editor
import blender_exchange as blend
import lod
import workspace
import toolchain
from workspace import require, sha, input_path

ROLES = ('geometry', 'material', 'rig', 'bounds')
WAIT = 5400


def digest(obj):
    return hashlib.sha256(json.dumps(obj, sort_keys=True, allow_nan=False).encode()).hexdigest()


def read(path):
    return json.loads(path.read_bytes(), object_pairs_hook=workspace.unique)


def write(path, data):
    with path.open('x') as out:
        json.dump(data, out, sort_keys=True, indent=2, allow_nan=False)
        out.flush()
        os.fsync(out.fileno())


def archive_files(folder):
    require(folder.resolve()==folder and folder.is_dir(), 'Missing or indirect '+str(folder))
    return {p.name:sha(input_path(folder,p.name)) for p in folder.iterdir()}


def changes(family, selections, root=lod.ROOT):
    result = {}
    names = editor.keys(family,root=root)
    roles = blend.ATTRIBUTES if isinstance(family,editor.BlenderMaster) else ROLES
    for item in selections:
        key, sep, role = item.partition('=')
        require(key in names and sep and role in roles and
                role not in result.get(key, []), 'Bad or duplicate expected edit '+item)
        result.setdefault(key, []).append(role)
    return {key:sorted(roles) for key,roles in result.items()}


def native_mesh(root, key, family, exchange=None):
    """Fingerprint every native channel. A swatch or seam edit cannot hide behind positions."""
    path = editor.KITS+key+'.asset'
    asset = input_path(root, path)
    meta = input_path(root, path+'.meta')
    data = asset.read_text()

    def one(pattern, text=data):
        found = re.findall('^'+pattern+'$', text, re.M)
        require(len(found)==1, f'Expected one {pattern} in {key}')
        return found[0]

    require(one(r'  mainObjectFileID: (\d+)', meta.read_text())=='4300000', 'Invalid identity '+key)
    bounds = re.findall(r'^ +m_(?:Center|Extent): (\{.*\})$', data, re.M)
    require(len(bounds)==4, 'Invalid bounds '+key)
    common = dict(sha256=sha(asset), metadata=sha(meta), guid=one(r'guid: ([a-f0-9]{32})', meta.read_text()),
                  local_id=4300000, bounds=bounds)
    if isinstance(family,editor.BlenderMaster):
        raw = blend.kit_buffers.native(asset)
        if exchange:
            require(input_path(exchange,key+'.bin').read_bytes()==raw,'Native bytes differ from Blender export '+key)
        n,count = blend.kit_buffers.HEADER.unpack_from(raw)
        attributes = blend.channels(key,*blend.kit_buffers.decode(raw,key))
        return dict(common,vertices=n,triangles=count//3,attributes=attributes)
    require(one(r'  m_Name: (\w+)')==key and one(r'--- !u!43 &(\d+)')=='4300000', 'Invalid identity '+key)
    n = int(one(r'    m_VertexCount: (\d+)'))
    count = int(one(r'    indexCount: (\d+)'))
    width = 2 if one(r'  m_IndexFormat: ([01])')=='0' else 4
    stride = 88 if family=='Heavy' else 44
    vertices = bytes.fromhex(one(r'    _typelessdata: ([0-9a-f]+)'))
    indices = bytes.fromhex(one(r'  m_IndexBuffer: ([0-9a-f]+)y?'))
    require(count>0 and count%3==0 and len(indices)==width*count and
            0<n*stride==len(vertices)==int(one(r'    m_DataSize: (\d+)')), 'Bad streams '+key)
    if exchange and family=='Heavy':
        raw = (exchange/(key+'.bin')).read_bytes()
        start = 8+len(vertices)
        require(width==2 and struct.unpack_from('<ii',raw)==(n,count) and raw[8:start]==vertices and
                len(raw)==start+2*count and indices==b''.join(struct.pack('<HHH',a,c,b)
                   for a,b,c in struct.iter_unpack('<HHH',raw[start:])), 'Heavy stream or winding mismatch '+key)

    def channel(*slices):
        h = hashlib.sha256()
        for i in range(0,len(vertices),stride):
            for a,b in slices:
                h.update(vertices[i+a:i+b])
        return h.hexdigest()

    return dict(common,vertices=n,triangles=count//3,
                geometry=digest([channel((0,24)),hashlib.sha256(indices).hexdigest()]),
                material=channel((24,40),(56,88)) if family=='Heavy' else channel((24,44)),
                rig=channel((40,56)) if family=='Heavy' else None)


def cohort(root, family, exchange=None):
    levels = {k:native_mesh(root,k,family,exchange) for k in editor.keys(family,root=root)}
    require(len({m['guid'] for m in levels.values()})==len(levels), 'Duplicate mesh identity')
    return levels


def difference(before, after, expected):
    require(before.keys()==after.keys(), 'Missing or unexpected native tier')
    actual = {}
    for key, old in before.items():
        new = after[key]
        require(all(old[field]==new[field] for field in ('metadata','guid','local_id')), 'Identity changed '+key)
        if 'attributes' in old:
            require(old['bounds']==new['bounds'] and old['attributes'].keys()==new['attributes'].keys(),
                    'Changed authored bounds or attribute layout '+key)
            roles = sorted(name for name,h in old['attributes'].items() if new['attributes'][name]!=h)
        else:
            roles = sorted(name for name in ROLES if old[name]!=new[name])
        require(bool(roles)==(old['sha256']!=new['sha256']), 'Unexplained serialized difference '+key)
        if roles:
            actual[key] = roles
    require(actual==expected, f'Expected edits {expected}, observed {actual}')
    return actual


def exchange_files(folder, family, root=lod.ROOT):
    manifest = archive_files(folder)
    names = editor.keys(family,root=root)
    if isinstance(family,editor.BlenderMaster):
        require(set(manifest)=={k+'.bin' for k in names}, 'Wrong Blender master inventory')
    elif family in editor.NATIVE:
        if editor.native_master(family,folder):
            require(set(manifest)=={k+'.asset' for k in names}, 'Wrong native levels')
        else:
            require(set(manifest)=={editor.AUTHORS[family]}, 'Wrong authored source')
    elif family=='Cutwater':
        require(set(manifest)=={'Cutwater.fbx','geometry.json'}, 'Wrong Cutwater exchange')
        info = read(folder/'geometry.json')
        require(info['sha256']==manifest['Cutwater.fbx'] and isinstance(info['payload'],dict)
                and set(info['payload'])==set(names)
                and info['metresPerUnit']==1, 'Incomplete or stale Cutwater source')
    else:
        expected = {k+s for k in names for s in ('.bin','.bounds.json','.png')}
        expected.update(k+'_back.png' for k in names if k.endswith('_LOD0'))
        require(set(manifest)==expected, 'Incomplete or unexpected Heavy exchange')
        for k in names:
            info = read(folder/(k+'.bounds.json'))
            require(info['key']==k and info['sha256']==manifest[k+'.bin'], 'Stale bounds '+k)
    return manifest


def dependencies(source, family, seal):
    """Inputs actually consumed by the writers and the native checks.

    Keep the entire checkout and orchestration identity separately. A changed
    scheduler or a new overlay on unrelated gameplay cannot change these bytes.
    """
    selected = {editor.TOOLS+s for s,_ in editor.scripts(family)}
    # The native reader compiles the tower author but only evaluates it if
    # explicitly selected. In that case its exact bytes are pinned as master.
    if family in editor.NATIVE:
        selected.difference_update(editor.TOOLS+s for s in editor.AUTHORS.values())
    selected.update((editor.TOOLS+'Editor/RidgeVertexLayout.cs','Crossing/Tools/lod.py',
                     'Crossing/Assets/Client/RidgeLod.cs'))
    valley = 'Crossing/Assets/Valley/Resources/Valley/'
    catalogue = lod.read(source)
    parts = set(editor.parts(family))
    registered = isinstance(family,editor.BlenderMaster)
    if registered:
        # Native inputs and prefab pins are in the registration itself.
        selected.update(editor.TOOLS+'Blender/'+p for p in ('masters.py','kit_scene.py','kit_buffers.py','prefab.py',
                                                           'kit_levels.py','lod_stage.py','portable.py'))
        selected.update(('Crossing/Tools/Atlas/mesh_policy.py','Crossing/Tools/Atlas/retired-figures.json'))
        if any('parts' in catalogue.kits.get(name,{}) for name in parts):
            selected.add('Crossing/Assets/Client/RidgeRigParts.cs')
    if family in editor.FAMILIES:
        selected.update((editor.TOOLS+'Blender/'+family.lower()+'_export.py',
                         editor.TOOLS+'Blender/vertex_channels.py','Crossing/Tools/Atlas/mesh_policy.py'))
    if family=='Heavy':
        selected.update((editor.TOOLS+'Blender/heavy_motion.py',editor.TOOLS+'Blender/heavy_rig_check.py',
                         'Crossing/Tools/Atlas/motion/heavy_bounds.py','Crossing/Assets/Walkers/WalkerFactory.cs',
                         'Crossing/Assets/Walkers/Resources/WalkerPose.hlsl','Crossing/Assets/Client/RidgeMotion.cs',
                         'Crossing/Assets/Walkers/Resources/CrossingWalker.shader','Crossing/Assets/Client/RidgeRoles.cs'))
    elif registered and family.name in blend.kit_buffers.WALKERS:
        selected.update(('Crossing/Assets/Walkers/WalkerFactory.cs',valley+'metal_plate_02_Diffuse.jpg'))
        selected.update('Crossing/Assets/Walkers/Resources/'+p for p in
                        ('WalkerPose.hlsl','WalkerSurface.hlsl','CrossingWalker.shader'))
    elif registered:
        selected.update((valley+'RidgeGlass.shader',valley+'ValleySurface.shader'))
    else:
        selected.add('Crossing/Assets/Valley/ValleyMesh.cs')
        selected.update(valley+p for p in ('RidgeGlass.mat','RidgeWorks.mat','RidgeGlass.shader','ValleySurface.shader'))
    if family=='Cutwater':
        # Marine.Verify consumes Coast's native berth, landing and ramp clearances.
        selected.add('Crossing/Assets/Core/RidgeCoast.cs')
        # Marine.Verify follows both C# inventories beyond the direct edit.
        # Read those names from the two existing C# inventories.
        for name,num in [('Vessel',18),('Dock',3)]:
            path = editor.TOOLS+'Ridge'+name+'Geometry.cs'
            if path in seal['files']:
                text = (source/path).read_text()
                block = text.split('string[] Keys',1)[-1].split(';',1)[0]
                if name=='Dock':
                    block = text.split('private const string ',1)[-1].split(';',1)[0]
                kits = set(re.findall(r'"(\w+)"',block))
                require(len(kits)==num, 'Unresolved marine assembly inputs')
                parts.update(kits)
    # Bind the exact kit rows and transition policies consumed by this operation.
    # An unrelated profile edit affects full provenance but not this transfer.
    native = {editor.KITS+key+'.asset' for name in parts for key in catalogue.keys(name)}
    wanted = native | {p+'.meta' for p in native}
    prefixes = tuple(editor.KITS+name+'_LOD' for name in parts)
    actual = {p for p in seal['files'] if p.startswith(prefixes) and p.endswith(('.asset','.asset.meta'))}
    require(wanted==actual, f'LOD inventory mismatch: missing {sorted(wanted-actual)}, extra {sorted(actual-wanted)}')
    if not registered:
        selected.update(native)
        selected.update(editor.KITS+name.split('_')[0]+'.prefab' for name in parts)
    files = {p:h for p,h in seal['files'].items() if p.removesuffix('.meta') in selected or
             p==lod.SOURCE+'.meta' or
             p.startswith(('Crossing/Packages/','Crossing/ProjectSettings/','Crossing/Assets/Editor/'))}
    scope = dict(kits={name:catalogue.kits[name] for name in sorted(parts)},
                 profiles={catalogue.kits[name]['profile']:catalogue.policy(name) for name in sorted(parts)})
    return files,scope


def provenance(seal):
    return dict(revision=seal['revision'],files=digest(seal['files']),changes=seal.get('changes',[]),
                python=sys.version,adapter={p.name:sha(p) for p in (
                    Path(__file__),Path(editor.__file__),Path(toolchain.__file__),
                    Path(background.__file__),*isolation.SOURCES)})


def geometry(spec):
    """A view binds a planned export but is not consumed by mesh generation."""
    return digest(dict(spec,inputs={k:v for k,v in spec['inputs'].items() if k not in ('camera','position')}))


def request(args, seal, slots=None):
    if slots:
        # Only the read-only geometry checks see the regenerated references.
        # Never replace the registered workspace seal for admission or provenance.
        args = argparse.Namespace(**(vars(args) | dict(copy=slots.root)))
        seal = dict(files=slots.files)
    family = args.family
    inputs, pins, registration = {}, {}, {}
    adapters = [Path(__file__),Path(editor.__file__),Path(lod.__file__)]
    if args.exchange:
        master,pins,info = blend.registration(args,seal,archive_files(args.exchange))
        family = editor.BlenderMaster(args.family,tuple(info['levels']),())
        registration['blender'] = info
        adapters.extend(Path(m.__file__) for m in (blend,blend.kit_buffers,blend.prefab,blend.mesh_policy))
        adapters.append(blend.mesh_policy.REGISTRY)
    elif family=='PublicLift' or (family=='Tower' and (not args.master or args.master.is_dir())):
        master = args.master or args.copy/editor.KITS
        inputs = {k+'.asset':master/(k+'.asset') for k in editor.keys(family,root=args.copy)}
        if args.master:
            require(set(archive_files(master))==set(inputs), 'Provide only the required native tiers')
    else:
        name = editor.AUTHORS.get(family,'Blender/'+family+'.blend')
        master = args.master or args.copy/editor.TOOLS/name
        require(master.name==Path(name).name, 'Wrong master filename')
        inputs = {family:master}
    require(bool(args.camera)==bool(args.position), 'Supply camera and position together')
    if args.camera:
        inputs.update(camera=args.camera,position=args.position)
    for name, path in inputs.items():
        require(path.is_absolute() and path.is_file() and path.stat().st_size and
                input_path(path.parent,path.name)==path, 'Use an absolute regular input '+name)
        pins[name] = sha(path)
    if not args.exchange:
        adapters.append(Path(background.__file__))
    files,scope = dependencies(args.copy,family,seal)
    edits = changes(family,args.allow,root=args.copy)
    if not args.exchange or edits:
        # Only the path which runs the Editor consumes the import policy.
        adapters.append(Path(workspace.__file__))
        for key in (workspace.STAGE_IMPORTS, workspace.PROJECT_VERSION):
            if key in seal['files']:
                files[key] = seal['files'][key]
    if slots:
        require(slots.added and slots.added <= edits.keys(), 'Every new slot requires a changed exchange')
        registration['slots'] = dict(slots.changes)
        # A private exchange is not a review of new rights. Check the actual
        # master and streams against the live private-source restrictions.
        expected = {master.name:pins['master'], args.manifest.name:pins['manifest'],
                    args.export_proof.name:pins['proof']}
        expected.update({'bin/'+key:h for key,h in info['export']['files'].items()})
        observed = workspace.source_rights.inspect_kit(
            ((key, input_path(master.parent, key)) for key in expected), slots.seal)
        require(observed == expected, 'Changed private tier exchange')
    return master, dict(version=2, family=args.family, inputs=pins, edits=edits,
                        dependencies=files,lod=scope,
                        adapter={p.name:sha(p) for p in adapters}, **registration)


def build(args, spec, master, attempt, origin, before=None, slots=None):
    pending = attempt/'pending'
    pending.mkdir()
    exchange = pending/'exchange'
    payload = pending/'payload'
    payload.mkdir()
    source, family = slots.root if slots else args.copy, blend.family(spec)
    before = before or cohort(source,family)
    if args.exchange:
        exchange.mkdir()
        for name in spec['blender']['export']['files']:
            shutil.copyfile(input_path(args.exchange,name),exchange/name)
        require(archive_files(exchange)==spec['blender']['export']['files'],'Changed export before staging')
    elif family in editor.NATIVE:
        exchange.mkdir()
        if family in editor.AUTHORS and master.is_file():
            shutil.copyfile(master,exchange/master.name)
            require(sha(exchange/master.name)==spec['inputs'][family], 'Changed author')
        else:
            for key in editor.keys(family,root=source):
                name = key+'.asset'
                shutil.copyfile(master/name,exchange/name)
                require(sha(exchange/name)==spec['inputs'][name], 'Changed native input '+key)
    else:
        script = source/editor.TOOLS/'Blender'/(family.lower()+'_export.py')
        with background.command(script,exchange,source=master) as cmd, (attempt/'Blender.log').open('xb') as log:
            with editor.phase('blender',attempt,args.wait):
                require(sha(master) == spec['inputs'][family], 'Master changed while queued')
                env = os.environ.copy()
                env.pop('ATLAS_MOTION_CAPTURE',None)
                isolation.command(background.scheduled(cmd),env=env,stdout=log,stderr=subprocess.STDOUT,check=True)
    manifest = exchange_files(exchange,family,source)
    warm = {'owner':args.owner} if args.warm else {}
    if args.exchange and not spec['edits']:
        root, evidence = source, dict(engine='none',unchanged=True)
    else:
        if slots:
            warm['slots'] = slots
        evidence = editor.native(args.copy,attempt,family,exchange,wait=args.wait,**warm)
        require(exchange_files(exchange,family,source)==manifest, 'Writer changed its exchange')
        root = (editor.warm_path(source,family) if args.warm else attempt)/'editor'
    after = cohort(root,family,exchange)
    changed = difference(before,after,spec['edits'])
    for key in changed:
        shutil.copyfile(root/(editor.KITS+key+'.asset'),payload/(key+'.asset'))
    record = dict(request=spec, provenance=origin, before=before, after=after, exchange=manifest, export=evidence)
    write(pending/'receipt.json',record)
    return sha(pending/'receipt.json')


def validate(ready, expected, spec, root=lod.ROOT):
    require(ready.resolve()==ready and {p.name for p in ready.iterdir()}=={'exchange','payload','receipt.json'},
            'Incomplete, indirect or contaminated receipt')
    receipt = input_path(ready,'receipt.json')
    require(sha(receipt)==expected, 'Wrong receipt digest')
    record = read(receipt)
    require(set(record)=={'request','provenance','before','after','exchange','export'} and record['request']==spec,
            'Stale source, context or unexpected verdict')
    family = blend.family(spec)
    require(exchange_files(ready/'exchange',family,root)==record['exchange'], 'Changed exchange')
    require(set(record['before'])==set(editor.keys(family,root=root)), 'Wrong receipt level inventory')
    if 'blender' in spec:
        require(record['exchange']==spec['blender']['export']['files'] and
                set(record['before'])==set(family.levels), 'Changed Blender proof or inventory')
    selected = difference(record['before'],record['after'],spec['edits'])
    require(archive_files(ready/'payload')=={key+'.asset':record['after'][key]['sha256'] for key in selected},
            'Incomplete or unexpected native payload')
    return record


def retire_editor(attempt, owner, project):
    """A cold project belongs only to this locked attempt. Its logs sit beside it."""
    root = attempt/'editor'
    try:
        crossing = root/'Crossing'
        require(os.path.samestat(owner, attempt.lstat()) and root.resolve(strict=True)==root
                and os.path.samestat(project, root.lstat())
                and root.is_dir() and root.stat().st_uid==os.getuid()
                and {p.name for p in root.iterdir()}=={'Crossing'}
                and crossing.is_dir() and not crossing.is_symlink(), 'Unrecognized Editor tree')
        allowed = {'Assets','Packages','ProjectSettings','Library','Logs','Temp','UserSettings'}
        require(all(p.name in allowed and p.is_dir() and not p.is_symlink() for p in crossing.iterdir()),
                'Unrecognized Editor contents')
        workspace.idle(root)
        require(os.path.samestat(project, root.lstat()) and os.path.samestat(owner, attempt.lstat()),
                'Editor tree changed during release')
        shutil.rmtree(root)
    except (OSError, ValueError, subprocess.SubprocessError) as exc:
        # Publication already succeeded. Never retry an export to clear a busy copy.
        print(f'KitTransfer cleanup incomplete at {root}: {exc}', file=sys.stderr)


def identity(path):
    info = path.lstat()
    require(path.resolve(strict=True) == path and info.st_uid == os.getuid(), 'Changed private transfer path')
    return [str(path), info.st_dev, info.st_ino]


def reader_proof(args, seal, slots, family, record, report, attempt, output):
    """Match the actual cold batch against the approved export before staging."""
    versions = report['versions']
    require(report['warm'] is False and not report['imports']
            and report['scripts'] == {k:sha(p) for k,p in editor.script_inputs(args.copy, family).items()}
            and versions and versions == record['export']['versions']
            and versions['editor'] and versions['revision'], 'Incomplete or mismatched cold Verify')
    log = input_path(attempt, 'Verify.log')
    data = log.read_bytes()
    editor.master_result(data.decode(errors='replace'), slots.root if slots else args.copy, family, 'Verify')
    return dict(version=1, reader=identity(args.copy), seal=digest(seal), attempt=identity(attempt),
                output=str(output), parent=identity(output.parent), log=identity(log),
                sha256=hashlib.sha256(data).hexdigest(), request=digest(record['request']))


def execute(args, seal, *, publish=None, output=None):
    from lod_stage import reference
    if args.action != 'inspect':
        background.private_path(args.case, args.copy)
    workspace.verify(args.copy,seal)
    with reference(args.copy, seal, args.draft, args.family) as slots:
        return _execute(args, seal, slots, publish, output)


def _execute(args, seal, slots, publish, output):
    source = slots.root if slots else args.copy
    master, spec = request(args,seal,slots)
    family = blend.family(spec)
    before = None
    if args.exchange:
        before = cohort(source,family)
        blend.check_exchange(args.exchange,spec,before)
    origin = provenance(seal)
    if args.exchange:
        origin['tierSource'] = [seal['device'], seal['inode']]
    result = dict(request=digest(spec),geometry=geometry(spec),family=args.family)
    if args.exchange:
        result.update(changed=spec['edits'],unchanged=not spec['edits'])
    if args.action=='inspect':
        return dict(result,inputs=spec,provenance=origin,levels=before or cohort(source,family))
    case = args.case
    require(case.is_absolute() and case.resolve()==case and case.name and case.parent.is_dir() and
            not any(case.is_relative_to(base) or base.is_relative_to(case) for base in (ROOT,args.copy,source,Path.cwd())),
            'Use a private absolute folder outside the source and checkout')
    if args.action!='reopen':
        require(args.expect==result['request'], 'Wrong request digest. Inspect the reviewed inputs again.')
    if args.warm and (not args.exchange or spec['edits']) and not (args.action=='recover' and os.path.lexists(case/'ready')):
        editor.check_warm(source,family,args.owner)
    if args.action=='export':
        case.mkdir(mode=0o700)
        write(case/'request.json',spec)
    require(case.stat().st_uid==os.getuid() and case.stat().st_mode & 0o077==0, 'Unowned case')
    if args.exchange:
        origin['case'] = identity(case)
    toolchain.scratch(case, master.stat().st_size)
    marker = input_path(case,'request.json')
    with marker.open() as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        reviewed = read(marker)
        ready = case/'ready'
        if args.action=='recover' and os.path.lexists(ready):
            require(args.receipt, 'Already published. Supply --receipt from the completed transfer.')
            record = validate(ready,args.receipt,reviewed,source)
            require(geometry(reviewed)==result['geometry'] and (before or cohort(source,family))==record['before'],
                    'Different geometry inputs from first attempt')
            return dict(result,receipt=args.receipt,status='already complete' if reviewed==spec else 'geometry only',
                        view_changed=reviewed!=spec,original_request=digest(reviewed),
                        provenance_changed=record['provenance']!=origin)
        require(reviewed==spec, 'Different inputs from first attempt')
        if args.action=='reopen':
            record = validate(ready,args.receipt,spec,source)
            if slots or publish:
                require(record['provenance']['tierSource'] != origin['tierSource'],
                        'Use a separate tier reader')
            if publish:
                require(record['provenance']['case'] == origin['case']
                        and record['provenance']['revision'] == seal['revision']
                        and record['provenance']['files'] == origin['files'],
                        'Different export case or source revision')
            require((before or cohort(source,family))==record['before'], 'Source no longer matches review')
        else:
            require(not os.path.lexists(ready), 'Refusing to replace a complete transfer')
        attempt = Path(tempfile.mkdtemp(prefix=args.action+'-',dir=case))
        owner = attempt.stat()
        result['attempt'] = str(attempt)
        if args.action=='reopen':
            report = editor.native(args.copy,attempt,family,ready/'exchange',ready/'payload',wait=args.wait,
                                   **({'slots':slots} if slots else {}))
            levels = cohort(attempt/'editor',family,ready/'exchange')
            require(levels==record['after'], 'Reopened mesh mismatch')
        else:
            receipt = build(args,spec,master,attempt,origin,before,slots)
            validate(attempt/'pending',receipt,spec,source)
        cold = args.action=='reopen' or (not args.warm and (not args.exchange or bool(spec['edits'])))
        if cold:
            project = (attempt/'editor').lstat()
        # Staging still has a mutable authoring step after Verify. Make the
        # normal final checks at publication, under the same lease and lock.
        def finish():
            workspace.verify(args.copy,seal)
            require(request(args,seal,slots)==(master,spec), 'Reviewed inputs changed during transfer')
            if args.action=='reopen':
                validate(ready,args.receipt,spec,source)
        if not publish:
            finish()
        if args.action=='reopen':
            checked = dict(receipt=args.receipt,verify=report,levels=levels,provenance=origin)
            if publish:
                checked['completion'] = reader_proof(args, seal, slots, family, record, report, attempt, output)
            proof = attempt/'reopen.json'
            write(proof, checked)
            if publish:
                pin, stamp = identity(proof), sha(proof)
            result.update(receipt=args.receipt,status='reopened')
        else:
            require(not os.path.lexists(ready), 'Destination changed during transfer')
            (attempt/'pending').rename(ready)
            result.update(receipt=receipt,status='exported')
        if cold:
            retire_editor(attempt,owner,project)
        if publish:
            # The only authority is this invocation's successful, cold reopen.
            # A saved summary, even if it names a valid prior attempt, cannot
            # substitute for the current read. Keep the case and reader leased.
            def confirm():
                finish()
                if slots:
                    slots.check(args.copy, seal, family.name)
                require(os.path.samestat(owner, attempt.lstat()) and identity(case) == origin['case']
                        and identity(input_path(attempt, 'reopen.json')) == pin and sha(proof) == stamp
                        and digest(read(proof)) == digest(checked)
                        and reader_proof(args, seal, slots, family, record, report, attempt, output)
                            == checked['completion'], 'Changed cold reader evidence')
                require(workspace.source_rights.registered_source(args.copy) == seal
                        and os.path.samestat(os.fstat(lock.fileno()), input_path(case,'request.json').lstat())
                        and read(marker) == spec, 'Changed registered reader or request')
            staged = publish(spec, record, ready, master, slots.files if slots else seal['files'], confirm)
            return dict(staged, attempt=str(attempt), verified=stamp)
        return result


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__,formatter_class=argparse.RawDescriptionHelpFormatter)
    actions = p.add_subparsers(dest='action',required=True)
    for verb in ('inspect','export','recover','reopen'):
        sub = actions.add_parser(verb)
        sub.add_argument('copy',type=Path)
        sub.add_argument('family',help='Registered Blender name with --exchange, or '+
                         ', '.join(editor.FAMILIES|editor.NATIVE))
        sub.set_defaults(warm=False,owner=None)
        for option in ('master','camera','position'):
            sub.add_argument('--'+option,type=Path)
        sub.add_argument('--exchange',type=Path,help='Flat native .bin directory from masters.py export')
        sub.add_argument('--export-proof',type=Path,help='Matching masters.py export --proof JSON')
        sub.add_argument('--draft',type=Path,help='Private additional tiers from masters.py derive, cold only')
        sub.add_argument('--manifest',type=Path,help='Registration JSON beside the original Blender master')
        sub.add_argument('--allow',action='append',default=[],metavar='KEY=ROLE',
                         help='For --exchange: '+', '.join(blend.ATTRIBUTES)+'. Other routes: '+', '.join(ROLES))
        if verb!='inspect':
            sub.add_argument('case',type=Path)
            sub.add_argument('--wait',type=int,default=WAIT,help='Maximum wait per engine phase in seconds')
        if verb in ('export','recover'):
            sub.add_argument('--expect',required=True,help='Reviewed request SHA-256')
            sub.add_argument('--warm',action='store_true',help='Keep a private author Library inside COPY')
            sub.add_argument('--owner',help='Required workspace owner for --warm')
        if verb in ('reopen','recover'):
            sub.add_argument('--receipt',required=verb=='reopen',help='Export receipt SHA-256')
    args = p.parse_args(argv)
    if args.draft:
        require(not any((args.master,args.manifest,args.exchange,args.export_proof,args.warm,
                         args.camera,args.position)), 'Supply only the cold draft and expected edits')
        args.manifest = args.draft/(args.family+'.json')
        args.exchange = args.draft/'bin'
        args.export_proof = args.draft/'proof.json'
    require(bool(args.exchange)==bool(args.export_proof) and (args.exchange or
            (not args.manifest and args.family in editor.FAMILIES|editor.NATIVE)),
            'A registered master requires --exchange DIR --export-proof FILE')
    require(args.copy.is_absolute() and args.copy.resolve()==args.copy and args.copy!=ROOT,
            'Use an absolute sealed source copy')
    require(args.warm==bool(args.owner),'Supply --warm and --owner together')
    with workspace.lease(args.copy,args.owner) as seal:
        return execute(args,seal)


if __name__=='__main__':
    os.umask(0o077)
    try:
        print(json.dumps(main(),indent=2,sort_keys=True))
    except (KeyError,OSError,TypeError,ValueError,struct.error,subprocess.CalledProcessError) as error:
        sys.exit('Transfer held. '+str(error))
