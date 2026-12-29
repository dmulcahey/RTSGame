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
        internal const int ScanHalf=10;
        private const float Step=2f*ScanHalf/Width;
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

        // Wake strips and the traced texture share the same shoals.
        // Omit every bar extending into the drainage join.
        private static (float x,float z,float radius)[] Shoals(RidgeMap survey) =>
            Array.ConvertAll(Array.FindAll(Bars,p=>p.z+3*p.radius<SurveyJoin),bar =>
            {
                float z=bar.z;
                float west=Lip(-1,z,survey);
                float east=Lip(1,z,survey);
                float half=(east-west)*.5f;
                float r=Mathf.Min(bar.radius,.48f*half);
                float room=Mathf.Max(0,half-r*1.34f-1.2f);
                float offset=(bar.x-ValleyTerrain.RiverX(0,z))*.49f;
                return ((west+east)*.5f+Mathf.Clamp(offset,-room,room),z,r);
            });

        internal static (float x,float z,float radius)[] BarsFor(RidgeMap? survey) =>
            survey==null ? Bars : survey.SouthOutletHalf==0 ? Array.Empty<(float,float,float)>() : Shoals(survey);

        private (float x,float z,float radius)[] shoals=Bars;

        internal RiverBanks()
        {
            Array.Fill(west,-ScanHalf);
            Array.Fill(east,ScanHalf);
        }

        internal (float x,float z,float radius)[] SurveyBars(RidgeMap map) => shoals=BarsFor(map);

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
        private void Divert(Color32[] pixels)
        {
            foreach (var bar in shoals)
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

        // Split the surveyed southern arm for culling. The rescue drill owns
        // its separate, unsurveyed channel. A closed sill has no lower wake.
        internal static IEnumerable<Mesh> FixedSurfaces(RidgeMap? survey,RiverMirror.Footprint water)
        {
            if(survey==null)
            {
                yield return Surface(0,642,water,null);
                yield break;
            }
            if(survey.SouthOutletHalf==0)yield break;
            yield return Surface(OutletRow,1,water,survey,OutletCells);
            const int page=10*WakeSamples;
            for(int row=1;row<UpperStart;row+=page)
                yield return Surface(row,Math.Min(row+page,UpperStart),water,survey);
        }

        internal static Mesh UpperSurface(RidgeMap survey,RiverMirror.Footprint? water=null)
        {
            if(survey.SouthOutletHalf!=0)
                return Surface(UpperStart,UpperRow,water,survey,40);
            // Real tributaries, standing pools and bays can remain behind a
            // dry sill. No synthetic throat, receiving row or current.
            var points=Array.Empty<Vector3>();
            var current=Array.Empty<Vector4>();
            var indices=Array.Empty<int>();
            TributarySurface(survey,0,ref points,ref current,ref indices);
            return Upload(water,points,current,indices);
        }

        internal static bool KeepBar(float z, float radius, float mouth) =>
            z + 3 * radius < mouth - ValleyTerrain.CoastTaper;

        // Join the 1/8 m wake grid to half-metre shelves and then to the
        // watershed's 2 m lattice.
        internal const int SurveyJoin=RidgeMap.DrainageStart/1000;
        // The last downstream wake dies just below the -251 m bar.
        // Terminate on a shared tide row before the salt marsh opens.
        internal const int Outlet=-284, OutletCells=40;
        private const int OutletRow=-83+(Outlet+76)/2;
        private const int WakeSamples=8, WakeOrigin=-34;
        private const int UpperStart=1+(RidgeMap.WakeEnd-WakeOrigin)*WakeSamples;
        private const int UpperRow=UpperStart+2*(SurveyJoin-RidgeMap.WakeEnd);
        private static float RiverZ(int row)
        {
            if (row < -83) return -76 + 2 * (row + 83);
            if (row < 1) return WakeOrigin + .5f * (row - 1);
            if (row > UpperStart) return RidgeMap.WakeEnd + .5f * (row - UpperStart);
            return (row - 1) / (float)WakeSamples + WakeOrigin;
        }

        // Follow each shore independently as the river opens into a bay.
        // Sample across three outer rows to smooth the short rock teeth.
        internal static float Lip(int side,float z,RidgeMap survey)
        {
            if(survey.SouthOutletHalf==0)return 0;
            float surveyed=ValleyTerrain.SouthBank(survey,side,z,wet:true);
            float coast=ValleyTerrain.Shore(side,z,survey.FreePlacement);
            return Mathf.Lerp(surveyed,coast,ValleyTerrain.OffChart(survey,z));
        }

        // The vertical water datum extends under the bank. Reject truss
        // corners outside the same wetted lips used to register the current.
        internal static bool InChannel(RidgeMap map, Vector3 point)
        {
            int y=map.MainY-Mathf.RoundToInt(point.z*1000);
            return map.RiverWet(RidgeLayout.OriginX+Mathf.RoundToInt(point.x*1000),y);
        }

        // Meet the tributary floor at the actual southern shoulder.
        internal static float ForkFloor(RidgeMap? map,int side,float z)
        {
            if (map==null || map.SouthOutletHalf==0 || z<RiverZ(UpperStart)) return 0;
            int y=map.MainY-Mathf.RoundToInt(z*1000);
            if (y<=map.ShelfTop) return 0;
            return Mathf.Min(0,map.Grade(RidgeLayout.OriginX+side*map.SouthOutletHalf,y))*.001f;
        }

        internal static bool InTributary(RidgeMap map,Vector3 point)
        {
            int y=map.MainY-Mathf.RoundToInt(point.z*1000);
            if (y<=map.ShelfTop) return false;
            int x=Mathf.RoundToInt(point.x*1000);
            if (map.SurveyedDrainage(y) || Mathf.Abs(x)>=map.SouthOutletHalf)
                return map.TributaryWet(RidgeLayout.OriginX+x,y);
            if (point.z<RiverZ(UpperStart)) return false;
            return point.x<=Lip(-1,point.z,map) &&
                       map.TributaryWet(RidgeLayout.OriginX-map.SouthOutletHalf,y) ||
                   point.x>=Lip(1,point.z,map) &&
                       map.TributaryWet(RidgeLayout.OriginX+map.SouthOutletHalf,y);
        }

        private static Vector2 ShoreCurrent(int side,float z,RidgeMap survey)
        {
            float dx=Lip(side,z-3,survey)-Lip(side,z+3,survey);
            return new Vector2(dx,-6).normalized;
        }

        // Match the final bed vertex of ValleyTerrain.Estuary in survey
        // millimetres. Bank distance damps current, it is never water depth.
        // Outside the banks only the current extends into the coastal drift.
        internal static Vector3 MouthSample(RidgeMap map, int offset)
        {
            if(map.NorthOutletHalf==0)return Vector3.zero;
            float x=offset*.001f,half=map.NorthOutletHalf*.001f;
            float edge=half-Mathf.Abs(x);
            float u=Mathf.Clamp01((x+half)/(half*2));
            float flux=Mathf.Max(.72f,ChannelFlux(half*2));
            int pitch=RidgeMap.ReliefPitch;
            var course=new Vector2(map.MainCourse(map.ShelfTop+pitch)-map.MainCourse(map.ShelfTop),-pitch);
            Vector2 flow=course.normalized*ChannelSpeed(flux,u,edge);
            int depth=Math.Abs(offset)>map.NorthOutletHalf ? 0 :
                Math.Max(0,RidgeCoast.Water-map.Grade(RidgeLayout.OriginX+offset,map.ShelfTop));
            return new Vector3(depth*.001f,flow.x,flow.y);
        }

        // The tidal surface takes the identical wetted interval, flow and
        // vertex sequence from the end of the fixed wake. No second river
        // or 6 km straight walls continue through the islands.
        internal readonly struct Run
        {
            internal readonly float Left,Right;
            private readonly float west,east,width,flux;
            private readonly Vector2 westFlow,eastFlow;
            internal Run(float z,RidgeMap survey)
            {
                Left=ValleyTerrain.RiverToe(-1,z,survey);
                Right=ValleyTerrain.RiverToe(1,z,survey);
                west=Lip(-1,z,survey);
                east=Lip(1,z,survey);
                westFlow=ShoreCurrent(-1,z,survey);
                eastFlow=ShoreCurrent(1,z,survey);
                width=Mathf.Max(1,east-west);
                flux=Mathf.Max(.72f,ChannelFlux(width));
            }
            internal float LipSum => west+east;
            internal Vector4 Flow(float x)
            {
                float edge=Mathf.Min(x-west,east-x);
                float u=Mathf.Clamp01((x-west)/width);
                Vector2 flow=Vector2.LerpUnclamped(westFlow,eastFlow,u)*ChannelSpeed(flux,u,edge);
                return new Vector4(edge,flow.x,flow.y,0);
            }
        }

        // Existing wake and bed densities are independent of the survey
        // pitch. Partition their edge in order, putting one vertex on each
        // lattice station even when the cell count does not divide the strip.
        private static int Station(int cell,int cells,int across)=>cell*across/cells;
        private static float JoinX(int column,int across,int half)
        {
            const int pitch=RidgeMap.ReliefPitch;
            int cells=2*half/pitch;
            if(half<=0 || half%pitch!=0 || cells>across)
                throw new InvalidOperationException("Invalid surveyed wake span.");
            int cell=Math.Min(cells-1,((column+1)*cells-1)/across);
            int start=Station(cell,cells,across),end=Station(cell+1,cells,across);
            return ((cell*pitch-half)+pitch*(column-start)/(float)(end-start))*.001f;
        }

        private static Mesh Surface(int first,int last,RiverMirror.Footprint? water,RidgeMap? survey,int across=160)
        {
            bool ridge=survey!=null;
            float mouth=survey==null ? float.PositiveInfinity : (survey.MainY-survey.ShelfTop)*.001f;
            // Dense in the playable channel. Taper vertex motion to still
            // outer strips before the spacing increases at the perimeter.
            var bars=BarsFor(survey);
            if(last<=first || across<=0)
                throw new ArgumentOutOfRangeException(nameof(last),"Empty or reversed river section.");
            int stride = checked(across + 1);
            var points = new Vector3[checked((last - first + 1) * stride)];
            var current = new Vector4[points.Length];
            var indices = new int[checked((last - first) * across * 6)];
            int k = 0;
            for (int z = first; z <= last; z++)
            {
                float down = ridge ? RiverZ(z) : z == 0 ? -6200 : z == 642 ? 6200 : (z - 1) * .125f - 34;
                if (z == last) down = Mathf.Min(down, mouth);
                var run=survey==null ? default : new Run(down,survey);
                float left=ridge ? run.Left : -10;
                float right=ridge ? run.Right : 10;
                int offset = (z - first) * stride;
                for (int x = 0; x <= across; x++)
                {
                    int a = offset + x;
                    float cross = survey!=null && z==UpperRow
                        ? JoinX(x,across,survey.SouthOutletHalf) : Mathf.Lerp(left,right,(float)x/across);
                    points[a] = new Vector3(cross, ValleyFall.Water, down);
                    // UV0.x is shore distance in metres, yz is drift in m/s,
                    // w is standing turbulence. Keep the original vertex stride.
                    current[a]=ridge ? run.Flow(cross) : new Vector4(cross,10,0,0);
                    if (x == across || z == last) continue;
                    indices[k++] = a; indices[k++] = a + stride; indices[k++] = a + stride + 1;
                    indices[k++] = a; indices[k++] = a + stride + 1; indices[k++] = a + 1;
                }
                if(survey==null)continue;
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
                    float shift=.5f*(run.LipSum-Lip(-1,bar.z,survey)-Lip(1,bar.z,survey));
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
            if(survey!=null && last==UpperRow)
                TributarySurface(survey,stride,ref points,ref current,ref indices);
            return Upload(water,points,current,indices);
        }

        private static Mesh Upload(RiverMirror.Footprint? water,Vector3[] points,Vector4[] current,int[] indices)
        {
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
                var expansion = new Vector3(1,4,0);
                bounds.Expand(expansion);
                if (water != null)
                    for (int i=0;i<indices.Length;i+=3)
                        water.AddChannel(points[indices[i]],points[indices[i+1]],points[indices[i+2]],expansion);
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

        // One horizontal lattice across the entire valley. A cell is
        // always keyed by its south-west corner, even across X=0 and
        // bends returning through an already occupied survey column.
        private static void TributarySurface(RidgeMap map,int stride,ref Vector3[] points,
            ref Vector4[] current,ref int[] indices)
        {
            const int pitch=RidgeMap.ReliefPitch;
            int root=map.SouthOutletHalf,mouth=map.NorthOutletHalf;
            const int origin=RidgeLayout.OriginX, join=RidgeMap.DrainageStart;
            int front=map.MainY-map.ShelfTop;
            int final=(front-1)/pitch*pitch;
            var channels=map.Tributaries;
            var vertices=new Dictionary<(int x,int z),int>();
            var flow=new Dictionary<(int x,int z),Vector4>();
            var cells=new HashSet<(int x,int z)>();
            const float creek=-3, pond=-4;
            var order=new List<(int x,int z,float kind)>();
            int start=points.Length;
            int wake=start-stride;
            int sections=2*root/pitch;
            if(join%pitch!=0 || root%pitch!=0 || mouth%pitch!=0 || final<=join ||
                (root==0 ? stride!=0 : stride<=sections || wake<0))
                throw new InvalidOperationException("River wake does not meet surveyed channel.");
            for(int cell=0;root>0 && cell<=sections;cell++)
            {
                int x=cell*pitch-root;
                int index=wake+Station(cell,sections,stride-1);
                if(Mathf.RoundToInt(points[index].z*1000)!=join ||
                    Mathf.Abs(points[index].x-x*.001f)>.0005f)
                    throw new InvalidOperationException("Displaced river wake endpoint.");
                vertices.Add((x,join),index);
            }
            void Cover(int x,int z,float kind)
            {
                if(z>=front || z<join && x>=-root && x<root)return;
                if(cells.Add((x,z)))order.Add((x,z,kind));
            }
            for(int i=0;i<channels.Length;i++)
            {
                var span=channels[i];
                bool main=span.Group==RidgeMap.MainReach;
                bool still=span.Group>=RidgeMap.PondGroup;
                float kind=still ? pond : creek;
                int x=span.X-origin;
                if(x%pitch!=0)throw new InvalidOperationException("Off-grid drainage station.");
                int south=map.MainY-span.High,north=map.MainY-span.Low;
                float width=(north-south)*.001f;
                if(width<=0)continue;
                Vector2 run=Vector2.zero;
                if(!main && !still)
                {
                    var a=i>0 && channels[i-1].Group==span.Group ? channels[i-1] : span;
                    var b=i+1<channels.Length && channels[i+1].Group==span.Group ? channels[i+1] : span;
                    run=new Vector2(a.X-b.X,((b.High-a.High)+(b.Low-a.Low))*.5f).normalized;
                }
                int first=south/pitch*pitch;
                if(first<south)first+=pitch;
                if(main)first=Mathf.Max(first,join);
                for(int z=first;z<=north && z<front;z+=pitch)
                {
                    int y=map.MainY-z;
                    int depth=RidgeCoast.Water-map.Grade(span.X,y);
                    if(depth<=0)continue;
                    float edge=Mathf.Min(z-south,north-z)*.001f;
                    float speed=still ? 0 : ChannelSpeed(ChannelFlux(width),(z-south)/(float)(north-south),edge);
                    if(main)
                    {
                        // Successive columns of an S-bend need not be
                        // neighbours. Use the actual upstream backbone.
                        run=new Vector2(map.MainCourse(y+pitch)-map.MainCourse(y-pitch),-2*pitch).normalized;
                        speed=ChannelSpeed(ChannelFlux(width),.5f,depth*.001f);
                    }
                    var uv=new Vector4(depth*.001f,run.x*speed,run.y*speed,kind);
                    if(!flow.TryGetValue((x,z),out var old) || speed*speed>old.y*old.y+old.z*old.z)
                        flow[(x,z)]=uv;
                    Cover(x,z,kind); Cover(x-pitch,z,kind);
                    if(!main || z>join)
                    {
                        Cover(x,z-pitch,kind); Cover(x-pitch,z-pitch,kind);
                    }
                }
            }
            // Cut bays into the same surface as their tributaries. A
            // covered creek retains its actual flow. A newly drowned
            // shoulder needs only the four cells touching a wet vertex.
            // Keep the wake, side sheets and any dry relief unallocated.
            const int shore=RidgeMap.TidalJoin;
            int spine=map.SoundSpine;
            int limit=map.LandMargin/pitch*pitch;
            float offshore=map.Coast.Depth(origin,map.Coast.Top)*.001f;
            for(int z=shore;z<=RidgeMap.TidalHead;z+=pitch)
            for(int x=-limit+pitch;x<limit;x+=pitch)
            {
                if((spine!=0 && Math.Abs(x)<=spine) || map.Grade(origin+x,map.MainY-z)>RidgeCoast.Water)continue;
                Cover(x,z,-1); Cover(x-pitch,z,-1);
                if(z==shore)continue;
                Cover(x,z-pitch,-1); Cover(x-pitch,z-pitch,-1);
            }
            // Only open receiving sections join the two meshes. Include
            // endpoints at exactly zero depth and partial final pitches.
            for(int x=-root;x<root;x+=pitch)Cover(x,join,creek);
            for(int x=-mouth;x<mouth;x+=pitch)Cover(x,final,creek);
            var extra=new List<Vector3>();
            var fields=new List<Vector4>();
            int Vertex(int x,int z,float kind)
            {
                if(vertices.TryGetValue((x,z),out int found))return found;
                float px=z==front || z==shore ? x*.001f : x/1000f;
                int index=start+extra.Count;
                vertices.Add((x,z),index);
                extra.Add(new Vector3(px,ValleyFall.Water,z==front || z==shore ? z*.001f : z/1000f));
                if(z==shore || kind==-1 && !flow.ContainsKey((x,z)))
                    fields.Add(ValleySea.TidalFlow(map.Terrace(px,z*.001f),offshore));
                else if(mouth>0 && z==front && Mathf.Abs(x)<=mouth)
                {
                    var inlet=MouthSample(map,x);
                    fields.Add(new Vector4(inlet.x,inlet.y,inlet.z,-1));
                }
                else
                {
                    if(!flow.TryGetValue((x,z),out var uv))
                        uv=new Vector4((RidgeCoast.Water-map.Grade(origin+x,map.MainY-z))*.001f,0,0,kind);
                    fields.Add(uv);
                }
                return index;
            }
            var columns=ValleySea.MouthColumns(map);
            int k=indices.Length;
            // Each additional station in the two end sections splits
            // exactly one triangle. The opposite NW–SE diagonal stays put.
            int wakeColumns=root==0 ? 0 : sections+1;
            int mouthColumns=2*mouth/pitch+1;
            int extraTriangles=stride-wakeColumns+columns.Length-mouthColumns;
            Array.Resize(ref indices,checked(k+6*order.Count+3*extraTriangles));
            foreach(var (x,z,kind) in order)
            {
                int north=Mathf.Min(front,z+pitch);
                int a=Vertex(x,z,kind),b=Vertex(x,north,kind);
                int c=Vertex(x+pitch,north,kind),d=Vertex(x+pitch,z,kind);
                bool centre=x>=-root && x<root;
                if(centre && z==join)
                {
                    for(int p=a;p<d;p++)
                    { indices[k++]=p; indices[k++]=b; indices[k++]=p+1; }
                }
                else { indices[k++]=a; indices[k++]=b; indices[k++]=d; }
                if(north==front && x>=-mouth && x<mouth)
                {
                    int t=Array.BinarySearch(columns,x);
                    if(t<0)throw new InvalidOperationException("Missing survey column at the tidal handoff.");
                    while(++t<columns.Length && columns[t]<x+pitch)
                    {
                        int m=Vertex(columns[t],front,kind);
                        indices[k++]=b; indices[k++]=m; indices[k++]=d;
                        b=m;
                    }
                }
                indices[k++]=b; indices[k++]=c; indices[k++]=d;
            }
            if(k!=indices.Length)throw new InvalidOperationException("Incomplete river boundary.");
            Array.Resize(ref points,start+extra.Count);
            Array.Resize(ref current,start+fields.Count);
            extra.CopyTo(points,start);
            fields.CopyTo(current,start);
        }

        internal static ValleyMesh Bottom(RidgeMap? survey)
        {
            // The standalone rescue drill has its own straight channel.
            bool ridge=survey!=null;
            bool free=survey?.FreePlacement==true;
            var bed = new ValleyMesh { SmoothSharedVertices = ridge };
            if(survey?.SouthOutletHalf==0)return bed;
            int columns = ridge ? 80 : 40;
            int stride = columns + 1;
            int end=ridge ? 163+2*(SurveyJoin+76) : 202;
            int start=ridge ? 1 : 0;
            for (int z = start; z <= end; z++)
            {
                float down = z == 0 ? -6200 : z == end ? 6200 : (z - 1) * .5f - 42;
                if (ridge && z != end)
                    down = z < 163 ? -ValleyTerrain.DivideReach + (z - 1) * 2 : -76 + (z - 163) * .5f;
                if(survey!=null && z==end)
                {
                    // The river bed ends at the actual survey vertices.
                    const int pitch=RidgeMap.ReliefPitch;
                    int half=survey.SouthOutletHalf,cells=2*half/pitch;
                    if(half<=0 || half%pitch!=0 || cells>columns)
                        throw new InvalidOperationException("Wake bed misses the survey pitch.");
                    int previous=-1;
                    for(int x=-half;x<=half;x+=pitch)
                    {
                        int h=survey.Grade(RidgeLayout.OriginX+x,survey.MainY-RidgeMap.DrainageStart);
                        int next=bed.Add(new Vector3(x/1000f,h*.001f,SurveyJoin),Vector3.up,new Color32(111,145,139,0));
                        if(previous>=0)
                        {
                            int cell=(x+half)/pitch;
                            int first=(z-start-1)*stride+Station(cell-1,cells,columns);
                            int last=(z-start-1)*stride+Station(cell,cells,columns);
                            for(int p=first;p<last;p++)bed.Face(p,previous,p+1);
                            bed.Face(previous,next,last);
                        }
                        previous=next;
                    }
                    break;
                }
                float left = ridge ? ValleyTerrain.RiverToe(-1,down,survey) : -10;
                float right = ridge ? ValleyTerrain.RiverToe(1,down,survey) : 10;
                float westLip = survey!=null ? Lip(-1,down,survey) : left;
                float eastLip = survey!=null ? Lip(1,down,survey) : right;
                float west=ValleyFall.Water-ForkFloor(survey,-1,down);
                float east=ValleyFall.Water-ForkFloor(survey,1,down);
                for (int x = 0; x <= columns; x++)
                {
                    float cross = x * .5f - 10;
                    float bankX = Mathf.Lerp(left, right, (float)x / columns);
                    float depth = ridge ? RidgeBanks.Depth(bankX, down, westLip, eastLip,free) :
                        .32f + 3.26f * (1 - Mathf.SmoothStep(0, 1, Mathf.Abs(cross) * .104f))
                        + .58f * Mathf.PerlinNoise(cross * .36f + 27, down * .29f + 72);
                    if(west>0)depth=Mathf.Max(depth,west*(1-Mathf.SmoothStep(0,1,(bankX-westLip)/3)));
                    if(east>0)depth=Mathf.Max(depth,east*(1-Mathf.SmoothStep(0,1,(eastLip-bankX)/3)));
                    Color32 bedrock = new Color32(111,145,139,0);
                    if (ridge)
                        bedrock = Color32.Lerp(new Color32(223, 189, 129, 0), bedrock, Mathf.Clamp01(depth * .58f));
                    float level=ValleyFall.Water-depth;
                    if(survey!=null && down<Outlet)
                        level=ValleyTerrain.BlendHeight(level,ValleyTerrain.SouthernSound(survey,bankX,down,0),
                            ValleyTerrain.OutletSpread(down));
                    int now = bed.Add(new Vector3(bankX,level,down), Vector3.up, bedrock);
                    if (z > start && x > 0) bed.Face(now - stride - 1, now - 1, now, now - stride);
                }
            }
            return bed;
        }
    }
}
