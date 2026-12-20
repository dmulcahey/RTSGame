"""Bake render-only bounds from evaluated Heavy buffers before Unity import."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import struct
import sys
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[2]/'KitTransfer/Blender'))
from vertex_channels import heavy_joint, read_lod
from contextlib import redirect_stdout
with redirect_stdout(sys.stderr):
    import heavy_motion as motion

CENTER = np.array([0., .43, 0.])


def unit(v):
    return v / np.linalg.norm(v)


def basis(axis, stance):
    across = unit(np.array([stance[2], 0., -stance[0]]))
    along = unit(axis)
    return np.stack((across, along, np.cross(across, along)), axis=1)


def transforms(state):
    shore, stride, weight, serial, seconds, plane, swing = state
    angle = 2*math.pi*(stride/.40+(serial*.618034)%1)
    idle = math.sin(1.69*seconds + 2*math.pi*((serial*.618034)%1))
    pitch = (1-weight)*.0028*idle + weight*(.017+.0047*math.sin(2*angle))
    c, s = math.cos(pitch), math.sin(pitch)
    result = {}
    for f in (-1, 1):
        for side in (-1, 1):
            rows = list(motion.expected(shore,f,side,stride,weight,serial,seconds,plane,swing))
            h,k,a = map(np.array, motion.rest(shore,f,side))
            H,K,A,toe = (np.array(rows[i][2]) for i in (0,2,4,-1))
            result[0,0,0] = h,H,np.array([[1,0,0],[0,c,-s],[0,s,c]])
            upper = basis(K-H,A-H) @ basis(k-h,a-h).T
            lower = basis(A-K,A-H) @ basis(a-k,a-h).T
            x,y,z = (toe-A)*10
            foot = np.array([[z,0,x],[0,1,0],[-x,0,z]]) if abs(plane[3])>=1 else np.array([[1,0,0],[0,z,y],[0,-y,z]])
            result[2,f,side] = h,H,upper
            result[3,f,side] = k,K,lower
            result[4,f,side] = a,A,foot
            result[5,f,side] = a,A,lower
    return result


def measure(file, poses, capture_hash=None, *, catalogue=None):
    raw = file.read_bytes()
    n, count = struct.unpack_from('<ii',raw)
    if not 0<n<65536 or count<=0 or count%3 or len(raw)!=8+88*n+2*count:
        raise ValueError(f'Invalid stream {file}')
    records = np.frombuffer(raw,dtype='<f4',offset=8,count=n*22).reshape(n,22)
    if not np.isfinite(records).all():
        raise ValueError('Nonfinite vertex')
    keys, idx = np.unique(records[:,10:13],axis=0,return_inverse=True)
    groups = {tuple(k):np.unique(records[idx.ravel()==i,:3],axis=0) for i,k in enumerate(keys)}
    if set(groups)!=set(poses[0]):
        raise ValueError(f'Invalid rigid link inventory {file}')
    rest = np.abs(records[:,:3]-CENTER).max(axis=0)
    swept = rest.copy()
    analytic = rest.copy()
    joint = heavy_joint(catalogue or read_lod(), file.stem)
    if not np.all(records[:,13] == joint):
        raise ValueError(f'Wrong Heavy motion class {file}')
    moving = joint < 0
    if moving:
        for pose in poses:
            for key, vertices in groups.items():
                p,q,r = pose[key]
                xyz = (vertices-p) @ r.T + (q-CENTER)
                swept = np.maximum(swept, np.abs(xyz).max(axis=0))
        # Planar contact: displacement + 0.88*abs(yaw) <= .10 in mesh metres.
        # |cos| <= 1 and |sin(yaw)| <= |yaw| bound both angular terms.
        for key, vertices in groups.items():
            if key[0]!=4:
                continue
            x,y,z = vertices.astype(float).T
            pads = [np.abs(x)+.10*np.maximum(1,np.abs(z)/.88),
                    np.maximum(np.abs(y-CENTER[1]),np.abs(y+.05-CENTER[1])),
                    np.abs(z)+.10*np.maximum(1,np.abs(x)/.88)]
            analytic = np.maximum(analytic, np.max(pads,axis=1))
    if not np.isfinite(swept).all():
        raise ValueError(f'Invalid pose {file}')
    required = np.maximum(swept,analytic)
    # Preserve existing approved clearances. Round expansions outwards by cm.
    minimum = np.array([.71,.51,1.10])
    extents = np.maximum(minimum,np.ceil((required+.02)*100)/100)
    return dict(key=file.stem,sha256=hashlib.sha256(raw).hexdigest(),capture=capture_hash,
                samples=len(poses) if moving else 1,center=CENTER.tolist(),size=(extents*2).tolist(),
                sampled=swept.tolist(),feet=analytic.tolist(),required=required.tolist(),
                legacyOverflow=np.maximum(required-minimum,0).tolist())


def bake(folder, output, capture=None, *, catalogue=None):
    catalogue = catalogue or read_lod()
    if not output.exists():
        output.mkdir(parents=True)
    cases = list(motion.states())
    capture_hash = None
    if capture:
        recorded = list(motion.captured(capture))
        if {row[0] for row in recorded}!={False,True}:
            raise ValueError('Need both factions in motion log')
        cases.extend(recorded)
        capture_hash = hashlib.sha256(capture.read_bytes()).hexdigest()
    reports = []
    for side in ('CU','FS'):
        poses = [transforms(row) for row in cases if row[0]==(side=='FS')]
        for key in catalogue.keys('Heavy'+side):
            reports.append(measure(folder/(key+'.bin'), poses, capture_hash, catalogue=catalogue))
    sources = ['Walkers/WalkerFactory.cs','Walkers/Resources/WalkerPose.hlsl','Client/RidgeMotion.cs']
    inputs = [hashlib.sha256((motion.root/'Crossing/Assets'/path).read_bytes()).hexdigest() for path in sources]
    for report in reports:
        # Share one culling envelope across levels so transitions cannot change culling.
        sizes = [r['size'] for r in reports if r['key'][:7]==report['key'][:7]]
        report.update(size=np.max(sizes,axis=0).tolist(),rig=inputs,version=1)
        with (output/(report['key']+'.bounds.json')).open('x') as f:
            json.dump(report,f,indent=2,allow_nan=False)
    return reports


if __name__=='__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('buffers',type=Path)
    parser.add_argument('out',type=Path)
    parser.add_argument('--capture',type=Path)
    args = parser.parse_args()
    print(json.dumps(bake(args.buffers,args.out,args.capture),allow_nan=False))
