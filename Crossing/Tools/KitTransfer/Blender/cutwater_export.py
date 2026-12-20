"""Blender 5.3 · export an evaluated Ridge master without editing its source.

Usage in background mode, with an approved .blend already open, after --:
    path/to/empty-directory [--preview] [--review] [--save-source]
Use --author to build the initial editable scene once from cutwater.py.
Opening and exporting the master never runs the source generator.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import math
from pathlib import Path
import re
import sys
import time

import bpy
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'Atlas'))
import mesh_policy
sys.path.insert(0, str(Path(__file__).resolve().parent))
from vertex_channels import CornerUVs, PLATE_PAIRS, check_collections, collection_keys, read_lod

CATALOGUE = read_lod()
PARTS = ("Cutwater", "CutwaterGlass")
KEYS = collection_keys(CATALOGUE, PARTS)
MARKS = {"OriginCheck": (0, 0, 0), "StarboardCheck": (1, 0, 0),
         "BowCheck": (0, 1, 0), "UpCheck": (0, 0, 1)}


def panel_distances(points):
    """Four distances to the boundary in metres, as in ValleyMesh."""
    values = []
    for point in points:
        distances = []
        for j, a in enumerate(points):
            edge = points[(j + 1) % 4] - a
            distances.append((point - a).cross(edge).length / max(edge.length, 1e-9))
        values.append(tuple(distances))
    return values


def checked_collection(name):
    coll = bpy.data.collections.get(name)
    if not coll or not coll.all_objects:
        raise ValueError(f"Missing master collection {name}")
    return coll


def pack(name, graph, work):
    # A reference collection corresponds to one existing native subasset.
    # Bake modifiers on a copy and retain the actual per-corner shading.
    from itertools import chain
    src = checked_collection(name)
    panes = "Glass" in name
    vertices, faces, slots, face_slot, normals, distances = [], [], [], [], [], []
    shaded_quads = 0
    parts = 0
    for original in sorted(mesh_policy.parts(src.all_objects), key=lambda item: item.name):
        if original.type != 'MESH':
            if original.type != 'EMPTY':
                raise ValueError(f"Convert unsupported {original.type} in {name}: {original.name}")
            continue
        parts += 1
        obj = original.evaluated_get(graph)
        transform = obj.matrix_world
        linear = transform.to_3x3()
        reverse = linear.determinant() < 0
        normal = linear.inverted().transposed()
        data = obj.to_mesh(preserve_all_data_layers=True, depsgraph=graph)
        try:
            mesh_policy.check_materials(original.name, data.materials)
            uv = CornerUVs(data)
            splits = {}
            start = len(vertices)
            vertices.extend(transform @ v.co for v in data.vertices)
            edge_table = {}
            if original.get('ridge_edges') and not panes:
                for poly in data.polygons:
                    if poly.loop_total != 4:
                        continue
                    q = [vertices[start + i] for i in poly.vertices]
                    if min((q[(j+1) % 4] - q[j]).length for j in range(4)) < .025:
                        continue
                    edge_table.update(zip(poly.loop_indices, panel_distances(q)))
                    shaded_quads += 1
            data.calc_loop_triangles()
            corners = data.corner_normals
            # Keep the original point order when there is no seam. FBX
            # transports the two distance pairs and split normals per loop.
            def corner(k):
                point = start + data.loops[k].vertex_index
                if not uv.layers:
                    return point
                variants = splits.setdefault(point, {})
                texture = uv.key(k)
                if texture not in variants:
                    variants[texture] = len(vertices) if variants else point
                    if variants[texture] != point:
                        vertices.append(vertices[point].copy())
                return variants[texture]

            for tri in data.loop_triangles:
                mat = obj.material_slots[tri.material_index].material
                if not mat or not re.fullmatch('P_[0-9a-fA-F]{8}_.+', mat.name):
                    raise ValueError(f"Invalid paint slot on {obj.name} {mat}")
                if panes and mat.name[2:4] != '00':
                    raise ValueError("Glazing reserves the alpha byte")
                if mat not in slots:
                    slots.append(mat)
                face_slot.append(slots.index(mat))
                loops = tuple(reversed(tri.loops)) if reverse else tuple(tri.loops)
                ids = tuple(corner(k) for k in loops)
                a, b, c = (vertices[i] for i in ids)
                geom = (b - a).cross(c - a)
                if geom.length < 1e-11:
                    raise ValueError(f"Degenerate triangle in {obj.name}, face {tri.polygon_index}")
                faces.append(ids)
                for k in loops:
                    n = (normal @ corners[k].vector).normalized()
                    if n.length < .999:
                        raise ValueError(f"Invalid normal on {obj.name}")
                    normals.append(n.copy())
                    distances.append(edge_table.get(k, (0., 0., 0., 0.)))
        finally:
            obj.to_mesh_clear()
    if not faces or (not panes and int(name.rsplit('_LOD', 1)[1]) < 2 and not shaded_quads):
        raise ValueError(f"Missing visible parts or measured plates on {name}")
    if any(not math.isfinite(x) for x in chain.from_iterable(vertices)):
        raise ValueError(f"Invalid coordinate in {name}")
    bound = [[round(op(v[axis] for v in vertices), 6) for axis in range(3)]
             for op in (min, max)]
    if any(abs(v.x) > 2.0001 or abs(v.y) > 5.7501 for v in vertices):
        raise ValueError(f"Overhang in {name}, bounds {bound}")
    target = bpy.data.meshes.new(name)
    target.from_pydata(vertices, [], faces)
    if target.validate(verbose=True):
        raise ValueError(f"{name} requires repairs")
    for mat in slots:
        target.materials.append(mat)
    for poly, slot in zip(target.polygons, face_slot, strict=True):
        poly.material_index = slot
        poly.use_smooth = True
    target.normals_split_custom_set(normals)
    for pair, uvname in enumerate(PLATE_PAIRS):
        offset = pair * 2
        layer = target.uv_layers.new(name=uvname, do_init=False)
        flat = [value for d in distances for value in d[offset:offset+2]]
        layer.uv.foreach_set("vector", flat)
    target.update()
    obj = bpy.data.objects.new(name, target)
    work.objects.link(obj)
    if obj.name != name or target.name != name:
        raise ValueError(f"Reserved exact name {name} already in use")
    summary = dict(components=parts, points=len(vertices), triangles=len(faces),
                   panels=shaded_quads, swatches=len(slots), xyz=bound)
    print("RIDGE PAYLOAD", name, summary, flush=True)
    return obj, summary


def export_master(out):
    check_collections(bpy.data.collections, KEYS)
    bpy.ops.object.select_all(action='DESELECT')
    for k in KEYS:
        collection = checked_collection(k)
        collection.hide_viewport = False
        for o in collection.all_objects:
            o.hide_viewport = False
            o.hide_set(False)
    bpy.context.view_layer.update()
    graph = bpy.context.evaluated_depsgraph_get()
    work = bpy.data.collections.new('Evaluated export')
    bpy.context.scene.collection.children.link(work)
    results = {}
    nodes = []
    for k in KEYS:
        ob, results[k] = pack(k, graph, work)
        nodes.append(ob)
    for name, pos in MARKS.items():
        point = bpy.data.objects.new(name, None)
        point.location = pos
        work.objects.link(point)
        nodes.append(point)
    for ob in nodes:
        ob.select_set(True)
    bpy.context.view_layer.objects.active = nodes[0]
    bpy.context.view_layer.update()
    path = out / 'Cutwater.fbx'
    exported = bpy.ops.export_scene.fbx(
        filepath=str(path), check_existing=False, use_selection=True,
        object_types={'EMPTY', 'MESH'}, global_scale=1, apply_unit_scale=True,
        apply_scale_options='FBX_SCALE_UNITS', axis_forward='-Z', axis_up='Y',
        bake_space_transform=False, bake_anim=False, add_leaf_bones=False,
        mesh_smooth_type='OFF', use_mesh_modifiers=False, use_custom_props=False,
        embed_textures=False, path_mode='STRIP')
    if 'FINISHED' not in exported or path.stat().st_size < 8192:
        raise RuntimeError('FBX export did not produce a model')
    (out / 'geometry.json').write_text(json.dumps({
        "blender": bpy.app.version_string, "metresPerUnit": bpy.context.scene.unit_settings.scale_length,
        "payload": results, "axisMarkers": MARKS,
        "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}, indent=2) + '\n')
    return work


def aim(obj, target):
    obj.rotation_euler = (Vector(target) - obj.location).to_track_quat('-Z', 'Y').to_euler()


def preview(folder, work, full):
    """Studio inspection only. The real gun, sea and lighting are Unity checks."""
    scene = bpy.context.scene
    for o in scene.objects:
        o.hide_render = o.name not in KEYS
    scene.render.engine = 'CYCLES'
    scene.cycles.device = 'CPU'
    scene.cycles.samples = 8 if full else 5
    scene.cycles.use_denoising = True
    scene.cycles.max_bounces = 4
    scene.cycles.use_adaptive_sampling = True
    scene.render.resolution_percentage = 100
    scene.render.resolution_x = 1248 if full else 1008
    scene.render.resolution_y = 702 if full else 567
    scene.render.image_settings.file_format = 'PNG'
    scene.render.film_transparent = False
    scene.world = bpy.data.worlds.new('Neutral inspection')
    scene.world.use_nodes = True
    sky = scene.world.node_tree.nodes.get('Background')
    sky.inputs['Color'].default_value = (.32, .40, .55, 1.)
    sky.inputs['Strength'].default_value = .77
    for tag, pos, power, width, height, rgb in (
        ('Key', (6, 4, 10), 2050, 6, 3, (1., .89, .73)),
        ('Left softbox', (-4, -5, 7), 1640, 6, 1.8, (.62, .81, 1.)),
        ('Skylight', (-1, 8, 5.5), 850, 5, 2.5, (.81, .9, 1.)),
        ('Side card', (8.4, -3.9, 1.2), 480, 4, .7, (.96, .97, 1.))):
        data = bpy.data.lights.new(tag, 'AREA')
        data.shape = 'RECTANGLE'
        data.energy = power
        data.size, data.size_y, data.color = width, height, rgb
        lamp = bpy.data.objects.new(tag, data)
        work.objects.link(lamp)
        lamp.location = pos
        aim(lamp, (0, 0, .52))
    bpy.ops.mesh.primitive_plane_add(size=1000, location=(0, 0, -.94))
    floor = bpy.context.object
    mat = bpy.data.materials.new('Studio floor')
    mat.use_nodes = True
    base = mat.node_tree.nodes.get('Principled BSDF')
    base.inputs['Base Color'].default_value = (.055, .076, .105, 1.)
    base.inputs['Roughness'].default_value = .53
    floor.data.materials.append(mat)
    data = bpy.data.cameras.new('Cutwater review')
    camera = bpy.data.objects.new('Cutwater review', data)
    work.objects.link(camera)
    scene.camera = camera
    clay = bpy.data.materials.new('Neutral grey')
    clay.use_nodes = True
    clay.node_tree.nodes.get('Principled BSDF').inputs['Base Color'].default_value = (.32, .36, .40, 1.)
    poses = [('starboard', 0, (18.6, 10.75, 4.91), 61, False)]
    if full:
        poses += [('clay', 0, (18.6, 10.75, 4.91), 61, True),
                  ('stern', 0, (-15, -12, 7), 55, False)]
        for level in range(1, max(map(CATALOGUE.count, PARTS))):
            tag = {1: 'command', 2: 'overview'}.get(level, f'overview-lod{level}')
            poses.append((tag, level, (12, 14, 15.8), 54, False))
    for tag, level, pos, lens, neutral in poses:
        visible = {CATALOGUE.keys(part)[min(level, CATALOGUE.count(part)-1)] for part in PARTS}
        for name in KEYS:
            bpy.data.objects[name].hide_render = name not in visible
        bpy.context.view_layer.material_override = clay if neutral else None
        camera.location = pos
        data.lens = lens
        aim(camera, (0, 0, .64))
        scene.render.filepath = str(folder / (tag + '.png'))
        bpy.ops.render.render(write_still=True)
        print("RIDGE PREVIEW", tag, flush=True)


def main():
    if not bpy.app.background:
        raise RuntimeError('Author this asset in a private background session')
    parser = argparse.ArgumentParser()
    parser.add_argument('out', type=Path)
    parser.add_argument('--author', action='store_true')
    parser.add_argument('--save-source', action='store_true',
                        help='Write a scene-only master to the new output folder')
    parser.add_argument('--preview', action='store_true')
    parser.add_argument('--review', action='store_true')
    args = parser.parse_args(sys.argv[sys.argv.index('--')+1:])
    output = args.out.resolve()
    output.mkdir(parents=True, exist_ok=False)
    started = time.monotonic()
    if args.author:
        if bpy.data.filepath:
            raise RuntimeError('Authoring requires empty factory startup')
        sys.path.insert(0, str(Path(__file__).resolve().parent))
        sys.dont_write_bytecode = True
        import cutwater
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.context.scene.unit_settings.system = 'METRIC'
        cutwater.build(CATALOGUE)
        for key in KEYS:
            group = checked_collection(key)
            group.hide_viewport = group.hide_render = not key.endswith('0')
        bpy.context.scene.name = 'CU-N03 | Cutwater'
        print('RIDGE MASTER', bpy.app.version_string, flush=True)
    elif not bpy.data.filepath:
        raise RuntimeError('Specify the reviewed .blend before --python')
    if abs(bpy.context.scene.unit_settings.scale_length - 1) > 1e-7:
        raise ValueError('Model must be authored in metres')
    if args.author or args.save_source:
        # Keep the editable scene and its dependencies without workspace state,
        # local file-browser history or an author workstation home directory.
        if bpy.data.libraries or bpy.data.texts or bpy.data.images:
            raise ValueError('Cutwater expects a self-contained, untextured scene')
        bpy.data.libraries.write(str(output / 'Cutwater.blend'), {bpy.context.scene},
                                 compress=True)
    work = export_master(output)
    if args.preview or args.review:
        preview(output, work, args.review)
    print('RIDGE COMPLETE', round(time.monotonic()-started, 2), flush=True)


if __name__ == '__main__':
    main()
