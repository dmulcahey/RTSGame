#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // DOTS instancing addresses three-component matrix columns by byte.
        // The high metadata bit means per-instance data. Keep the first
        // 64 bytes zero for missing properties, aligned to whole matrices.
        [StructLayout(LayoutKind.Sequential)]
        private readonly struct PackedPose
        {
            public readonly Vector3 X,Y,Z,Position;
            internal const int Bytes=12*sizeof(float), Header=2;
            internal PackedPose(Matrix4x4 pose)
            {
                X=pose.GetColumn(0);
                Y=pose.GetColumn(1);
                Z=pose.GetColumn(2);
                Position=pose.GetColumn(3);
            }
        }

        private static long GroupBytes(int sites)=>(PackedPose.Header+2L*sites)*PackedPose.Bytes;
        internal static bool FitsGroup(int sites,long bytes) => sites>0 &&
            GroupBytes(sites)<=Math.Min(int.MaxValue,bytes);

        private struct GroupSite
        {
            internal Bounds Area;
            internal int Row,Group;
            internal uint Layer;
        }

        private struct Bucket
        {
            internal int Count,Cursor;
            internal ushort Mask;
        }

        // Selection has already authorized the row and chosen its LOD. Each
        // camera independently filters by its actual planes and scene layers.
        // Prefix and scatter retain site order within each material binding.
        [BurstCompile(FloatMode=FloatMode.Strict)]
        private struct CameraSelection : IJob
        {
            [ReadOnly] public NativeArray<Plane> Planes;
            [ReadOnly] public NativeArray<CullingSplit> Splits;
            [ReadOnly] public NativeArray<GroupSite> Sites;
            public NativeArray<Bucket> Buckets;
            public NativeArray<int> Visible;
            public NativeArray<byte> Chosen;
            public int Count,Groups;
            public uint Layers,Excluded;

            private bool Intersects(int split,in Bounds box)
            {
                int start=0,length=Planes.Length;
                if(Splits.Length>0)
                {
                    var part=Splits[split];
                    start=part.cullingPlaneOffset;
                    length=part.cullingPlaneCount;
                }
                var e=box.extents;
                for(int i=start;i<start+length;i++)
                {
                    var plane=Planes[i];
                    var n=plane.normal;
                    float r=e.x*Mathf.Abs(n.x)+e.y*Mathf.Abs(n.y)+e.z*Mathf.Abs(n.z);
                    if(plane.GetDistanceToPoint(box.center)<-r) return false;
                }
                return true;
            }

            public void Execute()
            {
                int views=Math.Max(1,Splits.Length);
                for(int i=0;i<Groups;i++) Buckets[i]=default;
                for(int i=0;i<Count;i++)
                {
                    var site=Sites[i];
                    int mask=0;
                    if((site.Layer&Layers)!=0)
                        for(int split=0;split<views;split++)
                            if((Excluded&(1u<<split))==0 && Intersects(split,site.Area)) mask|=1<<split;
                    Chosen[i]=(byte)(mask==0 ? 0 : 1);
                    if(mask==0) continue;
                    var bucket=Buckets[site.Group];
                    bucket.Count++;
                    // A split camera can conservatively share the union for
                    // this group. Noncasters never enter a shadow split.
                    bucket.Mask|=(ushort)mask;
                    Buckets[site.Group]=bucket;
                }
                int offset=0;
                for(int i=0;i<Groups;i++)
                {
                    var bucket=Buckets[i];
                    bucket.Cursor=offset;
                    offset+=bucket.Count;
                    Buckets[i]=bucket;
                }
                for(int i=0;i<Count;i++)
                {
                    if(Chosen[i]==0) continue;
                    var site=Sites[i];
                    var bucket=Buckets[site.Group];
                    Visible[bucket.Cursor++]=site.Row;
                    Buckets[site.Group]=bucket;
                }
            }
        }

        // One append-only pose table per field and observer generation. Only
        // selected noncasters acquire a packed row. A moving lens updates the
        // selection and appends newly discovered poses without replacing rows.
        private sealed class PlantGroup
        {
            internal static readonly RidgePlantSubmission.StorageBudget Budget=new("BRG");
            private readonly RidgePlantSubmission.StorageBudget.Reservation reservation;
            private readonly object gate=new();
            private readonly Dictionary<Mesh,BatchMeshID> meshes=new();
            private readonly Dictionary<Material,BatchMaterialID> materials=new();
            private readonly Dictionary<(Mesh,Material,int,uint),int> keys=new();
            private readonly List<(BatchMeshID mesh,BatchMaterialID material,BatchFilterSettings filter)> groups=new();
            private readonly int[] slots;
            private readonly PackedPose[] forward=new PackedPose[Capacity],inverse=new PackedPose[Capacity];
            private readonly GraphicsBuffer raw;
            private readonly BatchRendererGroup renderer;
            private readonly BatchID batch;
            private NativeArray<GroupSite> sites;
            private NativeArray<byte> chosen;
            private NativeArray<int> visible;
            private NativeArray<Bucket> buckets;
            private NativeArray<BatchDrawCommand> commands;
            private NativeArray<BatchDrawRange> ranges;
            private Bounds area;
            private int uploaded,pending;
            internal int Count { get; private set; }
            private int? submitted;
            private bool active;
            internal bool Failed { get; private set; }
#if UNITY_EDITOR
            internal Action<Action>? DelayRelease;
            internal GraphicsBuffer Backing=>raw;
#endif
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            private int callbacks,commandsIssued,candidates,emittedRows;
#endif

            private static void Grow<T>(ref NativeArray<T> array,int length) where T:struct
            {
                if(array.IsCreated && array.Length>=length) return;
                if(array.IsCreated) array.Dispose();
                array=new NativeArray<T>(length,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
            }

            internal static PlantGroup Create(int rows)
            {
                long bytes=GroupBytes(rows);
                var grant=Budget.Reserve(bytes,Math.Min(int.MaxValue,SystemInfo.maxGraphicsBufferSize));
                bool owned=false;
                try { return new PlantGroup(rows,(int)bytes,grant,ref owned); }
                catch { if(!owned) grant.Dispose(); throw; }
            }

            private PlantGroup(int rows,int size,RidgePlantSubmission.StorageBudget.Reservation grant,ref bool owned)
            {
                reservation=grant;
                owned=true;
                try
                {
                    slots=new int[rows];
                    raw=new GraphicsBuffer(GraphicsBuffer.Target.Raw,size/sizeof(float),sizeof(float));
                    if(!raw.IsValid()) throw new InvalidOperationException("Invalid plant buffer.");
                    raw.SetData(forward,0,0,PackedPose.Header);
                    renderer=new BatchRendererGroup(Cull,IntPtr.Zero);
                    renderer.SetEnabledViewTypes(new[]{BatchCullingViewType.Camera});
                    var metadata=new NativeArray<MetadataValue>(2,Allocator.Temp);
                    try
                    {
                        static MetadataValue Matrix(string name,int row)=>new() {
                            NameID=Shader.PropertyToID(name),Value=0x80000000u | (uint)(row*PackedPose.Bytes)
                        };
                        metadata[0]=Matrix("unity_ObjectToWorld",PackedPose.Header);
                        metadata[1]=Matrix("unity_WorldToObject",PackedPose.Header+rows);
                        batch=renderer.AddBatch(metadata,raw.bufferHandle);
                    }
                    finally { metadata.Dispose(); }
                    RenderPipelineManager.beginContextRendering+=BeginContext;
                    RenderPipelineManager.endContextRendering+=EndContext;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    RidgePlantSubmission.Registered();
#endif
                }
                catch
                {
                    RenderPipelineManager.beginContextRendering-=BeginContext;
                    RenderPipelineManager.endContextRendering-=EndContext;
                    new RidgePlantSubmission.Cleanup(reservation.Dispose,
                        renderer==null ? null : renderer.Dispose,raw==null ? null : raw.Dispose).Run();
                    throw;
                }
            }

            internal void Begin(int rows)
            {
                lock(gate) active=false;
                keys.Clear();
                groups.Clear();
                Count=0;
                Grow(ref sites,rows);
                Grow(ref chosen,rows);
                Grow(ref visible,rows);
            }

            private void Flush()
            {
                if(pending==0) return;
                // SetData uses source-element offsets, including for Raw
                // buffers. No row already referenced by a camera is rewritten.
                int start=PackedPose.Header+uploaded;
                raw.SetData(forward,0,start,pending);
                raw.SetData(inverse,0,start+slots.Length,pending);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlantSubmission.GroupUpload(2L*pending*PackedPose.Bytes);
#endif
                uploaded+=pending;
                pending=0;
            }

            internal void Add(Level level,in RenderParams settings,int first,int[] selected,int start,int count)
            {
                var mesh=level.Mesh;
                var material=settings.material;
                var key=(mesh,material,settings.layer,settings.renderingLayerMask);
                if(!keys.TryGetValue(key,out int group))
                {
                    if(!meshes.TryGetValue(mesh,out var binding))
                        meshes.Add(mesh,binding=renderer.RegisterMesh(mesh));
                    if(!materials.TryGetValue(material,out var surface))
                        materials.Add(material,surface=renderer.RegisterMaterial(material));
                    group=groups.Count;
                    keys.Add(key,group);
                    groups.Add((binding,surface,new BatchFilterSettings {
                        layer=(byte)settings.layer,renderingLayerMask=settings.renderingLayerMask,
                        sceneCullingMask=ulong.MaxValue,shadowCastingMode=ShadowCastingMode.Off,
                        receiveShadows=true,motionMode=MotionVectorGenerationMode.ForceNoMotion
                    }));
                }
                if(Count==0) area=settings.worldBounds;
                else area.Encapsulate(settings.worldBounds);
                for(int i=start;i<start+count;i++)
                {
                    int local=selected[i];
                    ref int slot=ref slots[first+level.Source.First+local];
                    if(slot==0)
                    {
                        var pose=level.Source.Matrices[local];
                        var inv=Matrix4x4.identity;
                        if(!Matrix4x4.Inverse3DAffine(pose,ref inv))
                            throw new InvalidOperationException("Singular plant pose.");
                        forward[pending]=new PackedPose(pose);
                        inverse[pending]=new PackedPose(inv);
                        slot=uploaded+(++pending);
                        if(pending==forward.Length) Flush();
                    }
                    sites[Count++]=new GroupSite { Area=level.Box(local),Row=slot-1,Group=group,Layer=1u<<settings.layer };
                }
            }

            internal void Publish(int rows)
            {
                if(Count!=rows || Count==0) throw new InvalidOperationException("Unbalanced plant selection.");
                Flush();
                Grow(ref buckets,groups.Count);
                Grow(ref commands,groups.Count);
                Grow(ref ranges,groups.Count);
                renderer.SetGlobalBounds(area);
            }

            internal void Submit(int frame)
            {
                lock(gate) submitted=frame;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlantSubmission.GroupSubmit(Count);
#endif
            }

            // Unlike RenderMeshInstanced, a group persists across frames.
            // A presentation is eligible only for contexts in its own frame.
            private void BeginContext(ScriptableRenderContext context,List<Camera> cameras)
            {
                lock(gate) active=submitted==Time.frameCount && !Failed;
            }

            private void EndContext(ScriptableRenderContext context,List<Camera> cameras)
            {
                lock(gate)
                {
                    active=false;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    if(callbacks!=0)
                        RidgePlantSubmission.GroupContext(callbacks,candidates,commandsIssued,emittedRows);
                    callbacks=candidates=commandsIssued=emittedRows=0;
#endif
                }
            }

            private int Select(NativeArray<Plane> planes,NativeArray<CullingSplit> splits,uint layers,uint excluded,out int draws)
            {
                if(splits.Length>sizeof(ushort)*8)
                    throw new InvalidOperationException("Plant camera exceeds BRG split mask.");
                new CameraSelection {
                    Planes=planes,Splits=splits,Sites=sites,Buckets=buckets,Visible=visible,Chosen=chosen,
                    Count=Count,Groups=groups.Count,Layers=layers,Excluded=excluded
                }.Run();
                int total=0;
                draws=0;
                for(int i=0;i<groups.Count;i++)
                {
                    var bucket=buckets[i];
                    if(bucket.Count==0) continue;
                    var binding=groups[i];
                    commands[draws]=new BatchDrawCommand {
                        batchID=batch,meshID=binding.mesh,materialID=binding.material,submeshIndex=0,
                        visibleOffset=(uint)total,visibleCount=(uint)bucket.Count,splitVisibilityMask=bucket.Mask
                    };
                    ranges[draws]=new BatchDrawRange {
                        drawCommandsBegin=(uint)draws,drawCommandsCount=1,
                        drawCommandsType=BatchDrawCommandType.Direct,filterSettings=binding.filter
                    };
                    total+=bucket.Count;
                    draws++;
                }
                return total;
            }

            private JobHandle Cull(BatchRendererGroup _,BatchCullingContext view,BatchCullingOutput output,IntPtr user)
            {
                output.drawCommands[0]=default;
                lock(gate)
                {
                    if(!active || view.viewType!=BatchCullingViewType.Camera) return default;
                    try
                    {
                        int rows=Select(view.cullingPlanes,view.cullingSplits,view.cullingLayerMask,
                            (uint)view.splitExclusionMask,out int draws);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                        callbacks++;
                        candidates+=rows;
                        if(RidgePlantSubmission.SuppressGroup) return default;
#endif
                        if(rows>0)
                        {
                            PlantCommands.Emit(output,visible,rows,commands,ranges,draws);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                            commandsIssued+=draws;
                            emittedRows+=rows;
#endif
                        }
                    }
                    catch(Exception error)
                    {
                        // Already inside camera culling. Fail closed for this
                        // view and switch away from BRG on the next submission.
                        active=false;
                        Failed=true;
                        Debug.LogException(error);
                    }
                }
                return default;
            }

            internal void Retire()
            {
                RenderPipelineManager.beginContextRendering-=BeginContext;
                RenderPipelineManager.endContextRendering-=EndContext;
                bool sameFrame,queued;
                lock(gate)
                {
                    active=false;
                    queued=submitted.HasValue;
                    sameFrame=submitted==Time.frameCount;
                    submitted=null;
                }
                static Action? Take<T>(ref NativeArray<T> data) where T:struct
                {
                    if(!data.IsCreated) return null;
                    var owned=data;
                    data=default;
                    return owned.Dispose;
                }
                new RidgePlantSubmission.Cleanup(null,Take(ref sites),Take(ref chosen),
                    Take(ref visible),Take(ref buckets),Take(ref commands),Take(ref ranges)).Run();
                var charge=reservation;
                void Released()
                {
                    charge.Dispose();
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    RidgePlantSubmission.GroupReleased();
#endif
                }
                var cleanup=new RidgePlantSubmission.Cleanup(Released,renderer.Dispose,raw.Dispose);
#if UNITY_EDITOR
                if(DelayRelease!=null) { DelayRelease(cleanup.Run); return; }
#endif
                if(!queued) cleanup.Run();
                else new RidgePlantSubmission.Consumption().Retire(raw,sameFrame,cleanup.Run);
            }
#if UNITY_EDITOR
            internal void Inspect(Plane[] planes,uint layers,Action<float[],int[],int,int,Bounds> visit)
            {
                using var frustum=new NativeArray<Plane>(planes,Allocator.TempJob);
                using var splits=new NativeArray<CullingSplit>(0,Allocator.TempJob);
                int total=Select(frustum,splits,layers,0,out int draws);
                var data=new float[raw.count];
                raw.GetData(data);
                var rows=new int[total];
                NativeArray<int>.Copy(visible,rows,total);
                visit(data,rows,draws,uploaded,area);
            }
#endif
        }
    }
}
