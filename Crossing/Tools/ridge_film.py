"""Export the actual articulated Ridge cast from the film builders.

Blender --background --factory-startup --python-exit-code 1 --python Crossing/Tools/ridge_film.py
Writes RFM1 in Unity metres. Bake rigid chain poses and absolute folding shapes
instead of trying to evaluate Blender driver expressions at game runtime.
"""
import io
from math import cos, pi, sin, tau
from pathlib import Path
from struct import pack
import sys

import bpy
from mathutils import Matrix
from mathutils.bvhtree import BVHTree

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'studio/art/zero'))
import assets

OUT = (Path(sys.argv[sys.argv.index('--')+1]) if '--' in sys.argv
       else ROOT / 'Crossing/Assets/Resources/RidgeFilm')
BASIS = Matrix(((-1,0,0), (0,0,1), (0,-1,0)))
STRIDE = .06


def string(s):
    b = s.encode('utf8')
    return pack('<i', len(b)) + b


def material(m):
    nodes = m.node_tree.nodes
    bs = nodes['Principled BSDF'].inputs
    rough = bs['Roughness'].default_value
    rgb = bs['Base Color'].default_value[:3]
    if bs['Roughness'].is_linked:
        bounds = bs['Roughness'].links[0].from_node.inputs
        rough = (bounds['To Min'].default_value + bounds['To Max'].default_value) / 2
    if bs['Base Color'].is_linked:
        ramp = bs['Base Color'].links[0].from_node.color_ramp
        rgb = ramp.evaluate(.50)[:3]
    return string(m.name) + pack('<6f', *rgb, bs['Metallic'].default_value, rough,
                                 bs['Emission Strength'].default_value if max(bs['Emission Color'].default_value[:3]) else 0)



def clearance(objects, ctrl, frame):
    # Test the evaluated leaf and linkage triangles in a common world frame.
    def tree(obj):
        ob = obj.evaluated_get(bpy.context.evaluated_depsgraph_get())
        m = ob.matrix_world
        return BVHTree.FromPolygons([m @ v.co for v in ob.data.vertices],
            [tuple(p.vertices) for p in ob.data.polygons], epsilon=.00005)

    def limb(obj):
        while obj:
            if any(term in obj.name for term in (' hip', 'foot', 'tip')):
                return True
            obj = obj.parent
        return False

    links = [tree(o) for o in objects if limb(o)]
    vanes = [o for o in objects if o.data.shape_keys]
    assert len(vanes) == 4 and links
    for fold in (.075, .18):
        for i in range(1, 5):
            ctrl['fan'+str(i)].rotation_euler.x = 1.32 * fold
        bpy.context.view_layer.update()
        for leaf in vanes:
            foil = tree(leaf)
            if any(link.overlap(foil) for link in links):
                raise ValueError(f'{leaf.name} touches a limb at pose {frame}, gather {fold}')


def poses(ctrl, objects, count):
    frames = {ob: bytearray() for ob in objects}
    rest = {key: ob.location.copy() for key, ob in ctrl.items()}
    for frame in range(count):
        if count > 1:
            phase = frame / count
            for key, offset in [('footFL',0), ('footBR',0), ('footFR',.5), ('footBL',.5)]:
                # Alternating diagonal pairs. Exactly cancel forward travel for
                # the supporting feet, then clear the surface on the return.
                t = (phase + offset) % 1
                swing = max(0, 2*t-1)
                foot = ctrl[key]
                foot.location.y = rest[key].y + STRIDE*(t-.25-swing*swing*(3-2*swing))
                foot.location.z = .012*sin(pi*swing)**2
            ctrl['body'].location.z = rest['body'].z + .0018*sin(2*pi*phase)**2
            for n, sign in [('tipL',1),('tipR',-1)]:
                ctrl[n].location.z = rest[n].z + sign*.004*sin(phase*2*pi)
        bpy.context.view_layer.update()
        if count > 1:
            clearance(objects, ctrl, frame)
        for ob in objects:
            m = ob.matrix_world
            assert max(abs(v-1) for v in m.to_scale()) < 1e-5, ob.name
            q = (BASIS @ m.to_3x3() @ BASIS.transposed()).to_quaternion()
            frames[ob].extend(pack('<7f', *(BASIS @ m.translation), q.x,q.y,q.z,q.w))
    return frames


def mesh(ob, deps, mats):
    obj = ob.evaluated_get(deps)
    data = obj.to_mesh()
    data.calc_loop_triangles()
    indices = {}
    corners = {}
    verts = []
    normals = data.corner_normals
    for tri in (ob.data.loop_triangles if ob.data.shape_keys else data.loop_triangles):
        dest = indices.setdefault(mats.index(ob.data.materials[tri.material_index]), [])
        for loop in reversed(tri.loops):
            vi = data.loops[loop].vertex_index
            n = normals[loop].vector
            # Keep split normals. Foil wrinkles shift at every sample, so
            # keep separate face corners even where a spread rib is flat.
            key = loop if ob.data.shape_keys else (vi, tuple(n))
            if key not in corners:
                corners[key] = len(verts)
                verts.append(pack('<6f', *(BASIS @ data.vertices[vi].co), *(BASIS @ n)))
            dest.append(corners[key])
    obj.to_mesh_clear()
    return b''.join(verts), indices


def ridge_details(name):
    """Atlas 1.0 FS-U06 and CU-P01. Only touch this export's in-memory meshes."""
    seen = set()
    for ob in list(bpy.context.scene.objects):
        if ob.type != 'MESH' or ob.data in seen:
            continue
        data = ob.data
        seen.add(data)
        if name == 'April':
            if 'Pierced blue enamel' in ob.name:
                # Bow the fret into the light and shorten the shadowed throat.
                # Shared hexagon edges use the same displacement on both sides.
                assert len(data.vertices) % 48 == 0
                for v in data.vertices:
                    x, y, z = v.co
                    dome = max(0., 1-(x*x+z*z)/(.0925**2))
                    layer = v.index % 48 // 12
                    v.co.y = y - .006*dome - (.00165 if layer == 3 else 0.)
                for face in data.polygons:
                    face.use_smooth = face.index % 36 >= 12
                for edge in data.edges:
                    a,b = edge.vertices
                    edge.use_edge_sharp = a//12 == b//12
                data.update()
            elif 'Porcelain arch' in ob.name:
                # Round highlights around the two glazed shoulders. Preserve
                # the thin dark gasket and the flat faces of the arch.
                for face in data.polygons:
                    face.use_smooth = face.index//58 in (1,3)
                for edge in data.edges:
                    a,b = edge.vertices
                    edge.use_edge_sharp = a//59 == b//59
                data.update()
            continue
        if data.shape_keys:
            # Each rib is three quads across. Interpolate the wrinkles within
            # the rib while preserving the sharp mountain and valley creases.
            assert len(data.vertices) == 39*55
            for face in data.polygons:
                face.use_smooth = True
            for edge in data.edges:
                a,b = edge.vertices
                edge.use_edge_sharp = abs(a-b)==55 and (a%55)%3==0
            phase = int(ob.name[-1])*1.73
            for index,key in enumerate(data.shape_keys.key_blocks):
                for vi,v in enumerate(key.data):
                    row,col = divmod(vi,55)
                    t = row/38.
                    # A shallow sprung lip follows all seven absolute shapes.
                    hem = max(0., (row-33)/5.)**2
                    wave = sin(col*.44+phase)+.41*cos(col*1.68-phase)
                    draw = hem*(.010*wave-.005)
                    v.co.x *= 1.+draw
                    v.co.y *= 1.+draw
                    v.co.z += (1.-.14*index)*(.00054*hem*wave +
                        .000068*t*sin(34*t+col*.53+phase)*sin(17*t-col*.35))
            for v,k in zip(data.vertices,data.shape_keys.key_blocks[0].data):
                v.co = k.co
            data.update()
        elif 'flat wear ring' in ob.name:
            # Turn a raised annular keeper around the actual recessed drive.
            # Reuse the shared mesh on every joint, including both faces.
            profile = [(2.88,5.46),(2.83,5.61),(2.65,5.75),(2.34,5.75),
                       (2.29,5.64),(1.48,5.64),(1.34,5.76),(1.12,5.76),
                       (.98,5.61),(.98,5.46)]
            n=32
            verts=[(.001*r*cos(tau*i/n),.001*r*sin(tau*i/n),.001*z)
                   for r,z in profile for i in range(n)]
            faces=[]
            for j in range(len(profile)):
                for i in range(n):
                    a=j*n+i
                    b=j*n+(i+1)%n
                    faces.append((a,b,(b+n)%len(verts),(a+n)%len(verts)))
            data.clear_geometry()
            data.from_pydata(verts,[],faces)
            for face in data.polygons:
                face.use_smooth=True
            for edge in data.edges:
                a,b=edge.vertices
                edge.use_edge_sharp=a//n==b//n
            data.update()


def export(name):
    bpy.ops.wm.read_factory_settings(use_empty=True)
    ctrl = assets.machine(name)
    ridge_details(name)
    if name == 'Lintel':
        # Open the existing folding shoes above the knee sweep on the bridge.
        for ob in bpy.context.scene.objects:
            if 'folding shoe' in ob.name:
                ob.rotation_euler.y = -.55
    keys = {o:k for k,o in ctrl.items()}
    objects = [ob for ob in bpy.context.scene.objects if ob.type == 'MESH']
    mats = list(dict.fromkeys(m for ob in objects for m in ob.data.materials))
    count = 24 if name == 'Lintel' else 1
    tracks = poses(ctrl, objects, count)
    out = io.BytesIO()
    out.write(pack('<4siiif', b'RFM1', len(mats), len(objects), count, STRIDE if count > 1 else 0))
    for m in mats:
        out.write(material(m))
    deps = bpy.context.evaluated_depsgraph_get()
    total = largest = 0
    for ob in objects:
        p = ob.parent
        while p not in keys:
            p = p.parent
        label = keys[p] + '/' + ob.name
        shapes = len(ob.data.shape_keys.key_blocks) if ob.data.shape_keys else 1
        for i in range(shapes):
            if shapes > 1:
                ctrl['fan'+ob.name[-1]].rotation_euler.x = 1.32*i/(shapes-1)
                bpy.context.view_layer.update()
            vertices, indices = mesh(ob, deps, mats)
            if i == 0:
                length = len(vertices) // 24
                total += length
                largest = max(largest,length)
                out.write(string(label) + pack('<iii',length,len(indices),shapes))
                topology = indices
            assert length*24 == len(vertices) and indices == topology
            out.write(vertices)
        for mi, idx in indices.items():
            out.write(pack('<ii',mi,len(idx)) + pack(f'<{len(idx)}i',*idx))
        out.write(tracks[ob])
    print(name,len(objects),'parts',total,'vertices, largest',largest,'bytes',out.tell())
    return out.getvalue()


if __name__ == '__main__':
    models = {name: export(name) for name in ('April','Lintel')}
    assert sum(map(len,models.values())) <= 20_000_000
    OUT.mkdir(exist_ok=True)
    for name, payload in models.items():
        (OUT/(name+'.bytes')).write_bytes(payload)
