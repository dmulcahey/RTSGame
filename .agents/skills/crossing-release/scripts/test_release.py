"""Run without user applications or network dependencies. Supply --browser for a real copied guide."""
import fcntl
import gzip
import hashlib
import io
import json
import os
from pathlib import Path
import plistlib
import shutil
import signal
import struct
import sys
import tempfile
import unittest
from unittest.mock import patch

import check_guide
import check_inputs
import release as rel


def fixture_rule_export(folder):
    """Independent compiled-export stand-in for focused Python controls."""
    header = "index\tgroup\tkey\tlabel\tvalue\tmin\tmax\tstep\tlive\tunit\n"
    catalogue = header + (
        "0\tCrossings\touterLimit\tOuter bridge limit\t4\t1\t9\t1\tTrue\t\n"
        "1\tScale\tcapacity\tMobile crews\t128\t1\t512\t1\tFalse\t\n"
        "2\tScale\tsiteLimit\tGround sites\t64\t1\t128\t1\tFalse\t\n")
    rules = ("version=37\n# Outer bridge limit [1..9] step 1 live\nouterLimit=4\n"
             "# Mobile crews [1..512] step 1 setup only\ncapacity=128\n"
             "# Ground sites [1..128] step 1 setup only\nsiteLimit=64\n")
    (folder / "catalogue.tsv").write_text(catalogue)
    (folder / "rules.txt").write_text(rules)
    receipt = dict(schema=1, version=37, protocol="DL77", count=3,
                   catalogue=hashlib.sha256(catalogue.encode()).hexdigest(),
                   rules=hashlib.sha256(rules.encode()).hexdigest())
    (folder / "reference.json").write_text(json.dumps(receipt))


class LocalAppComparison(unittest.TestCase):
    """Exercise the read-only CLI with independently specified package and receipt data."""

    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.app = root / rel.APP
        self.log = root / "sign.log"
        self.helper = self.app / "Contents" / rel.HOST
        self.helper.parent.mkdir(parents=True)
        content = b"signed helper fixture"
        self.helper.write_bytes(content)
        self.helper.chmod(0o700)
        self.cdhash = "b" * 40
        self.review = "c" * 64
        self.inspected_review = self.review
        digest = hashlib.sha256(content).hexdigest()
        rows = {"Contents": ["directory"], "Contents/Helpers": ["directory"],
                "Contents/Helpers/CrossingServer": ["file", len(content), digest, 0o700]}
        self.expected: dict[str, str | int] = {
            "version": 2, "cdhash": self.cdhash, "helper": digest, "entries": 3,
            "productReview": self.review,
            "payloadSHA256": hashlib.sha256(json.dumps(rows, sort_keys=True).encode()).hexdigest(),
        }
        self.valid_log = ('Stage signing output\n{"stage":"sign"}\n  ' + json.dumps(self.expected) +
                          "\nCrossing built\n")
        self.log.write_text(self.valid_log)
        self.resolve = self.enterContext(patch.object(rel.toolchain, "resolve", return_value={"paths": {}}))
        self.enterContext(patch.object(rel.source_rights, "inventory_id", side_effect=lambda: self.review))
        # Retain real package inventory and mode checks. Stand in only for signed-package inspection.
        self.inspect = self.enterContext(patch.object(rel, "inspect",
            side_effect=lambda app, _: (rel.inventory(app), self.cdhash, self.inspected_review)))

    def compare(self):
        args = ["release.py", "compare-local-app", str(self.app), str(self.log)]
        with patch("sys.argv", args), patch("sys.stdout", io.StringIO()) as output:
            rel.main()
            return json.loads(output.getvalue())

    def test_read_only_comparison(self):
        before = rel.inventory(self.app)
        self.assertEqual(self.compare(), self.expected)
        self.inspect.assert_called_once_with(self.app, {})
        self.assertEqual(rel.inventory(self.app), before)
        self.assertEqual(self.log.read_text(), self.valid_log)

    def test_same_project_stage_requires_custody(self):
        project = self.app.parent / "Crossing"
        stage_app = project / "Builds/Stage" / rel.APP
        stage_app.parent.mkdir(parents=True)
        shutil.copytree(self.app, stage_app)
        independent = self.app.parent / "replica/Crossing/Builds/Stage" / rel.APP
        independent.parent.mkdir(parents=True)
        shutil.copytree(self.app, independent)
        with patch.object(rel, "ROOT", self.app.parent), patch.dict(os.environ):
            os.environ.pop(rel.stage_guard.INHERITED, None)
            with rel.stage_guard.hold(project):
                with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                    rel.compare_local_app(stage_app, self.log)
                self.inspect.assert_not_called()
                self.assertEqual(rel.compare_local_app(independent, self.log), self.expected)
                self.assertFalse((independent.parents[1] / "Tools").exists())
            self.assertEqual(rel.compare_local_app(stage_app, self.log), self.expected)

    def test_case_alias_stays_guarded_when_stage_moves(self):
        project = self.app.parent / "Crossing"
        stage_app = project / "Builds/Stage" / rel.APP
        stage_app.parent.mkdir(parents=True)
        shutil.copytree(self.app, stage_app)
        alias = project.parent / "crossing/builds/stage/the crossing.app"
        if not alias.exists() or not alias.samefile(stage_app):
            self.skipTest("Case aliases require a case-insensitive fixture volume")
        with patch.object(rel, "ROOT", self.app.parent), patch.dict(os.environ):
            os.environ.pop(rel.stage_guard.INHERITED, None)
            with rel.stage_guard.hold(project):
                with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                    rel.compare_local_app(alias, self.log)
                moved = stage_app.parent.rename(stage_app.parent.with_name("previous-stage"))
                try:
                    self.assertFalse(alias.exists())
                    with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                        rel.compare_local_app(alias, self.log)
                finally:
                    moved.rename(stage_app.parent)
                self.inspect.assert_not_called()
            self.assertEqual(rel.compare_local_app(alias, self.log), self.expected)

    def test_reject_missing_or_ambiguous_receipt_before_inspection(self):
        self.log.unlink()
        with self.assertRaises(FileNotFoundError):
            self.compare()
        for bad, reason in (("No receipt\n", "one signed comparison"),
                            (self.valid_log * 2, "one signed comparison"),
                            ('{"payloadSHA256":"x","payloadSHA256":"y"}', "Duplicate payloadSHA256")):
            with self.subTest(reason=reason):
                self.log.write_text(bad)
                with self.assertRaisesRegex(ValueError, reason):
                    self.compare()
        original = self.log.rename(self.log.with_suffix(".txt"))
        self.log.symlink_to(original)
        with self.assertRaisesRegex(ValueError, "Link in"):
            self.compare()
        self.resolve.assert_not_called()
        self.inspect.assert_not_called()

    def test_reject_current_package_mismatch(self):
        self.helper.chmod(0o600)
        with self.assertRaisesRegex(ValueError, "Local app mismatch.*payloadSHA256"):
            self.compare()
        self.helper.chmod(0o700)
        self.cdhash = "d" * 40
        with self.assertRaisesRegex(ValueError, "Local app mismatch.*cdhash"):
            self.compare()
        self.helper.unlink()
        self.helper.symlink_to(self.log)
        with self.assertRaisesRegex(ValueError, "Unexpected link"):
            self.compare()

    def test_reject_approval_changed_after_inspection(self):
        # The later review and receipt agree, but the package was checked under the earlier review.
        self.review = "e" * 64
        self.log.write_text(json.dumps(self.expected | {"productReview": self.review}))
        with self.assertRaisesRegex(ValueError, "Product approval changed during package inspection"):
            self.compare()
        self.inspected_review = self.review
        self.assertEqual(self.compare()["productReview"], self.review)

    def test_reject_malformed_receipt_before_inspection(self):
        invalid = [{key: value for key, value in self.expected.items() if key != missing}
                   for missing in self.expected if missing != "payloadSHA256"]
        changed = (dict(version=2.0), dict(version=3), dict(entries=3.0), dict(entries=True),
                   dict(entries=0), dict(cdhash=17), dict(cdhash="b" * 39),
                   dict(helper="a" * 63), dict(productReview="C" * 64), dict(payloadSHA256=[]),
                   dict(extra=None))
        invalid.extend(self.expected | change for change in changed)
        for record in invalid:
            with self.subTest(record=record):
                self.log.write_text(json.dumps(record))
                with self.assertRaisesRegex(ValueError, "Invalid signed Stage receipt"):
                    self.compare()
        self.resolve.assert_not_called()
        self.inspect.assert_not_called()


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
        from contextlib import ExitStack, nullcontext
        from KitTransfer.test_source_rights import Example

        parent = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.enterContext(patch.object(tempfile, "tempdir", str(parent)))
        self.enterContext(patch("sys.stderr", io.StringIO()))
        # Exercise real lifecycle attachment within the fixture's registry.
        # The sealed test runner is not a source for the synthetic helper.
        checkout = parent / "checkout"
        checkout.mkdir(mode=0o700)
        self.enterContext(patch.object(workspace, "ROOT", checkout))
        grants = parent / "Quixel"
        grants.mkdir(mode=0o700)
        self.enterContext(patch.object(workspace.source_rights, "PRIVATE", grants))
        source = Example(grants)
        source.bind(self.enterContext(ExitStack()), workspace.source_rights)
        self.enterContext(patch.dict(os.environ, CROSSING_WORKSPACE_HOME=str(parent / "registry")))
        os.environ.pop(rel.stage_guard.INHERITED, None)
        self.root = parent / "sealed"
        def export(folder, _revision):
            csproj = folder / "Crossing/Tests/Checks.csproj"
            csproj.parent.mkdir(parents=True)
            csproj.write_text("<Project><TargetFramework>net</TargetFramework></Project>")
            for name, data in ((source.key, source.permitted), (source.key + ".meta", b"meta"),
                               (workspace.source_rights.PRODUCT_KEY, source.project.read_bytes())):
                target = folder / name
                target.parent.mkdir(exist_ok=True, parents=True)
                target.write_bytes(data)
            return workspace.files(folder)
        with patch.object(workspace, "git", return_value=b"a"*40), patch.object(workspace, "export", export):
            workspace.create(self.root, "HEAD")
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
        self.seal = self.root / workspace.SEAL
        approval = workspace.source_rights.inventory_id()
        for key in ("preflight", "require_counter_access", "_inherited"):
            self.enterContext(patch.object(scenario.isolation, key, return_value=False))
        self.slot = self.enterContext(patch.object(scenario.isolation, "slot",
            side_effect=lambda *a, **kw: nullcontext({"pressure": {"degraded": False}})))
        self.enterContext(patch.object(scenario.submissions, "width", return_value=1))
        self.enterContext(patch.object(rel.toolchain, "resolve", return_value=dict(paths=dict(
            dotnet="dotnet", dotnet_root="/fake", codesign="codesign"))))
        self.enterContext(patch.object(rel.toolchain, "run"))
        self.enterContext(patch.object(rel.player_native, "Bindings"))
        self.enterContext(patch.object(rel, "inspect",
            return_value=({"Contents/" + rel.HOST: ["file", 0, self.host]}, "b" * 40, approval)))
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
        with rel.stage_guard.hold(self.root / "Crossing"), patch.object(rel, "input_path") as read:
            with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                rel.exercise(*args, purpose="official")
            read.assert_not_called()
        sealed = self.seal.read_bytes()
        self.seal.write_bytes(sealed + b"\n")
        with self.assertRaisesRegex(ValueError, "Changed workspace ownership"):
            rel.exercise(*args, purpose="official")
        self.seal.write_bytes(sealed)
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
            self.assertEqual("CROSSING_RULE_REFERENCE" in env, argv[-1] == "RIDGE_FOCUS")
            if argv[-1] == "RIDGE_FOCUS":
                target = rel.private(Path(env["CROSSING_RULE_REFERENCE"]))
                self.assertFalse(any(target.iterdir()))
                self.assertFalse(target.is_relative_to(self.root))
                fixture_rule_export(target)
            launched[argv[-1]] = (cwd, env["HOME"], env["CROSSING_RECORD_DIR"])
            stdout.write(b"PASS control\n")
            return rel.subprocess.CompletedProcess(argv, 0)
        self.command.side_effect = run
        project = self.root / "Crossing"
        stage_host = project / "Builds/Stage" / rel.APP / "Contents" / rel.HOST
        stage_reads = []
        sha = rel.sha

        def read(path):
            if path == stage_host:
                with self.assertRaisesRegex(ValueError, "Another Stage operation"), rel.stage_guard.hold(project):
                    self.fail("Stage writer admitted during helper verification")
                stage_reads.append(path)
            return sha(path)

        with patch.object(rel, "sha", side_effect=read):
            result = rel.exercise(self.root, self.host, self.checks, purpose="official")
        self.assertEqual(stage_reads, [stage_host, stage_host])
        with rel.stage_guard.hold(project):
            self.assertEqual(sha(stage_host), self.host)
        self.assertEqual(set(result["passed"]), {"ROLE_HOST", "RECORDED_PAIR", "SAVE_HOST", "RIDGE_FOCUS"})
        self.assertEqual(set(result["passed"]), set(launched))
        self.assertEqual(result["source"], rel.sha(self.seal))
        self.assertEqual(result["revision"], "a" * 40)
        self.assertEqual((result["helper"], result["checks"]), (self.host, self.checks))
        self.assertEqual(result["signed"]["helper"], self.host)
        self.assertEqual(result["signed"]["cdhash"], "b" * 40)
        self.assertFalse(Path(result["evidence"]).is_relative_to(self.root))
        export = Path(result["evidence"]) / "export"
        self.assertEqual(result["export"], {name: rel.sha(export / name) for name in
                                           ("catalogue.tsv", "reference.json", "rules.txt")})
        proof = self.root.parent / "reviewed-helper.json"
        proof.write_text(json.dumps(result))
        self.assertEqual(rel.read_reviewed_helper_receipt(proof, rel.sha(proof)), result)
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
        self.export = export
        with patch.object(workspace, "git", return_value=b"a"*40), patch.object(workspace, "export", export):
            workspace.create(self.root, "HEAD")
        self.assets = self.root/"Crossing"/"Builds/Stage"/rel.APP/"Contents/Resources/Data/resources.assets"
        self.assets.parent.mkdir(parents=True)
        self.assets.write_bytes(self.source.permitted)
        self.project = self.root / "Crossing"
        (self.project / "Builds/Tools").mkdir()

    def test_presign_and_approval_change(self):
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

    def test_signed_comparison_requires_stage_custody(self):
        receipt = {"productReview": rel.source_rights.inventory_id()}

        def compare(*_args):
            with self.assertRaisesRegex(ValueError, "Another Stage operation"), rel.stage_guard.hold(self.project):
                self.fail("Stage writer admitted during signed comparison")
            return receipt

        with patch.object(rel, "_compare_signed_payload", side_effect=compare) as binary, patch.dict(os.environ):
            os.environ.pop(rel.stage_guard.INHERITED, None)
            self.assertEqual(rel.signed(self.root, self.peer), receipt)
            binary.reset_mock()
            with rel.stage_guard.hold(self.project) as writer:
                with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                    rel.signed(self.root, self.peer)
                binary.assert_not_called()
                with patch.dict(os.environ, **{rel.stage_guard.INHERITED: str(writer.descriptor)}):
                    self.assertEqual(rel.signed(self.root, self.peer), receipt)
                with self.assertRaisesRegex(ValueError, "Another Stage operation"), rel.stage_guard.hold(self.project):
                    self.fail("Signed comparison released the inherited owner's lock")
            with tempfile.TemporaryFile(dir=self.base) as wrong, patch.dict(
                    os.environ, **{rel.stage_guard.INHERITED: str(wrong.fileno())}):
                with self.assertRaisesRegex(ValueError, "Wrong Stage lock identity"):
                    rel.signed(self.root, self.peer)
            recovery = self.project / "Builds/Stage/.stage-sign-test/exchange.json"
            recovery.parent.mkdir()
            recovery.write_text("{}")
            with self.assertRaisesRegex(ValueError, "Unfinished Stage exchange"):
                rel.signed(self.root, self.peer)
            self.assertEqual(binary.call_count, 1)

    def test_signed_comparison_rejects_stage_as_its_own_peer(self):
        stage = self.project / "Builds/Stage" / rel.APP
        alias = stage.parent.with_name("stage") / rel.APP
        if not alias.exists() or not alias.samefile(stage):
            self.skipTest("Case aliases require a case-insensitive fixture volume")
        stage.parent.chmod(0o700)
        with patch.object(rel.toolchain, "resolve", return_value={"paths": {}}), patch.object(
                rel, "inventory", side_effect=AssertionError("inspected the Stage alias")) as inspect:
            with self.assertRaisesRegex(ValueError, "independent signed copy"):
                rel.signed(self.root, alias.parent)
            inspect.assert_not_called()

    def test_presign_inventory(self):
        self.assets.write_bytes(self.source.permitted + self.source.image.read_bytes())
        with self.assertRaisesRegex(ValueError, "Extractable"):
            rel.sign_stage(self.root)
        self.assets.write_bytes(self.source.permitted)
        extra = self.assets.with_name("unknown.bin")
        extra.write_bytes(b"not commissioned")
        with self.assertRaisesRegex(ValueError, "unreviewed package"):
            rel.sign_stage(self.root)
        extra.unlink()
        (self.root/self.source.key).write_bytes(b"wrong version")
        with self.assertRaisesRegex(ValueError, "product revision"):
            rel.sign_stage(self.root)

    def test_signing_revalidates_package_before_atomic_publication(self):
        stage = self.project / "Builds/Stage" / rel.APP
        native = self.project / "Assets/Plugins/CrossingWindow.bundle"
        helper = self.project / "Builds/Host/CrossingServer"
        for path in (native, helper, stage / "Contents" / rel.PLUGIN):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(path.name.encode())
        signed_helper = hashlib.sha256(helper.read_bytes() + b" signed").hexdigest()
        initial = rel.inventory(stage)
        identity = stage.stat()
        variant = "grant"

        def signed_content(app):
            paths = sorted(path for path in app.rglob("*") if path.is_file() and "_CodeSignature" not in path.parts)
            hashes = [hashlib.sha256(path.read_bytes()).hexdigest() for path in paths]
            return hashlib.sha256("".join(hashes).encode()).hexdigest()[:40]

        def authenticate(app, _):
            stamp = signed_content(app)
            self.assertEqual((app / "Contents/_CodeSignature/CodeResources").read_text(), stamp)
            return stamp

        def sign(command, *args):
            target = Path(args[-1])
            if command == "fixture copy":
                shutil.copytree(args[-2], target)
            elif command == "fixture signer":
                self.assertTrue(target.is_relative_to(self.base) or
                                target.is_relative_to(Path(tempfile.gettempdir()).resolve()))
                self.assertFalse(target.is_relative_to(self.project / "Builds/Stage"))
                if target.is_dir():
                    file = target / "Contents/_CodeSignature/CodeResources"
                    file.parent.mkdir(exist_ok=True)
                    if variant == "resources":
                        resource = target / "Contents/Resources/Data/resources.assets"
                        resource.write_bytes(b"changed package content")
                    file.write_text(signed_content(target))
                    if variant == "grant":
                        self.source.review.write_text(json.dumps(self.source.approval | {"reviewer": "second fixture reviewer"}))
                else:
                    target.write_bytes(target.read_bytes() + b" signed")
            else:
                self.assertEqual(command, self.project / "Tools/review-hud.sh")

        def inspect(app, tools, **_):
            files, review = rel.product_files(app)
            return files, authenticate(app, tools), review

        real_exchange = rel.exchange
        def revoke_on_exchange(current, pending, **options):
            real_exchange(current, pending, **options)
            if not os.path.samestat(current.stat(), identity):
                self.source.review.write_text(json.dumps(self.source.approval | {"decision": "revoked"}))

        def interrupt_exchange(current, pending, **options):
            real_exchange(current, pending, **options)
            if not os.path.samestat(current.stat(), identity):
                signum = signal.SIGTERM if variant == "terminate" else signal.SIGHUP
                os.kill(os.getpid(), signum)

        with patch.object(rel.toolchain, "resolve", return_value={
                    "paths": {"codesign": "fixture signer", "ditto": "fixture copy"}}), \
                patch.object(rel.toolchain, "run", side_effect=sign), \
                patch.object(rel.player_native, "Bindings"), \
                patch.object(rel, "inspect", side_effect=inspect), \
                patch.object(rel, "signature", side_effect=authenticate):
            for variant, reason in (("grant", "Product approval changed"), ("resources", "Signed Stage resources")):
                with self.subTest(variant=variant), patch.object(rel, "exchange") as swap:
                    with self.assertRaisesRegex(ValueError, reason):
                        rel.sign_stage(self.root)
                    swap.assert_not_called()
                    self.assertTrue(os.path.samestat(stage.stat(), identity))
                    self.assertEqual(rel.inventory(stage), initial)
                    self.source.review.write_text(json.dumps(self.source.approval))
            variant = "late grant"
            with patch.object(rel, "exchange", side_effect=revoke_on_exchange) as swap:
                with self.assertRaisesRegex(ValueError, "private source"):
                    rel.sign_stage(self.root)
                self.assertEqual(swap.call_count, 2)
                self.assertTrue(os.path.samestat(stage.stat(), identity))
                self.assertEqual(rel.inventory(stage), initial)
            self.source.review.write_text(json.dumps(self.source.approval))
            for variant, signum in (("terminate", signal.SIGTERM), ("hangup", signal.SIGHUP)):
                with self.subTest(variant=variant), patch.object(rel, "exchange", side_effect=interrupt_exchange) as swap:
                    with self.assertRaises(SystemExit) as stopped:
                        rel.sign_stage(self.root)
                    self.assertEqual(stopped.exception.code, 128 + signum)
                    self.assertEqual(swap.call_count, 2)
                    self.assertTrue(os.path.samestat(stage.stat(), identity))
                    self.assertEqual(rel.inventory(stage), initial)
            variant = "valid"
            failed = io.StringIO()
            with patch.object(failed, "flush", side_effect=BrokenPipeError("receipt consumer closed")):
                with self.assertRaisesRegex(BrokenPipeError, "receipt consumer closed"):
                    rel.sign_stage(self.root, receipt_stream=failed)
            self.assertTrue(os.path.samestat(stage.stat(), identity))
            self.assertEqual(rel.inventory(stage), initial)
            stream = io.StringIO()
            result = rel.sign_stage(self.root, receipt_stream=stream)
            self.assertEqual(json.loads(stream.getvalue()), result)
            self.assertEqual(result["helper"], signed_helper)
            self.assertEqual(result["cdhash"], authenticate(stage, {}))
            self.assertEqual(result["productReview"], rel.source_rights.inventory_id())
            self.assertEqual(self.assets.read_bytes(), self.source.permitted)
            self.assertFalse(os.path.samestat(stage.stat(), identity))
            self.assertEqual(list(stage.parent.iterdir()), [stage])

    def test_stage_signing_destination_lock(self):
        path = self.project / "Builds/Tools/stage.lock"
        with path.open("a") as lock, tempfile.TemporaryFile(dir=self.base) as wrong:
            fcntl.flock(lock, fcntl.LOCK_EX)
            with self.assertRaisesRegex(ValueError, "Another Stage operation"), \
                    patch.object(rel, "_approved_stage") as inspect:
                rel.sign_stage(self.root)
            inspect.assert_not_called()
            with self.assertRaisesRegex(ValueError, "Wrong Stage lock identity"):
                with rel.stage_guard.hold(self.project, inherited=wrong.fileno()):
                    self.fail("Accepted a different file")
            with rel.stage_guard.hold(self.project, inherited=lock.fileno()):
                self.assertTrue(os.path.samestat(path.stat(), os.fstat(lock.fileno())))
            with self.assertRaisesRegex(ValueError, "Another Stage operation"):
                with rel.stage_guard.hold(self.project):
                    self.fail("Dropped the build's lock")

    def test_committed_input_copy_requires_registered_seal(self):
        import subprocess
        import workspace

        repo = self.base / "source"
        repo.mkdir()
        files = self.export(repo, None)
        def git(*args):
            return subprocess.check_output(["git", "-C", str(repo), "-c", "core.hooksPath=/dev/null",
                                            "-c", "user.name=Fixture", "-c", "user.email=test@example.invalid", *args])
        env = {key: value for key, value in os.environ.items() if not key.startswith("GIT_")}
        env.update(GIT_CONFIG_NOSYSTEM="1", GIT_CONFIG_GLOBAL="/dev/null", GIT_TERMINAL_PROMPT="0")
        with patch.dict(os.environ, env, clear=True):
            git("init", "-q", "--template=")
            git("add", "--", "Crossing")
            git("commit", "-qm", "Synthetic source")
            revision = git("rev-parse", "HEAD").decode().strip()
            manifest = self.base / "release-inputs.json"
            manifest.write_text(json.dumps(files))
            copy = self.base / "source-copy"
            with patch.object(workspace, "git", return_value=revision.encode()), \
                    patch.object(workspace, "export", self.export):
                workspace.create(copy, revision)
            expected = revision, len(files)
            self.assertEqual(check_inputs.verify(manifest, repo, revision), expected)
            self.assertEqual(check_inputs.verify(manifest, repo, revision, copy), expected)
            seal = copy / workspace.SEAL
            saved = seal.read_bytes()
            seal.write_bytes(saved + b"\n")
            with self.assertRaisesRegex(ValueError, "Changed workspace ownership"):
                check_inputs.verify(manifest, repo, revision, copy)
            seal.write_bytes(saved)
            manifest.write_bytes(gzip.compress(json.dumps(files, indent=2, sort_keys=True).encode()))
            self.assertEqual(check_inputs.verify(manifest, repo, revision, copy), expected)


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
        export = self.folder("rule-export")
        catalogue = export / "catalogue.tsv"
        rules = export / "rules.txt"
        good = ("index\tgroup\tkey\tlabel\tvalue\tmin\tmax\tstep\tlive\tunit\n"
                "0\tCrossings\touterLimit\tOuter bridge limit\t4\t1\t9\t1\tTrue\t\n")
        # Synthetic export. Its independently declared versions are not production constants.
        version = 37
        rows = "# Outer bridge limit [1..9] step 1 live\nouterLimit=4\n"
        rules.write_text(f"version={version}\n" + rows)
        catalogue.write_text(good)
        manifest = export / "reference.json"
        receipt = dict(schema=1, version=version, protocol="DL77", count=1,
                       catalogue=rel.sha(catalogue), rules=rel.sha(rules))
        with self.assertRaisesRegex(ValueError, "Missing or unexpected rule export"):
            check_guide.reference(export)
        for altered in (dict(schema=True), dict(schema=2), dict(count=2), dict(protocol="DL7"),
                        dict(version=version + 1), dict(rules="0"*64), dict(catalogue="0"*64)):
            manifest.write_text(json.dumps(receipt | altered))
            with self.assertRaises(ValueError):
                check_guide.reference(export)
        manifest.write_text(json.dumps(receipt))
        self.assertEqual(check_guide.reference(export)[1][0][4], "4")
        self.assertEqual(check_guide.reference(export, with_receipt=True)[2], "DL77")
        rules.write_text("# later edit\n" + f"version={version}\n" + rows)
        with self.assertRaisesRegex(ValueError, "Changed compiled export"):
            check_guide.reference(export)
        rules.write_text(f"version={version}\n" + rows)
        for invalid in (good.replace("4", "10"), good.replace("4", "3"), good.replace("True", "False"),
                        good.replace("0\t", "1\t"), good + good):
            catalogue.write_text(invalid)
            with self.assertRaises(ValueError):
                check_guide.reference(export)
        catalogue.write_text(good)
        for wrong in ("0", str(int(version) + 1), "unknown"):
            rules.write_text(f"version={wrong}\n" + rows)
            with self.assertRaisesRegex(ValueError, "version"):
                check_guide.reference(export)

    def test_missing_browser(self):
        with patch.dict(os.environ, PLAYWRIGHT_BROWSERS_PATH=str(self.root / "absent")):
            with self.assertRaisesRegex(ValueError, "Chromium|Playwright|Node|node|arm64|Apple silicon"):
                rel.toolchain.resolve("browser")


class GuideProvenance(unittest.TestCase):
    """Check the production guide input boundary with synthetic official evidence."""

    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.export, self.guide = root / "export", root / "guide"
        self.export.mkdir(mode=0o700)
        self.guide.mkdir(mode=0o700)
        self.revision = "0123456789" * 4
        self.label = self.revision[:7]
        fixture_rule_export(self.export)
        for name in ("catalogue.tsv", "rules.txt"):
            shutil.copyfile(self.export / name, self.guide / name)
        (self.guide / "review.html").write_text(f"<p>DL77 {self.label}</p>")
        (self.guide / "settings.html").write_text(f"<p>{self.label}</p>")
        signed = dict(version=2, cdhash="a" * 40, helper="b" * 64, entries=72, productReview="c" * 64,
                      payloadSHA256="d" * 64)
        self.receipt = dict(schema=1, purpose="official", revision=self.revision, source="e" * 64,
                            helper="b" * 64, checks="f" * 64, cdhash="a" * 40, signed=signed,
                            evidence="informational", passed=["RIDGE_FOCUS", "SAVE_HOST", "RECORDED_PAIR", "ROLE_HOST"],
                            export={name: rel.sha(self.export / name) for name in
                                    ("catalogue.tsv", "reference.json", "rules.txt")})
        self.proof = root / "helper.json"
        self.proof.write_text(json.dumps(self.receipt))
        self.reviewed_digest = rel.sha(self.proof)

    def check_copy(self, *, label=None, digest=None):
        return check_guide.check_copy(self.guide, self.export, label or self.label, helper_receipt=self.proof,
                                      helper_receipt_sha256=digest or self.reviewed_digest)

    def test_matching_reviewed_export_and_visible_revision_input(self):
        report = self.check_copy()
        self.assertEqual(report["protocol"], "DL77")
        self.assertEqual(report["commit"], self.label)
        self.assertEqual(report["provenance"], {
            "revision": self.revision, "sourceSealSHA256": "e" * 64, "payloadSHA256": "d" * 64,
            "helperSHA256": "b" * 64, "checksSHA256": "f" * 64, "helperReceiptSHA256": self.reviewed_digest,
        })

    def test_reject_coherent_wrong_revision_or_source_with_same_rules(self):
        wrong_revision = "abcdef0123" * 4
        wrong_label = wrong_revision[:7]
        for page in ("review.html", "settings.html"):
            path = self.guide / page
            path.write_text(path.read_text().replace(self.label, wrong_label))
        with self.assertRaisesRegex(ValueError, "Guide commit does not match"):
            self.check_copy(label=wrong_label)
        self.proof.write_text(json.dumps(self.receipt | {"revision": wrong_revision, "source": "7" * 64}))
        with self.assertRaisesRegex(ValueError, "wrong reviewed helper receipt"):
            self.check_copy(label=wrong_label)
        self.proof.write_text(json.dumps(self.receipt | {"source": "7" * 64}))
        with self.assertRaisesRegex(ValueError, "wrong reviewed helper receipt"):
            self.check_copy()

    def test_reject_replaced_missing_or_spurious_export_before_browser(self):
        ref = self.export / "reference.json"
        before = ref.read_text()
        ref.write_text(before.replace("DL77", "DL78"))
        self.assertEqual(check_guide.reference(self.export, with_receipt=True)[2], "DL78")
        with patch.object(rel.toolchain, "resolve") as browser:
            with self.assertRaisesRegex(ValueError, "Reviewed helper export mismatch.*reference.json"):
                check_guide.check(self.guide, self.export, self.label, helper_receipt=self.proof,
                                  helper_receipt_sha256=self.reviewed_digest)
            browser.assert_not_called()
        ref.unlink()
        with self.assertRaisesRegex(ValueError, "Missing or unexpected rule export"):
            self.check_copy()
        ref.write_text(before)
        extra = self.export / "private.txt"
        extra.touch()
        with self.assertRaisesRegex(ValueError, "Missing or unexpected rule export"):
            self.check_copy()
        extra.unlink()
        (self.guide / "reference.json").write_text(before)
        with self.assertRaisesRegex(ValueError, "Unexpected guide files"):
            self.check_copy()

    def test_reject_missing_or_incomplete_helper_evidence(self):
        self.proof.unlink()
        with self.assertRaises(FileNotFoundError):
            self.check_copy()
        self.proof.write_text(json.dumps(self.receipt | {"passed": ["RIDGE_FOCUS"]}))
        with self.assertRaisesRegex(ValueError, "Incomplete|incomplete"):
            self.check_copy(digest=rel.sha(self.proof))
        self.proof.write_text(json.dumps(self.receipt | {"helper": "7" * 64}))
        with self.assertRaisesRegex(ValueError, "Signed payload disagrees"):
            self.check_copy(digest=rel.sha(self.proof))


def signed_tests(root, peer):
    """Corrupt only throwaway replicas of a signed build. Never touch the approved inputs."""
    from contextlib import ExitStack

    with ExitStack() as scratch:
        with rel._signed_stage(root, peer) as report:
            copy = Path(scratch.enter_context(tempfile.TemporaryDirectory(dir=root.parent)))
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
        print("PASS signed build", json.dumps(report, sort_keys=True), flush=True)
        original = copy / "original-file"
        # Independent valid Mach-O bytes with the wrong identity.
        wrong = project / app / "Contents" / rel.PLAYER
        for key, cause in ((host, "Stale signed native input"), (plugin, "Stale signed native input"),
                           (app / "Contents" / rel.HOST, "failed"),
                           (app / "Contents/Resources/Data/boot.config", "Wrong release settings")):
            target = project / key
            shutil.copy2(target, original)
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
            shutil.copy2(original, target)
        try:
            rel.signed(copy, peer)
        except (FileNotFoundError, ValueError):
            pass
        else:
            raise ValueError("Unsigned replica must not substitute for the sealed source")
        if rel._compare_signed_payload(copy, peer) != report:
            raise ValueError("Restored signature or payload mismatch")
        print("PASS restored signed replica")


def browser_tests(directory, export, commit, helper_receipt, helper_receipt_sha256):
    """Operate on copies of actual pages. Retain only diagnostics, never a persistent profile."""
    def checked(copy):
        return check_guide.check(copy, export, commit, helper_receipt=helper_receipt,
                                 helper_receipt_sha256=helper_receipt_sha256)

    data = checked(directory)
    print("PASS", json.dumps(data, sort_keys=True), flush=True)
    _, rows = check_guide.reference(export)
    settings = {row[2]: row for row in rows}

    def change_rule(key, text):
        selector = json.dumps(f'[data-crossing-rule="{key}"]')
        return f"<script>document.querySelector({selector}).textContent = {json.dumps(text)}</script>"

    def add_build_statement(text):
        statement = json.dumps("\n" + text)
        return ('<script>document.querySelector("#build-on-the-ground-you-choose")'
                f'.append({statement})</script>')

    permits = int(settings["outerLimit"][4])
    capacity = int(settings["capacity"][4])
    sites = int(settings["siteLimit"][4])
    equivalent = {
        "outerLimit": f"The standard allows at most {permits:,} field bridge permits across the map.",
        "capacity": f"The standard allows no more than {capacity:,} mobile units for each seat.",
        "siteLimit": f"Standard maximum: {sites:,} ground sites per side.",
    }

    with tempfile.TemporaryDirectory(dir=directory.parent) as tmp:
        fixture = Path(tmp) / "equivalent"
        shutil.copytree(directory, fixture)
        for name in ("settings.html", "review.html"):
            p = fixture / name
            markup = p.read_text().replace("<section ", "<section  ")
            shown = equivalent if name == "review.html" else {"outerLimit": equivalent["outerLimit"]}
            p.write_text(markup + "".join(change_rule(key, text.replace(" ", "\u00a0", 1)) for key, text in shown.items()))
        review = fixture / "review.html"
        with review.open("a") as out:
            cap = int(settings["capacity"][6])
            out.write(add_build_statement(f"The production profile caps the setting at {cap:,} mobile slots per seat."))
        rel.require(checked(fixture) == data, "Equivalent guide changed the verdict")
    cases = [
        ("review.html", '<a href="#does-not-exist">bad</a>', "Broken or escaping link"),
        ("settings.html", '<style>body{min-width:4100px}</style>', "layout"),
        ("review.html", '<script>fetch(["ht","tps","://blocked.invalid"].join("")).catch(()=>{})</script>', "Blocked"),
        ("review.html", '<a href="../private">escape</a>', "escaping"),
        ("settings.html", '<!-- /Users/private/log -->', "Private"),
        ("settings.html", '<script>items[0][4]="999"</script>', "Embedded catalogue"),
        ("review.html", '<script>document.querySelector("#save-and-replay-a-match").append(" Practice · West")</script>',
         "Wrong practice label"),
        ("review.html", change_rule("capacity", "Standard allows up to 0 mobile crews per player."),
         "Wrong visible guide rule for capacity"),
        ("review.html", change_rule("siteLimit", "Standard allows up to 0 ground sites per player."),
         "Wrong visible guide rule for siteLimit"),
        ("review.html", '<script>document.body.append(" DL" + "000")</script>', "Wrong visible protocol"),
        ("review.html", '<section id="unlisted">Unexpected</section>', "guide sections"),
        ("review.html", change_rule("outerLimit", "Standard allows up to 0 outer permits per match."),
         "Wrong visible guide rule for outerLimit"),
        ("settings.html", change_rule("outerLimit", "Standard limit: 0 field bridge permits across the map."),
         "Wrong visible guide rule for outerLimit"),
        ("settings.html", change_rule("outerLimit", f"There is no limit on outer permits. See {permits} examples."),
         "Wrong visible guide rule for outerLimit"),
        ("settings.html", change_rule("outerLimit", f"The shared cap is fewer than {permits} outer permits."),
         "Wrong visible guide rule for outerLimit"),
        ("review.html", change_rule("outerLimit", f"Standard allows {permits} outer permits for every player."),
         "Wrong visible guide rule for outerLimit"),
        ("review.html", change_rule("capacity", f"Standard allows fewer than {capacity:,} mobile crews per player."),
         "Wrong visible guide rule for capacity"),
        ("review.html", change_rule("capacity", "Standard allows up to 0 mobile crews per player.") +
         add_build_statement(f"The production profile supports {capacity:,} mobile slots per match."),
         "Wrong visible guide rule for capacity"),
        ("review.html", '<script>document.querySelector("[data-crossing-rule=siteLimit]").remove()</script>',
         "Missing, duplicate or unexpected guide rule fields"),
        ("settings.html", '<p>Rules v0</p>', "Wrong settings summary: version"),
        ("rules.txt", "outerLimit=2", "independent"),
    ]
    for name, addition, expected in cases:
        with tempfile.TemporaryDirectory(dir=directory.parent) as tmp:
            fixture = Path(tmp) / "copy"
            shutil.copytree(directory, fixture)
            with (fixture / name).open("a") as out:
                out.write(addition)
            try:
                checked(fixture)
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
        rel.require(len(sys.argv) == 7, "Use --browser GUIDE EXPORT LABEL HELPER_RECEIPT HELPER_RECEIPT_SHA256")
        browser_tests(Path(sys.argv[2]), Path(sys.argv[3]), sys.argv[4], Path(sys.argv[5]), sys.argv[6])
    else:
        unittest.main()
