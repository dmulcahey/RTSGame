"""Read-only background contact audit against the independent rig sweep.

Blender Heavy.blend --background --python-exit-code 1 --python heavy_clearance.py
Checks evaluated triangle intersections. Reports broad overlaps and new pairs.
Treat pinned/mating contact separately. No swept-volume guarantee between samples.
"""
import bpy
import json
import math
import runpy
import sys
from collections import defaultdict
from pathlib import Path
from mathutils import Vector, Matrix
from mathutils.bvhtree import BVHTree

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'Atlas'))
import mesh_policy

rig = runpy.run_path(str(Path(__file__).with_name('heavy_rig_check.py')))
metrics = runpy.run_path(str(Path(__file__).with_name('heavy_motion_metrics.py')))
T = Matrix.Translation
R = Matrix.Rotation


def swizzle(p):
    return Vector((p[0],p[2],p[1]))


def frame(v, stance):
    # Even if the knee travels beyond the toe in plan, the hinge
    # axis is always perpendicular to the hip-to-ankle heading.
    y = Vector((stance.x,stance.y,0)).normalized()
    x = Vector((y.y,-y.x,0))
    return Matrix((x,v.normalized(),x.cross(v.normalized()))).transposed().to_4x4()


def matrices(fs,f,s,t,w,cycle=.40):
    h,k,a = map(swizzle,rig['rest'](fs,f,s))
    H,K,A,_ = rig['solve'](fs,f,s,cycle,t,w,0)
    H,K,A = map(swizzle,(H,K,A))
    angle = 2*math.pi*(t-(.5 if f*s<0 else 0))
    pitch = (.017+.0047*math.sin(2*angle))*w
    # Compare the independent solve to the actual runtime pitch contract.
    expected = .737+(h.z-.737)*math.cos(pitch)-h.y*math.sin(pitch)+.0033*math.cos(2*angle-.27)*w
    assert abs(expected-H.z)<1e-6, 'RidgeRoles.Pose pitch mismatch'
    swing = max(0,2*t-1)
    toe = .32*(.48-swing)*w*(4*swing*(1-swing))**2
    upper = frame(K-H,A-H) @ frame(k-h,a-h).transposed()
    lower = frame(A-K,A-H) @ frame(a-k,a-h).transposed()
    return {0:T(H)@R(-pitch,4,'X')@T(-h),2:T(H)@upper@T(-h),
            3:T(K)@lower@T(-k),4:T(A)@R(-toe,4,'X')@T(-a),
            5:T(A)@lower@T(-a)}


def gather(group):
    result = defaultdict(list)
    graph = bpy.context.evaluated_depsgraph_get()
    for o in mesh_policy.parts(group.objects):
        obj = o.evaluated_get(graph)
        mesh = obj.to_mesh()
        mesh.calc_loop_triangles()
        vertices = [obj.matrix_world @ v.co for v in mesh.vertices]
        faces = [tuple(f.vertices) for f in mesh.loop_triangles]
        result[tuple(o['link'])].append((o.name.split('.')[0],vertices,faces))
        obj.to_mesh_clear()
    return result


def tree(parts, matrix):
    verts,faces,names = [],[],[]
    for name,points,triangles in parts:
        offset = len(verts)
        verts.extend(matrix@v for v in points)
        faces.extend([(a+offset,b+offset,c+offset) for a,b,c in triangles])
        names.extend([name]*len(triangles))
    return BVHTree.FromPolygons(verts,faces,all_triangles=True), names


def audit(group):
    fs = group.name.startswith('HeavyFS')
    group.hide_viewport = False
    bpy.context.view_layer.update()
    parts = gather(group)
    expected = {(0,0,0)} | {(k,f,s) for k in range(2,6) for f in (-1,1) for s in (-1,1)}
    assert set(parts)==expected, (group.name,set(parts)^expected)
    fixed = tree(parts[(0,0,0)],Matrix.Identity(4))
    changes = []
    for f,s in ((-1,1),(1,1),(-1,-1),(1,-1)):
        hits = defaultdict(list)
        measure = metrics['measurements'](parts,f,s,*map(swizzle,rig['rest'](fs,f,s)))
        rest = measure(matrices(fs,f,s,0,0))
        def sample(t):
            return measure(matrices(fs,f,s,t,1))
        rows = metrics['adaptive'](sample)
        summary = metrics['summary'](rest,rows)
        # Start/stop weights at the critical phases use the same rig.
        partial = [measure(matrices(fs,f,s,t,w)) for t in rows for w in (.25,.5,.75)]
        minima = {k:min(r[k] for r in [rest,*rows.values(),*partial]) for k in rest}
        invalid = [k for k,x in minima.items() if k!='pin_to_housing'
                   and (x < -.0001 if k=='floor' else x <= 0)]
        # Discriminating negative control. An old 60 cm stride pulls a
        # piston clear at peak reach. Use actual components in the test.
        wrong = min(measure(matrices(fs,f,s,i/32,1,.60))['engagement_0'] for i in range(32))
        print('METRICS',json.dumps(dict(body=group.name,fore=f,side=s,units='metres',
              phases=len(rows),loaded=summary,all_min=minima,wrong_cycle=wrong)),flush=True)
        if invalid:
            changes.append((group.name,f,s,'contact limits',invalid,minima))
        if wrong>=0:
            changes.append((group.name,f,s,'failed wrong-cycle control',wrong))
        for i in [-1,*sorted(rows)]:
            move = matrices(fs,f,s,max(0,i),float(i>=0))
            rel = move[0].inverted()
            links = {kind:tree(parts[(kind,f,s)],rel@move[kind]) for kind in (2,3,4,5)}
            links[0] = fixed
            for j,k in [(0,2),(0,3),(2,3),(2,5),(3,4),(4,5)]:
                a,na = links[j]
                b,nb = links[k]
                for pair in {(na[p],nb[q]) for p,q in a.overlap(b)}:
                    hits[pair].append(i)
        changes.extend((group.name,f,s,k,v) for k,v in hits.items() if -1 not in v)
        print(group.name,'fore',f,'side',s,'rest interfaces',sorted(k for k,v in hits.items() if -1 in v),flush=True)
        print(group.name,'fore',f,'side',s,'additional contacts by phase',
              {str(k):v for k,v in hits.items() if -1 not in v},flush=True)


    return changes


assert bpy.app.background
unexpected = []
for key in ('HeavyCU_LOD0','HeavyFS_LOD0'):
    unexpected.extend(audit(bpy.data.collections[key]))
if unexpected:
    raise ValueError(f"Inspect new motion contacts {unexpected}")
