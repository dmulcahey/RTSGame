"""Clear Blender's saved file browser history without resaving scene data.

Run with Tools/python.sh --atlas -B portable.py SOURCE.blend NEW.blend.
Blender's own Python can call prepare(bpy) before saving a new master.
"""
import argparse
import hashlib
from pathlib import Path
import re
import struct


DIRECTORY_SIZE = 1282  # Blender 5.3 FileSelectParams.dir, including the terminator.


def prepare(bpy):
    """Clear the full field, including stale bytes beyond the visible name."""
    for screen in bpy.data.screens:
        for area in screen.areas:
            for editor in area.spaces:
                if editor.type == 'FILE_BROWSER' and editor.params:
                    params = editor.params
                    params.directory = b'/' * (DIRECTORY_SIZE - 1)
                    params.directory = b'//'


# The qualified Blender 5.3 writer uses 32-byte, little-endian block headers.
# Pin the complete embedded DNA schema before relying on its structure indices.
# SDNA 854 = FileSelectParams {char title[96], dir[1282], file[256], ...}.
HEADER = b'BLENDER17-01v0503'
BLOCK = struct.Struct('<4sI8xQQ')
DNA = '2efec01e546c78b40e05a8bf8ae36c68eadc48d24e1891936c0ad7edfb92235a'


def _directories(scene):
    if not scene.startswith(HEADER):
        raise ValueError('Expected a Blender 5.3 scene')
    offset = len(HEADER)
    schema = None
    fields = []
    while offset + BLOCK.size <= len(scene):
        code, kind, size, count = BLOCK.unpack_from(scene, offset)
        start = offset + BLOCK.size
        offset = start + size
        if code == b'ENDB':
            if size or count or offset != len(scene) or schema != DNA:
                raise ValueError('Unexpected Blender schema or end block')
            return fields
        if schema is not None or offset > len(scene):
            raise ValueError('Invalid Blender block sequence')
        if code == b'DNA1':
            schema = hashlib.sha256(scene[start:offset]).hexdigest()
        elif kind == 854:
            if (code, size, count) != (b'DATA', 2280, 1):
                raise ValueError('Unexpected FileSelectParams layout')
            fields.append(slice(start + 96, start + 96 + DIRECTORY_SIZE))
    raise ValueError('Missing Blender end block')


# A bare /tmp/ is Blender's factory render destination. Look for private roots
# even in stale tails, and other absolute filenames in NUL-delimited strings.
PRIVATE = re.compile(rb'/(?:Users|home|private|var|Volumes|mnt|root)/|/tmp/[^\0]|crossing-blender-')
ABSOLUTE = re.compile(rb'\0(?:/[\w .-]+/|[A-Za-z]:[\\/]|\\\\)[^\0-\x1f]{2,}\0')


def clean(source: Path, destination: Path) -> int:
    """Write a new copy, preserving compression mode. Return fields cleared."""
    from compression import zstd  # Host only. Blender embeds an older Python.
    from background import private_path

    if destination.is_symlink():
        raise FileExistsError(destination)
    private_path(destination)
    raw = source.read_bytes()
    compressed = raw.startswith(b'\x28\xb5\x2f\xfd')
    try:
        scene = bytearray(zstd.decompress(raw) if compressed else raw)
    except zstd.ZstdError as error:
        raise ValueError('Invalid compressed scene') from error
    changed = 0
    for field in _directories(scene):
        directory = scene[field]
        if (directory.startswith(b'/') and not directory.startswith(b'//')) or PRIVATE.search(directory):
            scene[field] = b'//'.ljust(len(directory), b'\0')
            changed += 1
    if PRIVATE.search(scene) or ABSOLUTE.search(scene):
        raise ValueError('Unexplained private path outside the file browser. Inspect the source.')
    if changed:
        raw = zstd.compress(scene) if compressed else scene
    with destination.open('xb') as stream:
        stream.write(raw)
    return changed


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('source', type=Path)
    parser.add_argument('destination', type=Path)
    args = parser.parse_args()
    try:
        print(f'File browser directories cleared: {clean(args.source, args.destination)}')
    except (ValueError, OSError) as error:
        parser.error(str(error))
