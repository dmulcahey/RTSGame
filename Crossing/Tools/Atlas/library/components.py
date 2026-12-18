"""Search reviewed examples in a project-local, content-pinned component manifest."""
import argparse
import csv
import hashlib
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[4]
INDEX = Path('design/review/atlas-pilots/complete/increments/library/examples.json')
KITS = 'Crossing/Assets/Valley/Resources/Valley/Kits/'
FIELDS = ('family', 'asset', 'editable', 'parameters', 'attachments', 'motion',
          'materials', 'restrictions', 'preview', 'plate', 'review', 'decision',
          'native', 'views', 'dependencies', 'scope')


def geometry(data):
    """Measure the sole native submesh. The outer bounds include animation padding."""
    counts = re.findall(r'^    indexCount: (\d+)$', data, re.M)
    extent = re.search(r'^      m_Extent: \{x: (.*?), y: (.*?), z: (.*?)\}$', data, re.M)
    if len(counts)!=1 or not extent or int(counts[0])<=0 or int(counts[0])%3:
        raise ValueError('Expected a single indexed triangle submesh')
    dimensions = [round(2*float(x), 7) for x in extent.groups()]
    if not all(0<x<1e5 for x in dimensions):
        raise ValueError('Invalid component extent')
    return dict(local_rest_metres_xyz=dimensions, triangles=int(counts[0])//3)


def verify(row, root, pins, checked):
    if any(not row.get(key) for key in FIELDS):
        raise ValueError('Incomplete component')
    if hashlib.sha256(json.dumps(row, sort_keys=True).encode()).hexdigest()!=pins.get('@'+row['kit']):
        raise ValueError('Component definition changed since review')

    def check(name):
        p = (root/name).resolve()
        if not p.is_relative_to(root.resolve()) or not p.is_file():
            raise ValueError('Missing or external input '+name)
        if name not in checked:
            if hashlib.sha256(p.read_bytes()).hexdigest()!=pins.get(name):
                raise ValueError('Stale review input '+name)
            checked.add(name)
        return p

    for name in [row['editable'],row['plate'],*row['preview'],*row['dependencies']]:
        check(name)
    if row['decision'] not in check(row['review']).read_text():
        raise ValueError('Independent decision missing')
    with check(row['native']).open() as file:
        costs = [x for x in csv.DictReader(file) if x['view'] in row['views']]
    if sorted(x['view'] for x in costs)!=sorted(row['views']):
        raise ValueError('Missing or duplicate counter frame')
    base = KITS+row['kit']
    prefab = row.get('prefab')
    binding = check(prefab).read_text() if prefab else None
    if prefab:
        check(prefab+'.meta')
        for anchor in row.get('sockets',[]):
            if '  m_Name: '+anchor+'\n' not in binding:
                raise ValueError('Missing '+anchor)
    levels = []
    for i in range(3):
        name = base+'_LOD'+str(i)+'.asset'
        info = geometry(check(name).read_text())
        guid = re.search('^guid: ([a-f0-9]{32})$',check(name+'.meta').read_text(),re.M)
        if not guid or (prefab and 'm_Mesh: {fileID: 4300000, guid: '+guid[1] not in binding):
            raise ValueError('Unbound '+name)
        levels.append(dict(path=name,level=i,**info))
    return dict(row, levels=levels, whole_scene_counters=costs)


def search(query='',asset=None,*,root=ROOT,index=INDEX):
    """All words must match. Only the selected examples need their evidence present."""
    try:
        path=root/index
        entries=json.loads(path.read_text())
        pins=json.loads(path.with_suffix('.sha256.json').read_text())
        if (not entries or len(entries)!=len({r['kit'] for r in entries}) or
                {'@'+r['kit'] for r in entries}!={k for k in pins if k.startswith('@')}):
            raise ValueError('Empty or duplicate kit manifest')
        checked=set()
        return [verify(row,root,pins,checked) for row in entries
                if (not asset or row['asset']==asset.upper()) and
                all(word in ' '.join(str(v) for k,v in row.items() if k!='dependencies').casefold()
                    for word in query.casefold().split())]
    except (OSError,KeyError,TypeError,ValueError) as exc:
        raise ValueError(f'Library unverified: {exc}') from exc


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('query',nargs='?',default='')
    parser.add_argument('--asset')
    args=parser.parse_args()
    try:
        print(json.dumps(search(args.query,args.asset),indent=2))
    except ValueError as exc:
        print(json.dumps(dict(status='unverified',reason=str(exc))))
        raise SystemExit(2)
