"""Revision 1. Omit static people before merging, reject them in finished kits."""
import json
from pathlib import Path
import re


REGISTRY = Path(__file__).with_name('retired-figures.json')
_ids = json.loads(REGISTRY.read_text())
if _ids['schema'] != 1 or not _ids['kits'] or not _ids['masters']:
    raise ValueError('Invalid retired figure registry')
KITS = frozenset(_ids['kits'])
MASTERS = frozenset(_ids['masters'])


def retired(name, *, mesh=False):
    """Exact identities, allowing only native LOD and generated instance suffixes.

    'Freight' and 'Harbor' alone can be valid place or component names.
    Only treat those master IDs as retired on the mesh datablock itself.
    """
    raw = re.sub(r'(?:\[\d+\]|\.\d{3,}|\(Clone\)| \(Instance\))+$', '', name)
    key = re.sub(r'_LOD\d*$', '', raw)
    return key in KITS or (key in MASTERS and (mesh or key != raw))


def _marked(block):
    value = block.get('ridge_static_human', False)
    if type(value) not in (int, bool) or value not in (0, 1):
        raise ValueError(f'{block.name}: ridge_static_human must be a boolean')
    return bool(value)


def figure(obj):
    """Only figure-owned hierarchies and data. Never guess from pose or rig type."""
    node = obj
    while node is not None:
        if _marked(node) or retired(node.name):
            return True
        node = node.parent
    data = obj.data
    if obj.type == 'MESH' and (_marked(data) or retired(data.name, mesh=True)):
        return True
    if any(_marked(c) or retired(c.name) for c in obj.users_collection):
        return True
    instance = obj.instance_collection
    if instance is not None:
        if _marked(instance) or retired(instance.name):
            return True
        if any(figure(child) for child in instance.all_objects):
            raise ValueError(f'{obj.name}: separate static people from the instanced equipment')
    return False


def check_materials(name, materials):
    # A material on its own cannot justify dropping the rest of a mixed part.
    if any(m is not None and (_marked(m) or retired(m.name)) for m in materials):
        raise ValueError(f'{name}: separate static human material before merging')


def parts(objects):
    """Use only in disposable Blender scenes. Hide omitted geometry in previews too."""
    kept = []
    for obj in objects:
        if figure(obj):
            obj.hide_render = True
            print('ATLAS OMIT static human', obj.name)
            continue
        if obj.type == 'MESH':
            check_materials(obj.name, (s.material for s in obj.material_slots))
        kept.append(obj)
    return kept


def requirements(config, omitted, kept):
    """Do not reduce a broad inventory minimum when it also matches equipment."""
    def required(key):
        return (not retired(key) and key not in omitted) or any(n.startswith(key) for n in kept)
    counts = {key: count for key, count in config.get('required_parts', {}).items() if required(key)}
    rules = [rule for rule in config.get('preflight', {}).get('rules', [])
             if required(rule['prefix'])]
    components = {}
    for name, spec in config.get('components', {}).items():
        selectors = {field: [key for key in spec.get(field, []) if required(key)]
                     for field in ('prefixes', 'neighbors')}
        if selectors['prefixes']:
            components[name] = selectors
    return counts, rules, components


def leaked_renderer(renderer):
    """Validate inactive and undrawn assembly members as well as the submitted LOD."""
    return (any(retired(p) for p in renderer['path'].split('/')) or
            retired(renderer.get('mesh', ''), mesh=True) or
            any(retired(m) for m in renderer.get('materials', [])))
