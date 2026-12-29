#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // A distant stand retains the actual depths of each connected
        // shoulder. Reuse the native two-root ridge where forms overlap,
        // and individual silhouettes wherever a break survives.
        // Only a single-root silhouette can carry both distant colour and
        // shade. Detached shadow draws keep their separate receiver proof.
        private const float SprayPixels=4*MaxSpanPixels;
        // The folded nursery sprays retain the authored stems and seed
        // heads in the measured four-to-ten pixel band. Only noncasting
        // last levels qualify. Close fronds always use their source mesh.
        private const float FrondPixels=10;
        private int[]? sprayBuffer,pairedBuffer,shadeMiddleBuffer,shadeFarBuffer;
        // Borrowed only until Prepare consumes the viewer. Never keep a
        // survey, observer or camera on a persistent range.
        private Plane[]? crownClip;
        private int crownSeat=-1;
        private MaterialPropertyBlock? pairedProperties;
        internal int PairedCrowns { get; private set; }
        internal int SprayCrowns { get; private set; }

        private void SetCrownAudience(int seat,bool masked)
        {
            if(crownSeat==seat && privateRoots==masked) return;
            crownSeat=seat;
            ResetCrownAudience();
        }

        private void ResetCrownAudience()
        {
            reusable=false;
            foreach(var stand in stands.Values) stand.RevokeCrowns();
        }

        // Inward half-pixel hysteresis. An approaching lens always recovers
        // the authored object by its original limit. Only a retreat delays
        // simplification, with cold frames using the original thresholds.
        private const float CrownBand=.5f;
        private enum CrownTier { Cold,Native,Spray,Tiny }
        private static float EntryLimit(CrownTier prior,float limit) =>
            prior==CrownTier.Native || prior==CrownTier.Spray && limit==MaxSpanPixels ?
                limit-CrownBand : limit;

        private readonly struct CrownPatch
        {
            internal readonly int Other;
            internal readonly Matrix4x4 Pose;
            internal readonly Bounds Bounds,Shape;
            internal CrownPatch(int other,Matrix4x4 pose,Bounds native,Bounds a,Bounds b)
            {
                Other=other;
                Pose=pose;
                var e=native.extents;
                static Vector3 Absolute(Vector3 v) =>
                    new Vector3(Mathf.Abs(v.x),Mathf.Abs(v.y),Mathf.Abs(v.z));
                var span=Absolute(pose.MultiplyVector(new Vector3(e.x,0,0)))+
                    Absolute(pose.MultiplyVector(new Vector3(0,e.y,0)))+
                    Absolute(pose.MultiplyVector(new Vector3(0,0,e.z)));
                var box=new Bounds(pose.MultiplyPoint3x4(native.center),2*(span+WindMargin*Vector3.one));
                Shape=box;
                box.Encapsulate(a);
                box.Encapsulate(b);
                Bounds=box;
            }
        }

        private readonly struct CrownView
        {
            private readonly Views planes;
            private readonly Plane[]? clip;
            private readonly int cameras;
            private readonly float main,water;
            internal CrownView(Views planes,Plane[]? clip,int cameras,float main,float water)
            {
                this.planes=planes;
                this.clip=clip;
                this.cameras=cameras;
                this.main=main;
                this.water=water;
            }
            internal int Mask(Bounds area)
            {
                int visible=0;
                if((cameras&1)!=0 && GeometryUtility.TestPlanesAABB(planes.Direct,area) &&
                    planes.Terrain?.Visible(area,false)!=false) visible|=1;
                if((cameras&2)!=0 && (clip!=null ? GeometryUtility.TestPlanesAABB(clip,area) :
                    GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(area))) &&
                    planes.Terrain?.Visible(area,true)!=false) visible|=2;
                return visible;
            }

            internal bool Fits(Bounds area,int mask,float span) =>
                planes.Crown.FitsStand(area,main,water,mask,span);

            // A joint LOD must be small and present in every admitted lens.
            // If another lens sees only a shadow, protect its landing instead.
            internal bool FitsCaster(Bounds area) =>
                Fits(area,cameras,SprayPixels) && Mask(area)==cameras;

            internal bool Accept(in CrownPatch patch,int mask) =>
                mask==Mask(patch.Shape) && mask==Mask(patch.Bounds) &&
                Fits(patch.Bounds,mask,2*MaxSpanPixels);
        }

        // The catalogue is immutable until a stand is extended. Each
        // spatial range is named by its source stand and first root index.
        // A full word starts a new range in the same cell, never a dropped
        // root. Admission and representation can change independently.
        private sealed class ResidentCrowns
        {
            private const float Cell=12; // metres, the original crown neighbourhood
            private const int Slots=sizeof(ulong)*8;
            private struct Root
            {
                internal int Group,Offset;
                internal uint Revision;
                internal readonly ulong Bit=>1UL<<Offset;
            }

            internal struct Range
            {
                internal int First,Count;
                internal uint Revision;
                internal ulong Direct,Water,Joined,Children;
                internal Bounds Wind;
                internal ulong NextDirect,NextWater;
                internal readonly ulong Active=>Direct|Water;
                internal readonly ulong Pending=>NextDirect|NextWater;

                internal void Grant(ulong joined,ulong children,Bounds wind)
                {
                    if(NextDirect!=Direct || NextWater!=Water || Joined!=joined)
                        Revision=checked(Revision+1);
                    Direct=NextDirect;
                    Water=NextWater;
                    Joined=joined;
                    Children=children;
                    Wind=wind;
                    NextDirect=NextWater=0;
                }
            }

            private readonly Root[] roots;
            private readonly int[] members;
            private readonly Range[] ranges;
            private readonly List<Bounds> boxes;
            private readonly Dictionary<int,CrownPatch> links=new();
            private List<int> visible=new(),previous=new();
            private bool ready=true;
            internal int Count=>roots.Length;
#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
            internal (int Identity,Range State) Read(int site)
            {
                var range=ranges[roots[site].Group];
                return (members[range.First],range);
            }
#endif

            internal ResidentCrowns(List<Matrix4x4> poses,List<Bounds> boxes,Bounds source,Bounds native)
            {
                if(poses.Count!=boxes.Count) throw new InvalidOperationException("Incomplete canopy grid.");
                this.boxes=boxes;
                roots=new Root[poses.Count];
                members=new int[poses.Count];
                var cells=new Dictionary<(int,int),int>();
                var sizes=new List<int>();
                for(int i=0;i<poses.Count;i++)
                {
                    var p=poses[i];
                    var key=(Mathf.FloorToInt(p.m03/Cell),Mathf.FloorToInt(p.m23/Cell));
                    if(!cells.TryGetValue(key,out int id) || sizes[id]==Slots)
                    {
                        cells[key]=id=sizes.Count;
                        sizes.Add(0);
                    }
                    roots[i]=new Root { Group=id,Offset=sizes[id]++ };
                }
                ranges=new Range[sizes.Count];
                int first=0;
                for(int id=0;id<sizes.Count;id++)
                {
                    ranges[id]=new Range { First=first,Count=sizes[id] };
                    first+=sizes[id];
                }
                for(int i=0;i<roots.Length;i++)
                    members[ranges[roots[i].Group].First+roots[i].Offset]=i;

                // Solve short links once in source order. Changes to another
                // camera or a missing neighbour cannot move a root to a new
                // partner. Islands share a range without filling their gaps.
                foreach(var group in ranges)
                {
                    ulong paired=0;
                    for(int a=0;a<group.Count-1;a++)
                    {
                        if((paired&(1UL<<a))!=0) continue;
                        int anchor=members[group.First+a],best=-1;
                        float nearest=float.PositiveInfinity;
                        Matrix4x4 placement=default;
                        var p=poses[anchor];
                        for(int b=a+1;b<group.Count;b++)
                        {
                            if((paired&(1UL<<b))!=0) continue;
                            var other=poses[members[group.First+b]];
                            float d=(p.GetColumn(3)-other.GetColumn(3)).sqrMagnitude;
                            if(d>=nearest || !PairPose(p,other,source,out var pose)) continue;
                            nearest=d;
                            best=b;
                            placement=pose;
                        }
                        if(best<0) continue;
                        int child=members[group.First+best];
                        links.Add(anchor,new CrownPatch(child,placement,native,boxes[anchor],boxes[child]));
                        paired|=1UL<<best;
                    }
                }
            }

            internal CrownPatch this[int site]
            {
                get
                {
                    var root=roots[site];
                    ref var group=ref ranges[root.Group];
                    if(!ready || (group.Joined&root.Bit)==0 || group.Revision!=root.Revision)
                        throw new InvalidOperationException("Expired canopy grant.");
                    return links[site];
                }
            }

            internal void Revoke()
            {
                foreach(int id in previous) Clear(id);
                foreach(int id in visible) Clear(id);
                previous.Clear();
                visible.Clear();
                ready=true;
                void Clear(int id)
                {
                    ref var range=ref ranges[id];
                    range.NextDirect=range.NextWater=0;
                    range.Grant(0,0,default);
                }
            }

            internal void Begin()
            {
                if(!ready) Revoke(); // prior admission stopped before completion
                ready=false;
                (visible,previous)=(previous,visible);
                visible.Clear();
            }

            internal void Offer(int site,int mask)
            {
                var root=roots[site];
                ref var range=ref ranges[root.Group];
                if(ready || (uint)(mask-1)>2 || (range.Pending&root.Bit)!=0)
                    throw new InvalidOperationException("Invalid or duplicated canopy root.");
                if(range.Pending==0) visible.Add(root.Group);
                if((mask&1)!=0) range.NextDirect|=root.Bit;
                if((mask&2)!=0) range.NextWater|=root.Bit;
            }

            internal void Resolve(in CrownView view)
            {
                if(ready) throw new InvalidOperationException("Missing canopy admission.");
                foreach(int id in previous)
                    if(ranges[id].Pending==0) ranges[id].Grant(0,0,default);
                foreach(int id in visible)
                {
                    ref var range=ref ranges[id];
                    ulong pending=range.Pending,joined=0,children=0;
                    Bounds wind=default,combined=default;
                    bool first=true;
                    for(int i=0;i<range.Count;i++)
                    {
                        ulong bit=1UL<<i;
                        if((pending&bit)==0) continue;
                        int site=members[range.First+i];
                        if(first) { wind=combined=boxes[site]; first=false; }
                        else { wind.Encapsulate(boxes[site]); combined.Encapsulate(boxes[site]); }
                        if(!links.TryGetValue(site,out var patch)) continue;
                        ulong child=roots[patch.Other].Bit;
                        if((pending&child)==0) continue;
                        int mask=((range.NextDirect&bit)!=0 ? 1 : 0)|((range.NextWater&bit)!=0 ? 2 : 0);
                        int other=((range.NextDirect&child)!=0 ? 1 : 0)|((range.NextWater&child)!=0 ? 2 : 0);
                        if(mask!=other || !view.Accept(patch,mask)) continue;
                        combined.Encapsulate(patch.Bounds);
                        joined|=bit;
                        children|=child;
                    }
                    // A stand is a small group in screen space as well as
                    // in metres. Keep the individual silhouettes at a cut
                    // edge, a large footprint or an unverified projection.
                    int cameras=(range.NextDirect!=0 ? 1 : 0)|(range.NextWater!=0 ? 2 : 0);
                    if(joined!=0 && view.Fits(combined,cameras,
                        range.Active==pending && range.Joined==0 ? SprayPixels-CrownBand : SprayPixels))
                        wind=combined;
                    else joined=children=0;
                    range.Grant(joined,children,wind);
                    if(joined!=0)
                        for(int i=0;i<range.Count;i++)
                            if((joined&(1UL<<i))!=0)
                                roots[members[range.First+i]].Revision=range.Revision;
                }
                ready=true;
            }

            internal void Emit(RidgePlanting owner,Level merged,Level single)
            {
                if(!ready) throw new InvalidOperationException("Unresolved canopy admission.");
                foreach(int id in visible)
                {
                    ref var range=ref ranges[id];
                    ulong rows=range.Active&~range.Children;
                    for(int i=0;i<range.Count;i++)
                    {
                        ulong bit=1UL<<i;
                        if((rows&bit)==0) continue;
                        int site=members[range.First+i];
                        if((range.Joined&bit)==0) single.Add(owner,site,null,false);
                        else
                        {
                            merged.Add(owner,site,null,false);
                            owner.PairedCrowns+=2;
                        }
                    }
                }
            }
        }

        // The native survey envelope follows the real stem. The transverse
        // direction of the common crown is perpendicular to the actual two
        // footings, so a tilted bed cannot be flattened by the shared mesh.
        private static bool PairPose(in Matrix4x4 a,in Matrix4x4 b,Bounds tree,out Matrix4x4 pose)
        {
            pose=default;
            Vector3 rootA=a.GetColumn(3),rootB=b.GetColumn(3);
            Vector3 span=rootB-rootA;
            float gap=span.magnitude;
            if(!(gap>0) || Mathf.Abs(span.y)>.22f*gap) return false;
            Vector3 axisA=a.GetColumn(1),axisB=b.GetColumn(1);
            float riseA=axisA.magnitude, riseB=axisB.magnitude;
            if(!(riseA>0 && riseB>0) || Vector3.Dot(axisA,axisB)<.97f*riseA*riseB ||
                Mathf.Abs(riseA-riseB)>.17f*Mathf.Min(riseA,riseB)) return false;
            var up=(axisA+axisB)*(.5f*tree.max.y);
            var across=Vector3.Cross(span,up);
            float length=across.magnitude;
            if(!(length>.89f*gap*up.magnitude)) return false;
            static float Width(in Matrix4x4 m,Vector3 size)
            {
                Vector3 x=m.GetColumn(0), z=m.GetColumn(2);
                return Mathf.Min(size.x*x.magnitude,size.z*z.magnitude);
            }
            float first=Width(a,tree.size), second=Width(b,tree.size);
            // Two overlapping shoulders. No bridge across a positive gap.
            if(!(first>0 && second>0 && gap>=.67f*Mathf.Max(first,second) &&
                gap<=.94f*Mathf.Min(first,second))) return false;
            var forward=across*((first+second)*.5f/length);
            pose=new Matrix4x4(new Vector4(span.x,span.y,span.z,0),
                new Vector4(up.x,up.y,up.z,0),new Vector4(forward.x,forward.y,forward.z,0),
                new Vector4(rootA.x,rootA.y,rootA.z,1));
            return true;
        }

        private sealed partial class Stand
        {
            private Level? sprays,joined,shadeMiddle,shadeFar;
            private Mesh? shadeShape;
            private bool triedShape;
            private CrownProfile? profile;
            // Two bits record the last actual tier. Frame stamps prevent a
            // hidden or absent stem from seeding a later transition.
            private int[]? history;
            private int epoch,cameras;
            private bool grouping;

            internal void RevokeCrowns()
            {
                epoch=0;
                history=null;
                grouping=false;
                joined?.patches?.Revoke();
            }

            private void BeginCrowns(bool enabled,int lenses)
            {
                if(!enabled || cameras!=lenses || epoch>int.MaxValue-8)
                    RevokeCrowns();
                grouping=enabled;
                cameras=lenses;
                if(!enabled) return;
                epoch+=4;
                if(joined?.patches is { } groups)
                {
                    if(groups.Count==Matrices.Count) groups.Begin();
                    else { joined=null; history=null; }
                }
            }

            private float EntrySpan(int site,float limit)
            {
                if(history==null || site>=history.Length) return limit;
                int entry=history[site];
                return (entry&~3)==epoch-4 ? EntryLimit((CrownTier)(entry&3),limit) : limit;
            }

            private void RecordCrown(int site,CrownTier tier)
            {
                if(history==null || history.Length!=Matrices.Count) history=new int[Matrices.Count];
                history[site]=epoch|(int)tier;
            }

            internal void ReleaseCrowns()
            {
                RevokeCrowns();
                sprays=joined=shadeMiddle=shadeFar=null;
                shadeShape=null;
                triedShape=false;
                profile=null;
            }

            // The single-root silhouette has the final native kit's exact
            // bounds, wind channels and root. Never cast a paired or survey mesh.
            internal bool CrownCaster(Level source,RidgePlanting owner) =>
                !low && source.RetainOffscreen && levels.Length==3 &&
                (source==levels[1] || source==levels[2]) &&
                ShadowPair(proxySpecies,false,levels[1].RetainOffscreen) &&
                Shed==0 && owner.Loss==0 && opaqueShader && plantMaterial.shader==opaqueShader &&
                plantMaterial.renderQueue==(int)RenderQueue.Geometry;

            internal bool CombinedCaster(Level source,RidgePlanting owner) =>
                owner.combinedCrowns && source==levels[levels.Length-1] && CrownCaster(source,owner);

            internal Level? DetachedCrown(Level source,RidgePlanting owner,int site,Views views,
                Bounds union,int receivers)
            {
                // Independent of colour LOD. Protect a near shadow landing
                // inside either lens even when its source is far outside.
                if(views.Shadows?.CanFilter(views.Direct,views.Mirror,union,receivers,
                    Diameter(site),levels[0].threshold,true)!=true) return null;
                bool mid=source==levels[1];
                var existing=mid ? shadeMiddle : shadeFar;
                if(existing!=null) return existing;
                if(!triedShape)
                {
                    shadeShape=levels[2].CrownMesh(proxySpecies!,false);
                    triedShape=true;
                }
                if(shadeShape==null || shadeShape.GetIndexCount(0)>=source.Mesh.GetIndexCount(0)) return null;
                if(mid) return shadeMiddle=new Level(source,levels[2],
                    owner.shadeMiddleBuffer??=new int[Capacity],shadeShape);
                return shadeFar=new Level(source,levels[2],
                    owner.shadeFarBuffer??=new int[Capacity],shadeShape);
            }

            internal Bounds CrownBox(Level source,int site)
            {
                var area=source.Box(site);
                area.Encapsulate(levels[2].Box(site));
                return area;
            }

            private bool FitsSpan(RidgePlanting owner,Views planes,Level level,int i,Vector3 eye,float span)
            {
                var box=level.Box(i);
                // Radius / focal length is homogeneous in the angular test.
                // Preserve the exact two real target sizes for both tiers.
                return owner.FitsCameras(box,eye,owner.viewerFootprint,span) ||
                    planes.Crown.Fits(box.center,crownHalfSize,Matrices[i],
                        owner.viewerFootprint*(MaxSpanPixels/span));
            }

            private bool MiddleVisible(RidgePlanting owner,Views? planes,Level draw,int i,Vector3 eye,
                bool reflected,bool canopy)
            {
                if(planes==null) return false;
                if(canopy)
                {
                    float span=grouping ? EntrySpan(i,SprayPixels) : SprayPixels;
                    if(reflected ? owner.waterDetail.Fits(draw.Box(i),span) :
                        FitsSpan(owner,planes,draw,i,eye,span)) return true;
                    // The broad test can miss tapered trees or charge the
                    // mirror for the larger direct target. Retest the same
                    // 16-pixel limit without dropping any contributing view.
                    var middle=sprays??=draw.MassLevel(owner,proxySpecies!,false);
                    if(!middle.Reduced) return false;
                    profile??=CrownProfile.Read(draw.Mesh,middle.Mesh);
                    return planes.Crown.FitsMiddle(profile,Matrices[i],owner.directPixels,
                        owner.reflectionPixels,reflected ? 2 : owner.viewerCameras,span);
                }
                if(!low || proxySpecies is not ("NurseryGreen" or "StrandSedge") || !opaqueShader ||
                   plantMaterial.shader!=opaqueShader || plantMaterial.renderQueue!=(int)RenderQueue.Geometry)
                    return false;
                var box=draw.Box(i);
                if(reflected && owner.waterDetail.Fits(box,FrondPixels)) return true;
                const float scale=MaxSpanPixels/FrondPixels;
                return planes.Crown.Fits(box.center,crownHalfSize,Matrices[i],
                    owner.directPixels*scale,owner.reflectionPixels*scale,reflected ? 2 : owner.viewerCameras);
            }

            private bool OfferCrown(RidgePlanting owner,Level authored,int i,Views views,Plane[]? clip)
            {
                // All per-root gates (sight, clearing, loss, depth, level)
                // precede grouping. A wall-adjusted shape cannot lend its
                // original canopy to the aggregate.
                if(viewerFit!=null && !FramePose(i).Equals(Matrices[i])) return false;
                var view=new CrownView(views,clip,owner.viewerCameras,owner.directPixels,owner.reflectionPixels);
                int mask=view.Mask(authored.Box(i));
                if(mask==0) return false;
                if(joined==null)
                {
                    joined=authored.MassLevel(owner,proxySpecies!,true);
                    joined.patches?.Begin();
                }
                if(joined.patches==null) return false;
                joined.patches.Offer(i,mask);
                RecordCrown(i,CrownTier.Tiny);
                return true;
            }

            private void FinishCrowns(RidgePlanting owner,Views? views,Plane[]? clip)
            {
                if(views!=null && grouping && joined?.patches is { } groups)
                {
                    groups.Resolve(new CrownView(views,clip,owner.viewerCameras,
                        owner.directPixels,owner.reflectionPixels));
                    groups.Emit(owner,joined,proxy!);
                    joined.Flush(owner);
                }
                if(sprays!=null && sprays.Reduced) sprays.Flush(owner);
            }
        }

        private sealed partial class Level
        {
            internal ResidentCrowns? patches;
            private MaterialPropertyBlock? pairProperties;
            internal Matrix4x4 ExpectedPose(int index) => patches==null ? Source.FramePose(index) : patches[index].Pose;
            internal int Partner(int index) => patches==null ? -1 : patches[index].Other;
            private static bool PairedBounds(Mesh mesh)
            {
                var box=mesh.bounds;
                var low=box.min;
                var high=box.max;
                return mesh.vertexCount==28 && mesh.subMeshCount==1 && mesh.GetIndexCount(0)==120 &&
                    low.x>=-1 && low.y>=-.25f && low.z>=-1 && high.x<=2 && high.y<=1.01f && high.z<=1 &&
                    box.Contains(Vector3.zero) && box.Contains(Vector3.right) && high.y>=1;
            }

            internal Mesh? CrownMesh(string species,bool pair)
            {
                if(settings.material.renderQueue>(int)RenderQueue.GeometryLast) return null;
                string key=(pair ? "CanopyPair" : "Canopy")+species;
                var mesh=Resources.Load<Mesh>("Valley/"+key);
                if(!Compatible(Mesh,mesh,key,pair))
                {
                    Debug.LogWarning("Invalid strategic crown "+key+". Retaining the authored level.");
                    return null;
                }
                return mesh;
            }

            internal Level MassLevel(RidgePlanting owner,string species,bool pair)
            {
                if(RetainOffscreen || settings.shadowCastingMode!=ShadowCastingMode.Off)
                {
                    if(pair || settings.shadowCastingMode!=ShadowCastingMode.On ||
                        !Source.CombinedCaster(this,owner)) return this;
                }
                var mesh=CrownMesh(species,pair);
                if(mesh==null) return this;
                if(!pair) return new Level(this,mesh,owner.sprayBuffer??=new int[Capacity]);
                // The immutable resident table addresses individual roots.
                // Composite poses belong to a resident range. Submit
                // each native two-root primitive through the direct path.
                var result=new Level(this,mesh,owner.pairedBuffer??=new int[Capacity]);
                result.patches=new ResidentCrowns(Source.Matrices,boxes,Mesh.bounds,mesh.bounds);
                result.pairProperties=owner.pairedProperties??=new MaterialPropertyBlock();
                return result;
            }
        }

#if UNITY_EDITOR || CROSSING_DIAGNOSTICS
        internal static void CheckCanopyMass()
        {
            var tree=new Bounds(new Vector3(0,4,0),new Vector3(5,10,5));
            var a=Matrix4x4.Translate(new Vector3(73,13,181));
            var b=Matrix4x4.Translate(new Vector3(77,13.3f,181));
            if(!PairPose(a,b,tree,out var pose) ||
                (pose.MultiplyPoint3x4(Vector3.zero)-a.MultiplyPoint3x4(Vector3.zero)).sqrMagnitude>1e-8f ||
                (pose.MultiplyPoint3x4(Vector3.right)-b.MultiplyPoint3x4(Vector3.zero)).sqrMagnitude>1e-8f ||
                PairPose(a,a,tree,out _) || PairPose(a,Matrix4x4.Translate(new Vector3(80,13,181)),tree,out _) ||
                PairPose(a,Matrix4x4.Translate(new Vector3(77,16,181)),tree,out _) ||
                PairPose(a,b*Matrix4x4.Scale(new Vector3(1,2,1)),tree,out _))
                throw new InvalidOperationException("Crown footprint, clear break, rise or root mismatch.");

            // This is a public numeric fixture. The order a,c,b,d drops
            // both compatible pairs in the former one-open-root tile.
            // Four linked shoulders and an isolated fifth root must keep
            // their own poses through order, grant and projection changes.
            static void Need(bool ok,string field)
            {
                if(!ok) throw new InvalidOperationException("Stand residency failed for "+field+".");
            }
            static void Reject(Action action,string field)
            {
                try { action(); }
                catch(InvalidOperationException) { return; }
                throw new InvalidOperationException("Accepted stale canopy state for "+field+".");
            }
            // Every site and authored level must fit before the first pose.
            // Catch a stale, undersized or wrapped reservation.
            int first=PlantCapacity(0,0,Block.Length+1);
            Need(first==Block.Length+1 && PlantCapacity(first-1,first,1)==first &&
                PlantCapacity(first,first,1)==2*Block.Length &&
                PlantCapacity(first,first,2*first)==3*first,"stand storage growth");
            Reject(()=>PlantCapacity(first,first-1,1),"undersized stand storage");
            Reject(()=>PlantCapacity(first,first,int.MaxValue),"overflowed stand storage");
            var poses=new List<Matrix4x4> { a,b,Matrix4x4.Translate(new Vector3(73,13,187)),
                Matrix4x4.Translate(new Vector3(77,13.3f,187)),Matrix4x4.Translate(new Vector3(83,13,187)) };
            var boxes=new List<Bounds>();
            foreach(var m in poses)
                boxes.Add(new Bounds(m.MultiplyPoint3x4(tree.center),tree.size+Vector3.one*(2*WindMargin)));
            var native=new Bounds(new Vector3(.5f,.5f,0),new Vector3(2,1,1));
            var groups=new ResidentCrowns(poses,boxes,tree,native);
            var lens=new Views();
            var outside=new Plane[6];
            for(int i=0;i<6;i++)
            {
                lens.Direct[i]=lens.Mirror[i]=new Plane(Vector3.up,1000);
                outside[i]=new Plane(Vector3.up,-1000);
            }
            lens.Crown=new CrownProjection(Matrix4x4.Scale(new Vector3(1,1,-1)),.1f,1,1,1,1);
            var far=new CrownView(lens,null,1,54,0);
            var both=new CrownView(lens,null,3,54,54);
            void Present(CrownView view,int mask,params int[] order)
            {
                groups.Begin();
                foreach(int site in order) groups.Offer(site,mask);
                groups.Resolve(view);
            }
            Present(far,1,0,2,1,3,4);
            var (identity,full)=groups.Read(3);
            Need(identity==0 && full.Count==5 && full.Active==31 && full.Joined==5 &&
                 full.Children==10 && groups[0].Other==1 && groups[2].Other==3,"stable members");
            foreach(var box in boxes)
                Need(full.Wind.Contains(box.min) && full.Wind.Contains(box.max),"root wind");
            Reject(()=>_ = groups[4],"gap");
            Present(far,1,4,3,2,1,0);
            Need(groups.Read(0).State.Revision==full.Revision && groups[0].Other==1,"reverse");
            Present(far,1,0,2,3,4);
            var cut=groups.Read(0).State;
            Need(cut.Revision>full.Revision && cut.Joined==4 && cut.Children==8 && cut.Active==29,
                "single cleared member");
            Reject(()=>_ = groups[0],"cleared neighbour");
            Present(both,3,0,1,2,3);
            Need(groups.Read(0).State.Joined==5 && groups.Read(0).State.Water==15,"paired lenses");
            groups.Revoke();
            Need(groups.Read(0).State.Active==0,"seat reset");
            Reject(()=>_ = groups[2],"old audience");
            groups.Begin();
            groups.Offer(0,1);
            groups.Offer(1,2);
            groups.Resolve(both);
            Need(groups.Read(0).State.Joined==0,"disjoint audiences");
            var clipped=new CrownView(lens,outside,3,54,54);
            Need(clipped.Mask(boxes[0])==1 && both.Mask(boxes[0])==3,"mirror clip");
            Need(far.FitsCaster(boxes[0]) && both.FitsCaster(boxes[0]) && !clipped.FitsCaster(boxes[0]) &&
                !new CrownView(lens,null,3,54,1800).FitsCaster(boxes[0]) &&
                !new CrownView(lens,null,1,1800,0).FitsCaster(boxes[0]) &&
                !new CrownView(lens,null,1,0,0).FitsCaster(boxes[0]),"joint crown colour and shade");
            Present(new CrownView(lens,null,2,0,54),2,0,1,2,3);
            Need(groups.Read(0).State.Joined==5,"mirror alone");
            Present(new CrownView(lens,null,1,1800,0),1,0,1,2,3);
            Need(groups.Read(0).State.Joined==0,"near lens");
            Present(new CrownView(lens,null,1,0,0),1,0,1);
            Need(groups.Read(0).State.Joined==0,"uncertified projection");
            groups.Begin();
            groups.Offer(0,1);
            Reject(()=>groups.Offer(0,1),"duplicate owner");
            Reject(()=>groups.Offer(3,0),"missing audience");
            Present(far,1,2,3);
            Need(groups.Read(0).State.Active==12,"cancelled frame");
            Present(far,1);
            Need(groups.Read(3).State.Active==0,"withdrawn stand");
            while(poses.Count<=sizeof(ulong)*8) { poses.Add(a); boxes.Add(boxes[0]); }
            var spill=new ResidentCrowns(poses,boxes,tree,native);
            int next=poses.Count-1;
            spill.Begin();
            spill.Offer(next-1,1);
            spill.Offer(next,1);
            spill.Resolve(far);
            Need(spill.Read(next-1).State.Active==(1UL<<63) &&
                spill.Read(next).Identity==next && spill.Read(next).State.Active==1,"next range");
            if(!(EntryLimit(CrownTier.Native,SprayPixels)<SprayPixels &&
                EntryLimit(CrownTier.Spray,SprayPixels)==SprayPixels &&
                EntryLimit(CrownTier.Spray,MaxSpanPixels)<MaxSpanPixels &&
                EntryLimit(CrownTier.Tiny,MaxSpanPixels)==MaxSpanPixels))
                throw new InvalidOperationException("Canopy hysteresis widened an established handoff.");

        }
#endif
    }
}
