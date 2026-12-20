"""Run in a fresh scheduled Blender background process via leads.py."""
from pathlib import Path
import json
import sys

import bpy
import numpy as np
from mathutils import Quaternion, Vector

HERE = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path[:0] = [str(HERE), str(HERE.parent), str(HERE.parents[2] / 'Atlas')]
import mesh_policy
import portable
from rfm import Geometry, Part, Rig, decode, require


def axes(values, to_blender):
    """Metres. RFM1 uses (-x, z, -y) from Blender. This reflection reverses winding."""
    moved = values[..., [0, 2, 1]].copy()
    moved[..., 0] *= -1
    moved[..., 1 if to_blender else 2] *= -1
    return moved


def mesh_for(part, paints):
    geom = part.geometry
    samples = geom.samples
    mesh = bpy.data.meshes.new(part.name)
    triangles = np.concatenate([f[:, ::-1] for _, f in geom.groups])
    mesh.from_pydata(axes(samples[0, :, :3], True).tolist(), [], triangles.tolist())
    slots = []
    for i, (slot, faces) in enumerate(geom.groups):
        mesh.materials.append(paints[slot])
        slots.extend([i] * len(faces))
    mesh.polygons.foreach_set('material_index', slots)
    mesh.polygons.foreach_set('use_smooth', [True] * len(slots))
    # Blender compresses custom split normals. The editable point vectors preserve
    # the full float32 stream, also for the alternate Gather normals.
    for index, values in enumerate(samples):
        normals = axes(values[:, 3:], True)
        attr = mesh.attributes.new(f'Normal {index}', 'FLOAT_VECTOR', 'POINT')
        attr.data.foreach_set('vector', normals.ravel())
        if index == 0:
            mesh.normals_split_custom_set_from_vertices(normals.tolist())
    mesh.update()
    return mesh


def rig_object(obj, poses):
    # A rigid link is a global pivot in the game resource. Animate the actual
    # object channels so editing a key changes that link without moving siblings.
    keys = np.empty_like(poses)
    keys[:, :3] = axes(poses[:, :3], True)
    keys[:, 3:] = poses[:, [6, 3, 5, 4]]  # Blender wxyz, conjugated through the reflection
    keys[:, 6] *= -1
    flips = 0
    for i in range(1, len(keys)):
        if np.dot(keys[i - 1, 3:], keys[i, 3:]) < 0:
            keys[i, 3:] *= -1
            flips |= 1 << i
    obj.rotation_mode = 'QUATERNION'
    obj.location = keys[0, :3]
    obj.rotation_quaternion = keys[0, 3:]
    if len(keys) == 1:
        return
    obj['RFM signs'] = flips
    animation = obj.animation_data_create()
    action = bpy.data.actions.new(obj.name)
    slot = action.slots.new(id_type='OBJECT', name=obj.name)
    strip = action.layers.new('Stride').strips.new(type='KEYFRAME')
    bag = strip.channelbag(slot, ensure=True)
    timeline = np.arange(1, len(keys) + 1, dtype='<f4')
    for i, column in enumerate(keys.T):
        path, axis = ('location', i) if i < 3 else ('rotation_quaternion', i - 3)
        curve = bag.fcurves.new(path, index=axis)
        curve.keyframe_points.add(len(keys))
        curve.keyframe_points.foreach_set('co', np.column_stack((timeline, column)).ravel())
        for point in curve.keyframe_points:
            point.interpolation = 'LINEAR'
        curve.update()
    animation.action = action
    animation.action_slot = slot


def save(path):
    require(not path.exists() and not path.is_symlink(), 'Refusing to overwrite a lead master')
    portable.prepare(bpy)
    require(bpy.ops.wm.save_as_mainfile(filepath=str(path), compress=True, copy=True) == {'FINISHED'},
            'Could not save the isolated lead scene')


def frame_master(scene):
    # Factory workspaces use metre-scale default views. Frame the actual rig in
    # material colours, close enough to work on the soles and hinged vanes.
    bpy.context.view_layer.update()
    corners = np.array([obj.matrix_world @ Vector(p) for obj in scene.objects for p in obj.bound_box])
    center = (corners.min(axis=0) + corners.max(axis=0)) / 2
    radius = np.linalg.norm(corners.max(axis=0) - center)
    view = Vector((.6, 1, -.45)).to_track_quat('-Z', 'Y')
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type == 'VIEW_3D':
                space = area.spaces.active
                space.clip_start = .0001
                space.clip_end = 100
                space.overlay.grid_scale = .1
                space.shading.color_type = 'MATERIAL'
                space.region_3d.view_location = center
                space.region_3d.view_distance = radius * 3.5
                space.region_3d.view_rotation = view


def swatch(mat, values=None):
    # Share one linear RGB node between the base and the same-colour glow.
    tree = mat.node_tree
    shader = next(n for n in tree.nodes if n.type == 'BSDF_PRINCIPLED')
    if values is not None:
        r, g, b, metal, rough, glow = values
        color = tree.nodes.new('ShaderNodeRGB')
        color.location = (shader.location.x - 230, shader.location.y)
        color.outputs[0].default_value = mat.diffuse_color = (r, g, b, 1)
        for key in ('Base Color', 'Emission Color'):
            tree.links.new(color.outputs[0], shader.inputs[key])
        shader.inputs['Metallic'].default_value = metal
        shader.inputs['Roughness'].default_value = rough
        shader.inputs['Emission Strength'].default_value = glow
    rgb = shader.inputs['Base Color'].links[0].from_socket
    require(not mat.animation_data and not tree.animation_data and len(tree.nodes) == 3 and
            len(tree.links) == 3 and rgb.node.type == 'RGB' and rgb.default_value[3] == 1 and
            shader.inputs['Emission Color'].links[0].from_socket == rgb and
            shader.outputs[0].links[0].to_node.type == 'OUTPUT_MATERIAL',
            f'{mat.name}: keep the shared RGB and Principled surface')
    return (*rgb.default_value[:3], *(shader.inputs[k].default_value for k in
                                     ('Metallic', 'Roughness', 'Emission Strength')))


def create(source, target):
    rig = decode(source.read_bytes())
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.name = source.stem
    scene.unit_settings.system = 'METRIC'
    scene.unit_settings.scale_length = 1
    scene['RFM stride'] = rig.stride
    scene.frame_start, scene.frame_end = 1, rig.frames
    paints, collections, meshes = [], {}, {}
    for i, (name, values) in enumerate(rig.materials):
        mat = bpy.data.materials.new(name)
        mat['RFM slot'] = i
        swatch(mat, values)
        paints.append(mat)
    for i, (part, owner) in enumerate(zip(rig.parts, rig.links())):
        chain = part.name.split('/')[0]
        if chain not in collections:
            collections[chain] = bpy.data.collections.new(chain)
            scene.collection.children.link(collections[chain])
        if owner == i:
            meshes[i] = mesh_for(part, paints)
        obj = bpy.data.objects.new(part.name, meshes[owner])
        collections[chain].objects.link(obj)
        obj['RFM part'] = i
        if owner == i and len(part.geometry.samples) > 1:
            for j, sample in enumerate(part.geometry.samples):
                key = obj.shape_key_add(name=f'Gather {j}' if j else 'Basis', from_mix=False)
                key.interpolation = 'KEY_LINEAR'
                key.data.foreach_set('co', axes(sample[:, :3], True).ravel())
            obj.data.shape_keys.use_relative = False
            obj.data.shape_keys.eval_time = 0
        rig_object(obj, part.poses)
    scene.frame_set(1)
    frame_master(scene)
    save(target)


def sampled_poses(obj, count):
    require(not obj.parent and not obj.constraints and not obj.modifiers and
            obj.rotation_mode == 'QUATERNION' and tuple(obj.scale) == (1, 1, 1) and
            tuple(obj.delta_location) == (0, 0, 0) and tuple(obj.delta_scale) == (1, 1, 1) and
            tuple(obj.delta_rotation_quaternion) == (1, 0, 0, 0), f'{obj.name}: unsupported transform or modifier')
    keys = np.empty((count, 7), dtype='<f4')
    anim = obj.animation_data
    if count == 1:
        require(anim is None, f'{obj.name}: unexpected April animation')
        keys[0] = [*obj.location, *obj.rotation_quaternion]
    else:
        require(anim and not anim.drivers and not anim.nla_tracks and anim.action and
                len(anim.action.layers) == 1 and len(anim.action.layers[0].strips) == 1,
                f'{obj.name}: missing or layered stride')
        curves = anim.action.layers[0].strips[0].channelbag(anim.action_slot).fcurves
        seen = set()
        for curve in curves:
            path, axis = curve.data_path, curve.array_index
            require(path in ('location', 'rotation_quaternion') and 0 <= axis < (3 if path == 'location' else 4)
                    and not curve.modifiers and not curve.mute and len(curve.keyframe_points) == count
                    and all(p.interpolation == 'LINEAR' for p in curve.keyframe_points),
                    f'{obj.name}: unsupported curve or incomplete stride')
            index = axis if path == 'location' else axis + 3
            points = np.empty((count, 2), dtype='<f4')
            curve.keyframe_points.foreach_get('co', points.ravel())
            require(index not in seen and np.array_equal(points[:, 0], np.arange(1, count + 1)),
                    f'{obj.name}: duplicate or displaced key')
            seen.add(index)
            keys[:, index] = points[:, 1]
        require(len(seen) == 7, f'{obj.name}: missing stride channels')
        signs = obj['RFM signs']
        for i in range(count):
            if signs & (1 << i):
                keys[i, 3:] *= -1
    result = keys[:, [0, 1, 2, 4, 6, 5, 3]].copy()
    result[:, :3] = axes(keys[:, :3], False)
    result[:, 4] *= -1
    return result


def geometry(mesh):
    keys = mesh.shape_keys
    if keys:
        require(not keys.use_relative and not keys.animation_data and len(keys.key_blocks) == 7 and
                all(key.name == (f'Gather {i}' if i else 'Basis') and key.interpolation == 'KEY_LINEAR'
                    and not key.mute and abs(key.frame - 10 * i) < 1e-5 for i, key in enumerate(keys.key_blocks)),
                f'{mesh.name}: expected seven absolute Gather keys')
    points = len(mesh.vertices)
    samples = np.empty((7 if keys else 1, points, 6), dtype='<f4')
    scratch = np.empty((points, 3), dtype='<f4')
    for i, sample in enumerate(samples):
        data = keys.key_blocks[i].data if keys else mesh.vertices
        data.foreach_get('co', scratch.ravel())
        sample[:, :3] = axes(scratch, False)
        attr = mesh.attributes.get(f'Normal {i}')
        require(attr and attr.domain == 'POINT' and attr.data_type == 'FLOAT_VECTOR',
                f'{mesh.name}: missing Normal {i} point vectors')
        attr.data.foreach_get('vector', scratch.ravel())
        sample[:, 3:] = axes(scratch, False)
    require(all(len(p.vertices) == 3 for p in mesh.polygons), f'{mesh.name}: preserve triangulation')
    faces = np.empty((len(mesh.polygons), 3), dtype='<i4')
    mesh.loops.foreach_get('vertex_index', faces.ravel())
    slots = np.empty(len(faces), dtype='<i4')
    mesh.polygons.foreach_get('material_index', slots)
    require(set(slots) == set(range(len(mesh.materials))), f'{mesh.name}: missing or unknown paint slot')
    groups = [(mat['RFM slot'], faces[slots == i, ::-1].copy()) for i, mat in enumerate(mesh.materials)]
    return Geometry(samples, groups)


def collect():
    scene = bpy.context.scene
    require(len(bpy.data.scenes) == 1 and not bpy.data.libraries and not bpy.data.texts and
            not bpy.data.images and not bpy.data.sounds and not bpy.data.movieclips, 'Use a self-contained lead scene')
    require(scene.unit_settings.system == 'METRIC' and scene.unit_settings.scale_length == 1 and
            scene.frame_start == 1 and scene.frame_end in (1, 24), 'Use metres and the original timeline')
    objects = list(scene.objects)
    require(set(objects) == set(bpy.data.objects) and
            all(o.type == 'MESH' and not mesh_policy.figure(o) for o in objects),
            'Only the existing game rig is supported')
    objects.sort(key=lambda o: o['RFM part'])
    data = sorted(bpy.data.materials, key=lambda m: m['RFM slot'])
    require([m['RFM slot'] for m in data] == list(range(len(data))), 'Invalid material slots')
    paints, parts, links, shared = [], [], [], {}
    for mat in data:
        paints.append((mat.name, swatch(mat)))
    for i, obj in enumerate(objects):
        require(obj['RFM part'] == i and len(obj.users_collection) == 1 and
                obj.users_collection[0].name == obj.name.split('/')[0] and
                all(slot.link == 'DATA' for slot in obj.material_slots), f'{obj.name}: binding changed')
        mesh_policy.check_materials(obj.name, obj.data.materials)
        if obj.data not in shared:
            shared[obj.data] = (i, geometry(obj.data))
        owner, geom = shared[obj.data]
        links.append(owner)
        parts.append(Part(obj.name, geom, sampled_poses(obj, scene.frame_end)))
    return Rig(paints, parts, scene['RFM stride']), links


def evaluate(rig):
    """Compare visible evaluated links and folding positions against the export."""
    scene = bpy.context.scene
    objects = [scene.objects[p.name] for p in rig.parts]
    for frame in range(rig.frames):
        scene.frame_set(frame + 1)
        for part, obj in zip(rig.parts, objects):
            x, y, z, qx, qy, qz, qw = part.poses[frame]
            pose = obj.matrix_world
            require((pose.translation - Vector((-x, -z, y))).length < 1e-7 and
                    abs(pose.to_quaternion().dot(Quaternion((qw, qx, qz, -qy)))) > 1 - 1e-6,
                    f'{part.name}: incorrect evaluated pivot at frame {frame + 1}')
    scene.frame_set(1)
    folds = [(obj, p.geometry.samples) for obj, p in zip(objects, rig.parts) if obj.data.shape_keys]
    for index in range(7 if folds else 0):
        for obj, _ in folds:
            keys = obj.data.shape_keys
            keys.eval_time = keys.key_blocks[index].frame
        graph = bpy.context.evaluated_depsgraph_get()
        for obj, samples in folds:
            points = np.empty((len(samples[index]), 3), dtype='<f4')
            obj.evaluated_get(graph).data.vertices.foreach_get('co', points.ravel())
            require(np.allclose(axes(points, False), samples[index, :, :3], atol=1e-7, rtol=0),
                    f'{obj.name}: incorrect evaluated Gather {index}')
    for obj, _ in folds:
        obj.data.shape_keys.eval_time = 0
    return dict(pivots=len(objects) * rig.frames, folds=len(folds) * 7)


def exercise(destination, links):
    """A disposable edited copy, for a separate process to reopen and verify."""
    objects = sorted(bpy.context.scene.objects, key=lambda o: o['RFM part'])
    shared = next(i for i in links if links.count(i) > 1)
    for point in objects[shared].data.vertices:
        point.co.x += .000125
    obj = objects[0]
    if obj.animation_data:
        anim = obj.animation_data
        curves = anim.action.layers[0].strips[0].channelbag(anim.action_slot).fcurves
        curve = curves.find('location', index=2)
        curve.keyframe_points[1].co.y += .000125
        curve.update()
        vane = next(o for o in objects if o.data.shape_keys)
        for point in vane.data.shape_keys.key_blocks['Gather 5'].data:
            point.co.z += .000125
    else:
        obj.location.z += .000125
    paint = next(m for m in bpy.data.materials if m['RFM slot'] == 0)
    shader = next(n for n in paint.node_tree.nodes if n.type == 'BSDF_PRINCIPLED')
    shader.inputs['Roughness'].default_value += .01
    save(destination)


def main():
    require(bpy.app.background, 'Use scheduled background Blender')
    mode, source, destination = sys.argv[sys.argv.index('--') + 1:]
    source, destination = Path(source), Path(destination)
    if mode == 'create':
        create(source, destination)
        return
    require(mode in ('export', 'exercise') and Path(bpy.data.filepath).resolve() == source.resolve(),
            'Wrong master loaded')
    rig, links = collect()
    with destination.open('xb') as out:
        out.write(rig.encode())
    summary = dict(links=links, blender=bpy.app.version_string, name=bpy.context.scene.name)
    if mode == 'exercise':
        summary['evaluated'] = evaluate(rig)
    with destination.with_suffix('.json').open('x') as out:
        json.dump(summary, out)
    if mode == 'exercise':
        trial = destination.parent / 'trial'
        trial.mkdir(mode=0o700)
        exercise(trial / source.name, links)


if __name__ == '__main__':
    main()
