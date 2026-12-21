"""Focused offline discovery and owned Pipeline result controls."""
from pathlib import Path
import json
import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

from editor_pipeline import Editor, completed, identity, ready, wait_for_exit
import player_native
import toolchain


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
                result = subprocess.run([dest, "--help"], cwd=root, text=True, capture_output=True,
                                        timeout=5, env={"HOME": folder, "PATH": "/usr/bin:/bin"})
                self.assertEqual(result.returncode, 0, (source, result.stderr))
                self.assertIn("Usage:", result.stdout + result.stderr)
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
        settings = self.project / "ProjectSettings"
        settings.mkdir()
        (settings / "ProjectSettings.asset").write_text("  scriptingBackend:\n    Standalone: 0\n")
        source = (toolchain.PROJECT / "ProjectSettings/ProjectVersion.txt").read_text()
        config = settings / "ProjectVersion.txt"
        config.write_text(source.replace(source.split("(")[1][:12], "000000000000"))
        with self.assertRaisesRegex(ValueError, "UNITY_EDITOR"):
            toolchain.resolve("editor", self.project)
        config.write_text(source)
        with self.assertRaisesRegex(ValueError, "IL2CPP"):
            toolchain.resolve("editor", self.project)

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
        with patch.dict(os.environ):
            os.environ.pop("GIT_BIN", None)
            os.environ.pop("GIT_EXEC_PATH", None)
            os.environ["PATH"] = str(toolchain.tools_root() / "bin") + ":" + os.environ["PATH"]
            result = toolchain.resolve("source")
        self.assertEqual(result["paths"]["git"], "/usr/bin/git")
        self.assertTrue(os.access(result["paths"]["git_helper"], os.X_OK))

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

    @unittest.skipUnless(sys.platform == "darwin", "macOS process notifications")
    def test_exit_wait(self):
        with subprocess.Popen(["/bin/sleep", ".1"]) as process:
            wait_for_exit([process.pid])
            self.assertEqual(process.wait(timeout=1), 0)
        wait_for_exit([process.pid])

    def test_completed_is_not_acceptance(self):
        for status in ("queued", "running", "failed", "cancelled", "superseded", "compiling", "resolving"):
            with self.assertRaises(ValueError):
                completed(dict(status=status, id="operation"))
        good = dict(status="completed", id="operation", failed=False, errors=[])
        completed(good)
        for delta in (dict(failed=True), dict(compilationFailed=True), dict(errors=["CS1525"]), dict(id=None)):
            with self.assertRaises(ValueError):
                completed({**good, **delta})
        for total, passed in ((0, 0), (2, 1), (1, 0)):
            with self.assertRaises(ValueError):
                completed({**good, "summary": dict(total=total, passed=passed)}, test=True)
        completed({**good, "summary": dict(total=1, passed=1)}, test=True)


if __name__ == "__main__":
    unittest.main()
