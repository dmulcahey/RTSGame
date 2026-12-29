"""Prepare diagnostic inputs outside the project. Attach only the receipt under a workspace lease."""
from contextlib import ExitStack, contextmanager
import hashlib
import json
from math import isfinite
import os
from pathlib import Path
import re
import stat
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
sys.path.insert(0, str(HERE.parent))
from mesh_policy import KITS
import workspace as ws
from workspace import require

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
    require(s.count(old) == 1, f'Expected one diagnostic hook {old!r}, found {s.count(old)}')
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
        src = files[path]
        files[path] = patch(src, anchor, anchor+'\n#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR\n'+extra+'\n#endif')

    client = assets/'Client'
    overlay = assets/LOD_DRIVER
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


ASSETS = 'Crossing/Assets/'
TOOLS = 'Crossing/Tools/Atlas/'
DRIVER = 'Client/SpectatorProof.cs'
# Archived private inputs. None is distributed with the game or reconstructed from anchors.
PROOFS = frozenset({
    '4508c0d863985af3b987c92989ff372daf7db1d00bb28a03d83afc19eb329411',  # Effects only
    '0ca6e525fcf89ed00f25179f2d32eeacf9a7999debfb690ac827fd18cbf724fa',
    '87645ebd563e98ba2ebc3641a5477bb32494cb5ae1e92d4228cf099ac7de72e7',
})
MODES = ('watch', 'inspection', 'effects', 'assembly', 'assembly-effects')


def script_ids(mode, lod):
    require(mode in MODES and type(lod) is bool and (not lod or mode == 'watch'),
            'Choose one diagnostic mode. Only Watch can measure LOD')
    if mode == 'watch':
        return watch_scripts(lod)
    scripts = {}
    if mode != 'effects':
        scripts['Client/AtlasInspection.cs'] = WATCH_SOURCES['Client/AtlasInspection.cs']
    if mode.startswith('assembly'):
        scripts['Client/AtlasDrawWitness.cs'] = WATCH_SOURCES['Client/AtlasDrawWitness.cs']
        scripts['Client/AtlasAssembly.cs'] = 'ff50c2919aef4218b7d07e55903c9f13'
    if mode.endswith('effects'):
        scripts['Client/AtlasEffects.cs'] = '919fa246875d4a10a8ae9c588e948a67'
    return scripts


def watch_inputs(lod, mode='watch'):
    templates = {}
    for name in script_ids(mode, lod):
        folder = 'effects' if name == 'Client/AtlasEffects.cs' else 'inspection'
        templates[Path(name).name] = TOOLS + folder + '/' + Path(name).name
    policy = (TOOLS+'mesh_policy.py', TOOLS+'retired-figures.json')
    originals = [ASSETS+k for k in WATCH_SHADERS] if mode != 'effects' else []
    if mode != 'watch':
        originals.append(ASSETS+DRIVER)
    if lod:
        originals.extend(ASSETS+k for k in LOD_HOOKS if k != LOD_DRIVER)
    return originals, templates, policy


def dependencies(mode):
    if mode.endswith('effects'):
        return {ASSETS+'Client/RidgeWake.cs', ASSETS+'Client/RidgeVessels.cs'}
    return set()


def _hash(data):
    return hashlib.sha256(data).hexdigest()


def _json(data):
    return json.loads(data, object_pairs_hook=ws.unique)


def _private(path):
    s = path.lstat()
    require(path.resolve(strict=True) == path and stat.S_ISDIR(s.st_mode)
            and s.st_uid == os.getuid() and not s.st_mode & 0o077, f'Use a direct private directory {path}')
    return s


def _source(path):
    require(path.is_absolute(), 'Use an absolute source path')
    return ws.input_path(path.parent, path.name)


def _read(path):
    source = _source(path)
    with os.fdopen(os.open(source, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), 'rb') as stream:
        info = os.fstat(stream.fileno())
        require(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and os.path.samestat(info, source.lstat()),
                f'Linked or changed input {source}')
        return stream.read()


def _write_new(folder, files):
    """Create exclusively beneath one verified directory descriptor. Never reopen a destination."""
    identity = _private(folder.parent)
    require(folder.resolve() == folder and not os.path.lexists(folder), f'Choose a fresh directory {folder}')
    keys = [(Path(ws.relative(key)), data) for key, data in files.items()]
    with ExitStack() as handles:
        def directory(parent, name):
            if parent is not None:
                os.mkdir(name, mode=0o700, dir_fd=parent)
            fd = os.open(name, os.O_DIRECTORY | os.O_NOFOLLOW, dir_fd=parent)
            handles.callback(os.close, fd)
            return fd

        parent = directory(None, folder.parent)
        require(os.path.samestat(identity, os.fstat(parent)), 'Output parent changed')
        dirs = {Path('.'): directory(parent, folder.name)}
        for rel, data in keys:
            for path in reversed(rel.parents):
                if path not in dirs:
                    dirs[path] = directory(dirs[path.parent], path.name)
            flags = os.O_WRONLY | os.O_CREAT | os.O_EXCL | os.O_NOFOLLOW
            with os.fdopen(os.open(rel.name, flags, 0o600, dir_fd=dirs[rel.parent]), 'wb') as f:
                f.write(data)


def _preset(payload):
    """An embedded preset must obey the same single-variable contract as AtlasInspection.Run."""
    plan = _json(payload)
    require(isinstance(plan, dict) and set(plan) == {'cases'} and isinstance(plan['cases'], list)
            and plan['cases'], 'Expected inspection cases')
    from watch_stops import channels, numbers
    valid = channels()
    seen = set()
    for case in plan['cases']:
        strings = {'view','name','channel','material','property','texture'}
        require(isinstance(case, dict) and {'view','name','channel'} <= case.keys()
                <= strings | {'sun','camera','environment','value'}
                and all(isinstance(case.get(k,''), str) for k in strings),
                'Invalid embedded inspection preset')
        name, view = case['name'], case['view']
        require(re.fullmatch('[A-Za-z0-9-]+', name) and view and (view, name) not in seen
                and case['channel'] in valid, 'Invalid or repeated inspection case')
        seen.add((view, name))
        key, mat = case.get('property',''), case.get('material','')
        sun, camera, env = case.get('sun',[]), case.get('camera',[]), case.get('environment',0)
        value = case.get('value', 0)
        require(type(value) in (float, int) and isfinite(value) and abs(value) < 3.4e38
                and bool(key) == bool(mat) and (key or not case.get('texture'))
                and type(env) is int and abs(env) <= 1
                and isinstance(sun, list) and (not sun or numbers(sun, 2))
                and isinstance(camera, list) and (not camera or numbers(camera, 7) and 0 < camera[-1] < 180)
                and sum(map(bool, (key, sun, camera, env))) <= 1, 'Invalid inspection parameters')
    return json.dumps(plan, separators=(',',':'), allow_nan=False)


def _compose(mode, lod, sources, embed):
    """Transform only declared bytes. All patches and configuration checks precede publication."""
    originals, templates, policy = watch_inputs(lod, mode)
    ids = script_ids(mode, lod)
    for key in policy:
        require(sources[key] == _read(ws.ROOT/key), 'Use the matching trusted Atlas policy')
    files = {Path(k.removeprefix(ASSETS)):sources[k].decode() for k in originals}
    code = {name:sources[key].decode() for name,key in templates.items()}
    if mode != 'effects':
        for name, transform in WATCH_SHADERS.items():
            files[Path(name)] = transform(files[Path(name)])
        inspection = patch(code['AtlasInspection.cs'], 'RetiredKits = Array.Empty<string>();',
                           'RetiredKits = {'+', '.join(map(json.dumps,sorted(KITS)))+'};')
        if embed is not None:
            inspection = patch(inspection, 'const string Embedded = "";',
                               'const string Embedded = '+json.dumps(_preset(embed))+';')
        code['AtlasInspection.cs'] = inspection
    for name in ids:
        if name != LOD_DRIVER:
            files[Path(name)] = code[Path(name).name]
    if mode == 'watch':
        if lod:
            watch_lod(files, Path('.'), code)
        require({'Assets/'+str(p) for p in files} == watch_paths(lod), 'Unregistered Watch overlay change')
        for name in ids:
            p = Path(name)
            files[p] = '#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR\n'+files[p]+'\n#endif\n'
    else:
        require(_hash(sources[ASSETS+DRIVER]) in PROOFS, 'Expected a pinned private SpectatorProof fixture')
        proof = files[Path(DRIVER)]
        if mode.endswith('effects'):
            from Atlas.effects import stage as effects
            proof = effects.extend(proof, patch)
        if mode != 'effects':
            proof = driver(proof)
        if mode.startswith('assembly'):
            from Atlas.inspection import harness
            proof = harness.extend(proof, patch)
        files[Path(DRIVER)] = proof
    result = {ASSETS+str(k):v.encode() for k,v in files.items()}
    for name, guid in ids.items():
        result[ASSETS+name+'.meta'] = f'fileFormatVersion: 2\nguid: {guid}'.encode()
    return result


def _layers(root, overlays):
    """Use the same ordered layer and export validation as workspace creation."""
    if not overlays:
        return {}, {}
    keys = set()
    observed = {}
    for path in overlays:
        data = _read(path)
        observed[path] = _hash(data)
        rows = _json(data)
        require(isinstance(rows, dict) and rows, 'Expected an overlay object')
        for key in rows:
            ws.controlled(key)
            keys.add(key)
    # Unity requires both halves of an asset. Include unchanged mates in this projection.
    for key in tuple(keys):
        if key.startswith(ASSETS):
            other = key.removesuffix('.meta') if key.endswith('.meta') else key+'.meta'
            if not (root/other).is_dir():
                keys.add(other)
    paths = {k:ws.input_path(root,k) for k in keys}
    initial = {k:ws.sha(path) for k,path in paths.items() if path.exists()}
    steps, _, seen = ws.source_plan(overlays, (), initial)
    ws.unchanged(observed)
    return {k:path for k,path,_,_ in steps}, seen | {p:initial.get(k) for k,p in paths.items()}


def _bundle(mode, lod, sources, embed):
    originals, _, _ = watch_inputs(lod,mode)
    generated = _compose(mode,lod,sources,embed)
    inputs = {k:_hash(data) for k,data in sources.items()}
    rows = {k:dict(before=inputs.get(k),after=_hash(data),file=k) for k,data in generated.items()}
    staged = {k.removeprefix('Crossing/'):row['after'] for k,row in rows.items() if not k.endswith('.meta')}
    generated.update({'AtlasInspection/'+Path(k).name:sources[k] for k in originals})
    if embed is not None:
        generated['AtlasInspection/embedded.json'] = embed
    for name, doc in [('overlay.json',rows),('inputs.json',inputs),(ws.STAGED,staged)]:
        generated[name] = json.dumps(doc,indent=2).encode()
    return generated


def prepare_watch(project, output, overlays=(), *, lod=False, mode='watch', embed=None):
    """Read data from the invoking checkout and ordered layers. Never stage in a project."""
    originals, templates, policy = watch_inputs(lod,mode)
    require(embed is None or mode in ('inspection','assembly','assembly-effects'),
            'Embedded presets require a historical inspection')
    require(project == ws.ROOT/'Crossing' and project.resolve(strict=True) == project and project.is_dir(),
            'Prepare from the source checkout using ordered candidate layers')
    _private(output.parent)
    require(not os.path.lexists(output) and output.resolve() == output and not output.is_relative_to(ws.ROOT)
            and not any(os.path.lexists(p/ws.SEAL) or os.path.lexists(p/'.git') for p in output.parents),
            'Use a fresh private output outside all workspaces and checkouts')
    changed, observed = _layers(ws.ROOT, overlays)
    for name in script_ids(mode,lod):
        for key in (ASSETS+name, ASSETS+name+'.meta'):
            require(key not in changed and not os.path.lexists(ws.input_path(ws.ROOT,key)), f'Occupied {key}')
    paths = {k:changed.get(k, ws.ROOT/k) for k in (*originals,*templates.values(),*policy,*sorted(dependencies(mode)))}
    require(all(paths.values()), 'A required diagnostic input was removed')
    sources = {k:_read(p) for k,p in paths.items()}
    for key, path in paths.items():
        require(observed.setdefault(path, _hash(sources[key])) == _hash(sources[key]), f'Changed input {key}')
    preset = None
    exports = [(k,_hash(sources[k]),p) for k,p in paths.items()]
    if embed is not None:
        preset = _read(embed)
        observed[embed] = _hash(preset)
        exports.append(('AtlasInspection/embedded.json',observed[embed],embed))
    ws.source_rights.check_exports(exports)
    bundle = _bundle(mode,lod,sources,preset)
    ws.unchanged(observed)
    _write_new(output,bundle)
    return output/'overlay.json'


def _check_staged(root, seal, record, paths):
    require(isinstance(record, dict) and record.keys() == paths, 'Incomplete or incompatible Watch receipt')
    changes = {k:(before,after) for k,before,after in seal['changes']}
    for rel, digest in record.items():
        key = 'Crossing/'+rel
        require(ws.is_digest(digest) and digest == seal['files'].get(key)
                and changes.get(key,(None,None))[1] == digest, f'Unsealed Watch input {key}')
    return changes


def _workspace(project, owner):
    root = project.parent
    require(project.name == 'Crossing' and project.resolve(strict=True) == project and project.is_dir()
            and isinstance(owner, str) and owner,
            'Use an owned private diagnostic workspace and its owner')
    _private(root)
    return root


def attach_watch(project, prepared, owner, *, lod=False, mode='watch'):
    """Reproduce the declared overlay against its sealed owner before attaching only staged.json."""
    originals, templates, policy = watch_inputs(lod, mode)
    root = _workspace(project,owner)
    _private(prepared)
    require(not prepared.is_relative_to(root) and not root.is_relative_to(prepared)
            and not os.path.lexists(root/'AtlasInspection'), 'Use a fresh, separate workspace')
    expected = {k.removeprefix('Crossing/') for k in originals}
    expected.update('Assets/'+k for k in script_ids(mode,lod))
    with ws.mutation(root,owner) as seal:
        ws.verify(root,seal)
        payload = _read(prepared/ws.STAGED)
        changes = _check_staged(root,seal,_json(payload),expected)
        sources = {k:_read(prepared/'AtlasInspection'/Path(k).name) for k in originals}
        for key in (*templates.values(),*policy,*sorted(dependencies(mode))):
            sources[key] = _read(root/key)
            require(_hash(sources[key]) == seal['files'].get(key), f'Stale Watch template {key}')
        path = prepared/'AtlasInspection/embedded.json'
        embed = _read(path) if os.path.lexists(path) else None
        require(embed is None or mode in ('inspection','assembly','assembly-effects'), 'Unexpected embedded preset')
        bundle = _bundle(mode,lod,sources,embed)
        for key, row in _json(bundle['overlay.json']).items():
            require(changes.get(key) == (row['before'],row['after']) and seal['files'].get(key) == row['after'],
                    f'Unsealed Watch input {key}')
        for key, data in bundle.items():
            require(_read(prepared/key) == data, f'Changed diagnostic input {key}')
        require(bundle[ws.STAGED] == payload, 'Changed staging receipt')
        import workspace_lifecycle as life
        with life.register_watch(root, seal, _hash(payload)):
            _write_new(root/'AtlasInspection', {'staged.json':payload})
    return root/ws.STAGED


@contextmanager
def verified_watch(root, payload, *, owner=None):
    """Pin the verified transformation through each live reader, including post-import sequences."""
    import workspace_lifecycle as life
    rows = _json(payload)
    require(isinstance(rows, dict), 'Invalid Watch overlay')
    lod = any('Assets/'+hook in rows for hook in LOD_HOOKS)
    missing = watch_paths(lod) - rows.keys()
    require(not missing, f'Incomplete Watch overlay. Missing {sorted(missing)}')
    with ws.lease(root, None, read_only=True) as seal:
        require(owner is None or owner == seal['owner'], 'Wrong workspace owner')
        with life.watch_reader(root, seal, _hash(payload)):
            require(seal.get('privateSources') == ws.source_rights.inventory_id(), 'Changed project approval')
            changes = _check_staged(root,seal,rows,set(rows))
            for name in rows:
                key = 'Crossing/'+name
                require(name.startswith('Assets/') and ws.sha(ws.input_path(root,key)) == rows[name],
                        f'Overlay changed {name}')
                meta = key+'.meta'
                require(meta in seal['files'] and ws.sha(ws.input_path(root,meta)) == seal['files'][meta],
                        f'Changed Watch metadata {meta}')
            for name in watch_scripts(lod):
                key = ASSETS+name+'.meta'
                require(changes.get(key) == (None,seal['files'][key]), f'Unsealed Watch metadata {key}')
            yield seal, lod


@contextmanager
def attached_watch(project, owner):
    """Validate the complete attachment before the scale build runs from inside the copy."""
    root = _workspace(project,owner)
    info = _private(root/'AtlasInspection')
    payload = _read(root/ws.STAGED)
    with verified_watch(root, payload, owner=owner) as (seal, lod):
        require(_json(payload).keys() == watch_paths(lod), 'Wrong Watch composition for scale')
        ws.verify(root,seal,staged=_hash(payload))
        fd = os.open(root/'AtlasInspection', os.O_DIRECTORY | os.O_NOFOLLOW)
        try:
            require(os.path.samestat(info,os.fstat(fd)), 'Changed staging directory')
            yield fd
        finally:
            os.close(fd)


def main(argv=None):
    import argparse
    class Once(argparse.Action):
        def __call__(self, parser, namespace, value, option_string=None):
            if getattr(namespace,self.dest) is not None:
                parser.error(f'Repeated {option_string}')
            setattr(namespace,self.dest,value)

    parser = argparse.ArgumentParser(description=__doc__,allow_abbrev=False)
    parser.add_argument('project',type=Path)
    kind = parser.add_mutually_exclusive_group(required=True)
    kind.add_argument('--watch',action='store_true',help='Offscreen Watch sequence driver')
    kind.add_argument('--inspection',action='store_true',help='Private SpectatorProof material inspection')
    kind.add_argument('--assembly',action='store_true',help='Private SpectatorProof assembly inspection')
    kind.add_argument('--effects',action='store_true',help='Private SpectatorProof events alone')
    kind.add_argument('--assembly-effects',action='store_true',help='Combined assembly and event inspection')
    parser.add_argument('--lod',action='store_true',help='Observe live Watch display levels')
    parser.add_argument('--embed',action=Once,type=Path,help='Embed a material preset during inspection preparation')
    operation = parser.add_mutually_exclusive_group(required=True)
    operation.add_argument('--prepare',action=Once,type=Path,help='Create a fresh private overlay before sealing')
    operation.add_argument('--attach',action=Once,type=Path,help='Attach only its receipt after sealing')
    parser.add_argument('--owner',action=Once,help='Workspace owner for --attach')
    parser.add_argument('--overlay',type=Path,action='append',default=[],help='Ordered inputs for --prepare')
    args = parser.parse_args(argv)
    mode = next(m for m in MODES if getattr(args,m.replace('-','_')))
    if args.prepare is not None:
        if args.owner is not None:
            parser.error('Supply --owner only for attachment')
        return prepare_watch(args.project,args.prepare,args.overlay,lod=args.lod,mode=mode,embed=args.embed)
    if args.overlay or args.embed is not None or not args.owner:
        parser.error('Use --attach with --owner and no candidate changes')
    return attach_watch(args.project,args.attach,args.owner,lod=args.lod,mode=mode)


if __name__ == '__main__':
    print(main())
