#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class ValleyMesh
    {
        // Only Foothills' regular faces participate. A zero slot is absent
        // (river, clipped rim, mouth wedge). The complete ordered triangle
        // stream remains the sole owner of picking and ground composition.
        private sealed class Watershed
        {
            internal readonly int Width,Stride;
            internal readonly int[] Starts;
            internal Watershed(int width,int depth)
            {
                if(width<1 || depth<1)throw new ArgumentOutOfRangeException();
                Width=width;
                Stride=checked(depth+1);
                Starts=new int[checked((width+1)*Stride)];
            }
        }
        private Watershed? watershed;

        internal void BeginWatershed(int width,int depth)
        {
            if(watershed!=null || survey!=null || VertexCount!=0 || IndexCount!=0)
                throw new InvalidOperationException("Expected a new watershed tile.");
            watershed=new Watershed(width,depth);
        }

        internal void WatershedFace(int a,int b,int c,int d)
        {
            var grid=watershed ?? throw new InvalidOperationException("Missing watershed grid.");
            int k=Math.Min(Math.Min(a,b),Math.Min(c,d)),s=grid.Stride;
            int dx=Math.Abs(b-a),dz=Math.Abs(d-a);
            if(k<0 || k+s+1>=grid.Starts.Length || k%s==s-1 ||
               !(dx==1 && dz==s || dx==s && dz==1) || c!=b+d-a ||
               grid.Starts[k]!=0)
                throw new InvalidOperationException("Invalid or duplicate watershed cell.");
            grid.Starts[k]=indices.Count+1;
            Face(a,b,c,d);
        }

        // Replacing one 2x2 patch never moves an authored vertex. Both
        // triangulations are within MidpointError of the same two linear
        // height planes, including when a neighbour retains its split edge.
        // Thus even a mixed join differs by <= 2*MidpointError metres.
        private const float MidpointError=.05f;
        // Keep the waterline and slopes below the field shader's upper
        // outcrop threshold on the original topology at every distance.
        private bool OpenGround(int id)=>positions[id].y>RidgeCoast.BankHeight*.001f && normals[id].y>=.93f;
        private bool LinearEdge(int a,int b)
        {
            int m=(a+b)/2;
            Vector3 p=positions[m],q=(positions[a]+positions[b])*.5f;
            if(p.x!=q.x || p.z!=q.z || !(Mathf.Abs(p.y-q.y)<=MidpointError) ||
                !OpenGround(m) ||
                !((normals[m]-(normals[a]+normals[b])*.5f).sqrMagnitude<=.08f*.08f))return false;
            // UV0.w selects the ground shader branch. Never approximate a
            // tag or a field boundary. Preserve the full native float4 on
            // every retained vertex, including the two signed lane distances.
            var uv=edgeDistances[m];
            if(uv.w!=edgeDistances[a].w || uv.w!=edgeDistances[b].w ||
                uv.z!=0 || edgeDistances[a].z!=0 || edgeDistances[b].z!=0)return false;
            var delta=uv-(edgeDistances[a]+edgeDistances[b])*.5f;
            if(!(Mathf.Abs(delta.x)<=MidpointError && Mathf.Abs(delta.y)<=MidpointError))return false;
            var l=paints[a];var r=paints[b];var v=paints[m];
            static bool Close(int x,int y,int z)=>Math.Abs(2*z-x-y)<=2*8;
            return Close(l.r,r.r,v.r) && Close(l.g,r.g,v.g) &&
                Close(l.b,r.b,v.b) && Close(l.a,r.a,v.a);
        }

        private ValleyMesh? DistantWatershed()
        {
            var grid=watershed ?? throw new InvalidOperationException("Missing watershed grid.");
            if(IndexCount==0)return null; // Entire tile is outside the clipped watershed.
            ValidateTerrain();
            if(positions.Count<grid.Starts.Length || SmoothSharedVertices || dryTail!=null)
                throw new InvalidOperationException("Incomplete watershed grid or missing authored normals.");
            int s=grid.Stride;
            var joins=new byte[grid.Starts.Length];
            var changes=new int[indices.Count/3];
            int reduced=0;
            for(int i=0;i+2<=grid.Width;i+=2)
            for(int j=0;j+2<s;j+=2)
            {
                int k=i*s+j,t=grid.Starts[k]-1;
                if(t<0)continue;
                // All four faces must exist with the original common diagonal
                // and winding. A missing face never gets filled in by an LOD.
                bool Same(int shift)
                {
                    int at=grid.Starts[k+shift]-1;
                    return at>=0 && indices[at]==indices[t]+shift &&
                        indices[at+1]==indices[t+1]+shift && indices[at+2]==indices[t+2]+shift;
                }
                if(!Same(1) || !Same(s) || !Same(s+1))continue;
                int a=2*indices[t]-k,b=2*indices[t+1]-k,c=2*indices[t+2]-k,d=2*indices[t+5]-k;
                bool Upright(int x,int y,int z)=>
                    Vector3.Cross(positions[y]-positions[x],positions[z]-positions[x]).y>0;
                if(!OpenGround(a) || !OpenGround(b) || !OpenGround(c) || !OpenGround(d) ||
                   !Upright(a,b,c) || !Upright(c,d,a) ||
                   !LinearEdge(a,b) || !LinearEdge(b,c) || !LinearEdge(c,d) ||
                   !LinearEdge(d,a) || !LinearEdge(a,c))continue;
                joins[(a+b)/2]++; joins[(b+c)/2]++; joins[(c+d)/2]++; joins[(d+a)/2]++;
                changes[t/3]=k+1;
                changes[(grid.Starts[k+1]-1)/3]=changes[(grid.Starts[k+s]-1)/3]=
                    changes[(grid.Starts[k+s+1]-1)/3]=-1;
                reduced++;
            }
            if(reduced==0)return null;

            var far=new ValleyMesh();
            var remap=new int[VertexCount];
            int Map(int id)
            {
                int dst=remap[id];
                if(dst==0)remap[id]=dst=1+far.Add(positions[id],normals[id],paints[id],edgeDistances[id]);
                return dst-1;
            }
            void Emit(int a,int b,int c)=>far.Face(Map(a),Map(b),Map(c));
            // AC is always the interior diagonal. Only remove an outer
            // midpoint if *both* incident patches reduced. This pins every
            // tile boundary and every edge touching a hole, cliff or wedge.
            void Half(int a,int b,int c)
            {
                int ab=(a+b)/2,bc=(b+c)/2;
                bool splitAB=joins[ab]!=2,splitBC=joins[bc]!=2;
                if(splitAB)Emit(a,ab,splitBC ? bc : c);
                Emit(splitAB ? ab : a,b,splitBC ? bc : c);
                if(splitBC)Emit(a,bc,c);
            }
            for(int t=0;t<indices.Count;t+=3)
            {
                int action=changes[t/3];
                if(action==0) { Emit(Index(t),Index(t+1),Index(t+2)); continue; }
                if(action>0)
                {
                    int k=action-1;
                    int a=2*indices[t]-k,b=2*indices[t+1]-k,c=2*indices[t+2]-k,d=2*indices[t+5]-k;
                    Half(a,b,c); Half(c,d,a);
                }
                t+=3; // Replaced a complete pair of triangles.
            }
            if(far.IndexCount>=IndexCount || far.VertexCount>=VertexCount)
                throw new InvalidOperationException("Watershed reduction did not reduce the grid.");
            return far;
        }

        // Set once per survey. Unity culls the tile and selects the projected
        // tier for each view, including the planar return. Zero on the final
        // tier means no distance cull. There is never a second physics owner.
        internal void BindWatershedLod(Transform surface,Material material,
            List<UnityEngine.Object> owned,List<Transform>? renewable)
        {
            var far=DistantWatershed();
            if(far==null)return;
            var near=surface.GetComponent<MeshRenderer>();
            var source=surface.GetComponent<MeshFilter>().sharedMesh;
            if(!near || near.sharedMaterial!=material || !source || source.GetIndexCount(0)!=IndexCount ||
               source.vertexCount!=VertexCount || surface.GetComponent<LODGroup>())
                throw new InvalidOperationException("Unexpected watershed renderer.");
            var bounds=source.bounds;
            float diameter=bounds.size.magnitude;
            // Conservative design target at the tile centre: at most 1/4096
            // of viewport height for a split-edge error at unit LOD bias.
            float threshold=Mathf.Min(.25f,diameter/(2*MidpointError*4096));
            if(!(threshold>0))throw new InvalidOperationException("Empty watershed extent.");
            var mesh=far.Bake(source.name+" distant");
            GameObject? child=null;
            LODGroup? group=null;
            try
            {
                child=new GameObject(mesh.name) { layer=surface.gameObject.layer };
                child.transform.SetParent(surface,false);
                child.AddComponent<MeshFilter>().sharedMesh=mesh;
                var distant=child.AddComponent<MeshRenderer>();
                distant.sharedMaterial=material;
                distant.renderingLayerMask=near.renderingLayerMask;
                distant.shadowCastingMode=near.shadowCastingMode;
                distant.receiveShadows=near.receiveShadows;
                distant.lightProbeUsage=near.lightProbeUsage;
                distant.reflectionProbeUsage=near.reflectionProbeUsage;
                group=surface.gameObject.AddComponent<LODGroup>();
                group.SetLODs(new[]{new LOD(threshold,new Renderer[]{near}),new LOD(0,new Renderer[]{distant})});
                group.localReferencePoint=bounds.center;
                group.size=diameter;
                owned.Add(mesh);
                renewable?.Add(child.transform);
            }
            catch
            {
                if(group!=null)
                {
                    group.enabled=false;
                    if(Application.isPlaying)UnityEngine.Object.Destroy(group);
                    else UnityEngine.Object.DestroyImmediate(group);
                }
                if(child!=null)child.SetActive(false);
                owned.Remove(mesh);
                DiscardFailed(mesh,child);
                throw;
            }
        }
    }
}
