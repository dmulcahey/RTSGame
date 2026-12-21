"""Check the native Mac player dependency before Unity imports or packages it."""
import hashlib
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
BUNDLE = Path("Assets/Plugins/CrossingWindow.bundle")
RECEIPT = Path("Builds/Tools/CrossingWindow.sha")


def check(root=ROOT, record=False):
    paths = [root / "Tools/pointer.sh", root / "Tools/player_native.py",
             *sorted((root / "Native").glob("*.[cm]")), root / BUNDLE]
    if any(p.is_symlink() or not p.is_file() for p in paths):
        raise ValueError("Missing native player dependency")
    digest = "".join(f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.relative_to(root)}\n" for p in paths)
    receipt = root / RECEIPT
    if receipt.is_symlink() or not record and (not receipt.is_file() or receipt.read_text() != digest):
        raise ValueError("Stale native player dependency")
    imports = set()
    for path in (root / "Assets").rglob("*.cs"):
        source = path.read_text(encoding="utf-8-sig")
        count = len(re.findall(r'DllImport\s*\(\s*"CrossingWindow"', source))
        names = re.findall(r'DllImport\s*\(\s*"CrossingWindow"\s*\)\s*\]\s+'
                           r'(?:private|internal|public)\s+static\s+extern\s+\w+\s+(\w+)\s*\(', source)
        if len(names) != count:
            raise ValueError(f"Unrecognized native player binding in {path.name}")
        imports.update(names)
    exports = subprocess.check_output(["/usr/bin/nm", "-gjU", str(root / BUNDLE)], text=True).splitlines()
    missing = sorted(imports - {name[1:] for name in exports if name.startswith("_")})
    if not imports or missing:
        raise ValueError(f"Native player bindings do not match {missing}")
    if record:
        receipt.write_text(digest)


if __name__ == "__main__":
    if sys.argv[1:] not in ([], ["--record"]):
        sys.exit("Use Tools/pointer.sh [--check]")
    try:
        check(record=len(sys.argv) > 1)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"{error}. Rebuild with Tools/pointer.sh")
