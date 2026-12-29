#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
using Args=UnityEngine.GraphicsBuffer.IndirectDrawIndexedArgs;

namespace Crossing
{
    internal sealed partial class RidgePlantSubmission
    {
        // Field works includes the wood paired to each canopy. The heavy
        // winding finish needs an object-space fragment axis the plant
        // variant does not supply. Terrain also has a different contract.
        internal static bool Compatible(float surface,float bronze) =>
            surface==3 || (surface==2 && bronze<=1.5f);
        internal const string Keyword="CROSSING_PLANT_INDIRECT";
        internal const int MatrixBytes=16*sizeof(float), NormalBytes=12*sizeof(float);
        // Two queued observer cuts and the current presentation. A retired
        // owner still consumes a generation until the last GPU reader exits.
        internal const int Depth=3;

        // One process-wide budget per resident backend. Share the space of
        // one maximum catalogue across its active and detached generations.
        // The budgets own only counters. Consumption owns the actual buffers.
        internal sealed class StorageUnavailable : Exception
        {
            internal StorageUnavailable(string issue) : base(issue) {}
            internal StorageUnavailable(string backend,int count,long held,long requested) :
                base($"Plant {backend} waiting for GPU completion. Generations={count}, retainedBytes={held}, requestedBytes={requested}.") {}
        }

        internal sealed class StorageBudget
        {
            private readonly string backend;
            private bool refused;
            internal long Bytes { get; private set; }
            internal int Count { get; private set; }
            internal bool Blocked { get { lock(this) return refused; } }

            internal StorageBudget(string backend) { this.backend=backend; }

            // A direct fallback has no completion tracking. A stalled device
            // must not turn retirement pressure into repeated untracked draws.
            internal void Check(bool direct)
            {
                lock(this)
                {
                    if(direct && Count>=Depth) refused=true;
                    if(refused) throw new StorageUnavailable(backend,Count,Bytes,0);
                }
            }

            internal Reservation Reserve(long bytes,long limit)
            {
                lock(this)
                {
                    if(bytes<=0 || bytes>limit) throw new ArgumentOutOfRangeException(nameof(bytes));
                    if(refused || Bytes>limit-bytes || Count>=Depth)
                    {
                        refused=true;
                        throw new StorageUnavailable(backend,Count,Bytes,bytes);
                    }
                    var grant=new Reservation(this,bytes);
                    Bytes+=bytes;
                    Count++;
                    return grant;
                }
            }

            internal sealed class Reservation : IDisposable
            {
                private readonly StorageBudget owner;
                private long bytes;

                internal Reservation(StorageBudget owner,long bytes)
                {
                    this.owner=owner;
                    this.bytes=bytes;
                }

                public void Dispose()
                {
                    lock(owner)
                    {
                        if(bytes==0) return;
                        owner.Bytes-=bytes;
                        owner.Count--;
                        owner.refused=false;
                        bytes=0;
                    }
                }
            }
        }

        // Match the shader's three float4 rows. The affine inverse retains
        // the exact normalization inputs from the Unity instancing path.
        [StructLayout(LayoutKind.Sequential)]
        internal struct Normals
        {
            internal Vector4 X,Y,Z;
            internal static bool TryAffine(Matrix4x4 pose,out Normals value)
            {
                Matrix4x4 inverse=default;
                bool ok=Matrix4x4.Inverse3DAffine(pose,ref inverse);
                value=new Normals { X=inverse.GetRow(0), Y=inverse.GetRow(1), Z=inverse.GetRow(2) };
                return ok;
            }
#if UNITY_EDITOR
            // The Burst and compute experiments compare a signed cofactor.
            internal static Normals Of(Matrix4x4 m)
            {
                var a=new Vector3(m.m00,m.m10,m.m20);
                var b=new Vector3(m.m01,m.m11,m.m21);
                var c=new Vector3(m.m02,m.m12,m.m22);
                var x=Vector3.Cross(b,c);
                float sign=Vector3.Dot(a,x)<0 ? -1f : 1f;
                return new Normals { X=sign*x, Y=sign*Vector3.Cross(c,a), Z=sign*Vector3.Cross(a,b) };
            }
#endif
        }
        internal enum Completion { Unsupported, Fence, Readback }

        // Run only after completion is proven, or for unsubmitted resources.
        // Attempt every sibling even if one native disposer fails. Keep just
        // the failed handles and the generation's charge for one later retry.
        internal sealed class Cleanup
        {
            private static readonly HashSet<Cleanup> failed=new();
            private static List<Cleanup>? retry;
            private readonly Action?[] handles;
            private Action? complete;
            internal static bool Blocked=>failed.Count!=0;

            internal Cleanup(Action? complete,params Action?[] handles)
            {
                this.complete=complete;
                this.handles=handles;
            }

            private void Keep(Exception issue)
            {
                if(!failed.Add(this)) return;
                (retry??=new List<Cleanup>()).Add(this);
                Debug.LogWarning("Plant cleanup retained a failed disposer. "+issue.Message);
            }

            internal void Run()
            {
                Exception? issue=null;
                for(int i=0;i<handles.Length;i++)
                {
                    try { handles[i]?.Invoke(); handles[i]=null; }
                    catch(Exception error) { issue??=error; }
                }
                if(issue==null)
                {
                    try { complete?.Invoke(); complete=null; }
                    catch(Exception error) { issue=error; }
                }
                if(issue!=null) Keep(issue);
                else failed.Remove(this);
            }

            internal static void Finish(Action release)
            {
                try { release(); }
                catch(Exception error) { new Cleanup(null,release).Keep(error); }
            }

            internal static void Retry()
            {
                var pending=retry;
                retry=null;
                if(pending!=null) foreach(var entry in pending) entry.Run();
            }
        }

        // GraphicsFence.passed checks both capabilities for the only
        // supported Unity 6.7 fence type. Metal can report just the first.
        internal static Completion SelectCompletion(bool fences,bool asyncCompute,bool readback) =>
            fences && asyncCompute ? Completion.Fence : readback ? Completion.Readback : Completion.Unsupported;

        internal static Completion DeviceCompletion => SelectCompletion(SystemInfo.supportsGraphicsFence,
            SystemInfo.supportsAsyncCompute,SystemInfo.supportsAsyncGPUReadback);

        // Several camera contexts may consume one page. An earlier callback
        // cannot release a subsequent context's region. Errors retire the page.
        internal struct Markers
        {
            internal int Pending { get; private set; }
            internal bool Failed { get; private set; }
            internal bool Closed { get; private set; }
            internal bool Complete => Pending==0 && !Failed && !Closed;
            private Action? release;
            internal void Submit()
            {
                if (Closed) throw new ObjectDisposedException(nameof(Markers));
                Pending++;
            }
            internal void Resolve(bool error)
            {
                if (Pending<=0) throw new InvalidOperationException("Unexpected plant completion.");
                Pending--;
                Failed|=error;
                if (Pending==0 && Closed) Finish();
            }
            internal void Close(Action dispose)
            {
                if (Closed) return;
                Closed=true;
                release=dispose;
                if (Pending==0) Finish();
            }
            private void Finish()
            {
                Cleanup.Finish(release!);
                release=null;
            }
        }

        // Track only the requests we own. A normal frame never waits. The
        // batch Editor probe and final application quit may have no later
        // player loop in which Unity can deliver the completion callback.
        internal sealed class Readback
        {
            private static readonly HashSet<Readback> pending=new();
            private readonly Action<AsyncGPUReadbackRequest> consume,callback;
            private AsyncGPUReadbackRequest request;
            private Readback? other;
            private bool active;

            internal Readback(Action<AsyncGPUReadbackRequest> consume)
            {
                this.consume=consume;
                callback=Complete;
            }

            internal void Request(GraphicsBuffer source,int size,int offset=0)
            {
                // Separate slots allow two cameras to complete out of order.
                if(active)
                {
                    (other??=new Readback(consume)).Request(source,size,offset);
                    return;
                }
                active=true;
                pending.Add(this);
                try { request=AsyncGPUReadback.Request(source,size,offset,callback); }
                catch { active=false; pending.Remove(this); throw; }
            }

            private void Complete(AsyncGPUReadbackRequest result)
            {
                if(!active) return;
                active=false;
                pending.Remove(this);
                consume(result);
            }

            internal void Finish()
            {
                if(active)
                {
                    request.WaitForCompletion();
                    // WaitForCompletion can run the callback itself.
                    if(active && request.done) Complete(request);
                    if(active) throw new InvalidOperationException("GPU readback did not complete.");
                }
                other?.Finish();
            }

            internal static void FinishOwned()
            {
                foreach(var reader in new List<Readback>(pending))
                    try { reader.Finish(); }
                    catch(Exception error) { Debug.LogException(error); }
            }
        }

        // One generation owns the last camera signal and every auxiliary
        // readback. A failed signal poisons reuse. Disposal additionally needs
        // a successful marker after the final draw, even if all older reads
        // have finished. Keep failed generations alive until that proof.
        internal sealed class Consumption
        {
            private static readonly HashSet<Consumption> retiring=new();
            private static bool quitting;
            private readonly Completion method=DeviceCompletion;
            private readonly Action<Completion>? issued;
            private readonly Action? fault;
            private Readback? readers,terminal;
            private GraphicsFence fence;
            private Markers markers;
            private bool fenced,failedSignal,detached,retried;
            private Action? release;
            private GraphicsBuffer? last;
            internal bool Retired=>detached || failedSignal || markers.Failed;
            internal int Pending=>markers.Pending;
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            internal long Resolved { get; private set; }
#endif
            internal bool Complete
            {
                get
                {
                    if(Retired || !markers.Complete) return false;
                    try
                    {
#if UNITY_EDITOR
                        if(InspectFencePassed!=null) return InspectFencePassed();
#endif
                        return !fenced || fence.passed;
                    }
                    catch(Exception issue) when(SignalError(issue))
                    {
                        Fault();
                        return false;
                    }
                }
            }

            internal Consumption(Action<Completion>? issued=null,Action? fault=null)
            {
                this.issued=issued;
                this.fault=fault;
            }

            [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
            private static void Register()
            {
                quitting=false;
                Application.quitting-=Quit;
                Application.quitting+=Quit;
            }

            private static void Quit()
            {
                quitting=true;
                Cleanup.Retry();
                // No synchronous wait has a timeout. If a catalogue is already
                // blocked, preserve the unresolved owners through GPU shutdown.
                if(RidgePlanting.StorageBlocked)
                {
                    Debug.LogWarning("Plant retirement blocked. Keeping unconfirmed buffers through graphics shutdown.");
                    return;
                }
                Readback.FinishOwned();
                // Includes cuts awaiting end-of-frame and generations for
                // which even the independent recovery marker was rejected.
                foreach(var holder in new List<Consumption>(retiring)) holder.FinishAtExit();
            }

            internal Action<bool> Hold()
            {
                if(detached) throw new ObjectDisposedException(nameof(Consumption));
                markers.Submit();
                bool done=false;
                return error=>{
                    if(done) throw new InvalidOperationException("Repeated GPU reader completion.");
                    done=true;
                    if(error) fault?.Invoke();
                    markers.Resolve(error);
                };
            }

            private void Issued(Completion kind)
            {
                if(issued!=null) { issued(kind); return; }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(kind==Completion.Fence) fences++;
                else requested++;
#endif
            }

            private void Fault()
            {
                failedSignal=true;
                if(fault!=null) { fault(); return; }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                failed++;
#endif
            }

            private static bool SignalError(Exception issue) =>
                issue is UnityException or ArgumentException or InvalidOperationException or
                    NotSupportedException or OutOfMemoryException;

            internal bool Seal(GraphicsBuffer source)
            {
                if(Retired || quitting) return false;
                try
                {
                    if(method==Completion.Fence)
                    {
                        fence=Graphics.CreateGraphicsFence(GraphicsFenceType.AsyncQueueSynchronisation,
                            SynchronisationStageFlags.AllGPUOperations);
                        fenced=true;
                    }
                    else if(method==Completion.Readback)
                    {
                        markers.Submit();
                        try { (readers??=new Readback(Resolve)).Request(source,sizeof(uint)); }
                        catch { markers.Resolve(true); throw; }
                    }
                    else throw new NotSupportedException("No GPU completion signal.");
                    Issued(method);
                    return true;
                }
                catch(Exception error) when(SignalError(error))
                {
                    Fault();
                    return false;
                }
            }

            private bool ReadFailed(AsyncGPUReadbackRequest result)
            {
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if(result.done) Resolved++;
#endif
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(issued==null && result.done) completed++;
#endif
                return !result.done || result.hasError;
            }

            private void Resolve(AsyncGPUReadbackRequest result)
            {
                bool error=ReadFailed(result);
                if(error) Fault();
                markers.Resolve(error);
            }

            internal void Retire(GraphicsBuffer? source,bool thisFrame,Action dispose)
            {
                if(detached) return;
                detached=true;
                if(source==null) { markers.Close(dispose); return; }
                last=source;
                release=dispose;
                retiring.Add(this);
                if(quitting) FinishAtExit();
#if UNITY_EDITOR
                else if(thisFrame && InspectNextFrame!=null) InspectNextFrame(Prove);
#endif
                else if(thisFrame && Application.isPlaying) AfterCameras(Time.frameCount);
                else Prove();
            }

            // A detached owner cannot observe later explicit render requests
            // from another end-of-frame subscriber. Wait for the frame to
            // advance before inserting the final proof on the graphics queue.
            private async void AfterCameras(int submitted)
            {
                try
                {
                    while(last!=null && submitted==Time.frameCount)
                        await Awaitable.NextFrameAsync(Application.exitCancellationToken);
                }
                catch(OperationCanceledException) { FinishAtExit(); return; }
                if(last!=null) Prove();
            }

            // Never reuse an older camera's successful fence after failure.
            // Prefer a fresh readback when recovering from a failed fence.
            private async void Prove()
            {
                try
                {
#if UNITY_EDITOR
                    if(InspectFinal!=null) { InspectFinal(Final); return; }
#endif
                    if(method==Completion.Readback || (retried && SystemInfo.supportsAsyncGPUReadback))
                    {
                        (terminal??=new Readback(result=>Final(ReadFailed(result)))).Request(last!,sizeof(uint));
                        Issued(Completion.Readback);
                        return;
                    }
                    var final=Graphics.CreateGraphicsFence(GraphicsFenceType.AsyncQueueSynchronisation,
                        SynchronisationStageFlags.AllGPUOperations);
                    Issued(Completion.Fence);
                    while(last!=null && !final.passed)
                    {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                        if(issued==null) deferredFrames++;
#endif
                        await Awaitable.NextFrameAsync(Application.exitCancellationToken);
                    }
                }
                catch(OperationCanceledException) { FinishAtExit(); return; }
                catch(Exception error) when(SignalError(error)) { Final(true); return; }
                Final(false);
            }

            private void Final(bool error)
            {
                if(last==null) return;
                if(error)
                {
                    Fault();
                    if(!retried && !quitting)
                    {
                        retried=true;
                        terminal=null;
                        Prove();
                        return;
                    }
#if UNITY_EDITOR
                    if(InspectFinal!=null) return;
#endif
                    Debug.LogWarning("GPU completion failed twice. Retaining the detached page until shutdown.");
                    return;
                }
                last=null;
                markers.Close(release!);
                release=null;
                retiring.Remove(this);
            }

            // Only the explicit Editor probe and application shutdown may
            // wait. On fence-only devices flush the buffer and check a new
            // fence after the last draw, never the older camera's fence.
            private void Confirm(GraphicsBuffer source)
            {
                if(SystemInfo.supportsAsyncGPUReadback)
                {
                    var request=AsyncGPUReadback.Request(source,sizeof(uint),0);
                    Issued(Completion.Readback);
                    request.WaitForCompletion();
                    if(!ReadFailed(request)) return;
                }
                else
                {
                    var final=Graphics.CreateGraphicsFence(GraphicsFenceType.AsyncQueueSynchronisation,
                        SynchronisationStageFlags.AllGPUOperations);
                    Issued(Completion.Fence);
                    source.GetData(new uint[1],0,0,1);
                    if(final.passed) return;
                }
                throw new InvalidOperationException("No final GPU completion proof.");
            }

            // If even this fails, retain ownership through graphics shutdown.
            private void FinishAtExit()
            {
                if(last==null) return;
                if(RidgePlanting.StorageBlocked && (quitting || Application.exitCancellationToken.IsCancellationRequested)) return;
                try
                {
                    // A shutdown flush cannot stand in for a previously queued
                    // terminal callback. Consume it before the synchronous proof.
                    terminal?.Finish();
                    if(last==null) return;
                    Confirm(last);
                }
                catch(Exception error) when(SignalError(error))
                {
                    Fault();
                    Debug.LogException(error);
                    return;
                }
                Final(false);
            }

#if UNITY_EDITOR
            internal Action<Action<bool>>? InspectFinal;
            internal Action<Action>? InspectNextFrame;
            internal Func<bool>? InspectFencePassed;
            internal void FinishProbe(GraphicsBuffer source)
            {
                readers?.Finish();
                if(fenced && !fence.passed) Confirm(source);
                if(!Complete) throw new InvalidOperationException("Unconfirmed GPU page probe.");
            }
            internal void FinishInspection()
            {
                readers?.Finish();
                terminal?.Finish();
                FinishAtExit();
            }
#endif
        }
    }

    internal sealed partial class RidgePlantSubmission
    {
        // One activated generation includes all live and detached input pages.
        // Share the tested plant ceiling. Never allocate a world-size site table.
        internal const long BufferBudget=104L*1024*1024;

        // One group scans two single-lens runs of the same mesh. Controls exercise
        // partial runs, different lens masks and zero survivors. The CPU supplies
        // only viewer-authorized, already costed candidates, never public probes,
        // shared colour draws, shadow casters or private material overrides.
        internal sealed class Viewer : IDisposable
        {
            internal static readonly StorageBudget Budget=new("view");
            // The configured depth bounds storage. Metal does not promise a
            // callback within maxQueuedFrames. Only a completed reader frees it.
            internal const int MaxPages=4;
            internal static int DevicePages=>Math.Max(1,QualitySettings.maxQueuedFrames)+1;
            internal const int Lanes=8*sizeof(uint);
            internal const string Resource="Valley/RidgePlantNormals";
            internal const string Entry="SelectPlantView";

            [StructLayout(LayoutKind.Sequential)]
            internal readonly struct Site
            {
                internal readonly Vector4 Centre,Extent;
                internal Site(Bounds box,int lens)
                {
                    if(lens!=1 && lens!=2) throw new ArgumentOutOfRangeException(nameof(lens));
                    var centre=box.center;
                    var extent=box.extents;
                    Centre=new Vector4(centre.x,centre.y,centre.z,lens);
                    Extent=new Vector4(extent.x,extent.y,extent.z,0);
                }
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct Run
            {
                internal int First,Length,Other,Command;
                internal uint IndexCount,StartIndex,BaseVertex,Lens;
            }

            private struct Slot
            {
                internal int First,Length,Written,Lens;
                internal Mesh Mesh;
                internal Material Material;
                internal Camera Camera;
            }

            // Charge both sides of every mirrored input plus the dirty bits
            // and worst alternating ranges in RidgeMetalTable. Include one
            // temporary replacement while a smaller, completed page is grown.
            internal static long Bytes(int rows,int batches,int depth)
            {
                if(rows<=0 || batches<=0 || depth<1 || depth>MaxPages)
                    throw new ArgumentOutOfRangeException(nameof(rows));
                long input=(long)rows*(MatrixBytes+NormalBytes+Marshal.SizeOf<Site>())+
                    (long)batches*Marshal.SizeOf<Run>();
                long changes=(3L*rows+batches)*(sizeof(int)+sizeof(byte))+4L*16;
                long output=(long)rows*sizeof(uint)+(long)batches*Args.size;
                return input+(long)batches*Args.size+(depth+1L)*(2*input+changes+output);
            }

            // Bytes is affine in the row count for a fixed command limit.
            // Reserve every actual page plus the existing replacement allowance.
            // The tables allocate only the eligible rows passed to Prepare.
            internal static (int Rows,int Batches) PageCapacity(int pages)
            {
                if(pages<1 || pages>MaxPages) return default;
                var (rows,batches)=RidgePlanting.Submissions.ViewCapacity;
                long first=Bytes(1,batches,pages);
                if(first>BufferBudget) return default;
                long perRow=Bytes(2,batches,pages)-first;
                return ((int)Math.Min(rows,1+(BufferBudget-first)/perRow),batches);
            }

            internal (int Rows,int Batches) Capacity=>(poses.Length,slots.Length);

            internal static bool Fits((int Rows,int Batches) capacity,int rows,int batches) =>
                rows>0 && rows<=capacity.Rows && batches>0 && batches<=capacity.Batches;

            internal static bool Supported(bool device,int queued,long bytes,int rows,int batches) =>
                device && queued>=1 && queued<=MaxPages && rows>0 && batches>0 &&
                2*RidgePlanting.Capacity<=Lanes*Lanes && batches<=ushort.MaxValue &&
                (long)rows*MatrixBytes<=bytes && (long)batches*Marshal.SizeOf<Run>()<=bytes &&
                Bytes(rows,batches,queued)<=BufferBudget;

            internal static bool CanOpen(int rows,int batches) =>
                Budget.Count==0 && Supported(RidgeWalkerCompute.Supported &&
                    DeviceCompletion!=Completion.Unsupported,DevicePages,
                    SystemInfo.maxGraphicsBufferSize,rows,batches);

            internal static bool Eligible(in RenderParams draw,Mesh mesh,int kind,Material wood,Material leaves)
            {
                var material=draw.material;
                return (kind==1 || kind==2) && draw.shadowCastingMode==ShadowCastingMode.Off &&
                    draw.matProps==null && draw.lightProbeUsage==LightProbeUsage.Off &&
                    draw.receiveShadows && (material==wood || material==leaves) &&
                    (uint)draw.layer<32 && material.renderQueue==(int)RenderQueue.Geometry &&
                    material.enableInstancing && material.shader.name=="Crossing/ValleySurface" &&
                    material.shader.keywordSpace.FindKeyword(Keyword).isValid &&
                    !material.IsKeywordEnabled(Keyword) &&
                    Compatible(material.GetFloat("_Surface"),material.GetFloat("_BronzeFinish")) &&
                    mesh.subMeshCount==1 && mesh.GetTopology(0)==MeshTopology.Triangles;
            }

            internal static int Kernel(ComputeShader shader)
            {
                if(!shader || !shader.HasKernel(Entry)) throw new InvalidOperationException("Missing plant view kernel.");
                int index=shader.FindKernel(Entry);
                shader.GetKernelThreadGroupSizes(index,out var x,out var y,out var z);
                if(x!=Lanes || y!=1 || z!=1 || !shader.IsSupported(index))
                    throw new InvalidOperationException("Unqualified plant view kernel.");
                return index;
            }

            private readonly RidgeMetalFrame frame;
            private readonly StorageBudget.Reservation charge;
            private readonly RidgeMetalTable<Matrix4x4> matrices;
            private readonly RidgeMetalTable<Normals> axes;
            private readonly RidgeMetalTable<Site> sites;
            private readonly RidgeMetalTable<Run> groups;
            private readonly RidgeMetalTable<uint> visible;
            private readonly RidgeMetalTable<Args> commands;
            private readonly ComputeShader shader;
            private readonly int kernel;
            private readonly Slot[] slots;
            private readonly Vector4[] planes=new Vector4[12];
            private readonly MaterialPropertyBlock props=new();
            private NativeArray<Matrix4x4> poses;
            private NativeArray<Normals> normals;
            private NativeArray<Site> bounds;
            private NativeArray<Run> runs;
            // Read-only after allocation. Never seed a draw or a visible row.
            private NativeArray<Args> empty;
            private Material? bark,leaves;
            private Material? sourceWood,sourceFoliage;
            private GraphicsBuffer? arguments;
            private int rowCount,groupCount,slotCount,emitted;
            private RidgePresentationFrame sample;
            private Camera? camera,mirror;
            private bool open,disposed,retiring;
            private static Viewer? tracked;
            private Admission admission;

            // Pack a direct turn against the actual routed cost. One full turn
            // remains one full envelope per device page. Account for at least
            // a quarter even with tiny packets, bounding camera overhead too.
            // This cannot acquire, overwrite or release any indexed storage.
            internal const int FullPacket=4;
            internal static int DirectCost(in PlantRoutes routes,in PlantPass.Limit limit)
            {
                static int Share(long used,long available)
                {
                    if(used<0 || used>available) throw new StorageUnavailable("Invalid direct plant cost.");
                    return used==0 ? 0 : checked((int)(1+(used*FullPacket-1)/available));
                }
                if(!limit.Known) throw new StorageUnavailable("Unknown direct plant envelope.");
                int charge=Math.Max(1,Share(routes.Work.Rows,limit.Rows)); // pose bytes scale with rows
                charge=Math.Max(charge,Share(routes.Work.Batches,limit.Batches));
                charge=Math.Max(charge,Share(routes.Work.Indices,limit.Indices));
                charge=Math.Max(charge,Share(routes.Work.CasterIndices,limit.CasterIndices));
                charge=Math.Max(charge,Share(Math.Max(routes.MainShadow,routes.MirrorShadow),limit.CasterIndices));
                charge=Math.Max(charge,Share(checked(routes.MainIndices+routes.MirrorIndices),limit.FaceIndices));
                return Math.Max(charge,Share(Math.Max(routes.MainIndices,routes.MirrorIndices),limit.PeakIndices));
            }

            internal static Action<bool,int,int,int>? InspectBusy;

            internal struct Admission
            {
                private int charged,packets;
                private int? directFrame;
                private ulong directSession,directSequence;
                internal bool Stalled { get; private set; }

                private void Pending(int depth,int cost,bool cut)
                {
                    if(cost<1 || cost>FullPacket || depth<1 || depth>MaxPages)
                        throw new StorageUnavailable("Invalid direct plant grant.");
                    if(!Stalled && cost<=depth*FullPacket-charged)
                    {
                        charged+=cost;
                        packets++;
                        InspectBusy?.Invoke(cut,packets,charged,depth);
                        return;
                    }
                    Stalled=true;
                    throw new StorageUnavailable($"Plant GPU queue stopped advancing. cut={cut} packets={packets} charge={charged}+{cost}/{depth*FullPacket}");
                }

                // A retiring owner cannot provide another indexed page. A cut
                // must not reset the queue turn already spent on busy pages.
                internal void RequireReady(bool retiring,int depth)
                {
                    if(!retiring) return;
                    Pending(depth,FullPacket,true);
                    throw new StorageUnavailable("Plant viewer awaiting GPU retirement.");
                }

                // Charge once, after the new view has packed all its own rows.
                // Do not retain its report on the retiring owner.
                internal void DirectCut(int frame,int depth,long errors,
                    in RidgePresentationFrame grant,in RidgePresentationFrame current,int cost)
                {
                    if(errors!=0 || Stalled) throw new StorageUnavailable("Plant GPU proof failed.");
                    bool lobby=grant.Report==null && current.Report==null;
                    if(directFrame==frame || (!lobby && (!Current(grant,current) ||
                        (directFrame.HasValue && grant.Session==directSession && grant.Sequence<=directSequence))))
                        throw new StorageUnavailable("Rejected stale plant viewer during GPU retirement.");
                    Pending(depth,cost,true);
                    directFrame=frame;
                    directSession=grant.Session;
                    directSequence=grant.Sequence;
                }

                internal bool Accept(bool opened,long before,long after,int depth,long errors,int cost)
                {
                    if(errors!=0 || Stalled) throw new StorageUnavailable("Plant GPU proof failed.");
                    if(opened) { charged=packets=0; return true; }
                    if(before==after) throw new StorageUnavailable("Rejected plant GPU grant.");
                    Pending(depth,cost,false);
                    return false;
                }
            }

            internal static bool Blocked=>Budget.Blocked || (tracked!=null &&
                (tracked.frame.Errors!=0 || tracked.admission.Stalled));

            internal static void CheckStorage(bool direct)
            {
                Budget.Check(direct);
                if(Blocked) throw new StorageUnavailable("Plant viewer storage is quarantined.");
            }

            internal static bool DirectWhileRetiring(in RidgePresentationFrame grant,in RidgePresentationFrame current,int cost)
            {
                var owner=tracked;
                if(owner==null || !owner.retiring) return false;
                CheckStorage(true);
                if(Budget.Count!=1) throw new StorageUnavailable("Invalid retiring plant viewer charge.");
                owner.admission.DirectCut(Time.frameCount,owner.frame.Depth,owner.frame.Errors,grant,current,cost);
                return true;
            }

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            // No additional reads. Count observed callbacks, including the
            // terminal proof at exit, rather than assuming issuance completed.
            private bool reported;
            private void Collect()
            {
                if(reported) return;
                reported=true;
                fences+=frame.Fences;
                requested+=frame.Readbacks;
                completed+=frame.ResolvedReadbacks;
                failed+=frame.Errors;
                uploadedBytes+=frame.BytesUploaded;
                sharedBytes+=frame.SharedInputBytes;
                inputWrites+=frame.DirtyRanges;
                inputSeeds+=frame.InputSeeds;
                mergedRanges+=frame.MergedRanges;
            }
            internal static void FinishReport()
            {
                tracked?.Dispose();
                tracked?.Collect();
                if(Budget.Count!=0 || Blocked || Cleanup.Blocked) failed++;
            }
#endif

            internal Viewer(int rows,int batches)
            {
                if(tracked!=null) tracked.admission.RequireReady(tracked.retiring,tracked.frame.Depth);
                if(!CanOpen(rows,batches)) throw new InvalidOperationException("Unadmitted plant view storage.");
                shader=Resources.Load<ComputeShader>(Resource);
                kernel=Kernel(shader);
                slots=new Slot[batches];
                frame=new RidgeMetalFrame();
                try
                {
                    charge=Budget.Reserve(Bytes(rows,batches,frame.Depth),BufferBudget);
                    matrices=new(frame);
                    axes=new(frame);
                    sites=new(frame);
                    groups=new(frame);
                    visible=new(frame);
                    commands=new(frame,GraphicsBuffer.Target.Structured|GraphicsBuffer.Target.IndirectArguments);
                    poses=new NativeArray<Matrix4x4>(rows,Allocator.Persistent);
                    normals=new NativeArray<Normals>(rows,Allocator.Persistent);
                    bounds=new NativeArray<Site>(rows,Allocator.Persistent);
                    runs=new NativeArray<Run>(batches,Allocator.Persistent);
                    empty=new NativeArray<Args>(batches,Allocator.Persistent,NativeArrayOptions.ClearMemory);
                    tracked=this;
                }
                catch { Dispose(); throw; }
            }

            internal static bool Current(in RidgePresentationFrame expected,in RidgePresentationFrame next) =>
                expected.Report!=null && expected.Report.IsPublished && ReferenceEquals(expected.Report,next.Report) &&
                expected.Sequence==next.Sequence && expected.Session==next.Session &&
                expected.Seconds==next.Seconds && expected.Delta==next.Delta;

            internal void Begin(in RidgePresentationFrame grant,Camera main,Camera? water,
                Material wood,Material foliage)
            {
                if(disposed || open || !main || !Current(grant,grant))
                    throw new InvalidOperationException("Invalid plant camera grant.");
                Array.Clear(slots,0,slotCount);
                sample=grant;
                camera=main;
                mirror=water;
                sourceWood=wood;
                sourceFoliage=foliage;
                rowCount=slotCount=groupCount=emitted=0;
                arguments=null;
            }

            internal int Add(in RenderParams draw,Mesh mesh,int kind,int count)
            {
                if(open || disposed || !draw.camera || draw.camera!=(kind==1 ? camera : mirror) ||
                    !Eligible(draw,mesh,kind,sourceWood!,sourceFoliage!) ||
                    count<1 || count>RidgePlanting.Capacity || count>poses.Length-rowCount || slotCount>=slots.Length)
                    throw new InvalidOperationException("Invalid plant view run.");
                slots[slotCount]=new Slot { First=rowCount,Length=count,Lens=kind,
                    Mesh=mesh,Camera=draw.camera,Material=draw.material };
                var previous=groupCount==0 ? default : runs[groupCount-1];
                if(groupCount>0 && previous.Other==0 && previous.Lens!=kind &&
                    slots[previous.Command].Mesh==mesh)
                {
                    previous.Other=count;
                    runs[groupCount-1]=previous;
                }
                else runs[groupCount++]=new Run { First=rowCount,Length=count,Command=slotCount,
                    IndexCount=mesh.GetIndexCount(0),StartIndex=mesh.GetIndexStart(0),
                    BaseVertex=mesh.GetBaseVertex(0),Lens=(uint)kind };
                rowCount+=count;
                return slotCount++;
            }

            internal void AddSite(int command,Matrix4x4 pose,Bounds box)
            {
                if((uint)command>=(uint)slotCount || open || disposed)
                    throw new InvalidOperationException("Invalid plant site owner.");
                ref var slot=ref slots[command];
                if(slot.Written>=slot.Length) throw new InvalidOperationException("Overfull plant view run.");
                int i=slot.First+slot.Written++;
                bounds[i]=new Site(box,slot.Lens);
                if(!pose.Equals(poses[i]) || pose.m33!=1)
                {
                    if(!Normals.TryAffine(pose,out var normal))
                        throw new InvalidOperationException("Singular plant pose.");
                    poses[i]=pose;
                    normals[i]=normal;
                }
            }

            // The same kernel and bindings serve independent Metal readback tests.
            internal static void Dispatch(ComputeShader shader,int kernel,GraphicsBuffer sites,
                GraphicsBuffer ranges,GraphicsBuffer visible,GraphicsBuffer args,NativeArray<Args> empty,
                int count,int batches,int size,Vector4[] planes)
            {
                if(!empty.IsCreated || empty.Length<batches || size<=0 || size>sites.count || size>visible.count || count<1 || count>ranges.count ||
                    batches<count || batches>2*count || batches>args.count || planes.Length!=12 ||
                    sites.stride!=Marshal.SizeOf<Site>() || ranges.stride!=Marshal.SizeOf<Run>() ||
                    visible.stride!=sizeof(uint) || args.stride!=Args.size || sites==ranges ||
                    visible==args || (args.target&GraphicsBuffer.Target.IndirectArguments)==0)
                    throw new ArgumentException("Invalid plant GPU view bindings.");
                // Claim an exclusive page only after the previous readers finish.
                // Reset every addressable command independently of the kernel.
                // In particular, a dead dispatch cannot reveal stale visible IDs.
                args.SetData(empty,0,0,batches);
                if(!shader || kernel<0) throw new ArgumentException("Missing plant GPU view kernel.");
                shader.SetInt("_PlantSiteCount",size);
                shader.SetInt("_PlantCommandCount",batches);
                shader.SetInt("_PlantArmCapacity",RidgePlanting.Capacity);
                shader.SetVectorArray("_PlantViewPlanes",planes);
                shader.SetBuffer(kernel,"_PlantSites",sites);
                shader.SetBuffer(kernel,"_PlantRuns",ranges);
                shader.SetBuffer(kernel,"_PlantVisible",visible);
                shader.SetBuffer(kernel,"_PlantCommands",args);
                shader.Dispatch(kernel,count,1,1);
            }

            internal bool Prepare(in RidgePresentationFrame grant,Plane[] primary,Plane[] reflected,int cost)
            {
                if(!Current(sample,grant) || open || disposed || slotCount==0 ||
                    primary.Length!=6 || reflected.Length!=6)
                    throw new InvalidOperationException("Stale plant viewer.");
                for(int i=0;i<slotCount;i++)
                    if(slots[i].Written!=slots[i].Length || !slots[i].Camera)
                        throw new InvalidOperationException("Incomplete plant GPU run.");
                for(int i=0;i<planes.Length;i++)
                {
                    var plane=i<6 ? primary[i] : reflected[i-6];
                    planes[i]=new Vector4(plane.normal.x,plane.normal.y,plane.normal.z,plane.distance);
                }
                long before=frame.Busy;
                open=frame.TryBegin(grant);
                if(!admission.Accept(open,before,frame.Busy,frame.Depth,frame.Errors,cost)) return false;
                if(!visible.TryOutput(rowCount,grant,out var rows) ||
                    !matrices.TryUpload(poses,rowCount,grant,out var transforms) ||
                    !axes.TryUpload(normals,rowCount,grant,out var normalsBuffer) ||
                    !sites.TryUpload(bounds,rowCount,grant,out var coverage) ||
                    !groups.TryUpload(runs,groupCount,grant,out var work))
                    throw new StorageUnavailable("Incomplete plant GPU input claim.");
                Refresh(ref bark,sourceWood!);
                Refresh(ref leaves,sourceFoliage!);
                props.SetBuffer("_PlantPoses",transforms);
                props.SetBuffer("_PlantNormals",normalsBuffer);
                props.SetBuffer("_PlantRows",rows);
                // Bind the issued commands last so the owner reads the output
                // page itself when proving completion after the last camera.
                if(!commands.TryOutput(slotCount,grant,out var args))
                    throw new StorageUnavailable("Incomplete plant GPU command claim.");
                Dispatch(shader,kernel,coverage,work,rows,args,empty,groupCount,slotCount,rowCount,planes);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // Only the four indexed input columns have resident mirrors.
                // Command clears are mandatory independent writes on every page.
                offeredBytes+=(long)rowCount*(MatrixBytes+NormalBytes+Marshal.SizeOf<Site>())+
                    (long)groupCount*Marshal.SizeOf<Run>();
                resetBytes+=(long)slotCount*Args.size;
#endif
                arguments=args;
                return true;
            }

            private static void Refresh(ref Material? paint,Material source)
            {
                if(!paint) paint=new Material(source) { hideFlags=HideFlags.HideAndDontSave };
                else paint!.CopyPropertiesFromMaterial(source);
                paint!.EnableKeyword(Keyword);
            }

            internal void Draw(in RidgePresentationFrame grant,int command,RenderParams draw,Mesh mesh)
            {
                if(!open || arguments==null || !Current(sample,grant) || command!=emitted ||
                    (uint)command>=(uint)slotCount) throw new InvalidOperationException("Stale plant command.");
                ref readonly var slot=ref slots[command];
                if(!draw.camera || draw.camera!=slot.Camera || draw.material!=slot.Material ||
                    mesh!=slot.Mesh || draw.shadowCastingMode!=ShadowCastingMode.Off)
                    throw new InvalidOperationException("Changed plant command binding.");
                props.SetInteger("_PlantFirst",slot.First);
                draw.matProps=props;
                draw.material=slot.Material==sourceWood ? bark! : leaves!;
                Graphics.RenderMeshIndirect(draw,mesh,arguments,1,command);
                emitted++;
            }

            internal void Verify()
            {
                if(!open || emitted!=slotCount || arguments==null)
                    throw new InvalidOperationException("Omitted plant command.");
            }

            internal void End()
            {
                if(open) frame.End();
                open=false;
                arguments=null;
                sample=default;
                camera=mirror=null;
            }

            private static void Release(Material? paint)
            {
                if(!paint) return;
                if(Application.isPlaying) UnityEngine.Object.Destroy(paint);
                else UnityEngine.Object.DestroyImmediate(paint);
            }

            public void Dispose()
            {
                if(disposed) return;
                disposed=true;
                End();
                // The tables own their copies. CPU staging can go immediately,
                // while the materials and byte reservation follow the last GPU reader.
                if(poses.IsCreated) poses.Dispose();
                if(normals.IsCreated) normals.Dispose();
                if(bounds.IsCreated) bounds.Dispose();
                if(runs.IsCreated) runs.Dispose();
                if(empty.IsCreated) empty.Dispose();
                retiring=true;
                frame.Dispose(()=>new Cleanup(Released,()=>Release(bark),()=>Release(leaves)).Run());
            }

            private void Released()
            {
                charge?.Dispose();
                if(tracked!=this) return;
                tracked=null;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                Collect();
#endif
            }
        }
    }

#if UNITY_EDITOR
    // Bounded upload, pose and completion probes for the Editor test suite.
    // Player cameras use the single admitted plan in RidgePlantBatches.
    internal sealed partial class RidgePlantSubmission : IDisposable
    {
        internal enum Preparation { Indirect, Jobs, Compute }

        // Plant populations are independent of the mobile actor ceiling.
        // Diagnostic budget for three in-flight frames. Each pose buffer
        // uses 2 MiB slabs. An 80 KiB argument page covers the measured
        // paired survey bound (2,954 indexed draws) with room for a switch.

        internal const int BlockRows=2*1024*1024/MatrixBytes;
        internal const long RowBytes=MatrixBytes+NormalBytes+MatrixBytes;
        // Include the shared Metal identity map in the maximum reservation.
        internal const long ScratchBytes=BlockRows*(MatrixBytes+NormalBytes+sizeof(byte)+sizeof(int));
        internal static readonly int MaxDraws=80*1024/GraphicsBuffer.IndirectDrawIndexedArgs.size;
        internal static readonly int PoolBlocks=(int)((BufferBudget-BufferBytes(0,Depth))/(BlockRows*RowBytes));
        // A single planting may occupy a full equal share. Opening, positioning
        // and settling a camera together can borrow unused blocks in the pool.
        internal static readonly int Blocks=PoolBlocks/Depth, Limit=Blocks*BlockRows;
        internal static long BufferBytes(int blocks,int pages) => ScratchBytes+
            (long)blocks*BlockRows*RowBytes+(long)(pages+1)*MaxDraws*GraphicsBuffer.IndirectDrawIndexedArgs.size;

        internal enum Refusal { Invalid, Rows, Commands, Boundary, InFlight, Retired,
            Properties, Shader, Surface, Variant, Materials }
        private readonly int[] refusals=new int[Enum.GetValues(typeof(Refusal)).Length];
        internal int Refused(Refusal reason) => refusals[(int)reason];
        private bool Reject(Refusal reason)
        {
            refusals[(int)reason]++;
            Fallbacks++;
            return false;
        }

        // Endpoint positions index possible matches only. A camera or survey
        // change can rewrite the middle of the same managed array in place.
        internal static (int,Vector3,Vector3) Key(ReadOnlySpan<Matrix4x4> rows)
        {
            static Vector3 Position(Matrix4x4 m) => new Vector3(m.m03,m.m13,m.m23);
            return (rows.Length,Position(rows[0]),Position(rows[rows.Length-1]));
        }

        internal static bool Same(ReadOnlySpan<Matrix4x4> a, ReadOnlySpan<Matrix4x4> b) =>
            MemoryMarshal.AsBytes(a).SequenceEqual(MemoryMarshal.AsBytes(b));

        // A position key can represent both high and low vegetation, or
        // an interior change between two views. Keep every allocated candidate
        // in the frame. Only the mirrored pose bytes can establish equivalence.
        internal sealed class Locations
        {
            internal delegate ReadOnlySpan<Matrix4x4> ReadRows(int start,int length);
            private readonly ReadRows read;
            private readonly Dictionary<(int,Vector3,Vector3),int> heads=new();
            private readonly (int Start,int Next)[] entries=new (int,int)[MaxDraws];
            private int used;

            internal Locations(ReadRows read) => this.read=read;

            internal void Clear()
            {
                heads.Clear();
                used=0;
            }

            internal void Remember(ReadOnlySpan<Matrix4x4> rows,int start)
            {
                if (used>=entries.Length) throw new InvalidOperationException("More resident ranges than draws.");
                var key=Key(rows);
                int next=heads.TryGetValue(key,out int head) ? head : -1;
                entries[used]=(start,next);
                heads[key]=used++;
            }

            internal bool Find(ReadOnlySpan<Matrix4x4> rows,out int start)
            {
                if (heads.TryGetValue(Key(rows),out int head))
                    for (int i=head;i>=0;i=entries[i].Next)
                    {
                        int candidate=entries[i].Start;
                        if (!Same(rows,read(candidate,rows.Length))) continue;
                        start=candidate;
                        return true;
                    }
                start=-1;
                return false;
            }
        }

        // A wood/canopy pair for each preparation and one survey turnover.
        // Extra dirty runs have 2 KiB of (offset,length) metadata. Beyond
        // this, transfer a complete span while keeping the exact change count.
        private const int MaterialLimit=2*(3+1);
        internal const int ExtraRanges=2*1024/(2*sizeof(int));
        private readonly Vector2Int[] ranges=new Vector2Int[1+ExtraRanges];
        private readonly Preparation mode;
        private readonly bool mapped;
        private readonly ComputeShader? compute;
        private readonly int kernel, groupSize;
        private readonly Page?[] pages=new Page[Depth];
        private readonly Stack<Block> idle=new(PoolBlocks);
        private int resident,peakReserved,peakBlocks;
        private Markers identityReaders;
        // At most one entry per accepted draw. Clear on every frame switch.
        private readonly Locations locations;
        internal long Reused { get; private set; }
        private readonly NativeArray<Matrix4x4> source;
        private readonly NativeArray<byte> changed;
        private readonly NativeArray<Normals> normals;
        private readonly Request[] draws=new Request[MaxDraws];
        private readonly GraphicsBuffer.IndirectDrawIndexedArgs[] commands=new GraphicsBuffer.IndirectDrawIndexedArgs[MaxDraws];
        private readonly MaterialPropertyBlock props=new();
        private readonly GraphicsBuffer? identity;
        private Page? page;
        private int frame=-1, count, pending, recorded;
        private int peakRows,peakCommands,peakGroups;
        private Refusal unavailable;
        private bool disposed;
        internal long Poses { get; private set; }
        internal long Changed { get; private set; }
        internal long Uploaded { get; private set; }
        internal long Writes { get; private set; }
        internal long FullTransfers { get; private set; }
        internal long CommandWrites { get; private set; }
        internal long PayloadBytes=>Uploaded*(compute!=null ? MatrixBytes : MatrixBytes+NormalBytes) +
            Draws*GraphicsBuffer.IndirectDrawIndexedArgs.size;
        internal int LeasedBlocks=>resident-idle.Count;
        internal long Draws { get; private set; }
        internal int Fallbacks { get; private set; }
        internal int Busy { get; private set; }

        [BurstCompile(FloatMode=FloatMode.Strict)]
        private struct Prepare : IJobParallelFor
        {
            [ReadOnly] public NativeArray<Matrix4x4> Source;
            public NativeArray<Matrix4x4> Prior;
            [WriteOnly] public NativeArray<byte> Dirty;
            [WriteOnly] public NativeArray<Normals> Output;
            public int Valid;
            public bool Gpu;

            public void Execute(int i)
            {
                var pose=Source[i];
                bool update=i>=Valid || !pose.Equals(Prior[i]);
                Dirty[i]=update ? (byte)1 : (byte)0;
                if (!update) return;
                Prior[i]=pose;
                if (!Gpu) Output[i]=Normals.Of(pose);
            }
        }

        internal static bool Next(ReadOnlySpan<byte> dirty,ref int cursor,out int start)
        {
            while (cursor<dirty.Length && dirty[cursor]==0) cursor++;
            start=cursor;
            while (cursor<dirty.Length && dirty[cursor]!=0) cursor++;
            return cursor>start;
        }

        // One upload per contiguous block, with a fixed allowance for extra disjoint
        // runs across the entire frame. Retain the exact change count even
        // when an alternating pattern makes a full transfer preferable.
        internal static int Plan(ReadOnlySpan<byte> dirty,Span<Vector2Int> runs,out int updates)
        {
            int cursor=0,n=0;
            updates=0;
            while (Next(dirty,ref cursor,out int start))
            {
                updates+=cursor-start;
                if (n<runs.Length) runs[n]=new Vector2Int(start,cursor-start);
                n++;
            }
            if (n<=runs.Length) return n;
            runs[0]=new Vector2Int(0,dirty.Length);
            return 1;
        }

        // A page can only be reused after the final submitted context that
        // read it. Frame age alone never grants write access to mapped bytes.
        internal struct Region
        {
            internal int Used, Presented, Draws, Valid, Extra, Capacity;
            internal bool Fenced;
            internal bool Open(bool passed,int blocks)
            {
                if ((uint)blocks>PoolBlocks) throw new ArgumentOutOfRangeException(nameof(blocks));
                if (Used!=0 && (!Fenced || !passed)) return false;
                Capacity=blocks*BlockRows;
                Valid=Used;
                Used=Presented=Draws=Extra=0;
                Fenced=false;
                return true;
            }

            // Never split a draw or wrap into another page's live memory.
            internal bool Place(ref int cursor,int rows,out int start)
            {
                start=cursor;
                if ((uint)cursor>Capacity || rows<=0 || rows>BlockRows) return false;
                int available=BlockRows-cursor%BlockRows;
                if (rows>available) start+=available;
                if (rows>Capacity-start) return false;
                cursor=start+rows;
                return true;
            }

            internal bool Fits(int count,int draws,int reused=0) =>
                count>0 && count<=Limit && draws>0 && draws<=count && draws<=MaxDraws-Draws &&
                (uint)reused<=count && (reused==0 || Used>0) && count-reused<=Capacity-Used;

            internal void Append(int count,int draws,int reused=0)
            {
                if (!Fits(count,draws,reused)) throw new ArgumentOutOfRangeException();
                Presented+=count;
                Used+=count-reused;
                Draws+=draws;
                Fenced=false;
            }
        }

        private sealed class Block
        {
            internal readonly NativeArray<Matrix4x4> Prior;
            internal readonly GraphicsBuffer Poses, NormalsBuffer;
            internal int Used,Valid;

            internal Block(bool mapped,bool gpu)
            {
                var usage=mapped ? GraphicsBuffer.UsageFlags.LockBufferForWrite : GraphicsBuffer.UsageFlags.None;
                Prior=new NativeArray<Matrix4x4>(BlockRows,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                Poses=new GraphicsBuffer(GraphicsBuffer.Target.Structured,usage,BlockRows,MatrixBytes);
                NormalsBuffer=new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    gpu ? GraphicsBuffer.UsageFlags.None : usage,BlockRows,NormalBytes);
            }

            internal void ReleaseWith(List<Action?> handles)
            {
                handles.Add(Prior.Dispose);
                handles.Add(Poses.Dispose);
                handles.Add(NormalsBuffer.Dispose);
            }
        }

        private sealed class Page : IDisposable
        {
            internal Region Span;
            private readonly Consumption readers=new();
            private readonly RidgePlantSubmission? owner;
            private bool disposed;
            internal bool Released { get; private set; }
#if UNITY_EDITOR
            internal bool Inspected;
            internal Action<bool> DeferReadback()=>readers.Hold();
            internal void FinishProbe()=>readers.FinishProbe(Args);
            internal void FinishInspection()=>readers.FinishInspection();
#endif
            internal readonly GraphicsBuffer Args;
            internal readonly Block?[] Storage=new Block?[PoolBlocks];
            internal int Cursor, Groups, Acquired;
            internal bool Retired => readers.Retired;
            private readonly Material?[] originals=new Material?[MaterialLimit], copies=new Material?[MaterialLimit];
            private int materials;

            internal Page(RidgePlantSubmission? owner=null)
            {
                if (DeviceCompletion==Completion.Unsupported) throw new NotSupportedException("No plant completion signal.");
                Args=new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments,MaxDraws,
                    GraphicsBuffer.IndirectDrawIndexedArgs.size);
                this.owner=owner;
                if (owner!=null) owner.identityReaders.Submit();
            }

            internal void Seal()
            {
                if (disposed) throw new ObjectDisposedException(nameof(Page));
                Span.Fenced=readers.Seal(Args);
            }

            internal bool Open(int blocks)
            {
                // A disabled lens or a skipped render context can leave the
                // previous submission without a marker. Open runs only when
                // the owner advances to another frame on this page.
                if (!disposed && Span.Used!=0 && !Span.Fenced && !readers.Retired) Seal();
                if (readers.Retired) { Dispose(); return false; }
                if (disposed || !Span.Open(Span.Fenced && readers.Complete,blocks)) return false;
#if UNITY_EDITOR
                Inspected=false;
#endif
                Cursor=Groups=0;
                Array.Clear(originals,0,materials);
                materials=0;
                return true;
            }

            internal Material? Variant(Material source)
            {
                for (int i=0;i<materials;i++) if (originals[i]==source) return copies[i];
                if (materials==MaterialLimit) return null;
                int slot=materials++;
                originals[slot]=source;
                var copy=copies[slot] ??= new Material(source) { hideFlags=HideFlags.HideAndDontSave };
                copy.CopyPropertiesFromMaterial(source);
                copy.EnableKeyword(Keyword);
                return copy;
            }

            public void Dispose()
            {
                if (disposed) return;
                disposed=true;
                // All blocks, material copies and the shared identity buffer
                // have the same GPU readers as the indirect arguments.
                bool queued=owner!=null && owner.page==this && owner.frame==Time.frameCount;
                bool seal=Span.Used>0 && (queued || !Span.Fenced || !readers.Complete);
#if UNITY_EDITOR
                if (Inspected) seal=false;
#endif
                readers.Retire(seal ? Args : null,seal && queued,Release);
            }

            private void Release()
            {
                var handles=new List<Action?>();
                foreach (var block in Storage) block?.ReleaseWith(handles);
                handles.Add(Args.Dispose);
                foreach (var copy in copies)
                    if (copy!=null)
                        handles.Add(()=>{
                            if (Application.isPlaying) UnityEngine.Object.Destroy(copy);
                            else UnityEngine.Object.DestroyImmediate(copy);
                        });
                var cleanup=new Cleanup(ReleasedPage,handles.ToArray());
                Array.Clear(Storage,0,Acquired);
                Array.Clear(originals,0,materials);
                Array.Clear(copies,0,copies.Length);
                cleanup.Run();
            }

            private void ReleasedPage()
            {
                Released=true;
                if (owner!=null)
                {
                    owner.resident-=Acquired;
                    owner.identityReaders.Resolve(false);
                }
            }
        }

        private struct Request
        {
            internal RenderParams Settings;
            internal Mesh Mesh;
            internal int Start,Physical;
            internal bool Reused;
        }

        private ReadOnlySpan<Matrix4x4> ResidentRows(int start,int length) =>
            page!.Storage[start/BlockRows]!.Prior.AsReadOnlySpan().Slice(start%BlockRows,length);

        internal RidgePlantSubmission(Preparation preparation,bool map)
        {
            locations=new Locations(ResidentRows);
            mode=preparation;
            mapped=map;
            if (mode==Preparation.Compute)
            {
                compute=Resources.Load<ComputeShader>("Valley/RidgePlantNormals");
                if (!compute) throw new InvalidOperationException("Missing plant normals kernel.");
                kernel=compute.FindKernel("PrepareNormals");
                compute.GetKernelThreadGroupSizes(kernel,out uint x,out uint y,out uint z);
                if (x==0 || y!=1 || z!=1) throw new InvalidOperationException("Plant dispatch layout.");
                groupSize=(int)x;
            }
            if (SystemInfo.graphicsDeviceType==GraphicsDeviceType.Metal)
            {
                // These diagnostic draws already have contiguous physical rows.
                var ids=new int[BlockRows];
                for (int i=0;i<ids.Length;i++) ids[i]=i;
                identity=new GraphicsBuffer(GraphicsBuffer.Target.Structured,ids.Length,sizeof(int));
                identity.SetData(ids);
                props.SetBuffer("_PlantRows",identity);
            }
            source=new NativeArray<Matrix4x4>(BlockRows,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
            changed=new NativeArray<byte>(BlockRows,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
            normals=new NativeArray<Normals>(BlockRows,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
        }

        internal bool Begin(int tick,int size,int batches)
        {
            if (disposed) throw new ObjectDisposedException(nameof(RidgePlantSubmission));
            if (pending!=0) throw new InvalidOperationException("Unfinished plant submission.");
            if (size==0 && batches==0) return false;
            if (size<=0 || batches<=0 || batches>size) return Reject(Refusal.Invalid);
            if (size>Limit) return Reject(Refusal.Rows);
            if (batches>MaxDraws) return Reject(Refusal.Commands);
            if (tick!=frame)
            {
                frame=tick;
                locations.Clear();
                int slot=(tick&int.MaxValue)%Depth;
                if (pages[slot]?.Released==true) pages[slot]=null;
                page=pages[slot] ??= new Page(this);
                if (!page.Open(PoolBlocks-resident+idle.Count+page.Acquired))
                {
                    unavailable=page.Retired ? Refusal.Retired : Refusal.InFlight;
                    page=null;
                    Busy++;
                }
                // Only completed pages return their leases. Prefer this page's
                // own prior prefix on reacquisition, then other idle storage.
                else while (page.Acquired>0)
                {
                    int index=--page.Acquired;
                    idle.Push(page.Storage[index]!);
                    page.Storage[index]=null;
                }
            }
            if (page==null) return Reject(unavailable);
            if (page.Retired) return Reject(Refusal.Retired);
            if (batches>MaxDraws-page.Span.Draws) return Reject(Refusal.Commands);
            pending=batches;
            count=size;
            recorded=0;
            return true;
        }

        internal void Add(RenderParams settings,Mesh mesh,int start,int length)
        {
            if (recorded>=pending || start!=(recorded==0 ? 0 :
                draws[recorded-1].Start+(int)commands[recorded-1].instanceCount) || length<=0 || length>count-start)
                throw new ArgumentOutOfRangeException(nameof(start));
            draws[recorded]=new Request { Settings=settings,Mesh=mesh,Start=start };
            commands[recorded++]=new GraphicsBuffer.IndirectDrawIndexedArgs {
                indexCountPerInstance=mesh.GetIndexCount(0), instanceCount=(uint)length,
                startIndex=mesh.GetIndexStart(0), baseVertexIndex=mesh.GetBaseVertex(0), startInstance=0
            };
        }

        private static void Upload<T>(GraphicsBuffer buffer,NativeArray<T> data,int start,int offset,int length,
            bool mapped) where T:unmanaged
        {
            if (!mapped) { buffer.SetData(data,start,offset,length); return; }
            var range=buffer.LockBufferForWrite<T>(offset,length);
            try { NativeArray<T>.Copy(data,start,range,0,length); }
            finally { buffer.UnlockBufferAfterWrite<T>(length); }
        }

        private void PreparePoses(Page owner,Block target,Matrix4x4[] poses,int first,int offset,int count)
        {
            if (offset!=target.Used || count>BlockRows-offset) throw new InvalidOperationException("Plant block overlap.");
            target.Used+=count;
            NativeArray<Matrix4x4>.Copy(poses,first,source,0,count);
            var job=new Prepare {
                Source=source, Prior=target.Prior.GetSubArray(offset,count),
                Valid=target.Valid-offset, Output=normals, Dirty=changed, Gpu=compute!=null
            };
            if (mode==Preparation.Jobs) job.Schedule(count,64).Complete();
            else for (int i=0;i<count;i++) job.Execute(i);
            var dirty=changed.AsReadOnlySpan().Slice(0,count);
            int runs=Plan(dirty,ranges.AsSpan(0,ranges.Length-owner.Span.Extra),out int updates);
            Changed+=updates;
            if (runs>1) owner.Span.Extra+=runs-1;
            if (runs==1 && ranges[0].y!=updates)
            {
                FullTransfers++;
                if (compute==null)
                    for (int i=0;i<count;i++) if (dirty[i]==0) job.Output[i]=Normals.Of(source[i]);
            }
            for (int i=0;i<runs;i++)
            {
                int start=ranges[i].x,length=ranges[i].y;
                Upload(target.Poses,source,start,offset+start,length,mapped);
                if (compute!=null)
                {
                    compute.SetInt("_PlantFirst",offset+start);
                    compute.SetInt("_PlantCount",length);
                    compute.SetBuffer(kernel,"_PlantPoses",target.Poses);
                    compute.SetBuffer(kernel,"_PlantOutput",target.NormalsBuffer);
                    compute.Dispatch(kernel,(length+groupSize-1)/groupSize,1,1);
                }
                else Upload(target.NormalsBuffer,normals,start,offset+start,length,mapped);
                Uploaded+=length;
                Writes++;
            }
        }

        private Block Acquire(Page owner,int index)
        {
            if (owner.Storage[index] is Block current) return current;
            if (index!=owner.Acquired || (idle.Count==0 && resident>=PoolBlocks))
                throw new InvalidOperationException("Invalid plant lease.");
            Block block;
            if (idle.Count!=0) block=idle.Pop();
            else
            {
                block=new Block(mapped,mode==Preparation.Compute);
                peakBlocks=Math.Max(peakBlocks,++resident);
            }
            // Unused tails left by draw boundaries were never initialized.
            block.Valid=block.Used;
            block.Used=0;
            owner.Storage[owner.Acquired++]=block;
            return block;
        }

#if UNITY_EDITOR
        // Exercise the actual device signal and a single nonblocking poll.
        // A busy page is a valid outcome, an unsupported query is not.
        internal static void ProbePageCompletion()
        {
            var target=new Page();
            try
            {
                target.Args.SetData(new GraphicsBuffer.IndirectDrawIndexedArgs[1]);
                target.Open(1);
                target.Span.Append(1,1);
                target.Seal();
                bool ready=target.Open(1);
                if (ready!=(target.Span.Used==0)) throw new InvalidOperationException("Unsafe page reuse.");
                // A batch Editor can exit before another callback or frame.
                // Preserve the nonblocking poll, then finish this probe only.
                target.FinishProbe();
            }
            finally
            {
                target.Dispose();
                target.FinishInspection();
            }
            if (!target.Released || target.Args.IsValid())
                throw new InvalidOperationException("Page probe retained its argument buffer.");
        }

        internal Action<RenderParams,Mesh,GraphicsBuffer,GraphicsBuffer,GraphicsBuffer,int,int>? Inspect;
        internal GraphicsBuffer? Identity=>identity;
        internal Action<bool> DeferReadback()
        {
            if(page==null || !page.Inspected) throw new InvalidOperationException();
            return page.DeferReadback();
        }
        // In the editor, Inspect replaces the draw and reads both buffers
        // synchronously. Only this isolated path may release without a fence.
        internal void CompleteInspection()
        {
            if (Inspect==null || pending!=0 || page==null) throw new InvalidOperationException();
            Inspect=null;
            page.Span.Fenced=true;
            page.Inspected=true;
        }
#endif
        internal bool Submit(Matrix4x4[] poses)
        {
            if (page==null || pending==0 || pending!=recorded ||
                draws[recorded-1].Start+commands[recorded-1].instanceCount!=count || count>poses.Length)
                throw new InvalidOperationException("Incomplete plant submission.");
            try
            {
                // Reject the entire planting before touching an in-flight
                // draw or consuming any part of this planting's row budget.
                int cursor=page.Cursor,reused=0;
                for (int i=0;i<recorded;i++)
                {
                    ref var draw=ref draws[i];
                    var original=draw.Settings.material;
                    if (draw.Settings.matProps!=null) return Reject(Refusal.Properties);
                    if (original.shader.name!="Crossing/ValleySurface") return Reject(Refusal.Shader);
                    if (!Compatible(original.GetFloat("_Surface"),original.GetFloat("_BronzeFinish")))
                        return Reject(Refusal.Surface);
                    if (!original.shader.keywordSpace.FindKeyword(Keyword).isValid) return Reject(Refusal.Variant);
                    var rows=poses.AsSpan(draw.Start,(int)commands[i].instanceCount);
                    if (locations.Find(rows,out int prior))
                    {
                        draw.Physical=prior;
                        draw.Reused=true;
                        reused+=rows.Length;
                    }
                    else if (!page.Span.Place(ref cursor,rows.Length,out draw.Physical))
                        return Reject(rows.Length>page.Span.Capacity-cursor ? Refusal.Rows : Refusal.Boundary);
                    if (page.Variant(original) is not Material variant) return Reject(Refusal.Materials);
                    draw.Settings.material=variant;
                }
                for (int i=0;i<recorded;)
                {
                    if (draws[i].Reused) { i++; continue; }
                    int index=draws[i].Physical/BlockRows, next=i+1;
                    while (next<recorded && !draws[next].Reused && draws[next].Physical/BlockRows==index) next++;
                    var block=Acquire(page,index);
                    int end=next<recorded ? draws[next].Start : count;
                    PreparePoses(page,block,poses,draws[i].Start,draws[i].Physical%BlockRows,end-draws[i].Start);
                    i=next;
                }
                int command=page.Span.Draws;
                page.Args.SetData(commands,0,command,recorded);
                CommandWrites++;
                page.Cursor=cursor;
                page.Span.Append(count,recorded,reused);
                Poses+=count;
                Reused+=reused;
                peakRows=Math.Max(peakRows,page.Span.Presented);
                peakReserved=Math.Max(peakReserved,page.Span.Used);
                peakCommands=Math.Max(peakCommands,page.Span.Draws);
                peakGroups=Math.Max(peakGroups,++page.Groups);
                Block? bound=null;
                for (int i=0;i<recorded;i++)
                {
                    ref var draw=ref draws[i];
                    if (!draw.Reused)
                        locations.Remember(poses.AsSpan(draw.Start,(int)commands[i].instanceCount),draw.Physical);
                    var block=page.Storage[draw.Physical/BlockRows]!;
                    if (bound!=block)
                    {
                        props.SetBuffer("_PlantPoses",block.Poses);
                        props.SetBuffer("_PlantNormals",block.NormalsBuffer);
                        bound=block;
                    }
                    int start=draw.Physical%BlockRows;
                    props.SetInteger("_PlantFirst",start);
                    draw.Settings.matProps=props;
#if UNITY_EDITOR
                    if (Inspect!=null)
                        Inspect(draw.Settings,draw.Mesh,block.Poses,block.NormalsBuffer,page.Args,command+i,start);
                    else
#endif
                        Graphics.RenderMeshIndirect(draw.Settings,draw.Mesh,page.Args,1,command+i);
                    Draws++;
                }
                return true;
            }
            finally
            {
                Array.Clear(draws,0,recorded);
                pending=recorded=0;
            }
        }

        // Keep detached blocks charged to the pool until their last reader.
        // The next Begin cannot borrow a retiring page or its row locations.
        internal void Reclaim()
        {
            if (pending!=0) throw new InvalidOperationException("Unfinished plant submission.");
            foreach (var p in pages) p?.Dispose();
            if(idle.Count>0)
            {
                int count=idle.Count;
                var handles=new List<Action?>();
                foreach(var block in idle) block.ReleaseWith(handles);
                var cleanup=new Cleanup(()=>resident-=count,handles.ToArray());
                idle.Clear();
                cleanup.Run();
            }
            page=null;
            frame=-1;
            locations.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            Array.Clear(draws,0,recorded);
            recorded=pending=0;
            Reclaim();
            identityReaders.Close(()=>identity?.Dispose());
            source.Dispose();
            changed.Dispose();
            normals.Dispose();
        }
    }
#endif

#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
    internal sealed partial class RidgePlantSubmission
    {
        private static bool configured;
        private static long directRows,probeRows,indexedRows;
        private static long offeredBytes,uploadedBytes,sharedBytes,resetBytes,inputWrites,inputSeeds,mergedRanges;
        private static long fences,requested,completed,failed,deferredFrames;

        internal static void RequireRouted()
        {
            if(configured) return;
            if(Environment.GetEnvironmentVariable("CROSSING_PLANT_DRAWS")!=null ||
                Environment.GetEnvironmentVariable("CROSSING_PLANT_UPLOAD")!=null)
                throw new InvalidOperationException("Plant draw and upload overrides have been retired.");
            Application.quitting+=ReportPath;
            configured=true;
            Debug.Log("Ridge plant path routed");
        }

        internal static void Submitted(int direct,int probes,int indexed=0)
        {
            indexedRows+=indexed;
            directRows+=direct;
            probeRows+=probes;
        }

        private static void ReportPath()
        {
            Viewer.FinishReport();
            Debug.Log($"Plant indexed inputs offeredBytes={offeredBytes} uploadedBytes={uploadedBytes} " +
                $"sharedBytes={sharedBytes} writes={inputWrites} seeds={inputSeeds} mergedRanges={mergedRanges} " +
                $"commandResetBytes={resetBytes}");
            Debug.Log($"Ridge plant submissions indexed={indexedRows} direct={directRows} probes={probeRows}");
            Debug.Log($"Plant completion fences={fences} " +
                $"readbacks={requested} pending={requested-completed} errors={failed} deferredFenceFrames={deferredFrames}");
            Application.quitting-=ReportPath;
        }
    }
#endif
}
