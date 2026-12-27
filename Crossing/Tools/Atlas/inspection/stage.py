"""Prepare sealed Watch inputs or install one-off diagnostics in a disposable project."""
import sys
from pathlib import Path
import hashlib
import json
import shutil
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mesh_policy import KITS

# The same partials are type-checked alongside the client before a player build.
# Preserve their Unity identities when creating a fresh sealed diagnostic project.
WATCH_SOURCES = {
    'Client/AtlasInspection.cs':'0c6db096a293b46b9be02655328403d7',
    'Client/AtlasDrawWitness.cs':'759da430fb0864b67920b8394eeaf1cc',
    'Client/WatchSequence.cs':'bdd0d2d9d69044e3eb4fd2f7c9c39b26',
    'Client/WatchScale.cs':'e433769da7c3040f3be1e3da70ff2d8b',
    'Client/WatchMetal.cs':'7897be114509f452f8aa706be782808a',
    'Core/WatchSequenceCore.cs':'355c82a67d20c44fbb6db450ee8ac3d7',
}

common = """
float _AtlasChannel, _AtlasEnvironment;
float3 AtlasEnv(float3 source)
{
    if (_AtlasEnvironment < -.5) return 0;
    if (_AtlasEnvironment > .5) return float3(.18,.18,.18);
    return source;
}
half4 AtlasDebug(float3 pigment, float3 meshNormal, float3 surfaceNormal, float metallic,
                 float micro, float visibility, float3 keyLight, float3 ambientLight,
                 float3 probe, float alpha, float3 glow)
{
    float3 c = 1;
    int mode = (int)_AtlasChannel;
    if(mode==1)c=pigment;
    if(mode==2)c=normalize(meshNormal)*.5+.5;
    if(mode==3)c=normalize(surfaceNormal)*.5+.5;
    if(mode==4)c=metallic;
    if(mode==5)c=micro;
    if(mode==6)c=visibility;
    if(mode==7)c=keyLight;
    if(mode==8)c=ambientLight;
    if(mode==9)c=probe;
    if(mode==10)c=1-alpha;
    if(mode==11)c=glow;
    if(mode==12)c=.07+.38*saturate(dot(normalize(meshNormal),normalize(float3(.4,.9,.3))));
    return half4(c,1);
}
"""

def patch(s,old,new):
    assert s.count(old)==1,(old,s.count(old))
    return s.replace(old,new)

def before(s,key,extra):
    return patch(s,key,extra+'\n'+key)

def shell(s):
    s=before(s,'half4 Fragment(Varying i)',common)
    s=before(s,'float3 lit = EnvironmentBRDF(finish, ambient, env, fresnel);','env=AtlasEnv(env);')
    s=before(s,'float red = saturate((i.color.r - i.color.g - .91) * 16);','float3 atlasIrradiance=lit;')
    return before(s,'return half4(AerialPerspective(lit, i.world, v, _FlushDeck), 1);',"""
    if (_AtlasChannel>.5)
    {
        float3 diffuseSky=EnvironmentBRDF(finish,ambient,0,fresnel);
        float3 specularSky=EnvironmentBRDF(finish,0,env,fresnel);
        float3 glow=(_CourtFinish>.5 && emission>.99) ? lit : i.color.rgb*signal*emission;
        return AtlasDebug(albedo,i.normal,n,metal,roughness,1,atlasIrradiance-diffuseSky-specularSky,
            diffuseSky,specularSky,1,glow);
    }""")

def glass(s):
    s=before(s,'half4 Fragment(Varying i, FRONT_FACE_TYPE',common)
    s=before(s,'float3 lit = (env*reflected', 'env=AtlasEnv(env);')
    # The second, internal return samples the district. Preserve the guide's
    # production sum, but attribute the returned part to the probe. Use the
    # very same attenuation for both parts, including the gasket below.
    s=before(s,'float3 guide = 0;', 'float3 atlasReturn = 0, atlasInternal = 0;')
    s=patch(s,'guide += bounce *','atlasReturn = bounce *')
    coat = '_LightGuide * guide * density * (1-.65*reflected)'
    s=patch(s,'lit += '+coat+';',
            'atlasInternal = '+coat.replace('guide','atlasReturn')+';\n'
            '                    lit += '+coat.replace('guide','(guide + atlasReturn)')+';')
    return before(s,'return half4(pane * opacity, opacity);',"""
    if (_AtlasChannel>.5)
    {
        float k=(1-.76*gasket);
        float scale=k*lerp(.38,1,key);
        float3 reflectionTerm=env*reflected*scale + atlasInternal*k;
        float3 indirectTerm=fill*tint*coating*scale;
        return AtlasDebug(tint,side*i.normal,n,0,rough,1,glint*k,indirectTerm,reflectionTerm,
            opacity,lit-reflectionTerm-indirectTerm-glint*k);
    }""")

def walker(s):
    s=before(s,'half4 WalkerFragment(WalkerVarying i)',common)
    fill = 'ambient * RidgeSkyFill(i.world,n)'
    s=patch(s,'float3 tactical = f.paint * ('+fill+' +',
            'float3 atlasSky = '+fill+';\n        float3 tactical = f.paint * (atlasSky +')
    s=before(s,'return half4(WalkerHaze(tactical,',"""
    if (_AtlasChannel>.5)
    {
        float3 atlasAmbient = f.paint * atlasSky;
        return AtlasDebug(f.paint,n,n,0,1,1,tactical-atlasAmbient,atlasAmbient,0,1,0);
    }""")
    s=before(s,'float3 color = EnvironmentBRDF(brdf, ambient, reflection, fresnel)', 'reflection=AtlasEnv(reflection);')
    return before(s,'color += f.paint * f.emission;',"""
    if (_AtlasChannel>.5)
    {
        float3 diffuseSky=EnvironmentBRDF(brdf,ambient,0,fresnel)*f.visibility;
        float3 specularSky=EnvironmentBRDF(brdf,0,reflection,fresnel)*f.visibility;
        return AtlasDebug(f.paint,n,f.normal,f.metal,f.roughness,f.visibility,color-diffuseSky-specularSky,
            diffuseSky,specularSky,1,f.paint*f.emission);
    }""")

def driver(s):
    for key,call in [
        ('if(photo.Item1=="plate"){','ward+"-"+photo.Item1,lens'),
        ('var originalMap=Resources.Load<Texture2D>("Valley/metal_plate_02_Diffuse");','tag+"-ordinary",field.Lens'),
    ]:
        s=before(s,key,'foreach(var inspectionFrame in AtlasInspection.Run('+call+',()=>desk.AuditRun(),Render,Paint,Save))yield return inspectionFrame;')
    return s

WATCH_SHADERS = {
    'Valley/Resources/Valley/ValleySurface.shader':shell,
    'Valley/Resources/Valley/RidgeGlass.shader':glass,
    'Walkers/Resources/WalkerSurface.hlsl':walker
}

LOD_DRIVER = 'Client/WatchLod.cs'
LOD_GUID = '8bcc41392f874ed591630ce317e3a74a'
LOD_ROLES = 'Client/RidgeRoles.cs'
LOD_COMPANY = 'Client/RidgeCompany.cs'
LOD_COLLECTORS = 'Client/RidgeCollectors.cs'
LOD_HOOKS = (LOD_DRIVER, LOD_ROLES, LOD_COMPANY, LOD_COLLECTORS)


def watch_scripts(lod):
    return WATCH_SOURCES | {LOD_DRIVER:LOD_GUID} if lod else WATCH_SOURCES


def watch_paths(lod=False):
    return {'Assets/'+p for p in (*WATCH_SOURCES, *WATCH_SHADERS, *(LOD_HOOKS if lod else ()))}


def watch_lod(files, assets, templates):
    """Observe the diagnostic player's own draws without touching the production tree."""
    def hook(path, anchor, extra):
        src = files.get(path) or path.read_text()
        files[path] = patch(src, anchor, anchor+'\n#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR\n'+extra+'\n#endif')

    client = assets/'Client'
    overlay = assets/LOD_DRIVER
    if overlay.exists() or overlay.is_symlink():
        raise FileExistsError(overlay)
    files[overlay] = patch(templates[overlay.name],
        '        private static int actor;',
        '''        private static int actor;
        internal static bool Observes(int id) => main != null && actor == id;''')
    sequence = client/'WatchSequence.cs'
    files[sequence] = patch(files[sequence], 'private sealed class StopRow',
                            'private sealed partial class StopRow')
    files[sequence] = patch(files[sequence], 'private sealed class StopPart',
                            'private sealed partial class StopPart')
    files[sequence] = before(files[sequence], '                    if (tiers.TryGetValue(r, out var active))',
                             '                    if (mesh) part.RecordVariant(mesh);')
    files[sequence] = before(files[sequence], '                var assembly = root == null',
        '''                root ??= actor == null ? null : StopReader<RidgeRoles>(field, "roles").LodEquipment(actor.Id);
                WatchLod.Follow(lens, shot.actor, shot.name);''')
    files[sequence] = before(files[sequence], '                    captures.Capture(target, generation, label, draw, row,',
        '                    row.lod = WatchLod.Capture(root);')
    # Keep the added hooks out of normal clients and the Editor in the same copy.
    hook(assets/LOD_ROLES, '        private readonly Transform root;',
         '        internal Transform? LodEquipment(int id) => live.TryGetValue(id, out var part) ? part.Deck : null;')
    trays = assets/LOD_COLLECTORS
    hook(trays, '                private int Count;',
         '''                private int observed=-1;
                private WatchLod.Collector? sight;
                internal void Observe(WatchLod.Collector? item=null) { observed=Count; sight=item; }''')
    hook(trays, '                    live=Count=0;', '                    observed=-1; sight=null;')
    hook(trays, '            private readonly RidgeRoles roles;',
         '''            private bool observedScout;
            private static Mesh[] Surfaces(Kit kit) => Array.ConvertAll(kit.Colour,item=>item.Mesh);''')
    hook(trays, '                int tier=Tier(survey.Mount,SeatScale,row.Centre,view,floor);',
         '''                observedScout=WatchLod.Observes(row.Key.Id);
                if (observedScout)
                {
                    var group=survey.Mount;
                    if (survey.Lens==null)
                        WatchLod.InstrumentGroup(lens,group.Policy.thresholds,row.Centre,SeatScale,
                            group.Size,tier,Surfaces(group));
                    else WatchLod.InstrumentGroup(lens,group.Policy.thresholds,row.Centre,SeatScale,
                        group.Size,tier,Surfaces(group),Surfaces(survey.Arm),Surfaces(survey.Lens));
                }''')
    hook(trays, '                    tier=Tier(survey.Arm,scale,part.Arm.MultiplyPoint3x4(survey.Arm.Reference),view,floor);',
         '''                    if (observedScout)
                        WatchLod.InstrumentGroup(lens,survey.Arm.Policy.thresholds,
                            part.Arm.MultiplyPoint3x4(survey.Arm.Reference),scale,
                            survey.Arm.Size,tier,Surfaces(survey.Arm));''')
    hook(trays, '                if (!mirror) primary=visible && vectors ? tier : -1;',
         '''                if (observedScout)
                {
                    var item=WatchLod.Instrument(lens,colour.Mesh,tier,bounds,visible);
                    if (item.suppressed) { primary=-1; return; }
                    batch.Observe(item);
                }''')
    hook(trays, '                    if (!mirror) row.Primary=visible && vectors ? tier : -1;',
         '''                    if (WatchLod.Observes(row.Key.Id))
                    {
                        if (WatchLod.Tray(lens,row.Key.Id,Workers.TrayKey(row.Key.Faction),kit.Policy.thresholds,
                            Array.ConvertAll(kit.Colour,item=>item.Mesh),row.Centre,kit.Fit.Body,kit.Size,tier,bounds,visible))
                        {
                            row.Primary=-1;
                            continue;
                        }
                        batch.Observe();
                    }''')
    hook(trays, '                    Graphics.RenderMeshInstanced(draw,Mesh,0,poses,n);',
         '''                    if (observed>=0)
                    {
                        WatchLod.TraySubmitted(draw,Mesh,poses,observed,n,sight);
                        observed=-1; sight=null;
                    }''')
    company = assets/LOD_COMPANY
    # The inspection replaces or removes one specific body's command.
    # Other actors retain the production GPU path and inspection budget.
    # A staged inspection can switch the observed identity between otherwise
    # identical poses. Re-run eligibility for that inspection sample.
    hook(company, 'internal bool TryRetain(int count)\n        {', '            mayRetain=false;')
    hook(company, 'if (!FreeWalker(actor)) return false;',
         '            if (WatchLod.Observes(actor.Id)) return false;')
    hook(company, '''internal int Submit(Side faction,int index,in RidgeProjectionJobs.Decision result)
            {''',
         '''                if (!mirror && result.Level >= 0 && WatchLod.Observes(instances[index].Serial + 1))
                {
                    ref readonly var walker = ref instances[index];
                    var projection = company.projection;
                    var view = projection.Primary;
                    var bounds = projection.WorldBounds(index);
                    var input = projection.PrimaryInput(index);
                    var chassis = rows.Current[index].Body;
                    var profile = chassis.Policy;
                    float pixels = view.Height(bounds.size.y,profile.Pixels,view.Depth(bounds.center));
                    int selected = profile.Select(pixels,input.Prior,result.Pass == RidgeProjectionJobs.Pass.Shadow,false);
                    WatchLod.Measure(lens,walker.Serial,bounds,input.Breadth,pixels,
                        view.detailedHeight,view.articulatedHeight,input.Prior,selected,chassis.Levels);
                }''')
    hook(company, 'serial[n] = walker.Serial;',
         '                    if (WatchLod.Suppress(draw, walker.Serial, hull, motionClass)) continue;')
    hook(company, 'Graphics.RenderMeshInstanced(draw, hull, 0, poses, n);',
         '                WatchLod.Submitted(draw, hull, serial, n);')


def stage(p,embed=None,refresh=False,watch=False,lod=False,*,templates=None):
    assert str(p).startswith('/private/tmp/') and p.name=='Crossing'
    if lod and not watch:
        raise ValueError('Use --lod with --watch in a new diagnostic project')
    if watch and (refresh or embed or not __debug__):
        raise ValueError('Watch uses a fresh disposable project and external presets')
    overlay=p/'Assets/Client/AtlasInspection.cs'
    receipt=p.parent/'AtlasInspection'
    if templates is None:
        names = watch_scripts(lod) if watch else (overlay.name,)
        templates = {Path(k).name:Path(__file__).with_name(Path(k).name).read_text() for k in names}
    code=templates[overlay.name]
    code=patch(code,'RetiredKits = Array.Empty<string>();',
               'RetiredKits = {'+', '.join(map(json.dumps,sorted(KITS)))+'};')
    if embed:
        plan=json.dumps(json.loads(embed.read_text()),separators=(',',':'))
        code=patch(code,'const string Embedded = "";','const string Embedded = '+json.dumps(plan)+';')
    if refresh:
        info=json.loads((receipt/'staged.json').read_text())
        key=str(overlay.relative_to(p))
        assert overlay.resolve().is_relative_to(p)
        assert hashlib.sha256(overlay.read_bytes()).hexdigest()==info[key]
        overlay.write_text(code)
        info[key]=hashlib.sha256(overlay.read_bytes()).hexdigest()
        (receipt/'staged.json').write_text(json.dumps(info,indent=2))
        return
    paths = WATCH_SHADERS.copy()
    if not watch: paths['Client/SpectatorProof.cs']=driver
    files={p/'Assets'/path:op((p/'Assets'/path).read_text()) for path,op in paths.items()}
    overlay=p/'Assets/Client/AtlasInspection.cs'
    assert not overlay.exists()
    files[overlay]=code
    if watch:
        for rel in WATCH_SOURCES:
            dst=p/'Assets'/rel
            if dst == overlay:
                continue  # Already populated with the retired kit list.
            if dst.exists() or dst.is_symlink():
                raise FileExistsError(dst)
            files[dst]=templates[dst.name]
        if lod:
            watch_lod(files, p/'Assets', templates)
        if {str(path.relative_to(p)) for path in files} != watch_paths(lod):
            raise ValueError('Unregistered Watch overlay change')
        # Never include a probe in a regular client, even in the disposable copy.
        for dst in files:
            if dst.suffix=='.cs' and dst.name not in ('RidgeRoles.cs','RidgeCompany.cs','RidgeCollectors.cs'):
                files[dst]='#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR\n'+files[dst]+'\n#endif\n'
    receipt=p.parent/'AtlasInspection'
    receipt.mkdir(exist_ok=False)
    info={}
    for f,src in files.items():
        assert not f.is_symlink() and f.resolve().is_relative_to(p)
        if f.exists():(receipt/f.name).write_bytes(f.read_bytes())
        f.write_text(src)
        info[str(f.relative_to(p))]=hashlib.sha256(f.read_bytes()).hexdigest()
    (receipt/'staged.json').write_text(json.dumps(info,indent=2))
    return receipt


def watch_inputs(lod):
    tools = 'Crossing/Tools/Atlas/'
    templates = {Path(k).name:tools+'inspection/'+Path(k).name for k in watch_scripts(lod)}
    policy = (tools+'mesh_policy.py', tools+'retired-figures.json')
    originals = ['Crossing/Assets/'+k for k in WATCH_SHADERS]
    if lod:
        originals.extend('Crossing/Assets/'+k for k in LOD_HOOKS if k != LOD_DRIVER)
    return originals,templates,policy


def prepare_watch(project, output, overlays=(), *, lod=False):
    """Read only the Watch inputs. Workspace creation checks all ordered layers."""
    import workspace as ws
    ws.require(project.name == 'Crossing' and project.is_dir() and not output.exists()
               and not output.resolve().is_relative_to(project), 'Use a fresh private output outside Crossing')
    originals,templates,policy = watch_inputs(lod)
    sources = {k:ws.input_path(project.parent,k) for k in (*originals,*templates.values(),*policy)}
    for layer in overlays:
        rows = json.loads(ws.input_path(layer.parent,layer.name).read_bytes(), object_pairs_hook=ws.unique)
        for key in sources.keys() & rows.keys():
            row = rows[key]
            path = ws.input_path(layer.parent,row['file'])
            ws.require(ws.sha(path) == row['after'], f'Changed Watch input {key}')
            sources[key] = path
    inputs = {k:ws.sha(path) for k,path in sources.items()}
    for key in policy:
        ws.require(inputs[key] == ws.sha(ws.ROOT/key), 'Use the matching trusted Atlas policy')
    code = {name:sources[key].read_text() for name,key in templates.items()}
    with tempfile.TemporaryDirectory(dir='/private/tmp') as scratch:
        root = Path(scratch)
        (root/'Crossing/Assets/Core').mkdir(parents=True)
        (root/'Crossing/Assets/Client').mkdir()
        for key in originals:
            (root/key).parent.mkdir(exist_ok=True,parents=True)
            shutil.copyfile(sources[key],root/key)
        receipt = stage(root/'Crossing',watch=True,lod=lod,templates=code)
        ws.unchanged({path:inputs[key] for key,path in sources.items()})
        changes = {}
        for rel,digest in json.loads((receipt/'staged.json').read_bytes()).items():
            key = 'Crossing/'+rel
            changes[key] = dict(before=inputs.get(key),after=digest,file=key)
            if key not in inputs:
                guid = watch_scripts(lod)[rel.removeprefix('Assets/')]
                meta = key+'.meta'
                (root/meta).write_text(f'fileFormatVersion: 2\nguid: {guid}')
                changes[meta] = dict(before=None,after=ws.sha(root/meta),file=meta)
        for name, data in [('overlay.json',changes),('inputs.json',inputs)]:
            (root/name).write_text(json.dumps(data,indent=2))
        shutil.copytree(root,output)
    return output/'overlay.json'


def attach_watch(project, prepared, owner, *, lod=False):
    """After optional import reuse, bind only the receipt to the verified diagnostic copy."""
    import workspace as ws
    root = project.parent
    ws.require(project.name == 'Crossing' and root.is_relative_to('/private/tmp') and owner,
               'Use an owned private diagnostic workspace')
    with ws.mutation(root,owner) as seal:
        ws.verify(root,seal)
        payload = ws.input_path(prepared,ws.STAGED).read_bytes()
        recorded = json.loads(payload,object_pairs_hook=ws.unique)
        ws.require(set(recorded) == watch_paths(lod), 'Incomplete or incompatible Watch receipt')
        changes = json.loads(ws.input_path(prepared,'overlay.json').read_bytes(),object_pairs_hook=ws.unique)
        inputs = json.loads(ws.input_path(prepared,'inputs.json').read_bytes(),object_pairs_hook=ws.unique)
        originals,templates,policy = watch_inputs(lod)
        required = {'Crossing/'+k for k in recorded}
        required.update('Crossing/Assets/'+k+'.meta' for k in watch_scripts(lod))
        ws.require(set(inputs) == {*originals,*templates.values(),*policy} and set(changes) == required,
                   'Incomplete Watch overlay')
        for key, row in changes.items():
            ws.require(row['before'] == inputs.get(key) and row['after'] == seal['files'].get(key),
                       f'Unsealed Watch input {key}')
        for key in inputs.keys() - changes.keys():
            ws.require(inputs[key] == seal['files'].get(key), f'Stale Watch template {key}')
        for rel,digest in recorded.items():
            ws.require(ws.is_digest(digest) and changes['Crossing/'+rel]['after'] == digest,
                       f'Changed Watch receipt {rel}')
        marker = root/ws.STAGED
        marker.parent.mkdir()
        marker.write_bytes(payload)
        return marker

if __name__=='__main__':
    import argparse
    parser=argparse.ArgumentParser()
    parser.add_argument('project',type=Path)
    parser.add_argument('--embed',type=Path)
    parser.add_argument('--refresh',action='store_true')
    parser.add_argument('--watch',action='store_true',help='stage the offscreen Watch sequence driver')
    parser.add_argument('--lod',action='store_true',help='observe live display levels in the disposable Watch driver')
    mode=parser.add_mutually_exclusive_group()
    mode.add_argument('--prepare',type=Path,help='write a reusable Watch overlay before workspace creation')
    mode.add_argument('--attach',type=Path,help='bind a prepared receipt after optional warm import')
    parser.add_argument('--owner',help='workspace owner for --attach')
    parser.add_argument('--overlay',type=Path,action='append',default=[],help='ordered candidate inputs for --prepare')
    args=parser.parse_args()
    if args.prepare or args.attach:
        if not args.watch or args.embed or args.refresh or bool(args.owner)!=bool(args.attach) or (args.attach and args.overlay):
            parser.error('Use --watch with --prepare [--overlay ...] or --attach and --owner')
        sys.path.insert(0,str(Path(__file__).resolve().parents[2]))
        if args.prepare:
            print(prepare_watch(args.project.resolve(),args.prepare.absolute(),
                                [p.absolute() for p in args.overlay],lod=args.lod))
        else:
            print(attach_watch(args.project.resolve(),args.attach.resolve(),args.owner,lod=args.lod))
    elif args.owner or args.overlay:
        parser.error('Use --overlay with --prepare or --owner with --attach')
    else:
        result=stage(args.project.resolve(),args.embed,args.refresh,args.watch,args.lod)
        if result: print(result)
