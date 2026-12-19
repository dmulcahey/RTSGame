"""Inspect or reproduce a reviewed kit in disposable copies. No checkout writes or visual verdicts.

inspect COPY FAMILY [inputs]                              # read-only. Save request SHA externally
export COPY FAMILY CASE --expect SHA [inputs]             # CASE must be new
recover COPY FAMILY CASE --expect SHA [inputs]            # preserve interrupted attempt, retry
reopen COPY FAMILY CASE --receipt SHA [inputs]            # fresh COPY of the same inputs

COPY is a sealed workspace.py export. Use absolute, private paths and the same inputs each time.
Run from the Git root with Crossing/Tools/python.sh --atlas. See TRANSFER.md for controls.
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
import workspace
import toolchain
from workspace import require, sha, input_path

ROLES = ('geometry', 'material', 'rig', 'bounds')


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


def changes(family, selections):
    result = {}
    for item in selections:
        key, sep, role = item.partition('=')
        require(key in editor.keys(family) and sep and role in ROLES and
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

    require(one(r'  m_Name: (\w+)')==key and one(r'--- !u!43 &(\d+)')=='4300000' and
            one(r'  mainObjectFileID: (\d+)', meta.read_text())=='4300000', 'Invalid identity '+key)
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

    bounds = re.findall(r'^ +m_(?:Center|Extent): (\{.*\})$', data, re.M)
    require(len(bounds)==4, 'Invalid bounds '+key)
    return dict(sha256=sha(asset), metadata=sha(meta), guid=one(r'guid: ([a-f0-9]{32})', meta.read_text()),
                local_id=4300000, vertices=n, triangles=count//3, bounds=bounds,
                geometry=digest([channel((0,24)),hashlib.sha256(indices).hexdigest()]),
                material=channel((24,40),(56,88)) if family=='Heavy' else channel((24,44)),
                rig=channel((40,56)) if family=='Heavy' else None)


def cohort(root, family, exchange=None):
    levels = {k:native_mesh(root,k,family,exchange) for k in editor.keys(family)}
    require(len({m['guid'] for m in levels.values()})==len(levels), 'Duplicate mesh identity')
    return levels


def difference(before, after, expected):
    require(before.keys()==after.keys(), 'Missing or unexpected native tier')
    actual = {}
    for key, old in before.items():
        new = after[key]
        require(all(old[field]==new[field] for field in ('metadata','guid','local_id')), 'Identity changed '+key)
        roles = sorted(name for name in ROLES if old[name]!=new[name])
        require(bool(roles)==(old['sha256']!=new['sha256']), 'Unexplained serialized difference '+key)
        if roles:
            actual[key] = roles
    require(actual==expected, f'Expected edits {expected}, observed {actual}')
    return actual


def exchange_files(folder, family):
    manifest = archive_files(folder)
    names = editor.keys(family)
    if family=='Cutwater':
        require(set(manifest)=={'Cutwater.fbx','geometry.json'}, 'Wrong Cutwater exchange')
        info = read(folder/'geometry.json')
        require(info['sha256']==manifest['Cutwater.fbx'] and set(info['payload'])==set(names)
                and info['metresPerUnit']==1, 'Incomplete or stale Cutwater source')
    else:
        expected = {k+s for k in names for s in ('.bin','.bounds.json','.png')}
        expected.update(k+'_back.png' for k in names if k.endswith('0'))
        require(set(manifest)==expected, 'Incomplete or unexpected Heavy exchange')
        for k in names:
            info = read(folder/(k+'.bounds.json'))
            require(info['key']==k and info['sha256']==manifest[k+'.bin'], 'Stale bounds '+k)
    return manifest


def request(args, seal):
    family = args.family
    master = args.master or args.copy/f'Crossing/Tools/KitTransfer/Blender/{family}.blend'
    require(master.name==family+'.blend', 'Wrong master filename')
    require(bool(args.camera)==bool(args.position), 'Supply camera and position together')
    inputs = {family:master}
    if args.camera:
        inputs.update(camera=args.camera,position=args.position)
    pins = {}
    for name, path in inputs.items():
        require(path.is_absolute() and path.is_file() and path.stat().st_size and
                input_path(path.parent,path.name)==path, 'Use an absolute regular input '+name)
        pins[name] = sha(path)
    return master, dict(version=1, family=family, revision=seal['revision'], files=digest(seal['files']),
                        inputs=pins, edits=changes(family,args.allow),
                        adapter={p.name:sha(p) for p in [Path(__file__),Path(editor.__file__),
                            Path(workspace.__file__),Path(background.__file__),Path(isolation.__file__),
                            ROOT/"benchmark/isolation_sensors.py"]})


def build(args, spec, master, attempt):
    pending = attempt/'pending'
    pending.mkdir()
    exchange = pending/'exchange'
    payload = pending/'payload'
    payload.mkdir()
    source, family = args.copy, args.family
    before = cohort(source,family)
    script = source/'Crossing/Tools/KitTransfer/Blender'/(family.lower()+'_export.py')
    with background.command(script,exchange,source=master) as cmd, (attempt/'Blender.log').open('xb') as log:
        with editor.phase('blender',attempt,args.wait):
            require(sha(master) == spec['inputs'][family], 'Master changed while queued')
            env = os.environ.copy()
            env.pop('ATLAS_MOTION_CAPTURE',None)
            isolation.command(background.scheduled(cmd),env=env,stdout=log,stderr=subprocess.STDOUT,check=True)
    manifest = exchange_files(exchange,family)
    evidence = editor.native(source,attempt,family,exchange,wait=args.wait)
    require(exchange_files(exchange,family)==manifest, 'Writer changed its exchange')
    after = cohort(attempt/'editor',family,exchange)
    changed = difference(before,after,spec['edits'])
    for key in changed:
        shutil.copyfile(attempt/'editor'/(editor.KITS+key+'.asset'),payload/(key+'.asset'))
    record = dict(request=spec, before=before, after=after, exchange=manifest, export=evidence)
    write(pending/'receipt.json',record)
    return sha(pending/'receipt.json')


def validate(ready, expected, spec):
    require(ready.resolve()==ready and {p.name for p in ready.iterdir()}=={'exchange','payload','receipt.json'},
            'Incomplete, indirect or contaminated receipt')
    receipt = input_path(ready,'receipt.json')
    require(sha(receipt)==expected, 'Wrong receipt digest')
    record = read(receipt)
    require(set(record)=={'request','before','after','exchange','export'} and record['request']==spec,
            'Stale source, context or unexpected verdict')
    require(exchange_files(ready/'exchange',spec['family'])==record['exchange'], 'Changed exchange')
    selected = difference(record['before'],record['after'],spec['edits'])
    require(archive_files(ready/'payload')=={key+'.asset':record['after'][key]['sha256'] for key in selected},
            'Incomplete or unexpected native payload')
    return record


def execute(args, seal):
    source = args.copy
    workspace.verify(source,seal)
    master, spec = request(args,seal)
    result = dict(request=digest(spec),family=args.family)
    if args.action=='inspect':
        return dict(result,inputs=spec,levels=cohort(source,args.family))
    case = args.case
    require(case.is_absolute() and case.resolve()==case and case.name and case.parent.is_dir() and
            not any(case.is_relative_to(base) or base.is_relative_to(case) for base in (ROOT,source,Path.cwd())),
            'Use a private absolute folder outside the source and checkout')
    if args.action!='reopen':
        require(args.expect==result['request'], 'Wrong request digest. Inspect the reviewed inputs again.')
    if args.action=='export':
        case.mkdir(mode=0o700)
        write(case/'request.json',spec)
    require(case.stat().st_uid==os.getuid() and case.stat().st_mode & 0o077==0, 'Unowned case')
    toolchain.scratch(case, master.stat().st_size)
    marker = input_path(case,'request.json')
    with marker.open() as lock:
        fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
        require(read(marker)==spec, 'Different inputs from first attempt')
        ready = case/'ready'
        if args.action=='recover' and os.path.lexists(ready):
            require(args.receipt, 'Already published. Supply --receipt from the completed transfer.')
            validate(ready,args.receipt,spec)
            return dict(result,receipt=args.receipt,status='already complete')
        if args.action=='reopen':
            record = validate(ready,args.receipt,spec)
            require(cohort(source,args.family)==record['before'], 'Source no longer matches review')
        else:
            require(not os.path.lexists(ready), 'Refusing to replace a complete transfer')
        attempt = Path(tempfile.mkdtemp(prefix=args.action+'-',dir=case))
        result['attempt'] = str(attempt)
        if args.action=='reopen':
            report = editor.native(source,attempt,args.family,ready/'exchange',ready/'payload',wait=args.wait)
            levels = cohort(attempt/'editor',args.family,ready/'exchange')
            require(levels==record['after'], 'Reopened mesh mismatch')
            validate(ready,args.receipt,spec)
        else:
            receipt = build(args,spec,master,attempt)
            validate(attempt/'pending',receipt,spec)
        workspace.verify(source,seal)
        require(request(args,seal)[1]==spec, 'Reviewed inputs changed during transfer')
        if args.action=='reopen':
            write(attempt/'reopen.json',dict(receipt=args.receipt,verify=report,levels=levels))
            return dict(result,receipt=args.receipt,status='reopened')
        require(not os.path.lexists(ready), 'Destination changed during transfer')
        (attempt/'pending').rename(ready)
        return dict(result,receipt=receipt,status='exported')


def main(argv=None):
    p = argparse.ArgumentParser(description=__doc__,formatter_class=argparse.RawDescriptionHelpFormatter)
    actions = p.add_subparsers(dest='action',required=True)
    for verb in ('inspect','export','recover','reopen'):
        sub = actions.add_parser(verb)
        sub.add_argument('copy',type=Path)
        sub.add_argument('family',choices=editor.FAMILIES)
        for option in ('master','camera','position'):
            sub.add_argument('--'+option,type=Path)
        sub.add_argument('--allow',action='append',default=[],metavar='KEY=ROLE',
                         help='Exact expected level change. Roles are '+', '.join(ROLES))
        if verb!='inspect':
            sub.add_argument('case',type=Path)
            sub.add_argument('--wait',type=int,default=5400,help='Maximum wait per engine phase in seconds')
        if verb in ('export','recover'):
            sub.add_argument('--expect',required=True,help='Reviewed request SHA-256')
        if verb in ('reopen','recover'):
            sub.add_argument('--receipt',required=verb=='reopen',help='Export receipt SHA-256')
    args = p.parse_args(argv)
    require(args.copy.is_absolute() and args.copy.resolve()==args.copy and args.copy!=ROOT,
            'Use an absolute sealed source copy')
    with workspace.lease(args.copy,None) as seal:
        return execute(args,seal)


if __name__=='__main__':
    os.umask(0o077)
    try:
        print(json.dumps(main(),indent=2,sort_keys=True))
    except (KeyError,OSError,TypeError,ValueError,struct.error,subprocess.CalledProcessError) as error:
        sys.exit('Transfer held. '+str(error))
