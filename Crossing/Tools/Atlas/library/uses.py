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
from KitTransfer.kit_editor import AUTHORS, FAMILIES, KITS, NATIVE, keys
from Atlas.library.masters import Bindings, LEVEL
from workspace import input_path, relative, require, sha
import watch_stops

ROOT = TOOLS.parents[1]
VALLEY = KITS.removesuffix('Kits/')
KIT_TOOLS = 'Crossing/Tools/KitTransfer/'
SCALE = 'Crossing/Rules/RidgeScale.json'
TRANSFER = {part:family for family, parts in (FAMILIES | NATIVE).items() for part in parts}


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
        text = input_path(root,name).read_text()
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
    if bindings.parents.get(kit):
        return bindings.record(kit)[1].get('owner')  # Never guess between multiple parents.
    if kit in NATIVE['Scout']:
        return KIT_TOOLS+AUTHORS['Scout']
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


def design_request(bindings, catalogue, requested):
    """A design, a native group, or an assembly. Never choose an arbitrary plate for a shared kit."""
    key = requested.casefold()
    for design in bindings.designs:
        if key == design.casefold():
            return design, None
    for row in catalogue['designs']:
        if key == row['key'].casefold() and row['key'] in bindings.measured:
            return row['key'], None
    for kit in bindings.parents.keys() | TRANSFER.keys():
        if key == kit.casefold():
            return None, {kit}
    for parent, record in bindings.masters.items():
        if key == parent.casefold():
            return None, {k for k, parents in bindings.parents.items() if parent in parents or
                          parents.intersection(record.get('nested', {}))}
    return None, None


def discovery(bindings, requested, design, catalogue, rows, missing):
    """Keep the first lookup compact. The source plan retains full dependency hashes."""
    result = dict(asset=requested, assembly='unverified', review='full assembly required',
                  kit_directory=KITS, consumers={},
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
    by_owner = defaultdict(list)
    for kit in bindings.parents.keys() | TRANSFER.keys():
        by_owner[owner(kit,bindings)].append(kit)
    for key, row in rows.items():
        summary = {k:row[k] for k in ('editable','source','users','readers','native_state','mode',
                    'recorded_materials','candidate_only','candidate_status','sockets') if row.get(k) or k=='editable'}
        if row['editable'] and len(by_owner[row['editable']]) > 1:
            result.setdefault('shared_sources', {})[row['editable']] = sorted(by_owner[row['editable']])
        if row['parent'] != key:
            summary['assembly'] = row['parent']
        if key in ('EastProduceStand','EastWeighBay'):
            summary['stock_history'] = KIT_TOOLS+'Editor/RidgeGoodsRefresh.cs'
        if key in TRANSFER:
            summary['transfer_family'] = TRANSFER[key]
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
    else:
        require(bindings.designs, 'Private Atlas reference map required for design discovery')
        design, only = design_request(bindings, catalogue, requested)
        if not design and not only:
            return None
    reverse, unresolved = references(root)
    levels = defaultdict(list)
    for path in (root/KITS).glob('*_LOD*.asset'):
        match = LEVEL.fullmatch(path.relative_to(root).as_posix())
        require(match, 'Unknown native level '+path.name)
        levels[match[1]].append(path)
    kits = set(levels) | set(bindings.parents)
    names = {k:bindings.record(k)[1].get('prefab', KITS+k+'.prefab') for k in kits}
    code = {p.relative_to(root).as_posix():p.read_text() for p in (root/'Crossing/Assets').rglob('*.cs')
            if p.resolve()==p}
    evidence, missing, roles = {}, set(), defaultdict(set)

    def contract(script, *terms):
        path = 'Crossing/Assets/'+script+'.cs'
        if not all(term in code.get(path,'') for term in terms):
            missing.add(path+' selection changed')
        else:
            evidence[path] = sha(root/path)

    # RidgeKit.Place replaces the serialized material. Direct prefab inversion
    # alone misses the lift windows and the market's runtime glazing override.
    contract('Valley/RidgeKit','renderer.sharedMaterial = material','RidgeGlass.PublicCar')
    contract('Valley/RidgeGlass','"PublicLiftGlass"','"Valley/RidgeGlass"','finish = Court')
    contract('Client/RidgeCompany','"Valley/Kits/Heavy"','kind == Hull.Patrol && side == Side.FarShore')
    contract('Client/RidgeCombatMount','"CombatHeavyCU"','"CombatHeavyFS"','"QuayReel"')
    contract('Client/RidgeVessels','"Cutwater"','key+"Gun"','key+"Glass"')
    battery = 'Client/RidgeBatteryDatum' if 'Crossing/Assets/Client/RidgeBatteryDatum.cs' in code else 'Client/RidgeBuildingFit'
    contract(battery,'"CutwaterGun"')
    # A source-selected finish also replaces Unity's default material on older
    # prefabs. Keep every literal match in scope, even if unseen in this view.
    transient = {}
    if source == VALLEY+'RidgeWorks.mat':
        contract('Client/RidgeIndustry','"Valley/RidgeWorks"', 'sharedMesh = slab','sharedMaterial = works')
        path = 'Crossing/Assets/Client/RidgeIndustry.cs'
        slab = re.search(r'slab = plate.Bake\("([^"]+)"\)',code.get(path,''))
        if slab:
            transient[slab[1]] = path
        else:
            missing.add('unknown generated slab')
        for path, text in code.items():
            for call in re.findall(r'RidgeKit\.Place\(([^;]+?[,]\s*works)\)',text):
                for name in re.findall(r'"([a-zA-Z0-9_]+)"',call):
                    if name in kits:
                        reverse[source].add(names[name])
                        evidence[path] = sha(root/path)
    measured = bindings.scale_users(catalogue)
    for kit in kits:
        master = owner(kit, bindings)
        if master:
            reverse[master].add(names[kit])
        for parent in bindings.parents.get(kit, ()):
            record = bindings.masters[parent]
            roles[kit].update(record.get('users', ()))
            roles[kit].update(measured[parent])
            if not master:
                # Include every possible use in the affected scope. Grant none ownership.
                reverse[record['owner']].add(names[kit])
                if record.get('prefab'):
                    reverse[record['prefab']].add(names[kit])
        if source == candidate(kit):
            reverse[source].add(names[kit])
            missing.add('staged alternative only '+kit)
        if kit.startswith(('Heavy','Walker')):
            reverse['Crossing/Assets/Walkers/Resources/CrossingWalker.shader'].add(names[kit])
        if kit.startswith('CombatHeavy') and 'QuayReel' in names:
            reverse[names['QuayReel']].add(names[kit])
        if kit in ('PublicLiftGlass','EastLiftGlass','CutwaterGlass'):
            reverse[VALLEY+'RidgeGlass.mat'].add(names[kit])
        if kit=='CourtArcadeGlass':
            reverse[VALLEY+'RidgeGlassCourt.mat'].add(names[kit])
    for kit in ('HeavyCU','HeavyFS','CombatHeavyCU','CombatHeavyFS'):
        roles[kit].add(kit[-2:]+'-Heavy')
    roles['HeavyFS'].add('FS-Patrol')
    for kit in ('Cutwater','CutwaterGlass','CutwaterGun'):
        roles[kit].add('CU-Cutter')
    roles['ScoutMountCU'].update(('CU-Scout','CU-Tower','CU-Signal'))
    roles['ScoutPaddleCU'].update(('CU-Tower','CU-Signal'))
    roles['ScoutFanFS'].add('FS-Signal')
    for gun, side in (('CutwaterGun','CU'), ('SundogGun','FS')):
        roles[gun].update((side+'-Tower',side+'-Base'))
    for side in ('CU','FS'):
        roles['PublicLift'].update((side+'-Tower',side+'-Base'))
        roles['PublicLiftGlass'].update(roles['PublicLift'])
    if component:
        contract('Client/RidgeBuildingCabin',component,'source.name.StartsWith("PublicLift_LOD"')
        anchor, = [item['anchor'] for item in catalogue['components'] if item['key']==component]
        require(anchor=='PublicLift','Unknown lift anchor')
        reverse[SCALE].update((names[anchor],names[anchor+'Glass']))
    affected = dependent(reverse,source)
    for name in affected:
        missing.update(unresolved.get(name,()))
    selected = only or ({k for k in roles if design in roles[k]} | {k for k in kits if names[k] in affected})
    for k in selected - kits:
        missing.add('missing native kit '+k)
    selected = selected & kits
    if source.startswith(KITS) and '_LOD' in source:
        selected.add(Path(source).stem.split('_LOD')[0])
    evidence[SCALE] = sha(root/SCALE)
    rows = {}
    for k in sorted(selected):
        prefab = input_path(root,names[k])
        parent, record = bindings.record(k)
        files = sorted(levels[k])
        if prefab.is_file():
            files.append(prefab)
        elif k not in FAMILIES['Heavy'] and k not in ('WalkerCU','WalkerFS'):
            missing.add('missing prefab '+k)
        readers = sorted(p for p,s in code.items() if '"'+parent+'"' in s or '"'+k+'_LOD"' in s)
        if k in FAMILIES['Heavy']:
            readers.append('Crossing/Assets/Client/RidgeCompany.cs')
        vessel = 'Crossing/Assets/Client/RidgeVessels.cs'
        attachment = re.fullmatch(r'(.+)(Glass|Gun|Ramp)', k)
        if attachment and all(term in code.get(vessel,'') for term in
                              (f'"{attachment[1]}"',f'key+"{attachment[2]}"')):
            readers.append(vessel)
        if not readers:
            missing.add('unresolved runtime selection '+parent)
        for name in set(readers):
            if name in code:
                evidence[name] = sha(root/name)
            else:
                missing.add('missing reader '+name)
        master = owner(k, bindings)
        staged = candidate(k)
        if staged and not input_path(root,staged).is_file():
            missing.add('missing staged alternative '+staged)
            staged = None
        if master and input_path(root,master).is_file():
            if master not in evidence:
                evidence[master] = sha(root/master)
            if k == 'ScoutMountCU' and 'case "ScoutMountCU"' not in (root/master).read_text():
                missing.add('unresolved author selection '+k)
        elif master:
            missing.add('missing editable source '+master)
        elif len(bindings.parents.get(k, ())) > 1:
            missing.add('ambiguous editable source '+k+' '+', '.join(sorted(bindings.parents[k])))
        else:
            missing.add('unknown editable source '+k)
        native, metadata = {}, {}
        for f in files:
            path = f.relative_to(root).as_posix()
            native[f.name] = sha(input_path(root,path))
            meta = input_path(root,path+'.meta')
            if meta.is_file():
                metadata[f.name] = sha(meta)
            else:
                missing.add('missing metadata '+path)
        states = {name:bindings.state(KITS+name, digest) for name, digest in native.items()}
        if not levels[k]:
            missing.add('missing native levels '+k)
        expected = set(bindings.levels.get(k, ()))
        if k in TRANSFER:
            expected.update(KITS+name+'.asset' for name in keys(TRANSFER[k]) if name.startswith(k+'_LOD'))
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
        rows[k] = dict(editable=master, source=bindings.state(master,evidence.get(master)) if master else 'unknown',
            parent=parent, users=sorted(roles[k]), readers=sorted(set(readers)), native_state=states,
            recorded_materials=record.get('materials',[]), mode=record.get('mode'), candidate_only=staged,
            sockets=[s for s in re.findall(r'^  m_Name: (.+)$',prefab.read_text(),re.M)
                     if s!=parent and '_LOD' not in s] if prefab.is_file() else [],
            catalogue=[d for d in catalogue['designs'] if d['key'] in roles[k]],
            native=native, metadata=metadata)
        if k in NATIVE['Tower']:
            # Equal GUIDs survived the staged export even though its contents changed.
            rows[k].update(candidate_status='divergent',
                mode='Edit the current native levels. Preserve their linked prefab. The C# candidate diverged in geometry, material streams and bounds.')
    for name,path in transient.items():
        rows[name] = dict(editable=path,readers=[path],sockets=[],catalogue=[],native={})
    for name in affected:
        if (root/name).is_file():
            evidence[name] = sha(input_path(root,name))
    if requested is not None:
        return discovery(bindings, requested, design, catalogue, rows, missing)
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
