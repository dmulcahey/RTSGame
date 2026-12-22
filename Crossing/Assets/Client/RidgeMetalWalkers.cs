#nullable enable
using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Args = UnityEngine.GraphicsBuffer.IndirectDrawIndexedArgs;
using Pass = Crossing.RidgeProjectionJobs.Pass;

namespace Crossing
{
    internal sealed partial class RidgeCompany
    {
        private MetalWalkers? metal;
        internal void ReclaimMetal() => metal?.Clear();

        private void PrepareMetal()
        {
            if (projection.Count == 0) { metal?.Clear(); return; }
#if UNITY_EDITOR
            if (inspect != null && InspectMetal == null) return;
#elif CROSSING_DIAGNOSTICS
            // Retain the existing command-pose comparison as a CPU control.
            if (View.ProceduralControl) return;
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            if (MetalMode == "reference") return;
#endif
            if (metal == null)
            {
                if (!RidgeWalkerCompute.Supported ||
                    !cobalt.shader.keywordSpace.FindKeyword(RidgeMetalMaterials.Keyword).isValid ||
                    !gold.shader.keywordSpace.FindKeyword(RidgeMetalMaterials.Keyword).isValid) return;
                metal = new MetalWalkers();
            }
            metal.Begin(this);
        }

        // The tail separates temporary mask words from shared XZ results.
        // Every bin can hold the entire roster, including an all-caster view.
        internal static int MetalVisibleRows(int count,int commands)
        {
            if (count <= 0 || count > Capacity) throw new ArgumentOutOfRangeException(nameof(count));
            if (commands <= 0) throw new ArgumentOutOfRangeException(nameof(commands));
            return checked(count * commands + RidgeWalkerCompute.ScratchCount(count));
        }

#if UNITY_EDITOR
        // A synchronous offscreen inspection reads each generated command
        // and its live pose slots before returning in place of the draw.
        internal Action<RenderParams,Mesh,GraphicsBuffer,GraphicsBuffer,GraphicsBuffer,int,int>? InspectMetal;
        internal Action<bool> HoldMetalInspection() => metal!.HoldInspection();
        internal int MetalDepth => metal!.Depth;
#endif

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        private static readonly string MetalMode =
            Environment.GetEnvironmentVariable("CROSSING_METAL_WALKERS") ?? "production";
        [Serializable]
        internal struct MetalDiagnostics
        {
            public string Mode, MainCamera, MirrorCamera;
            public ulong Session, Sequence;
            public long Frames, Fallbacks, Enrolled, Dispatches, Commands, Verified, Mismatches, Omissions;
            public long Direct, Mirror, ShadowOnly, MirrorShadowOnly, Motion, MainRendered, MirrorRendered;
            public long BytesCopied, BytesUploaded, BytesRead, DirtyRanges, Busy, Readbacks, Pending, Waits, Fences, Errors;
            public long ConstantWrites, Witnesses;
            public long NativeSelections, NativeMirrors, ReleasedMirrors, NativeRows, NativeDirtyRows;
            public long DensePublishes, SparsePublishes, StablePublishes;
            public long DenseExtraRows, Interpolated, VerifiedPositions, PositionMismatches;
            public int PageDepth;
            public long TailMarkers, LateInvalidations;
        }

        internal MetalDiagnostics Metal => metal?.Snapshot ?? new MetalDiagnostics { Mode = MetalMode };

        // Keep the last completed identity with each cumulative role count.
        // Issuing a main-only frame cannot erase an earlier reflected reader.
        internal struct CameraReaders
        {
            private int issued;
            private Camera? main, mirror;

            internal void Issue(int frame,Camera primary,Camera? reflection)
            {
                issued = frame;
                main = primary;
                mirror = reflection;
            }

            internal void Rendered(int frame,Camera camera,ref MetalDiagnostics data)
            {
                if (frame != issued || !camera) return;
                if (camera == main)
                {
                    data.MainCamera = camera.GetEntityId().ToString();
                    data.MainRendered++;
                    main = null;
                }
                else if (camera == mirror)
                {
                    data.MirrorCamera = camera.GetEntityId().ToString();
                    data.MirrorRendered++;
                    mirror = null;
                }
            }
        }
#endif

        // One source slot per authorized input, shared by both lenses. The
        // projection job retains the full key across reorders. A changed key
        // invalidates temporal samples even when a replacement pose is equal.
        private sealed class MetalWalkers : IDisposable
        {
            private readonly RidgeWalkerCompute compute = new();
            private readonly RidgeMetalFrame owner;
            private readonly RidgeMetalTable<RidgeWalkerCompute.Input> sweeps;
            private readonly RidgeMetalTable<RidgeMetalPose> poses;
            private readonly RidgeMetalTable<uint> visible;
            private readonly RidgeMetalTable<Args> arguments;
            // CPU scratch ends at SetData. Witnesses take their own ordinal
            // snapshots synchronously and never borrow these columns.
            private NativeArray<RidgeWalkerCompute.Input> inputs;
            private NativeArray<RidgeMetalPose> packed;
            internal NativeBitArray Selected;
            private RidgeMetalMaterials? materials;
            private readonly MaterialPropertyBlock props = new();
            private int retained;
            internal bool Active { get; private set; }
#if UNITY_EDITOR
            internal int Depth => owner.Depth;
            internal Action<bool> HoldInspection() => owner.HoldReadback();
#endif

            private struct Family
            {
                internal int Count;
                internal Bounds Sweep;
                internal void Add(Bounds bounds)
                {
                    if (Count++ == 0) Sweep = bounds;
                    else Sweep.Encapsulate(bounds);
                }
            }

            internal MetalWalkers()
            {
                owner = new RidgeMetalFrame();
                try
                {
                    inputs = new NativeArray<RidgeWalkerCompute.Input>(Capacity,Allocator.Persistent);
                    packed = new NativeArray<RidgeMetalPose>(Capacity,Allocator.Persistent);
                    Selected = new NativeBitArray(Capacity,Allocator.Persistent,NativeArrayOptions.ClearMemory);
                    sweeps = new(owner);
                    poses = new(owner);
                    visible = new(owner);
                    arguments = new(owner,GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    if (Verify) RenderPipelineManager.endCameraRendering += Rendered;
#endif
                }
                catch { Dispose(); throw; }
            }

            internal void Begin(RidgeCompany company)
            {
                retained = Math.Max(retained,company.projection.Count);
                bool any = false;
                for (int i = 0; i < company.projection.Count; i++)
                {
                    bool eligible = company.EligibleForMetal(i);
                    Selected.Set(i,eligible);
                    any |= eligible;
                }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                data.NativeSelections += company.projection.Count;
#endif
                if (!any) { Clear(); return; }
                Active = owner.TryBegin(company.frame);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (!Active) data.Fallbacks++;
#endif
            }

            internal void End()
            {
                Active = false;
                owner.End();
            }

            internal bool Submit(RidgeCompany company)
            {
                var projection = company.projection;
                int count = projection.Count;
                var sample = company.frame;
                Family cu = default, fs = default;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                int omitted = -1;
                int interpolated = 0;
#endif
                for (int i = 0; i < count; i++)
                {
                    if (!Selected.IsSet(i))
                    {
                        if (inputs[i].ExtentSide.w!=0)
                        {
                            inputs[i] = default;
                            packed[i] = default;
                        }
                        continue;
                    }
                    ref readonly var row = ref company.rows.Current[i];
                    ref var family = ref (row.Actor.Faction == Side.FarShore ? ref fs : ref cu);
                    family.Add(projection.WorldBounds(i));
                    var result = projection.Read(company.frame,i,row.Actor,false);
                    bool primary = result.Pass is Pass.Color or Pass.Inspection;
                    bool promoted = result.Pass == Pass.Inspection && row.Direct == 0;
                    inputs[i] = projection.GpuInput(company.frame,i,row.Actor,promoted);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    // Drop an otherwise visible actor from the compute input,
                    // not from the expected commands or the simulation.
                    if (primary && MetalMode == "omit" && omitted < 0)
                    {
                        omitted = i;
                        primary = false;
                    }
#endif
                    packed[i] = company.main.Pack(i,primary);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    if (company.instances[i].Interpolation.Fraction>0) interpolated++;
#endif
                }

                int levels = (cu.Count == 0 ? 0 : company.workerCU.Policy.Count) +
                             (fs.Count == 0 ? 0 : company.workerFS.Policy.Count);
                int commands = checked(2 * levels * (company.reflecting ? 2 : 1));
                // Acquire all four buffers before dispatch. A refusal here is
                // still atomic. No CPU fallback can duplicate a partial draw.
                if (!arguments.TryOutput(commands,sample,out var args) ||
                    !visible.TryOutput(MetalVisibleRows(count,commands),sample,out var indices) ||
                    !poses.TryUpload(packed,count,sample,out var poseBuffer))
                    return Refused();
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                var original = omitted < 0 ? default : inputs[omitted];
                if (omitted >= 0) inputs[omitted] = default;
#endif
                bool uploaded = sweeps.TryUpload(inputs,count,sample,out var inputBuffer);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (omitted >= 0) inputs[omitted] = original;
#endif
                if (!uploaded) return Refused();

                var paints = materials ??= new RidgeMetalMaterials();
                int first = 0;
                void Lens(View view,bool reflection)
                {
                    if (cu.Count > 0) Draw(view,reflection,Side.Custodians,cu,company.workerCU,company.cobalt);
                    if (fs.Count > 0) Draw(view,reflection,Side.FarShore,fs,company.workerFS,company.gold);
                }
                void Draw(View view,bool reflection,Side side,Family family,Chassis body,Material paint)
                {
                    int n = body.Policy.Count;
                    compute.Dispatch(projection,body,side,reflection,inputBuffer,poseBuffer,indices,args,count,first);
                    var material = paints.For(paint);
                    for (int bin = 0; bin < 2*n; bin++)
                    {
                        int level = bin % n;
                        bool shadow = bin >= n;
                        var mode = shadow ? ShadowCastingMode.ShadowsOnly :
                            level < body.Policy.shadow ? ShadowCastingMode.Off : ShadowCastingMode.On;
                        var draw = view.Parameters(material,mode);
                        // The GPU alone sets each command's instance count.
                        // Unity must conservatively retain every possible bin.
                        draw.worldBounds = family.Sweep;
                        if (!shadow && view.Vectors) draw.motionVectorMode = MotionVectorGenerationMode.Object;
                        int command = first + bin;
                        RidgeMetalMaterials.Bind(props,poseBuffer,indices,command * count,body.Policy.motion[level],count);
                        draw.matProps = props;
#if UNITY_EDITOR
                        if (company.InspectMetal != null)
                            company.InspectMetal(draw,body.Levels[level],poseBuffer,indices,args,command,count);
                        else
#endif
                            Graphics.RenderMeshIndirect(draw,body.Levels[level],args,1,command);
                    }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                    if (Verify) Witness(company,view,side,reflection,body,indices,args,count,first,omitted);
#endif
                    first += 2*n;
                }
                Lens(company.main,false);
                if (company.reflecting) Lens(company.river,true);
#if UNITY_EDITOR
                if (company.InspectMetal != null) owner.CompleteInspection();
#endif
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                data.Frames++;
                data.Enrolled += cu.Count + fs.Count;
                data.Sequence = company.frame.Sequence;
                data.Session = sample.Session;
                data.Interpolated += interpolated;
                if (Verify) cameras.Issue(Time.frameCount,company.main.Lens,company.reflecting ? company.river.Lens : null);
#endif
                return true;
            }

            private bool Refused()
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                data.Fallbacks++;
#endif
                return false;
            }

            internal void Clear()
            {
                if (retained == 0) return;
                Active = false;
                inputs.AsSpan().Slice(0,retained).Clear();
                packed.AsSpan().Slice(0,retained).Clear();
                Selected.Clear();
                retained = 0;
                props.Clear();
                var held = materials;
                materials = null;
                if (held == null) owner.Clear();
                else owner.Clear(held.Dispose);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                cameras = default;
#endif
            }

            public void Dispose()
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (Verify) RenderPipelineManager.endCameraRendering -= Rendered;
#endif
                try { Clear(); }
                finally
                {
                    try { owner.Dispose(); }
                    finally
                    {
                        if (Selected.IsCreated) Selected.Dispose();
                        if (packed.IsCreated) packed.Dispose();
                        if (inputs.IsCreated) inputs.Dispose();
                    }
                }
            }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            private static readonly bool Verify = MetalMode is "verify" or "omit";
            private MetalDiagnostics data = new() { Mode = MetalMode };
            private CameraReaders cameras;

            internal MetalDiagnostics Snapshot
            {
                get
                {
                    var result = data;
                    result.Pending = owner.Pending;
                    result.BytesCopied = owner.BytesCopied;
                    result.BytesUploaded = owner.BytesUploaded;
                    result.DirtyRanges = owner.DirtyRanges;
                    result.NativeMirrors = owner.NativeMirrors;
                    result.ReleasedMirrors = owner.ReleasedMirrors;
                    result.NativeRows = owner.NativeRows;
                    result.NativeDirtyRows = owner.NativeDirtyRows;
                    result.DensePublishes = owner.DensePublishes;
                    result.DenseExtraRows = owner.DenseExtraRows;
                    result.VerifiedPositions = compute.VerifiedPositions;
                    result.PositionMismatches = compute.PositionMismatches;
                    result.SparsePublishes = owner.SparsePublishes;
                    result.StablePublishes = owner.StablePublishes;
                    result.Busy = owner.Busy;
                    result.PageDepth = owner.Depth;
                    result.TailMarkers = owner.TailMarkers;
                    result.LateInvalidations = owner.LateInvalidations;
                    result.Readbacks = owner.Readbacks + compute.Readbacks;
                    result.BytesRead += owner.MarkerBytes;
                    result.Witnesses = owner.Witnesses;
                    result.ConstantWrites = compute.ConstantWrites;
                    result.Waits = owner.Waits;
                    result.Fences = owner.Fences;
                    result.Errors = owner.Errors;
                    result.Dispatches = compute.Dispatches;
                    result.Commands = compute.Commands;
                    return result;
                }
            }

            // A completed camera and GPU-authored command contents are distinct
            // witnesses. A matched image and an omission still have to prove
            // that the intended geometry contributed to that camera.
            private void Rendered(ScriptableRenderContext context,Camera camera) =>
                cameras.Rendered(Time.frameCount,camera,ref data);

            private void Witness(RidgeCompany company,View view,Side side,bool reflection,
                Chassis body,GraphicsBuffer indices,GraphicsBuffer args,int count,int first,int omitted)
            {
                var sample=company.frame;
                ulong session = sample.Session, sequence = sample.Sequence;
                // Diagnostics only. Capture the CPU's displayed picks before
                // the next report can mutate the native or managed inputs.
                Vector2[]? positions=null;
                if (first==0)
                {
                    positions=new Vector2[count];
                    for (int i=0;i<count;i++)
                        if (Selected.IsSet(i))
                        {
                            ref readonly var pose=ref company.instances[i].Pose;
                            positions[i]=new Vector2(pose.m03,pose.m23);
                        }
                }
                string lens = view.Lens.GetEntityId().ToString();
                bool motion = view.Vectors;
                bool negative = omitted >= 0 && inputs[omitted].ExtentSide.w == (int)side + 1 &&
                    (reflection ? inputs[omitted].MirrorMask : inputs[omitted].DirectMask) != 0;
                var finish = owner.HoldReadback();
                try
                {
                    compute.Verify(body,side,reflection,indices,args,count,first,inputs.AsReadOnlySpan().Slice(0,count),
                        (mismatch,color,shadow,bytes,exactOmission) =>
                        {
                            bool failed = color < 0 || shadow < 0;
                            try
                            {
                                data.BytesRead += bytes;
                                if (mismatch) data.Mismatches++;
                                else data.Verified++;
                                if (negative && !failed && mismatch && exactOmission) data.Omissions++;
                                if (!failed)
                                {
                                    if (reflection) { data.Mirror += color; data.MirrorShadowOnly += shadow; }
                                    else { data.Direct += color; data.ShadowOnly += shadow; }
                                    if (motion) data.Motion += color;
                                }
                                Debug.Log($"WALKER_METAL session={session} sequence={sequence} camera={lens} mirror={reflection} side={side} motion={motion} color={color} shadowOnly={shadow} bytes={bytes} mismatch={mismatch} omit={negative} exact={exactOmission} error={failed}");
                            }
                            finally { finish(failed); }
                        },omitted,positions);
                }
                catch { finish(true); throw; }
            }
#endif
        }
    }
}
