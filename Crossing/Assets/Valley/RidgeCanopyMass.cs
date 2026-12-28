#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class RidgePlanting
    {
        // The middle treatment keeps directional, double-sided native cutouts.
        // A merged crown uses two real roots and one continuous ridgeline. Its
        // overlap envelope is authored in root separation / rise / depth space.
        // Neither representation can replace a caster or a detailed level.
        private const float SprayPixels=4*MaxSpanPixels;
        // The folded nursery sprays retain the authored stems and seed
        // heads in the measured four-to-ten pixel band. Only noncasting
        // last levels qualify. Close fronds always use their source mesh.
        private const float FrondPixels=10;
        private int[]? sprayBuffer,pairedBuffer;
        private int[]? openCanopy;
        private MaterialPropertyBlock? pairedProperties;
        internal int PairedCrowns { get; private set; }
        internal int SprayCrowns { get; private set; }

        private readonly struct CrownPatch
        {
            internal readonly int Other;
            internal readonly Matrix4x4 Pose;
            internal readonly Bounds Bounds;
            internal CrownPatch(int other,Matrix4x4 pose,Bounds bounds)
            {
                Other=other;
                Pose=pose;
                Bounds=bounds;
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
            private Level? sprays,joined;
            private CrownProfile? profile;
            private bool pendingCrowns;
            internal void ReleaseCrowns()
            {
                pendingCrowns=false;
                sprays=joined=null;
                profile=null;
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
                    if(reflected ? owner.waterDetail.Fits(draw.Box(i),SprayPixels) :
                        FitsSpan(owner,planes,draw,i,eye,SprayPixels)) return true;
                    // The broad test can miss tapered trees or charge the
                    // mirror for the larger direct target. Retest the same
                    // 16-pixel limit without dropping any contributing view.
                    var middle=sprays??=draw.MassLevel(owner,proxySpecies!,false);
                    if(!middle.Reduced) return false;
                    profile??=CrownProfile.Read(draw.Mesh,middle.Mesh);
                    return planes.Crown.FitsMiddle(profile,Matrices[i],owner.directPixels,
                        owner.reflectionPixels,reflected ? 2 : owner.viewerCameras);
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

            private bool OfferCrown(RidgePlanting owner,Level authored,Level far,int i,Views views)
            {
                // The tile is a bounded lookup only. Collisions keep both
                // ordinary rows. Never mix owners, species, sectors or masks.
                var mesh=authored.Mesh;
                joined??=authored.MassLevel(owner,proxySpecies!,true);
                if(!joined.Paired) return false;
                var bins=owner.openCanopy??=new int[Capacity];
                var pose=Matrices[i];
                int x=Mathf.FloorToInt(pose.m03/12),z=Mathf.FloorToInt(pose.m23/12);
                int slot=(int)(unchecked((uint)x*73856093u^(uint)z*19349663u)%Capacity);
                int prior=bins[slot]-1;
                pendingCrowns=true;
                if(prior>=0)
                {
                    var previous=Matrices[prior];
                    if(Mathf.FloorToInt(previous.m03/12)==x && Mathf.FloorToInt(previous.m23/12)==z &&
                        PairPose(previous,pose,mesh.bounds,out var combined) &&
                        joined.TryJoin(owner,prior,i,combined,views))
                    {
                        bins[slot]=0;
                        owner.PairedCrowns+=2;
                        return true;
                    }
                    far.Add(owner,prior,null,false);
                }
                bins[slot]=i+1;
                return true;
            }

            private void FinishCrowns(RidgePlanting owner)
            {
                if(pendingCrowns)
                {
                    var bins=owner.openCanopy!;
                    for(int i=0;i<bins.Length;i++)
                    {
                        int slot=bins[i];
                        if(slot==0) continue;
                        bins[i]=0;
                        proxy!.Add(owner,slot-1,null,false);
                    }
                    pendingCrowns=false;
                }
                if(sprays!=null && sprays.Reduced) sprays.Flush(owner);
                if(joined!=null && joined.Paired) joined.Flush(owner);
            }
        }

        private sealed partial class Level
        {
            private Dictionary<int,CrownPatch>? patches;
            private MaterialPropertyBlock? pairProperties;
            internal bool Paired => patches!=null;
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
            internal void BeginPatches() => patches?.Clear();

            internal Level MassLevel(RidgePlanting owner,string species,bool pair)
            {
                if(RetainOffscreen || settings.shadowCastingMode!=ShadowCastingMode.Off ||
                    settings.material.renderQueue>(int)RenderQueue.GeometryLast) return this;
                string key=(pair ? "CanopyPair" : "Canopy")+species;
                var mesh=Resources.Load<Mesh>("Valley/"+key);
                if(!Compatible(Mesh,mesh,key,pair))
                {
                    Debug.LogWarning("Invalid strategic crown "+key+". Retaining the authored level.");
                    return this;
                }
                if(!pair) return new Level(this,mesh,owner.sprayBuffer??=new int[Capacity]);
                // The immutable resident table addresses individual roots.
                // Aggregates have two roots and must take the direct path.
                var result=new Level(this,mesh,owner.pairedBuffer??=new int[Capacity]);
                result.patches=new Dictionary<int,CrownPatch>();
                result.pairProperties=owner.pairedProperties??=new MaterialPropertyBlock();
                return result;
            }

            internal bool TryJoin(RidgePlanting owner,int anchor,int other,Matrix4x4 pose,Views views)
            {
                var local=Mesh.bounds;
                var e=local.extents;
                static Vector3 Absolute(Vector3 v) =>
                    new Vector3(Mathf.Abs(v.x),Mathf.Abs(v.y),Mathf.Abs(v.z));
                var span=Absolute(pose.MultiplyVector(new Vector3(e.x,0,0)))+
                    Absolute(pose.MultiplyVector(new Vector3(0,e.y,0)))+
                    Absolute(pose.MultiplyVector(new Vector3(0,0,e.z)));
                var area=new Bounds(pose.MultiplyPoint3x4(local.center),2*(span+WindMargin*Vector3.one));
                var first=boxes[anchor];
                var second=boxes[other];
                // An anchor may be present only on the mirror or only in
                // direct play. Never broaden the set of contributing views.
                static int Mask(Views planes,Bounds b) =>
                    (GeometryUtility.TestPlanesAABB(planes.Direct,b) ? 1 : 0) |
                    (GeometryUtility.TestPlanesAABB(planes.Mirror,Reflected(b)) ? 2 : 0);
                int mask=Mask(views,first);
                if(mask==0 || mask!=Mask(views,second) || mask!=Mask(views,area)) return false;
                area.Encapsulate(first);
                area.Encapsulate(second);
                if(mask!=Mask(views,area)) return false;
                patches!.Add(anchor,new CrownPatch(other,pose,area));
                Add(owner,anchor,null,false);
                return true;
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
        }
#endif
    }
}
