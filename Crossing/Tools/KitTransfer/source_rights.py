"""Check the reviewed game products and any applicable private Quixel grants.

Use ~/Library/Developer/Crossing/Sources/Quixel/<listing-uuid> outside Git.
Keep the returned digests private. See test_source_rights.py for the schema.
This verifies consistency with the retained records, not their authenticity.
Keep the official entitlement and applicable terms with the private evidence.
"""
import argparse
from contextlib import contextmanager
from datetime import datetime, timezone
import hashlib
import io
import json
import mmap
import os
from pathlib import Path
import pwd
import re
import stat
import struct
import subprocess
from typing import NamedTuple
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
        records, contents, anchors, names = {}, {}, {}, set()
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
                        anchors[relative] = (data[:32], len(data))
                    _unchanged(info, os.fstat(f.fileno()))
        _check(records.keys() == RECORDS and any(k.startswith("original/") for k in contents),
               "Missing records or original")
        _audit(root.name, records, contents)
        return {name: (digest, anchors[name]) for name, (_, digest) in contents.items()}
    except (OSError, OverflowError, RecursionError, zlib.error, struct.error) as error:
        raise ValueError("Unreadable or invalid private folder") from error


# Reviewed product inputs belong to the revision, not every item a developer
# has ever acquired. Only public source descriptions and game asset hashes
# belong here. Private entitlements are referenced by opaque review keys.
PRODUCTS = Path(__file__).with_name("products.json")
PRODUCT_KEY = "Crossing/Tools/KitTransfer/" + PRODUCTS.name
ASSETS = "Crossing/Assets/"
GENERATED_PLUGIN = ASSETS + "Plugins/CrossingWindow.bundle"


def _unchanged(before, after):
    _check(os.path.samestat(before, after) and before.st_size == after.st_size
           and before.st_ctime_ns == after.st_ctime_ns and before.st_mtime_ns == after.st_mtime_ns
           and after.st_nlink == 1, "Changed export input during verification")


@contextmanager
def _input(path):
    """Read the direct file once. Never follow a substituted parent or leaf."""
    path = path.absolute()
    before = path.lstat()
    flags = getattr(os, "O_NOFOLLOW_ANY", 0)
    _check(stat.S_ISREG(before.st_mode) and before.st_nlink == 1 and ".." not in path.parts
           and (flags or path.resolve(strict=True) == path), "Unsafe export input or link")
    with os.fdopen(os.open(path, os.O_RDONLY | os.O_NONBLOCK | (flags or os.O_NOFOLLOW)), "rb") as stream:
        _unchanged(before, os.fstat(stream.fileno()))
        yield stream, before
        _unchanged(before, os.fstat(stream.fileno()))
        _unchanged(before, path.lstat())
        _check(flags or path.resolve(strict=True) == path, "Replaced export input path")


def _record(path, *, private=False):
    try:
        with _input(path) as (stream, info):
            _check(path.is_absolute() and info.st_size <= 1 << 20 and not info.st_mode & 0o022
                   and info.st_uid == os.getuid(), "Unsafe provenance record")
            if private:
                parent = path.parent.stat()
                _check(parent.st_uid == os.getuid() and not (parent.st_mode | info.st_mode) & 0o077
                       and not any(os.path.lexists(p / ".git") or os.path.lexists(p / ".crossing-source.json")
                                   for p in path.parents), "Expected private project review outside source")
            data = stream.read((1 << 20) + 1)
        _check(len(data) == info.st_size, "Provenance record changed during review")
        record = json.loads(data, object_pairs_hook=_unique)
        _check(type(record) is dict, "Invalid provenance record")
        return record, hashlib.sha256(data).hexdigest()
    except (OSError, RecursionError, UnicodeError, json.JSONDecodeError) as error:
        raise ValueError("Missing or invalid project provenance") from error


def _digest(value):
    return type(value) is str and re.fullmatch("[a-f0-9]{64}", value)


class _GrantReview(NamedTuple):
    stamp: str
    manifest: str
    terms: str
    files: dict[str, tuple[str, tuple[bytes, int]]]


def _private_review(key, version, manifest=None):
    # The original as-of transcript remains immutable. This current decision
    # pins that exact version to the reviewed game products. Neither one alone
    # can grant a new export. Never enumerate other projects or listings.
    try:
        scope, current = _record(PRIVATE.parent / "Crossing" / (key + ".json"), private=True)
        _check(set(scope) == {"listing", "version", "decision", "reviewer", "rightsSHA256", "productsSHA256"}
               and scope["decision"] == "current" and scope["version"] == version
               and _digest(scope["productsSHA256"])
               and (manifest is None or scope["productsSHA256"] == manifest) and _digest(scope["rightsSHA256"])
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
        terms = {k: value for k, value in scope.items() if k != "productsSHA256"}
        return _GrantReview(current, scope["productsSHA256"], _identity(terms), records)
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


def registered_source(root):
    """Authenticate a private copy even when the Editor holds its source lease."""
    marker = root / ".crossing-source.json"
    # An Editor can already own the exclusive source lease. Check the exact
    # descriptor against the lifecycle registration without locking it twice.
    import workspace_lifecycle as life
    with _input(marker) as (stream, info):
        _check(info.st_uid == os.getuid() and not info.st_mode & 0o077, "Unsafe source seal")
        seal = json.load(stream, object_pairs_hook=_unique)
        life.check_seal(root, seal)
        copied = root.stat()
        _check((seal["path"], seal["device"], seal["inode"], seal["version"]) ==
               (str(root), copied.st_dev, copied.st_ino, 1), "Unregistered project copy")
        source = seal["sourceCheckout"]
        origin = Path(source["path"])
        here = origin.stat()
        _check((here.st_dev, here.st_ino) == (source["device"], source["inode"])
               and origin != root and not os.path.lexists(origin / marker.name),
               "Changed source checkout")
        expected = seal["files"][PRODUCT_KEY]
        _check(_digest(expected), "Invalid registered project inventory")
        return seal


def _review_origin(root):
    if not os.path.lexists(root / ".crossing-source.json"):
        return root, None
    seal = registered_source(root)
    return Path(seal["sourceCheckout"]["path"]), seal["files"][PRODUCT_KEY]


def _reviewed_blob(origin, *, include_registry=False):
    """Only reviewed main owns ordinary approval. Never consult the selected HEAD."""
    repo = origin / ".git"
    for path in (origin, repo):
        info = path.lstat()
        _check(stat.S_ISDIR(info.st_mode) and path.resolve(strict=True) == path
               and info.st_uid == os.getuid() and not info.st_mode & 0o022,
               "Unsafe product review origin")

    def git(*args, data=b""):
        # Ignore inherited Git redirects, replacements, hooks and network fetches.
        return subprocess.run(["/usr/bin/git", "--git-dir=" + str(repo),
                               "--no-optional-locks", "--no-lazy-fetch", "--no-replace-objects", *args],
                              cwd=origin, input=data, check=True, capture_output=True, timeout=10,
                              env={"PATH": os.defpath, "GIT_CONFIG_NOSYSTEM": "1",
                                   "GIT_CONFIG_GLOBAL": os.devnull, "GIT_ALLOW_PROTOCOL": ""}).stdout

    main = "refs/heads/main"
    reset = "refs/crossing/reviewed-products"
    refs = {}
    for row in git("for-each-ref", "--format=%(refname) %(objectname) %(objecttype) %(symref)",
                   "--", main, reset).decode().splitlines():
        name, commit, kind, symref = row.split(" ", 3)
        _check(name in (main, reset) and name not in refs and not symref and kind == "commit"
               and re.fullmatch("[a-f0-9]{40}|[a-f0-9]{64}", commit), "Invalid product review ref")
        refs[name] = commit
    _check(main in refs, "Missing reviewed main")
    # Address immutable objects even if another job changes refs during this read.
    query = (refs[main] + ":" + PRODUCT_KEY).encode()
    keys = [query]
    if reset in refs:
        keys.append((refs[reset] + ":" + PRODUCT_KEY).encode())
    reply = io.BytesIO(git("cat-file", "--batch", data=b"\n".join(keys) + b"\n"))
    header = reply.readline()
    prior = header == query + b" missing\n"
    if prior:
        # The reset owner pinned the reviewed tree before the registry existed
        # on main. This authority ends when main moves off that exact base.
        _check(reset in refs, "Missing reviewed product registry")
        header = reply.readline()
    _, kind, size = header.split()
    _check(kind == b"blob" and 0 < int(size) <= 1 << 20, "Invalid reviewed product object")
    data = reply.read(int(size))
    _check(len(data) == int(size) and reply.read(1) == b"\n", "Incomplete reviewed product object")
    if prior:
        reviewed = json.loads(data, object_pairs_hook=_unique)
        _check(reviewed["sources"]["Crossing"]["version"] == refs[main],
               "Reset review does not cover this main revision")
    digest = hashlib.sha256(data).hexdigest()
    return (json.loads(data, object_pairs_hook=_unique), digest) if include_registry else digest


def _trusted_checkout():
    root = Path(__file__).absolute().parents[3]
    _check(PRODUCTS == root / PRODUCT_KEY and root.resolve(strict=True) == root,
           "Foreign product registry")
    return _review_origin(root)


def _reviewed_digest():
    try:
        origin, expected = _trusted_checkout()
        approved = _reviewed_blob(origin)
        if expected is not None:
            _check(expected == approved == _record(origin / PRODUCT_KEY)[1],
                   "Changed registered product review")
        return approved
    except (OSError, KeyError, TypeError, UnicodeError, RecursionError, subprocess.SubprocessError) as error:
        raise ValueError("Missing or changed trusted project source") from error


def _current_registry(selected, sources):
    # Compare both the reviewed reference and any pending local change.
    # A local hold applies immediately, but local edits cannot grant rights.
    try:
        origin, _ = _trusted_checkout()
        registry, digest = _reviewed_blob(origin, include_registry=True)
        current, working = _record(origin / PRODUCT_KEY)
        if working != digest:
            _require_managed_lineage(current, selected, sources)
        return registry, digest
    except (OSError, KeyError, TypeError, UnicodeError, RecursionError, subprocess.SubprocessError) as error:
        raise ValueError("Missing or changed trusted project source") from error


def _identity(value):
    data = json.dumps(value, sort_keys=True, separators=(",", ":")).encode()
    return hashlib.sha256(data).hexdigest()


class _Project(NamedTuple):
    identity: str
    products: dict[str, str]
    protected: dict[str, tuple[bytes, int]]
    inspection: dict[str, list[str]]
    manifest: str
    masters: dict[str, str]
    restricted: dict[str, set[str]]
    grants: dict[str, tuple[str, str]]
    lineage: dict
    managed_terms: dict
    source_rows: dict


# Reviewed source identities: a versioned set of provider files, a project
# commit, or the exact Unity/URP versions. A license name alone is insufficient.
SOURCE_VERSIONS = {
    "CC0-1.0": r"https://[a-zA-Z0-9.-]+/[^@\s]+@[a-f0-9]{64}",
    "Crossing": r"[a-f0-9]{40}|[a-f0-9]{64}",
    "Unity project": r"\d+\.\d+\.\d+[a-z]\d+ / URP \d+\.\d+(?:\.\d+)?",
}


def _scope():
    manifest, digest = _record(PRODUCTS)
    _check(digest == _reviewed_digest() and set(manifest) == {
               "schema", "project", "sources", "protected", "products", "masters", "inspection"}
           and type(manifest["schema"]) is int and manifest["schema"] == 1 and manifest["project"] == "Crossing"
           and all(type(manifest[k]) is dict for k in ("sources", "protected", "products", "masters", "inspection"))
           and manifest["products"], "Unknown or changed reviewed product inventory")
    identity = hashlib.sha256(bytes.fromhex(digest))
    origins, protected, masters, restricted, grants, lineage = set(), {}, {}, {}, {}, {}
    terms, source_rows, master_inputs = {}, {}, {}

    def bind(name, table, row_key, row):
        keys = sorted(key for key in row[1:] if type(key) is str and key in grants)
        lineage[name] = [keys, table, row_key, row]

    for namespace in ("sources", "protected"):
        for key, row in sorted(manifest[namespace].items()):
            _check(re.fullmatch("[a-zA-Z0-9][a-zA-Z0-9_-]{0,79}", key) and key not in origins
                   and type(row) is dict and set(row) == {"status", "version", "terms"}
                   and type(row["version"]) is str and row["version"].strip() and type(row["terms"]) is str
                   and row["status"] == "current", "Held, revoked or unknown product origin")
            origins.add(key)
            source_rows[key] = [namespace, row]
            if namespace == "protected":
                _check(row["terms"] == "Fab Standard License", "Unknown protected origin")
                review = _private_review(key, row["version"], digest)
                grants[key] = (row["version"], review.stamp)
                terms[key] = [row["version"], review.terms]
                identity.update(bytes.fromhex(review.stamp))
                for hash_, anchor in review.files.values():
                    protected[hash_] = anchor
            else:
                _check(row["terms"] in SOURCE_VERSIONS and
                       re.fullmatch(SOURCE_VERSIONS[row["terms"]], row["version"]),
                       "Unknown asset terms or unversioned source")
    # The existing editable-master contracts own the exact import digests,
    # including their metadata. Pin the contract once, never copy its table.
    products = manifest["products"]
    for name, row in manifest["masters"].items():
        _check(re.fullmatch(r"Blender/(?:(?:Masters|Leads)/)?[A-Za-z0-9_-]+\.json", name)
               and type(row) is list and len(row) >= 2, "Missing master origin")
        contract, stamp = _record(PRODUCTS.parent / name)
        _check(stamp == row[0] and type(contract.get("version")) is int and contract["version"] == 1
               and contract.get("name") == Path(name).stem
               and _digest(contract.get("blend_sha256")) and type(contract.get("inputs")) is dict
               and contract["inputs"], "Missing or changed master contract")
        key = "Crossing/Tools/KitTransfer/" + name
        blend = key.removesuffix(".json") + ".blend"
        masters[key] = stamp
        masters[blend] = contract["blend_sha256"]
        bind(key, "masters", name, row)
        bind(blend, "masters", name, row)
        for key, h in contract["inputs"].items():
            _check(key not in products, "Ambiguous asset owner")
            products[key] = [h, *row[1:]]
            master_inputs[key] = name
    used = set()
    for key, row in products.items():
        _check(key.startswith(ASSETS) and key == Path(key).as_posix() and ".." not in Path(key).parts
               and type(row) is list and len(row) >= 2 and _digest(row[0])
               and all(type(source) is str and source in origins for source in row[1:])
               and len(set(row[1:])) == len(row)-1, "Unresolved game asset or source")
        used.update(row[1:])
        if key in master_inputs:
            name = master_inputs[key]
            bind(key, "masters", name, manifest["masters"][name])
        else:
            bind(key, "products", key, row)
        _check(row[0] not in protected, "Private source or receipt in product inventory")
        if not key.endswith(".meta") and any(source in manifest["protected"] for source in row[1:]):
            restricted.setdefault(row[0], set()).add(key)
    _check(used == origins, "Review scope does not match product dependencies")
    inspection = manifest["inspection"]
    for name, pair in inspection.items():
        _check(name in products and name.endswith((".shader", ".hlsl")) and type(pair) is list
               and len(pair) >= 2 and pair[0] == products[name][0] and all(map(_digest, pair))
               and len(set(pair)) == len(pair), "Unreviewed diagnostic transformation")
    return _Project(identity.hexdigest(), {k: v[0] for k, v in products.items()},
                    protected, inspection, digest, masters, restricted, grants, lineage, terms, source_rows)


def _check_grants(grants, manifest):
    # Private approvals and originals remain mutable outside the source lease.
    # Recheck only those in use before returning a successful decision.
    for key, (version, receipt) in grants.items():
        current = _private_review(key, version, manifest)
        _check(current.stamp == receipt, "Changed private source approval during verification")


def _finish(scope):
    _check_grants(scope.grants, scope.manifest)
    return scope.identity


def inventory_id():
    """A seal always pins the project, even with explicitly zero protected listings."""
    return _scope().identity


def _product(name, digest, scope):
    if name.casefold() == PRODUCT_KEY.casefold():
        _check(name == PRODUCT_KEY and digest == scope.manifest, "Changed project inventory")
    if name in scope.masters:
        _check(scope.masters[name] == digest, "Wrong editable master contract or source")
    if digest in scope.restricted:
        _check(name in scope.restricted[digest], "Private derivative outside product scope")
    if not name.casefold().startswith(ASSETS.casefold()):
        return
    if name in scope.products:
        _check(scope.products[name] == digest or digest in scope.inspection.get(name, ()),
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
    return _require_products(_scope(), files, prepared)


def _require_products(scope, files, prepared):
    _check(files.get(PRODUCT_KEY) == scope.manifest, "Missing or changed project inventory")
    for key, stamp in scope.masters.items():
        _check(files.get(key) == stamp, "Wrong editable master contract or source")
    for name, stamp in scope.products.items():
        _check(files.get(name) == stamp or prepared and files.get(name) in scope.inspection.get(name, ()),
               "Missing or changed packaged product: " + name)
    for name, digest in files.items():
        if name not in scope.products:
            _product(name, digest, scope)
    return scope.identity


def _inspect(body, target, protected, package):
    """Inspect the same bytes used for the digest, without extracting archives."""
    size = len(body)
    if body[:4] == b"PK\x03\x04" or body.find(b"PK\x05\x06", max(0, size-65557)) >= 0:
        probe = io.BytesIO(body) if isinstance(body, bytes) else body
        _check(not zipfile.is_zipfile(probe), "Uninspected archive in export")
    if package:
        # Unity incorporates native kits. Loose masters have no game consumer.
        head = body[:4096].lstrip()
        _check(target.suffix not in {".usd", ".usda", ".usdc", ".usdz", ".blend", ".fbx"}
               and not head.startswith((b"#usda ", b"PXR-USDC", b"BLENDER", b"Kaydara FBX Binary"))
               and not (b"www.fab.com/listings/" in head and b"Quixel" in head),
               "Raw authoring or entitlement data in player")
    if size <= 1024 and body[:7] == b"version":
        _check(not any(b"oid sha256:" + key.encode() in body[:] for key in protected),
               "Private source LFS pointer in export")
    # A common PNG header alone is harmless. Match the entire original or
    # reusable private derivative even when embedded in a larger payload.
    for expected, (prefix, length) in protected.items():
        offset = body.find(prefix)
        while offset >= 0:
            if offset + length <= size:
                with memoryview(body)[offset:offset+length] as candidate:
                    _check(hashlib.sha256(candidate).hexdigest() != expected,
                           "Extractable private source or derivative in export")
            offset = body.find(prefix, offset + 1)


def _verified_file(name, path, protected, *, package=False):
    _check(isinstance(name, str) and name and name == Path(name).as_posix()
           and ".." not in Path(name).parts and not name.startswith("/") and "\\" not in name,
           "Unsafe export destination")
    target = Path(name.casefold())
    _check(target.name not in ("rights.json", "entitlement.txt")
           and not {"quixel", "megascans", "megaplants"}.intersection(target.parts),
           "Private source or receipt in export")
    try:
        with _input(path) as (stream, info):
            if not info.st_size or not (protected or package):
                digest = hashlib.file_digest(stream, "sha256").hexdigest()
            elif package:
                # Keep large final player data mapped and independently checked.
                with mmap.mmap(stream.fileno(), 0, access=mmap.ACCESS_READ) as body:
                    digest = hashlib.sha256(body).hexdigest()
                    _check(digest not in protected, "Private source or receipt in export")
                    _inspect(body, target, protected, True)
            else:
                # Take one immutable snapshot for the full-file and leak tests.
                data = stream.read(info.st_size + 1)
                _check(len(data) == info.st_size, "Changed export input size")
                digest = hashlib.sha256(data).hexdigest()
                _check(digest not in protected, "Private source or receipt in export")
                _inspect(data, target, protected, False)
    except OSError as error:
        raise ValueError("Unsafe or changed export input") from error
    return digest


def _read_inputs(entries, protected, restricted):
    seen = set()
    for name, path in entries:
        _check(isinstance(name, str) and name.casefold() not in seen, "Duplicate export destination")
        _check(isinstance(path, Path) and path.is_absolute(), "Expected direct source input")
        seen.add(name.casefold())
        if name == GENERATED_PLUGIN:
            # pointer.sh builds this after sealing. Inspect the actual binary
            # with the active grants, but never add it to the source manifest.
            _check(path.as_posix().endswith("/" + name), "Wrong generated plugin location")
            digest = _verified_file(name, path, protected, package=True)
            _check(digest not in restricted, "Private derivative outside product scope")
            continue
        yield name, _verified_file(name, path, protected)


def checked_inputs(entries, *, managed_policy=None):
    """Check a source tree once. Accept paths only, never caller-supplied evidence."""
    scope = _scope()
    files = {}
    for name, digest in _read_inputs(entries, scope.protected, scope.restricted):
        _product(name, digest, scope)
        files[name] = digest
    identity = _finish(scope)
    if managed_policy is not None:
        _check(not managed_policy, "Expected an empty managed asset policy")
        lineage = {path: row for path, row in scope.lineage.items() if path in files}
        managed_policy.update(version=3, manifest=scope.manifest, lineage=lineage,
                              grants=scope.managed_terms, sources=scope.source_rows)
    return identity, files


def _require_managed_lineage(registry, selected, sources):
    _check(type(registry) is dict and registry.get("project") == "Crossing"
           and type(registry.get("schema")) is int and registry["schema"] == 1
           and all(type(registry.get(k)) is dict for k in ("sources", "protected", "products", "masters")),
           "Unknown current managed registry")
    for path, (_, table, name, row) in selected.items():
        _check(registry[table].get(name) == row and
               (table != "masters" or path not in registry["products"]),
               "Changed managed asset lineage: " + name)
        for key in row[1:]:
            namespace, origin = sources[key]
            alternate = "sources" if namespace == "protected" else "protected"
            _check(registry[namespace].get(key) == origin and key not in registry[alternate],
                   "Changed managed asset origin: " + key)


def checked_managed_lineage(names, policy):
    """Reconcile the selected public and protected origins with the registered seal."""
    files, manifest = policy["files"], policy["manifest"]
    _check(policy.get("version") == 3 and _digest(manifest) and files.get(PRODUCT_KEY) == manifest,
           "Changed managed asset approval")
    selected = {}
    for name in names:
        _check(isinstance(name, str) and _digest(files.get(name)) and
               (name.startswith(ASSETS) and name != GENERATED_PLUGIN or
                name.startswith("Crossing/Tools/KitTransfer/Blender/") and name.endswith((".json", ".blend"))),
               "Unknown managed asset input")
        entry = policy["lineage"].get(name)
        if entry is not None:
            selected[name] = entry
    if not selected:
        return selected, None
    registry, reviewed = _current_registry(selected, policy["sources"])
    _require_managed_lineage(registry, selected, policy["sources"])
    return selected, reviewed


def checked_managed_inputs(paths, policy):
    """Recheck consumed files and grants from a lifecycle-authenticated source seal."""
    entries = tuple(paths)
    files, manifest = policy["files"], policy["manifest"]
    selected, reviewed = checked_managed_lineage((name for name, _ in entries), policy)
    used = {key for entry in selected.values() for key in entry[0]}
    protected = {}
    grants, current_backlinks = {}, set()
    for key in sorted(used):
        version, terms = policy["grants"][key]
        current = _private_review(key, version)
        _check(current.terms == terms, "Changed managed asset grant")
        grants[key] = (version, current)
        if current.manifest != manifest:
            current_backlinks.add(current.manifest)
        for digest, anchor in current.files.values():
            protected[digest] = anchor
    _check(current_backlinks <= {reviewed}, "Unreviewed managed asset grant registry")

    # Read actual bytes through the same link, mutation and leak checks as
    # export. Exact accepted paths and hashes come from the sealed full scan.
    verified = {}
    for name, stamp in _read_inputs(entries, protected, {}):
        _check(stamp == files[name], "Changed managed asset: " + name)
        verified[name] = stamp
    for key, (version, prior) in grants.items():
        _check(_private_review(key, version).stamp == prior.stamp,
               "Changed private source approval during verification")
    return _identity([verified, selected, {key: review.terms for key, (_, review) in grants.items()}]), verified


def inspect_kit(entries, seal):
    """Check rights and leaks in private Editor data. Never issue a product approval.

    kit_editor compares every observed write to the independently sealed input
    and its finite set of permitted changes. Exporters still use checked_inputs.
    """
    scope = _scope()
    _check(seal.get("privateSources") == scope.identity, "Changed private source approval")
    _require_products(scope, seal["files"], prepared=False)
    files = {}
    for name, stamp in _read_inputs(entries, scope.protected, scope.restricted):
        if stamp in scope.restricted:
            _check(name in scope.restricted[stamp], "Private derivative outside product scope")
        files[name] = stamp
    _finish(scope)
    return files


def check_exports(entries, *, package=False):
    """Recheck every expected digest independently, including superseded layers."""
    scope = _scope()
    streamed = {name.removeprefix(ASSETS+"StreamingAssets/"): stamp
                for name, stamp in scope.products.items() if name.startswith(ASSETS+"StreamingAssets/")}
    for name, digest, path in entries:
        if digest is None:
            _check(not package and path is None, "Unverified export input")
            continue
        _check(path is not None and _digest(digest), "Missing export input")
        _check(_verified_file(name, path, scope.protected, package=package) == digest, "Changed export input")
        if not package:
            _product(name, digest, scope)
        elif "streamingassets" in Path(name.casefold()).parts:
            prefix = "Contents/Resources/Data/StreamingAssets/"
            _check(name.startswith(prefix) and streamed.pop(name[len(prefix):], None) == digest,
                   "Unreviewed or changed StreamingAssets payload")
    _check(not package or not streamed, "Missing reviewed StreamingAssets payload")
    return _finish(scope)


def main(args=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    try:
        print(json.dumps(sorted(review(parser.parse_args(args).folder))))
    except ValueError as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
