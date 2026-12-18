"""Cross-check a complete assembly preset against actual files, frame witnesses and motion."""
import argparse
import json
from pathlib import Path
import math

from PIL import Image, ImageChops, ImageStat
from observations import inspector_frames, trajectories

def centered(camera, projection, bounds):
    """Test the submitted mesh AABB center. Visibility of extremities requires separate review."""
    x,y,z,w=camera[3:7]
    a,b,c,d=projection
    u,v,t=((bounds[i]+bounds[i+3])/2-camera[i] for i in range(3))
    # Invert the camera quaternion and project along Unity's positive local Z.
    i,j,k=y*t-z*v-w*u,z*u-x*t-w*v,x*v-y*u-w*t
    X,Y,Z=u+2*(y*k-z*j),v+2*(z*i-x*k),t+2*(x*j-y*i)
    return (Z>0 and all(map(math.isfinite,(X,Y,Z,a,b,c,d))) and
            abs(a*X/Z-c)<=1 and abs(b*Y/Z-d)<=1)

def check_controls(folder, controls, changes, issues):
    """Preserve registered context outside the LODGroup under test, including absent captures."""
    results={}
    for control in controls:
        with Image.open(folder/control['baseline']) as image:
            baseline=image.convert('RGB')
        if list(baseline.size)!=control['size']:
            raise ValueError('control resolution changed')
        for label in control['labels']:
            if label not in changes:
                raise ValueError('missing control '+label)
            for suffix in ('.png','-absent.png'):
                name=label+suffix
                with Image.open(folder/name) as image:
                    if image.size!=baseline.size:
                        raise ValueError('control size mismatch '+name)
                    for feature,box in control['regions'].items():
                        x,y,r,b=box
                        if not (0<=x<r<=image.width and 0<=y<b<=image.height):
                            raise ValueError('invalid control region '+feature)
                        diff=ImageChops.difference(baseline.crop(box),image.crop(box).convert('RGB'))
                        error=sum(ImageStat.Stat(diff).mean)/3
                        results.setdefault(name,{})[feature]=error
                        if error>control['max_rgb_mae']:
                            issues.append([name,feature,'protected region differs from driver',error])
    return results

def verify(folder, plan, controls=None):
    source=plan.read_bytes()
    if source!=(folder/'atlas-plan.json').read_bytes():
        raise ValueError('expected and applied assembly plans differ')
    expected=json.loads(source)['cases']
    rows=[json.loads(line) for line in (folder/'atlas-frames.jsonl').read_text().splitlines()]
    pending={(c['asset'],c['name']):c for c in expected}
    if len(pending)!=len(expected):raise ValueError('duplicate request')
    details=inspector_frames(rows)
    motion=trajectories(folder/'atlas-motion.jsonl')
    issues=details['problems']+motion['problems']
    changes={}
    for row in rows:
        key=row['asset'],row['name']
        c=pending.pop(key)
        label='-'.join(key)
        if any(row[k]!=c[k] for k in ('view','forced')) or row['scope']!=('standalone' if c.get('standalone') else c['kit']):
            issues.append([label,'selection differs'])
        if row['image']!=label+'.png' or row['absent']!=label+'-absent.png':
            raise ValueError('unexpected capture filename')
        with Image.open(folder/row['image']) as a,Image.open(folder/row['absent']) as b:
            if a.size!=b.size:raise ValueError('changed target size')
            delta=ImageChops.difference(a.convert('RGB'),b.convert('RGB'))
            changes[label]=delta.getbbox()
            if not changes[label]:issues.append([label,'absence control had no visible effect'])
        meshes=[p for p in row['renderers'] if p['draw']>=0 and p['mesh']]
        if meshes and not any(centered(row['camera'],row['projection'],p['bounds']) for p in meshes):
            issues.append([label,'all observed mesh centers outside image'])
        for part in row['renderers']:
            if part['draw']>=0 and (not part['materials'] or not all(part['shaders']) or not all(part['materials'])):
                issues.append([label,part['path'],'missing visible binding'])
    issues.extend([key,'missing capture'] for key in sorted(pending))
    context=check_controls(folder,controls or [],changes,issues)
    return dict(problems=issues,frames=details,motion=motion,delta_rectangles=changes,context=context)

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('folder',type=Path)
    p.add_argument('plan',type=Path)
    p.add_argument('--controls',type=Path)
    args=p.parse_args()
    result=verify(args.folder,args.plan,json.loads(args.controls.read_text()) if args.controls else None)
    print(json.dumps(result,indent=2,allow_nan=False))
    raise SystemExit(1 if result['problems'] else 0)
