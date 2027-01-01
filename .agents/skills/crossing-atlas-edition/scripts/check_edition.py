"""Read-only audit of an Atlas supplement and the hosted reader's complete dist tree."""
import argparse
import csv
import hashlib
import json
from pathlib import Path
import re
import stat


# Renew only after independent editorial and rights review. For each approved
# commit in design/review/ridge-foundry/atlas-{,coast-}publication.json or
# studio/factions/guide-r1/scale/reader_source.py (LOCAL), hash the committed
# sites/crossing-reader/dist blobs as {relative POSIX path: [size, SHA256]}.
# Use fingerprint() below. Never derive approval from a proposed output tree.
READERS = {
    "c1cda8e059bd94503aa61e76090a3c461b11140287d39fd687389a35f0bba77a": ("finish",),
    "6fa12950f500a6cc68ec0c79f7719f41d38193493c621a940597b4e42066e5e4": ("finish", "coast"),
    "777048f0a2f60e4c591a3b31e97eca0c01fd868de7359165d5e1158ca51151d5": ("finish", "coast"),
}
# Recheck the underlying decisions even if the exported bytes are unchanged.
# fingerprint({filename: SHA256}) of manifest.json and selection.json under
# studio/factions/guide-r1 and each included chapter. Keep records private.
DECISIONS = {
    ".": "ddb8e7160a3ea5ae765aaefbf0d4d97b85998c27816e4fd16fb8eccfee4ac495",
    "finish": "aac583b817528439a6891c4f6272153e0de837eaa931949ea155caaab25956c8",
    "coast": "1dd5e8d1c84ea413e207b108ef85f80eabff85221b663e721f77b1784265845a",
}


def fingerprint(files):
    encoded = json.dumps(files, sort_keys=True, separators=(",", ":")).encode()
    return hashlib.sha256(encoded).hexdigest()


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
    check(stat.S_ISREG(file.lstat().st_mode), f"missing or linked file {file}")
    with file.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def approved(book, name="."):
    """Read only the bytes approved for this edition, including its holds."""
    check(name in DECISIONS, "unknown reader chapter")
    folder = book / name
    check(not book.is_symlink() and not folder.is_symlink(), "linked approval folder")
    files = {}
    for file in ("manifest.json", "selection.json"):
        path = folder / file
        check(stat.S_ISREG(path.lstat().st_mode), f"linked approval input {file}")
        files[file] = path.read_bytes()
    check(fingerprint({f: hashlib.sha256(b).hexdigest() for f,b in files.items()}) == DECISIONS[name],
          f"changed reader approval for {name}")
    return json.loads(files["manifest.json"]), json.loads(files["selection.json"])


def revision_one(book):
    """Historical book relationships. The typed roster owns the decisions, prose is for readers."""
    register, selection = approved(book)
    source = book.parent / "guide/manifest.json"
    check(register["source"] == "studio/factions/guide/manifest.json" and
          not source.parent.is_symlink() and stat.S_ISREG(source.lstat().st_mode), "guide source")
    raw = source.read_bytes()
    check(hashlib.sha256(raw).hexdigest() == register["sourceHash"], "changed original roster")
    original = json.loads(raw)
    check(all(type(r["version"]) is int and r["version"] == 1 for r in (original, register, selection)),
          "unexpected roster version")
    factions = index(register["factions"], "code")
    previous = index(original["factions"], "code")
    check(factions.keys() == previous.keys(), "different factions")
    reviewed = index(register["reviewed"], "id")
    selected = index(selection["items"], "id")
    check(all(r["reader"] in ("yes","hold") for r in reviewed.values()) and
          {k for k,r in reviewed.items() if r["reader"] == "yes"} == selected.keys(), "changed review set")
    for code, faction in factions.items():
        subjects = set()
        for current, old in (("subjects","assets"), ("companions","views"), ("components","components")):
            keys = index(faction[current], "id").keys()
            check(keys == index(previous[code][old], "id").keys() and not subjects.intersection(keys)
                  and all(k.startswith(code + "-") for k in keys), f"wrong {current} for {code}")
            subjects.update(keys)
        art = {k for k,r in reviewed.items() if r["faction"] == code}
        check(len(art) == len(faction["artwork"]) and art == set(faction["artwork"])
              and all(set(reviewed[k]["observed"]) <= subjects for k in art), f"changed evidence for {code}")
    log = book / "review/read.tsv"
    check(not log.parent.is_symlink() and stat.S_ISREG(log.lstat().st_mode), "missing review record")
    remaining = set(reviewed)
    with log.open(newline="", encoding="utf-8") as stream:
        for key, decision, coverage, _, _ in csv.reader(stream, delimiter="\t"):
            check(key in remaining and key[:2] in factions, f"unexpected review {key}")
            remaining.remove(key)
            row = reviewed[key]
            check(key[:2] == row["faction"] and decision == row["reader"] and
                  [key[:2]+"-"+s for s in coverage.split()] == row["observed"], f"wrong review {key}")
    check(not remaining, "missing reviews")
    return register, selection, original


def coastal_attempt(book, manifest, assets, coverage):
    """Retain the verified no-image decision even if the attempt notes are edited."""
    key = "CL-N03"
    attempt = book / "coast/CL/review/attempts.md"
    hold = manifest["reviewHolds"][key]
    check(manifest["version"] == 1 and manifest["status"] == "verified" and
          key not in assets and key not in manifest["illustrations"] and hold["file"] is None and
          hold["record"] == "studio/factions/guide-r1/coast/CL/review/attempts.md" and
          attempt.resolve() == attempt and attempt.is_file() and
          coverage["CL"]["patrol"] == manifest["coverage"]["CL"]["patrol"] == "CL-N08" and
          not any(key in group.values() for group in coverage.values()),
          "unverified coastal hold or replacement")
    return hold


def inventory(site):
    """Inspect types before reading staged bytes. Reject even ignored entries."""
    files = {}
    for folder in (site, site / "art"):
        check(stat.S_ISDIR(folder.lstat().st_mode), f"missing or linked reader directory {folder}")
        for path in folder.iterdir():
            if path == site / "art":
                continue
            info = path.lstat()
            key = path.relative_to(site).as_posix()
            check(stat.S_ISREG(info.st_mode) and info.st_nlink == 1 and not info.st_mode & 0o111,
                  f"unsafe reader entry {key}")
            check((folder == site and key in {"index.html", "plates.js", "app.js", "stories.js",
                                              "style.css", "scale.js"}) or
                  (folder != site and path.suffix == ".webp"), f"unexpected reader entry {key}")
            files[key] = (info.st_size, info.st_dev, info.st_ino, info.st_mtime_ns, info.st_ctime_ns)
    check("plates.js" in files, "missing reader plates.js")
    # The static host admits 256 MiB for the entire gallery. Bound reads before parsing.
    check(sum(entry[0] for entry in files.values()) <= 256 * 1024 * 1024, "oversized reader")
    return files


def verify_reader(site, edition, before, files):
    identity = fingerprint(files)
    chapters = READERS.get(identity, ())
    check(edition.name in chapters, f"unapproved reader paths or bytes for {edition.name}")
    for name in (".", *chapters):
        approved(edition.parent, name)
    check(inventory(site) == before, "reader changed during audit")
    return identity


def audit(edition, conversions, site):
    site = site.absolute()
    # macOS presents its system temporary roots through /private.
    for folder in (*reversed(site.parents), site):
        if folder.is_symlink():
            check(folder in (Path("/tmp"), Path("/var")) and folder.resolve() == Path("/private") / folder.name,
                  "linked reader path")
    before = inventory(site)
    selected = edition / "selection.json"
    check(not edition.is_symlink(), "linked approval folder")
    for record in (edition / "manifest.json", selected, conversions):
        check(stat.S_ISREG(record.lstat().st_mode), f"linked or irregular input {record.name}")
    manifest = json.loads((edition / "manifest.json").read_text())
    check(manifest["status"] == "verified", "review incomplete")
    check(not manifest.get("pendingReview") and not manifest.get("unconfirmed"), "unresolved images")
    images = manifest["illustrations"]
    held = set(manifest["reviewHolds"])
    source = index(json.loads(selected.read_text())["items"], "id")
    rows = index(json.loads(conversions.read_text()), "file")
    js = (site / "plates.js").read_text().strip().removesuffix(";")
    parts = js.split(";\nconst plates=")
    check(len(parts) == 2 and parts[0].startswith("const collectionIds="), "unknown reader format")
    cards = index(json.loads(parts[1]), "file")
    leaks = held & (set(source) | set(cards) | {Path(name).stem for name in before})
    check(not leaks, f"held IDs present {sorted(leaks)}")
    if "selectionSha256" in manifest:
        check(manifest["selectionSha256"] == digest(selected), "selection digest changed")
    check(len(source) == manifest["counts"]["selected"] > 0 and source.keys() == rows.keys(),
          "conversion set mismatch")
    check(source.keys() == {k for k, v in images.items() if v.get("decision", "yes") == "yes"},
          "approval set mismatch")
    files = {name: [info[0], digest(site / name)] for name, info in before.items()}
    for key, record in source.items():
        check(re.fullmatch(r"[A-Z]{2}-[A-Z][0-9]+", key), f"unexpected ID {key}")
        check(set(record) == {"id", "file", "title", "faction", "narrative"}, f"unexpected fields {key}")
        src, converted = images[key], rows[key]
        check(set(converted) == {"file", "bytes", "web", "original"}, f"unexpected conversion fields {key}")
        relative = Path(key[:2]) / (key + ".png")
        check(Path(record["file"]).parts[-3:] == (edition.name, *relative.parts), f"original path {key}")
        check(record["file"] == src["file"] and (edition / relative).resolve().is_relative_to(edition.resolve()),
              f"source mismatch {key}")
        check(digest(edition / relative) == src["sha256"] == converted["original"], f"source image {key}")
        check(files.get(f"art/{key}.webp") == [converted["bytes"], converted["web"]], f"reader image {key}")
        card = cards[key]
        for private, public in (("title", "title"), ("narrative", "story"), ("faction", "group")):
            check(record[private] and record[private] == card[public], f"reader {public} {key}")
    identity = verify_reader(site, edition, before, files)
    print(f"PASS {len(source)} selections, originals, encodings and captions. {len(held)} held IDs absent. "
          f"Reader dist: {len(files)} files, inventory SHA-256 {identity}.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("edition","conversions","site"):
        parser.add_argument(name, type=Path)
    try:
        audit(**vars(parser.parse_args()))
    except (KeyError, TypeError, ValueError, OSError) as exc:
        raise SystemExit(f"FAIL {exc}")
