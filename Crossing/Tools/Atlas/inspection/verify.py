"""Verify capture inventory, camera repeatability, local response and restoration."""
import argparse
import hashlib
import json
import re
from pathlib import Path

import numpy as np
from PIL import Image
if __package__:
    from .check_workers import check_view
    from ..evidence.atlas_evidence import parse
    from ..regions import atlas_regions as regions_tool
else:
    import sys
    from check_workers import check_view
    sys.path[:0]=[str(Path(__file__).resolve().parents[1]/name) for name in ("regions","evidence")]
    from atlas_evidence import parse
    import atlas_regions as regions_tool


def metrics(image, reference, points):
    mask=regions_tool.mask(image.size,{'include':[points]})
    rgb=np.asarray(image)
    scores=regions_tool.measure(rgb,mask)
    scores['change']=regions_tool.drift(rgb[mask],np.asarray(reference)[mask])['rgb_mae']
    return scores


def matches(actual, expected):
    """Compare serialized Unity float fields at the precision of the runtime."""
    if isinstance(expected, list):
        return isinstance(actual, list) and len(actual)==len(expected) and all(
            matches(a,b) for a,b in zip(actual,expected))
    if type(expected) in (float,int) and type(actual) in (float,int):
        return np.isfinite(actual) and np.isfinite(expected) and np.float32(actual)==np.float32(expected)
    return type(actual) is type(expected) and actual==expected


def inspect(folder,plan,regions):
    log=(folder/'metal.log').read_text()
    # check_view owns each inventory. Every tagged line must also be one requested record.
    views=dict.fromkeys(case['view'] for case in plan['cases'])
    for view in views:check_view(log,view)
    if len(re.findall(r'^ATLASFIGURES\b',log,re.M))!=len(views):
        raise ValueError('Unrequested or malformed renderer inventory')
    records={}
    for line in re.findall(r'^ATLASINSPECT\b.*$',log,re.M):
        found=re.fullmatch(r'ATLASINSPECT (\S+) frame=(\d+) (eye=.*?) sun=.*? case=(\{.*\})',line)
        if not found:raise ValueError('Malformed '+line)
        label,frame,pose,raw=found.groups()
        if label in records:raise ValueError('Duplicate '+label)
        records[label]=(int(frame),pose,parse(raw))
    labels=[case['view']+'-inspect-'+case['name'] for case in plan['cases']]
    if len(set(labels))!=len(labels) or set(labels)!=set(records):
        raise ValueError(f'Missing or unrequested captures {sorted(set(labels)^set(records))}')
    results={}
    for case,label in zip(plan['cases'],labels):
        view=case['view']
        frame,pose,actual=records[label]
        for k,v in case.items():
            if k not in actual or not matches(actual[k],v):
                raise ValueError(f'Preset discrepancy {label} {k} {actual.get(k)} vs {v}')
        base=view+'-inspect-baseline.jpg'
        image=Image.open(folder/(label+'.jpg')).convert('RGB')
        original=Image.open(folder/base).convert('RGB')
        if image.size!=original.size:raise ValueError('Resolution '+label)
        if view not in results:
            if case['name']!='baseline':raise ValueError('Start every view with baseline')
            results[view]={'pose':pose,'frame':0,'cases':{}}
        row=results[view]
        if frame<row['frame']+4 or (not case.get('camera') and row['pose']!=pose):
            raise ValueError('Pose or progression '+label)
        row['frame']=frame
        row['cases'][case['name']]={k:metrics(image,original,v)
                                   for k,v in regions['regions'][view].items()}
    failures=[]
    for view,row in results.items():
        for key,tests in regions.get('checks',{}).get(view,{}).items():
            for test in tests:
                d=row['cases'][test['case']][key]['change']
                r=row['cases'][test['restore']][key]['change']
                if d<=r or d==0:failures.append([view,key,test,d,r])
    return {'captures':results,'failed_ordering':failures}


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    for key in ('folder','plan','regions'):parser.add_argument(key,type=Path)
    args=parser.parse_args()
    # Hash exactly the bytes that are parsed.
    inputs={key:getattr(args,key).read_bytes() for key in ('plan','regions')}
    result=inspect(args.folder,parse(inputs['plan']),parse(inputs['regions']))
    for key,raw in inputs.items():result[key+'_sha256']=hashlib.sha256(raw).hexdigest()
    print(json.dumps(result,indent=2,allow_nan=False))
    if result['failed_ordering']:raise SystemExit('The challenged inputs did not differ more than their restoration')
