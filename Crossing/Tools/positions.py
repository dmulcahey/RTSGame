"""Find recorded match positions by key or purpose. Preserve the original and retain required game inputs.

Use a v1 JSON object with a positions array. Each row has a unique key, purpose,
workload, nonempty string lists requires and assertions, a staged boolean, a replay
path and a receipt path with receiptSha256. Paths resolve from the index. Use the
JSON output of scenario.sh replay, or a Watch sequence with shot set to the stop
label. Both carry the recording hash. Keep the whole sequence for Watch.

By default check file identities and cursor structure offline. --verify uses the
scheduled scenario batch to verify the archives and reproduce the selected stops.
Assertions describe intended checks. Replay does not execute them or launch Watch.
For a captured player issue use ISSUE_FOLDER --import-issue NEW. Replay checks
the captured report. Optional steps are checked for matching opening metadata
only. Use NEW/index.json with key issue. Keep the capture folder intact.
For a player seat use INDEX KEY --extract NEW --lead N. Start immediately before
inputs at tick T-N, stop at the selected operation at T and pin every intervening
state and filtered report. Reuse NEW/compact/plan.json with scenario.sh batch
--compare NEW/compact/batch/receipt.json. Recheck the original before adoption.
"""
import argparse
import json
import math
import os
from pathlib import Path
import re
import subprocess
import sys

from scenario import ScenarioRefusal
import watch_stops as stops
from watch_stops import require
from workspace import sha, unique

# Wire contract with MatchIssue.StepsVersion. The index and issue note keep their own schema.
STEPS_VERSION = 3


def text(value):
    return isinstance(value, str) and value.strip()


def select(index, keys, find):
    data = json.loads(stops.read(index), object_pairs_hook=unique)
    require(set(data) == {'version', 'positions'} and type(data['version']) is int and data['version'] == 1
            and isinstance(data['positions'], list) and data['positions'], 'Expected a nonempty positions index v1')
    seen, rows = set(), []
    for item in data['positions']:
        key = item['key']
        require(re.fullmatch('[a-z0-9][a-z0-9_-]{0,63}', key) and key not in seen, f'Invalid or duplicate key {key}')
        seen.add(key)
        require(set(item) - {'shot', 'capture'} == {'key', 'purpose', 'workload', 'requires', 'assertions', 'staged',
                                         'replay', 'receipt', 'receiptSha256'}
                and all(text(item[k]) for k in ('purpose', 'workload', 'replay', 'receipt'))
                and all(isinstance(item[k], list) and item[k] and all(map(text, item[k]))
                        for k in ('requires', 'assertions'))
                and type(item['staged']) is bool and ('shot' not in item or text(item['shot']))
                and stops.valid_hash(item['receiptSha256']), f'{key} invalid metadata')
        description = ' '.join([key, item['purpose'], item['workload'], *item['requires'], *item['assertions']])
        if (not keys or key in keys) and find.casefold() in description.casefold():
            rows.append(item)
    if len(keys) != len(set(keys)) or (keys and len(rows) != len(keys)) or not rows:
        raise ScenarioRefusal('position-selection-mismatch', 'Unknown, repeated or unmatched position')
    return rows


def identity(receipt):
    cursor, source = receipt['cursor'], receipt['original']
    require(stops.survey_key(source) == stops.survey_key(receipt['observations']), 'Changed survey at replay position')
    count = stops.declared_roster(source)
    require(stops.integers(cursor, ('pov',)) and -1 <= cursor['pov'] < count,
            'Invalid replay perspective')
    require(type(source['CanWatch']) is bool and (cursor['pov'] != -1 or source['CanWatch']),
            'Full perspective is unavailable')
    require(type(source['Staged']) is bool and stops.integers(source, ('StartTick', 'EndTick', 'InputCount'))
            and stops.integers(receipt, ('RestoredTick', 'Tick', 'Applied'))
            and source['StartTick'] <= receipt['RestoredTick'] <= cursor['tick'] <= source['EndTick']
            and cursor['last'] <= source['InputCount'] and text(cursor['rules']) and isinstance(cursor['actors'], dict)
            and receipt['observations']['Tick'] == cursor['tick']
            and type(receipt['observations']['Paused']) is bool,
            'Incomplete or inconsistent scenario receipt')
    require(all(stops.integers(actor, ('id', 'seat')) and actor['id'] > 0 and 0 <= actor['seat'] < count
                for actor in cursor['actors'].values()), 'Invalid subject owner in replay')
    return dict(cursor=cursor, authority=receipt['fingerprint'], restoredTick=receipt['RestoredTick'],
                paused=receipt['observations']['Paused'], original=source)


def resolve(index, rows):
    hashes, requests, surveys = {}, {}, {}
    for item in rows:
        replay, receipt = (index.parent / item[k] for k in ('replay', 'receipt'))
        require(replay.suffix == '.rcm' and replay.is_file() and not replay.is_symlink(), f'Invalid replay {replay}')
        if 'capture' in item:
            require(replay.name == 'match.rcm' and 'shot' not in item and item['capture'] == issue_files(replay.parent),
                    'Changed issue files')
        if replay not in hashes:
            hashes[replay] = sha(replay)
        source = hashes[replay]
        pin = (receipt, item['receiptSha256'], source, 'shot' in item)
        if pin not in requests:
            raw = stops.read(receipt)
            require(stops.sha(raw) == item['receiptSha256'], f'{item["key"]} changed receipt')
            spec = json.loads(raw, object_pairs_hook=unique)
            if 'shot' not in item:
                # Apply the same cursor contract to a standalone simulator receipt.
                spec = dict(version=1, expected=['stop'],
                            shots=[dict(name='stop', action='seek', camera='home', cursor=spec)])
            stops.prepare(spec, source)
            requests[pin] = {s['name']: identity(s['cursor']) for s in spec['shots']}
            for state in requests[pin].values():
                board = stops.survey_key(state['original'])
                require(surveys.setdefault(source, board) == board, 'Conflicting surveys for one recording')
        stop = item.get('shot', 'stop')
        require(stop in requests[pin], f'{item["key"]} missing shot {stop}')
        state = requests[pin][stop]
        require(state['original']['Staged'] is item['staged'], f'{item["key"]} incorrect staging')
        if 'capture' in item:
            check_issue(json.loads(stops.read(replay.parent / 'issue.json'), object_pairs_hook=unique), state)
        yield dict(item, replay=str(replay.resolve()), receipt=str(receipt.resolve()), **state)


def watch_plan(rows):
    journeys = {}
    for row in rows:
        require('shot' in row, f'{row["key"]} has no Watch sequence')
        pair = row['replay'], row['receipt']
        journeys.setdefault(pair, dict(key=row['key'], replay=row['replay'], sequence=row['receipt']))
    cases = list(journeys.values())
    return dict(version=1, expected=[c['key'] for c in cases], cases=cases)


def plan(rows, out):
    commands, archives, stops_seen, owners = [], set(), {}, {}
    for row in rows:
        key, replay, cursor = row['key'], row['replay'], row['cursor']
        if replay not in archives:
            archives.add(replay)
            commands.append(dict(key='verify.' + key, args=['verify', replay]))
        # Camera variants can have identical replay commands. Reproduce the cursor once,
        # then check every expected fingerprint independently against its actual result.
        signature = replay, cursor['tick'], cursor['applied'], cursor['pov'], stops.canonical(cursor['actors'])
        owners[key] = stops_seen.setdefault(signature, key)
        if owners[key] != key:
            continue
        args = ['replay', replay, '--at', str(cursor['tick']), '--applied', str(cursor['applied'])]
        if cursor['pov'] != -1:
            # Omitting --case would silently replay the unrestricted developer view.
            opening = dict(version=STEPS_VERSION, tick=cursor['tick'], applied=cursor['applied'], perspective=cursor['pov'],
                           steps=[dict(expect={'view.Tick': cursor['tick']})])
            if cursor['actors']:
                opening['actors'] = {name: dict(id=actor['id']) for name, actor in cursor['actors'].items()}
            path = out / ('case.' + key + '.json')
            path.write_bytes(stops.canonical(opening))
            args.extend(['--case', str(path)])
        commands.append(dict(key=key, args=args))
        if 'snapshot' in row:
            path = out / ('report.' + key + '.json')
            path.write_bytes(stops.canonical(row['snapshot']))
            commands.append(dict(key='report.' + key, args=['run', str(path), replay]))
    return commands, owners


def compare(row, actual):
    observed = identity(actual)
    expected = {k: row[k] for k in observed}
    require(stops.canonical(expected) == stops.canonical(observed), f'{row["key"]} changed replay position')


def run_batch(rows, out, extra=()):
    import scenario
    out = out.resolve()
    require(not out.is_relative_to(scenario.PROJECT.parent), 'Use a fresh private folder outside the source copy')
    out.mkdir(mode=0o700, parents=True, exist_ok=False)
    batch = out / 'batch'
    commands, owners = plan(rows, out)
    commands.extend(extra)
    path = out / 'plan.json'
    path.write_bytes(stops.canonical(commands))
    subprocess.run([scenario.PROJECT / 'Tools/scenario.sh', 'batch', '--plan', path, '--out', batch],
                   stdout=sys.stderr, check=True)
    receipt = batch / 'receipt.json'
    result = json.loads(stops.read(receipt))
    seal, results = scenario.reference(receipt, result['target'])
    require(result['schema'] == 2 and not result['failures']
            and [dict(key=r['key'], args=r['args']) for r in results] == commands, 'Incomplete replay batch')
    return dict(batch=str(receipt), sha256=seal), owners


def output(out, key):
    return json.loads(stops.read(out / 'batch' / key / 'output.log'), object_pairs_hook=unique)


def verify(rows, out):
    pin, owners = run_batch(rows, out)
    for row in rows:
        compare(row, output(out, owners[row['key']]))
    return pin


def workload(row, start):
    cursor = row['cursor']
    return dict(key='work.' + row['key'], args=['replay', row['replay'], '--work-from', str(start),
                '--seat', str(cursor['pov']), '--at', str(cursor['tick']), '--applied', str(cursor['applied'])])


def window(row, lead):
    cursor = row['cursor']
    require(stops.integers(cursor, ('pov',)) and 0 <= cursor['pov'] < stops.declared_roster(row['original']),
            'Select a player seat for workload extraction')
    require(0 <= lead <= cursor['tick'] - row['original']['StartTick'], 'Interval outside recording')
    start = cursor['tick'] - lead
    return start, dict(key='window.' + row['key'], args=['fork', row['replay'], '--at', str(start),
                       '--inputs', '0', '--ticks', str(lead), '--ai', 'recorded',
                       '--end-applied', str(cursor['applied'])])


def equivalent(row, clip, before, after, start):
    # Absolute input numbers differ. Exact tick, in-tick position, player, state,
    # filtered actor aliases and every intermediate state/report must survive.
    count = before['applied'] - before['start']
    require(before['applied'] == row['cursor']['applied'] and after['start'] == 0 and after['applied'] == count
            and clip['cursor']['applied'] == clip['cursor']['last'] == count
            and clip['original']['InputCount'] == count and clip['original']['StartTick'] == start
            and clip['original']['EndTick'] == row['cursor']['tick']
            and clip['original']['Staged'] is row['staged']
            and clip['original']['Seed'] == row['original']['Seed']
            and stops.survey_key(clip['original']) == stops.survey_key(row['original'])
            and all(clip['original'][k] == row['original'][k] for k in ('SeatCount','paired','participants'))
            and all(clip['cursor'][k] == row['cursor'][k] for k in ('tick','inputs','pov','rules','actors'))
            and clip['paused'] == row['paused'] and clip['authority'] == row['authority'],
            'Changed workload boundary, viewer or authority')
    data = before['outputs']
    require(data['seat'] == row['cursor']['pov'] and data['final'] == row['authority']
            and data['from'] == start and data['tick'] == row['cursor']['tick'] and data['inputs'] == count
            and data['observations'] == 1 + data['tick'] - start + count
            and all(stops.valid_hash(data[k]) for k in ('states', 'views'))
            and stops.canonical(data) == stops.canonical(after['outputs']), 'Changed workload trajectory')


def check_sources(original, compact):
    # These are different workloads. Check each seal and its live dependencies
    # independently, then require one implementation for the extraction.
    from compare_measurements import scenario_batch
    builds = set()
    for pin in (original, compact):
        path = Path(pin['batch'])
        batch = json.loads(stops.read(path), object_pairs_hook=unique)
        report = scenario_batch(path, batch)
        require(report.source == pin['sha256'] and not report.failures, 'Stale workload evidence')
        builds.add(tuple(batch[k] for k in ('source', 'assembly', 'harness', 'target')))
    require(len(builds) == 1, 'Different source, checks build or harness across extraction')


def extract(row, out, lead):
    start, command = window(row, lead)
    key, work = row['key'], workload(row, start)
    out = out.resolve()
    require(not out.exists(), 'Use a new private extraction directory')
    source, compact = out / 'source', out / 'compact'
    original, _ = run_batch([row], source, [command, work])
    compare(row, output(source, key))
    before = output(source, work['key'])
    replay = source / 'batch' / command['key'] / 'history.rcm'
    replay_hash = sha(replay)
    clipped = dict(row, replay=str(replay), cursor=dict(row['cursor'], applied=before['applied'] - before['start']))
    reduced, _ = run_batch([clipped], compact, [workload(clipped, start)])
    after = output(compact, work['key'])
    receipt = compact / 'batch' / key / 'output.log'
    clip = identity(output(compact, key))
    require(replay_hash == sha(replay) == clip['cursor']['sourceSha256'], 'Changed extracted recording')
    check_sources(original, reduced)
    equivalent(row, clip, before, after, start)
    # This is a simulator fixture. It cannot inherit a Watch request for the original history.
    item = dict(key=key, staged=row['staged'], purpose=row['purpose'], requires=['scenario replay'],
                workload=f"Ticks {start} through {clip['cursor']['tick']} ending at input {clip['cursor']['inputs']}",
                assertions=['Match state and viewer digests in the compact scenario batch.'],
                replay=str(replay.relative_to(out)), receipt=str(receipt.relative_to(out)), receiptSha256=sha(receipt))
    return dict(original=original, compact=reduced, fullBytes=Path(row['replay']).stat().st_size,
                compactBytes=replay.stat().st_size, full=before, extracted=after), item


def issue_files(folder):
    paths = [folder / 'issue.json']
    steps = folder / 'steps.json'
    if steps.exists() or steps.is_symlink():
        paths.append(steps)
    return {p.name: stops.sha(stops.read(p)) for p in paths}


def issue_flight(note, start=0):
    """Keep command clocks independent and count polls once across repeated frames."""
    frames = note.get('flight', [])
    require(isinstance(frames, list), 'Invalid flight history')
    clocks = ('pointerQueueMs', 'previewMs', 'decisionMs', 'acceptanceMs', 'movementMs')
    before = tick = applied = -1
    wall = -1
    samples, peaks = {}, {}
    last_poll = -1
    observer = None
    hitch = note.get('hitchFrame', -1)
    require(type(hitch) is int and (hitch == -1 or hitch >= 0 and any(
        f['frame'] == hitch for f in frames)), 'Missing flight trigger')
    for row in frames:
        require(stops.integers(row, ('frame','tick','applied','viewer','pressureFrame'))
                and row['viewer'] == note['viewer'] and row['frame'] > before
                and start <= row['tick'] <= note['tick'] and row['tick'] >= tick
                and (max(0, applied) <= row['applied'] <= note['applied'] if note['replay'] else row['applied'] == -1)
                and type(row['pressureSampled']) is bool
                and all(type(row[k]) in (int, float) and math.isfinite(row[k]) and row[k] >= 0
                        for k in ('wall','gapMs')) and row['wall'] >= wall, 'Invalid flight timeline')
        before, wall, tick, applied = row['frame'], row['wall'], row['tick'], row['applied']
        require(type(row['liveWatch']) is bool and all(
                type(row[k]) in (int, float) and math.isfinite(row[k]) and row[k] >= 0
                for k in ('requestedX', 'achievedX')) and
                (row['requestedX'] > 0 if note['replay'] else
                 not row['liveWatch'] and row['requestedX'] == row['achievedX'] == 0) and
                (observer is None or observer == row['liveWatch']), 'Invalid observer clock')
        observer = row['liveWatch']
        if row['pressureSampled']:
            poll = row['pressureFrame']
            # RidgeWorkload.Record emits a complete poll only. NSProcessInfo
            # states run from nominal to critical. Zero Metal advice is missing.
            reading = tuple(row.get(k) for k in ('thermalState','lowPower','memoryWarning','metalAllocated','metalRecommended'))
            heat, power, warning, allocated, recommended = reading
            require(0 <= poll <= before and poll >= last_poll
                    and type(heat) is int and 0 <= heat <= 3
                    and type(power) is bool and type(warning) is bool
                    and type(allocated) is int and 0 <= allocated < 2**64
                    and type(recommended) is int and 0 < recommended < 2**64
                    and samples.setdefault(poll, reading) == reading, 'Invalid flight pressure sample')
            last_poll = poll
        require(all(type(row[k]) is int and row[k] >= 0 for k in ('march','submitted','decided'))
                and (not note['replay'] or not any((row['march'], row['submitted'], row['decided']))),
                'Local command on an invalid flight timeline')
        if row['march']:
            for key in clocks:
                ms = row[key]
                require(type(ms) in (int, float) and math.isfinite(ms) and (ms == -1 or ms >= 0),
                        'Invalid command clock')
                if ms >= 0 and (key not in peaks or peaks[key]['ms'] < ms):
                    peaks[key] = dict(ms=ms, sequence=row['march'], frame=before)
    return dict(frames=len(frames), hitchFrame=hitch, pressurePolls=len(samples),
                longestGapMs=max((row['gapMs'] for row in frames), default=None),
                liveWatch=observer,
                requestedX=sorted({row['requestedX'] for row in frames if row['requestedX']}),
                lowestAchievedX=min((row['achievedX'] for row in frames if row['achievedX']), default=None),
                localMaxima={k:peaks.get(k) for k in clocks})


def issue_opening(note, steps):
    seat, tick, applied = note['viewer'], note['tick'], note['applied']
    _, maximum = stops.participant_limits()
    require(stops.integers(note, ('version','viewer','tick','applied','inputs','inspected','checkpoint'))
            and stops.integers(note, ('stock','rare','revision','seed')) and stops.event_serial(note.get('eventSerial'))
            and note['version'] == 1 and 0 <= seat < maximum and 0 <= note['inputs'] <= applied
            and type(note['paused']) is bool and type(note['hasSeed']) is bool
            and 0 <= note['checkpoint'] <= tick and type(note['replay']) is bool
            and (note['replay'] or seat == 0 and tick > 0 and note['paused'] is True)
            and all(type(f['viewer']) is int and f['viewer'] == seat for f in note.get('flight', [])),
            'Invalid issue cursor or perspective')
    contacts = {c['id']:c for c in note['contacts']}
    selected, actor = note['selected'], note['inspected']
    require(isinstance(selected, list) and len(contacts) == len(note['contacts']) and len(selected) == len(set(selected))
            and all(type(i) is int and i in contacts and contacts[i]['seat'] == seat for i in selected)
            and (not actor or actor in contacts), 'Invalid selection or inspected actor')
    test = note['expectation']
    require(test in ('None','Position','Actor','Arrive','FinishQueue','LoseSight')
            and (steps is None) == (test == 'None'), 'Missing or unexpected issue steps')
    expected = {'view.Tick':tick, 'view.Stock':note['stock'], 'view.Rare':note['rare'],
                'view.ConfigRevision':note['revision']}
    if steps is not None:
        require(test == 'Position' or actor in contacts, 'Missing issue subject')
        subject = {} if test == 'Position' else {'subject': dict(id=actor, seat=contacts[actor]['seat'])}
        if test == 'Actor':
            expected.update({'subject.' + k:contacts[actor][k.lower()] for k in ('Health','X','Y')})
        if not (stops.integers(steps, ('version','tick','applied','perspective')) and steps['version'] == STEPS_VERSION
                and (steps['tick'], steps['applied'], steps['perspective']) == (tick, applied, seat)
                and stops.canonical(steps.get('actors', {})) == stops.canonical(subject)
                and isinstance(steps['steps'], list) and steps['steps']
                and stops.canonical(steps['steps'][0]) == stops.canonical(dict(expect=expected))):
            raise ScenarioRefusal('issue-opening-mismatch', 'Scenario opening disagrees with the issue')
    # Build only a static check from permitted fields. Never execute supplied steps,
    # player descriptions, administrative actions or recorded receipt text.
    expected.update({'view.EventSerial':note['eventSerial'], 'view.Paused':note['paused'], 'count.*.*':len(contacts)})
    selectors, aliases = {}, {}
    chosen = set(selected)
    for i, c in contacts.items():
        require(stops.integers(c, ('id','seat','x','y','health')) and i > 0 and 0 <= c['seat'] < maximum
                and text(c['kind']), 'Invalid issue contact')
        name = 'subject' if actor == i else f'u{i}'
        selectors[name] = dict(id=i, seat=c['seat'], kind=c['kind'])
        for field in ('Health','X','Y'):
            expected[name + '.' + field] = c[field.lower()]
        if actor == i or i in chosen:
            aliases[name] = dict(id=i)
    check = dict(version=STEPS_VERSION, tick=tick, applied=applied, perspective=seat, steps=[dict(expect=expected)])
    if selectors:
        check['actors'] = selectors
    return dict(tick=tick, applied=applied, pov=seat, actors=aliases), check


def check_issue(note, state):
    saved, cursor = state['original'], state['cursor']
    count = stops.declared_roster(saved)
    subject = note['inspected']
    ids = set(note['selected'])
    if subject:
        ids.add(subject)
    actors = {'subject' if i == subject else f'u{i}':i for i in ids}
    require(saved['Staged'] is False and saved['arena'] == 'Ridge' and (note['replay'] or saved['Solo'])
            and saved['EndTick'] == note['tick'] == cursor['tick']
            and saved['InputCount'] == note['applied'] == cursor['applied']
            and cursor['inputs'] == note['inputs'] and stops.integers(note, ('viewer',))
            and cursor['pov'] == note['viewer'] and 0 <= note['viewer'] < count
            and all(stops.integers(c, ('seat',)) and 0 <= c['seat'] < count for c in note['contacts'])
            and actors == {k:v['id'] for k,v in cursor['actors'].items()}
            and note['checkpoint'] == state['restoredTick'] and note['board'] == saved['BoardCode']
            and note.get('surveyStamp') == saved['SurveyStamp']
            and note['rules'] == cursor['rules'] and note['paused'] is state['paused']
            and note['hasSeed'] is (saved['Seed'] is not None) and note['seed'] == (saved['Seed'] or 0)
            and note['finalFingerprint'] == state['authority'] == saved['FinalFingerprint']
            and note['sourceSha256'] == cursor['sourceSha256'], 'Issue does not match the authoritative replay')


def import_issue(folder, out):
    require(folder.is_dir() and not folder.is_symlink() and not out.resolve().is_relative_to(folder.resolve()),
            'Choose a captured issue folder and a separate fresh output')
    folder = folder.resolve()
    replay = folder / 'match.rcm'
    pins = issue_files(folder)
    note = json.loads(stops.read(folder / 'issue.json'), object_pairs_hook=unique)
    steps = json.loads(stops.read(folder / 'steps.json'), object_pairs_hook=unique) if 'steps.json' in pins else None
    require('steps.json' not in pins or isinstance(steps, dict), 'Invalid issue steps')
    require(replay.is_file() and not replay.is_symlink() and sha(replay) == note['sourceSha256'],
            'Changed issue recording')
    cursor, snapshot = issue_opening(note, steps)
    row = dict(key='issue', replay=str(replay), cursor=cursor, snapshot=snapshot)
    seal, _ = run_batch([row], out)
    result = output(out, 'issue')
    seen = result['observations']
    # Only the replay's recent suffix is available here. Never infer the other
    # player's receipts or execute recorded orders from the issue metadata.
    start = cursor['applied'] - len(seen['inputs'])
    fields = ('Tick','Unit','X','Y','Heading','Flags','X2','Y2','action','Accepted')
    recent = [dict(applied=i, **{k.lower():entry[k] for k in fields})
              for i, entry in enumerate(seen['inputs'], start + 1)
              if entry['origin'] == 'Player' and entry['Seat'] == cursor['pov']]
    claimed = [{k:entry[k] for k in ('applied', *(name.lower() for name in fields))}
               for entry in note['commands'] if entry['applied'] > start]
    if stops.canonical(recent) != stops.canonical(claimed):
        raise ScenarioRefusal('issue-command-history-mismatch', 'Changed issue command history')
    require(note['settings'] == seen['rules'], 'Changed issue settings')
    item = dict(key='issue', purpose=note['description'] if text(note.get('description')) else 'Captured issue',
                workload=f"Player {cursor['pov']} at tick {cursor['tick']}",
                requires=['scenario replay'], assertions=['Reproduce the captured player report.'],
                replay=str(replay), receipt='batch/issue/output.log', receiptSha256=sha(out/'batch/issue/output.log'),
                capture=pins, staged=False)
    index = out / 'index.json'
    rows = list(resolve(index, [item]))
    history = issue_flight(note, rows[0]['original']['StartTick'])
    with index.open('xb') as stream:
        stream.write(stops.canonical(dict(version=1, positions=[item])))
    return dict(index=str(index), indexSha256=sha(index), verifiedReplay=seal, positions=rows,
                flight=history, stepsRun=False)


def main(argv):
    os.umask(0o077)
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('index', type=Path)
    parser.add_argument('keys', nargs='*')
    parser.add_argument('--find', default='', help='Case-insensitive search in names and descriptions')
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--verify', type=Path, metavar='NEW_FOLDER', help='Run authoritative replay checks')
    mode.add_argument('--watch-plan', action='store_true', help='Print a Watch batch of complete selected sequences')
    mode.add_argument('--extract', type=Path, metavar='NEW_FOLDER', help='Extract one exact simulator workload')
    parser.add_argument('--lead', type=int, metavar='N', help='Number of preceding ticks to include, zero for same-tick')
    mode.add_argument('--import-issue', type=Path, metavar='NEW_FOLDER', help='Import a recorded player issue')
    opts = parser.parse_args(argv)
    if opts.import_issue:
        if opts.keys or opts.find or opts.lead is not None:
            parser.error('Supply the capture directory and --import-issue NEW_FOLDER only')
        print(json.dumps(import_issue(opts.index, opts.import_issue), allow_nan=False))
        return
    if (opts.lead is None) != (opts.extract is None):
        parser.error('Use --extract and --lead together')
    digest = sha(opts.index)
    selected = select(opts.index, opts.keys, opts.find)
    rows = list(resolve(opts.index, selected))
    verification = verify(rows, opts.verify) if opts.verify else None
    if opts.extract:
        require(len(rows) == 1, 'Choose one position for extraction')
        verification, item = extract(rows[0], opts.extract, opts.lead)
    if verification:
        require(list(resolve(opts.index, selected)) == rows, 'Position input changed during replay')
    require(sha(opts.index) == digest, 'Index changed during lookup')
    if opts.extract:
        with (opts.extract / 'index.json').open('xb') as stream:
            stream.write(stops.canonical(dict(version=1, positions=[item])))
    result = watch_plan(rows) if opts.watch_plan else dict(indexSha256=digest, verifiedReplay=verification, positions=rows)
    print(json.dumps(result, allow_nan=False))


if __name__ == '__main__':
    try:
        main(sys.argv[1:])
    except (OSError, ValueError, KeyError, TypeError, AttributeError, subprocess.CalledProcessError) as exc:
        if isinstance(exc, ScenarioRefusal):
            exc.report()
        sys.exit(f'Position lookup failed. {exc}')
