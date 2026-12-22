"""Recover, verify and export editable Blender kit masters without touching player assets."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
TOOLS = HERE.parents[1]
ROOT = TOOLS.parents[1]
sys.path[:0] = [str(HERE), str(TOOLS), str(ROOT/'benchmark')]
import background
import isolation
import lod
import submissions
from Atlas import mesh_policy
from kit_buffers import WALKERS, decode, digest, native
from prefab import hierarchy
from workspace import input_path, require, sha, unique

KITS = ROOT/'Crossing/Assets/Valley/Resources/Valley/Kits'
MASTERS = HERE/'Masters'
ORIGINALS = {'HeavyCU', 'HeavyFS', 'Cutwater', 'CutwaterGlass'}


def identity(name, parent=None, mesh=None):
    return dict(id=name, name=name, parent=parent, mesh=mesh, position=[0, 0, 0],
                rotation=[0, 0, 0, 1], scale=[1, 1, 1])


def tree(name, policies):
    require(re.fullmatch('[A-Za-z][A-Za-z0-9_]*', name) and not mesh_policy.retired(name),
            'Invalid kit name '+name)
    require(name not in ORIGINALS | {'Heavy'}, 'Use the existing Heavy or Cutwater master')
    if name in WALKERS:
        # These resources have no prefab. The runtime poses the three levels directly.
        levels = policies.keys(name)
        return dict(nodes=[identity(name)]+[identity(k, name, k) for k in levels], bindings={
            k: dict(materials=[dict(name='WalkerPose')], lod=dict(level=i)) for i, k in enumerate(levels)})
    return hierarchy(KITS, name)


def inputs(name, keys):
    items = [k+'.asset' for k in keys]
    if name not in WALKERS:
        items.append(name+'.prefab')
    return {str((KITS/p).relative_to(ROOT)): sha(input_path(KITS, p))
            for p in sorted(items+[k+'.meta' for k in items])}


def setup(name, policies=None):
    policies = policies or lod.read()
    info = tree(name, policies)
    levels = sorted(info['bindings'])
    require(levels and not any(mesh_policy.retired(k, mesh=True) for k in levels), 'Empty or retired '+name)
    for part in {k.rsplit('_LOD', 1)[0] for k in levels}:
        profile = policies.policy(part)
        found = [key for key in levels if key.rsplit('_LOD', 1)[0] == part]
        require(tuple(found) == policies.keys(part), 'Wrong level inventory for '+part)
        for level, key in enumerate(found):
            group = info['bindings'][key]['lod']
            require(level == group['level'] and (name in WALKERS or
                    group['screenRelativeHeight'] == profile['thresholds'][level]),
                    'Stale LOD binding for '+key)
    if name in ('CombatPatrolCU', 'ScoutFanFS'):
        # A triangle reorder could attach a barrel face to the seat.
        fan = name == 'ScoutFanFS'
        for key in levels:
            tier = info['bindings'][key]['lod']['level']
            segment = policies.kits[name]['parts'][tier]
            start, end, total = segment['start'], segment['end'], segment['total']
            parts = {'Seat': [[0, start]]}
            if fan:
                parts.update(Arm=[[start, end]], Foil=[[end, total]])
                if segment.get('stop'):
                    axle, stop = segment['axle'], segment['stop']
                    parts.update(Axle=[[axle, stop]], Arm=[[start, axle], [stop, end]])
            else:
                parts['Tube'] = [[start, end]]
                parts['Seat'].append([end, total])
            info['bindings'][key]['parts'] = parts
    return dict(info, name=name, levels=levels, inputs=inputs(name, levels))


def inventory():
    names = sorted({p.stem for p in KITS.glob('*.prefab') if p.stem not in ORIGINALS} | set(WALKERS))
    policies = lod.read()
    plans = [setup(name, policies) for name in names]
    native_levels = {p.stem for p in KITS.glob('*.asset')}
    levels = [k for plan in plans for k in plan['levels']]
    kept = {k for part in ORIGINALS for k in policies.keys(part)}
    require(len(levels) == len(set(levels)) and not kept.intersection(levels)
            and set(levels) | kept == native_levels == {k for name in policies.kits for k in policies.keys(name)},
            'Missing, duplicate or unexpected native kit level')
    return plans


def master(plan, path):
    name = plan['name']
    require(path.name == name+'.blend' and path.is_absolute() and
            input_path(path.parent, path.name).is_file(), 'Expected an absolute '+name+'.blend input')
    plan.update(file=str(path), blend_sha256=sha(path))


def manifest(plan):
    return {k: plan[k] for k in ('name', 'inputs', 'levels', 'blend_sha256')} | {'version': 1}


def bind(plan, folder):
    master(plan, folder/(plan['name']+'.blend'))
    record = input_path(folder, plan['name']+'.json')
    require(json.loads(record.read_bytes(), object_pairs_hook=unique) == manifest(plan),
            plan['name']+' companion is stale')


def job(item):
    """One process-local Blender lease per private worker folder."""
    action, batch, work, normals = item
    src, out = work/'input', work/'result'
    work.mkdir()
    src.mkdir()
    out.mkdir()
    if action == 'extract':
        for plan in batch:
            for key in plan['levels']:
                (src/(key+'.bin')).write_bytes(native(KITS/(key+'.asset')))
    task = work/'batch.json'
    task.write_text(json.dumps(dict(assemblies=batch, action=action, out=str(out),
                                   input=str(src), normals=normals)))
    with background.command(HERE/'kit_scene.py', task) as cmd:
        with isolation.slot('blender', 1800, project=work):
            result = isolation.command(background.scheduled(cmd), timeout=900,
                                       stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    require(result.returncode == 0, 'Blender exited '+str(result.returncode)+'\n'+
            (result.stdout+result.stderr)[-2400:].decode('utf-8', errors='replace'))
    return out


def process(action, plans, scratch, jobs, normals):
    width = min(submissions.width(jobs, 'blender'), len(plans))
    groups = [[] for _ in range(width)]
    # Balance by serialized native size while retaining each entire assembly.
    weights = [0]*width
    def weight(plan):
        return sum((KITS/(k+'.asset')).stat().st_size for k in plan['levels'])
    for plan in sorted(plans, key=weight, reverse=True):
        i = weights.index(min(weights))
        groups[i].append(plan)
        weights[i] += weight(plan)
    items = [(action, g, scratch/(action+str(i)), normals) for i, g in enumerate(groups)]
    result = scratch/action
    result.mkdir()
    for index, folder in submissions.completed(job, items, width):
        keys = ({p['name']+'.blend' for p in groups[index]} if action == 'extract'
                else {key+'.bin' for p in groups[index] for key in p['levels']})
        require({p.name for p in folder.iterdir()} == keys, 'Missing, repeated or unexpected Blender output')
        for key in keys:
            input_path(folder, key).rename(result/key)
    return result


def prove(plan, bins, exact):
    require(sha(Path(plan['file'])) == plan['blend_sha256'] and
            inputs(plan['name'], plan['levels']) == plan['inputs'], 'Master or native inputs changed during export')
    files = {}
    for key in plan['levels']:
        blob = (bins/(key+'.bin')).read_bytes()
        decode(blob, key)
        if exact:
            require(blob == native(KITS/(key+'.asset')), key+' native stream mismatch')
        elif 'parts' in plan['bindings'][key]:
            original = native(KITS/(key+'.asset'))
            require(decode(blob, key)[1] == decode(original, key)[1],
                    key+' indices drive runtime movement. Review the part boundaries before changing topology.')
        files[key+'.bin'] = digest(blob)
    return dict(name=plan['name'], blend_sha256=plan['blend_sha256'], files=files)


def new_path(path):
    require(path.is_absolute() and path.parent.is_dir() and not path.exists()
            and not path.is_symlink() and path.resolve() == path and not path.is_relative_to(ROOT),
            'Use a fresh absolute destination outside the checkout with an existing parent')


def derive(args):
    """Draft an owned overlay. Only its new, privately seeded native levels may change."""
    import lod_stage
    import portable

    before = setup(args.name)
    bind(before, MASTERS)
    if args.master:
        master(before, args.master)
    plan = json.loads(args.plan.read_bytes(), object_pairs_hook=unique) if args.plan else {}
    require(not args.plan or set(plan) == {'profiles', 'generate'} and
            isinstance(plan['generate'], dict) and plan['profiles'], 'Supply profiles and generation settings')
    with tempfile.TemporaryDirectory(dir=args.out.parent, prefix='kit-tiers-') as tmp:
        tmp = Path(tmp)
        draft = tmp/'draft'
        draft.mkdir()
        if plan:
            new = lod_stage.extend(ROOT, draft, args.name, plan['profiles'])
            patch = new.pop('changes')
        else:
            new = {k: before[k] for k in ('nodes', 'bindings')}
            patch = {}
        pins = dict(before['inputs'])
        pins.update({k: r['after'] for k, r in patch.items() if k != lod.SOURCE})
        after = dict(new, name=args.name, levels=sorted(new['bindings']), previous=before, normals=args.normals,
                     inputs=pins, generate=plan.get('generate', {}))
        new_keys = set(after['levels'])-set(before['levels'])
        require(new_keys == after['generate'].keys(), 'Declare a generator for each additional tier only')
        built = job(('derive', [after], tmp/'build', 'authored'))
        source = draft/(args.name+'.blend')
        portable.clean(built/source.name, source)
        master(after, source)
        # Open the actual clean result, including original manual overrides, in a separate process.
        bins = job(('export', [after], tmp/'read', 'authored'))
        files, changed = {}, []
        for key in after['levels']:
            filename = key+'.bin'
            blob = (bins/filename).read_bytes()
            decode(blob, key)
            files[filename] = digest(blob)
            if key in new_keys:
                require(blob != native(draft/KITS.relative_to(ROOT)/(key+'.asset')), 'Unchanged draft '+key)
            elif blob != native(KITS/(key+'.asset')):
                require(args.master is not None, 'Earlier level changed unexpectedly '+key)
                if 'parts' in before['bindings'][key]:
                    original = native(KITS/(key+'.asset'))
                    require(decode(blob, key)[1] == decode(original, key)[1], 'Changed moving partition '+key)
                changed.append(key)
        require(sha(Path(before['file'])) == before['blend_sha256'] and
                inputs(args.name, before['levels']) == before['inputs'], 'Changed source while deriving tiers')
        bins.rename(draft/'bin')
        data = {'overlay.json':patch, args.name+'.json':manifest(after),
                'proof.json':dict(name=args.name, blend_sha256=after['blend_sha256'], files=files)}
        for filename, item in data.items():
            with (draft/filename).open('x') as f:
                json.dump(item, f, sort_keys=True, indent=2)
                f.write('\n')
        new_path(args.out)
        draft.rename(args.out)
        return dict(name=args.name, new=sorted(new_keys), changed=changed, levels=len(files),
                    blend_sha256=after['blend_sha256'], verification='Blender only. Reopen in Unity before adoption.')


def execute(args):
    new_path(args.out)
    if args.action == 'stage':
        import lod_stage
        return lod_stage.candidate(args)
    if args.action == 'derive':
        return derive(args)
    if args.proof:
        new_path(args.proof)
        require(args.out != args.proof, 'Use a separate proof file')
    if args.action == 'export':
        plans = [setup(args.name)]
        if args.master:
            master(plans[0], args.master)
        else:
            bind(plans[0], MASTERS)
    else:
        require(bool(args.names) != args.all and len(set(args.names)) == len(args.names),
                'Choose --all or distinct assembly names')
        plans = inventory() if args.all else [setup(k) for k in args.names]
        if args.action == 'verify':
            for plan in plans:
                bind(plan, args.masters)
            if args.all:
                expected = {p['name']+ext for p in plans for ext in ('.blend', '.json')}
                require(expected == {p.name for p in args.masters.iterdir()}, 'Unexpected master inventory')
    with tempfile.TemporaryDirectory(dir=args.out.parent, prefix='kit-author-') as tmp:
        scratch = Path(tmp)
        if args.action == 'extract':
            library = process('extract', plans, scratch, args.jobs, 'auto')
            for plan in plans:
                master(plan, library/(plan['name']+'.blend'))
        # A fresh process reads only Blender files and binding definitions.
        bins = process('export', plans, scratch, args.jobs, args.normals)
        proofs = [prove(p, bins, args.action != 'export') for p in plans]
        if args.action == 'export':
            report = proofs[0]
        else:
            report = dict(action=args.action, assemblies=len(plans), levels=sum(len(x['files']) for x in proofs),
                          exact=True, results=proofs, tools={p.name: sha(p) for p in
                          (HERE/k for k in ('kit_scene.py', 'kit_levels.py', 'kit_buffers.py', 'prefab.py',
                                           'portable.py', 'masters.py'))})
        if args.action == 'extract':
            for plan in plans:
                (library/(plan['name']+'.json')).write_text(json.dumps(manifest(plan), indent=2, sort_keys=True)+'\n')
        new_path(args.out)
        (library if args.action == 'extract' else bins).rename(args.out)
        if args.proof:
            with args.proof.open('x') as f:
                json.dump(report, f, indent=2, sort_keys=True)
                f.write('\n')
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    subs = parser.add_subparsers(dest='action', required=True)
    p = subs.add_parser('derive', help='Add lower levels or refresh generated levels without editing overrides.')
    p.add_argument('name')
    p.add_argument('--out', type=Path, required=True, help='New absolute private directory')
    p.add_argument('--plan', type=Path, help='Append levels using the named profiles and recipes')
    p.add_argument('--master', type=Path, help='Absolute edited copy, preserving the filename')
    p.add_argument('--normals', choices=('auto','authored','geometry'), default='auto',
                   help='Required for edited shapes. Geometry updates only changed surfaces.')
    p.set_defaults(proof=None)
    p = subs.add_parser('stage', help='Build a private candidate overlay from an independently reopened draft.')
    p.add_argument('name')
    p.add_argument('--draft', type=Path, required=True, help='Output of derive')
    p.add_argument('--reader', type=Path, required=True, help='Sealed copy used for reopen')
    p.add_argument('--reopened', type=Path, required=True, help='JSON result of transfer.py reopen')
    p.add_argument('--receipt', required=True, help='Receipt hash from the reviewed export')
    p.add_argument('--out', type=Path, required=True, help='New private destination for the final overlay')
    p.set_defaults(proof=None)
    for action, desc in (('extract', 'Recover into new private masters and compare decoded output.'),
                         ('verify', 'Reopen registered masters and compare with current native levels.'),
                         ('export', 'Export one selected editable master for the KitTransfer adapter.')):
        p = subs.add_parser(action, help=desc)
        p.add_argument('--out', type=Path, required=True, help='New absolute private destination')
        p.add_argument('--proof', type=Path, help='Save the export identity outside the checkout')
        p.set_defaults(normals='auto', jobs=1)
        if action == 'export':
            p.add_argument('name')
            p.add_argument('--master', type=Path, help='Absolute edited .blend copy, preserving its basename')
            p.add_argument('--normals', choices=('auto', 'authored', 'geometry'), default='auto')
        else:
            p.add_argument('names', nargs='*')
            p.add_argument('--all', action='store_true', help='All extracted assemblies, excluding Heavy and Cutwater')
            p.add_argument('--jobs', type=submissions.jobs, default=None)
            if action == 'verify':
                # An adopted edit may have a different shape from its extraction.
                # Compare the full-precision authored normals to Unity byte for byte.
                p.set_defaults(normals='authored')
                p.add_argument('--masters', type=Path, default=MASTERS)
    args = parser.parse_args()
    with isolation.producer('kit-master'):
        report = execute(args)
    if args.proof:
        report.pop('results', None)
    print(json.dumps(report, sort_keys=True))


if __name__ == '__main__':
    try:
        main()
    except (OSError, ValueError, TimeoutError) as exc:
        sys.exit(str(exc))
