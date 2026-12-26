#nullable enable
using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Args = UnityEngine.GraphicsBuffer.IndirectDrawIndexedArgs;

namespace Crossing
{
    internal sealed partial class RidgeCompany
    {
        private MetalWalkers? metal;
        internal void ReclaimMetal() => metal?.Clear();

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        // Installed only by a held Watch stop. Omit at the draw boundary
        // after the real arguments are generated, preserving the other pass.
        internal interface IWalkerPasses
        {
            void Bind(Camera primary,Camera? river,ReadOnlySpan<byte> sweeps,ReadOnlySpan<byte> poses);
            bool Include(MeshFamily body,bool reflection,GraphicsBuffer args,int first,int bin,int bins,
                         ref RenderParams draw);
        }
        internal IWalkerPasses? WalkerPasses { get; set; }
#endif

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
        internal bool InspectMetalTail;
        internal void FinishMetalTail() => metal!.FinishTail();
        internal int MetalDepth => metal!.Depth;
#endif

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
        private static readonly string MetalMode =
            Environment.GetEnvironmentVariable("CROSSING_METAL_WALKERS") ?? "production";
        [Serializable]
        internal struct FamilyUsage
        {
            public string Id;
            public int Levels;
            public long Primary, Mirror, Rows;
            public long RedrawPrimary, RedrawMirror, RedrawRows;

            internal static FamilyUsage[] Empty()
            {
                var result=new FamilyUsage[(int)MeshFamily.Count-1];
                for(int i=0;i<result.Length;i++) result[i].Id=((MeshFamily)(i+1)).ToString();
                return result;
            }
        }

        [Serializable]
        internal struct MetalDiagnostics
        {
            public string Mode, MainCamera, MirrorCamera;
            public FamilyUsage[] Families;
            public long RetainedPoses, RetainedSelections, RetainedInputFrames, RetainedInputRows, ColorBatches;
            public long RedrawFrames, RedrawRows;
            public ulong Session, Sequence;
            public long Frames, Fallbacks, Enrolled, Dispatches, Commands, Verified, Mismatches, Omissions;
            public long Direct, Mirror, ShadowOnly, MirrorShadowOnly, Motion, MainRendered, MirrorRendered;
            public long BytesCopied, BytesUploaded, BytesRead, DirtyRanges, Busy, Readbacks, Pending, Waits, Fences, Errors;
            public long ConstantWrites, Witnesses;
            public long NativeSelections, IndexedRows, NativeMirrors, ReleasedMirrors, NativeRows, NativeDirtyRows;
            public long DensePublishes, SparsePublishes, StablePublishes;
            public long DenseSplits, DenseInteriorBytes;
            public string UploadStrategy;
            public long InputSeeds, SharedPublishes, SharedInputBytes, MergedRanges, MergeExtraBytes, StagingMisses;
            public long PoseCalls, SweepCalls, PoseBytes, SweepBytes, PatchDispatches, PatchRows, PatchCopyBytes, PatchIndexBytes;
            public long ClockFrequency, AcquireTicks, PlanTicks, CopyTicks, SetDataTicks, PatchTicks;
            public long PatchObserved, PatchCompletedPages, PatchObservedTicks;
            public long DenseExtraRows, DenseExtraBytes, DenseTrimmedBytes, Interpolated, VerifiedPositions, PositionMismatches;
            public long RepeatedFrames, RepeatedFallbacks, RepeatedSelections, RepeatedEnrolled, RepeatedInterpolated;
            public long RepeatedInversesReused;
            public long RepeatedPoseBytes, RepeatedSweepBytes, RepeatedStablePublishes, RepeatedDirtyRows;
            public long RepeatedDenseExtraBytes, RepeatedDenseTrimmedBytes;
            public int PageDepth;
            public long TailMarkers, LateInvalidations, PageMarkers;
        }

        internal MetalDiagnostics Metal => metal?.Snapshot ?? new MetalDiagnostics { Mode = MetalMode, Families=FamilyUsage.Empty() };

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
            private readonly MaterialPropertyBlock props = new();
            private int retained;
            private ulong lastSubmitted;
            private readonly Family[] families=new Family[(int)MeshFamily.Count];
            private ulong lastSelection;
            private int selected, selectionCount;
            private bool retainedSelection, lastWithoutMotion;
            internal bool AllSelected { get; private set; }
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            private int lastInterpolated;
            internal void ColorBatch() => data.ColorBatches++;
#endif
            internal bool Active { get; private set; }
#if UNITY_EDITOR
            internal int Depth => owner.Depth;
            internal Action<bool> HoldInspection() => owner.HoldReadback();
            internal void FinishTail() { owner.FinishMarkers(); owner.InspectionFrame++; }
#endif

            private struct Family
            {
                internal int Count;
                internal Bounds Sweep;
                internal Chassis Body;
                internal void Add(Chassis body,Bounds bounds)
                {
                    if (Count++ == 0) { Body=body; Sweep=bounds; }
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
                    sweeps = new(owner,compute:compute);
                    poses = new(owner,compute:compute);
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
                // Only an immutable retained roster without deck receivers
                // can reuse eligibility. Reclaim, a skipped selection or a
                // changed authorization forces a fresh membership check.
                retainedSelection = company.retained && company.decks.Count==0 && lastSelection!=0 &&
                    company.frame.Sequence==lastSelection+1 && company.projection.Count==selectionCount;
                if (!retainedSelection)
                {
                    selected=0;
                    for (int i = 0; i < company.projection.Count; i++)
                    {
                        bool eligible = company.EligibleForMetal(i);
                        Selected.Set(i,eligible);
                        if (eligible) ++selected;
                    }
                }
                lastSelection=company.frame.Sequence;
                selectionCount=company.projection.Count;
                AllSelected=selected==selectionCount;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                data.NativeSelections += company.projection.Count;
                data.IndexedRows += company.rows.IndexedRows;
                if (retainedSelection) data.RetainedSelections+=company.projection.Count;
                if (company.retained) data.RetainedPoses+=company.projection.Count;
                if (company.repeatedReport) data.RepeatedSelections += company.projection.Count;
#endif
                if (selected==0) { Clear(); return; }
#if UNITY_EDITOR
                if (company.InspectMetalTail) owner.InspectionFrame=company.InspectionFrame;
#endif
                Active = owner.TryBegin(company.frame,AllSelected && Production(company) && SameInputs(company));
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (!Active) Refused(company);
#endif
            }

            internal void End()
            {
                Active = false;
                owner.End();
#if UNITY_EDITOR
                if (owner.InspectionFrame.HasValue) owner.InspectTail();
#endif
            }

            private static bool Production(RidgeCompany company)
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (MetalMode!="production") return false;
#if UNITY_EDITOR
                if (company.InspectMetal!=null && !company.InspectMetalTail) return false;
#else
                if (company.WalkerPasses!=null) return false;
#endif
#endif
                return true;
            }

            // TryRetain froze identity, interpolation and displayed poses.
            // SameInputs also checks both frusta and settled prior levels.
            // A vector draw still needs a fresh motion sample on a held tick.
            private bool SameInputs(RidgeCompany company) =>
                company.repeatedReport && company.frame.Sequence==lastSubmitted+1 &&
                retainedSelection && company.projection.SameInputs && lastWithoutMotion && !company.main.Vectors;

            internal bool Submit(RidgeCompany company)
            {
                var projection = company.projection;
                int count = projection.Count;
                var sample = company.frame;
                bool adjacent = company.repeatedReport && sample.Sequence == lastSubmitted + 1;
                bool reuse = SameInputs(company);
                bool redraw = owner.Redraw;
                if (redraw && (!reuse || !AllSelected || !Production(company))) return Refused(company);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                // The deliberate bad compute input must be applied every time.
                if (MetalMode=="omit") reuse=false;
                long startBytes = owner.BytesUploaded, startStable = owner.StablePublishes;
                long startDirty = owner.NativeDirtyRows, startExtra = owner.DenseExtraBytes, startTrim = owner.DenseTrimmedBytes;
                int omitted = -1;
                int interpolated = reuse ? lastInterpolated : 0, reusedInverses = reuse ? selected : 0;
#endif
                if (!reuse)
                {
                    Array.Clear(families,0,families.Length);
                    var poseRows = packed.AsSpan();
                    for (int i = 0; i < count; i++)
                    {
                        if (!Selected.IsSet(i))
                        {
                            if (inputs[i].ExtentFamily.w!=0)
                            {
                                inputs[i] = default;
                                poseRows[i] = default;
                            }
                            continue;
                        }
                        ref readonly var row = ref company.rows.Current[i];
                        // Only a successful adjacent submission can supply cached
                        // normals. Holes, reorder, busy fallback and cuts invalidate it.
                        bool sameSlot = adjacent && company.rows.SameSlot(i) && inputs[i].ExtentFamily.w != 0;
                        ref var family=ref families[(int)row.Body.Family];
                        // One sealed sweep supplies its draw bounds and motion eligibility.
                        // Input applies the ordered detail promotion only to inspection candidates.
                        inputs[i] = projection.GpuInput(sample,i,row.Actor,row.Direct == 0,out bool primary,out var bounds);
                        family.Add(row.Body,bounds);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                        // Drop an otherwise visible actor from the compute input,
                        // not from the expected commands or the simulation.
                        if (primary && MetalMode == "omit" && omitted < 0)
                        {
                            omitted = i;
                            primary = false;
                        }
#endif
                        var pose = company.main.Pack(i,primary,poseRows[i],sameSlot,out bool reused);
                        poseRows[i] = pose;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                        if (reused) reusedInverses++;
                        if (company.instances[i].Interpolation.Fraction>0) interpolated++;
#endif
                    }
                }

                int levels=0;
                foreach (var family in families)
                    if (family.Count!=0) levels+=family.Body.Policy.Count;
                int commands = checked(2 * levels * (company.reflecting ? 2 : 1));
                // Acquire all four buffers before dispatch. A refusal here is
                // still atomic. No CPU fallback can duplicate a partial draw.
                GraphicsBuffer poseBuffer, inputBuffer, args, indices;
                int slots=MetalVisibleRows(count,commands);
                if (!(redraw ? arguments.TryReadOutput(commands,sample,out args) : arguments.TryOutput(commands,sample,out args)) ||
                    !(redraw ? visible.TryReadOutput(slots,sample,out indices) : visible.TryOutput(slots,sample,out indices)) ||
                    !(reuse ? poses.TryRetain(count,sample,out poseBuffer) :
                        poses.TryUpload(packed,count,sample,out poseBuffer)))
                    return Refused(company);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                long poseEnd = owner.BytesUploaded;
                var original = omitted < 0 ? default : inputs[omitted];
                if (omitted >= 0) inputs[omitted] = default;
#endif
                bool uploaded = reuse ? sweeps.TryRetain(count,sample,out inputBuffer) :
                    sweeps.TryUpload(inputs,count,sample,out inputBuffer);
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (omitted >= 0) inputs[omitted] = original;
#endif
                if (!uploaded) return Refused(company);

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                var probe=company.WalkerPasses;
                if (probe!=null)
                    probe.Bind(company.main.Lens,company.reflecting ? company.river.Lens : null,
                        System.Runtime.InteropServices.MemoryMarshal.AsBytes(inputs.AsReadOnlySpan().Slice(0,count)),
                        System.Runtime.InteropServices.MemoryMarshal.AsBytes(packed.AsReadOnlySpan().Slice(0,count)));
#endif
                var paints = owner.BorrowMaterials();
                int first = 0;
                void Lens(View view,bool reflection)
                {
                    foreach (var family in families)
                    {
                        if (family.Count==0) continue;
                        var body=family.Body;
                        Draw(view,reflection,body.Faction,family,body,company.Paint(body,body.Faction));
                    }
                }
                void Draw(View view,bool reflection,Side side,Family family,Chassis body,Material paint)
                {
                    int n = body.Policy.Count;
                    // Redraw only the exact generated bins. Both projection
                    // jobs ran, and the current lens, shadow and material
                    // state still apply to every indirect command below.
                    if (!redraw)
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
                        RidgeMetalMaterials.Bind(props,poseBuffer,indices,command * count,body.Policy.motion[level],count,company.main.PreviousTime);
                        draw.matProps = props;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                        if (probe!=null && !probe.Include(body.Family,reflection,args,first,bin,2*n,ref draw)) continue;
#endif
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
                if (Production(company)) owner.Drawn(sample);
#if UNITY_EDITOR
                if (company.InspectMetal != null && !company.InspectMetalTail) owner.CompleteInspection();
#endif
                lastSubmitted = sample.Sequence;
                lastWithoutMotion = !company.main.Vectors;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                lastInterpolated=interpolated;
                if (reuse)
                {
                    data.RetainedInputFrames++;
                    data.RetainedInputRows+=count;
                }
                if (redraw)
                {
                    data.RedrawFrames++;
                    data.RedrawRows+=count;
                }
                data.Frames++;
                data.Enrolled += selected;
                for(int i=1;i<families.Length;i++)
                {
                    ref var family=ref families[i];
                    if(family.Count==0) continue;
                    ref var usage=ref data.Families[i-1];
                    usage.Levels=family.Body.Policy.Count;
                    usage.Rows+=family.Count;
                    usage.Primary++;
                    if(company.reflecting) usage.Mirror++;
                    if (redraw)
                    {
                        usage.RedrawPrimary++;
                        usage.RedrawRows+=family.Count;
                        if (company.reflecting) usage.RedrawMirror++;
                    }
                }
                data.Sequence = company.frame.Sequence;
                data.Session = sample.Session;
                data.Interpolated += interpolated;
                // Count actual submissions separately from busy-page fallbacks.
                // A repeated report can still change pose, camera, LOD or motion
                // history. Bytes include zeros retired on the acquired physical page.
                if (company.repeatedReport)
                {
                    data.RepeatedFrames++;
                    data.RepeatedEnrolled += selected;
                    data.RepeatedInterpolated += interpolated;
                    data.RepeatedInversesReused += reusedInverses;
                    data.RepeatedPoseBytes += poseEnd - startBytes;
                    data.RepeatedSweepBytes += owner.BytesUploaded - poseEnd;
                    data.RepeatedStablePublishes += owner.StablePublishes - startStable;
                    data.RepeatedDirtyRows += owner.NativeDirtyRows - startDirty;
                    data.RepeatedDenseExtraBytes += owner.DenseExtraBytes - startExtra;
                    data.RepeatedDenseTrimmedBytes += owner.DenseTrimmedBytes - startTrim;
                }
                if (Verify) cameras.Issue(Time.frameCount,company.main.Lens,company.reflecting ? company.river.Lens : null);
#endif
                return true;
            }

            private bool Refused(RidgeCompany company)
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                data.Fallbacks++;
                if (company.repeatedReport) data.RepeatedFallbacks++;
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
                lastSubmitted = 0;
                lastSelection=0;
                lastWithoutMotion=retainedSelection=false;
                selected=0;
                AllSelected=false;
                props.Clear();
                owner.Clear();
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
            private static readonly bool Verify = MetalMode is "verify" or "omit" or "passes";
            private MetalDiagnostics data = new() { Mode = MetalMode, Families=FamilyUsage.Empty() };
            private CameraReaders cameras;

            internal MetalDiagnostics Snapshot
            {
                get
                {
                    var result = data;
                    result.Families=(FamilyUsage[])data.Families.Clone();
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
                    result.DenseExtraBytes = owner.DenseExtraBytes;
                    result.DenseTrimmedBytes = owner.DenseTrimmedBytes;
                    result.DenseSplits = owner.DenseSplits;
                    result.DenseInteriorBytes = owner.DenseInteriorBytes;
                    result.UploadStrategy = compute.Strategy.ToString();
                    result.ClockFrequency = System.Diagnostics.Stopwatch.Frequency;
                    result.InputSeeds = owner.InputSeeds;
                    result.SharedPublishes = owner.SharedPublishes;
                    result.SharedInputBytes = owner.SharedInputBytes;
                    result.MergedRanges = owner.MergedRanges;
                    result.MergeExtraBytes = owner.MergeExtraBytes;
                    result.StagingMisses = owner.StagingMisses;
                    result.PoseCalls = owner.PoseCalls;
                    result.SweepCalls = owner.SweepCalls;
                    result.PoseBytes = owner.PoseBytes;
                    result.SweepBytes = owner.SweepBytes;
                    result.PatchDispatches = owner.PatchDispatches;
                    result.PatchRows = owner.PatchRows;
                    result.PatchCopyBytes = owner.PatchCopyBytes;
                    result.PatchIndexBytes = owner.PatchIndexBytes;
                    result.AcquireTicks = owner.AcquireTicks;
                    result.PlanTicks = owner.PlanTicks;
                    result.CopyTicks = owner.CopyTicks;
                    result.SetDataTicks = owner.SetDataTicks;
                    result.PatchTicks = owner.PatchTicks;
                    result.PatchObserved = owner.PatchObserved;
                    result.PatchCompletedPages = owner.PatchCompletedPages;
                    result.PatchObservedTicks = owner.PatchObservedTicks;
                    result.VerifiedPositions = compute.VerifiedPositions;
                    result.PositionMismatches = compute.PositionMismatches;
                    result.SparsePublishes = owner.SparsePublishes;
                    result.StablePublishes = owner.StablePublishes;
                    result.Busy = owner.Busy;
                    result.PageDepth = owner.Depth;
                    result.PageMarkers = owner.Fences + owner.Readbacks;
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
                bool negative = omitted >= 0 && inputs[omitted].ExtentFamily.w == (int)body.Family &&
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
                                Debug.Log($"WALKER_METAL session={session} sequence={sequence} camera={lens} mirror={reflection} side={side} motion={motion} color={color} shadowOnly={shadow} bytes={bytes} mismatch={mismatch} omit={negative} exact={exactOmission} error={failed} family={body.Family}");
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
