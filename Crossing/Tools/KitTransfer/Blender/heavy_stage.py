"""Disposable headless review scene. Z up, +Y forward, author metres.

Call stage(repo, 'CU-N14' or 'FS-N12', lod) before setting up the camera.
The pose is planted, loaded at the default capacity, looking forward with no
recoil. No motion, shader approximation or changes to the master are saved.
landmarks(repo, asset) also works outside Blender for camera registration.
"""
from pathlib import Path
import re
import runpy
import struct


def _match(pattern, source):
    result = re.search(pattern, source)
    if not result:
        raise ValueError(f'Heavy stage input has changed. Check {pattern}')
    return result.groups()


class _Mount:
    """Read the Heavy subset of RidgeCombatMount and its direct child sockets."""
    def __init__(self, root, asset):
        assets = Path(root) / 'Crossing/Assets'
        self.kits = assets / 'Valley/Resources/Valley/Kits'
        self.flat = {'CU-N14': True, 'FS-N12': False}[asset]
        self.name = 'CombatHeavy' + asset[:2]
        prefab = (self.kits / (self.name + '.prefab')).read_text()
        code = (assets / 'Client/RidgeCombatMount.cs').read_text()
        config = (assets / 'Core/RidgeConfig.cs').read_text()
        roles = (assets / 'Client/RidgeRoles.cs').read_text()
        choice = 0 if self.flat else 1

        def pair(prefix):
            return float(_match(prefix + r'\s*\?\s*([.\d]+)f\s*:\s*([.\d]+)f', code)[choice])

        self.bearing = float(_match(r'const float Bearing = ([.\d]+)f', code)[0])
        self.seat = pair(r'SeatHeight\(bool flat\) => flat')
        radial = list(map(float, _match(
            r'RingScale\(bool flat\) => flat \? (.*?)f / (.*?)f : (.*?)f / (.*?)f', code)))
        self.rim_radius = radial[2*choice]
        width = self.rim_radius / radial[2*choice+1]
        crown = list(map(float, _match(
            r'\(flat \? ([.\d]+)f : ([.\d]+)f\) - SeatHeight\(flat\)\) / \(\(flat \? (.*?)f : (.*?)f\) - Bearing', code)))
        self.rim_height = crown[choice]
        rise = (self.rim_height - self.seat) / (crown[2+choice] - self.bearing)
        self.sockets = {}
        for key in ['Magazine', 'Muzzle'] + (['PortB'] if self.flat else []):
            xyz = _match(r'm_Name: ' + key + r'\s+[\s\S]*?m_LocalPosition: \{x: (.*?), y: (.*?), z: (.*?)\}', prefab)
            self.sockets[key] = self.head(*map(float, xyz))
        x, y, z = self.sockets['Magazine']
        dx, cu, fs, dz = map(float, _match(
            r'Offset = new Vector3\((.*?),flat \? (.*?)f : (.*?)f,(.*?)f\)', code))
        self.reel = x + dx*width, y + dz*width, z + (cu if self.flat else fs)*rise
        rounds = int(_match(r'"Heavy magazine",\s*(\d+)', config)[0])
        limit = int(_match(r'MagazineLimit = (\d+)', config)[0])
        lo, hi = map(float, _match(r'Mathf.Lerp\(([.\d]+)f, ([.\d]+)f, rounds /', roles))
        self.radius = pair('Radius = flat') * (width if self.flat else rise) * (lo + (hi-lo)*rounds/limit) / hi
        self.span = pair('HalfSpan = flat') * (rise if self.flat else width)

    def head(self, x, y, z):
        return x, z, self.seat + y - self.bearing


def landmarks(root, asset):
    """LOD0 registration marks. Left and right mean -X and +X, not tangents."""
    mount = _Mount(root, asset)
    body = runpy.run_path(str(Path(__file__).with_name('heavy_body.py')))
    points = dict(body['body_landmarks'](asset))
    points.update(muzzle=mount.sockets['Muzzle'], magazine=mount.sockets['Magazine'], reel=mount.reel)
    if mount.flat:
        points['port_b'] = mount.sockets['PortB']
    radius = mount.rim_radius
    for key, x in [('rim', 0), ('rim_left', -radius), ('rim_right', radius)]:
        points[key] = (x, mount.reel[1], mount.rim_height)
    return points


def _native(mount, lod, drum, catalogue):
    part = 'QuayReel' if drum else mount.name
    name = catalogue.keys(part)[min(lod, catalogue.count(part)-1)]
    source = (mount.kits / (name + '.asset')).read_text()
    _match(r'm_IndexFormat: (0)\s', source)
    records = bytes.fromhex(_match(r'_typelessdata: ([0-9a-f]+)', source)[0])
    indices = bytes.fromhex(_match(r'm_IndexBuffer: ([0-9a-f]+)', source)[0])
    if len(records) != 44*int(_match(r'm_VertexCount: (\d+)', source)[0]) or \
            len(indices) != 2*int(_match(r'indexCount: (\d+)', source)[0]):
        raise ValueError('Unexpected native mesh layout for ' + name)
    if drum:
        ex, ey, ez = map(float, _match(r'm_Extent: \{x: (.*?), y: (.*?), z: (.*?)\}', source))
        radial, axial = mount.radius/max(ex, ey), mount.span/ez
    positions, normals, colors = [], [], []
    for x, y, z, nx, ny, nz, r, g, b, *_ in struct.iter_unpack('<6f4B4f', records):
        if drum:
            x, y, z = x*radial, y*radial, z*axial
            nx, ny, nz = nx/radial, ny/radial, nz/axial
            if mount.flat:  # Unity -90 degrees around X before the axis swap
                y, z, ny, nz = z, -y, nz, -ny
            point = tuple(a + b0 for a, b0 in zip(mount.reel, (x, z, y)))
        else:
            point = mount.head(x, y, z)
        positions.append(point)
        normals.append((nx, nz, ny))
        colors.append((r, g, b))
    faces = [(a, c, b) for a, b, c in struct.iter_unpack('<3H', indices)]
    return name, positions, faces, normals, colors


def stage(root, asset, lod):
    import bpy
    import sys
    from mathutils import Vector
    sys.path.insert(0, str(Path(root)/'Crossing/Tools/Atlas'))
    import mesh_policy
    from atlas_stage import LOD_READER, load_stage_code
    catalogue = load_stage_code(Path(root)/LOD_READER)['read'](root)
    mount = _Mount(root, asset)
    body = 'Heavy'+asset[:2]
    if not bpy.app.background or type(lod) is not int or lod not in catalogue.levels(body):
        raise ValueError(f'Use background Blender and a declared {body} level')
    parts = [_native(mount, lod, drum, catalogue) for drum in (False, True)]
    target = catalogue.keys(body)[lod]
    master = Path(root) / 'Crossing/Tools/KitTransfer/Blender/Heavy.blend'
    with bpy.data.libraries.load(str(master), link=False) as (src, dst):
        if target not in src.collections:
            raise ValueError(target)
        dst.collections = [target]
    group = dst.collections[0]
    scene = bpy.context.scene
    scene.collection.children.link(group)
    keep = set(mesh_policy.parts(group.objects))
    for obj in list(scene.objects):
        if obj not in keep and obj.type not in ('LIGHT', 'CAMERA'):
            bpy.data.objects.remove(obj, do_unlink=True)
    group.hide_viewport = group.hide_render = False
    for obj in group.objects:
        obj.hide_render = obj.hide_viewport = False
        obj.hide_set(False)
    bpy.context.view_layer.update()
    ground = min((obj.matrix_world @ v.co).z for obj in group.objects
                 if obj['link'][0] == 4 for v in obj.data.vertices)
    for name, positions, faces, normals, colors in parts:
        mesh = bpy.data.meshes.new(name)
        mesh.from_pydata(positions, [], faces)
        slots = {}
        for poly in mesh.polygons:
            rgb = colors[poly.vertices[0]]
            if rgb not in slots:
                mat = bpy.data.materials.new('Kit %02x%02x%02x' % rgb)
                mat.diffuse_color = (*[c/255 for c in rgb], 1)
                slots[rgb] = len(mesh.materials)
                mesh.materials.append(mat)
            poly.material_index = slots[rgb]
            poly.use_smooth = True
        mesh.normals_split_custom_set_from_vertices([Vector(n).normalized() for n in normals])
        mesh.update()
        group.objects.link(bpy.data.objects.new(name, mesh))
    for obj in group.objects:
        obj.location.z -= ground
    bpy.context.view_layer.update()
