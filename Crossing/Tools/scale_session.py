"""One isolated Watch sequence. An edit never changes the recorded game."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from time import monotonic
from types import SimpleNamespace

import projections
import scale
from scale import ROOT, SOURCE, require
import watch
import watch_stops as stops

PROJECT = ROOT / 'Crossing'
INSPECTION = ROOT / 'AtlasInspection'
SEAL = INSPECTION / 'scale-build.json'


def read(path):
    return json.loads(scale.snapshot(path), object_pairs_hook=scale.distinct)


def launch(args):
    result = subprocess.run(args, cwd=ROOT, stdout=sys.stderr)
    require(result.returncode == 0, f'{Path(args[0]).name} failed. Inspect the private run output.')


def inputs():
    # Include imported meshes and native assets, the Editor build definition,
    # package lock, settings and any additional private diagnostic readers.
    paths = [SOURCE, INSPECTION / 'staged.json', PROJECT / 'Tools/scale.py',
             PROJECT / 'Tools/editor.sh', PROJECT / 'Tools/Atlas/inspection/stage.py']
    for tree in ('Assets', 'Packages', 'ProjectSettings'):
        for path in (PROJECT / tree).rglob('*'):
            require(not path.is_symlink(), f'Linked project input {path}')
            if path.is_file():
                paths.append(path)
    return {str(p.relative_to(ROOT)): projections.digest(p) for p in sorted(paths)}


def binaries():
    app = watch.PLAYER.parents[2]
    code = stops.backend_inputs(app / 'Contents')
    require(any(b'ScaleSession' in scale.snapshot(p) for p in code
                if p.name in ('Assembly-CSharp.dll', 'global-metadata.dat')),
            'Prepare the Watch diagnostic player first.')
    # No host, installed app or live connection participates in Watch replay.
    return {str(p.relative_to(app)): projections.digest(p)
            for p in sorted(app.rglob('*')) if p.is_file()}


def prepare():
    require(not SEAL.exists(), 'Use a fresh disposable checkout to prepare a new session.')
    import toolchain
    toolchain.resolve('editor', PROJECT)
    # Check process access before writing the overlay. The Editor launcher
    # checks again when this project reaches the front of the queue.
    watch.isolation.preflight('editor')
    if not INSPECTION.exists():
        launch([sys.executable, '-B', stops.INSPECTION / 'stage.py', PROJECT, '--watch'])
    overlays = read(INSPECTION / 'staged.json')
    require('Assets/Client/WatchScale.cs' in overlays and
            all((PROJECT / p).resolve().is_relative_to(PROJECT) and projections.digest(PROJECT / p) == h
                for p, h in overlays.items()), 'Missing or stale scale overlay.')
    before = inputs()
    # A first Unity import creates metadata and generated resources. Keep the
    # complete post-import tree and reject code or package changes across build.
    started = monotonic()
    launch([PROJECT / 'Tools/editor.sh', 'diagnostics'])
    after = inputs()
    require(all(after.get(k) == v for k, v in before.items()
                if k.endswith(('.cs', '.py', '.json', '.shader', '.hlsl', '.prefab'))),
            'Build inputs changed during preparation.')
    seal = dict(source=after, player=binaries(), defines=['CROSSING_DIAGNOSTICS'],
                buildSeconds=monotonic()-started, helper=None)
    with SEAL.open('xb') as f:
        f.write(stops.canonical(seal))
    print(json.dumps(dict(build=projections.digest(SEAL), sourceRevision=after[str(SOURCE.relative_to(ROOT))])))


def check_build():
    require(SEAL.is_file(), 'Use scale.py session --prepare in a private checkout first.')
    seal = read(SEAL)
    require(seal['defines'] == ['CROSSING_DIAGNOSTICS'] and seal['source'] == inputs()
            and seal['player'] == binaries(), 'Prepared project or player changed. Prepare a fresh disposable copy.')
    return projections.digest(SEAL)


def alternatives(doc, edits):
    require(isinstance(edits, list) and edits, 'Supply at least one named edit.')
    rows = {part['key']: part for part in doc['components']}
    results = {}
    for edit in edits:
        require(isinstance(edit, dict) and {'name','key'} <= edit.keys() <=
                {'name','key','by','socketY',*scale.AXES}, 'Use a name, component key and dimensions or by.')
        key, name = edit['key'], edit['name']
        require(isinstance(key, str) and key in rows,
                'Only presentation components can be refreshed. Recreate physical edits in a compatible match.')
        require(isinstance(name, str) and re.fullmatch('[a-z0-9][a-z0-9_-]{0,47}', name) and
                name not in results and name not in ('original','discard') and not name.startswith('motion-'),
                'Use a unique, lowercase edit name.')
        require(all(isinstance(n, (str, int, float)) and not isinstance(n, bool)
                    for n in edit.values()), 'Expected dimensions or factor as decimal numbers.')
        options = SimpleNamespace(keys=[key], all=False, **{
            k: str(edit[k]) if k in edit else None for k in ('by', *scale.AXES)})
        if 'socketY' in edit:
            require(key in ('CU-Tower/gun','FS-Tower/gun'), 'Only a tower gun has a signed vertical socket.')
            options.socket_y = str(edit['socketY'])
        change = scale.resize(doc, options)[key]
        if isinstance(change, dict):
            results[name] = dict(component=key, mm=[n or 0 for n in change['mm']], socketY=change['socketY'])
        else:
            results[name] = dict(component=key, mm=[n or 0 for n in change])
    return results


def sequence(fixture, choices, revision, build, source):
    # Keep original SUITE cursors, masks and camera. Optional step shots
    # exercise the last alternative before returning to the opening position.
    stops.prepare(fixture, source)
    first, *motion = fixture['shots']
    require(set(fixture) == {'version','shots','expected'} and first.get('isolate') and
            all(s['action'] == 'step' and not s.get('isolate') for s in motion),
            'Supply one isolated opening seek and optional complete single steps.')
    for s in fixture['shots']:
        cursor = s['cursor']
        require('cursor' in cursor and s.get('actor') == first['actor'] and
                cursor['cursor']['actors'][s['actor']]['seat'] == cursor['cursor']['pov'] and
                cursor['cursor']['actors'][s['actor']]['id'] ==
                first['cursor']['cursor']['actors'][first['actor']]['id'],
                'Choose the same owned actor and complete scenario replay receipts.')
    original = dict(component=next(iter(choices.values()))['component'], mm=[])
    shots, labels = [], []
    def add(name, item, action, fit, probe=False):
        shot = dict(item, name=name, action=action)
        if not probe:
            for k in ('guard','isolate','region'):
                shot.pop(k, None)
        shot['fit'] = dict(fit, generation=len(shots)+1)
        shots.append(shot)
        labels.append(name)
        if probe:
            labels.extend((name+'-absent', name+'-restored'))
    add('original', first, 'seek', original, True)
    for name, fit in choices.items():
        add(name, first, 'hold', fit)
    for i, item in enumerate(motion):
        add(f'motion-{i+1}', item, 'step', next(reversed(choices.values())))
    add('discard', first, 'seek' if motion else 'hold', original)
    return dict(version=1, shots=shots, expected=labels, identical=[['original','discard']],
                session=dict(revision=revision, build=build))


def publish(path, doc, before, fit, result, folder):
    changes = {fit['component']: tuple(value or None for value in fit['mm'])}
    if 'socketY' in fit:
        key = fit['component']
        changes[key] = dict(mm=changes[key], socketY=fit['socketY'])
    resolved = scale.resolve(doc, changes)
    require(all(resolved[k] == result[k] for k in ('physical','presentation')),
            'Compiled and captured candidates differ. Nothing was applied.')
    updated = scale.encode(scale.candidate(doc, resolved))
    outputs = scale.projections(scale.decode(updated))
    master = str(path.relative_to(ROOT))
    after = {master: updated, **outputs}
    affected = [name for name in after if after[name] != before[name]]
    require(affected and set(affected) == {master, scale.PRESENTATION},
            'Expected one changed fit and its client projection.')
    (folder / 'measurements.json').write_bytes(stops.canonical(resolved))
    scale.publish(path, before, after)
    return dict(changed=affected, sourceRevision=scale.digest(updated))


def publication_inputs():
    # Preview can run without .NET. Publishing additionally needs the supported
    # SDK and complete adapter project, checked before spending a player slot.
    import toolchain
    sdk = toolchain.resolve('scenario', PROJECT)
    files = [PROJECT / 'Tools/Scale' / name for name in ('Scale.csproj', 'Program.cs')]
    return (sdk['versions']['dotnet'], *[projections.digest(path) for path in files])


def run(args, path):
    require(path == SOURCE and ROOT.is_relative_to('/private/tmp'),
            'Prepare and use a private disposable checkout under /private/tmp.')
    require(not os.path.lexists(scale.journal(path)), 'Recover the interrupted scale publication first.')
    original = scale.snapshot(path)
    doc = scale.decode(original)
    scale.check(ROOT, doc)
    options = (args.replay, args.fixture, args.edits, args.output)
    if args.prepare:
        require(not any((*options, args.revision, args.apply)), 'Use --prepare on its own.')
        return prepare()
    require(all(options), 'Use --replay, --fixture, --edits and a fresh --output.')
    rev = scale.digest(original)
    require(args.revision == rev or args.revision is None and args.apply is None,
            'Missing or stale source revision. Preview again.')
    before = {str(path.relative_to(ROOT)): original, **{k:scale.snapshot(ROOT/k) for k in scale.CONSUMERS}}
    replay, folder = args.replay.resolve(strict=True), args.output.resolve()
    require(replay.suffix == '.rcm' and args.output.is_absolute() and not folder.is_relative_to(ROOT),
            'Use a recording and a fresh absolute output directory outside the checkout.')
    choices = alternatives(doc, read(args.edits))
    require(args.apply is None or args.apply in choices, 'Choose a named edit to apply.')
    adapter = publication_inputs() if args.apply is not None else None
    source = projections.digest(replay)
    build = check_build()
    try:
        spec = sequence(read(args.fixture), choices, rev, build, source)
        stops.prepare(spec, source)
    except (TypeError, KeyError, IndexError, AttributeError) as error:
        raise ValueError('Incomplete session fixture.') from error
    folder.mkdir(parents=True, mode=0o700)
    plan = folder / 'plan.json'
    plan.write_bytes(stops.canonical(spec))
    cmd = ['--replay', replay, '--sequence', plan]
    launch([sys.executable, '-B', PROJECT / 'Tools/watch.py', *cmd, '--dry-run', '--output', folder/'preflight'])
    launch([ROOT/'benchmark/run-comparison.sh', '--watch', *cmd, '--output', folder/'watch'])
    require(check_build() == build and projections.digest(replay) == source,
            'Session inputs changed. Nothing was applied.')
    summary = read(folder / 'watch/summary.json')
    require(summary['sequence'] == projections.digest(folder / 'preflight/sequence.json') and
            summary['source'] == source, 'Preflight and capture disagree.')
    report = dict(sourceRevision=rev, build=build, scenario=source, responses=summary['fits'], applied=None)
    if args.apply is not None:
        require(adapter == publication_inputs(), 'Scale adapter changed. Nothing was applied.')
        report['applied'] = publish(path, doc, before, choices[args.apply], report['responses'][args.apply], folder)
    (folder/'session.json').write_bytes(stops.canonical(report))
    print(json.dumps(report, sort_keys=True))


def attach(request, item, shot, index):
    """Validate the fit fields before handing a normal STOP cursor to Unity."""
    session = request['session']
    fit = item.get('fit')
    require(isinstance(session, dict) and set(session) == {'revision','build'} and
            all(stops.valid_hash(v) for v in session.values()) and isinstance(fit, dict) and
            set(fit)-{'socketY'} == {'generation','component','mm'} and
            isinstance(fit['component'], str) and re.fullmatch('[A-Za-z0-9-]+/[A-Za-z0-9-]+', fit['component']) and
            scale.integer(fit['generation']) and fit['generation'] == index+1, 'Stale or incomplete scale request.')
    mm = fit['mm']
    end = index == len(request['shots']) - 1
    if 'socketY' in fit:
        require(index and not end and fit['component'] in ('CU-Tower/gun','FS-Tower/gun') and
                scale.integer(fit['socketY'], low=-2147483646), 'Invalid tower socket.')
        shot['hasSocket'] = True
    require(isinstance(mm, list) and (mm == [] if index == 0 or end else
            len(mm) == 3 and all(scale.integer(n, 0) for n in mm) and (any(mm) or 'socketY' in fit)),
            'Expected one resolved component edit or an explicit reset.')
    cursor = item['cursor']
    require('cursor' in cursor and shot['actor'] and
            cursor['cursor']['actors'][item['actor']]['seat'] == shot['pov'] and shot['pov'] >= 0 and
            not shot['inspect'] and shot['actor'] ==
            request['shots'][0]['cursor']['cursor']['actors'][request['shots'][0]['actor']]['id'] and
            shot['pov'] == request['shots'][0]['cursor']['cursor']['pov'], 'Wrong session actor, viewpoint or mode.')
    if not index:
        require(len(request['shots']) >= 3 and shot['name'] == 'original' and
                shot['action'] == 'seek' and shot['isolate'], 'Begin with an isolated original.')
    else:
        require(not shot['isolate'] and (shot['name'] == 'discard' and shot['action'] in ('seek','hold')
                if end else shot['action'] in ('hold','step')), 'Invalid warm session operation.')
    shot.update(fit)


def probe(folder, plan, digest):
    """Reuse STOP on the first complete triplet while its child still holds."""
    source = plan['sourceSha256']
    item = read(folder / 'request.json')['shots'][0]
    rows = [json.loads(line) for line in stops.read(folder / 'frames.jsonl').splitlines()]
    labels = ['original','original-absent','original-restored']
    require([r['name'] for r in rows] == labels, 'Incomplete or reordered readiness probe.')
    for row in rows:
        stops.check_row(row, plan['shots'][0], item, digest, source)
        stops.decode(folder, row)
    stops.visibility(folder, item, dict(zip(labels, rows)))
    responses(folder, plan['shots'][:1], {rows[0]['name']:rows[0]})
    ack = folder / 'probe.tmp'
    with ack.open('x') as f:
        f.write(digest)
    ack.rename(folder / 'probe.ok')


def capture(command, env, timeout, folder, plan):
    """Launch exactly one child under the Watch lease. Never search for or kill other players."""
    start = monotonic()
    digest = stops.sha(stops.canonical(plan))
    require(env['HOME'] == env['CFFIXED_USER_HOME'] == str(folder/'home') and
            env['TMPDIR'] == str(folder/'tmp')+'/' and Path(command[0]) == watch.PLAYER,
            'Incorrect session home or player.')
    with watch.isolation.process(command, cwd=watch.PLAYER.parents[3], env=env,
                                 memory_trace=folder/'player-memory.jsonl') as child:
        try:
            run = dict(pid=child.pid, player=projections.digest(watch.PLAYER), home=env['HOME'])
            (folder / 'child.json').write_bytes(stops.canonical(run))
            while child.poll() is None and stops.progress(folder)['lastStep'] != 'original-restored':
                if monotonic()-start >= timeout:
                    raise TimeoutError('Watch timed out before completing the original probe.')
                try:
                    child.wait(timeout=.1)
                except subprocess.TimeoutExpired:
                    pass
            if child.poll() is None:
                run['probeSeconds'] = monotonic()-start
                probe(folder, plan, digest)
                child.wait(timeout=max(0,timeout-(monotonic()-start)))
            require(child.returncode == 0 and 'probeSeconds' in run, 'Watch failed before completing the session.')
            run['elapsedSeconds'] = monotonic()-start
            (folder / 'child.json').write_bytes(stops.canonical(run))
        finally:
            if child.poll() is None:
                child.terminate()
                try:
                    child.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    child.kill()
                    child.wait()


def responses(folder, shots, rows):
    """A successful call requires the actual opening assembly and pixels back."""
    first = rows['original']
    previous = first['fit']['presentation']
    matches, results = {}, {}
    for shot in shots:
        name = shot['name']
        row = rows[name]
        fit = row['fit']
        same = shot['action'] == 'seek' or row['tick'] == first['tick']
        expected = first['fit']['presentation'] if shot['action'] == 'seek' else previous
        require(fit['generation'] == shot['generation'] and fit['picked'] == shot['actor'] and
                fit['picked'] in fit['consumers'] and fit['previous'] == expected and
                fit['physical'] == first['fit']['physical'] and stops.valid_hash(fit['physical']) and
                stops.valid_hash(fit['presentation']) and fit['settledMs'] >= 0 and row['parts'],
                f'{name} lost fit, pick, generation or physical identity.')
        key = fit['presentation']
        if same:
            stops.match(first, row, stops.POSITION+stops.PRIVATE+stops.CAMERA+stops.SUBJECT)
            other = matches.setdefault(key, row)
            require(other['pixelsSha256'] == row['pixelsSha256'] and stops.parts(other) == stops.parts(row),
                    f'{name} repeated fit differs from its first frame.')
        if name == 'discard':
            require(key == first['fit']['presentation'] and same, 'Original fit was not restored.')
        results[name] = dict(fit, frame=row['frame'], component=shot['component'], tick=row['tick'],
                             applied=row['applied'], pixels=row['pixelsSha256'], mm=shot['mm'])
        if 'socketY' in shot:
            results[name]['socketY'] = shot['socketY']
        previous = key
    return results
