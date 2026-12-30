"""Run in the project's isolated slot with the resolved Atlas host Python."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import time

import numpy as np
from PIL import Image
import background
from atlas_metrics import exclusions, polygon
from atlas_stage import comparison_catalogue, parse_inputs

ROOT = background.ROOT


def fit(config, size):
    """Bounded, roll-free perspective resection. Never use held-out points."""
    c = config['camera']
    items = [v for v in config['landmarks'].values() if v['role'] == 'fit']
    if len(items) < 4:
        raise ValueError('Need four independent points or use a locked camera')
    excluded = Image.new('1', size)
    for area in exclusions(config):
        polygon(excluded, area, 1)
    if any(excluded.getpixel(tuple(map(int, item['pixel']))) for item in items):
        raise ValueError('Excluded landmark used for fit')
    world = np.array([v['world'] for v in items])
    pixels = np.array([v['pixel'] for v in items])
    if len(np.unique(pixels,axis=0)) < 4 or np.linalg.matrix_rank(pixels-pixels.mean(axis=0)) < 2:
        raise ValueError('Duplicate or collinear image landmarks')
    if np.linalg.matrix_rank(world-world.mean(axis=0)) < 2:
        raise ValueError('Collinear fit points')
    w, h = size
    t = np.array(c['target'])
    x, y, z = c['eye']-t
    radius = np.linalg.norm([x, y, z])
    start = np.array([np.arctan2(y, x), np.arcsin(z/radius), 0., *c.get('shift',[0.,0.])])
    limit = np.array([.24, .16, .42, .25, .25])

    def pose(p):
        a, b, zoom, sx, sy = p
        back = np.array([np.cos(a)*np.cos(b), np.sin(a)*np.cos(b), np.sin(b)])
        right = np.array([-np.sin(a), np.cos(a), 0])
        eye = t+back*radius*np.exp(zoom)
        local = (world-eye) @ np.stack([right, -np.cross(back,right), -back]).T
        if np.min(local[:,2]) <= 0:
            raise ValueError('Landmarks behind the eye')
        pred = [w*(.5-sx), h*.5+sy*w] + w*c['lens']/36 * local[:,:2]/local[:,2:]
        return eye, pred

    def residual(p):
        return np.r_[(pose(p)[1]-pixels).ravel(), (p-start)/limit*w*.022]

    p = start.copy()
    for _ in range(24):
        r = residual(p)
        jac = np.column_stack([(residual(p+d)-r)/1e-6 for d in np.eye(5)*1e-6])
        step = np.linalg.lstsq(jac, -r, rcond=None)[0]
        candidate = np.clip(p+step, start-limit, start+limit)
        if np.linalg.norm(residual(candidate)) >= np.linalg.norm(r):
            break
        p = candidate
    return dict(c, eye=pose(p)[0].tolist(), shift=p[3:].tolist(),
                bound_hit=bool(np.any(abs(p-start) >= limit-.0001)),
                fit_rms_px=float(np.sqrt(((pose(p)[1]-pixels)**2).sum()/len(items))))


def options(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('config', type=Path)
    parser.add_argument('stage', type=Path)
    parser.add_argument('out', type=Path)
    parser.add_argument('--blender', help='Override the project Blender executable')
    parser.add_argument('--lod', type=int, default=0, help='Primary kit level, starting at 0')
    parser.add_argument('--stage-inputs', help=argparse.SUPPRESS)
    parser.add_argument('--fit', action='store_true')
    parser.add_argument('--camera', type=Path, help='Lock to an earlier camera.json')
    parser.add_argument('--quick', action='store_true', help='Matched view only')
    parser.add_argument('--previous', type=Path, help='Earlier comparison directory under the same camera')
    args = parser.parse_args(argv)
    if args.camera and args.fit:
        parser.error('Choose fitting or a saved camera')
    try:
        args.standalone = args.stage_inputs is None
        requested = None if args.standalone else parse_inputs(args.stage_inputs)
        book, args.stage_inputs = comparison_catalogue(ROOT, requested)
        book.comparison_level(args.lod)
    except (OSError, ValueError) as error:
        parser.error(str(error))
    return args


def main():
    args = options()
    start = time.monotonic()
    root = ROOT
    out = args.out.resolve()
    out.mkdir(parents=True, exist_ok=False)
    config = json.loads(args.config.read_text())
    plate = root / config['plate']
    digest = hashlib.sha256(plate.read_bytes()).hexdigest()
    if config.get('sha256',digest) != digest:
        raise ValueError('Reference changed')
    with Image.open(plate) as image:
        size = image.size
        image.convert('RGB').save(out/'original.png')
    camera = config['camera']
    if args.fit:
        camera = fit(config,size)
    elif args.camera:
        camera = json.loads(args.camera.read_text())
    if args.camera:
        camera = {k:v for k,v in camera.items() if k != 'fit_rms_px'}
        config['locked_camera'] = str(args.camera)
    if camera.get('bound_hit'):
        config['confidence'] = 'low'
    # Preserve the requested pose and registration, including all uncertainties.
    inputs = args.stage_inputs
    if args.standalone:
        stage = args.stage.resolve(strict=True)
        inputs[str(stage)] = hashlib.sha256(stage.read_bytes()).hexdigest()
    else:
        stage = Path(os.path.abspath(args.stage))
        if str(stage) not in inputs:
            raise ValueError(f'Undeclared Atlas stage code {stage}')
    config['stage_sha256'] = inputs[str(stage)]
    config.update(sha256=digest, lod=args.lod, size=size, quick=args.quick)
    for name, data in [('config', config), ('camera', camera)]:
        (out/(name+'.json')).write_text(json.dumps(data,indent=2))
    from atlas_components import validate
    validate(config.get('components',{}), size)
    if args.previous:
        from atlas_component_report import check_previous
        check_previous(config, camera, args.previous)
    with background.command(Path(__file__).with_name('atlas_render.py').resolve(),
                            root, stage, out, json.dumps(inputs,separators=(',',':')), binary=args.blender) as command:
        with (out/'render.log').open('w') as log:
            result = subprocess.run(command, stdout=log, stderr=subprocess.STDOUT)
            if result.returncode:
                raise SystemExit(result.returncode)
    projected = json.loads((out/'projected.json').read_text())
    errors = [np.linalg.norm(np.subtract(projected[k],v['pixel'])) for k,v in config['landmarks'].items()
              if v['role']=='fit' and k in projected]
    if errors:
        measured = float(np.linalg.norm(errors)/np.sqrt(len(errors)))
        if args.fit and abs(camera['fit_rms_px']-measured) > .05:
            raise ValueError('Estimated and rendered camera projections disagree')
        camera['actual_anchor_rms_px'] = measured
        (out/'camera.json').write_text(json.dumps(camera,indent=2))
    from atlas_metrics import score
    score(out)
    from atlas_view import write_view
    write_view(out)
    if config.get('components'):
        active = json.loads((out/'preflight.json').read_text())['component_selectors']
        config['components'] = {key: config['components'][key] for key in active}
    if config.get('components'):
        from atlas_component_report import report
        report(out, config, args.previous)
    (out/'elapsed.txt').write_text(f'{time.monotonic()-start:.3f} seconds including Blender and analysis\n')
    print(out, (out/'summary.txt').read_text())


if __name__ == '__main__':
    main()
