#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // The wet perimeter comes from the actual static ravine and footing meshes
    // before upload. Intersect connected banks once, then trace independent
    // island rims so that runoff can pass on either side of a detached rock.
    internal sealed class RiverBanks
    {
        internal const int Width = 256, Height = 1024;
        private const float Step = 20f / Width;
        private readonly float[] west = new float[Height], east = new float[Height];
        private bool[]? islands;

        // CU-W01 rock bars. X is fractionally stretched across a bend. Both
        // the static stone and its downstream wake use the same world centre.
        internal static readonly (float x, float z, float radius)[] Bars =
        {
            Bar(-2.65f, 13.65f, 1.02f), Bar(2.97f, 17.2f, .72f),
            Bar(2.38f, -10.8f, 1.04f),
            Bar(-3.1f, -26.4f, 1.64f), Bar(-.3f, -28.6f, .47f),
            Bar(3.85f, -53.8f, 1.48f),
            Bar(-3.6f, -75, 1.78f), Bar(-1.1f, -76.8f, .8f),
            Bar(2.14f, -104, 2.2f), Bar(-3.42f, -145, 3.15f), Bar(-1.33f, -152, 2.55f),
            Bar(3.04f, -199, 2.8f), Bar(1.2f, -204, 1.87f), Bar(-1.24f, -251, 2.16f),
            Bar(-3.21f, 37.2f, 1.29f), Bar(3.71f, 47, 1.53f),
            Bar(-2.01f, 65, 1.18f), Bar(2.67f, 92, 2.08f), Bar(1.1f, 87, 1.62f),
            Bar(-3.31f, 128, 2.13f), Bar(3.15f, 171, 3.07f), Bar(1.32f, 165, 2.05f),
            Bar(-3.11f, 223, 2.46f), Bar(2.42f, 294, 1.84f)
        };

        private static (float, float, float) Bar(float x, float z, float radius) =>
            (ValleyTerrain.RiverX(x, z), z, radius);

        // A single catalogue for stone and wake. Retain the old layout for
        // the viaduct, main crossings and every point inside the wake grid.
        // Move the upper skerries into the surveyed run, keeping room for
        // water on both sides of the exposed crown.
        private static readonly (float x,float z,float radius)[] shoals=Shoals(null);

        private static (float x,float z,float radius)[] Shoals(RidgeMap? survey) =>
            Array.ConvertAll(Bars,bar =>
            {
                float z=bar.z;
                if (!FollowsBend(z,survey)) return bar;
                float west=Lip(-1,z,float.PositiveInfinity,true,survey);
                float east=Lip(1,z,float.PositiveInfinity,true,survey);
                float half=(east-west)*.5f;
                float r=Mathf.Min(bar.radius,.48f*half);
                float room=Mathf.Max(0,half-r*1.34f-1.2f);
                float offset=(bar.x-ValleyTerrain.RiverX(0,z))*.49f;
                return ((west+east)*.5f+Mathf.Clamp(offset,-room,room),z,r);
            });

        internal static bool FollowsBend(float z,RidgeMap? survey) =>
            ValleyTerrain.UpperBend(z)>0 || survey?.RiverAt(1,z).Blend>0;

        internal static (float x,float z,float radius)[] BarsFor(bool free,RidgeMap? survey) =>
            survey?.Relief==true ? Shoals(survey) : free ? shoals : Bars;

        internal RiverBanks()
        {
            Array.Fill(west, -10);
            Array.Fill(east, 10);
        }

        // Once the ravine, bars and fixed supports have been traced, only
        // two rows of shoreline data need copying for another bridge station.
        internal RiverBanks WithFootings(ValleyMesh footings, float station)
        {
            var result = new RiverBanks { islands = this.islands };
            west.CopyTo(result.west, 0);
            east.CopyTo(result.east, 0);
            footings.Waterline(result, station);
            return result;
        }

        // Trace each detached stone independently at the mean water plane.
        // Folding these into west/east would incorrectly close the inner run.
        internal void Island(Vector3[] rim)
        {
            float low = rim[0].z, high = low;
            foreach (Vector3 p in rim) { low = Mathf.Min(low, p.z); high = Mathf.Max(high, p.z); }
            int first = Mathf.Max(0, Mathf.CeilToInt((low + 34) / Step - .5f));
            int last = Mathf.Min(Height - 1, Mathf.FloorToInt((high + 34) / Step - .5f));
            if (first > last) return;
            islands ??= new bool[Width * Height];
            for (int row = first; row <= last; row++)
            {
                float z = (row + .5f) * Step - 34;
                float left = 10, right = -10;
                Vector3 a = rim[rim.Length - 1];
                foreach (Vector3 b in rim)
                {
                    if ((a.z > z) != (b.z > z))
                    {
                        float x = a.x + (b.x - a.x) * ((z - a.z) / (b.z - a.z));
                        left = Mathf.Min(left, x);
                        right = Mathf.Max(right, x);
                    }
                    a = b;
                }
                int start = Mathf.Max(0, Mathf.CeilToInt((left + 10) / Step - .5f));
                int end = Mathf.Min(Width - 1, Mathf.FloorToInt((right + 10) / Step - .5f));
                for (int i = start; i <= end; i++) islands[row * Width + i] = true;
            }
        }

        private static Vector3 Crossing(Vector3 a, Vector3 b) =>
            a + (b - a) * ((ValleyFall.Water - a.y) / (b.y - a.y));

        internal void Take(List<Vector3> vertices, List<int> triangles, float station)
        {
            for (int i = 0; i < triangles.Count; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                bool wetA = a.y < ValleyFall.Water, wetB = b.y < ValleyFall.Water, wetC = c.y < ValleyFall.Water;
                if (wetA == wetB && wetB == wetC) continue;
                Vector3 first = wetA != wetB ? Crossing(a, b) : Crossing(a, c);
                Vector3 last = wetB != wetC ? Crossing(b, c) : Crossing(a, c);
                first.z += station;
                last.z += station;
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

        // Upstream is +Z. A bank that recedes behind a headwall leaves a
        // sheltered pocket. Keep the influence of its lip for about 5 metres.
        // Positive coordinates are measured inwards from the respective bank.
        private static float Shelter(float[] bank, int row, float side)
        {
            float reach = 0;
            for (int j = 1; j <= 64 && row + j < Height; j++)
            {
                float intrusion = side * (bank[row + j] - bank[row]);
                reach = Mathf.Max(reach, intrusion - j * Step * .24f);
            }
            return Mathf.Min(2.7f, reach);
        }

#if UNITY_EDITOR
        internal Action<Texture2D>? BeforeBankUpload;
#endif

        internal Texture2D Bake(bool ridge, Texture2D? bankMap = null)
        {
            var edge = new float[Width * Height];
            var pixels = new Color32[edge.Length];
            float[] left = Smooth(west), right = Smooth(east);
            for (int z = 0; z < Height; z++)
            for (int i = 0; i < Width; i++)
            {
                float x = (i + .5f) * Step - 10;
                int k = z * Width + i;
                edge[k] = ridge && islands != null && islands[k] ? 0 :
                    Mathf.Max(0, Mathf.Min(x - west[z], east[z] - x));
            }
            if (ridge && islands != null)
            {
                // Detached outlines need lateral distance before the existing
                // along-channel chamfer passes.
                for (int row = 0; row < edge.Length; row += Width)
                {
                    for (int i = row + 1; i < row + Width; i++)
                        edge[i] = Mathf.Min(edge[i], edge[i - 1] + Step);
                    for (int i = row + Width - 2; i >= row; i--)
                        edge[i] = Mathf.Min(edge[i], edge[i + 1] + Step);
                }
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
                float westPocket = ridge ? Shelter(left, z, 1) : 0;
                float eastPocket = ridge ? Shelter(right, z, -1) : 0;
                float flux = ChannelFlux(width);
                for (int i = 0; i < Width; i++)
                {
                    int k = z * Width + i;
                    float x = (i + .5f) * Step - 10;
                    float u = Mathf.Clamp01((x - left[z]) / Mathf.Max(1, width));
                    float slope = Mathf.Lerp(left[upstream] - left[downstream], right[upstream] - right[downstream], u)
                                  / ((upstream - downstream) * Step);
                    float speed = ChannelSpeed(flux, u, edge[k]);
                    // Red > .5 stays dry for ValleyWake. Encode the shear
                    // line on wet texels without another texture or sampler.
                    float boundary = edge[k] <= 0 ? 1 : 0;
                    if (ridge && boundary == 0)
                    {
                        float pocket = u < .5f ? westPocket : eastPocket;
                        float strength = Mathf.Clamp01((pocket - .08f) * 1.7f);
                        // Islands alter the local wet distance but should not
                        // acquire the opposite wall's shear line.
                        float separation = (u < .5f ? x - west[z] : east[z] - x) - pocket;
                        float lee = strength * Mathf.Clamp01(.42f - separation * 1.25f);
                        speed *= 1 - 1.23f * lee;
                        boundary = .47f * strength * Mathf.Clamp01(1 - Mathf.Abs(separation) / .68f);
                    }
                    pixels[k] = ridge && boundary > .5f ? new Color(1, 0, .5f, .5f) :
                        new Color(boundary, Mathf.Min(edge[k] * .25f, 1),
                            .5f - .25f * speed * Mathf.Clamp(slope, -.72f, .72f), .5f - .25f * speed);
                }
            }
            if (ridge)
            {
                Divert(pixels);
                FollowRims(pixels, edge);
            }
            // Allocate only once the pixels are ready. A reused map stays with its caller.
            var target = bankMap ?? new Texture2D(Width, Height, TextureFormat.RGBA32, false, true);
            try
            {
                if (bankMap is null)
                {
                    target.name = "Waterline, shore distance and current";
                    target.wrapMode = TextureWrapMode.Clamp;
                    target.filterMode = FilterMode.Bilinear;
                }
#if UNITY_EDITOR
                BeforeBankUpload?.Invoke(target);
#endif
                target.SetPixels32(pixels);
                target.Apply(false, !ridge);
                return target;
            }
            catch
            {
                if (bankMap is null)
                {
                    if (Application.isPlaying) UnityEngine.Object.Destroy(target);
                    else UnityEngine.Object.DestroyImmediate(target);
                }
                throw;
            }
        }

        private static float Falloff(float distance) =>
            Mathf.SmoothStep(1, 0, Mathf.Abs(distance));

        private static float ChannelFlux(float width) => 15.6f / Mathf.Max(9, width);

        private static float ChannelSpeed(float flux, float u, float shore) =>
            Mathf.Min(1.94f, flux * (.67f + u * (1 - u) * 2.06f)) * (.4f + .6f * Mathf.Clamp01(shore / 1.7f));

        private static (float split, float join) BarTurn(float aft) =>
            (Falloff((aft + .85f) / 2.05f), Falloff((aft - 1.95f) / 3.8f));

        // Use the same shoulder and recirculation profile for the surveyed
        // current texture and the coarser reaches carried by the mesh.
        private static Vector2 AroundBar(Vector2 flow, float across, float aft, float split, float join)
        {
            float shoulder = Falloff((Mathf.Abs(across) - 1.1f) / 1.56f);
            float middle = Falloff(across / 1.49f);
            float lee = middle * Falloff((aft - .86f) / 3.2f);
            float deflect = Mathf.Clamp(across * 2.3f, -1, 1) * shoulder;
            float vx = flow.x * (1 - lee) + deflect * (.93f * split - .44f * join);
            float speed = -flow.y * (1 - middle * .83f * split) * (1 - 1.1f * lee)
                          + .52f * shoulder * Falloff(aft / 1.65f);
            return new Vector2(Mathf.Clamp(vx, -1.94f, 1.94f), -Mathf.Clamp(speed, -1.94f, 1.94f));
        }

        // +Z upstream. Carry the current around the two shoulders, leave a
        // slow pocket in their shadow, then bring the two strands back in.
        // BA has the same units as the established bank and wake shaders.
        private static void Divert(Color32[] pixels)
        {
            foreach (var bar in Bars)
            {
                float r = bar.radius;
                int first = Mathf.Max(0, Mathf.FloorToInt((bar.z + 34 - 6 * r) / Step));
                int last = Mathf.Min(Height - 1, Mathf.CeilToInt((bar.z + 34 + 3 * r) / Step));
                int left = Mathf.Max(0, Mathf.FloorToInt((bar.x + 10 - 3 * r) / Step));
                int right = Mathf.Min(Width - 1, Mathf.CeilToInt((bar.x + 10 + 3 * r) / Step));
                for (int row = first; row <= last; row++)
                {
                    float aft = (bar.z + 34 - (row + .5f) * Step) / r;
                    var (split, join) = BarTurn(aft);
                    for (int i = left; i <= right; i++)
                    {
                        int index = row * Width + i;
                        Color p = pixels[index];
                        if (p.r > .5f) continue;
                        float across = ((i + .5f) * Step - 10 - bar.x) / r;
                        Vector2 flow = AroundBar(new Vector2(4 * p.b - 2, 4 * p.a - 2), across, aft, split, join);
                        p.b = .5f + .25f * flow.x;
                        p.a = .5f + .25f * flow.y;
                        pixels[index] = p;
                    }
                }
            }
        }

        // A bar's nominal radius describes the large turn, not the angled
        // waterline of its cap and offcuts. Remove the through-wall velocity
        // at the surveyed rim. The cross-channel and downstream differences
        // use the same metre spacing. Average along each edge to damp the
        // one-texel steps of the scan without closing narrow wet passages.
        private static void FollowRims(Color32[] pixels, float[] edge)
        {
            const float reach = .62f;
            for (int z = 1; z < Height - 1; z++)
            for (int i = 1; i < Width - 1; i++)
            {
                int k = z * Width + i;
                float d = edge[k];
                if (d <= 0 || d >= reach) continue;
                int a = k - Width, b = k + Width;
                Vector2 normal = new Vector2(
                    2 * (edge[k + 1] - edge[k - 1]) + edge[a + 1] - edge[a - 1] + edge[b + 1] - edge[b - 1],
                    2 * (edge[b] - edge[a]) + edge[b + 1] - edge[a + 1] + edge[b - 1] - edge[a - 1]);
                float length2 = normal.sqrMagnitude;
                if (length2 < .0001f) continue;
                Color p = pixels[k];
                Vector2 flow = new Vector2(4 * p.b - 2, 4 * p.a - 2);
                float lockToRim = Mathf.SmoothStep(1, 0, (d - Step) / (reach - Step));
                flow -= normal * (lockToRim * Vector2.Dot(flow, normal) / length2);
                // Never change the dry threshold or the traced wet distance.
                p.b = .5f + .25f * flow.x;
                p.a = .5f + .25f * flow.y;
                pixels[k] = p;
            }
        }

        // Give Unity separate bounds to reject off-camera sections. Adjacent
        // edges share exact world positions and the same world-space waves.
        internal static IEnumerable<Mesh> Surfaces(bool ridge)
        {
            if (!ridge)
            {
                yield return Surface(0, 642);
                yield break;
            }
            yield return Surface(-246, 1, true, 40);
            for (int row = 1; row <= 561; row += 80)
                yield return Surface(row, row + 80, true);
            yield return UpperSurface();
        }

        internal static Mesh UpperSurface(float mouth = float.PositiveInfinity,bool free=false,RidgeMap? survey=null)
        {
            // Stop at the actual survey station between rows. The sea owns
            // every triangle beyond this edge, even with stock Lit selected.
            int last = 864;
            while (last > 642 && RiverZ(last - 1) >= mouth) last--;
            return Surface(641, last, true, 40, mouth,free,survey);
        }

        internal static bool KeepBar(float z, float radius, float mouth) =>
            z + 3 * radius < mouth - ValleyTerrain.CoastTaper;

        // Join the 1/8 m wake grid to half-metre shelves and then to the
        // watershed's 2 m lattice. The open ends stay at the old horizon.
        private static float RiverZ(int row)
        {
            if (row <= -246) return -6200;
            if (row >= 864) return 6200;
            if (row < -83) return -76 + 2 * (row + 83);
            if (row > 701) return 76 + 2 * (row - 701);
            if (row < 1) return -34 + .5f * (row - 1);
            if (row > 641) return 46 + .5f * (row - 641);
            return (row - 1) * .125f - 34;
        }

        // Follow each shore independently as the river opens into a bay.
        // Sample across three outer rows to smooth the short rock teeth.
        internal static float Lip(int side,float z,float mouth,bool free,RidgeMap? survey)
        {
            var edge=survey?.RiverAt(side,z) ?? default;
            if(edge.Blend==1) return edge.Wet;
            float lip=ValleyTerrain.Shore(side,z,free);
            if(z>mouth-ValleyTerrain.CoastTaper)
            {
                float x=side*RidgeMap.ThirdHalf*.001f;
                float inset=lip-ValleyTerrain.RiverX(x,z,free);
                lip=ValleyTerrain.CoastX(x,z,mouth,free)
                    +inset*Mathf.SmoothStep(0,1,(mouth-z)/ValleyTerrain.CoastTaper);
            }
            return Mathf.Lerp(lip,edge.Wet,edge.Blend);
        }

        // The vertical water datum extends under the bank. Reject truss
        // corners outside the same wetted lips used to register the current.
        internal static bool InChannel(RidgeMap map, Vector3 point)
        {
            float mouth = map.Coastal ? (map.MainY - map.ShelfTop) * .001f : float.PositiveInfinity;
            return point.x > Lip(-1, point.z, mouth,map.FreeBanks,map) && point.x < Lip(1, point.z, mouth,map.FreeBanks,map);
        }

        private static Vector2 ShoreCurrent(int side, float z, float mouth,bool free=false,RidgeMap? survey=null)
        {
            // The incoming estuary owns the current on the shared seam.
            if (z>=mouth) survey=null;
            float dx = Lip(side,z-3,mouth,free && z<mouth,survey) - Lip(side,z+3,mouth,free && z<mouth,survey);
            return new Vector2(dx, -6).normalized;
        }

        // The two meshes meet edge to edge. Transfer the actual final
        // profile to the inlet before relaxing it into the coastal drift.
        internal static Vector3 MouthSample(float x, float mouth)
        {
            float half = RidgeMap.ThirdHalf * .001f;
            float edge = half - Mathf.Abs(x);
            float u = Mathf.Clamp01((x + half) / (half * 2));
            float flux = Mathf.Max(.72f, ChannelFlux(half * 2));
            Vector2 flow = Vector2.LerpUnclamped(ShoreCurrent(-1, mouth, mouth),
                ShoreCurrent(1, mouth, mouth), u) * ChannelSpeed(flux, u, edge);
            return new Vector3(edge, flow.x, flow.y);
        }

        private static Mesh Surface(int first, int last, bool ridge = false, int across = 160,
                                    float mouth = float.PositiveInfinity,bool free=false,RidgeMap? survey=null)
        {
            // Dense in the playable channel. Taper vertex motion to still
            // outer strips before the spacing increases at the perimeter.
            var bars=BarsFor(free,survey);
            int stride = across + 1;
            var points = new Vector3[(last - first + 1) * stride];
            var current = new Vector4[points.Length];
            var indices = new int[(last - first) * across * 6];
            int k = 0;
            for (int z = first; z <= last; z++)
            {
                float down = ridge ? RiverZ(z) : z == 0 ? -6200 : z == 642 ? 6200 : (z - 1) * .125f - 34;
                if (z == last) down = Mathf.Min(down, mouth);
                float left = ridge ? ValleyTerrain.RiverToe(-1,down,mouth,free,survey) : -10;
                float right = ridge ? ValleyTerrain.RiverToe(1,down,mouth,free,survey) : 10;
                float westLip = ridge ? Lip(-1,down,mouth,free,survey) : left;
                float eastLip = ridge ? Lip(1,down,mouth,free,survey) : right;
                float bend = ridge ? ValleyTerrain.RiverX(0, down) : 0;
                Vector2 westFlow = ridge ? ShoreCurrent(-1,down,mouth,free,survey) : Vector2.zero;
                Vector2 eastFlow = ridge ? ShoreCurrent(1,down,mouth,free,survey) : Vector2.zero;
                float width = Mathf.Max(1, eastLip - westLip);
                float flux = Mathf.Max(.72f, ChannelFlux(width));
                int offset = (z - first) * stride;
                for (int x = 0; x <= across; x++)
                {
                    int a = offset + x;
                    float cross = Mathf.Lerp(left, right, (float)x / across);
                    points[a] = new Vector3(cross, ValleyFall.Water, down);
                    // UV0.x is shore distance in metres, yz is drift in m/s,
                    // w is standing turbulence. Keep the original vertex stride.
                    if (ridge)
                    {
                        float edge = Mathf.Min(cross - westLip, eastLip - cross);
                        float u = Mathf.Clamp01((cross - westLip) / width);
                        Vector2 flow = Vector2.LerpUnclamped(westFlow, eastFlow, u) * ChannelSpeed(flux, u, edge);
                        current[a] = new Vector4(edge, flow.x, flow.y, 0);
                    }
                    else current[a] = new Vector4(cross, 10, 0, 0);
                    if (x == across || z == last) continue;
                    indices[k++] = a; indices[k++] = a + stride; indices[k++] = a + stride + 1;
                    indices[k++] = a; indices[k++] = a + stride + 1; indices[k++] = a + 1;
                }
                if (!ridge) continue;
                // Bake the standing bow wave and downstream train once into
                // UV.w. Moving lace uses the existing advected detail map.
                foreach (var bar in bars)
                {
                    if (!KeepBar(bar.z, bar.radius, mouth)) continue;
                    float behind = (bar.z - down) / bar.radius;
                    if (behind < -1.8f || behind > 5.4f) continue;
                    float bow = Falloff((behind + .76f) / .99f);
                    float trail = Falloff((behind - .38f) / 5);
                    var (split, join) = BarTurn(behind);
                    float shift = (free || survey?.Relief==true) && FollowsBend(bar.z,survey)
                        ? .5f*(westLip+eastLip-Lip(-1,bar.z,mouth,true,survey)-Lip(1,bar.z,mouth,true,survey))
                        : bend-ValleyTerrain.RiverX(0,bar.z);
                    float axis=bar.x+shift;
                    float strength = Mathf.Clamp(.23f + .51f * bar.radius, .4f, .87f);
                    for (int a = offset; a < offset + stride; a++)
                    {
                        float lateral = (points[a].x - axis) / bar.radius;
                        if (Mathf.Abs(lateral) > 3) continue;
                        Vector2 flow = AroundBar(new Vector2(current[a].y, current[a].z), lateral, behind, split, join);
                        current[a].y = flow.x;
                        current[a].z = flow.y;
                        float wing = Mathf.Abs(lateral) - 1 - .08f * behind;
                        float rim = Falloff(wing / (.59f + .07f * behind));
                        float rapid = .86f * bow * Falloff(lateral / 1.57f) + rim * trail * .78f;
                        current[a].w = Mathf.Max(current[a].w, strength * rapid);
                    }
                }
            }
            var mesh = new Mesh();
            try
            {
                mesh.name = "Current";
                mesh.indexFormat = points.Length > ushort.MaxValue
                    ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                mesh.vertices = points;
                mesh.SetUVs(0, current);
                mesh.triangles = indices;
                if (RiverMirror.Lit) mesh.RecalculateNormals();
                Bounds bounds = mesh.bounds;
                bounds.Expand(new Vector3(1, 4, 0));
                mesh.bounds = bounds;
                mesh.UploadMeshData(true);
#if UNITY_EDITOR
                ValleyMesh.BeforeTransfer?.Invoke(mesh,null);
#endif
                return mesh;
            }
            catch
            {
                ValleyMesh.DiscardFailed(mesh);
                throw;
            }
        }

        internal static ValleyMesh Bottom(bool ridge = false,float mouth=float.PositiveInfinity,
                                          RidgeCoast? coast=null,bool free=false,RidgeMap? survey=null)
        {
            var bed = new ValleyMesh { SmoothSharedVertices = ridge };
            int columns = ridge ? 80 : 40;
            int stride = columns + 1;
            int end = ridge ? 630 : 202;
            for (int z = 0; z <= end; z++)
            {
                float down = z == 0 ? -6200 : z == end ? 6200 : (z - 1) * .5f - 42;
                if (ridge && z != 0 && z != end)
                    down = z < 163 ? -400 + (z - 1) * 2 : z > 467 ? 76 + (z - 467) * 2 : -76 + (z - 163) * .5f;
                if (down>mouth) down=mouth;
                float left = ridge ? ValleyTerrain.RiverToe(-1,down,mouth,free,survey) : -10;
                float right = ridge ? ValleyTerrain.RiverToe(1,down,mouth,free,survey) : 10;
                float westLip = ridge ? Lip(-1,down,mouth,free,survey) : left;
                float eastLip = ridge ? Lip(1,down,mouth,free,survey) : right;
                for (int x = 0; x <= columns; x++)
                {
                    float cross = x * .5f - 10;
                    float bankX = Mathf.Lerp(left, right, (float)x / columns);
                    float depth = ridge ? RidgeBanks.Depth(bankX, down, westLip, eastLip,free) :
                        .32f + 3.26f * (1 - Mathf.SmoothStep(0, 1, Mathf.Abs(cross) * .104f))
                        + .58f * Mathf.PerlinNoise(cross * .36f + 27, down * .29f + 72);
                    if (coast!=null && down>mouth-ValleyTerrain.CoastTaper)
                    {
                        // Match the shore-to-keel break in the first row of
                        // the estuary before handing off the submerged bed.
                        int half=RidgeMap.ThirdHalf;
                        int grid=Mathf.RoundToInt(2f*half*x/columns)-half;
                        int shoulder=Mathf.RoundToInt(RidgeCoast.Draft*columns/(2f*half));
                        if (x==shoulder) grid=RidgeCoast.Draft-half;
                        if (x==columns-shoulder) grid=half-RidgeCoast.Draft;
                        float t=Mathf.SmoothStep(1,0,(mouth-down)/ValleyTerrain.CoastTaper);
                        bankX=Mathf.Lerp(bankX,grid*.001f,t);
                        depth=Mathf.Lerp(depth,coast.Depth(RidgeLayout.OriginX+grid,coast.ShelfTop)*.001f,t);
                    }
                    Color32 bedrock = new Color32(111,145,139,0);
                    if (ridge)
                        bedrock = Color32.Lerp(new Color32(223, 189, 129, 0), bedrock, Mathf.Clamp01(depth * .58f));
                    int now = bed.Add(new Vector3(bankX, ValleyFall.Water - depth, down), Vector3.up, bedrock);
                    if (z > 0 && x > 0) bed.Face(now - stride - 1, now - 1, now, now - stride);
                }
                if (down>=mouth) break;
            }
            return bed;
        }
    }
}
