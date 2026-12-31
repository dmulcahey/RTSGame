"""Check the native Mac player dependency before Unity imports or packages it."""
import hashlib
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
BUNDLE = Path("Assets/Plugins/CrossingWindow.bundle")
RECEIPT = Path("Builds/Tools/CrossingWindow.sha")


# GpuClock ships in Assets under a diagnostic define. WatchMetal adds its
# imports only in a staged inspection. Neither belongs in ordinary player code.
GPU_PROBES = ("CrossingGpuEvent", "CrossingGpuRead", "CrossingGpuReserve")
WATCH_PROBES = ("CrossingMetalEvent", "CrossingMetalCopy", "CrossingMetalReply")
PRIVATE_BINDINGS = GPU_PROBES + WATCH_PROBES

# Independent minimum for startup, durable writes, recording and the helper.
# Dropping both sides of one of these contracts must still fail discovery.
REQUIRED = frozenset((
    "CrossingOnMainThread",
    "CrossingPrivateOpen", "CrossingPrivateWrite", "CrossingPrivateSync", "CrossingPrivateClose", "CrossingPrivatePublish",
    "CrossingDigestCreate", "CrossingDigestUpdate", "CrossingDigestFinal", "CrossingDigestClose",
    "CrossingServerSpawn", "CrossingServerWait", "CrossingServerRead", "CrossingServerWrite", "CrossingServerClose",
))


class Bindings:
    """Discover one frozen project's imports once per package operation, never at module import."""

    def __init__(self, root=ROOT):
        imports = set()
        for path in (root / "Assets").rglob("*.cs"):
            if path.is_symlink():
                raise ValueError(f"Linked player source {path}")
            source = path.read_text(encoding="utf-8-sig")
            if "DllImport" not in source:
                continue
            # Require a literal module and direct extern for this bundle.
            # An unrecognized declaration cannot silently lower the package requirements.
            modules = re.findall(r'\bDllImport(?:Attribute)?\s*\(\s*(?:"([^"]+)"\s*(?=[,)]))?', source)
            names = re.findall(r'\bDllImport(?:Attribute)?\s*\(\s*"CrossingWindow"\s*\)\s*\]\s+'
                               r'(?:private|internal|public)\s+static\s+extern\s+\w+\s+(\w+)\s*\(', source)
            if "" in modules or len(names) != modules.count("CrossingWindow"):
                raise ValueError(f"Unrecognized native player binding in {path.name}")
            imports.update(names)
        missing = sorted((REQUIRED | set(GPU_PROBES)) - imports)
        if missing:
            raise ValueError(f"Missing native player declarations {missing}")
        self.imports = frozenset(imports)
        self.ordinary = tuple(sorted(imports.difference(PRIVATE_BINDINGS)))

    def check_exports(self, plugin):
        if plugin.is_symlink() or not plugin.is_file():
            raise ValueError(f"Missing native plug-in {plugin}")
        exports = subprocess.check_output(["/usr/bin/nm", "-gjU", str(plugin)], text=True).splitlines()
        missing = sorted(self.imports - {name[1:] for name in exports if name.startswith("_")})
        if missing:
            raise ValueError(f"Native player bindings do not match {missing}")


def verify_player(contents):
    """Check the actual Apple silicon IL2CPP package before accepting or measuring it."""
    data = contents / "Resources/Data"
    native = contents / "Frameworks/GameAssembly.dylib"
    metadata = data / "il2cpp_data/Metadata/global-metadata.dat"
    for path in (contents / "MacOS/The Crossing", contents / "Frameworks/UnityPlayer.dylib", native):
        if path.is_symlink() or not path.is_file() or subprocess.check_output(
                ["/usr/bin/lipo", "-archs", str(path)], text=True).strip() != "arm64":
            raise ValueError(f"Expected a thin arm64 player binary at {path}")
    if any((data / "Managed" / name).exists() for name in ("Assembly-CSharp.dll", "Crossing.Core.dll", "Crossing.Link.dll")):
        raise ValueError("Ambiguous Mac player has both native and Mono game assemblies")
    if metadata.is_symlink() or not metadata.is_file():
        raise ValueError("Missing IL2CPP metadata")
    with metadata.open("rb") as stream:
        if stream.read(4) != b"\xaf\x1b\xb1\xfa" or len(stream.read(4)) != 4:
            raise ValueError("Invalid IL2CPP metadata")
    return native, metadata


def check(root=ROOT, record=False):
    paths = [root / "Tools/pointer.sh", root / "Tools/player_native.py",
             *sorted((root / "Native").glob("*.[cm]")), *sorted((root / "Native").glob("*.mm")), root / BUNDLE]
    if any(p.is_symlink() or not p.is_file() for p in paths):
        raise ValueError("Missing native player dependency")
    digest = "".join(f"{hashlib.sha256(p.read_bytes()).hexdigest()}  {p.relative_to(root)}\n" for p in paths)
    receipt = root / RECEIPT
    if receipt.is_symlink() or not record and (not receipt.is_file() or receipt.read_text() != digest):
        raise ValueError("Stale native player dependency")
    Bindings(root).check_exports(root / BUNDLE)
    if record:
        receipt.write_text(digest)


if __name__ == "__main__":
    if len(sys.argv) == 3 and sys.argv[1] == "--player" and sys.argv[2] in ("Stage", "Diagnostics"):
        try:
            verify_player(ROOT / "Builds" / sys.argv[2] / "The Crossing.app/Contents")
        except (OSError, ValueError, subprocess.CalledProcessError) as error:
            sys.exit(f"Rebuild the Apple silicon IL2CPP player. {error}")
        sys.exit(0)
    if sys.argv[1:] not in ([], ["--record"]):
        sys.exit("Use Tools/pointer.sh [--check]")
    try:
        check(record=len(sys.argv) > 1)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"{error}. Rebuild with Tools/pointer.sh")
