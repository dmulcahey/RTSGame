#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    // RenderTextures bypass display output in URP. Exercise the installed
    // LUT, grading and final transfer passes directly with controlled metadata.
    // This verifies offscreen pixels only. It never requests a display mode.
    public static class RidgeHdrOutputTests
    {
        private static void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

        private static Color[] Read(RenderTexture target)
        {
            var request = AsyncGPUReadback.Request(target, 0, GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            Require(!request.hasError, "HDR test readback failed.");
            var row = request.GetData<Color>().ToArray();
            foreach (var value in row)
                for (int i=0; i<3; ++i)
                    Require(!float.IsNaN(value[i]) && !float.IsInfinity(value[i]), "Non-finite image.");
            return row;
        }

        private static void Draw(Material pass, Texture source, RenderTexture target)
        {
            pass.SetTexture("_BlitTexture", source);
            pass.SetVector("_BlitScaleBias", new Vector4(1,1,0,0));
            ShaderUtil.CompilePass(pass, 0, true);
            Require(!ShaderUtil.ShaderHasError(pass.shader), pass.shader.name + " failed to compile.");
            using var commands = new CommandBuffer();
            commands.SetRenderTarget(target);
            commands.DrawProcedural(Matrix4x4.identity, pass, 0, MeshTopology.Triangles, 3);
            Graphics.ExecuteCommandBuffer(commands);
        }

        // Isolate the RiverLight color adjustments and ACES from spatial
        // effects. Use URP's own identity curves and LUT strip layout.
        private static void SetGrade(Material build, Material post, ColorAdjustments grade, ColorCurves curves,
            RenderTexture lut)
        {
            float n = lut.height;
            build.EnableKeyword("_TONEMAP_ACES");
            build.SetVector("_Lut_Params", new Vector4(n, .5f/lut.width, .5f/n, n/(n-1)));
            build.SetVector("_ColorBalance", ColorUtils.ColorBalanceToLMSCoeffs(0,0));
            build.SetVector("_ColorFilter", grade.colorFilter.value.linear);
            build.SetVector("_HueSatCon", new Vector4(grade.hueShift.value/360,
                1+grade.saturation.value/100, 1+grade.contrast.value/100, 0));
            build.SetVector("_ChannelMixerRed", Vector3.right);
            build.SetVector("_ChannelMixerGreen", Vector3.up);
            build.SetVector("_ChannelMixerBlue", Vector3.forward);
            foreach (var name in new[] { "_Gamma", "_Gain", "_Shadows", "_Midtones", "_Highlights" })
                build.SetVector(name, Vector4.one);
            build.SetVector("_ShaHiLimits", new Vector4(0,.25f,.75f,1));
            build.SetVector("_SplitShadows", Vector4.one*.5f);
            build.SetVector("_SplitHighlights", Vector4.one*.5f);
            build.SetTexture("_CurveMaster", curves.master.value.GetTexture());
            build.SetTexture("_CurveRed", curves.red.value.GetTexture());
            build.SetTexture("_CurveGreen", curves.green.value.GetTexture());
            build.SetTexture("_CurveBlue", curves.blue.value.GetTexture());
            build.SetTexture("_CurveHueVsHue", curves.hueVsHue.value.GetTexture());
            build.SetTexture("_CurveHueVsSat", curves.hueVsSat.value.GetTexture());
            build.SetTexture("_CurveLumVsSat", curves.lumVsSat.value.GetTexture());
            build.SetTexture("_CurveSatVsSat", curves.satVsSat.value.GetTexture());
            post.EnableKeyword("_HDR_GRADING");
            post.SetTexture("_InternalLut", lut);
            post.SetVector("_Lut_Params", new Vector4(1f/lut.width, 1/n, n-1, Mathf.Pow(2,grade.postExposure.value)));
        }

        private static void Metadata(Tonemapping tone)
        {
            ViewRig.ConfigureOutput(tone, true, 150, 0, 4000);
            Require(tone.acesPreset.value == HDRACESPreset.ACES4000Nits, "Missed the high peak.");
            ViewRig.ConfigureOutput(tone, true, 150, 0, 2000);
            Require(tone.acesPreset.value == HDRACESPreset.ACES2000Nits, "Did not follow the display change.");
            ViewRig.ConfigureOutput(tone, false, 150, 0, 2000);
            Require(!tone.detectPaperWhite.value && !tone.detectBrightnessLimits.value &&
                tone.acesPreset.value == HDRACESPreset.ACES1000Nits, "Stale HDR metadata on SDR fallback.");
            ViewRig.ConfigureOutput(tone, true, 0, 0, float.NaN);
            Require(!tone.detectPaperWhite.value && !tone.detectBrightnessLimits.value &&
                tone.paperWhite.value > 0, "Invalid paper white or peak accepted.");
        }

        private static void Export(RenderTexture graded, RenderTexture srgb)
        {
            var linear = Read(graded);
            Require(linear[0].r < linear[1].r && linear[1].r < linear[2].r && linear[2].r < linear[3].r,
                $"SDR ramp did not survive ACES ({linear[0].r},{linear[1].r},{linear[2].r},{linear[3].r}).");
            GL.sRGBWrite = true;
            Graphics.Blit(graded, srgb);
            GL.sRGBWrite = false;
            var request = AsyncGPUReadback.Request(srgb, 0);
            request.WaitForCompletion();
            Require(!request.hasError, "SDR readback failed.");
            var bytes = request.GetData<Color32>();
            for (int i=0; i<linear.Length; i++)
                for (int c=0; c<3; c++)
                    Require(Math.Abs(bytes[i][c]-255*Mathf.LinearToGammaSpace(Mathf.Clamp01(linear[i][c]))) <= 2,
                        $"Expected one SDR sRGB transfer at {i}/{c}.");
            Debug.Log($"HDR CONTROL export={srgb.graphicsFormat} SDR ramp={bytes[0].r},{bytes[1].r},{bytes[2].r},{bytes[3].r},{bytes[4].r}");
        }

        private static Color Premultiply(Color color)
        {
            var linear = color.linear * color.a;
            linear.a = color.a;
            return linear.gamma;
        }

        // Indices 0..4 leave the radiance wedge visible. The remaining
        // samples exercise URP's premultiplied sRGB offscreen IMGUI overlay.
        private static Color[] Overlay(bool hdr) => new[] {
            Color.clear, Color.clear, Color.clear, Color.clear, Color.clear,
            Color.white, Color.red, Premultiply(FieldHud.PanelColor(hdr)), Premultiply(FieldHud.SlateColor(hdr)),
            FieldHud.Quiet, FieldHud.White, Premultiply(new Color(1,1,1,.5f))
        };

        private static bool Legible(Color[] output)
        {
            // Normalized contrast of the lower-luminance label against
            // both actual HUD backings over a bright highlight.
            float Luma(Color c) => .2126f*c.r + .7152f*c.g + .0722f*c.b;
            float white = Luma(output[5]);
            float dark = Mathf.Max(Luma(output[7]), Luma(output[8]));
            return (Luma(output[9])+.05f*white) >= 4.5f*(dark+.05f*white)
                && Luma(output[10]) <= white && Luma(output[10]) > Luma(output[9]);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void Verify()
        {
            Require(SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal && SystemInfo.supportsAsyncGPUReadback,
                "Requires offscreen Metal and GPU readback.");
            var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            Require(pipeline.supportsHDR && pipeline.hdrColorBufferPrecision == HDRColorBufferPrecision._64Bits &&
                pipeline.colorGradingMode == ColorGradingMode.HighDynamicRange && QualitySettings.activeColorSpace == ColorSpace.Linear &&
                PlayerSettings.allowHDRDisplaySupport && PlayerSettings.useHDRDisplay, "Desktop HDR settings changed.");
            var profile = Resources.Load<VolumeProfile>("RiverLight");
            Require(profile.TryGet<Tonemapping>(out var original) && original.active &&
                original.mode.overrideState && original.mode.value == TonemappingMode.ACES, "Missing RiverLight ACES.");
            Require(profile.TryGet<ColorAdjustments>(out var grade) && grade.active, "Missing RiverLight grade.");
            var objects = new List<Object>();
            T Own<T>(T resource) where T : Object { objects.Add(resource); return resource; }
            var previous = RenderTexture.active;
            int scaleId = Shader.PropertyToID("_RTHandleScale");
            var previousScale = Shader.GetGlobalVector(scaleId);
            bool asynchronous = ShaderUtil.allowAsyncCompilation, write = GL.sRGBWrite;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                GL.sRGBWrite = false;
                var tone = Own(Object.Instantiate(original));
                Metadata(tone);
                Material Pass(string name) => Own(new Material(AssetDatabase.LoadAssetAtPath<Shader>(
                    "Packages/com.unity.render-pipelines.universal/Shaders/PostProcessing/"+name+".shader")));
                var build = Pass("LutBuilderHdr");
                var post = Pass("UberPost");
                var final = Pass("FinalPost");
                var levels = new[] { 0f, .18f, 1f, 4f, 16f, 16f, 16f, 16f, 16f, 16f, 16f, 0f };
                int width = levels.Length, n = pipeline.colorGradingLutSize;
                RenderTexture Target(int w, int h, GraphicsFormat format)
                {
                    var result = Own(new RenderTexture(w,h,0,format));
                    Require(result.Create() && result.graphicsFormat == format, "Substituted " + format);
                    return result;
                }
                var scene = Target(width, 1, ViewRig.SceneFormat);
                var graded = Target(width, 1, ViewRig.SceneFormat);
                var output = Target(width, 1, ViewRig.SceneFormat);
                var lut = Target(n*n, n, ViewRig.SceneFormat);
                var export = Target(width, 1, GraphicsFormat.R8G8B8A8_SRGB);
                var source = Own(new Texture2D(width,1,TextureFormat.RGBAFloat,false,true));
                source.SetPixels(Array.ConvertAll(levels, x => new Color(x,x,x)));
                source.Apply(false);
                Graphics.Blit(source, scene);
                bool HasRange(RenderTexture target) { var row = Read(target); return row[3].r == 4 && row[4].b == 16; }
                Graphics.Blit(source, export);
                Require(!scene.sRGB && HasRange(scene) && !HasRange(export), "Expected clipped LDR and unclipped linear FP16.");
                var ui = Own(new Texture2D(width,1,TextureFormat.RGBA32,false,false));
                final.SetTexture("_OverlayUITexture",ui);
                final.SetVector("_OffscreenUIViewportParams", new Vector4(0,0,1,1));
                final.EnableKeyword("_HDR_OVERLAY");
                SetGrade(build,post,grade,Own(ScriptableObject.CreateInstance<ColorCurves>()),lut);
                Draw(build,source,lut);
                // UberPost clamps against the last camera's RTHandle scale.
                // A standalone editor has no camera. Show that an empty
                // viewport loses the ramp, then cover our full target.
                Shader.SetGlobalVector(scaleId, Vector4.zero);
                Draw(post,scene,graded);
                var clipped = Read(graded);
                Require(clipped[0].r == clipped[3].r, "An empty viewport retained the ramp.");
                Debug.Log($"HDR CONTROL priorScale={previousScale} empty={clipped[0].r},{clipped[3].r}");
                Shader.SetGlobalVector(scaleId, Vector4.one);
                Draw(post,scene,graded);
                Export(graded,export);

                Color[] Render(ColorGamut gamut, float paper, bool opaque)
                {
                    const float peak = 1000;
                    ViewRig.ConfigureOutput(tone,true,paper,0,peak);
                    Require(tone.detectPaperWhite.value && tone.detectBrightnessLimits.value &&
                        tone.acesPreset.value == HDRACESPreset.ACES1000Nits, "Failed display metadata recovery.");
                    var luminance = new Vector4(0,peak,paper,1/paper);
                    build.SetVector("_HDROutputLuminanceParams",luminance);
                    build.SetVector("_HDROutputGradingParams",new Vector4((int)tone.acesPreset.value,0,0,0));
                    HDROutputUtils.ConfigureHDROutput(build,gamut,HDROutputUtils.Operation.ColorConversion);
                    Draw(build,source,lut);
                    post.SetVector("_HDROutputLuminanceParams",luminance);
                    HDROutputUtils.ConfigureHDROutput(post,gamut,HDROutputUtils.Operation.None);
                    Draw(post,scene,graded);
                    ui.SetPixels(Overlay(opaque));
                    ui.Apply(false);
                    final.SetVector("_HDROutputLuminanceParams",luminance);
                    HDROutputUtils.ConfigureHDROutput(final,gamut,HDROutputUtils.Operation.ColorEncoding);
                    Draw(final,graded,output);
                    var row = Read(output);
                    Debug.Log($"HDR CONTROL scope=offscreen scene={scene.graphicsFormat} gamut={gamut} transfer={ColorGamutUtility.GetTransferFunction(gamut)} " +
                        $"paper={paper} opaque={opaque} ramp={row[0].r},{row[1].r},{row[2].r},{row[3].r},{row[4].r} white={row[5]} red={row[6]}");
                    return row;
                }

                // On Metal URP's linear output has a reference white of 100 nits.
                var linear = Render(ColorGamut.Rec709,100,true);
                Require(linear[0].r < linear[1].r && linear[1].r < linear[2].r && linear[2].r < linear[3].r &&
                    linear[3].r > 1 && linear[3].r < linear[4].r, "HDR highlight detail lost.");
                Require(Math.Abs(linear[5].r-1) < .01f && Math.Abs(linear[11].r-.5f) < .02f &&
                    linear[6].r > .99f && linear[6].g < .01f && Legible(linear), "HDR overlay white, alpha, primary or contrast failed.");
                Require(!Legible(Render(ColorGamut.Rec709,100,false)), "Translucent negative control no longer discriminates.");
                var brighter = Render(ColorGamut.Rec709,200,true);
                Require(Math.Abs(brighter[5].r-2) < .02f && brighter[1].r > linear[1].r && Legible(brighter),
                    "Paper-white change lost or applied twice.");
                var wide = Render(ColorGamut.Rec2020,100,true);
                Require(Math.Abs(wide[6].r-.6274f) < .01f && Math.Abs(wide[6].g-.0691f) < .01f &&
                    Math.Abs(wide[6].b-.0164f) < .01f, "Rec.709 red was not rotated to Rec.2020.");
                var pq = Render(ColorGamut.HDR10,100,true);
                // ST 2084 maps 100 nits to 0.50808. Allow for URP's GPU approximation.
                Require(Math.Abs(pq[5].r-.50808f) < .005f && pq[4].r > pq[3].r && pq[4].r < 1,
                    "PQ white or highlights failed.");
                Debug.Log("PASS offscreen HDR/SDR shader controls. Panel presentation unverified.");
            }
            finally
            {
                Shader.SetGlobalVector(scaleId, previousScale);
                RenderTexture.active = previous;
                GL.sRGBWrite = write;
                ShaderUtil.allowAsyncCompilation = asynchronous;
                for (int i=objects.Count-1; i>=0; --i) Object.DestroyImmediate(objects[i]);
            }
        }
    }
}
