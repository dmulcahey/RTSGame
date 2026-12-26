#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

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
#endif

        // Empty land trays have no moving children. Keep one binding per
        // authored kit and two dense, field-owned samples, never a Transform
        // per empty Worker. A rider, loaded coupling or parcel stays direct.
        private sealed class Collectors
        {
            private struct Row
            {
                internal RidgeActorKey Key;
                internal Matrix4x4 World;
                internal Vector3 Centre;
                internal Quaternion Heading,Tilt;
                internal int Primary;
            }

            private sealed class Sample
            {
                private readonly Dictionary<int,int> slots=new();
                internal Row[] Rows=Array.Empty<Row>();
                internal int Count => slots.Count;
                internal bool Find(int id,out int slot) => slots.TryGetValue(id,out slot);

                internal ref Row Append(int id)
                {
                    int i=Count;
                    if (i>=Limit) throw new InvalidOperationException("Worker trays exceed the render roster.");
                    if (i==Rows.Length)
                        Array.Resize(ref Rows,Math.Min(Limit,i==0 ? RidgeCompany.PropertyRows(Limit) : checked(i*2)));
                    slots.Add(id,i);
                    return ref Rows[i];
                }

                internal void Clear() => slots.Clear();
            }

            private sealed class Kit
            {
                internal readonly RidgeWalkerFit Fit;
                internal readonly Vector3 Reference;
                internal readonly float Size,Cycle;
                internal readonly RidgeLod.Profile Policy;
                internal readonly Batch[] Colour,Shadow;

                internal Kit(Side side,RidgeScaleSnapshot scale)
                {
                    Fit=RidgeWalkerFit.For(side,Hull.Worker,true,scale);
                    Cycle=Fitting.Cycle(Hull.Worker,side);
                    var key=Workers.TrayKey(side);
                    var root=RidgeKit.RequirePrefab(key).transform;
                    var group=root.GetComponent<LODGroup>();
                    var levels=group.GetLODs();
                    Policy=RidgeLod.For(key);
                    Size=group.size;
                    Reference=group.localReferencePoint;
                    if (Policy.Pixels || Policy.Count!=levels.Length || !group.enabled ||
                        group.fadeMode!=LODFadeMode.None || !Identity(root))
                        throw new InvalidOperationException("Check collector group "+key);
                    Colour=new Batch[levels.Length];
                    Shadow=new Batch[levels.Length];
                    for (int i=0;i<levels.Length;i++)
                    {
                        var level=levels[i];
                        if (level.screenRelativeTransitionHeight!=Policy.thresholds[i] ||
                            level.renderers.Length!=1 || level.renderers[0] is not MeshRenderer renderer ||
                            !renderer.enabled || renderer.forceRenderingOff || renderer.transform.parent!=root ||
                            !Identity(renderer.transform) || renderer.shadowCastingMode!=ShadowCastingMode.On ||
                            !renderer.receiveShadows || renderer.lightProbeUsage!=LightProbeUsage.Off ||
                            renderer.reflectionProbeUsage!=ReflectionProbeUsage.Off)
                            throw new InvalidOperationException("Check collector binding "+key+"_LOD"+i);
                        var mesh=renderer.GetComponent<MeshFilter>().sharedMesh;
                        if (!mesh || mesh.subMeshCount!=1)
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
            private readonly Plane[] planes=new Plane[6];
            private Sample prior=new(),next=new();
            private Camera? camera;
            private RenderTexture? target;
            private ulong cut;
            private Matrix4x4 projection;
            private Vector2Int dimensions;
            private int display=-1;
            private RidgePresentationFrame sample;

            internal Collectors(RidgeRoles roles)
            {
                this.roles=roles;
                cu=new Kit(Side.Custodians,roles.scale);
                fs=new Kit(Side.FarShore,roles.scale);
            }

            private Kit For(Side side) => side==Side.FarShore ? fs : cu;
            internal int Count => prior.Count;
            internal bool HasPending => next.Count!=0;
            internal bool Pending(int id) => next.Find(id,out _);

            internal Vector4 Add(in RidgeActorKey key,Vector3 position,Quaternion heading,float travel,float weight,float time)
            {
                var kit=For(key.Faction);
                var deck=Fitting.SocketPose(kit.Fit,kit.Cycle,Fitting.GaitSeed(key.Id),Fitting.TrayArm,
                    position,heading,travel,weight,time,out var point,out var rotation,out var tilt);
                var world=Matrix4x4.TRS(point,rotation,kit.Fit.Body);
                ref var row=ref next.Append(key.Id);
                row=new Row {Key=key,World=world,Centre=world.MultiplyPoint3x4(kit.Reference),
                    Heading=heading,Tilt=tilt,Primary=-1};
                return deck;
            }

            internal Vector3? DamagePoint(in RidgeActorKey key,Contact unit)
            {
                if (!prior.Find(key.Id,out int slot)) return null;
                ref readonly var row=ref prior.Rows[slot];
                if (!row.Key.Equals(key)) return null;
                var local=RidgeCondition.DeckPoint(unit,key.Faction)-RidgeWalkerFit.Clips;
                Vector3 point=row.World.GetColumn(3);
                return point+row.Heading*Vector3.Scale(row.Tilt*local,For(key.Faction).Fit.Body);
            }

            internal void Clear()
            {
                prior.Clear();
                next.Clear();
                cu.Clear();
                fs.Clear();
                camera=null;
                target=null;
                sample=default;
                display=-1;
            }

            internal void Draw(bool retained,Camera? lens,Camera? mirror,bool active,in RidgePresentationFrame frame)
            {
                var rows=retained ? prior : next;
                if (!active || rows.Count==0 || lens==null)
                {
                    camera=null;
                    target=null;
                    sample=default;
                    display=-1;
                }
                else
                {
                    if (Includes(lens)) Present(rows,lens,false,frame);
                    else camera=null;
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
                var size=new Vector2Int(lens.pixelWidth,lens.pixelHeight);
                var matrix=lens.nonJitteredProjectionMatrix;
                var surface=lens.targetTexture;
                ulong serial=RidgeMetalHistory.CutSerial(lens);
                bool continuous=camera==lens && ReferenceEquals(surface,target) && serial==cut &&
                    display>=0 && current==display+1 && size==dimensions &&
                    matrix.Equals(projection) && frame.Follows(sample) && frame.Seconds>=sample.Seconds &&
                    frame.Seconds-sample.Seconds<=frame.Delta+1f/Duel.Rate &&
                    !(lens.TryGetComponent<UniversalAdditionalCameraData>(out var data) && data.resetHistory);
                camera=lens;
                target=surface;
                cut=serial;
                projection=matrix;
                dimensions=size;
                display=current;
                sample=frame;
                return continuous;
            }

            private void Present(Sample rows,Camera lens,bool mirror,in RidgePresentationFrame frame)
            {
                bool vectors=!mirror && (lens.depthTextureMode & DepthTextureMode.MotionVectors)!=0;
                bool continuous=vectors && Advance(lens,frame);
                if (!mirror && !vectors) camera=null;
                var view=new RidgeProjection(lens,mirror);
                int floor=QualitySettings.maximumLODLevel;
                GeometryUtility.CalculateFrustumPlanes(lens,planes);
                for (int i=0;i<rows.Count;i++)
                {
                    ref var row=ref rows.Rows[i];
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
