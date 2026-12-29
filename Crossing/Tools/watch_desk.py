"""Check one native Watch repaint at each recorded live endpoint. No performance claim."""
import csv
import json
import math
from io import StringIO

import watch_stops as stops
from watch_stops import read, require, sha
from workspace import unique


def _rows(folder, name):
    return list(csv.DictReader(StringIO(read(folder / name).decode()), strict=True))


def _geometry(row, scene, desk):
    """Real display pixels and registered blockers can cover different areas."""
    import numpy as np
    width, height = scene.size
    changed = np.any(np.asarray(scene) != np.asarray(desk), axis=2)
    blocked = np.zeros_like(changed)
    boxes = row['blocks']
    require(type(boxes) is list and boxes and len(boxes) % 4 == 0, 'No live Watch controls')
    def bounds(rect):
        require(len(rect) == 4 and all(type(v) is int for v in rect), 'Nonpixel Watch bounds')
        x, y, w, h = rect
        require(0 <= x < x+w <= width and 0 <= y < y+h <= height, 'Watch control outside image')
        return x, y, x+w, y+h

    controls = [bounds(boxes[i:i+4]) for i in range(0, len(boxes), 4)]
    for x, y, right, bottom in controls:
        blocked[y:bottom, x:right] = True
    def painted(region, label):
        x, y, right, bottom = region
        area = changed[y:bottom, x:right]
        require(area[0].any() and area[-1].any() and area[:, 0].any() and area[:, -1].any(),
                f'Missing or clipped live Watch {label}')
    inset = bounds(row['inset'])
    x, y, right, bottom = inset
    require(x > width // 2 and blocked[y:bottom, x:right].all(), 'Unbound Watch minimap')
    painted(inset, 'minimap')
    # The widest side-by-side surfaces at each edge are the Live identity and
    # seat ledger above, viewpoint and play controls below. Derive their
    # actual pixels from the registered hits, independently check the ink.
    for label, group in [('header', [r for r in controls if r[3] <= height // 4]),
                         ('rail', [r for r in controls if r[1] >= 3 * height // 4 and r[2] < x])]:
        surfaces = max(((a, b) for a in group for b in group if a[2] <= b[0] and
                        a[1] == b[1] and a[3] == b[3]),
                       key=lambda pair: sum(r[2]-r[0] for r in pair), default=None)
        require(surfaces is not None, 'Missing Watch ' + label + ' surfaces')
        for rect in surfaces:
            painted(rect, label)
    require(0 < changed.sum() < changed.size and not changed[0, 0], 'Unmatched live Watch background')
    return dict(totalPixels=int(changed.size), paintedPixels=int(changed.sum()), blockedPixels=int(blocked.sum()),
                blockedUnchangedPixels=int((blocked & ~changed).sum()))


def _identity(row, cycle, tick, endpoint, polls, build, *, pov=0, fresh=False):
    require(polls and stops.integers(row, ('tick', 'cycle', 'poll', 'frame', 'contacts', 'events', 'applied',
                                          'pov', 'sight', 'control', 'width', 'height', 'calls', 'repaints',
                                          'sent', 'decisions')), 'Missing Watch poll or invalid desktop counters')
    # Full opening, west and east share one sealed tick. The first two
    # terminal polls must be immediately consecutive; the last allows pan.
    index=len(polls)-1
    if fresh and pov!=1:
        index=next((i for i,p in enumerate(polls) if p["tick"]==str(tick)),len(polls))+pov+1
    require(0<=index<len(polls), "Missing authorized desk sample")
    require(stops.survey_code(endpoint.get('surveyStamp')) == endpoint.get('board'),
            'Inconsistent live Watch survey')
    poll=polls[index]
    audience=pov==-1
    viewer=max(0,pov)
    expected = dict(cycle=cycle, tick=tick, poll=index, frame=int(poll['pollFrame']), build=build,
                    contacts=int(poll['contacts']), events=int(poll['events']), applied=int(endpoint['applied']),
                    board=endpoint['board'], surveyStamp=endpoint['surveyStamp'], rules=endpoint['rules'], pov=pov, sight=1<<viewer, control=1<<viewer,
                    width=1920, height=1080, calls=1, repaints=1, sent=0, decisions=0,
                    sheet='Watch', profile='Balanced', packet=endpoint['finalFingerprint'] if audience else
                    endpoint['seatHashes'].split('|')[viewer])
    require(endpoint['cycle'] == str(cycle) and endpoint['endTick'] == poll['tick'] == str(tick) and
            endpoint['pov'] == ('1' if fresh else '0') and endpoint['staged'] == 'False' and endpoint['controller'] == 'Watch' and
            row.get('audience') is audience and row.get('fog') is True and stops.valid_hash(row.get('packet')) and
            stops.event_serial(row.get('submission')) and row['submission'] > 0,
            'Wrong or unrestricted Watch report')
    for key, wanted in expected.items():
        require(row.get(key) == wanted, f'Watch desk {cycle} {key} expected {wanted}, got {row.get(key)}')
    require(row['distance'] > 0 and 0 < row['fov'] < 180 and math.isfinite(row['distance']) and
            all(math.isfinite(row['eye'][k]) for k in 'xyz') and
            math.isclose(sum(row['rotation'][k]**2 for k in 'xyzw'), 1, rel_tol=1e-5),
            'Missing live Watch camera pose')


def verify_live_desk(folder, cycles, warmup, ticks, *, fresh=False):
    """Called after the ordinary lifecycle, private packets and recording checks."""
    from PIL import Image
    frames = _rows(folder, 'frames.csv')
    endpoints = _rows(folder, 'ordinary.csv')
    build = read(folder / 'player.txt').decode().splitlines()[1]
    markers = [line for line in read(folder / 'unity.log').decode(errors='replace').splitlines()
               if line.startswith('LIVE DESK ')]
    require(len(endpoints)==cycles+1 and build and (not fresh or cycles==0), 'Incomplete live desk cycle evidence')
    plan=[(0,pov) for pov in (-1,0,1)] if fresh else [(i,0) for i in range(cycles+1)]
    require(len(markers)==len(plan), 'Missing or duplicate native HUD endpoint')
    results = []
    for shot,(cycle,pov) in enumerate(plan):
        endpoint=endpoints[cycle]
        data = read(folder / f'desk-{shot}.json')
        row = json.loads(data, object_pairs_hook=unique)
        polls = [p for p in frames if p['cycle'] == str(cycle)]
        _identity(row, cycle, ticks if cycle else warmup, endpoint, polls, build,pov=pov,fresh=fresh)
        require(sha(read(folder / f'cycle-{cycle}.rcm')) == endpoint['recordingSha256'],
                'Changed Watch recording')
        require(markers[shot] == ('LIVE DESK cycle={cycle} frame={frame} tick={tick} pov={pov} '
                                   'stamp={submission} packet={packet} scene={sceneSha256} '
                                   'desk={frameSha256}').format(**row), 'Unmatched native Watch repaint')
        size = (row['width'], row['height'])
        a, b = f'scene-{shot}', f'desk-{shot}'
        stops.decode(folder, dict(name=a, frameSha256=row['sceneSha256'],
                                  pixelsSha256=row['scenePixelsSha256']), size)
        stops.decode(folder, dict(name=b, frameSha256=row['frameSha256'], pixelsSha256=row['pixelsSha256']), size)
        with Image.open(folder / (a + '.png')) as scene, Image.open(folder / (b + '.png')) as desk:
            coverage = _geometry(row, scene, desk)
        results.append(dict(cycle=cycle, tick=row['tick'], pov=row['pov'], frame=row['frame'],
                            packet=row['packet'], submission=row['submission'], receiptSha256=sha(data),
                            sceneSha256=row['sceneSha256'], deskSha256=row['frameSha256'], **coverage))
    if fresh:
        require(results[0]["frame"]<results[1]["frame"]<results[2]["frame"] and
                len({r["packet"] for r in results})==len({r["deskSha256"] for r in results})==3 and
                results[1]["sceneSha256"]!=results[2]["sceneSha256"],
                "Repeated seat packet or stale HUD image")
    return results
