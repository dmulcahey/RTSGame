"""RFM1 in Unity metres, as consumed by Client/RidgeFilm.Batch."""
from dataclasses import dataclass
from hashlib import sha256
from io import BytesIO
from struct import pack, unpack
import numpy as np


def require(ok, message):
    if not ok:
        raise ValueError(message)


def label(name):
    raw = name.encode('utf-8')
    require(0 < len(raw) <= 63 and b'\0' not in raw, f'Invalid lead name {name!r}')
    return pack('<i', len(raw)) + raw


@dataclass
class Geometry:
    samples: np.ndarray  # [absolute shape, point, local xyz + split normal xyz]
    groups: list         # (material index, triangle array) in original submesh order

    def stream(self):
        shapes, points, _ = self.samples.shape
        return b''.join([pack('<iii', points, len(self.groups), shapes), self.samples.tobytes(),
                         *(pack('<ii', slot, faces.size) + faces.tobytes() for slot, faces in self.groups)])


@dataclass
class Part:
    name: str
    geometry: Geometry
    poses: np.ndarray    # [sample, translation xyz + quaternion xyzw]


@dataclass
class Rig:
    materials: list      # (name, linear r g b, metallic, roughness, emission)
    parts: list
    stride: float

    @property
    def frames(self):
        return len(self.parts[0].poses)

    def links(self):
        first = {}
        return [first.setdefault(sha256(part.geometry.stream()).digest(), i)
                for i, part in enumerate(self.parts)]

    def encode(self):
        target = BytesIO()
        target.write(pack('<4siiif', b'RFM1', len(self.materials), len(self.parts), self.frames, self.stride))
        for name, values in self.materials:
            target.write(label(name) + pack('<6f', *values))
        for part in self.parts:
            target.write(label(part.name))
            target.write(part.geometry.stream())
            target.write(part.poses.tobytes())
        return target.getvalue()


def decode(data):
    source = BytesIO(data)

    def take(n):
        require(0 < n <= len(data) - source.tell(), f'Invalid RFM1 length at byte {source.tell()}')
        return source.read(n)

    def name():
        n, = unpack('<i', take(4))
        value = take(n).decode('utf-8')
        label(value)
        return value

    sig, paints, parts, frames, stride = unpack('<4siiif', take(20))
    require(sig == b'RFM1' and 0 < paints <= 256 and 0 < parts <= 4096 and
            ((frames == 1 and stride == 0) or (frames == 24 and 0 < stride < 1)), 'Invalid lead header')
    materials = []
    for _ in range(paints):
        key = name()
        values = unpack('<6f', take(24))
        require(np.isfinite(values).all() and all(0 <= v <= 1 for v in values[:5]) and values[5] >= 0,
                f'{key}: invalid paint')
        materials.append((key, values))
    require(len({k for k, _ in materials}) == paints, 'Duplicate material')
    result = []
    for _ in range(parts):
        key = name()
        n, count, shapes = unpack('<iii', take(12))
        require(n > 2 and 0 < count <= paints and shapes in (1, 7), f'{key}: invalid geometry header')
        samples = np.frombuffer(take(24 * n * shapes), '<f4').reshape(shapes, n, 6)
        require(np.isfinite(samples).all() and
                np.allclose(np.linalg.norm(samples[:, :, 3:], axis=2), 1, atol=1e-5), f'{key}: invalid point or normal')
        groups = []
        for _ in range(count):
            slot, size = unpack('<ii', take(8))
            require(0 <= slot < paints and slot not in {s for s, _ in groups} and size > 0 and size % 3 == 0,
                    f'{key}: invalid material or triangle count')
            faces = np.frombuffer(take(4 * size), '<i4').reshape(-1, 3)
            require(faces.min() >= 0 and faces.max() < n and
                    (faces != np.roll(faces, 1, axis=1)).all(), f'{key}: invalid triangle')
            groups.append((slot, faces))
        poses = np.frombuffer(take(28 * frames), '<f4').reshape(frames, 7)
        require(np.isfinite(poses).all() and np.allclose(np.linalg.norm(poses[:, 3:], axis=1), 1, atol=1e-5),
                f'{key}: invalid rigid pose')
        result.append(Part(key, Geometry(samples, groups), poses))
    require(len({p.name for p in result}) == parts, 'Duplicate rigid link')
    require(source.tell() == len(data), 'Trailing RFM1 data')
    return Rig(materials, result, stride)


def changes(before, after, links):
    """Name every affected data owner once. Link identity comes from the reopened scene."""
    require(before.stride == after.stride and before.frames == after.frames, 'Stride or sample count changed')
    require([k for k, _ in before.materials] == [k for k, _ in after.materials], 'Paint inventory changed')
    require([p.name for p in before.parts] == [p.name for p in after.parts], 'Rigid link inventory changed')
    require(before.links() == links == after.links(), 'Linked mesh instances changed')
    changed = {f'paint={k}' for (k, left), (_, right) in zip(before.materials, after.materials)
               if pack('<6f', *left) != pack('<6f', *right)}
    for i, (a, b) in enumerate(zip(before.parts, after.parts)):
        if a.poses.tobytes() != b.poses.tobytes():
            changed.add('pose=' + a.name)
        x, y = a.geometry, b.geometry
        require(len(x.samples) == len(y.samples) and [s for s, _ in x.groups] == [s for s, _ in y.groups],
                f'{a.name}: shape keys or paint bindings changed')
        if x.samples.shape != y.samples.shape or any(not np.array_equal(f, g)
                                                     for (_, f), (_, g) in zip(x.groups, y.groups)):
            changed.add('topology=' + before.parts[links[i]].name)
        for shape, (p, q) in enumerate(zip(x.samples, y.samples)):
            for field, channels in (('position', slice(3)), ('normal', slice(3, 6))):
                if p[:, channels].tobytes() != q[:, channels].tobytes():
                    changed.add(f'{field}[{shape}]={before.parts[links[i]].name}')
    return sorted(changed)
