#nullable enable
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing.Editor
{
    // Unity generates the specular mip chain and decodes the scanned normals.
    internal sealed class ValleyImport : AssetPostprocessor
    {
        private void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith("Assets/Valley/Resources/Valley/", StringComparison.Ordinal)) return;
            TextureImporter import = (TextureImporter)assetImporter;
            string asset = Path.GetFileNameWithoutExtension(assetPath);
            if (asset == "HighRidge")
            {
                var settings = new TextureImporterSettings();
                import.ReadTextureSettings(settings);
                settings.textureShape = TextureImporterShape.TextureCube;
                settings.generateCubemap = TextureImporterGenerateCubemap.Cylindrical;
                settings.cubemapConvolution = TextureImporterCubemapConvolution.Specular;
                import.SetTextureSettings(settings);
                import.textureCompression = TextureImporterCompression.Uncompressed;
                import.maxTextureSize = 2048;
                import.sRGBTexture = false;
                import.mipmapEnabled = true;
                import.filterMode = FilterMode.Trilinear;
                return;
            }
            if (asset.EndsWith("_nor_gl", StringComparison.Ordinal))
            {
                import.textureType = TextureImporterType.NormalMap;
                import.sRGBTexture = false;
            }
            if (asset.EndsWith("_Rough", StringComparison.Ordinal))
            {
                import.sRGBTexture = false;
                import.maxTextureSize = 1024;
            }
            import.filterMode = FilterMode.Trilinear;
            import.anisoLevel = 8;
            import.mipmapEnabled = true;
        }
    }

    // Serialized volume assets keep only the required URP effects in player builds.
    internal static class ValleyProfiles
    {
        private static VolumeProfile Create(string name)
        {
            const string folder = "Assets/Resources";
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", "Resources");
            string path = $"{folder}/{name}.asset";
            VolumeProfile asset = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if (asset) return asset;
            asset = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(asset, path);
            return asset;
        }

        private static T Set<T>(VolumeProfile profile) where T : VolumeComponent
        {
            if (!profile.TryGet(out T value))
            {
                value = profile.Add<T>();
                AssetDatabase.AddObjectToAsset(value, profile);
            }
            value.active = true;
            EditorUtility.SetDirty(value);
            EditorUtility.SetDirty(profile);
            return value;
        }

        public static void Prepare()
        {
            EnableReflectionControl();
            var valley = Create("RiverLight");
            Set<Tonemapping>(valley).mode.Override(TonemappingMode.ACES);
            var grade = Set<ColorAdjustments>(valley);
            grade.postExposure.Override(.08f);
            grade.contrast.Override(6);
            grade.saturation.Override(-5);
            var glow = Set<Bloom>(valley);
            glow.threshold.Override(1.16f);
            glow.intensity.Override(.24f);
            glow.scatter.Override(.55f);
            glow.clamp.Override(14);
            var vignette = Set<Vignette>(valley);
            vignette.intensity.Override(.155f);
            vignette.smoothness.Override(.45f);
            static void Occlusion(VolumeProfile profile, bool close)
            {
                var ao = Set<ScreenSpaceAmbientOcclusionVolumeOverride>(profile);
                ao.SetAllOverridesTo(true);
                ao.mode = ScreenSpaceAmbientOcclusionMode.SSAO;
                ao.quality = ScreenSpaceAmbientOcclusionQuality.Custom;
                ao.depthSource = ScreenSpaceAmbientOcclusionDepthSource.Depth;
                ao.downsample = !close;
                ao.afterOpaque = true;
                ao.intensity = close ? 1.78f : 1.55f;
                ao.radius = close ? .24f : .52f;
                ao.falloffDistance = 135;
            }
            var lens = Create("FieldLens");
            Occlusion(valley, false);
            Occlusion(lens, true);
            var focus = Set<DepthOfField>(lens);
            focus.mode.Override(DepthOfFieldMode.Gaussian);
            focus.gaussianStart.Override(5.45f);
            focus.gaussianEnd.Override(17f);
            focus.gaussianMaxRadius.Override(1.35f);
            focus.highQualitySampling.Override(true);
            var cube = AssetDatabase.LoadAssetAtPath<Cubemap>("Assets/Valley/Resources/Valley/HighRidge.hdr");
            if (!cube || cube.mipmapCount < 8) throw new InvalidDataException("HDR reflection cube or specular mip chain missing.");
            Debug.Log($"Valley reflection {cube.width}px {cube.format} {cube.mipmapCount} mips");
        }

        // Keep URP's built-in comparison path available to the packaged player.
        // Its opaque Lit surface has none of the custom current or transmission.
        private static void EnableReflectionControl()
        {
            const string path = "Assets/Resources/RiverLit.mat";
            Material control = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!control)
            {
                control = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                control.SetColor("_BaseColor", new Color(.025f, .112f, .123f, 1));
                control.SetFloat("_Metallic", .15f);
                control.SetFloat("_Smoothness", .965f);
                AssetDatabase.CreateAsset(control, path);
            }
            var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Settings/PC_Renderer.asset");
            if (renderer.rendererFeatures.Exists(f => f is ScreenSpaceReflectionRendererFeature)) return;
            var reflection = ScriptableObject.CreateInstance<ScreenSpaceReflectionRendererFeature>();
            reflection.name = "Built-in river comparison";
            reflection.SetActive(true);
            AssetDatabase.AddObjectToAsset(reflection, renderer);
            renderer.rendererFeatures.Add(reflection);
            var data = new SerializedObject(renderer);
            var ids = data.FindProperty("m_RendererFeatureMap");
            ids.arraySize = renderer.rendererFeatures.Count;
            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(reflection, out string _, out long id);
            ids.GetArrayElementAtIndex(ids.arraySize - 1).longValue = id;
            data.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(renderer);
        }
    }
}
