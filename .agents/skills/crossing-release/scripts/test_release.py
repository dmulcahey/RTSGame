"""Run without user applications or network dependencies. Supply --browser for a real copied guide."""
import fcntl
import gzip
import io
import json
import os
from pathlib import Path
import plistlib
import re
import shutil
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

import check_guide
import check_inputs
import release as rel


class HelperPurpose(unittest.TestCase):
    """Keep the packaged suite opt-in and sealed. Never sign or launch a host in these controls."""

    def test_helper_only_with_explicit_purpose(self):
        args = ["release.py", "helper", "/copy", "--helper-sha256", "host", "--checks-sha256", "dll"]
        with patch.object(rel, "exercise", return_value={}) as invoke, patch("sys.stderr", io.StringIO()), \
                patch("sys.stdout", io.StringIO()):
            for flags in ([], ["--purpose", "local"], ["--purpose", "typo"], ["--pur", "official"],
                          ["--purpose", "official"]*2):
                with self.subTest(flags=flags), patch("sys.argv", args+flags), self.assertRaises((SystemExit, ValueError)):
                    rel.main()
            invoke.assert_not_called()
            with patch("sys.argv", args+["--purpose", "official"]):
                rel.main()
            invoke.assert_called_once_with(Path("/copy"), "host", "dll", purpose="official")
            with patch("sys.argv", ["release.py", "signed", "/copy", "/peer"]), \
                    patch.object(rel, "signed", return_value={}) as signed:
                rel.main()
            signed.assert_called_once_with(Path("/copy"), Path("/peer"))
            invoke.assert_called_once()

    def fixture(self):
        import scenario
        import workspace
        from contextlib import nullcontext

        parent = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.enterContext(patch.object(tempfile, "tempdir", str(parent)))
        self.enterContext(patch("sys.stderr", io.StringIO()))
        self.root = parent / "sealed"
        self.root.mkdir(mode=0o700)
        project = self.root / "Crossing"
        host = project / "Builds/Stage" / rel.APP / "Contents" / rel.HOST
        host.parent.mkdir(parents=True)
        host.write_bytes(b"signed helper")
        self.host = rel.sha(host)
        dll = project / "Tests/bin/Release/net/Checks.dll"
        dll.parent.mkdir(parents=True)
        for ext in (".dll", ".deps.json", ".runtimeconfig.json"):
            dll.with_suffix(ext).write_text(ext)
        self.checks = rel.sha(dll)
        self.csproj = project / "Tests/Checks.csproj"
        self.csproj.write_text("<Project><TargetFramework>net</TargetFramework></Project>")
        info = self.root.stat()
        self.seal = self.root / workspace.SEAL
        self.seal.write_text(json.dumps(dict(version=1, device=info.st_dev, inode=info.st_ino,
            path=str(self.root), revision="a"*40, changes=[], files=workspace.files(self.root), executables=[],
            privateSources=workspace.source_rights.inventory_id())))
        for key in ("preflight", "require_counter_access", "_inherited"):
            self.enterContext(patch.object(scenario.isolation, key, return_value=False))
        self.enterContext(patch.object(scenario.isolation, "producer", return_value=nullcontext()))
        self.slot = self.enterContext(patch.object(scenario.isolation, "slot",
            side_effect=lambda *a, **kw: nullcontext({"pressure": {"degraded": False}})))
        self.enterContext(patch.object(scenario.submissions, "width", return_value=1))
        self.enterContext(patch.object(rel.toolchain, "resolve", return_value=dict(paths=dict(
            dotnet="dotnet", dotnet_root="/fake", codesign="codesign"))))
        self.enterContext(patch.object(rel.toolchain, "run"))
        self.enterContext(patch.object(rel.player_native, "Bindings"))
        self.enterContext(patch.object(rel, "inspect",
            return_value=({"Contents/" + rel.HOST: ["file", 0, self.host]}, "signature")))
        self.command = self.enterContext(patch.object(scenario.runner, "command"))
        return scenario

    def test_reject_before_queue(self):
        self.fixture()
        args = self.root, self.host, self.checks
        with self.assertRaisesRegex(ValueError, "official"):
            rel.exercise(*args, purpose="local")
        for host, dll in (("wrong", self.checks), (self.host, "wrong")):
            with self.assertRaisesRegex(ValueError, "Wrong"):
                rel.exercise(self.root, host, dll, purpose="official")
        self.csproj.write_text("<Project/>")
        with self.assertRaisesRegex(ValueError, "Staged input changed"):
            rel.exercise(*args, purpose="official")
        self.seal.unlink()
        with self.assertRaises(FileNotFoundError):
            rel.exercise(*args, purpose="official")
        self.slot.assert_not_called()
        self.command.assert_not_called()

    def test_jobs_isolated_and_bound_to_seal(self):
        self.fixture()
        launched = {}
        def run(argv, *, cwd, env, stdout, **kwargs):
            self.assertEqual(argv[2:-1], ["--purpose", "official", "scenario", "suite"])
            self.assertEqual(Path(env["HOME"]), cwd)
            self.assertEqual(rel.sha(cwd / "Builds/Host/CrossingServer"), self.host)
            self.assertEqual(rel.sha(argv[1]), self.checks)
            launched[argv[-1]] = (cwd, env["HOME"], env["CROSSING_RECORD_DIR"])
            stdout.write(b"PASS control\n")
            return rel.subprocess.CompletedProcess(argv, 0)
        self.command.side_effect = run
        result = rel.exercise(self.root, self.host, self.checks, purpose="official")
        self.assertEqual(set(result["passed"]), {"ROLE_HOST", "RECORDED_PAIR", "SAVE_HOST", "RIDGE_FOCUS"})
        self.assertEqual(set(result["passed"]), set(launched))
        self.assertEqual(result["source"], rel.sha(self.seal))
        self.assertFalse(Path(result["evidence"]).is_relative_to(self.root))
        for paths in zip(*launched.values()):
            self.assertEqual(len(set(paths)), 4)
        self.assertTrue(all(not cwd.exists() for cwd, _, _ in launched.values()))

    def test_missing_failed_or_substituted_case_blocks_verdict(self):
        scenario = self.fixture()
        self.command.return_value = rel.subprocess.CompletedProcess([], 0)  # no PASS
        with self.assertRaisesRegex(ValueError, "Failed or missing"):
            rel.exercise(self.root, self.host, self.checks, purpose="official")
        self.command.assert_called_once()
        for reports in ([], [(0, dict(ticket="other", status=0))],
                        [(0, dict(ticket="RIDGE_FOCUS", status=0))]*2):
            with patch.object(scenario.submissions, "completed", return_value=reports), self.assertRaises(ValueError):
                rel.exercise(self.root, self.host, self.checks, purpose="official")


class ProductInputs(unittest.TestCase):
    """Actual registration and source/rights guard, without signing or invoking a player."""

    def setUp(self):
        from contextlib import ExitStack
        import workspace
        from KitTransfer.test_source_rights import Example
        self.base = Path(self.enterContext(tempfile.TemporaryDirectory(dir="/private/tmp"))).resolve()
        grants = self.base / "Quixel"
        grants.mkdir(mode=0o700)
        self.enterContext(patch.object(rel.source_rights, "PRIVATE", grants))
        self.source = Example(grants)
        self.source.bind(self.enterContext(ExitStack()), rel.source_rights)
        self.root = self.base / "approved"
        self.peer = self.base / "copy"
        self.peer.mkdir(mode=0o700)
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(self.base/"registry")))
        def export(folder, _revision):
            for name, data in ((self.source.key, self.source.permitted), (self.source.key+".meta", b"meta"),
                               (rel.source_rights.PRODUCT_KEY, self.source.project.read_bytes())):
                target = folder/name
                target.parent.mkdir(exist_ok=True, parents=True)
                target.write_bytes(data)
            return workspace.files(folder)
        with patch.object(workspace, "git", return_value=b"a"*40), patch.object(workspace, "export", export):
            workspace.create(self.root, "HEAD")
        self.assets = self.root/"Crossing"/"Builds/Stage"/rel.APP/"Contents/Resources/Data/resources.assets"
        self.assets.parent.mkdir(parents=True)
        self.assets.write_bytes(self.source.permitted)

    def test_presign_and_approval_change(self):
        rel.check_unsigned_stage(self.root)
        receipt = {"productReview": rel.source_rights.inventory_id()}
        with patch.object(rel, "_compare_signed_payload", return_value=receipt) as binary:
            self.assertEqual(rel.signed(self.root, self.peer), receipt)
            binary.assert_called_once()
            def revoke(*_args):
                self.source.review.write_text(json.dumps(self.source.approval | {"decision": "revoked"}))
                return receipt
            binary.side_effect = revoke
            with self.assertRaisesRegex(ValueError, "private source"):
                rel.signed(self.root, self.peer)
            binary.reset_mock()
            with self.assertRaisesRegex(ValueError, "private source"):
                rel.signed(self.root, self.peer)
            binary.assert_not_called()

    def test_presign_inventory(self):
        self.assets.write_bytes(self.source.permitted + self.source.image.read_bytes())
        with self.assertRaisesRegex(ValueError, "Extractable"):
            rel.check_unsigned_stage(self.root)
        self.assets.write_bytes(self.source.permitted)
        extra = self.assets.with_name("unknown.bin")
        extra.write_bytes(b"not commissioned")
        with self.assertRaisesRegex(ValueError, "unreviewed package"):
            rel.check_unsigned_stage(self.root)
        extra.unlink()
        rel.check_unsigned_stage(self.root)
        (self.root/self.source.key).write_bytes(b"wrong version")
        with self.assertRaisesRegex(ValueError, "product revision"):
            rel.check_unsigned_stage(self.root)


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
        stream = self.data / "Resources/Data/StreamingAssets/field-rules.json"
        stream.parent.mkdir(parents=True)
        stream.write_bytes((rel.ROOT / "Crossing/Assets/StreamingAssets/field-rules.json").read_bytes())
        tools = {"file": "/usr/bin/file"}
        with patch.object(rel, "signature", return_value="fixture") as signature, \
                patch.object(self.bindings, "check_exports") as exports:
            self.assertEqual(rel.inspect(self.app, tools, bindings=self.bindings)[1], "fixture")
            exports.assert_called_once_with(self.data / rel.PLUGIN)
            exports.side_effect = ValueError("Missing CrossingPrivatePublish")
            with self.assertRaisesRegex(ValueError, "CrossingPrivatePublish"):
                rel.inspect(self.app, tools, bindings=self.bindings)
            signature.assert_called_once_with(self.app, tools)
        self.check_private_sources(tools)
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

    def check_private_sources(self, tools):
        # An unchanged ordinary Stage must be inspected on every call. Use a
        # valid native fixture and modify only what the source guard observes.
        from contextlib import ExitStack
        from KitTransfer.test_source_rights import Example, compressed, png
        folder = self.app.parent / "Quixel"
        with ExitStack() as stack, patch.object(rel.source_rights, "PRIVATE", folder), \
                patch.object(rel, "signature", return_value="fixture"), \
                patch.object(self.bindings, "check_exports"):
            def inspect():
                return rel.inspect(self.app, tools, bindings=self.bindings)

            original = inspect()
            path = self.data / "Resources/Data/resources.assets"
            path.write_bytes(b"#usda 1.0\ndef Mesh")
            with self.assertRaisesRegex(ValueError, "Raw authoring"):
                inspect()
            path.unlink()
            folder.mkdir(mode=0o700)
            item = Example(folder)
            item.bind(stack, rel.source_rights)
            stream = self.data / "Resources/Data/StreamingAssets/field-rules.json"
            with self.assertRaisesRegex(ValueError, "StreamingAssets"):
                inspect()
            stream.unlink()
            # An incorporated texture with the same header is still legal.
            allowed = b"native payload\0" + png(b"xyz") + bytes(8192)
            path.write_bytes(allowed)
            self.assertEqual(inspect()[1], "fixture")
            path.write_bytes(allowed + compressed(item.mesh.read_bytes()))
            with self.assertRaisesRegex(ValueError, "archive"):
                inspect()
            path.unlink()
            for source in (item.mesh, item.image, item.entitlement, item.license, item.rights):
                data = source.read_bytes()
                for name, payload in ((source.name, data), (path.name, data),
                                      (path.name, allowed + data + b"other bytes")):
                    with self.subTest(source=source.name, destination=name, size=len(payload)):
                        probe = path.with_name(name)
                        probe.write_bytes(payload)
                        try:
                            with self.assertRaisesRegex(ValueError, "Private source|Extractable"):
                                inspect()
                        finally:
                            probe.unlink()
            stream.write_bytes((rel.ROOT / "Crossing/Assets/StreamingAssets/field-rules.json").read_bytes())
        self.assertEqual(rel.inventory(self.app), original[0])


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
        source = (rel.ROOT / "Crossing/Assets/Core/RidgeConfig.cs").read_text()
        version, = re.findall(r"public\s+const\s+int\s+[^;{}]*?\bVersion\s*=\s*(\d+)", source)
        rows = "# Outer bridge limit [1..9] step 1 live\nouterLimit=4\n"
        rules.write_text(f"version={version}\n" + rows)
        catalogue.write_text(good)
        self.assertEqual(check_guide.reference(self.root)[1][0][4], "4")
        for invalid in (good.replace("4", "10"), good.replace("4", "3"), good.replace("True", "False"),
                        good.replace("0\t", "1\t"), good + good):
            catalogue.write_text(invalid)
            with self.assertRaises(ValueError):
                check_guide.reference(self.root)
        catalogue.write_text(good)
        for wrong in ("0", str(int(version) + 1), "unknown"):
            rules.write_text(f"version={wrong}\n" + rows)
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
        # Native comparison rediscovers bindings. A replica has no source seal and cannot issue signed evidence.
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
                rel._compare_signed_payload(copy, peer)
            except ValueError as exc:
                if cause not in str(exc):
                    raise
                print("PASS rejected", key, cause, flush=True)
            else:
                raise ValueError(f"Missed changed input {key}")
            shutil.copy2(root / "Crossing" / key, target)
        try:
            rel.signed(copy, peer)
        except (FileNotFoundError, ValueError):
            pass
        else:
            raise ValueError("Unsigned replica must not substitute for the sealed source")
        if rel._compare_signed_payload(copy, peer) != report:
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
