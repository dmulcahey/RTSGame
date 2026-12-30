"""Focused offline discovery and owned Pipeline result controls."""
from pathlib import Path
import io
import json
import os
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
            scratch_report = account / "owned-results.xml"
            with patch.object(editor_pipeline.pwd, "getpwuid", return_value=Mock(pw_dir=str(account))):
                protection = editor_pipeline.test_write_protection(toolchain.PROJECT)
            writer = """
                report() { /bin/sh -c 'printf "%s" fresh > "$1"' report-writer "$1"; }
                report "$1" || exit 3
                shift
                for file in "$@"; do
                    if report "$file"; then exit 4; fi
                done
            """
            result = subprocess.run([*protection, "/bin/sh", "-c", writer, "editor-writer",
                                     scratch_report, *saved_reports],
                                    capture_output=True, text=True, timeout=10)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(scratch_report.read_text(), "fresh")
            for saved_report in saved_reports:
                self.assertEqual(saved_report.read_text(), "existing")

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
        self.report = valid
        self.log_extra = "Saving results to: foreign\n"
        with self.assertRaisesRegex(ValueError, "destination"):
            Editor(self.project).test(self.selected)

    def test_all_cases_of_exact_parameterized_method(self):
        selected = "Crossing.Editor.RidgeInstrumentTests.InstrumentFollowsTheDisplayedSample"
        fixture, method = selected.rsplit(".", 1)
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
