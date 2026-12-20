"""Read the rigid Kit prefab subset in Blender, retaining Unity local coordinates.

Resolve links by serialized ID. Names identify the expected native file but
never determine child order, parentage, renderer membership or socket pose.
"""
import math
from pathlib import Path
import re


_CLASSES = {'1': 'GameObject', '4': 'Transform', '23': 'MeshRenderer',
            '33': 'MeshFilter', '205': 'LODGroup'}
_NULL = '{fileID: 0}'
_HEADER = '%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n'


def _require(ok, message):
    if not ok:
        raise ValueError(message)


def _match(pattern, text):
    match = re.fullmatch(pattern, text)
    _require(match, 'unexpected serialized value ' + repr(text[:100]))
    return match


def _documents(text):
    header, *blocks = re.split(r'^--- ', text, flags=re.M)
    _require(header == _HEADER and blocks, 'invalid prefab header')
    documents = {}
    for block in blocks:
        tag, kind, *lines = block.splitlines()
        code, uid = _match(r'!u!(\d+) &([1-9]\d*)', tag).groups()
        _require(_CLASSES.get(code) == kind[:-1] and kind.endswith(':'), 'unsupported ' + kind)
        _require(uid not in documents, 'duplicate fileID ' + uid)
        fields = {}
        key = None
        for line in lines:
            field = re.fullmatch(r'  (\w+): ?(.*)', line)
            if field:
                key, value = field.groups()
                _require(key not in fields, 'duplicate ' + key)
                fields[key] = value
            else:
                _require(key and line.startswith(('  - ', '    ')), 'unexpected prefab line ' + line)
                fields[key] += '\n' + line
        for key in ('m_CorrespondingSourceObject', 'm_PrefabInstance', 'm_PrefabAsset'):
            _require(fields[key] == _NULL, 'unsupported external prefab link ' + uid)
        documents[uid] = (kind[:-1], fields)
    return documents


def _number(text):
    value = float(text)
    _require(math.isfinite(value), 'non-finite coordinate or LOD')
    return value


def _vector(text, axes='xyz'):
    pattern = r'\{' + ', '.join(axis + r': ([^, }]+)' for axis in axes) + r'\}'
    return [_number(x) for x in _match(pattern, text).groups()]


def _links(text, prefix=''):
    if text == '[]':
        return []
    _require(text.startswith('\n  - '), 'expected link list')
    return [_match(prefix + r'\{fileID: ([1-9]\d*)\}', line)[1]
            for line in text.split('\n  - ')[1:]]


def _reference(text):
    local, guid, kind = _match(r'\{fileID: (\d+), guid: ([0-9a-f]{32}), type: (\d+)\}', text).groups()
    return dict(fileID=int(local), guid=guid, type=int(kind))


def _metadata(path):
    meta = path.with_name(path.name + '.meta').read_text(encoding='utf-8')
    guid, = re.findall(r'^guid: (.*)$', meta, re.M)
    _match('[0-9a-f]{32}', guid)
    if path.suffix != '.prefab':
        local, = re.findall(r'^  mainObjectFileID: (\d+)$', meta, re.M)
        code, kind, expected = ('43', 'Mesh', '4300000') if path.suffix == '.asset' else ('21', 'Material', '2100000')
        with path.open(encoding='utf-8') as stream:
            header = stream.read(1024)
        name = re.search(r'^  m_Name: (.+)$', header, re.M)
        _require(local == expected and header.startswith(f'{_HEADER}--- !u!{code} &{local}\n{kind}:\n')
                 and name and name[1] == path.stem,
                 'native identity mismatch ' + path.name)
    return guid


def _material(kits, text):
    material = _reference(_match(r'\n  - (.+)', text)[1])
    if material == dict(fileID=10303, guid='0000000000000000f000000000000000', type=0):
        return dict(material, builtin=True)
    _require(material['fileID'] == 2100000 and material['type'] == 2, 'unsupported material link')
    matches = [p.with_suffix('') for p in kits.parent.glob('*.mat.meta')
               if 'guid: ' + material['guid'] in p.read_text(encoding='utf-8').splitlines()]
    _require(len(matches) == 1 and _metadata(matches[0]) == material['guid'],
             'missing or ambiguous material ' + material['guid'])
    return dict(material, name=matches[0].stem)


def _levels(group, transform, fields):
    details = dict(group=group, transform=transform, size=_number(fields['m_Size']),
                   reference=_vector(fields['m_LocalReferencePoint']), enabled=int(fields['m_Enabled']),
                   fadeMode=int(fields['m_FadeMode']), animateCrossFading=int(fields['m_AnimateCrossFading']),
                   lastLODIsBillboard=int(fields['m_LastLODIsBillboard']),
                   globalIlluminationLOD=int(fields['m_GlobalIlluminationLOD']))
    first, *levels = fields['m_LODs'].split('\n  - ')
    _require(not first and levels and details['size'] > 0, 'invalid LOD group ' + group)
    previous = math.inf
    for level, block in enumerate(levels):
        height, width, label, *rows = block.splitlines()
        height = _number(_match(r'screenRelativeHeight: (.+)', height)[1])
        width = _number(_match(r'    fadeTransitionWidth: (.+)', width)[1])
        _require(0 <= height <= 1 and height < previous and 0 <= width <= 1, 'invalid LOD threshold')
        _require(label == '    renderers:' and rows, 'missing LOD renderers')
        previous = height
        renderers = [_match(r'    - renderer: \{fileID: ([1-9]\d*)\}', row)[1] for row in rows]
        for index, renderer in enumerate(renderers):
            yield renderer, dict(details, level=level, screenRelativeHeight=height,
                                 fadeTransitionWidth=width, renderers=renderers, index=index)


def _objects(documents):
    """Check reciprocal component links, including empty GameObjects."""
    remaining = {uid for uid, (kind, _) in documents.items() if kind != 'GameObject'}
    for uid, (kind, fields) in documents.items():
        if kind != 'GameObject':
            continue
        parts = {}
        for cid in _links(fields['m_Component'], 'component: '):
            _require(cid in remaining, 'duplicate or missing component ' + cid)
            remaining.remove(cid)
            component, body = documents[cid]
            _require(component not in parts and body['m_GameObject'] == '{fileID: ' + uid + '}',
                     'inconsistent component ' + cid)
            parts[component] = cid
        _require(set(parts) in ({'Transform'}, {'Transform', 'LODGroup'},
                                {'Transform', 'MeshFilter', 'MeshRenderer'}), 'invalid components ' + uid)
        yield uid, fields, parts
    _require(not remaining, 'orphan component')


def _hierarchy(kits, name):
    _match('[A-Za-z0-9_]+', name)
    path = kits / (name + '.prefab')
    prefab_guid = _metadata(path)
    documents = _documents(path.read_text(encoding='utf-8'))
    nodes, children, groups, levels, bindings = {}, {}, {}, {}, {}
    names, guids = set(), {prefab_guid}
    for uid, obj, parts in _objects(documents):
        label = _match('[A-Za-z0-9_ ]+', obj['m_Name'])[0]
        _require(label not in names, 'duplicate object name ' + label)
        names.add(label)
        tid = parts['Transform']
        transform = documents[tid][1]
        parent = _match(r'\{fileID: (\d+)\}', transform['m_Father'])[1]
        children[tid] = _links(transform['m_Children'])
        node = dict(id=tid, name=label, parent=None if parent == '0' else parent, mesh=None,
                    position=_vector(transform['m_LocalPosition']), scale=_vector(transform['m_LocalScale']),
                    rotation=_vector(transform['m_LocalRotation'], 'xyzw'), gameObject=uid,
                    layer=int(obj['m_Layer']), active=int(obj['m_IsActive']))
        nodes[tid] = node
        if 'LODGroup' in parts:
            group = groups[tid] = parts['LODGroup']
            for renderer, level in _levels(group, tid, documents[group][1]):
                _require(renderer not in levels, 'duplicate renderer ' + renderer)
                levels[renderer] = level
        if 'MeshFilter' in parts:
            _match(r'[a-zA-Z0-9_]+_LOD\d+', label)
            mesh = _reference(documents[parts['MeshFilter']][1]['m_Mesh'])
            guid = _metadata(kits / (label + '.asset'))
            _require(guid not in guids and mesh == dict(fileID=4300000, guid=guid, type=2),
                     'mesh identity mismatch ' + label)
            guids.add(guid)
            renderer = parts['MeshRenderer']
            settings = documents[renderer][1]
            _require(settings['m_AdditionalVertexStreams'] == _NULL, 'unsupported external vertex streams')
            node['mesh'] = label
            bindings[label] = dict(mesh, transform=tid, filter=parts['MeshFilter'], renderer=renderer,
                                   materials=[_material(kits, settings['m_Materials'])],
                                   enabled=int(settings['m_Enabled']), castShadows=int(settings['m_CastShadows']),
                                   receiveShadows=int(settings['m_ReceiveShadows']))

    root, = [node for node in nodes.values() if node['parent'] is None]
    _require(root['name'] == name and bindings, 'wrong or empty prefab root')
    root['prefab_guid'] = prefab_guid
    ordered, visited = [], set()

    def visit(tid, parent, group):
        node = nodes[tid]
        _require(tid not in visited and node['parent'] == parent, 'invalid child link ' + tid)
        ordered.append(node)
        visited.add(tid)
        group = groups.get(tid, group)
        if node['mesh']:
            binding = bindings[node['mesh']]
            lod = levels.pop(binding['renderer'])
            _require(lod['group'] == group and node['mesh'].endswith('_LOD' + str(lod['level'])),
                     'wrong LOD ' + node['mesh'])
            binding['lod'] = lod
        for child in children[tid]:
            visit(child, tid, group)

    visit(root['id'], None, None)
    _require(len(visited) == len(nodes) and not levels, 'unreachable transforms or unbound renderers')
    return dict(nodes=ordered, bindings=bindings)


def hierarchy(kits: Path, name: str) -> dict:
    """Return a parent-first tree and ordered LOD/material links. Reject incomplete prefabs."""
    try:
        return _hierarchy(kits, name)
    except (KeyError, OSError, ValueError) as error:
        raise ValueError(f'{name}.prefab: {error}') from error
