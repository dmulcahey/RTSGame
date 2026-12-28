"""Check the fir and larch needle study against one complete native revision."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import struct


PROJECT = Path(__file__).resolve().parents[2]
KITS = PROJECT / "Assets/Valley/Resources/Valley/Kits"
TREES = ("Fir", "FirSlim", "FirWide", "Larch", "LarchSlim", "LarchWide")

# Preserve the complete study even for levels rebuilt from editable masters.
# REBUILT pins each masters.py verify result after native reopen.
# A refreshed companion alone cannot supersede a needle stream.
STUDY = "083fd09065af88c4ff2523e3a348ae4938ef21d2a40db0b8a12399d5e17ba4ff"
REBUILT = {
    "Fir": "e859e8f1d188b0d0f641966e7e6fb3118ee959a417c775f0db44293ebef861ef",
    "FirWide": "88ecad2619c8f28518ab0bf44c01df3fa2dfde5fea89160be53eba2fb1ea7d2d",
    "LarchWide": "90db3e4125248021708884bc7cb180aa64ccd346d58ede7807b56978248910b5"
}


def fingerprint(record):
    return hashlib.sha256(json.dumps(record, sort_keys=True, allow_nan=False).encode()).hexdigest()


# ValleyMesh.Bough has two shoulders and an eight-point fringe. ValleyMesh.Blade
# has four corners. Both use opposite windings and share no vertices with bark.
FAN = ((.5, .43), (.5, .43), (.50, .005), (.05, .24), (.14, .52),
       (.075, .90), (.54, .989), (.926, .875), (.86, .55), (.95, .27))
BLADE = ((.5, .005), (.045, .41), (.5, .985), (.955, .41))
FAN_INDICES = tuple(i for j in range(8) for i in
                    (0, (j+1) % 8+2, j+2, 1, j+2, (j+1) % 8+2))
BLADE_INDICES = (0, 1, 2, 0, 2, 3, 0, 3, 2, 0, 2, 1)


def field(raw, key):
    # Unity can append a type suffix to the hex index buffer.
    suffix = rb"y?" if key == b"m_IndexBuffer" else b""
    matches = re.findall(rb"^ +" + key + rb": ([0-9a-f]+)" + suffix + rb"$", raw, re.M)
    if len(matches) != 1:
        raise ValueError(f"Expected one {key.decode()} in this Unity mesh")
    return matches[0]


def remap(raw, lod):
    count = int(field(raw, b"m_VertexCount"))
    stream = field(raw, b"_typelessdata")
    indices = bytes.fromhex(field(raw, b"m_IndexBuffer").decode())
    if (field(raw, b"m_IndexFormat") != b"0" or len(stream) != count * 88
            or len(indices) != int(field(raw, b"indexCount")) * 2):
        raise ValueError("Expected 16-bit indices and a 44-byte vertex stride")
    ids = struct.unpack(f"<{len(indices)//2}H", indices)
    data = bytearray(stream)
    for pattern, coordinates, expected in ((FAN_INDICES, FAN, 13),
                                           (BLADE_INDICES, BLADE, 0 if lod == 2 else 8)):
        found = 0
        for start in range(0, len(ids)-len(pattern)+1, 3):
            first = ids[start]
            if any(ids[start+i] != first+offset for i, offset in enumerate(pattern)):
                continue
            limit = first + len(coordinates)
            other = ids[:start] + ids[start+len(pattern):]
            if first < 10 or limit > count or any(first <= i < limit for i in other):
                raise ValueError("Expected an isolated foliage section")
            for k, (u, v) in enumerate(coordinates):
                # Leave TEXCOORD0.x (wind) and the entire rest of the record intact.
                pos = 2 * (44 * (first+k) + 32)
                if data[pos:pos+24] != b"0" * 24:
                    raise ValueError("Unexpected existing texture coordinates")
                data[pos:pos+24] = struct.pack("<3f", u, v, 2.).hex().encode()
            found += 1
        if found != expected:
            raise ValueError(f"Expected {expected} foliage sections, found {found}")
    return raw.replace(stream, bytes(data), 1)


def study(kits, reference):
    """Accept the original UV inputs or the installed study, never a partial update."""
    meshes = {}
    installed = None
    for tree in TREES:
        for tier in range(3):
            name = f"{tree}_LOD{tier}.asset"
            raw = (kits / name).read_bytes()
            expected = (reference / name).read_bytes()
            current = raw == expected
            if installed is not None and installed != current:
                raise ValueError(f"Mixed native conifer revisions at {name}")
            installed = current
            if not current and remap(raw, tier) != expected:
                raise ValueError(f"Mesh differs from the stored study: {name}")
            meshes[name] = expected
    return meshes


# Pixel-centre bounds (min U, max U, min V, max V) of the authored twig
# charts on the 2048-square photo. Levels 1 and 2 share a reduced outline.
# A newly registered master does not inherit either optical role.
TWIG_BOUNDS = {
    f"{tree}_LOD{level}": tuple(v/2048 for v in box)
    for tree in ("Fir", "FirWide", "LarchWide")
    for level, box in enumerate(((360.5, 2011.5, 349.5, 2006.5),
                                 (371.5, 2010.5, 349.5, 2012.5),
                                 (371.5, 2010.5, 349.5, 2012.5)))
}


def foliage(key, vertices, faces):
    """ValleySurface distinguishes opaque bark from cutout needle sprays."""
    # The checked native rigid stride stores alpha just before TEXCOORD0.
    box = TWIG_BOUNDS.get(key)
    bark, needle = (3, 5) if box else (0, 2)
    points = []
    moving = False
    for alpha, wind, u, v, kind in struct.iter_unpack("<27xB4f", vertices):
        if (alpha or not 0 <= wind <= 1 or not 0 <= u <= 1 or not 0 <= v <= 1
                or kind not in (bark, needle) or kind == bark and (wind or u or v)):
            raise ValueError("Invalid packed conifer channel: " + key)
        if box and kind == needle and not (box[0] <= u <= box[1] and box[2] <= v <= box[3]):
            raise ValueError("Outside native twig UV bounds: " + key)
        moving |= wind > 0
        points.append((u, v, kind))
    seen = set()
    for tri in struct.iter_unpack("<3H", faces):
        if max(tri) >= len(points):
            raise ValueError("Invalid conifer index: " + key)
        (u, v, kind), (s, t, second), (x, y, third) = (points[i] for i in tri)
        if not kind == second == third:
            raise ValueError("Mixed bark and needle face: " + key)
        seen.add(kind)
        if kind == needle and (s-u)*(y-v) == (x-u)*(t-v):
            raise ValueError("Collapsed needle UV: " + key)
    if seen != {bark, needle} or not moving:
        raise ValueError("Missing bark, needles or wind: " + key)


def current():
    """Bind every level to its master and account for the complete study."""
    if __package__:
        from .Blender import masters
    else:
        from Blender import masters
    from kit_buffers import decode, digest, native
    policies = masters.lod.read()
    if not REBUILT.keys() <= set(TREES):
        raise ValueError("Unknown conifer replacement")
    reference = PROJECT / "SourceAssets/Conifers"
    retained = {f.name for f in reference.glob("*.asset")}
    expected = {f"{tree}_LOD{i}.asset" for tree in TREES for i in range(3)}
    if retained != expected:
        raise ValueError("Incomplete historical conifer study")
    if fingerprint({name: masters.sha(reference / name) for name in retained}) != STUDY:
        raise ValueError("Changed historical conifer study")
    meshes = {}
    for tree in TREES:
        plan = masters.setup(tree, policies)
        masters.bind(plan, masters.MASTERS)
        revised = {}
        replaced = False
        for key in plan['levels']:
            path = KITS / (key + ".asset")
            if not plan["bindings"][key]["materials"][0].get("builtin"):
                raise ValueError("Changed conifer material slot: " + key)
            stream = native(path)
            vertices, indices = decode(stream, key)
            foliage(key, vertices, indices)
            if tree in REBUILT:
                revised[key + ".bin"] = digest(stream)
            if path.name in retained:
                original, faces = decode(native(reference / path.name), key)
                kept = vertices[:len(original)] == original and indices[:len(faces)] == faces
                if not kept:
                    if tree not in REBUILT:
                        raise ValueError("Needle study changed: " + key)
                    replaced = True
            raw = path.read_bytes()
            if digest(raw) != plan['inputs'][str(path.relative_to(masters.ROOT))]:
                raise ValueError('Conifer changed during verification: ' + key)
            meshes[path.name] = raw
        if tree in REBUILT:
            proof = dict(name=tree, blend_sha256=plan["blend_sha256"], files=revised)
            if not replaced or fingerprint(proof) != REBUILT[tree]:
                raise ValueError("Unverified conifer replacement: " + tree)
    if not retained.issubset(meshes):
        raise ValueError("Missing retained conifer levels")
    return meshes


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, help="Write to a new folder instead of comparing")
    output = parser.parse_args().output
    try:
        meshes = current()
    except ValueError as error:
        raise SystemExit(str(error)) from error
    if output:
        output.mkdir()
        for name, mesh in meshes.items():
            (output / name).write_bytes(mesh)
    print("Wrote" if output else "Matched", len(meshes), "conifer meshes against Blender records,",
          "archived needles and", len(REBUILT), "registered master replacements")
