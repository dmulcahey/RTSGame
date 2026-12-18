#!/usr/bin/env python3
"""Compare an exact build manifest to one committed Crossing source tree."""
from __future__ import annotations
import argparse, gzip, hashlib, json, subprocess
from pathlib import Path


def checked_pairs(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate key {key}")
        result[key] = value
    return result


def read_manifest(file: Path):
    raw = file.read_bytes()
    if raw.startswith(b"\x1f\x8b"):
        raw = gzip.decompress(raw)
    data = json.loads(raw, object_pairs_hook=checked_pairs)
    if not isinstance(data, dict) or not data:
        raise ValueError("expected a path to SHA-256 mapping")
    for key, value in data.items():
        if not isinstance(value, str) or len(value) != 64 or any(c not in "0123456789abcdef" for c in value):
            raise ValueError(f"expected lowercase SHA-256 for {key}")
        if Path(key).is_absolute() or str(Path(key)) != key or ".." in Path(key).parts or "\\" in key:
            raise ValueError(f"unexpected path {key}")
    return data

def main():
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("manifest", type=Path, help="release-inputs.json.gz or source.json")
    ap.add_argument("--repo", type=Path, default=Path.cwd())
    ap.add_argument("--commit", default="HEAD", help="Git commit to verify")
    args = ap.parse_args()
    expected = read_manifest(args.manifest)

    def git(*parts):
        return subprocess.check_output(["git","--no-optional-locks","-C",str(args.repo), *parts])

    rev = git("rev-parse","--verify","--end-of-options",args.commit+"^{commit}").decode().strip()
    blobs = {}
    for rec in git("ls-tree","-rz",rev,"--","Crossing","benchmark").split(b"\0"):
        if not rec:
            continue
        meta, key = rec.split(b"\t",1)
        mode, kind, obj = meta.split()
        if mode not in (b"100644",b"100755") or kind!=b"blob":
            raise ValueError(f"unexpected source type in {key!r}")
        blobs[key.decode("utf8")] = obj
    changed = sorted(set(expected)^set(blobs))
    if changed:
        raise ValueError(f"{len(changed)} missing or extra input names, first {changed[:4]}")
    wrong = []
    order = sorted(blobs)
    with subprocess.Popen(["git", "--no-optional-locks", "-C", str(args.repo), "cat-file", "--batch"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE) as proc:
        for key in order:
            proc.stdin.write(blobs[key]+b"\n")
            proc.stdin.flush()
            row = proc.stdout.readline().split()
            if len(row)!=3 or row[:2]!=[blobs[key],b"blob"]:
                raise ValueError(f"missing Git object for {key}")
            value = proc.stdout.read(int(row[2]))
            if len(value)!=int(row[2]) or proc.stdout.read(1)!=b"\n":
                raise ValueError(f"truncated Git object for {key}")
            if hashlib.sha256(value).hexdigest()!=expected[key]:
                wrong.append(key)
        proc.stdin.close()
        if proc.wait()!=0:
            raise ValueError("git cat-file failed")
    if wrong:
        raise ValueError(f"{len(wrong)} changed input digests, first {wrong[:4]}")
    print(f"PASS {rev} {len(order)} committed inputs. Check the installed app and working files separately.")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, subprocess.CalledProcessError) as exc:
        raise SystemExit(f"FAIL {exc}")
