"""Run Atlas procedures against a private, revisioned production contract."""
import argparse
from functools import cache
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import sys
import time
from datetime import datetime, timezone

sys.dont_write_bytecode = True
from evidence import atlas_evidence as ledger, revisions, state as compact

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
BLENDER = HERE.parent/'KitTransfer/Blender'
sys.path.insert(0,str(BLENDER))
import background
DEFAULT = ROOT/'design/review/atlas-pilots/complete/increments'
ROUTES = {'compare': {'compare'}, 'preflight': {'preflight','bounds'},
          'validate': {'motion','frames','bounds','retained'}, 'preview': set(revisions.UNITY_RECIPES),
          'verify': None}


def arguments():
    parser = argparse.ArgumentParser(prog="atlas", description=__doc__)
    parser.add_argument('action', choices=['inspect','plan','review','library','state','usage',*ROUTES])
    parser.add_argument('id', nargs='?')
    parser.add_argument('--usage-map',type=Path,help='Private worker and stage accounting map')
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
    return parser.parse_args()


def jobs(root, spec, args):
    """Only known adapters can start processes. All engines use the project wrapper."""
    env=os.environ
    path=lambda key:str((root/spec[key]).resolve(strict=True))
    kind=spec['type']
    @cache
    def python():
        return background.tool('atlas','python')
    def wrap(mode,*args):
        wrapper=Path(env.get('ATLAS_WRAPPER', ROOT/'benchmark/run-comparison.sh')).resolve(strict=True)
        lane=env.get('ATLAS_SLOT','')
        if wrapper.name!='run-comparison.sh' or not re.fullmatch('[a-zA-Z0-9_-]+',lane):
            raise ValueError('Configure ATLAS_SLOT and the isolated run-comparison.sh')
        return [str(wrapper),'--mesh',lane,mode,*args]
    if kind in ('compare','preflight'):
        lod=str(spec.get('lod',0))
        if kind=='preflight':
            prefix=wrap('run')
            with background.command(HERE/'preflight.py',path('config'),path('stage'),args,lod) as cmd:
                yield prefix+cmd
        else:
            cmd=[python(),'-B',str(BLENDER/'atlas_compare.py'),path('config'),path('stage'),str(args),
                 '--lod',lod]
            for key in ('camera','previous'):
                if key in spec:cmd.extend(['--'+key,path(key)])
            yield wrap('run',*cmd)
    elif kind in (*revisions.UNITY_RECIPES, 'retained'):
        if kind == 'retained':
            args = Path(path('capture'))/'output'
        else:
            player=Path(path('player'))
            if env.get('ATLAS_PLAYER') and player!=Path(env['ATLAS_PLAYER']).resolve(strict=True):
                raise ValueError('ATLAS_PLAYER differs from the revisioned player')
            if not player.is_relative_to(Path('/private/tmp').resolve()):
                raise ValueError('Only disposable offscreen players are supported')
            bindings={'assembly':'ATLAS_ASSEMBLY','materials':'ATLAS_INSPECTION','effects':'ATLAS_EFFECTS'}
            params=[v+'='+path(k) for k,v in bindings.items() if k in spec]
            yield wrap('run','--resource','player','env',*params,'PROOF_FILTER='+spec['groups'],'PROOF_OUT='+str(args),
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
        if recipes[key]['type'] not in set.union(*(v for v in ROUTES.values() if v),{'regions'}):
            raise ValueError('Unknown adapter for '+key)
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


def run(root, name, spec, state):
    start=time.monotonic()
    folder=root/'runs'/datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%S.%fZ')
    folder.mkdir(parents=True)
    out=folder/'output'
    if spec['type']!='compare':out.mkdir()
    result=dict(action='run',check=name,folder=str(folder),revision=state['revision'],commands=[],status='hold')
    try:
        if spec['type'] == 'retained':
            with (root/spec['capture']/'output/metal.log').open(errors='replace') as log:
                result['driver_frames'] = check_unity_groups(spec, log)
        for i,cmd in enumerate(jobs(root,spec,out)):
            result['commands'].append(cmd)
            with (folder/f'{i}.log').open('w') as f:
                subprocess.run(cmd,cwd=ROOT,stdout=f,stderr=subprocess.STDOUT,check=True)
            if i == 0 and spec['type'] in revisions.UNITY_RECIPES:
                with (out/'metal.log').open(errors='replace') as log:
                    result['driver_frames'] = check_unity_groups(spec, log)
        if spec['type'] in ('compare','preflight'):
            screen=json.loads((out/'preflight.json').read_text())
            result['geometry']=screen['status']
            if spec['type']=='preflight' and screen['status'].lower()!='pass':
                raise ValueError('Correct evaluated geometry before export')
            if spec['type']=='compare':
                for f in ['score.json','camera.json','clay.png','mask.png','original.png','index.html']:
                    if not (out/f).stat().st_size:raise ValueError('Missing comparison '+f)
        result['status']='pass'
    except (OSError,ValueError,KeyError,subprocess.CalledProcessError) as exc:
        result['error']=str(exc)
    result['seconds']=time.monotonic()-start
    (folder/'report.json').write_text(json.dumps(result,indent=2)+'\n')
    files=[str(f.relative_to(root)) for f in sorted(folder.rglob('*')) if f.is_file() and f.stat().st_size]
    revision=state['revision']
    revisions.record_result(root,name,result['status'],files,
        'Technical '+spec['type']+' operation only. Geometry: '+str(result.get('geometry','separate'))+
        '. Review images and resolve artistic defects independently.',revision=revision)
    revisions.record_event(root,dict(kind='time',category=spec.get('category','render'),
        seconds=result['seconds'],note=name+' '+str(folder)),revision=revision)
    return result


def main(opts):
    if opts.discover and opts.action != 'library':
        raise ValueError('--discover is only available for library')
    if opts.action=='usage':
        from evidence.usage import report as consumption
        return consumption(opts.usage_map or (opts.cases or DEFAULT)/'efficiency/usage/baseline.json'),0
    if opts.action=='library':
        from library.components import search
        return dict(matches=search(opts.id or '',opts.asset,discover=opts.discover)),0
    if not opts.id or not re.fullmatch('[A-Z]{2}-[A-Z][0-9]{2}',opts.id):raise ValueError('Invalid asset ID')
    root=(opts.cases or DEFAULT/'current').resolve()/opts.id
    if not (root/'contract.json').is_file():
        raise ValueError(f'Missing private Atlas case {root}. Restore its definition or select --cases DIR.')
    c=ledger.parse((root/'contract.json').read_text())
    if c['asset']!=opts.id:raise ValueError('Contract identity mismatch')
    state=revisions.sync(root,write=not opts.dry_run and opts.action not in ('inspect','review','state'))
    cfg=root/'commands.json'
    definition=ledger.parse(cfg.read_text()) if cfg.exists() else {}
    source=definition.get('source') or c['inputs']['geometry'][0]
    recipes=state['manifest'].get('recipes',{})
    report=dict(asset=opts.id,label=state['label'],revision=state['revision'],
                source=str((root/source).resolve(strict=True)),references=c['references'],
                changed_files=state['changed_files'],available=list(recipes),results=[])
    code=0
    if opts.action in ROUTES:
        for name in order(recipes,opts):
            spec=recipes[name]
            if name in state['reuse'] and not opts.force:
                row=next(r for r in reversed(ledger.history(root)) if r['event'].get('check')==name)
                folder=next((str((root/k).parent) for k in row['proof'] if k.endswith('/report.json')),None)
                saved=json.loads((Path(folder)/'report.json').read_text()) if folder else {}
                report['results'].append(dict(action='reuse',check=name,status='pass',folder=folder,
                                              geometry=saved.get('geometry'),seconds=0))
            elif opts.dry_run:
                report['results'].append(dict(action='planned',check=name))
            else:
                result=run(root,name,spec,state)
                report['results'].append(result)
                state=revisions.sync(root,write=False)
                if result['status']!='pass':
                    code=1
                    break
    if opts.action=='review':
        report['history']=[{'revision':r['revision'],'utc':r['utc'],'event':r['event']} for r in
            ledger.history(root) if r['event']['kind'] in ('check','defect','resolution','attempt')]
    for result in report['results']:
        if recipes[result['check']]['type'] == 'retained':
            result['scope'] = 'retained capture only'
    if opts.action=='inspect':
        report['contract']=c
        report['dependencies']=state['manifest']['dependencies']
    report.update({k:state[k] for k in ('states','open_defects','run','reuse','status')})
    ready=[k for k in state['run'] if k in recipes and all(d in state['reuse'] for d in recipes[k].get('requires',[]))]
    report['next']=min(ready,key=lambda k:recipes[k].get('cost',1),default=None)
    report['geometry_holds']=[item['check'] for item in report['results']
                              if item.get('geometry','') and item['geometry'].lower()!='pass']
    if report['geometry_holds']:report['status']='hold'
    report['decisions']=[k for k in state['run'] if k not in recipes]
    report['dependencies']=state['manifest']['dependencies']
    current=compact.snapshot(root,c,report)
    if opts.action=='state':return current,code
    if not opts.dry_run and opts.action not in ('inspect','review'):
        compact.save(root,current)
    if opts.usage_map:
        from evidence.usage import report as consumption
        report['usage']=consumption(opts.usage_map)
    if not opts.full and opts.action not in ('inspect','review'):
        for row in report['results']:
            row.pop('commands',None)
            if 'error' in row:
                folder=Path(row['folder'])
                row['logs']=[str(p) for p in sorted(folder.glob('*.log'))]
        report['changed_count']=len(report.pop('changed_files'))
        report.pop('dependencies')
        report['next_action']=current['next_action']
    return report,code


if __name__=='__main__':
    start=time.monotonic()
    try:
        result,code=main(arguments())
    except (OSError,KeyError,ValueError,TypeError) as exc:
        result,code=dict(error=str(exc)),2
    result['elapsed_seconds']=time.monotonic()-start
    print(json.dumps(result,allow_nan=False))
    sys.exit(code)
