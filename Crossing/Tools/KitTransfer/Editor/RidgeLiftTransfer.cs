#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using Kit=Crossing.Editor.RidgeKitTransfer;
using Lift=Crossing.RidgeLiftGeometry;

namespace Crossing.Editor
{
    // A separate transfer from the court assembly. Existing master files,
    // including both lift elevators, are never destinations of this utility.
    public static class RidgeLiftTransfer
    {
        private const float Tolerance=.001f;
        private static readonly Vector3 Centre=new(0,1.05625f,.34f);
        private static void Check(bool ok,string detail)
        {
            if(!ok)throw new InvalidOperationException("Court forklift: "+detail);
        }

        public static void Export()=>Process(true);
        public static void Verify()=>Process(false);

        private static void Process(bool write)
        {
            var pending=new Dictionary<(string,int),Mesh>();
            var family=new Kit.Family(Lift.Keys,(key,lod)=>pending[(key,lod)],Lift.Sockets,.10f,.025f,.002f)
            {
                Align=(_,group)=>{group.localReferencePoint=Centre;group.size=3.1f;}
            };
            Check(family.Keys.Length==2 && family.Keys[0]=="CourtForklift" &&
                family.Keys[1]=="CourtForkliftGlass","master list");
            try
            {
                // Check both sites at every level before touching the kit folder.
                if(write)
                    foreach(var key in family.Keys)
                    for(int lod=0;lod<family.Cut.Length;lod++)
                    {
                        var mesh=Lift.Take(key,lod);
                        pending.Add((key,lod),mesh);
                        Inspect(mesh,key==family.Keys[1]);
                    }
                Kit.Process(write,family);
            }
            finally
            {
                foreach(var mesh in pending.Values)
                    if(mesh && !EditorUtility.IsPersistent(mesh))UnityEngine.Object.DestroyImmediate(mesh);
            }

            var ids=new HashSet<string>();
            void Register(string path)
            {
                string id=AssetDatabase.AssetPathToGUID(path);
                Check(id.Length==32 && ids.Add(id) && AssetDatabase.GUIDToAssetPath(id)==path,path);
            }
            foreach(var key in family.Keys)
            {
                string path=Kit.Prefab(key);
                Register(path);
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Kit.RequireObject(prefab,path);
                var group=prefab.GetComponent<LODGroup>();
                Kit.RequireObject(group,path);
                Check(group.localReferencePoint==Centre && Mathf.Approximately(group.size,3.1f),key+" alignment");
                for(int lod=0;lod<family.Cut.Length;lod++)
                {
                    path=Kit.Asset(key,lod);
                    Register(path);
                    var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    Kit.RequireObject(mesh,path);
                    Inspect(mesh,key==family.Keys[1]);
                }
            }
            Debug.Log($"LIFT PASS mode={(write?"export":"verify")} guids={ids.Count} tyres=4 forks=2 sites=2");
        }

        private static void Inspect(Mesh mesh,bool glass)
        {
            var p=mesh.vertices;
            var faces=mesh.triangles;
            var low=mesh.bounds.min;
            var high=mesh.bounds.max;
            Check(mesh.isReadable && mesh.subMeshCount==1 && mesh.vertexCount<65536 &&
                faces.Length>0 && faces.Length%3==0,mesh.name+" streams");
            for(int i=0;i<faces.Length;i+=3)
            {
                var a=p[faces[i]];
                var b=p[faces[i+1]];
                var c=p[faces[i+2]];
                Check(Vector3.Cross(b-a,c-a).sqrMagnitude>1e-15f,mesh.name+" collapsed face");
                if(glass)continue;
                // The clear mast is a through opening. Exclude long triangles
                // spanning that view, even when no corner sits inside it.
                var min=Vector3.Min(a,Vector3.Min(b,c));
                var max=Vector3.Max(a,Vector3.Max(b,c));
                Check(max.z<=-.32f || max.y<=1.44f || min.y>=1.80f ||
                    max.x<=-.29f || min.x>=.29f,mesh.name+" opaque sight obstruction");
                Check(max.z<=-.46f || min.z>=.15f || max.y<=1.18f || min.y>=1.82f ||
                    (min.x>=-.45f && max.x<=.45f),mesh.name+" obstructed cab entry");
            }
            if(glass)
            {
                var normals=mesh.normals;
                Check(p.Length==8 && faces.Length==12 && normals[0].z>.96f &&
                    normals[4].y>.999f && high.y<=2.07f,mesh.name+" windscreen or roof");
                return;
            }
            Check(low.x>=-.87f && high.x<=.87f && low.z>=-1.20f &&
                Mathf.Abs(high.z-1.87f)<Tolerance && Mathf.Abs(low.y)<Tolerance &&
                Mathf.Abs(high.y-2.1125f)<Tolerance,mesh.name+" envelope");
            int wheels=0,tips=0;
            foreach(var v in p)
            {
                var yard=Lift.Yard+v;
                Check(yard.x>=-21.36f && yard.x<=-19.60f && yard.z>=-124.01f &&
                    yard.z<=-120.90f && yard.y<=3.33f,mesh.name+" aggregate bay");
                // Convert from court space to the arcade drawing. The shoe,
                // cabinet and pier keep-outs preserve the public aisle beside the service arch.
                var bay=Lift.Bay+Lift.Bearing*v+Vector3.forward*2.46f;
                Check(bay.x>=2.85f && bay.x<=6.40f && bay.z>=.90f &&
                    bay.z<=3.80f && bay.y<=2.18f,mesh.name+" market arch");
                if(v.y<=Tolerance)
                {
                    Check(Mathf.Abs(Mathf.Abs(v.z)-.73f)<Tolerance && Mathf.Abs(v.x)>=.565f &&
                        Mathf.Abs(v.x)<=.855f && bay.z<=3.55f &&
                        Mathf.Abs(bay.y-.005f)<Tolerance && Mathf.Abs(yard.y-1.205f)<Tolerance,
                        mesh.name+" tyre off its landing");
                    wheels|=1<<((v.x>0?2:0)+(v.z>0?1:0));
                }
                if(v.z>1.86f)
                {
                    Check(v.y>=.08f && v.y<.12f && Mathf.Abs(v.x)>.30f &&
                        Mathf.Abs(v.x)<.44f,mesh.name+" fork toe");
                    tips|=v.x>0?2:1;
                }
            }
            Check(wheels==15 && tips==3,mesh.name+" missing tyre or fork");
        }
    }
}
#endif
