#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Crossing
{
    // Read the live prefab bounds. Some fitted assemblies adjust their size
    // or culling threshold after placement. Picking and deck contact must
    // follow the same native group that Unity renders for each camera.
    internal static class RidgeGroupProjection
    {
        internal static float Height(LODGroup group,Vector3 eye,float focal,bool orthographic)
        {
            var local=group.transform;
            return Height(group.size,local.lossyScale,local.TransformPoint(group.localReferencePoint),
                eye,focal,orthographic);
        }

        internal static float Height(float size,Vector3 scale,Vector3 centre,Vector3 eye,float focal,bool orthographic)
        {
            float extent=Mathf.Max(Mathf.Abs(scale.x),Mathf.Max(Mathf.Abs(scale.y),Mathf.Abs(scale.z)));
            float distance=orthographic ? 1 : Vector3.Distance(centre,eye);
            return size*extent*focal/Mathf.Max(.001f,distance);
        }
    }

    // Native kits have readable, shared meshes. Intersect those triangles in
    // their own coordinates so an empty arch stays empty as it turns. Keep
    // these queries out of physics, which also supplies the ground pointer.
    internal sealed partial class RidgeIndustry
    {
        private readonly ConditionalWeakTable<Building,PickKit> pickKits = new();
        private readonly Dictionary<Mesh,PickMesh> pickMeshes = new();

        internal bool TryPickKit(DuelView report,Contact contact,out PickKit? kit)
        {
            kit=null;
            if (contact.Health<=0 || perspective==null ||
                !RidgeSelection.SamePerspective(perspective,report) || report.Tick<tick || report.Config.Fog!=fog ||
                survey!=report.Layout.Survey) return false;
            if (RidgeDesigns.Added(contact.Kind))
            {
                kit=ground.StructureParts(contact,pickMeshes);
                return kit!=null;
            }
            if (!buildings.TryGetValue(contact.Id,out var building) || !contact.SameSighting(building.Observed) ||
                building.Faction!=(report.FactionOf(contact.Seat))) return false;
            if (!pickKits.TryGetValue(building,out kit))
            {
                kit=new PickKit(building.PickRoot,pickMeshes);
                pickKits.Add(building,kit);
            }
            return true;
        }

        internal sealed class PickKit
        {
            private readonly struct Part
            {
                internal readonly MeshRenderer Body;
                internal readonly Mesh Mesh;
                internal readonly LODGroup? Group;
                internal readonly float Low,High;
                internal Part(MeshRenderer body,Mesh mesh,LODGroup? group,float low,float high)
                { Body=body; Mesh=mesh; Group=group; Low=low; High=high; }

                internal bool Solid => Mesh.isReadable && Body.sharedMaterial &&
                    Body.sharedMaterial.renderQueue <= (int)UnityEngine.Rendering.RenderQueue.GeometryLast;

                internal bool Visible(Vector3 eye,float focal,bool orthographic)
                {
                    if(!Body || !Body.enabled || Body.forceRenderingOff || !Body.gameObject.activeInHierarchy) return false;
                    if(Group==null || !Group.enabled) return true;
                    float h=RidgeGroupProjection.Height(Group,eye,focal,orthographic);
                    return h>=Low && h<High;
                }
            }

            private readonly Part[] parts;
            private readonly Dictionary<Mesh,PickMesh> meshes;
            private readonly List<(Part part,Bounds box)> shown=new();
            private int displayed=-1;
            private Camera? displayedLens;
            private Rect? projected;

            internal PickKit(Transform plate,Dictionary<Mesh,PickMesh> meshes)
            {
                this.meshes=meshes;
                var levels=new Dictionary<Renderer,(LODGroup group,float low,float high)>();
                foreach(var group in plate.GetComponentsInChildren<LODGroup>(true))
                {
                    var lods=group.GetLODs();
                    float upper=float.PositiveInfinity;
                    for(int i=0;i<lods.Length;i++)
                    {
                        float lower=lods[i].screenRelativeTransitionHeight;
                        foreach(var renderer in lods[i].renderers)
                            if(renderer) levels[renderer]=(group,lower,upper);
                        upper=lower;
                    }
                }
                var all=new List<Part>();
                foreach(var body in plate.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if(!body.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh) continue;
                    levels.TryGetValue(body,out var level);
                    all.Add(new Part(body,filter.sharedMesh,level.group,level.low,level.high));
                }
                parts=all.ToArray();
            }

            // The HUD, the selected group and the mouse can all query the
            // same site in a frame. Read the mounted LOD and bounds once.
            internal void Invalidate() => displayed=-1;

            private void Prepare(Camera lens,int frame)
            {
                if(frame==displayed && displayedLens==lens) return;
                displayedLens=lens;
                displayed=frame;
                projected=null;
                shown.Clear();
                float focal=QualitySettings.lodBias*.5f*Mathf.Abs(lens.projectionMatrix.m11);
                var eye=lens.transform.position;
                bool orthographic=lens.orthographic;
                foreach(var part in parts)
                    if(part.Visible(eye,focal,orthographic)) shown.Add((part,part.Body.bounds));
            }

            internal Rect? Project(Camera lens,int frame)
            {
                Prepare(lens,frame);
                if(projected.HasValue || shown.Count==0) return projected;
                var clip=lens.projectionMatrix*lens.worldToCameraMatrix;
                Vector2 low=Vector2.positiveInfinity,high=Vector2.negativeInfinity;
                foreach(var (part,_) in shown)
                {
                    var matrix=clip*part.Body.localToWorldMatrix;
                    var local=part.Mesh.bounds;
                    var min=local.min;
                    var max=local.max;
                    for(int i=0;i<8;i++)
                    {
                        var point=matrix*new Vector4((i&1)==0?min.x:max.x,(i&2)==0?min.y:max.y,
                            (i&4)==0?min.z:max.z,1);
                        if(point.w<=lens.nearClipPlane) return null;
                        var pixel=new Vector2(point.x,point.y)/point.w;
                        low=Vector2.Min(low,pixel);
                        high=Vector2.Max(high,pixel);
                    }
                }
                var viewport=lens.pixelRect;
                low=viewport.center+Vector2.Scale(low,viewport.size*.5f);
                high=viewport.center+Vector2.Scale(high,viewport.size*.5f);
                return projected=Rect.MinMaxRect(low.x,low.y,high.x,high.y);
            }

            // The upper works can be offset from the axis of a tower, and turn
            // with it. Use the current fitting to propose a ray. Only a real
            // triangle hit can supply the final point.
            internal Vector3 UpperAim(Camera lens,int frame,Vector3 fallback)
            {
                Prepare(lens,frame);
                var aim=fallback;
                foreach(var (part,box) in shown)
                {
                    var p=box.center;
                    p.y+=box.extents.y*.5f;
                    if(p.y>aim.y && part.Solid) aim=p;
                }
                return aim;
            }

            internal static PickMesh Surface(Mesh mesh,Dictionary<Mesh,PickMesh> meshes)
            {
                if(!meshes.TryGetValue(mesh,out var surface))
                {
                    surface=new PickMesh(mesh.vertices,mesh.triangles);
                    meshes.Add(mesh,surface);
                }
                return surface;
            }

            internal static void Intersect(Ray ray,Matrix4x4 inverse,PickMesh? mesh,Bounds fallback,ref float depth)
            {
                Vector3 direction=inverse.MultiplyVector(ray.direction);
                float length=direction.magnitude;
                if(length<.000001f) return;
                var local=new Ray(inverse.MultiplyPoint3x4(ray.origin),direction/length);
                if(mesh==null)
                {
                    if(fallback.IntersectRay(local,out var at)) depth=Mathf.Min(depth,at/length);
                    return;
                }
                float limit=depth*length;
                if(mesh.Hit(local,ref limit)) depth=limit/length;
            }

            // Only a freshly reported loss needs an outgoing pose. Share the
            // mesh trees, but never keep a renderer or a transform from a pool.
            internal sealed class LastSurface
            {
                private readonly List<(Bounds box,Matrix4x4 inverse,PickMesh mesh)> parts;
                internal LastSurface(PickKit kit)
                {
                    parts=new(kit.shown.Count);
                    foreach(var (part,box) in kit.shown)
                        if(part.Solid) parts.Add((box,part.Body.worldToLocalMatrix,Surface(part.Mesh,kit.meshes)));
                }

                internal Vector3 Stop(Vector3 start,Vector3 aim)
                {
                    if((aim-start).sqrMagnitude<1e-8f) return aim;
                    var ray=new Ray(start,aim-start);
                    float depth=float.PositiveInfinity;
                    foreach(var (box,inverse,mesh) in parts)
                        if(box.Contains(start) || box.IntersectRay(ray,out var near) && near<depth)
                            Intersect(ray,inverse,mesh,default,ref depth);
                    return depth<float.PositiveInfinity ? ValleyScene.RayPoint(ray, depth) : aim;
                }
            }

            internal LastSurface Freeze(Camera lens,int frame)
            {
                Prepare(lens,frame);
                return new LastSurface(this);
            }

            // A proposed home view has its own eye and LOD. Never replace the
            // published picking cache or let an empty bay count as a roof.
            internal bool Obstructs(Ray ray,float range,float focal)
            {
                float depth=range;
                foreach(var part in parts)
                {
                    if(!part.Visible(ray.origin,focal,false)) continue;
                    var box=part.Body.bounds;
                    if(!box.Contains(ray.origin) && (!box.IntersectRay(ray,out var near) || near>=range)) continue;
                    if(!part.Solid) continue;
                    Intersect(ray,part.Body.worldToLocalMatrix,Surface(part.Mesh,meshes),default,ref depth);
                    if(depth<range) return true;
                }
                return false;
            }

            internal bool Hit(Camera lens,int frame,Ray ray,out float depth,bool solidOnly=false,
                RidgeSelection.History? save=null)
            {
                Prepare(lens,frame);
                depth=float.PositiveInfinity;
                foreach(var (part,box) in shown)
                {
                    if(save!=null)
                    {
                        save.Fitting(box,part.Body,part.Mesh,meshes);
                        continue;
                    }
                    if(!box.Contains(ray.origin) && (!box.IntersectRay(ray,out var near) || near>=depth)) continue;
                    // A selection can use the bounds of an unreadable fitting.
                    // A visible impact must land on an actual opaque triangle.
                    if(solidOnly && !part.Solid) continue;
                    var surface=part.Mesh.isReadable ? Surface(part.Mesh,meshes) : null;
                    Intersect(ray,part.Body.worldToLocalMatrix,surface,surface==null ? part.Mesh.bounds : default,ref depth);
                }
                return depth<float.PositiveInfinity;
            }
        }

        // Static, median-like spatial partitions belong to a mesh, not an
        // instance or an LOD group. Moving the gun changes only the inverse ray.
        internal sealed class PickMesh
        {
            private readonly Vector3[] points;
            private readonly int[] indices;
            private readonly Node tree;

            internal PickMesh(Vector3[] vertices,int[] triangles)
            {
                points=vertices;
                indices=triangles;
                tree=new Node(this,0,indices.Length,0);
            }

            // Reuse the three reciprocals down the tree. This avoids a
            // managed/native transition per child and handles a ray starting
            // inside a part without treating that as a hit on the part.
            internal bool Hit(Ray ray,ref float nearest)
            {
                var d=ray.direction;
                var inverse=new Vector3(d.x==0 ? 0 : 1/d.x,d.y==0 ? 0 : 1/d.y,d.z==0 ? 0 : 1/d.z);
                return tree.Hit(this,ray,inverse,ref nearest);
            }

            private sealed class Node
            {
                private readonly Bounds box;
                private readonly int first,end;
                private readonly Node? left,right;
                internal Node(PickMesh mesh,int first,int end,int depth)
                {
                    this.first=first;
                    this.end=end;
                    var faces=mesh.indices;
                    var points=mesh.points;
                    if(end==first) return;
                    var bounds=new Bounds(points[faces[first]],Vector3.zero);
                    for(int i=first+1;i<end;i++) bounds.Encapsulate(points[faces[i]]);
                    bounds.Expand(.0001f);
                    box=bounds;
                    if(end-first<=36 || depth>=20) return;
                    var extent=box.size;
                    int axis=extent.x>extent.y ? 0 : 1;
                    if(extent.z>extent[axis]) axis=2;
                    float split=3*box.center[axis];
                    int mid=first;
                    for(int i=first;i<end;i+=3)
                    {
                        if(points[faces[i]][axis]+points[faces[i+1]][axis]+points[faces[i+2]][axis]>=split) continue;
                        for(int j=0;j<3;j++) (faces[i+j],faces[mid+j])=(faces[mid+j],faces[i+j]);
                        mid+=3;
                    }
                    if(mid==first || mid==end) return;
                    left=new Node(mesh,first,mid,depth+1);
                    right=new Node(mesh,mid,end,depth+1);
                }

                private static bool Interval(float offset,float extent,float inverse,ref float near,ref float far)
                {
                    if(inverse==0) return Mathf.Abs(offset)<=extent;
                    float reach=inverse<0 ? -extent : extent;
                    near=Mathf.Max(near,(offset-reach)*inverse);
                    far=Mathf.Min(far,(offset+reach)*inverse);
                    return near<=far;
                }

                internal bool Hit(PickMesh mesh,Ray ray,Vector3 inverse,ref float nearest)
                {
                    Vector3 deltaBox=box.center-ray.origin,half=box.extents;
                    float near=0,far=nearest;
                    if(!Interval(deltaBox.x,half.x,inverse.x,ref near,ref far) ||
                       !Interval(deltaBox.y,half.y,inverse.y,ref near,ref far) ||
                       !Interval(deltaBox.z,half.z,inverse.z,ref near,ref far)) return false;
                    if(left!=null) return left.Hit(mesh,ray,inverse,ref nearest) | right!.Hit(mesh,ray,inverse,ref nearest);
                    bool hit=false;
                    var points=mesh.points;
                    var indices=mesh.indices;
                    for(int i=first;i<end;i+=3)
                    {
                        var a=points[indices[i]];
                        var b=points[indices[i+1]]-a;
                        var c=points[indices[i+2]]-a;
                        Vector3 cross=Vector3.Cross(ray.direction,c);
                        float det=Vector3.Dot(b,cross);
                        if(Mathf.Abs(det)<1e-10f) continue;
                        Vector3 delta=ray.origin-a;
                        float u=Vector3.Dot(delta,cross)/det;
                        if(u<0 || u>1) continue;
                        var edge=Vector3.Cross(delta,b);
                        float v=Vector3.Dot(ray.direction,edge)/det;
                        if(v<0 || u+v>1) continue;
                        float t=Vector3.Dot(c,edge)/det;
                        if(t<0 || t>=nearest) continue;
                        hit=true;
                        nearest=t;
                    }
                    return hit;
                }
            }
        }
    }
}
