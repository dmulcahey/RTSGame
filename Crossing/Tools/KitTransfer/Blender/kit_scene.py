"""Editable native kit scenes. Called only by masters.py in an isolated Blender."""
import json
from pathlib import Path
import sys

import bpy
from mathutils import Quaternion, Vector
import numpy as np

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parents[1]/'Atlas')]
import mesh_policy
import portable
import kit_levels
from kit_buffers import HEADER, decode, digest, require, stride

AXES = [0, 2, 1]  # Reflect Y/Z, reversing the triangle order below.
PAINT = 'RidgePaint'
NORMAL = 'RidgeNormal'
LOOSE = 'Loose.'
BIND = 'ridge_binding'


def schema(key):
    wide = stride(key) == 88
    names = ('Joint', 'Surface', 'Detail') if wide else ('Packed',)
    return np.dtype([('point', '<f4', 3), ('normal', '<f4', 3),
                     ('paint', '<f4' if wide else 'u1', 4)]+[
                        (field, '<f4', 2) for name in names for field in (name+'.xy', name+'.zw')])


def material_name(binding):
    entry, = binding['materials']
    return entry.get('name', 'Unity Default')


def paint_material(label):
    material = bpy.data.materials.get(label)
    if material is None:
        material = bpy.data.materials.new(label)
        material.use_nodes = True
        nodes = material.node_tree.nodes
        shader = nodes.get('Principled BSDF')
        source = nodes.new("ShaderNodeVertexColor")
        source.layer_name = PAINT
        source.location = (-360, 280)
        material.node_tree.links.new(source.outputs['Color'], shader.inputs['Base Color'])
        if label == 'RidgeGlass':
            shader.inputs['Metallic'].default_value = .42
            shader.inputs['Roughness'].default_value = .12
    return material


def put(items, field, values):
    items.foreach_set(field, np.ascontiguousarray(values).ravel())


def take(items, field, count, dtype=np.float32):
    out = np.empty((len(items), count), dtype=dtype)
    items.foreach_get(field, out.ravel())
    return out


def vertex_groups(obj, values, binding):
    """Convenience selections only. The actual channels remain editable on the mesh."""
    if 'parts' in binding:
        indices = take(obj.data.loops, 'vertex_index', 1, np.int32).ravel()
        assigned = np.zeros(len(indices), dtype=np.int32)
        for label, ranges in binding['parts'].items():
            ids = np.unique(np.concatenate([indices[a:b] for a, b in ranges]))
            obj.vertex_groups.new(name=label).add(ids.tolist(), 1, 'REPLACE')
            for a, b in ranges:
                require(0 <= a <= b <= len(indices) and a%3 == b%3 == 0, 'Invalid part '+label)
                assigned[a:b] += 1
        require(np.all(assigned == 1), 'Incomplete rigid partitions')
    if 'Joint.xy' in values.dtype.names:
        joints = np.column_stack((values['Joint.xy'], values['Joint.zw'][:, 0]))
        for joint in np.unique(joints, axis=0):
            group = obj.vertex_groups.new(name='Link '+' '.join(f'{x:g}' for x in joint))
            group.add(np.flatnonzero(np.all(joints == joint, axis=1)).tolist(), 1, 'REPLACE')
    else:
        # Primary paint selections, including material signals stored in alpha.
        colors, counts = np.unique(values['paint'].view('<u4').ravel(), return_counts=True)
        for index in np.argsort(-counts, kind='stable')[:16]:
            code = colors[index]
            group = obj.vertex_groups.new(name='Paint '+code.tobytes().hex().upper())
            group.add(np.flatnonzero(values['paint'].view('<u4').ravel() == code).tolist(), 1, 'REPLACE')


def geometry(key, payload, binding):
    verts, indices = decode(payload, key)
    values = np.frombuffer(verts, schema(key))
    order = np.frombuffer(indices, '<u2').reshape(-1, 3)[:, AXES].astype(np.int32).ravel()
    require(order.max() < len(values), key+' invalid triangle')
    mesh = bpy.data.meshes.new(key)
    mesh.vertices.add(len(values))
    points = values['point'][:, AXES]
    put(mesh.vertices, 'co', points)
    mesh.loops.add(len(order))
    put(mesh.loops, 'vertex_index', order)
    mesh.polygons.add(len(order)//3)
    put(mesh.polygons, 'loop_start', np.arange(0, len(order), 3, dtype=np.int32))
    mesh.update(calc_edges=True)
    mesh['ridge_shape'] = shape_id(points, order)
    put(mesh.polygons, 'use_smooth', np.ones(len(mesh.polygons), dtype=bool))
    normals = values['normal'][:, AXES]
    # Custom split normals quantize. Preserve their editable full-precision source.
    put(mesh.attributes.new(NORMAL, 'FLOAT_VECTOR', 'POINT').data, 'vector', normals)
    mesh.normals_split_custom_set_from_vertices(normals.tolist())
    color = values['paint']
    if stride(key) == 44:
        color = color.astype(np.float32)/np.float32(255)
    put(mesh.color_attributes.new(PAINT, 'FLOAT_COLOR', 'POINT').data, 'color', color)
    mesh.color_attributes.active_color = mesh.color_attributes[PAINT]
    loose = np.bincount(order, minlength=len(values)) == 0
    for lane in values.dtype.names[3:]:
        uv = mesh.uv_layers.new(name=lane, do_init=False)
        put(uv.uv, 'vector', values[lane][order])
        # UV layers have no entry for an isolated point. Retain those values by point.
        if loose.any():
            extra = mesh.attributes.new(LOOSE+lane, 'FLOAT2', 'POINT')
            put(extra.data, 'vector', np.where(loose[:, None], values[lane], np.float32(0)))
    mesh.materials.append(paint_material(material_name(binding)))
    mesh.update()
    return mesh, values


def shape_id(points, order):
    return digest(points.tobytes()+order.tobytes())


def transform(row):
    x, y, z, w = row['rotation']
    return (Vector([row['position'][i] for i in AXES]), Quaternion((w, -x, -z, -y)),
            Vector([row['scale'][i] for i in AXES]))


def binding_id(row, binding):
    return digest(json.dumps([row, binding], sort_keys=True, separators=(',', ':')).encode())


def scene_setup(visible):
    # Open on the actual subject, with the live linear vertex paint visible.
    bpy.context.view_layer.update()
    bounds = [obj.matrix_world @ Vector(point) for obj in visible for point in obj.bound_box]
    low, high = (Vector([fn(c[i] for c in bounds) for i in range(3)]) for fn in (min, max))
    diameter = max(.05, (high-low).length)
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type != 'VIEW_3D':
                continue
            view = area.spaces.active
            view.overlay.show_extras = False
            view.overlay.show_relationship_lines = False
            view.overlay.show_floor = False
            view.overlay.show_axis_x = view.overlay.show_axis_y = False
            view.shading.type = 'SOLID'
            view.shading.color_type = 'VERTEX'
            view.shading.show_cavity = True
            rv = view.region_3d
            rv.view_location = (high+low)/2
            rv.view_distance = diameter * 1.33
            rv.view_rotation = Vector((-.84, 1.4, -.72)).to_track_quat('-Z', 'Y')
            view.clip_start = min(.01, diameter*.002)
            view.clip_end = max(1000, diameter*8)
    bpy.context.view_layer.objects.active = visible[0]


def create(plan, src, out):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.context.preferences.filepaths.save_version = 0
    scene = bpy.context.scene
    scene.name = plan['name']
    scene.unit_settings.system = 'METRIC'
    scene.unit_settings.scale_length = 1
    scene['ridge_format'] = 1
    groups, placed, visible = {}, {}, []
    for row in plan['nodes']:
        key = row['mesh']
        binding = plan['bindings'].get(key)
        if key:
            layer = 'LOD '+str(binding['lod']['level'])
            mesh, values = geometry(key, (src/(key+'.bin')).read_bytes(), binding)
        else:
            layer, mesh = 'Pivots and sockets', None
        obj = bpy.data.objects.new(row['name'], mesh)
        if layer not in groups:
            groups[layer] = bpy.data.collections.new(layer)
            scene.collection.children.link(groups[layer])
        groups[layer].objects.link(obj)
        obj[BIND] = binding_id(row, binding)
        obj.rotation_mode = 'QUATERNION'
        obj.parent = placed.get(row['parent'])
        obj.location, obj.rotation_quaternion, obj.scale = transform(row)
        obj.lock_location = obj.lock_rotation = obj.lock_scale = (True, True, True)
        placed[row['id']] = obj
        if key:
            vertex_groups(obj, values, binding)
            obj['ridge_material'] = material_name(binding)
            obj['ridge_level'] = binding['lod']['level']
            if binding['lod']['level'] == 0:
                visible.append(obj)
            else:
                obj.hide_render = True
                obj.hide_set(True)
        else:
            obj.empty_display_size = .08
            obj.empty_display_type = 'ARROWS'
    require(visible and len(placed) == len(plan['nodes']), 'Incomplete assembly')
    scene_setup(visible)
    dest = out/(plan['name']+'.blend')
    require(not dest.exists(), 'Destination exists')
    portable.prepare(bpy)
    result = bpy.ops.wm.save_as_mainfile(filepath=str(dest), compress=True, relative_remap=False)
    require(result == {'FINISHED'}, 'Cannot save '+str(dest))

def attribute(mesh, name, domain, kind):
    field = mesh.attributes.get(name)
    require(field and field.domain == domain and field.data_type == kind,
            mesh.name+' missing '+domain+' '+kind+' attribute '+name)
    return field.data


def read_geometry(mesh, mode):
    """Reconstruct actual Unity input from editable Blender data, including loose points."""
    key = mesh.name
    n = len(mesh.vertices)
    order = take(mesh.loops, 'vertex_index', 1, np.int32).ravel()
    require(0 < n <= 65535 and len(order) and len(order) == len(mesh.polygons)*3 and
            np.all(take(mesh.polygons, 'loop_total', 1, np.int32) == 3), key+' triangulate before export')
    require(np.all(take(mesh.polygons, 'material_index', 1, np.int32) == 0), key+' unexpected material index')
    data = np.empty(n, dtype=schema(key))
    points = take(mesh.vertices, 'co', 3)
    data['point'] = points[:, AXES]
    shape = shape_id(points, order)
    changed = shape != mesh.get('ridge_shape')
    require(mode != 'auto' or not changed,
            key+' geometry changed. Choose --normals authored or --normals geometry explicitly.')
    authored = attribute(mesh, NORMAL, 'POINT', 'FLOAT_VECTOR')
    loose = np.bincount(order, minlength=n) == 0
    if mode == 'geometry' and changed:
        normals = take(mesh.vertices, 'normal', 3)
        normals[loose] = take(authored, 'vector', 3)[loose]
        put(authored, 'vector', normals)
    else:
        normals = take(authored, 'vector', 3)
    require(np.all(np.abs(np.sum(normals*normals, axis=1)-1) < .002), key+' non-unit normals')
    if changed:
        # Only derive saves its working copy. Preserve the accepted full
        # precision vectors and a useful starting point for the next edit.
        mesh.normals_split_custom_set_from_vertices(normals.tolist())
        mesh['ridge_shape'] = shape
    data['normal'] = normals[:, AXES]
    colors = take(attribute(mesh, PAINT, 'POINT', 'FLOAT_COLOR'), 'color', 4)
    if stride(key) == 44:
        require(np.all((colors >= 0) & (colors <= 1)), key+' paint outside UNorm range')
        colors = np.rint(colors*255).astype(np.uint8)
    data['paint'] = colors
    names = data.dtype.names[3:]
    require({layer.name for layer in mesh.uv_layers} == set(names), key+' unexpected UV layer inventory')
    for lane in names:
        uv = take(attribute(mesh, lane, 'CORNER', 'FLOAT2'), 'vector', 2)
        data[lane][order] = uv
        require(data[lane][order].tobytes() == uv.tobytes(),
                key+' split points at the '+lane+' seam before export')
        if loose.any():
            extra = attribute(mesh, LOOSE+lane, 'POINT', 'FLOAT2')
            data[lane][loose] = take(extra, 'vector', 2)[loose]
    require(all(np.isfinite(data[field]).all() for field in data.dtype.names), key+' nonfinite channel')
    indices = order.reshape(-1, 3)[:, AXES].astype('<u2')
    return HEADER.pack(n, len(order))+data.tobytes()+indices.tobytes()


def read_objects(plan, master, mode):
    bpy.ops.wm.open_mainfile(filepath=str(master), load_ui=False, use_scripts=False)
    scene = bpy.context.scene
    require(scene.name == plan['name'] and scene.get('ridge_format') == 1 and
            scene.unit_settings.scale_length == 1 and len(bpy.data.scenes) == 1 and
            not bpy.data.libraries and not bpy.data.texts and not bpy.data.actions,
            'Unexpected scene, scale, library, script or animation')
    objects = {o.name: o for o in mesh_policy.parts(scene.objects)}
    require(len(objects) == len(bpy.data.objects) == len(plan['nodes']) and
            set(objects) == {r['name'] for r in plan['nodes']} and
            {mesh.name for mesh in bpy.data.meshes} == set(plan['bindings']),
            'Changed assembly, static figure or unexpected geometry')
    placed, raw = {}, {}
    for row in plan['nodes']:
        name, key = row['name'], row['mesh']
        obj = objects[name]
        binding = plan['bindings'].get(key)
        require(obj.get(BIND) == binding_id(row, binding) and obj.parent == placed.get(row['parent'])
                and obj.type == ('MESH' if key else 'EMPTY') and obj.instance_type == 'NONE'
                and not obj.constraints and not obj.modifiers and not obj.animation_data,
                name+' changed pivot, hierarchy, link or modifier. Apply geometry edits to the mesh.')
        position, orientation, scale = transform(row)
        from mathutils import Matrix
        matrix = Matrix.LocRotScale(position, orientation, scale)
        require(obj.matrix_parent_inverse == Matrix.Identity(4) and
                max(abs(x-y) for a, b in zip(obj.matrix_basis, matrix) for x, y in zip(a, b)) <= 1e-6,
                name+' changed transform. Preserve attachments and edit in mesh space.')
        placed[row['id']] = obj
        if key:
            mesh = obj.data
            require(mesh.name == key and not mesh.shape_keys and mesh.users == 1 and
                    len(obj.material_slots) == 1 and obj.material_slots[0].material and
                    obj.material_slots[0].material.name == material_name(binding) and
                    obj.get('ridge_level') == binding['lod']['level'], key+' changed material or mesh binding')
            raw[key] = read_geometry(mesh, mode)
    return objects, raw


def export(plan, master, out, mode):
    objects, raw = read_objects(plan, master, mode)
    kit_levels.check(objects, raw)
    for key, blob in raw.items():
        with (out/(key+'.bin')).open('xb') as stream:
            stream.write(blob)


def derive(plan, out):
    before = plan['previous']
    _, raw = read_objects(before, Path(before['file']), plan['normals'])
    kit_levels.build(before, plan, plan['generate'], raw, sys.modules[__name__])
    bpy.context.preferences.filepaths.save_version = 0
    portable.prepare(bpy)
    output = out/(plan['name']+'.blend')
    require(not output.exists(), 'Private master already exists')
    result = bpy.ops.wm.save_as_mainfile(filepath=str(output), compress=True, relative_remap=False)
    require(result == {'FINISHED'}, 'Cannot save '+str(output))


def run(batch):
    for plan in batch['assemblies']:
        try:
            out = Path(batch['out'])
            if batch['action'] == 'extract':
                create(plan, Path(batch['input']), out)
            elif batch['action'] == 'derive':
                derive(plan, out)
            else:
                export(plan, Path(plan['file']), out, batch['normals'])
        except Exception as exc:
            raise ValueError(plan['name']+' '+str(exc)) from exc


if __name__ == '__main__':
    run(json.loads(Path(sys.argv[sys.argv.index('--')+1]).read_text()))
