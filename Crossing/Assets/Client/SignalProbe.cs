#nullable enable
using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Video;

namespace Crossing
{
    // Private diagnostic only. After "string root = ..." in LaunchFilm.Open:
    // if (SignalProbe.TryPlay(this, root, out sdr)) { Queue(); return; }
    // This uses the ordinary local-file slot, never the verified HDR selector.
    internal static class SignalProbe
    {
        internal static bool TryPlay(MonoBehaviour owner, string root, out string file)
        {
            file = "";
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-film-signal") < 0) return false;
            file = Path.Combine(root, "Staircase.mp4");
            Debug.Log("SIGNAL diagnostic HDR10 through the same player texture as the movie.");
            owner.StartCoroutine(Observe(owner));
            return true;
        }

        private static IEnumerator Observe(MonoBehaviour owner)
        {
            double timeout = Time.realtimeSinceStartupAsDouble + 18;
            bool sampled = false, complete = false, attached = false;
            void End(VideoPlayer _) => complete = true;
            while (Time.realtimeSinceStartupAsDouble < timeout)
            {
                yield return null;
                if (complete) break;
                var source = owner.GetComponent<VideoPlayer>();
                if (source == null)
                {
                    if (attached) break;
                    continue;
                }
                if (!attached) { source.loopPointReached += End; attached = true; }
                if (sampled || !source.isPrepared || source.frame < 12 || source.texture == null) continue;
                try { Sample(source); sampled = true; }
                catch (Exception ex) { Debug.LogError($"SIGNAL readback failed. {ex.Message}"); break; }
            }
            Debug.Log($"SIGNAL sampled={sampled} movieEnded={complete} displayVerified=false");
            Application.Quit(sampled && complete ? 0 : 2);
        }

        private static void Sample(VideoPlayer source)
        {
            var video = source.texture;
            var output = HDROutputSettings.main;
            Debug.Log($"SIGNAL frame={source.frame}/{source.frameCount} fps={source.frameRate} " +
                $"source={video.width}x{video.height} mode={source.renderMode} " +
                $"texture={video.graphicsFormat} dataSRGB={video.isDataSRGB} space={QualitySettings.activeColorSpace} " +
                $"active={output.active} available={output.available} paperWhite={output.paperWhiteNits} " +
                $"gamut={output.displayColorGamut} surface={output.graphicsFormat}");
            if (source.renderMode != VideoRenderMode.APIOnly || video.width != 3840 || video.height != 2160 ||
                QualitySettings.activeColorSpace != ColorSpace.Linear)
                throw new InvalidOperationException("Expected UHD APIOnly video in a linear project");

            var previous = RenderTexture.active;
            bool previousWrite = GL.sRGBWrite;
            var strip = RenderTexture.GetTemporary(8, 1, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Texture2D? cpu = null;
            try
            {
                if (strip.sRGB || strip.graphicsFormat != UnityEngine.Experimental.Rendering.GraphicsFormat.R32G32B32A32_SFloat)
                    throw new InvalidOperationException($"No linear float target. Received {strip.graphicsFormat}");
                GL.sRGBWrite = false;
                // pqcheck.py neutral centers are (296 + 464*i, 848) from the top.
                // Eight destination pixel centers sample these without a screen grab.
                Graphics.Blit(video, strip, new Vector2(8 * 464f / 3840f, 0),
                    new Vector2(64f / 3840f, 1 - 848f / 2160f));
                RenderTexture.active = strip;
                cpu = new Texture2D(8, 1, TextureFormat.RGBAFloat, false, true);
                cpu.ReadPixels(new Rect(0, 0, 8, 1), 0, 0, false);
                int[] reference = { 1, 10, 100, 160, 203, 400, 600, 1000 };
                Debug.Log($"SIGNAL pre-display float target={strip.graphicsFormat} sRGB={strip.sRGB}");
                for (int i = 0; i < reference.Length; i++)
                {
                    Color c = cpu.GetPixel(i, 0);
                    Debug.Log(FormattableString.Invariant(
                        $"SIGNAL patch={i} referenceNits={reference[i]} sampledRGB={c.r:G9},{c.g:G9},{c.b:G9}"));
                }
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = previousWrite;
                RenderTexture.ReleaseTemporary(strip);
                if (cpu != null) UnityEngine.Object.Destroy(cpu);
            }
        }
    }
}
