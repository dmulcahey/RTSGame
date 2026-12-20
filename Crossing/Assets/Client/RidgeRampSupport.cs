#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Work in the ferry master's frame. Each articulated detail has its own
    // pad outlines and receiver geometry. A distant silhouette has no rig.
    internal sealed class RidgeRampSupport
    {
        // A passenger's selected geometry says nothing about the tier of
        // the vessel beneath it. Cache only mesh pairs used by a real view.
        internal sealed class Deck
        {
            private readonly struct Surface
            {
                private readonly LODGroup group;
                private readonly RidgeLod.Profile policy;
                private readonly Mesh[] meshes;

                internal Surface(Transform root)
                {
                    group=root.GetComponent<LODGroup>();
                    var levels=group.GetLODs();
                    policy=RidgeLod.For(root.name);
                    if(policy.Pixels || levels.Length!=policy.Count)
                        throw new System.InvalidOperationException("Invalid ferry levels for "+root.name);
                    meshes=new Mesh[policy.Count];
                    for(int i=0;i<levels.Length;i++)
                    {
                        var level=levels[i];
                        if(level.renderers.Length!=1 || level.screenRelativeTransitionHeight!=policy.thresholds[i])
                            throw new System.InvalidOperationException("Check ferry bindings for "+root.name+"_LOD"+i);
                        meshes[i]=level.renderers[0].GetComponent<MeshFilter>().sharedMesh;
                    }
                }

                internal Mesh? At(Vector3 eye,float focal,bool orthographic)
                {
                    float height=RidgeGroupProjection.Height(group,eye,focal,orthographic);
                    // Unity selects each native LODGroup at its nominal cuts.
                    int level=policy.Select(height);
                    return level==meshes.Length ? null : meshes[level];
                }
            }

            private readonly Surface hull,ramp;
            private readonly Vector3 hinge;
            private readonly Dictionary<(Mesh,Mesh,Vector3),RidgeRampSupport> cache;

            internal Deck(Transform shell,Transform plate,Dictionary<(Mesh,Mesh,Vector3),RidgeRampSupport> cache)
            {
                hull=new Surface(shell);
                ramp=new Surface(plate);
                hinge=plate.parent.localPosition;
                this.cache=cache;
            }

            internal RidgeRampSupport? For(Vector3 eye,float focal,bool orthographic)
            {
                var body=hull.At(eye,focal,orthographic);
                var plate=ramp.At(eye,focal,orthographic);
                if(body==null || plate==null) return null;
                var key=(body,plate,hinge);
                if(!cache.TryGetValue(key,out var support))
                    cache[key]=support=new RidgeRampSupport(body,plate,hinge);
                return support;
            }
        }

        // The sprung frame follows the mean tread. Legs resolve the
        // remaining difference to the local grip bar, bevel or flat deck.
        private const float Overhang=.15f;
        internal static float Tread(float heel,float lip,float z) =>
            .044f*Mathf.Clamp01((z-heel+.18f)/.26f)*Mathf.Clamp01((lip-z+Overhang)/.45f);

        internal sealed class Pads
        {
            internal readonly Vector2[][] Patches=new Vector2[4][];

            internal Pads(Mesh mesh)
            {
                var feet=new HashSet<Vector2>[4];
                for(int i=0;i<feet.Length;i++) feet[i]=new();
                var joints=new List<Vector4>();
                var vertices=mesh.vertices;
                mesh.GetUVs(0,joints);
                foreach(int i in mesh.triangles)
                {
                    var p=vertices[i];
                    var j=joints[i];
                    if(j.x!=4 || j.w>1.5f || Mathf.Abs(p.y)>.00001f) continue;
                    feet[(j.y<0 ? 2 : 0)+(j.z<0 ? 1 : 0)].Add(new Vector2(p.x,p.z));
                }
                for(int i=0;i<feet.Length;i++)
                {
                    Patches[i]=new Vector2[feet[i].Count];
                    feet[i].CopyTo(Patches[i]);
                }
            }
        }

        private readonly struct Face
        {
            private readonly Vector3 a,u,v;
            private readonly float inverse;
            internal Face(Vector3 a,Vector3 u,Vector3 v,float determinant)
            {
                this.a=a;
                this.u=u;
                this.v=v;
                inverse=1/determinant;
            }

            internal float Height(float x,float z)
            {
                x-=a.x;
                z-=a.z;
                float s=(x*v.z-z*v.x)*inverse;
                float t=(z*u.x-x*u.z)*inverse;
                if(s<-.000001f || t<-.000001f || s+t>1.000001f) return float.NegativeInfinity;
                return a.y+u.y*s+v.y*t;
            }
        }

        private readonly Dictionary<(int x,int z),List<Face>> cells=new();
        private readonly float low,high,deck,aft,heel,lip,half;
        private static int Cell(float coord) => Mathf.FloorToInt(coord*3);

        internal RidgeRampSupport(Mesh hull,Mesh ramp,Vector3 hinge)
        {
            // The horizontal deck, gripping bars and bevels lie within
            // this band. Reject underbody, guard rails and equipment.
            low=hinge.y-.030f;
            high=hinge.y+.058f;
            deck=hinge.y;
            aft=hull.bounds.min.z;
            heel=hinge.z;
            lip=heel+ramp.bounds.max.z;
            half=ramp.bounds.extents.x;
            Index(hull,Vector3.zero);
            Index(ramp,hinge);
        }

        private void Index(Mesh mesh,Vector3 offset)
        {
            var vertices=mesh.vertices;
            var triangles=mesh.triangles;
            for(int i=0;i<triangles.Length;i+=3)
            {
                var a=vertices[triangles[i]]+offset;
                var b=vertices[triangles[i+1]]+offset;
                var c=vertices[triangles[i+2]]+offset;
                var min=Vector3.Min(a,Vector3.Min(b,c));
                var max=Vector3.Max(a,Vector3.Max(b,c));
                if(min.y>high || max.y<low) continue;
                var u=b-a;
                var v=c-a;
                float determinant=u.x*v.z-u.z*v.x;
                if(Mathf.Abs(determinant)<1e-10f) continue;
                var face=new Face(a,u,v,determinant);
                for(int x=Cell(min.x);x<=Cell(max.x);x++)
                for(int z=Cell(min.z);z<=Cell(max.z);z++)
                {
                    if(!cells.TryGetValue((x,z),out var faces)) cells[(x,z)]=faces=new();
                    faces.Add(face);
                }
            }
        }

        internal bool Near(in Matrix4x4 local,bool deployed) => Mathf.Abs(local.m03)<=half+1.5f &&
            local.m23>=aft && local.m23<=(deployed ? lip+1.5f : heel) && Mathf.Abs(local.m13-deck)<.20f;

        internal Vector4 Solve(Pads pads,in Matrix4x4 local,Vector4 plant,Vector4 swing,bool deployed)
        {
            // Apply exactly the lateral tread transformation in WalkerPose.
            // Each rigid patch rests on its highest contact. Vertical swing
            // is still added by the articulated leg solver in the shader.
            float ratio=swing.w<0 ? -swing.w : 1;
            var support=Vector4.zero;
            for(int i=0;i<4;i++)
            {
                Vector4 step=Mathf.Abs(plant.w)<1 ? default :
                    (i==0 || i==3)==(plant.w>0) ? plant : swing;
                float sine=step.z;
                float cosine=Mathf.Sqrt(Mathf.Max(0,1-sine*sine));
                float lift=float.NegativeInfinity;
                foreach(var pad in pads.Patches[i])
                {
                    var p=local.MultiplyPoint3x4(new Vector3(
                        step.x+cosine*pad.x-sine*pad.y/ratio,0,step.y+cosine*pad.y+sine*pad.x*ratio));
                    if(!deployed && p.z>heel) continue;
                    // Beyond the bevel the surveyed bank is level with the
                    // deck. Lower a dry foot while its root is still raised.
                    if(p.z>lip && local.m23<lip+Overhang) lift=Mathf.Max(lift,deck-p.y);
                    if(!cells.TryGetValue((Cell(p.x),Cell(p.z)),out var faces)) continue;
                    foreach(var face in faces)
                    {
                        float height=face.Height(p.x,p.z);
                        if(height>=low && height<=high) lift=Mathf.Max(lift,height-p.y);
                    }
                }
                if(lift>float.NegativeInfinity) support[i]=lift/local.m11;
            }
            return support;
        }
    }
}
