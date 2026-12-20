"""Find private match positions by key or purpose. Never publish the index or output.

Use a v1 JSON object with a positions array. Each row has a unique key, purpose,
workload, nonempty string lists requires and assertions, a staged boolean, a replay
path and a receipt path with receiptSha256. Paths resolve from the index. Use the
JSON output of scenario.sh replay, or a Watch sequence with shot set to the stop
label. Both carry the recording hash. Keep the whole sequence for Watch.

By default check file identities and cursor structure offline. --verify uses the
scheduled scenario batch to verify the archives and reproduce the selected stops.
Assertions describe intended checks. Replay does not execute them or launch Watch.
For a player seat use INDEX KEY --extract NEW --lead N. Start immediately before
inputs at tick T-N, stop at the selected operation at T and pin every intervening
state and filtered report. Reuse NEW/compact/plan.json with scenario.sh batch
--compare NEW/compact/batch/receipt.json. Recheck the original before adoption.
"""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys

import watch_stops as stops
from watch_stops import require
from workspace import sha, unique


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
        require(set(item) - {'shot'} == {'key', 'purpose', 'workload', 'requires', 'assertions', 'staged',
                                         'replay', 'receipt', 'receiptSha256'}
                and all(text(item[k]) for k in ('purpose', 'workload', 'replay', 'receipt'))
                and all(isinstance(item[k], list) and item[k] and all(map(text, item[k]))
                        for k in ('requires', 'assertions'))
                and type(item['staged']) is bool and ('shot' not in item or text(item['shot']))
                and stops.valid_hash(item['receiptSha256']), f'{key} invalid metadata')
        description = ' '.join([key, item['purpose'], item['workload'], *item['requires'], *item['assertions']])
        if (not keys or key in keys) and find.casefold() in description.casefold():
            rows.append(item)
    require(len(keys) == len(set(keys)) and (not keys or len(rows) == len(keys)) and rows,
            'Unknown, repeated or unmatched position')
    return rows


def identity(receipt):
    cursor, source = receipt['cursor'], receipt['original']
    require(type(source['CanWatch']) is bool and (cursor['pov'] != -1 or source['CanWatch']),
            'Full perspective is unavailable')
    require(type(source['Staged']) is bool and stops.integers(source, ('StartTick', 'EndTick', 'InputCount'))
            and stops.integers(receipt, ('RestoredTick', 'Tick', 'Applied'))
            and source['StartTick'] <= receipt['RestoredTick'] <= cursor['tick'] <= source['EndTick']
            and cursor['last'] <= source['InputCount'] and text(cursor['rules']) and isinstance(cursor['actors'], dict)
            and receipt['observations']['Tick'] == cursor['tick']
            and type(receipt['observations']['Paused']) is bool,
            'Incomplete or inconsistent scenario receipt')
    return dict(cursor=cursor, authority=receipt['fingerprint'], restoredTick=receipt['RestoredTick'],
                paused=receipt['observations']['Paused'], original=source)


def resolve(index, rows):
    hashes, requests = {}, {}
    for item in rows:
        replay, receipt = (index.parent / item[k] for k in ('replay', 'receipt'))
        require(replay.suffix == '.rcm' and replay.is_file() and not replay.is_symlink(), f'Invalid replay {replay}')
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
        stop = item.get('shot', 'stop')
        require(stop in requests[pin], f'{item["key"]} missing shot {stop}')
        state = requests[pin][stop]
        require(state['original']['Staged'] is item['staged'], f'{item["key"]} incorrect staging')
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
            opening = dict(version=1, tick=cursor['tick'], applied=cursor['applied'], perspective=cursor['pov'],
                           steps=[dict(expect={'view.Tick': cursor['tick']})])
            if cursor['actors']:
                opening['actors'] = {name: dict(id=actor['id']) for name, actor in cursor['actors'].items()}
            path = out / ('case.' + key + '.json')
            path.write_bytes(stops.canonical(opening))
            args.extend(['--case', str(path)])
        commands.append(dict(key=key, args=args))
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
    require(cursor['pov'] in (0, 1), 'Select a player seat for workload extraction')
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
            and clip['original']['BoardCode'] == row['original']['BoardCode']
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
    opts = parser.parse_args(argv)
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
        sys.exit(f'Position lookup failed. {exc}')
