"""Trace a kit or material through Unity text links and game-selected resources.

Uses are leads for verification. STOP reports only what that capture actually submitted.
No inventory, old decision or incomplete observation authorizes skipping the full check.
"""
import argparse
from collections import defaultdict
import json
from pathlib import Path
import re
import sys

TOOLS = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(TOOLS))
import lod
from KitTransfer.kit_editor import AUTHORS, FAMILIES, KITS, NATIVE
from Atlas.library.masters import Bindings, BlenderSources, BLENDER, DIRECT, MASTERS, RETAINED
from workspace import input_path, relative, require, sha, unique
import watch_stops

ROOT = TOOLS.parents[1]
VALLEY = KITS.removesuffix('Kits/')
KIT_TOOLS = 'Crossing/Tools/KitTransfer/'
SCALE = 'Crossing/Rules/RidgeScale.json'
SCOUT_FITTINGS = ('ScoutMountCU', 'ScoutPaddleCU', 'ScoutFanFS')


def references(root):
    """Invert serialized dependencies, including prefab-in-prefab and shader includes."""
    guids, reverse, unresolved = {}, defaultdict(set), defaultdict(set)
    for meta in (root/'Crossing/Assets').rglob('*.meta'):
        name = meta.relative_to(root).as_posix()
        value = re.findall(r'^guid: ([0-9a-f]{32})$',input_path(root,name).read_text(),re.M)
        require(len(value)==1 and value[0] not in guids, 'Missing or duplicate GUID '+name)
        guids[value[0]] = name[:-5]
    for name in guids.values():
        suffix = Path(name).suffix
        if suffix not in ('.prefab','.mat','.shader','.hlsl'):
            continue
        path = input_path(root,name)
        if not path.is_file():
            unresolved[name].add('missing serialized input '+name)
            continue
        text = path.read_text()
        for uid in set(re.findall(r'guid: ([0-9a-f]{32})',text)):
            if uid in guids:
                reverse[guids[uid]].add(name)
            elif not uid.startswith('0'*16):
                unresolved[name].add(uid)
        for target in re.findall(r'^\s*#include\s+"([^"]+)"',text,re.M):
            if target.startswith('Packages/'):
                continue
            path = (root/name).parent/target
            if path.resolve().is_relative_to(root) and path.is_file():
                reverse[path.resolve().relative_to(root).as_posix()].add(name)
            else:
                unresolved[name].add(target)
    return reverse, unresolved


def dependent(reverse, start):
    visited, pending = set(), [start]
    while pending:
        name = pending.pop()
        if name not in visited:
            visited.add(name)
            pending.extend(reverse.get(name,()))
    return visited


def owner(kit, bindings=None):
    if bindings is None:
        bindings = Bindings(ROOT)
    sources = BlenderSources(bindings, references(bindings.root)[0])
    if kit in sources.kits:
        return sources.check(kit, {})['editable']


def previous_owner(kit, bindings):
    if kit in SCOUT_FITTINGS:
        return None
    if bindings.parents.get(kit):
        return bindings.record(kit)[1].get('owner')  # Never guess between multiple parents.
    # Known adapters also work in sealed copies without the private Atlas.
    for family, parts in FAMILIES.items():
        if kit in parts:
            return KIT_TOOLS+'Blender/'+family+'.blend'
    if kit in ('CourtArcade','CourtArcadeGlass'):
        return KIT_TOOLS+'Blender/market.py'
    if kit.startswith('CombatHeavy'):
        return KIT_TOOLS+'RidgeCombatGeometry.cs'
    if kit=='CutwaterGun':
        return KIT_TOOLS+'RidgeVesselGeometry.cs'


def candidate(kit):
    """Staged alternatives in KitTransfer/README.md have not replaced the native masters."""
    if kit in NATIVE['Tower']:
        return KIT_TOOLS+AUTHORS['Tower']
    if kit in ('CommandArchCU','CommandDrumFS'):
        return KIT_TOOLS+'RidgeBasesAuthor.cs'


def design_request(bindings, catalogue, requested, sources):
    """A design, a native group, or an assembly. Never choose an arbitrary plate for a shared kit."""
    key = requested.casefold()
    for design in bindings.designs:
        if key == design.casefold():
            return design, None
    for row in catalogue['designs']:
        if key == row['key'].casefold() and row['key'] in bindings.measured:
            return row['key'], None
    for kit in sources.kits:
        if key == kit.casefold():
            return None, {kit}
    for name in set(sources.parents.values()):
        if key == name.casefold():
            return None, {kit for kit,parent in sources.parents.items() if parent == name}
    for parent, record in bindings.masters.items():
        if key == parent.casefold():
            return None, {k for k, parents in bindings.parents.items() if parent in parents or
                          parents.intersection(record.get('nested', {}))}
    return None, None


def lead_source(root, resource):
    """The original rig provenance stays private. Only the game resource has an editable source here."""
    name = Path(resource).stem
    require(name in ('April', 'Lintel') and resource == 'Crossing/Assets/Resources/RidgeFilm/'+name+'.bytes',
            'Unknown game rig '+resource)
    prefix = BLENDER+'Leads/'+name
    info = json.loads(input_path(root, prefix+'.json').read_bytes(), object_pairs_hook=unique)
    require(info == dict(version=1, name=name, blend_sha256=sha(input_path(root, prefix+'.blend')),
                         inputs={p: sha(input_path(root,p)) for p in (resource, resource+'.meta')}),
            'Stale game rig '+name)
    return dict(editable=prefix+'.blend', source='matches', resource=resource,
                transfer=BLENDER+'Leads/README.md')


def discovery(bindings, requested, design, catalogue, rows, missing, sources):
    """Keep the first lookup compact. The source plan retains full dependency hashes."""
    result = dict(asset=requested, assembly='unverified', review='full assembly required',
                  kit_directory=KITS, lod_source=lod.SOURCE, consumers={},
                  authoring=KIT_TOOLS+'README.md', player='Crossing/Tools/Watch.md#capture-a-recorded-position')
    if design in bindings.designs:
        result.update(bindings.reference(design))
        for path in result['runtime']:
            current = input_path(bindings.root, path)
            if not current.is_file():
                missing.add('missing historical reader '+path)
            elif bindings.state(path, sha(current)) != 'matches':
                result.setdefault('changed_runtime', []).append(path)
        for name in bindings.designs[design]['masters']:
            item = bindings.masters.get(name)
            if item and item.get('nested'):
                result.setdefault('assemblies', {})[name] = item['owner']
            resource = bindings.data['masters'][name].get('resource')
            if resource:
                result.setdefault('read_only_game_resources', []).append(resource)
                try:
                    result.setdefault('game_rigs', []).append(lead_source(bindings.root, resource))
                except (OSError, ValueError) as exc:
                    missing.add('Game rig unavailable or changed '+resource+' '+str(exc))
    else:
        # A single component can have different plates and viewpoints in each design.
        users = {user for row in rows.values() for user in row['users'] if user in bindings.designs}
        result['views'] = {user: bindings.designs[user]['best'] for user in sorted(users)}
        if users:
            # This is a context view only. Preserve the full list of consumers even for a single kit.
            context = max(sorted(users), key=lambda user: (
                sum(user in row['users'] for row in rows.values()), user.startswith(requested[:3]),
                user == 'CU-Service'))
            result['example_context'] = bindings.reference(context)
    for key, row in rows.items():
        summary = {k:row[k] for k in ('editable','source','master_basis','expected_master','refusal',
                    'historical_owner','historical_source','generator','users','readers','native_state','lod',
                    'recorded_materials','candidate_only','candidate_status','sockets',
                    'inactive','historical_users') if row.get(k) or k=='editable'}
        if row['editable'] and len(sources.groups[row['editable']]) > 1:
            result.setdefault('shared_sources', {})[row['editable']] = sorted(sources.groups[row['editable']])
        if row['parent'] != key:
            summary['assembly'] = row['parent']
        if key in ('EastProduceStand','EastWeighBay'):
            summary['stock_history'] = KIT_TOOLS+'Editor/RidgeGoodsRefresh.cs'
        if row['editable']:
            summary['transfer_family'] = RETAINED.get(key,row['parent'])
            summary['transfer'] = KIT_TOOLS+'TRANSFER.md'
        result['consumers'][key] = summary
    selected = (design or requested).casefold()
    for row in catalogue['designs']:
        if row['key'].casefold() == selected:
            result['scale'] = row
            result['scale_source'] = SCALE
    result['fit'] = [v['key'] for v in catalogue['components']
                     if v['key'].partition('/')[0].casefold() == selected]
    result['unknown'] = sorted(missing)
    return result


def plan(root, source, *, design=None):
    root = root.resolve()
    bindings = Bindings(root)
    catalogue = json.loads(input_path(root,SCALE).read_text())
    requested, only = design, None
    source, separator, component = source.partition('#')
    if design is None:
        source = relative(source)
        require(not separator or (source==SCALE and component=='Lift-public/entrance'),
                'Only the verified shared public entrance selector is supported')
        require(input_path(root,source).is_file(), 'Missing source '+source)
    reverse, unresolved = references(root)
    sources = BlenderSources(bindings,reverse)
    kits = sources.kits
    if requested is not None:
        design, only = design_request(bindings, catalogue, requested, sources)
        if not design and not only:
            require(bindings.designs, 'Private Atlas reference map required for design discovery. Try a native kit name.')
            return None
    names = {k:KITS+sources.parents[k]+'.prefab' for k in kits}
    code = {p.relative_to(root).as_posix():p.read_text() for p in (root/'Crossing/Assets').rglob('*.cs')
            if p.resolve()==p}
    # Check actual Unity links before adding authoring and historical edges.
    # The retired background porters were the only carriers of QuayBag.
    # Both the plate index and measured assembly list predate their removal.
    bag = 'QuayBag'
    inactive = {}
    if bag in kits and sources.parents[bag] == bag:
        linked = reverse.get(names[bag]) or any(
            reverse.get(KITS + level + '.asset', set()) - {names[bag]} for level in sources.levels[bag])
        if not linked and not any(bag in text for text in code.values()):
            inactive[bag] = []
    evidence, missing, roles = {}, set(), defaultdict(set)
    if not bindings.data:
        missing.add('Private Atlas unavailable. Historical owner, shared uses and references unverified.')

    def contract(script, *terms, compact=False, method=None):
        path = 'Crossing/Assets/'+script+'.cs'
        text = code.get(path,'')
        if compact or method:
            text = re.sub(r'//[^\n]*|/\*.*?\*/|\s+', '', text, flags=re.S)
            terms = [''.join(term.split()) for term in terms]
        if method:
            # Check only the straight-line prefix through the first closing brace.
            text = text.partition('void'+method+'(')[2].partition('}')[0]
        if not all(term in text for term in terms):
            missing.add(path+' selection changed')
        else:
            evidence[path] = sha(root/path)

    # RidgeKit.Place replaces the serialized material. Direct prefab inversion
    # alone misses the lift windows and the market's runtime glazing override.
    contract('Valley/RidgeKit',';root.name = asset;','renderer.sharedMaterial = material',
             'RidgeGlass.PublicCar',compact=True)
    contract('Valley/RidgeGlass','"PublicLiftGlass"','"Valley/RidgeGlass"','finish = Court',compact=True)
    contract('Client/RidgeCompany','"Valley/Kits/Heavy"','kind == Hull.Patrol && side == Side.FarShore')
    contract('Client/RidgeCombatMount','"CombatHeavyCU"','"CombatHeavyFS"','"QuayReel"')
    contract('Client/RidgeVessels','"Cutwater"','key+"Gun"','key+"Glass"')
    contract('Client/RidgeBatteryDatum','"CutwaterGun"','"SundogGun"',compact=True)
    # A source-selected finish also replaces Unity's default material on older
    # prefabs. Keep every literal match in scope, even if unseen in this view.
    transient = {}
    if source == VALLEY+'RidgeWorks.mat':
        contract('Client/RidgeIndustry','"Valley/RidgeWorks"','sharedMesh = slab','sharedMaterial = works',compact=True)
        path = 'Crossing/Assets/Client/RidgeIndustry.cs'
        script = re.sub(r'//[^\n]*|/\*.*?\*/','',code.get(path,''),flags=re.S)
        # STOP records runtime mesh names. A bake alone cannot establish that
        # a generated support still reaches its renderer.
        for role, producer in (('slab',r'plate'),('assay abutment',r'AssayBase\s*\([^()]*\)')):
            bakes = re.findall(r'\b(\w+)\s*=\s*'+producer+r'\s*\.\s*Bake\s*\(\s*"([^"]+)"\s*\)',script)
            if len(bakes)==1:
                variable, label = bakes[0]
                if label not in transient and re.search(r'\bsharedMesh\s*=\s*'+re.escape(variable)+r'\s*;',script):
                    transient[label] = path
                    continue
            missing.add('unknown generated '+role)
        for path, text in code.items():
            for call in re.findall(r'RidgeKit\.Place\(([^;]+?[,]\s*works)\)',text):
                for name in re.findall(r'"([a-zA-Z0-9_]+)"',call):
                    if name in kits:
                        reverse[source].add(names[name])
                        evidence[path] = sha(root/path)
    measured = bindings.scale_users(catalogue)
    for kit in kits:
        master = sources.path(kit)
        if sources.parents[kit] in ('WatchCrownCU','WatchPierCU'):
            roles[kit].add('CU-Tower')
        if sources.parents[kit] in ('WatchCrownFS','WatchRailFS'):
            roles[kit].add('FS-Tower')
        if sources.parents[kit] == 'CommandGalleryCU':
            roles[kit].add('CU-Base')
            if kit == 'CommandGalleryCU_Panes':
                reverse[VALLEY+'RidgeGlass.mat'].add(names[kit])
        if sources.parents[kit] == 'CommandPorticoCU':
            roles[kit].add('CU-Base')
        if kit == 'OreSpill':
            roles[kit].update(('CU-Sluice','FS-Sifter'))
        # The two home views cover the working yards on Wilds.
        if kit == 'FieldBarley':
            roles[kit].update(('CU-Base','FS-Base'))
        # Shared shoreline vegetation belongs to the public map. Both
        # wharf views exercise its wet rim and the observed parcel mask.
        if kit == 'StrandSedge':
            roles[kit].update(('CU-Dock','FS-Dock'))
        if kit == 'QuaySpindle':
            roles[kit].update(('CU-Base','FS-Base','FS-Tower','FS-Depot'))
        if kit == 'FreightRack':
            roles[kit].update(('CU-Base','FS-Base','CU-Tower','FS-Tower',
                               'CU-Dock','FS-Dock','CU-Depot','FS-Depot'))
        if kit == 'IntakeShoe':
            roles[kit].update(('CU-Base','FS-Base','CU-Depot','FS-Depot'))
        if kit in ('DepotCanopyCU', 'DepotCanopyFS'):
            roles[kit].add(kit[-2:]+'-Depot')
        if kit in ('PatrolCU','WorkerCU','WorkerFS'):
            side=kit[-2:]
            roles[kit].update((side+'-'+kit[:-2],side+'-Ferry'))
        reverse[master].add(names[kit])
        reverse[master.removesuffix('.blend')+'.json'].add(names[kit])
        previous = previous_owner(kit, bindings)
        if previous:
            reverse[previous].add(names[kit])
        for parent in bindings.parents.get(kit, ()):
            record = bindings.masters[parent]
            roles[kit].update(record.get('users', ()))
            roles[kit].update(measured[parent])
            if not previous:
                # Include every possible use in the affected scope. Grant none ownership.
                if kit not in SCOUT_FITTINGS:
                    reverse[record['owner']].add(names[kit])
                if record.get('prefab'):
                    reverse[record['prefab']].add(names[kit])
        if source == candidate(kit):
            reverse[source].add(names[kit])
            missing.add('staged alternative only '+kit)
        if kit in DIRECT:
            reverse['Crossing/Assets/Walkers/Resources/CrossingWalker.shader'].add(names[kit])
        if kit.startswith('CombatHeavy') and 'QuayReel' in names:
            reverse[names['QuayReel']].add(names[kit])
        if kit in ('PublicLiftGlass','EastLiftGlass','CutwaterGlass','CampusGlazing'):
            reverse[VALLEY+'RidgeGlass.mat'].add(names[kit])
        if kit in ('PublicLiftGlass','CampusGlazing'):
            reverse[VALLEY+'RidgeGlassLift.mat'].add(names[kit])
        if kit=='WestCounterGlass':
            # RidgeGlass.Finish replaces the initial clear material on this pane only.
            reverse[VALLEY+'RidgeGlassSmoke.mat'].add(names[kit])
        if kit in ('CourtArcadeGlass','EastShopGlass'):
            # The arcade replaces five linked clear panes before Dress hides the door pane.
            # Keep other EastShopGlass instances reachable from their original clear material.
            reverse[VALLEY+'RidgeGlassCourt.mat'].add(names[kit])
    for kit in ('HeavyCU','HeavyFS','CombatHeavyCU','CombatHeavyFS'):
        roles[kit].add(kit[-2:]+'-Heavy')
    roles['HeavyFS'].add('FS-Patrol')
    # The scaled FS tower mounts its head on the shared command shell.
    roles['CommandDrumFS'].add('FS-Tower')
    if 'CommandKilnFS' in kits:
        roles['CommandKilnFS'].add('FS-Base')
    for kit in ('Cutwater','CutwaterGlass','CutwaterGun'):
        roles[kit].add('CU-Cutter')
    # Instrument users are live even without the optional private Atlas.
    # Both factions share their field instrument with the signal post.
    # The CU gallery also uses its faction's two parts.
    for kit in SCOUT_FITTINGS:
        side = kit[-2:]
        roles[kit].update((side+'-Scout',side+'-Signal'))
        if side=='CU':
            roles[kit].add('CU-Tower')
        if kit in names:
            reverse['Crossing/Assets/Client/RidgeScoutRig.cs'].add(names[kit])
    for gun, side in (('CutwaterGun','CU'), ('SundogGun','FS')):
        for shared in (gun, 'CombatMantle'+side):
            roles[shared].update((side+'-Tower',side+'-Base'))
    # Commissioned field lifts are assembled in code, outside the district
    # prefabs. Trace the shaft and the ferry ramp used as the room landing.
    field_lift = ('PublicLift','PublicLiftGlass','CampusShaft','CampusGlazing','BluewayRamp','QuayTrough')
    for part in field_lift:
        roles[part].update(('CU-Base','CU-Tower','Lift-public'))
    roles['PublicLiftGlass'].update(roles['PublicLift'])
    for key in inactive:
        inactive[key] = sorted(roles[key])
        roles[key].clear()
    if component:
        contract('Client/RidgeBuildingCabin',component,'source.name.StartsWith("PublicLift_LOD"')
        anchor, = [item['anchor'] for item in catalogue['components'] if item['key']==component]
        require(anchor=='PublicLift','Unknown lift anchor')
        reverse[SCALE].update((names[anchor],names[anchor+'Glass']))
    affected = dependent(reverse,source)
    if VALLEY+'RidgeGlassCourt.mat' in affected:
        clear, market = VALLEY+'RidgeGlass.mat', VALLEY+'Assemblies/MarketRow.prefab'
        linked = {part for part in reverse[clear] if market in reverse[part]}
        if linked != {names.get('EastShopGlass')} or market in reverse[clear]:
            missing.add(market+' selection changed')
        affected.update((clear,clear+'.meta',market,market+'.meta'))
        contract('Valley/RidgeKit','Resources.Load<GameObject>("Valley/Assemblies/MarketRow")',
                 'var row = Object.Instantiate(source, site, false);',compact=True)
        contract('Valley/RidgeWorkyards','Arcade = "CourtArcade", Skylight = "CourtArcadeGlass"',
                 'var room=RidgeKit.Place(court,asset,Site(At(x,Rear)),material ?? works);',compact=True)
        contract('Valley/RidgeWorkyards','Material courtFinish) {'
                 'var arcade=Room(RidgeCourtPlan.Arcade,"Market",0,courtFinish);'
                 'var row=RidgeKit.PlaceMarketRow(arcade,Mount(arcade,"Counter"),Quaternion.identity,useLiveLayer:true);'
                 'RidgeGlass.Place(arcade,RidgeCourtPlan.Skylight);'
                 'RidgeCourtPlan.Dress(row,RidgeCourtPlan.TowerX);',method='Market')
        contract('Valley/RidgeGlass','Court => Resources.Load<Material>("Valley/RidgeGlassCourt")',
                 'var clear = Clear;', 'if (asset == RidgeCourtPlan.Skylight) { finish = Court;'
                 'if (parent.name == RidgeCourtPlan.Arcade)'
                 'foreach (var part in parent.GetComponentsInChildren<MeshRenderer>(true))'
                 'if (part.sharedMaterial == clear) part.sharedMaterial = finish; }'
                 'Finish(RidgeKit.Place(parent,asset,Vector3.zero,finish));',compact=True)
    for name in affected:
        missing.update(unresolved.get(name,()))
    selected = only or ({k for k in roles if design in roles[k]} | {k for k in kits if names[k] in affected})
    for k in selected - kits:
        missing.add('missing native kit '+k)
    selected = selected & kits
    if source.startswith(KITS) and '_LOD' in source:
        selected.add(Path(source).stem.split('_LOD')[0])
    if 'WestCounterGlass' in selected:
        contract('Valley/RidgeGlass','Counter = "WestCounterGlass"',
                 'Smoke => Resources.Load<Material>("Valley/RidgeGlassSmoke")',
                 'panes.name == Counter ? Smoke : null','if (guard != null) part.sharedMaterial = guard',
                 'Finish(RidgeKit.Place(parent,asset,Vector3.zero,finish));',compact=True)
        contract('Valley/RidgeWest','RidgeGlass.Place(bay,RidgeGlass.Counter);',compact=True)
        contract('Client/RidgeIndustry','bool rear = false) { var pane = RidgeKit.Place(parent,'
                 'rear ? "EastShopGlass" : RidgeGlass.Counter,Vector3.zero,RidgeGlass.Clear);',
                 ';RidgeGlass.Finish(pane);',method='Screen')
    if selected.intersection(field_lift):
        contract('Client/RidgeBuildingWorks','Gallery(shell,works,lifts)','CommandArch(shell,works,foliage,lifts)',
                 'RidgeKit.Lift(', '"CampusShaft"', '"CampusGlazing"', '"BluewayRamp"', '"QuayTrough"')
        contract('Client/RidgeBuildingFit','City = side == Side.Custodians')
    evidence[SCALE] = sha(root/SCALE)
    rows = {}
    for k in sorted(selected):
        prefab = input_path(root,names[k])
        parent = sources.parents[k]
        record = bindings.record(k)[1]
        files = [root/KITS/(name+'.asset') for name in sorted(sources.levels[k])]
        if prefab.is_file():
            files.append(prefab)
        elif k not in DIRECT:
            missing.add('missing prefab '+k)
        readers = sorted(p for p,s in code.items() if '"'+parent+'"' in s or '"'+k+'_LOD"' in s)
        if k in SCOUT_FITTINGS:
            # Record the callers that consume the resolved fitting, even
            # where the kit key never appears in the caller. A historical
            # user or a test containing the key cannot replace a live selector.
            selectors = ['Client/RidgeRoles','Client/RidgeBuildingFit']
            if k.endswith('CU'):
                selectors.append('Client/RidgeBuildingWorks')
            else:
                readers.append('Crossing/Assets/Client/RidgeRigParts.cs')
            for script in selectors:
                contract(script,'"'+k+'"',compact=True)
            readers.extend('Crossing/Assets/'+script+'.cs' for script in (
                'Client/RidgeScoutRig','Client/RidgeCollectors','Client/RidgeWalkerFit',
                'Client/RidgeLod','Valley/ValleyScene','Valley/RidgeKit'))
        if k=='WestCounterGlass':
            readers.extend(('Crossing/Assets/Client/RidgeIndustry.cs','Crossing/Assets/Valley/RidgeWest.cs'))
        if k in ('PatrolCU','WorkerCU','WorkerFS'):
            readers.extend(('Crossing/Assets/Client/RidgeField.cs','Crossing/Assets/Client/RidgeVessels.cs'))
        if k in FAMILIES['Heavy']:
            readers.append('Crossing/Assets/Client/RidgeCompany.cs')
        vessel = 'Crossing/Assets/Client/RidgeVessels.cs'
        attachment = re.fullmatch(r'(.+)(Glass|Gun|Ramp)', k)
        if attachment and all(term in code.get(vessel,'') for term in
                              (f'"{attachment[1]}"',f'key+"{attachment[2]}"')):
            readers.append(vessel)
        if not readers and k not in inactive:
            missing.add('unresolved runtime selection '+parent)
        for name in set(readers):
            if name in code:
                evidence[name] = sha(root/name)
            else:
                missing.add('missing reader '+name)
        author = sources.check(k,evidence)
        if author.get('refusal'):
            missing.add(author['refusal'])
        previous = previous_owner(k, bindings)
        staged = candidate(k)
        if staged and not input_path(root,staged).is_file():
            staged = None
        if previous and previous not in evidence and input_path(root,previous).is_file():
            evidence[previous] = sha(root/previous)
        native, metadata = {}, {}
        for f in files:
            path = f.relative_to(root).as_posix()
            native[f.name] = evidence.get(path) or sha(input_path(root,path))
            meta = input_path(root,path+'.meta')
            if meta.is_file():
                metadata[f.name] = evidence.get(path+'.meta') or sha(meta)
            else:
                missing.add('missing metadata '+path)
        states = {name:bindings.state(KITS+name, digest) for name, digest in native.items()}
        if not sources.levels[k]:
            missing.add('missing native levels '+k)
        expected = (KITS+name+'.asset' for name in sources.catalogue.keys(k)) if k in sources.catalogue.kits else ()
        for path in expected:
            if Path(path).name not in native:
                states[Path(path).name] = 'missing'
                missing.add('missing level '+path)
        for name in native:
            path = KITS+name
            if path+'.meta' in bindings.pins and bindings.state(path+'.meta',metadata.get(name))!='matches':
                missing.add('metadata differs from reference '+path)
            if name.endswith('.asset') and prefab.is_file():
                local = bindings.levels.get(k,{}).get(path)
                if names[k] not in reverse.get(path, ()):
                    missing.add('missing prefab link '+path)
                elif local and (states[name]!='matches' or states[prefab.name]!='matches'):
                    guid = re.search(r'^guid: ([0-9a-f]{32})$',(root/(path+'.meta')).read_text(),re.M)
                    if not guid or f'm_Mesh: {{fileID: {local}, guid: {guid[1]}' not in prefab.read_text():
                        missing.add('changed native ID link '+path)
        historical = record.get('owner')
        historical_digest = evidence.get(historical)
        if historical and historical_digest is None and k in SCOUT_FITTINGS:
            # Report the retired source without making it a live input.
            historical_file = input_path(root,historical)
            if historical_file.is_file():
                historical_digest = sha(historical_file)
        rows[k] = dict(**author, historical_owner=historical,
            historical_source=bindings.state(historical,historical_digest) if historical else 'unrecorded',
            generator=previous if previous and previous.endswith(('.py','.cs')) else None,
            parent=parent, users=sorted(roles[k]), readers=sorted(set(readers)), native_state=states,
            recorded_materials=record.get('materials',[]), historical_mode=record.get('mode'), candidate_only=staged,
            sockets=[s for s in re.findall(r'^  m_Name: (.+)$',prefab.read_text(),re.M)
                     if s!=parent and '_LOD' not in s] if prefab.is_file() else [],
            catalogue=[d for d in catalogue['designs'] if d['key'] in roles[k]],
            native=native, metadata=metadata)
        if k in inactive:
            rows[k].update(inactive='Retained hand prop for removed background figures',
                           historical_users=inactive[k])
        if k in NATIVE['Tower']:
            # Equal GUIDs survived the staged export even though its contents changed.
            rows[k].update(candidate_status='divergent')
    for name,path in transient.items():
        rows[name] = dict(editable=path,readers=[path],sockets=[],catalogue=[],native={})
    for name in affected:
        if (root/name).is_file():
            evidence[name] = sha(input_path(root,name))
    if requested is not None:
        return discovery(bindings, requested, design, catalogue, rows, missing, sources)
    if not rows:
        missing.add('unknown reach '+source)
    return dict(source=source+separator+component, consumers=rows, dependencies=evidence, unknown=sorted(missing),
                review='full assembly required', mesh_export=(False if component or source.endswith(('.mat','.shader','.hlsl'))
                    else True if source.endswith(('.blend','.py')) else None))


def compare(prediction, rows):
    """Test all draws in a registered STOP workload. A missed binding disables narrowing."""
    observed, missing = set(), []
    material = Path(prediction['source'])
    require(material.suffix=='.mat','Use a material for the STOP binding comparison')
    count = 0
    for row in rows:
        for part in row['parts']:
            require(part['draw']==row['frame'], 'Stale draw '+part['path'])
            if material.stem not in part['materials']:
                continue
            count += 1
            match = re.fullmatch(r'(.+)_LOD(\d+)(?: \| .+)?',part['mesh'])
            key = match[1] if match else part['mesh']
            observed.add(key)
            predicted = prediction['consumers'].get(key)
            if (not predicted or (not match and predicted['native']) or
                    (match and (int(match[2])!=part['tier'] or
                                f'{key}_LOD{match[2]}.asset' not in predicted['native']))):
                missing.append(dict(frame=row['name'],path=part['path'],mesh=part['mesh']))
    return dict(matching_draws=count,observed=sorted(observed),misses=missing,
                unobserved=sorted(prediction['consumers'].keys()-observed),
                coverage='incomplete' if missing or not count else 'observed draws covered',
                verification='full assembly' if missing or not count or prediction['unknown'] else 'check unobserved uses')


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('source',help='Repository-relative file, for example Crossing/Tools/KitTransfer/Blender/Heavy.blend')
    p.add_argument('--stop',type=Path,help='Completed private STOP folder for a material')
    p.add_argument('--recording',type=Path)
    p.add_argument('--full',action='store_true',help='Include complete hashes and relationships')
    args = p.parse_args()
    require(bool(args.stop)==bool(args.recording),'Supply both STOP folder and recording')
    report = plan(ROOT,args.source)
    if args.source.startswith(MASTERS) or args.source in {
            BLENDER+family+ext for family in FAMILIES for ext in ('.json','.blend')}:
        path = str(Path(args.source).with_suffix('.blend'))
        if not any(row.get('editable')==path for row in report['consumers'].values()):
            reason = next((row['refusal'] for row in report['consumers'].values()
                           if row.get('expected_master')==path), 'No registered native group for '+path)
            raise ValueError(reason)
    if args.stop:
        report['stop'] = watch_stops.recheck(args.stop,sha(args.recording))
        rows = [json.loads(x) for x in (args.stop/'frames.jsonl').read_text().splitlines()]
        report['comparison'] = compare(report,rows)
    if not args.full:
        report['consumers'] = sorted(report['consumers'])
        report['unknown'] = len(report['unknown'])
        report['dependencies'] = len(report['dependencies'])
    print(json.dumps(report,indent=2,sort_keys=True))
    return 1 if report.get('comparison',{}).get('coverage')=='incomplete' else 0


if __name__=='__main__':
    try:
        sys.exit(main())
    except (ValueError,KeyError,OSError,TypeError) as exc:
        sys.exit('Full verification required. '+str(exc))
