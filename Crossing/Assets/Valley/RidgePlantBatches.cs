#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Normals=Crossing.RidgePlantSubmission.Normals;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        internal static bool StorageBlocked=>PlantGroup.Budget.Blocked || SiteTable.Budget.Blocked ||
            RidgePlantSubmission.Cleanup.Blocked;

        // Only selected, authorized sites acquire a row. The table belongs to
        // one field and one viewer. Reordering draws changes indices, never
        // the site's original transform or the inverse used for its normals.
        private sealed class SiteTable
        {
            internal static readonly RidgePlantSubmission.StorageBudget Budget=new("resident");
            private const int RowBytes=RidgePlantSubmission.MatrixBytes+RidgePlantSubmission.NormalBytes+sizeof(int);
            private RidgePlantSubmission.StorageBudget.Reservation? reservation;
            private GraphicsBuffer? poses,normals,selection;
            private readonly MaterialPropertyBlock properties=new();
            private readonly Matrix4x4[] pending=new Matrix4x4[Capacity];
            private readonly Normals[] axes=new Normals[Capacity];
            private int[] slots=Array.Empty<int>(),visible=Array.Empty<int>();
            private int stored,buffered,valid,begin,end;
            private int? submitted;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            private int dirty;
#endif
#if UNITY_EDITOR
            internal Func<int,int,GraphicsBuffer>? Allocate;
            internal int Uploaded;
            internal Action<Action>? DelayRelease;
#endif
            internal void MarkSubmitted(int frame)=>submitted=frame;
            private Material? canopy,bark;
            internal int Size=>slots.Length;
            internal int Count=>stored+buffered;

            private static long MaxRows(long bytes)=>Math.Min(int.MaxValue,bytes/RidgePlantSubmission.MatrixBytes);
            internal static bool Fits(int rows,long bytes)=>rows>0 && rows<=MaxRows(bytes);

            private GraphicsBuffer Create(int rows,int stride)
            {
#if UNITY_EDITOR
                if(Allocate!=null) return Allocate(rows,stride);
#endif
                return new GraphicsBuffer(GraphicsBuffer.Target.Structured,rows,stride);
            }

            internal bool Start(int rows,bool reset)
            {
                // A replacement catalogue may have exactly the same size.
                // Its first slot cannot alias a queued draw's old generation.
                if(rows>Size || (reset && submitted.HasValue))
                {
                    Clear();
                    // The largest of the three buffers defines the addressable
                    // rows. Charge all three before creating any of them.
                    reservation=Budget.Reserve((long)rows*RowBytes,MaxRows(SystemInfo.maxGraphicsBufferSize)*RowBytes);
                    try
                    {
                        slots=new int[rows];
                        visible=new int[rows];
                        poses=Create(rows,RidgePlantSubmission.MatrixBytes);
                        normals=Create(rows,RidgePlantSubmission.NormalBytes);
                        selection=Create(rows,sizeof(int));
                        if(!poses.IsValid() || !normals.IsValid() || !selection.IsValid())
                        {
                            Clear();
                            return false;
                        }
                        properties.SetBuffer("_PlantPoses",poses);
                        properties.SetBuffer("_PlantNormals",normals);
                        properties.SetBuffer("_PlantRows",selection);
                    }
                    catch(Exception error)
                    {
                        Clear();
                        if(error is OutOfMemoryException or UnityException or ArgumentException or
                            InvalidOperationException or NotSupportedException) return false;
                        throw;
                    }
                }
                else if(reset)
                {
                    Array.Clear(slots,0,rows);
                    stored=buffered=valid=0;
                }
                begin=rows;
                end=0;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                dirty=0;
#endif
                return true;
            }

            // A stand is append-only. Its local index is shared across LODs.
            // The base changes only when this catalogue is rebuilt.
            internal bool Choose(Stand source,int first,int[] selected,int start,int count,int output)
            {
                int origin=first+source.First;
                for(int i=0;i<count;i++)
                {
                    int local=selected[start+i];
                    ref int slot=ref slots[origin+local];
                    if(slot==0)
                    {
                        var pose=source.Matrices[local];
                        if(!Normals.TryAffine(pose,out axes[buffered])) return false;
                        pending[buffered++]=pose;
                        slot=Count;
                        if(buffered==pending.Length) Flush();
                    }
                    int at=output+i;
                    if(at<valid && visible[at]==slot-1) continue;
                    visible[at]=slot-1;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    dirty++;
#endif
                    if(at<begin) begin=at;
                    if(at>=end) end=at+1;
                }
                return true;
            }

            private void Flush()
            {
                if(buffered==0) return;
                poses!.SetData(pending,0,stored,buffered);
                normals!.SetData(axes,0,stored,buffered);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlantSubmission.ResidentPoses(buffered);
#endif
                stored+=buffered;
                buffered=0;
            }

            internal void Publish(int rows)
            {
                Flush();
                // A lens change can leave all row addresses intact. Publish
                // at most one range, including newly exposed trailing rows.
                if(end>begin)
                {
                    // Standard SetData storage stays driver-synchronized.
                    // A mapped writer would require a completed page instead.
                    selection!.SetData(visible,begin,begin,end-begin);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    RidgePlantSubmission.ResidentSelection(dirty,end-begin);
#endif
                }
                valid=rows;
#if UNITY_EDITOR
                Uploaded=Math.Max(0,end-begin);
#endif
            }

            internal void Refresh(Material wood,Material leaves)
            {
                static void Copy(ref Material? target,Material source)
                {
                    if(!target || target!.shader!=source.shader)
                    {
                        Release(ref target);
                        target=new Material(source){hideFlags=HideFlags.HideAndDontSave};
                    }
                    target!.CopyPropertiesFromMaterial(source);
                    target.EnableKeyword(RidgePlantSubmission.Keyword);
                }
                Copy(ref bark,wood);
                Copy(ref canopy,leaves);
            }

            internal void Draw(RenderParams settings,Mesh mesh,bool leaf,int start,int count)
            {
                properties.SetInteger("_PlantFirst",start);
                settings.matProps=properties;
                settings.material=leaf ? canopy! : bark!;
                Graphics.RenderMeshPrimitives(settings,mesh,0,count);
            }

            private static void Release(ref Material? material)
            {
                if(!material) return;
                if(Application.isPlaying) UnityEngine.Object.Destroy(material);
                else UnityEngine.Object.DestroyImmediate(material);
                material=null;
            }

#if UNITY_EDITOR
            internal void Inspect(int length,Action<Matrix4x4[],Normals[],int[]> visit)
            {
                var transforms=new Matrix4x4[Count];
                var basis=new Normals[Count];
                var rows=new int[length];
                poses!.GetData(transforms,0,0,Count);
                normals!.GetData(basis,0,0,Count);
                selection!.GetData(rows,0,0,length);
                visit(transforms,basis,rows);
            }
#endif

            internal void Clear()
            {
                properties.Clear();
                slots=visible=Array.Empty<int>();
                stored=buffered=valid=0;
                if(reservation!=null)
                {
                    static Action? Buffer(GraphicsBuffer? buffer)=>buffer==null ? null : buffer.Dispose;
                    static Action? Paint(Material? material)=>material==null ? null : ()=>Release(ref material);
                    var cleanup=new RidgePlantSubmission.Cleanup(reservation.Dispose,
                        Buffer(poses),Buffer(normals),Buffer(selection),Paint(bark),Paint(canopy));
                    if(submitted.HasValue) Retire(selection!,cleanup.Run);
                    else cleanup.Run();
                }
                reservation=null;
                submitted=null;
                poses=normals=selection=null;
                bark=canopy=null;
            }

            // Capture only detached GPU objects. Late callbacks cannot reach
            // the next field's buffers, site indices or viewer selection.
            private void Retire(GraphicsBuffer rows,Action finish)
            {
#if UNITY_EDITOR
                if(DelayRelease!=null) { DelayRelease(finish); return; }
#endif
                new RidgePlantSubmission.Consumption().Retire(rows,submitted==Time.frameCount,finish);
            }
        }

        // One list per Ridge field. The same ordered sources drive the regular
        // instancing path, inspection, and the resident rows used on Metal.
        internal sealed class Submissions
        {
            private readonly bool supported,canRetire;
            private readonly Material wood,leaves;
            private readonly Views planes=new();
            private readonly List<RidgePlanting> owners=new();
            private readonly List<Draw> draws=new();
            private readonly List<(int group,RidgePlanting field,Level level,int first,int start,int count)> parts=new();
            private readonly Dictionary<(Mesh,Material,int,uint),int> open=new();
            private readonly SiteTable table=new();
            private PlantGroup? group;
            private bool grouping,groupRejected;
            private Matrix4x4[] direct=Array.Empty<Matrix4x4>();
            private int seen,sites,directCount,indexed,emitted=-1;
            private bool combineViewer,capture,pressure,changed,rebuild=true,available,rejected;
            internal bool Deferred { get; private set; }
            private bool reported;
            internal bool Combining=>combineViewer && !capture;
            private Vector3 eye;
            private float scale;
            internal Vector3 Eye=>eye;

            private struct Draw
            {
                internal Mesh Mesh;
                internal RenderParams Settings;
                internal int Start,Count;
                internal bool Resident,Batched;
            }

            internal Submissions(Material wood,Material leaves,bool supported)
            {
                this.wood=wood;
                this.leaves=leaves;
                this.supported=supported;
                canRetire=supported && RidgePlantSubmission.DeviceCompletion!=RidgePlantSubmission.Completion.Unsupported;
            }

            // Keep the complete owner order across a capture. Viewer draws
            // wait for every public face, even for an unmasked stand.
            private readonly List<(RidgePlanting field,float foliage)> pendingSurvey=new();

            internal void Begin(Camera lens,bool reclaim,bool staticProbes)
            {
                RidgePlantSubmission.Cleanup.Retry();
                pendingSurvey.Clear();
                capture=staticProbes;
                pressure=reclaim;
                combineViewer=supported && !reclaim;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                if(reclaim) RidgePlantSubmission.ReclaimActive();
                else if(RidgePlantSubmission.Active!=null) combineViewer=false;
#endif
#if UNITY_EDITOR
                table.Uploaded=0;
#endif
                if(!Combining && (owners.Count>0 || direct.Length>0 || table.Size>0)) Clear();
                seen=0;
                changed=false;
                (eye,scale)=ReadLens(lens,QualitySettings.lodBias,planes);
                Deferred=false;
                try { CheckStorage(!Combining); }
                catch(RidgePlantSubmission.StorageUnavailable error) { Defer(error); }
            }

            internal void AddGround(RidgePlanting? field)=>Schedule(field,1,true);
            internal void Add(RidgePlanting? field,float foliage=1)=>Schedule(field,foliage,false);

            private static void CheckStorage(bool direct)
            {
                if(RidgePlantSubmission.Cleanup.Blocked)
                    throw new RidgePlantSubmission.StorageUnavailable("Plant storage retained after disposal failed.");
                PlantGroup.Budget.Check(direct);
                SiteTable.Budget.Check(direct);
            }

            // A blocked plant generation must never freeze shroud, unit or
            // command presentation. Clear the whole plan, including batched
            // flags, so an unchanged camera rebuilds when completion arrives.
            private void Defer(RidgePlantSubmission.StorageUnavailable error)
            {
                Deferred=true;
                Clear();
                if(reported) return;
                reported=true;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                // CheckedWatch rejects the incomplete recording.
                Debug.LogError(error.Message);
#else
                Debug.LogWarning(error.Message);
#endif
            }

            private void Schedule(RidgePlanting? field,float foliage,bool ground)
            {
                if(Deferred || field==null) return;
                if(!capture)
                {
                    PrepareViewer(field,foliage);
                    if(!Combining) field.DrawPrepared(pressure);
                    return;
                }
                if(!ground && field.PrivateGround)
                    throw new InvalidOperationException("Private ground cannot be submitted to static probes.");
                pendingSurvey.Add((field,foliage));
            }

            internal void SubmitSurvey(int mask,ReadOnlySpan<Vector3> origins)
            {
                if(!capture || origins.IsEmpty || (mask & (1<<SurveyLayer))==0)
                    throw new InvalidOperationException("Missing public probe layer.");
                foreach(var (field,_) in pendingSurvey)
                {
                    // Each owner has one source layer. Filter it before
                    // remapping visible stands to the shared capture layer.
                    if((mask & (1<<field.layer))==0) continue;
                    // A cube face spans 90 degrees. Its projected-height
                    // factor is 1 / (2 tan(45°)), regardless of viewer zoom.
                    field.Prepare(origins[0],.5f,planes,1,origins);
                    field.DrawPrepared(pressure,survey:true);
                }
            }

            internal void RestoreAndSubmitViewer()
            {
                try
                {
                    if(Deferred) return;
                    // Keep submission closed until every owner is ready. Even
                    // the ungrouped path must not draw a partially restored view.
                    foreach(var (field,foliage) in pendingSurvey)
                    {
#if UNITY_EDITOR
                        BeforeRestore?.Invoke(field);
#endif
                        PrepareViewer(field,foliage);
                    }
                    capture=false;
                    if(Combining) Submit();
                    else foreach(var (field,_) in pendingSurvey) field.DrawPrepared(pressure);
                }
                finally { pendingSurvey.Clear(); }
            }

            private void PrepareViewer(RidgePlanting field,float foliage)
            {
                bool reused=field.Prepare(eye,scale,planes,field.captured ? foliage : 1);
                if(!combineViewer) return;
                if(seen==owners.Count)
                {
                    owners.Add(field);
                    rebuild=true;
                }
                else if(!ReferenceEquals(owners[seen],field))
                {
                    owners[seen]=field;
                    rebuild=true;
                }
                seen++;
                changed|=!reused;
            }

            // Preserve the original sector boundaries for casters and groups
            // absent from either frustum. Never let a union admit a hidden draw.
            private void Append(RidgePlanting field,Level level,Bounds bounds,int first,int start,int count)
            {
                var mesh=level.Mesh;
                var settings=level.Settings(bounds);
                bool plain=settings.shadowCastingMode is ShadowCastingMode.Off or ShadowCastingMode.On &&
                    settings.matProps==null && settings.camera==null &&
                    settings.lightProbeUsage==LightProbeUsage.Off && settings.receiveShadows &&
                    (settings.material==wood || settings.material==leaves);
                bool join=plain && settings.shadowCastingMode==ShadowCastingMode.Off &&
                    GeometryUtility.TestPlanesAABB(planes.Direct,bounds) &&
                    GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(bounds));
                var key=(mesh,settings.material,settings.layer,settings.renderingLayerMask);
                if(join && open.TryGetValue(key,out int index))
                {
                    var prior=draws[index];
                    if(prior.Count+count<=Capacity)
                    {
                        parts.Add((index,field,level,first,start,count));
                        prior.Count+=count;
                        var area=prior.Settings.worldBounds;
                        area.Encapsulate(bounds);
                        prior.Settings.worldBounds=area;
                        draws[index]=prior;
                        return;
                    }
                }
                if(join) open[key]=draws.Count;
                parts.Add((draws.Count,field,level,first,start,count));
                draws.Add(new Draw { Mesh=mesh, Settings=settings, Count=count, Resident=plain });
            }

            // Assign disjoint slices in draw order. Keep the same order and
            // bounds if a material or transform needs ordinary instancing.
            private bool Pack(bool resident)
            {
                if(resident && draws.Exists(draw=>draw.Resident && !draw.Batched) && !table.Start(sites,rebuild)) return false;
                indexed=directCount=0;
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    if(draw.Batched) continue;
                    draw.Resident&=resident;
                    draw.Start=draw.Resident ? indexed : directCount;
                    if(draw.Resident) indexed+=draw.Count;
                    else directCount+=draw.Count;
                    draw.Count=0;
                    draws[i]=draw;
                }
                if(directCount>0)
                {
                    PlantGroup.Budget.Check(group==null);
                    SiteTable.Budget.Check(indexed==0);
                }
                if(direct.Length<directCount) direct=new Matrix4x4[directCount];
                bool valid=true;
                foreach(var (group,field,level,first,start,count) in parts)
                {
                    var draw=draws[group];
                    if(draw.Batched) continue;
                    int output=draw.Start+draw.Count;
                    if(!draw.Resident) level.Copy(field.selected,start,direct,output,count);
                    else if(valid) valid=table.Choose(level.Source,first,field.selected,start,count,output);
                    draw.Count+=count;
                    draws[group]=draw;
                }
                if(valid && indexed>0) table.Publish(indexed);
                return valid;
            }

            private static bool Eligible(Material source) =>
                source.enableInstancing && source.shader.name=="Crossing/ValleySurface" &&
                source.shader.keywordSpace.FindKeyword(RidgePlantSubmission.Keyword).isValid &&
                RidgePlantSubmission.Compatible(source.GetFloat("_Surface"),source.GetFloat("_BronzeFinish"));

            private void ReleaseGroup()
            {
                group?.Retire();
                group=null;
            }

            // BRG uses the original selected indices, before the 511-instance
            // direct draw limit. Keep original bounds and sectors for casters.
            private static bool Batchable(in Draw draw) => draw.Resident &&
                draw.Settings.shadowCastingMode==ShadowCastingMode.Off &&
                (uint)draw.Settings.layer<32 && draw.Mesh.subMeshCount==1 &&
                draw.Mesh.GetTopology(0)==MeshTopology.Triangles &&
                !draw.Settings.material.IsKeywordEnabled(RidgePlantSubmission.Keyword);

            private void BindGroup()
            {
                int count=0;
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    draw.Batched=Batchable(draw);
                    if(draw.Batched) count=checked(count+draw.Count);
                    draws[i]=draw;
                }
                if(count==0) { ReleaseGroup(); return; }
                try
                {
                    group??=PlantGroup.Create(sites);
                    group.Begin(count);
                    foreach(var (index,field,level,first,start,length) in parts)
                    {
                        var draw=draws[index];
                        if(draw.Batched) group.Add(level,draw.Settings,first,field.selected,start,length);
                    }
                    group.Publish(count);
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    if(!RidgePlantSubmission.SilentGroup) return;
#else
                    return;
#endif
                }
                catch(Exception error) when(error is UnityException or InvalidOperationException or
                    ArgumentException or OutOfMemoryException or NotSupportedException)
                {
                    ReleaseGroup();
                    groupRejected=true;
                    Debug.LogWarning("Plant group preparation failed. Using ordinary submissions. "+error.Message);
                }
                // A silent diagnostic group keeps identical registration and
                // culling, but submits every original draw for comparison.
                for(int i=0;i<draws.Count;i++)
                {
                    var draw=draws[i];
                    draw.Batched=false;
                    draws[i]=draw;
                }
            }

            private void Build(bool resident,bool batch=false)
            {
                if(seen<owners.Count)
                {
                    owners.RemoveRange(seen,owners.Count-seen);
                    rebuild=true;
                }
                resident=resident && canRetire && Eligible(wood) && Eligible(leaves);
                batch=batch && resident && BatchRendererGroup.BufferTarget==BatchBufferTarget.RawBuffer &&
                    GraphicsSettings.useScriptableRenderPipelineBatching;
                if(available!=resident || grouping!=batch)
                {
                    available=resident;
                    grouping=batch;
                    rebuild=true;
                }
                if(group?.Failed==true)
                {
                    groupRejected=true;
                    changed=true;
                    ReleaseGroup();
                }
                if(!changed && !rebuild) return;
                draws.Clear();
                int total=0;
                foreach(var field in owners)
                {
                    foreach(var (level,bounds,start,count) in field.batches)
                        Append(field,level,bounds,total,start,count);
                    total=checked(total+field.planted);
                }
                // Every stand is append-only. Any change in the owner set or
                // its total size invalidates the mapping from sites to rows.
                rebuild|=total!=sites;
                sites=total;
                // A rejected allocation or singular matrix must not trigger
                // another allocation on every pan. Retry on a fresh catalogue.
                if(rebuild)
                {
                    ReleaseGroup();
                    rejected=groupRejected=false;
                }
                try
                {
                    if(batch && !groupRejected && FitsGroup(sites,SystemInfo.maxGraphicsBufferSize)) BindGroup();
                    resident=resident && !rejected && SiteTable.Fits(sites,SystemInfo.maxGraphicsBufferSize);
                    if(!Pack(resident))
                    {
                        rejected=true;
                        table.Clear();
                        Pack(false);
                    }
                    if(indexed==0 && rebuild) table.Clear();
                    if(RidgePlantSubmission.Cleanup.Blocked) CheckStorage(false);
                }
                catch(RidgePlantSubmission.StorageUnavailable)
                {
                    // No dispatch has occurred. Discard this incomplete plan,
                    // preserving every earlier generation's completion proof.
                    Clear();
                    throw;
                }
                open.Clear();
                parts.Clear();
                rebuild=changed=false;
            }

            internal void Submit()
            {
                if(Deferred) return;
                if(capture) throw new InvalidOperationException("Viewer submission before the static survey finished.");
                try
                {
                    SubmitViewer();
                    reported=false;
                }
                catch(RidgePlantSubmission.StorageUnavailable error) { Defer(error); }
            }

            private void SubmitViewer()
            {
                if(!Combining) return;
                // Two camera preparations in the same frame can still have
                // queued work against the first selection. Never overwrite it.
                int frame=Time.frameCount;
                if(emitted==frame)
                {
                    rebuild=true;
                    ReleaseGroup();
                    CheckStorage(true);
                    for(int i=0;i<seen;i++) owners[i].DrawPrepared();
                    return;
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                Build(!RidgePlantSubmission.Reference,RidgePlantSubmission.Grouped);
                if(RidgePlantSubmission.Grouped && (!grouping || groupRejected || rejected ||
                    (sites!=0 && !FitsGroup(sites,SystemInfo.maxGraphicsBufferSize)))) RidgePlantSubmission.GroupFallback();
#else
                Build(true,true);
#endif
                if(group!=null)
                {
                    group.Submit(frame);
                    emitted=frame;
                }
                if(indexed>0)
                {
                    table.Refresh(wood,leaves);
                    table.MarkSubmitted(frame);
                    emitted=frame;
                }
                foreach(var draw in draws)
                {
                    if(draw.Batched) continue;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                    if(group!=null && Batchable(draw)) RidgePlantSubmission.OriginalGroupRows(draw.Count);
#endif
                    if(draw.Resident)
                        table.Draw(draw.Settings,draw.Mesh,draw.Settings.material==leaves,draw.Start,draw.Count);
#if UNITY_EDITOR
                    else if(InspectSubmission!=null)
                        InspectSubmission(draw.Settings,draw.Mesh,direct,draw.Start,draw.Count);
#endif
                    else Graphics.RenderMeshInstanced(draw.Settings,draw.Mesh,0,direct,draw.Count,draw.Start);
                }
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlantSubmission.Submitted(directCount,indexed,0);
#endif
            }

            internal void Clear()
            {
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
                RidgePlantSubmission.ReclaimActive();
#endif
                ReleaseGroup();
                pendingSurvey.Clear();
                owners.Clear();
                draws.Clear();
                parts.Clear();
                open.Clear();
                table.Clear();
                direct=Array.Empty<Matrix4x4>();
                sites=indexed=directCount=seen=0;
                changed=false;
                rebuild=true;
            }

#if UNITY_EDITOR
            internal Action<RidgePlanting>? BeforeRestore;
            internal Action<RenderParams,Mesh,Matrix4x4[],int,int>? InspectSubmission;
            internal void Inspect(Action<RenderParams,Mesh,Matrix4x4[],int,int> visit)
            {
                Build(false);
                foreach(var draw in draws) visit(draw.Settings,draw.Mesh,direct,draw.Start,draw.Count);
            }
            internal static bool FitsTable(int rows,long bytes)=>SiteTable.Fits(rows,bytes);
            internal int SelectionWrites=>table.Uploaded;
            internal void DeferResidentRelease(Action<Action> defer)
            {
                table.DelayRelease=defer;
                table.MarkSubmitted(Time.frameCount);
            }
            internal Func<int,int,GraphicsBuffer>? Allocation { set=>table.Allocate=value; }
            internal ArraySegment<Matrix4x4> DirectRows=>new(direct,0,directCount);
            internal int InspectTable(Action<Matrix4x4[],Normals[],int[]> visit)
            {
                Build(true);
                if(indexed>0) table.Inspect(indexed,visit);
                return indexed;
            }
            internal void InspectGroup(Plane[] planes,uint mask,Action<float[],int[],int,int,Bounds> visit)
            {
                Build(true,true);
                if(group==null) throw new InvalidOperationException("Expected an active BRG plant selection.");
                group.Inspect(planes,mask,visit);
            }
            internal GraphicsBuffer DeferGroupRelease(Action<Action> defer)
            {
                group!.DelayRelease=defer;
                group.Submit(Time.frameCount);
                return group.Backing;
            }
            internal int GroupRows=>group?.Count??0;
            internal int Retained=>direct.Length+table.Size;
#endif
        }
    }
}
