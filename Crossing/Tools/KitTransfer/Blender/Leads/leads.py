"""Export a game lead from Blender into private scratch without changing the game."""
import argparse
from compression import zstd
import json
from hashlib import sha256
from pathlib import Path
import subprocess
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
import background
import portable
sys.path.insert(0, str(background.ROOT / 'benchmark'))
import isolation
from rfm import decode, changes, require

RESOURCES = background.ROOT / 'Crossing/Assets/Resources/RidgeFilm'
SCRIPT = HERE / 'lead_blender.py'


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def clean_master(path):
    data = path.read_bytes()
    if data.startswith(b'\x28\xb5\x2f\xfd'):
        data = zstd.decompress(data)
    require(data.startswith(portable.HEADER) and not portable.PRIVATE.search(data) and
            not portable.ABSOLUTE.search(data), 'Use a portable Blender 5.3 game master (see portable.py)')


def blender(mode, source, destination, wait):
    master = None if mode == 'create' else source
    with background.command(SCRIPT, mode, source, destination, source=master) as cmd:
        with (destination.parent / (mode + '.log')).open('xb') as log:
            with isolation.slot('blender', wait, project=destination.parent):
                isolation.check('lead-preview')
                isolation.command(background.scheduled(cmd), timeout=180, check=True, stdout=log,
                                  stderr=subprocess.STDOUT)


def verify_edits(before, trial, name, wait):
    """Predict the scratch edits in Unity coordinates independently of Blender."""
    output = trial / (name + '.bytes')
    blender('export', trial / (name + '.blend'), output, wait)
    edited = decode(output.read_bytes())
    links = json.loads(output.with_suffix('.json').read_text())['links']
    changed = changes(before, edited, links)
    expected = decode(before.encode())
    key, paint = expected.materials[0]
    expected.materials[0] = (key, (*paint[:4], paint[4] + .01, paint[5]))
    owner = next(i for i in links if links.count(i) > 1)
    for i, part in enumerate(expected.parts):
        if links[i] == owner:
            part.geometry.samples = part.geometry.samples.copy()
            part.geometry.samples[0, :, 0] = part.geometry.samples[0, :, 0].astype('f8') - .000125
    obj = expected.parts[0]
    obj.poses = obj.poses.copy()
    frame = int(expected.frames > 1)
    obj.poses[frame, 1] = float(obj.poses[frame, 1]) + .000125
    if frame:
        vane = next(p.geometry for p in expected.parts if len(p.geometry.samples) > 1)
        vane.samples = vane.samples.copy()
        vane.samples[5, :, 1] = vane.samples[5, :, 1].astype('f8') + .000125
    require(edited.encode() == expected.encode(), f'Unexpected edit propagation: {changed}')
    return dict(changed=changed, affected_instances=links.count(owner), output=digest(output))


def run(args):
    output = args.out.resolve()
    require(args.out.is_absolute() and output.parent.is_dir() and not args.out.is_symlink() and
            not output.exists() and not output.is_relative_to(background.ROOT),
            'Use a fresh absolute directory outside the checkout with an existing parent')
    resource = RESOURCES / (args.name + '.bytes')
    master = (args.master or HERE / (args.name + '.blend')).absolute()
    require(not args.create or not (args.master or args.allow), 'Create only from the current game binary')
    require(not args.exercise or not args.allow, 'Exercise an unchanged master')
    inputs = [resource, Path(__file__).resolve(), SCRIPT, HERE / 'rfm.py', HERE.parents[2] / 'Atlas/mesh_policy.py',
              HERE.parents[2] / 'Atlas/retired-figures.json', Path(portable.__file__),
              Path(background.__file__), *isolation.SOURCES]
    if not args.create:
        require(master.name == args.name + '.blend' and master.is_file() and not master.is_symlink(),
                'Use a regular master with its original filename')
        inputs.append(master)
        clean_master(master)
    pins = {p.name: digest(p) for p in inputs}
    original = resource.read_bytes()
    before = decode(original)
    require(before.encode() == original, 'Unsupported game resource')
    isolation.preflight('blender')
    output.mkdir(mode=0o700)
    if args.create:
        master = output / (args.name + '.blend')
        blender('create', resource, master, args.wait)
        clean_master(master)
        inputs.append(master)
        pins[master.name] = digest(master)
    # Only the .blend and trusted code go to this new Blender process.
    candidate = output / resource.name
    blender('exercise' if args.exercise else 'export', master, candidate, args.wait)
    summary = json.loads(candidate.with_suffix('.json').read_text())
    require(summary['name'] == args.name, 'Unexpected scene')
    links = summary['links']
    result = candidate.read_bytes()
    after = decode(result)
    actual = changes(before, after, links)
    require(actual == sorted(args.allow), f'Expected {args.allow}, got {actual[:15]} ({len(actual)} changes)')
    require(bool(actual) == (result != original), 'Undeclared binary drift')
    edits = verify_edits(before, output / 'trial', args.name, args.wait) if args.exercise else None
    require({p.name: digest(p) for p in inputs} == pins, 'Changed input while queued or running')
    receipt = dict(name=args.name, blender=summary['blender'], inputs=pins, output=digest(candidate),
                   evaluated=summary.get('evaluated'),
                   identical=original == result, changed=actual, exercise=edits, parts=len(after.parts),
                   meshes=len(set(links)), poses=after.frames, materials=len(after.materials),
                   vertices=sum(len(p.geometry.samples[0]) for p in after.parts),
                   triangles=sum(len(f) for p in after.parts for _, f in p.geometry.groups),
                   gathered=[p.name for p in after.parts if len(p.geometry.samples) > 1])
    with (output / 'verified.json').open('x') as out:
        json.dump(receipt, out, indent=2)
    print(args.name, receipt['parts'], 'parts,', receipt['meshes'], 'linked meshes,',
          'identical bytes' if not actual else f'{len(actual)} declared changes', output / 'verified.json')


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('name', choices=['April', 'Lintel'])
    parser.add_argument('--out', required=True, type=Path, help='New scratch directory outside the checkout')
    parser.add_argument('--master', type=Path, help='Trusted edited copy of NAME.blend')
    parser.add_argument('--create', action='store_true', help='Recover a separate source from the game and verify it')
    parser.add_argument('--exercise', action='store_true', help='Also reopen and verify a separately edited copy')
    parser.add_argument('--allow', action='append', default=[], help='One exact FIELD=NAME change per occurrence')
    parser.add_argument('--wait', type=float, default=600)
    args = parser.parse_args()
    try:
        with isolation.producer('lead-export'):
            run(args)
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        raise SystemExit(f'{error}. Check {args.out} logs if created.') from error


if __name__ == '__main__':
    main()
