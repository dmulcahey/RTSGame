#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing.Editor
{
    public static class Package
    {
        private const string Scene = "Assets/The Crossing.unity";

        // Unity 6000.7 Standalone architecture 1 is Apple silicon. The shared player
        // and diagnostic builds use identical optimized code and contraction rules.
        private const int AppleSilicon = 1;
        private const ScriptingImplementation Backend = ScriptingImplementation.IL2CPP;
        private const Il2CppCompilerConfiguration Compiler = Il2CppCompilerConfiguration.Release;
        private const Il2CppCodeGeneration Generation = Il2CppCodeGeneration.OptimizeSpeed;
        private const string StrictFloat = "--compiler-flags=-ffp-contract=off";
        private const GraphicsJobMode GraphicsMode = GraphicsJobMode.Native;

        private static void CheckBuildSettings()
        {
            var target = NamedBuildTarget.Standalone;
            if (EditorGraphicsSettings.batchRendererGroupShaderStrippingMode != BatchRendererGroupStrippingMode.KeepAll)
                throw new BuildFailedException("Keep all BatchRendererGroup shader variants for the Mac player.");
            if (PlayerSettings.GetScriptingBackend(target) != Backend ||
                PlayerSettings.GetArchitecture(target) != AppleSilicon ||
                PlayerSettings.GetIl2CppCompilerConfiguration(target) != Compiler ||
                PlayerSettings.GetIl2CppCodeGeneration(target) != Generation ||
                PlayerSettings.GetAdditionalIl2CppArgs() != StrictFloat ||
                !PlayerSettings.graphicsJobs || PlayerSettings.graphicsJobMode != GraphicsMode)
                throw new BuildFailedException("Unexpected Mac backend, architecture, compiler, floating-point or graphics job settings.");
        }

        public static void Prepare()
        {
            if (!File.Exists(Scene))
            {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                new GameObject("The Crossing").AddComponent<CommandPost>();
                if (!EditorSceneManager.SaveScene(scene, Scene)) throw new IOException(Scene);
            }
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(Scene, true) };
            GraphicsSettings.defaultRenderPipeline =
                AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/Settings/PC_RPAsset.asset");
            var target = NamedBuildTarget.Standalone;
            PlayerSettings.SetScriptingBackend(target, Backend);
            PlayerSettings.SetArchitecture(target, AppleSilicon);
            PlayerSettings.SetIl2CppCompilerConfiguration(target, Compiler);
            PlayerSettings.SetIl2CppCodeGeneration(target, Generation);
            PlayerSettings.SetAdditionalIl2CppArgs(StrictFloat);
            PlayerSettings.graphicsJobs = true;
            PlayerSettings.graphicsJobMode = GraphicsMode;
            PlayerSettings.productName = "The Crossing";
            PlayerSettings.enableFrameTimingStats = true;
            PlayerSettings.allowHDRDisplaySupport = true;
            PlayerSettings.useHDRDisplay = true;
            PlayerSettings.runInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 2560;
            PlayerSettings.defaultScreenHeight = 1440;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.macRetinaSupport = true;
            AssetDatabase.SaveAssets();
        }

        public static void Build() => BuildPlayer(false);
        public static void BuildDiagnostics() => BuildPlayer(true);

        // Darwin arm64 struct stat. These fields identify the same single-link
        // file used by the Python Stage owner. The remaining fields are unused.
        [StructLayout(LayoutKind.Explicit, Size = 144)]
        private struct StageFile
        {
            [FieldOffset(0)] public int Device;
            [FieldOffset(4)] public ushort Mode;
            [FieldOffset(6)] public ushort Links;
            [FieldOffset(8)] public ulong Inode;
            [FieldOffset(16)] public uint Owner;
        }

        [DllImport("libc", EntryPoint = "fstat")]
        private static extern int StageDescriptor(int descriptor, out StageFile file);

        [DllImport("libc", EntryPoint = "lstat")]
        private static extern int StagePath(string path, out StageFile file);

        [DllImport("libc", EntryPoint = "flock")]
        private static extern int StageFlock(int descriptor, int operation);

        [DllImport("libc", EntryPoint = "getuid")]
        private static extern uint StageOwner();

        private static void CheckStageCustody()
        {
            const int FileType = 0xf000;
            const int RegularFile = 0x8000;
            const int ExclusiveNonBlocking = 6;
            if (Application.platform != RuntimePlatform.OSXEditor ||
                !int.TryParse(Environment.GetEnvironmentVariable("CROSSING_STAGE_LOCK_FD"), out int descriptor) ||
                descriptor < 3 || StageDescriptor(descriptor, out var open) != 0 ||
                StagePath(Path.GetFullPath("Builds/Tools/stage.lock"), out var current) != 0 ||
                open.Device != current.Device || open.Inode != current.Inode ||
                current.Owner != StageOwner() || (current.Mode & FileType) != RegularFile || current.Links != 1 ||
                StageFlock(descriptor, ExclusiveNonBlocking) != 0)
                throw new BuildFailedException("Stage requires the owned lock from Tools/editor.sh build.");
        }

        private static void BuildPlayer(bool diagnostics)
        {
            // Direct Stage builds must enforce the same clean-import boundary as build.sh.
            if (!diagnostics)
            {
                CheckStageCustody();
                using var check = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = Path.GetFullPath("Tools/python.sh"), Arguments = "-B Tools/workspace.py check-stage-library",
                    UseShellExecute = false
                });
                check.WaitForExit();
                if (check.ExitCode != 0) throw new BuildFailedException("Stage requires a clean import workspace.");
            }
            // Direct Editor invocations must meet the same native contract as
            // Tools/editor.sh. In particular, the private save writer is required.
            using (var verify = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.GetFullPath("Tools/pointer.sh"), Arguments = "--check",
                UseShellExecute = false
            }))
            {
                verify.WaitForExit();
                if (verify.ExitCode != 0) throw new BuildFailedException("Rebuild the Mac plug-in with Tools/pointer.sh.");
            }
            Prepare();
            CheckBuildSettings();
            ValleyProfiles.Prepare();
            WaterDetail.Prepare();
            ArcadeSkyBake.Prepare();
            AssetDatabase.SaveAssets();
            string folder = diagnostics ? "Diagnostics" : "Stage";
            if (!diagnostics) CheckStageCustody();
            Directory.CreateDirectory("Builds/" + folder);
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { Scene },
                locationPathName = Path.GetFullPath($"Builds/{folder}/The Crossing.app"),
                target = BuildTarget.StandaloneOSX,
                options = BuildOptions.StrictMode,
                extraScriptingDefines = diagnostics ? new[] { "CROSSING_DIAGNOSTICS" } : Array.Empty<string>()
            });
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException(report.summary.result.ToString());
            CheckBuildSettings();
            // Check shipped Mach-O headers and the metadata, even for direct Editor calls.
            using (var player = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.GetFullPath("Tools/python.sh"),
                Arguments = "-B Tools/player_native.py --player " + folder,
                UseShellExecute = false
            }))
            {
                player.WaitForExit();
                if (player.ExitCode != 0) throw new BuildFailedException("Mac player backend verification failed.");
            }
            Debug.Log($"Crossing Mac backend={Backend} arch=arm64 compiler={Compiler} generation={Generation} " +
                      $"args={StrictFloat} BRG={EditorGraphicsSettings.batchRendererGroupShaderStrippingMode}");
            const string bundle = "CrossingWindow.bundle";
            string packaged = Path.Combine(report.summary.outputPath, "Contents/PlugIns", bundle);
            if (!File.ReadAllBytes(packaged).AsSpan().SequenceEqual(File.ReadAllBytes("Assets/Plugins/" + bundle)))
                throw new BuildFailedException("The packaged Mac plug-in did not match the verified source.");
            Debug.Log($"Crossing built with {report.summary.totalErrors} errors, {report.summary.totalWarnings} warnings");
        }
    }
}
