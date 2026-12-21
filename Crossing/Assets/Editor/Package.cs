#nullable enable
using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing.Editor
{
    public static class Package
    {
        private const string Scene = "Assets/The Crossing.unity";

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
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            PlayerSettings.SetArchitecture(NamedBuildTarget.Standalone, 1);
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

        private static void BuildPlayer(bool diagnostics)
        {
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
            ValleyProfiles.Prepare();
            WaterDetail.Prepare();
            AssetDatabase.SaveAssets();
            string folder = diagnostics ? "Diagnostics" : "Stage";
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
            const string bundle = "CrossingWindow.bundle";
            string packaged = Path.Combine(report.summary.outputPath, "Contents/PlugIns", bundle);
            if (!File.ReadAllBytes(packaged).AsSpan().SequenceEqual(File.ReadAllBytes("Assets/Plugins/" + bundle)))
                throw new BuildFailedException("The packaged Mac plug-in did not match the verified source.");
            Debug.Log($"Crossing built with {report.summary.totalErrors} errors, {report.summary.totalWarnings} warnings");
        }
    }
}
