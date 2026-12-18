"""Read-only motion preflight. Distances in metres, geometry in the rendering root."""
import argparse
import json
from pathlib import Path
import numpy as np


def positions(rows):
    a = np.asarray(rows,dtype=float)
    if a.ndim!=2 or a.shape[1]!=3 or not len(a) or not np.isfinite(a).all():
        raise ValueError("Expected finite, nonempty XYZ array")
    return a


def move(vertices,matrix):
    m = np.asarray(matrix,dtype=float)
    if m.shape!=(4,4) or not np.array_equal(m[3],[0,0,0,1]):
        raise ValueError("Expected affine 4x4 matrix")
    return positions(vertices @ m[:3,:3].T + m[:3,3])


def surface_gap(points,triangles):
    """Signed +Z gap to the uppermost selected triangles directly below each XY."""
    heights = np.full(len(points),-np.inf)
    for a,b,c in triangles:
        basis = np.array([b[:2]-a[:2],c[:2]-a[:2]])
        if abs(np.linalg.det(basis))<1e-12:
            continue
        uv = (points[:,:2]-a[:2]) @ np.linalg.inv(basis)
        inside = (uv.min(axis=1)>=-1e-7)&(uv.sum(axis=1)<=1+1e-7)
        heights[inside] = np.maximum(heights[inside],a[2]+uv[inside] @ [b[2]-a[2],c[2]-a[2]])
    return points[:,2]-heights


def indexed(v,ids):
    ids = np.asarray(ids)
    if ids.dtype.kind not in 'ui' or not ids.size or ids.min()<0 or ids.max()>=len(v):
        raise ValueError("Invalid witness index")
    return v[ids]


def relationship(parts,rule):
    a,b = parts[rule['a']],parts[rule['b']]
    if rule['type']=='attachment':
        return float(np.linalg.norm(indexed(a,rule['vertex_a'])-indexed(b,rule['vertex_b'])))
    if rule['type']=='surface':
        gap = surface_gap(a,indexed(b,rule['faces']))
        if np.isfinite(gap).sum()<rule.get('minimum_hits',1):
            raise ValueError("Contact outside sampled surface")
        return float(gap.min())
    axis = positions([rule['axis']])[0]
    if not np.isclose(np.linalg.norm(axis),1):
        raise ValueError("Expected unit measurement axis")
    x,y = a@axis,b@axis
    if rule['type']=='engagement':
        return float(min(x.max(),y.max())-max(x.min(),y.min()))
    if rule['type']=='clearance':
        return float(x.min()-y.max())
    raise ValueError("Unknown relationship")


def box(pair):
    lo,hi = positions(pair)
    if np.any(lo>hi):
        raise ValueError("Inverted bounds")
    return lo,hi


def level(spec):
    previous, worst, failures = {},{},[]
    rest = {name:positions(points) for name,points in spec['rest'].items()}
    if not rest or not spec['frames']:
        raise ValueError("Motion geometry and samples required")
    lo = np.full(3,np.inf)
    hi = -lo
    rules = spec.get('relationships',[])
    if len(set(r['id'] for r in rules))!=len(rules):
        raise ValueError("Duplicate relationship")
    def observe(name,kind,value,limit,frame,maximize):
        if not np.isfinite([limit,value]).all():
            raise ValueError("Nonfinite relationship")
        if name not in worst or (value>worst[name]['metres'] if maximize else value<worst[name]['metres']):
            worst[name]=dict(kind=kind,metres=value,frame=frame,limit=limit)
        if (value>limit if maximize else value<limit) and name not in failures:
            failures.append(name)
    last = None
    for frame in spec['frames']:
        t = frame['frame']
        if not isinstance(t,int) or (last is not None and t<=last):
            raise ValueError("Frames must be strictly increasing")
        last=t
        matrices = frame.get('matrices',{})
        deformed = frame.get('evaluated',{})
        if matrices.keys() & deformed.keys() or not (matrices.keys()|deformed.keys())<=rest.keys():
            raise ValueError("Unknown or ambiguous transform")
        if set(spec.get('moving',[]))-(matrices.keys()|deformed.keys()):
            raise ValueError("Missing moving geometry")
        parts = dict(rest)
        for key,m in matrices.items():
            parts[key] = move(rest[key],m)
        for key,v in deformed.items():
            parts[key] = positions(v)
        for pts in parts.values():
            lo = np.minimum(lo,pts.min(axis=0))
            hi = np.maximum(hi,pts.max(axis=0))
        for rule in rules:
            maximize = rule['type']=='attachment'
            value = relationship(parts,rule)
            observe(rule['id'],rule['type'],value,rule['max' if maximize else 'min'],t,maximize)
        contacts = {}
        for key,pair in frame.get('planted',{}).items():
            part,i = pair
            p = indexed(parts[part],i)
            contacts[key] = move(positions([p]),frame['to_support'])[0]
            if key in previous:
                drift = float(np.linalg.norm(contacts[key]-previous[key]))
                observe('contact:'+key,'drift',drift,spec['max_drift'],t,True)
        previous = contacts
    if spec.get('require_drift') and not any(r['kind']=='drift' for r in worst.values()):
        raise ValueError("No persistent support samples")
    if 'analytical' in spec:
        low,high = box(spec['analytical'])
        lo,hi = np.minimum(lo,low),np.maximum(hi,high)
    overflow = None
    if 'available' in spec:
        low,high = box(spec['available'])
        overflow = float(max(0,(low-lo).max(),(hi-high).max()))
        if overflow > spec.get('tolerance',1e-6):
            failures.append('clipping')
    penetration = max([0]+[-r['metres'] for r in worst.values() if r['kind'] in ('clearance','surface')])
    return dict(samples=len(spec['frames']),required=[lo.tolist(),hi.tolist()],overflow=overflow,
                witnesses=worst,maximum_penetration=penetration,failures=failures)


def assess(spec):
    results = {k:level(v) for k,v in spec['levels'].items()}
    if not results:
        raise ValueError("No levels")
    failed = [k for k,r in results.items() if r['failures']]
    unverified = [k for k,r in results.items() if r['overflow'] is None]
    return dict(asset=spec['asset'],levels=results,affected=failed,bounds_unknown=unverified,
                status='hold' if failed else 'unverified' if unverified else 'pass')


if __name__=='__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('spec',type=Path)
    parser.add_argument('output',type=Path)
    args = parser.parse_args()
    result = assess(json.loads(args.spec.read_text()))
    with args.output.open('x') as f:
        json.dump(result,f,indent=2,allow_nan=False)
    print(json.dumps(result,allow_nan=False))
    raise SystemExit(0 if result['status']=='pass' else 1)
