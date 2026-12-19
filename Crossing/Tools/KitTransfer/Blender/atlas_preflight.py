"""Blender pre-render audit. Never repair or modify the artist's geometry."""
from collections import defaultdict
import hashlib
import json
import math
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'Atlas'))
import mesh_policy

# These invalidate subsequent measurements even in diagnostic runs.
FATAL = {'empty', 'nonfinite', 'transform', 'topology', 'missing', 'contract'}
EXPLAINABLE = {'boundary', 'internal', 'intersection', 'interface', 'orientation',
               'nonmanifold'}


def inside(tree, point):
    # For a closed, outward-oriented manifold the nearest surface faces
    # away from a strictly interior point. This is only a screening test.
    surface, normal, _, distance = tree.find_nearest(point)
    return distance > 1e-6 and normal.dot(point - surface) < -1e-6


def bounds(points):
    return [[f(q) for q in zip(*points)] for f in (min, max)]


def contained(a, b):
    return all(x <= y for x, y in zip(a[0], b[0])) and all(
        x >= y for x, y in zip(a[1], b[1]))


def inspect_mesh(obj, graph, report, issue, detail):
    from mathutils import Vector
    from mathutils.bvhtree import BVHTree
    name = obj.name
    evaluated = obj.evaluated_get(graph)
    mat = evaluated.matrix_world
    if not all(math.isfinite(x) for row in mat for x in row) or mat.to_3x3().determinant() <= 0:
        issue(name, 'transform', 'singular, nonfinite or reflected transform')
        return
    for m in obj.modifiers:
        if m.show_render != m.show_viewport:
            issue(name, 'evaluation', m.name + ' viewport/render mismatch')
        if m.type == 'BEVEL' and m.show_render and (m.width <= 0 or m.segments < 1):
            issue(name, 'bevel', m.name)
    mesh = evaluated.to_mesh()
    try:
        if not mesh or not mesh.polygons:
            issue(name, 'empty', 'no evaluated faces')
            return
        mesh_policy.check_materials(name, mesh.materials)
        points = [mat @ v.co for v in mesh.vertices]
        if not all(math.isfinite(q) for p in points for q in p):
            issue(name, 'nonfinite', 'invalid evaluated position')
            return
        # validate() mutates only the disposable to_mesh result. Never measure a repair.
        if mesh.validate(clean_customdata=False):
            issue(name, 'topology', 'Blender would repair this mesh')
            return
        mesh.calc_loop_triangles()
        record = report['actual'][name] = dict(
            bounds=bounds(points), vertices=len(points), triangles=len(mesh.loop_triangles),
            transform=[list(row) for row in mat], materials=[], link=None)
        if 'link' in obj:
            try:
                record['link'] = list(obj['link'])
            except TypeError:
                record['link'] = obj['link']
            values = record['link'] if isinstance(record['link'],list) else [record['link']]
            if not values or any(type(i) is not int for i in values):
                issue(name, 'link', repr(record['link']))
                record['link'] = None
        assigned = set()
        for slot in {p.material_index for p in mesh.polygons}:
            material = evaluated.material_slots[slot].material if slot < len(evaluated.material_slots) else None
            if not material:
                if detail:
                    issue(name, 'material', f'empty material slot {slot}')
            else:
                assigned.add(material.name)
        record['materials'] = sorted(assigned)
        if detail and any(e.is_loose for e in mesh.edges):
            issue(name, 'unassigned', 'loose edge')

        # Native kits split vertices at UV and material boundaries. Weld exact
        # coincidences for topology screening only. Preserve world geometry.
        pool = {}
        ids = [pool.setdefault(tuple(p), i) for i, p in enumerate(points)]
        normals = mat.to_3x3().inverted().transposed()
        edges = defaultdict(list)
        triangles, locations, seen = [], [], set()
        used = set()
        for tri in mesh.loop_triangles:
            i, j, k = tri.vertices
            used.update((i, j, k))
            a, b, c = points[i], points[j], points[k]
            cross = (b-a).cross(c-a)
            if cross.length_squared <= 1e-24:
                issue(name, 'degenerate', tri.index)
                continue
            ns = [normals @ mesh.corner_normals[l].vector for l in tri.loops]
            if not all(math.isfinite(n.length) and n.length > 0 for n in ns):
                issue(name, 'nonfinite', f'bad normal on {tri.index}')
            elif cross.dot(sum(ns, Vector())) <= 0:
                issue(name, 'normal', tri.index)
            key = tuple(sorted((tuple(a), tuple(b), tuple(c))))
            if key in seen:
                issue(name, 'duplicate', tri.index)
            seen.add(key)
            locations.append(key)
            x, y, z = ids[i], ids[j], ids[k]
            idx = len(triangles)
            triangles.append((x, y, z))
            for u, v in ((x, y), (y, z), (z, x)):
                edges[min(u,v), max(u,v)].append((idx, u < v))
        if len(used) != len(points):
            issue(name, 'unassigned', f'{len(points)-len(used)} unused vertices')
        if not triangles:
            issue(name, 'empty', 'no valid triangles')
            return
        if len(triangles) != len(mesh.loop_triangles) and any(
                m.type == 'BEVEL' and m.show_render for m in obj.modifiers):
            issue(name, 'bevel', 'degenerate output with active bevel')
        adjacent = defaultdict(set)
        closed = True
        for edge, uses in edges.items():
            if len(uses) == 1:
                closed = False
                if detail:
                    issue(name, 'boundary', edge)
            elif len(uses) != 2:
                closed = False
                issue(name, 'nonmanifold', edge)
            else:
                (i, a), (j, b) = uses
                if a == b:
                    closed = False
                    issue(name, 'orientation', edge)
                adjacent[i].add(j)
                adjacent[j].add(i)
        record['closed'] = closed
        tree = BVHTree.FromPolygons(points, triangles, all_triangles=True)
        # Distinguish crossings within one continuous surface from contact
        # between islands combined for a single draw. Both require review.
        record['geometry_sha256'] = hashlib.sha256(
            repr(([tuple(p) for p in points], triangles)).encode()).hexdigest()
        todo = set(range(len(triangles)))
        islands, ids = [], {}
        while todo:
            stack, faces = [todo.pop()], []
            while stack:
                i = stack.pop()
                ids[i] = len(islands)
                faces.append(triangles[i])
                fresh = adjacent[i] & todo
                stack.extend(fresh)
                todo.difference_update(fresh)
            islands.append(faces)
        record['islands'] = len(islands)
        for i, j in tree.overlap(tree):
            if i < j and set(triangles[i]).isdisjoint(triangles[j]):
                issue(name, 'intersection' if ids[i]==ids[j] else 'interface', [i, j])
        # Detect enclosed, disconnected shells within a single evaluated mesh.
        shells = []
        if closed:
            for faces in islands:
                # A closed shell's signed volume is translation invariant.
                # Work near this shell so float32 cross products retain the
                # small edges of details far from the world origin.
                origin = points[faces[0][0]]
                volume = math.fsum((points[a]-origin).dot(
                    (points[b]-origin).cross(points[c]-origin)) for a,b,c in faces)/6
                if volume <= 0:
                    issue(name, 'orientation', f'shell volume {volume}')
                subset = [points[q] for q in {i for t in faces for i in t}]
                shells.append((bounds(subset), subset, faces))
            for box, _, outer in shells:
                for other, verts, inner in shells:
                    if outer is not inner and contained(box, other):
                        solid = BVHTree.FromPolygons(points, outer, all_triangles=True)
                        if all(inside(solid, p) for p in verts) and not solid.overlap(
                                BVHTree.FromPolygons(points, inner, all_triangles=True)):
                            issue(name, 'internal', other)
        return tree, points, frozenset(locations)
    finally:
        evaluated.to_mesh_clear()


def run(meshes, cfg, out):
    import bpy
    from mathutils import Vector
    start = time.monotonic()
    options = cfg.get('preflight', {})
    stage = options.get('stage')
    detail = stage in {'G2','G3','G4','G5','G6'}
    diagnostic = not options or options.get('diagnostic', False)
    report = dict(stage=stage, actual={}, sockets={}, findings=[], exceptions=[],
                  source='evaluated world coordinates, current frame',
                  frame=bpy.context.scene.frame_current)
    issues = {}
    selected = mesh_policy.parts(meshes)
    names = {o.name for o in selected}
    omitted = sorted(o.name for o in meshes if o.name not in names)
    meshes = [o for o in selected if o.type == 'MESH']
    required, rules, components = mesh_policy.requirements(cfg, omitted, {o.name for o in meshes})
    report.update(ignored_static_humans=omitted, required_parts=required, component_selectors=components)
    exceptions = options.get('exceptions', [])
    def issue(name, check, value):
        entry = issues.setdefault((name, check), dict(object=name, check=check, count=0, samples=[]))
        entry['count'] += 1
        if len(entry['samples']) < 4:
            entry['samples'].append(value)
    if options and not (detail or stage == 'G1'):
        issue('*', 'contract', 'expected stage G1 through G6')
    if not meshes:
        issue('*', 'empty', 'no meshes')
    bpy.context.view_layer.update()
    graph = bpy.context.evaluated_depsgraph_get()
    objects, seen = {}, {}
    for obj in meshes:
        item = inspect_mesh(obj, graph, report, issue, detail)
        if item:
            name = obj.name
            tree, pts, shape = item
            if shape in seen:
                issue(name, 'duplicate', seen[shape])
            seen[shape] = name
            objects[name] = (tree, pts)
    actual = report['actual']
    for prefix, count in required.items():
        if sum(n.startswith(prefix) for n in objects) < count:
            issue(prefix, 'missing', count)
    covered = set()
    for rule in rules:
        prefix = rule['prefix']
        names = [n for n in objects if n.startswith(prefix)]
        covered.update(names)
        if not prefix or not names or len(names) != rule.get('count',len(names)):
            issue(prefix, 'missing', len(names))
            continue
        if 'bounds' in rule:
            measured = bounds([p for n in names for p in objects[n][1]])
            if any(math.dist(a,b) > rule.get('tolerance',1e-5) for a,b in zip(measured,rule['bounds'])):
                issue(prefix, 'bounds', measured)
        for n in names:
            if 'link' in rule and actual[n]['link'] != rule['link']:
                issue(n, 'link', actual[n]['link'])
            if 'materials' in rule and sorted(rule['materials']) != actual[n]['materials']:
                issue(n, 'assignment', actual[n]['materials'])
    if options.get('inventory'):
        for n in objects.keys()-covered:
            issue(n, 'unassigned', 'no inventory entry')
    if 'links' in options:
        codes = options['links']
        for n in objects:
            if actual[n]['link'] is not None and actual[n]['link'] not in codes:
                issue(n, 'link', actual[n]['link'])
        for code in codes:
            if not any(actual[n]['link']==code for n in objects):
                issue('*', 'missing', code)
    for s in options.get('sockets', []):
        observed = {}
        report['sockets'][s['name']] = observed
        for key in ('a','b'):
            n = s[key]
            if n in omitted or mesh_policy.retired(n):
                continue
            if n not in objects:
                issue(n, 'missing', s['name'])
                continue
            p, normal, _, distance = objects[n][0].find_nearest(Vector(s['point']))
            observed[key] = dict(point=list(p), normal=list(normal), error=distance)
            if distance > s['tolerance']:
                issue(n, 'socket', s['name'])
        if len(observed)==2:
            gap = math.dist(observed['a']['point'], observed['b']['point'])
            observed['gap'] = gap
            if abs(gap-s.get('gap',0)) > s['tolerance']:
                issue(s['name'], 'socket', gap)
    # Across objects, flag nested shells for review. In a rigid kit these
    # may legitimately be internal mechanisms. Never delete them.
    for n, (tree, _) in objects.items():
        if not actual[n]['closed']:
            continue
        for m, (_, points) in objects.items():
            if n!=m and contained(actual[n]['bounds'],actual[m]['bounds']) and all(
                    inside(tree,p) for p in points) and not tree.overlap(objects[m][0]):
                issue(m, 'internal', n)
    reviewed = {}
    for e in exceptions:
        pair = (e.get('object'), e.get('check'))
        name, check = pair
        reason = e.get('reason')
        if (pair in reviewed or check not in EXPLAINABLE or pair not in issues or
                type(e.get('count')) is not int or e['count'] != issues[pair]['count'] or
                not isinstance(reason,str) or not reason.strip() or
                e.get('geometry_sha256') != actual.get(name,{}).get('geometry_sha256')):
            issue('*', 'contract', f'invalid or stale exception {pair}')
            continue
        reviewed[pair] = reason
    for (name, check), data in issues.items():
        reason = reviewed.get((name, check))
        if reason:
            report['exceptions'].append(dict(data, reason=reason, geometry_sha256=actual[name]['geometry_sha256']))
        else:
            report['findings'].append(data)
    report['seconds'] = time.monotonic()-start
    findings = report['findings']
    report['status'] = 'Hold' if findings else 'Pass' if stage and rules else 'Unverified'
    report['scope'] = 'configured preflight only, no visual or mechanical approval'
    (Path(out)/'preflight.json').write_text(json.dumps(report, indent=2, allow_nan=False))
    if findings and (not diagnostic or any(f['check'] in FATAL for f in findings)):
        raise ValueError(f"Atlas preflight blocked render: {findings[:3]}")
    return report
