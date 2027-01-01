"""Search reviewed examples in a project-local, content-pinned component manifest."""
import argparse
from collections import Counter
import csv
import hashlib
import json
import os
import re
import sys
from datetime import datetime, timezone
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from evidence import atlas_evidence as ledger

ROOT = Path(__file__).resolve().parents[4]
INDEX = Path('design/review/atlas-pilots/complete/increments/library/examples.json')
REVIEW = INDEX.with_suffix('.review.json')
CONTRACTS = INDEX.parents[2]/'workflow/contracts'
KITS = 'Crossing/Assets/Valley/Resources/Valley/Kits/'
FIELDS = ('family', 'asset', 'editable', 'parameters', 'attachments', 'motion',
          'materials', 'restrictions', 'preview', 'plate', 'review', 'decision',
          'native', 'views', 'dependencies', 'scope')
REVIEWED_LEVELS = range(3)  # Frozen examples only. Current kits use the game's LOD catalogue.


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


def _file(root, name):
    path = root/name
    if Path(name).is_absolute() or path.resolve() != path or not path.is_file():
        raise ValueError('Missing or external input '+str(name))
    return path


def _matches_digest(path, expected, checked):
    key = (path, expected)
    if key in checked:
        return True
    if hashlib.sha256(path.read_bytes()).hexdigest() != expected:
        return False
    checked.add(key)
    return True


def reviewed(row, root, pins, checked):
    """The private catalogue pins the historical assembly, never a current approval."""
    cohort = ledger.parse(_file(root, REVIEW).read_bytes())
    asset = row['asset']
    if (type(cohort['version']) is not int or cohort['version'] != 1 or
            cohort['pins'] != ledger.digest(pins) or asset not in cohort['assemblies'] or
            not re.fullmatch(r'[A-Z]{2}-[A-Z0-9][0-9]{2}', asset)):
        raise ValueError('Unreviewed component inventory')
    binding = cohort['assemblies'][asset]
    directory = CONTRACTS/asset
    contract = ledger.parse(_file(root, directory/'contract.json').read_bytes())
    folder = _file(root, directory/'history.jsonl').parent
    history = ledger.history(folder)
    if (not history or history[-1]['hash'] != binding['head'] or
            (contract['asset'], contract['revision']) != (asset, binding['revision'])):
        raise ValueError('Changed review history or revision '+asset)
    checks = {entry['event']['check']:entry for entry in history if entry['event']['kind']=='check'}
    for name in ('complete_review', 'unity'):
        entry = checks[name]
        event = entry['event']
        if (entry['asset'] != asset or entry['revision'] != binding['revision'] or
                event['status'] != 'pass' or not ledger.text(event['reviewer']) or
                event['reviewer'].strip().casefold() == contract['author'].strip().casefold() or
                entry['signature'] != ledger.fingerprint(contract, name, entry['inputs'])):
            raise ValueError('Unverified historical '+name+' for '+asset)
    review = checks['complete_review']
    if review['inputs'] != checks['unity']['inputs']:
        raise ValueError('Different reviewed and player inputs '+asset)
    identity = {key:value for key,value in contract.items()
                if key not in ('revision','inputs','checks')}
    if review['inputs']['contract'] != ledger.digest(identity):
        raise ValueError('Changed historical contract '+asset)
    for name in (row['review'], *row['preview']):
        relative = os.path.relpath(root/name, folder)
        if not pins.get(name) or review['proof'].get(relative) != pins[name]:
            raise ValueError('Missing independent evidence '+name)
    proof = checks['unity']['proof']
    if not isinstance(proof, dict) or not proof:
        raise ValueError('Missing historical unity evidence '+asset)
    for name, expected in proof.items():
        path = Path(os.path.normpath(folder/name))
        if not path.is_relative_to(root):
            raise ValueError('External historical unity evidence '+name)
        relative = path.relative_to(root)
        if not _matches_digest(_file(root, relative), expected, checked):
            raise ValueError('Stale review input '+str(relative))
    return dict(asset=asset, revision=review['revision'], status=review['event']['status'],
                reviewer=review['event']['reviewer'], evidence=review['hash'],
                scope='historical assembly only')


def verify(row, root, pins, checked):
    if any(not row.get(key) for key in FIELDS):
        raise ValueError('Incomplete component')
    if hashlib.sha256(json.dumps(row, sort_keys=True).encode()).hexdigest()!=pins.get('@'+row['kit']):
        raise ValueError('Component definition changed since review')

    def check(name):
        path = _file(root, name)
        if not _matches_digest(path, pins.get(name), checked):
            raise ValueError('Stale review input '+name)
        return path

    for name in [row['editable'],row['plate'],row['review'],*row['preview'],*row['dependencies']]:
        check(name)
    decision = reviewed(row, root, pins, checked)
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
    if {p.name for p in (root/KITS).glob(row['kit']+'_LOD*.asset')} != {
            f"{row['kit']}_LOD{i}.asset" for i in REVIEWED_LEVELS}:
        raise ValueError('Historical review level inventory changed '+row['kit'])
    levels = []
    for i in REVIEWED_LEVELS:
        name = base+'_LOD'+str(i)+'.asset'
        info = geometry(check(name).read_text())
        guid = re.search('^guid: ([a-f0-9]{32})$',check(name+'.meta').read_text(),re.M)
        if not guid or (prefab and 'm_Mesh: {fileID: 4300000, guid: '+guid[1] not in binding):
            raise ValueError('Unbound '+name)
        levels.append(dict(path=name,level=i,**info))
    return dict(row, decision=decision, assembly='unverified', levels=levels, whole_scene_counters=costs)


def _matches(row, query, asset):
    haystack = ' '.join(str(v) for k,v in row.items() if k!='dependencies').casefold()
    return ((not asset or row.get('asset')==asset.upper()) and
            all(word in haystack for word in query.casefold().split()))


def _guid(path):
    values = re.findall(r'^guid: ([a-f0-9]{32})$', path.read_text(), re.M)
    return values[0] if len(values)==1 and int(values[0],16) else None


def _observe(row, root, pins, duplicate, ids, checked):
    """Inspect actual files independently. Never copy an old verdict to this assembly."""
    kit = row['kit']
    base = KITS+kit
    changes, present = {}, {}

    def observe(name):
        if not isinstance(name, str) or not name:
            return None
        path = root/name
        if (path.resolve()!=path or not path.is_relative_to(root) or not path.is_file()):
            changes[name] = 'missing or external'
            return None
        present[name] = path
        if not pins.get(name):
            changes[name] = 'missing digest'
        elif not _matches_digest(path, pins[name], checked):
            changes[name] = 'changed'
        return path

    editable = row.get('editable')
    prefab = row.get('prefab')
    for name in [editable, row.get('plate'), row.get('review'), row.get('native'),
                 *(row.get('preview') or []), *(row.get('dependencies') or [])]:
        observe(name)
    if duplicate:
        changes['@'+kit] = 'duplicate kit'
    elif not pins.get('@'+kit):
        changes['@'+kit] = 'missing digest'
    elif hashlib.sha256(json.dumps(row, sort_keys=True).encode()).hexdigest()!=pins['@'+kit]:
        changes['@'+kit] = 'changed definition'

    def identity(name):
        meta = observe(name+'.meta')
        guid = _guid(meta) if meta else None
        if meta and (not guid or ids[guid]!=1):
            changes[name+'.meta'] = 'missing or duplicate GUID'
        return guid

    binding = observe(prefab) if prefab else None
    prefab_id = identity(prefab) if prefab else None
    levels = []
    directory = root/KITS
    if directory.resolve() == directory:
        for p in sorted(directory.glob(kit+'_LOD*.asset')):
            match = re.fullmatch(re.escape(kit)+r'_LOD([0-9]+)\.asset', p.name)
            if not match:
                changes[KITS+p.name] = 'unexpected name'
                continue
            name = KITS+p.name
            if not observe(name):
                continue
            guid = identity(name)
            level = dict(path=name, guid=guid, level=int(match[1]), sha256=hashlib.sha256(p.read_bytes()).hexdigest())
            text = p.read_text()
            local = re.search(r'^--- !u!43 &(\d+)$',text,re.M)
            level['local_id'] = int(local[1]) if local else None
            level['prefab_link'] = (None if not prefab else
                bool(binding and guid and 'm_Mesh: {fileID: 4300000, guid: '+guid in binding.read_text()))
            if level['local_id']!=4300000 or level['prefab_link'] is False:
                changes[name] = 'unbound or missing native ID'
            try:
                level.update(geometry(text))
            except ValueError as exc:
                changes[name] = str(exc)
            levels.append(level)
    for i in REVIEWED_LEVELS:
        name = base+f'_LOD{i}.asset'
        if name not in present:
            changes[name] = 'missing level'
    if len(levels)>len(REVIEWED_LEVELS):
        changes[base] = 'additional levels'
    try:
        verify(row, root, pins, checked)
    except (KeyError, TypeError, ValueError, OSError) as exc:
        if not changes:
            changes['@'+kit] = str(exc)
    review = present.get(row.get('review'))
    return dict(kit=kit, family=row.get('family'), asset=row.get('asset'), editable=editable,
                source='unknown' if editable not in present else changes.get(editable, 'matches'),
                prefab=prefab, prefab_guid=prefab_id, levels=levels,
                matching_native=sum(l['sha256']==pins.get(l['path']) for l in levels),
                scope=row.get('scope'), review=row.get('review'), plate=row.get('plate'),
                review_date=row.get('review_date') or 'unknown',
                record_modified_utc=(datetime.fromtimestamp(review.stat().st_mtime,timezone.utc).isoformat()
                                     if review else None), changed_inputs=changes,
                status='unverified' if changes else 'matches record', assembly='unverified')


def search(query='',asset=None,*,root=ROOT,index=INDEX,discover=False):
    """All words must match. Strict search is the only route returning reviewed examples."""
    try:
        root = root.resolve()
        if discover and index == INDEX:
            if __package__:
                from . import uses
            else:
                import uses
            # Designs and native kits don't depend on the reviewed-example index.
            if asset and not query and not re.fullmatch(r'[A-Z]{2}-[A-Z]\d{2}', asset.upper()):
                result = uses.plan(root, '', design=asset)
                return [result] if result else []
        path = _file(root, (root/index).relative_to(root))
        entries = json.loads(path.read_bytes(), object_pairs_hook=ledger.obj)
        if (not isinstance(entries,list) or not entries or
            any(not isinstance(r,dict) or not re.fullmatch('[A-Za-z0-9_]+',r.get('kit','')) for r in entries)):
            raise ValueError('Empty or malformed kit manifest')
        pinfile = path.with_suffix('.sha256.json')
        pins = {} if discover and not pinfile.exists() else ledger.parse(
            _file(root, pinfile.relative_to(root)).read_bytes())
        if not isinstance(pins,dict):
            raise ValueError('Malformed pin inventory')
        selected = [row for row in entries if _matches(row, query, asset)]
        names = Counter(r['kit'].casefold() for r in entries)
        checked = set()
        if discover:
            directory = root/KITS
            metas = set(directory.glob('*.meta')) if directory.resolve()==directory else set()
            metas.update(root/(r['prefab']+'.meta') for r in entries if r.get('prefab'))
            ids = Counter(_guid(p) for p in metas if p.is_relative_to(root) and p.resolve()==p and p.is_file())
            rows = [_observe(row,root,pins,names[row['kit'].casefold()]>1,ids,checked) for row in selected]
            if rows and index == INDEX:
                # Keep the pinned review's author and decision separate from the current edit route.
                current = uses.BlenderSources(uses.Bindings(root),uses.references(root)[0])
                for row in rows:
                    row['historical_owner'],row['historical_source'] = row['editable'],row['source']
                    if row['kit'] in current.kits:
                        row.update(current.check(row['kit'],{}))
                    else:
                        row.update(editable=None,source='refused',refusal='Missing native group '+row['kit'])
            return rows
        if (len(entries)!=len(names) or
                {'@'+r['kit'] for r in entries}!={k for k in pins if k.startswith('@')}):
            raise ValueError('Empty or duplicate kit manifest')
        return [verify(row,root,pins,checked) for row in selected]
    except (OSError,KeyError,TypeError,ValueError) as exc:
        raise ValueError(f'Library unverified: {exc}') from exc


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('query',nargs='?',default='')
    parser.add_argument('--asset')
    parser.add_argument('--discover',action='store_true',help='Read current and stale rows without granting approval')
    args=parser.parse_args()
    try:
        print(json.dumps(search(args.query,args.asset,discover=args.discover),indent=2))
    except ValueError as exc:
        print(json.dumps(dict(status='unverified',reason=str(exc))))
        raise SystemExit(2)
