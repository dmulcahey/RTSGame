"""Trace the first different submission before comparing settled Watch pixels."""
from io import BytesIO
import gzip
import json
from math import isfinite

from watch_stops import SIZE, read, require, sha, valid_hash
from workspace import unique
from feature_evidence import InvalidExperiment

# Distinguish the pre-mask scene and camera state from the scaler output.
# A matched final PNG cannot hide a divergent reset or intermediate image.
INPUTS = ('arm', 'opaque', 'requested', 'produced', 'pov', 'tick', 'submitted',
          'reset', 'packet', 'worldToCamera', 'projection', 'inputW', 'inputH',
          'outputW', 'outputH', 'depth', 'formats', 'reversed', 'jitterX', 'jitterY',
          'exposureTexture', 'postExposure', 'tonemap', 'hdrInput',
          'mapping', 'source', 'scale', 'componentMax', 'threshold', 'reactiveThreshold',
          'reactiveBinaryValue', 'preEffectsSha', 'opaqueSha', 'prePostSha', 'alphaCopySha', 'maskSha',
          'velocitySha', 'depthSha')
OUTPUTS = ('resolvedSha', 'realSha', 'interpolationSourceSha', 'eventState',
           'candidateLinearSha', 'candidateSha')


def check_exposure(row):
    # URP 17.7 UpscalerPostProcessPass leaves this metadata untouched.
    # The first UpscalingIO has a zero-initialized float. Reset assigns 1.
    # MetalFXTemporalUpscaler dispatches neither this field nor an exposure
    # texture. Keep its raw lifecycle explicit, and compare all consumed
    # inputs, including the pre-post color plane and actual post exposure.
    if row['arm'] in ('temporal', 'combined'):
        require(row['exposureTexture'] is False and (row['preExposure'] == 1 or
                row['sequence'] == 1 and row['reset'] and row['preExposure'] == 0),
                f"Unexpected URP exposure metadata at submission {row['sequence']}")


def differences(left, right):
    if not left or len(left) != len(right):
        raise InvalidExperiment('invalid comparison', 'Different or missing MetalFX submission counts')
    result = []
    for a, b in zip(left, right):
        check_exposure(a)
        check_exposure(b)
        inputs = [key for key in INPUTS if a.get(key) != b.get(key)]
        outputs = [key for key in OUTPUTS if a.get(key) != b.get(key)]
        if inputs or outputs:
            result.append(dict(pair=[a['sequence'], b['sequence']], inputs=inputs, outputs=outputs))
    return result


def exact(left, right):
    mismatch = differences(left, right)
    if mismatch:
        first = mismatch[0]
        a, b = first['pair']
        detail = ', '.join(first['inputs'] + first['outputs'])
        category = 'invalid comparison' if first['inputs'] else 'correctness failure'
        raise InvalidExperiment(category, f'MetalFX first difference at submissions {a}/{b} in {detail}')


def rgb(folder, row, kind='real'):
    from PIL import Image
    with Image.open(BytesIO(read(folder/f"{row['sequence']:04d}-{kind}.png"))) as im:
        require(im.format == 'PNG' and im.mode == 'RGB' and im.size == (row['outputW'], row['outputH']),
                'Unexpected MetalFX image format')
        pixels = im.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes()
    require(sha(pixels) == row[kind+'Sha'], 'MetalFX PNG differs from its submission')
    return pixels


def plane(folder, row, key, extension, size, stride):
    source = gzip.decompress(read(folder/f"{row['sequence']:04d}.{extension}.gz"))
    require(len(source) == size[0]*size[1]*stride and sha(source) == row[key],
            f"MetalFX {key} differs from submission {row['sequence']}")
    return source


def check_mask(opaque, alpha, mask, row):
    # Reconstruct URP's R8 reactive mask independently from both linear inputs.
    # Permit rounding only in this shader model. History comparisons use exact
    # hashes for all captured planes, including the mask and the final PNG.
    import numpy as np

    def linear(raw):
        value = np.frombuffer(raw, dtype='<f2').reshape(-1, 4)[:, :3].astype(np.float32)
        require(np.isfinite(value).all(), 'Nonfinite mask input')
        if row['hdrInput']:
            value /= np.maximum(0, value.max(axis=1, keepdims=True)) + 1
        return value

    delta = np.abs(linear(opaque)-linear(alpha))
    value = delta.max(axis=1) if row['componentMax'] else np.linalg.norm(delta, axis=1)
    value *= row['scale']
    if row['threshold']:
        value = np.where(value < row['reactiveThreshold'], 0, row['reactiveBinaryValue'])
    expected = np.rint(np.clip(value, 0, 1)*255).astype(np.int16)
    actual = np.frombuffer(mask, dtype=np.uint8)
    require(np.abs(expected-actual).max() <= 1, 'Reactive mask disagrees with opaque and alpha sources')


def check_history(events):
    generation = 0
    age = 0
    previous = None
    for index, row in enumerate(events, 1):
        cut = (not previous or row['pov'] != previous['pov'] or row['tick'] < previous['tick']
               or row['submitted'] == 0 and row['action'] in ('seek', 'switch'))
        require(row['sequence'] == index and type(row['reset']) is bool and (not cut or row['reset']),
                f'Missing or stale MetalFX reset at submission {index}')
        if row['reset']:
            generation += 1
            age = 0
        require(type(row['generation']) is int and row['generation'] == generation,
                f'Stale MetalFX history at submission {index}')
        generated = row['arm'] in ('interpolation', 'combined')
        expected = ('off',) if not generated else ('reset',) if age == 0 else ('warmup',) if age == 1 else ('copy', 'candidate')
        require(row['eventState'] in expected and
                bool(row['candidateSha']) == bool(row['candidateLinearSha']) == (generated and age >= 2),
                f'Unreleased history or missing interpolation evidence at submission {index}')
        if row['eventState'] in ('candidate', 'copy'):
            duplicate = any(row[output] in (row[key], previous[key]) for output, key in
                            (('candidateSha', 'realSha'), ('candidateLinearSha', 'interpolationSourceSha')))
            require(duplicate == (row['eventState'] == 'copy'), 'Interpolation copy misclassified')
        age += 1
        previous = row
    require(generation, 'Missing MetalFX submissions')


def verify(folder, rows, shots, identical, request):
    """Called by ordinary Watch verification, including rejected comparisons."""
    from feature_evidence import record
    import numpy as np
    data = read(folder/'metal/evidence.jsonl')
    events = [json.loads(line, object_pairs_hook=unique) for line in data.splitlines()]
    check_history(events)
    groups = {}
    arm = request['arm']
    up = arm in ('temporal', 'combined')
    generated = arm in ('interpolation', 'combined')
    use_mask = request['mask'] == 'on'
    require(arm in ('temporal', 'combined', 'interpolation', 'native') and
            request['mask'] in ('on', 'off') and request['opaque'] in ('full', '2x'), 'Invalid MetalFX request')
    dims = tuple(n//2 for n in SIZE) if up else SIZE
    opaque = tuple(n//2 for n in dims) if request['opaque'] == '2x' else dims
    require(not use_mask or up and opaque == dims, 'Reactive mask requires matched temporal inputs')
    observed_draw = False
    for event in events:
        name = event['shot']
        group = groups.setdefault(name, [])
        check_exposure(event)
        require(all(k in event for k in INPUTS+OUTPUTS), 'Incomplete MetalFX input or output')
        require(name in rows and event['submitted'] == len(group) and
                (not group or group[-1]['sequence']+1 == event['sequence']),
                f'Incomplete MetalFX submission sequence for {name}')
        group.append(event)
        r = rows[name]
        require(event['arm'] == arm and event['opaque'] == request['opaque'] and
                event['device'] == r['gpu'] and event['unity'] == r['unity'] and
                all(event[k] == r[k] for k in ('packet', 'pov', 'tick')) and
                (event['outputW'], event['outputH']) == SIZE and (event['inputW'], event['inputH']) == dims and
                (event['motionW'], event['motionH']) == dims and (event['opaqueW'], event['opaqueH']) == opaque,
                f'Unmatched MetalFX frame for {name}')
        require(event['allocated'] is event['dispatchReady'] is up and
                event['requested'] is event['produced'] is event['contextMask'] is use_mask and
                event['exposureTexture'] is False and
                all(isfinite(event[k]) for k in ('jitterX', 'jitterY', 'preExposure', 'postExposure')) and
                valid_hash(event['preEffectsSha']) and
                (valid_hash(event['resolvedSha']) if up else not event['resolvedSha']) and
                (valid_hash(event['interpolationSourceSha']) if generated else not event['interpolationSourceSha']),
                f'Unproven MetalFX path for {name}')
        root = folder/'metal'
        depth = plane(root, event, 'depthSha', 'r32f', dims, 4)
        velocity = plane(root, event, 'velocitySha', 'rg16f', dims, 4)
        require(np.isfinite(np.frombuffer(depth, dtype='<f4')).all() and
                np.isfinite(np.frombuffer(velocity, dtype='<f2')).all(), 'Nonfinite depth or motion')
        before_sky = plane(root, event, 'preEffectsSha', 'presky.rgba16f', dims, 8)
        pixels = np.frombuffer(before_sky, dtype='<f2').reshape(-1, 4)[:, :3]
        require(np.isfinite(pixels).all(), 'Nonfinite opaque draw color')
        observed_draw |= bool(np.any(pixels != pixels[0]))
        color = plane(root, event, 'opaqueSha', 'opaque.rgba16f', opaque, 8)
        alpha = plane(root, event, 'prePostSha', 'alpha.rgba16f', dims, 8)
        if use_mask:
            mask = plane(root, event, 'maskSha', 'r8', dims, 1)
            check_mask(color, alpha, mask, event)
            require((event['maskW'], event['maskH']) == dims and event['contextFormat'] == 'R8_UNorm' and
                    event['alphaCopySha'] == event['prePostSha'] and event['maskFormat'] == 'R8_UNorm' and
                    len(mask)-mask.count(0) == event['nonzeroMask'], 'Invalid reactive-mask source')
        else:
            require(not event['maskSha'] and not event['alphaCopySha'], 'Unexpected reactive input')
        rgb(root, event)
        if event['candidateSha']:
            rgb(root, event, 'candidate')
    require(list(groups) == [s['name'] for s in shots], 'Missing or unexpected MetalFX shot')
    # A sky-only frame can legitimately be uniform. A sequence of clear
    # colors never establishes that the witness saw any opaque draws.
    require(observed_draw, 'No opaque draw observed before skybox')
    for shot in shots:
        name = shot['name']
        group = groups[name]
        row = rows[name]
        require(all(e['action'] == shot['action'] for e in group) and len(group) == row['rendered'] and
                group[-1]['realSha'] == row['pixelsSha256'] and
                all(group[-1][k] == row[k] for k in ('projection', 'worldToCamera')),
                f'MetalFX settled frame does not match {name}')
    require(not use_mask or any(e['nonzeroMask'] for e in events), 'Reactive mask empty throughout')
    for names in identical:
        for other in names[1:]:
            exact(groups[names[0]], groups[other])
    target = f"{arm} execution on {events[0]['device']}"
    activation = record(dict(target=target, capability='supported', environment='available',
                             requested=arm, active=arm, reason='matched offscreen camera submissions'),
                        compatible=True, witness=('metal/evidence.jsonl', arm))
    return dict(execution=activation, evidence=sha(data), frames=len(events), presentation='untested')
