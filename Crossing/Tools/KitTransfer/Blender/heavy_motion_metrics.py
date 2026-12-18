"""Blender-only evaluated profiles and adaptive rigid-link sampling in metres."""
from mathutils.bvhtree import BVHTree
from mathutils import Vector


def interval(vertices, axis):
    lengths = [v.dot(axis) for v in vertices]
    return min(lengths), max(lengths)


def signed_probe(tree, vertices, matrix):
    """Deepest sampled signed point-to-surface distance on oriented triangles.

    A negative sign is on the inward side of the nearest face. This local
    estimate does not imply a point-in-solid test for open or concave shells.
    """
    smallest = float("inf")
    for v in vertices:
        p = matrix @ v
        q, n, _, gap = tree.find_nearest(p)
        smallest = min(smallest, -gap if (p-q).dot(n)<0 else gap)
    return smallest


def measurements(parts, f, s, h, k, a):
    def pick(link, tag):
        key = (link,f,s) if link else (0,0,0)
        return [(v,t) for name,v,t in parts[key] if name==tag]

    # Match the two rods by lateral position. Never allow one good cylinder
    # to hide an empty socket or a detached second rod.
    axis = (a-k).normalized()
    transverse = Vector(((a-h).y,-(a-h).x,0)).normalized()

    def by_side(link, tag):
        rows = [v for v,_ in pick(link,tag)]
        assert len(rows)==2,(link,tag,len(rows))
        return sorted(rows,key=lambda points: interval(points,transverse)[0])

    pairs = list(zip(by_side(3,'Ram barrel'),by_side(5,'Ram piston')))
    for barrel,rod in pairs:
        assert abs(sum(interval(barrel,transverse))-sum(interval(rod,transverse))) < .0001
    foot = [v for _,points,_ in parts[(4,f,s)] for v in points]
    # Probe the actual pin against its fixed housing even where the two
    # already overlapped in the neutral model. Keep separate rigid objects.
    targets = pick(0,'Hip socket') or pick(0,'Lower tub')
    assert targets, 'missing fixed housing'
    coords, triangles = min(targets, key=lambda pair: min((p-h).length for p in pair[0]))
    surface = BVHTree.FromPolygons(coords,triangles,all_triangles=True)
    # Vertex rings alone can all fall outside a smaller mating socket.
    # Also sample every triangulated face centre and unique edge midpoint.
    axle = []
    for points, faces in pick(2,'Axle'):
        axle.extend(points)
        edges = set()
        for i,j,k in faces:
            axle.append((points[i]+points[j]+points[k])/3)
            for a0,b0 in ((i,j),(j,k),(k,i)):
                edges.add((min(a0,b0),max(a0,b0)))
        axle.extend((points[i]+points[j])/2 for i,j in sorted(edges))
    assert axle, 'missing axle probes'

    def evaluate(m):
        direction = (m[3].to_3x3() @ axis).normalized()
        metrics = {'floor': min((m[4] @ v).z for v in foot),
                   'pin_to_housing': signed_probe(surface,axle,m[0].inverted()@m[2])}
        for i,(barrel,rod) in enumerate(pairs):
            mouth = interval([m[3]@v for v in barrel],direction)
            shaft = interval([m[5]@v for v in rod],direction)
            # Signed axial penetration into the sleeve and free clearance
            # from the closed end. Engagement drops below zero on separation.
            metrics[f'engagement_{i}'] = min(mouth[1],shaft[1])-max(mouth[0],shaft[0])
            metrics[f'bottom_gap_{i}'] = shaft[0]-mouth[0]
        return metrics

    return evaluate


def adaptive(sample, count=16, rounds=3):
    """Refine around both extrema of every physical measurement."""
    cache = {i/count: sample(i/count) for i in range(count)}
    step = 1/count
    for _ in range(rounds):
        step /= 2
        near = {op(cache, key=lambda t: cache[t][key])
                for key in cache[0] for op in (min,max)}
        for centre in sorted(near):
            for t in ((centre-step)%1,(centre+step)%1):
                if t not in cache:
                    cache[t] = sample(t)
    return cache


def summary(rest, rows):
    return {key: dict(rest=value,minimum=min(v[key] for v in rows.values()),
                      maximum=max(v[key] for v in rows.values()),
                      minimum_phase=min(rows,key=lambda t:rows[t][key]),
                      worst_inward_change=min(v[key] for v in rows.values())-value)
            for key,value in rest.items()}
