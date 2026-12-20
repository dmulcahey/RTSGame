"""Check a Blender skyline against its native levels, or stage explicit edits outside the checkout."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

import numpy as np

HERE = Path(__file__).resolve().parent
TOOLS = HERE.parents[1]
ROOT = TOOLS.parents[1]
sys.path[:0] = [str(HERE), str(TOOLS), str(ROOT/'benchmark')]
import background
import isolation
import lod
from kit_buffers import decode, native
from workspace import require, sha, unique

FOLDER = ROOT/'Crossing/Assets/Valley/Resources/Valley/Horizons'
SOURCE = FOLDER/'HorizonLod.json'


def pack(source, raw):
    """Keep the existing Unity native container, local ID and channel layout."""
    key = source.stem
    vertices, indices = decode(raw, key)
    values = np.frombuffer(vertices, np.dtype([('p', '<f4', 3), ('n', '<f4', 3),
                                               ('color', 'u1', 4), ('uv', '<f4', 4)]))
    order = np.frombuffer(indices, '<u2').reshape(-1, 3)
    points = values['p'].astype(np.float64)
    require(order.max() < len(values) and np.isfinite(points).all() and np.isfinite(values['uv']).all() and
            np.allclose(np.linalg.norm(values['n'], axis=1), 1, atol=.001) and
            not values['color'][:, 3].any(), key+' invalid position, normal, paint, UV or index')
    a, b, c = points[order].transpose(1, 0, 2)
    require(np.all(np.linalg.norm(np.cross(b-a, c-a), axis=1) > 1e-7), key+' degenerate face')
    low, high = points.min(axis=0), points.max(axis=0)
    text = source.read_text()
    counts = dict(indexCount=order.size, vertexCount=len(values), m_VertexCount=len(values),
                  m_DataSize=len(vertices), m_IndexBuffer=indices.hex(), _typelessdata=vertices.hex())
    for field, value in counts.items():
        text, n = re.subn(r'^( +'+field+r': )[^\n]+', lambda m: m[1]+str(value), text, flags=re.M)
        require(n == 1, key+' unexpected field '+field)
    for field, vector in [('m_Center', (high+low)*.5), ('m_Extent', (high-low)*.5+.001)]:
        value = '{'+', '.join(f'{axis}: {v:.9g}' for axis, v in zip('xyz', vector))+'}'
        text, n = re.subn(r'^( +'+field+r': )\{[^\n]+\}', lambda m: m[1]+value, text, flags=re.M)
        require(n == 2, key+' unexpected bounds')
    return text


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--master', type=Path, default=HERE/'HighCity.blend')
    parser.add_argument('--edit', action='append', default=[], help='Expected changed native key, repeat per level')
    parser.add_argument('--normals', choices=['auto', 'geometry', 'authored'], default='auto')
    args = parser.parse_args()
    out = args.out.resolve()
    require(out.parent.is_dir() and not out.is_relative_to(ROOT) and not out.exists() and
            not args.out.is_symlink(), 'Use fresh private output outside the checkout')
    source = args.master.resolve(strict=True)
    require(source.name == 'HighCity.blend', 'Use the named HighCity.blend source in a private edit directory')
    policy = lod.Catalogue(json.loads(SOURCE.read_bytes(), object_pairs_hook=unique))
    require(lod.read(ROOT).maximum == policy.maximum and
            all(policy.policy(name)['units'] == 'relative' for name in policy.kits),
            'Require the project LOD limit and relative thresholds')
    keys = [k for name in policy.kits for k in policy.keys(name)]
    require(set(keys) == {p.stem for p in FOLDER.glob('*.asset')} and len(keys) == len(set(keys)),
            'Missing or extra native horizons')
    require(len(set(args.edit)) == len(args.edit) and set(args.edit) <= set(keys), 'Unexpected or duplicate edit')
    files = [FOLDER/(k+'.asset') for k in keys]
    scripts = [Path(__file__).resolve(), HERE/'horizon_export.py', HERE/'kit_scene.py', HERE/'kit_levels.py',
               HERE/'kit_buffers.py', TOOLS/'lod.py', HERE/'background.py', TOOLS/'Atlas/mesh_policy.py',
               TOOLS/'Atlas/retired-figures.json']
    inputs = [source, SOURCE, ROOT/lod.SOURCE, *scripts, *files, *(p.with_suffix('.asset.meta') for p in files)]

    def snapshot():
        return {p.name: sha(p) for p in inputs}

    before = snapshot()
    originals = {p.stem: native(p) for p in files}
    isolation.preflight('blender')
    out.mkdir(mode=0o700)
    with background.command(HERE/'horizon_export.py', SOURCE, out, args.normals, source=source) as cmd:
        with isolation.slot('blender', 1200, project=out), (out/'blender.log').open('xb') as log:
            require(before == snapshot(), 'Changed inputs during scheduling')
            isolation.command(background.scheduled(cmd), cwd=out, stdout=log,
                              stderr=subprocess.STDOUT, check=True, timeout=240)
    proof = json.loads((out/'result.json').read_bytes(), object_pairs_hook=unique)
    require(list(proof) == list(policy.kits) and
            all(tuple(proof[k]['levels']) == policy.keys(k) for k in policy.kits) and
            set(keys) == {p.stem for p in out.glob('*.bin')}, 'Incomplete or unexpected export')
    outputs = {}
    changed = []
    for path in files:
        key = path.stem
        raw = (out/(key+'.bin')).read_bytes()
        destination = out/path.name
        destination.write_text(pack(path, raw))
        require(native(destination) == raw, 'Native round trip failed for '+key)
        outputs[destination.name] = sha(destination)
        if raw != originals[key] or before[path.name] != outputs[destination.name]:
            changed.append(key)
    require(set(args.edit) == set(changed), 'Expected '+str(args.edit)+', changed '+str(changed))
    require(snapshot() == before, 'Changed inputs during export')
    result = dict(inputs=before, outputs=outputs, districts=proof, changed=changed, normals=args.normals)
    (out/'receipt.json').write_text(json.dumps(result, indent=2))
    print('Verified', len(keys), 'native levels, changed', changed, out/'receipt.json')


if __name__ == '__main__':
    main()
