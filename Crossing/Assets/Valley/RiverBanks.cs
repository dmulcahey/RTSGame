#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // The wet perimeter comes from the actual static ravine and footing meshes
    // before upload. Intersect each waterline triangle once. Along this single
    // unobstructed channel each cross-section has a left and a right edge.
    internal sealed class RiverBanks
    {
        internal const int Width = 256, Height = 1024;
        private const float Step = 20f / Width;
        private readonly float[] west = new float[Height], east = new float[Height];

        internal RiverBanks()
        {
            Array.Fill(west, -10);
            Array.Fill(east, 10);
        }

        private static Vector3 Crossing(Vector3 a, Vector3 b) =>
            a + (b - a) * ((ValleyFall.Water - a.y) / (b.y - a.y));

        internal void Take(List<Vector3> vertices, List<int> triangles)
        {
            for (int i = 0; i < triangles.Count; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                bool wetA = a.y < ValleyFall.Water, wetB = b.y < ValleyFall.Water, wetC = c.y < ValleyFall.Water;
                if (wetA == wetB && wetB == wetC) continue;
                Vector3 first = wetA != wetB ? Crossing(a, b) : Crossing(a, c);
                Vector3 last = wetB != wetC ? Crossing(b, c) : Crossing(a, c);
                if (first.z > last.z) (first, last) = (last, first);
                if (last.z - first.z < .00001f) continue;
                int low = Mathf.Max(0, Mathf.CeilToInt((first.z + 34) / Step - .5f));
                int high = Mathf.Min(Height - 1, Mathf.FloorToInt((last.z + 34) / Step - .5f));
                for (int row = low; row <= high; row++)
                {
                    float fraction = ((row + .5f) * Step - 34 - first.z) / (last.z - first.z);
                    float x = first.x + fraction * (last.x - first.x);
                    if (x < 0) west[row] = Mathf.Max(west[row], x);
                    else east[row] = Mathf.Min(east[row], x);
                }
            }
        }

        private static float[] Smooth(float[] bank)
        {
            var result = new float[Height];
            for (int i = 0; i < Height; i++)
            {
                const int radius = 18;
                float total = 0, weighted = 0;
                for (int j = -radius; j <= radius; j++)
                {
                    float weight = radius + 1 - Mathf.Abs(j);
                    weighted += bank[Mathf.Clamp(i+j, 0, Height-1)] * weight;
                    total += weight;
                }
                result[i] = weighted / total;
            }
            return result;
        }

        internal Texture2D Bake()
        {
            var bankMap = new Texture2D(Width, Height, TextureFormat.RGBA32, false, true)
                { name = "Waterline, shore distance and current", wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear };
            var edge = new float[Width * Height];
            var pixels = new Color32[edge.Length];
            float[] left = Smooth(west), right = Smooth(east);
            for (int z = 0; z < Height; z++)
            for (int i = 0; i < Width; i++)
            {
                float x = (i + .5f) * Step - 10;
                edge[z * Width + i] = Mathf.Max(0, Mathf.Min(x - west[z], east[z] - x));
            }
            // Two distance passes retain steep walls, outcrops and inset bays.
            for (int pass = 0; pass < 2; pass++)
            {
                int dir = pass == 0 ? 1 : -1;
                for (int j = 1; j < Height; j++)
                {
                    int row = pass == 0 ? j : Height - 1 - j;
                    int prior = (row - dir) * Width;
                    for (int i = 1; i < Width - 1; i++)
                    {
                        int k = row * Width + i;
                        float diagonal = Mathf.Min(edge[prior + i - 1],edge[prior + i + 1]) + 1.4142f * Step;
                        edge[k] = Mathf.Min(edge[k], Mathf.Min(diagonal, edge[prior + i] + Step));
                    }
                }
            }
            for (int z = 0; z < Height; z++)
            {
                int upstream = Mathf.Min(z + 3, Height - 1), downstream = Mathf.Max(0, z - 3);
                float width = right[z] - left[z];
                float flux = 15.6f / Mathf.Max(9, width);
                for (int i = 0; i < Width; i++)
                {
                    int k = z * Width + i;
                    float x = (i + .5f) * Step - 10;
                    float u = Mathf.Clamp01((x - left[z]) / Mathf.Max(1, width));
                    float slope = Mathf.Lerp(left[upstream] - left[downstream], right[upstream] - right[downstream], u)
                                  / ((upstream - downstream) * Step);
                    float speed = Mathf.Min(1.94f, flux * (.67f + u * (1 - u) * 2.06f));
                    speed *= .4f + .6f * Mathf.Clamp01(edge[k] / 1.7f);
                    pixels[k] = new Color(edge[k] <= 0 ? 1 : 0, Mathf.Min(edge[k] * .25f, 1),
                        .5f - .25f * speed * Mathf.Clamp(slope, -.72f, .72f), .5f - .25f * speed);
                }
            }
            bankMap.SetPixels32(pixels);
            bankMap.Apply(false, true);
            return bankMap;
        }

        internal static Mesh Surface()
        {
            // Dense in the playable channel. Taper vertex motion to still
            // outer strips before the spacing increases at the perimeter.
            const int across = 160, rows = 640;
            int stride = across + 1;
            var points = new Vector3[(rows + 3) * stride];
            var indices = new int[(rows + 2) * across * 6];
            int k = 0;
            for (int z = 0; z <= rows + 2; z++)
            for (int x = 0; x <= across; x++)
            {
                float down = z == 0 ? -6200 : z == rows + 2 ? 6200 : (z - 1) * .125f - 34;
                int a = z * stride + x;
                points[a] = new Vector3(x * .125f - 10, ValleyFall.Water, down);
                if (x == across || z == rows + 2) continue;
                indices[k++] = a; indices[k++] = a + stride; indices[k++] = a + stride + 1;
                indices[k++] = a; indices[k++] = a + stride + 1; indices[k++] = a + 1;
            }
            var mesh = new Mesh { name = "Current", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = points;
            mesh.triangles = indices;
            if (RiverMirror.Lit) mesh.RecalculateNormals();
            mesh.bounds = new Bounds(Vector3.up * ValleyFall.Water, new Vector3(21, 4, 12400));
            mesh.UploadMeshData(true);
            return mesh;
        }

        internal static ValleyMesh Bottom()
        {
            var bed = new ValleyMesh();
            const int columns = 40, stride = columns + 1;
            for (int z = 0; z <= 202; z++)
            for (int x = 0; x <= columns; x++)
            {
                float down = z == 0 ? -6200 : z == 202 ? 6200 : (z - 1) * .5f - 42;
                float cross = x * .5f - 10;
                float depth = .32f + 3.26f * (1 - Mathf.SmoothStep(0, 1, Mathf.Abs(cross) * .104f))
                              + .58f * Mathf.PerlinNoise(cross * .36f + 27, down * .29f + 72);
                int now = bed.Add(new Vector3(cross, -4 - depth, down), Vector3.up, new Color32(111,145,139,0));
                if (z > 0 && x > 0) bed.Face(now - stride - 1, now - 1, now, now - stride);
            }
            return bed;
        }
    }
}
