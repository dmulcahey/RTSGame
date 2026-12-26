"""Capture current game-generated shapes and verify Blender returns in clean Unity projects."""
import argparse
import json
import os
from pathlib import Path
from runpy import run_path
import shutil
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
TOOLS = HERE.parents[2]
ROOT = TOOLS.parents[1]
sys.path[:0] = map(str, (TOOLS, TOOLS/'KitTransfer', ROOT/'benchmark'))
import isolation
import kit_editor
import toolchain
from workspace import files, lease, require, sha, verify
from contract import KEYS, read_group


def edit(source, old, new, count=1):
    require(source.count(old)==count, 'Check changed builder before collecting '+old[:72])
    return source.replace(old,new)


def instrument(project):
    """Insert read-only batch boundaries. Stop if any builder has drifted."""
    assets=project/'Assets'
    def patch(path, *edits):
        src=assets/path
        text=src.read_text()
        for replacement in edits:
            text=edit(text,*replacement)
        src.write_text(text)

    def mark(var, method, label, *, after=False):
        prefix=f'{var}.ProbeMark("{label}");'
        return method, method+' '+prefix if after else prefix+' '+method

    marker=(assets/'Valley/ValleyTerrain.cs').read_text()
    posts=[s.strip() for s in marker.splitlines() if 'Rock.Pipe(marker ' in s]
    require(len(posts)==2,'Reflector changed')
    script=edit((HERE/'GeneratedShapes.cs').read_text(),'// PROBE_MARKER','\n            '.join(posts))
    (assets/'Valley/GeneratedShapes.cs').write_text(script)
    slab=(assets/'Client/RidgeIndustry.cs').read_text()
    start=slab.index('var plate = new ValleyMesh();')
    end=slab.index('slab = plate.Bake(',start)
    draw=slab[start:slab.index(';',end)+1].replace('slab = plate.Bake(','return plate.Bake(')
    spot='internal const float PlateDepth'
    patch('Client/RidgeIndustry.cs',(spot,'internal static Mesh ProbeSlab(){ '+draw+' }\n        '+spot))
    spot='internal int BridgeStart'
    patch('Valley/ValleyMesh.cs',
          (spot,'''internal void ProbeMark(string label, Vector3 origin=default) =>
            GeneratedShapes.Mark(this, positions.Count, indices.Count, label, origin);
        internal static void ProbeSeat(Vector3[] p, Vector3[] n, int start, int count, float scale, float offset, float lower)
        {
            var part = new ValleyMesh();
            part.positions.AddRange(new System.ArraySegment<Vector3>(p,start,count));
            part.normals.AddRange(new System.ArraySegment<Vector3>(n,start,count));
            part.SeatBridgePart(0,scale,offset,lower);
            part.positions.CopyTo(p,start);
            part.normals.CopyTo(n,start);
        }
        '''+spot),
          ('for (int i = start; i < positions.Count; i++)',
           '''GeneratedShapes.FitPart(this,positions,normals,start,scale,offset,lower);
            for (int i = start; i < positions.Count; i++)'''),
          ('mesh.UploadMeshData(!keepReadable);','GeneratedShapes.Track(this,mesh);'))
    patch('Valley/RidgePlanting.cs',('if (tile.Plants == null) return;',
        'if (tile.Plants == null) return; GeneratedShapes.Plant(site,tile);'))
    patch('Valley/RiverBanks.cs',('internal RiverBanks WithFootings(',
        '''internal bool ProbeMatches(RiverBanks other) =>
            System.Linq.Enumerable.SequenceEqual(west,other.west) &&
            System.Linq.Enumerable.SequenceEqual(east,other.east);
        internal RiverBanks WithFootings('''))
    # Preserve the actual initial track poses and piece bindings. Physics
    # simulation after release is play-mode-only and has no geometry input.
    patch('Valley/ValleyFall.cs',('Scene scene = SceneManager.CreateScene(',
        'if (!Application.isPlaying) return; Scene scene = SceneManager.CreateScene('))
    patch('Valley/ValleyCollapse.cs',('pieces[i] = item.transform;',
        'item.transform.localPosition=track.Keys[0].position; pieces[i] = item.transform;'))
    patch('Walkers/WalkerGeometry.cs',('return mesh;', 'GeneratedShapes.Track(this,mesh); return mesh;'))
    prefix='GeneratedShapes.Mark(this,positions.Count,triangles.Count,'
    patch('Walkers/WalkerMesh.cs',*((call,prefix+'"'+label+'"); '+call) for call,label in
        [('BuildDeck();','Deck'),('BuildWinch();','Winch'),('BuildTacticalHull();','Hull'),
         ('MakeDistantSilhouette();','Silhouette'),('BuildLeg(side, 1);','Forward leg'),
         ('BuildLeg(side, -1);','Aft leg')]))
    patch('Walkers/WalkerOptics.cs',('BuildBearing();',prefix+'"Bearing"); BuildBearing(); '+prefix+'"Station");',2))
    patch('Valley/ValleyWorks.cs',
          mark('body','Headwall(body, bank, route, lane == 0);','Headwall'),
          mark('body','if (lane == 0) JackTower','Tower'),
          mark('body','Margin(body, bank, route, rail,','Margin'),
          mark('work','Inlet(work, bank);','Inlet'),
          mark('north','int startIndex = north.BridgeStart;','Stays'),
          mark('span','span.Box(0, -.225f, 0, 3.98f','Core'),
          mark('span','float x = sign * 1.793f;','Joists'),
          mark('span','RoadSkin(span, section, sign, northern, flush);','Road'),
          mark('span','Bulwark(span, section, sign, northern);','Bulwark'),
          ('if (!flush) span.Box(-.64f','span.ProbeMark("Stripe"); if (!flush) span.Box(-.64f'),
          mark('relay','LoadingLock(relay);','Lock'),
          mark('relay','Radiators(relay);','Radiators'),
          mark('relay','Operations(relay, windows);','Gallery'),
          mark('relay','Roof(relay);','Roof'),
          ('(windows ?? relay).Housing','(windows ?? relay).ProbeMark("Windows"); (windows ?? relay).Housing'),
          ('if (windows != null) WatchDesk(relay);',
           'if (windows != null) { relay.ProbeMark("Desk"); WatchDesk(relay); } relay.ProbeMark("Cab");'))
    patch('Valley/RidgeVerge.cs',
          ('// Recessed catch basket', 'm.ProbeMark("Grate",new Vector3(x,0,z)); // Recessed catch basket'),
          mark('grates','Edging(grates,side);','Edging'))
    patch('Valley/RidgeSettlements.cs',
          ('// Glazed vertical tram','foreach(var tile in new[]{body,trim,glass}) tile.ProbeMark("Lift",basePt); // Glazed vertical tram'),
          ('var sill = Child(root,"Public lift sill");',
           'foreach(var tile in new[]{body,trim,glass}) tile.ProbeMark("Fixed"); var sill = Child(root,"Public lift sill");'))


def stage(base, destination):
    """Only the disposable copy receives the probe and batch instrumentation."""
    kit_editor.copy_project(base,destination)
    project=destination/'Crossing'
    # Use the registry from this source revision. Unity already copied Assets.
    source=base/'Crossing'
    readers=run_path(str(source/'Tools/capacity_contract.py'))['SOURCES']
    outside=(Path(key).relative_to('Crossing') for key in readers
             if not key.startswith('Crossing/Assets/'))
    patrol = run_path(str(source/'Tools/projections.py'))['patrol_inputs'](source)
    inputs = (p.relative_to(source) for p in patrol if not (project/p.relative_to(source)).exists())
    for name in ('Tools/projections.py','Tools/scale.py','Tools/capacity_contract.py',
                 'Rules/RidgeScale.json','Tests/Checks.csproj',*outside,*inputs):
        original=source/name
        require(original.is_file() and not original.is_symlink(), 'Missing or linked staging input '+str(name))
        (project/name).parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(original,project/name)
    instrument(project)
    return project


def exchange(folder,edits):
    """Before waiting for the Editor, check current files, declarations and complete coverage."""
    keys=[name+'-'+part for name,parts in KEYS.items() for part in parts]
    expected={name+'.mesh' for name in keys}|{name+'.json' for name in KEYS}
    receipt=folder.parent/'receipt.json'
    raw=json.loads(receipt.read_bytes())
    require(raw['mode']=='export' and set(raw['edits'])==set(edits) and
            set(raw['result']['edited'])==set(edits) and set(edits)<=set(keys),'Check declared edits')
    require(set(raw['outputs'])==expected=={p.name for p in folder.iterdir()},'Incomplete exchange')
    require(all(not p.is_symlink() and sha(p)==raw['outputs'][p.name] for p in folder.iterdir()),
            'Modified exchange')
    return sha(receipt)


HANDOFF='Crossing/Assets/Editor/GeneratedHandoff'


def bring_native(previous,job,identity):
    proof=json.loads((previous/'receipt.json').read_bytes())
    keys={name+'-'+part for name,parts in KEYS.items() for part in parts}
    require(proof['blender']==identity and set(proof['native'])==keys and not proof['reopened'],
            'Different or incomplete native import')
    source=previous/'editor'
    for name,h in proof['handoff'].items():
        require((name==HANDOFF+'.meta' or name.startswith(HANDOFF+'/') and
                 Path(name).parent.as_posix()==HANDOFF and name.endswith(('.asset','.asset.meta'))) and
                (source/name).resolve()==source/name and sha(source/name)==h,'Unexpected handoff file')
        dest=job/name
        require(not dest.exists(),'Occupied native input')
        dest.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(source/name,dest)
        require(sha(dest)==h,'Handoff changed while staging')
    for key in keys:
        require(sha(job/HANDOFF/(key+'.asset'))==proof['native'][key],'Missing native input '+key)


def execute(base, temp, input_dir, edits, wait, assemblies, reopen):
    isolation.preflight('editor')
    identity=exchange(input_dir,edits) if input_dir else None
    versions=toolchain.resolve('editor',base/'Crossing')
    job=temp/'editor'
    project=stage(base,job)
    if reopen:
        bring_native(reopen,job,identity)
    with (temp/'compile.log').open('xb') as out:
        subprocess.run([sys.executable,'-B',TOOLS/'compile.py','--project',project,'--target','editor',
                        '--assemblies',assemblies,'--output',temp/'compile'],
                       stdout=out,stderr=subprocess.STDOUT,check=True)
    initial=files(job)
    result=temp/'meshes'
    result.mkdir()
    log=temp/'editor.log'
    engine=versions['paths']['editor']
    args=['/usr/bin/sandbox-exec','-p',kit_editor.OFFLINE,engine,'-nographics','-batchmode','-noaudio',
          '-quit','-projectPath',project,'-logFile',log,'-executeMethod','Crossing.GeneratedShapes.Extract']
    with tempfile.TemporaryDirectory(dir='/private/tmp',prefix='shape-') as short:
        with (temp/'unity.stdout').open('xb') as out, kit_editor.phase('editor',job,wait):
            require(initial==files(job),'Staged game changed during admission')
            require(not input_dir or exchange(input_dir,edits)==identity,'Changed Blender inputs')
            require(engine==toolchain.resolve('editor',base/'Crossing')['paths']['editor'],'Editor changed')
            if os.getenv('MERIDIAN_JOB_WORKERS'):
                args.extend(['-job-worker-count',os.environ['MERIDIAN_JOB_WORKERS']])
            env=dict(os.environ,**toolchain.CLI_ENV)
            env.update(TMPDIR=short+'/',TMP=short,TEMP=short,DOTNET_CLI_HOME=short,
                       CROSSING_SHAPES_OUT=str(result),CROSSING_SHAPES_IN=str(input_dir or ''),
                       CROSSING_SHAPES_REOPEN='1' if reopen else '0',
                       CROSSING_SHAPES_EDIT=','.join(edits))
            isolation.command(args,cwd=project,env=env,stdout=out,stderr=subprocess.STDOUT,
                              timeout=480,check=True)
    metadata={'Crossing/Assets/Valley/GeneratedShapes.cs.meta'}
    outputs={}
    bindings=0
    if input_dir:
        require(exchange(input_dir,edits)==identity,'Changed Blender inputs')
        directory=HANDOFF
        metadata.add(directory+'.meta')
        for name in KEYS:
            doc=read_group(result,name)
            bindings+=sum(bool(n['binding']) for n in doc['nodes'])
            require(json.loads((input_dir/(name+'.json')).read_bytes())==doc,name+' stale Unity bindings')
            for shape in doc['shapes']:
                key=shape['key']
                path=directory+'/'+key+'.asset'
                require((job/(path+'.meta')).is_file(),key+' missing import')
                metadata.update((path,path+'.meta'))
                outputs[key]=sha(job/path)
    kit_editor.guard(initial,files(job),set(),metadata)
    current=log.read_text(errors='replace')
    require(current.splitlines().count('GENERATED PASS edited='+str(len(edits)))==1,'Missing Editor success')
    if input_dir:
        token='GENERATED REOPEN ' if reopen else 'GENERATED NATIVE '
        if reopen:
            require(current.splitlines().count(f'GENERATED BINDINGS {bindings} SHORE 5')==1,
                    'Missing renderer or shoreline checks')
        require(current.splitlines().count(token+str(len(outputs)))==1 and
                sorted(p.name for p in input_dir.glob('*.mesh'))==sorted(p.name for p in result.glob('*.mesh')),
                'Unexpected returned shape')
    return dict(versions=versions['versions'],source=initial,edited=edits,blender=identity,native=outputs,
        reopened=bool(reopen),bindings=bindings if reopen else None,
        handoff={p:sha(job/p) for p in metadata if p.startswith(HANDOFF)},outputs={
        p.name:sha(p) for p in result.iterdir()})


def main():
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument('sealed',type=Path)
    cli.add_argument('--owner',required=True)
    cli.add_argument('--assemblies',type=Path,default=ROOT/'Crossing/Library/ScriptAssemblies')
    cli.add_argument('--out',type=Path,required=True,help='fresh folder under /private/tmp')
    cli.add_argument('--read',type=Path,help='returned Blender exchange folder for independent import')
    cli.add_argument('--reopen',type=Path,help='previous native handoff to reopen in a separate clean project')
    cli.add_argument('--edit',action='append',default=[],help='one exact expected changed key per flag')
    cli.add_argument('--wait',default=1200,type=int)
    args=cli.parse_args()
    require(not args.edit or args.read and len(set(args.edit))==len(args.edit),'Unexpected edit list')
    scratch=args.out.resolve()
    require(scratch.is_relative_to('/private/tmp') and scratch.parent.is_dir(),'Use private scratch')
    read=args.read.resolve(strict=True) if args.read else None
    require(not args.reopen or read,'Pass --read with the original Blender export to verify native assets')
    reopen=args.reopen.resolve(strict=True) if args.reopen else None
    if read:
        require(read.is_dir() and any(read.glob('*.mesh')),'Expected Blender export')
    base=args.sealed.resolve(strict=True)
    with lease(base,args.owner) as seal:
        verify(base,seal)
        scratch.mkdir(mode=0o700)
        details=execute(base,scratch,read,args.edit,args.wait,args.assemblies,reopen)
        verify(base,seal)
        details.update(revision=seal['revision'],probe=sha(HERE/'GeneratedShapes.cs'),adapter=sha(HERE/'stage.py'))
        (scratch/'receipt.json').write_text(json.dumps(details,sort_keys=True,indent=1))
    print(scratch/'receipt.json')


if __name__=='__main__':
    main()
