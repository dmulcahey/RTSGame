"""Audit frame association or replay the Heavy flat-bridge contact regression.

frames accepts the inspector's atlas-frames.jsonl or the two-actor NATURALHEAVY
fixture log. motion accepts atlas-motion.jsonl with sibling atlas-submissions.jsonl,
or that fixture log and --geometry pointing at matching
exported .bin files. Archive adapters use the fixture's original units and pose
conventions. All distances reported in metres. This is a technical diagnostic.
"""
import argparse
import cmath
import gzip
import hashlib
import json
import math
from pathlib import Path
import re
import struct
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mesh_policy import leaked_renderer


def require(condition, message):
    if not condition:
        raise ValueError(message)


def fields(line):
    pairs = re.findall(r'(\w+)=(\([^)]*\)|\S+)', line)
    result = dict(pairs)
    require(len(pairs) == len(result), 'duplicate log field')
    return result


def frame_error(row):
    frame = row['frame']
    if type(frame) is not int or frame < 0 or frame != row.get('lastDraw') or frame != row.get('readback'):
        return 'draw/readback mismatch'
    if row['renders'] != 1:
        return 'ambiguous camera submission'
    return None


def inspector_frames(rows, cases=None):
    """Match only observed draws. Report missing visibility separately."""
    problems, coverage = [], []
    seen, planned = set(), {}
    if cases is not None:
        for case in cases:
            identity = case['asset'], case['name']
            require(identity not in planned, 'duplicate planned case')
            planned[identity] = case
    for row in rows:
        key = (row['asset'], row['name'], row['view'], row['frame'])
        require(key[:2] not in seen, f'duplicate case {key}')
        seen.add(key[:2])
        if cases is not None:
            case = planned.pop(key[:2], None)
            if not case or case['view'] != row['view'] or case.get('forced', -1) != row['forced']:
                problems.append([key, 'wrong capture or forced tier for plan'])
        reason = frame_error(row)
        forced = row['forced']
        require(type(forced) is int and forced >= -1, 'invalid forced tier')
        groups, draws, hidden = {}, 0, []
        for renderer in row['renderers']:
            if leaked_renderer(renderer):
                problems.append([key, 'retired display figure', renderer['path']])
            draw = renderer['draw']
            if draw == -1:
                if renderer['active']:
                    hidden.append(renderer['path'])
                continue
            draws += 1
            if not renderer['active'] or draw != row['frame']:
                reason = 'renderer draw mismatch'
            group, tier = renderer['group'], renderer['tier']
            if group:
                levels = renderer['levels']
                if not 0 <= tier < levels or groups.setdefault(group, tier) != tier:
                    reason = 'invalid or mixed group tiers'
                if forced >= 0 and tier != min(forced, levels - 1):
                    reason = 'forced tier mismatch'
        if reason or not draws:
            problems.append([key, reason or 'no observed draw'])
        coverage.append(dict(key=key, draws=draws, groups=groups, active_without_draw=hidden))
    require(seen, 'empty frame inventory')
    problems.extend([key, 'missing planned capture'] for key in sorted(planned))
    return dict(records=len(seen), problems=problems, coverage=coverage)


ACTORS = {'charge0': 'FS', 'charge1': 'CU'}
# Immutable NATURALHEAVY recording only. A current kit's policy cannot
# retroactively change this archived fixture. Use lod_views.py for new work.
NATURALHEAVY_FIXTURE_LEVELS = (0, 1, 2)


def anchors(lines):
    result = {}
    for line in lines:
        match = re.match(r'ATLASHEAVY (charge[01])-atlas-lit ', line)
        if match:
            key = match[1]
            require(key not in result, 'duplicate plate actor')
            result[key] = fields(line)
    require(result.keys() == ACTORS.keys(), 'missing Heavy plate actor')
    require(len({int(a['id']) for a in result.values()}) == 2, 'actor identity collision')
    return result


def natural_frames(lines):
    actors = anchors(lines)
    expected = {f'{actor}-{view}-{distance}' for actor in actors
                for view in ('full', 'reverse', 'lane90', 'lane75', 'restored')
                for distance in (38, 16, 3, 6)}
    problems, frames = [], set()
    for line in lines:
        if not line.startswith('NATURALHEAVY '):
            continue
        _, name, text = line.split(maxsplit=2)
        require(name in expected, f'unexpected or duplicate {name}')
        expected.remove(name)
        key = name.split('-')[0]
        anchor, row = actors[key], fields(text)
        for field in ('frame', 'lastDraw', 'renders', 'readback', 'tier'):
            row[field] = int(row.get(field, -1))
        reason = frame_error(row)
        if row['frame'] in frames:
            reason = 'duplicate frame'
        frames.add(row['frame'])
        if row['actor'] != anchor['id'] or row['tick'] != anchor['tick']:
            reason = 'actor or tick mismatch'
        if not reason and (row['tier'] not in NATURALHEAVY_FIXTURE_LEVELS or
                           row['mesh'] != f"Heavy{ACTORS[key]}_LOD{row['tier']}"):
            reason = 'tier/mesh mismatch'
        if reason:
            problems.append([name, reason])
    problems.extend([name, 'missing observation'] for name in sorted(expected))
    return dict(records=40-len(expected), problems=problems)


# Captured Heavy fixture. The two-axis complex plane uses x + iz in Unity.
SCALE = .75
CYCLE = .40 * SCALE
LIFT = .05 * SCALE


def soles(directory, side):
    raw = (directory / f'Heavy{side}_LOD0.bin').read_bytes()
    count, indices = struct.unpack_from('<ii', raw)
    require(count > 0 and indices > 0 and len(raw) == 8 + 88*count + 2*indices, 'invalid Heavy export')
    groups = {1: set(), -1: set()}
    legs = set()
    for v in struct.iter_unpack('<22f', raw[8:8+88*count]):
        if v[10] == 4 and abs(v[1]) < 1e-6:
            require(all(math.isfinite(q) for q in v), 'invalid sole')
            legs.add((v[11], v[12]))
            groups[v[11]*v[12]].add(SCALE*complex(v[0], v[2]))
    require(legs == {(f,s) for f in (-1,1) for s in (-1,1)}, 'missing foot')
    return groups, hashlib.sha256(raw).hexdigest()


def vector(row, key, size):
    values = tuple(map(float, row[key].strip('()').split(',')))
    require(len(values) == size and all(map(math.isfinite, values)), f'invalid {key}')
    return values


def contact(row, serial, vertices):
    x, _, z = vector(row, 'xyz', 3)
    yaw, travel, weight = (float(row[k]) for k in ('yaw', 'travel', 'weight'))
    require(math.isfinite(yaw) and math.isfinite(travel) and 0 <= weight <= 1, 'invalid pose')
    p, r = complex(x,z), cmath.exp(-1j*math.radians(yaw))
    active, lift, feet = None, 0, {}
    if 'plane' in row:
        u, v, sine, signed = vector(row, 'plane', 4)
        require(abs(sine) <= 1 and 1 <= abs(signed) <= 2, 'invalid support')
        active = 1 if signed > 0 else -1
        lift = LIFT*(abs(signed)-1)
        # First correction mirrored support. Its successor retargets the swing.
        swing = vector(row, 'swing', 4) if 'swing' in row else (-u,-v,-sine,0)
        require(abs(swing[2]) <= 1, 'invalid swing')
    for d, points in vertices.items():
        if active is None:
            phase = (travel/CYCLE + serial*.618034 + (.5 if d < 0 else 0)) % 1
            if weight and phase > .5:
                continue
            shift, turn = 1j*CYCLE*(.25-phase)*weight, 1
        else:
            if d != active and lift > .0001:
                continue
            a, b, s = (u,v,sine) if d == active else swing[:3]
            shift, turn = SCALE*complex(a,b), complex(math.sqrt(1-s*s),s)
        feet[d] = [p+r*(shift+point*turn) for point in points]
    return active, lift, feet


def motion(lines, geometry, tolerance):
    require(math.isfinite(tolerance) and tolerance >= 0, 'invalid drift tolerance')
    actors = anchors(lines)
    every = any(line.startswith(('EVERYMARCH ', 'EVERYFACE ')) for line in lines)
    modes = ('EVERYMARCH', 'EVERYFACE') if every else ('HEAVYGAIT', 'FACEQA')
    tracks = {(a,m): [] for a in actors for m in modes}
    for line in lines:
        if line.startswith(tuple(m+' ' for m in modes)):
            tag, actor, text = line.split(maxsplit=2)
            tracks[actor,tag].append(fields(text))
    problems, results, hashes = [], {}, {}
    if not every:
        problems.append('incomplete cadence (alternate frames)')
    for actor, side in ACTORS.items():
        vertices, hashes[side] = soles(geometry, side)
        identity = actors[actor]['id']
        previous = {}
        support = frame = schema = None
        swaps = 0
        accumulated = {-1: 0., 1: 0.}
        for tag, length in zip(modes, (44,32)):
            rows = tracks[actor,tag]
            name = side + '/' + tag
            require(len(rows) == length*(2 if every else 1), 'incomplete '+name)
            # Fixture requires a real march followed by a stationary about-face.
            start = vector(rows[0],'xyz',3)
            turn = max(abs(math.remainder(float(r['yaw'])-float(rows[0]['yaw']),360)) for r in rows)
            travel = max(math.dist(start,vector(r,'xyz',3)) for r in rows)
            if tag == modes[1] and (travel > .001 or turn < 165):
                problems.append(name+' incomplete stationary turn')
            if tag == modes[0] and travel < CYCLE:
                problems.append(name+' insufficient march')
            peak = path = grazing = lift = 0.
            stable = multi = transfers = 0
            for index, row in enumerate(rows):
                current = int(row['frame'])
                require(not every or 'id' in row, 'missing actor')
                require(int(row['sample']) == index and row.get('id', identity) == identity, 'wrong sample or actor')
                require(frame is None or current-frame == (1 if every else 2), 'missing or repeated frame')
                frame = current
                present = ('plane' in row, 'swaps' in row, 'swing' in row)
                require(present[0] == present[1] and (not every or all(present)), 'incomplete plane')
                require(schema is None or schema == present, 'changed controller')
                schema = present
                active, lift, feet = contact(row, int(identity)-1, vertices)
                total = int(row.get('swaps', 0))
                delta = total - swaps
                require(delta >= 0 and (support is None or active == support*(-1)**delta), 'support parity')
                transfers += delta
                swaps = total
                multi += int(delta > 1)
                for diagonal in vertices:
                    if diagonal not in previous or diagonal not in feet:
                        accumulated[diagonal] = 0
                        continue
                    shift = max(abs(a-b) for a,b in zip(previous[diagonal], feet[diagonal]))
                    if active is None or (not delta and diagonal == active):
                        peak = max(peak, shift)
                        accumulated[diagonal] += shift
                        path = max(path, accumulated[diagonal])
                        stable += 1
                    else:
                        grazing = max(grazing, shift)
                        accumulated[diagonal] = 0
                support, previous = active, feet
            if peak > tolerance:
                problems.append(name+' planted drift')
            if multi:
                problems.append(name+' repeated transfers')
            if not stable or lift > .0001 or (every and not transfers):
                problems.append(name+' missing support, recovery or transfers')
            results[name] = dict(samples=len(rows), max_root_m=travel, max_turn_degrees=turn,
                                 retained_support_intervals=stable,
                                 peak_drift_m=peak, max_stance_path_bound_m=path,
                                 boundary_motion_m=grazing, transfers=transfers,
                                 multiple_transfer_intervals=multi, settled_lift_m=lift)
    return dict(records=sum(map(len, tracks.values())), problems=problems, motion=results,
                geometry_sha256=hashes, drift_limit_m=tolerance)


def numbers(values, n):
    require(len(values) == n and all(type(v) in (int, float) and math.isfinite(v) for v in values),
            f'expected {n} finite numbers')
    return values


def check_planes(bounds, planes, outside):
    """Test the most positive AABB corner against each inward-facing plane."""
    b = numbers(bounds, 6)
    require(all(b[i] <= b[i+3] for i in range(3)), 'inverted bounds')
    margins = []
    for k in range(0, 24, 4):
        plane = planes[k:k+4]
        margins.append(plane[3] + sum(a*b[i+3 if a >= 0 else i] for i,a in enumerate(plane[:3])))
    # Unity plane and matrix serialization use float32. Near a plane the sign
    # alone cannot establish a discrepancy. Preserve ambiguous cases separately.
    eps = max(1, *map(abs, b), *map(abs, planes))*1e-6
    d = min(margins)
    if abs(d) <= eps:
        return 'boundary'
    return 'match' if (d < 0) == outside else 'mismatch'


def trajectories(path):
    """Associate each active instance with the actual submitted camera frames."""
    expected, seen, shots, stats = set(), set(), {}, {}
    empty, checks, uncertain, hidden = 0, 0, 0, 0
    issues = []
    with path.with_name('atlas-submissions.jsonl').open() as submissions:
        last = -1
        for line in submissions:
            row = json.loads(line)
            frame, ids = row['frame'], row['instances']
            require(type(frame) is int and frame > last, 'nonmonotonic submission')
            require(all(type(i) is int for i in ids) and len(set(ids)) == len(ids),
                    'invalid submitted instance inventory')
            planes = numbers(row['planes'], 24)
            require(all(math.hypot(*planes[k:k+3]) > 0 for k in range(0,24,4)), 'invalid plane')
            expected.update((frame,i) for i in ids)
            shots[frame] = planes
            empty += not ids
            last = frame
    require(expected, 'no active submissions')
    with path.open() as motion_file:
        last = -1
        for line in motion_file:
            row = json.loads(line)
            frame, instance, kit = row['frame'], row['instance'], row['kit']
            require(type(frame) is int and type(instance) is int and frame >= last, 'nonmonotonic motion')
            key = frame, instance
            require(key not in seen, 'duplicate motion')
            seen.add(key)
            last = frame
            if key not in expected:
                issues.append([key, 'unscheduled instance'])
                continue
            numbers(row['matrix'],12)
            require(isinstance(kit,str) and kit, 'missing kit')
            stat = stats.setdefault(kit,dict(records=0, outside=0, child_bounds=0))
            stat['records'] += 1
            # A hierarchy may be active with all children suppressed by visibility.
            hidden += not row['children']
            for part in row['children']:
                numbers(part['matrix'],12)
                require(type(part['outside']) is bool, 'invalid culling flag')
                status = check_planes(part['bounds'], shots[frame], part['outside'])
                stat['outside'] += part['outside']
                stat['child_bounds'] += 1
                checks += 1
                uncertain += status == 'boundary'
                if status == 'mismatch':
                    issues.append([key, part['path'], 'frustum classification mismatch'])
    issues.extend([key, 'missing active instance'] for key in sorted(expected-seen))
    if not checks:
        issues.append('no observed child bounds')
    return dict(submissions=len(shots), empty_submissions=empty, records=len(seen),
                hidden_hierarchies=hidden, child_bounds=checks, near_plane_cases=uncertain,
                kits=stats, problems=issues)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode', choices=('frames','motion'))
    parser.add_argument('capture', type=Path)
    parser.add_argument('--geometry', type=Path)
    parser.add_argument('--drift-limit-m', type=float, default=.00001,
                        help='Heavy regression diagnostic only, default 0.01 mm')
    args = parser.parse_args()
    try:
        if args.mode == 'motion' and args.capture.suffix == '.jsonl':
            result = trajectories(args.capture)
        else:
            with (gzip.open if args.capture.suffix == '.gz' else open)(args.capture, 'rt') as stream:
                lines = stream.readlines()
            result = audit(args, lines)
        result['status'] = 'hold' if result['problems'] else 'pass'
        print(json.dumps(result, indent=2, allow_nan=False))
        return int(bool(result['problems']))
    except (OSError, ValueError, KeyError, IndexError, TypeError, OverflowError, struct.error) as exc:
        print(json.dumps(dict(status='unverified', error=str(exc))))
        return 2


def audit(args, lines):
    if args.mode == 'motion':
        require(args.geometry, '--geometry required for motion')
        return motion(lines, args.geometry, args.drift_limit_m)
    if '.jsonl' in args.capture.suffixes:
        plan = args.capture.with_name('atlas-plan.json')
        cases = json.loads(plan.read_text())['cases'] if plan.exists() else None
        return inspector_frames([json.loads(line) for line in lines], cases)
    return natural_frames(lines)


if __name__ == '__main__':
    raise SystemExit(main())
