#nullable enable
using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Crossing
{
    // Freeze once per lens. Deck support, the native readers and the diagnostic
    // reference share projection, assist and inspection eligibility.
    internal readonly struct RidgeProjection
    {
        // The 1.02 m crown projects ~2 m in valley sun or up to 3.14 m
        // along a deck under work lights. Expand the diameter, not the height.
        internal static Vector3 ShadowPadding => new(6.6f,0,6.6f);
        internal readonly Vector3 Eye, Forward;
        internal readonly float FocalRelative;
        internal readonly bool Orthographic, Mirror;
        internal readonly float focalPixels, detailedHeight, articulatedHeight;
        internal const float MinimumDepth = .01f;

        internal RidgeProjection(Camera camera,bool mirror)
        {
            Mirror = mirror;
            Eye = camera.transform.position;
            Forward = camera.transform.forward;
            Orthographic = camera.orthographic;
            float focal = .5f * Mathf.Abs(camera.projectionMatrix.m11);
            focalPixels = focal * camera.pixelHeight;
            FocalRelative = focal * QualitySettings.lodBias;
            float height = camera.pixelHeight / Mathf.Max(.01f,QualitySettings.lodBias);
            detailedHeight = Mathf.Clamp(.070f * height,24,48);
            articulatedHeight = Mathf.Max(8,.022f * height);
        }

        internal float Depth(Vector3 center) =>
            Orthographic ? 1 : Mathf.Max(MinimumDepth,Vector3.Dot(Forward,center - Eye));

        internal float Height(float height,bool pixels,float depth) =>
            height * ((pixels ? focalPixels : FocalRelative) / depth);

        // Compare the actual selection inputs, including viewport and LOD bias.
        // Unity's vector == uses a tolerance large enough to cross a threshold.
        internal bool Same(in RidgeProjection other) =>
            Eye.Equals(other.Eye) && Forward.Equals(other.Forward) && Orthographic==other.Orthographic &&
            Mirror==other.Mirror && FocalRelative==other.FocalRelative && focalPixels==other.focalPixels &&
            detailedHeight==other.detailedHeight && articulatedHeight==other.articulatedHeight;

        // Keep inspection promotions in the ordered reduction on the main
        // thread. Only the immediate neighbour of the finest level qualifies.
        internal bool Assist(ref int lod,int articulated,int prior,float projected,float breadth,float depth)
        {
            if (articulated >= 0 && lod > articulated &&
                projected >= articulatedHeight * (prior >= 0 && prior <= articulated ? RidgeCompany.AssistHysteresis : 1))
                lod = articulated;
            return lod == 1 && Mathf.Max(projected,Height(breadth,true,depth)) >=
                detailedHeight * (prior == 0 ? RidgeCompany.AssistHysteresis : 1);
        }
    }

    // Both jobs consume one immutable stream of sampled, world-space sweeps.
    // Only grouping and the ordered inspection budget run after completion.
    // No report, mesh, transform, or Unity object crosses the job boundary.
    internal sealed class RidgeProjectionJobs : IDisposable
    {
        internal enum Pass : byte { Hidden, Shadow, Color, Inspection, Boundary, Candidate }
        internal struct Decision
        {
            internal Pass Pass;
            internal int Level, X, Z;
            internal float Priority;
            internal bool Boundary;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            internal bool Burst;
#endif
        }

        private struct Cut { internal float Threshold, Rise, Fall; }
        private struct Policy
        {
            internal int Start, Count, Shadow, Reflection, Articulated;
            internal bool Pixels;
        }
        private struct Sweep
        {
            internal Bounds Bounds;
            internal float Breadth;
            internal RidgeCompany.MeshFamily Family;
            internal int Direct, Mirror;
            internal Policy Policy;
            internal bool Local;
#if UNITY_EDITOR
            internal bool PreparedBurst;
#endif
        }

        // World bounds include toe travel through turns. Each local envelope
        // is transformed once before either camera reads it. Authorization,
        // the TRS and the fit are already frozen by the company.
        [BurstCompile(FloatMode=FloatMode.Strict)]
        private struct Prepare : IJobParallelFor
        {
            [ReadOnly] public NativeArray<RidgeCompany.Walker> Poses;
            public NativeArray<Sweep> Rows;
            public bool Wide;
#if UNITY_EDITOR
            [BurstDiscard] private static void Managed(ref bool burst) => burst=false;
#endif

            // Keep the managed TRS projection's intermediates. Premature
            // rounding can move a tangent from colour to shadow-only.
            private readonly float Axis(float a,float b,float c,Vector3 v,float offset=0) => Wide
                ? (float)((double)a*v.x+(double)b*v.y+(double)c*v.z+offset)
                : a*v.x+b*v.y+c*v.z+offset;

            public void Execute(int index)
            {
                var row=Rows[index];
                if (!row.Local) return;
                var pose=Poses[index].Pose;
                var center=row.Bounds.center;
                var size=row.Bounds.size;
                row.Bounds=new Bounds(new Vector3(
                    Axis(pose.m00,pose.m01,pose.m02,center,pose.m03),
                    Axis(pose.m10,pose.m11,pose.m12,center,pose.m13),
                    Axis(pose.m20,pose.m21,pose.m22,center,pose.m23)),new Vector3(
                    Axis(Mathf.Abs(pose.m00),Mathf.Abs(pose.m01),Mathf.Abs(pose.m02),size),
                    Axis(Mathf.Abs(pose.m10),Mathf.Abs(pose.m11),Mathf.Abs(pose.m12),size),
                    Axis(Mathf.Abs(pose.m20),Mathf.Abs(pose.m21),Mathf.Abs(pose.m22),size)));
                row.Local=false;
#if UNITY_EDITOR
                row.PreparedBurst=true;
                Managed(ref row.PreparedBurst);
#endif
                Rows[index]=row;
            }
        }

        // Each producer owns an entire disjoint interval of the decision
        // column and one event stream. Only unresolved rows cross the join.
        private const int Partition=128;

        [BurstCompile(FloatMode=FloatMode.Strict)]
        private struct Project : IJobParallelFor
        {
            [ReadOnly] public NativeArray<Sweep> Rows;
            [ReadOnly] public NativeArray<Cut> Cuts;
            [ReadOnly] public NativeArray<Plane> Planes;
            [WriteOnly,NativeDisableParallelForRestriction] public NativeArray<Decision> Output;
            public NativeStream.Writer Deferred;
            public int Count;
            public RidgeProjection View;

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            // Job worker count or a compiler setting cannot establish that
            // this invocation ran through Burst. The managed path clears it.
            [BurstDiscard] private static void Managed(ref bool burst) => burst = false;
#endif
            public void Execute(int partition)
            {
                int start=partition*Partition;
                int end=Mathf.Min(start+Partition,Count);
                Deferred.BeginForEachIndex(partition);
                for(int index=start;index<end;index++)
                {
                    var decision=Select(Rows[index]);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    decision.Burst=true;
                    Managed(ref decision.Burst);
#endif
                    Output[index]=decision;
                    if(decision.Pass is Pass.Boundary or Pass.Candidate)
                        Deferred.Write(index);
                }
                Deferred.EndForEachIndex();
            }

            private Decision Select(in Sweep row)
            {
                var center = row.Bounds.center;
                var extent = row.Bounds.extents;
                var expanded = extent + .5f * RidgeProjection.ShadowPadding;
                var magnitude = new Vector3(Mathf.Abs(center.x),Mathf.Abs(center.y),Mathf.Abs(center.z)) + expanded;
                bool visible = true;
                for (int p = 0; p < Planes.Length; ++p)
                {
                    var plane = Planes[p];
                    var normal = plane.normal;
                    var absolute = new Vector3(Mathf.Abs(normal.x),Mathf.Abs(normal.y),Mathf.Abs(normal.z));
                    float distance = Vector3.Dot(normal,center) + plane.distance;
                    // Centre + radius and the extreme vertex can round to
                    // opposite signs on a tangent plane. Each expression has
                    // at most eight roundings along an input path. Bound both
                    // with gamma(8) for binary32, then ask Unity on overlap.
                    const float UnitRoundoff = 1f / (1 << 24);
                    const float Gamma = 8 * UnitRoundoff / (1 - 8 * UnitRoundoff);
                    float error = 2 * Gamma * (Vector3.Dot(absolute,magnitude) + Mathf.Abs(plane.distance));
                    float gap = distance + Vector3.Dot(absolute,extent);
                    if (gap > error) continue;
                    if (gap >= -error) return new Decision { Pass = Pass.Boundary };
                    gap = distance + Vector3.Dot(absolute,expanded);
                    if (gap < -error) return new Decision { Level = -1 };
                    if (gap <= error) return new Decision { Pass = Pass.Boundary };
                    visible = false;
                }
                return Resolve(row,visible);
            }

            internal Decision Resolve(in Sweep row,bool visible)
            {
                var policy = row.Policy;
                float depth = View.Depth(row.Bounds.center);
                float size = View.Height(row.Bounds.size.y,policy.Pixels,depth);
                int prior = View.Mirror ? row.Mirror : row.Direct;
                int level = Mathf.Max(visible ? 0 : policy.Shadow,View.Mirror ? policy.Reflection : 0);
                for (; level < policy.Count; ++level)
                {
                    var cut = Cuts[policy.Start + level];
                    if (size >= (prior < 0 ? cut.Threshold : prior > level ? cut.Rise : cut.Fall)) break;
                }
                return Finish(row,View,visible,prior,level,depth,size);
            }
        }

        // Out-of-frustum rows forget the last LOD. Policy culls remember
        // Count. Only primary color rows can occupy a detail slot.
        private static Decision Finish(in Sweep row,in RidgeProjection view,bool visible,int prior,int level,
                                       float depth,float size)
        {
            if (level == row.Policy.Count) return new Decision { Level = level };
            bool detail = visible && !view.Mirror && row.Policy.Pixels &&
                view.Assist(ref level,row.Policy.Articulated,prior,size,row.Breadth,depth);
            var center = row.Bounds.center;
            return new Decision { Level = level, Pass = !visible ? Pass.Shadow : detail ? Pass.Candidate : Pass.Color,
                X = Mathf.FloorToInt(center.x / 12), Z = Mathf.FloorToInt(center.z / 12) };
        }

        // Burst and the managed player can round this squared distance one
        // ULP apart, changing the last inspection slot or a stable-ID tie.
        // Compute the ordering key once on the same side of the join as
        // the ordered budget, using the original sweep and lens.
        private static Decision Rank(Decision result,in Sweep row,in RidgeProjection view)
        {
            if (result.Pass != Pass.Candidate) return result;
            var center = row.Bounds.center;
            float depth = view.Depth(center);
            float cost = (center - view.Eye - view.Forward * depth).sqrMagnitude + .04f * depth * depth;
            result.Priority = row.Direct == 0 ? cost * .9f : cost;
            result.Pass = Pass.Inspection;
            return result;
        }

        private sealed class Reader : IDisposable
        {
            private readonly Plane[] planes = new Plane[6];
            private NativeArray<Plane> frustum;
            internal NativeArray<Decision> Output;
            private NativeStream deferred;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            internal int Streams, Merged;
            internal bool HasWriter => deferred.IsCreated;
#endif
            internal RidgeProjection View { get; private set; }
            private Camera? lens;
            private bool continuous;

            // Keep the submitted levels of the last distinct view only while the
            // same published pose is frozen. An exact return after inspection
            // must not inherit the close-up's detail bonus (or a distant cull).
            // Each lens swaps its own levels. Movement to any other view still
            // uses ordinary hysteresis, even when the game clock is stopped.
            private readonly Plane[] departurePlanes = new Plane[6];
            private RidgeProjection departure;
            private int[]? levels;
            private int remembered;
            private bool leaving,returning;
            internal bool HasDeparture => remembered!=0;
            private static bool SamePlane(Plane a,Plane b) =>
                a.normal.Equals(b.normal) && a.distance==b.distance;

            internal bool Capture(Camera? camera,bool mirror,bool continuing,int capacity,bool compare,int frozen)
            {
                continuous = continuing && camera != null && camera == lens;
                leaving=returning=false;
                if(!continuous || frozen!=remembered) remembered=0;
                bool absent = lens is null;
                lens = camera;
                if (!camera) return compare && absent;
                if (!frustum.IsCreated) frustum = new NativeArray<Plane>(planes.Length,Allocator.Persistent);
                if (!Output.IsCreated) Output = new NativeArray<Decision>(capacity,Allocator.Persistent);
                GeometryUtility.CalculateFrustumPlanes(camera!,planes);
                var next = new RidgeProjection(camera!,mirror);
                bool same = (compare || frozen>0) && continuous && View.Same(next);
                for (int i=0;same && i<planes.Length;i++) same=SamePlane(frustum[i],planes[i]);
                if (continuous && frozen>0 && !same)
                {
                    returning=remembered!=0 && departure.Same(next);
                    for(int i=0;returning && i<planes.Length;i++)
                        returning=SamePlane(departurePlanes[i],planes[i]);
                    departure=View;
                    frustum.CopyTo(departurePlanes);
                    levels ??= new int[capacity];
                    remembered=frozen;
                    leaving=true;
                }
                frustum.CopyFrom(planes);
                View = next;
                return compare && same;
            }

            internal int Prior(int index,int previous,bool samePose=true)
            {
                if (!continuous) return -1;
                if (index>=remembered) return previous;
                // -1 (outside the frustum) is a real prior. A changed slot
                // cannot use or seed a return, even if its actor comes back.
                if (!samePose) levels![index]=int.MinValue;
                else if (leaving)
                {
                    int saved=levels![index];
                    levels[index]=previous;
                    if (returning && saved!=int.MinValue) return saved;
                }
                return previous;
            }
            internal void CopyPlanes(Vector4[] destination)
            {
                if (destination.Length != planes.Length) throw new ArgumentException("Expected all frustum planes.");
                for (int i = 0; i < planes.Length; ++i)
                {
                    var n = planes[i].normal;
                    destination[i] = new Vector4(n.x,n.y,n.z,planes[i].distance);
                }
            }
            internal JobHandle Schedule(NativeArray<Sweep> rows,NativeArray<Cut> cuts,int count,JobHandle ready)
            {
                int partitions=(count+Partition-1)/Partition;
                if(deferred.IsCreated) throw new InvalidOperationException("Undrained projection stream.");
                deferred=new NativeStream(partitions,Allocator.TempJob);
                return new Project { Rows=rows,Cuts=cuts,Planes=frustum,View=View,Output=Output,
                    Count=count,Deferred=deferred.AsWriter() }.Schedule(partitions,1,ready);
            }

            // Begin/end every partition, even empty ones. The producer
            // emits ascending row indices. Reader order is independent of
            // job completion and identical to the inspection tie-break.
            internal void Merge(NativeArray<Sweep> rows,NativeArray<Cut> cuts)
            {
                if(!deferred.IsCreated) return;
                var reader=deferred.AsReader();
                for(int part=0;part<reader.ForEachCount;part++)
                {
                    int left=reader.BeginForEachIndex(part);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    Streams++;
#endif
                    while(left-->0)
                    {
                        int i=reader.Read<int>();
                        var result=Output[i];
                        var row=rows[i];
                        if(result.Pass==Pass.Boundary)
                        {
                            var resolved=ResolveBoundary(row,cuts);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                            resolved.Burst=result.Burst;
#endif
                            resolved.Boundary=true;
                            result=resolved;
                        }
                        Output[i]=Rank(result,row,View);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                        Merged++;
#endif
                    }
                    reader.EndForEachIndex();
                }
            }

            internal void Retire()
            {
                if(deferred.IsCreated) deferred.Dispose();
                deferred=default;
            }
            private bool InView(Bounds bounds,out bool visible)
            {
                visible = GeometryUtility.TestPlanesAABB(planes,bounds);
                if (visible) return true;
                bounds.Expand(RidgeProjection.ShadowPadding);
                return GeometryUtility.TestPlanesAABB(planes,bounds);
            }

            internal Decision ResolveBoundary(in Sweep row,NativeArray<Cut> cuts)
            {
                if (!InView(row.Bounds,out bool visible)) return new Decision { Level = -1 };
                return new Project { View=View, Cuts=cuts }.Resolve(row,visible);
            }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            internal Decision Reference(in Sweep row,RidgeLod.Profile policy)
            {
                if (!InView(row.Bounds,out bool visible)) return new Decision { Level = -1 };
                float depth = View.Depth(row.Bounds.center);
                float size = View.Height(row.Bounds.size.y,policy.Pixels,depth);
                int prior = View.Mirror ? row.Mirror : row.Direct;
                int level = policy.Select(size,prior,!visible,View.Mirror);
                return Rank(Finish(row,View,visible,prior,level,depth,size),row,View);
            }
#endif
            public void Dispose()
            {
                if (Output.IsCreated) Output.Dispose();
                if (frustum.IsCreated) frustum.Dispose();
                levels = null;
                lens = null;
            }
        }

        private readonly Reader direct = new(), mirror = new();
        private readonly Dictionary<RidgeLod.Profile,Policy> policies = new();
        private NativeArray<RidgeActorKey> actors;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal (int Partitions,int Merged,bool Pending) NativeWork =>
            (direct.Streams+mirror.Streams,direct.Merged+mirror.Merged,direct.HasWriter || mirror.HasWriter);
#endif
        internal RidgeProjection Primary => direct.View;
        internal RidgeProjection Reflection => mirror.View;
        internal int Count => count;
        internal bool SameInputs { get; private set; }
#if UNITY_EDITOR
        // Inject a failed second submission after the first reader owns its inputs.
        internal Action? BeforeMirrorSchedule;
        internal int ReusedPoses { get; private set; }
        internal bool ManagedPreparation;
        internal bool PreparedBurst(int index) => stage==Stage.Ready && (uint)index<(uint)count &&
            rows[index].PreparedBurst;
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        private static readonly string? Control = Environment.GetEnvironmentVariable("CROSSING_PROJECTION_CHECK");
        private readonly RidgeLod.Profile[]? references;
        private bool? primaryCompiled, reflectionCompiled;
#endif
        private NativeArray<Sweep> rows;
        private NativeList<Cut> cuts;
        private RidgePresentationFrame frame;
        private JobHandle readers;
        private enum Stage { Empty, Collecting, Scheduled, Ready, Disposed }
        private Stage stage;
        private int count;
        private int available, priorCount;
        private bool prepare;
        private bool reflecting;

        internal RidgeProjectionJobs(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (Control == "1" || Control == "managed") references = new RidgeLod.Profile[capacity];
#endif
            try
            {
                actors=new NativeArray<RidgeActorKey>(capacity,Allocator.Persistent);
                rows=new NativeArray<Sweep>(capacity,Allocator.Persistent);
                cuts=new NativeList<Cut>(RidgeWalkerCompute.MaxLevels,Allocator.Persistent);
            }
            catch
            {
                if(rows.IsCreated) rows.Dispose();
                if(actors.IsCreated) actors.Dispose();
                throw;
            }
        }

        internal void Begin(in RidgePresentationFrame sample,Camera primary,Camera? reflection)
        {
            if (stage == Stage.Disposed) throw new ObjectDisposedException(nameof(RidgeProjectionJobs));
            if (stage == Stage.Scheduled) throw new InvalidOperationException("Projection readers still own the frame.");
            if (sample.Report == null || !primary) throw new ArgumentException("Missing authorized frame or primary lens.");
            if (reflection != null && (!reflection.enabled || primary == reflection ||
                primary.worldToCameraMatrix.Equals(reflection.worldToCameraMatrix)))
                throw new ArgumentException("Expected a distinct active reflection camera.");
            bool continuing = stage == Stage.Ready && sample.Follows(frame);
            priorCount=continuing ? count : 0;
            prepare=false;
#if UNITY_EDITOR
            ReusedPoses=0;
#endif
            available = continuing && ReferenceEquals(sample.Report,frame.Report) ? count : 0;
            stage = Stage.Empty;
            int frozen = available>0 && sample.Report.IsPublished && sample.Delta==0 &&
                sample.Seconds==frame.Seconds ? available : 0;
            SameInputs=direct.Capture(primary,false,continuing,actors.Length,available>0,frozen);
            SameInputs=mirror.Capture(reflection,true,continuing,actors.Length,SameInputs,frozen);
            reflecting = reflection != null;
            frame = sample;
            count = 0;
            stage = Stage.Collecting;
        }

        internal void AddPose(int index,bool reuse,float breadth,in RidgeCompany.Continuity.Row current,
                              in RidgeCompany.Continuity.Row previous)
        {
            var bounds=current.Body.Sweep;
            if (reuse)
            {
                if (stage!=Stage.Collecting || index!=count || index>=priorCount ||
                    !actors[index].Equals(current.Actor) || rows[index].Family!=current.Body.Family)
                    throw new InvalidOperationException("Stale walker pose.");
                bounds=rows[index].Bounds;
#if UNITY_EDITOR
                ReusedPoses++;
#endif
            }
            Add(index,bounds,breadth,current,previous,!reuse);
        }

        internal void Add(int index,Bounds bounds,float breadth,in RidgeCompany.Continuity.Row current,
                          in RidgeCompany.Continuity.Row previous,bool local=false)
        {
            if (stage != Stage.Collecting || index != count || count == actors.Length)
                throw new InvalidOperationException("Invalid projection slot.");
            SameInputs=false;
            prepare |= local;
            var profile = current.Body.Policy;
            if (!policies.TryGetValue(profile,out var policy))
            {
                policy = new Policy { Start = cuts.Length, Count = profile.Count, Pixels = profile.Pixels,
                    Shadow = profile.shadow, Reflection = profile.reflection, Articulated = current.Body.Articulated };
                for (int i = 0; i < profile.Count; ++i)
                    cuts.Add(new Cut { Threshold=profile.thresholds[i], Rise=profile.rise[i], Fall=profile.fall[i] });
                policies.Add(profile,policy);
            }
            bool same = previous.Body == current.Body && previous.Actor.Equals(current.Actor);
            bool samePose = !(direct.HasDeparture || mirror.HasDeparture) || same && !local && index<available &&
                actors[index].Equals(current.Actor) && rows[index].Family==current.Body.Family &&
                rows[index].Bounds.Equals(bounds) && rows[index].Breadth==breadth;
            actors[index] = current.Actor;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (references != null) references[index] = profile;
#endif
            rows[index] = new Sweep { Bounds=bounds, Local=local, Breadth=breadth, Policy=policy, Family=current.Body.Family,
                Direct=direct.Prior(index,same ? previous.Direct : -1,samePose),
                Mirror=mirror.Prior(index,same ? previous.Mirror : -1,samePose) };
            ++count;
        }

        internal void Retain(int index,in RidgeCompany.Continuity.Row previous)
        {
            if(stage!=Stage.Collecting || index!=count || index>=available ||
                !actors[index].Equals(previous.Actor))
                throw new InvalidOperationException("Stale retained walker projection.");
            var row=rows[index];
            // Same transforms alone do not fix hysteresis or the ordered
            // detail budget. The previous levels must have settled as well.
            int primary=direct.Prior(index,previous.Direct);
            int reflected=mirror.Prior(index,previous.Mirror);
            SameInputs &= row.Direct==primary && row.Mirror==reflected;
            row.Direct=primary;
            row.Mirror=reflected;
            rows[index]=row;
            count++;
        }

        internal void Schedule(NativeArray<RidgeCompany.Walker> poses=default)
        {
            if (stage != Stage.Collecting) throw new InvalidOperationException("Missing projection inputs.");
            stage = Stage.Scheduled;
            if (count == 0) return;
            // Keep the latest transitive dependency even if the next
            // schedule fails. Clear drains it before any reuse or disposal.
            try { ScheduleReaders(poses); }
            catch { Clear(); throw; }
        }

        private void ScheduleReaders(NativeArray<RidgeCompany.Walker> poses)
        {
            if (prepare && (!poses.IsCreated || poses.Length<count))
                throw new InvalidOperationException("Incomplete walker pose stream.");
            var producer=new Prepare { Rows=rows,Poses=poses,Wide=prepare && RidgeArithmetic.WideExpressions };
#if UNITY_EDITOR
            if (prepare && ManagedPreparation)
            {
                for (int i=0;i<count;i++) producer.Execute(i);
                prepare=false;
            }
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (Control == "managed")
            {
                for (int i = 0; i < count; ++i)
                {
                    if (prepare) producer.Execute(i);
                    direct.Output[i] = direct.Reference(rows[i],references![i]);
#if UNITY_EDITOR
                    if (reflecting && i == 0) BeforeMirrorSchedule?.Invoke();
#endif
                    if (reflecting) mirror.Output[i] = mirror.Reference(rows[i],references![i]);
                }
                return;
            }
#endif
            var thresholds = cuts.AsArray();
            if (prepare) readers=producer.Schedule(count,Partition);
            var ready=readers;
            readers = direct.Schedule(rows,thresholds,count,ready);
            if (reflecting)
            {
#if UNITY_EDITOR
                BeforeMirrorSchedule?.Invoke();
#endif
                var other = mirror.Schedule(rows,thresholds,count,ready);
                try { readers = JobHandle.CombineDependencies(readers,other); }
                catch { other.Complete(); throw; }
            }
        }

        internal void Complete()
        {
            if (stage != Stage.Scheduled) throw new InvalidOperationException("Projection already completed or not scheduled.");
            try
            {
                readers.Complete();
                readers=default;
                if(count>0)
                {
                    var thresholds=cuts.AsArray();
                    direct.Merge(rows,thresholds);
                    if(reflecting) mirror.Merge(rows,thresholds);
                }
            }
            finally { direct.Retire(); mirror.Retire(); }
            stage = Stage.Ready;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (references != null && count > 0)
            {
                bool first = true, second = true;
                for (int i = 0; i < count; ++i)
                {
                    first &= Compare(i,false);
                    if (reflecting) second &= Compare(i,true);
                }
                if (primaryCompiled == first && (!reflecting || reflectionCompiled == second)) return;
                primaryCompiled = first;
                if (reflecting) reflectionCompiled = second;
                Debug.Log($"PROJECTION control={Control} checked={count} primaryBurst={first} mirror={reflecting} mirrorBurst={reflecting && second}");
            }
#endif
        }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        private bool Compare(int index,bool reflected)
        {
            var job = Read(frame,index,actors[index],reflected);
            if (Control == "managed") return false;
            var expected = (reflected ? mirror : direct).Reference(rows[index],references![index]);
            if (expected.Pass != job.Pass || expected.Level != job.Level || expected.X != job.X ||
                expected.Z != job.Z || expected.Priority != job.Priority)
                throw new InvalidOperationException($"Projection mismatch at {frame.Sequence}/{index} mirror={reflected}: " +
                    $"managed {expected.Pass}/{expected.Level}/{expected.Priority:G9}, " +
                    $"job {job.Pass}/{job.Level}/{job.Priority:G9} Burst={job.Burst}.");
            return job.Burst;
        }
#endif

        internal bool ColorLevels(RidgeCompany.Continuity.Row[] target,out int close,out int medium)
        {
            if(stage!=Stage.Ready || target.Length<count)
                throw new InvalidOperationException("Incomplete walker projection.");
            close=medium=0;
            for(int i=0;i<count;i++)
            {
                var first=direct.Output[i];
                var second=reflecting ? mirror.Output[i] : default;
                if(first.Pass!=Pass.Color || reflecting && second.Pass!=Pass.Color) return false;
                ref var row=ref target[i];
                row.Direct=first.Level;
                row.Mirror=reflecting ? second.Level : -1;
                if(first.Level==0) close++;
                else if(first.Level==1) medium++;
            }
            return true;
        }

        internal Decision Read(in RidgePresentationFrame sample,int index,in RidgeActorKey actor,bool reflected)
        {
            if (stage != Stage.Ready || frame.Sequence != sample.Sequence || frame.Session != sample.Session ||
                !ReferenceEquals(frame.Report,sample.Report) || (uint)index >= (uint)count ||
                !actors[index].Equals(actor) || (reflected && !reflecting))
                throw new InvalidOperationException("Stale projection or unavailable lens.");
            var reader = reflected ? mirror : direct;
            var result=reader.Output[index];
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if(result.Pass is Pass.Boundary or Pass.Candidate)
                throw new InvalidOperationException("Projection stream missed a deferred decision.");
#endif
            return result;
        }

        internal RidgeProjection GpuLens(bool reflected,Vector4[] planes)
        {
            if (stage != Stage.Ready || (reflected && !reflecting))
                throw new InvalidOperationException("No completed projection for this lens.");
            var reader = reflected ? mirror : direct;
            reader.CopyPlanes(planes);
            return reader.View;
        }

        internal Bounds WorldBounds(int index)
        {
            if (stage != Stage.Ready || (uint)index >= (uint)count)
                throw new InvalidOperationException("Missing world sweep.");
            return rows[index].Bounds;
        }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        internal (float Breadth,int Prior) PrimaryInput(int index) => (rows[index].Breadth,rows[index].Direct);
#endif

        internal RidgeWalkerCompute.Input GpuInput(in RidgePresentationFrame sample,int index,
                                                   in RidgeActorKey actor,bool detail,out bool primaryColor,out Bounds bounds)
        {
            if (!RidgeCompany.FreeWalker(actor))
                throw new ArgumentException("Only unmounted walkers enter the indirect stream.");
            var primary = Read(sample,index,actor,false);
            var reflected = reflecting ? Read(sample,index,actor,true) : default;
            var row = rows[index];
            bounds = row.Bounds;
            primaryColor = primary.Pass is Pass.Color or Pass.Inspection;
            return new RidgeWalkerCompute.Input(actor,row.Family,bounds,row.Breadth,row.Policy.Count,row.Policy.Shadow,
                row.Direct,row.Mirror,primary,reflected,detail);
        }

        internal void Clear()
        {
            if (stage == Stage.Disposed) return;
            // Abandonment drains the fences without publishing or comparing
            // a partial sample, even when the second schedule failed.
            if (stage == Stage.Scheduled)
            {
                try { readers.Complete(); }
                finally { readers=default; direct.Retire(); mirror.Retire(); }
            }
            frame = default;
            count = 0;
#if UNITY_EDITOR
            ReusedPoses=0;
#endif
            stage = Stage.Empty;
        }

        public void Dispose()
        {
            if (stage == Stage.Disposed) return;
            Clear();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            var work=NativeWork;
            Debug.Log($"Watch projection streams partitions={work.Partitions} merged={work.Merged} pending={work.Pending} primary={direct.Streams} reflection={mirror.Streams}");
#endif
            direct.Dispose();
            mirror.Dispose();
            rows.Dispose();
            actors.Dispose();
            cuts.Dispose();
            stage = Stage.Disposed;
        }
    }
}
