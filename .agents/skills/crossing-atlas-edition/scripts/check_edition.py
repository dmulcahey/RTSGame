#!/usr/bin/env python3
"""Read a selected Atlas supplement, reviewed originals and staged reader."""
import argparse, hashlib, json, re
from pathlib import Path


def check(ok, why):
    if not ok:
        raise ValueError(why)


def index(rows, key):
    result = {}
    for row in rows:
        k = row[key]
        check(isinstance(k, str) and k and k not in result, f"invalid or duplicate {key} {k!r}")
        result[k] = row
    return result


def digest(file):
    check(file.is_file() and not file.is_symlink(), f"missing or linked file {file}")
    return hashlib.sha256(file.read_bytes()).hexdigest()


def audit(edition, conversions, site):
    selected = edition / "selection.json"
    manifest = json.loads((edition/"manifest.json").read_text())
    check(manifest["status"]=="verified", "review incomplete")
    check(not manifest.get("pendingReview") and not manifest.get("unconfirmed"), "unresolved images")
    images = manifest["illustrations"]
    held = set(manifest["reviewHolds"])
    source = index(json.loads(selected.read_text())["items"],"id")
    rows = index(json.loads(conversions.read_text()),"file")
    js = (site/"plates.js").read_text().strip().removesuffix(";")
    parts = js.split(";\nconst plates=")
    check(len(parts)==2 and parts[0].startswith("const collectionIds="), "unknown reader format")
    cards = index(json.loads(parts[1]),"file")
    art = site/"art"
    check(art.is_dir() and not art.is_symlink(),"reader art directory missing or linked")
    leaks = held & (set(source)|set(cards)|{p.stem for p in art.iterdir()})
    check(not leaks,f"held IDs present {sorted(leaks)}")
    if "selectionSha256" in manifest:
        check(manifest["selectionSha256"]==digest(selected),"selection digest changed")
    check(len(source)==manifest["counts"]["selected"]>0 and set(source)==set(rows),"conversion set mismatch")
    check(set(source)=={k for k,v in images.items() if v.get("decision","yes")=="yes"},"approval set mismatch")
    for key, record in source.items():
        check(re.fullmatch(r"[A-Z]{2}-[A-Z][0-9]+",key),f"unexpected ID {key}")
        check(set(record)=={"id","file","title","faction","narrative"},f"unexpected fields {key}")
        src, converted = images[key], rows[key]
        relative = Path(key[:2])/(key+".png")
        check(Path(record["file"]).parts[-3:]==(edition.name,*relative.parts),f"original path {key}")
        check(record["file"]==src["file"] and (edition/relative).resolve().is_relative_to(edition.resolve()),f"source mismatch {key}")
        check(digest(edition/relative)==src["sha256"]==converted["original"],f"source image {key}")
        picture = art/(key+".webp")
        check(digest(picture)==converted["web"] and picture.stat().st_size==converted["bytes"],f"reader image {key}")
        card = cards[key]
        for private, public in (("title","title"),("narrative","story"),("faction","group")):
            check(record[private] and record[private]==card[public],f"reader {public} {key}")
    print(f"PASS {len(source)} selections, originals, encodings and captions. {len(held)} held IDs absent.")


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("edition","conversions","site"):
        parser.add_argument(name, type=Path)
    try:
        audit(**vars(parser.parse_args()))
    except (KeyError, TypeError, ValueError, OSError) as exc:
        raise SystemExit(f"FAIL {exc}")
