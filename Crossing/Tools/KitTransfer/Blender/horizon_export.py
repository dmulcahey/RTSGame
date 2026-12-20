"""Blender worker for horizons.py. Collapse each district to one draw per tier."""
import json
import sys
from pathlib import Path

import bpy
from mathutils.bvhtree import BVHTree
import numpy as np

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parents[1])]
import kit_levels
import kit_scene as kit
import lod
from kit_buffers import HEADER, decode, require

SCHEMA = kit.schema('Horizon')


def world(obj, mode):
    mesh = obj.data
    require(not kit.mesh_policy.figure(obj) and obj.type == 'MESH' and not obj.modifiers and not mesh.shape_keys and
            not obj.constraints and not obj.animation_data and len(mesh.materials) == 1 and
            mesh.materials[0] and mesh.materials[0].name == 'Field works', 'Expected static field geometry on '+obj.name)
    kit.mesh_policy.check_materials(obj.name, mesh.materials)
    vertices, indices = decode(kit.read_geometry(mesh, mode), mesh.name)
    data = np.frombuffer(vertices, SCHEMA).copy()
    require((data['paint'][:, 3] == 0).all(), 'Unexpected light or material override on '+obj.name)
    # Editable linked instances have local origins. Pack world positions once,
    # restoring Unity handedness and scaling the two pairs of edge distances.
    matrix = np.asarray(obj.matrix_world, dtype=np.float64)[kit.AXES]
    basis = matrix[:, kit.AXES]
    scale = np.linalg.norm(basis[:, 0])
    rotation = basis / scale if scale else basis
    require(np.linalg.det(rotation) > 0 and np.allclose(rotation.T @ rotation, np.eye(3), atol=1e-5),
            'Use positive uniform scale on '+obj.name)
    data['point'] = data['point'] @ basis.T + matrix[:, 3]
    data['normal'] = data['normal'] @ rotation.T
    for lane in ('Packed.xy', 'Packed.zw'):
        data[lane] *= scale
    return data, np.frombuffer(indices, '<u2').reshape(-1, 3)


def join(parts):
    vertices, triangles, start = [], [], 0
    for data, faces in parts:
        vertices.append(data)
        triangles.append(faces.astype(np.int32)+start)
        start += len(data)
    require(0 < start <= 65535, 'District outside native UInt16 range')
    return np.concatenate(vertices), np.concatenate(triangles).astype('<u2')


def encode(values, faces):
    return HEADER.pack(len(values), faces.size)+values.tobytes()+faces.tobytes()


def bake(parts, receivers=None):
    # Short, deterministic sky visibility integral on the full district. Bake
    # into linear vertex paint before deriving the cheaper tier. No AO texture.
    vertices, faces = join(parts.values())
    tree = BVHTree.FromPolygons(vertices['point'].tolist(), faces.tolist(), all_triangles=True)
    t = np.arange(20)
    y = (t+.5)/len(t)
    radius = np.sqrt(1-y*y)
    phi = t*(np.pi*(3-np.sqrt(5)))
    rays = np.column_stack((radius*np.sin(phi), y, radius*np.cos(phi)))
    directions = rays.tolist()
    shaded = 0
    for obj in (parts if receivers is None else receivers):
        data, _ = parts[obj]
        visibility = np.ones(len(data))
        for i, (origin, weights) in enumerate(zip(data['point'] + .04*data['normal'], data['normal'] @ rays.T)):
            weights = weights.clip(min=0)
            if weights.sum() < .01:
                continue
            blocked = 0
            for j in np.flatnonzero(weights):
                hit = tree.ray_cast(origin, directions[j], 28)[3]
                if hit is not None:
                    blocked += weights[j]*(1-hit/28)
            visibility[i] -= .27*blocked/weights.sum()
        shaded += int(np.count_nonzero(visibility < .99))
        paint = data['paint'][:, :3]
        paint[:] = np.rint(paint*visibility[:, None])
    return shaded


def reduce_part(obj, key, level, parts, overrides):
    if (obj, level) in overrides:
        return parts[overrides[obj, level]]
    data, faces = parts[obj]
    if not level:
        return data, faces
    # Higher tiers inherit earlier omissions, with an optional explicit
    # collapse ratio relative to the original, never a previous decimation.
    labels = ['Close'] + ['Drop'+str(i) for i in range(2, level+1)]
    omit = [label for label in labels if label in obj.vertex_groups]
    ratio = obj.get('ridge_ratio' if level == 1 else 'ridge_ratio_'+str(level), 1)
    if not omit and ratio == 1:
        return data, faces
    spec = {'from': key.rsplit('_LOD', 1)[0]+'_LOD0', 'omit': omit, 'ratio': ratio}
    kit_levels.validate(key, spec)
    raw = kit_levels.simplify(obj, encode(data, faces), spec, kit.schema)
    vertices, indices = decode(raw, key)
    return np.frombuffer(vertices, SCHEMA), np.frombuffer(indices, '<u2').reshape(-1, 3)


def export(policy, out, mode):
    scene = bpy.context.scene
    bpy.context.view_layer.update()
    roots = scene.collection.children
    require(set(roots.keys()) == set(policy.kits) and not scene.collection.objects,
            'Expected one top-level collection per district')
    proof = {}
    seen = set()
    for name in policy.kits:
        objects = sorted(roots[name].all_objects, key=lambda o: o.name)
        require(objects and not seen.intersection(objects), 'Use distinct objects for each district')
        seen.update(objects)
        base = {o.name: o for o in objects if 'ridge_replaces' not in o}
        require(base, 'District has no source components')
        overrides = {}
        for obj in objects:
            require(('ridge_level' in obj) == ('ridge_replaces' in obj), 'Incomplete override '+obj.name)
            if obj.name not in base:
                source = base.get(obj['ridge_replaces'])
                level = obj.get('ridge_level')
                require(source and type(level) is int and 0 < level < policy.count(name) and
                        (source, level) not in overrides, 'Invalid artist override '+obj.name)
                overrides[source, level] = obj
        parts = {obj: world(obj, mode) for obj in objects}
        shaded = bake({obj: parts[obj] for obj in base.values()})
        for level in {level for _, level in overrides}:
            visible = {overrides.get((obj, level), obj) for obj in base.values()}
            replacements = [obj for (original, tier), obj in overrides.items() if tier == level]
            bake({obj: parts[obj] for obj in objects if obj in visible}, replacements)
        proof[name] = dict(objects=len(base), meshes=len({o.data for o in base.values()}),
                           overrides=len(overrides), shaded=shaded, levels={})
        previous = None
        for level, key in enumerate(policy.keys(name)):
            output = (reduce_part(obj, key, level, parts, overrides) for obj in base.values())
            data, faces = join(output)
            require(previous is None or len(faces) < previous, 'No reduction for '+key)
            previous = len(faces)
            (out/(key+'.bin')).write_bytes(encode(data, faces))
            proof[name]['levels'][key] = dict(vertices=len(data), triangles=len(faces))
    (out/'result.json').write_text(json.dumps(proof, indent=2))


if __name__ == '__main__':
    source, destination, mode = sys.argv[sys.argv.index('--')+1:]
    export(lod.Catalogue(json.loads(Path(source).read_bytes(), object_pairs_hook=lod.unique)), Path(destination), mode)
