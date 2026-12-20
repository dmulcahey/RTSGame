"""Resolve only submitted native Ridge kit levels for offscreen Watch inspection."""
import base64
import hashlib
from pathlib import Path
import re

import numpy as np

from Atlas.motion.envelope import move
from Atlas.regions.atlas_regions import mask
from KitTransfer.conifers import field

KITS = Path(__file__).resolve().parents[3] / 'Assets/Valley/Resources/Valley/Kits'
LEVEL = re.compile(r'([A-Za-z0-9_-]+)_LOD([0-9]+)( seat| arm| foil| barrel| \| (?:Public|Field) landing)?')


def variant(part, match, points, faces):
    """Check the actual RidgeRigParts slice or RidgeBuildingCabin fit against its native source."""
    import lod
    active = np.frombuffer(base64.b64decode(part['liveIndices'],validate=True),dtype='<i4')
    vertices = np.frombuffer(base64.b64decode(part['livePositions'],validate=True),dtype='<f4').reshape(-1,3)
    suffix = match[3]
    if vertices.shape != points.shape or not np.isfinite(vertices).all():
        raise ValueError('Invalid fitted vertices '+part['mesh'])
    if suffix.endswith(' landing'):
        if not np.array_equal(active, faces):
            raise ValueError('Fitted index stream changed '+part['mesh'])
        return vertices, active
    if not np.array_equal(vertices, points):
        raise ValueError('Rig changed its vertices '+part['mesh'])
    row = lod.read().kits[match[1]]['parts'][int(match[2])]
    start, end = row['start'], row['end']
    axle, stop = row.get('axle',0), row.get('stop',0)
    # The pinned fan assigns only the journal to the seat. A barrel
    # leaves both leading and trailing fixed detail on the race.
    choices = {
        ' seat':[faces[:start], np.r_[faces[:start],faces[end:]]],
        ' arm':[faces[start:end]], ' foil':[faces[end:]], ' barrel':[faces[start:end]]
    }
    if stop:
        choices[' seat'].append(np.r_[faces[:start],faces[axle:stop]])
        choices[' arm'].append(np.r_[faces[start:axle],faces[stop:end]])
    if len(faces)!=row['total'] or not len(active) or not any(
            np.array_equal(active, expected) for expected in choices[suffix]):
        raise ValueError('Wrong native triangle partition '+part['mesh'])
    return vertices, active


def indexed(part):
    """Preserve original face indices for the motion envelope and contact checks."""
    name = part['mesh']
    match = LEVEL.fullmatch(name)
    if not match or (match[3] and not (part.get('liveIndices') and part.get('livePositions'))):
        return None  # Generated or deformed. Never substitute an undeformed source.
    path = KITS / (match[1]+'_LOD'+match[2]+'.asset')
    if not path.is_file():
        return None
    data = path.read_bytes()
    vertices = bytes.fromhex(field(data,b'_typelessdata').decode())
    faces = np.frombuffer(bytes.fromhex(field(data,b'm_IndexBuffer').decode()),dtype='<u2')
    if int(match[2]) != part['tier'] or field(data,b'm_IndexFormat') != b'0' or \
            field(data,b'm_MeshCompression') != b'0' or field(data,b'baseVertex') != b'0' or \
            field(data,b'topology') != b'0' or len(vertices) != 44*int(field(data,b'm_VertexCount')) or \
            not len(faces) or len(faces)%3 or len(faces) != int(field(data,b'indexCount')) or \
            faces.max() >= len(vertices)//44:
        raise ValueError('Unverified level or mesh layout '+name)
    points = np.frombuffer(vertices,dtype='<f4').reshape(-1,11)[:,:3]
    if match[3]:
        points, faces = variant(part,match,points,faces)
    world = move(points, np.asarray(part['world']).reshape(4,4))
    return world, faces.reshape(-1,3), hashlib.sha256(data).hexdigest()


def contribution(parts, camera, size, changed, region):
    """Localize the observed difference to projected indexed faces, excluding remote shadows."""
    polygons, sources, missing = [], {}, []
    for part in parts:
        geometry = indexed(part)
        if geometry is None:
            missing.append(part['path'])
            continue
        world, faces, digest = geometry
        sources[part['mesh']] = digest
        clip = world @ camera[:,:3].T + camera[:,3]
        used = clip[np.unique(faces)]
        if np.any(used[:,3] <= 0) or np.any(abs(used[:,:3]) > used[:,3:]):
            raise ValueError('Clipped component '+part['path'])
        screen = (clip[:,:2]/clip[:,3:] * [1,-1] + 1)*np.array(size)/2
        screen = np.clip(np.floor(screen),0,np.array(size)-1).astype(int)
        polygons.extend(screen[faces].tolist())
    if not polygons:
        raise ValueError('No indexed active level for the selected contribution')
    x0,y0,x1,y1 = region
    covered = mask(size,dict(include=polygons))[y0:y1,x0:x1]
    direct = int(np.count_nonzero(changed[y0:y1,x0:x1][covered]))
    return dict(onMesh=direct,triangles=len(polygons),sources=sources,unverified=missing)
