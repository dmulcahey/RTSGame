"""Capture current game-generated shapes and verify Blender returns in clean Unity projects."""
import argparse
from compression import zstd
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
sys.path[:0] = map(str, (HERE.parent, TOOLS, TOOLS/'KitTransfer', ROOT/'benchmark'))
import background
import contract
import isolation
import kit_editor
import portable
import toolchain
import workspace
from workspace import PLUGIN, SEAL, input_path, is_digest, lease, require, sha, source_entries, source_rights, unique, verify
from contract import BINDINGS, BOOKS, KEYS, chunks, digest, encoded, read_group

BUILDER='Crossing/Tools/KitTransfer/Blender/Generated/GeneratedShapes.cs'
EXPORT_SCRIPTS={p.name:p.relative_to(ROOT).as_posix() for p in
                (HERE/'geometry.py',HERE/'contract.py',HERE/'blend.py',HERE.parent/'portable.py')}
PROBE='Crossing/Assets/Valley/GeneratedShapes.cs'
HANDOFF='Crossing/Assets/Editor/GeneratedHandoff'
SHAPES={name+'-'+part for name,parts in KEYS.items() for part in parts}
EXCHANGE={key+'.mesh' for key in SHAPES}|{name+'.json' for name in KEYS}
NATIVE={key:HANDOFF+'/'+key+'.asset' for key in SHAPES}
HANDOFF_FILES={HANDOFF+'.meta'}|{p+s for p in NATIVE.values() for s in ('','.meta')}


def edit(source, old, new, count=1):
    require(source.count(old)==count, 'Check changed builder before collecting '+old[:72])
    return source.replace(old,new)


def instrument(source,project):
    """Insert read-only batch boundaries. Stop if any builder has drifted."""
    assets=source/'Assets'
    expected={}
    def write(name,text):
        data=text.encode()
        (project.parent/name).write_bytes(data)
        expected[name]=digest(data)

    def patch(path, *edits):
        text=(assets/path).read_text()
        for replacement in edits:
            text=edit(text,*replacement)
        write('Crossing/Assets/'+path,text)

    def mark(var, method, label, *, after=False):
        prefix=f'{var}.ProbeMark("{label}");'
        return method, method+' '+prefix if after else prefix+' '+method

    marker=(assets/'Valley/ValleyTerrain.cs').read_text()
    posts=[s.strip() for s in marker.splitlines() if 'Rock.Pipe(marker ' in s]
    require(len(posts)==2,'Reflector changed')
    script=edit((source.parent/BUILDER).read_text(),'// PROBE_MARKER','\n            '.join(posts))
    write(PROBE,script)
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
    patch('Valley/RiverBanks.cs',('internal void Island(',
        '''internal bool ProbeMatches(RiverBanks other) =>
            System.Linq.Enumerable.SequenceEqual(west,other.west) &&
            System.Linq.Enumerable.SequenceEqual(east,other.east);
        internal void Island('''))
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
          mark('work','Headwall(work,bank,route,lane==0);','Headwall'),
          mark('work','if(lane==0) JackTower','Tower'),
          mark('work','Margin(work,bank,route,rail,','Margin'),
          mark('work','Inlet(work,bank);','Inlet'),
          mark('north','float sag = height - 1.94f;','Stays'),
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
    return expected


def stage(base, destination):
    """Only the disposable copy receives the probe and batch instrumentation."""
    require(not any(os.path.lexists(base/p) for p in (PROBE,PROBE+'.meta',HANDOFF,HANDOFF+'.meta')),
            'Occupied generated shape input')
    kit_editor.copy_project(base,destination)
    extras=set()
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
        extras.add('Crossing/'+str(name))
    return project,extras,instrument(source,project)


def private_folder(folder):
    background.private_path(folder)
    info=folder.stat()
    require(folder.is_dir() and info.st_uid==os.getuid() and not info.st_mode & 0o077,
            'Expected owned private shape folder')


def master_groups(path,stamp):
    """Read the saved binding text, including original links that survive edits."""
    scene=path.read_bytes()
    require(digest(scene)==stamp,'Missing or stale Blender inputs')
    if scene.startswith(b'\x28\xb5\x2f\xfd'):
        scene=zstd.decompress(scene)
    portable._directories(scene)  # Validate the complete pinned block schema first.
    offset=len(portable.HEADER)
    text=False
    groups=[]
    while offset<len(scene):
        code,kind,size,count=portable.BLOCK.unpack_from(scene,offset)
        start=offset+portable.BLOCK.size
        offset=start+size
        if code!=b'DATA':
            text=code==b'TX\0\0' and b'TX'+BINDINGS.encode()+b'\0' in scene[start:offset]
        elif text and kind==0:
            require(count==1 and scene[offset-1]==0,'Invalid Blender binding text')
            groups.append(json.loads(scene[start:offset-1],object_pairs_hook=unique))
    require(len(groups)==1,'Missing or ambiguous Blender bindings')
    return groups[0]


def check_books(folder,result,outputs,edits,masters):
    """Count each original mesh once across all groups of its selected book."""
    books=result.get('books')
    require(isinstance(books,dict) and books.keys()==BOOKS.keys() and
            sorted(g for groups in BOOKS.values() for g in groups)==sorted(KEYS),'Incomplete Blender books')
    changed=set()
    for book,groups in BOOKS.items():
        objects=0
        meshes={}
        require([doc['id'] for doc in masters[book]]==list(groups),'Wrong master groups '+book)
        for doc in masters[book]:
            group=doc['id']
            name=group+'.json'
            data=input_path(folder,name).read_bytes()
            require(digest(data)==outputs[name],'Changed Blender group '+group)
            require([m['key'] for m in doc['shapes']]==[group+'-'+s for s in KEYS[group]],
                    'Wrong master inventory '+group)
            parts={'':0}
            for shape in doc['shapes']:
                key=shape['key']
                require(is_digest(shape.get('source')),'Missing source mesh '+key)
                if outputs[key+'.mesh']!=shape['source']:
                    changed.add(key)
                blocks=shape.pop('blocks')
                parts[key]=len(blocks)
                for part,block in zip(chunks(shape),blocks,strict=True):
                    link=block['link']
                    size=part['end']-part['start'],(part['last']-part['first'])//3
                    require(is_digest(link) and meshes.setdefault(link,size)==size,'Invalid shared mesh '+key)
            require(json.loads(data,object_pairs_hook=unique)==doc,'Wrong Blender group inventory '+group)
            objects+=sum(1+parts[n['binding']] for n in doc['nodes'])
        expected=dict(objects=objects,geometry=len(meshes),points=sum(n for n,_ in meshes.values()),
                      triangles=sum(n for _,n in meshes.values()))
        row=books[book]
        require(row==expected and all(type(v) is int and v>0 for v in row.values()),
                'Invalid Blender book result '+book)
    require(changed==set(edits),'Blender mesh changes differ from declared edits')


def exchange(folder,edits,base,seal):
    """Before waiting for the Editor, check current files, declarations and complete coverage."""
    private_folder(folder.parent)
    receipt=input_path(folder.parent,'receipt.json').read_bytes()
    raw=json.loads(receipt,object_pairs_hook=unique)
    require(source_rights.registered_source(base)==seal,'Changed shape source registration')
    require(raw.get('sourceSeal')==sha(input_path(base,SEAL)),'Wrong Blender source workspace')
    # Resolve only contract-owned paths in the leased base, including reviewed master overlays.
    masters={book:str(Path(BUILDER).with_name(book+'.blend')) for book in BOOKS}
    for field,paths in (('inputs',masters),('scripts',EXPORT_SCRIPTS)):
        expected={key:seal['files'].get(path) for key,path in paths.items()}
        require(raw.get(field)==expected and all(is_digest(h) for h in expected.values()),
                'Missing or stale Blender '+field)
    require(raw['scripts']=={k:sha(input_path(base,p)) for k,p in EXPORT_SCRIPTS.items()},
            'Missing or stale Blender scripts')
    require(base==ROOT or raw['scripts']=={k:sha(input_path(ROOT,p)) for k,p in EXPORT_SCRIPTS.items()},
            'Mismatched Blender export scripts')
    result=raw.get('result')
    require(isinstance(result,dict) and result.get('blender')==toolchain.resolve('blender')['versions']['blender'] and
            result==json.loads(input_path(folder.parent,'result.json').read_bytes(),object_pairs_hook=unique),
            'Wrong Blender result')
    require(raw['mode']=='export' and sorted(raw['edits'])==sorted(result['edited'])==sorted(edits)
            and set(edits)<=SHAPES and len(set(edits))==len(edits),'Check declared edits')
    require(set(raw['outputs'])==EXCHANGE=={p.name for p in folder.iterdir()},'Incomplete exchange')
    entries=((name,input_path(folder,name)) for name in EXCHANGE)
    require(source_rights.inspect_kit(entries,seal)==raw['outputs'],'Modified exchange')
    bindings={book:master_groups(input_path(base,path),raw['inputs'][book]) for book,path in masters.items()}
    check_books(folder,result,raw['outputs'],edits,bindings)
    return digest(receipt)


def capture(folder,exchange_dir):
    """Validate every generated stream, including fresh recovery without a Blender return."""
    names={p.name for p in folder.iterdir()}
    require(EXCHANGE<=names and names<=EXCHANGE|{key+'.seated' for key in SHAPES},'Incomplete or extra capture')
    for name in names:
        input_path(folder,name)
    outputs={}
    bindings=0
    for name in KEYS:
        doc=read_group(folder,name)
        manifest=name+'.json'
        outputs[manifest]=sha(folder/manifest)
        if exchange_dir:
            raw=json.loads(input_path(exchange_dir,manifest).read_bytes(),object_pairs_hook=unique)
            require(raw==doc,name+' stale Unity bindings')
        bindings+=sum(bool(n['binding']) for n in doc['nodes'])
        for shape in doc['shapes']:
            key=shape['key']
            outputs[key+'.mesh']=shape['source']
            if shape['fits']:
                require((folder/(key+'.seated')).stat().st_size==(folder/(key+'.mesh')).stat().st_size,
                        key+' seated stream size')
                outputs[key+'.seated']=shape['seated']
    require(outputs.keys()==names,'Unexpected seated output')
    return outputs,bindings


def adapter_identity(seal):
    readers = {}
    # Bind the adapters loaded in the controller. Run the separate compiler
    # from the verified source so its imports resolve in the same lease.
    for module_path in (__file__, kit_editor.__file__, source_rights.__file__, background.__file__,
                        portable.__file__, contract.__file__, toolchain.__file__, *isolation.SOURCES):
        path = Path(module_path)
        require(path.is_relative_to(ROOT), 'Generated shape reader is outside the controller')
        key = path.relative_to(ROOT).as_posix()
        actual = sha(input_path(ROOT,key))
        require(seal['files'].get(key) == actual, 'Unbound generated shape reader: ' + key)
        readers[key] = actual
    return digest(encoded(readers).encode())


def import_pairs(initial, observed):
    return {key:[initial[key],observed[key]] for key in workspace.EDITOR_IMPORT_WRITES & initial.keys()
            if initial[key] != observed[key]}


def bring_native(previous,job,identity,initial,source_seal,*,base,seal,adapter,probe,versions):
    private_folder(previous)
    proof=json.loads(input_path(previous,'receipt.json').read_bytes(),object_pairs_hook=unique)
    files=proof['handoff']
    require(proof['blender']==identity and proof['source']==initial and proof['reopened'] is False
            and proof.get('sourceSeal')==source_seal and proof.get('adapter')==adapter
            and proof.get('probe')==probe and proof.get('versions')==versions
            and files.keys()==HANDOFF_FILES and proof['native']=={k:files[p] for k,p in NATIVE.items()},
            'Different or incomplete native import')
    source=previous/'editor'
    imported = import_pairs(initial, {key:sha(input_path(source,key))
                            for key in workspace.EDITOR_IMPORT_WRITES & initial.keys()})
    require(proof.get('imports') == imported, 'Changed prior generated Editor imports')
    if imported:
        kit_editor.require_reviewed_imports(base,seal,imported)
    require({p.name for p in (source/HANDOFF).iterdir()}=={Path(p).name for p in files if p!=HANDOFF+'.meta'},
            'Unexpected handoff inventory')
    for name,h in files.items():
        original=input_path(source,name)
        dest=input_path(job,name)
        require(not dest.exists() and sha(original)==h,'Occupied or changed native input')
        dest.parent.mkdir(parents=True,exist_ok=True)
        shutil.copyfile(original,dest)
    return files


def inspect_job(base,seal,job,initial,*,imported=False,create_native=False):
    """Only private Editor imports may differ from the staged preimage."""
    private_folder(job.parent)
    require(job.name=='editor' and job.resolve(strict=True)==job and
            not any(os.path.lexists(job/p) for p in (SEAL,'.git',PLUGIN,'Crossing/Temp/UnityLockfile')),
            'Expected closed private generated Editor copy')
    require(source_rights.registered_source(base)==seal,'Changed shape source registration')
    with source_entries(job) as (entries,modes):
        observed=source_rights.inspect_kit(entries,seal)
        require(sorted(modes)==sorted(set(seal['executables']) & initial.keys()),'Changed executable modes')
    additions={PROBE+'.meta'} if imported else set()
    if imported and create_native:
        additions.update(HANDOFF_FILES)

    def review_imports(pairs):
        require(imported,'Changed inputs before generated import')
        kit_editor.require_reviewed_imports(base,seal,pairs)

    changes=kit_editor.guard(initial,observed,set(),additions,review_imports=review_imports)
    require(imported or not changes,'Changed inputs before generated import')
    require(additions<=changes.keys(),'Missing generated Editor output')
    return observed


def execute(base, seal, temp, input_dir, edits, wait, assemblies, reopen, adapter):
    isolation.preflight('editor')
    identity=exchange(input_dir,edits,base,seal) if input_dir else None
    versions=toolchain.resolve('editor',base/'Crossing')
    job=temp/'editor'
    source_seal=sha(input_path(base,SEAL))
    project,extras,instrumented=stage(base,job)
    # Never trust a compiler or an Editor to describe its own input set.
    initial={k:h for k,h in seal['files'].items() if k!=PLUGIN+'.meta' and
             k.startswith(('Crossing/Assets/','Crossing/Packages/','Crossing/ProjectSettings/'))}
    initial.update({k:seal['files'][k] for k in extras})
    initial.update(instrumented)
    if reopen:
        initial.update(bring_native(reopen,job,identity,initial,source_seal,base=base,seal=seal,adapter=adapter,
                                    probe=seal['files'][BUILDER],versions=versions['versions']))
    inspect_job(base,seal,job,initial)
    with (temp/'compile.log').open('xb') as out:
        subprocess.run([sys.executable,'-B',input_path(base,'Crossing/Tools/compile.py'),'--project',project,'--target','editor',
                        '--assemblies',assemblies,'--output',temp/'compile'],
                       stdout=out,stderr=subprocess.STDOUT,check=True)
    result=temp/'meshes'
    result.mkdir()
    log=temp/'editor.log'
    engine=versions['paths']['editor']
    args=['/usr/bin/sandbox-exec','-p',toolchain.EDITOR_OFFLINE,engine,'-nographics','-batchmode','-noaudio',
          '-quit','-projectPath',project,'-logFile',log,'-executeMethod','Crossing.GeneratedShapes.Extract']
    with tempfile.TemporaryDirectory(dir='/private/tmp',prefix='shape-') as short:
        with (temp/'unity.stdout').open('xb') as out, kit_editor.phase('editor',job,wait):
            inspect_job(base,seal,job,initial)
            require(not input_dir or exchange(input_dir,edits,base,seal)==identity,'Changed Blender inputs')
            require(versions==toolchain.resolve('editor',base/'Crossing'),'Editor changed')
            if os.getenv('MERIDIAN_JOB_WORKERS'):
                args.extend(['-job-worker-count',os.environ['MERIDIAN_JOB_WORKERS']])
            env=dict(os.environ,**toolchain.CLI_ENV)
            env.update(TMPDIR=short+'/',TMP=short,TEMP=short,DOTNET_CLI_HOME=short,
                       CROSSING_SHAPES_OUT=str(result),CROSSING_SHAPES_IN=str(input_dir or ''),
                       CROSSING_SHAPES_REOPEN='1' if reopen else '0',
                       CROSSING_SHAPES_EDIT=','.join(edits))
            isolation.command(args,cwd=project,env=env,stdout=out,stderr=subprocess.STDOUT,
                              timeout=480,check=True)
    if input_dir:
        require(exchange(input_dir,edits,base,seal)==identity,'Changed Blender inputs')
    observed=inspect_job(base,seal,job,initial,imported=True,create_native=bool(input_dir and not reopen))
    captures,bindings=capture(result,input_dir)
    outputs={k:observed[p] for k,p in NATIVE.items()} if input_dir else {}
    current=log.read_text(errors='replace')
    require(current.splitlines().count('GENERATED PASS edited='+str(len(edits)))==1,'Missing Editor success')
    if input_dir:
        token='GENERATED REOPEN ' if reopen else 'GENERATED NATIVE '
        if reopen:
            require(current.splitlines().count(f'GENERATED BINDINGS {bindings} SHORE 1')==1,
                    'Missing renderer or shoreline checks')
        require(current.splitlines().count(token+str(len(outputs)))==1,'Unexpected returned shape')
    return dict(versions=versions['versions'],adapter=adapter,source=initial,sourceSeal=source_seal,
        imports=import_pairs(initial,observed),
        edited=edits,blender=identity,native=outputs,
        reopened=bool(reopen),bindings=bindings if reopen else None,
        handoff={p:observed[p] for p in HANDOFF_FILES} if input_dir else {},outputs=captures)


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
    scratch=args.out
    background.private_path(scratch)
    require(scratch.is_relative_to('/private/tmp'),'Use private scratch')
    read=args.read
    require(not args.reopen or read,'Pass --read with the original Blender export to verify native assets')
    reopen=args.reopen
    if read:
        background.private_path(read)
        require(read.is_dir() and any(read.glob('*.mesh')),'Expected Blender export')
    base=args.sealed.resolve(strict=True)
    with lease(base,args.owner) as seal:
        require(source_rights.registered_source(base)==seal,'Unregistered shape source')
        adapter=adapter_identity(seal)
        verify(base,seal)
        scratch.mkdir(mode=0o700)
        details=execute(base,seal,scratch,read,args.edit,args.wait,args.assemblies,reopen,adapter)
        verify(base,seal)
        require(details['adapter']==adapter_identity(seal),'Changed generated shape adapter')
        details.update(revision=seal['revision'],probe=seal['files'][BUILDER])
        require(source_rights.registered_source(base)==seal and sha(input_path(base,SEAL))==details['sourceSeal'],
                'Changed shape source registration')
        with (scratch/'receipt.json').open('x') as stream:
            json.dump(details,stream,sort_keys=True,indent=1)
    print(scratch/'receipt.json')


if __name__=='__main__':
    main()
