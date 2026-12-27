#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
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
        partial void PresentTraceAlternatives(NativeArray<RidgeTraceSample> authorized, int count,
            Bounds worldBounds, ref bool submitted);
        partial void DisposeTraceAlternatives();

        internal int TraceCount => shots.Count;
        internal int TraceDrops => shots.Dropped;
        internal int TraceRegions => batch?.Occupied ?? 0;

        private void DrawTraces()
        {
            if (batch == null) return;
            batch.Gather(shots, level > 0);
            bool submitted = false;
            PresentTraceAlternatives(batch.Samples, batch.Count, batch.WorldBounds, ref submitted);
            if (submitted || batch.Count == 0) batch.Retire();
            else batch.Draw(field.Lens, field.EffectMirror, ink);
        }

        internal struct Trace
        {
            // The GPU sample keeps its existing low word for diagnostics.
            // Only the full seat-local serial can authorize a CPU event match.
            internal long Serial;
            internal RidgeTraceSample Sample;
            internal Gun Gun;
            internal int Source, Target;
            internal float Until;
            // A paused or surviving streak can outlive the particles that
            // marked its target. Only a fresh hit can own a new impact.
            internal bool ImpactCleared;
            internal Vector3 VisibleEnd(bool withImpacts) =>
                Gun.ExposureEnd(Sample.Start, Sample.End, withImpacts && !ImpactCleared);
            internal float Energy => Sample.Duration / Gun.Duration;
        }

        // Stable slots keep bore lights attached through compaction. The
        // reference keeps its first-free line selection. A batch recycles
        // slots in constant time, independent of simultaneous volley size.
        internal sealed class TracePool : IDisposable
        {
            // A network report may drain more than a single local volley.
            // Do not change either delivery bound or the reference line cap.
            internal static readonly int BatchLimit = Math.Max(BattleEvent.Limit, BattleEvent.Backlog);
            private NativeArray<Trace> rows;
            private NativeArray<int> free;
            internal ReadOnlySpan<Trace> Live => rows.AsReadOnlySpan();
            private int available;
            internal int Allocated { get; private set; }
            internal int Count { get; private set; }
            internal int Dropped { get; private set; }

            internal TracePool(bool batched)
            {
                rows = new NativeArray<Trace>(batched ? BatchLimit : BattleEvent.Limit, Allocator.Persistent);
                if (!batched) return;
                try { free = new NativeArray<int>(rows.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory); }
                catch { rows.Dispose(); throw; }
            }

            // Called only after Emit has resolved both the authorized port
            // and the struck surface. A redacted source can never enter.
            internal int Add(in BattleEvent shot, RidgeCombatRules rules, Vector3 start, Vector3 end,
                float depth, float now, in Gun gun)
            {
                if (shot.Phase != RidgeEventPhase.Instant || shot.Source <= 0 || shot.Serial <= 0 || shot.Repaired != 0 ||
                    !shot.ValidPayload(rules) || (start - end).sqrMagnitude <= .001f) return -1;
                if (Count == rows.Length) { Dropped++; return -1; }
                int i = 0;
                if (free.IsCreated) i = available == 0 ? Allocated : free[--available];
                else while (i < Allocated && rows[i].Until > 0) i++;
                if (i == Allocated) Allocated++;
                Count++;
                uint seed = unchecked((uint)shot.Serial * 2654435761u ^ (uint)shot.Tick);
                rows[i] = new Trace
                {
                    Serial = shot.Serial, Source = shot.Source, Target = shot.Lethal ? 0 : shot.Target,
                    Gun = gun, Until = now + gun.Duration,
                    Sample = new RidgeTraceSample
                    {
                        Start = start, End = end, Width = Mathf.Clamp(depth * .0057f * gun.Weight, .071f, .28f),
                        Duration = gun.Duration, Profile = gun.Profile, Serial = unchecked((int)shot.Serial),
                        Tick = shot.Tick, Seed = seed == 0 ? 1u : seed
                    }
                };
                return i;
            }

            internal bool Advance(int i, float now, bool advancing, HashSet<int>? continuous)
            {
                ref var t = ref rows.AsSpan()[i];
                if (t.Until <= 0) return false;
                if (t.Until <= now || continuous != null && (!continuous.Contains(t.Source) ||
                    t.Target > 0 && !continuous.Contains(t.Target)))
                {
                    t = default;
                    Count--;
                    if (free.IsCreated) free[available++] = i;
                    return false;
                }
                if (advancing) t.Sample.Duration = Mathf.Min(t.Gun.Duration, t.Until - now);
                return true;
            }

            internal void ClearImpacts()
            {
                var data = rows.AsSpan();
                for (int i = 0; i < Allocated; i++) data[i].ImpactCleared = true;
            }

            internal void Clear()
            {
                rows.AsSpan().Slice(0, Allocated).Clear();
                Count = Dropped = Allocated = available = 0;
            }

            public void Dispose()
            {
                if (free.IsCreated) free.Dispose();
                if (rows.IsCreated) rows.Dispose();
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
            internal NativeArray<RidgeTraceSample> Samples { get; private set; }
            private NativeArray<int> links;
            private readonly Dictionary<(int, int), int> cells = new(Regions);
            private readonly Dictionary<uint, (Gun Gun, Color Start, Color End)> paints = new();
            private readonly bool linear;

            internal TraceBatch() : this(QualitySettings.activeColorSpace) { }
            internal TraceBatch(ColorSpace space)
            {
                linear = space == ColorSpace.Linear;
                Samples = new NativeArray<RidgeTraceSample>(TracePool.BatchLimit, Allocator.Persistent);
                try { links = new NativeArray<int>(Samples.Length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory); }
                catch { Samples.Dispose(); throw; }
            }

            internal readonly Region[] Areas = new Region[Regions];
            internal int Occupied { get; private set; }
            internal int Count { get; private set; }
            internal Bounds WorldBounds { get; private set; }

            internal struct Region
            {
                internal int Head, Tail, First, Count;
                internal Bounds Bounds;
            }

            internal void Gather(TracePool pool, bool withImpacts = true)
            {
                int prior = Count;
                cells.Clear();
                Array.Clear(Areas, 0, Occupied);
                Count = Occupied = 0;
                Bounds world = default;
                var live = pool.Live;
                var next = links.AsSpan();
                var samples = Samples.AsSpan();
                for (int i = 0; i < pool.Allocated; i++)
                {
                    ref readonly var t = ref live[i];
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
                        // Keep the authorized line intact for both-end visibility,
                        // light retirement and field checks. Only paint the flare.
                        ref readonly var trace = ref live[i];
                        var paint = trace.Sample;
                        paint.End = trace.VisibleEnd(withImpacts);
                        samples[Count++] = paint;
                    }
                }
                if (prior > Count) samples.Slice(Count, prior - Count).Clear();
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

            private readonly SubMeshDescriptor[] ranges = new SubMeshDescriptor[Regions];
            private readonly Plane[] planes = new Plane[6];
            internal readonly LensStream Main = new(), Mirror = new();

            internal void Ribbon(Span<Vertex> output, in RidgeTraceSample sample,
                Vector3 eye, Vector3 forward, Vector3 up, bool ortho)
            {
                // Derive the entire ribbon from the compact authorized sample.
                // A reused slot in the publisher cannot change a borrowed frame.
                if (!paints.TryGetValue(sample.Profile, out var paint))
                {
                    var profile = Gun.FromProfile(sample.Profile);
                    paint = linear ? (profile, profile.Breech.linear, profile.Tip.linear)
                                   : (profile, profile.Breech, profile.Tip);
                    paints.Add(sample.Profile, paint);
                }
                var (gun, start, end) = paint;
                Vector3 axis = sample.End - sample.Start;
                Vector3 facing = ortho ? -forward : eye - sample.Start;
                var side = Vector3.Cross(axis, facing);
                if (side.sqrMagnitude < 1e-8f) side = Vector3.Cross(axis, up);
                if (side.sqrMagnitude < 1e-8f) side = Across(axis);
                side = side.normalized * (.5f * sample.Width);
                Vector3 a = side * gun.StartScale, b = side * gun.EndScale;
                var span = gun.TraceSpan(axis.magnitude);
                // LineRenderer converts its gradient to the active color space.
                // RidgeImpulse receives our packed UNorm8 RGB unchanged, so do
                // the conversion once per profile, before interpolation. Alpha
                // carries exposure energy without a color-space transform.
                start.a = end.a = gun.TraceHeat(sample.Duration / gun.Duration);
                output[0] = new Vertex { Point = sample.Start - a, Tint = start, Uv = Vector2.zero };
                output[1] = new Vertex { Point = sample.Start + a, Tint = start, Uv = new Vector2(0, span.y) };
                output[2] = new Vertex { Point = sample.End + b, Tint = end, Uv = span };
                output[3] = new Vertex { Point = sample.End - b, Tint = end, Uv = new Vector2(span.x, 0) };
            }

            private static Mesh Create()
            {
                var mesh = new Mesh { name = "Ridge | resolved fire" };
                mesh.MarkDynamic();
                mesh.SetVertexBufferParams(TracePool.BatchLimit * 4,
                    new VertexAttributeDescriptor(VertexAttribute.Position),
                    new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 2));
                using var indices = new NativeArray<int>(TracePool.BatchLimit * 6, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
                var triangle = indices.AsSpan();
                for (int i = 0, v = 0; i < indices.Length; i += 6, v += 4)
                {
                    triangle[i] = triangle[i+3] = v;
                    triangle[i+1] = v+1;
                    triangle[i+2] = triangle[i+4] = v+2;
                    triangle[i+5] = v+3;
                }
                mesh.SetIndexBufferParams(indices.Length, IndexFormat.UInt32);
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length);
                return mesh;
            }

            // Each lens owns only the ribbon vertices it has used. The mesh
            // copies the changed native range before the next publication.
            // One contiguous run stays sparse. Disjoint runs use one dense
            // upload, preserving the existing limit of one write per lens.
            internal sealed class LensStream : IDisposable
            {
                private NativeList<Vertex> vertices;
                private int start, end;
                private bool dense;
                internal Mesh? Mesh { get; private set; }
                internal int Resident { get; private set; }
                internal int Uploaded { get; private set; }

                internal Span<Vertex> Reserve(int required)
                {
                    if (!vertices.IsCreated) vertices = new NativeList<Vertex>(required, Allocator.Persistent);
                    if (vertices.Length < required) vertices.ResizeUninitialized(required);
                    return vertices.AsArray().AsSpan();
                }

                internal void Changed(int first, int through)
                {
                    if (end == 0) start = first;
                    else if (first != end) dense = true;
                    end = through;
                }

                internal void Publish(int count, SubMeshDescriptor[] descriptors, Bounds bounds)
                {
                    Uploaded = 0;
                    if (count == 0 && Resident == 0) return;
                    if (count < Resident)
                    {
                        vertices.AsArray().AsSpan().Slice(count, Resident - count).Clear();
                        Changed(count, Resident);
                    }
                    Mesh ??= Create();
                    const MeshUpdateFlags flags = MeshUpdateFlags.DontRecalculateBounds;
                    int first = dense ? 0 : start;
                    Uploaded = dense ? Math.Max(Resident, count) : end - start;
                    if (Uploaded != 0) Mesh.SetVertexBufferData(vertices.AsArray(), first, first, Uploaded, 0, flags);
                    Mesh.SetSubMeshes(descriptors, 0, Regions, flags);
                    Mesh.bounds = bounds;
                    Resident = count;
                    start = end = 0;
                    dense = false;
                }

                public void Dispose()
                {
                    if (vertices.IsCreated) vertices.Dispose();
                    if (Mesh != null)
                    {
#if UNITY_EDITOR
                        if (!Application.isPlaying) Object.DestroyImmediate(Mesh);
                        else
#endif
                            Object.Destroy(Mesh);
                    }
                    Mesh = null;
                    Resident = Uploaded = 0;
                }
            }

            internal void Draw(Camera lens, Camera mirror, Material ink)
            {
                Draw(lens, ink, Main);
                if (mirror.enabled) Draw(mirror, ink, Mirror);
                else if (Mirror.Resident != 0) Publish(Mirror, 0, 0);
            }

            internal void Retire()
            {
                if (Main.Resident != 0) Publish(Main, 0, 0);
                if (Mirror.Resident != 0) Publish(Mirror, 0, 0);
            }

            // Append a contiguous run. Omitted cells must leave no holes, even
            // when the mirror sees a different subset from the main camera.
            internal SubMeshDescriptor Append(int region, int first, LensStream stream, Vector3 eye,
                Vector3 forward, Vector3 up, bool ortho)
            {
                ref readonly var area = ref Areas[region];
                var samples = Samples.AsReadOnlySpan();
                var vertices = stream.Reserve((first + area.Count) * 4);
                Span<Vertex> quad = stackalloc Vertex[4];
                for (int j = 0; j < area.Count; j++)
                {
                    int at = (first + j) * 4;
                    Ribbon(quad, samples[area.First + j], eye, forward, up, ortho);
                    var slot = vertices.Slice(at, 4);
                    if (at < stream.Resident && MemoryMarshal.AsBytes(slot).SequenceEqual(MemoryMarshal.AsBytes(quad))) continue;
                    quad.CopyTo(slot);
                    stream.Changed(at, at + 4);
                }
                return new SubMeshDescriptor(first * 6, area.Count * 6)
                {
                    firstVertex = first * 4, vertexCount = area.Count * 4, bounds = area.Bounds
                };
            }

            private void Publish(LensStream stream, int used, int groups)
            {
                Array.Clear(ranges, groups, Regions - groups);
                stream.Publish(used * 4, ranges, used == 0 ? default : WorldBounds);
            }

            internal int Prepare(LensStream stream, Plane[] frustum, Vector3 eye, Vector3 forward, Vector3 up, bool ortho)
            {
                int used = 0, groups = 0;
                for (int r = 0; r < Occupied; r++)
                {
                    if (!GeometryUtility.TestPlanesAABB(frustum, Areas[r].Bounds)) continue;
                    ranges[groups++] = Append(r, used, stream, eye, forward, up, ortho);
                    used += Areas[r].Count;
                }
                Publish(stream, used, groups);
                return groups;
            }

            private void Draw(Camera lens, Material ink, LensStream stream)
            {
                GeometryUtility.CalculateFrustumPlanes(lens, planes);
                var pose = lens.transform;
                int groups = Prepare(stream, planes, pose.position, pose.forward, pose.up, lens.orthographic);
                if (groups == 0) return;
                var draw = new RenderParams(ink)
                {
                    camera = lens, layer = 8, shadowCastingMode = ShadowCastingMode.Off,
                    receiveShadows = false, lightProbeUsage = LightProbeUsage.Off
                };
                for (int i = 0; i < groups; i++)
                {
                    draw.worldBounds = ranges[i].bounds;
                    Graphics.RenderMesh(draw, stream.Mesh!, i, Matrix4x4.identity);
                }
            }

            public void Dispose()
            {
                Main.Dispose();
                Mirror.Dispose();
                if (links.IsCreated) links.Dispose();
                if (Samples.IsCreated) Samples.Dispose();
                Samples = default;
                WorldBounds = default;
                Occupied = Count = 0;
            }
        }
    }
}
