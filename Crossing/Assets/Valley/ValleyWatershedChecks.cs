#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    internal sealed partial class ValleyMesh
    {
        // Null-device geometry control for the Foothills producer. A signed
        // edge inventory catches unstitched T-junctions and reversed faces
        // without assuming any particular diagonal in the reduced mesh.
        public static void CheckWatershedLod()
        {
            if(!Application.isBatchMode || Application.isPlaying ||
               SystemInfo.graphicsDeviceType!=UnityEngine.Rendering.GraphicsDeviceType.Null)
                throw new InvalidOperationException("Use the inactive Null Editor.");
            static void Need(bool ok,string reason)
            {
                if(!ok)throw new InvalidOperationException("Watershed LOD: "+reason);
            }
            const int width=8,depth=8,stride=depth+1;
            // Staged geometric controls only. All three windings used by
            // Foothills, a hole, a sharp peak and a material boundary.
            static ValleyMesh Patch(int winding,int defect)
            {
                var land=new ValleyMesh();
                land.BeginWatershed(width,depth);
                for(int i=0;i<=width;i++)
                for(int j=0;j<=depth;j++)
                {
                    bool middle=i==3 && j==3;
                    land.Add(new Vector3(winding==0 ? -i : i,defect==2 && middle ? 5 : 0,j),
                        Vector3.up,new Color32((byte)i,(byte)j,99,65),new Vector4(i,j,0,defect==3 && middle ? -2 : -1));
                    if(i==0 || j==0 || defect==1 && middle)continue;
                    int a=(i-1)*stride+j-1;
                    if(winding==0)land.WatershedFace(a,a+stride,a+stride+1,a+1);
                    else if(winding==1)land.WatershedFace(a,a+1,a+stride+1,a+stride);
                    else land.WatershedFace(a+1,a+stride+1,a+stride,a);
                }
                return land;
            }
            static Dictionary<(int,int),int> Rim(ValleyMesh mesh)
            {
                var rim=new Dictionary<(int,int),int>();
                void Edge(int a,int b)
                {
                    var key=a<b ? (a,b) : (b,a);
                    rim.TryGetValue(key,out int count);
                    count+=a<b ? 1 : -1;
                    if(count==0)rim.Remove(key); else rim[key]=count;
                }
                for(int i=0;i<mesh.indices.Count;i+=3)
                {
                    var a=mesh.positions[mesh.Index(i)];
                    var b=mesh.positions[mesh.Index(i+1)];
                    var c=mesh.positions[mesh.Index(i+2)];
                    Need(Vector3.Cross(b-a,c-a).y>0,"fold or reversed face");
                    static int Vertex(Vector3 p)=>(int)Mathf.Abs(p.x)*stride+(int)p.z;
                    Edge(Vertex(a),Vertex(b)); Edge(Vertex(b),Vertex(c)); Edge(Vertex(c),Vertex(a));
                }
                return rim;
            }
            for(int winding=0;winding<3;winding++)
            for(int defect=0;defect<4;defect++)
            {
                var src=Patch(winding,defect);
                int old=src.IndexCount;
                var edge=Rim(src);
                var far=src.DistantWatershed() ?? throw new InvalidOperationException("No terrain reduction.");
                var actual=Rim(far);
                Need(src.IndexCount==old && far.IndexCount<old && edge.Count==actual.Count,"lost boundary");
                foreach(var pair in edge)
                    Need(actual.TryGetValue(pair.Key,out int count) && pair.Value==count,"edge mismatch");
                if(defect==0)
                {
                    int inside=(width/2-1)*(depth/2-1);
                    Need(far.IndexCount==3*(2*inside+2*(width+depth)-2),"unexpected flat topology");
                }
                bool retained=false;
                for(int i=0;i<far.VertexCount;i++)
                {
                    var p=far.positions[i];
                    int id=(int)Mathf.Abs(p.x)*stride+(int)p.z;
                    retained|=id==3*stride+3;
                    Need(p.Equals(src.positions[id]) && far.normals[i].Equals(src.normals[id]) &&
                        far.paints[i].Equals(src.paints[id]) && far.edgeDistances[i].Equals(src.edgeDistances[id]),
                        "authored channel changed");
                }
                Need(retained==(defect!=0),"lost rim, peak or material selector");
            }
            var duplicate=Patch(0,0);
            bool refused=false;
            try { duplicate.WatershedFace(0,stride,stride+1,1); }
            catch(InvalidOperationException) { refused=true; }
            Need(refused,"accepted a duplicate cell");

            // Use the same public production constructor as the parcel
            // controls. Report candidate geometry only, never GPU timings.
            foreach(bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(68231,compact).WithSites(Array.Empty<RidgeSite>());
                int tiles=0,changed=0;
                long fine=0,distant=0,added=0;
                foreach(var tile in ValleyTerrain.Hinterland(map))
                {
                    tiles++;
                    var full=tile.Stone;
                    int before=full.IndexCount;
                    var far=full.DistantWatershed();
                    Need(full.IndexCount==before,"mutated the full picking mesh");
                    fine+=before/3;
                    distant+=(far?.IndexCount ?? before)/3;
                    if(far==null)continue;
                    changed++;
                    added+=(long)far.VertexCount*SurfaceStride+
                        (long)far.IndexCount*(far.VertexCount>ushort.MaxValue ? sizeof(int) : sizeof(ushort));
                }
                Need(changed>0 && distant<fine,"current generator did not produce a reduced terrain tile");
                Debug.Log($"WATERSHED compact={compact} tiles={tiles} reduced={changed} nearTriangles={fine} "+
                    $"farTriangles={distant} extraStreamBytes={added}");
            }
        }
    }
}
#endif
