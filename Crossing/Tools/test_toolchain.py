"""Focused offline discovery and owned Pipeline result controls."""
from pathlib import Path
import contextlib
import io
import json
import os
import plistlib
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch

import editor_pipeline
from editor_pipeline import Editor, completed, identity, ready, wait_for_exit
import player_native
import toolchain
import workspace_archive
import workspace_lifecycle


class ProjectLaunch(unittest.TestCase):
    def test_transitive_pins_before_import(self):
        manifest, locked = toolchain.package_pins(toolchain.PROJECT)
        with tempfile.TemporaryDirectory() as root:
            folder = Path(root)/"Packages"
            folder.mkdir()
            (folder/"manifest.json").write_text(json.dumps(dict(dependencies=manifest)))
            indirect = next(name for item in locked.values() for name in item["dependencies"]
                            if name not in manifest)
            del locked[indirect]
            (folder/"packages-lock.json").write_text(json.dumps(dict(dependencies=locked)))
            with self.assertRaisesRegex(ValueError, "Missing locked dependencies"):
                toolchain.package_pins(Path(root))

    def test_rejects_repeated_pins_before_editor(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)/"manifest.json"
            pin = '"com.unity.modules.localizationruntime":"1.0.0"'
            metal = '"com.unity.modules.metalfx":"1.0.0"'
            path.write_text('{"dependencies":{' + ','.join((pin, metal, pin)) + '}}')
            with self.assertRaisesRegex(ValueError, "Duplicate JSON key .*localizationruntime.*manifest.json"):
                toolchain.read(path)
            path.write_text('{"dependencies":{' + ','.join((pin, metal)) + '}}')
            self.assertEqual(len(toolchain.read(path)['dependencies']), 2)

    def test_owned_output_space(self):
        with tempfile.TemporaryDirectory() as path:
            root = Path(path)
            toolchain.scratch(root)
            with self.assertRaisesRegex(ValueError, 'Insufficient working space'):
                toolchain.scratch(root, 2 ** 65)
            (root/'linked').symlink_to(root)
            with self.assertRaisesRegex(ValueError, 'owned writable'):
                toolchain.scratch(root/'linked')

    def test_help_precedes_build_lock_or_desktop(self):
        # A regression here must fail in an empty fixture, never touch the app.
        with tempfile.TemporaryDirectory(prefix="help only ") as folder:
            root = Path(folder)
            tools = root / "Crossing/Tools"
            tools.mkdir(parents=True)
            (root / "benchmark").mkdir()
            for source in [*Path(__file__).parent.glob("*.sh"),
                           toolchain.PROJECT.parent / "benchmark/run-comparison.sh"]:
                if source.name == "scenario.sh":  # Needs ScenarioCommand.Usage
                    continue
                dest = (tools if source.parent.name == "Tools" else root / "benchmark") / source.name
                shutil.copy2(source, dest)
                before = set(root.rglob("*"))
                # Only the private, ordered scenario case is bash input. Keep
                # executable help and its no-side-effects check for every CLI.
                private = source.name == "scenario_examples.sh"
                if private:
                    self.assertFalse(dest.stat().st_mode & 0o111)
                command = ["/bin/bash", dest] if private else [dest]
                result = subprocess.run([*command, "--help"], cwd=root, text=True, capture_output=True,
                                        timeout=5, env={"HOME": folder, "PATH": "/usr/bin:/bin"})
                self.assertEqual(result.returncode, 2 if private else 0, (source, result.stderr))
                self.assertIn("targeted scenario-examples" if private else "Usage:", result.stdout + result.stderr)
                self.assertEqual(set(root.rglob("*")), before)

    def test_missing_environment_never_uses_path_python(self):
        with tempfile.TemporaryDirectory(prefix="offline setup ") as folder:
            root = Path(folder)
            canary = root / "python3"
            canary.write_text('#!/bin/sh\ntouch "$HOME/unexpected"\nexit 83\n')
            canary.chmod(0o700)
            launcher = Path(__file__).with_name("python.sh")
            result = subprocess.run([launcher, "-V"], cwd=root, text=True, capture_output=True,
                                    timeout=5, env={"HOME": folder, "CROSSING_TOOLS": folder,
                                                    "PATH": folder + ":/usr/bin:/bin"})
            self.assertEqual(result.returncode, 2)
            self.assertIn("Homebrew", result.stderr)
            self.assertFalse((root / "unexpected").exists())


class Discovery(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="tool chain ")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.project = self.root / "Crossing"
        for name in ("Assets/Core/Duel.cs", "Assets/Editor/Package.cs", "Tests/Checks.csproj"):
            dest = self.project / name
            dest.parent.mkdir(parents=True)
            dest.write_bytes((toolchain.PROJECT / name).read_bytes())

    def test_managed_without_library_or_graphics(self):
        with patch.dict(os.environ, UNITY_EDITOR="/missing", BLENDER_BIN="/missing", UNITY_CLI="/missing",
                        DEVELOPER_DIR="/missing", PLAYWRIGHT_ROOT="/missing"):
            result = toolchain.resolve("scenario", self.project)
        self.assertEqual(set(result["paths"]), {"dotnet", "dotnet_root", "csc"})
        self.assertEqual(result["project"], str(self.project))
        self.assertFalse((self.project / "Library").exists())

    def test_override_and_sdk(self):
        with patch.dict(os.environ, DOTNET_BIN="/missing"):
            with self.assertRaisesRegex(ValueError, "DOTNET_BIN"):
                toolchain.resolve("scenario", self.project)
        with patch.object(toolchain, "run", return_value="10.0.100"):
            with self.assertRaisesRegex(ValueError, "net11"):
                toolchain.resolve("scenario", self.project)
        with patch.object(toolchain, "run", side_effect=["11.0.101", "11.0.101 [/missing/sdk]"]):
            with self.assertRaisesRegex(ValueError, "SDK|DOTNET_ROOT"):
                toolchain.resolve("scenario", self.project)

    def test_wrong_project_before_tools_or_launch(self):
        with patch.object(toolchain, "run", side_effect=AssertionError):
            for operation in toolchain.OPERATIONS:
                with self.subTest(operation=operation), self.assertRaisesRegex(ValueError, "Expected the Crossing"):
                    toolchain.resolve(operation, self.root / "benchmark/Unity")

    def test_explicit_missing_install(self):
        for operation, name in (("editor", "UNITY_EDITOR"), ("blender", "ATLAS_BLENDER"),
                                ("browser", "NODE_BIN"), ("uv", "UV_BIN"), ("atlas", "ATLAS_PYTHON")):
            with self.subTest(operation=operation), patch.dict(os.environ, {name: "/does/not/exist"}):
                with self.assertRaisesRegex(ValueError, name):
                    toolchain.resolve(operation)

    def test_stale_revision_and_backend(self):
        version, revision = "6000.7.1f1", "0123456789ab"
        contents = self.root / "Unity.app/Contents"
        engine = contents / "MacOS/Unity"
        support = self.root / "PlaybackEngines/MacStandaloneSupport"
        player = support / "Variations/macos_arm64_player_nondevelopment_il2cpp/UnityPlayer.app/Contents"
        native = (engine, player / "MacOS/UnityPlayer", player / "Frameworks/UnityPlayer.dylib",
                  contents / "Resources/Scripting/il2cpp/build/deploy/il2cpp")
        for path in native:
            path.parent.mkdir(parents=True)
            # The real architecture probe reads a native executable without running it.
            shutil.copyfile("/usr/bin/true", path)
            path.chmod(0o700)
        (contents / "Info.plist").write_bytes(plistlib.dumps({
            "CFBundleVersion": version, "UnityBuildNumber": revision,
        }))
        scripting = contents / "Resources/Scripting"
        sdk = scripting / "DotNetSdk"
        for path in (sdk / "dotnet", sdk / "sdk/11.0.101/Roslyn/bincore/csc.dll",
                     scripting / "NetStandard/ref/2.1.0/netstandard.dll",
                     support / "il2cpp/unityaot/arm64/lib/System.Private.CoreLib.dll"):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b"preflight presence fixture\n")
        packages = self.project / "Packages"
        packages.mkdir()
        (packages / "manifest.json").write_text(json.dumps({"dependencies": {"com.unity.pipeline": "1.0.0"}}))
        (packages / "packages-lock.json").write_text(json.dumps({"dependencies": {
            "com.unity.pipeline": {"version": "1.0.0", "depth": 0, "source": "registry", "dependencies": {}},
        }}))
        settings = self.project / "ProjectSettings"
        settings.mkdir()
        player_settings = settings / "ProjectSettings.asset"
        other_settings = (
            "  platformArchitecture:\n    Standalone: 1\n"
            "  il2cppCompilerConfiguration:\n    Standalone: 1\n"
            "  il2cppCodeGeneration:\n    Standalone: 0\n"
            "  additionalIl2CppArgs: --compiler-flags=-ffp-contract=off\n"
        )
        (settings / "GraphicsSettings.asset").write_text("  m_BrgStripping: 2\n")
        config = settings / "ProjectVersion.txt"
        source = f"m_EditorVersion: {version}\nm_EditorVersionWithRevision: {version} ({revision})\n"
        run = toolchain.run

        def inspect_binary(*args):
            self.assertIn(args, [("/usr/bin/file", "-bL", str(path)) for path in native])
            return run(*args)

        with patch.dict(os.environ, UNITY_EDITOR=str(engine), IL2CPP_ADDITIONAL_ARGS=""), \
                patch.object(toolchain, "run", side_effect=inspect_binary) as probe:
            config.write_text(source.replace(revision, "000000000000"))
            player_settings.write_text("  scriptingBackend:\n    Standalone: 1\n" + other_settings)
            with self.assertRaisesRegex(ValueError, "UNITY_EDITOR to the Unity"):
                toolchain.resolve("editor", self.project)
            probe.assert_not_called()

            config.write_text(source)
            player_settings.write_text("  scriptingBackend:\n    Standalone: 0\n" + other_settings)
            with self.assertRaisesRegex(ValueError, r"Restore IL2CPP.*\(scriptingBackend\)"):
                toolchain.resolve("editor", self.project)
            probe.assert_called_once_with("/usr/bin/file", "-bL", str(engine))

            player_settings.write_text("  scriptingBackend:\n    Standalone: 1\n" + other_settings)
            resolved = toolchain.resolve("editor", self.project)
            self.assertEqual(resolved["versions"]["revision"], revision)
            self.assertEqual(resolved["paths"]["editor"], str(engine))
            self.assertEqual(resolved["paths"]["player"], str(native[1]))

    def test_player_contract_before_import(self):
        folder = self.project / "ProjectSettings"
        folder.mkdir()
        for name in ("ProjectSettings.asset", "GraphicsSettings.asset"):
            shutil.copyfile(toolchain.PROJECT / "ProjectSettings" / name, folder / name)
        toolchain.player_settings(self.project)
        with patch.dict(os.environ, IL2CPP_ADDITIONAL_ARGS="--compiler-flags=-ffast-math"), \
                self.assertRaisesRegex(ValueError, "IL2CPP_ADDITIONAL_ARGS"):
            toolchain.player_settings(self.project)
        settings = folder / "ProjectSettings.asset"
        original = settings.read_text()
        for key, wrong in (("scriptingBackend", "0"), ("platformArchitecture", "2"),
                           ("il2cppCompilerConfiguration", "0"), ("il2cppCodeGeneration", "1")):
            start = original.index("    Standalone:", original.index("  " + key + ":"))
            settings.write_text(original[:start] + f"    Standalone: {wrong}" + original[original.index("\n", start):])
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, key):
                toolchain.player_settings(self.project)
        settings.write_text(original.replace("-ffp-contract=off", "-ffp-contract=fast"))
        with self.assertRaisesRegex(ValueError, "contraction"):
            toolchain.player_settings(self.project)
        settings.write_text(original)
        graphics = folder / "GraphicsSettings.asset"
        source = graphics.read_text()
        for strip in (0, 1):
            graphics.write_text(source.replace("m_BrgStripping: 2", f"m_BrgStripping: {strip}"))
            with self.assertRaisesRegex(ValueError, "BatchRendererGroup"):
                toolchain.player_settings(self.project)

    def test_player_requires_mac_il2cpp_module(self):
        contents = self.root / "Unity.app/Contents"
        with self.assertRaisesRegex(ValueError, "Mac Build Support"):
            toolchain.mac_player_module(contents, "fixture", {})
        support = self.root / "PlaybackEngines/MacStandaloneSupport"
        module = support / "Variations/macos_arm64_player_nondevelopment_il2cpp/UnityPlayer.app/Contents"
        for item in (module / "MacOS/UnityPlayer", module / "Frameworks/UnityPlayer.dylib",
                     contents / "Resources/Scripting/il2cpp/build/deploy/il2cpp",
                     support / "il2cpp/unityaot/arm64/lib/System.Private.CoreLib.dll"):
            item.parent.mkdir(parents=True)
            item.write_bytes(b"fixture")
            item.chmod(0o700)
        with patch.object(toolchain, "run", return_value="Mach-O arm64") as run:
            toolchain.mac_player_module(contents, "fixture", {})
            self.assertEqual(run.call_count, 3)
            run.return_value = "Mach-O x86_64"
            with self.assertRaisesRegex(ValueError, "arm64"):
                toolchain.mac_player_module(contents, "fixture", {})

    def test_mac_backend_artifacts(self):
        contents = self.root / "Contents"
        data = contents / "Resources/Data"
        metadata = data / "il2cpp_data/Metadata/global-metadata.dat"
        native = contents / "Frameworks/GameAssembly.dylib"
        binaries = (contents / "MacOS/The Crossing", contents / "Frameworks/UnityPlayer.dylib", native)
        for item in (*binaries, metadata):
            item.parent.mkdir(parents=True, exist_ok=True)
            item.write_bytes(b"fixture")
        with patch.object(player_native.subprocess, "check_output", return_value="arm64\n") as lipo:
            with self.assertRaisesRegex(ValueError, "metadata"):
                player_native.verify_player(contents)
            metadata.write_bytes(b"\xaf\x1b\xb1\xfa" + b"fixture")
            self.assertEqual(player_native.verify_player(contents), (native, metadata))
            for index in range(len(binaries)):
                lipo.side_effect = ["arm64"] * index + ["arm64 x86_64"]
                with self.assertRaisesRegex(ValueError, "thin arm64"):
                    player_native.verify_player(contents)
            lipo.side_effect = None
            (data / "Managed").mkdir()
            (data / "Managed/Crossing.Core.dll").write_bytes(b"stale")
            with self.assertRaisesRegex(ValueError, "Ambiguous"):
                player_native.verify_player(contents)

    def test_project_venv_isolation(self):
        command = Path(__file__).with_name("python.sh")
        (self.root / "ambient.py").write_text("raise RuntimeError('unexpected import')\n")
        env = dict(os.environ, PYTHONPATH=str(self.root), PYTHONHOME=str(self.root),
                   PYTHONUSERBASE=str(self.root), PYTHONSTARTUP=str(self.root / "ambient.py"))
        actual = subprocess.check_output([command, "-c", "import sys,site,importlib.util; "
                                         "print(sys.prefix,site.ENABLE_USER_SITE,importlib.util.find_spec('ambient'))"],
                                        cwd=self.project, env=env, text=True)
        self.assertEqual(actual.strip(), f"{toolchain.tools_root() / 'python'} False None")
        env["CROSSING_TOOLS"] = str(self.root)
        for wrong in ("missing", "system-link"):
            if wrong == "system-link":
                (self.root / "python").symlink_to("/usr")
            result = subprocess.run([command, "--path"], env=env, capture_output=True, text=True)
            self.assertEqual(result.returncode, 2, wrong)
            self.assertFalse(result.stdout)

    def test_preflight_checks_unity_import_after_checkout_pin_change(self):
        library = self.project / "Library"
        receipt = library / "PackageManager/projectResolution.json"
        lock = {"com.unity.pipeline": {"version": "1.2.0", "source": "registry"}}
        with self.assertRaisesRegex(ValueError, "Reimport"):
            toolchain.check_import(library, "new", lock)
        receipt.parent.mkdir(parents=True)
        record = dict(name="com.unity.pipeline", version="1.2.0", source="registry")
        receipt.write_text(json.dumps(dict(context=dict(unityVersion="new"),
                                           outputs={"com.unity.pipeline@1.2.0": record})))
        toolchain.check_import(library, "new", lock)
        with self.assertRaisesRegex(ValueError, "Stale Editor"):
            toolchain.check_import(library, "other", lock)
        lock["com.unity.pipeline"]["version"] = "1.3.0"
        with self.assertRaisesRegex(ValueError, "Stale imported com.unity.pipeline"):
            toolchain.check_import(library, "new", lock)

    def test_setup_refuses_foreign_destination(self):
        tools = self.project / "Tools"
        tools.mkdir()
        command = tools / "python.sh"
        command.write_bytes(Path(__file__).with_name("python.sh").read_bytes())
        command.chmod(0o700)
        target = self.root / "unrelated"
        target.mkdir()
        (self.root / "benchmark").symlink_to(target, target_is_directory=True)
        (self.root / "python").symlink_to(target, target_is_directory=True)
        for args in ([], ["--benchmark"]):
            result = subprocess.run([command, *args, "--setup", "--offline"],
                                    env=dict(os.environ, CROSSING_TOOLS=str(self.root)),
                                    capture_output=True, text=True)
            self.assertEqual(result.returncode, 2, result.stderr)
            self.assertFalse(list(target.iterdir()))

    def test_setup_rejects_wrong_uv(self):
        command = Path(__file__).with_name("python.sh")
        result = subprocess.run([command, "--setup", "--offline"],
                                env=dict(os.environ, CROSSING_TOOLS=str(self.root), UV_BIN="/usr/bin/true"),
                                capture_output=True, text=True)
        self.assertEqual(result.returncode, 2)
        self.assertIn("UV_BIN", result.stderr)
        self.assertFalse((self.root / "python").exists())

    @unittest.skipUnless(sys.platform == "darwin", "Git with Xcode helpers")
    def test_source_preserves_apple_git(self):
        # Without HOME, CLI state paths resolve against the working directory.
        # Probe from an empty owned folder so any write lands there, never in
        # the checkout or an account, and must leave it empty.
        tools = toolchain.tools_root()
        kept = {"PATH": str(tools / "bin") + ":" + os.environ["PATH"]}
        if "CROSSING_TOOLS" in os.environ:
            kept["CROSSING_TOOLS"] = os.environ["CROSSING_TOOLS"]
        with patch.dict(os.environ, kept, clear=True), contextlib.chdir(self.root):
            before = sorted(self.root.rglob("*"))
            result = toolchain.resolve("source")
            self.assertFalse((self.root / ".local/state/gh/device-id").exists(),
                             "GitHub CLI version probe wrote its device identifier")
            self.assertEqual(sorted(self.root.rglob("*")), before)
        self.assertEqual(result["paths"]["git"], "/usr/bin/git")
        self.assertTrue(os.access(result["paths"]["git_helper"], os.X_OK))
        self.assertRegex(result["versions"]["git"], r"^git version \d")
        self.assertRegex(result["versions"]["gh"], r"^gh version \d")

    def test_browser_lock(self):
        module = self.root / "node_modules/playwright"
        module.mkdir(parents=True)
        (module / "package.json").write_text('{"version":"0.0.1"}')
        with patch.dict(os.environ, PLAYWRIGHT_ROOT=str(self.root)), patch.object(toolchain, "run", return_value="v26.0.0"), \
                patch.object(toolchain, "executable", return_value=Path("/fake/node")):
            with self.assertRaisesRegex(ValueError, "locked Playwright"):
                toolchain.browser({}, {}, self.root)

    def test_pipeline_rejects_unrestricted_args(self):
        for args in (["script", "eval"], ["check", "ignored"], ["test", "--port"], ["test", "../SomeTest"]):
            result = subprocess.run([sys.executable, "-B", Path(__file__).with_name("editor_pipeline.py"), *args],
                                    text=True, capture_output=True)
            self.assertEqual(result.returncode, 2, result.stderr)


class Pipeline(unittest.TestCase):
    project = Path("/private/tmp/owned copy/Crossing")

    def test_descriptor_identity(self):
        record = dict(pid=77, projectPath=str(self.project), mode="batchmode", unityVersion="expected")
        identity(record, self.project, 77, "expected")
        for key, value in (("pid", 78), ("projectPath", "/wrong"), ("mode", "editor"), ("unityVersion", "stale")):
            with self.subTest(key=key), self.assertRaises(ValueError):
                identity({**record, key: value}, self.project, 77, "expected")

    def test_ambiguous_or_foreign(self):
        editor = dict(pid=77, projectPath=str(self.project), batchmode=True, editorVersion="expected",
                      state="ready", role="main")
        for records in ([], [editor], [editor, editor], [{**editor, "role": "clone"}], [{**editor, "pid": 4}]):
            payload = dict(success=True, data=dict(count=len(records), instances=records))
            if records == [editor]:
                ready(payload, self.project, 77, "expected")
            else:
                with self.assertRaises(ValueError):
                    ready(payload, self.project, 77, "expected")

    def test_block_arbitrary_internal_commands(self):
        with self.assertRaisesRegex(ValueError, "Unrestricted"):
            Editor.invoke(None, "command", "script", "eval", "1")
        with self.assertRaisesRegex(ValueError, "Unrestricted"):
            Editor.invoke(None, "command", "test", "run", "--mode", "editor", "--filter",
                          "ExampleTests.Run", "--async-tests", "true", "--wait")

    @unittest.skipUnless(sys.platform == "darwin", "macOS process notifications")
    def test_exit_wait(self):
        with subprocess.Popen(["/bin/sleep", ".1"]) as process:
            wait_for_exit([process.pid])
            self.assertEqual(process.wait(timeout=1), 0)
        wait_for_exit([process.pid])

    @unittest.skipUnless(sys.platform == "darwin", "macOS Editor test write protection")
    def test_editor_sandbox_allows_scratch_report_and_blocks_inherited_fallback(self):
        with tempfile.TemporaryDirectory(prefix="editor protection ") as folder:
            account = Path(folder).resolve()
            saved_reports = [account / location / name / "TestResults.xml"
                             for location in ("Library/Application Support", "Library/Caches")
                             for name in ("Meridian/The Crossing", "unity.Meridian.The Crossing")]
            for saved_report in saved_reports:
                saved_report.parent.mkdir(parents=True)
                saved_report.write_text("existing")
            writer = """
                report() { /bin/sh -c 'printf "%s" fresh > "$1"' report-writer "$1"; }
                report "$1" || exit 3
                shift
                for file in "$@"; do
                    if report "$file"; then exit 4; fi
                done
            """
            for build in (False, True):
                with self.subTest(build=build), patch.object(
                        editor_pipeline.pwd, "getpwuid", return_value=Mock(pw_dir=str(account))):
                    scratch_report = account / ("build.xml" if build else "import.xml")
                    protection = editor_pipeline.editor_write_protection(toolchain.PROJECT, build=build)
                    self.assertEqual(protection[-1].startswith(toolchain.EDITOR_OFFLINE), build)
                    result = subprocess.run([*protection, "/bin/sh", "-c", writer, "editor-writer",
                                             scratch_report, *saved_reports],
                                            capture_output=True, text=True, timeout=10)
                    self.assertEqual(result.returncode, 0, result.stderr)
                    self.assertEqual(scratch_report.read_text(), "fresh")
                    for saved_report in saved_reports:
                        self.assertEqual(saved_report.read_text(), "existing")

            # Unity and the package manager must still be able to rendezvous locally.
            loopback = """
import socket
with socket.socket() as listener:
    listener.settimeout(3)
    listener.bind(("127.0.0.1", 0))
    listener.listen(1)
    with socket.create_connection(listener.getsockname(), timeout=3) as client:
        with listener.accept()[0] as peer:
            client.sendall(b"ok")
            peer.settimeout(3)
            if peer.recv(2, socket.MSG_WAITALL) != b"ok":
                raise RuntimeError("Incomplete Editor loopback")
"""
            result = subprocess.run([*protection, sys.executable, "-IB", "-c", loopback],
                                    capture_output=True, text=True, timeout=10)
            self.assertEqual(result.returncode, 0, result.stderr)

    def test_completed_is_not_acceptance(self):
        for status in ("queued", "running", "failed", "cancelled", "superseded", "compiling", "resolving"):
            with self.assertRaises(ValueError):
                completed(dict(status=status, id="operation"))
        good = dict(status="completed", id="operation", failed=False, errors=[])
        completed(good)
        for delta in (dict(failed=True), dict(compilationFailed=True), dict(errors=["CS1525"]), dict(id=None)):
            with self.assertRaises(ValueError):
                completed({**good, **delta})
        completed(dict(status="up_to_date"))
        with self.assertRaises(ValueError):
            completed(dict(status="up_to_date", compilationFailed=True))


class BatchEditor(unittest.TestCase):
    """Offline owner controls for the two Unity result writers and NUnit contract."""

    selected = "Crossing.Editor.ExampleTests.Run"
    case = ('<test-case fullname="Crossing.Editor.ExampleTests.Run" classname="Crossing.Editor.ExampleTests" '
            'methodname="Run" result="Passed"/>')

    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="editor copy ")
        self.addCleanup(temp.cleanup)
        self.project = Path(temp.name).resolve() / "Crossing"
        self.logs = self.project / "Logs"
        self.logs.mkdir(parents=True)
        self.account = self.project.parent / "Real account"
        self.account.mkdir()
        self.settings = self.project / "ProjectSettings/ProjectSettings.asset"
        self.settings.parent.mkdir()
        shutil.copyfile(toolchain.PROJECT / "ProjectSettings/ProjectSettings.asset", self.settings)
        self.tools = dict(project=str(self.project), versions=dict(editor="6000.7.1f1", revision="abc"),
                          paths=dict(editor="/pinned/Unity", unity="/pinned/unity-cli"))
        self.enterContext(patch.object(editor_pipeline, "resolve", return_value=self.tools))
        self.enterContext(patch.object(sys, "platform", "darwin"))
        self.account_lookup = self.enterContext(patch.object(editor_pipeline.pwd, "getpwuid",
                                                            return_value=Mock(pw_dir=str(self.account))))
        self.enterContext(patch.dict(os.environ, MERIDIAN_JOB_WORKERS="3", HOME=str(self.project / "Alternate home")))
        self.output = self.enterContext(patch("sys.stdout", new_callable=io.StringIO))
        self.errors = self.enterContext(patch("sys.stderr", new_callable=io.StringIO))
        self.launch = self.enterContext(patch.object(subprocess, "Popen", side_effect=self.write_result))
        self.child = Mock(pid=123)
        self.child.poll.return_value = self.child.wait.return_value = 0
        self.report = self.nunit(self.case)
        self.log_extra = ""

    def nunit(self, body, number=1):
        return (f'<test-run testcasecount="{number}" result="Passed" total="{number}" passed="{number}" '
                f'failed="0" skipped="0" inconclusive="0"><test-suite type="Assembly" result="Passed" '
                f'fullname="{self.project}/Library/ScriptAssemblies/Assembly-CSharp-Editor.dll">'
                '<properties><property name="_PID" value="123"/><property name="platform" value="EditMode"/>'
                f'</properties>{body}</test-suite></test-run>')

    def write_result(self, command, *, cwd, stdin):
        self.assertEqual(cwd, self.project)
        self.assertEqual(stdin, subprocess.DEVNULL)
        self.xml = command[command.index("-testResults") + 1]
        self.perf = command[command.index("-perfTestResults") + 1]
        self.log = command[command.index("-logFile") + 1]
        self.assertEqual(self.xml.parent.parent, self.logs)
        self.assertEqual({path.parent for path in (self.xml, self.perf, self.log)}, {self.xml.parent})
        self.assertFalse(list(self.xml.parent.iterdir()))
        self.log.write_text(f"Batch mode:    YES\nSuccessfully changed project path to: {cwd}\n"
                            f"Initialize engine version: 6000.7.1f1 (abc)\nSaving results to: {self.xml}\n"
                            + self.log_extra)
        if self.report is not None:
            self.xml.write_text(self.report)
        return self.child

    def test_owned_editor_exact_selection_and_output_per_invocation(self):
        with patch.object(editor_pipeline, "PROJECT", self.project), patch.object(subprocess, "run") as slot, \
                patch.object(editor_pipeline.workspace, "lease") as lease, \
                patch.object(editor_pipeline.workspace, "verify") as verify, \
                patch.object(sys, "argv", ["editor_pipeline.py", "test", "ExampleTests.Run"]):
            editor_pipeline.main()
            slot.assert_called_once_with([sys.executable, "-B", self.project.parent / "benchmark/isolation.py",
                                          "owned", "editor"], check=True)
            lease.assert_called_once_with(self.project.parent, None)
            verify.assert_called_once_with(self.project.parent, lease.return_value.__enter__.return_value)
            lease.return_value.__exit__.assert_called_once()
        self.launch.assert_called_once_with(
            ["/usr/bin/sandbox-exec",
             "-D", f"PLAYER_DATA_0={self.account}/Library/Application Support/Meridian",
             "-D", f"PLAYER_DATA_1={self.account}/Library/Application Support/unity.Meridian.The Crossing",
             "-D", f"PLAYER_DATA_2={self.account}/Library/Caches/Meridian",
             "-D", f"PLAYER_DATA_3={self.account}/Library/Caches/unity.Meridian.The Crossing", "-p",
             '(version 1)(allow default)'
             '(deny file-write* (subpath (param "PLAYER_DATA_0")))'
             '(deny file-write* (subpath (param "PLAYER_DATA_1")))'
             '(deny file-write* (subpath (param "PLAYER_DATA_2")))'
             '(deny file-write* (subpath (param "PLAYER_DATA_3")))',
             "/pinned/Unity", "-batchmode", "-nographics", "-noaudio", "-job-worker-count", "3",
             "-projectPath", self.project, "-logFile", self.log, "-runTests", "-testPlatform", "EditMode",
             "-testFilter", r"^Crossing\.Editor\.ExampleTests\.Run$", "-testResults", self.xml,
             "-perfTestResults", self.perf], cwd=self.project, stdin=subprocess.DEVNULL)
        self.account_lookup.assert_called_once_with(os.getuid())
        receipt = json.loads(self.output.getvalue().splitlines()[-1])
        self.assertEqual(receipt["tests"], dict(total=1, passed=1))
        self.assertIsNone(receipt["performanceResults"])
        previous = self.xml.parent
        Editor(self.project).test(self.selected)
        self.assertNotEqual(previous, self.xml.parent)

    pipeline_teardown = "[Pipeline] Pipeline stopped\nCleanup mono\nCodeReloadManager destroyed\n"

    def pipeline_startup(self, editor):
        return ("Batch mode:              YES\n"
                f"-logFile\n{editor.log}\nSuccessfully changed project path to: {self.project}\n"
                "Initialize engine version: 6000.7.1f1 (abc)\n"
                "[Pipeline] Pipeline started (HTTP port 7800, protocol transport port 52742)\n")

    def test_pipeline_uses_guarded_editor_and_scoped_cli_until_teardown(self):
        editor = Editor(self.project)
        self.child.poll.return_value = None
        editor.descriptor.parent.mkdir(parents=True)
        descriptor = dict(pid=123, projectPath=str(self.project), mode="batchmode", unityVersion=editor.version)
        instance = dict(pid=123, projectPath=str(self.project), batchmode=True, editorVersion=editor.version,
                        state="ready", role="main")
        commands = ("script recompile", "editor status", "console status", "editor quit")
        replies = iter((dict(success=True, data=dict(count=1, instances=[instance])),
                        dict(commands=[dict(command=command) for command in commands]),
                        dict(quitting=True, exitCode=0)))

        def launch(command, *, cwd, stdin):
            self.assertEqual((cwd, stdin), (self.project, subprocess.DEVNULL))
            self.assertEqual(command[0], "/usr/bin/sandbox-exec")
            self.assertIn(f"PLAYER_DATA_0={self.account}/Library/Application Support/Meridian", command)
            self.assertEqual(command[command.index("-p") + 2:],
                             ["/pinned/Unity", "-batchmode", "-nographics", "-noaudio", "-job-worker-count", "3",
                              "-projectPath", self.project, "-logFile", editor.log])
            self.assertEqual(editor.log.parent.parent, self.logs)
            self.assertTrue(editor.log.parent.name.startswith("pipeline-editor-"))
            editor.descriptor.write_text(json.dumps(descriptor))
            editor.log.with_name("editor_old.log").write_text(self.pipeline_startup(editor) + self.pipeline_teardown)
            editor.log.write_text("VBCSCompilerPreWarmer: requested VBCSCompiler shutdown\n")
            return self.child

        def invoke(command, **options):
            self.assertEqual(command[0], "/pinned/unity-cli")
            self.assertEqual(command[command.index("--project-path") + 1], self.project)
            self.assertEqual(options["cwd"], self.project)
            self.assertEqual(options["env"]["HOME"], str(self.project / "Builds/Tools/UnityCLI"))
            if command[1:4] == ["command", "editor", "quit"]:
                self.child.poll.return_value = 0
            return Mock(returncode=0, stdout=json.dumps(next(replies)))

        self.launch.side_effect = launch
        with patch.object(subprocess, "run", side_effect=invoke) as cli, \
                patch.object(editor_pipeline, "package_manager", side_effect=[[456], [457], [458]]) as helpers, \
                patch.object(editor_pipeline, "wait_for_exit") as wait:
            editor.start()
            editor.stop()
        self.assertEqual(cli.call_count, 3)
        self.assertEqual(cli.call_args.args[0][1:4], ["command", "editor", "quit"])
        self.assertEqual([call.args for call in helpers.call_args_list], [(123,), (123,), ()])
        self.assertEqual([call.args for call in wait.call_args_list], [([456, 457],), ([458],)])
        self.child.terminate.assert_not_called()

    def test_pipeline_refuses_unsafe_storage_or_descriptor_before_cli(self):
        editor = Editor(self.project)
        with patch.object(self.account_lookup.return_value, "pw_dir", "relative-home"), \
                self.assertRaisesRegex(ValueError, "absolute account home"):
            editor.start()
        editor.descriptor.parent.parent.mkdir()
        editor.descriptor.parent.symlink_to(self.account, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "Link in"):
            editor.start()
        self.launch.assert_not_called()
        self.assertFalse((self.project / "Builds").exists())
        editor.descriptor.parent.unlink()
        self.launch.side_effect = FileNotFoundError("/usr/bin/sandbox-exec")
        with self.assertRaises(FileNotFoundError):
            editor.start()
        self.launch.assert_called_once()
        self.assertEqual(self.launch.call_args.args[0][0], "/usr/bin/sandbox-exec")

        editor.process = self.child
        self.child.poll.return_value = None
        editor.descriptor.parent.mkdir()
        other = self.account / "another-descriptor"
        other.write_text("{}")
        editor.descriptor.symlink_to(other)
        with patch.object(subprocess, "run") as cli, self.assertRaisesRegex(ValueError, "Link in"):
            editor.invoke("command", "editor", "quit")
        cli.assert_not_called()
        editor.descriptor.unlink()
        editor.descriptor.write_text("[]")
        with patch.object(subprocess, "run") as cli, self.assertRaisesRegex(ValueError, "Pipeline descriptor"):
            editor.invoke("command", "editor", "quit")
        cli.assert_not_called()

    upm_pipe = ("[Unity Package Manager (Upm)]\nApplication terminated due to an uncaught exception:\n"
                "  Error: write EPIPE\n    at WriteWrap.onWriteComplete (node:internal/test:61:2) {\n"
                "  errno: -32,\n  code: 'EPIPE',\n  syscall: 'write'\n}\n")

    def test_helper_failure_needs_native_cleanup_even_without_pipeline(self):
        # The import reader uses the same check without a Pipeline server.
        editor = Editor(self.project)
        editor.log = self.logs / "Cleanup mono" / "import.log"
        startup, restart = self.pipeline_startup(editor).rsplit("[Pipeline] ", 1)
        restart = "[Pipeline] " + restart
        cleanup = "Cleanup mono\n"
        destroyed = "CodeReloadManager destroyed\n"
        for name, text in (
            ("missing cleanup", startup + destroyed),
            ("shutdown before startup", cleanup + destroyed + startup),
            ("cleanup before startup", cleanup + startup + destroyed),
            ("restart after shutdown", startup + cleanup + destroyed + restart),
            ("repeated cleanup", startup + cleanup + cleanup + destroyed),
            ("repeated destruction", startup + cleanup + destroyed + destroyed),
            ("second engine", startup + cleanup + "Initialize engine version: 6000.7.1f1 (abc)\n" +
             cleanup + destroyed),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, "uncaught exception"):
                editor_pipeline.verify_editor_log(text + self.upm_pipe, self.project, log=editor.log)
        with patch("sys.stderr", new_callable=io.StringIO) as report:
            editor_pipeline.verify_editor_log(startup + cleanup + destroyed + self.upm_pipe,
                                              self.project, log=editor.log)
            self.assertIn("EPIPE after Editor shutdown", report.getvalue())

    def test_pipeline_rejects_incomplete_or_foreign_shutdown(self):
        upm = self.upm_pipe
        for case, error in (("split", None), ("whole", None), ("startup", "Incomplete Editor shutdown"),
                            ("late pipe", None), ("early pipe", "uncaught exception"),
                            ("other failure", "uncaught exception"), ("unknown writer", "uncaught exception"),
                            ("repeated failure", "uncaught exception"), ("wrong code", "uncaught exception"),
                            ("short pipe", "uncaught exception"), ("extra failure", "uncaught exception"),
                            ("reload", "Incomplete Editor shutdown"), ("restart", "Incomplete Editor shutdown"),
                            ("missing", "Missing fresh Pipeline"),
                            ("wrong project", "Wrong engine, project or Editor mode"),
                            ("wrong run", "different invocation"), ("stale", "Stale or foreign Pipeline log"),
                            ("foreign directory", "Replaced or foreign"),
                            ("rotated leak", "outstanding resource"), ("current leak", "rejected object destruction"),
                            ("failed child", "Editor failed")):
            editor = Editor(self.project)
            folder = self.logs / case
            folder.mkdir(mode=0o700)
            editor.log = folder / "editor.log"
            editor.log_owner = folder.stat()
            editor.started = editor_pipeline.time.time_ns()
            editor.process = self.child
            state = 6 if case == "failed child" else 0
            self.child.poll.return_value = self.child.wait.return_value = state
            startup, teardown = self.pipeline_startup(editor), self.pipeline_teardown
            if case == "wrong project":
                startup = startup.replace(f"changed project path to: {self.project}", "changed project path to: /other")
            if case == "wrong run":
                startup = startup.replace(str(editor.log), str(self.logs / "different run/editor.log"))
            rotated = None
            if case in {"split", "stale", "rotated leak"}:
                rotated = folder / "editor_old.log"
                rotated.write_text(startup + ("A Native Collection has not been disposed\n" if case == "rotated leak" else ""))
                startup = ""
            if case == "stale":
                os.utime(rotated, (1, 1))
            if case == "startup":
                teardown = ""
            if case == "reload":
                teardown = "[Pipeline] Pipeline stopped\n"
            if case == "restart":
                restart = "[Pipeline] Pipeline started (HTTP port 7800, protocol transport port 52742)\n"
                teardown = teardown.replace("Cleanup mono\n", restart + "Cleanup mono\n")
            if case in {"early pipe", "repeated failure"}:
                startup += upm
            if case in {"late pipe", "repeated failure"}:
                teardown += upm
            if case == "wrong code":
                teardown += upm.replace("code: 'EPIPE'", "code: 'EIO'")
            if case == "extra failure":
                teardown += upm.replace("write EPIPE", "write EPIPE\n  Error: read EIO")
            if case == "short pipe":
                teardown += upm.split("    at ")[0]
            if case == "other failure":
                teardown += upm.replace("write EPIPE", "read EIO")
            if case == "unknown writer":
                teardown += upm.split("\n", 1)[1]
            if case == "current leak":
                teardown += "Mesh: Destroy may not be called from edit mode\n"
            if case != "missing":
                editor.log.write_text(startup + teardown)
            if case == "foreign directory":
                folder.rename(self.logs / "former")
                folder.mkdir(mode=0o700)
                editor.log.write_text(startup + teardown)
            with self.subTest(case=case), patch.object(editor_pipeline, "package_manager", return_value=[]), \
                    patch.object(editor_pipeline, "wait_for_exit") as wait:
                if error:
                    with self.assertRaisesRegex(ValueError, error):
                        editor.stop()
                elif case == "late pipe":
                    with patch("sys.stderr", new_callable=io.StringIO) as report:
                        editor.stop()
                    self.assertIn("EPIPE after Editor shutdown", report.getvalue())
                else:
                    editor.stop()
                self.assertEqual(wait.call_count, 2)
        self.child.terminate.assert_not_called()

    def test_pipeline_early_failure_still_observes_helpers_before_releasing_lease(self):
        self.child.poll.side_effect = [None, None, None]
        self.child.wait.return_value = 1
        editor = Editor(self.project)
        editor.process = self.child
        editor.descriptor.parent.mkdir(parents=True)
        editor.descriptor.write_text(json.dumps(dict(pid=123, projectPath=str(self.project), mode="batchmode",
                                                     unityVersion=editor.version)))
        with patch.object(subprocess, "run", return_value=Mock(returncode=0, stdout=b"[]")), \
                patch.object(editor_pipeline, "package_manager", side_effect=[[456], [457]]) as helpers, \
                patch.object(editor_pipeline, "wait_for_exit") as wait, \
                self.assertRaisesRegex(ValueError, "Malformed Pipeline reply"):
            editor.stop()
        self.assertEqual([call.args for call in helpers.call_args_list], [(123,), ()])
        self.assertEqual([call.args for call in wait.call_args_list], [([456],), ([457],)])
        self.child.terminate.assert_called_once()

    def test_pipeline_refuses_foreign_quit_and_reaps_owned_child(self):
        editor = Editor(self.project)
        editor.process = self.child
        editor.descriptor.parent.mkdir(parents=True)
        self.child.poll.return_value = None
        descriptor = dict(pid=self.child.pid, projectPath=str(self.project), mode="batchmode",
                          unityVersion=editor.version)
        for key, value in (("pid", 321), ("projectPath", str(self.account)),
                           ("mode", "editor"), ("unityVersion", "stale")):
            with self.subTest(key=key):
                self.child.reset_mock()
                editor.helpers = []
                foreign = json.dumps({**descriptor, key: value})
                editor.descriptor.write_text(foreign)
                with patch.object(subprocess, "run") as cli, \
                        patch.object(editor_pipeline, "package_manager", side_effect=[[456], [457]]) as helpers, \
                        patch.object(editor_pipeline, "wait_for_exit") as wait, \
                        self.assertRaisesRegex(ValueError, "Foreign, interactive or stale Pipeline descriptor"):
                    editor.stop()
                cli.assert_not_called()
                self.child.terminate.assert_called_once_with()
                self.child.wait.assert_called_once_with(timeout=15)
                self.child.kill.assert_not_called()
                self.assertEqual([call.args for call in helpers.call_args_list], [(self.child.pid,), ()])
                self.assertEqual([call.args for call in wait.call_args_list], [([456],), ([457],)])
                self.assertEqual(editor.descriptor.read_text(), foreign)

    def test_bad_selectors_and_output_overrides_before_admission(self):
        with patch.object(subprocess, "run") as slot:
            for values in ([], [""], ["Crossing.Editor"], ["ExampleTests"], ["Crossing.Editor.ExampleTests"],
                           ["ExampleTests."], [".Run"], ["Foo..Bar"], ["Foo.*"], ["Foo.Run;Bar.Run"],
                           ["!Foo.Run"], ["Foo.Run", "-testResults", "x"], ["Foo.Run", "-perfTestResults", "x"]):
                with self.subTest(values=values), patch.object(sys, "argv", ["pipeline", "test", *values]), \
                        self.assertRaises(SystemExit) as error:
                    editor_pipeline.main()
                self.assertEqual(error.exception.code, 2)
            slot.assert_not_called()
        with patch.dict(os.environ, MERIDIAN_JOB_WORKERS="-quit"), self.assertRaisesRegex(ValueError, "worker"):
            Editor(self.project).test(self.selected)
        self.launch.assert_not_called()

    def test_prelaunch_containment(self):
        other = self.project.parent / "elsewhere"
        self.logs.rename(other)
        self.logs.symlink_to(other)
        with self.assertRaisesRegex(ValueError, "owned writable"):
            Editor(self.project).test(self.selected)
        self.assertFalse(list(other.iterdir()))
        self.logs.unlink()
        self.logs.mkdir()
        stale = self.logs / "stale"
        stale.mkdir()
        (stale / "tests.xml").write_text(self.report)
        for folder in (other, stale):
            with patch.object(tempfile, "mkdtemp", return_value=folder), self.assertRaisesRegex(ValueError, "fresh"):
                Editor(self.project).test(self.selected)
        (self.project / "Temp").mkdir()
        (self.project / "Temp/UnityLockfile").symlink_to(other / "missing")
        with self.assertRaisesRegex(ValueError, "stale lock"):
            Editor(self.project).test(self.selected)
        self.launch.assert_not_called()

    def test_refuses_editor_without_account_write_protection(self):
        with patch.object(sys, "platform", "linux"), self.assertRaisesRegex(ValueError, "requires macOS"):
            Editor(self.project).test(self.selected)
        with patch.object(self.account_lookup.return_value, "pw_dir", "relative-home"), \
                self.assertRaisesRegex(ValueError, "absolute account home"):
            Editor(self.project).test(self.selected)
        redirected = self.account / "Library/Application Support/Meridian/The Crossing"
        redirected.parent.mkdir(parents=True)
        redirected.symlink_to(self.project, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "Redirected macOS player data"):
            Editor(self.project).test(self.selected)
        redirected.unlink()
        alternate = self.account / "Library/Application Support/unity.Meridian.The Crossing"
        alternate.symlink_to(self.project, target_is_directory=True)
        with self.assertRaisesRegex(ValueError, "Redirected macOS player data"):
            Editor(self.project).test(self.selected)
        self.launch.assert_not_called()
        self.assertFalse(list(self.logs.iterdir()))

    def test_refuses_other_or_ambiguous_player_identity_before_launch(self):
        source = self.settings.read_text()
        for key, value, alternatives in (
                ("companyName", "Meridian", ("SyntheticCompany", "meridian", "../Meridian", '"Meridian"')),
                ("productName", "The Crossing", ("Another Game", "the Crossing", "The  Crossing", "The Crossing."))):
            item = f"  {key}: {value}"
            for alternate in ("", *(f"  {key}: {name}" for name in alternatives),
                              f"{item}\n{item}", f'{item}\n  "{key}": Elsewhere',
                              f"{item}\n  {key} : Elsewhere"):
                with self.subTest(key=key, replacement=alternate), self.assertRaisesRegex(
                        ValueError, "player identity|canonical Unity PlayerSettings"):
                    self.settings.write_text(source.replace(item + "\n", alternate + "\n"))
                    Editor(self.project).test(self.selected)
        self.settings.unlink()
        alternate_settings = self.project.parent / "AlternateSettings.asset"
        alternate_settings.write_text(source)
        self.settings.symlink_to(alternate_settings)
        with self.assertRaisesRegex(ValueError, "Link in"):
            Editor(self.project).test(self.selected)
        self.launch.assert_not_called()
        self.assertFalse(list(self.logs.iterdir()))

    def test_missing_sandbox_never_retries_editor_unprotected(self):
        self.launch.side_effect = FileNotFoundError("/usr/bin/sandbox-exec")
        with self.assertRaises(FileNotFoundError):
            Editor(self.project).test(self.selected)
        self.launch.assert_called_once()
        self.assertEqual(self.launch.call_args.args[0][0], "/usr/bin/sandbox-exec")

    def test_rejects_false_success(self):
        valid = self.report
        for report in (None, "<test-run>", self.nunit("", 0), self.nunit(self.case * 2, 2),
                       valid.replace('value="123"', 'value="321"'), valid.replace("EditMode", "PlayMode"),
                       valid.replace("Assembly-CSharp-Editor", "Other"), valid.replace("Run", "RunMore"),
                       valid.replace('total="1"', 'total="2"'), valid.replace('passed="1"', 'passed="0"'),
                       valid.replace('type="Assembly"', 'type="Assembly" failed="1"'),
                       valid.replace('skipped="0"', 'skipped="1"'), valid.replace('failed="0"', 'failed="1"'),
                       valid.replace('inconclusive="0"', 'inconclusive="1"'),
                       valid.replace('result="Passed"/>', 'result="Failed"/>')):
            self.report = report
            with self.subTest(report=report), self.assertRaises((ValueError, FileNotFoundError)):
                Editor(self.project).test(self.selected)
        second = self.selected.replace(".Run", ".Other")
        other = self.case.replace("Run", "Other")
        inventory = {self.selected: ("original-one", ()), second: ("original-two", ())}
        xml = self.logs / "role.xml"
        def verify():
            return editor_pipeline.verify_nunit(
                xml, "unity-editmode", self.project, 123, inventory=inventory, denominator=7)

        for cases, denominator in ((self.case + other, 7), (self.case, 7), (self.case * 2, 7),
                                   (self.case + other.replace("Passed", "Skipped"), 7),
                                   (self.case + other.replace("Passed", "Failed"), 7),
                                   (self.case + other, 8)):
            with self.subTest(roleCases=cases, denominator=denominator):
                xml.write_text(self.nunit(cases, cases.count("<test-case")).replace(
                    'type="Assembly"', f'type="Assembly" testcasecount="{denominator}"'))
                if cases == self.case + other and denominator == 7:
                    self.assertEqual(verify(), dict(total=2, passed=2))
                else:
                    with self.assertRaises(ValueError):
                        verify()
        self.report = valid
        self.log_extra = "Saving results to: foreign\n"
        with self.assertRaisesRegex(ValueError, "destination"):
            Editor(self.project).test(self.selected)

    def test_all_cases_of_exact_parameterized_method(self):
        selected = "Crossing.Editor.RidgeInstrumentTests.InstrumentFollowsTheDisplayedSample"
        fixture, method = selected.rsplit(".", 1)
        source = self.project / "Assets/Editor/RidgeInstrumentTests.cs"
        source.parent.mkdir(parents=True)
        source.touch()
        catalogue = self.project / "Tools/checkout_inventory.json"
        catalogue.parent.mkdir()
        key = f"tool:public/test/nunit/{fixture.removeprefix('Crossing.Editor.')}.{method}"
        catalogue.write_text(json.dumps(dict(schema=1, editorColumns=editor_pipeline.EDITOR_COLUMNS,
            editorTests=[[key, selected, str(source.relative_to(self.project.parent)),
                          "unity-editmode", ["Custodians", "FarShore"], "ordinary"]],
            scope=dict(portable=["ordinary"], held=["official-aggregate-held"]))))
        plain = self.case.replace("Crossing.Editor.ExampleTests", fixture).replace("Run", method)
        self.report = self.nunit(plain)
        with self.assertRaisesRegex(ValueError, "parameter cases"):
            Editor(self.project).test(selected)
        for sides in (("Custodians", "FarShore"), ("Custodians",), ("Custodians", "Custodians"),
                      ("Custodians", "Other"), ("Custodians", "FarShore", "Other")):
            cases = [plain.replace(selected, f"{selected}({side})") for side in sides]
            self.report = self.nunit(f'<test-suite type="ParameterizedMethod" result="Passed" '
                                     f'fullname="{selected}" testcasecount="{len(cases)}">{"".join(cases)}</test-suite>',
                                     len(cases))
            if sides == ("Custodians", "FarShore"):
                Editor(self.project).test(selected)
                self.assertEqual(json.loads(self.output.getvalue().splitlines()[-1])["tests"]["passed"], 2)
            else:
                with self.assertRaisesRegex(ValueError, "parameter cases"):
                    Editor(self.project).test(selected)

        self.report = self.nunit(f'<test-suite type="ParameterizedMethod" result="Passed" '
                                 f'fullname="{selected}" testcasecount="2">'
                                 f'{plain.replace(selected, selected + "(Custodians)")}'
                                 f'{plain.replace(selected, selected + "(FarShore)")}</test-suite>', 2)
        self.report = self.report.replace('type="Assembly"', 'type="Assembly" testcasecount="2"')
        self.log_extra = "Forcing GfxDevice: Null\n"
        with patch.object(editor_pipeline.time, "monotonic", return_value=4):
            Editor(self.project).test_role("unity-editmode", (selected,))
        self.child.wait.assert_called_with(timeout=1200)
        outcome = json.loads(self.output.getvalue().splitlines()[-1])
        self.assertEqual(outcome["caseIds"], [key])
        self.assertEqual(outcome["assemblyCases"], 2)
        self.launch.reset_mock()
        for role, requested in (("unity-editmode-metal", (selected,)),
                                ("unity-editmode", (selected, selected)),
                                ("unity-editmode", ("Absent.Run",))):
            with self.subTest(role=role, requested=requested), self.assertRaisesRegex(ValueError, "wrong-runner"):
                Editor(self.project).test_role(role, requested)
        self.launch.assert_not_called()

    def test_static_editor_modes_join_shared_leaves_only_after_their_own_roles_pass(self):
        leaf_prefix = "tool:public/test/nunit/"
        mode_prefix = "tool:public/test/editor-static/"
        cpu, metal = "unity-editmode", "unity-editmode-metal"
        capacity = leaf_prefix + "RidgeTraceGraphTests.CheckCapacity"
        trace = leaf_prefix + "RidgeTraceGraphTests.VerifyGraphics"
        valley = leaf_prefix + "ValleyCompositeTests.VerifyGraphics"
        burst = leaf_prefix + "RidgeProjectionTests.VerifyBurst"
        routes = {mode_prefix + name: cases for name, cases in (
            ("RidgeTraceGraphTests.CheckCapacity", [capacity]),
            ("RidgeTraceGraphTests.Run", [capacity, trace]),
            ("RidgeProjectionTests.VerifyBurst", [burst]),
            ("RiverMirrorFormatTests.VerifyTargetLifetimes", [valley]),
            ("ValleyCompositeTests.VerifyGraphics", [valley]),
        )}
        rows = []
        for leaf, role in ((capacity, cpu), (trace, metal), (valley, metal), (burst, metal)):
            method = leaf.removeprefix(leaf_prefix)
            source = self.project / "Assets/Editor" / (method.split(".")[0] + ".cs")
            source.parent.mkdir(parents=True, exist_ok=True)
            source.touch()
            rows.append([leaf, "Crossing.Editor." + method, str(source.relative_to(self.project.parent)),
                         role, [], "ordinary"])
        catalogue = dict(schema=1, editorColumns=editor_pipeline.EDITOR_COLUMNS, editorTests=rows,
                         scope=dict(portable=["ordinary"], held=[]),
                         originalR4ModeIds=dict.fromkeys(routes, "staticEditor"),
                         editorStaticRoutes=list(routes.items()))
        manifest = self.project / "Tools/checkout_inventory.json"
        manifest.parent.mkdir()
        manifest.write_text(json.dumps(catalogue))
        outcomes = {}
        for role, device in ((cpu, "Null"), (metal, "Metal")):
            selected, _ = editor_pipeline.editor_selection(self.project, role)
            cases = []
            for name in selected:
                owner, method = name.rsplit(".", 1)
                cases.append(f'<test-case fullname="{name}" classname="{owner}" methodname="{method}" result="Passed"/>')
            self.report = self.nunit("".join(cases), len(cases)).replace(
                'type="Assembly"', 'type="Assembly" testcasecount="4"')
            self.log_extra = f"Forcing GfxDevice: {device}\n"
            if role == metal:
                self.log_extra += "Initializing Metal device caps: fixture\n"
            with patch.object(editor_pipeline.time, "monotonic", return_value=4):
                Editor(self.project).test_role(role, ())
            self.child.wait.assert_called_with(timeout=2400)
            outcomes[role] = json.loads(self.output.getvalue().splitlines()[-1])
            self.assertEqual(outcomes[role]["caseIds"], [case for case, _ in selected.values()])
        self.assertEqual(self.launch.call_count, 2)
        self.assertEqual(set(editor_pipeline.editor_static_outcomes(catalogue, outcomes).values()), {"passed"})
        unrun = editor_pipeline.editor_static_outcomes(catalogue, {cpu: outcomes[cpu]})
        self.assertEqual([mode for mode, result in unrun.items() if result == "passed"],
                         [mode_prefix + "RidgeTraceGraphTests.CheckCapacity"])
        bad = dict(outcomes[metal], caseIds=[trace, valley, valley])
        with self.assertRaisesRegex(ValueError, "duplicate or foreign"):
            editor_pipeline.editor_static_outcomes(catalogue, {cpu: outcomes[cpu], metal: bad})
        omitted = dict(catalogue, editorStaticRoutes=catalogue["editorStaticRoutes"][:-1])
        with self.assertRaisesRegex(ValueError, "Missing original static Editor bindings"):
            editor_pipeline.editor_static_routes(omitted)
        unknown = dict(catalogue, editorStaticRoutes=[*catalogue["editorStaticRoutes"][:-1],
                       (mode_prefix + "ValleyCompositeTests.VerifyGraphics", [leaf_prefix + "Missing.Run"])])
        with self.assertRaisesRegex(ValueError, "unsupported static Editor binding"):
            editor_pipeline.editor_static_routes(unknown)
        root = self.project.parent
        workspace = editor_pipeline.workspace
        (root / workspace.SEAL).touch()
        meta_key = workspace.PLUGIN + ".meta"
        meta = root / meta_key
        meta.parent.mkdir(parents=True)
        meta.write_bytes(b"fileFormatVersion: 2\nguid: owned fixture\n")
        body = meta.read_bytes()
        seal = dict(files={meta_key: workspace.sha(meta)}, executables=[], revision="fixture",
                    privateSources="a" * 64)

        def write_import(*args, **kwargs):
            child = self.write_result(*args, **kwargs)
            with self.log.open("a") as stream:
                stream.write(f"-logFile\n{self.log}\n")
            if changed:
                meta.write_bytes(b"changed metadata")
            else:
                meta.unlink()
            return child

        passed_report = self.report
        for fault in (None, "changed metadata", "failed XML", "publish race"):
            meta.write_bytes(body)
            changed = fault == "changed metadata"
            if fault == "failed XML":
                self.report = passed_report.replace('result="Passed"/>', 'result="Failed"/>', 1)
            else:
                self.report = passed_report
            with self.subTest(fault=fault), patch.object(subprocess, "Popen", side_effect=write_import), \
                    patch.object(workspace, "restore_editor_import", return_value={}) as restore, \
                    patch.object(workspace, "_checked_files", side_effect=lambda *_args, **_kwargs:
                                 ({meta_key: workspace.sha(meta)}, [])), \
                    patch.object(workspace_lifecycle, "record_editor_test_import") as evidence:
                if fault == "failed XML":
                    output_start = len(self.output.getvalue())
                    with self.assertRaisesRegex(ValueError, "did not pass"):
                        Editor(self.project).test_role(metal, (), source_seal=seal)
                    self.assertFalse(meta.exists())
                    self.assertNotIn('"tests":', self.output.getvalue()[output_start:])
                    restore.assert_not_called()
                    evidence.assert_not_called()
                elif fault == "publish race":
                    publish = workspace_archive._publish

                    def competing_file(stage, target):
                        self.assertEqual(stage.parent, meta.parent)
                        self.assertEqual(stage.read_bytes(), body)
                        target.write_bytes(b"competing metadata")
                        publish(stage, target)

                    with patch.object(workspace_archive, "_publish", side_effect=competing_file), \
                            self.assertRaises(FileExistsError):
                        Editor(self.project).test_role(metal, (), source_seal=seal)
                    self.assertEqual(meta.read_bytes(), b"competing metadata")
                    restore.assert_not_called()
                    evidence.assert_not_called()
                elif changed:
                    with self.assertRaisesRegex(ValueError, "Staged input changed"):
                        Editor(self.project).test_role(metal, (), source_seal=seal)
                    self.assertEqual(meta.read_bytes(), b"changed metadata")
                    evidence.assert_not_called()
                else:
                    Editor(self.project).test_role(metal, (), source_seal=seal)
                    self.assertEqual(meta.read_bytes(), body)
                    evidence.assert_called_once()
                self.assertFalse(list(meta.parent.glob(".crossing-editor-*")))
        (root / workspace.SEAL).unlink()
        self.report = self.report.replace('result="Passed"/>', 'result="Skipped"/>', 1)
        with self.assertRaisesRegex(ValueError, "did not pass"):
            Editor(self.project).test_role(metal, ())

        # Shared verify_test_results controls for second readers (e.g. verify_editor).
        engine = "6000.7.1f1 (abc)"
        cpu_selected, _ = editor_pipeline.editor_selection(self.project, cpu)
        cpu_name = next(iter(cpu_selected))
        cpu_owner, cpu_method = cpu_name.rsplit(".", 1)
        cpu_report = self.nunit(
            f'<test-case fullname="{cpu_name}" classname="{cpu_owner}" methodname="{cpu_method}" result="Passed"/>',
            1).replace('type="Assembly"', 'type="Assembly" testcasecount="4"')

        def role_log(folder, *, device, metal_caps=None, log_path=None, project_path=None,
                     engine_line=engine, results_path=None, extra=""):
            log_file = folder / "editor.log" if log_path is None else log_path
            xml_file = folder / "tests.xml" if results_path is None else results_path
            lines = ["Batch mode:    YES"]
            if log_file:
                lines.extend(["-logFile", str(log_file)])
            lines.extend([
                f"Successfully changed project path to: {self.project if project_path is None else project_path}",
                f"Initialize engine version: {engine_line}",
            ])
            if device is not None:
                lines.append(f"Forcing GfxDevice: {device}")
            if metal_caps is not None:
                lines.append(f"Initializing Metal device caps: {metal_caps}")
            if xml_file:
                lines.append(f"Saving results to: {xml_file}")
            return "\n".join(lines) + "\n" + extra

        # Positive: all three roles (Null, Metal, Host/Null), rotated editor_old.log, and non-sealed single method.
        for tag, role, inv, report, device, caps in (
            ("pos-cpu", cpu, cpu_selected, cpu_report, "Null", None),
            ("pos-metal", metal, selected, passed_report, "Metal", "Apple M4"),
            ("pos-host", "unity-editmode-host", cpu_selected, cpu_report, "Null", None),
        ):
            folder = self.logs / f"pipeline-test-{tag}"
            folder.mkdir(mode=0o700)
            (folder / "tests.xml").write_text(report)
            (folder / "editor.log").write_text(role_log(folder, device=device, metal_caps=caps))
            started = min((folder / "tests.xml").stat().st_mtime_ns, (folder / "editor.log").stat().st_mtime_ns)
            self.assertEqual(
                editor_pipeline.verify_test_results(
                    folder, self.project, role, 123, engine, started, inventory=inv, denominator=4),
                dict(total=len(inv), passed=len(inv)))

        rotated = self.logs / "pipeline-test-rotated"
        rotated.mkdir(mode=0o700)
        (rotated / "tests.xml").write_text(passed_report)
        (rotated / "editor_old.log").write_text(role_log(rotated, device="Metal", metal_caps="Apple M4"))
        (rotated / "performance.json").write_text('{"Results":[{"Name":"ValleyCompositeTests.VerifyGraphics"}]}')
        (rotated / "editor.log").write_text(f"Saving performance results to: {rotated / 'performance.json'}\n")
        started = min((rotated / n).stat().st_mtime_ns
                      for n in ("tests.xml", "editor_old.log", "editor.log", "performance.json"))
        self.assertEqual(
            editor_pipeline.verify_test_results(
                rotated, self.project, metal, 123, engine, started, inventory=selected, denominator=4),
            dict(total=3, passed=3))

        single = self.logs / "pipeline-test-single"
        single.mkdir(mode=0o700)
        (single / "tests.xml").write_text(self.nunit(self.case))
        (single / "editor.log").write_text(role_log(single, device=None, log_path=False))
        started = min((single / "tests.xml").stat().st_mtime_ns, (single / "editor.log").stat().st_mtime_ns)
        self.assertEqual(
            editor_pipeline.verify_test_results(
                single, self.project, self.selected, 123, engine, started, require_log=False),
            dict(total=1, passed=1))

        # Absent, device-change / swapped-renderer, foreign, and shutdown failures.
        absent_dir = self.logs / "pipeline-test-absent-log"
        absent_dir.mkdir(mode=0o700)
        (absent_dir / "tests.xml").write_text(passed_report)
        with self.assertRaisesRegex(ValueError, "Missing fresh Editor test log"):
            editor_pipeline.verify_test_results(
                absent_dir, self.project, metal, 123, engine, (absent_dir / "tests.xml").stat().st_mtime_ns,
                inventory=selected, denominator=4)

        for label, role, inv, report, kwargs, pattern in (
            ("metal-missing-device", metal, selected, passed_report, dict(device=None), "required Metal device"),
            ("metal-wrong-null", metal, selected, passed_report, dict(device="Null"), "required Metal device"),
            ("metal-missing-caps", metal, selected, passed_report, dict(device="Metal", metal_caps=None),
             "required Metal device"),
            ("metal-blank-caps", metal, selected, passed_report, dict(device="Metal", metal_caps="   "),
             "required Metal device"),
            ("metal-contradictory", metal, selected, passed_report,
             dict(device="Metal", metal_caps="Apple M4", extra="Forcing GfxDevice: Null\n"), "required Metal device"),
            ("cpu-wrong-metal", cpu, cpu_selected, cpu_report,
             dict(device="Metal", metal_caps="Apple M4"), "required Null device"),
            ("cpu-metal-caps", cpu, cpu_selected, cpu_report,
             dict(device="Null", metal_caps="Apple M4"), "required Null device"),
            ("host-wrong-metal", "unity-editmode-host", cpu_selected, cpu_report,
             dict(device="Metal", metal_caps="Apple M4"), "required Null device"),
            ("minimal-owned-log", metal, selected, passed_report, None, "Wrong engine, project or Editor mode"),
            ("missing-logfile-flag", metal, selected, passed_report,
             dict(device="Metal", metal_caps="Apple M4", log_path=False), r"."),
            ("foreign-logfile", metal, selected, passed_report,
             dict(device="Metal", metal_caps="Apple M4", log_path=self.logs / "pipeline-test-other/editor.log"),
             "different invocation"),
            ("foreign-project", metal, selected, passed_report,
             dict(device="Metal", metal_caps="Apple M4", project_path=self.project.parent / "Other"),
             "Wrong engine, project or Editor mode"),
            ("foreign-writer", metal, selected, passed_report,
             dict(device="Metal", metal_caps="Apple M4", results_path=self.logs / "foreign.xml"),
             "result destination"),
            ("shutdown-leak", metal, selected, passed_report,
             dict(device="Metal", metal_caps="Apple M4", extra="A Native Collection has not been disposed\n"),
             "outstanding resource"),
        ):
            with self.subTest(case=label):
                folder = self.logs / f"pipeline-test-{label}"
                folder.mkdir(mode=0o700)
                (folder / "tests.xml").write_text(report)
                text = "owned log\n" if kwargs is None else role_log(folder, **kwargs)
                (folder / "editor.log").write_text(text)
                ts = min((folder / "tests.xml").stat().st_mtime_ns, (folder / "editor.log").stat().st_mtime_ns)
                with self.assertRaisesRegex(ValueError, pattern):
                    editor_pipeline.verify_test_results(
                        folder, self.project, role, 123, engine, ts, inventory=inv, denominator=4)

        # Foreign/linked/mode-exposed directory, stale/linked/hardlinked/leaked editor_old.log, and missing denominator.
        outside = self.project.parent / "pipeline-test-outside"
        outside.mkdir(mode=0o700)
        with self.assertRaisesRegex(ValueError, "Replaced or foreign"):
            editor_pipeline.verify_test_results(
                outside, self.project, metal, 123, engine, 0, inventory=selected, denominator=4)
        rotated.chmod(0o755)
        with self.assertRaisesRegex(ValueError, "Replaced or foreign"):
            editor_pipeline.verify_test_results(
                rotated, self.project, metal, 123, engine, started, inventory=selected, denominator=4)
        rotated.chmod(0o700)
        with self.assertRaisesRegex(ValueError, "requires inventory and denominator"):
            editor_pipeline.verify_test_results(rotated, self.project, metal, 123, engine, started, inventory=selected)

        stale_old = self.logs / "pipeline-test-stale-old"
        stale_old.mkdir(mode=0o700)
        (stale_old / "tests.xml").write_text(passed_report)
        (stale_old / "editor_old.log").write_text(role_log(stale_old, device="Metal", metal_caps="Apple M4"))
        (stale_old / "editor.log").write_text("VBCSCompilerPreWarmer: requested VBCSCompiler shutdown\n")
        ts = (stale_old / "tests.xml").stat().st_mtime_ns
        os.utime(stale_old / "editor_old.log", (1, 1))
        with self.assertRaisesRegex(ValueError, "Stale or foreign"):
            editor_pipeline.verify_test_results(
                stale_old, self.project, metal, 123, engine, ts, inventory=selected, denominator=4)
        (stale_old / "editor_old.log").unlink()
        (stale_old / "editor_old.log").symlink_to(rotated / "editor_old.log")
        with self.assertRaisesRegex(ValueError, "Link in"):
            editor_pipeline.verify_test_results(
                stale_old, self.project, metal, 123, engine, ts, inventory=selected, denominator=4)
        (stale_old / "editor_old.log").unlink()
        os.link(rotated / "editor_old.log", stale_old / "editor_old.log")
        with self.assertRaises(ValueError):
            editor_pipeline.verify_test_results(
                stale_old, self.project, metal, 123, engine, ts, inventory=selected, denominator=4)
        (stale_old / "editor_old.log").unlink()
        (stale_old / "editor_old.log").write_text(
            role_log(stale_old, device="Metal", metal_caps="Apple M4",
                     extra="A Native Collection has not been disposed\n"))
        with self.assertRaisesRegex(ValueError, "outstanding resource"):
            editor_pipeline.verify_test_results(
                stale_old, self.project, metal, 123, engine, ts, inventory=selected, denominator=4)

    def test_performance_writer_must_finish_in_scratch_if_active(self):
        def write(*args, **kwargs):
            self.write_result(*args, **kwargs)
            if variation == "interrupted":
                Path(str(self.perf) + ".tmp").write_text("{}")
            else:
                if variation != "absent":
                    self.perf.write_text("{" if variation == "malformed" else '{"Results":[{"Name":"ExampleTests.Run"}]}')
                self.log.rename(self.log.with_name("editor_old.log"))
                copies = {"unreported": 0, "duplicate": 2}.get(variation, 1)
                self.log.write_text(f"Saving performance results to: {self.perf}\n" * copies)
            return self.child
        self.launch.side_effect = write
        variation = "valid"
        Editor(self.project).test(self.selected)
        self.assertEqual(json.loads(self.output.getvalue().splitlines()[-1])["performanceResults"], str(self.perf))
        for variation in ("absent", "unreported", "duplicate", "malformed", "interrupted"):
            with self.subTest(variation=variation), self.assertRaises(ValueError):
                Editor(self.project).test(self.selected)

    def test_refuses_redirected_or_stale_results_and_other_engine(self):
        def replace(*args, **kwargs):
            self.write_result(*args, **kwargs)
            if problem == "stale":
                os.utime(self.xml, (1, 1))
            elif problem == "linked":
                self.perf.symlink_to(self.xml)
            elif problem == "hardlinked":
                os.link(self.xml, self.perf)
            else:
                self.log.write_text(self.log.read_text().replace(problem, "wrong"))
            return self.child
        self.launch.side_effect = replace
        for problem in ("stale", "linked", "hardlinked", "(abc)", str(self.project), "YES"):
            with self.subTest(problem=problem), self.assertRaises(ValueError):
                Editor(self.project).test(self.selected)

    def test_exit_and_failure_message_survive(self):
        failed = self.report.replace('result="Passed"/>', 'result="Failed"><failure><message>cargo mismatch'
                                                         '</message></failure></test-case>')
        for code, report in ((2, failed), (6, self.report), (-9, None)):
            self.child.poll.return_value = self.child.wait.return_value = code
            self.report = report
            with self.assertRaises(SystemExit) as error:
                Editor(self.project).test(self.selected)
            self.assertEqual(error.exception.code, code if code > 0 else 137)
        self.assertIn("cargo mismatch", self.errors.getvalue())
        self.assertNotIn('"passed"', self.output.getvalue())

    def test_timeout_reaps_only_child_and_observes_its_helper(self):
        self.child.poll.return_value = None
        self.child.wait.side_effect = [subprocess.TimeoutExpired("Unity", 1200), 1]
        with patch.object(editor_pipeline, "package_manager", return_value=[456]) as helpers, \
                patch.object(editor_pipeline, "wait_for_exit") as wait, self.assertRaises(subprocess.TimeoutExpired):
            Editor(self.project).test(self.selected)
        helpers.assert_called_once_with(123)
        self.child.terminate.assert_called_once()
        self.child.kill.assert_not_called()
        wait.assert_called_once_with([456])


if __name__ == "__main__":
    unittest.main()
