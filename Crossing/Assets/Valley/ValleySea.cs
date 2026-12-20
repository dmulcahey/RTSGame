#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // CU-N01, FS-N01. A continuous sounding of the public basin. The current,
    // light and mirror belong to ValleyRiver. No berths, stocks or craft enter
    // this mesh. Its lifetime is the same as the surveyed bed in northTiles.
    internal static class ValleySea
    {
        private static readonly int Estuary = Shader.PropertyToID("_Estuary");
        private const int Offshore = 6200000;
        private const int Step = 3000;
        private const float MirrorMargin = 140;
        private const float WindX = .32f;
        internal static readonly Vector2 Bearing = new Vector2(WindX, 1).normalized;

        internal static Bounds MirrorBounds(RidgeMap map, RidgeCoast coast)
        {
            var box = new Bounds();
            box.SetMinMax(new Vector3((coast.Left - RidgeLayout.OriginX) * .001f - MirrorMargin,
                    ValleyFall.Water - 1, (map.MainY - coast.Bottom) * .001f),
                new Vector3((coast.Right - RidgeLayout.OriginX) * .001f + MirrorMargin,
                    ValleyFall.Water + 1, (map.MainY - coast.Top) * .001f + MirrorMargin));
            return box;
        }

        // Surface geometry stops at the lip even for the Lit comparison.
        // Hand the same station and mixing distance to the shared shader.
        internal static void Cut(Material river, RidgeMap? map)
        {
            river.SetVector(Estuary, map?.Coast is { } coast
                ? new Vector4((map.MainY - coast.ShelfTop) * .001f, 1000f / RidgeCoast.Slope, Bearing.x, Bearing.y)
                : Vector4.zero);
        }

        // One common lattice in absolute survey mm for the wet surface,
        // submerged bed and land. Keep even millimetre-wide side returns.
        internal static (int[] X, int[] Y) Grid(RidgeCoast coast)
        {
            var xs = new SortedSet<int> { coast.Left, RidgeLayout.OriginX, coast.Right };
            var ys = new SortedSet<int> { coast.Top, coast.ShelfTop - RidgeCoast.Slope, coast.ShelfTop, coast.Bottom };
            if (coast.Bottom>coast.ShelfTop)
            {
                foreach (int side in new[]{-1,1})
                {
                    xs.Add(RidgeLayout.OriginX + side*coast.SideStart);
                    xs.Add(RidgeLayout.OriginX + side*coast.SideEnd);
                }
                ys.Add(RidgeLayout.MinY);
                ys.Add(RidgeLayout.SouthY-RidgeMap.ShelfEntry);
            }
            static void Mark(SortedSet<int> lines, int value, int first, int last)
            {
                lines.Add(value);
                if (value - RidgeCoast.Draft > first) lines.Add(value - RidgeCoast.Draft);
                if (value + RidgeCoast.Draft < last) lines.Add(value + RidgeCoast.Draft);
            }
            foreach (var b in coast.Land)
            {
                Mark(xs, b.L, coast.Left, coast.Right);
                Mark(xs, b.R, coast.Left, coast.Right);
                Mark(ys, b.T, coast.Top, coast.Bottom);
                Mark(ys, b.B, coast.Top, coast.Bottom);
            }
            static int[] Refine(SortedSet<int> lines)
            {
                var result = new List<int>();
                int previous = lines.Min;
                foreach (int p in lines)
                {
                    int parts = (p - previous + Step - 1) / Step;
                    for (int j = 1; j < parts; j++) result.Add(previous + (p - previous) * j / parts);
                    result.Add(p);
                    previous = p;
                }
                return result.ToArray();
            }
            return (Refine(xs), Refine(ys));
        }

        internal static bool LandCell(RidgeCoast coast, int x0, int y0, int x1, int y1)
        {
            foreach (var b in coast.Land)
                if (x0 >= b.L && y0 >= b.T && x1 <= b.R && y1 <= b.B) return true;
            return false;
        }

        // Bed and water share the public sounding in survey mm. Along the
        // scenic return outside either bank, continue the last surveyed
        // profile. The visible flanks stop before the deep offshore mesh.
        internal static int Sounding(RidgeCoast coast, int x, int y) =>
            coast.Depth(Mathf.Clamp(x, coast.Left, coast.Right), Mathf.Max(y, coast.Top));

        // One strike crosses the dry beach, cut and drowned terrace. Wash
        // fine material into long curved tongues between the harder beds.
        internal static float Sediment(float x, float z)
        {
            float u = .83f*x + .56f*z, v = .83f*z - .56f*x;
            float bend = Mathf.PerlinNoise(41 + u*.022f, 39 + v*.034f);
            float seam = Mathf.PerlinNoise(21 + u*.048f, 73 + v*.089f + bend);
            return Mathf.SmoothStep(0, 1, (.68f*bend + .32f*seam - .29f)*2.45f);
        }

        // Integrate the public land area around each station. A straight
        // beach covers half the window, a point one quarter and a cove
        // three quarters. Contours turn through the corners independently
        // of how many boxes make up an island. The survey stays exact.
        internal struct Shoal
        {
            internal const int Radius = 27000;
            internal int Reach;
            internal float Cover, Sand;
            internal float Gap => (Radius - Reach)*.001f;
            private float Weight => Mathf.SmoothStep(0, 1, Reach / 8500f);
            internal Color32 Deposit => new Color(Sand, Cover, Weight, 0);

            internal float Depth(int sounding)
            {
                float depth = sounding*.001f;
                if (Reach == 0 || depth <= RidgeCoast.Draft*.001f) return depth;
                // Preserve the surveyed toe and a full vessel draft under
                // the whole shelf. Open a trough behind a recurved outer
                // bar, then run its ends out into the original deep bed.
                float d = (.5f-Cover)*(Radius*.004f/3) + 5.4f - 12.8f*Sand;
                float fall = Mathf.SmoothStep(0, 1, (d+1.5f)/18);
                float ridge = Mathf.SmoothStep(0, 1, 1-Mathf.Abs(d-8.1f)/4.4f);
                float deposit = RidgeCoast.Draft*.001f + .32f + .48f*(1-Sand)
                    + 5.4f*fall - ridge*(1.54f+1.13f*Sand);
                float lift = Mathf.SmoothStep(0, 1, (Gap-RidgeCoast.Draft*.001f)/2.6f);
                return Mathf.Lerp(depth, Mathf.Clamp(deposit, RidgeCoast.Draft*.001f+.24f, depth+1), Weight*lift);
            }
        }

        // Visit only strips around actual ShoreEdges. Do not include the
        // river walls, internal parcel seams or ends of the shipping chart.
        internal static Shoal[,] Shoals(RidgeCoast coast, int[] xs, int[] ys, int mainY)
        {
            const int radius = Shoal.Radius;
            var band = new Shoal[xs.Length,ys.Length];
            static int First(int[] axis, int p)
            {
                int i = Array.BinarySearch(axis, p);
                return i < 0 ? ~i : i;
            }
            static float Integral(int offset) => Mathf.SmoothStep(0, 1, .5f + offset*(.5f/Shoal.Radius));
            foreach (var edge in coast.Shores)
            {
                int ex = edge.X - edge.DY*edge.Length, ey = edge.Y + edge.DX*edge.Length;
                int l = Math.Min(edge.X,ex), r = Math.Max(edge.X,ex);
                int t = Math.Min(edge.Y,ey), b = Math.Max(edge.Y,ey);
                int first = First(ys,t-radius);
                for (int i = First(xs,l-radius); i < xs.Length && xs[i] < r+radius; i++)
                for (int j = first; j < ys.Length && ys[j] < b+radius; j++)
                {
                    int x = xs[i], y = ys[j];
                    int gap = Math.Max(Math.Max(l-x,x-r), Math.Max(t-y,y-b));
                    ref var s = ref band[i,j];
                    if (radius-gap <= s.Reach) continue;
                    bool fresh = s.Reach == 0;
                    s.Reach = radius-gap;
                    if (!fresh) continue;
                    s.Sand = Sediment((x-RidgeLayout.OriginX)*.001f, (mainY-y)*.001f);
                    foreach (var box in coast.Land)
                    {
                        if (box.R <= x-radius || box.L >= x+radius || box.B <= y-radius || box.T >= y+radius)
                            continue;
                        s.Cover += (Integral(box.R-x) - Integral(box.L-x))
                                 * (Integral(box.B-y) - Integral(box.T-y));
                    }
                    s.Cover = Mathf.Clamp01(s.Cover);
                }
            }
            return band;
        }

        // Distance to upwind land in the public survey. Three bearings soften
        // the boundary of a headland's lee. No camera-dependent wave switches.
        private static float Fetch(RidgeCoast coast, int x, int y, float windX)
        {
            const float open = 52000;
            float nearest = open;
            foreach (var b in coast.Land)
            {
                float end = Mathf.Min(y - b.T, (b.R - x) / windX);
                if (end <= 0) continue;
                float begin = Mathf.Max(y - b.B, (b.L - x) / windX);
                if (begin < end && begin < nearest) nearest = Mathf.Max(0, begin);
            }
            return Mathf.SmoothStep(0, 1, nearest / open);
        }

        internal static Transform Build(Transform parent, RidgeMap map, Material river)
        {
            RidgeCoast coast = map.Coast ?? throw new ArgumentException("Sea requires a coastal survey.");
            const int origin = RidgeLayout.OriginX;
            int top = coast.ShelfTop;
            int station = map.MainY - top;
            var (xx, yy) = Grid(coast);
            var xs = new List<int>(xx.Length + 18) { -Offshore };
            var zs = new List<int>(yy.Length + 8);
            for (int d = 256000; d >= 4000; d /= 2) xs.Add(coast.Left - origin - d);
            foreach (int x in xx) xs.Add(x - origin);
            // Extend into the distant buttresses behind the rear coves.
            // Keep the original grid and current along the centre inlet.
            if (map.Flanks)
                for (int d = 80000; d>0; d-=4000) zs.Add(top - coast.Bottom - d);
            for (int i = yy.Length - 1; i >= 0; i--) zs.Add(top - yy[i]);
            for (int d = 4000; d <= 256000; d *= 2)
            {
                xs.Add(coast.Right - origin + d);
                zs.Add(top - coast.Top + d);
            }
            xs.Add(Offshore);
            zs.Add(Offshore);
            // Retain the exact survey grid. Outside it the submerged return
            // ends at the last dry flank, between the spaced ocean columns.
            void AddFlank(int offset)
            {
                if (origin + offset >= coast.Left && origin + offset <= coast.Right) return;
                int index = xs.BinarySearch(offset);
                if (index < 0) xs.Insert(~index, offset);
            }
            AddFlank(-ValleyTerrain.EstuaryFlank);
            AddFlank(ValleyTerrain.EstuaryFlank);
            var band = Shoals(coast, xx, yy, map.MainY);
            int firstX = xs.BinarySearch(xx[0] - origin);
            int lastZ = zs.BinarySearch(top - yy[0]);
            float offshoreDepth = coast.Depth(origin, coast.Top) * .001f;
            int width = xs.Count;
            var positions = new Vector3[width * zs.Count];
            var current = new Vector4[positions.Length];
            var indices = new List<int>((width - 1) * (zs.Count - 1) * 6);
            for (int col = 0; col < width; col++)
            {
                int x = xs[col] + origin;
                float worldX = xs[col] * .001f;
                Vector3 inlet = RiverBanks.MouthSample(worldX, station * .001f);
                for (int row = 0; row < zs.Count; row++)
                {
                    int y = top - zs[row];
                    int index = row * width + col;
                    positions[index] = new Vector3(worldX, RidgeCoast.Water * .001f,
                        (station + zs[row]) * .001f);
                    bool outside = x < coast.Left || x > coast.Right || y < coast.Top || y>coast.Bottom;
                    bool offshore = outside && (map.Flanks || y < coast.Top || Math.Abs(xs[col]) > ValleyTerrain.EstuaryFlank);
                    float depth = offshore ? offshoreDepth
                        : band[Mathf.Clamp(col-firstX,0,xx.Length-1),lastZ-row].Depth(Sounding(coast,x,y));
                    float exposure = offshore ? 1 : .25f * Fetch(coast, x, y, WindX - .26f)
                                   + .50f * Fetch(coast, x, y, WindX)
                                   + .25f * Fetch(coast, x, y, WindX + .30f);
                    float drift = .046f + .19f * exposure;
                    float mix = outside || map.Flanks && Math.Abs(xs[col])>=coast.SideStart ? 1
                        : Mathf.SmoothStep(0, 1, zs[row] / (float)RidgeCoast.Slope);
                    Vector3 flow = Vector3.Lerp(inlet, new Vector3(depth, -WindX * drift, -drift), mix);
                    // Negative w identifies the sea. The river uses >=0
                    // standing turbulence. xyz keep its depth/velocity units.
                    current[index] = new Vector4(flow.x, flow.y, flow.z, -1 - exposure);
                    if (row == 0 || col == 0) continue;
                    // A grid line at every survey edge makes each cell
                    // entirely land or water. Keep only wet cell interiors.
                    if (map.Flanks && y>=top && xs[col]<=coast.SideStart && xs[col-1]>=-coast.SideStart) continue;
                    if (LandCell(coast,origin + xs[col - 1],y,x,top - zs[row - 1])) continue;
                    int a = index - width - 1;
                    indices.Add(a); indices.Add(index - 1); indices.Add(index);
                    indices.Add(a); indices.Add(index); indices.Add(a + 1);
                }
            }
            var mesh = new Mesh { name = "Estuary", indexFormat = positions.Length > ushort.MaxValue
                ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.vertices = positions;
            mesh.SetUVs(0, current);
            mesh.SetTriangles(indices, 0);
            if (RiverMirror.Lit) mesh.RecalculateNormals();
            Bounds bounds = mesh.bounds;
            bounds.Expand(new Vector3(0, 1, 0));
            mesh.bounds = bounds;
            mesh.UploadMeshData(true);
            var water = new GameObject(mesh.name) { layer = 4 };
            water.transform.SetParent(parent, false);
            water.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = water.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.sharedMaterial = river;
            return water.transform;
        }
    }
}
