"""Read the registered Blender master and audit the Unity-order exchange before admission."""
import hashlib
import json
import math
from pathlib import Path
import re
import struct

import kit_buffers
import lod
import prefab
from Atlas import mesh_policy
from kit_editor import BlenderMaster, KITS, TOOLS
from workspace import input_path, require, sha, unique

COMMON = dict(position=(0,12), normal=(12,24))
RIGID = dict(COMMON, color=(24,28), uv0=(28,44))
WALKER = dict(COMMON, color=(24,40), uv0=(40,56), uv1=(56,72), uv2=(72,88))
ATTRIBUTES = (*WALKER, 'indices')


def file(path):
    require(path and path.is_absolute() and input_path(path.parent,path.name).is_file() and path.stat().st_size,
            f'Expected an absolute, regular input: {path}')
    return path


def registration(args, seal, bins):
    """Check the original registration, the selected master and the exporter's file list."""
    name, source = args.family, args.copy
    require(re.fullmatch(r'[A-Za-z][A-Za-z0-9_]*',name) and not mesh_policy.retired(name)
            and name not in ('Heavy','HeavyCU','HeavyFS','Cutwater','CutwaterGlass'),
            'Use a registered kit name. Heavy and Cutwater have dedicated writers.')
    manifest = file(args.manifest or source/TOOLS/'Blender/Masters'/(name+'.json'))
    require(manifest.name==name+'.json', 'Wrong master manifest')
    info = json.loads(manifest.read_bytes(),object_pairs_hook=unique)
    require(isinstance(info,dict) and set(info)=={'version','name','levels','inputs','blend_sha256'} and
            type(info.get('version')) is int and info['version']==1 and
            info.get('name')==name, 'Wrong Blender master registration')
    levels = info.get('levels')
    require(isinstance(levels,list) and levels and all(isinstance(k,str) and
            re.fullmatch(r'[A-Za-z0-9_]+_LOD\d+',k) and not mesh_policy.retired(k,mesh=True)
            for k in levels) and levels==sorted(set(levels)), 'Empty, invalid, reordered or duplicate master levels')

    # Check the actual owning prefab, including both groups of the towers
    # and CampusBogie. The two walkers have no prefab.
    paths = {KITS+k+'.asset' for k in levels}
    related = set()
    catalogue = lod.read(source)
    if name in kit_buffers.WALKERS:
        require(tuple(levels)==catalogue.keys(name), 'Wrong walker inventory')
    else:
        paths.add(KITS+name+'.prefab')
        tree = prefab.hierarchy(source/KITS,name)
        require(set(levels)==tree['bindings'].keys(), 'Wrong prefab or incomplete level inventory')
        for key,entry in tree['bindings'].items():
            part,level = key.rsplit('_LOD',1)
            group = entry['lod']
            policy = catalogue.policy(part)
            require(int(level) in catalogue.levels(part) and group['level']==int(level)
                    and group['screenRelativeHeight']==policy['thresholds'][int(level)],
                    'Changed LOD binding '+key)
        valley = Path(KITS).parent
        related.update(str(valley/(m['name']+'.mat')) for b in tree['bindings'].values()
                       for m in b['materials'] if not m.get('builtin'))
        guids = {b['guid'] for b in tree['bindings'].values()}
        guids.add(tree['nodes'][0]['prefab_guid'])
        for assembly in (source/valley/'Assemblies').glob('*.prefab'):
            if guids.intersection(re.findall(r'guid: ([a-f0-9]{32})',assembly.read_text())):
                related.add(str(assembly.relative_to(source)))
    paths |= {p+'.meta' for p in paths}
    require(paths <= seal['files'].keys() and info.get('inputs')=={p:seal['files'][p] for p in paths},
            'Missing, changed or unexpected registered native input')
    baseline = file(manifest.with_suffix('.blend'))
    require(sha(baseline)==info.get('blend_sha256'), 'Changed registered Blender master')
    master = file(args.master or baseline)
    require(master.name==baseline.name, 'Wrong edited master filename')
    edited = sha(master)
    proof = file(args.export_proof)
    exported = json.loads(proof.read_bytes(),object_pairs_hook=unique)
    require(set(bins)=={k+'.bin' for k in levels}, 'Incomplete or extra Blender exchange files')
    require(isinstance(exported,dict) and exported.get('name')==name and exported.get('blend_sha256')==edited and
            exported.get('files')==bins, 'Stale Blender export proof, selected master or exchange')
    for script in ('RidgeBlenderMaster.cs','RidgeVertexLayout.cs'):
        require(TOOLS+'Editor/'+script in seal['files'], 'Missing sealed '+script)
    pins = dict(manifest=sha(manifest),registered=info['blend_sha256'],master=edited,proof=sha(proof))
    return master, pins, dict(levels=levels,inputs=info['inputs'],export=exported,
            bindings={p:seal['files'][p] for x in related for p in (x,x+'.meta')})


def family(spec):
    if 'blender' not in spec:
        return spec['family']
    return BlenderMaster(spec['family'],tuple(spec['blender']['levels']),tuple(sorted(spec['edits'])))


def channels(key, vertices, indices):
    stride = kit_buffers.stride(key)
    fields = WALKER if stride==88 else RIGID
    result = {'indices':hashlib.sha256(indices).hexdigest()}
    for role,(start,end) in fields.items():
        h = hashlib.sha256()
        for off in range(0,len(vertices),stride):
            h.update(vertices[off+start:off+end])
        result[role] = h.hexdigest()
    return result


def check_exchange(folder, spec, native):
    """Compare fields, including all UV and rig data, before reserving an Editor."""
    observed = {}
    for key, old in native.items():
        raw = input_path(folder,key+'.bin').read_bytes()
        require(kit_buffers.digest(raw)==spec['blender']['export']['files'][key+'.bin'],'Changed exchange '+key)
        vertices,indices = kit_buffers.decode(raw,key)
        n = len(vertices)//kit_buffers.stride(key)
        require(all(i<n for i, in struct.iter_unpack('<H',indices)), 'Out-of-range Blender index '+key)
        fields = channels(key,vertices,indices)
        edits = sorted(k for k,h in fields.items() if h!=old['attributes'][k])
        part,level = key.rsplit('_LOD',1)
        segments = spec['lod']['kits'][part].get('parts')
        if segments:
            require('indices' not in edits and len(indices)==2*segments[int(level)]['total'],
                    'Changed movement partition '+key)
        if edits:
            observed[key] = edits
            layout = '<22f' if kit_buffers.stride(key)==88 else '<6f4x4f'
            for v in struct.iter_unpack(layout,vertices):
                require(all(map(math.isfinite,v)) and abs(sum(x*x for x in v[3:6])-1)<.002,
                        'Nonfinite stream or non-unit normal '+key)
    require(observed==spec['edits'], f"Expected edits {spec['edits']}, observed {observed}")
