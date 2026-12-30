"""Private sequence planning and independent readback for the Watch diagnostics player."""
import csv
from functools import cache
import hashlib
import json
from math import isfinite, isclose
import os
from pathlib import Path
import re
import stat

import feature_evidence

SIZE = (1440, 900)
INSPECTION = Path(__file__).resolve().parent / 'Atlas/inspection'
CAMERA = ('camera', 'eye', 'rotation', 'centre', 'distance', 'fov', 'near', 'far', 'projection', 'worldToCamera')
POSITION = ('sourceSha256', 'tick', 'first', 'applied', 'last', 'pov', 'seats', 'paired', 'authority', 'board', 'surveyStamp', 'rules', 'paused')
PRIVATE = ('packet', 'serial', 'through', 'contacts', 'owners', 'sight', 'events')
LIGHT = ('sky', 'sun', 'key', 'channel', 'environment')
SUBJECT = ('actor', 'kind', 'seat', 'x', 'y', 'heading', 'subject')
DRAW = ('drawTargets', 'drawCallbacks')
PRESENTATION = ('seconds', 'rate', 'rendered', 'settled', 'cue')


class Inconclusive(ValueError):
    """No artistic verdict can be inferred from an unmatched or obscured view."""


def require(ok, message, error=ValueError):
    if not ok:
        raise error(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def read(path):
    require(path.is_file() and not path.is_symlink(), f'Missing regular input {path}')
    return path.read_bytes()


def survey_code(stamp):
    """The display label folds two halves. Match the full stamp for geometry."""
    require(isinstance(stamp, str) and re.fullmatch('[0-9A-F]{16}', stamp), 'Malformed survey stamp')
    return f'{int(stamp[:8], 16) ^ int(stamp[8:], 16):08X}'


def survey_key(receipt):
    code, stamp = receipt.get('BoardCode'), receipt.get('SurveyStamp')
    require(code == survey_code(stamp), 'Inconsistent survey label and stamp')
    return code, stamp


def valid_hash(s):
    return isinstance(s, str) and re.fullmatch('[a-fA-F0-9]{64}', s)


def integers(obj, names):
    return all(type(obj.get(k)) is int and -(2**31) <= obj[k] < 2**31 for k in names)


def event_serial(value):
    # The signed Int64 stream starts at one. A cursor of zero precedes the first event.
    return type(value) is int and 0 <= value < 2**63


def resolution(values):
    # Unity accepts Int32 dimensions. The running device owns texture admission.
    require(isinstance(values, (tuple, list)) and len(values) == 2 and
            all(type(n) is int and 0 < n < 2**31 for n in values),
            'Resolution requires two positive 32-bit dimensions')
    return tuple(values)


def requested_size(folder):
    from workspace import unique
    case = json.loads(read(folder/'case.json'), object_pairs_hook=unique)
    require(case.get('configuration') == 'fixed', 'Replay requires the fixed configuration')
    return resolution((case.get('width'), case.get('height')))


def check_experiment_size(config, size):
    # WatchMetal owns a fixed reference output and a separate half-size input.
    require(size == SIZE or 'arm' not in config, 'Use the reference resolution for MetalFX trials')


@cache
def participant_limits():
    """Read the verified capacity once per launcher, never once per frame."""
    import scale
    limits = scale.check(scale.ROOT, scale.decode(scale.SOURCE.read_bytes()))["limits"]
    return limits["players"], limits["participants"]


def roster_size(count, paired):
    minimum, maximum = participant_limits()
    require(type(count) is int and minimum <= count <= maximum and type(paired) is bool and
            (not paired or count == minimum), 'Invalid replay roster')
    return count


ALIASES = {"all": -1, "west": 0, "east": 1}


def viewpoint(token, replay):
    if token in ALIASES:
        return ALIASES[token]
    paired, maximum = participant_limits()
    limit = maximum if replay else paired
    require(re.fullmatch(r"0|[1-9][0-9]{0,9}", token) and int(token) < limit,
            f"Choose all, west, east or a seat ID from 0 to {limit-1}")
    return int(token)


def case_roster(case):
    count = roster_size(case.get("seats"), case.get("paired"))
    draw = case.get("draw")
    # The worker and player supply RidgeOutcome.Draw independently. Its
    # value must be disjoint from every admissible ID, including vacant IDs.
    require(type(draw) is int and participant_limits()[1] <= draw < 2**31, 'Invalid draw code')
    return count, draw


def outcome(winner, count, draw):
    require(type(winner) is int and (winner == draw or -1 <= winner < count), 'Invalid winner')
    return 'draw' if winner == draw else winner


def check_packets(packets, count):
    require(isinstance(packets, list) and len(packets) == count and all(map(valid_hash, packets)) and
            len({p.lower() for p in packets}) == count, 'Missing, repeated or malformed private seat hash')


def live_roster(fields):
    require(fields.get('paired') in ('True', 'False') and all(
        re.fullmatch(r'[1-9][0-9]{0,9}', fields.get(key, '')) for key in ('seats', 'draw')),
        'Missing or malformed player roster')
    return dict(seats=int(fields['seats']), paired=fields['paired'] == 'True', draw=int(fields['draw']))


def seat_rows(path, roster, cycles, ticks, warmup, *, fresh_menu=False):
    count, draw = case_roster(roster)
    require(type(cycles) is int and (cycles==0 and count==2 and ticks==warmup if fresh_menu else cycles>0)
            and all(type(n) is int and n > 0 for n in (ticks, warmup)) and warmup <= ticks,
            'Invalid live cycle schedule')
    with path.open(newline='') as stream:
        table = csv.DictReader(stream, strict=True)
        require(table.fieldnames == ['cycle','tick','winner','seat','hash'], 'Unexpected seat packet columns')
        rows = list(table)
    require(len(rows) == (cycles+1)*count, 'Incomplete seat packet lifecycle')
    for index, row in enumerate(rows):
        cycle, seat = divmod(index, count)
        require(None not in row and row['cycle'] == str(cycle) and row['seat'] == str(seat) and
                row['tick'] == str(ticks if cycle else warmup) and
                row['winner'] == rows[cycle*count]['winner'] and
                re.fullmatch(r'-1|0|[1-9][0-9]{0,9}', row['winner'] or ''),
                f'Wrong final packet position or winner at cycle {cycle}, seat {seat}')
        if seat == 0:
            outcome(int(row['winner']), count, draw)
            check_packets([r['hash'] for r in rows[index:index+count]], count)
    return rows


def declared_roster(original):
    count = roster_size(original.get('SeatCount'), original.get('paired'))
    participants = original.get('participants')
    if original['paired']:
        require(participants is None, 'Unexpected paired roster')
    else:
        require(isinstance(participants, list) and len(participants) == count and
                all(isinstance(row, dict) and type(row.get('Id')) is int and row['Id'] == i
                    for i, row in enumerate(participants)), 'Invalid replay participant IDs')
    return count


def numbers(v, size):
    return len(v) == size and all(type(x) in (float, int) and isfinite(x) and abs(x) < 3.4e38 for x in v)


def channels():
    # Source and overlay share this order. A missing preset must stop before player launch.
    source = (INSPECTION / 'AtlasInspection.cs').read_text()
    declared = re.search(r'string\[\]\s+Channels\s*=\s*\{([^}]+)\}', source)
    require(declared, 'Cannot locate Atlas inspection channels')
    return re.findall('"([a-z]+)"', declared[1])


def rectangle(box, size=SIZE):
    if not isinstance(box, list) or len(box) != 4 or any(type(n) is not int for n in box):
        return False
    x, y, w, h = box
    return x >= 0 and y >= 0 and w > 0 and h > 0 and x+w <= size[0] and y+h <= size[1]


def motion_history(shots, labels):
    """Return the prepared path from the last cut, including earlier lenses and holds."""
    index = {shot['name']: i for i, shot in enumerate(shots)}
    require(len(labels) >= 2 and all(name in index for name in labels), 'Missing motion stops')
    start = index[labels[0]]
    while start and shots[start]['action'] not in ('seek', 'switch'):
        start -= 1
    for left, right in zip(labels, labels[1:]):
        a, b = index[left], index[right]
        require(a < b and shots[a]['tick'] < shots[b]['tick'],
                f'{right} motion needs ordered, advancing stops')
        # prepare already proves a step advances one tick and a hold preserves
        # the operation. A cut clears wakes and cues even on the same seat.
        for shot in shots[a+1:b+1]:
            require(shot['action'] in ('step', 'hold'),
                    f"{shot['name']} interrupts motion history with {shot['action']}")
    return shots[start:index[labels[-1]]+1]


def prepare(request, source, size=SIZE, *, lod=False):
    """Resolve SUITE cursor positions. Expected labels are independently pinned by the caller."""
    require(type(request.get('version')) is int and request['version'] == 1, 'Unsupported sequence version')
    size = resolution(size)
    require(size == SIZE or not {'session','inspection'}.intersection(request),
            'Use the reference resolution for scale sessions and Atlas inspection presets')
    require(not set(request)-{'version', 'shots', 'expected', 'privacy', 'identical', 'motion', 'inspection', 'session', 'draws'},
            'Unknown sequence option')
    require(type(request.get('draws', False)) is bool, 'Expected a boolean draws option')
    cases = request.get('inspection', {}).get('cases', [])
    shots, labels, presets = [], [], {}
    levels = channels()
    for c in cases:
        require(re.fullmatch('[A-Za-z0-9-]{1,48}', c['name']) and c['channel'] in levels, 'Invalid inspection preset')
        require(not set(c)-{'view','name','channel','material','property','texture','value','sun','environment','camera'}
                and not c.get('camera'),
                'Choose a single registered camera for each stop')
        binding = bool(c.get('property'))
        require(binding == bool(c.get('material')) and (binding or not c.get('texture')), 'Missing inspection binding')
        require(c.get('environment', 0) in (-1, 0, 1) and (not c.get('sun') or numbers(c['sun'], 2))
                and sum(map(bool, (binding, c.get('sun'), c.get('environment')))) <= 1, 'Mixed inspection changes')
        presets.setdefault(c['view'], []).append(c)
    # A raw cursor can be checked only against installed capacity here. The
    # diagnostic player checks every shot against its decoded match before
    # selecting any perspective. Full receipts also pin the actual roster.
    _, maximum = participant_limits()
    roster = None
    audience = None
    survey = None
    for item in request['shots']:
        for key in ('original', 'observations'):
            if key in item['cursor']:
                declared = survey_key(item['cursor'][key])
                require(survey is None or survey == declared, 'Inconsistent replay survey')
                survey = declared
        original = item['cursor'].get('original', {})
        if 'SeatCount' in original or 'paired' in original or 'participants' in original:
            declared = (declared_roster(original), original['paired'])
            require(roster is None or roster == declared, 'Inconsistent replay roster')
            roster = declared
        if 'CanWatch' in original:
            require(type(original['CanWatch']) is bool and (audience is None or audience is original['CanWatch']),
                    'Inconsistent replay audience')
            audience = original['CanWatch']
    count = maximum if roster is None else roster[0]
    prev = None
    staged = None
    for item in request['shots']:
        require(not set(item)-{'name','action','cursor','actor','camera','pose','isolate','region','guard','inspect','fit','navigate','under'},
                'Unknown capture option')
        name, action, result = item['name'], item['action'], item['cursor']
        require(re.fullmatch('[a-z0-9][a-z0-9_-]{0,63}', name) and '-inspect-' not in name,
                'Invalid or reserved stop label')
        cursor = result.get('cursor', result)
        marker = result.get('original', {}).get('Staged', False)
        require(type(marker) is bool and (not marker or 'cursor' in result)
                and (staged is None or marker == staged), f'{name} inconsistent fixture provenance')
        # Staged inspection opens the recording through RidgeWatch even
        # for seat-only shots. Played matches can replay a private seat.
        require(not marker or audience is not False, f'{name} staged inspection requires a recorded audience')
        staged = marker
        require(integers(cursor, ('tick','first','last','inputs','applied','pov')) and
                cursor['sourceSha256'] == source and cursor['tick'] >= 0 and -1 <= cursor['pov'] < count and
                0 <= cursor['first'] <= cursor['applied'] <= cursor['last'] and
                cursor['applied'] == cursor['first'] + cursor['inputs'], f'{name} invalid SUITE cursor')
        require(cursor['pov'] != -1 or audience is not False, 'Full perspective is unavailable')
        if 'cursor' in result:
            require(valid_hash(result['fingerprint']) and result['Tick'] == cursor['tick'] and
                    result['Applied'] == cursor['applied'], f'{name} inconsistent replay receipt')
            if result.get('observations', {}).get('ConfigRevision', 0):
                require(cursor.get('rules'), f'{name} rerun scenario replay to bind the tuned rules', Inconclusive)
        shot = dict(name=name, action=action, **{k:cursor[k] for k in ('tick','first','applied','last','pov')})
        if action != 'seek':
            require(prev and action in ('step', 'hold', 'switch'), f'{name} seek first or use a supported action')
            if action == 'step':
                require(shot['tick'] == prev['tick']+1 and shot['applied'] == shot['last'] and
                        shot['pov'] == prev['pov'], f'{name} step needs the next complete tick')
            else:
                require(all(prev[k] == shot[k] for k in ('tick','first','applied','last')) and
                        (prev['pov'] == shot['pov']) == (action == 'hold'), f'{name} invalid {action}')
        actor = item.get('actor')
        if actor:
            require(actor in cursor['actors'], f'{name} actor is absent from this cursor')
            unit = cursor['actors'][actor]
            require(integers(unit, ('id','seat','x','y','heading')) and unit['id'] > 0 and unit['kind'] and
                    0 <= unit['seat'] < count, f'{name} invalid actor')
            shot['owner'] = unit['seat']
        camera = item['camera']
        pose = item.get('pose', [])
        require(camera in ('home','overview','pose','focus','subject','follow','lost') and
                (actor or camera not in ('subject','focus','follow')), f'{name} unknown camera or missing subject')
        if camera in ('pose','subject'):
            require(numbers(pose,6) and 0 < pose[3] < 5000 and 0 < pose[4] < 90 and abs(pose[5]) <= 360,
                    f'{name} invalid pose')
        else:
            require(not pose, f'{name} unexpected pose')
        isolate, inspect = item.get('isolate',''), item.get('inspect',False)
        require(type(inspect) is bool and isinstance(isolate,str), f'{name} invalid isolation options')
        shot.update(camera=camera, pose=pose, actor=unit['id'] if actor else 0, isolate=isolate, inspect=inspect)
        if camera in ('follow','lost'):
            require(shot['pov'] >= 0 and not inspect and 'session' not in request,
                    f'{name} Follow requires a private seat and ordinary camera')
        if camera == 'follow':
            # Wheel ticks, tilt and orbit degrees. Send input deltas to the
            # existing lens, never an absolute pose or a replacement target.
            move = item.get('navigate', [0,0,0])
            require(isinstance(move,list) and numbers(move,3) and
                    all(abs(d) <= limit for d,limit in zip(move,(32,60,180))) and
                    type(item.get('under',False)) is bool, f'{name} invalid Follow controls')
            if action in ('seek','switch'):
                require(not any(move) and not item.get('under'), f'{name} enter Follow at command range')
            else:
                require(prev['camera']=='follow' and prev['actor']==shot['actor'] and
                        prev['owner']==shot['owner'], f'{name} Follow changed subject')
            shot.update(navigate=move, under=item.get('under',False))
        else:
            require(not {'navigate','under'}.intersection(item), f'{name} navigation requires Follow')
        if camera == 'lost':
            require(action=='step' and not actor and prev['camera'] in ('follow','focus') and
                    prev['actor'] > 0, f'{name} loss requires a tracked contact on the prior tick')
            shot['lost'] = prev['actor']
        if 'session' in request:
            import scale_session
            scale_session.attach(request, item, shot, len(shots))
        else:
            require('fit' not in item, 'A component edit requires a scale session')
        shots.append(shot)
        labels.append(name)
        if isolate:
            require(actor and rectangle(item.get('guard'), size) and
                    ('region' not in item or rectangle(item['region'], size)),
                    f'{name} supply a resolved actor and a separate guard rectangle in pixels')
            labels.extend([name+'-absent', name+'-restored'])
        else:
            require('region' not in item and 'guard' not in item, f'{name} no isolated contribution for mask')
        if inspect:
            views = presets.pop(name, [])
            require(len(views) >= 3 and all(v['channel'] == 'final' and not any(v.get(k) for k in
                    ('material','sun','environment')) for v in (views[0],views[-1])),
                    f'{name} missing inspection preset or final controls')
            labels += [name+'-inspect-'+v['name'] for v in views]
        prev = shot
    require(not presets, 'Unbound inspection preset')
    require(0 < len(labels) <= 1024 and len(set(s.lower() for s in labels)) == len(labels)
            and request['expected'] == labels, 'Wrong, duplicate or unpinned sequence labels')
    by_name = {s['name']: s for s in shots}
    positions = {}
    for shot in shots:
        positions.setdefault((shot['tick'], shot['applied']), set()).add(shot['pov'])
    required = {k for k,seats in positions.items() if len(seats - {-1}) >= 2}
    for key in ('identical','motion','privacy'):
        for group in request.get(key, []):
            require(isinstance(group,list) and len(group) == len(set(group)) >= 2 and set(group) <= set(by_name),
                    f'Missing or repeated {key} group member')
            if key == 'motion':
                motion_history(shots, group)
            if key == 'privacy':
                seats = [by_name[n]['pov'] for n in group]
                require(len(seats) == len(set(seats)) and len(set(seats) - {-1}) >= 2,
                        'A privacy group needs distinct player seats')
                require(len({(by_name[n]['tick'],by_name[n]['applied']) for n in group}) == 1,
                        'Privacy group must share an operation')
                opening = by_name[group[0]]
                position = (opening['tick'], opening['applied'])
                require(set(seats) == positions[position], 'Missing perspective in privacy group')
                required.discard(position)
    require(not required, 'Missing privacy group for shared replay positions')
    # OnWillRenderObject changes GPU Resident Drawer eligibility for the
    # remaining lifetime of the renderer. Choose once for the entire process.
    required = lod or 'session' in request or any(s['isolate'] for s in shots)
    draws = request.get('draws', required)
    require(not draws or not any(s['camera'] in ('follow','lost') for s in shots),
            'Follow needs callback-free images')
    require(draws or not required, 'Isolation, LOD and scale sessions require draw witnesses')
    require(not draws or any(s['actor'] for s in shots), 'Draw witnesses require a named actor')
    plan = dict(sourceSha256=source, shots=shots, requestSha256=sha(canonical(request)), resolution=list(size),
                draws=draws)
    if roster is not None:
        plan['seats'], plan['paired'] = roster
    if request.get('privacy'):
        plan['privacy'] = [dict(names=group) for group in request['privacy']]
    if staged:
        plan['staged'] = True
    return plan


def canonical(data):
    return json.dumps(data, sort_keys=True, separators=(',',':'), allow_nan=False).encode()


def progress(folder):
    path = folder / 'progress.jsonl'
    if path.is_file():
        for line in reversed(path.read_bytes().splitlines()):
            try:
                return json.loads(line)
            except ValueError:
                continue
    return dict(tick=None, applied=None, lastStep=None, pending='startup', acknowledgement=None)


def backend_inputs(contents):
    """Bind exactly one player backend and require the diagnostic entry points."""
    data = contents / 'Resources/Data'
    assemblies = ('Assembly-CSharp','Crossing.Core','Crossing.Link','Crossing.PlantCommands')
    mono = [data/'Managed'/(name+'.dll') for name in assemblies]
    native = contents/'Frameworks/GameAssembly.dylib'
    metadata = data/'il2cpp_data/Metadata/global-metadata.dat'
    missing = 'Rebuild with the Watch overlay first'
    client_witnesses = (b'ReplaySequence', b'CheckStopAudiences', b'WatchMetal', b'ScaleSession')
    if native.exists() or metadata.exists():
        require(not any(p.exists() for p in mono), 'Ambiguous player backend')
        payload = read(metadata)
        require(native.is_file() and not native.is_symlink() and native.stat().st_size > 0
                and payload.startswith(b'\xaf\x1b\xb1\xfa')
                and all(symbol in payload for symbol in (*client_witnesses, b'StopFingerprint',
                                                          *(name.encode('ascii') for name in assemblies))), missing)
        return [native, metadata]
    client = read(mono[0])
    require(all(symbol in client for symbol in client_witnesses) and b'StopFingerprint' in read(mono[1])
            and read(mono[2]) and b'PlantCommands' in read(mono[3]), missing)
    return mono


def _mesh_policy(lod):
    # Region analysis imports this policy. The staged receipt covers generated
    # assets only, so a changed analyzer can otherwise look like an exact match.
    from Atlas.inspection.stage import TOOLS, watch_inputs
    _, _, policy = watch_inputs(lod)
    return {key:sha(read(INSPECTION.parent/Path(key).relative_to(TOOLS))) for key in policy}


def bind(folder, request_path, source, player, root, player_hash):
    from Atlas.inspection.stage import verified_watch
    require(player.is_file(), 'Build the disposable diagnostics player')
    require(valid_hash(player_hash), 'Missing diagnostic player identity')
    receipt = root / 'AtlasInspection/staged.json'
    require(receipt.is_file(), 'Stage the Watch inspection overlay before building diagnostics')
    with verified_watch(root, read(receipt)) as (seal, lod):
        policy = _mesh_policy(lod)
        for key, digest in policy.items():
            require(seal['files'].get(key) == digest == sha(read(root/key)),
                    'Changed Watch mesh policy '+key)
        return _bind_sequence(folder, request_path, source, player, root, player_hash, receipt, lod, policy)


def _bind_sequence(folder, request_path, source, player, root, player_hash, receipt, lod, policy):
    import numpy
    import PIL
    from workspace import unique
    request = read(request_path)
    spec = json.loads(request, object_pairs_hook=unique)
    size = requested_size(folder)
    require(size == SIZE or not lod, 'Use the reference resolution for the LOD inspection overlay')
    plan = prepare(spec, source, size, lod=lod)
    inputs = [player, receipt, Path(__file__), Path(__file__).with_name('watch.py'),
              Path(__file__).with_name('watch_graphics.py'), Path(__file__).with_name('feature_evidence.py'),
              Path(__file__).with_name('watch_metal.py'), Path(__file__).with_name('watch_defaults.py'),
              Path(__file__).with_name('unity_log.py'), Path(__file__).with_name('watch_experiment.py'),
              INSPECTION/'stage.py', INSPECTION/'stop_geometry.py', INSPECTION/'verify.py', INSPECTION/'check_workers.py',
              INSPECTION.parent/'regions/atlas_regions.py',
              INSPECTION.parent/'motion/envelope.py', INSPECTION.parents[1]/'KitTransfer/conifers.py',
              root/'Crossing/Assets/Client/WatchDiagnostics.cs',root/'Crossing/Assets/Client/WatchReplayDiagnostics.cs',
              root/'Crossing/Assets/Client/WatchReadbacks.cs',root/'Crossing/Assets/Client/WatchReadbackOrder.cs']
    if json.loads(read(folder/'case.json'), object_pairs_hook=unique).get('metal_walkers') == 'passes':
        inputs.append(Path(__file__).with_name('compare_measurements.py'))
    if 'session' in spec:
        import scale_session
        require(scale_session.check_build() == spec['session']['build'] and
                sha(read(scale_session.SOURCE)) == spec['session']['revision'], 'Wrong scale build or revision')
        inputs += [Path(scale_session.__file__), scale_session.SEAL]
    inputs += backend_inputs(player.parents[1])
    bindings = {p.name:sha(read(p)) for p in inputs}
    bindings.update({Path(key).name:value for key,value in policy.items()})
    identity = dict(player=player_hash, lod=lod, inputs=bindings,
                    numpy=numpy.__version__, pillow=PIL.__version__, request=sha(request),
                    sequence=sha(canonical(plan)), source=source)
    (folder/'request.json').write_bytes(request)
    (folder/'sequence.json').write_bytes(canonical(plan))
    if 'inspection' in spec:
        (folder/'inspection.json').write_bytes(canonical(spec['inspection']))
    (folder/'identity.json').write_bytes(canonical(identity))
    return plan


def failure(folder, exc):
    details = dict(outcome='inconclusive' if isinstance(exc, Inconclusive) else 'failed',
                   error=str(exc), observed=progress(folder))
    if isinstance(exc, feature_evidence.InvalidExperiment):
        details['classification'] = exc.classification
    log = folder/'unity.log'
    if log.is_file():
        detail = next((line[:512] for line in log.read_text(errors='replace').splitlines()
                       if 'Exception:' in line or 'Assertion failed' in line or 'Shader error' in line), None)
        if detail:
            details['player'] = detail
    (folder/'failure.json').write_text(json.dumps(details, indent=2))


def match(left, right, keys):
    for key in keys:
        require(left[key] == right[key],
                f"{right['name']} {key} differs from {left['name']}, expected {str(left[key])[:100]}, "
                f"observed {str(right[key])[:100]}", Inconclusive if key in CAMERA else ValueError)


def vec(data, keys='xyz'):
    return [data[c] for c in keys]


def check_camera(row, shot, size):
    import numpy as np
    name = row['name']
    eye, centre = (np.array(vec(row[k])) for k in ('eye','centre'))
    q = vec(row['rotation'],'xyzw')
    require(row['camera'] == shot['camera'] and numbers(row['projection'],16) and
            numbers(row['worldToCamera'],16) and numbers(q,4) and abs(np.linalg.norm(q)-1) < 1e-5 and
            0 < row['near'] < row['far'] and 0 < row['fov'] < 180 and row['distance'] > 0,
            f'{name} invalid camera', Inconclusive)
    view = np.array(row['worldToCamera']).reshape(4,4)
    projection = np.array(row['projection']).reshape(4,4)
    projected_centre = projection @ [0, 0, -row['distance'], 1]
    x,y,z,w = q
    forward = np.array([2*(x*z+w*y), 2*(y*z-w*x), 1-2*(x*x+y*y)])
    require(np.max(abs(view @ [*eye,1]-[0,0,0,1])) < .003 and
            np.max(abs(centre-eye-forward*row['distance'])) < .003 and
            np.max(abs(forward+view[2,:3])) < .0001 and
            projected_centre[3] > 0 and np.max(abs(projected_centre[:2])) < .00001*projected_centre[3] and
            abs(projection[1,1] - 1/np.tan(np.radians(row['fov']/2))) < .001 and
            abs(projection[0,0]*size[0]/size[1]-projection[1,1]) < .001,
            f'{name} inconsistent lens or projection', Inconclusive)
    if shot['camera'] in ('pose','subject'):
        p = shot['pose']
        target = np.array(p[:3], float)
        if shot['camera'] == 'subject':
            target += vec(row['subject'])
        pitch,yaw = np.radians(p[4:])
        expected = [np.cos(pitch)*np.sin(yaw), -np.sin(pitch), np.cos(pitch)*np.cos(yaw)]
        require(np.max(abs(target-centre)) < .002 and abs(row['distance']-p[3]) < .001 and
                np.max(abs(forward-expected)) < .0001, f'{name} shifted camera', Inconclusive)
    if shot['camera'] == 'focus':
        require(row['focus'] == shot['actor'], f'{name} wrong focus', Inconclusive)
    if shot['camera'] in ('follow','lost'):
        aperture = vec(row['aperture'],'xyzw')
        require(numbers(aperture,4) and integers(row,('picked','focus')) and
                (row['picked']==-1 or row['picked'] in row['contacts']),
                f'{name} unauthorized pick or invalid foliage window')
        if shot['camera'] == 'lost':
            require(shot['lost'] not in row['contacts'] and not row['focus'] and not any(aperture),
                    f'{name} lost contact retained')
        else:
            require(row['focus']==row['picked']==shot['actor'] and
                    max(abs(v) for v in aperture[:2]) < .001 and abs(aperture[2]-row['distance']) < .003 and
                    0 < aperture[3]*projection[1,1] <= .4401, f'{name} Follow pick or foliage window')
            if shot['under']:
                require(row['roof']=='Continuous' and row['eyeRoof']!='Open' and
                        integers(row,('eyeHeightMm','canopyHeightMm')) and
                        0 < row['eyeHeightMm'] < row['canopyHeightMm'], f'{name} lens outside canopy')


def check_row(row, shot, item, plan_hash, source, size=SIZE):
    name = row['name']
    count = roster_size(row.get('seats'), row.get('paired'))
    require(integers(row, ('pov','actor','seat')) and -1 <= row['pov'] < count and
            (not row['actor'] or 0 <= row['seat'] < count), f'{name} invalid viewer or owner')
    require(row['plan'] == plan_hash and row['sourceSha256'] == source and valid_hash(row['authority']),
            f'{name} wrong input or unverified authority')
    match(shot, row, ('tick','applied','first','last','pov','actor'))
    require(row['held'] is True and row['frame'] == row['readback'] and row['rendered'] >= 3 and
            row['settled'] >= 2 and row['rate'] > 0 and
            isclose(row['seconds'], row['tick']/row['rate'], rel_tol=1e-6, abs_tol=1e-6),
            f'{name} early completion, stale readback or wrong clock')
    receipt = item['cursor']
    stamp = row.get('surveyStamp')
    require(row.get('board') == survey_code(stamp), f'{name} inconsistent survey label')
    for key in ('original', 'observations'):
        if key in receipt:
            require((row['board'], stamp) == survey_key(receipt[key]), f'{name} replay survey changed')
    cursor = receipt.get('cursor',receipt)
    if 'rules' in cursor:
        require(cursor['rules'] == row['rules'], f'{name} current rule digest changed')
    if 'cursor' in receipt:
        require(row['authority'].lower() == receipt['fingerprint'].lower(), f'{name} SUITE fingerprint mismatch')
        if 'original' in receipt:
            original = receipt['original']
            # The opening header predates in-match Tune operations. Use the effective
            # rule digest from the authoritative cursor at this exact operation.
            require((row['rules'],row['board'],row['rate']) ==
                    (cursor.get('rules',original['rules']),original['BoardCode'],original['rate']),
                    f'{name} rules, board or rate changed')
        if 'observations' in receipt:
            require(receipt['observations']['Paused'] == row['paused'], f'{name} wrong native pause')
    if row['actor']:
        actor = receipt.get('cursor', receipt)['actors'][item['actor']]
        match(dict(actor, name='SUITE'), row, ('kind','seat','x','y','heading'))
        require(row['actor'] in row['contacts'], f'{name} actor is not a displayed contact')
    require(size == SIZE or not row.get('lod'), 'Use the reference resolution for LOD inspection')
    check_camera(row, shot, size)
    key = vec(row['key'], 'xyzw')
    require(row['sky'] and numbers([row['sun']], 1) and row['sun'] >= 0 and
            numbers(key,4) and abs(sum(c*c for c in key) - 1) < .0001, f'{name} invalid lighting')
    audience = row['pov'] == -1
    require(row['audience'] is audience and (row['packet'] == '' if audience else valid_hash(row['packet'])),
            f'{name} private packet missing or attached to audience')
    require(len(row['contacts']) == len(row['owners']) == len(row['sight']) == len(set(row['contacts'])) and
            all(type(n) is int and n > 0 for n in row['contacts']) and
            all(type(s) is int and 0 <= s < count for s in row['owners']) and
            (not row['actor'] or row['owners'][row['contacts'].index(row['actor'])] == row['seat']) and
            all(s == -1 if audience else s in (0,1,2) for s in row['sight']), f'{name} invalid contacts or sight')
    serial, through = row.get('serial'), row.get('through')
    events, cue = row.get('events'), row.get('cue')
    require(event_serial(serial) and event_serial(through) and
            type(cue) is list and len(cue) == 4 and event_serial(cue[0]) and through <= cue[0] <= serial and
            all(type(n) is int and 0 <= n < 2**31 for n in cue[1:]) and
            type(events) is list and all(event_serial(e) and 0 < e <= serial for e in events) and
            events == sorted(set(events)), f'{name} invalid event stream or cutoff')
    check_cut(row, shot['action'])
    if '-inspect-' not in name:
        require(row['channel'] == row['environment'] == 0, f'{name} inspection state leaked')
    for part in row['parts']:
        require(part['path'] and part['draw'] == row['frame'] and numbers(part['world'],16)
                and numbers(part['bounds'],6) and all(a<=b for a,b in zip(part['bounds'],part['bounds'][3:]))
                and (part['tier'] >= 0 if part['group'] else part['tier'] == -1),
                f'{name} invalid part, tier or stale draw witness')


def check_cut(row, action):
    owners = row.get('plumes', [])
    cut = action in ('seek', 'switch')
    require(type(owners) is list and (cut or not owners), 'Unexpected plume attribution')
    if cut:
        # The player checks eligibility, emission tick and exact count per
        # emitter. The receipt must account for every particle after the cut.
        contacts = set(row['contacts'])
        require(all(type(actor) is int and actor in contacts for actor in owners),
                f"{row['name']} unobserved damage plume")
        require(row['through'] == row['serial'] and row['cue'][1:] == [len(owners),0,0],
                f"{row['name']} stale particles, traces or lights after cut")


def read_png(folder, row):
    data = read(folder/(row['name']+'.png'))
    require(data.endswith(b'\0\0\0\0IEND\xaeB\x60\x82') and sha(data) == row['frameSha256'],
            f"{row['name']} incomplete or changed PNG image")
    return data


def decode(folder, row, size=SIZE):
    from PIL import Image
    from io import BytesIO
    data = read_png(folder, row)
    with Image.open(BytesIO(data)) as im:
        require(im.format == 'PNG' and im.mode == 'RGB' and im.size == size, f"{row['name']} format or size changed")
        im.verify()
    with Image.open(BytesIO(data)) as im:
        im.load()
        raw = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes()
        require(sha(raw) == row['pixelsSha256'] and any(lo != hi for lo,hi in im.getextrema()),
                f"{row['name']} stale or blank readback")


def delta(folder, left, right):
    import numpy as np
    from PIL import Image
    from io import BytesIO
    with Image.open(BytesIO(read_png(folder, left))) as a, Image.open(BytesIO(read_png(folder, right))) as b:
        return np.max(abs(np.asarray(a,dtype=np.int16)-np.asarray(b,dtype=np.int16)),axis=2)


def visibility(folder, spec, rows, size=SIZE):
    import numpy as np
    from Atlas.inspection.stop_geometry import contribution
    name, selector = spec['name'], spec['isolate']
    main, absent, restored = (rows[name+s] for s in ('','-absent','-restored'))
    for row in (absent, restored):
        match(main, row, POSITION+PRIVATE+CAMERA+LIGHT+SUBJECT+('cue',))
    match(main, restored, ('pixelsSha256',))
    include = lambda p: selector == '*' or selector in p['path']
    target = [p for p in main['parts'] if include(p)]
    require(target and not any(include(p) for p in absent['parts']), f'{name} missing or unsuppressed draw', Inconclusive)
    require(parts(main) == parts(restored), f'{name} failed to restore submitted parts')
    # Project the submitted bounds for localization, then require actual changed pixels
    # inside the target. Screen-space bounds alone can include a fully hidden part.
    camera = np.array(main['projection']).reshape(4,4) @ np.array(main['worldToCamera']).reshape(4,4)
    from itertools import product
    points = []
    for p in target:
        b = p['bounds']
        for xyz in product(*zip(b[:3],b[3:])):
            x, y, _, w = camera @ [*xyz,1]
            if w > 0:
                points.append(((1+x/w)*size[0]/2,(1-y/w)*size[1]/2))
    require(points, f'{name} no projected subject', Inconclusive)
    low = np.maximum(np.floor(np.min(points,axis=0)).astype(int),0)
    high = np.minimum(np.ceil(np.max(points,axis=0)).astype(int), size)
    if 'region' in spec:
        x,y,w,h = spec['region']
        low = np.maximum(low,[x,y])
        high = np.minimum(high,[x+w,y+h])
    x0,y0 = map(int,low)
    x1,y1 = map(int,high)
    require(x1 > x0 and y1 > y0, f'{name} mask misses subject', Inconclusive)
    changed = delta(folder,main,absent)
    x,y,w,h = spec['guard']
    require(x+w <= x0 or x >= x1 or y+h <= y0 or y >= y1, f'{name} unrelated region overlaps mask', Inconclusive)
    require(not changed[y:y+h,x:x+w].any(), f'{name} unrelated region changed', Inconclusive)
    count = int(np.count_nonzero(changed[y0:y1,x0:x1]))
    require(count, f'{name} submitted but invisible, stale image or displaced mask', Inconclusive)
    try:
        evidence = contribution(target, camera, size, changed, (x0,y0,x1,y1))
    except ValueError as error:
        raise Inconclusive(f'{name} {error}') from error
    require(evidence['onMesh'], f'{name} no changed pixels on submitted triangles', Inconclusive)
    return dict(region=[x0,y0,x1-x0,y1-y0], changed=count, unrelated=0, parts=len(target), **evidence)


def parts(row):
    return [{k:v for k,v in p.items() if k != 'draw'} for p in row['parts']]


def draw_witnesses(records, requested):
    """Count actual callbacks separately from reported parts and camera subjects."""
    installed = 0
    for row in records:
        name = row['name']
        require(integers(row, DRAW), f'{name} missing draw witness evidence')
        targets, total = row['drawTargets'], row['drawCallbacks']
        if not requested:
            require(targets == -1 and not total and not row['parts'],
                    f'{name} unexpected draw witness in ordinary sequence')
        else:
            require(0 <= len(row['parts']) <= targets and (row['actor'] or not targets)
                    and installed <= total <= installed + targets and (not targets or total),
                    f'{name} inconsistent draw witness evidence')
        installed = total
    return dict(requested=requested, installations=installed,
                status=('instrumented' if installed else 'unavailable') if requested else 'unrequested')


def bound(folder, source, plan=None):
    """Validate a retained request and the exact player instructions without decoding images."""
    from workspace import unique
    identity = json.loads(read(folder/'identity.json'), object_pairs_hook=unique)
    return _bound(folder, source, plan, identity)


def _bound(folder, source, plan, identity):
    from workspace import unique
    raw = read(folder/'request.json')
    spec = json.loads(raw, object_pairs_hook=unique)
    encoded = read(folder/'sequence.json')
    require(type(identity.get('lod')) is bool, 'Missing LOD overlay identity')
    if 'player' in identity:
        for key, digest in _mesh_policy(identity['lod']).items():
            require(identity['inputs'].get(Path(key).name) == digest, 'Changed Watch mesh policy '+key)
    expected = prepare(spec, source, requested_size(folder), lod=identity['lod'])
    require((plan is None or plan == expected) and encoded == canonical(expected) and
            identity['request'] == sha(raw) and identity['sequence'] == sha(encoded)
            and identity['source'] == source, 'Changed capture inputs')
    if 'inspection' in spec:
        require(read(folder/'inspection.json') == canonical(spec['inspection']), 'Changed inspection preset')
    return spec, expected, identity


def readback_evidence(folder, log, shots=None, records=None, size=None):
    """Bind the actual path to each draw, even without an experiment manifest."""
    from workspace import unique
    modes = re.findall(r'^Ridge readback (.*)$', log, re.M)
    require(len(modes) == 1 and modes[0] in ('sync', 'async', 'verify'), 'Missing or ambiguous Watch readback')
    mode = modes[0]
    audit = folder/'readback.jsonl'
    if mode == 'sync':
        require(not audit.exists() and not audit.is_symlink(), 'Unexpected synchronous readback log')
        return dict(mode=mode)

    raw = read(audit)
    entries = [json.loads(line, object_pairs_hook=unique) for line in raw.splitlines()]
    if records is None:
        records = [json.loads(line, object_pairs_hook=unique) for line in read(folder/'frames.jsonl').splitlines()]
    if shots is None or size is None:
        plan = json.loads(read(folder/'sequence.json'), object_pairs_hook=unique)
        if shots is None:
            shots = plan['shots']
        if size is None:
            size = resolution(plan.get('resolution'))
    require(shots and entries and len(entries) == len(records), 'Incomplete Watch readback')
    formats = {'R8G8B8A8_SRGB', 'R8G8B8A8_UNorm', 'B8G8R8A8_SRGB', 'B8G8R8A8_UNorm'}
    index = generation = 0
    previous = published = -1
    for entry, row in zip(entries, records):
        name, frame = row['name'], row['frame']
        if index < len(shots) and name == shots[index]['name']:
            shot = shots[index]
            index += 1
            if shot['action'] in ('seek', 'switch') or shot.get('generation', 0):
                # Capture drains outstanding work before the next observation.
                require(published <= frame, f'{name} readback crossed a reset')
                generation += 1
        png, pixels = row['frameSha256'], row['pixelsSha256']
        require(index and isinstance(entry, dict) and integers(entry, ('frame', 'published', 'generation', 'width', 'height'))
                and type(frame) is int and previous < frame <= entry['published'] and published <= entry['published']
                and entry['generation'] == generation and entry.get('mode') == mode
                and (entry['width'], entry['height']) == size and entry.get('format') in formats
                and entry.get('name') == name and entry['frame'] == frame,
                f'{name} inconsistent Watch readback')
        require(valid_hash(png) and valid_hash(pixels)
                and (entry.get('frameSha256'), entry.get('pixelsSha256')) == (png, pixels)
                and (entry.get('controlFrame'), entry.get('controlPixels')) == ((png, pixels) if mode == 'verify' else ('', '')),
                f'{name} inconsistent Watch readback pixels')
        previous, published = frame, entry['published']
    require(index == len(shots), 'Missing Watch readback shot')
    return dict(mode=mode, audit=sha(raw))


def check_privacy(group, rows):
    views = {rows[n]['pov']:rows[n] for n in group}
    packets = [row['packet'].lower() for seat,row in views.items() if seat >= 0]
    if len(packets) != len(set(packets)):
        raise feature_evidence.InvalidExperiment('correctness failure', 'Repeated packet across private seats')
    if -1 in views:
        public = set(zip(views[-1]['contacts'], views[-1]['owners'], strict=True))
        if any(not set(zip(row['contacts'], row['owners'], strict=True)) <= public for row in views.values()):
            raise feature_evidence.InvalidExperiment('correctness failure', 'Unknown contact outside audience')


def verify(folder, source, plan=None):
    return _verify(folder, source, bound(folder, source, plan))[0]


def _verify(folder, source, inputs):
    spec, expected, identity = inputs
    size = resolution(expected['resolution'])
    from workspace import unique
    metadata = read(folder/'frames.jsonl')
    records = [json.loads(line, object_pairs_hook=unique) for line in metadata.splitlines()]
    rows = {r['name']: r for r in records}
    end = progress(folder)
    labels = spec['expected']
    require(end['acknowledgement'] == 'completed' and end['lastStep'] == labels[-1] and not end['pending']
            and end['tick'] == expected['shots'][-1]['tick'] and end['applied'] == expected['shots'][-1]['applied'],
            'Incomplete capture or missing final acknowledgement')
    require([r['name'] for r in records] == labels and {p.stem for p in folder.glob('*.png')} == set(labels),
            'Missing, reordered or unexpected frame')
    frames = [r['frame'] for r in records]
    require(frames == sorted(set(frames)), 'Duplicate or non-monotonic frame number')
    log = read(folder/'unity.log').decode(errors='replace')
    import watch_graphics
    features = watch_graphics.retained(folder, log, identity)
    readback = readback_evidence(folder, log, expected['shots'], records, size)
    request = folder/'experiment.json'
    import watch_experiment
    watch_experiment.routed_plants(log)
    config = watch_experiment.decode(read(request)) if request.exists() else {}
    import watch_defaults
    scenes = watch_defaults.replay_scenes(log, size, folder=folder, config=config)
    pres = spec.get('inspection',{}).get('cases',[])
    if pres:
        from Atlas.inspection.verify import check_view, matches
        logged = re.findall(r'^ATLASINSPECT (\S+) frame=(\d+) .* case=(\{.*\})$',log,re.M)
        require(len(logged) == len(pres), 'Missing or duplicate inspection result')
        observed = {label:(int(frame),json.loads(c)) for label,frame,c in logged}
    witnesses = draw_witnesses(records, expected['draws'])
    coverage, positions, tiers, disclosures = {}, {}, {}, {}
    for shot,item in zip(expected['shots'], spec['shots']):
        name = shot['name']
        group = [name]
        if shot['isolate']:
            group += [name+'-absent',name+'-restored']
        if shot['inspect']:
            check_view(log,name)
            inspected = [c for c in pres if c['view'] == name]
            inspected_names = [name+'-inspect-'+c['name'] for c in inspected]
            group += inspected_names
        for label in group:
            r = rows[label]
            check_row(r, shot, item, identity['sequence'], source, size)
            # Suppression, restoration and channel controls share the same
            # assembly. A lost root cannot stand in for an omitted draw.
            match(rows[name],r,DRAW)
            match(records[0],r,('build','unity','gpu','quality','board','surveyStamp','seats','paired'))
            if 'seats' in expected:
                require((r['seats'], r['paired']) == (expected['seats'], expected['paired']),
                        f'{label} replay roster differs from player')
            key = r['tick'],r['applied']
            match(positions.setdefault(key,r),r,('authority','rules'))
            # Repeated camera stops can have different playback cutoffs.
            # None may acquire another seat's contacts or event stream.
            match(disclosures.setdefault((*key, r['pov']), r), r, ('contacts','owners','sight','events','serial'))
            if '-inspect-' not in label:
                match(positions[key],r,LIGHT)
            decode(folder, r, size)
        if shot['isolate']:
            coverage[name] = visibility(folder, item, rows, size)
        if shot['inspect']:
            for c,label in zip(inspected,inspected_names):
                row = rows[label]
                match(rows[name],row,POSITION+PRIVATE+CAMERA+SUBJECT)
                observed_frame, observed_case = observed[label]
                require(observed_frame == row['frame'] and row['channel'] == channels().index(c['channel']) and
                        row['environment'] == c.get('environment',0) and
                        all(k in observed_case and matches(observed_case[k],v) for k,v in c.items()),
                        f'{label} inspection receipt mismatch')
            before = rows[inspected_names[0]]
            match(before,rows[inspected_names[-1]], LIGHT+('pixelsSha256',))
            require(any(before['pixelsSha256'] != rows[n]['pixelsSha256'] for n in inspected_names[1:-1]),
                    f'{name} no response in inspection', Inconclusive)
        tiers[name] = dict(submitted=len(rows[name]['parts']) if rows[name]['drawTargets'] > 0 else None, levels=sorted({
            (p['group'],p['tier']) for p in rows[name]['parts'] if p['group']}))
    for group in spec.get('privacy',[]):
        check_privacy(group, rows)
    metal = None
    if 'arm' in config or (folder/'metal').exists():
        import watch_metal
        require('arm' in config, 'Unexpected MetalFX output')
        metal = watch_metal.verify(folder, rows, expected['shots'], spec.get('identical',[]), config)
    for group in spec.get('identical',[]):
        a = rows[group[0]]
        for n in group[1:]:
            match(a, rows[n], POSITION+PRIVATE+CAMERA+LIGHT+SUBJECT+('cue','pixelsSha256'))
    # Step promises an observed transition. A static frame can be a valid game
    # result but cannot prove motion. Paused, same-tick seeks may legitimately
    # have identical pixels even after a command.
    steps = [(a['name'],b['name']) for a,b in zip(expected['shots'],expected['shots'][1:])
             if b['action'] == 'step']
    for group in [*steps, *spec.get('motion',[])]:
        for a,b in zip(group,group[1:]):
            require(rows[a]['tick'] < rows[b]['tick'] and rows[a]['authority'] != rows[b]['authority'] and
                    rows[a]['pixelsSha256'] != rows[b]['pixelsSha256'], f'{b} stale motion frame', Inconclusive)
    extra = {}
    walkers = watch_graphics.walker_passes(folder, identity['sequence'], records, log)
    if walkers is not None:
        extra['walkerPasses'] = walkers
    if metal is not None:
        extra['metal'] = metal
    if expected.get('staged'):
        extra['staged'] = True
    if 'session' in spec:
        import scale_session
        extra['fits'] = scale_session.responses(folder, expected['shots'], rows)
    if 'player' in identity:
        require(valid_hash(identity['player']), 'Invalid diagnostic player identity')
        extra['identity'] = sha(canonical(identity))
    case = read(folder/'case.json')
    config = json.loads(case, object_pairs_hook=unique)
    if 'preview_keep' in config:
        extra['preview'] = dict(case=sha(case), keep=preview_stills(spec, config['preview_keep']))
    require(read(folder/'frames.jsonl') == metadata, 'Watch frame metadata changed during verification')
    report = dict(**extra, version=2 if 'player' in identity else 1, build=records[0]['build'], readback=readback,
                  features=features, resolution=list(size), **scenes,
                  sequence=identity['sequence'], source=source,
                  metadata=sha(metadata), frames=len(rows), positions=len(positions),
                  uniqueImages=len({r['pixelsSha256'] for r in records}), coverage=coverage, tiers=tiers,
                  drawWitnesses=witnesses)
    return report, spec, records


def batch_receipt(root, optional=False):
    from workspace import unique
    path, pin = root/'receipt.json', root/'receipt.sha256'
    if optional and not path.exists() and not pin.exists():
        return None
    raw = read(path)
    data = json.loads(raw, object_pairs_hook=unique)
    if optional and not pin.exists() and not ('expected' in data and 'results' in data):
        return None  # An enclosing operation can have an unrelated receipt.
    if not optional or data['complete'] is not False or pin.exists():
        require(sha(raw) == read(pin).decode().strip(), 'Changed Watch receipt')
    keys = data['expected']
    resolution(data.get('resolution'))
    require(data['version'] == 1 and data['mode'] == 'capture' and type(data['complete']) is bool
            and valid_hash(data['player'])
            and [r['key'] for r in data['results']] == keys and len(keys) == len(set(keys)),
            'Incomplete or mismatched Watch control')
    return data


def retained(folder, batch=None):
    """Check the original capture pins, never the currently installed player."""
    report, scope, _ = _retained(folder, batch)
    return report, scope


def _retained(folder, batch=None):
    import watch_experiment
    require(not (folder/'failure.json').exists(), 'Retained run failed')
    require(not any(os.path.lexists(folder/name) for name in ('preview.pending', 'preview.json')),
            'Closed or interrupted preview cannot serve as a Watch control')
    saved = read(folder/'summary.json')
    from workspace import unique
    report = json.loads(saved, object_pairs_hook=unique)
    size = resolution(report.get('resolution'))
    require(size == requested_size(folder), 'Changed Watch replay resolution')
    raw = read(folder/'identity.json')
    identity = json.loads(raw, object_pairs_hook=unique)
    pin = folder/'summary.sha256'
    scope = dict(scope='historical-unpinned', player=None)
    if report['version'] != 1 or 'identity' in report or 'player' in identity or pin.exists():
        require(report['version'] == 2 and sha(saved) == read(pin).decode().strip()
                and report['identity'] == sha(raw) and valid_hash(identity['player']),
                'Changed Watch summary or capture identity')
        scope = dict(scope='sequence', player=identity['player'])
    if batch is None:
        batch = batch_receipt(folder.parent, optional=True)
    result = None
    if batch is not None:
        require(size == resolution(batch.get('resolution')), 'Mixed Watch batch resolutions')
        require(folder.name in batch['expected'] and not folder.is_symlink(), f'Wrong Watch control {folder}')
        result = batch['results'][batch['expected'].index(folder.name)]
        require(result['identity'] == sha(raw) and result['request'] == identity['request']
                and result['source'] == identity['source'] and identity.get('player', batch['player']) == batch['player'],
                f'Changed Watch binding {folder}')
        # An interruption may leave a finished sequence waiting for the parent to record its result.
        if batch['complete'] or result['status'] is not None:
            require(result['status'] == 0 and result['summary'] == sha(saved)
                    and result['frames'] == len(result['labels'])
                    and all(result[k] == report[k] for k in ('source','sequence','metadata','frames')),
                    f'Changed Watch control {folder}')
        if batch['complete']:
            scope = dict(scope='batch', player=batch['player'])
    claim = watch_experiment.retained(folder, batch, result)
    if claim:
        scope['experiment'] = claim
    return report, scope, identity


def compatible(previous, folder):
    """Return the checked baseline only when the current capture has the same inputs."""
    baseline = _retained(previous)
    report, before, prior = baseline
    require(resolution(report['resolution']) == requested_size(folder), 'Different Watch replay resolution', Inconclusive)
    prior_experiment = before.get('experiment')
    require(not prior_experiment or prior_experiment['pinned'], 'Unpinned Watch experiment', Inconclusive)
    if (folder/'summary.json').exists():
        _, after, current = _retained(folder)
        if before['player'] and after['player']:
            require(before['player'] == after['player'], 'Different diagnostic player', Inconclusive)
        require(prior_experiment == after.get('experiment'), 'Different or unpinned Watch experiment', Inconclusive)
    else:
        # A new sequence has an identity before its first frame and summary.
        from workspace import unique
        current = json.loads(read(folder/'identity.json'), object_pairs_hook=unique)
    require(prior == current, 'Version, source, player, overlay, plan or harness differs. Review separately.', Inconclusive)
    return baseline


def recheck(folder, source):
    return recheck_capture(folder, source)[0]


def recheck_capture(folder, source=None):
    """Return the verdict with the exact request, frame rows and identity it checked."""
    return _recheck_capture(folder, source, _retained(folder))


def _recheck_capture(folder, source, retained_inputs):
    baseline, scope, identity = retained_inputs
    if source is None:
        source = identity['source']
    result, spec, records = _verify(folder, source, _bound(folder, source, None, identity))
    require(canonical(result) == canonical({k:v for k,v in baseline.items() if k!='comparison'}),
            'Previous result or metadata changed')
    return dict(result, binding=scope), spec, records, identity


def preview_stills(spec, keep):
    require(type(keep) is list and keep and len(set(keep)) == len(keep) and set(keep) <= set(spec['expected']),
            'Choose unique preview stills from the sequence')
    return keep


def offline_compare(previous, folder, result):
    # Only declared disposable targets may be marked. Never mutate the
    # baseline, an ordinary receipt or a batch member on verification.
    if not result.get('preview') or result['binding']['scope'] != 'sequence':
        return compare(previous, folder, result)
    pending = folder/'preview-comparison.pending'
    # Record the attempt even if the original baseline is missing or
    # unreadable. compare() independently authenticates both receipts.
    attempt = canonical(dict(previous=str(previous.absolute()), case=result['preview']['case'])) + b'\n'
    if not os.path.lexists(pending):
        with pending.open('xb') as stream:
            stream.write(attempt)
            stream.flush()
            stream.write(sha(read(previous/'summary.json')).encode())
    # An absent original summary leaves a hold without an identity. A
    # replacement at the same path must never authorize deletion.
    baseline = attempt + sha(read(previous/'summary.json')).encode()
    require(read(pending) == baseline, 'Resolve the original preview comparison first')
    comparison = compare(previous, folder, result)
    require(read(pending) == baseline == attempt + sha(read(previous/'summary.json')).encode(),
            'Preview comparison changed')
    pending.unlink()
    return comparison


def finish_preview(folder, result, additional):
    """Only the last --verify-sequence consumer may finish a predeclared preview."""
    from workspace import unique, sha as file_digest
    require(not os.path.lexists(folder/'preview-comparison.pending'), 'Unresolved preview comparison')
    preview = result.get('preview')
    require(preview and result['binding']['scope'] == 'sequence' and folder.stat().st_uid == os.getuid()
            and not any(os.path.lexists(folder/name) for name in
                        ('hud66', 'experiment.json', 'inspection.json', 'failure.json', 'preview.json',
                         'preview.pending', 'evidence-purpose.txt')),
            'Expected a private standalone exploratory capture')
    case = read(folder/'case.json')
    config = json.loads(case, object_pairs_hook=unique)
    replay = Path(config['replay'])
    require(sha(case) == preview['case'] and Path(config['output']) == folder
            and replay.resolve(strict=True) == replay and file_digest(replay) == result['source']
            and read(Path(config['sequence'])) == read(folder/'request.json'),
            'Preview inputs moved or changed')
    metadata = read(folder/'frames.jsonl')
    require(sha(metadata) == result['metadata'], 'Preview frames changed')
    keep = set(preview['keep'])
    if additional:
        keep.update(preview_stills(json.loads(read(folder/'request.json')), additional))

    def stamp(path):
        s = path.lstat()
        require(path.resolve(strict=True) == path and stat.S_ISREG(s.st_mode)
                and s.st_nlink == 1 and s.st_uid == os.getuid(), f'Unowned or linked preview frame {path}')
        return s.st_dev, s.st_ino, s.st_size, s.st_mtime_ns, s.st_ctime_ns

    frames = {}
    for line in metadata.splitlines():
        row = json.loads(line, object_pairs_hook=unique)
        path = folder/(row['name']+'.png')
        require(path.parent == folder, 'Invalid preview frame path')
        frames[path] = stamp(path)
        require(file_digest(path) == row['frameSha256'], f'Changed preview frame {path}')
    require(len(frames) == result['frames'] and keep <= {p.stem for p in frames}
            and all(stamp(p) == original for p, original in frames.items()), 'Incomplete preview')
    release = [p for p in frames if p.stem not in keep]
    receipt = dict(consumer='verify-sequence', summary=sha(read(folder/'summary.json')),
                   kept=sorted(keep), released=len(release), logicalBytes=sum(frames[p][2] for p in release))
    if 'comparison' in result:
        receipt['comparison'] = result['comparison']
    # The exclusive marker also prevents an interrupted release from serving as evidence.
    pending = folder/'preview.pending'
    with pending.open('xb') as out:
        out.write(canonical(receipt))
        out.flush()
        os.fsync(out.fileno())
    for path in release:
        require(stamp(path) == frames[path], f'Changed preview frame {path}')
        path.unlink()
    pending.rename(folder/'preview.json')
    return receipt


def compare(previous, folder, verified=None):
    """Recheck the old private evidence. Never rewrite a baseline after a difference."""
    require(previous.resolve() != folder.resolve(), 'Use two independent captures')
    baseline = compatible(previous, folder)
    result, _, a, identity = _recheck_capture(previous, None, baseline)
    if not (folder/'summary.json').exists():
        # A newly captured sequence has not yet been committed to a batch.
        import watch_experiment
        current = watch_experiment.retained(folder, None, None)
        prior = result['binding'].get('experiment')
        require((current and current['observed']) == (prior and prior['observed']),
                'Different Watch experiment', Inconclusive)
    if verified is None:
        candidate, _, b = _verify(folder, result['source'], _bound(folder, result['source'], None, identity))
    else:
        # The launcher already decoded the candidate. Check the exact descriptor
        # and row bytes before using that work, even on the offline replay path.
        candidate = verified
        if 'player' in identity:
            require(candidate.get('identity') == sha(canonical(identity)), 'Changed Watch comparison identity')
        raw = read(folder/'frames.jsonl')
        require(sha(raw) == candidate['metadata'], 'Changed Watch comparison frames')
        from workspace import unique
        b = [json.loads(line, object_pairs_hook=unique) for line in raw.splitlines()]
    require(candidate['drawWitnesses'] == result['drawWitnesses'], 'Different draw witness activation', Inconclusive)
    require(candidate['resolution'] == result['resolution'], 'Different Watch replay resolution', Inconclusive)
    require(candidate['scenes'] == result['scenes'], 'Different Watch internal scene resolutions', Inconclusive)
    require(feature_evidence.fixed(result['features']) == feature_evidence.fixed(candidate['features']),
            'Different Watch graphics or display mode', Inconclusive)
    require(result['readback']['mode'] == candidate['readback']['mode'], 'Different Watch readback paths', Inconclusive)
    require(len(a) == len(b), 'Different numbers of frames')
    for old,new in zip(a,b):
        match(old,new,('name','build')+POSITION+PRIVATE+CAMERA+LIGHT+SUBJECT+DRAW+PRESENTATION+('pixelsSha256',))
        require(parts(old) == parts(new), f"{old['name']} submitted parts differ", Inconclusive)
    return dict(matched=len(a), baseline=result['metadata'], binding=result['binding'])
