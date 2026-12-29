"""Check the recorded free Quixel grant and data, without fetching or extracting.

Use ~/Library/Developer/Crossing/Sources/Quixel/<listing-uuid> outside Git.
Keep the returned digests private. See test_source_rights.py for the schema.
This verifies consistency with the retained records, not their authenticity.
Keep the official entitlement and applicable terms with the private evidence.
"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import mmap
import os
from pathlib import Path
import pwd
import re
import stat
import struct
import zipfile
import zlib


# Reviewed Fab shortlist. Other free Quixel listings still need the same audit.
TREES = {
    "a2b04e81-5075-479f-a9d2-4940022f330a": "Baltic Pine",
    "9257b627-e37a-4112-82c7-4a99c1a8aec6": "Black Alder",
    "cefe5722-9c31-4aa2-9ee2-e5426610d5e6": "European Beech",
}
RECORDS = {"rights.json", "entitlement.txt", "license.txt"}
# Detached builds and helper checks can have a disposable HOME. They must
# still check the same project sources as the original workspace.
PRIVATE = Path(pwd.getpwuid(os.getuid()).pw_dir) / "Library/Developer/Crossing/Sources/Quixel"


def _check(condition, message):
    if not condition:
        raise ValueError(message)


def _unique(pairs):
    result = dict(pairs)
    _check(len(result) == len(pairs), "Ambiguous review record")
    return result


def _audit(item, records, files):
    record = json.loads(records["rights.json"], object_pairs_hook=_unique)
    _check(isinstance(record, dict) and set(record) == {
        "listing", "title", "seller", "collection", "priceMinor", "receipt", "tier",
        "license", "clauses", "version", "attribution", "reviewedUTC", "scope", "files"
    }, "Incomplete or ambiguous private review")
    _check(all(isinstance(v, str) and v.strip() and v.isprintable()
               for k, v in record.items() if k not in {"clauses", "priceMinor", "files"}),
           "Missing review details")
    _check(record["listing"] == "https://www.fab.com/listings/" + item
           and record["seller"] == "Quixel" and record["collection"] in ("Megascans", "Megaplants"),
           "Expected an official Quixel Fab listing")
    title = " ".join(record["title"].casefold().split())
    if item in TREES:
        _check(TREES[item].casefold() in title, "Tree and listing do not match")
    _check(type(record["priceMinor"]) is int and record["priceMinor"] == 0,
           "Only a verified zero-price acquisition is permitted")
    _check(record["tier"] in ("Personal", "Professional")
           and record["license"] == "Fab Standard License"
           and record["scope"] == "private sources and derivatives, embedded game distribution only",
           "Expected source entitlement and private review for the game")
    _check(datetime.strptime(record["reviewedUTC"], "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
           <= datetime.now(timezone.utc), "Invalid review date")
    _check(re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9_.:-]{3,127}", record["receipt"]),
           "Missing entitlement reference")
    receipt = records["entitlement.txt"].splitlines()
    denied = re.compile(r"(?i)\breference[ -]*only\b|\b(?:unreal(?: engine)?|ue\d*)[ -]*only\b")
    negated = re.compile(r"(?i)\b(?:not|no|cannot|without|forbid\w*|prohibit\w*|den(?:y|ied)|disallow\w*|never)\b")
    # Exact reviewed transcript. Never let one qualifying line authorize a
    # second price, tier, seller, listing, receipt or license in the same file.
    _check(receipt == [record["listing"], record["title"], record["version"], record["seller"], record["collection"],
                       "Free", record["receipt"], record["tier"], record["license"]]
           and not denied.search(records["entitlement.txt"]),
           "Entitlement evidence does not confirm this free source acquisition")
    clauses = record["clauses"]
    # These are the recorded applicable grants, not an inference from the
    # presence of an EULA link, a tier label or an unrelated affirmative line.
    subjects = {"source": r"\bsource\b", "Unity": r"\b(?:Unity|any (?:compatible )?(?:game )?(?:engine|tool)s?)\b",
                "modify": r"\bmodif\w*\b",
                "embed": r"\b(?:embed\w*|incorporat\w*|distribut\w*)\b"}
    evidence = records["license.txt"].splitlines()
    # A standalone redistribution ban and an attribution notice do not
    # contradict a grant to incorporate the asset into a game.
    def contradicts(line):
        return (negated.search(line) and
                (any(re.search(subjects[k], line, re.I) for k in ("source", "Unity", "modify"))
                 or re.search(subjects["embed"], line, re.I) and not re.search(r"stand[ -]?alone", line, re.I)))

    _check(isinstance(clauses, dict) and clauses.keys() == subjects.keys()
           and "https://www.fab.com/eula" in evidence
           and all(isinstance(c, str) and len(c.strip()) >= 12 and c in evidence and not negated.search(c)
                   and re.search(subjects[key], c, re.I)
                   and re.search(r"\b(?:grant\w*|allow\w*|permi\w*|authoriz\w*|may)\b", c, re.I)
                   for key, c in clauses.items())
           and not denied.search(records["license.txt"]) and not any(map(contradicts, evidence)),
           "Missing or inconsistent reviewed license citations")
    declared = record["files"]
    _check(isinstance(declared, dict) and set(declared) == files.keys()-{"rights.json"},
           "Changed private source inventory")
    for name, row in declared.items():
        size, digest = files[name]
        _check(isinstance(row, dict) and row.keys() <= {"bytes", "sha256", "providerSHA256"}
               and type(row.get("bytes")) is int and row["bytes"] == size
               and row.get("sha256") == digest and row.get("providerSHA256", digest) == digest,
               "Private size or digest differs from the review")


def _png(data):
    """Simple RGB/RGBA textures only. No metadata, embedded files or trailing data."""
    _check(data[:8] == b"\x89PNG\r\n\x1a\n", "Invalid PNG")
    pos, size = 8, 0
    stream = zlib.decompressobj()
    while pos + 12 <= len(data):
        length, kind = struct.unpack_from(">I4s", data, pos)
        end = pos + length + 8
        _check(end + 4 <= len(data) and zlib.crc32(memoryview(data)[pos+4:end])
               == struct.unpack_from(">I", data, end)[0], "Invalid PNG chunk")
        if pos == 8:
            _check(kind == b"IHDR" and length == 13, "Invalid PNG header")
            w, h, depth, color, compression, method, interlace = struct.unpack_from(">IIBBBBB", data, 16)
            _check(0 < w <= 8192 and 0 < h <= 8192 and depth == 8 and color in (2, 6)
                   and not (compression or method or interlace), "Unsupported PNG format")
            size = h * (1 + w * (3 if color == 2 else 4))
        elif kind == b"IEND":
            _check(not length and end + 4 == len(data) and not size and stream.eof,
                   "Incomplete or appended PNG")
            return
        else:
            _check(kind == b"IDAT" and not stream.eof, "Unreviewed PNG content")
            for start in range(pos + 8, end, 65536):
                size -= len(stream.decompress(data[start:min(start+65536, end)], min(size+1, 1 << 20)))
                while stream.unconsumed_tail and size >= 0:
                    size -= len(stream.decompress(stream.unconsumed_tail, min(size+1, 1 << 20)))
                _check(size >= 0 and not stream.unused_data, "Invalid PNG data")
        pos = end + 4
    raise ValueError("Missing PNG end")


def _mesh(data):
    # Geometry-only ASCII USD. No external asset references, composition,
    # executable expressions, arbitrary metadata or shader source.
    _check(data[:10] == b"#usda 1.0\n" and b"def Mesh " in data[:min(len(data), 1 << 20)]
           and data[-256:].rstrip().endswith(b"}"), "Expected an ASCII USD mesh")
    allowed = re.compile(rb'(?:[\s0-9.,+\-(){}\[\]=]+|[eE](?=[-+0-9])|"[a-zA-Z0-9_.: -]+"|'
                         rb'(?:def|Mesh|Xform|Scope|defaultPrim|upAxis|metersPerUnit|'
                         rb'int|float|double|bool|true|false|token|uniform|normal3f|point3f|'
                         rb'float[23]|texCoord2f|primvars:st|interpolation|normals|'
                         rb'faceVertexCounts|faceVertexIndices|points|extent|subdivisionScheme|'
                         rb'xformOpOrder|matrix4d|xformOp:transform|doubleSided)\b)')
    pos = 10
    while pos < len(data):
        token = allowed.match(data, pos)
        _check(token is not None, "Unsupported USD content")
        pos = token.end()


def _inventory(folder: Path):
    """Validate before import. Keep every protected byte tied to its origin."""
    def fail(error):
        raise error

    try:
        root = folder.absolute()
        _check(root.parent == PRIVATE and root.resolve(strict=True) == root and root.is_dir()
               and re.fullmatch(r"[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}", root.name),
               "Expected a direct Fab listing UUID folder under the private Quixel source directory")
        _check(root.stat().st_uid == os.getuid() and not root.stat().st_mode & 0o077,
               "Use an owner-private review folder")
        _check(not any(os.path.lexists(p/".git") or os.path.lexists(p/".crossing-source.json")
                       for p in (root, *root.parents)), "Store private inputs outside Git and staged workspaces")
        records, contents, names = {}, {}, set()
        for path, dirs, files, fd in os.fwalk(root, onerror=fail):
            _check(dirs or files, "Empty folder")
            for name in dirs + files:
                relative = (Path(path) / name).relative_to(root).as_posix()
                info = os.stat(name, dir_fd=fd, follow_symlinks=False)
                _check(re.fullmatch(r"[A-Za-z0-9_][A-Za-z0-9_ .-]*[A-Za-z0-9_]", name)
                       and relative.lower() not in names and info.st_uid == os.getuid()
                       and not info.st_mode & 0o022, "Unsafe entry or duplicate name")
                names.add(relative.lower())
                if name in dirs:
                    _check(stat.S_ISDIR(info.st_mode) and relative.split("/")[0] in ("original", "derived"),
                           "Unexpected directory or link")
                    continue
                _check(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and info.st_size
                       and not info.st_mode & 0o111, "Unsafe file, link or executable")
                with os.fdopen(os.open(name, os.O_NOFOLLOW | os.O_RDONLY | os.O_NONBLOCK, dir_fd=fd), "rb") as f:
                    _check(os.path.samestat(os.fstat(f.fileno()), info), "Changed private file")
                    with mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ) as data:
                        if relative in RECORDS:
                            _check(len(data) <= 1 << 20 and b"\0" not in data[:], "Invalid record")
                            records[relative] = data[:].decode("utf-8")
                            _check(not re.search(r"(?im)^\s*#!|<script\b", records[relative]),
                                   "Unexpected script in review evidence")
                        else:
                            _check("/" in relative and Path(name).suffix.lower() in (".usda", ".usd", ".png"),
                                   "Only unpacked USD mesh and PNG data are supported")
                            (_png if name.lower().endswith(".png") else _mesh)(data)
                        contents[relative] = (len(data), hashlib.sha256(data).hexdigest())
        _check(records.keys() == RECORDS and any(k.startswith("original/") for k in contents),
               "Missing records or original")
        _audit(root.name, records, contents)
        return {digest: root / name for name, (_, digest) in contents.items()}
    except (OSError, OverflowError, RecursionError, zlib.error, struct.error) as error:
        raise ValueError("Unreadable or invalid private folder") from error


def review(folder: Path) -> frozenset[str]:
    _check(folder.absolute().parent == PRIVATE and folder.absolute() in _listings(),
           "Expected a listing inside the private Quixel source directory")
    return frozenset(_inventory(folder))


def _listings():
    # Inspect the same private inventory on every export, including a clean
    # checkout with no asset changes. Never make this a caller-supplied flag.
    try:
        info = PRIVATE.lstat()
    except FileNotFoundError:
        return ()
    _check(PRIVATE.resolve() == PRIVATE and stat.S_ISDIR(info.st_mode)
           and info.st_uid == os.getuid() and not info.st_mode & 0o077, "Unsafe private source folder")
    return tuple(sorted(PRIVATE.iterdir()))


def inventory_id():
    """Pin the reviewed records in a private workspace seal, without copying them."""
    folders = _listings()
    if not folders:
        return None
    identity = hashlib.sha256()
    for folder in folders:
        record = folder/"rights.json"
        _check(record.resolve() == record and record.is_file() and record.stat().st_size <= 1 << 20,
               "Missing or unsafe private source record")
        identity.update(hashlib.sha256(record.read_bytes()).digest())
    return identity.hexdigest()


def check_exports(entries, *, package=False):
    """Check (destination, SHA-256, path) triples without disclosing the source inventory."""
    protected = {digest: path for folder in _listings() for digest, path in _inventory(folder).items()}
    # Match an embedded whole file by prefix and then its complete digest.
    # Never reject a game texture merely for sharing the same PNG header.
    anchors = {}
    for digest, source in protected.items():
        with source.open("rb") as f:
            anchors.setdefault(f.read(32), []).append((os.fstat(f.fileno()).st_size, digest))
    for name, digest, path in entries:
        if digest is None:
            continue
        target = Path(name.casefold())
        _check(digest not in protected and target.name not in ("rights.json", "entitlement.txt")
               and not {"quixel", "megascans", "megaplants"}.intersection(target.parts),
               "Private source or receipt in export")
        if path is None or not (protected or package):
            continue
        with path.open("rb") as stream:
            size = os.fstat(stream.fileno()).st_size
            if not size:
                continue
            with mmap.mmap(stream.fileno(), 0, access=mmap.ACCESS_READ) as body:
                # These entry points take unpacked inputs and Unity data. A
                # renamed or prefixed ZIP can hide a compressed protected file
                # from exact-byte matching. Do not extract untrusted archives.
                if body[:4] == b"PK\x03\x04" or body.find(b"PK\x05\x06", max(0, size-65557)) >= 0:
                    _check(not zipfile.is_zipfile(stream), "Uninspected archive in export")
                if package:
                    # Unity incorporates native kits. Loose authoring files
                    # have no game consumer, even under a replacement name.
                    head = body[:4096].lstrip()
                    _check(target.suffix not in {".usd", ".usda", ".usdc", ".usdz", ".blend", ".fbx"}
                           and not head.startswith((b"#usda ", b"PXR-USDC", b"BLENDER", b"Kaydara FBX Binary"))
                           and not (b"www.fab.com/listings/" in head and b"Quixel" in head),
                           "Raw authoring or entitlement data in player")
                if size <= 1024 and body[:7] == b"version":
                    _check(not any(b"oid sha256:" + key.encode() in body[:] for key in protected),
                           "Private source LFS pointer in export")
                for prefix, candidates in anchors.items():
                    offset = body.find(prefix)
                    while offset >= 0:
                        for length, expected in candidates:
                            if offset + length <= size:
                                _check(hashlib.sha256(memoryview(body)[offset:offset+length]).hexdigest() != expected,
                                       "Extractable private source or derivative in export")
                        offset = body.find(prefix, offset + 1)


def main(args=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    try:
        print(json.dumps(sorted(review(parser.parse_args(args).folder))))
    except ValueError as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
