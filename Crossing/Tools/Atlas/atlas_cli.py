"""Run Atlas procedures against a private, revisioned production contract."""
import argparse
from contextlib import ExitStack, closing, nullcontext
from dataclasses import dataclass, field
import fcntl
from functools import cache
from itertools import count
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone

sys.dont_write_bytecode = True
from evidence import atlas_evidence as ledger, revisions, state as compact

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
BLENDER = HERE.parent/'KitTransfer/Blender'
sys.path.insert(0,str(BLENDER))
sys.path.insert(0,str(ROOT/'benchmark'))
import background
sys.path.insert(0, str(background.TOOLS))
import lod as levels
import isolation
import submissions
DEFAULT = ROOT/'design/review/atlas-pilots/complete/increments'
PLAYER_ROOT = Path('/private/tmp').resolve()
ROUTES = {'compare': {'compare'}, 'preflight': {'preflight','bounds'},
          'validate': {'motion','frames','bounds','retained'}, 'preview': set(revisions.UNITY_RECIPES),
          'verify': None}


def arguments():
    parser = argparse.ArgumentParser(prog="atlas", description=__doc__)
    parser.add_argument('action', choices=['inspect','plan','review','library','state',*ROUTES])
    parser.add_argument('ids', metavar='ID', nargs='*')
    parser.add_argument('--jobs', type=submissions.jobs,
                        help='Bound independent checks across cases. Use 1 for serial reproduction.')
    parser.add_argument('--slot', action='append', default=[], metavar='ID=SLOT',
                        help='Use an existing isolated mesh slot for this asset. Defaults to ATLAS_SLOT.')
    parser.add_argument('--timeout', type=float, default=3600,
                        help='Wall seconds per command, including any mesh wrapper wait (default: %(default)s)')
    parser.add_argument('--full',action='store_true',help='Include commands and unchanged inventory')
    parser.add_argument('--asset',help='Filter library by asset')
    parser.add_argument('--discover',action='store_true',help='Read even stale library records without approving them')
    parser.add_argument('--cases', type=Path, default=os.getenv('ATLAS_CASES'),
                        help='Private case root. Defaults to current branches, never the archived journals.')
    parser.add_argument('--check', action='append', help='Select a named check and its prerequisites')
    flags=parser.add_mutually_exclusive_group()
    for flag in ('force','changed','dry-run'):
        flags.add_argument('--'+flag,action='store_true')
    for flag in ('motion','materials','effects'):
        parser.add_argument('--'+flag,action='store_true')
    opts = parser.parse_intermixed_args()
    if not 0 < opts.timeout <= 86400:
        parser.error('Choose a positive timeout no greater than a day')
    if opts.slot and opts.action not in ROUTES:
        parser.error('--slot is only available for operations that run checks')
    return opts


def mesh_slot(lane):
    wrapper = Path(os.getenv('ATLAS_WRAPPER', ROOT/'benchmark/run-comparison.sh')).resolve(strict=True)
    if wrapper.name != 'run-comparison.sh' or not re.fullmatch('[a-zA-Z0-9_-]+', lane):
        raise ValueError('Configure ATLAS_SLOT or --slot ID=SLOT and the isolated run-comparison.sh')
    # Match --mesh's direct-child contract before submitting any part of a batch.
    project = wrapper.parents[1]/lane/'Crossing'
    if (not os.access(wrapper, os.X_OK) or not project.is_dir()
            or any(p.is_symlink() for p in (project.parent, project, project/'Library',
                                            project/'Builds', project/'Builds/Tools'))):
        raise ValueError(f'Expected an executable mesh wrapper and isolated slot {project}')
    return wrapper, project


def player_path(root, spec):
    player = (root/spec['player']).resolve(strict=True)
    if os.getenv('ATLAS_PLAYER') and player != Path(os.environ['ATLAS_PLAYER']).resolve(strict=True):
        raise ValueError('ATLAS_PLAYER differs from the revisioned player')
    if not player.is_relative_to(PLAYER_ROOT) or not os.access(player, os.X_OK):
        raise ValueError('Only executable disposable offscreen players are supported')
    return player


def jobs(root, spec, args, slot=None):
    """Only known adapters can start processes. All engines use the project wrapper."""
    env=os.environ
    path=lambda key:str((root/spec[key]).resolve(strict=True))
    kind=spec['type']
    @cache
    def python():
        return background.tool('atlas','python')
    def wrap(mode,*args):
        lane = slot if slot is not None else env.get('ATLAS_SLOT', '')
        wrapper, _ = mesh_slot(lane)
        return [str(wrapper),'--mesh',lane,mode,*args]
    if kind in ('compare','preflight'):
        lod=str(levels.read().comparison_level(spec.get('lod',0)))
        stage_inputs=json.dumps(spec['stage_inputs'],separators=(',',':'))
        stage=os.path.abspath(root/spec['stage'])
        if kind=='preflight':
            prefix=wrap('run')
            with background.command(HERE/'preflight.py',stage_inputs,path('config'),stage,args,lod) as cmd:
                yield prefix+cmd
        else:
            cmd=[python(),'-B',str(BLENDER/'atlas_compare.py'),path('config'),stage,str(args),
                 '--lod',lod,'--stage-inputs',stage_inputs]
            for key in ('camera','previous'):
                if key in spec:cmd.extend(['--'+key,path(key)])
            yield wrap('run',*cmd)
    elif kind in (*revisions.UNITY_RECIPES, 'retained'):
        if kind == 'retained':
            args = Path(path('capture'))/'output'
        else:
            player=player_path(root, spec)
            bindings={'assembly':'ATLAS_ASSEMBLY','materials':'ATLAS_INSPECTION','effects':'ATLAS_EFFECTS'}
            params=[v+'='+path(k) for k,v in bindings.items() if k in spec]
            # Only switch homes inside the wrapper, after the pinned launcher and admission.
            unset = [arg for key in sorted(env) if key in bindings.values() or key.startswith('CROSSING_WATCH_')
                     for arg in ('-u', key)]
            with tempfile.TemporaryDirectory(dir=args.parent, prefix='player-') as home:
                yield wrap('run','--resource','player','env',*unset,'HOME='+home,'CFFIXED_USER_HOME='+home,
                           'TMPDIR='+home+'/',*params,'PROOF_FILTER='+spec['groups'],'PROOF_OUT='+str(args),
                           sys.executable,'-B',str(ROOT/'benchmark/isolation.py'),'owned-player',
                           str(player),'-batchmode','-noaudio','-force-metal','-logFile',str(args/'metal.log'))
        for binding, scripts in revisions.ANALYZERS.items():
            if binding not in spec:
                continue
            cmd=[python(),'-B',str(HERE/scripts[0]),str(args),path(binding)]
            if binding == 'materials':
                cmd.append(path('regions'))
            if binding == 'assembly' and 'controls' in spec:
                cmd.extend(['--controls',path('controls')])
            yield cmd
    elif kind in ('frames','motion'):
        cmd=[python(),'-B',str(HERE/'inspection/observations.py'),kind,path('trace')]
        if kind=='motion':cmd.extend(['--geometry',path('geometry')])
        yield cmd
    elif kind=='bounds' and 'geometry' in spec:
        yield [python(),'-B',str(HERE/'motion/heavy_bounds.py'),path('geometry'),str(args/'bounds'),
               '--capture',path('trace')]
    elif kind=='bounds':
        yield [python(),'-B',str(HERE/'motion/envelope.py'),path('spec'),str(args/'envelope.json')]
    elif kind=='regions':
        cmd=[python(),'-B',str(HERE/'regions/atlas_regions.py'),path('config'),str(args/'regions')]
        if 'trace' in spec:cmd.extend(['--harness',path('trace')])
        yield cmd
    else:
        raise ValueError('Unsupported adapter '+kind)


def order(recipes, opts):
    kinds=ROUTES[opts.action]
    if opts.motion:kinds={'motion','bounds'}
    if opts.materials:kinds={'materials'}
    if opts.effects:kinds={'playback'}
    names=opts.check or [k for k,r in recipes.items() if not kinds or r['type'] in kinds]
    if not names:raise ValueError('No applicable adapter. Inspect the case and its outstanding decisions.')
    result=[]
    def visit(key,stack):
        if key in stack:raise ValueError('Cyclic requirements '+key)
        if key in result:return
        resource(recipes[key])  # Reject unclassified adapters before any submission.
        for dep in recipes[key].get('requires',[]):visit(dep,stack+[key])
        result.append(key)
    for name in sorted(names,key=lambda k:recipes[k]['cost'] if 'cost' in recipes[k] else 1):
        visit(name,[])
    return result


def check_unity_groups(spec, lines):
    """SpectatorProof selects a set, then enters it in driver order."""
    requested = revisions.unity_groups(spec)
    # Metal logs also contain engine startup and shutdown outside the driver protocol.
    # Keep all protocol records and diagnostics, including any after completion.
    markers = ("ENTER ", "CHECK-", "PASS siting driver", "FAIL ", "ERROR ", "Shader error")
    protocol = [s for line in lines if (s := line.strip()).startswith(markers) or "Exception:" in s]
    entered = [s[6:] for s in protocol if s.startswith("ENTER ")]
    if sorted(entered) != sorted(requested):
        raise ValueError(f"Unity groups expected {requested!r}, entered {entered!r}")
    return runpy.run_path(str(revisions.GROUP_CHECKER))["check"](entered, protocol)


def comparison_artifacts(spec, folder):
    """Separate reusable measurements and their witnesses from review delivery."""
    output = folder/'output'
    proof = ['output/'+name for name in (
        'preflight.json', 'config.json', 'projected.json', 'parts.json',
        'score.json', 'camera.json', 'clay.png', 'mask.png', 'original.png')]
    review = ['output/'+name for name in (
        'index.html', 'reverse.png', 'front.png', 'side.png', 'plan.png',
        'reference-mask.png', 'exclusion-mask.png', 'silhouette-diff.png', 'landmark-offsets.png')]
    finish = output/'finish.png'
    if finish.exists() or finish.is_symlink():
        review.append('output/finish.png')
    verdict, applied = ledger.run_files(output, ['preflight.json', 'config.json'])
    preflight = ledger.parse(verdict.read_text())
    config = ledger.parse(applied.read_text())
    if preflight['component_selectors']:
        review.append('output/components/index.html')
    for component in preflight['component_selectors']:
        directory = f'output/components/{component}'
        [measurements] = ledger.run_files(folder, [directory+'/measurements.json'])
        selected = ledger.parse(measurements.read_text())['candidate_source']
        ledger.require(selected in ('clay.png', 'finish.png'), 'Unbound comparison source')
        witness = 'output/'+selected
        if witness not in proof:
            proof.append(witness)
        proof.extend(directory+'/'+name for name in ('measurements.json', 'evaluated.json', 'owners.raw'))
        images = ['reference.png', 'candidate.png', 'clay.png', 'mask.png', 'neighbors.png',
                  'overlay.png', 'offsets.png', 'section.png']
        if 'previous' in spec:
            images.append('previous.png')
        if config['components'][component].get('outline'):
            images.append('difference.png')
        review.extend(directory+'/'+name for name in images)
    return proof, review


def run_evidence(root, spec, folder):
    """Name the witnesses for this adapter's successful technical claim."""
    kind = spec['type']
    review = []
    if kind == 'preflight':
        names = ['output/preflight.json']
    elif kind == 'compare':
        names, review = comparison_artifacts(spec, folder)
    elif kind in (*revisions.UNITY_RECIPES, 'retained'):
        analyzers = sum(binding in spec for binding in revisions.ANALYZERS)
        if kind == 'retained':
            # Capture evidence is independently bound by the retained recipe's signature.
            names = [f'{i}.log' for i in range(analyzers)]
        else:
            names = ['output/'+name for name in revisions.capture_evidence(root, spec)]
            names.extend(f'{i}.log' for i in range(1, analyzers+1))
    elif kind in ('frames', 'motion'):
        # The observations CLI emits its structured verdict to stdout.
        names = ['0.log']
    elif kind == 'bounds':
        if 'geometry' in spec:
            catalogue = levels.read()
            names = [f'output/bounds/{key}.bounds.json' for kit in ('HeavyCU', 'HeavyFS')
                     for key in catalogue.keys(kit)]
        else:
            names = ['output/envelope.json']
    elif kind == 'regions':
        names = ['output/regions']
    else:
        raise ValueError(f'No Atlas evidence contract for {kind}')
    ledger.require(names, f'No required Atlas proof for {kind}')
    proof = [str(file.relative_to(folder)) for file in ledger.run_files(folder, names)]
    return proof, review


def report_bytes(result):
    return (json.dumps(result, indent=2, allow_nan=False)+'\n').encode()


def run(task):
    """A worker owns just its new run directory. Only the submitter updates the case."""
    root, name, spec, revision, timeout, slot, folder = task
    start=time.monotonic()
    out=folder/'output'
    if spec['type']!='compare':out.mkdir()
    result=dict(action='run',check=name,folder=str(folder),revision=revision,commands=[],status='hold',
                timeout_seconds=timeout)
    try:
        geometry = verdict_digest = None
        if spec['type'] == 'retained':
            with (root/spec['capture']/'output/metal.log').open(errors='replace') as log:
                result['driver_frames'] = check_unity_groups(spec, log)
        for i,cmd in enumerate(jobs(root,spec,out,slot)):
            result['commands'].append(cmd)
            # The mesh wrapper takes its own slot. Release it before CPU-only analysis.
            engine = i == 0 and resource(spec) != 'light'
            admission = nullcontext() if engine else isolation.slot('light', 1800, project=folder)
            with (folder/f'{i}.log').open('x') as f, admission:
                env = dict(os.environ, TMPDIR=str(folder))
                if engine:
                    env['ATLAS_SLOT'] = slot
                try:
                    isolation.command(cmd, cwd=folder, stdout=f, stderr=subprocess.STDOUT, check=True,
                                      timeout=timeout, env=env)
                except subprocess.TimeoutExpired as exc:
                    message = (f'{name} timed out after {timeout:g}s. Inspect {i}.log and retry with '
                               '--changed. Increase --timeout SECONDS for a longer operation.')
                    print('\n'+message, file=f)
                    raise ValueError(message) from exc
            if i == 0 and spec['type'] in revisions.UNITY_RECIPES:
                with (out/'metal.log').open(errors='replace') as log:
                    result['driver_frames'] = check_unity_groups(spec, log)
        if spec['type'] in ('compare','preflight'):
            [verdict] = ledger.run_files(out, ['preflight.json'])
            verdict_bytes = verdict.read_bytes()
            screen = ledger.parse(verdict_bytes)
            geometry = screen.get('status')
            ledger.require(geometry in ('Pass', 'Hold', 'Unverified'), 'Invalid Atlas geometry verdict')
            verdict_digest = hashlib.sha256(verdict_bytes).hexdigest()
        proof, review = run_evidence(root, spec, folder)
        evidence = ledger.hashes(folder, proof)
        if verdict_digest is not None:
            ledger.require(evidence.get('output/preflight.json') == verdict_digest,
                           'Atlas geometry verdict changed before sealing')
            result['geometry'] = geometry
            if spec['type']=='preflight' and geometry!='Pass':
                raise ValueError('Correct evaluated geometry before export')
        result['evidence'] = evidence
        if review:
            result['review_outputs'] = review
        result['status']='pass'
    except (OSError,ValueError,KeyError,subprocess.CalledProcessError) as exc:
        result['error']=str(exc)
    result['seconds']=time.monotonic()-start
    (folder/'report.json').write_bytes(report_bytes(result))
    return result


def record(task, result):
    root, name, spec, revision, _, _, folder = task
    if (result['check'] != name or result['revision'] != revision or result['folder'] != str(folder)
            or result['status'] not in ('pass', 'hold') or result['action'] != 'run'):
        raise ValueError(f'Unexpected Atlas result for {root.name}/{name}')
    proof, _ = run_evidence(root, spec, folder) if result['status'] == 'pass' else ([], [])
    evidence = result.get('evidence', {})
    if not isinstance(evidence, dict) or set(proof) != set(evidence):
        raise ValueError(f'Unexpected Atlas evidence for {root.name}/{name}')
    run = folder.relative_to(root)
    expected = {str(run/path): evidence[path] for path in proof}
    expected[str(run/'report.json')] = hashlib.sha256(report_bytes(result)).hexdigest()
    return revisions.record_result(root,name,result['status'],list(expected),
        'Technical '+spec['type']+' operation only. Geometry: '+str(result.get('geometry','separate'))+
        '. Review images and resolve artistic defects independently.',revision=revision,run=run,
        expected_proof=expected,
        timing=dict(kind='time',category=spec.get('category','render'),
                    seconds=result['seconds'],note=name+' '+str(folder)))


def resource(spec):
    kind = spec['type']
    if kind in ('preflight', 'compare'):
        return 'blender'
    if kind in revisions.UNITY_RECIPES:
        return 'player'
    if kind in ('retained', 'frames', 'motion', 'bounds', 'regions'):
        return 'light'
    raise ValueError('Unclassified Atlas operation '+kind)


@dataclass
class Case:
    root: Path
    state: dict
    report: dict
    names: list
    done: dict = field(default_factory=dict)

    @property
    def recipes(self):
        return self.state['manifest'].get('recipes', {})


def prepare(opts, asset, stack):
    root=(opts.cases or DEFAULT/'current').resolve()/asset
    if not (root/'contract.json').is_file():
        raise ValueError(f'Missing private Atlas case {root}. Restore its definition or select --cases DIR.')
    write = not opts.dry_run and opts.action not in ('inspect','review','state')
    contract = stack.enter_context((root/'contract.json').open())
    if write:
        if root.is_symlink() or any((root/k).is_symlink() for k in ('runs','state.json','history.jsonl')):
            raise ValueError('Expected an isolated writable case '+asset)
        # A second command must not submit the same case while its first writer
        # is running. The journal also checks its history and inputs at append.
        try:
            fcntl.flock(contract, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as exc:
            raise ValueError('Atlas case already in use '+asset) from exc
    c=ledger.parse(contract.read())
    if c['asset']!=asset:raise ValueError('Contract identity mismatch')
    state=revisions.sync(root,write=write)
    cfg=root/'commands.json'
    definition=ledger.parse(cfg.read_text()) if cfg.exists() else {}
    source=definition.get('source') or c['inputs']['geometry'][0]
    recipes=state['manifest'].get('recipes',{})
    report=dict(asset=asset,label=state['label'],revision=state['revision'],
                source=str((root/source).resolve(strict=True)),references=c['references'],
                changed_files=state['changed_files'],available=list(recipes),results=[])
    return Case(root, state, report, order(recipes,opts) if opts.action in ROUTES else [])


def reuse(root, name, history=None):
    rows = ledger.history(root) if history is None else history
    row=next(r for r in reversed(rows) if r['event']['kind']=='check' and r['event']['check']==name)
    run = row['event'].get('run')
    folder = str(root/run) if run else next(
        (str((root/k).parent) for k in row['proof'] if k.endswith('/report.json')),None)
    saved=json.loads((Path(folder)/'report.json').read_text()) if folder else {}
    result = dict(action='reuse',check=name,status='pass',folder=folder,geometry=saved.get('geometry'),seconds=0)
    if saved.get('review_outputs'):
        result['review_outputs'] = saved['review_outputs']
    return result


def engine_slots(planned, opts, retain):
    """Reserve shared projects and prepared players by physical identity, even through aliases."""
    def identity(path):
        info = path.stat()
        return info.st_dev, info.st_ino

    engines = {key:case for key,case in planned.items() if resource(case.recipes[key[1]]) != 'light'}
    assets = {root.name for root, _ in engines}
    overrides = {}
    for arg in opts.slot:
        asset, _, lane = arg.partition('=')
        if asset not in assets or not lane or asset in overrides:
            raise ValueError(f'Expected one --slot ID=SLOT per selected engine case, got {arg!r}')
        mesh_slot(lane)
        overrides[asset] = lane
    slots = {}
    for (root, name), case in engines.items():
        if root.name in overrides:
            case.report['slot'] = overrides[root.name]
        if opts.dry_run or (name in case.state['reuse'] and not opts.force):
            continue
        lane = overrides.get(root.name, os.getenv('ATLAS_SLOT', ''))
        _, project = mesh_slot(lane)
        retain(project)
        case.report['slot'] = lane
        claims = {identity(project)}
        spec = case.recipes[name]
        if resource(spec) == 'player':
            player = player_path(root, spec)
            retain(player.parent)
            claims.add(identity(player))
        slots[root, name] = lane, claims
    return slots


def execute(cases, opts, retain):
    """Replenish after each verified completion. Only the parent writes each journal."""
    pending = {(case.root, name):case for case in cases for name in case.names}
    slots = engine_slots(pending, opts, retain)
    resources = [resource(case.recipes[name]) for (_,name), case in pending.items()
                 if opts.force or name not in case.state['reuse']]
    width = 1 if opts.dry_run or len(resources) < 2 else min(len(resources), submissions.width(opts.jobs, *resources))
    active = {}
    positions = count()
    failed = False

    def ready():
        if failed:
            return None  # Drain already submitted calls, including independent successes.
        for key, case in list(pending.items()):
            root, name = key
            spec = case.recipes[name]
            if not opts.dry_run and any(d not in case.done or d not in case.state['reuse']
                                        for d in spec.get('requires', [])):
                continue
            if name in case.state['reuse'] and not opts.force:
                case.done[name] = reuse(root, name)
            elif opts.dry_run:
                case.done[name] = dict(action='planned', check=name)
            else:
                if resource(spec) == 'light':
                    lane, claims = None, set()
                elif key not in slots:
                    raise ValueError(f'Atlas proof changed during submission. Retry {root.name}/{name}.')
                else:
                    lane, claims = slots[key]
                if any(claims & busy for _, _, busy in active.values()):
                    continue
                runs = root/'runs'
                runs.mkdir(exist_ok=True)
                prefix = datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%S.%fZ-')
                folder = Path(tempfile.mkdtemp(dir=runs, prefix=prefix))
                if spec['type'] in ('preflight','compare'):
                    inputs = case.state['manifest']['stage_inputs'][name]
                    spec = dict(spec, stage_inputs=inputs)
                task = (root, name, spec, case.report['revision'], opts.timeout, lane, folder)
                active[next(positions)] = case, task, claims
                del pending[key]
                return task
            del pending[key]
        return None

    with closing(submissions.completed(run, ready, width)) as results:
        for index, result in results:
            if index not in active:
                raise ValueError('Unexpected or duplicate Atlas completion')
            case, task, _ = active.pop(index)
            case.state = record(task, result)
            case.done[result['check']] = result
            failed |= result['status'] != 'pass'
    if active or (pending and not failed):
        raise ValueError('Incomplete Atlas results. Recheck prerequisites and submitted work.')
    return int(failed)


def finish(opts, case):
    root, state, report, recipes = case.root, case.state, case.report, case.recipes
    if case.done and not opts.dry_run:
        # A different case can finish much later. Reject changed inputs or lost
        # proofs before presenting a combined success.
        state = revisions.sync(root, write=False)
        if state['revision'] != report['revision']:
            raise ValueError('Atlas inputs changed before completion '+root.name)
        for name, row in case.done.items():
            if row['status']=='pass' and name not in state['reuse']:
                raise ValueError(f'Atlas evidence no longer valid for {root.name}/{name}')
    if len(case.done) != len(case.names):
        report['unstarted'] = [name for name in case.names if name not in case.done]
    c = state['manifest']['contract']
    report['results'] = [case.done[k] for k in case.names if k in case.done]
    history = ledger.history(root) if opts.action=='review' else None
    if opts.action=='review':
        report['history']=[{'revision':r['revision'],'utc':r['utc'],'event':r['event']} for r in
            history if r['event']['kind'] in ('check','defect','resolution','attempt')]
    for result in report['results']:
        if recipes[result['check']]['type'] == 'retained':
            result['scope'] = 'retained capture only'
        if review := result.get('review_outputs'):
            folder = Path(result['folder'])
            missing = []
            for name in review:
                try:
                    ledger.run_files(folder, [name])
                except (OSError, ValueError):
                    missing.append(name)
            result['missing_review_outputs'] = missing
    if opts.action=='inspect':
        report['contract']=c
        report['dependencies']=state['manifest']['dependencies']
    report.update({k:state[k] for k in ('states','open_defects','run','reuse','status')})
    ready=[k for k in state['run'] if k in recipes and all(d in state['reuse'] for d in recipes[k].get('requires',[]))]
    report['next']=min(ready,key=lambda k:recipes[k].get('cost',1),default=None)
    # A completed comparison may reject the geometry. A later inspection or
    # partial run must not lose that verdict, or revive a stale one.
    geometry = {item['check']: item['geometry'] for item in report['results'] if item.get('geometry')}
    for name in state['reuse']:
        if name in geometry or recipes.get(name, {}).get('type') not in ('compare', 'preflight'):
            continue
        if history is None:
            history = ledger.history(root)
        verdict = reuse(root, name, history)['geometry']
        if verdict:
            geometry[name] = verdict
    report['geometry'] = geometry
    report['geometry_holds'] = [name for name, verdict in geometry.items() if verdict.lower() != 'pass']
    if report['geometry_holds']:report['status']='hold'
    report['decisions']=[k for k in state['run'] if k not in recipes]
    report['dependencies']=state['manifest']['dependencies']
    current=compact.snapshot(root,c,report)
    if opts.action=='state':return current
    if not opts.dry_run and opts.action not in ('inspect','review'):
        compact.save(root,current)
    if not opts.full and opts.action not in ('inspect','review'):
        for row in report['results']:
            row.pop('commands',None)
            if 'error' in row:
                folder=Path(row['folder'])
                row['logs']=[str(p) for p in sorted(folder.glob('*.log'))]
        report['changed_count']=len(report.pop('changed_files'))
        report.pop('dependencies')
        report['next_action']=current['next_action']
    return report


def main(opts):
    if opts.discover and opts.action != 'library':
        raise ValueError('--discover is only available for library')
    if len(opts.ids)>1 and opts.action not in ROUTES:
        raise ValueError('Choose one asset for this action')
    if opts.action=='library':
        from library.components import search
        return dict(matches=search(opts.ids[0] if opts.ids else '',opts.asset,discover=opts.discover)),0
    if not opts.ids or not all(re.fullmatch('[A-Z]{2}-[A-Z][0-9]{2}',k) for k in opts.ids):
        raise ValueError('Invalid asset ID')
    if len(set(opts.ids)) != len(opts.ids):
        raise ValueError('Duplicate asset ID')
    with isolation.producers('atlas') as (retain, owner), ExitStack() as stack:
        cases = [prepare(opts, asset, stack) for asset in opts.ids]
        code = execute(cases, opts, retain) if opts.action in ROUTES else 0
        reports = [finish(opts, case) for case in cases]
        report = reports[0] if len(reports) == 1 else dict(assets=reports)
        owner['result'] = code
        return report, code


if __name__=='__main__':
    start=time.monotonic()
    try:
        result,code=main(arguments())
    except (OSError,KeyError,ValueError,TypeError) as exc:
        result,code=dict(error=str(exc)),2
    result['elapsed_seconds']=time.monotonic()-start
    print(json.dumps(result,allow_nan=False))
    sys.exit(code)
