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
from KitTransfer.kit_editor import FAMILIES, KITS
from workspace import input_path, relative, require, sha
import watch_stops

ROOT = TOOLS.parents[1]
VALLEY = KITS.removesuffix('Kits/')
KIT_TOOLS = 'Crossing/Tools/KitTransfer/'
SCALE = 'Crossing/Rules/RidgeScale.json'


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


def owner(kit):
    for family, parts in FAMILIES.items():
        if kit in parts:
            return KIT_TOOLS+'Blender/'+family+'.blend'
    if kit in ('CourtArcade','CourtArcadeGlass'):
        return KIT_TOOLS+'Blender/market.py'
    if kit.startswith('CombatHeavy'):
        return KIT_TOOLS+'RidgeCombatGeometry.cs'
    if kit=='CutwaterGun':
        return KIT_TOOLS+'RidgeVesselGeometry.cs'


def plan(root, source):
    root = root.resolve()
    source, separator, component = source.partition('#')
    source = relative(source)
    require(not separator or (source==SCALE and component=='Lift-public/entrance'),
            'Only the verified shared public entrance selector is supported')
    require(input_path(root,source).is_file(), 'Missing source '+source)
    reverse, unresolved = references(root)
    kits = {p.stem.split('_LOD')[0] for p in (root/KITS).glob('*_LOD*.asset')}
    names = {k:KITS+k+'.prefab' for k in kits}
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
    for kit in kits:
        master = owner(kit)
        if master:
            reverse[master].add(names[kit])
        if kit.startswith('Heavy'):
            reverse['Crossing/Assets/Walkers/Resources/CrossingWalker.shader'].add(names[kit])
        if kit.startswith('CombatHeavy'):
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
    roles['CutwaterGun'].update(('CU-Tower','CU-Base'))
    for side in ('CU','FS'):
        roles['PublicLift'].update((side+'-Tower',side+'-Base'))
        roles['PublicLiftGlass'].update(roles['PublicLift'])
    if component:
        contract('Client/RidgeBuildingCabin',component,'source.name.StartsWith("PublicLift_LOD"')
        catalogue = json.loads((root/SCALE).read_text())
        anchor, = [item['anchor'] for item in catalogue['components'] if item['key']==component]
        require(anchor=='PublicLift','Unknown lift anchor')
        reverse[SCALE].update((names[anchor],names[anchor+'Glass']))
    affected = dependent(reverse,source)
    for name in affected:
        missing.update(unresolved.get(name,()))
    selected = {k for k in kits if names[k] in affected}
    if source.startswith(KITS) and '_LOD' in source:
        selected.add(Path(source).stem.split('_LOD')[0])
    catalogue = json.loads((root/SCALE).read_text())
    evidence[SCALE] = sha(root/SCALE)
    rows = {}
    for k in sorted(selected):
        prefab = input_path(root,names[k])
        files = list((root/KITS).glob(k+'_LOD*.asset'))
        if prefab.is_file():
            files.append(prefab)
        elif k not in FAMILIES['Heavy']:
            missing.add('missing prefab '+k)
        readers = sorted(p for p,s in code.items() if '"'+k+'"' in s)
        for name in readers:
            evidence[name] = sha(root/name)
        master = owner(k)
        if master:
            evidence[master] = sha(input_path(root,master))
        else:
            missing.add('unknown editable source '+k)
        rows[k] = dict(editable=master, readers=readers,
            sockets=[s for s in re.findall(r'^  m_Name: (.+)$',prefab.read_text(),re.M)
                     if s!=k and '_LOD' not in s] if prefab.is_file() else [],
            catalogue=[d for d in catalogue['designs'] if d['key'] in roles[k]],
            native={f.name:sha(input_path(root,f.relative_to(root).as_posix())) for f in files},
            metadata={f.name:sha(input_path(root,f.relative_to(root).as_posix()+'.meta')) for f in files})
    for name,path in transient.items():
        rows[name] = dict(editable=path,readers=[path],sockets=[],catalogue=[],native={})
    for name in affected:
        if (root/name).is_file():
            evidence[name] = sha(input_path(root,name))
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
