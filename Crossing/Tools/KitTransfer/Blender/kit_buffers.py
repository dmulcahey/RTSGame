"""Lossless, single-submesh exchange shared by the host and Blender.

The eight-byte header gives vertex and index counts. Native vertex bytes
and UInt16 triangles follow in Unity order. The Editor checks them again.
"""
import hashlib
import re
import struct

HEADER = struct.Struct('<ii')
WALKERS = ('WalkerCU', 'WalkerFS', 'PatrolCU', 'WorkerCU', 'WorkerFS')


def require(ok, why):
    if not ok:
        raise ValueError(why)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def stride(key):
    return 88 if key.rsplit('_LOD', 1)[0] in WALKERS else 44


def decode(raw, key):
    require(len(raw) >= HEADER.size, key+' missing header')
    n, count = HEADER.unpack_from(raw)
    end = HEADER.size+n*stride(key)
    require(0 < n <= 65535 and count > 0 and count % 3 == 0 and end+count*2 == len(raw),
            key+' invalid lengths')
    return memoryview(raw)[HEADER.size:end], memoryview(raw)[end:]


def native(path):
    """Reject layout drift rather than interpreting another shader's packed channels."""
    key = path.stem
    data = path.read_text()

    def one(pattern):
        result = re.findall('^'+pattern+'$', data, re.M)
        require(len(result) == 1, key+' expected one '+pattern)
        return result[0]

    require(one(r'--- !u!43 &(\d+)') == '4300000' and one(r'  m_Name: (\w+)') == key
            and one(r'  m_IndexFormat: (\d+)') == '0' and one(r'    topology: (\d+)') == '0'
            and one(r'    firstByte: (\d+)') == one(r'    baseVertex: (\d+)') == '0',
            key+' invalid native mesh')
    slots = re.findall(r'    - stream: (\d+)\n      offset: (\d+)\n      format: (\d+)\n      dimension: (\d+)', data)
    active = {i: tuple(map(int, slot)) for i, slot in enumerate(slots) if slot[-1] != '0'}
    common = {0: (0, 0, 0, 3), 1: (0, 12, 0, 3)}
    more = ({i: (0, 24+(i-3)*16, 0, 4) for i in range(3, 7)}
            if stride(key) == 88 else {3: (0, 24, 2, 4), 4: (0, 28, 0, 4)})
    require(active == common | more, key+' unsupported vertex channels')
    n = int(one(r'    m_VertexCount: (\d+)'))
    count = int(one(r'    indexCount: (\d+)'))
    vertices = bytes.fromhex(one(r'    _typelessdata: ([0-9a-f]+)'))
    indices = bytes.fromhex(one(r'  m_IndexBuffer: ([0-9a-f]+)y?'))
    require(len(vertices) == n*stride(key) == int(one(r'    m_DataSize: (\d+)')), key+' bad vertex buffer')
    raw = HEADER.pack(n, count)+vertices+indices
    decode(raw, key)
    return raw
