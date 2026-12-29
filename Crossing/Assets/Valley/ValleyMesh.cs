#nullable enable
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Geometry is baked into a handful of static draw calls. The moving span has
    // one mesh per independent section, with a pivot at each section's center.
    internal sealed partial class ValleyMesh
    {
        // Rigid or skinned objects sharing this batch's local pivot have
        // independent meshes. Create them after the batch transform exists.
        private System.Action<Transform,Material>? placements;
        internal List<(string,Matrix4x4)>? Plants { get; private set; }
        internal void AddStand(string key, Matrix4x4 pose) => (Plants ??= new()).Add((key,pose));
        internal bool HasFaces => indices.Count != 0;
        internal void AddPlacement(System.Action<Transform,Material> place) => placements += place;

        internal void PlaceChildren(Transform parent, Material material)
        {
            placements?.Invoke(parent,material);
            placements = null;
        }

        private readonly List<Vector3> positions = new List<Vector3>();
        private readonly List<Vector3> normals = new List<Vector3>();
        private readonly List<Color32> paints = new List<Color32>();
        private readonly List<Vector4> edgeDistances = new List<Vector4>();
        // Only local terrain joins follow grade. Move rigid foliage by the
        // height of its root, preserving the existing shared meshes and LOD.
        internal void ConformToShelf(RidgeMap map)
        {
            for(int i=0;i<positions.Count;i++)
            {
                var point=positions[i];
                point.y+=map.Terrace(point.x,point.z);
                positions[i]=point;
            }
            if (Plants==null) return;
            for(int i=0;i<Plants.Count;i++)
            {
                var (key,pose)=Plants[i];
                pose.m13+=map.Terrace(pose.m03,pose.m23);
                Plants[i]=(key,pose);
            }
        }
        private readonly List<int> indices = new List<int>();
        // The public shoreline is a single ordered draw, not a single giant
        // managed allocation. A terrain block holds 704 KiB at the native
        // 44-byte stride. Previously each growing channel doubled separately.
        internal sealed class Blocks<T> where T:struct
        {
            internal const int Width=1<<14;
            private readonly List<T[]> blocks=new();
            internal int Count { get; private set; }
            internal int Largest => blocks.Count==0 ? 0 : Width;
            internal T this[int i]
            {
                get => (uint)i<(uint)Count ? blocks[i/Width][i%Width] : throw new System.IndexOutOfRangeException();
                set => blocks[i/Width][i%Width]=value;
            }
            internal void Add(T value)
            {
                int at=Count;
                if(at/Width==blocks.Count)blocks.Add(new T[Width]);
                this[at]=value;
                Count=checked(at+1);
            }
            internal void Clear()=>Count=0;

            // Transfer only backing arrays. An earlier builder can no longer
            // read them and the replacement cannot read past its own writes.
            internal void TakePages(Blocks<T> retired)
            {
                if(blocks.Count!=0 || retired.Count==0)
                    throw new System.InvalidOperationException("Expected one complete survey page transfer.");
                blocks.AddRange(retired.blocks);
                retired.blocks.Clear();
                retired.Clear();
            }

            internal void TrimPages()
            {
                int used=Count==0 ? 0 : (Count-1)/Width+1;
                if(blocks.Count>used)blocks.RemoveRange(used,blocks.Count-used);
            }
        }

        // A dock clip reads the immutable source vertices and stores just
        // the new intersections. A merged bank reads its dry picker last.
        private sealed class Survey
        {
            internal readonly Blocks<SurfaceVertex> Points=new();
            internal readonly Blocks<int> Faces=new();
            internal readonly ValleyMesh? Source;
            internal readonly int Prefix;
            internal Survey(ValleyMesh? source)
            {
                Source=source;
                Prefix=source?.VertexCount ?? 0;
            }
        }

        private readonly Survey? survey;
        private ValleyMesh? dryTail;
        internal ValleyMesh() { }
        private ValleyMesh(ValleyMesh? source) => survey=new Survey(source);
        internal static ValleyMesh SurveySurface()=>new ValleyMesh(null);

        // The only retained CPU shore is the original, unclipped tidal bank.
        // Its native meshes and picker have independent storage. Move pages
        // once, between successive surveys, without reusing plants or cuts.
        internal static (ValleyMesh Dry,ValleyMesh Strand) BeginTidalBank(ValleyMesh? retired)
        {
            var dry=SurveySurface();
            var strand=SurveySurface();
            if(retired!=null)
            {
                static bool Full(Survey? part) => part is { Source:null } &&
                    part.Points.Count>0 && part.Faces.Count>0;
                if(retired.dryTail is not { } tail || !Full(tail.survey) || !Full(retired.survey))
                    throw new System.InvalidOperationException("Missing or previously retired shore pages.");
                static void Move(Survey from,Survey to)
                {
                    to.Points.TakePages(from.Points);
                    to.Faces.TakePages(from.Faces);
                }
                Move(tail.survey!,dry.survey!);
                Move(retired.survey!,strand.survey!);
                retired.dryTail=null;
            }
            return (dry,strand);
        }
        private int BaseCount => survey==null ? positions.Count : checked(survey.Prefix+survey.Points.Count);
        private int ElementCount => survey?.Faces.Count ?? indices.Count;
        internal int VertexCount => checked(BaseCount+(dryTail?.VertexCount ?? 0));
        internal int IndexCount => checked(ElementCount+(dryTail?.IndexCount ?? 0));
        internal int LargestVertexPage => System.Math.Max(survey?.Points.Largest ?? positions.Capacity,
            dryTail?.LargestVertexPage ?? survey?.Source?.LargestVertexPage ?? 0);
        internal int LargestIndexPage => System.Math.Max(survey?.Faces.Largest ?? indices.Capacity,
            dryTail?.LargestIndexPage ?? 0);

        private SurfaceVertex ReadVertex(int i)
        {
            if(dryTail!=null && i>=BaseCount)return dryTail.ReadVertex(i-BaseCount);
            if(survey==null)return new SurfaceVertex
                {Position=positions[i],Normal=normals[i],Paint=paints[i],Edges=edgeDistances[i]};
            return i<survey.Prefix ? survey.Source!.ReadVertex(i) : survey.Points[i-survey.Prefix];
        }

        private void PaintStone(int i,SurfaceVertex vertex)
        {
            if(survey==null)paints[i]=vertex.Paint;
            else survey.Points[i]=vertex;
        }

        // Inland laminae have one authored normal, paint and three unique
        // vertices per triangle. They never straddle pages or own a picker.
        // The synchronous consumer must finish uploading or inspecting the
        // borrowed mesh before returning. Only the backing storage is reused.
        internal sealed class InlandPages
        {
            private readonly ValleyMesh page=new();
            private readonly System.Action<ValleyMesh> consume;

            internal InlandPages(System.Action<ValleyMesh> consume)
            {
                this.consume=consume ?? throw new System.ArgumentNullException(nameof(consume));
                page.positions.Capacity=page.normals.Capacity=page.paints.Capacity=
                    page.edgeDistances.Capacity=page.indices.Capacity=ushort.MaxValue;
            }

            internal ValleyMesh BeginTriangle()
            {
                if(page.VertexCount>ushort.MaxValue-3) Flush();
                return page;
            }

            internal void Flush()
            {
                int count=page.VertexCount;
                if(count==0 && page.IndexCount==0)return;
                try
                {
                    if(count>ushort.MaxValue || count%3!=0 || page.IndexCount!=count ||
                        page.normals.Count!=count || page.edgeDistances.Count!=count || page.paints.Count!=count)
                        throw new System.InvalidOperationException("Incomplete inland rock triangle.");
                    for(int i=0;i<count;i++)
                        if(page.indices[i]!=i)
                            throw new System.InvalidOperationException("Inland rock faces must use consecutive local vertices.");
                    consume(page);
                }
                finally
                {
                    page.positions.Clear();
                    page.normals.Clear();
                    page.paints.Clear();
                    page.edgeDistances.Clear();
                    page.indices.Clear();
                    page.swatches.Clear();
                }
            }
        }

        // Distant terrain shares grid vertices and takes Unity's smoothed
        // normals. All other batches retain their authored edge normals.
        public bool SmoothSharedVertices { get; set; }

        // The high byte is the self-lit fraction, RGB is sRGB at authoring time.
        // Field works reserve 1 for cast concrete and Ridge reserves 2 for wet paving.
        private readonly Dictionary<uint, Color32> swatches = new Dictionary<uint, Color32>();

        private Color32 Swatch(uint paint)
        {
            if (!swatches.TryGetValue(paint, out Color32 tint))
            {
                Color value = new Color32((byte)(paint >> 16), (byte)(paint >> 8),
                                          (byte)paint, (byte)(paint >> 24));
                tint = value.linear;
                swatches.Add(paint, tint);
            }
            return tint;
        }

        private int Vertex(Vector3 point, Vector3 normal, uint paint, Vector4 edges = default)
            => Add(point, normal, Swatch(paint), edges);

        public int Add(Vector3 point, Vector3 normal, Color32 tint, Vector4 edges = default)
        {
            if(dryTail!=null)throw new System.InvalidOperationException("Tidal bank is already assembled.");
            if(survey!=null)
            {
                int at=BaseCount;
                survey.Points.Add(new SurfaceVertex{Position=point,Normal=normal,Paint=tint,Edges=edges});
                return at;
            }
            int index = positions.Count;
            positions.Add(point);
            normals.Add(normal);
            paints.Add(tint);
            edgeDistances.Add(edges);
            return index;
        }

        public void Face(int a, int b, int c)
        {
            if(dryTail!=null)throw new System.InvalidOperationException("Tidal bank is already assembled.");
            if(survey!=null)
            {
                survey.Faces.Add(a);survey.Faces.Add(b);survey.Faces.Add(c);
                return;
            }
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        public void Face(int a, int b, int c, int d)
        {
            Face(a, b, c);
            Face(a, c, d);
        }

        // Only for a rectangular footprint on an analytic slope. Its
        // diagonals have equal horizontal length, so the smaller rise is
        // the shorter chord. Inland survey triangles have a fixed split.
        internal void SlopeFace(int a,int b,int c,int d)
        {
            float Height(int i)=>survey==null ? positions[i].y : ReadVertex(i).Position.y;
            if (Mathf.Abs(Height(a)-Height(c))>Mathf.Abs(Height(b)-Height(d)))
                Face(b,c,d,a);
            else Face(a,b,c,d);
        }

        // Wind-pinned grass with a soft gradient through the blade. Average
        // normal and tint across a tuft to avoid single-pixel specular flecks.
        public void Blade(Vector3 root, Vector3 mid, Vector3 halfWidth, Vector3 tip,
                          uint shadow, uint sun, float sway = 1)
        {
            Vector3 radial = (tip - root).normalized;
            Vector3 n = Vector3.Lerp(Vector3.up, radial, .46f).normalized;
            Vector4 hinge = new Vector4(.48f * sway, 0, 0, 0);
            Color32 shade = Swatch(shadow);
            Color32 light = Swatch(sun);
            Color32 edge = Color32.Lerp(shade, light, .48f);
            int a = Add(root, n, shade);
            int b = Add(mid - halfWidth, n, edge, hinge);
            int c = Add(tip, n, light, new Vector4(sway, 0, 0, 0));
            int d = Add(mid + halfWidth, n, edge, hinge);
            Face(a, b, c, d);
            Face(a, d, c, b);
        }

        // One closed, lobed mass of needles. Ten shared vertices carry a
        // convex normal field across the folds. Lower branches stay dark.
        public void Bough(Vector3 root, Vector3 reach, Vector3 side, float sag,
                          uint deep, uint fresh, float wind, float asymmetry)
        {
            Vector3 shoulder = root + reach * .43f;
            Vector3 up = Vector3.up;
            float loft = reach.magnitude * .145f;
            Color32 shade = Swatch(deep);
            Color32 lit = Swatch(fresh);
            Color32 half = Color32.Lerp(shade, lit, .47f);
            int top = Add(shoulder + up * (loft - sag * .17f), up, half, new Vector4(.16f * wind, 0, 0, 0));
            int below = Add(shoulder - up * (loft + sag * .8f), reach.normalized, shade,
                            new Vector4(.19f * wind, 0, 0, 0));
            void Fringe(float u, float v, float drop, float brightness)
            {
                Vector3 p = root + reach * u + side * v - up * (drop * sag);
                Vector3 normal = (p - shoulder + up * (loft * 1.24f + drop * sag * .75f)).normalized;
                int vertex = Add(p, normal, Color32.Lerp(shade, lit, brightness),
                                 new Vector4(wind * (u + Mathf.Abs(v) * .19f), 0, 0, 0));
                if (vertex == below + 1) return;
                Face(top, vertex, vertex - 1);
                Face(below, vertex - 1, vertex);
            }
            // Along the perimeter from trunk to the low ends of the sprays.
            Fringe(0, 0, 0, 0);
            Fringe(.28f, -.91f, 1.06f + asymmetry, .61f);
            Fringe(.53f + asymmetry, -.5f, .69f, .22f);
            Fringe(.91f, -.74f + asymmetry, 1.39f, .74f);
            Fringe(1.1f, .07f + asymmetry, 1, .96f);
            Fringe(.78f + asymmetry, .67f, 1.28f - asymmetry, .58f);
            Fringe(.44f, .46f + asymmetry, .58f, .28f);
            Fringe(.32f, 1.04f, .93f + asymmetry, .7f);
            Face(top, below + 1, below + 8);
            Face(below, below + 8, below + 1);
        }

        public void Triangle(Vector3 a, Vector3 b, Vector3 c, uint paint)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
            int start = VertexCount;
            Vertex(a, normal, paint);
            Vertex(b, normal, paint);
            Vertex(c, normal, paint);
            this.Face(start,start+1,start+2);
        }

        public void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, uint paint)
        {
            Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
            int start = VertexCount;
            Vertex(a, normal, paint);
            Vertex(b, normal, paint);
            Vertex(c, normal, paint);
            Vertex(d, normal, paint);
            this.Face(start,start+1,start+2);
            this.Face(start,start+2,start+3);
        }

        public void Box(float x, float y, float z, float width, float height, float depth,
                        uint paint, float yaw = 0)
        {
            Prism(new Vector3(x, y, z), new Vector3(width, height, depth), paint,
                  Quaternion.Euler(0, yaw, 0));
        }

        public void Beam(Vector3 a, Vector3 b, float width, float height, uint paint)
        {
            Vector3 direction = b - a;
            Vector3 up = Mathf.Abs(direction.normalized.y) > .999f ? Vector3.forward : Vector3.up;
            Prism((a + b) * .5f, new Vector3(width, height, direction.magnitude),
                  paint, Quaternion.LookRotation(direction, up));
        }

        public void Prism(Vector3 center, Vector3 size, uint paint, Quaternion rotation)
        {
            Vector3 right = rotation * new Vector3(size.x * .5f, 0, 0);
            Vector3 up = rotation * new Vector3(0, size.y * .5f, 0);
            Vector3 forward = rotation * new Vector3(0, 0, size.z * .5f);
            void Face(Vector3 offset, Vector3 u, Vector3 v)
            {
                Vector3 p = center + offset;
                // Per-face metric coordinates let the shader reveal abraded
                // enamel on panel edges without tessellating every small bevel.
                float w = u.magnitude * 2, h = v.magnitude * 2;
                int start = VertexCount;
                Vector3 n = offset.normalized;
                Vertex(p - u - v, n, paint, new Vector4(0, 0, w, h));
                Vertex(p + u - v, n, paint, new Vector4(w, 0, 0, h));
                Vertex(p + u + v, n, paint, new Vector4(w, h, 0, 0));
                Vertex(p - u + v, n, paint, new Vector4(0, h, w, 0));
                this.Face(start,start+1,start+2);
                this.Face(start,start+2,start+3);
            }
            Face(right, up, forward);
            Face(-right, forward, up);
            Face(up, forward, right);
            Face(-up, right, forward);
            Face(forward, right, up);
            Face(-forward, up, right);
        }

        public static Vector3 Radial(float angle) => new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle));

        // Round service runs, lathed couplings, tree trunks and stays. The
        // tube sides share normals. End caps have their own planar normals.
        public void Pipe(Vector3 start, Vector3 end, float radius, uint paint, int sides = 8,
                         float taper = 1, bool caps = true)
        {
            Vector3 axis = (end - start).normalized;
            Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) > .94f ? Vector3.forward : Vector3.up).normalized;
            Vector3 v = Vector3.Cross(axis, u);
            Vector3 slope = axis * (radius * (1 - taper) / Mathf.Max(.001f, (end - start).magnitude));
            int head = VertexCount;
            if (caps)
            {
                Vertex(start, -axis, paint);
                Vertex(end, axis, paint);
            }
            int first = VertexCount;
            int stride = caps ? 4 : 2;
            for (int i = 0; i < sides; i++)
            {
                float angle = i * 2 * Mathf.PI / sides;
                Vector3 radial = u * Mathf.Cos(angle) + v * Mathf.Sin(angle);
                Vector3 n = (radial + slope).normalized;
                Vector3 a = start + radial * radius;
                Vector3 b = end + radial * (radius * taper);
                int current = Vertex(a, n, paint);
                Vertex(b, n, paint);
                int next = first + ((i + 1) % sides) * stride;
                Face(current, next, next + 1, current + 1);
                if (!caps) continue;
                Vertex(a, -axis, paint);
                Vertex(b, axis, paint);
                Face(head, next + 2, current + 2);
                Face(head + 1, current + 3, next + 3);
            }
        }

        public void Cable(Vector3 a, Vector3 b, float sag, float radius, uint paint, int joints = 5)
        {
            Vector3 prior = a;
            for (int i = 1; i <= joints; i++)
            {
                float t = (float)i / joints;
                Vector3 p = Vector3.Lerp(a, b, t) - Vector3.up * (4 * t * (1 - t) * sag);
                Pipe(prior, p, radius, paint, 5, 1, false);
                prior = p;
            }
        }

        // Cast housings have clipped corners and real chamfers on the upper
        // rim, so edge highlights stay attached as the camera moves.
        public void Housing(Vector3 center, Vector3 size, float cut, float bevel, uint paint, float yaw = 0)
        {
            Quaternion turn = Quaternion.Euler(0, yaw, 0);
            Vector3 height = Vector3.up * (size.y * .5f);
            float w = size.x * .5f, d = size.z * .5f;
            cut = Mathf.Min(cut, Mathf.Min(w, d) * .95f);
            bevel = Mathf.Min(bevel, Mathf.Min(cut * .67f, size.y * .75f));
            Vector3 Corner(int i, float offset)
            {
                float x = w - offset, z = d - offset, trim = cut - offset * .59f;
                float signX = i == 0 || i == 1 || i == 6 || i == 7 ? 1 : -1;
                float signZ = i < 4 ? 1 : -1;
                bool alongX = i == 0 || i == 3 || i == 4 || i == 7;
                return center + turn * new Vector3(signX * (alongX ? x : x - trim),
                                                   0, signZ * (alongX ? z - trim : z));
            }
            for (int i = 0; i < 8; i++)
            {
                int j = (i + 1) % 8;
                Vector3 a = Corner(i, 0), b = Corner(j, 0);
                Vector3 edgeA = a + height - Vector3.up * bevel, edgeB = b + height - Vector3.up * bevel;
                Vector3 roofA = Corner(i, bevel) + height, roofB = Corner(j, bevel) + height;
                Quad(a - height, edgeA, edgeB, b - height, paint);
                if (bevel > 0) Quad(edgeA, roofA, roofB, edgeB, paint);
                Triangle(center + height, roofB, roofA, paint);
                Triangle(center - height, a - height, b - height, paint);
            }
        }

        public void Drum(Vector3 center, float bottom, float top, float height, uint paint,
                         int sides = 24)
        {
            Vector3 basePoint = center - Vector3.up * (height * .5f);
            Vector3 roof = basePoint + Vector3.up * height;
            int firstCap = VertexCount;
            Vertex(basePoint, Vector3.down, paint);
            Vertex(roof, Vector3.up, paint);
            for (int i = 0; i < sides; i++)
            {
                Vector3 a = Radial(i * 2 * Mathf.PI / sides);
                Vector3 b = Radial((i + 1) * 2 * Mathf.PI / sides);
                Quad(basePoint + a * bottom, roof + a * top, roof + b * top,
                     basePoint + b * bottom, paint);
                int start = VertexCount;
                Vertex(basePoint + a * bottom, Vector3.down, paint);
                Vertex(roof + a * top, Vector3.up, paint);
                Vertex(basePoint + b * bottom, Vector3.down, paint);
                Vertex(roof + b * top, Vector3.up, paint);
                Face(firstCap,start,start+2);
                Face(firstCap+1,start+3,start+1);
            }
        }

        public void Arc(Vector3 center, float inner, float outer, float height, uint paint,
                        float start, float end, int sides)
        {
            Vector3 q = Vector3.up * (.5f * height);
            Vector3 high = center + q, low = center - q;
            for (int i = 0; i < sides; i++)
            {
                Vector3 a = Radial(Mathf.Lerp(start, end, (float)i / sides));
                Vector3 b = Radial(Mathf.Lerp(start, end, (i + 1f) / sides));
                Quad(high + a * inner, high + b * inner, high + b * outer, high + a * outer, paint);
                Quad(low + a * outer, low + b * outer, low + b * inner, low + a * inner, paint);
                Quad(low + a * outer, high + a * outer, high + b * outer, low + b * outer, paint);
                Quad(low + b * inner, high + b * inner, high + a * inner, low + a * inner, paint);
                if (i == 0)
                    Quad(low + a * inner, high + a * inner, high + a * outer, low + a * outer, paint);
                if (i == sides - 1)
                    Quad(low + b * outer, high + b * outer, high + b * inner, low + b * inner, paint);
            }
        }

        public void Waterline(RiverBanks map, float station = 0) => map.Take(positions, indices, station);

        // A fixed assembly is already batched by the time the survey seats
        // it. Fit only the just-authored hardware, before tracing water and
        // baking. Preserve rest-space wear and use inverse-scale normals.
        internal int BridgeStart => positions.Count;
#if UNITY_EDITOR
        // Inspect the seated coordinates before an upload or a mesh copy.
        internal Vector3 BridgePoint(int index) => positions[index];
#endif
        internal void SeatBridgePart(int start, float scale, float offset, float lower = 0)
        {
            for (int i = start; i < positions.Count; i++)
            {
                var p = positions[i];
                p.y -= lower;
                p.z = p.z * scale + offset;
                positions[i] = p;
                if (scale == 1) continue;
                var n = normals[i];
                n.z /= scale;
                normals[i] = n.normalized;
            }
        }

        // The survey is in millimetres, south positive. The local kit is
        // in metres along X with a level wearing course at Y=0. Shear that
        // plane onto the crossing grade, keeping thickness vertical and
        // the rail posts plumb. Transform normals by the inverse transpose.
        internal void SeatTributaryBay(int first, RidgeMap map, RidgeMap.TidalSpan deck, float start, float end)
        {
            int dx = deck.TX - deck.X, dz = deck.Y - deck.TY;
            float run = new Vector2(dx,dz).magnitude;
            if (!(run>0 && end>start)) throw new System.ArgumentException("Empty crossing bay.");
            float x = dx/run, z = dz/run;
            float grade = (deck.EndHeight - deck.StartHeight) / run;
            float width = ValleyWorks.TidalScale(deck);
            float scale = run * .00025f * (end-start);
            for (int i = first; i < positions.Count; i++)
            {
                var p = positions[i];
                float t = Mathf.LerpUnclamped(start,end,(p.x+2)*.25f);
                float side = p.z * width;
                positions[i] = new Vector3(
                    (deck.X - RidgeLayout.OriginX + dx * t) * .001f - z * side,
                    (deck.StartHeight + (deck.EndHeight - deck.StartHeight) * t) * .001f + p.y,
                    (map.MainY - deck.Y + dz * t) * .001f + x * side);
                var n = normals[i];
                float along = n.x / scale - grade * n.y, across = n.z / width;
                normals[i] = new Vector3(x * along - z * across, n.y, z * along + x * across).normalized;
            }
        }

        // The dipping slabs cross the dry terrace. If the two surfaces
        // quantize to one depth, replacing separate meshes can change the
        // winner even far from a dock. Keep the dry bearing last in one
        // triangle stream, including after clipping. Only it owns picking.
        internal readonly struct TidalBank
        {
            internal readonly ValleyMesh Ground, Surface;

            // Consume the completed strata builder. Each source keeps its
            // own plant placements. Both already have authored normals.
            internal TidalBank(ValleyMesh ground, ValleyMesh strata)
            {
                if (ReferenceEquals(ground, strata) || ground.SmoothSharedVertices || strata.SmoothSharedVertices)
                    throw new System.ArgumentException("Expected separate, authored bank surfaces.");
                // Validate both local ranges before appending. Otherwise
                // a bad strata index could silently address a dry vertex.
                static void Validate(ValleyMesh source)
                {
                    if(source.dryTail!=null || source.survey?.Source!=null)
                        throw new System.ArgumentException("Expected separate source banks.");
                    source.ValidateTerrain();
                    int count=source.IndexCount;
                    for(int i=0;i<count;i++) source.Index(i);
                }
                Validate(ground);
                Validate(strata);
                // A compact replacement must not hold unused wide pages.
                static void Trim(ValleyMesh part)
                {
                    part.survey?.Points.TrimPages();
                    part.survey?.Faces.TrimPages();
                }
                Trim(ground);
                Trim(strata);
                Ground=ground;
                Surface=strata;
                strata.dryTail=ground;
            }
        }

        // Three faces follow the installed shoe. Rock runout follows the
        // shore normal even when the dock is turned or stretched.
        internal readonly struct Apron
        {
            internal readonly Rect Bounds, Area, Paving;
            internal readonly Rect? Firm;
            internal readonly bool Oriented,FullPier,CutShoe;
            private readonly Vector3 lip, across, forward, normal;
            internal int FrontAxis => Oriented ? 1 : 2;
            internal readonly float Front;

            internal Apron(Rect world,Rect paving,bool fullPier=false,bool cutShoe=true,Rect? firm=null)
            {
                Firm=firm;
                Paving=paving;
                Bounds=firm is Rect dry
                    ? Rect.MinMaxRect(Mathf.Min(dry.xMin,paving.xMin),Mathf.Min(dry.yMin,paving.yMin),
                        Mathf.Max(dry.xMax,paving.xMax),Mathf.Max(dry.yMax,paving.yMax))
                    : paving;
                Area=world;
                Oriented=false;
                FullPier=fullPier;
                CutShoe=cutShoe;
                lip=across=forward=normal=default;
                Front=world.yMax;
            }

            internal Apron(float half,float rear,float deckHalf,float deckRear,
                Vector3 lip,Quaternion bearing,Vector3 normal,Vector3 toe,float? wetLength,bool cutShoe=true,
                Rect? firm=null)
            {
                Firm=firm;
                this.lip=lip;
                this.normal=normal;
                Oriented=true;
                FullPier=wetLength.HasValue;
                CutShoe=cutShoe;
                across=bearing*Vector3.right;
                forward=bearing*Vector3.forward;
                Front=Vector3.Dot(toe,normal);
                // The bearing validator requires the installed axis to lead
                // offshore. The farther corner bounds the search, not the cut.
                float distance=Front-Vector3.Dot(lip,normal);
                float drift=Mathf.Abs(Vector3.Dot(across,normal));
                float lead=Vector3.Dot(forward,normal);
                Area=Rect.MinMaxRect(-half,rear,half,(distance+half*drift)/lead);
                Paving=Rect.MinMaxRect(-deckHalf,deckRear,deckHalf,wetLength ?? (distance+deckHalf*drift)/lead);
                float r=deckHalf+Mathf.Max(Mathf.Abs(deckRear),Mathf.Abs(Paving.yMax));
                if(firm is Rect dry)r=Mathf.Max(r,dry.xMax-dry.yMin);
                Bounds=Rect.MinMaxRect(lip.x-r,lip.z-r,lip.x+r,lip.z+r);
            }

            // Store distances along three independent clipping directions.
            // World heights always come from the original mesh.
            internal Vector3 Local(Vector3 p) => Oriented ? new Vector3(Vector3.Dot(p-lip,across),
                Vector3.Dot(p,normal),Vector3.Dot(p-lip,forward)) : p;

            internal bool Same(in Apron other) => Area.Equals(other.Area) && Paving.Equals(other.Paving) &&
                System.Nullable.Equals(Firm,other.Firm) && Oriented==other.Oriented &&
                lip.Equals(other.lip) && across.Equals(other.across) && forward.Equals(other.forward) &&
                normal.Equals(other.normal) && Front==other.Front && FullPier==other.FullPier && CutShoe==other.CutShoe;
        }

        // Only when a visible loading apron replaces bank and strata.
        // Start from the immutable terrain batch. Keep the collider mesh intact.
        internal ValleyMesh WithoutAprons(List<Apron> sites)
        {
            var m=new ValleyMesh(this);
            var final=m.survey!.Faces;
            if(sites.Count==0)
            {
                int count=IndexCount;
                for(int i=0;i<count;i++)final.Add(Index(i));
                return m;
            }
            // Alternate complete index streams. Preserve the previous cut
            // until its last triangle has been clipped into the next one.
            var scratch=new Blocks<int>();
            var result=sites.Count%2==1 ? final : scratch;
            Blocks<int>? previous=null;
            int Element(int at)=>previous==null ? Index(at) : previous[at];
            // Keep exact local plane coordinates alongside the world vertices.
            // Reprojecting an intersection can lose the equality used by walls.
            var polygon=new List<(int index,Vector3 point)>(8);
            var outside=new List<(int index,Vector3 point)>(8);
            var inside=new List<(int index,Vector3 point)>(8);
            var fragments=new Blocks<int>();
            void Emit(List<(int index,Vector3 point)> face,Blocks<int>? output=null)
            {
                output??=result;
                for(int j=2;j<face.Count;j++)
                {
                    output.Add(face[0].index);output.Add(face[j-1].index);output.Add(face[j].index);
                }
            }
            void Trim(int axis,float boundary,float sign,bool oriented,Blocks<int>? output=null)
            {
                if(polygon.Count<3)return;
                outside.Clear();inside.Clear();
                var a=polygon[polygon.Count-1];
                float sa=sign*(a.point[axis]-boundary);
                foreach(var b in polygon)
                {
                    float sb=sign*(b.point[axis]-boundary);
                    if(sa*sb<0)
                    {
                        float t=sa/(sa-sb);
                        var point=Vector3.Lerp(a.point,b.point,t);
                        point[axis]=boundary;
                        int u=a.index,v=b.index;
                        var from=m.ReadVertex(u);
                        var to=m.ReadVertex(v);
                        var world=oriented ? Vector3.Lerp(from.Position,to.Position,t) : point;
                        int k=m.Add(world,Vector3.Lerp(from.Normal,to.Normal,t).normalized,
                            Color32.Lerp(from.Paint,to.Paint,t),Vector4.Lerp(from.Edges,to.Edges,t));
                        inside.Add((k,point));outside.Add((k,point));
                    }
                    if(sb<=0) outside.Add(b);
                    if(sb>=0) inside.Add(b);
                    a=b;sa=sb;
                }
                Emit(outside,output);
                (polygon,inside)=(inside,polygon);
            }
            void TrimPaving(Rect area,bool oriented,Blocks<int> output)
            {
                Trim(0,area.xMin,1,oriented,output);Trim(0,area.xMax,-1,oriented,output);
                Trim(2,area.yMin,1,oriented,output);Trim(2,area.yMax,-1,oriented,output);
            }
            foreach(var apron in sites)
            {
                var bounds=apron.Bounds;
                result.Clear();
                int end=previous?.Count ?? IndexCount;
                for(int i=0;i<end;i+=3)
                {
                    int a=Element(i),b=Element(i+1),c=Element(i+2);
                    Vector3 va=m.ReadVertex(a).Position,vb=m.ReadVertex(b).Position,vc=m.ReadVertex(c).Position;
                    Vector3 lo=Vector3.Min(va,Vector3.Min(vb,vc));
                    Vector3 hi=Vector3.Max(va,Vector3.Max(vb,vc));
                    if(hi.x<=bounds.xMin || lo.x>=bounds.xMax || hi.z<=bounds.yMin || lo.z>=bounds.yMax)
                    {
                        result.Add(a);result.Add(b);result.Add(c);continue;
                    }
                    // Only Slab's detached, fully tagged triangles yield
                    // to the paving. Keep the original bank under both
                    // wings, including its exposed wall and picking floor.
                    bool Slab(int index)
                    {
                        var uv=m.ReadVertex(index).Edges;
                        return uv.w==21 && uv.y==0 && uv.x==-1;
                    }
                    bool rock=Slab(a) && Slab(b) && Slab(c);
                    if(!rock && !apron.CutShoe)
                    {
                        result.Add(a);result.Add(b);result.Add(c);continue;
                    }
                    var site=rock ? apron.Paving : apron.Area;
                    // Detached strata under an installed estuary pier yield
                    // to the whole pier in its own bearing. The underlying
                    // shoreline still follows the shoe's shore-normal cut.
                    bool pier=rock && apron.FullPier;
                    int axis=pier ? 2 : apron.FrontAxis;
                    float front=apron.Oriented && !pier ? apron.Front : site.yMax;
                    if(!apron.Oriented && !rock &&
                        (hi.x<=site.xMin || lo.x>=site.xMax || hi.z<=site.yMin || lo.z>=site.yMax))
                    {
                        result.Add(a);result.Add(b);result.Add(c);continue;
                    }
                    var pa=apron.Local(va);
                    var pb=apron.Local(vb);
                    var pc=apron.Local(vc);
                    if(pier && apron.Firm is Rect firm)
                    {
                        // Two rectangles in the same bearing. Only fragments
                        // straddling both need a second trim. Do not scan the
                        // entire terrain twice or widen the offshore opening.
                        var lower=Vector3.Min(pa,Vector3.Min(pb,pc));
                        var upper=Vector3.Max(pa,Vector3.Max(pb,pc));
                        bool Touch(Rect r)=>upper.x>r.xMin && lower.x<r.xMax && upper.z>r.yMin && lower.z<r.yMax;
                        bool yard=Touch(firm),deck=Touch(site);
                        if(!yard && !deck)
                        {
                            result.Add(a);result.Add(b);result.Add(c);continue;
                        }
                        polygon.Clear();
                        polygon.Add((a,pa));polygon.Add((b,pb));polygon.Add((c,pc));
                        if(!yard || !deck)
                        {
                            TrimPaving(yard ? firm : site,apron.Oriented,result);
                            continue;
                        }
                        fragments.Clear();
                        TrimPaving(firm,apron.Oriented,fragments);
                        for(int k=0;k<fragments.Count;k+=3)
                        {
                            polygon.Clear();
                            for(int t=0;t<3;t++)
                            {
                                int index=fragments[k+t];
                                polygon.Add((index,apron.Local(m.ReadVertex(index).Position)));
                            }
                            TrimPaving(site,apron.Oriented,result);
                        }
                        continue;
                    }
                    if(apron.Oriented)
                    {
                        var lower=Vector3.Min(pa,Vector3.Min(pb,pc));
                        var upper=Vector3.Max(pa,Vector3.Max(pb,pc));
                        if(upper.x<=site.xMin || lower.x>=site.xMax || upper.z<=site.yMin || lower[axis]>=front)
                        {
                            result.Add(a);result.Add(b);result.Add(c);continue;
                        }
                    }
                    polygon.Clear();
                    polygon.Add((a,pa));polygon.Add((b,pb));polygon.Add((c,pc));
                    Trim(0,site.xMin,1,apron.Oriented);Trim(0,site.xMax,-1,apron.Oriented);
                    Trim(2,site.yMin,1,apron.Oriented);
                    Trim(axis,front,-1,apron.Oriented);
                    // These tall courses are backed by the complete cut
                    // and bed. Lowering by the shoe depth still leaves their
                    // crests above a vessel's keel. Retain just the outside.
                    if(pier)continue;
                    // Return the hidden ground below water. Even when the
                    // dock renderer culls, this remains a closed excavation.
                    if(polygon.Count<3)continue;
                    inside.Clear();
                    const float water=ValleyFall.Water;
                    foreach(var (index,point) in polygon)
                    {
                        var sample=m.ReadVertex(index);
                        var lowered=sample.Position-Vector3.up*.94f;
                        var data=sample.Edges;
                        data.z=lowered.y-water;
                        inside.Add((m.Add(lowered,sample.Normal,sample.Paint,data),point));
                    }
                    Emit(inside);
                    // Keep the original submerged course. Detached slabs
                    // sit over a closed bank and need no additional wall
                    // across the ends of the installed wing paving.
                    if(rock)continue;
                    for(int j=0;j<polygon.Count;j++)
                    {
                        int k=(j+1)%polygon.Count;
                        var (u,p)=polygon[j];
                        var (v,q)=polygon[k];
                        if(!((p.x==q.x && (p.x==site.xMin || p.x==site.xMax)) ||
                             (p.z==site.yMin && q.z==site.yMin) ||
                             (p[apron.FrontAxis]==apron.Front && q[apron.FrontAxis]==apron.Front)))continue;
                        Vector3 x=m.ReadVertex(u).Position,y=m.ReadVertex(v).Position;
                        if(x.x==y.x && x.z==y.z)continue;
                        // Match the waterline strata projection. Reusing the
                        // upward-facing ground vertices here stretches one
                        // sample of dry ground down the entire cut.
                        Vector3 normal=Vector3.Cross(y-x,Vector3.down).normalized;
                        if(normal.sqrMagnitude<.5f)continue;
                        int Wall(int index)
                        {
                            var sample=m.ReadVertex(index);
                            return m.Add(sample.Position,normal,sample.Paint,new Vector4(0,0,sample.Position.y-water,21));
                        }
                        int a0=Wall(u),a1=Wall(v),b1=Wall(inside[k].index),b0=Wall(inside[j].index);
                        result.Add(a0);result.Add(a1);result.Add(b1);
                        result.Add(a0);result.Add(b1);result.Add(b0);
                    }
                }
                previous=result;
                result=ReferenceEquals(result,final) ? scratch : final;
            }
            return m;
        }

#if UNITY_EDITOR
        [System.ThreadStatic] internal static System.Action<Mesh,GameObject?>? BeforeTransfer;
#endif

        // A scene can only retire objects it actually received. A MeshFilter
        // does not own its shared mesh, so discard the two allocations separately.
        internal static void DiscardFailed(Mesh mesh, GameObject? host = null)
        {
            if (Application.isPlaying)
            {
                if (host != null) Object.Destroy(host);
                Object.Destroy(mesh);
            }
            else
            {
                if (host != null) Object.DestroyImmediate(host);
                Object.DestroyImmediate(mesh);
            }
        }

        public Mesh Bake(string label, bool keepReadable = false)
        {
            var mesh = new Mesh();
            try
            {
                mesh.name = label;
                Upload(mesh, keepReadable);
#if UNITY_EDITOR
                BeforeTransfer?.Invoke(mesh,null);
#endif
                return mesh;
            }
            catch
            {
                DiscardFailed(mesh);
                throw;
            }
        }

        // The caller owns the fresh output during upload, including on failure.
        internal void Upload(Mesh mesh, bool keepReadable)
        {
            if(survey!=null || dryTail!=null)
            {
                UploadSurvey(mesh,keepReadable);
                return;
            }
            if (positions.Count > ushort.MaxValue) mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(positions);
            if (!SmoothSharedVertices) mesh.SetNormals(normals);
            mesh.SetColors(paints);
            mesh.SetUVs(0, edgeDistances);
            mesh.SetTriangles(indices, 0);
            if (SmoothSharedVertices) mesh.RecalculateNormals();
            mesh.UploadMeshData(!keepReadable);
        }
    }
}
