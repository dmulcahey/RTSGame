"""Run without user applications or network dependencies. Supply --browser for a real copied guide."""
import fcntl
import gzip
import json
import os
from pathlib import Path
import plistlib
import shutil
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

import check_guide
import check_inputs
import release as rel


class StagePlayer(unittest.TestCase):
    """Use small Mach-O and IL2CPP fixtures. Only the independent signed-copy tests accept real signatures."""

    @classmethod
    def setUpClass(cls):
        cls.bindings = rel.player_native.Bindings()

    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.app = Path(temp.name).resolve() / rel.APP
        self.data = self.app / "Contents"
        self.native = self.data / "Frameworks/GameAssembly.dylib"
        self.metadata = self.data / "Resources/Data/il2cpp_data/Metadata/global-metadata.dat"
        self.native.parent.mkdir(parents=True)
        self.metadata.parent.mkdir(parents=True)
        self.code = b"\0" + b"".join(name.encode() + b"\0" for name in (*rel.MODULES, *self.bindings.ordinary))
        self.native.write_bytes(self.code)
        self.identifiers = self.code + b"".join(name.encode() + b"\0" for name in rel.REQUIRED)
        self.metadata.write_bytes(self.payload(self.identifiers))

    @staticmethod
    def payload(names):
        # A literal and a longer identifier must not stand in for an exact identifier.
        literals = b"DiagnosticPacket\0OpenLibrary\0"
        start = 548 + len(literals)
        other = struct.pack("<III", start + len(names), 0, 0)
        return (struct.pack("<11I", 0xFAB11BAF, 112, 548, 0, 0, 548, len(literals), 2,
                            start, len(names), names.count(b"\0")) + other * 42 + literals + names)

    def test_markers(self):
        rel.player_markers(self.native, self.metadata, self.bindings)
        for marker in (*rel.PRIVATE, *rel.GPU_PROBES):
            with self.subTest(marker=marker), self.assertRaisesRegex(ValueError, "Private overlay"):
                self.metadata.write_bytes(self.payload(self.identifiers + marker.encode() + b"\0"))
                rel.player_markers(self.native, self.metadata, self.bindings)
        self.metadata.write_bytes(self.payload(self.identifiers))
        for marker in rel.player_native.PRIVATE_BINDINGS:
            self.native.write_bytes(self.code + marker.encode() + b"\0")
            with self.subTest(marker=marker), self.assertRaisesRegex(ValueError, f"Private overlay {marker} in GameAssembly"):
                rel.player_markers(self.native, self.metadata, self.bindings)
        for marker in (*rel.MODULES, *self.bindings.ordinary):
            self.native.write_bytes(self.code.replace(marker.encode(), b"Old"+marker.encode()))
            with self.subTest(marker=marker), self.assertRaisesRegex(ValueError, f"Missing {marker} in GameAssembly"):
                rel.player_markers(self.native, self.metadata, self.bindings)

    def test_metadata(self):
        for name in (*rel.MODULES, *self.bindings.ordinary, *rel.REQUIRED):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "Missing " + name):
                self.metadata.write_bytes(self.payload(self.identifiers.replace(name.encode(), b"Old" + name.encode())))
                rel.player_markers(self.native, self.metadata, self.bindings)
        blob = self.payload(self.identifiers)
        for bad in (blob[:8], blob[:-1], bytes(4) + blob[4:], blob[:4] + bytes(4) + blob[8:]):
            self.metadata.write_bytes(bad)
            with self.assertRaisesRegex(ValueError, "IL2CPP metadata"):
                rel.player_markers(self.native, self.metadata, self.bindings)

    @unittest.skipUnless(sys.platform == "darwin", "macOS package tools")
    def test_stage(self):
        def binary(kind, cpu=0x0100000C):
            return struct.pack("<8I", 0xFEEDFACF, cpu, 0, kind, 0, 0, 0, 0)

        for key, kind in ((rel.PLAYER, 2), (rel.HOST, 2), (rel.PLUGIN, 8), ("Frameworks/UnityPlayer.dylib", 6),
                          ("Frameworks/GameAssembly.dylib", 6)):
            path = self.data / key
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(binary(kind) + (self.code if path == self.native else b""))
            path.chmod(0o700)
        (self.data / "Info.plist").write_bytes(plistlib.dumps(dict(
            CFBundleIdentifier=rel.BUNDLE, CFBundleName="The Crossing", CFBundleExecutable="The Crossing",
            LSEnvironment={"MTL_HUD_ENABLED": "1"})))
        boot = self.data / rel.BOOT
        valid = ("gfx-enable-gfx-jobs=1\ngfx-enable-native-gfx-jobs=1\ngfx-threading-mode=4\n"
                 "wait-for-native-debugger=0\nhdr-display-enabled=1\n")
        boot.write_text(valid)
        tools = {"file": "/usr/bin/file"}
        with patch.object(rel, "signature", return_value="fixture") as signature, \
                patch.object(self.bindings, "check_exports") as exports:
            self.assertEqual(rel.inspect(self.app, tools, bindings=self.bindings)[1], "fixture")
            exports.assert_called_once_with(self.data / rel.PLUGIN)
            exports.side_effect = ValueError("Missing CrossingPrivatePublish")
            with self.assertRaisesRegex(ValueError, "CrossingPrivatePublish"):
                rel.inspect(self.app, tools, bindings=self.bindings)
            signature.assert_called_once_with(self.app, tools)
        for bad in (valid + "gfx-threading-mode=0\n", valid.replace("native-gfx-jobs=1", "native-gfx-jobs=0"),
                    valid.replace("gfx-threading-mode=4", "gfx-threading-mode=0")):
            boot.write_text(bad)
            with self.assertRaisesRegex(ValueError, "Wrong release settings"):
                rel.inspect(self.app, tools, bindings=self.bindings)
        boot.write_text(valid)
        managed = self.data / "Resources/Data/Managed/Assembly-CSharp.dll"
        managed.parent.mkdir()
        managed.write_bytes(self.code)
        with self.assertRaisesRegex(ValueError, "Ambiguous"):
            rel.inspect(self.app, tools, bindings=self.bindings)
        managed.unlink()
        self.native.write_bytes(binary(6, 0x01000007) + self.code)
        with self.assertRaisesRegex(ValueError, "arm64"):
            rel.inspect(self.app, tools, bindings=self.bindings)


class Fixtures(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.old, self.new = self.folder("before"), self.folder("candidate")
        for slot, payload in ((self.old, b"before"), (self.new, b"candidate")):
            p = slot / "bin"
            p.mkdir()
            (p / "helper").write_bytes(payload)
            (p / "helper").chmod(0o700)

    def folder(self, name):
        p = self.root / name
        p.mkdir(mode=0o700)
        return p

    def copy(self):
        return rel.Rehearsal(self.root, self.old, self.new)

    def test_exchange_and_interruption(self):
        replica = self.copy()
        old = replica.current.stat()
        def interrupt():
            self.assertTrue(replica.current.samefile(replica.root / "Current"))
            self.assertEqual((replica.current / "bin/helper").read_bytes(), b"candidate")
            raise KeyboardInterrupt
        with self.assertRaises(KeyboardInterrupt):
            replica.trial(interrupt)
        self.assertTrue(os.path.samestat(old, replica.current.stat()))
        replica.verify(replica.before, replica.after)
        manifests = []
        for path in self.old, self.new:
            p = path.with_suffix(".json")
            p.write_text(json.dumps({"bin/helper": rel.sha(path / "bin/helper")}))
            manifests.append(p)
        self.assertTrue(rel.rehearse(self.old, self.new, *manifests)["restored"])
        with self.assertRaisesRegex(ValueError, "Wrong payload"):
            rel.rehearse(self.old, self.new, *reversed(manifests))

    def test_active_owner_or_changed_identity(self):
        replica = self.copy()
        with replica.owner.open() as file:
            fcntl.flock(file, fcntl.LOCK_EX)
            with self.assertRaisesRegex(ValueError, "Active owner"):
                replica.trial(self.fail)
        replica.owner.rename(replica.root / "replaced")
        replica.owner.touch(mode=0o600)
        with self.assertRaisesRegex(ValueError, "owner identity"):
            replica.trial(self.fail)
        replica.verify(replica.before, replica.after)

    def test_changed_slot_identity_with_identical_files(self):
        replica = self.copy()
        copy = replica.root / "elsewhere"
        replica.current.rename(copy)
        shutil.copytree(copy, replica.current)
        with self.assertRaisesRegex(ValueError, "slot identity"):
            replica.trial(self.fail)

    def test_reject_changes_in_either_slot(self):
        for side in ("current", "pending"):
            for tamper in (lambda p: p.write_bytes(b"replacement"), lambda p: p.chmod(0o600),
                           lambda p: (p.parent / "extra").touch()):
                replica = self.copy()
                tamper(getattr(replica, side) / "bin/helper")
                with self.assertRaisesRegex(ValueError, "mismatch"):
                    replica.trial(self.fail)

    def test_links_and_unowned_directories(self):
        evil = self.old / "escape"
        evil.symlink_to(self.new)
        with self.assertRaisesRegex(ValueError, "link"):
            self.copy()
        evil.unlink()
        evil.hardlink_to(self.new / "bin/helper")
        with self.assertRaisesRegex(ValueError, "link"):
            self.copy()
        self.old.chmod(0o755)
        with self.assertRaisesRegex(ValueError, "private owner"):
            self.copy()

    def test_manifests_and_gzip(self):
        p = self.root / "test.json"
        data = {"bin/data": "f" * 64}
        for encoder in (bytes, gzip.compress):
            p.write_bytes(encoder(json.dumps(data).encode()))
            self.assertEqual(data, check_inputs.read_manifest(p))
        for bad in (b'{"x":1,"x":1}', b'{}', b'{"x":42}', b'{"../escape":"' + b"e"*64 + b'"}'):
            p.write_bytes(bad)
            with self.assertRaises(ValueError):
                check_inputs.read_manifest(p)

    def test_historical_inventory(self):
        revision = "a"*40
        paths = {}
        for key in rel.BINARIES:
            p = self.root / rel.APP / "Contents" / key
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_bytes(key.encode())
            p.chmod(0o700)
            paths[rel.APP + "/Contents/" + key] = rel.sha(p)
        rows = rel.inventory(self.root / rel.APP)
        receipt = dict(commit=revision, counts=dict(file=len(paths), directory=len(rows) - len(paths)),
                       details=dict(CFBundleIdentifier=rel.BUNDLE, CFBundleName=rel.APP[:-4]), files=rows)
        (self.root / "receipt.json").write_text(json.dumps(receipt))
        companions = {k:"d"*64 for k in rel.GUIDE}
        p = self.root / "installed-files.json.gz"
        p.write_bytes(gzip.compress(json.dumps({**paths, **companions}).encode()))
        meta = dict(revision=revision, files=len(paths)+len(companions), status="verified", signed=dict(cdhash="c"*40),
                    manifestSHA256=rel.sha(p), companion=companions, path="../never-use-me")
        (self.root / "installed.json").write_text(json.dumps(meta))
        (self.root / "codesign.txt").write_text(f"CDHash={'c'*40}\nIdentifier={rel.BUNDLE}\nSignature=adhoc\n")
        self.assertEqual(rel.history(self.root, revision)["identity"], revision)
        with self.assertRaisesRegex(ValueError, "commit"):
            rel.history(self.root, "b"*40)
        rows["Contents/" + rel.HOST][2] = "e"*64
        (self.root / "receipt.json").write_text(json.dumps(receipt))
        with self.assertRaisesRegex(ValueError, "payload mismatch"):
            rel.history(self.root, revision)
        meta["version"] = 42
        (self.root / "installed.json").write_text(json.dumps(meta))
        with self.assertRaisesRegex(ValueError, "version"):
            rel.history(self.root, revision)

    def test_content_and_catalogue(self):
        for bad in ("/Users/visitor", "../secret", "%2e%2e%2fsecret", "https&#58;//example.invalid",
                    "/private/tmp", "design/review/QA", "file:///profile"):
            with self.assertRaisesRegex(ValueError, "Private"):
                check_guide.safe_text(bad)
        catalogue = self.root / "catalogue.tsv"
        rules = self.root / "rules.txt"
        good = ("index\tgroup\tkey\tlabel\tvalue\tmin\tmax\tstep\tlive\tunit\n"
                "0\tCrossings\touterLimit\tOuter bridge limit\t4\t1\t9\t1\tTrue\t\n")
        rules.write_text("version=17\n# Outer bridge limit [1..9] step 1 live\nouterLimit=4\n")
        catalogue.write_text(good)
        self.assertEqual(check_guide.reference(self.root)[1][0][4], "4")
        for invalid in (good.replace("4", "10"), good.replace("4", "3"), good.replace("True", "False"),
                        good.replace("0\t", "1\t"), good + good):
            catalogue.write_text(invalid)
            with self.assertRaises(ValueError):
                check_guide.reference(self.root)
        catalogue.write_text(good)
        rules.write_text(rules.read_text().replace("17", "999"))
        with self.assertRaisesRegex(ValueError, "version"):
            check_guide.reference(self.root)

    def test_missing_browser(self):
        with patch.dict(os.environ, PLAYWRIGHT_BROWSERS_PATH=str(self.root / "absent")):
            with self.assertRaisesRegex(ValueError, "Chromium|Playwright|Node|node|arm64|Apple silicon"):
                rel.toolchain.resolve("browser")


def signed_tests(root, peer):
    """Corrupt only throwaway replicas of a signed build. Never touch the approved inputs."""
    report = rel.signed(root, peer)
    print("PASS signed build", json.dumps(report, sort_keys=True), flush=True)
    with tempfile.TemporaryDirectory(dir=root) as tmp:
        copy = Path(tmp)
        project = copy / "Crossing"
        app = Path("Builds/Stage") / rel.APP
        shutil.copytree(root / "Crossing" / app, project / app)
        host = Path("Builds/Host/CrossingServer")
        plugin = Path("Assets/Plugins/CrossingWindow.bundle")
        for key in (host, plugin):
            (project / key).parent.mkdir(parents=True)
            shutil.copy2(root / "Crossing" / key, project / key)
        # signed() discovers bindings from the candidate project, including on replicas.
        for src in (root / "Crossing/Assets").rglob("*.cs"):
            dest = project / src.relative_to(root / "Crossing")
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(src, dest)
        # Independent valid Mach-O bytes with the wrong identity.
        wrong = project / app / "Contents" / rel.PLAYER
        for key, cause in ((host, "Stale signed native input"), (plugin, "Stale signed native input"),
                           (app / "Contents" / rel.HOST, "failed"),
                           (app / "Contents/Resources/Data/boot.config", "Wrong release settings")):
            target = project / key
            if target.name == "boot.config":
                target.write_text("gfx-threading-mode=0")
            else:
                shutil.copy2(wrong, target)
            try:
                rel.signed(copy, peer)
            except ValueError as exc:
                if cause not in str(exc):
                    raise
                print("PASS rejected", key, cause, flush=True)
            else:
                raise ValueError(f"Missed changed input {key}")
            shutil.copy2(root / "Crossing" / key, target)
        if rel.signed(copy, peer) != report:
            raise ValueError("Restored signature or payload mismatch")
        print("PASS restored signed replica")


def browser_tests(directory, export, commit):
    """Operate on copies of actual pages. Retain only diagnostics, never a persistent profile."""
    data = check_guide.check(directory, export, commit)
    print("PASS", json.dumps(data, sort_keys=True), flush=True)
    cases = [
        ("review.html", '<a href="#does-not-exist">bad</a>', "Broken or escaping link"),
        ("settings.html", '<style>body{min-width:4100px}</style>', "layout"),
        ("review.html", '<script>fetch(["ht","tps","://blocked.invalid"].join("")).catch(()=>{})</script>', "Blocked"),
        ("review.html", '<a href="../private">escape</a>', "escaping"),
        ("settings.html", '<!-- /Users/private/log -->', "Private"),
        ("settings.html", '<script>items[0][4]="999"</script>', "Embedded catalogue"),
        ("rules.txt", "outerLimit=2", "independent"),
    ]
    for name, addition, expected in cases:
        with tempfile.TemporaryDirectory(dir=directory.parent) as tmp:
            fixture = Path(tmp) / "copy"
            shutil.copytree(directory, fixture)
            with (fixture / name).open("a") as out:
                out.write(addition)
            try:
                check_guide.check(fixture, export, commit)
            except ValueError as exc:
                if expected not in str(exc):
                    raise
                print("PASS rejected", name, expected, flush=True)
            else:
                raise ValueError("Missed guide control " + expected)


if __name__ == "__main__":
    if sys.argv[1:2] == ["--signed"]:
        signed_tests(Path(sys.argv[2]), Path(sys.argv[3]))
    elif sys.argv[1:2] == ["--browser"]:
        browser_tests(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4])
    else:
        unittest.main()
