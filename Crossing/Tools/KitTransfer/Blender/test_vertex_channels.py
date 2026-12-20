"""Offscreen Blender tests on the two actual masters. No file is saved."""
from pathlib import Path
import subprocess
import sys


def rejected(action, message):
    try:
        action()
    except ValueError as error:
        if message in str(error):
            return
        raise
    raise AssertionError('Expected '+message)


def check_in_blender():
    import bpy
    if not bpy.app.background or bpy.app.online_access or bpy.context.preferences.filepaths.use_scripts_auto_execute:
        raise RuntimeError('Requires the trusted offline background launcher')
    # Both the full runner and the standalone launcher start with factory
    # defaults. Open the checked-in masters explicitly and release the first
    # scene before testing the second one.
    for family in ('Heavy', 'Cutwater'):
        master = Path(__file__).resolve().with_name(family+'.blend')
        result = bpy.ops.wm.open_mainfile(filepath=str(master), load_ui=False, use_scripts=False)
        if 'FINISHED' not in result or Path(bpy.data.filepath).resolve() != master:
            raise RuntimeError('Did not load '+str(master))
        check_master(family)


def check_master(family):
    import bpy
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from vertex_channels import CornerUVs, DETAIL_UV
    import heavy_export, cutwater_export

    def patch(collection, material, order):
        # Adjacent faces give an unambiguous split witness, independent of the
        # current bevel settings and triangulation on an individual master.
        points = [(0,0,0),(.2,0,0),(.2,.1,0),(0,.1,0)]
        mesh = bpy.data.meshes.new('Corner exercise')
        faces = [[order.index(i) for i in face] for face in ((0,1,2),(0,2,3))]
        mesh.from_pydata([points[i] for i in order], [], faces)
        mesh.materials.append(material)
        ob = bpy.data.objects.new('Corner exercise', mesh)
        ob['link'] = (0,0,0)
        collection.objects.link(ob)
        return ob

    def read(collection):
        bpy.context.view_layer.update()
        graph = bpy.context.evaluated_depsgraph_get()
        if collection.name.startswith('Heavy'):
            verts, ids = heavy_export.pack(collection, graph)
            return len(verts), [verts[i] for i in ids]
        sink = bpy.data.collections.new('Trial')
        target, _ = cutwater_export.pack(collection.name, graph, sink)
        data = target.data
        corners = [(tuple(data.vertices[loop.vertex_index].co), tuple(data.corner_normals[i].vector),
                    tuple(tuple(layer.uv[i].vector) for layer in data.uv_layers))
                   for i,loop in enumerate(data.loops)]
        result = len(data.vertices), corners
        bpy.data.objects.remove(target, do_unlink=True)
        bpy.data.meshes.remove(data)
        bpy.data.collections.remove(sink)
        return result

    def remove(ob):
        data = ob.data
        bpy.data.objects.remove(ob, do_unlink=True)
        bpy.data.meshes.remove(data)

    for name in (tuple(heavy_export.CATALOGUE.keys(key)[-1] for key in ('HeavyCU','HeavyFS')) if family=='Heavy'
                 else ('Cutwater_LOD0',)):
        heavy = name.startswith('Heavy')
        collection = bpy.data.collections[name]
        collection.hide_viewport = False
        bpy.context.view_layer.update()
        control = read(collection)
        material = bpy.data.materials.new('P_00DDEEFF_exercise')
        material['finish'] = 1
        material['light'] = 0
        ob = patch(collection, material, (0,1,2,3))
        baseline = read(collection)
        remove(ob)
        ob = patch(collection, material, (3,1,0,2))
        assert read(collection) == baseline, 'point order leaked into per-corner values'
        unwrap = ob.data.uv_layers.new(name='Texture')
        for point in unwrap.uv:
            point.vector = (.125,.5)
        assert read(collection) == baseline, 'texture replaced native data'
        unwrap.uv[3].vector = (.75,.5)
        split, corners = read(collection)
        assert split == baseline[0]+1 and corners == baseline[1], 'seam changed unrelated data'
        unwrap.name = 'joint' if heavy else 'PlateNear'
        rejected(lambda: read(collection), 'collides')
        unwrap.name = 'Texture'
        if heavy:
            ob['link'] = (0,0)
            rejected(lambda: read(collection), 'truncated')
            ob['link'] = (0,0,0)
            # Rebind the material so the evaluated mesh sees the new
            # custom property on the next view layer update.
            moved = material.copy()
            moved['finish'] = 5
            ob.data.materials[0] = moved
            ob.data.update()
            rejected(lambda: read(collection), 'requires '+DETAIL_UV)
            unwrap.name = DETAIL_UV
            first = read(collection)
            unwrap.uv[3].vector = (.625,.25)
            second = read(collection)
            pairs = [(a,b) for a,b in zip(first[1],second[1],strict=True) if a!=b]
            assert len(pairs)==1 and pairs[0][0][:-2]==pairs[0][1][:-2]
            assert pairs[0][1][-2:]==(.625,.25)
        else:
            ob.data.uv_layers.remove(unwrap)
            ob.data.attributes.new(DETAIL_UV,'FLOAT','POINT')
            rejected(lambda: CornerUVs(ob.data), 'expected a corner UV')
            q = [(0,0,0),(.2,0,0),(.2,.1,0),(0,.1,0)]
            from mathutils import Vector
            distances = cutwater_export.panel_distances(list(map(Vector,q)))
            assert abs(distances[0][1]-.2)<1e-6 and abs(distances[0][2]-.1)<1e-6
        remove(ob)
        assert read(collection) == control, 'control did not recover'
        print('VERTEX PASS',name,'baseline',baseline[0],'split',split,'restored',control[0])


if __name__ == '__main__':
    if 'bpy' in sys.modules:
        check_in_blender()
    else:
        import background
        base = Path(__file__).resolve().parent
        subprocess.run([sys.executable,'-B',base.parents[3]/'benchmark/isolation.py','owned'],check=True)
        with background.command(__file__) as cmd:
            subprocess.run(cmd,check=True)
