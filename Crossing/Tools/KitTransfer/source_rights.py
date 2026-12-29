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
        return {name: (digest, root / name) for name, (_, digest) in contents.items()}
    except (OSError, OverflowError, RecursionError, zlib.error, struct.error) as error:
        raise ValueError("Unreadable or invalid private folder") from error


# Reviewed product inputs belong to the revision, not every item a developer
# has ever acquired. Only public source descriptions and game asset hashes
# belong here. Private entitlements are referenced by opaque review keys.
PRODUCTS = Path(__file__).with_name("products.json")
PRODUCTS_SHA256 = "cfcca2053f1bb47e14b5f2c89537b620b21f25540b5ebb271617b44d51dba92b"
PRODUCT_KEY = "Crossing/Tools/KitTransfer/" + PRODUCTS.name
ASSETS = "Crossing/Assets/"


def _record(path, *, private=False):
    try:
        info = path.lstat()
        _check(path.resolve(strict=True) == path and stat.S_ISREG(info.st_mode)
               and info.st_size <= 1 << 20 and info.st_nlink == 1
               and not info.st_mode & 0o022 and info.st_uid == os.getuid(), "Unsafe provenance record")
        if private:
            parent = path.parent.stat()
            _check(parent.st_uid == os.getuid() and not (parent.st_mode | info.st_mode) & 0o077
                   and not any(os.path.lexists(p / ".git") or os.path.lexists(p / ".crossing-source.json")
                               for p in path.parents), "Expected private project review outside source")
        with os.fdopen(os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK), "rb") as stream:
            _check(os.path.samestat(info, os.fstat(stream.fileno())), "Changed provenance record")
            data = stream.read((1 << 20) + 1)
        _check(len(data) == info.st_size, "Provenance record changed during review")
        record = json.loads(data, object_pairs_hook=_unique)
        _check(type(record) is dict, "Invalid provenance record")
        return record, hashlib.sha256(data).hexdigest()
    except (OSError, RecursionError, UnicodeError, json.JSONDecodeError) as error:
        raise ValueError("Missing or invalid project provenance") from error


def _digest(value):
    return type(value) is str and re.fullmatch("[a-f0-9]{64}", value)


def _private_review(key, version, manifest):
    # The original as-of transcript remains immutable. This current decision
    # pins that exact version to the reviewed game products. Neither one alone
    # can grant a new export. Never enumerate other projects or listings.
    try:
        scope, current = _record(PRIVATE.parent / "Crossing" / (key + ".json"), private=True)
        _check(set(scope) == {"listing", "version", "decision", "reviewer", "rightsSHA256", "productsSHA256"}
               and scope["decision"] == "current" and scope["version"] == version
               and scope["productsSHA256"] == manifest and _digest(scope["rightsSHA256"])
               and type(scope["reviewer"]) is str and scope["reviewer"].strip()
               and type(scope["listing"]) is str and re.fullmatch(
                   r"[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}", scope["listing"]),
               "Missing or changed private source approval")
        folder = PRIVATE / scope["listing"]
        _private_root()
        records = _inventory(folder)
        reviewed, digest = _record(folder / "rights.json")
        _check(scope["rightsSHA256"] == digest and reviewed["version"] == version
               and records["rights.json"][0] == digest, "Missing or changed private source review")
        return current, records
    except (OSError, ValueError) as error:
        raise ValueError("Missing or changed private source inventory") from error


def _private_root():
    _check(PRIVATE.is_dir() and PRIVATE.resolve(strict=True) == PRIVATE
           and PRIVATE.stat().st_uid == os.getuid() and not PRIVATE.stat().st_mode & 0o077,
           "Expected owner-private Quixel source directory")


def review(folder: Path) -> frozenset[str]:
    _check(folder.absolute().parent == PRIVATE, "Expected a listing inside the private Quixel source directory")
    _private_root()
    return frozenset(digest for digest, _ in _inventory(folder).values())


def _scope():
    manifest, digest = _record(PRODUCTS)
    _check(digest == PRODUCTS_SHA256 and set(manifest) == {
               "schema", "project", "sources", "protected", "products", "masters", "inspection"}
           and type(manifest["schema"]) is int and manifest["schema"] == 1 and manifest["project"] == "Crossing"
           and all(type(manifest[k]) is dict for k in ("sources", "protected", "products", "masters", "inspection"))
           and manifest["products"], "Unknown or changed reviewed product inventory")
    identity = hashlib.sha256(bytes.fromhex(digest))
    origins, protected = set(), {}
    for namespace in ("sources", "protected"):
        for key, row in sorted(manifest[namespace].items()):
            _check(re.fullmatch("[a-zA-Z0-9][a-zA-Z0-9_-]{0,79}", key) and key not in origins
                   and type(row) is dict and set(row) == {"status", "version", "terms"}
                   and type(row["version"]) is str and row["version"].strip()
                   and row["status"] == "current", "Held, revoked or unknown product origin")
            origins.add(key)
            if namespace == "protected":
                _check(row["terms"] == "Fab Standard License", "Unknown protected origin")
                receipt, records = _private_review(key, row["version"], digest)
                identity.update(bytes.fromhex(receipt))
                for hash_, path in records.values():
                    protected[hash_] = path
            else:
                _check(row["terms"] in ("CC0-1.0", "Crossing", "Unity project"),
                       "Unknown game asset terms")
    # The existing editable-master contracts own the exact import digests,
    # including their metadata. Pin the contract once, never copy its table.
    products = manifest["products"]
    for name, row in manifest["masters"].items():
        _check(re.fullmatch(r"Blender/(?:(?:Masters|Leads)/)?[A-Za-z0-9_-]+\.json", name)
               and type(row) is list and len(row) >= 2, "Missing master origin")
        contract, stamp = _record(PRODUCTS.parent / name)
        _check(stamp == row[0] and contract.get("version") == 1 and contract.get("name") == Path(name).stem
               and _digest(contract.get("blend_sha256")) and type(contract.get("inputs")) is dict
               and contract["inputs"], "Missing or changed master contract")
        for key, h in contract["inputs"].items():
            _check(key not in products, "Ambiguous asset owner")
            products[key] = [h, *row[1:]]
    used = set()
    for key, row in products.items():
        _check(key.startswith(ASSETS) and key == Path(key).as_posix() and ".." not in Path(key).parts
               and type(row) is list and len(row) >= 2 and _digest(row[0])
               and all(type(source) is str and source in origins for source in row[1:])
               and len(set(row[1:])) == len(row)-1, "Unresolved game asset or source")
        used.update(row[1:])
    _check(used == origins, "Review scope does not match product dependencies")
    inspection = manifest["inspection"]
    for name, pair in inspection.items():
        _check(name in products and name.endswith((".shader", ".hlsl")) and type(pair) is list
               and len(pair) >= 2 and pair[0] == products[name][0] and all(map(_digest, pair))
               and len(set(pair)) == len(pair), "Unreviewed diagnostic transformation")
    return identity.hexdigest(), products, protected, inspection


def inventory_id():
    """A seal always pins the project, even with explicitly zero protected listings."""
    return _scope()[0]


def _product(name, digest, products, inspection):
    if name.casefold() == PRODUCT_KEY.casefold():
        _check(name == PRODUCT_KEY and digest == PRODUCTS_SHA256, "Changed project inventory")
    if not name.casefold().startswith(ASSETS.casefold()):
        return
    if name in products:
        _check(products[name][0] == digest or digest in inspection.get(name, ()),
               "Wrong reviewed product revision: " + name)
        return
    # Sources, import settings and generated diagnostics are bound to the
    # source seal. Never let a new payload in Resources or StreamingAssets
    # escape because its extension resembles an input to a compiler.
    parts = Path(name).parts
    packaged = any(x.casefold() in ("resources", "streamingassets") for x in parts[2:-1])
    _check(name.startswith(ASSETS) and
           (name.endswith(".meta") or not packaged and
            (name.endswith((".cs", ".asmdef", ".compute", ".hlsl", ".shader"))
             or name in (ASSETS+"Client/link.xml", ASSETS+"Valley/SOURCES.md",
                         ASSETS+"Editor/AtlasMotion.json",
                         ASSETS+"Settings/PC_RPAsset.asset"))),
           "Unreviewed asset outside product inventory: " + name)


def require_products(files, *, prepared=False):
    """Final source cut. Require the complete product set, not just a valid subset."""
    identity, products, _, inspection = _scope()
    _check(files.get(PRODUCT_KEY) == PRODUCTS_SHA256, "Missing or changed project inventory")
    manifest, digest = _record(PRODUCTS)
    _check(digest == PRODUCTS_SHA256, "Project approval changed during verification")
    for key, row in manifest["masters"].items():
        _check(files.get("Crossing/Tools/KitTransfer/"+key) == row[0], "Wrong editable master contract")
    for name, row in products.items():
        _check(files.get(name) == row[0] or prepared and files.get(name) in inspection.get(name, ()),
               "Missing or changed packaged product: " + name)
    return identity


def check_exports(entries, *, package=False):
    """Check (destination, SHA-256, path) triples without disclosing the source inventory."""
    identity, products, protected, inspection = _scope()
    # Match an embedded whole file by prefix and then its complete digest.
    # Never reject a game texture merely for sharing the same PNG header.
    anchors = {}
    for digest, source in protected.items():
        with source.open("rb") as f:
            anchors.setdefault(f.read(32), []).append((os.fstat(f.fileno()).st_size, digest))
    streamed = {name.removeprefix(ASSETS+"StreamingAssets/"): row[0]
                for name, row in products.items() if name.startswith(ASSETS+"StreamingAssets/")}
    for name, digest, path in entries:
        if digest is None:
            continue
        target = Path(name.casefold())
        _check(digest not in protected and target.name not in ("rights.json", "entitlement.txt")
               and not {"quixel", "megascans", "megaplants"}.intersection(target.parts),
               "Private source or receipt in export")
        if not package:
            _product(name, digest, products, inspection)
        elif "streamingassets" in target.parts:
            prefix = "Contents/Resources/Data/StreamingAssets/"
            _check(name.startswith(prefix) and streamed.pop(name[len(prefix):], None) == digest,
                   "Unreviewed or changed StreamingAssets payload")
        _check(path is not None, "Missing export input")
        with path.open("rb") as stream:
            _check(hashlib.file_digest(stream, "sha256").hexdigest() == digest, "Changed export input")
            if not (protected or package):
                continue
            stream.seek(0)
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
    _check(not package or not streamed, "Missing reviewed StreamingAssets payload")
    return identity


def main(args=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    try:
        print(json.dumps(sorted(review(parser.parse_args(args).folder))))
    except ValueError as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
