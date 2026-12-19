"""Keep deferred people outside the player, including indirect Unity dependencies."""
import hashlib
import json
from pathlib import Path
import re


ROOT = Path(__file__).resolve().parents[1]
RULES = Path(__file__).with_name("Atlas") / "retired-figures.json"


def check(project=ROOT, rules=RULES):
    policy = json.loads(rules.read_bytes())
    if policy.get("schema") != 1 or not policy["kits"] or not policy["masters"]:
        raise ValueError("Missing retired figure definitions")
    archive = project / "SourceAssets/DeferredFigures"
    assets = project / "Assets"
    names = set(policy["kits"])
    originals = [archive / "Kits" / (name + suffix) for name in names
                 for suffix in (".mat", ".prefab")]
    originals.extend(archive / "People" / (name + ".fbx") for name in policy["masters"])
    ids = set()
    copies = {}
    for path in originals:
        if not path.is_file() or path.is_symlink():
            raise ValueError(f"Missing archived figure {path}")
        if path.suffix != ".mat":
            copies.setdefault(path.stat().st_size, set()).add(hashlib.sha256(path.read_bytes()).digest())
    for meta in archive.rglob("*.meta"):
        guid = re.search(rb"^guid: ([a-f0-9]{32})$", meta.read_bytes(), re.M)
        if not guid or guid[1] in ids:
            raise ValueError(f"Invalid archived Unity identity in {meta}")
        ids.add(guid[1])
    if not assets.is_dir() or not all(Path(str(p) + ".meta").is_file() for p in originals):
        raise ValueError("Missing game assets or figure import metadata")
    for path in assets.rglob("*"):
        if not path.is_file():
            continue
        suffix = path.suffix.lower()
        if suffix in {".prefab", ".mat", ".fbx"}:
            if path.stem in names:
                raise ValueError(f"Retired figure in game assets {path}")
            possible = copies.get(path.stat().st_size)
            if possible and hashlib.sha256(path.read_bytes()).digest() in possible:
                raise ValueError(f"Copied figure in game assets {path}")
        if suffix in {".meta", ".prefab", ".asset", ".unity", ".mat", ".controller",
                      ".overridecontroller", ".anim", ".playable", ".rendertexture"}:
            if ids.intersection(re.findall(rb"\bguid:\s*([a-f0-9]{32})\b", path.read_bytes())):
                raise ValueError(f"Reference to an archived figure in {path}")
        if suffix == ".cs":
            for value in re.findall(r'"([^"\n]+)"', path.read_text(encoding="utf-8-sig")):
                if value.rsplit("/", 1)[-1] in names:
                    raise ValueError(f"Retired figure lookup in {path}")
    return len(ids)


if __name__ == "__main__":
    print("PASS archived decorative figures absent from play,", check(), "Unity identities checked")
