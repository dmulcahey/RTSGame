#nullable enable
using System;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace Crossing.Editor
{
    // Mip-filter precomputed slope and brownian detail instead of summing
    // short, aliased waves at every pixel. Filtered cell seams break up foam.
    internal static class WaterDetail
    {
        private const int N = 512;
        public static void Prepare()
        {
            const string path = "Assets/Resources/CurrentDetail.asset";
            var cached = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            var surface = new float[N*N];
            var pixels = new Color32[N*N];
            const int cells = 56;
            var centers = new Vector2[cells*cells];
            var random = new System.Random(797);
            for (int i = 0; i < centers.Length; i++)
                centers[i] = new Vector2((float)random.NextDouble(), (float)random.NextDouble()) * .82f + Vector2.one * .09f;
            static float Noise(float u, float v, float period)
            {
                float a = (u + 2.06f) * period, b = (v + 1.77f) * period;
                float wx = Mathf.SmoothStep(0, 1, u), wy = Mathf.SmoothStep(0, 1, v);
                return Mathf.Lerp(Mathf.Lerp(Mathf.PerlinNoise(a,b), Mathf.PerlinNoise(a-period,b),wx),
                                  Mathf.Lerp(Mathf.PerlinNoise(a,b-period), Mathf.PerlinNoise(a-period,b-period),wx),wy);
            }
            for (int y=0; y<N; y++)
            for (int x=0; x<N; x++)
            {
                float u = (float)x/N, v = (float)y/N;
                surface[y*N+x] = Noise(u,v,8) * .66f + Noise(u,v,17) * .23f + Noise(u,v,37) * .087f
                                 + Noise(u,v,77) * .035f + Noise(u,v,159) * .014f;
            }
            for (int y=0; y<N; y++)
            for (int x=0; x<N; x++)
            {
                float u = (float)x/N * cells, v = (float)y/N * cells;
                float nearest = 5, second = 6;
                for (int j=(int)v-1;j<=(int)v+1;j++)
                for (int i=(int)u-1;i<=(int)u+1;i++)
                {
                    var delta = centers[((j+cells)%cells)*cells + (i+cells)%cells] + new Vector2(i-u,j-v);
                    float d = delta.sqrMagnitude;
                    if (d < nearest) { second = nearest; nearest = d; }
                    else if (d < second) second = d;
                }
                float gradientX = surface[y*N+(x+1)%N] - surface[y*N+(x+N-1)%N];
                float gradientY = surface[((y+1)%N)*N+x] - surface[((y+N-1)%N)*N+x];
                float seams = 1 - Mathf.SmoothStep(0, 1, Mathf.Clamp01((Mathf.Sqrt(second)-Mathf.Sqrt(nearest)) * 5));
                pixels[y*N+x] = new Color(.5f + 11 * gradientX, .5f + 11 * gradientY, surface[y*N+x], seams);
            }
            // The previous early return silently kept a stale texture after
            // generator edits. Compare all generated mip bytes and keep the
            // GUID when updating this generated, non-readable asset.
            var detail = new Texture2D(N, N, TextureFormat.RGBA32, true, true)
            { name = "CurrentDetail", filterMode = FilterMode.Trilinear, anisoLevel = 8, wrapMode = TextureWrapMode.Repeat };
            detail.SetPixels32(pixels);
            detail.Apply(true, false);
            byte[] data = detail.GetRawTextureData();
            using var sha = SHA256.Create();
            string digest = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
            Hash128 hash = Hash128.Compute(digest);
            Debug.Log($"CURRENT DETAIL sha256={digest} bytes={data.Length}");
            if (cached && cached.imageContentsHash == hash && cached.graphicsFormat == detail.graphicsFormat &&
                cached.width == N && cached.height == N && cached.mipmapCount == detail.mipmapCount &&
                cached.filterMode == detail.filterMode && cached.anisoLevel == detail.anisoLevel &&
                cached.wrapMode == detail.wrapMode)
            {
                UnityEngine.Object.DestroyImmediate(detail);
                return;
            }
            detail.Apply(false, true);
            detail.imageContentsHash = hash;
            if (!cached)
                AssetDatabase.CreateAsset(detail, path);
            else
            {
                EditorUtility.CopySerialized(detail, cached);
                EditorUtility.SetDirty(cached);
                UnityEngine.Object.DestroyImmediate(detail);
            }
        }
    }
}
