"""Reproduce the fir and larch needle UV study from the native kit meshes."""
import argparse
from pathlib import Path
import re
import struct


PROJECT = Path(__file__).resolve().parents[2]
KITS = PROJECT / "Assets/Valley/Resources/Valley/Kits"
TREES = ("Fir", "FirSlim", "FirWide", "Larch", "LarchSlim", "LarchWide")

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


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, help="Write to a new folder instead of comparing")
    output = parser.parse_args().output
    meshes = {}
    for tree in TREES:
        for tier in range(3):
            name = f"{tree}_LOD{tier}.asset"
            meshes[name] = remap((KITS / name).read_bytes(), tier)
    if output:
        output.mkdir()
    for name, mesh in meshes.items():
        if output:
            (output / name).write_bytes(mesh)
        elif (PROJECT / "SourceAssets/Conifers" / name).read_bytes() != mesh:
            raise SystemExit(f"Mesh differs from the stored study: {name}")
    print("Wrote" if output else "Matched", len(meshes), "conifer meshes")
