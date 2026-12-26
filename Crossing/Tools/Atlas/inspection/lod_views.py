"""Plan and independently read a held Watch dolly through all native display levels."""
from argparse import ArgumentParser
from itertools import groupby, product
import json
from math import dist, isclose, isfinite
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[2]))
import lod
import watch_stops as stops
from Atlas.inspection.stop_geometry import LEVEL
from watch_stops import require, Inconclusive


def read_capture(folder):
    identity = json.loads(stops.read(folder/'identity.json'))
    summary = stops.recheck(folder, identity['source'])
    spec = json.loads(stops.read(folder/'request.json'))
    records = [json.loads(line) for line in stops.read(folder/'frames.jsonl').splitlines()]
    return spec, records, summary


def measure(row, catalogue, kit, group, digest, *, suppressed=False):
    """Derive extent from the actual eye, projection and scaled assembly, never the requested range."""
    profile = catalogue.policy(kit)
    info = row.get('lod')
    require(info and info['source'].lower() == digest, 'Missing --watch --lod telemetry or stale RidgeLod resource',
            Inconclusive)
    require(info['maximumLODLevel'] == 0 and info['bias'] > 0, 'Quality overrides the full level inventory')
    focal = .5 * abs(row['projection'][5])
    if profile['units'] == 'pixels':
        body = info['body']
        require(not group and body and body['actor'] == row['actor'] and body['frame'] == row['frame']
                and body['meshes'] == list(catalogue.keys(kit)), f"{row['name']} wrong or stale body, actor or levels")
        centre = stops.vec(body['centre'])
        depth = -sum(a*b for a,b in zip(row['worldToCamera'][8:12], [*centre,1]))
        require(depth > row['near'] and body['height'] > 0 and body['breadth'] >= 0
                and all(isfinite(body[k]) and body[k] > 0 for k in ('assist','detail','articulated'))
                and body['assist'] <= 1, 'Invalid body projection or detail budget')
        scale = focal * stops.SIZE[1] * body['height']
        require(isclose(scale/depth, body['pixels'], rel_tol=2e-5), 'Incorrect projected body pixels')
        data = {k:body[k] for k in ('centre','extent','height','breadth','detail','articulated','assist','meshes')}
        return data, scale, scale/depth

    collector = info.get('usesCollector') is True
    instruments = info.get('usesInstruments') is True
    if instruments:
        names = [g['path'] for g in info['groups']]
        require(row['kind']=='Scout' and not collector and not row['parts'] and
                names in (['ScoutMountCU','ScoutPaddleCU'],['ScoutFanFS']) and
                kit in names and (not group or group==kit), f"{row['name']} wrong instrument owner or groups")
        commands = []
        for name in names:
            hidden = suppressed and name==kit
            value = relative(row,catalogue,name,name,focal,hidden)
            part,_,extent = value
            tier = catalogue.select(name,extent)
            members = part['bindings'][tier]
            require(all(own for _,_,own in members) and
                    len(members)==(3 if name=='ScoutFanFS' else 1),
                    f"{row['name']} incomplete instrument group {name}")
            commands.extend((name,tier,mesh,path,hidden) for mesh,path,_ in members)
            if name==kit:
                selected=value
        require(len(info['instruments'])==len(commands), f"{row['name']} incomplete instrument draws")
        for command,expected in zip(info['instruments'],commands,strict=True):
            require_command(row,command,focal,*expected)
        return selected

    value = relative(row,catalogue,kit,group,focal,suppressed)
    if collector:
        data,_,extent = value
        tier = catalogue.select(kit,extent)
        require(row['kind']=='Worker' and len(data['bindings'][tier])==1,
                f"{row['name']} unexpected collector binding")
        mesh,path,_ = data['bindings'][tier][0]
        require_command(row,info['collector'],focal,data['path'],tier,mesh,path,suppressed)
    return value


def require_command(row,command,focal,group,tier,mesh,path,suppressed):
    require(command['actor']==row['actor'] and command['frame']==row['frame'] and
            command['group']==group and command['tier']==tier and command['visible'] is True and
            command['mirror'] is False and command['orthographic'] is False and
            command['suppressed'] is suppressed and command['path']==path and
            command['eye']==row['eye'] and isclose(command['focal'],focal,rel_tol=2e-6),
            f"{row['name']} wrong equipment, tier or lens")
    label='collector' if row['kind']=='Worker' else 'instrument'
    expected = (0,0,'',-1) if suppressed else (1,1,mesh,row['frame'])
    require((command['submitted'],command['shadows'],command['mesh'],command['draw'])==expected and
            (suppressed or (command['layer']==8 and command['materials']==['RidgeWorks'] and
             stops.numbers(command['world'],16) and stops.numbers(command['bounds'],6) and
             all(a<=b for a,b in zip(command['bounds'],command['bounds'][3:])))),
            f"{row['name']} missing, repeated or stale {label} command")


def relative(row,catalogue,kit,group,focal,suppressed):
    info=row['lod']
    candidates = [g for g in info['groups'] if (not group or g['path'] == group) and g['levels']
                  and any((m := LEVEL.fullmatch(name)) and m[1] == kit for name in g['levels'][0]['meshes'])]
    require(len(candidates) == 1, f'{kit} needs one live group, specify --group for repeated instances')
    target, = candidates
    path, levels = target['path'], target['levels']
    require(path and target['active'] and len(levels) == catalogue.count(kit), f'{path} disabled or wrong level count')
    # A group may bind several coherent parts, e.g. the two Campus bogie partitions.
    first = [LEVEL.fullmatch(name) for name in levels[0]['meshes']]
    require(all(first), f'{path} unrecognized level binding')
    members = [(m[1],m[3] or '') for m in first]
    require(len(set(members)) == len(members) and all(catalogue.count(m) == len(levels) for m,_ in members),
            f'{path} inconsistent or duplicate kit bindings')
    slices = [suffix for m,suffix in members if m == kit]
    if 'parts' in catalogue.kits[kit]:
        require(slices in ([' seat',' arm',' foil'],[' seat',' barrel']) and len(members) == len(slices),
                f'{path} missing moving partition')
    else:
        require(slices in ([''],[' | Public landing'],[' | Field landing']), f'{path} invalid mesh variant')
    paths, selected, bindings = set(), [], []
    for i, level in enumerate(levels):
        require(level['meshes'] == [catalogue.keys(m)[i]+suffix for m,suffix in members]
                and len(level['paths']) == len(level['available']) == len(members)
                and all(isclose(level['threshold'], catalogue.policy(m)['thresholds'][i], rel_tol=2e-6)
                        for m,_ in members), f'{path} wrong thresholds or members at LOD{i}')
        for name in level['paths']:
            require(name.startswith(path+'/') and name not in paths, f'{path} duplicate or misplaced renderer')
            paths.add(name)
        bindings.append([(mesh,p,m == kit) for mesh,p,(m,_) in zip(level['meshes'],level['paths'],members)])
        selected.append(path+'/' if len(slices) > 1 else next(p for _,p,own in bindings[-1] if own))
    scale = target['size'] * max(map(abs,stops.vec(target['scale']))) * info['bias'] * focal
    distance = dist(stops.vec(target['centre']),stops.vec(row['eye']))
    require(scale > 0 and distance > 0 and isfinite(scale), f'{path} invalid extent or distance')
    size = scale/distance
    tier = catalogue.select(kit, size)
    for i, level in enumerate(levels):
        expected = [not (suppressed and m == kit and (i == tier or len(slices) > 1)) for m,_ in members]
        require(level['available'] == expected, f"{row['name']} {path} unexpectedly hidden or enabled LOD{i}")
    return dict(path=path,centre=target['centre'],scale=target['scale'],size=target['size'],
                collector=info.get('usesCollector') is True,instrument=info.get('usesInstruments') is True,
                selected=selected,bindings=bindings,bias=info['bias']),scale,size


def omission(body,data,kit):
    if body:
        return '-hide-body'
    if data['instrument']:
        return '-hide-'+kit.lower()
    return '-hide-collector' if data['collector'] else '-absent'


def samples(profile, data):
    """Bracket every live boundary on both legs. Keep one-level controls useful without inventing a switch."""
    edges = set(profile['thresholds'])
    if profile['units'] == 'pixels' and len(profile['thresholds']) > 1:
        edges.update(profile['rise'])
        edges.update(profile['fall'])
        detail = data['detail'] * data['height'] / max(data['height'], data['breadth'])
        for boundary in [detail] + ([data['articulated']] if 1 in profile['motion'] else []):
            edges.update((boundary, boundary * data['assist']))
    edges = sorted(edges-{0}, reverse=True)
    points = []
    for edge in edges:
        margin = min([.04*edge] + [.24*abs(e-edge) for e in edges if e != edge])
        points.extend((edge+margin, edge-margin))
    if not points:
        height = stops.SIZE[1] if profile['units'] == 'pixels' else 1
        points = [.3*height, .1*height]
    return [('retreat', i, v) for i,v in enumerate(points)] + [
        ('approach', i, v) for i,v in reversed(list(enumerate(points)))]


def plan(seed, item, catalogue, kit, group, digest, guard):
    data, scale, _ = measure(seed,catalogue,kit,group,digest)
    require(stops.rectangle(guard) and seed['actor'] > 0 and item['camera'] == 'subject',
            'Use a subject camera, resolved actor and unrelated pixel guard')
    offset = [a-b for a,b in zip(stops.vec(data['centre']), stops.vec(seed['subject']))]
    profile = catalogue.policy(kit)
    body = profile['units'] == 'pixels'
    shots, labels, identical = [], [], []
    walk = samples(profile, data)
    for leg, index, size in walk:
        name = f'lod-{leg}-{index}'
        require(0 < scale/size < 5000,
                f'{name} {kit} needs range {scale/size:.3f} for {size:.5g} {profile["units"]}, '
                'outside the Watch pose range', Inconclusive)
        shot = dict(name=name, action='hold' if shots else 'seek', cursor=item['cursor'], actor=item['actor'],
                    camera='subject', pose=[*offset,scale/size,*item['pose'][4:]])
        shots.append(shot)
        labels.append(name)
        if body or data['collector'] or data['instrument']:
            hidden, restored = name+omission(body,data,kit), name+'-restored'
            shots += [dict(shot,name=label,action='hold') for label in (hidden,restored)]
            labels.extend((hidden,restored))
            identical.append([name, restored])
        else:
            tier = catalogue.select(kit,size)
            if tier < catalogue.count(kit):
                shot.update(isolate=data['selected'][tier], guard=guard)
                labels.extend([name+'-absent', name+'-restored'])
    spec = dict(version=1, shots=shots, expected=labels, identical=identical)
    stops.prepare(spec,seed['sourceSha256'])
    return spec, walk, data


def collector_row(row):
    # Preserve the camera callback inventory. Only the indexed contribution
    # reader consumes the separately witnessed command as a rigid mesh.
    info=row['lod']
    commands=info['instruments'] if info.get('usesInstruments') else [info['collector']]
    require(not row['parts'], f"{row['name']} both direct and instanced equipment")
    fields = ('group','path','mesh','tier','draw','materials','world','bounds','liveIndices','livePositions')
    return dict(row,parts=[{k:c[k] for k in fields if k in c} for c in commands if not c['suppressed']])


def group_draw(row, data, kit, tier, suppressed):
    expected = [] if tier is None else [(m,p,tier) for m,p,own in data['bindings'][tier]
                                         if not (suppressed and own)]
    paths = {p for level in data['bindings'] for _,p,_ in level}
    observed = [p for p in row['parts'] if p['group'] == data['path'] or p['path'] in paths]
    require(sorted((p['mesh'],p['path'],p['tier']) for p in observed) == sorted(expected)
            and all(p['group'] == data['path'] and p['draw'] == row['frame'] for p in observed),
            f"{row['name']} {kit} missing, substituted, repeated or mixed draws, expected {expected}, "
            f"observed {[(p['mesh'],p['tier']) for p in observed]}")


def body_draw(row, catalogue, kit, size, suppressed, previous=None):
    body = row['lod']['body']
    profile = catalogue.policy(kit)
    tier, prior = body['tier'], body['prior']
    require(type(tier) is int and tier in catalogue.levels(kit) and type(prior) is int and prior in catalogue.levels(kit),
            f"{row['name']} invalid held body level")
    require(prior == tier and body['selected'] == catalogue.select(kit,size,prior),
            f"{row['name']} unstable held body or wrong hysteresis decision")
    articulated = max((i for i,m in enumerate(profile['motion']) if m == 1), default=-1)
    detail = size * max(1, body['breadth']/body['height'])
    for before in (prior, previous):
        raw = catalogue.select(kit,size,before)
        if 0 <= articulated < raw and size >= body['articulated']*(
                body['assist'] if before is not None and before <= articulated else 1):
            raw = articulated
        eligible = raw == 1 and detail >= body['detail']*(body['assist'] if before == 0 else 1)
        require((tier == raw or tier == 0 and eligible) and body['motion'] == profile['motion'][tier],
                f"{row['name']} invalid body selection, promotion or motion after level {before}")
    keys = catalogue.keys(kit)
    expected = (0, '', 0, '') if suppressed else (1, keys[tier], 1, keys[max(tier, profile['shadow'])])
    require(body['suppressed'] is suppressed and
            (body['submitted'], body['mesh'], body['shadows'], body['shadow']) == expected,
            f"{row['name']} wrong body or caster submission")
    return tier


def body_visibility(folder, main, hidden, data, guard):
    # A deformed instanced chassis has no static face mask. Check the actual
    # swept volume and a separate guard, and report the narrower evidence.
    import numpy as np
    camera = np.array(main['projection']).reshape(4,4) @ np.array(main['worldToCamera']).reshape(4,4)
    corners = [(c-e,c+e) for c,e in zip(stops.vec(data['centre']),stops.vec(data['extent']))]
    clip = np.array([camera @ [*p,1] for p in product(*corners)])
    require(np.all(clip[:,3] > 0) and np.all(abs(clip[:,:3]) <= clip[:,3:]), 'Clipped body', Inconclusive)
    projected = (clip[:,:2]/clip[:,3:] * [1,-1]+1)*np.array(stops.SIZE)/2
    x0,y0 = np.floor(projected.min(axis=0)).astype(int)
    x1,y1 = np.ceil(projected.max(axis=0)).astype(int)
    x,y,w,h = guard
    changed = stops.delta(folder, main['name'], hidden['name'])
    require((x+w <= x0 or x >= x1 or y+h <= y0 or y >= y1) and not changed[y:y+h,x:x+w].any(),
            'Body guard overlapped or changed', Inconclusive)
    pixels = int(np.count_nonzero(changed[y0:y1,x0:x1]))
    require(pixels > 0, 'No visible contribution within body bounds', Inconclusive)
    return pixels


def inspect(folder, request, records, summary, seed, expected, catalogue, kit, group, digest, guard):
    spec, walk, data = expected
    require(stops.canonical(request) == stops.canonical(spec) and [r['name'] for r in records] == spec['expected'],
            'Missing, substituted, repeated or reordered transition or control')
    profile = catalogue.policy(kit)
    body = profile['units'] == 'pixels'
    rows = {r['name']:r for r in records}
    result, changes = [], []
    for leg, index, target in walk:
        name = f'lod-{leg}-{index}'
        main = rows[name]
        culled = not body and catalogue.select(kit,target) == catalogue.count(kit)
        batch = not body and (data['collector'] or data['instrument'])
        hidden = omission(body,data,kit)
        labels = [name] if culled else [name, name+hidden, name+'-restored']
        for i,label in enumerate(labels):
            row = rows[label]
            stops.match(seed,row,stops.POSITION+stops.PRIVATE+stops.SUBJECT+stops.LIGHT+
                        ('build','unity','quality','gpu','cue','rotation','fov'))
            stops.match(main,row,stops.CAMERA)
            current, _, size = measure(row,catalogue,kit,group,digest,suppressed=i == 1)
            require(current == data and isclose(size,target,rel_tol=5e-5),
                    f'{label} group, extent or projected size changed, expected {target}, observed {size}')
            if body:
                require(stops.parts(main) == stops.parts(row), f'{label} unrelated equipment changed')
                actual = body_draw(row,catalogue,kit,size,i == 1,
                                   result[-1]['tier'] if result else None)
            else:
                actual = catalogue.select(kit,size)
                group_draw(collector_row(row) if batch else row,data,kit,None if culled else actual,i == 1)
            if i == 0:
                tier = actual
            else:
                require(tier == actual and (i != 2 or main['pixelsSha256'] == row['pixelsSha256']),
                        f'{label} control changed tier or failed to restore pixels')
        if culled:
            pixels, triangles = 0, None
        elif body:
            pixels, triangles = body_visibility(folder,main,rows[labels[1]],data,guard), None
        else:
            if batch:
                evidence = {name+suffix:collector_row(rows[label]) for suffix,label in
                            zip(('', '-absent', '-restored'),labels,strict=True)}
                if data['instrument']:
                    others=[p for p in stops.parts(evidence[name]) if p['group']!=kit]
                    require(others==stops.parts(evidence[name+'-absent']),
                            f'{name} suppression changed another instrument')
                proof = stops.visibility(folder,dict(name=name,isolate=data['selected'][tier],guard=guard),evidence)
            else:
                proof = summary['coverage'][name]
            meshes = [m for m,_,own in data['bindings'][tier] if own]
            require(proof['parts'] == len(meshes) and sorted(proof['sources']) == sorted(meshes)
                    and proof['onMesh'] > 0 and not proof['unverified'], f'{name} no isolated indexed contribution')
            pixels, triangles = proof['onMesh'], proof['triangles']
            if 'parts' in catalogue.kits[kit]:
                require(triangles*3 == catalogue.kits[kit]['parts'][tier]['total'],
                        f'{name} missing or repeated native triangles across moving parts')
        extent = size if body else size * stops.SIZE[1] / data['bias']
        area = pixels / (extent*extent)
        if result and tier != result[-1]['tier']:
            before = result[-1]
            changes.append(dict(leg=leg, levels=[before['tier'],tier], shots=[before['name'],name],
                                normalizedAreaDelta=area-before['normalizedArea']))
        result.append(dict(name=name, leg=leg, tier=tier, projected=size, pixels=extent,
                           contribution=pixels, normalizedArea=area, triangles=triangles))
    levels = list(catalogue.levels(kit))
    if profile['thresholds'][-1] > 0:
        levels.append(catalogue.count(kit))
    for leg,ordered in [('retreat',levels),('approach',levels[::-1])]:
        seen = [tier for tier,_ in groupby(r['tier'] for r in result if r['leg']==leg)]
        require(seen == ordered, f'{kit} {leg} skipped or oscillating levels, expected {ordered}, saw {seen}', Inconclusive)
    return dict(kit=kit, profile=profile['id'], source=digest, actor=seed['actor'], state=seed['authority'],
                build=seed['build'], recording=seed['sourceSha256'], guard=guard, seed=seed['name'],
                group=data.get('path'), levels=catalogue.count(kit), samples=result, transitions=changes,
                evidence=('instanced swept bounds' if body else
                          'indexed collector command' if data['collector'] else
                          'indexed instrument commands' if data['instrument'] else 'indexed native faces'),
                metadata=summary['metadata'],
                visual_verdict='unverified')


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('seed', type=Path, help='verified Watch sequence with the measured subject')
    parser.add_argument('shot', help='subject shot in the seed')
    parser.add_argument('kit', help='exact native RidgeLod kit name')
    parser.add_argument('--group', help='exact draw group path for repeated instances')
    parser.add_argument('--guard', type=int, nargs=4, default=[0,0,40,40])
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument('--plan', type=Path, help='new private Watch sequence request')
    mode.add_argument('--verify', type=Path, help='completed Watch sequence directory')
    args = parser.parse_args()
    try:
        catalogue = lod.read()
        digest = stops.sha((lod.ROOT/lod.SOURCE).read_bytes())
        spec, records, _ = read_capture(args.seed)
        seed, = [r for r in records if r['name'] == args.shot]
        item, = [s for s in spec['shots'] if s['name'] == args.shot]
        call = catalogue,args.kit,args.group,digest,args.guard
        expected = plan(seed,item,*call)
        if args.plan:
            with args.plan.open('xb') as stream:
                stream.write(stops.canonical(expected[0]))
            print(json.dumps(dict(kit=args.kit, samples=len(expected[1]), frames=len(expected[0]['expected']))))
        else:
            identity, current = (json.loads(stops.read(folder/'identity.json')) for folder in (args.seed,args.verify))
            require(identity['inputs'] == current['inputs'], 'Seed and walk used different players or harnesses')
            result = inspect(args.verify,*read_capture(args.verify),seed,expected,*call)
            print(json.dumps(result,allow_nan=False))
    except (ValueError, KeyError, TypeError, IndexError, OSError) as e:
        parser.exit(2, f'LOD inspection {"inconclusive" if isinstance(e,Inconclusive) else "failed"}: {e}\n')


if __name__ == '__main__':
    main()
