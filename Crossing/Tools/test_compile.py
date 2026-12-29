"""Cache, stale-source and diagnostic behavior without launching the Editor."""
from pathlib import Path
import json
import os
import re
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

import compile as preflight
import player_native
import projections
import capacity_contract as limits


class EditorTestCompilation(unittest.TestCase):
    # The Editor preflight owns both assembly shapes. Simulate the compiler
    # boundary in milliseconds, without requiring an import in managed CI.
    # Revisit when the test package, assembly layout or friend names change.
    def setUp(self):
        root = Path(self.enterContext(tempfile.TemporaryDirectory())).resolve()
        self.project = root/'Crossing'
        self.output = root/'build'
        self.output.mkdir()
        self.scripting = root/'Resources/Scripting'
        paths = dict(scripting=self.scripting, assemblies=root/'Library/ScriptAssemblies',
                     netstandard=root/'standard.dll', csc=root/'csc.dll', dotnet=root/'dotnet')
        self.enterContext(patch.object(preflight.toolchain, 'resolve', return_value=dict(paths=paths, versions={'sdk':'test'})))
        package = 'com.unity.ext.nunit'
        self.package = self.scripting.parent/'PackageManager/BuiltInPackages'/package
        (self.project/'Packages').mkdir(parents=True)
        self.package.mkdir(parents=True)
        self.nunit = self.package/'net472/unity-custom/nunit.framework.dll'
        preflight.write_json(self.package/'package.json', dict(name=package, version='one'))
        preflight.write_json(self.project/'Packages/packages-lock.json',
                             dict(dependencies={package: dict(source='builtin', version='one')}))

    def test_missing_or_mismatched_nunit_blocks_before_admission(self):
        with patch.object(preflight.isolation, 'slot') as slot:
            for reason in ('Missing', 'matching built-in NUnit'):
                with self.assertRaisesRegex(ValueError, reason):
                    preflight.main(['--project', str(self.project), '--target', 'editor'])
                preflight.write_json(self.package/'package.json', dict(name='com.unity.ext.nunit', version='other'))
            slot.assert_not_called()

    def test_preserve_ordinary_compilation_and_typecheck_test_sources_separately(self):
        assets = self.project/'Assets'
        plants = assets/preflight.PLANTS
        editor = assets/'Editor/Suite.cs'
        for path in (self.nunit, self.output.parent/'standard.dll', self.output.parent/'csc.dll',
                     self.output.parent/'dotnet', self.project/'ProjectSettings/ProjectVersion.txt',
                     self.project/'Packages/manifest.json', assets/'Core/Crossing.Core.asmdef',
                     assets/'Link/Crossing.Link.asmdef', assets/'Core/Game.cs', assets/'Link/Link.cs',
                     assets/'Client/Game.cs', plants.with_suffix('.cs'), editor):
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(b'fixture')
        shutil.copyfile(preflight.PROJECT/'Assets'/preflight.PLANTS, plants)
        commands = {}
        def emit(command, cwd, log, env):
            path = Path(next(arg[5:] for arg in command if str(arg).startswith('-out:')))
            path.write_bytes(str(path).encode())
            commands[path.relative_to(self.output).as_posix()] = command
            return 1
        def compile_layers():
            commands.clear()
            with patch.object(preflight, 'run', emit), patch('builtins.print'):
                return preflight.unity(self.project, 'editor', self.output, [], None, [], {}, 'Release')['assemblies']
        assembly = 'Assembly-CSharp-Editor.dll'
        dedicated = 'tests/' + assembly
        layers = compile_layers()
        self.assertEqual(set(layers), {'Core', 'Link', 'Client', 'PlantCommands', 'Editor', 'EditorTests'})
        self.assertEqual(len(commands), len(layers))
        for name, command in commands.items():
            defines = next(arg for arg in command if str(arg).startswith('-define:'))
            self.assertEqual('UNITY_INCLUDE_TESTS' in defines, name == dedicated)
            self.assertEqual('-r:' + str(self.nunit) in command, name == dedicated)
            self.assertEqual(editor in command, name in (assembly, dedicated))
        self.assertIn('-r:' + str(self.output/'Assembly-CSharp.dll'), commands[dedicated])
        compile_layers()
        self.assertEqual(commands, {})
        self.nunit.write_bytes(b'changed NUnit')
        compile_layers()
        self.assertEqual(list(commands), [dedicated])
        editor.write_text('changed editor source')
        compile_layers()
        self.assertEqual(list(commands), [assembly, dedicated])


class InitializationOrder(unittest.TestCase):
    def test_guard_reserve_is_not_eager_on_duel(self):
        # An eager reserve once read the zero speed of a later partial file.
        # Catch both field forms before a player build. Revisit if the Guard
        # no longer depends on Duel settings. Leave the arithmetic to SCALE.
        eager = re.compile(r'\bstatic\s+(?:readonly\s+)?int\s+FlightLimit\s*'
                           r'(?:\{\s*get\s*;\s*\})?\s*=(?!>)')
        self.assertRegex('static int FlightLimit { get; } = Reserve();', eager)
        self.assertRegex('static readonly int FlightLimit = Reserve();', eager)
        self.assertNotRegex('static int FlightLimit => Reserve();', eager)
        root = preflight.PROJECT/'Assets/Core'
        self.assertTrue((root/'RidgeFlightLedger.cs').is_file())
        offenders = []
        for path in root.glob('*.cs'):
            text = path.read_text()
            if 'FlightLimit' not in text:
                continue
            code = re.sub(r'//[^\n]*|/\*.*?\*/', '', text, flags=re.S)
            if re.search(r'\bpartial\s+class\s+Duel\b', code) and eager.search(code):
                offenders.append(path.name)
        self.assertEqual(offenders, [], "Defer the Guard reserve outside partial Duel initialization")


class WireDiagnostics(unittest.TestCase):
    def test_peer_labels_follow_the_hello(self):
        # A passing suite once named a retired peer. Check direct diagnostics
        # without a host build. Leave independent expected and rejected IDs
        # alone. Revisit with the four-byte hello or suite source layout.
        literal = re.compile(r'\b(?:Console\.(?:Error\.)?Write(?:Line)?|ArgumentException)'
                             r'\s*\(\s*[$@]*"[^"\n]*\bDL[0-9]{2}\b')
        self.assertRegex('Console.WriteLine($"PASS DL30 {count}");', literal)
        self.assertNotRegex('Console.WriteLine($"PASS {WireLabel} {count}");', literal)
        project = preflight.PROJECT
        sources = [*sorted((project/'Tests').glob('*.cs')), project/'Tools/Scale/Program.cs']
        self.assertIn(project/'Tests/NetworkChecks.cs', sources)
        stale = [str(path.relative_to(project)) for path in sources if literal.search(path.read_text())]
        self.assertEqual(stale, [], "Use NetworkChecks.WireLabel or omit the peer label")


class Catalogue(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory(prefix="compile probe ")
        self.addCleanup(work.cleanup)
        root = Path(work.name).resolve()
        self.project = root/"Crossing"
        (self.project/"Tools").mkdir(parents=True)
        (self.project/"Rules").mkdir()
        for path in ("Tools/scale.py", "Tools/projections.py", "Tools/capacity_contract.py", "Rules/RidgeScale.json"):
            shutil.copyfile(preflight.PROJECT/path, self.project/path)
        for src in projections.patrol_inputs(preflight.PROJECT):
            dest = self.project/src.relative_to(preflight.PROJECT)
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(src, dest)
        for name in (*limits.SOURCES, limits.GRAPH):
            (root/name).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(preflight.PROJECT.parent/name, root/name)
        import scale
        source = self.project/"Rules/RidgeScale.json"
        for path, data in scale.projections(scale.decode(source.read_bytes())).items():
            (root/path).parent.mkdir(parents=True, exist_ok=True)
            (root/path).write_bytes(data)

    def test_native_writer_required_before_package(self):
        root = self.project
        for item in ("Tools/pointer.sh", "Tools/player_native.py", "Native/PrivateMatch.c", "Native/ServerProcess.c",
                     "Assets/Core/MatchLibrary.cs", "Assets/Core/MatchRecording.cs", "Assets/Client/CommandPost.cs",
                     "Assets/Client/WindowPointer.cs", "Assets/Link/ServerProcess.cs", "Assets/Client/GpuClock.cs",
                     "Assets/Client/RidgeDisplay.cs", "Assets/Client/RidgeWorkload.cs"):
            (root/item).parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(preflight.PROJECT/item, root/item)
        (root/player_native.RECEIPT).parent.mkdir(parents=True)
        plugin = root/player_native.BUNDLE
        plugin.parent.mkdir(parents=True, exist_ok=True)
        with self.assertRaisesRegex(ValueError, "Missing native"):
            player_native.check(root)
        plugin.write_bytes(b"old pointer")
        symbols = "\n".join("_"+name for src in (root/"Assets").rglob("*.cs")
                            for name in re.findall(r"extern \w+ (Crossing\w+)\(", src.read_text()))
        with patch.object(player_native.subprocess, "check_output", return_value=symbols) as exports:
            for name in player_native.Bindings(root).imports:
                exports.return_value = symbols.replace('_'+name, '')
                with self.subTest(name=name), self.assertRaisesRegex(ValueError, name):
                    player_native.check(root, record=True)
            exports.return_value = symbols
            player_native.check(root, record=True)
            player_native.check(root)
            for item in (root/"Native/PrivateMatch.c", root/"Native/ServerProcess.c", plugin):
                saved = item.read_bytes()
                item.write_bytes(saved+b"changed")
                with self.assertRaisesRegex(ValueError, "Stale native"):
                    player_native.check(root)
                item.write_bytes(saved)

    def managed_compiler(self):
        # Use the project SDK and private fixtures. No Editor installation or package import.
        tools = preflight.toolchain.resolve('scenario')
        paths = {k: Path(v) for k,v in tools['paths'].items()}
        runtime = paths['dotnet_root']/'shared/Microsoft.NETCore.App'/tools['versions']['runtime']
        env = dict(os.environ, DOTNET_PROCESSOR_COUNT='1', DOTNET_CLI_HOME=str(self.project))
        compiler = [paths['dotnet'], paths['csc'], '-nologo', '-noconfig', '-nostdlib+',
                    *('-r:'+str(p) for p in runtime.glob('*.dll'))]
        return paths, env, compiler

    def test_native_source_contract(self):
        # Discovery feeds pointer, release and smoke. A partial source copy,
        # a renamed critical declaration and an unparsed import must fail
        # before package work. Keep new ordinary externs automatic.
        root = self.project
        assets = root/'Assets'
        for name in ('Core/MatchLibrary.cs', 'Core/MatchRecording.cs', 'Client/CommandPost.cs',
                     'Link/ServerProcess.cs', 'Client/GpuClock.cs'):
            path = assets/name
            path.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(preflight.PROJECT/'Assets'/name, path)
        for key, name in (('Core/MatchLibrary.cs', 'CrossingPrivatePublish'),
                          ('Core/MatchRecording.cs', 'CrossingDigestClose'),
                          ('Client/CommandPost.cs', 'CrossingOnMainThread'),
                          ('Link/ServerProcess.cs', 'CrossingServerWait'),
                          ('Client/GpuClock.cs', 'CrossingGpuEvent')):
            path = assets/key
            original = path.read_text()
            path.write_text(original.replace(name, 'Renamed'+name))
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, name):
                player_native.Bindings(root)
            path.write_text(original)
        src = assets/'Client/Future.cs'
        extern = '[DllImport("CrossingWindow")] private static extern int CrossingFuture();'
        for module in ('Module', '"CrossingWindow", EntryPoint="CrossingHidden"'):
            src.write_text(extern.replace('"CrossingWindow"', module))
            with self.assertRaisesRegex(ValueError, 'Unrecognized native player binding'):
                player_native.Bindings(root)
        src.write_text(extern)
        inventory = player_native.Bindings(root)
        self.assertIn('CrossingFuture', inventory.ordinary)
        self.assertTrue({'CrossingGpuEvent', 'CrossingGpuRead', 'CrossingGpuReserve'} <= inventory.imports)
        self.assertTrue(set(inventory.ordinary).isdisjoint(player_native.PRIVATE_BINDINGS))

    @staticmethod
    def digest_trial(project):
        # Only the shared validator can admit a trial. Never infer the profile
        # from a compiler failure, the roster size or a hand-edited guard.
        bounds = projections.check(project, cache=False)[0]['limits']
        if bounds['headless']:
            raise ValueError('A headless trial cannot exercise the Mac player digest')
        return 'integratedTrial' in bounds

    def test_mac_recording_digest_profile(self):
        import scale
        path = self.project/'Rules/RidgeScale.json'
        doc = scale.decode(path.read_bytes())
        cap = doc['capacity']
        self.assertEqual(self.digest_trial(self.project), 'integratedTrial' in cap)
        cap.pop('combinedShares', None)
        if cap.pop('integratedTrial', None) is None:
            cap['integratedTrial'] = scale.TRIAL_TOTALS[0]
        path.write_bytes(scale.encode(doc))
        with self.assertRaisesRegex(ValueError, 'stale projection'):
            self.digest_trial(self.project)
        cap['integratedTrial'] = 0
        path.write_bytes(scale.encode(doc))
        with self.assertRaisesRegex(ValueError, 'Expected an integrated active total'):
            self.digest_trial(self.project)

    def test_mac_recording_digest(self):
        # Compile each admitted Core binding against one file-only bundle.
        # Keep IL2CPP and packaged replay as separate gates.
        trial = self.digest_trial(preflight.PROJECT)
        tools = preflight.toolchain.resolve('native')['paths']
        bundle = self.project/'CrossingWindow.bundle'
        preflight.run([tools['clang'], '-isysroot', tools['macos_sdk'], '-arch', 'arm64',
                       '-Wall', '-Wextra', '-Werror', '-bundle', preflight.PROJECT/'Native/PrivateMatch.c',
                       '-o', bundle], self.project, self.project/'native.log', os.environ.copy())
        self.check_recording_digest(bundle, trial)

    def check_recording_digest(self, bundle, trial):
        paths, env, compiler = self.managed_compiler()
        source = self.project/'Digest.cs'
        source.write_text("""
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
namespace Crossing
{
    public sealed partial class MatchRecording
    {
        static void Check(bool ok,string reason) { if(!ok) throw new Exception(reason); }
        public static void Main(string[] args)
        {
            var library=NativeLibrary.Load(args[0]);
            NativeLibrary.SetDllImportResolver(typeof(MatchRecording).Assembly,
                (name,assembly,path)=>name=="CrossingWindow" ? library : IntPtr.Zero);
            const int page=RecordedMatch.ArchiveBuffer.PageSize;
            var bytes=new byte[2*page+11];
            for(int i=0;i<bytes.Length;i++) bytes[i]=(byte)(i*17);
            using var hash=CreateDigest();
            Check(hash is MacDigest,"Inactive player digest");
#if CROSSING_DIAGNOSTICS
            Check(args[1]=="diagnostic-client","Wrong diagnostic target");
#else
            Check(args[1]=="client","Wrong release target");
#endif
            foreach(int count in new[]{0,1,page-1,page,page+1,bytes.Length})
            {
                var expected=SHA256.HashData(bytes.AsSpan(0,count));
                Check(Fingerprint(bytes[..count]).AsSpan().SequenceEqual(expected),"One-shot digest");
                using var stream=new StateDigest(hash);
                for(int pos=0;pos<count;pos+=page) stream.Write(bytes,pos,Math.Min(page,count-pos));
                hash.TransformFinalBlock(Array.Empty<byte>(),0,0);
                Check(hash.Hash.AsSpan().SequenceEqual(expected),"Streaming digest");
            }
            using(var interrupted=CreateDigest())
            using(var stream=new StateDigest(interrupted))
            {
                stream.Write(bytes,1,page);
                try { stream.Write(bytes,0,Duel.StateLimit); throw new Exception("Oversized state accepted"); }
                catch(InvalidDataException) { Check(stream.Length==page,"Failed write committed"); }
            }
            var context=MacDigest.CrossingDigestCreate();
            try
            {
                var result=new byte[hash.HashSize/8];
                Check(context!=IntPtr.Zero &&
                    MacDigest.CrossingDigestUpdate(context,bytes,page,1,page)==0 &&
                    MacDigest.CrossingDigestUpdate(context,bytes,bytes.Length,1,page)==1 &&
                    MacDigest.CrossingDigestFinal(context,result,result.Length-1)==0 &&
                    MacDigest.CrossingDigestFinal(context,result,result.Length)==1 &&
                    result.AsSpan().SequenceEqual(SHA256.HashData(bytes.AsSpan(1,page))),"Native bounds or offset");
            }
            finally { MacDigest.CrossingDigestClose(context); }
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore);
            using var journal=game.Record(2,1,watch:true);
            var ready=new Directive(Maneuver.Commit,1);
            Check(game.Apply(0,ready) && game.Apply(1,ready),"Opening refused");
            game.Step();
            var first=SHA256.HashData(game.SaveState());
            game.Step();
            var archive=journal.Capture().Encode();
            var match=RecordedMatch.Read(archive);
            match.Verify();
            Check(match.Marks.Length==3 && match.Marks[1].State==null &&
                match.Marks[1].Hash.AsSpan().SequenceEqual(first) &&
                match.Marks[2].Hash.AsSpan().SequenceEqual(SHA256.HashData(game.SaveState())),"Journal mismatch");
            Console.WriteLine(Convert.ToHexString(SHA256.HashData(archive)));
        }
    }
}
""")
        import scale
        archives = {}
        for target in ('client', 'diagnostic-client'):
            with self.subTest(target=target):
                flags = '-define:'+','.join(preflight.BASE + preflight.DEFINES[target])
                probe = self.project/(target+'.dll')
                log = self.project/(target+'-compile.log')
                if trial and target == 'client':
                    # Prove the release guard in isolation. No other failing
                    # compile may count as the expected profile rejection.
                    with self.assertRaisesRegex(ValueError, r"RidgeCapacityData\.cs\(\d+,\d+\): error CS1029: #error: "
                                                            r"'Integrated scale trials require a diagnostic player\.'"):
                        preflight.run([*compiler, '-target:library', '-out:'+str(probe), flags,
                                       preflight.PROJECT.parent/scale.STORAGE], self.project, log, env)
                    print('Mac recording client refused integrated trial (CS1029)')
                    continue
                product = {'Core': sorted((preflight.PROJECT/'Assets/Core').glob('*.cs')), 'Client': []}
                if target == 'diagnostic-client':
                    preflight.include_watch(preflight.PROJECT, product)
                preflight.run([*compiler, '-target:exe', '-out:'+str(probe), flags, *product['Core'], source],
                              self.project, log, env)
                output = self.project/(target+'.log')
                preflight.run([paths['dotnet'], 'exec', '--runtimeconfig', paths['csc'].with_suffix('.runtimeconfig.json'),
                               probe, bundle, target], self.project, output, env)
                digest = output.read_text().strip()
                self.assertRegex(digest, r'^[0-9A-F]{64}$')
                archives[target] = digest
                print(f'Mac recording {target} verified {digest}')
        self.assertEqual(set(archives), {'diagnostic-client'} if trial else {'client', 'diagnostic-client'})
        self.assertEqual(len(set(archives.values())), 1, 'Player bindings produced different recordings')

    def test_mac_preflight_rejects_unimplemented_player_calls(self):
        for target in ('client', 'diagnostic-client'):
            self.assertIn('ENABLE_IL2CPP', preflight.DEFINES[target])
        self.assertNotIn('ENABLE_IL2CPP', preflight.DEFINES['editor'])
        paths, env, compiler = self.managed_compiler()
        checker = self.project/'PlayerCalls.exe'
        player = self.project/'Crossing.Link.dll'
        source = self.project/'Fixture.cs'
        preflight.run([*compiler, '-target:exe', '-out:'+str(checker), preflight.PROJECT/'Tools/PlayerCalls.cs'],
                      self.project, self.project/'checker.log', env)
        def check(body, module='CrossingWindow', members=''):
            source.write_text(f"""
using P = System.Diagnostics.Process;
class Process {{ public static void Start() {{ }} }}
class ServerProcess {{
    [System.Runtime.InteropServices.DllImport("{module}")] static extern int CrossingServerSpawn();
    {members}
    public static void OtherStart() {{
#if UNITY_EDITOR
        P.Start("editor");
#endif
        // P.Start("comment");
        Process.Start();
        {body}
    }}
}}
""")
            preflight.run([*compiler, '-target:library', '-out:'+str(player), source],
                          self.project, self.project/'fixture.log', env)
            preflight.check_player_calls(paths, checker, [player], env, 'client')
        # Release owns the reserved names. Reuse this Roslyn fixture to catch
        # production collisions before IL2CPP, including on warm input.
        nearby = """
    struct SurveyReflections {}
    struct OldProbeHistory {}
    struct Holder<OldRidgeReview> {}
    static void Visit<WatchDigestT>() {}
    const string Label = "ProbeHistory";
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
    struct WatchProof {}
#endif
"""
        check('P.GetCurrentProcess();', members=nearby)
        with patch.object(preflight.release, 'PRIVATE', ['SurveyReflections']), \
             self.assertRaisesRegex(ValueError, 'reserved diagnostic identifier SurveyReflections'):
            preflight.check_player_calls(paths, checker, [player], env, 'client')
        for body, expected in (('P.Start("x");', 'Process.Start'), ('P.Start("x", "y");', 'Process.Start'),
                               ('new P().Start();', 'Process.Start'),
                               ('new System.Diagnostics.ProcessStartInfo();', 'ProcessStartInfo'),
                               ('System.GC.GetAllocatedBytesForCurrentThread();', 'GetAllocatedBytesForCurrentThread')):
            with self.subTest(body=body), self.assertRaisesRegex(ValueError, expected):
                check(body)
            if body.startswith('P.Start'):
                # Roslyn shares string-heap suffixes with ServerProcess and OtherStart.
                self.assertNotIn(b'\0Process\0', player.read_bytes())
                self.assertNotIn(b'\0Start\0', player.read_bytes())
                with self.assertRaisesRegex(ValueError, expected):
                    preflight.check_player_calls(paths, checker, [player], env, 'diagnostic-client')
        with self.assertRaisesRegex(ValueError, 'missing native'):
            check('', module='WrongPlugin')
        for name, member in (
                ('ProbeHistory', 'struct ProbeHistory {}'),
                ('WatchProof', 'static int WatchProof => 1;'),
                ('RidgeReview', 'struct Container<RidgeReview> {}'),
                ('WatchDigest', 'static void Inspect<WatchDigest>() {}'),
                ('CrossingGpuEvent', '[System.Runtime.InteropServices.DllImport("CrossingWindow", '
                                     'EntryPoint="CrossingGpuEvent")] static extern int Event();')):
            with self.subTest(name=name), self.assertRaisesRegex(ValueError, 'reserved diagnostic identifier '+name):
                check('', members=nearby+member)
            preflight.check_player_calls(paths, checker, [player], env, 'diagnostic-client')

    def test_deprecated_unity_build_condition_fails_before_import(self):
        path = self.project/'Example.cs'
        for directive in ('#if UNITY_EDITOR || DEVELOPMENT_BUILD', '\t# elif !(DEVELOPMENT_BUILD)'):
            path.write_text('\ufeff// sample\n' + directive + '\n#endif\n')
            with self.assertRaisesRegex(ValueError, r'Example.cs:2 UAC0009'):
                preflight.check_variants([path])
        path.write_text('// #if DEVELOPMENT_BUILD\n#if CROSSING_DIAGNOSTICS // DEVELOPMENT_BUILD\n'
                        '#elif OUR_DEVELOPMENT_BUILD\n#endif\n')
        preflight.check_variants([path])

    def test_evaluated_compiler_settings_belong_to_the_build(self):
        # An ambient MSBuild property used to change Release behavior with the
        # same source, defines and cache key. Use a real SDK evaluation.
        tools = preflight.toolchain.resolve("scenario")
        spec = self.project / "Tests/Checks.csproj"
        spec.parent.mkdir(exist_ok=True)
        spec.write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType>'
                        '<TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>')
        env = dict(os.environ, DOTNET_CLI_HOME=str(self.project), DOTNET_NOLOGO="1",
                   DOTNET_ROOT=tools["paths"]["dotnet_root"])
        def evaluate(**overrides):
            with patch.object(projections, "check", return_value=({"outputs": {}}, None)):
                return preflight.dotnet.inputs(self.project, spec, "Release", tools, env | overrides)
        clean = evaluate()
        self.assertEqual(clean, evaluate())
        self.assertNotEqual(clean["profile"], evaluate(DebugType="none")["profile"])
        # The SDK turns properties into runtime items without touching a
        # source file. Verify value-only changes and optional template edits
        # with this same evaluation when upgrading the SDK.
        off = evaluate(ServerGarbageCollection="false", RollForward="Minor")
        on = evaluate(ServerGarbageCollection="true", RollForward="LatestMajor",
                      UserProfileRuntimeStorePath="private-probe-path")
        self.assertEqual(off["files"], on["files"])
        for name in ("RuntimeHostConfigurationOption", "AdditionalProbingPath", "RollForward"):
            self.assertNotEqual(off["profile"][name], on["profile"][name], name)
        self.assertNotIn("private-probe-path", json.dumps(on))
        template = spec.parent / "runtimeconfig.template.json"
        self.assertNotIn(str(template), json.dumps(clean))
        template.write_text("{}")
        first = evaluate()
        template.write_text('{"configProperties":{"System.GC.Server":true}}')
        second = evaluate()
        key = "Tests/runtimeconfig.template.json"
        self.assertNotIn(key, clean["files"])
        self.assertNotEqual(first["files"][key], second["files"][key])
        self.assertEqual(second["files"][key], projections.digest(template))
        for key, value in (("Optimize", "false"), ("CheckForOverflowUnderflow", "true"),
                           ("Deterministic", "false")):
            with self.subTest(key=key), self.assertRaisesRegex(ValueError, key):
                evaluate(**{key: value})

    def test_native_aot_restore_returns_effective_inputs_without_compiling(self):
        # The SDK imports Native AOT runtime defaults through NuGet props.
        # Exercise a real clean restore in a private tree, without compiling
        # or publishing a host. Revisit if the SDK changes how it imports them.
        tools = preflight.toolchain.resolve("scenario")
        spec = self.project / "Server/CrossingServer.csproj"
        spec.parent.mkdir(exist_ok=True)
        shutil.copyfile(preflight.PROJECT / "Server/CrossingServer.csproj", spec)
        env = dict(os.environ, DOTNET_CLI_HOME=str(self.project), DOTNET_NOLOGO="1",
                   DOTNET_ROOT=tools["paths"]["dotnet_root"])
        def evaluate(folder, restore=False):
            with patch.object(projections, "check", return_value=({"outputs": {}}, None)):
                return preflight.dotnet.inputs(self.project, spec, "Release", tools, env, folder,
                                               restore=restore, properties=preflight.dotnet.host_properties(self.project))
        stage = self.project / "stage"
        cold = evaluate(stage)
        restored = evaluate(stage, restore=True)
        self.assertNotEqual(cold["profile"]["RuntimeHostConfigurationOption"],
                            restored["profile"]["RuntimeHostConfigurationOption"])
        self.assertEqual(restored, evaluate(stage))
        self.assertFalse(list(stage.rglob("*.dll")))
        # Publication changes temporary folders. Verification must read the
        # same imports without depending on the old stage or restoring again.
        fresh = evaluate(self.project / "later")
        self.assertNotEqual(restored["profile"].pop("TargetPath"), fresh["profile"].pop("TargetPath"))
        self.assertEqual(restored, fresh)

    def test_managed_admission_still_rejects_drift_after_restore(self):
        output = self.project / "build"
        dll = output / "artifacts/bin/server.dll"
        dll.parent.mkdir(parents=True)
        def state(option):
            return dict(profile=dict(TargetPath=str(dll), RuntimeHostConfigurationOption=option), files={})
        def compile_once(command, project, log, env):
            self.assertIn("--no-restore", command)
            dll.write_bytes(b"fixture")
            log.write_text("Compilation request received\nBuild succeeded.\n")
            return 0
        tools = dict(paths=dict(dotnet_root="sdk", dotnet="dotnet"), versions={"sdk": "fixture"})
        stamp = output / "managed.json"
        for last in ("restored", "changed"):
            with self.subTest(last=last), patch.object(preflight.toolchain, "resolve", return_value=tools), \
                    patch.object(preflight.dotnet, "inputs",
                                 side_effect=[state("cold"), state("restored"), state(last)]) as evaluate, \
                    patch.object(preflight, "run", side_effect=compile_once) as compile_job:
                if last == "changed":
                    with self.assertRaisesRegex(ValueError, "inputs changed"):
                        preflight.managed(self.project, "server", output, {}, "Release")
                    self.assertFalse(stamp.exists())
                else:
                    preflight.managed(self.project, "server", output, {}, "Release")
                    self.assertEqual(json.loads(stamp.read_bytes())["source"], state("restored"))
                self.assertEqual([call.kwargs["restore"] for call in evaluate.call_args_list], [False, True, False])
                compile_job.assert_called_once()

    def test_only_dedicated_plant_output_assembly_uses_unsafe(self):
        original = preflight.plant_commands(preflight.PROJECT/'Assets')
        assets = self.project/'Assets'
        target = assets/preflight.PLANTS
        target.parent.mkdir(parents=True, exist_ok=True)
        spec = json.loads(original.read_bytes())
        target.write_text('{"allowUnsafeCode": false,' + json.dumps(spec)[1:])
        with self.assertRaisesRegex(ValueError, 'Duplicate JSON key'):
            preflight.plant_commands(assets)
        for bad in (dict(allowUnsafeCode=False), dict(autoReferenced=False),
                    dict(name='Assembly-CSharp'), dict(references=['Crossing.Core'])):
            target.write_text(json.dumps(spec | bad))
            with self.subTest(change=bad), self.assertRaisesRegex(ValueError, 'BRG output assembly'):
                preflight.plant_commands(assets)
        target.write_bytes(original.read_bytes())
        self.assertEqual(preflight.plant_commands(assets), target)

    def test_watch_partial_sources_checked_once_in_their_real_assembly(self):
        staged = self.project/'Assets/Client/WatchSequence.cs'
        units = {'Client':[staged], 'Core':[]}
        preflight.include_watch(preflight.PROJECT, units)
        self.assertEqual([p.name for p in units['Core']], ['WatchSequenceCore.cs'])
        self.assertEqual([p for p in units['Client'] if p.name == staged.name], [staged])
        self.assertIn('AtlasDrawWitness.cs', {p.name for p in units['Client']})
        self.assertIn('WatchScale.cs', {p.name for p in units['Client']})
        self.assertEqual([p.parent.name for p in units['Client'] if p.name=='AtlasEffects.cs'], ['effects'])
        preflight.include_watch(preflight.PROJECT, units)
        self.assertEqual(len(units['Client']), len({p.name for p in units['Client']}))
        with self.assertRaisesRegex(ValueError, 'Missing or linked Watch source'):
            preflight.include_watch(self.project, {'Client':[], 'Core':[]})

    def test_patrol_projection_uses_registered_bores_and_fit(self):
        # The scale owner catches drift before a host or player compile,
        # including warm receipts. Revisit these mutations after a refit.
        initial, _ = projections.check(self.project)
        kits = self.project/'Assets/Valley/Resources/Valley/Kits'
        socket = kits/'CombatPatrolCU.prefab'
        company = self.project/'Assets/Client/RidgeCompany.cs'
        fit = self.project/'Assets/Client/RidgeWalkerFit.cs'
        rig = self.project/'Assets/Client/RidgeCombatMount.cs'
        parts = self.project/'Assets/Client/RidgeRigParts.cs'
        factory = self.project/'Assets/Walkers/WalkerFactory.cs'
        contact = self.project/'Assets/Core/RidgeFlightContacts.cs'
        binding = 'Patrol RidgeCombatMount binding'
        tests = ((socket, 'm_Name: Muzzle', 'm_Name: Lost', 'Stale Patrol master'),
                 (socket, 'y: 0.425, z: 0.648', 'y: 0.257, z: 1.172', 'Stale Patrol master'),
                 (kits/'CombatPatrolFS_LOD2.asset', 'Mesh:', 'Lost:', 'Stale Patrol master'),
                 (company, 'Hull.Patrol && side == Side.FarShore', 'Hull.Patrol && side == Side.Custodians',
                  'Patrol RidgeCompany binding'),
                 (fit, 'RidgeCompany.Armoured(kind,side),size', 'false,size', 'Patrol RidgeWalkerFit binding'),
                 (fit, 'bool cu = size.Faction ==', 'bool cu = size.Faction !=', 'Patrol RidgeWalkerFit binding'),
                 (rig, 'gauge/fit.Head.y,length);', 'gauge/fit.Head.y,length*.5f);', binding),
                 (rig, 'Origin + Vector3.Scale(Scale,point)', 'Origin + point', binding),
                 (rig, 'barrel.localScale = tube.Scale;', 'barrel.localScale = Vector3.one;', binding),
                 (rig, 'muzzle.SetParent(barrel,false);', 'muzzle.SetParent(head,false);', binding),
                 (rig, 'kick*tube.Scale.z;', 'kick*tube.Scale.x;', binding),
                 (rig, 'tube.AtRest(port.localPosition)', 'port.localPosition', binding),
                 (rig, 'new GuardTube(fit,port).AtRest(port)', 'port*2', binding),
                 (parts, 'Copy(slide,slices.slide)', 'Copy(owner,slices.slide)', 'Patrol RidgeRigParts binding'),
                 (contact, 'new Station(-491,183,', 'new Station(-491,184,', 'stale projection'),
                 (contact, 'new Plate(-225,-460,', 'new Plate(-225,-459,', 'stale projection'),
                 (factory, 'LightTrack = .395f', 'LightTrack = .412f', 'stale projection'),
                 (factory, '.110f,.714f', '.110f,.733f', 'stale projection'),
                 (factory, 'Mathf.Max(splay.y,splay.z)', 'splay.y', 'Patrol WalkerFactory binding'),
                 (fit, '.44f*size.DepthM', '.45f*size.DepthM', 'stale projection'))
        for path, old, new, error in tests:
            with self.subTest(source=path.name, edit=new):
                original = path.read_text()
                self.assertIn(old, original)
                try:
                    path.write_text(original.replace(old, new, 1))
                    with self.assertRaisesRegex(ValueError, error):
                        projections.check(self.project)
                    if new.endswith('length*.5f);'):
                        with self.assertRaisesRegex(ValueError, error):
                            projections.check(self.project, cache=self.project/'fresh')
                finally:
                    path.write_text(original)
        # Labels, indentation and old code inside comments carry no fit.
        original = rig.read_text()
        labelled = re.sub(r'RidgeRigParts\.Link\(head,"[^"]+"\)', 'RidgeRigParts.Link(head,"alternate")', original)
        self.assertNotEqual(original, labelled)
        try:
            rig.write_text(labelled.replace('gauge/fit.Head.y,length);',
                           'gauge / fit.Head.y, /* previous length*.5f */ length);'))
            checked, status = projections.check(self.project, cache=self.project/'fresh')
            self.assertEqual('verified', status)
            self.assertEqual(initial['outputs'], checked['outputs'])
        finally:
            rig.write_text(original)
        alias = kits.parent/'Alias.mat.meta'
        shutil.copyfile(kits.parent/'RidgeWorks.mat.meta', alias)
        with self.assertRaisesRegex(ValueError, 'ambiguous material'):
            projections.check(self.project)
        alias.unlink()
        self.assertEqual((initial, 'unchanged'), projections.check(self.project))

    def test_cache_is_content_based(self):
        initial, result = projections.check(self.project)
        self.assertEqual("verified", result)
        self.assertEqual((initial, "unchanged"), projections.check(self.project))
        path = self.project.parent/next(iter(initial["outputs"]))
        source, timestamp = path.read_bytes(), path.stat().st_mtime_ns
        path.write_bytes(source.replace(b" ", b"-", 1))
        os.utime(path, ns=(timestamp, timestamp))
        with self.assertRaisesRegex(ValueError, "stale projection"):
            projections.check(self.project)
        path.write_bytes(source)
        generator = self.project/"Tools/scale.py"
        generator.write_bytes(generator.read_bytes()+b"\n# fixture\n")
        updated, state = projections.check(self.project)
        self.assertEqual("verified", state)
        self.assertEqual(initial["outputs"], updated["outputs"])
        self.assertNotEqual(initial["key"], updated["key"])

    def test_new_capacity_channels_need_registered_readers(self):
        # Run over the real production tree, independent of the fixture assembled
        # from SOURCES. An omitted consumer must not disappear from both checks.
        # A shared order previously disappeared from both the registry and
        # its fixtures because the client read a single-seat mobile ceiling.
        access = re.compile(r'\bRidgeCapacity\.(?:(?:Command|Wire|Save|Render)\.\w+|Mobile|Walkers)\b')
        def missing():
            for folder in ("Assets", "Server"):
                for path in (preflight.PROJECT/folder).rglob("*.cs"):
                    relative = path.relative_to(preflight.PROJECT)
                    if any(part in {"Editor", "bin", "obj"} for part in relative.parts):
                        continue
                    name = (relative.relative_to("Assets") if folder == "Assets" else Path("Crossing")/relative).as_posix()
                    if name == "Core/RidgeCapacity.cs":
                        continue
                    text = re.sub(r'//[^\n]*|/\*.*?\*/', '', path.read_text(), flags=re.S)
                    uses = set(access.findall(re.sub(r'\s*\.\s*', '.', text)))
                    proven = set(access.findall(" ".join(limits.BINDINGS.get(name, ()))))
                    if uses - proven:
                        yield name, sorted(uses - proven)
        self.assertEqual(list(missing()), [])
        with patch.dict(limits.BINDINGS, {"Link/DuelTransport.cs": ()}):
            self.assertEqual(list(missing()), [("Link/DuelTransport.cs",
                                               ["RidgeCapacity.Mobile", "RidgeCapacity.Wire.Contacts",
                                                "RidgeCapacity.Wire.Orders"])])
        with patch.dict(limits.BINDINGS, {"Client/RidgeOrders.cs": ()}):
            self.assertEqual(list(missing()), [("Client/RidgeOrders.cs", ["RidgeCapacity.Walkers"])])

    def test_site_catalogue_fits_installed_profile(self):
        # The catalogue has to initialize before the game can lower a policy.
        # Reject a short compiled capacity even when downstream channels fit.
        import scale
        cap = scale.decode((self.project/'Rules/RidgeScale.json').read_bytes())['capacity']
        initial = projections.check(self.project)[0]['limits']['initialSites']
        limits.inspect(self.project.parent, dict(cap, sites=initial))
        with self.assertRaisesRegex(ValueError, 'site limit must bind'):
            limits.inspect(self.project.parent, dict(cap, sites=initial-1))

    def test_observation_reader_cannot_drop_the_upper_word(self):
        # Literal shift counts wrap at a word. Catch a short wire reader or
        # missing frozen lens even while the paired survey still fits.
        import scale
        cap = scale.decode((self.project/'Rules/RidgeScale.json').read_bytes())['capacity']
        limits.inspect(self.project.parent, cap)
        for name, original, bad in (
                ("Client/RidgeSelection.cs", "Occupied=new bool[RidgeLayout.PadCount];", "Occupied=new bool[RidgeLayout.PairedPadCount];"),
                ("Client/RidgeSelection.cs", "stackalloc bool[RidgeLayout.PadCount]", "stackalloc bool[RidgeLayout.PadCount-1]"),
                ("Core/DuelTypes.cs", "Capacity=2*WordBits;", "Capacity=WordBits;"),
                ("Core/RidgeRules.cs", "unassigned.Contains(i)", "unassigned.Contains(i%64)"),
                ("Link/DuelLink.cs", "count>SeamMask.WordBits ? r.ReadUInt64() : 0UL", "0UL"),
                ("Link/DuelLink.cs", "w.Write(mask.High);", "w.Write((byte)mask.High);")):
            with self.subTest(reader=name, mutation=bad):
                path = self.project/'Assets'/name
                source = path.read_text()
                self.assertEqual(source.count(original), 1)
                try:
                    path.write_text(source.replace(original, bad))
                    with self.assertRaisesRegex(ValueError, 'Capacity contract: ' + re.escape(name)):
                        limits.inspect(self.project.parent, cap)
                finally:
                    path.write_text(source)

    def test_shared_gesture_rejects_short_readers(self):
        # A legal selection can exceed every individual seat. Mutate just one
        # reader in the same file so a second correct reference cannot mask it.
        before, _ = projections.check(self.project)
        for name, original, bad in (
                ("Client/RidgeOrders.cs", "pending.Count>RidgeCapacity.Walkers", "pending.Count>RidgeCapacity.Mobile"),
                ("Core/RidgeFormation.cs", "eligible>RidgeCapacity.Walkers", "eligible>RidgeCapacity.Walkers-1"),
                ("Link/DuelOrders.cs", "orders.Count > RidgeCapacity.Walkers", "orders.Count > RidgeCapacity.Mobile"),
                ("Core/RidgeArmyGesture.cs", "writer.Write(frame.Length)", "writer.Write((ushort)frame.Length)"),
                ("Core/RidgeArmyGesture.cs", "length=reader.ReadInt32()", "length=reader.ReadUInt16()"),
                ("Core/RidgeArmyGesture.cs", "Math.Min(RidgeCapacity.Walkers,", "Math.Min(RidgeCapacity.Mobile,"),
                ("Core/RidgeCapacity.cs", "Layer=checked(Live+Remembered)", "Layer=Remembered"),
                ("Link/DuelLink.cs", "sites.Length>RidgeCapacity.Wire.SiteLayerCapacity",
                 "sites.Length>=RidgeCapacity.Wire.SiteLayerCapacity"),
                ("Link/DuelLink.cs", "sites.Count+count>RidgeCapacity.Wire.SiteLayerCapacity",
                 "sites.Count+count>=RidgeCapacity.Wire.SiteLayerCapacity"),
                ("Core/MatchState.cs", "if (view!=null && view.Structures.Length>",
                 "if (!Participants.Paired && view!=null && view.Structures.Length>")):
            with self.subTest(reader=name, mutation=bad):
                path = self.project/'Assets'/name
                source = path.read_text()
                self.assertEqual(source.count(original), 1)
                try:
                    path.write_text(source.replace(original, bad))
                    with self.assertRaisesRegex(ValueError, 'Capacity contract: ' + re.escape(name)):
                        projections.check(self.project)
                finally:
                    path.write_text(source)
        self.assertEqual((before, "unchanged"), projections.check(self.project))

    def test_checkpoint_consumers_and_overflow(self):
        # An elevated roster previously passed generation and failed only
        # after staging thousands of actors. Exercise byte admission without
        # allocating a body. Keep the FIFOs separate from the plan budget.
        projections.check(self.project)
        state = self.project/'Assets/Core/MatchState.cs'
        original = state.read_text()
        for key, old, short in (
                ('one queue short', 'RidgeCapacity.Walkers - IncludedQueues',
                 'RidgeCapacity.Walkers - IncludedQueues - 1'),
                ('no room for included queues', 'BlockMiB = 64', 'BlockMiB = 1'),
                ('signed body overflow', 'BlockMiB = 64', 'BlockMiB = 1024')):
            with self.subTest(case=key):
                self.assertIn(old, original)
                state.write_text(original.replace(old, short))
                with self.assertRaisesRegex(ValueError, 'Capacity contract'):
                    projections.check(self.project)
        state.write_text(original)
        projections.check(self.project)

    def test_woodland_packet_shares_one_station_allowance(self):
        # Recheck the warmed peer protocol proof before launching a player. Lane
        # recordings exercise actual bytes and the last legal station.
        projections.check(self.project)
        for name, old, bad in (
                ('Assets/Core/RidgeFelling.cs', 'n<=CutCapacity-cutLayer.Cuts.Length;',
                 'n<=CutCapacity;'),
                ('Assets/Core/RidgeFelling.cs', 'source?.Count??0,CutCapacity);',
                 'source?.Count??0,CutCapacity-1);'),
                ('Assets/Link/DuelLink.cs', 'writer.Write(checked((ushort)records.Length));',
                 'writer.Write(checked((byte)records.Length));'),
                ('Assets/Link/DuelLink.cs', 'int count=reader.ReadUInt16();',
                 'int count=reader.ReadByte();'),
                ('Assets/Link/DuelLink.cs', 'count>RidgeMap.CutCapacity-used)',
                 'count>=RidgeMap.CutCapacity-used)'),
                ('Assets/Link/DuelLink.cs', 'ReadCutRows(r,v.Layout,true,known.Length);',
                 'ReadCutRows(r,v.Layout,true,0);'),
                ('Tests/TransitWireChecks.cs', 'RidgeMap.CutCapacity*4*sizeof(int)',
                 'RidgeMap.CutCapacity*3*sizeof(int)')):
            with self.subTest(reader=name, binding=old):
                path=self.project/name
                original=path.read_text()
                self.assertEqual(original.count(old),1)
                try:
                    path.write_text(original.replace(old,bad))
                    with self.assertRaisesRegex(ValueError, 'Capacity contract'):
                        projections.check(self.project)
                finally:
                    path.write_text(original)
        projections.check(self.project)

    def test_archive_last_byte_reaches_every_reader(self):
        # A prefix alone also matches a reader one byte short. Exercise the
        # exact predicate on a warmed proof, without creating a large file.
        projections.check(self.project)
        for name, old in (
                ("Assets/Core/MatchState.cs", "bytes <= StateLimit"),
                ("Assets/Core/MatchState.cs", "CheckStateSize(checkpoint.Length);"),
                ("Assets/Core/MatchStream.cs", "n - extra <= remaining"),
                ("Assets/Core/MatchStream.cs", "remaining -= Math.Max(0,n-extra);"),
                ("Assets/Core/MatchFile.cs", "Duel.CheckStateSize(nextLength);"),
                ("Assets/Core/MatchFile.cs", "Duel.CheckStateSize(length);"),
                ("Assets/Core/MatchFile.cs", "CheckBodySize(nextLength);"),
                ("Assets/Core/MatchFile.cs", "Exact(reader, size, limit);"),
                ("Assets/Core/MatchFile.cs", "size <= MaximumBytes"),
                ("Assets/Core/MatchFile.cs", "size <= ExpandedLimit"),
                ("Assets/Core/MatchFile.cs", "canonical<=expanded"),
                ("Assets/Core/MatchFile.cs", "size <= FileLimit"),
                ("Assets/Core/MatchFile.cs", "nextLength<=FileLimit"),
                ("Assets/Core/MatchFile.cs", "output.Length <= FileLimit - HashLength"),
                ("Assets/Core/MatchFile.cs", "bytes.Length<=Duel.BlockLimit"),
                ("Assets/Core/MatchFile.cs", "int limit = Duel.BlockLimit"),
                ("Assets/Core/MatchFile.cs", "size <= limit &&"),
                ("Assets/Core/MatchRecording.cs", "bytes > RecordedMatch.MaximumBytes"),
                ("Assets/Core/MatchRecording.cs", "work > RecordedMatch.ExpandedLimit"),
                ("Assets/Core/MatchRecording.cs", "entries > RecordedMatch.MaximumEntries"),
                ("Assets/Core/MatchRecording.cs", "Math.Max(0, RecordedMatch.MaximumBytes"),
                ("Assets/Core/MatchRecording.cs", "Duel.CheckStateSize(nextLength);"),
                ("Assets/Core/MatchRecording.cs", "Duel.CheckStateSize(expanded);"),
                ("Assets/Core/MatchRecording.cs", "block.Length<=expanded"),
                ("Assets/Core/MatchRecording.cs", "data.Length<=Duel.BlockLimit"),
                ("Assets/Core/MatchRecording.cs", "length<=Duel.BlockLimit"),
                ("Assets/Core/MatchIssue.cs", "size > RecordedMatch.FileLimit"),
                ("Assets/Core/MatchLibrary.cs", "buffer.Length <= HeaderLimit"),
                ("Assets/Core/MatchLibrary.cs", "size <= HeaderLimit"),
                ("Assets/Core/MatchLibrary.cs", "length <= RecordedMatch.FileLimit"),
                ("Assets/Core/RidgeWatchWorkload.cs", "size<=RecordedMatch.FileLimit"),
                ("Server/Program.cs", "size>RecordedMatch.FileLimit"),
                ("Tests/ScenarioCommand.cs", "? RecordedMatch.FileLimit : Limit"),
                ("Tests/ScenarioFixtures.cs", "Duel.CheckStateSize(buffer.Length);"),
                ("Tests/RecordingChecks.cs", "body.Length <= MaximumBytes"),
                ("Tests/RecordingChecks.cs", "output.Length <= FileLimit"),
                ("Tests/ScenarioFiles.cs", "file.Length > maximum"),
                ("Tests/ScenarioFiles.cs", "int maximum = RecordedMatch.FileLimit")):
            with self.subTest(reader=name, binding=old):
                path = self.project/name
                original = path.read_text()
                self.assertEqual(original.count(old), 1)
                if "<=" in old or " > " in old:
                    short = old.replace("<=", "<").replace(" > ", " >= ")
                elif old.startswith("remaining -="):
                    short = old[:-1] + " + 1;"
                elif old.endswith(");"):
                    short = old[:-2] + (" - 1);" if "Exact(" in old else " + 1);")
                elif old.endswith(".MaximumBytes"):
                    short = old + " - 1"
                else:
                    short = re.sub(r'(\w+\.(?:FileLimit|BlockLimit|SaveLimit))', r'\1 - 1', old)
                self.assertNotEqual(old, short)
                path.write_text(original.replace(old, short))
                with self.assertRaisesRegex(ValueError, 'Capacity contract'):
                    projections.check(self.project)
                path.write_text(original)
        projections.check(self.project)

    def test_movement_plan_and_worker_share_the_last_slot(self):
        # The movements use one plan row per mobile, with one contiguous
        # block per leg. Check each reader on a warm proof before launching
        # the roster. Revisit the offsets when the movement layout changes.
        opening = self.project / "Tests/ActiveRosterChecks.cs"
        worker = self.project / "Assets/Core/RidgeWatchWorkload.cs"
        projections.check(self.project)
        for path, original, mutation in (
                (opening, "active>(long)participants*limit", "active>=(long)participants*limit"),
                (opening, "active>(long)participants*limit", "active>(long)participants*(limit+1)"),
                (opening, "game.StageMovementRoster(active)", "game.StageMovementRoster(active-1)"),
                (opening, "new (int,Directive,Directive)[active]", "new (int,Directive,Directive)[active-1]"),
                (worker, "new int[SeatCount]", "new int[SeatCount-1]"),
                (worker, "seat<active%participants", "seat<=active%participants"),
                (worker, "cut<RidgeWatchWorkload.MovementLegs;", "cut<RidgeWatchWorkload.MovementLegs-1;"),
                (worker, "source.Input(active+row)", "source.Input(active+row-1)"),
                (worker, "source.Input(cut*active+row)", "source.Input(cut*active+row-1)"),
                (worker, "Check(row==active,", "Check(row==active-1,")):
            with self.subTest(reader=path.name, mutation=mutation):
                text = path.read_text()
                self.assertEqual(text.count(original), 1)
                path.write_text(text.replace(original, mutation))
                try:
                    with self.assertRaisesRegex(ValueError, "Capacity contract"):
                        projections.check(self.project)
                finally:
                    path.write_text(text)
        projections.check(self.project)

    def test_due_work_last_word(self):
        # An omitted casualty or a missing group can silently award victory
        # to the wrong seat. Reject each disconnected consumer independently.
        path = self.project / "Assets/Core/RidgeDueWork.cs"
        source = path.read_text()
        for original, mutation in (
                ("FarGroups+2*game.SeatCount", "FarGroups-1+2*game.SeatCount"),
                ("bits.Reserve(game,length)", "bits.Reserve(game,length-1)"),
                ("game.units.Hot.Health)", "game.units.Hot.Health.Slice(0,game.units.Count-1))"),
                ("SurvivorGroup*words+word", "SurvivorGroup*words+word-1"),
                ("SurvivorGroup*words+i", "SurvivorGroup*words+i-1")):
            with self.subTest(mutation=mutation):
                self.assertEqual(source.count(original), 1)
                try:
                    path.write_text(source.replace(original, mutation))
                    with self.assertRaisesRegex(ValueError, "RidgeDueWork"):
                        projections.check(self.project)
                finally:
                    path.write_text(source)
        projections.check(self.project)

    def test_short_publication_column(self):
        # Pose capture must include the last active row even when no one
        # consults the mutable actor. Keep the allocation itself intact.
        path = self.project / "Assets/Core/RidgeRules.cs"
        source = path.read_text()
        token = "faceY=hot.FaceY;"
        self.assertEqual(source.count(token), 1)
        try:
            path.write_text(source.replace(token, "faceY=hot.FaceY.Slice(0,hot.Count-1);"))
            with self.assertRaisesRegex(ValueError, "RidgeRules"):
                projections.check(self.project)
        finally:
            path.write_text(source)
        projections.check(self.project)

    def test_cached_proof_detects_disconnected_readers(self):
        before, _ = projections.check(self.project)
        base = self.project / "Assets"
        # In each case the original generator and its projections remain
        # unchanged. A reader with the previous timestamp must still fail.
        for name, symbol in (
                ("Core/ActorState.cs", "RidgeCapacity.Save.Queue"),
                ("Core/RidgeParticipants.cs", "RidgeCapacity.Participants"),
                ("Core/Duel.cs", "RidgeMap.PairedDrawCount"),
                ("Editor/Package.cs", "RidgeMap.PairedDrawCount"),
                ("Client/WatchDiagnostics.cs", "PAIRED_DRAWS"),
                ("../Tools/watch.py", "paired-draws.txt"),
                ("Core/RidgeWatchWorkload.cs", "participants==RidgeCapacity.Participants"),
                ("Core/RidgeWatchWorkload.cs", "checked(u.Key.Slot+1)"),
                ("Core/RidgeWatchWorkload.cs", "new Entry[extent]"),
                ("../Tests/ActiveRosterChecks.cs", "(ticks-1)/leg>DirectiveCodec.QueueLimit"),
                ("Core/RidgeFlightLedger.cs", "checked(RidgeCapacity.Walkers*RidgeFlightPath.LongestLife)"),
                ("Core/RidgeFlightLedger.cs", "if(count>=FlightLimit)"),
                ("Core/RidgeFlightLedger.cs", "Math.Min(FlightLimit,Math.Max(1,checked(count*2)))"),
                ("Core/RidgeFlightLedger.cs", "Math.Min(FlightLimit,Math.Max(count,checked(cut.steps.Length*2)))"),
                ("Core/RidgeFlightState.cs", "io.Count(flights?.count??0,FlightLimit)"),
                ("Core/RidgeFlightState.cs", "i-first<RidgeCapacity.Walkers"),
                ("Core/RidgeFlightState.cs", "seat<RidgeCapacity.Participants"),
                ("Core/RidgeFlightPath.cs", "Travel(RidgeConfig.MaximumGuardReach)"),
                ("Core/RidgeFlightPath.cs", "Duel.Rate+Duel.GuardProjectileSpeed.Min-1"),
                ("Core/DuelTypes.cs", "checked(2*actors+2*Duel.FlightLimit)"),
                ("Core/RidgeFlightContacts.cs", "!FitsCandidateGrid(units.Count)"),
                ("Core/RidgeFlightContacts.cs", "bodies.Reserve(game,game.units.Count)"),
                ("Core/RidgeFlightContacts.cs", "bodies.Span.Slice(0,game.units.Count)"),
                ("Core/RidgeCandidates.cs", "cut!.Slots.Slice(0,marchCount)"),
                ("Core/RidgeCandidates.cs", "var travelLinks=travel ? links.Span : default"),
                ("Core/RidgeCandidates.cs", "MarkPrefix(boxes.Slice(0,i),ref travelLinks,ref fine)"),
                ("Core/RidgeCandidates.cs", "MarkPrefix(routes.Span.Slice(0,marchCount),ref entries,ref fine)"),
                ("Core/RidgeCandidates.cs", "MarkTravel(i,in box,ref travelLinks,ref fine)"),
                ("Core/RidgeCandidates.cs", "Column(sx+r),Row(sy+r),ref travelLinks"),
                ("Core/RidgeCandidates.cs", "Column(rider.X+r),Row(rider.Y+r),ref travelLinks"),
                ("Core/RidgeCandidates.cs", "var writer=new Writer(this)"),
                ("Core/RidgeCandidates.cs", "cells.Short.Span.Slice(0,cells.length)"),
                ("Core/RidgeCandidates.cs", "cells.Full.Span.Slice(0,cells.length)"),
                ("Core/RidgeCandidates.cs", "full=cells.Full.Reserve(cells.owner,cells.length)"),
                ("Core/RidgeCandidates.cs", "full[i]=narrow[i]"),
                ("Core/RidgeCandidates.cs", "var fine=new CellHeads.Writer(heads)"),
                ("Core/RidgeCandidates.cs", "var large=new CellHeads.Writer(coarse)"),
                ("Core/RidgeCandidates.cs", "var writer=new CellHeads.Writer(cells)"),
                ("Core/RidgeCandidates.cs", "MarkCell(ref cells,y*stride+x,word,bit,ref entries)"),
                ("Core/RidgeCandidates.cs", "var combatLinks=travel ? default : links.Span"),
                ("Core/RidgeCandidates.cs", "int word=i>>5;"),
                ("Core/RidgeCandidates.cs", "points[word]|=bit"),
                ("Core/RidgeCandidates.cs", "Column(x+bound),Row(y+bound),ref combatLinks,ref fine"),
                ("Core/RidgeCandidates.cs", "Math.Max(MaxCells,used+used/2),used"),
                ("Core/RidgeCandidates.cs", "3*game.SeatCount"),
                ("Core/Ridge.cs", "membership.Reserve(game,checked(3*words))"),
                ("Core/RidgeRoster.cs", "2*words+word"),
                ("Core/RidgeAuthority.cs", "int count=hot.Count;"),
                ("Core/RidgeAuthority.cs", "height=RidgeExploration.Rows(survey)"),
                ("Core/RidgeAuthority.cs", "plane[row*width+col]"),
                ("Core/RidgeAuthority.cs", "survey.SupportGrade(left+col*cell+cell/2,y)"),
                ("Core/RidgeAuthority.cs", "ref grade,heights,spot"),
                ("Core/RidgeTactics.cs", "grade,samples[spot]"),
                ("Core/RidgeAuthority.cs", "var actor=hot.At(row);"),
                ("Core/RidgeAuthority.cs", "int bound=checked(count+removed);"),
                ("Core/RidgeAuthority.cs", "return rows.Slice(0,bound);"),
                ("Core/RidgeAuthority.cs", "journal.Rows(game,count,removed)"),
                ("Core/RidgeAuthority.cs", "grid.sensorX.Span.Slice(0,grid.positionCount)"),
                ("Core/RidgeAuthority.cs", "grid.sensorY.Span.Slice(0,grid.positionCount)"),
                ("Core/RidgeAuthority.cs", "pass.NextObserver.Reserve(game,count)"),
                ("Core/RidgeAuthority.cs", "pass.NextObserver.Span.Slice(0,grid.positionCount)"),
                ("Core/RidgeAuthority.cs", "link=next[link-1]"),
                ("Core/RidgeActorColumns.cs", "OwnerWrites=Create<uint>(old?.OwnerWrites ?? default,CandidateWords(size)"),
                ("Core/RidgeActorColumns.cs", "Escort=Create<uint>(old?.Escort ?? default,CandidateWords(size)"),
                ("Core/RidgeActorColumns.cs", "data.Escort.Span.Slice(0,CandidateWords(count))"),
                ("Core/RidgeActorColumns.cs", "Intent=Create<uint>(old?.Intent ?? default,CandidateWords(size)"),
                ("Core/RidgeActorColumns.cs", "data.Intent.Span.Slice(0,CandidateWords(count))"),
                ("Core/RidgeActorColumns.cs", "Order=Create<int>(old?.Order ?? default,size,count)"),
                ("Core/RidgeActorColumns.cs", "Coordinate(actor,row,ref xs[row],x,ref marks);"),
                ("Core/RidgeActorColumns.cs", "Coordinate(actor,row,ref data.Y.Span[row],y,ref marks);"),
                ("Core/RidgeActorColumns.cs", "PoseField(row,ref data.AvoidId.Span[row],0,false,ref marks);"),
                ("Core/RidgeActorColumns.cs", "PoseField(row,ref data.Turn.Span[row],0,false,ref marks);"),
                ("Core/RidgeActorColumns.cs", "PoseField(row,ref data.Stalled.Span[row],0,false,ref marks);"),
                ("Core/RidgeActorColumns.cs", "PoseField(row,ref data.FaceX.Span[row],x,true,ref marks);"),
                ("Core/RidgeActorColumns.cs", "PoseField(row,ref data.FaceY.Span[row],y,true,ref marks);"),
                ("Core/RidgeActorColumns.cs", "prefix=identityPrefix"),
                ("Core/RidgeActorColumns.cs", "prefix==count ? default : data.Order.Span.Slice(0,count)"),
                ("Core/Ridge.cs", "Rows=hot.RosterRows"),
                ("Core/Ridge.cs", "Slots=batch.Slots.Slice(0,count)"),
                ("Core/Ridge.cs", "jobs=batch.legs.Rows"),
                ("Core/Ridge.cs", "starts=batch.Start.Slice(0,count)"),
                ("Core/Ridge.cs", "results=batch.steps.Span.Slice(0,jobs.Length)"),
                ("Core/Ridge.cs", "pages=grid.pages.Span.Slice(0,CandidateWords(grid.marchCount))"),
                ("Core/Ridge.cs", "neighbors=grid.neighbors.Span.Slice(0,checked(grid.allocatedPages*PageRanks*NeighborSlots))"),
                ("Core/Ridge.cs", "neighbors.Slice(NeighborOffset(page,slot),NeighborSlots)"),
                ("Core/Ridge.cs", "boxes=grid.routes.Span.Slice(0,grid.marchCount)"),
                ("Core/RidgeCandidates.cs", "opticsProfiles.Reserve(game,count)"),
                ("Core/RidgeCandidates.cs", "CandidateWords(capacity)"),
                ("Core/RidgeCandidates.cs", "checked((allocatedPages+requestedPages)*PageRanks)"),
                ("Core/RidgeCandidates.cs", "checked(slots*NeighborSlots)"),
                ("Core/RidgeRules.cs", "rows=hot.RosterRows"),
                ("Core/RidgeRules.cs", "rank : rows[rank]"),
                ("Core/RidgeFrontier.cs", "Seams=new (int,int)[MaxShoreSeams]"),
                ("Core/RidgeAI.cs", "new bool[RidgeLayout.MaxSites]"),
                ("Core/RidgeGrid.cs", "new int[RidgeLayout.MaxSites]"),
                ("Core/RidgeGrid.cs", "wrecks.Count == RidgeEconomy.WreckLimit"),
                ("Core/MatchState.cs", "RidgeEconomy.WreckLimit"),
                ("Core/OpponentState.cs", "Transfer(stream,layout.ResourceSlots,layout.ActivePads)"),
                ("Core/MatchState.cs", "i<layout.ResourceSlots"),
                ("Client/RidgeIndustry.cs", "new Transform[DryLimit, Batches]"),
                ("Client/RidgeFleetView.cs", "new Transform?[RidgeMap.MaxWaterShoals]"),
                ("Client/RidgeFleetView.cs", "new bool[RidgeMap.MaxWaterShoals]"),
                ("Core/RidgeCapacity.cs", "Participants * Sites"),
                ("Link/ReportChanges.cs", "RidgeCapacity.Participants"),
                ("Core/MatchPlan.cs", "RidgeCapacity.Command.Orders"),
                ("Core/MatchPlan.cs", "remaining=RidgeCapacity.Save.Orders"),
                ("Core/MatchPlan.cs", "remaining-=n;"),
                ("Core/MatchPlan.cs", "Check(needsWide==wide)"),
                ("Core/MatchLibrary.cs", "PlanRow.MaximumBytes"),
                ("Core/RidgeConfig.cs", "profile.Mobile"),
                ("Core/RidgeCandidates.cs", "new FiringColumns(hot)"),
                ("Core/RidgeCandidates.cs", "FiringClass(game,actor,i,in firing)"),
                ("Core/RidgeCombat.cs", "Damage=hot.Damage"),
                ("Core/RidgeCombat.cs", "Cue=hot.FiringAt"),
                ("Core/RidgeCombat.cs", "Pending=hot.Pending"),
                ("Core/RidgeCombat.cs", "int row=actor.Row;"),
                ("Core/RidgeCombat.cs", "firing.Damage[row]"),
                ("Core/RidgeCombat.cs", "firing.Cue[row]"),
                ("Core/RidgeCombat.cs", "firing.Pending[row]"),
                ("Core/RidgeCombat.cs", "rows=hot.RosterRows"),
                ("Core/RidgeCombat.cs", "attacks=hot.AttackId"),
                ("Core/RidgeCombat.cs", "i : rows[i]"),
                ("Core/RidgeCombat.cs", "sensorKeys.Span.Slice(0,positionCount)"),
                ("Core/RidgeCombat.cs", "sensors=index.FiringSensors(game)"),
                ("Core/RidgeCombat.cs", "config.BoundSensor(sensors[i])"),
                ("Core/RidgeCombat.cs", "BattleEvent.SeatWindow"),
                ("Core/RidgeCombat.cs", "BattleEvent.HistoryLimit"),
                ("Core/MatchState.cs", "BattleEvent.HistoryLimit"),
                ("Core/MatchState.cs", "BattleEvent.NetworkLimit"),
                ("Core/DuelTypes.cs", "Reserve(Limit)"),
                ("Core/DuelTypes.cs", "Reserve(Backlog)"),
                ("Core/DuelTypes.cs", "roster.Count * (mobile + sites)"),
                ("Core/RidgeWatch.cs", "BattleEvent.ObserverWindow"),
                ("Core/RidgeWatch.cs", "BattleEvent.NetworkLimit"),
                ("Core/RidgeWatch.cs", "RidgeConfig.Standard"),
                ("Client/WatchDiagnostics.cs", "RidgeWatch.LiveControl"),
                ("Client/WatchDiagnostics.cs", "watch.RulesDigest"),
                ("Client/WatchDiagnostics.cs", "watch.PrivateReport"),
                ("Client/WatchDiagnostics.cs", "ticks, movement=="),
                ("Client/WatchDiagnostics.cs", "workload.MovementProof!=proof"),
                ("Client/WatchDiagnostics.cs", "workload.ReadCompletedCycle(path)"),
                ("Core/RidgeWatchWorkload.cs", "CheckSaved(bytes,CanonicalHash)"),
                ("Core/RidgeWatchWorkload.cs", "InputCount==(long)active*MovementLegs"),
                ("Core/RidgeWatchWorkload.cs", "Check(row<active"),
                ("Core/RidgeWatchWorkload.cs", "Activity.ActorTicks==(long)active*ticks"),
                ("Client/WatchDiagnostics.cs", "seat < replay.SeatCount"),
                ("Client/WatchReplayDiagnostics.cs", "player.CanObserve"),
                ("../Tools/Atlas/inspection/WatchSequence.cs", "player.CanObserve"),
                ("../Tools/watch_stops.py", 'limits["participants"]'),
                ("../Tools/watch.py", "stops.seat_rows"),
                ("../Tools/watch.py", "stops.case_roster(roster)"),
                ("../Tools/watch_experiment.py", "participant_limits()"),
                ("../Tools/positions.py", "stops.declared_roster"),
                ("../Diagnostics/compare.py", "stops.seat_rows"),
                ("../Diagnostics/verify.py", "stops.check_packets"),
                ("../Diagnostics/pairs.py", "stops.case_roster"),
                ("../Diagnostics/discovery.py", "stops.case_roster"),
                ("../Tests/ScenarioScript.cs", "RidgeCapacity.Participants"),
                ("../Tests/TransitWireChecks.cs", "RidgeCapacity.Wire.Contacts"),
                ("../Tests/TransitWireChecks.cs", "(row+bore)"),
                ("../Server/HostCadence.cs", "heartbeat = new long[RidgeCapacity.Participants]"),
                ("../Server/HostCadence.cs", "lastReport = new int[RidgeCapacity.Participants]"),
                ("../Server/HostCadence.cs", "seat * Stride / duel.SeatCount"),
                ("../Server/DuelHost.cs", "bySeat = new Peer?[game.SeatCount]"),
                ("../Server/DuelHost.cs", "BattleEvent.HistoryLimit"),
                ("../Server/DuelHost.cs", "BattleEvent.NetworkLimit"),
                ("../Diagnostics/Probe.cs", "RidgeWatch.LiveControl"),
                ("../Diagnostics/Probe.cs", "rulesDigest=game.Config.Digest"),
                ("Link/DuelOrders.cs", "RidgeCapacity.Wire.Orders"),
                ("Link/DuelTransport.cs", "RidgeCapacity.Wire.Contacts"),
                ("Link/DuelTransport.cs", "DirectiveCodec.QueueLimit"),
                ("Link/DuelTransport.cs", "RidgeScale.Default.PhysicalRevision"),
                ("Link/DuelTransport.cs", "w.Write(Physical)"),
                ("Link/DuelTransport.cs", "physical &= r.ReadByte() == expected"),
                ("Link/DuelLink.cs", "RidgeCapacity.Wire.Contacts"),
                ("Link/DuelLink.cs", "inbox.Count == BattleEvent.NetworkLimit"),
                ("Link/DuelLink.cs", "BattleEvent.HistoryLimit"),
                ("Link/DuelLink.cs", "new RidgeCapacity.Scratch<int>(2 * seats)"),
                ("Link/DuelLink.cs", "counters.Items.Slice(seats, seats)"),
                ("Link/DuelLink.cs", "++occupied[c.Seat]"),
                ("Link/DuelLink.cs", "++buildings[c.Seat]"),
                ("Link/DuelLink.cs", "occupied[c.Seat] += c.Queued"),
                ("Link/DuelLink.cs", "v.Wrecks.Length>RidgeEconomy.WreckLimit"),
                ("Link/DuelLink.cs", "scraps>RidgeEconomy.WreckLimit"),
                ("Link/DuelLink.cs", "stackalloc int[RidgeCapacity.Participants]"),
                ("Core/MatchTerrain.cs", "RidgeCapacity.Save.SiteLayerCapacity"),
                ("Core/MatchState.cs", "++stale"),
                ("Core/MatchState.cs", "ExtraQueues * sizeof(int)"),
                ("Core/MatchStream.cs", "PendingLimit-pending"),
                ("Core/Duel.cs", "stream.Pending(orders.items"),
                ("Core/MatchDirective.cs", "QueueLimit = byte.MaxValue"),
                ("Core/MatchDirective.cs", "Size = 1 + 6 * sizeof(int) + 1"),
                ("Core/MatchPlayback.cs", "2 * Duel.StateLimit"),
                ("Core/MatchPlayback.cs", "bytes+snapshot.Bytes>Duel.BlockLimit"),
                ("Core/MatchFile.cs", "MaximumBytes + 1024 * 1024"),
                ("Core/MatchFile.cs", "InputOrigin.Fixture ? Duel.StateLimit : Duel.BlockLimit"),
                ("Core/MatchRecording.cs", "value<=Duel.BlockLimit"),
                ("Core/RidgeSiting.cs", "WithMemory(siteBuffer.Count)"),
                ("Link/DuelLink.cs", "limits.Fits(sites.Count,count)"),
                ("Client/RidgeShroud.cs", "RidgeCapacity.Render.SiteLayerCapacity"),
                ("Core/RidgeArmyGesture.cs", "RidgeCapacity.Wire.Orders"),
                ("Core/RidgeStanding.cs", "RidgeCapacity.Mobile"),
                ("Core/RidgeSiting.cs", "v.Config.SiteLimit"),
                ("Client/RidgeEffects.cs", "RidgeCapacity.Render.SiteCapacity"),
                ("Client/RidgeRemains.cs", "new Remains?[RidgeEconomy.WreckLimit]"),
                ("Client/RidgePlans.cs", "RidgeCapacity.Command.Orders"),
                ("Client/RidgeCompany.cs", "new RidgeProjectionJobs(poses.Length)"),
                ("Client/RidgeProjection.cs", "levels ??= new int[capacity];"),
                ("Client/RidgeProjection.cs", "count == actors.Length"),
                ("Client/RidgeProjection.cs", "direct.Capture(primary,false,continuing,actors.Length,available>0,frozen)"),
                ("Client/RidgeProjection.cs", "mirror.Capture(reflection,true,continuing,actors.Length,SameInputs,frozen)"),
                ("Client/RidgeMotion.cs", "RidgeCapacity.Render.Contacts"),
                ("Client/RidgeCompany.cs", "RidgeCapacity.Render.DrawBatch"),
                ("Client/RidgeMetalWalkers.cs", "new NativeArray<RidgeWalkerCompute.Input>(Capacity,"),
                ("Client/RidgeMetalWalkers.cs", "new NativeArray<RidgeMetalPose>(Capacity,"),
                ("Client/RidgeMetalWalkers.cs", "new NativeBitArray(Capacity,"),
                ("Client/RidgeMetalTable.cs", "new NativeArray<T>(count,"),
                ("Client/RidgeMetalTable.cs", "new NativeBitArray(count,"),
                ("Client/RidgeMetalTable.cs", "new NativeList<UploadRange>((count+1)/2,"),
                ("Client/RidgeMetalWalkers.cs", "RidgeWalkerCompute.ScratchCount(count)"),
                ("Client/ViewRig.cs", "RidgeCapacity.Render.Apertures"),
                ("Valley/Resources/Valley/RidgeAperture.hlsl", "RIDGE_APERTURES"),
                ("Client/RidgeImpulses.cs", "TracePool.BatchLimit"),
                ("Client/RidgeTraceBatch.cs", "BattleEvent.Backlog"),
                ("Client/RidgeTraceGraph.cs", "TraceSlots")):
            with self.subTest(reader=name):
                path = base / name
                data, stamp = path.read_bytes(), path.stat().st_mtime_ns
                self.assertIn(symbol.encode(), data)
                path.write_bytes(data.replace(symbol.encode(), b"1"))
                os.utime(path, ns=(stamp, stamp))
                with self.assertRaisesRegex(ValueError, "Capacity contract"):
                    projections.check(self.project)
                path.write_bytes(data)
        # A truncated last actor silently removes an intervening blocker.
        path = base / "Core/RidgeFlightContacts.cs"
        data, stamp = path.read_bytes(), path.stat().st_mtime_ns
        symbol = b"bodies.Reserve(game,game.units.Count)"
        self.assertEqual(data.count(symbol), 1)
        path.write_bytes(data.replace(symbol, b"bodies.Reserve(game,game.units.Count-1)"))
        os.utime(path, ns=(stamp, stamp))
        with self.assertRaisesRegex(ValueError, "RidgeFlightContacts.*must bind.*bodies.Reserve"):
            projections.check(self.project)
        path.write_bytes(data)
        # The last survey sample must fit. The one-short allocation
        # still compiles, so catch it before opening a private survey.
        path = base / "Core/RidgeAuthority.cs"
        data, stamp = path.read_bytes(), path.stat().st_mtime_ns
        symbol = b"var plane=new int[checked(width*height)]"
        self.assertEqual(data.count(symbol), 1)
        path.write_bytes(data.replace(symbol, b"var plane=new int[checked(width*height-1)]"))
        os.utime(path, ns=(stamp, stamp))
        with self.assertRaisesRegex(ValueError, "RidgeAuthority.*must bind.*var plane"):
            projections.check(self.project)
        path.write_bytes(data)
        # FiringClass must use this actor's eligibility. Both mistakes
        # below compile, including a valid index into the wrong row.
        path = base / "Core/RidgeCombat.cs"
        data, stamp = path.read_bytes(), path.stat().st_mtime_ns
        symbol = b"originTraits[slot].Eligible"
        self.assertEqual(data.count(symbol), 1)
        for wrong in (b"true", b"originTraits[0].Eligible"):
            with self.subTest(eligibility=wrong):
                path.write_bytes(data.replace(symbol, wrong))
                os.utime(path, ns=(stamp, stamp))
                with self.assertRaisesRegex(ValueError, "RidgeCombat.*must bind.*ClassifyAim"):
                    projections.check(self.project)
        path.write_bytes(data)
        path = base / "Link/DuelTransport.cs"
        data = path.read_text()
        for name in ("Default.Version", "Mobile", "Sites", "Wire.Orders"):
            field = "RidgeCapacity." + name
            for side in ("w.Write(" + field + ")", "== " + field):
                with self.subTest(admission=side):
                    self.assertEqual(data.count(side), 1)
                    path.write_text(data.replace(side, side.replace(field, "1")))
                    with self.assertRaisesRegex(ValueError, "DuelTransport"):
                        projections.check(self.project)
                    path.write_text(data)
        path = self.project.parent / limits.GRAPH
        data = path.read_bytes()
        path.write_bytes(limits.trace_graph(data, before['limits']['backlog'] - 1))
        with self.assertRaisesRegex(ValueError, "particle capacity"):
            projections.check(self.project)
        path.write_bytes(data)
        self.assertEqual((before, "unchanged"), projections.check(self.project))

    def test_width_changes_fail_even_if_both_ends_agree(self):
        # Both directions may compile and round-trip small matches while 500
        # becomes 244. Mutate actual reader/writer pairs under a warm proof.
        control, _ = projections.check(self.project)
        for field, reader in (("c.Maintain", "c.Maintain=r.ReadInt32()"),
                              ("c.Queued", "c.Queued = r.ReadInt32()"),
                              ("v.Residents.Length", "int count=r.ReadInt32();\n            if(count<0"),
                              ("v.Contacts.Length", "int count = r.ReadInt32();\n            if ((uint)count > Math.Min(RidgeCapacity.Wire.Contacts"),
                              ("eventCount", "int count = r.ReadInt32();\n            if ((uint)count > BattleEvent.NetworkLimit ||")):
            path = self.project/"Assets/Link/DuelLink.cs"
            original = path.read_text()
            stamp = path.stat().st_mtime_ns
            writer = f"w.Write({field});"
            self.assertEqual(original.count(writer), 1)
            self.assertEqual(original.count(reader), 1)
            narrowed = original.replace(writer, f"w.Write((byte){field});")
            for case, data in (("write", narrowed), ("read", original), ("both", narrowed)):
                with self.subTest(field=field, case=case):
                    if case != "write":
                        data = data.replace(reader, reader.replace("ReadInt32()", "ReadByte()"))
                    path.write_text(data)
                    os.utime(path, ns=(stamp, stamp))
                    try:
                        with self.assertRaisesRegex(ValueError, "Capacity contract"):
                            projections.check(self.project)
                    finally:
                        path.write_text(original)
        self.assertEqual((control, "unchanged"), projections.check(self.project))

    def test_interruption_and_incomplete_receipt(self):
        proof, _ = projections.check(self.project)
        journal = self.project/"Rules/.ridge-scale.pending"
        journal.touch()
        with self.assertRaisesRegex(ValueError, "Interrupted scale"):
            projections.check(self.project)
        journal.unlink()
        receipt = self.project/"Builds/Tools/scale-verified.json"
        damaged = json.loads(receipt.read_bytes())
        damaged["outputs"].popitem()
        receipt.write_text(json.dumps(damaged))
        self.assertEqual((proof, "verified"), projections.check(self.project))
        (self.project/"Rules/RidgeScale.json").unlink()
        with self.assertRaisesRegex(ValueError, "regular input"):
            projections.check(self.project)

    def test_first_useful_error_and_log(self):
        log = self.project/"compile.log"
        bad = "Worker.cs(20,7): error CS0103: MissingActor"
        with self.assertRaises(ValueError) as failure:
            preflight.run([sys.executable, "-c", f"print('run'); print({bad!r}); raise SystemExit(1)"],
                          self.project, log, os.environ)
        self.assertIn(bad, str(failure.exception))
        self.assertIn(str(log), str(failure.exception))
        self.assertTrue(log.read_text().startswith("run\n"))

    def test_flags_and_scoped_outputs(self):
        with patch.object(preflight, "managed") as compiler, patch("sys.stderr"):
            for flags in (["--wait", "nan"], ["--target", "all", "--target", "checks"],
                          ["--target", "checks", "--define", "UNITY_EDITOR"],
                          ["--target", "checks", "--output", str(self.project/"Assets")]):
                with self.assertRaises(SystemExit):
                    preflight.main(["--project", str(self.project), *flags])
            compiler.assert_not_called()

    @patch.object(preflight, 'editor_test_reference')
    def test_each_compiler_uses_selected_queue_wait(self, _reference):
        for args, wait in (([], 600), (["--wait", "0"], 0), (["--wait", "86400"], 86400)):
            with self.subTest(wait=wait), patch.object(preflight.toolchain, "resolve"), \
                    patch.object(preflight.isolation, "slot", side_effect=InterruptedError) as slot:
                with self.assertRaises(InterruptedError):
                    preflight.main(["--project", str(self.project), "--target", "editor", *args])
                self.assertEqual(slot.call_args.args, ("managed", wait))
                self.assertEqual(Path(slot.call_args.kwargs["project"]).parent, self.project / "Builds")

    def test_missing_dependencies_fail_before_admission_and_clear_prior_success(self):
        output = self.project/'Builds/Preflight/Release/editor/result.json'
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_text('{"result":"pass"}')
        with patch.object(preflight.isolation, 'slot') as slot, \
             patch.object(preflight.toolchain, 'resolve', side_effect=ValueError('missing import')):
            with self.assertRaisesRegex(ValueError, 'missing import'):
                preflight.main(['--project', str(self.project), '--target', 'editor'])
            slot.assert_not_called()
        self.assertFalse(output.exists())

    @patch.object(preflight, 'editor_test_reference')
    def test_multiple_targets_require_distinct_outputs_and_all_results(self, _reference):
        release = self.project/'Builds/Preflight/Release'
        (release/'editor').mkdir(parents=True)
        (release/'client').symlink_to(release/'editor', target_is_directory=True)
        flags = ['--project', str(self.project), '--target', 'editor', '--target', 'client']
        with patch('sys.stderr'), self.assertRaises(SystemExit):
            preflight.main(flags)
        (release/'client').unlink()
        result = release/'editor/result.json'
        client = dict(target='client', profile='Release', versions={'sdk':'test'},
                      assemblies=dict.fromkeys(('Core', 'Link', 'Client', 'PlantCommands')))
        editor = dict(client, target='editor', assemblies=dict(client['assemblies'], Editor={}, EditorTests={}))
        for fault, rows in {
            'Missing compilation targets': [(0, editor)],
            'duplicate': [(1,client), (0,editor), (1,client)],
            'Wrong compilation result': [(1, editor), (0, client)],
            'Wrong compilation result for editor': [(0,dict(editor, profile='Debug')), (1,client)],
            'Incomplete': [(0,dict(editor, assemblies=client['assemblies'])), (1,client)],
            'Incomplete editor': [(0,dict(editor, assemblies=dict(client['assemblies'], Editor={}))), (1, client)],
            'Incomplete client': [(0,editor), (1,dict(client, assemblies=dict.fromkeys(('Core', 'Link', 'Client'))))],
            'Unexpected': [(False,editor), (1,client)],
        }.items():
            result.write_text('{"result":"pass"}')
            with self.subTest(fault=fault), patch.object(preflight.toolchain, 'resolve'), \
                 patch.object(preflight.submissions, 'width', return_value=2), \
                 patch.object(preflight.submissions, 'completed', return_value=rows), \
                 self.assertRaisesRegex(ValueError, fault):
                preflight.main(flags)
            self.assertFalse(result.exists())
            self.assertFalse((release/'client/result.json').exists())


if __name__ == "__main__":
    unittest.main()
