#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // 3 x 16 bytes. A live snapshot, never a command to replay a birth.
    // Duration is seconds remaining on the effects clock. The high bits of
    // Profile carry the mount, bit 0 selects the bronze finish. Actor IDs
    // and sighting history remain private to the publishing view.
    [StructLayout(LayoutKind.Sequential)]
    public partial struct RidgeTraceSample
    {
        public Vector3 Start;
        public float Width;
        public Vector3 End;
        public float Duration;
        public uint Seed;
        public int Serial, Tick;
        public uint Profile;
    }

    internal sealed partial class RidgeEffects
    {
        // Optional diagnostic backends consume the borrowed prefix immediately.
        // Only an active replacement suppresses the ordinary ribbon submission.
        partial void PresentTraceAlternatives(RidgeTraceSample[] authorized, int count,
            Bounds worldBounds, ref bool submitted);
        partial void DisposeTraceAlternatives();

        internal int TraceCount => shots.Count;
        internal int TraceDrops => shots.Dropped;
        internal int TraceRegions => batch?.Occupied ?? 0;

        private void DrawTraces()
        {
            if (batch == null) return;
            batch.Gather(shots);
            bool submitted = false;
            PresentTraceAlternatives(batch.Samples, batch.Count, batch.WorldBounds, ref submitted);
            if (!submitted && batch.Count > 0) batch.Draw(field.Lens, field.EffectMirror, ink, shots);
        }

        internal struct Trace
        {
            internal RidgeTraceSample Sample;
            internal Gun Gun;
            internal int Source, Target;
            internal float Until;
            internal float Energy => Sample.Duration / Gun.Duration;
        }

        // Stable slots keep bore lights attached through compaction. The
        // reference keeps its first-free line selection. A batch recycles
        // slots in constant time, independent of simultaneous volley size.
        internal sealed class TracePool
        {
            // A network report may drain more than a single local volley.
            // Do not change either delivery bound or the reference line cap.
            internal static readonly int BatchLimit = Math.Max(BattleEvent.Limit, BattleEvent.Backlog);
            internal readonly Trace[] Live;
            private readonly int[]? free;
            private int available;
            internal int Allocated { get; private set; }
            internal int Count { get; private set; }
            internal int Dropped { get; private set; }

            internal TracePool(bool batched)
            {
                Live = new Trace[batched ? BatchLimit : BattleEvent.Limit];
                if (batched) free = new int[Live.Length];
            }

            // Called only after Emit has resolved both the authorized port
            // and the struck surface. A redacted source can never enter.
            internal int Add(in BattleEvent shot, Vector3 start, Vector3 end, float depth, float now, in Gun gun)
            {
                if (shot.Source <= 0 || shot.Target <= 0 || shot.Serial <= 0 || shot.Damage <= 0 ||
                    shot.Repaired != 0 || (start - end).sqrMagnitude <= .001f) return -1;
                if (Count == Live.Length) { Dropped++; return -1; }
                int i = 0;
                if (free != null) i = available == 0 ? Allocated : free[--available];
                else while (i < Allocated && Live[i].Until > 0) i++;
                if (i == Allocated) Allocated++;
                Count++;
                uint seed = unchecked((uint)shot.Serial * 2654435761u ^ (uint)shot.Tick);
                Live[i] = new Trace
                {
                    Source = shot.Source, Target = shot.Lethal ? 0 : shot.Target,
                    Gun = gun, Until = now + gun.Duration,
                    Sample = new RidgeTraceSample
                    {
                        Start = start, End = end, Width = Mathf.Clamp(depth * .0057f * gun.Weight, .071f, .28f),
                        Duration = gun.Duration, Profile = gun.Profile, Serial = shot.Serial,
                        Tick = shot.Tick, Seed = seed == 0 ? 1u : seed
                    }
                };
                return i;
            }

            internal bool Advance(int i, float now, bool advancing, HashSet<int>? continuous)
            {
                ref var t = ref Live[i];
                if (t.Until <= 0) return false;
                if (t.Until <= now || continuous != null && (!continuous.Contains(t.Source) ||
                    t.Target > 0 && !continuous.Contains(t.Target)))
                {
                    t = default;
                    Count--;
                    if (free != null) free[available++] = i;
                    return false;
                }
                if (advancing) t.Sample.Duration = Mathf.Min(t.Gun.Duration, t.Until - now);
                return true;
            }

            internal void Clear()
            {
                Array.Clear(Live, 0, Allocated);
                Count = Dropped = Allocated = available = 0;
            }
        }

        // Each lens can cull an entire region, including its longest ray.
        // A final spill region bounds submissions even on sparse battlefields.
        // Grouping never suppresses a shot or changes its awarded endpoints.
        internal sealed class TraceBatch : IDisposable
        {
            internal const int Regions = 32;
            private const float Span = 32; // world metres on both banks, including water
            internal readonly RidgeTraceSample[] Samples = new RidgeTraceSample[TracePool.BatchLimit];
            private readonly int[] next = new int[TracePool.BatchLimit], order = new int[TracePool.BatchLimit];
            private readonly Dictionary<(int, int), int> cells = new(Regions);
            private readonly Dictionary<uint, (Color Start, Color End)> paints = new();
            private readonly bool linear;

            internal TraceBatch() : this(QualitySettings.activeColorSpace) { }
            internal TraceBatch(ColorSpace space) => linear = space == ColorSpace.Linear;

            internal readonly Region[] Areas = new Region[Regions];
            internal int Occupied { get; private set; }
            internal int Count { get; private set; }
            internal Bounds WorldBounds { get; private set; }

            internal struct Region
            {
                internal int Head, Tail, First, Count;
                internal Bounds Bounds;
            }

            internal void Gather(TracePool pool)
            {
                int prior = Count;
                cells.Clear();
                Array.Clear(Areas, 0, Occupied);
                Count = Occupied = 0;
                Bounds world = default;
                for (int i = 0; i < pool.Allocated; i++)
                {
                    ref readonly var t = ref pool.Live[i];
                    if (t.Until <= 0) continue;
                    var s = t.Sample;
                    var key = (Mathf.FloorToInt(s.Start.x / Span), Mathf.FloorToInt(s.Start.z / Span));
                    if (!cells.TryGetValue(key, out int index))
                    {
                        index = Mathf.Min(Occupied, Regions - 1);
                        if (index < Regions - 1) cells.Add(key, index);
                        if (index == Occupied) Occupied++;
                    }
                    ref var area = ref Areas[index];
                    var extent = new Bounds(s.Start, Vector3.zero);
                    extent.Encapsulate(s.End);
                    extent.Expand(s.Width * Mathf.Max(t.Gun.StartScale, t.Gun.EndScale));
                    if (area.Count++ == 0)
                    {
                        area.Head = i;
                        area.Bounds = extent;
                    }
                    else
                    {
                        next[area.Tail] = i;
                        area.Bounds.Encapsulate(extent);
                    }
                    area.Tail = i;
                    next[i] = -1;
                }
                for (int r = 0; r < Occupied; r++)
                {
                    ref var area = ref Areas[r];
                    if (r == 0) world = area.Bounds;
                    else world.Encapsulate(area.Bounds);
                    area.First = Count;
                    for (int i = area.Head; i >= 0; i = next[i])
                    {
                        order[Count] = i;
                        Samples[Count++] = pool.Live[i].Sample;
                    }
                }
                if (prior > Count) Array.Clear(Samples, Count, prior - Count);
                WorldBounds = world;
            }

            // The existing RidgeImpulse pass reads POSITION, COLOR and signed
            // TEXCOORD0. The width and tiling are fixed at the original socket.
            [StructLayout(LayoutKind.Sequential)]
            internal struct Vertex
            {
                internal Vector3 Point;
                internal Color32 Tint;
                internal Vector2 Uv;
            }

            private readonly Vertex[] vertices = new Vertex[TracePool.BatchLimit * 4];
            private readonly SubMeshDescriptor[] ranges = new SubMeshDescriptor[Regions];
            private readonly Plane[] planes = new Plane[6];
            private Mesh? main, reflected;

            internal void Ribbon(Vertex[] output, int first, in RidgeTraceSample sample, in Gun gun,
                Vector3 eye, Vector3 forward, Vector3 up, bool ortho)
            {
                Vector3 axis = sample.End - sample.Start;
                Vector3 facing = ortho ? -forward : eye - sample.Start;
                var side = Vector3.Cross(axis, facing);
                if (side.sqrMagnitude < 1e-8f) side = Vector3.Cross(axis, up);
                if (side.sqrMagnitude < 1e-8f) side = Across(axis);
                side = side.normalized * (.5f * sample.Width);
                Vector3 a = side * gun.StartScale, b = side * gun.EndScale;
                float u = axis.magnitude * gun.Tiling;
                // LineRenderer converts its gradient to the active color space.
                // RidgeImpulse receives our packed UNorm8 RGB unchanged, so do
                // the conversion once per profile, before interpolation. Alpha
                // carries the remaining lifetime and must stay linear.
                if (!paints.TryGetValue(gun.Profile, out var paint))
                {
                    paint = linear ? (gun.Breech.linear, gun.Tip.linear) : (gun.Breech, gun.Tip);
                    paints.Add(gun.Profile, paint);
                }
                var (start, end) = paint;
                start.a = end.a = Mathf.Clamp01(sample.Duration / gun.Duration);
                output[first] = new Vertex { Point = sample.Start - a, Tint = start, Uv = Vector2.zero };
                output[first+1] = new Vertex { Point = sample.Start + a, Tint = start, Uv = Vector2.up };
                output[first+2] = new Vertex { Point = sample.End + b, Tint = end, Uv = new Vector2(u, 1) };
                output[first+3] = new Vertex { Point = sample.End - b, Tint = end, Uv = new Vector2(u, 0) };
            }

            private static Mesh Create()
            {
                var mesh = new Mesh { name = "Ridge | resolved fire" };
                mesh.MarkDynamic();
                mesh.SetVertexBufferParams(TracePool.BatchLimit * 4,
                    new VertexAttributeDescriptor(VertexAttribute.Position),
                    new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2));
                var indices = new int[TracePool.BatchLimit * 6];
                for (int i = 0, v = 0; i < indices.Length; i += 6, v += 4)
                {
                    indices[i] = indices[i+3] = v;
                    indices[i+1] = v+1;
                    indices[i+2] = indices[i+4] = v+2;
                    indices[i+5] = v+3;
                }
                mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length);
                return mesh;
            }

            internal void Draw(Camera lens, Camera mirror, Material ink, TracePool pool)
            {
                Draw(lens, ink, pool, ref main);
                if (mirror.enabled) Draw(mirror, ink, pool, ref reflected);
            }

            // Append a contiguous run. Omitted cells must leave no holes, even
            // when the mirror sees a different subset from the main camera.
            internal SubMeshDescriptor Append(int region, int first, TracePool pool, Vector3 eye,
                Vector3 forward, Vector3 up, bool ortho)
            {
                ref readonly var area = ref Areas[region];
                for (int j = 0; j < area.Count; j++)
                {
                    int i = area.First + j;
                    Ribbon(vertices, (first + j) * 4, Samples[i], pool.Live[order[i]].Gun, eye, forward, up, ortho);
                }
                return new SubMeshDescriptor(first * 6, area.Count * 6)
                {
                    firstVertex = first * 4, vertexCount = area.Count * 4, bounds = area.Bounds
                };
            }

            private void Draw(Camera lens, Material ink, TracePool pool, ref Mesh? mesh)
            {
                GeometryUtility.CalculateFrustumPlanes(lens, planes);
                var pose = lens.transform;
                Vector3 eye = pose.position, forward = pose.forward, up = pose.up;
                bool ortho = lens.orthographic;
                int used = 0, groups = 0;
                for (int r = 0; r < Occupied; r++)
                {
                    if (!GeometryUtility.TestPlanesAABB(planes, Areas[r].Bounds)) continue;
                    ranges[groups++] = Append(r, used, pool, eye, forward, up, ortho);
                    used += Areas[r].Count;
                }
                if (used == 0) return;
                mesh ??= Create();
                const MeshUpdateFlags flags = MeshUpdateFlags.DontRecalculateBounds;
                mesh.SetVertexBufferData(vertices, 0, 0, used * 4, 0, flags);
                // Keep the index allocation fixed. Unused descriptors are empty
                // and are never submitted. One upload per participating lens.
                Array.Clear(ranges, groups, Regions - groups);
                mesh.SetSubMeshes(ranges, 0, Regions, flags);
                mesh.bounds = WorldBounds;
                var draw = new RenderParams(ink)
                {
                    camera = lens, layer = 8, shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false, lightProbeUsage = LightProbeUsage.Off
                };
                for (int i = 0; i < groups; i++)
                {
                    draw.worldBounds = ranges[i].bounds;
                    Graphics.RenderMesh(draw, mesh, i, Matrix4x4.identity);
                }
            }

            public void Dispose()
            {
                if (main != null) Object.Destroy(main);
                if (reflected != null) Object.Destroy(reflected);
                main = reflected = null;
            }
        }
    }
}
