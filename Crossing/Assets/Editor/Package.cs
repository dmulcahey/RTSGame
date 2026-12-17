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

        public static void Build()
        {
            Prepare();
            ValleyProfiles.Prepare();
            WaterDetail.Prepare();
            AssetDatabase.SaveAssets();
            var report = BuildPipeline.BuildPlayer(new[] { Scene },
                Path.GetFullPath("Builds/Stage/The Crossing.app"), BuildTarget.StandaloneOSX,
                BuildOptions.StrictMode);
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException(report.summary.result.ToString());
            Debug.Log($"Crossing built with {report.summary.totalErrors} errors, {report.summary.totalWarnings} warnings");
        }
    }
}
