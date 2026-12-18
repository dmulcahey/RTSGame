#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing.Editor
{
    // Only on an isolated authoring copy. Run Export before other refreshes,
    // then Verify in the clean reopen. No editor code ships with the player.
    public static class RidgeCourtRefresh
    {
        private const string Kits="Assets/Valley/Resources/Valley/Kits/";
        private const string Shell="CourtArcade", Glass="CourtArcadeGlass";

        // Upgrade from the complete harbour01 set, with all four sockets.
        private static readonly (string key,int lod,string guid,string sha)[] Previous =
        {
            (Shell,0,"1c504076ac93244e6a9e7d0db7849502","04dccedfc418cc4949c240bd30e80f875c727e9ce8f1b3322379515f4a28c78b"),
            (Shell,1,"95245c518eaa34487862f0ee84f67d0e","b8771ac06fac142523e81b76f035557675c14a908678e3e389c894f602795e02"),
            (Shell,2,"5582ad5c95d764d9cb642a32249d18a7","8181f28abf298a1b8b9d792656539a4bc98634e7480008da2dadb9f570a34535"),
            (Glass,0,"91649dc1c721f4582a35a72625bfffb8","534ad57f5e4a54cb1b736bb47864a7f096510ad38e46cb148684e68063f1f5a8"),
            (Glass,1,"472a4f33db8654d9e8fa4116daaa6f13","c5f42a8456b46c5e6a8974242d9235ac9e8b81a0c4a96750524328823882d69f"),
            (Glass,2,"df69f3445fbc14727bcef56f7bd6e7de","b2bcd4269d84b875eeb4ba42ee4e8396ba7a3a581212cba57468f8a65171fbb9")
        };
        private static readonly (string key,string guid,string sha)[] Prefabs =
        {
            (Shell,"14a4efb5cfc0b47fd9495c53e10e651f","c58ab33058bac4e2607c8e627cdafed507a4e6793a7fe94345918514340408fd"),
            (Glass,"f840a52ad7814430eaa3bab0cd62dd91","828e1ad53020ff7927eaa35c4bfd6cba7072475ec4e0f206eca5e2f7e556fad3")
        };

        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void Require(bool ok,string reason)
        {
            if(!ok)throw new InvalidOperationException("Court refresh refused "+reason);
        }

        private static string Digest(string path)
        {
            using var sha=SHA256.Create();
            using var input=File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }

        private static void Lock(string path,string guid)
        {
            Require(File.Exists(path) && File.Exists(path+".meta") &&
                    AssetDatabase.AssetPathToGUID(path)==guid && AssetDatabase.GUIDToAssetPath(guid)==path,
                    "identity "+path);
        }

        private static void Writable(string path,string sha)
        {
            Require(AssetDatabase.IsOpenForEdit(path) && Digest(path)==sha &&
                    (File.GetAttributes(path)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))==0,
                    "unknown or protected original "+path);
        }

        private static bool Same(Mesh master,Mesh source)
        {
            var a=new List<Vector4>();
            var b=new List<Vector4>();
            master.GetUVs(0,a);
            source.GetUVs(0,b);
            return master.name==source.name && master.isReadable && master.subMeshCount==1 &&
                   master.indexFormat==IndexFormat.UInt16 && master.bounds.Equals(source.bounds) &&
                   master.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4 &&
                   master.vertices.SequenceEqual(source.vertices) && master.normals.SequenceEqual(source.normals) &&
                   master.colors32.SequenceEqual(source.colors32) && a.SequenceEqual(b) &&
                   master.triangles.SequenceEqual(source.triangles);
        }

        // Reject even broad-phase overlaps with the central route. At the
        // stand the retained slab ends at x=1.21, the turned stand at 2.825.
        private static void Aisle(Vector3[] p,int[] t,string name)
        {
            for(int i=0;i<t.Length;i+=3)
            {
                Vector3 a=p[t[i]], b=p[t[i+1]], c=p[t[i+2]];
                Require(Vector3.Cross(b-a,c-a).sqrMagnitude>1e-15f,name+" collapsed triangle "+i/3);
                var low=Vector3.Min(Vector3.Min(a,b),c);
                var high=Vector3.Max(Vector3.Max(a,b),c);
                Require(high.x<=1.27f || low.x>=2.80f || high.z<=.45f || low.z>=4.48f ||
                        high.y<=.01f || low.y>=2.12f,name+" aisle overlap "+i/3);
            }
        }

        // Inspect the opaque master alone. A clear glass pass must never
        // be needed to hide sky through the storage loft or its ceiling.
        private static void Enclosure(string name,Vector3[] positions,int[] triangles)
        {
            void Surface(Vector3 point,Vector3 facing)
            {
                for(int i=0;i<triangles.Length;i+=3)
                {
                    Vector3 a=positions[triangles[i]],b=positions[triangles[i+1]],c=positions[triangles[i+2]];
                    Vector3 ab=b-a,ac=c-a,delta=point-a;
                    float area=Vector3.Dot(facing,Vector3.Cross(ab,ac));
                    if(area<1e-8f)continue;
                    float u=Vector3.Dot(facing,Vector3.Cross(delta,ac))/area;
                    float v=Vector3.Dot(facing,Vector3.Cross(ab,delta))/area;
                    if(u<-.00001f || v<-.00001f || u+v>1.00001f)continue;
                    if((point-(a+u*ab+v*ac)).sqrMagnitude<.000004f)return;
                }
                Require(false,$"{name} missing opaque surface at {point:F4} facing {facing}");
            }
            foreach(float x in new[]{-4.35f,-3.28f,.23f,1.71f,2.63f,3.98f,4.86f})
            {
                Surface(new Vector3(x,3.44f,-1.314f),Vector3.forward);
                Surface(new Vector3(x,4.12f,-.653f),Vector3.down);
            }
            Surface(new Vector3(1.943f,.005f,1.85f),Vector3.up);
            Surface(new Vector3(.23f,.005f,2.56f),Vector3.up);
            Debug.Log($"COURT ROOM {name} backing=7 ceiling=7 floor=2");
        }

        private static void Fit(string key,int lod,Mesh mesh)
        {
            var p=mesh.vertices;
            var n=mesh.normals;
            var colors=mesh.colors32;
            var uv=new List<Vector4>();
            mesh.GetUVs(0,uv);
            Require(mesh.isReadable && mesh.indexFormat==IndexFormat.UInt16 && mesh.subMeshCount==1 &&
                    p.Length>0 && p.All(v=>float.IsFinite(v.sqrMagnitude) && Mathf.Abs(v.x)<=6.65f &&
                    v.y>=-.01f && v.y<=6.54f && v.z>=-2.4f && v.z<=3.62f),mesh.name+" envelope");
            int bad=Array.FindIndex(n,v=>!(Mathf.Abs(v.sqrMagnitude-1)<.002f));
            if(bad>=0)Require(false,$"{mesh.name} normal {bad} at {p[bad]:F5} = {n[bad]:F5}");
            Require(n.Length==p.Length &&
                    colors.Length==p.Length && mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4 &&
                    uv.Count==p.Length && uv.All(v=>float.IsFinite(v.sqrMagnitude)),mesh.name+" streams");
            Aisle(p,mesh.triangles,mesh.name);
            if(key==Glass)
            {
                int blue=0;
                float lower=float.PositiveInfinity,lip=float.NegativeInfinity;
                for(int i=0;i<p.Length;i++)
                {
                    var c=colors[i];
                    var d=uv[i];
                    Require(d.x+d.z>.02f && d.y+d.w>.02f && Mathf.Min(d.x,d.y,d.z,d.w)>=0,
                            $"{mesh.name} tile widths {i} at {p[i]:F5} uv={d:F5}");
                    if(c.a==255)
                    {
                        Require(c.r==6 && c.g==32 && c.b==159 && n[i].y>0 && p[i].z>.93f,
                                $"{mesh.name} cobalt {i} at {p[i]:F5} normal {n[i]:F5} color {c}");
                        if(Mathf.Abs(p[i].x-2.575f)<.003f)
                        {
                            if(p[i].z<1)lower=Mathf.Min(lower,p[i].y);
                            if(p[i].z>3.46f)lip=Mathf.Max(lip,p[i].y);
                        }
                        blue++;
                    }
                    else Require(c.a==0 && c.r==255 && c.g==255 && c.b==255,mesh.name+" clear color");
                }
                string measured=$"{mesh.name} cobalt facets={blue/4} clear={(p.Length-blue)/4} " +
                    $"inner={lower:F4}m lip={lip:F4}m rise={lip-lower:F4}m";
                Debug.Log("COURT GLAZING "+measured);
                Require(blue==192*(lod==0?4:lod==1?2:1) && p.Length>blue+36 &&
                        p.Any(v=>v.y>5.5f) && p.Any(v=>v.z>3.4f) &&
                        lip-lower>1.26f && lip>5.25f && lower>3.90f,measured+" roof aperture or hood");
            }
            else
            {
                Enclosure(mesh.name,p,mesh.triangles);
                foreach(var source in new[]{new Vector3(0,3.46f,2.27f),
                        new Vector3(-3.93f,3.16f,1.38f),new Vector3(3.51f,3.32f,1.83f)})
                {
                    bool front=false,down=false;
                    for(int i=0;i<p.Length;i++)
                    {
                        var d=p[i]-source;
                        if(colors[i].a!=255 || colors[i].r<96 || colors[i].r>112 || colors[i].g<25 ||
                            colors[i].g>40 || colors[i].b>15 || Mathf.Abs(d.x)>1.31f || d.y<0 || d.y>.13f ||
                            Mathf.Abs(d.z)>.17f)continue;
                        front|=n[i].z>.75f;
                        down|=n[i].y<-.9f;
                    }
                    Require(front && down,$"{mesh.name} diffuser near {source:F3} front={front} down={down}");
                }
                // Exclude the floor and bevelled threshold as witnesses
                // for both the three feet and the projecting metal rim.
                bool Shoe(Vector3 v)=>Mathf.Abs(v.y)<.0001f && v.z>2 && v.z<2.21f;
                int west=p.Count(v=>v.x< -5.8f && Shoe(v));
                int east=p.Count(v=>v.x>5.8f && Shoe(v));
                int centre=p.Count(v=>v.x> -1.8f && v.x<-.66f && Shoe(v));
                float crown=p.Max(v=>v.y), overhang=p.Where(v=>v.y>5.21f).Select(v=>v.z).DefaultIfEmpty(-1).Max();
                string measured=$"{mesh.name} low pier vertices west={west} centre={centre} east={east} " +
                    $"crown={crown:F4}m overhang={overhang:F4}m";
                Debug.Log("COURT PROFILE "+measured);
                Require(west>0 && east>0 && centre>0 && crown>5.8f && overhang>3.44f,
                        measured+" required each pier>0, crown>5.8m, overhang>3.44m");
            }
            Debug.Log($"COURT MASTER {mesh.name} vertices={p.Length} triangles={mesh.GetIndexCount(0)/3} min={mesh.bounds.min:F4} max={mesh.bounds.max:F4}");
        }

        private static long FileId(UnityEngine.Object value,string guid)
        {
            Require(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(value,out string recorded,out long id) &&
                    recorded==guid && id!=0,"missing local reference "+value.name);
            return id;
        }

        // Existing GameObjects and components must survive SaveAsPrefabAsset
        // with their exact file IDs, including all four existing mounts.
        private static Dictionary<string,long> Links(string key,string guid)
        {
            string path=Kits+key+".prefab";
            var root=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            RidgeKitTransfer.RequireObject(root,key);
            Require(root.name==key && root.layer==8 && !EditorUtility.IsDirty(root) &&
                    root.GetComponentsInChildren<Collider>(true).Length==0,key+" origin");
            var ids=new Dictionary<string,long>();
            foreach(var tr in root.GetComponentsInChildren<Transform>(true))
            {
                ids.Add(tr.name,FileId(tr.gameObject,guid));
                foreach(var part in tr.GetComponents<Component>())
                    ids.Add(tr.name+"/"+part.GetType().Name,FileId(part,guid));
            }
            Require(root.transform.childCount==(key==Glass?3:7),key+" child count");
            if(key==Shell)
            {
                Require(root.transform.Find("Counter").localPosition==Vector3.zero &&
                        root.transform.Find("Pendant").localPosition==new Vector3(0,3.46f,2.27f),
                        "changed original mounts");
                Require(root.transform.Find("PendantWest").localPosition==new Vector3(-3.93f,3.16f,1.38f) &&
                            root.transform.Find("PendantEast").localPosition==new Vector3(3.51f,3.32f,1.83f),
                            "side mounts");
            }
            var levels=root.GetComponent<LODGroup>().GetLODs();
            Require(levels.Length==3,key+" levels");
            for(int i=0;i<levels.Length;i++)
            {
                Require(levels[i].renderers.Length==1,key+" renderer count");
                var r=levels[i].renderers[0];
                var m=r.GetComponent<MeshFilter>().sharedMesh;
                Require(r.name==key+"_LOD"+i && r.sharedMaterial.name==(key==Glass?"RidgeGlass":"RidgeWorks") &&
                        AssetDatabase.GetAssetPath(m)==Kits+key+"_LOD"+i+".asset",key+" renderer link "+i);
            }
            return ids;
        }

        private static void SaveBoundsAndMounts(string key)
        {
            string path=Kits+key+".prefab";
            var root=PrefabUtility.LoadPrefabContents(path);
            try
            {
                foreach(var (name,point) in RidgeCourtGeometry.Sockets(key))
                {
                    var old=root.transform.Find(name);
                    Require(old && old.localPosition==point,"socket "+name);
                }
                root.GetComponent<LODGroup>().RecalculateBounds();
                PrefabUtility.SaveAsPrefabAsset(root,path,out bool ok);
                Require(ok,"save "+key);
            }
            finally {PrefabUtility.UnloadPrefabContents(root);}
            AssetDatabase.ImportAsset(path,ImportAssetOptions.ForceSynchronousImport);
        }

        private static void Process(bool write)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,"editor state");
            var fresh=new List<Mesh>();
            var pending=new List<(Mesh old,Mesh next,string path,string guid,string meta,long id)>();
            var references=new Dictionary<string,(Dictionary<string,long> ids,string meta)>();
            int previous=0;
            try
            {
                // Finish validation for every source asset before the first edit.
                foreach(var (key,lod,guid,sha) in Previous)
                {
                    string name=key+"_LOD"+lod;
                    string path=Kits+name+".asset";
                    Lock(path,guid);
                    var old=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    RidgeKitTransfer.RequireObject(old,path);
                    Require(old.name==name && old.isReadable && !EditorUtility.IsDirty(old),path);
                    var next=RidgeCourtGeometry.Take(key,lod);
                    fresh.Add(next);
                    Fit(key,lod,next);
                    if(!Same(old,next))
                    {
                        Require(write,"mismatch "+path);
                        Writable(path,sha);
                        previous++;
                    }
                    pending.Add((old,next,path,guid,Digest(path+".meta"),FileId(old,guid)));
                }
                Require(previous==0 || previous==Previous.Length,"partial transfer");
                foreach(var (key,guid,sha) in Prefabs)
                {
                    string path=Kits+key+".prefab";
                    Lock(path,guid);
                    if(previous>0)Writable(path,sha);
                    references.Add(key,(Links(key,guid),Digest(path+".meta")));
                }
                if(previous>0)
                {
                    foreach(var item in pending)
                    {
                        EditorUtility.CopySerialized(item.next,item.old);
                        EditorUtility.SetDirty(item.old);
                    }
                    foreach(var item in pending)
                        Require(Same(item.old,item.next),"in-memory transfer "+item.path);
                    foreach(var item in pending)AssetDatabase.SaveAssetIfDirty(item.old);
                    foreach(var (key,_,_) in Prefabs)SaveBoundsAndMounts(key);
                }
                foreach(var item in pending)
                {
                    Lock(item.path,item.guid);
                    Require(Digest(item.path+".meta")==item.meta && FileId(item.old,item.guid)==item.id &&
                            Same(item.old,item.next),"final mesh "+item.path);
                }
                foreach(var (key,guid,_) in Prefabs)
                {
                    string path=Kits+key+".prefab";
                    Lock(path,guid);
                    var original=references[key];
                    var after=Links(key,guid);
                    Require(Digest(path+".meta")==original.meta &&
                            original.ids.All(pair=>after.TryGetValue(pair.Key,out long id) && id==pair.Value),
                            "changed prefab reference "+key);
                    Debug.Log($"COURT LINKS {key} preserved={original.ids.Count} final={after.Count}");
                }
                RidgeKitTransfer.Verify();
                Debug.Log($"COURT PASS mode={(write?"export":"verify")} meshes={pending.Count} changed={previous} aisle=1.53m");
            }
            finally
            {
                foreach(var next in fresh)UnityEngine.Object.DestroyImmediate(next);
            }
        }
    }
}
#endif
