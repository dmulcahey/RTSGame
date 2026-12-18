"""Read evaluated world triangles and visibility. No material or scene edits."""
import json
import re
from pathlib import Path


def cut(triangle, axis, value):
    """Intersect a plane with a triangle. Omit coplanar faces and point contacts."""
    points = set()
    for a,b in zip(triangle, triangle[1:] + triangle[:1]):
        u,v = a[axis]-value, b[axis]-value
        if u == 0:
            points.add(tuple(a))
        if u*v < 0:
            points.add(tuple(x+u/(u-v)*(y-x) for x,y in zip(a,b)))
    if len(points)==2:
        return sorted(points)


def validate(components, size):
    for key,s in components.items():
        if not re.fullmatch('[A-Za-z0-9_-]+',key):
            raise ValueError(f'Invalid component key {key}')
        l,t,r,b = s['crop']
        if not (all(type(i) is int for i in s['crop']) and 0<=l<r<=size[0] and 0<=t<b<=size[1]):
            raise ValueError(f'Invalid native crop for {key}')
        for name in ('prefixes','neighbors','materials'):
            values = s.get(name,[])
            if not isinstance(values,list) or (name=='prefixes' and not values) or not all(
                    isinstance(v,str) and v for v in values):
                raise ValueError(f'Invalid {key} {name}')
        axis,value = s['section']
        if axis not in ('x','y','z') or not isinstance(value,(float,int)):
            raise ValueError(f'Invalid {key} section')
        if 'box' in s:
            lower,upper = s['box']
            if len(lower)!=3 or len(upper)!=3 or not all(a<b for a,b in zip(lower,upper)):
                raise ValueError(f'Invalid {key} selection box')


def geometry(meshes):
    import bpy
    from mathutils.bvhtree import BVHTree
    graph = bpy.context.evaluated_depsgraph_get()
    vertices,triangles,ranges,materials = [],[],{},[]
    for obj in meshes:
        eo = obj.evaluated_get(graph)
        mesh = eo.to_mesh()
        try:
            mesh.calc_loop_triangles()
            base = len(vertices)
            start = len(triangles)
            vertices.extend(eo.matrix_world @ v.co for v in mesh.vertices)
            triangles.extend(tuple(base+i for i in tri.vertices) for tri in mesh.loop_triangles)
            slots = [m.material.name if m.material else '' for m in eo.material_slots]
            materials.extend(slots[t.material_index] if t.material_index<len(slots) else ''
                             for t in mesh.loop_triangles)
            ranges[obj.name] = range(start,len(triangles))
        finally:
            eo.to_mesh_clear()
    return vertices, triangles, ranges, materials, BVHTree.FromPolygons(vertices,triangles,all_triangles=True)


def ownership(scene,crop,bvh,owners):
    """One ray at each native pixel center, all visible meshes opaque."""
    cam = scene.camera
    l,t,r,b = crop
    # Blender view_frame includes lens shift, sensor fit and scene aspect.
    frame = [cam.matrix_world @ v for v in cam.data.view_frame(scene=scene)]
    top_right,_,bottom_left,top_left = frame
    dx = (top_right-top_left)/scene.render.resolution_x
    dy = (bottom_left-top_left)/scene.render.resolution_y
    eye = cam.matrix_world.translation
    start = top_left-eye + dx*(l+.5) + dy*(t+.5)
    data = bytearray()
    for y in range(b-t):
        origin = start + dy*y
        for x in range(r-l):
            direction = (origin + dx*x).normalized()
            hit = bvh.ray_cast(eye,direction)[2]
            data.append(0 if hit is None else owners[hit])
    return data


def measure(scene, meshes, cfg, out):
    from bpy_extras.object_utils import world_to_camera_view
    from mathutils import Vector
    w,h = cfg['size']
    vertices,triangles,ranges,materials,bvh = geometry(meshes)
    for key,s in cfg['components'].items():
        folder = Path(out)/'components'/key
        folder.mkdir(parents=True)
        owners = bytearray(len(triangles))
        names,others,indices = set(),set(),set()
        section = []
        axis,level = s['section']
        for name,faces in ranges.items():
            chosen = name.startswith(tuple(s['prefixes']))
            neighbor = name.startswith(tuple(s.get('neighbors',[])))
            if not (chosen or neighbor):
                continue
            for i in faces:
                points = [vertices[j] for j in triangles[i]]
                selected = chosen and (not s.get('materials') or
                                        materials[i].startswith(tuple(s['materials'])))
                if selected and 'box' in s:
                    center = sum(points,Vector((0,0,0)))/3
                    selected = all(a<=x<=b for x,a,b in zip(center,*s['box']))
                if selected:
                    names.add(name)
                    indices.update(triangles[i])
                    owners[i] = 1
                elif neighbor:
                    others.add(name)
                    owners[i] = 2
                else:
                    continue
                edge = cut(points,'xyz'.index(axis),level)
                if edge:
                    section.append([owners[i],*edge])
        if not indices:
            raise ValueError(f'Empty component {key}')
        for prefix in s['prefixes']:
            if not any(n.startswith(prefix) for n in names):
                raise ValueError(f'{key} has no evaluated faces from {prefix}')
        for prefix in s.get('neighbors',[]):
            if not any(n.startswith(prefix) for n in others):
                raise ValueError(f'{key} missing neighbor {prefix}')
        pts = [vertices[i] for i in sorted(indices)]
        lo,hi = [[fn(row) for row in zip(*pts)] for fn in (min,max)]
        marks = {}
        for label,item in s.get('landmarks',{}).items():
            feature = item['feature']
            if feature in ('left','right','top','bottom'):
                continue
            if feature=='center':
                p = (Vector(lo)+Vector(hi))/2
            elif re.fullmatch('(min|max)_[xyz]',feature):
                k = 'xyz'.index(feature[-1])
                target = (lo if feature.startswith('min') else hi)[k]
                extreme = [v for v in pts if abs(v[k]-target)<1e-6]
                p = sum(extreme,Vector((0,0,0)))/len(extreme)
            else:
                raise ValueError(f'Unknown evaluated feature {feature}')
            u,v,z = world_to_camera_view(scene,scene.camera,p)
            if z<=0:
                raise ValueError(f'{label} behind camera')
            marks[label] = dict(world=list(p),pixel=[u*w,(1-v)*h])
        record = dict(bounds=[lo,hi],dimensions=[b-a for a,b in zip(lo,hi)],
                      objects=sorted(names),neighbors=sorted(others),landmarks=marks,
                      triangles=owners.count(1),section=section)
        (folder/'evaluated.json').write_text(json.dumps(record,allow_nan=False))
        (folder/'owners.raw').write_bytes(ownership(scene,s['crop'],bvh,owners))
