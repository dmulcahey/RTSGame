#nullable enable
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgeRoles
    {
        private Collectors? collectors;
        private Camera? primary,reflection;
        private bool batchTrays;
        private bool Pending => next.Count!=0 || collectors?.HasPending==true;
        private bool CanInstance => surface.enableInstancing && (SystemInfo.supportsInstancing
#if UNITY_EDITOR
            || InspectCollector!=null
#endif
            );

        // Unity's instanced draw contract. The previous matrix is valid only
        // for an uninterrupted main-lens colour draw of this very sighting.
        internal struct CollectorTransform
        {
            public Matrix4x4 objectToWorld,prevObjectToWorld;
        }
#if UNITY_EDITOR
        internal Action<RenderParams,Mesh,CollectorTransform[],int>? InspectCollector;
        internal int? CollectorDisplayFrame;
        internal int CollectorCount => collectors?.Count ?? 0;
        internal int ScheduledTrays,PreparedTrays,VerifiedTrays,WorkerTrays;
        internal bool ImmediateTrays;
#endif

        // Only the field's ordered land loop may defer socket production.
        // Calls from riders, lensless readers and individual Add callers
        // continue to return a completed deck immediately.
        private TrayJobs? staging;
        internal readonly struct TrayScope : IDisposable
        {
            private readonly RidgeRoles? owner;
            internal TrayScope(RidgeRoles roles) => owner=roles;
            public void Dispose() { if (owner!=null) owner.staging=null; }
        }

        internal TrayScope StageTrays(RidgeCompany company)
        {
            if (staging!=null || Pending) throw new InvalidOperationException("Overlapping tray collection.");
#if UNITY_EDITOR
            ScheduledTrays=PreparedTrays=VerifiedTrays=WorkerTrays=0;
            if (ImmediateTrays) return default;
#endif
            if (!batchTrays || groups==null || groups.Company.Count<2*RidgeMotion.StrokeBatch ||
                JobsUtility.JobWorkerCount==0) return default;
            staging=company.StageTrays(frame,groups.Company.Count);
            return new TrayScope(this);
        }

        // One private numeric scratch per company. The host's AngleAxis and
        // TRS are thread-safe engine bindings. Keep the same managed math as
        // the immediate socket instead of substituting approximated intrinsics.
        internal sealed class TrayJobs : IDisposable
        {
            internal struct Work
            {
                internal int Slot,Id;
                internal Side Side;
                internal Hull Kind;
                internal Vector3 Position;
                internal Quaternion Heading;
                internal float Travel,Weight;
                internal Matrix4x4 World;
                internal Quaternion Tilt;
                internal Vector4 Deck;
                internal Vector3 Centre;
#if UNITY_EDITOR
                internal int Thread;
#endif
            }

            internal struct Design
            {
                internal RidgeWalkerFit Fit;
                internal float Cycle;
                internal Vector3 Reference,Scale;
            }

            private struct Prepare : IJobParallelFor
            {
                public NativeArray<Work> Rows;
                public Design Cu,Fs,CuScout,FsScout;
                public float Seconds;
                public void Execute(int i)
                {
                    var w=Rows[i];
                    bool far=w.Side==Side.FarShore;
                    var kit=w.Kind==Hull.Scout ? (far ? FsScout : CuScout) : (far ? Fs : Cu);
                    w.Deck=Fitting.SocketPose(kit.Fit,kit.Cycle,Fitting.GaitSeed(w.Id),Fitting.TrayArm,
                        w.Position,w.Heading,w.Travel,w.Weight,Seconds,out var point,out var rotation,out w.Tilt);
                    w.World=Matrix4x4.TRS(point,rotation,kit.Scale);
                    w.Centre=w.World.MultiplyPoint3x4(kit.Reference);
                    w.Slot=~w.Slot;
#if UNITY_EDITOR
                    w.Thread=Environment.CurrentManagedThreadId;
#endif
                    Rows[i]=w;
                }
            }

            private readonly RidgeCompany company;
            private readonly int capacity;
            private readonly bool verify;
            private NativeArray<Work> work;
            private RidgeRoles? owner;
            private RidgePresentationFrame grant;
            private int count;
            private JobHandle pending;
            internal TrayJobs(RidgeCompany company,int capacity,bool verify)
            {
                this.company=company;
                this.capacity=capacity;
                this.verify=verify;
            }

            internal bool Stage(RidgeRoles roles,int index,in RidgeActorKey key,Vector3 position,
                                Quaternion heading,float travel,float weight)
            {
                if (index!=count || count>=capacity || count!=0 && !ReferenceEquals(owner,roles))
                    throw new InvalidOperationException("Invalid tray enrollment.");
                if (!work.IsCreated)
                    work=new NativeArray<Work>(capacity,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                owner=roles;
                if (index==0) grant=roles.frame;
                work[count++]=new Work { Slot=company.NextTraySlot,Id=key.Id,Side=key.Faction,Kind=key.Kind,
                    Position=position,Heading=heading,Travel=travel,Weight=weight };
                return !verify;
            }

            private Collectors Source()
            {
                if (owner?.collectors is not { } source || source.Outstanding!=count ||
                    !ReferenceEquals(owner.frame.Report,grant.Report) || owner.frame.Sequence!=grant.Sequence ||
                    owner.frame.Session!=grant.Session)
                    throw new InvalidOperationException("Retired worker tray sample.");
                return source;
            }

            internal void Schedule()
            {
                if (count==0) return;
                var source=Source();
                var task=new Prepare { Rows=work,Seconds=owner!.time,
                    Cu=source.Design(Side.Custodians),Fs=source.Design(Side.FarShore),
                    CuScout=source.Design(Side.Custodians,true),FsScout=source.Design(Side.FarShore,true) };
                if (count<2*RidgeMotion.StrokeBatch)
                {
                    for (int i=0;i<count;i++) task.Execute(i);
                    return;
                }
                pending=task.Schedule(count,RidgeMotion.StrokeBatch);
#if UNITY_EDITOR
                owner.ScheduledTrays=count;
#endif
                JobHandle.ScheduleBatchedJobs();
            }

            internal void Publish(NativeArray<RidgeCompany.Walker> poses,RidgeCompany.Continuity.Row[] roster,int length)
            {
                if (count==0) return;
                pending.Complete();
                pending=default;
                var source=Source();
                var entries=work.AsReadOnlySpan();
                var walkers=poses.AsSpan();
                for (int i=0;i<count;i++)
                {
                    ref readonly var w=ref entries[i];
                    int slot=~w.Slot;
                    if ((uint)slot>=(uint)length) throw new InvalidOperationException("Incomplete worker tray.");
                    source.Apply(i,w,roster[slot].Actor,ref walkers[slot],verify);
                }
                Retire();
            }

            private void Retire()
            {
                count=0;
                owner=null;
                grant=default;
            }

            internal void Clear()
            {
                pending.Complete();
                pending=default;
                Retire();
            }

            public void Dispose()
            {
                Clear();
                if (work.IsCreated) work.Dispose();
            }
        }

        // Empty Worker trays and Scout instruments use the same field-owned
        // slots, deck job and draw batches. Only Scouts allocate joint rows.
        // Riders, weapons, loaded couplings and parcels stay direct.
        private sealed class Collectors
        {
            private struct Row
            {
                internal RidgeActorKey Key;
                internal Matrix4x4 World;
                internal Vector3 Centre;
                internal Quaternion Heading,Tilt;
                internal int Primary,Instrument;
            }

            private struct Instrument
            {
                internal RidgeScoutRig.Posture Posture;
                internal Matrix4x4 Arm,Lens;
                internal float Stretch;
                internal int ArmTier,LensTier;

                internal void Place(in Matrix4x4 root,bool paddle)
                {
                    Arm=root*Arm;
                    if (!paddle) Lens=root*Lens;
                }
            }

            private sealed class Sample
            {
                private readonly Dictionary<int,int> slots=new();
                internal Row[] Rows=Array.Empty<Row>();
                internal Instrument[] Instruments=Array.Empty<Instrument>();
                private int registered;
                internal int Count => slots.Count;
                internal bool Find(int id,out int slot) => slots.TryGetValue(id,out slot);

                internal ref Row Append(int id)
                {
                    int i=Count;
                    if (i>=Limit) throw new InvalidOperationException("Equipment exceeds the render roster.");
                    if (i==Rows.Length)
                        Array.Resize(ref Rows,Math.Min(Limit,i==0 ? RidgeCompany.PropertyRows(Limit) : checked(i*2)));
                    slots.Add(id,i);
                    return ref Rows[i];
                }

                internal int Attach()
                {
                    // One optional child row per already admitted actor.
                    if (registered>=Count) throw new InvalidOperationException("Missing instrument owner.");
                    if (registered==Instruments.Length)
                        Array.Resize(ref Instruments,Math.Min(Limit,registered==0
                            ? RidgeCompany.PropertyRows(Limit) : checked(registered*2)));
                    return registered++;
                }

                internal void Clear()
                {
                    slots.Clear();
                    registered=0;
                }
            }

            private sealed class Kit
            {
                internal readonly RidgeWalkerFit Fit;
                internal readonly Vector3 Reference;
                internal readonly float Size,Cycle;
                internal readonly RidgeLod.Profile Policy;
                internal readonly Batch[] Colour,Shadow;

                internal Kit(Side side,RidgeScaleSnapshot scale)
                    : this(RidgeKit.RequirePrefab(Workers.TrayKey(side)).GetComponent<LODGroup>(),
                        side,Hull.Worker,RidgeWalkerFit.For(side,Hull.Worker,true,scale)) { }

                internal Kit(LODGroup group,Side side,Hull kind,RidgeWalkerFit fit,int part=0,Transform? joint=null)
                {
                    Fit=fit;
                    Cycle=Fitting.Cycle(kind,side);
                    string key=group.name;
                    var root=group.transform;
                    bool sliced=key=="ScoutFanFS";
                    var levels=group.GetLODs();
                    Policy=RidgeLod.For(key);
                    Size=group.size;
                    Reference=group.localReferencePoint;
                    if (Policy.Pixels || Policy.Count!=levels.Length || !group.enabled ||
                        group.fadeMode!=LODFadeMode.None || (kind==Hull.Worker && !Identity(root)))
                        throw new InvalidOperationException("Check collector group "+key);
                    Colour=new Batch[levels.Length];
                    Shadow=new Batch[levels.Length];
                    for (int i=0;i<levels.Length;i++)
                    {
                        var level=levels[i];
                        if (level.screenRelativeTransitionHeight!=Policy.thresholds[i] ||
                            level.renderers.Length!=(sliced ? 3 : 1) || level.renderers[part] is not MeshRenderer renderer ||
                            !renderer.enabled || renderer.forceRenderingOff || renderer.transform.parent!=(joint ?? root) ||
                            !Identity(renderer.transform) || renderer.shadowCastingMode!=ShadowCastingMode.On ||
                            !renderer.receiveShadows || renderer.lightProbeUsage!=LightProbeUsage.Off ||
                            renderer.reflectionProbeUsage!=ReflectionProbeUsage.Off)
                            throw new InvalidOperationException("Check collector binding "+key+"_LOD"+i);
                        var mesh=renderer.GetComponent<MeshFilter>().sharedMesh;
                        string suffix=!sliced ? "" : part==0 ? " seat" : part==1 ? " arm" : " foil";
                        if (!mesh || mesh.subMeshCount!=1 || mesh.name!=key+"_LOD"+i+suffix)
                            throw new InvalidOperationException("Check collector mesh "+key+"_LOD"+i);
                        Colour[i]=new Batch(mesh,renderer.renderingLayerMask,false);
                        Shadow[i]=new Batch(mesh,renderer.renderingLayerMask,true);
                    }
                }

                private static bool Identity(Transform t) => t.gameObject.activeSelf &&
                    t.localPosition.Equals(Vector3.zero) && t.localRotation.Equals(Quaternion.identity) &&
                    t.localScale.Equals(Vector3.one);

                internal void Flush(Collectors owner,Camera lens,bool vectors)
                {
                    foreach (var batch in Colour) batch.Flush(owner,lens,vectors);
                    foreach (var batch in Shadow) batch.Flush(owner,lens,false);
                }

                internal void Clear()
                {
                    foreach (var batch in Colour) batch.Clear();
                    foreach (var batch in Shadow) batch.Clear();
                }
            }

            private static readonly Vector3 SeatScale=Vector3.one*Scale;

            // Read one inactive fitting per side and physical gauge, including
            // authored bearing, sliced fan journals and the fitted LOD extent.
            // Return it immediately. Batches keep only shared meshes and values.
            private sealed class Survey
            {
                internal readonly Kit Mount,Arm;
                internal readonly Kit? Lens;
                internal readonly RidgeScoutRig.Geometry Shape;
                private readonly Matrix4x4 foldedArm,foldedLens;
                private readonly float foldedStretch;

                internal Survey(RidgeRoles roles,Side side)
                {
                    var pool=roles.PoolFor(Hull.Scout,side,true);
                    var template=pool.Get();
                    try
                    {
                        var fit=template.Fit;
                        Shape=template.Scout!.Shape;
                        var mount=template.Deck.GetChild(0);
                        var group=mount.GetComponent<LODGroup>();
                        Mount=new Kit(group,side,Hull.Scout,fit);
                        if (Shape.Paddle)
                            Arm=new Kit(template.Scout.Lens.GetComponent<LODGroup>(),side,Hull.Scout,fit);
                        else
                        {
                            Arm=new Kit(group,side,Hull.Scout,fit,1,mount.Find("Fan elbow"));
                            Lens=new Kit(group,side,Hull.Scout,fit,2,template.Scout.Lens);
                        }
                        Shape.Pose(0,Quaternion.identity,out var link,out var glass);
                        foldedArm=link.Matrix;
                        foldedLens=glass.Matrix;
                        foldedStretch=link.Scale.y;
                    }
                    finally { pool.Release(template); }
                }

                internal void Pose(ref Instrument row,bool deployed,float seconds)
                {
                    row.ArmTier=row.LensTier=-1;
                    row.Posture.Advance(deployed,seconds,true,out float raise,out float sweep);
                    if (raise==0)
                    {
                        row.Arm=foldedArm;
                        row.Lens=foldedLens;
                        row.Stretch=foldedStretch;
                        return;
                    }
                    Shape.Pose(raise,RidgeScoutRig.Posture.Yaw(sweep,seconds),out var link,out var glass);
                    row.Arm=link.Matrix;
                    if (!Shape.Paddle) row.Lens=glass.Matrix;
                    row.Stretch=link.Scale.y;
                }

                internal void Clear()
                {
                    Mount.Clear();
                    Arm.Clear();
                    Lens?.Clear();
                }

                internal void Flush(Collectors owner,Camera lens,bool vectors)
                {
                    Mount.Flush(owner,lens,vectors);
                    Arm.Flush(owner,lens,vectors);
                    Lens?.Flush(owner,lens,vectors);
                }
            }

            private sealed class Batch
            {
                internal readonly Mesh Mesh;
                internal readonly Bounds Local;
                private readonly uint mask;
                private readonly bool shadow;
                private readonly CollectorTransform[] poses=new CollectorTransform[RidgeCompany.PropertyRows(Limit)];
                private static readonly int RoleHistory=Shader.PropertyToID("_RidgeRoleHistory");
                private readonly MaterialPropertyBlock properties=new();
                private readonly float[] history=new float[RidgeCompany.PropertyRows(Limit)];
                private int live;
                private int Count;

                internal void Clear()
                {
                    Array.Clear(history,0,Math.Max(live,Count));
                    live=Count=0;
                }

                internal Batch(Mesh mesh,uint mask,bool shadow)
                {
                    Mesh=mesh;
                    Local=mesh.bounds;
                    this.mask=mask;
                    this.shadow=shadow;
                }

                internal void Add(Collectors owner,Camera lens,bool vectors,bool valid,in Matrix4x4 world,in Matrix4x4 previous)
                {
                    if (vectors && !shadow) history[Count]=valid ? 1 : -1;
                    poses[Count]=new CollectorTransform {objectToWorld=world,prevObjectToWorld=previous};
                    if (++Count==poses.Length) Flush(owner,lens,vectors);
                }

                internal void Flush(Collectors owner,Camera lens,bool vectors)
                {
                    int n=Count;
                    if (n==0) return;
                    Count=0;
                    var draw=new RenderParams(owner.roles.surface) {
                        camera=lens, layer=MovingLayer, renderingLayerMask=mask, receiveShadows=true,
                        lightProbeUsage=LightProbeUsage.Off, reflectionProbeUsage=ReflectionProbeUsage.Off,
                        shadowCastingMode=shadow ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.On,
                        motionVectorMode=vectors && !shadow ? MotionVectorGenerationMode.Object : MotionVectorGenerationMode.Camera
                    };
                    if (vectors && !shadow)
                    {
                        // The material is also used by static objects. A zero
                        // means no participation, a negative value is a cut.
                        if (n<live) Array.Clear(history,n,live-n);
                        live=n;
                        properties.SetFloatArray(RoleHistory,history);
                        draw.matProps=properties;
                    }
                    // Unity copies exactly this live prefix before the next batch reuses it.
#if UNITY_EDITOR
                    if (owner.roles.InspectCollector!=null) owner.roles.InspectCollector(draw,Mesh,poses,n);
                    else
#endif
                    Graphics.RenderMeshInstanced(draw,Mesh,0,poses,n);
                }
            }

            private readonly RidgeRoles roles;
            private readonly Kit cu,fs;
            private Survey? cuSurvey,fsSurvey;
            private readonly Plane[] planes=new Plane[6];
            private Sample prior=new(),next=new();
            private RidgeMetalHistory.MotionFrames history;

            internal Collectors(RidgeRoles roles)
            {
                this.roles=roles;
                cu=new Kit(Side.Custodians,roles.scale);
                fs=new Kit(Side.FarShore,roles.scale);
            }

            private Kit For(Side side) => side==Side.FarShore ? fs : cu;
            private Survey SurveyFor(Side side) => side==Side.FarShore
                ? fsSurvey ??= new Survey(roles,side) : cuSurvey ??= new Survey(roles,side);
            internal TrayJobs.Design Design(Side side,bool scout=false)
            {
                var kit=scout ? (side==Side.FarShore ? fsSurvey : cuSurvey)?.Mount : For(side);
                return kit==null ? default : new TrayJobs.Design {
                    Fit=kit.Fit,Cycle=kit.Cycle,Reference=kit.Reference,Scale=scout ? SeatScale : kit.Fit.Body };
            }
            internal int Count => prior.Count;
            internal int Outstanding { get; private set; }
            internal bool HasPending => next.Count!=0;
            internal bool Pending(int id) => next.Find(id,out _);

            internal RidgeScoutRig.Posture? Posture(in RidgeActorKey key)
            {
                if (prior.Find(key.Id,out int i) && prior.Rows[i].Key.Equals(key))
                    return prior.Instruments[prior.Rows[i].Instrument].Posture;
                return null;
            }

            internal Vector4 AddScout(in RidgeActorKey key,Vector3 position,Quaternion heading,float travel,
                float weight,float time,bool deployed,bool clamped,RidgeScoutRig.Posture? direct)
            {
                var survey=SurveyFor(key.Faction);
                int index=next.Count;
                ref var row=ref next.Append(key.Id);
                int slot=next.Attach();
                row=new Row { Key=key,Heading=heading,Primary=-1,Instrument=slot };
                ref var part=ref next.Instruments[slot];
                if (!clamped && (direct ?? Posture(key)) is { } previous) part.Posture=previous;
                else part.Posture.Reset();
                survey.Pose(ref part,deployed && !clamped,time);
                var deck=Prepare(index,ref row,survey.Mount,SeatScale,position,heading,travel,weight,time);
                if (roles.staging==null) part.Place(row.World,survey.Shape.Paddle);
                return deck;
            }

            internal Vector4 Add(in RidgeActorKey key,Vector3 position,Quaternion heading,float travel,float weight,float time)
            {
                int index=next.Count;
                ref var row=ref next.Append(key.Id);
                row=new Row {Key=key,Heading=heading,Primary=-1};
                var kit=For(key.Faction);
                return Prepare(index,ref row,kit,kit.Fit.Body,position,heading,travel,weight,time);
            }

            private Vector4 Prepare(int index,ref Row row,Kit kit,Vector3 scale,Vector3 position,
                Quaternion heading,float travel,float weight,float time)
            {
                ref readonly var key=ref row.Key;
                if (roles.staging!=null)
                {
                    Outstanding++;
                    if (roles.staging.Stage(roles,index,key,position,heading,travel,weight))
                        return default; // private until Company.Draw joins and fills this exact slot
                }
                var deck=Fitting.SocketPose(kit.Fit,kit.Cycle,Fitting.GaitSeed(key.Id),Fitting.TrayArm,
                    position,heading,travel,weight,time,out var point,out var rotation,out var tilt);
                var world=Matrix4x4.TRS(point,rotation,scale);
                row.World=world;
                row.Centre=world.MultiplyPoint3x4(kit.Reference);
                row.Tilt=tilt;
                return deck;
            }

            internal void Apply(int index,in TrayJobs.Work w,in RidgeActorKey key,ref RidgeCompany.Walker walker,bool verify)
            {
                ref var row=ref next.Rows[index];
                if (index>=next.Count || !row.Key.Equals(key) || key.Id!=w.Id || key.Faction!=w.Side || key.Kind!=w.Kind)
                    throw new InvalidOperationException("Worker tray changed owner before publication.");
#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
                if (verify && (!Same(row.World,w.World) || !Same(row.Centre,w.Centre) ||
                    !Same(row.Tilt,w.Tilt) || !Same(walker.Deck,w.Deck)))
                    throw new InvalidOperationException("Worker tray differs from its immediate socket.");
#endif
#if UNITY_EDITOR
                roles.PreparedTrays++;
                if (verify) roles.VerifiedTrays++;
                if (w.Thread!=Environment.CurrentManagedThreadId) roles.WorkerTrays++;
#endif
                row.World=w.World;
                row.Centre=w.Centre;
                row.Tilt=w.Tilt;
                if (key.Kind==Hull.Scout)
                    next.Instruments[row.Instrument].Place(row.World,key.Faction==Side.Custodians);
                walker.Deck=w.Deck;
                Outstanding--;
            }

#if CROSSING_DIAGNOSTICS || UNITY_EDITOR
            private static bool Same<T>(T a,T b) where T:unmanaged
            {
                ReadOnlySpan<T> left=stackalloc T[1] { a };
                ReadOnlySpan<T> right=stackalloc T[1] { b };
                return System.Runtime.InteropServices.MemoryMarshal.AsBytes(left).SequenceEqual(
                    System.Runtime.InteropServices.MemoryMarshal.AsBytes(right));
            }
#endif

            internal Vector3? DamagePoint(in RidgeActorKey key,Contact unit)
            {
                if (!prior.Find(key.Id,out int slot)) return null;
                ref readonly var row=ref prior.Rows[slot];
                if (!row.Key.Equals(key)) return null;
                var local=RidgeCondition.DeckPoint(unit,key.Faction)-RidgeWalkerFit.Clips;
                Vector3 point=row.World.GetColumn(3);
                var kit=key.Kind==Hull.Scout ? SurveyFor(key.Faction).Mount : For(key.Faction);
                return point+row.Heading*Vector3.Scale(row.Tilt*local,kit.Fit.Body);
            }

            internal UnityEngine.Pose? Socket(in RidgeActorKey key,bool right)
            {
                if (!prior.Find(key.Id,out int slot)) return null;
                ref readonly var row=ref prior.Rows[slot];
                if (!row.Key.Equals(key)) return null;
                ref readonly var instrument=ref prior.Instruments[row.Instrument];
                var shape=SurveyFor(key.Faction).Shape;
                return shape.Paddle ? shape.Socket(right,instrument.Arm) : shape.Socket(right,instrument.Lens);
            }

            internal void Clear()
            {
                Outstanding=0;
                prior.Clear();
                next.Clear();
                cu.Clear();
                fs.Clear();
                cuSurvey?.Clear();
                fsSurvey?.Clear();
                history=default;
            }

            internal void Draw(bool retained,Camera? lens,Camera? mirror,bool active,in RidgePresentationFrame frame)
            {
                if (Outstanding!=0) throw new InvalidOperationException("Unfinished worker trays.");
                var rows=retained ? prior : next;
                if (!active || rows.Count==0 || lens==null)
                {
                    history=default;
                }
                else
                {
                    if (Includes(lens)) Present(rows,lens,false,frame);
                    else history=default;
                    if (mirror!=null && mirror.enabled && Includes(mirror)) Present(rows,mirror,true,frame);
                }
                if (retained) return;
                (prior,next)=(next,prior);
                next.Clear();
            }

            private static bool Includes(Camera lens) => (lens.cullingMask & (1<<MovingLayer))!=0;

            private bool Advance(Camera lens,in RidgePresentationFrame frame)
            {
                int current=Time.frameCount;
#if UNITY_EDITOR
                current=roles.CollectorDisplayFrame ?? current;
#endif
                return history.Advance(lens,current,frame);
            }

            private void Present(Sample rows,Camera lens,bool mirror,in RidgePresentationFrame frame)
            {
                bool vectors=!mirror && (lens.depthTextureMode & DepthTextureMode.MotionVectors)!=0;
                bool continuous=vectors && Advance(lens,frame);
                if (!mirror && !vectors) history=default;
                var view=new RidgeProjection(lens,mirror);
                int floor=QualitySettings.maximumLODLevel;
                GeometryUtility.CalculateFrustumPlanes(lens,planes);
                for (int i=0;i<rows.Count;i++)
                {
                    ref var row=ref rows.Rows[i];
                    if (row.Key.Kind==Hull.Scout)
                    {
                        PresentScout(rows,i,lens,view,floor,mirror,vectors,continuous);
                        continue;
                    }
                    var kit=For(row.Key.Faction);
                    float height=RidgeGroupProjection.Height(kit.Size,kit.Fit.Body,row.Centre,
                        view.Eye,view.FocalRelative,view.Orthographic);
                    int tier=Math.Max(Math.Min(floor,kit.Policy.Count-1),kit.Policy.Select(height));
                    if (tier==kit.Policy.Count)
                    {
                        if (!mirror) row.Primary=-1;
                        continue;
                    }
                    var colour=kit.Colour[tier];
                    var bounds=WorldBounds(row.World,colour.Local);
                    bool visible=GeometryUtility.TestPlanesAABB(planes,bounds);
                    // A tray has its own bounds. Do not use the chassis' clip,
                    // promotion, shadow distance or direct history as a proxy.
                    // Leave off-camera caster rejection to Unity's shadow pass.
                    var batch=visible ? colour : kit.Shadow[tier];
                    var previous=row.World;
                    bool valid=false;
                    if (visible && continuous && prior.Find(row.Key.Id,out int slot))
                    {
                        ref readonly var old=ref prior.Rows[slot];
                        valid=old.Primary==tier && old.Key.Equals(row.Key);
                        if (valid) previous=old.World;
                    }
                    if (!mirror) row.Primary=visible && vectors ? tier : -1;
                    batch.Add(this,lens,vectors,valid,row.World,previous);
                }
                cu.Flush(this,lens,vectors);
                fs.Flush(this,lens,vectors);
                cuSurvey?.Flush(this,lens,vectors);
                fsSurvey?.Flush(this,lens,vectors);
            }

            private void PresentScout(Sample rows,int index,Camera lens,in RidgeProjection view,int floor,
                bool mirror,bool vectors,bool continuous)
            {
                ref var row=ref rows.Rows[index];
                ref var part=ref rows.Instruments[row.Instrument];
                var survey=SurveyFor(row.Key.Faction);
                int previous=index;
                bool follows=continuous && prior.Find(row.Key.Id,out previous) &&
                    prior.Rows[previous].Key.Equals(row.Key);
                ref readonly var old=ref (follows ? ref prior.Rows[previous] : ref row);
                ref readonly var before=ref (follows ? ref prior.Instruments[old.Instrument] : ref part);

                // Both sections of the CU hinge have independent native
                // groups. All three FS slices belong to a single fitted fan.
                int tier=Tier(survey.Mount,SeatScale,row.Centre,view,floor);
                Piece(survey.Mount,tier,lens,mirror,vectors,follows,row.World,old.World,ref row.Primary,old.Primary);
                if (survey.Shape.Paddle)
                {
                    var scale=SeatScale;
                    scale.y*=part.Stretch;
                    tier=Tier(survey.Arm,scale,part.Arm.MultiplyPoint3x4(survey.Arm.Reference),view,floor);
                }
                Piece(survey.Arm,tier,lens,mirror,vectors,follows,part.Arm,before.Arm,ref part.ArmTier,before.ArmTier);
                if (survey.Lens!=null)
                    Piece(survey.Lens,tier,lens,mirror,vectors,follows,part.Lens,before.Lens,ref part.LensTier,before.LensTier);
            }

            private static int Tier(Kit kit,Vector3 scale,Vector3 centre,in RidgeProjection view,int floor)
            {
                float height=RidgeGroupProjection.Height(kit.Size,scale,centre,
                    view.Eye,view.FocalRelative,view.Orthographic);
                return Math.Max(Math.Min(floor,kit.Policy.Count-1),kit.Policy.Select(height));
            }

            private void Piece(Kit kit,int tier,Camera lens,bool mirror,bool vectors,bool follows,
                in Matrix4x4 world,in Matrix4x4 previous,ref int primary,int previousTier)
            {
                if (tier>=kit.Policy.Count)
                {
                    if (!mirror) primary=-1;
                    return;
                }
                var colour=kit.Colour[tier];
                var bounds=WorldBounds(world,colour.Local);
                bool visible=GeometryUtility.TestPlanesAABB(planes,bounds);
                var batch=visible ? colour : kit.Shadow[tier];
                bool valid=visible && follows && previousTier==tier;
                if (!mirror) primary=visible && vectors ? tier : -1;
                batch.Add(this,lens,vectors,valid,world,valid ? previous : world);
            }

            private static Bounds WorldBounds(in Matrix4x4 m,in Bounds local)
            {
                var size=local.size;
                return new Bounds(m.MultiplyPoint3x4(local.center),new Vector3(
                    Mathf.Abs(m.m00)*size.x+Mathf.Abs(m.m01)*size.y+Mathf.Abs(m.m02)*size.z,
                    Mathf.Abs(m.m10)*size.x+Mathf.Abs(m.m11)*size.y+Mathf.Abs(m.m12)*size.z,
                    Mathf.Abs(m.m20)*size.x+Mathf.Abs(m.m21)*size.y+Mathf.Abs(m.m22)*size.z));
            }
        }
    }
}
