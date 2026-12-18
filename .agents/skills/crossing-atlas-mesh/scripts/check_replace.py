"""Read-only guard for an in-place replacement of existing native mesh payloads."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

KITS = "Crossing/Assets/Valley/Resources/Valley/Kits"


def git(*args):
    return subprocess.check_output(["git", *args])


def revision(ref):
    if not re.fullmatch(r"[0-9a-f]{7,40}|HEAD", ref):
        raise ValueError("Supply a reviewed commit hash or HEAD")
    return git("rev-parse", "--verify", ref + "^{commit}").decode().strip()


def tree(commit):
    entries = git("ls-tree", "-r", "-z", commit, "--", KITS)
    files = {}
    for raw in entries.split(b"\0"):
        if not raw:
            continue
        info, path = raw.split(b"\t", 1)
        mode, kind, oid = info.split()
        if mode != b"100644" or kind != b"blob":
            raise ValueError(f"Unexpected entry {path!r}")
        files[path.decode().removeprefix(KITS + "/")] = oid.decode()
    if not files:
        raise ValueError("Run from the client repository root containing Crossing")
    return files


def inspect(before, after, expected):
    old, new = tree(before), tree(after)
    changed = {k for k in old.keys() | new.keys() if old.get(k) != new.get(k)}
    if old.keys() != new.keys():
        raise ValueError(f"Kit inventory changed {sorted(old.keys() ^ new.keys())}")
    if changed != set(expected):
        raise ValueError(f"Unexpected {sorted(changed - set(expected))}, missing {sorted(set(expected) - changed)}")
    records = []
    for name in sorted(changed):
        if not re.fullmatch(r"[a-zA-Z0-9_]+_LOD[0-9]+\.asset", name):
            raise ValueError(f"Only existing mesh payloads can change here, got {name}")
        meta = new.get(name + ".meta")
        if not meta:
            raise ValueError("Missing metadata for " + name)
        guid = re.findall(rb"^guid: ([0-9a-f]{32})\s*$", git("cat-file", "blob", meta), re.M)
        if len(guid) != 1:
            raise ValueError("Invalid metadata for " + name)
        pair = {}
        for key, version in (("before", old), ("after", new)):
            blob = git("cat-file", "blob", version[name])
            if not re.search(rb"^--- !u!43 &4300000\s*$", blob, re.M):
                raise ValueError("Expected a text-serialized Unity mesh with stable ID for " + name)
            pair[key] = hashlib.sha256(blob).hexdigest()
        records.append(dict(file=name, guid=guid[0].decode(), **pair))
    if len({r["guid"] for r in records}) != len(records):
        raise ValueError("Duplicate changed mesh GUID")
    return dict(before=before, after=after, files=len(new), unchanged=len(new)-len(changed),
                replaced=records, scope="Native file identities only. Visual approval is separate.")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("before")
    p.add_argument("after")
    p.add_argument("expected", nargs="+", help="Exact existing LOD asset filenames")
    args = p.parse_args()
    if len(set(args.expected)) != len(args.expected):
        p.error("Duplicate expected path")
    try:
        print(json.dumps(inspect(revision(args.before), revision(args.after), args.expected), indent=2))
    except (ValueError, subprocess.CalledProcessError) as e:
        print(f"Mesh replacement held. {e}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
