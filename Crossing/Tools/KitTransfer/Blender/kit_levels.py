"""Non-destructive Blender detail variants for a registered kit.

An authored tier has no recipe. Generated objects retain one recipe and
hashes of their evaluated input and output so refresh never erases hand edits.
"""
import json

import bpy
import numpy as np

from kit_buffers import HEADER, decode, digest, require, stride

RECIPE = 'ridge_derived'


def validate(target, spec):
    require(isinstance(spec, dict) and {'from'} <= spec.keys() <= {'from', 'omit', 'ratio'},
            'Use from, optional omit and ratio for '+target)
    base, number = target.rsplit('_LOD', 1)
    source = spec['from']
    require(source in {base+'_LOD'+str(i) for i in range(int(number))},
            target+' must follow a more detailed level of the same kit')
    ratio, omit = spec.get('ratio', 1), spec.get('omit', [])
    require(type(ratio) in (float, int) and 0 < ratio <= 1 and isinstance(omit, list)
            and all(isinstance(s, str) and s for s in omit) and len(set(omit)) == len(omit)
            and (ratio < 1 or omit), 'Choose a reduction or distinct component groups for '+target)


def mask(obj, labels):
    omit = np.zeros(len(obj.data.vertices), dtype=bool)
    if labels:
        groups = {obj.vertex_groups[label].index for label in labels if label in obj.vertex_groups}
        require(len(groups) == len(labels), 'Missing component on '+obj.name)
        seen = set()
        for point in obj.data.vertices:
            for g in point.groups:
                if g.group in groups and g.weight > .5:
                    omit[point.index] = True
                    seen.add(g.group)
        require(groups == seen, 'Empty component selection on '+obj.name)
    return omit


def signature(obj, raw, spec):
    # Changing the reduction ratio or parent also invalidates the result
    # when the evaluated source and component mask happen to be identical.
    settings = json.dumps(spec, sort_keys=True, separators=(',', ':')).encode()
    return digest(settings + b'\0' + raw + mask(obj, spec.get('omit', [])).tobytes())


def collapse(values, triangles, ratio):
    """Decimate the temporary surface, carrying attributes from its source faces.

    A point index can be interpolated when an edge collapses. A surviving
    triangle's face ID still names the original three corners.
    """
    vertices = values['point']
    mesh = bpy.data.meshes.new('Working surface')
    mesh.from_pydata(vertices.tolist(), [], triangles.tolist())
    original = mesh.attributes.new('SourceFace', 'INT', 'FACE')
    original.data.foreach_set('value', np.arange(len(triangles), dtype=np.int32))
    work = bpy.data.objects.new('Working surface', mesh)
    bpy.context.scene.collection.objects.link(work)
    try:
        modifier = work.modifiers.new('Simplify', 'DECIMATE')
        modifier.decimate_type = 'COLLAPSE'
        modifier.ratio = ratio
        modifier.use_collapse_triangulate = True
        graph = bpy.context.evaluated_depsgraph_get()
        result = work.evaluated_get(graph).data
        ids = np.empty(len(result.polygons), dtype=np.int32)
        result.attributes['SourceFace'].data.foreach_get('value', ids)
        points = np.empty((len(result.vertices), 3), dtype=np.float32)
        result.vertices.foreach_get('co', points.ravel())
        polygons = np.empty(len(result.loops), dtype=np.int32)
        result.loops.foreach_get('vertex_index', polygons)
        require(len(result.polygons)*3 == len(polygons) and len(polygons), 'Unusable simplification')
        require(ids.min() >= 0 and ids.max() < len(triangles), 'Lost face provenance')
        # Confine the result to the original shape's envelope. The independent
        # Editor import also checks the actual native and swept bounds.
        np.clip(points, vertices.min(axis=0), vertices.max(axis=0), out=points)
        faces = polygons.reshape(-1, 3)
        original = triangles[ids]
        # Copy packed shader lanes from the nearest surviving incident corner.
        # Position interpolation must never invent a material or a rigid link.
        distance = np.sum((points[faces][:, :, None] - vertices[original][:, None])**2, axis=-1)
        best = np.argmin(distance, axis=2)
        corners = np.take_along_axis(original, best, axis=1).ravel()
        candidates = np.argsort(distance.min(axis=2).ravel(), kind='stable')
        index = np.zeros(len(points), dtype=np.int32)
        _, first = np.unique(polygons[candidates], return_index=True)
        selected = candidates[first]
        index[polygons[selected]] = corners[selected]
        updated = values[index].copy()
        updated['point'] = points
        # Preserve each source face's winding convention, even on assets
        # deliberately authored with inward-facing normals.
        v = points[faces]
        cross = np.cross(v[:, 1]-v[:, 0], v[:, 2]-v[:, 0])
        _, unique = np.unique(np.sort(faces, axis=1), axis=0, return_index=True)
        use = np.sort(unique[np.any(cross[unique] != 0, axis=1)])
        cross, faces, original = cross[use], faces[use], original[use]
        src = vertices[original]
        winding = np.cross(src[:, 1]-src[:, 0], src[:, 2]-src[:, 0])
        prior = values['normal'][original].mean(axis=1)
        cross[np.einsum('ij,ij->i', winding, prior) < 0] *= -1
        normals = np.zeros_like(points)
        np.add.at(normals, faces.ravel(), np.repeat(cross, 3, axis=0))
        lengths = np.linalg.norm(normals, axis=1)
        good = lengths > 0
        updated['normal'][good] = normals[good]/lengths[good, None]
        # Sharp folds can make an averaged point normal face away from
        # an incident triangle. Split just those corners at the crease.
        hard = np.einsum('ij,ikj->ik', cross, updated['normal'][faces]) <= 0
        if hard.any():
            separate = updated[faces[hard]].copy()
            n = cross[np.nonzero(hard)[0]]
            separate['normal'] = n/np.linalg.norm(n, axis=1)[:, None]
            faces[hard] = len(updated) + np.arange(len(separate))
            updated = np.concatenate((updated, separate))
        return updated, faces
    finally:
        bpy.data.objects.remove(work, do_unlink=True)
        bpy.data.meshes.remove(mesh)


def simplify(source, payload, spec, schema):
    v, i = decode(payload, source.name)
    values = np.frombuffer(v, schema(source.name))
    faces = np.frombuffer(i, '<u2').reshape(-1, 3)
    hidden = mask(source, spec.get('omit', []))[faces]
    require(np.all(hidden.all(axis=1) == hidden.any(axis=1)),
            'Select complete components. A triangle straddles the drop group.')
    keep = faces[~hidden.all(axis=1)]
    initial = values
    if spec.get('ratio', 1) < 1 and len(keep):
        used, compact = np.unique(keep.ravel(), return_inverse=True)
        values, keep = collapse(values[used], compact.reshape(-1, 3), spec['ratio'])
    points = values['point'][keep]
    cross = np.cross(points[:, 1]-points[:, 0], points[:, 2]-points[:, 0])
    keep = keep[np.any(cross != 0, axis=1)]
    _, unique = np.unique(np.sort(keep, axis=1), axis=0, return_index=True)
    keep = keep[np.sort(unique)]
    require(0 < len(keep) < len(faces), 'Reduction would be empty or identical')
    used, indices = np.unique(keep.ravel(), return_inverse=True)
    result = values[used]
    require(len(result) <= 65535, 'Reduced level exceeds the native vertex count limit')
    if stride(source.name) == 88:
        links = np.column_stack((values['Joint.xy'], values['Joint.zw']))
        original = np.column_stack((initial['Joint.xy'], initial['Joint.zw']))
        require(np.array_equal(np.unique(original, axis=0), np.unique(links[used], axis=0))
                and np.all(links[keep] == links[keep[:, :1]]), 'Simplification loses a moving link')
    return HEADER.pack(len(result), len(indices))+result.tobytes()+indices.astype('<u2').tobytes()


def check(objects, raw, allow_stale=False):
    for key, payload in raw.items():
        obj = objects[key]
        if RECIPE not in obj:
            continue
        record = json.loads(obj[RECIPE])
        spec = record['recipe']
        validate(key, spec)
        require(record['output'] == digest(payload), key+' was hand-edited. Make it an authored override first.')
        parent = spec['from']
        require(allow_stale or record['input'] == signature(objects[parent], raw[parent], spec),
                key+' needs refresh. Use masters.py derive on this edited master.')


def build(before, after, recipes, raw, scene):
    """Keep authored overrides and update generated levels in dependency order."""
    objects = {obj.name: obj for obj in bpy.context.scene.objects}
    incoming = set(after['levels']) - set(before['levels'])
    require(incoming == recipes.keys(), 'Explicit derived tiers must match all newly declared levels')
    check(objects, raw, allow_stale=True)
    for key in after['levels']:
        obj = objects.get(key)
        if obj is not None and RECIPE not in obj:
            continue
        spec = recipes[key] if obj is None else json.loads(obj[RECIPE])['recipe']
        validate(key, spec)
        parent = spec['from']
        source = objects[parent]
        signature_now = signature(source, raw[parent], spec)
        if obj and json.loads(obj[RECIPE])['input'] == signature_now:
            continue
        level = after['bindings'][key]
        blob = simplify(source, raw[parent], spec, scene.schema)
        if obj:
            old = obj.data
            obj.vertex_groups.clear()
            old.name = 'Previous derived surface'
        mesh, values = scene.geometry(key, blob, level)
        if obj:
            obj.data = mesh
            bpy.data.meshes.remove(old)
        else:
            layer = 'LOD '+str(level['lod']['level'])
            group = bpy.data.collections.get(layer)
            if group is None:
                group = bpy.data.collections.new(layer)
                bpy.context.scene.collection.children.link(group)
            obj = bpy.data.objects.new(key, mesh)
            group.objects.link(obj)
            obj.hide_render = True
            obj.hide_set(True)
            obj.lock_location = obj.lock_rotation = obj.lock_scale = (True, True, True)
            obj.rotation_mode = 'QUATERNION'
            obj['ridge_material'] = scene.material_name(level)
            obj['ridge_level'] = level['lod']['level']
            objects[key] = obj
        scene.vertex_groups(obj, values, level)
        obj[RECIPE] = json.dumps(dict(recipe=spec, input=signature_now, output=digest(blob)), sort_keys=True)
        raw[key] = blob
    placed = {}
    for row in after['nodes']:
        obj = objects[row['name']]
        if row['mesh'] in incoming:
            obj.parent = placed.get(row['parent'])
            obj.location, obj.rotation_quaternion, obj.scale = scene.transform(row)
        obj[scene.BIND] = scene.binding_id(row, after['bindings'].get(row['mesh']))
        placed[row['id']] = obj
    return raw
