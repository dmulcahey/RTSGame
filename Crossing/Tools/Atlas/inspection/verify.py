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
    from ..regions import atlas_regions as regions_tool
else:
    import sys
    from check_workers import check_view
    sys.path.insert(0,str(Path(__file__).resolve().parents[1]/"regions"))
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
    records={}
    observed={label:json.loads(raw) for label,raw in re.findall(r'^ATLASINSPECT (\S+) .*? case=(\{.*\})$',log,re.M)}
    for label,frame,pose in re.findall(r'^ATLASINSPECT (\S+) frame=(\d+) (eye=.*?) sun=',log,re.M):
        if label in records:raise ValueError('Duplicate '+label)
        records[label]=(int(frame),pose)
    results={}
    for case in plan['cases']:
        view=case['view']
        label=view+'-inspect-'+case['name']
        frame,pose=records.pop(label)
        if 'channel' in case:
            actual=observed[label]
            for k,v in case.items():
                if k not in actual or not matches(actual[k],v):
                    raise ValueError(f'Preset discrepancy {label} {k} {actual.get(k)} vs {v}')
        base=view+'-inspect-baseline.jpg'
        image=Image.open(folder/(label+'.jpg')).convert('RGB')
        original=Image.open(folder/base).convert('RGB')
        if image.size!=original.size:raise ValueError('Resolution '+label)
        if view not in results:
            check_view(log, view)
            if case['name']!='baseline':raise ValueError('Start every view with baseline')
            results[view]={'pose':pose,'frame':0,'cases':{}}
        row=results[view]
        if frame<row['frame']+4 or (not case.get('camera') and row['pose']!=pose):
            raise ValueError('Pose or progression '+label)
        row['frame']=frame
        row['cases'][case['name']]={k:metrics(image,original,v)
                                   for k,v in regions['regions'][view].items()}
    if records:raise ValueError('Unexpected captures '+repr(records))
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
    result=inspect(args.folder,json.loads(args.plan.read_text()),json.loads(args.regions.read_text()))
    result['regions_sha256']=hashlib.sha256(args.regions.read_bytes()).hexdigest()
    result['plan_sha256']=hashlib.sha256(args.plan.read_bytes()).hexdigest()
    print(json.dumps(result,indent=2,allow_nan=False))
    if result['failed_ordering']:raise SystemExit('The challenged inputs did not differ more than their restoration')
