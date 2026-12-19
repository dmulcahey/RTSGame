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

        // Pin all six existing meshes plus both prefabs before transfer.
        private static readonly (string key,int lod,string guid,string sha)[] Previous =
        {
            (Shell,0,"1c504076ac93244e6a9e7d0db7849502","7505e0aa9f33bb65bffbe182cee22215d1796cc192b213ac96b7925f7e589a37"),
            (Shell,1,"95245c518eaa34487862f0ee84f67d0e","3525306149eafb45ee660501e6cd1720b237e36acacedbf1354a6a06efc56bd2"),
            (Shell,2,"5582ad5c95d764d9cb642a32249d18a7","09a315c64d6721a3cdc9e52ff032256c3d1b4c4b530d0c5be6aeae8bd92d8af1"),
            (Glass,0,"91649dc1c721f4582a35a72625bfffb8","702f3ebc3ba859fcb109b061e0920c58dbb8bc87f8b98c91920179cfe1474d78"),
            (Glass,1,"472a4f33db8654d9e8fa4116daaa6f13","b58378df3c0d83d67d27c5e472a2533864a51770d82409a9c94b10ca3b377b22"),
            (Glass,2,"df69f3445fbc14727bcef56f7bd6e7de","6c0e922f8a46ea699040865238a3def15bfdeb2024165d279335ba790d28f578")
        };
        private static readonly (string key,string guid,string sha)[] Prefabs =
        {
            (Shell,"14a4efb5cfc0b47fd9495c53e10e651f","1b2cae6d05b72630bc2afb0c4807878cd009bb0fae5d25312d1dd06aa4bc558b"),
            (Glass,"f840a52ad7814430eaa3bab0cd62dd91","80a5aab050916a411f4afca4287aaca4acc378dc39ab2fe8e82f331216949898")
        };

        // An intact V3 kit needs only the opaque rails corrected. Retain
        // its glass, registration, sockets and prefabs byte for byte.
        private static readonly Dictionary<string,string> Intermediate = new()
        {
            {Kits+"CourtArcadeGlass_LOD0.asset","425d758c7ee1005e71d4259e367947e3af3c3ce91388349e91053d8aa77d8e49"},
            {Kits+"CourtArcadeGlass_LOD1.asset","fdacb762dfac92027f9a4b2857cd34e852c673f1367c7d437ac17ae5053a6cb2"},
            {Kits+"CourtArcadeGlass_LOD2.asset","7f05414b5ce04422c626db2317d44b6404c16283cc61640f70ecc22b7be48b5f"},
            {Kits+"CourtArcade_LOD0.asset","0dcbc0feba8d727e0f8e0d55262d9c16d4995b63a25de6d91879b1741e5be69e"},
            {Kits+"CourtArcade_LOD1.asset","895e2ded3d6af8116dd3fb0c06849aa2457ada0330bf847367d4e054242970a8"},
            {Kits+"CourtArcade_LOD2.asset","114a28b7673c9217837a511011e09849448c128aba1a2320806868363877f18b"},
            {Kits+"CourtArcade.prefab","7b8f51c0b03f0f7e2c4dd1b2b90556279d94714e5209d06c0ecf78b73caaf8ed"},
            {Kits+"CourtArcadeGlass.prefab","536a4f104d8b3a74d9f29ec6bb5de594065b14b0d55784724cac18dacf897dee"},
        };

        // The approved rail correction changed only the three shell meshes.
        // Require the entire matching set before refreshing both layers.
        private static readonly Dictionary<string,string> Reviewed = new(Intermediate)
        {
            [Kits+"CourtArcade_LOD0.asset"]="97f97c638d5c32c85165dcdced2c2d42017d16f219bc4d719f3d628434490287",
            [Kits+"CourtArcade_LOD1.asset"]="9d7e399456c01fc93196fbcb73281ea91a499e0effa6cc233435e204534ce144",
            [Kits+"CourtArcade_LOD2.asset"]="97a1a2752585a948959b0a46d946540c6b69fe17d1d8f2b340902b87bb6cbb51",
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

        private static bool SameGeometry(Mesh master,Mesh source)
        {
            return master.name==source.name && master.isReadable && master.subMeshCount==1 &&
                   master.indexFormat==IndexFormat.UInt16 && master.bounds.Equals(source.bounds) &&
                   master.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4 &&
                   master.vertices.SequenceEqual(source.vertices) && master.normals.SequenceEqual(source.normals) &&
                   master.colors32.SequenceEqual(source.colors32) && master.triangles.SequenceEqual(source.triangles);
        }

        private static bool Same(Mesh master,Mesh source)
        {
            var a=new List<Vector4>();
            var b=new List<Vector4>();
            master.GetUVs(0,a);
            source.GetUVs(0,b);
            return SameGeometry(master,source) && a.SequenceEqual(b);
        }

        // The clear strip continues through the folded doors to the rear service wall.
        private static void Aisle(Vector3[] p,int[] t,string name)
        {
            for(int i=0;i<t.Length;i+=3)
            {
                Vector3 a=p[t[i]], b=p[t[i+1]], c=p[t[i+2]];
                Require(Vector3.Cross(b-a,c-a).sqrMagnitude>1e-15f,name+" collapsed triangle "+i/3);
                var low=Vector3.Min(Vector3.Min(a,b),c);
                var high=Vector3.Max(Vector3.Max(a,b),c);
                Require(high.x<=1.27f || low.x>=2.80f || high.z<=-1.70f || low.z>=4.48f ||
                        high.y<=.01f || low.y>=2.12f,$"{name} aisle overlap {i/3} low={low:F4} high={high:F4}");
            }
        }

        // Exercise the same nested source, slot names and placements as the
        // player. Inspect every LOD, including meshes with a disabled renderer.
        private static void MarketRows()
        {
            const string path="Assets/Valley/Resources/Valley/Assemblies/MarketRow.prefab";
            var source=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            RidgeKitTransfer.RequireObject(source,path);
            foreach(float wing in new[]{-9.46f,9.46f})
            {
                var row=UnityEngine.Object.Instantiate(source);
                try
                {
                    RidgeCourtGeometry.FitActiveRow(row.transform,wing);
                    var parts=row.GetComponentsInChildren<MeshFilter>();
                    int active=0;
                    foreach(Transform slot in row.transform)
                        if(slot.gameObject.activeSelf)active++;
                    Require(active==10 && parts.Length>=active,$"wing={wing} slots={active} meshes={parts.Length}");
                    foreach(var part in parts)
                    {
                        var mesh=part.sharedMesh;
                        RidgeKitTransfer.RequireObject(mesh,part.name);
                        var p=mesh.vertices;
                        var local=row.transform.worldToLocalMatrix*part.transform.localToWorldMatrix;
                        for(int i=0;i<p.Length;i++)p[i]=local.MultiplyPoint3x4(p[i]);
                        Aisle(p,mesh.triangles,$"wing={wing} {part.name}");
                    }
                    Debug.Log($"COURT FOYER wing={wing} active={active} nestedMeshes={parts.Length} aisle=1.53m");
                }
                finally {UnityEngine.Object.DestroyImmediate(row);}
            }
        }

        // The outer cobalt ring shares every sampled point with the opaque
        // turn. Check all three LODs, including both descending jambs.
        private static void Roll(Mesh shell,Mesh glass)
        {
            var blue=glass.colors32;
            var lips=glass.vertices.Where((v,i)=>blue[i].a==255).GroupBy(v=>v.x)
                .Select(g=>g.OrderByDescending(v=>v.z).First()).OrderBy(v=>v.x).ToArray();
            var points=shell.vertices;
            var colors=shell.colors32;
            var ivory=new HashSet<Vector3>(points.Where((p,i)=>colors[i].r==190 && colors[i].g==188 && colors[i].b==175));
            Require(lips.Length>=17 && lips.First().y<1.65f && lips.Last().y<1.65f &&
                lips.All(p=>ivory.Contains(p)),shell.name+" disconnected ring");
            Debug.Log($"COURT ROLL {shell.name} lipPoints={lips.Length} sealed=true");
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
                Surface(new Vector3(x,3.44f,-1.82f),Vector3.forward);
                Surface(new Vector3(x,3.67f,-.653f),Vector3.down);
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
                    p.Length>0 && p.All(v=>float.IsFinite(v.sqrMagnitude) && (v.x>=-9.19f || (v.x>=-9.63f && v.y>=2.87f && v.y<=3.36f)) && v.x<=7.12f &&
                    v.y>=-.06f && v.y<=5.96f && v.z>=-2.31f && v.z<=4.4f),mesh.name+" envelope");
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
                        Require(c.r==6 && c.g==32 && c.b==159 && n[i].y<0 && p[i].z>.75f,
                                $"{mesh.name} cobalt {i} at {p[i]:F5} normal {n[i]:F5} color {c}");
                        if(Mathf.Abs(p[i].x+4.685f)<.003f)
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
                Require(blue==4*(lod==0?384:lod==1?192:64) && p.Length>blue+24 &&
                        p.Any(v=>v.y>5.5f) && p.Any(v=>v.z>3.4f) &&
                        lip-lower>1.9f && lip>4.24f && lower>2.27f,measured+" roof aperture or hood");
            }
            else
            {
                Enclosure(mesh.name,p,mesh.triangles);
                foreach(var source in new[]{new Vector3(-2.4f,3.28f,2.27f),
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
                bool Shoe(Vector3 v)=>Mathf.Abs(v.y-.005f)<.0001f && v.z>1.44f && v.z<3.03f;
                int west=p.Count(v=>v.x< -5.8f && Shoe(v));
                int east=p.Count(v=>v.x>5.8f && Shoe(v));
                int centre=p.Count(v=>v.x> -.65f && v.x<1.13f && Shoe(v));
                float crown=p.Max(v=>v.y), overhang=-1;
                // Slice triangles at the inspection plane. A vertex-only test
                // misses the lower-detail arch where a full course spans it.
                var tri=mesh.triangles;
                for(int i=0;i<tri.Length;i+=3)
                for(int j=0;j<3;j++)
                {
                    var a=p[tri[i+j]];
                    var b=p[tri[i+(j+1)%3]];
                    if(a.y<=5.21f && b.y>5.21f)
                        overhang=Mathf.Max(overhang,Mathf.Lerp(a.z,b.z,(5.21f-a.y)/(b.y-a.y)));
                }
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

        // The linked prefabs, component IDs and side mounts stay fixed.
        private static Dictionary<string,long> Links(string key,string guid,bool previous=false)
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
                        root.transform.Find("Pendant").localPosition==(previous?new Vector3(0,3.46f,2.27f):new Vector3(-2.4f,3.28f,2.27f)),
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

        private static void Refit(string key)
        {
            string path=Kits+key+".prefab";
            var root=PrefabUtility.LoadPrefabContents(path);
            try
            {
                if(key==Shell)
                    root.transform.Find("Pendant").localPosition=RidgeCourtGeometry.Sockets(key).Single(s=>s.name=="Pendant").point;
                var group=root.GetComponent<LODGroup>();
                group.RecalculateBounds();
                RidgeCourtGeometry.AlignMarket(key,group);
                PrefabUtility.SaveAsPrefabAsset(root,path,out bool saved);
                Require(saved,"could not update "+key);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        private static void Process(bool write)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,"editor state");
            var fresh=new List<Mesh>();
            var pending=new List<(Mesh old,Mesh next,string path,string guid,string meta,long id)>();
            var references=new Dictionary<string,(Dictionary<string,long> ids,string meta)>();
            var changed=new List<(Mesh old,Mesh next)>();
            try
            {
                bool staged=write && Intermediate.All(pair=>Digest(pair.Key)==pair.Value);
                bool reviewed=write && Reviewed.All(pair=>Digest(pair.Key)==pair.Value);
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
                        Require(write,"reopen mismatch "+path);
                        if(staged)
                        {
                            int caps=lod==0?96:lod==1?68:40;
                            Require(key==Shell && old.bounds.Equals(next.bounds) &&
                                old.vertexCount-next.vertexCount==4*caps &&
                                old.triangles.Length-next.triangles.Length==6*caps,
                                "unexpected V3 rail delta "+path);
                        }
                        Writable(path,reviewed?Reviewed[path]:staged?Intermediate[path]:sha);
                        changed.Add((old,next));
                    }
                    pending.Add((old,next,path,guid,Digest(path+".meta"),FileId(old,guid)));
                }
                Require(changed.Count==0 || changed.Count==(staged?3:6),"partial shell or glazing transfer");
                foreach(var item in pending.Where(x=>x.next.name.StartsWith(Glass+"_",StringComparison.Ordinal)))
                    Roll(pending.Single(x=>x.next.name==item.next.name.Replace(Glass,Shell)).next,item.next);
                MarketRows();
                foreach(var (key,guid,sha) in Prefabs)
                {
                    string path=Kits+key+".prefab";
                    Lock(path,guid);
                    if(changed.Count>0 && !staged)Writable(path,reviewed?Reviewed[path]:sha);
                    references.Add(key,(Links(key,guid,changed.Count>0 && !staged && !reviewed),Digest(path+".meta")));
                }
                if(changed.Count>0)
                {
                    foreach(var item in changed)
                    {
                        EditorUtility.CopySerialized(item.next,item.old);
                        EditorUtility.SetDirty(item.old);
                    }
                    foreach(var item in pending)
                        Require(Same(item.old,item.next),"in-memory transfer "+item.path);
                    foreach(var item in changed)AssetDatabase.SaveAssetIfDirty(item.old);
                    if(!staged)foreach(var pair in Prefabs)Refit(pair.key);
                }
                foreach(var item in pending)
                {
                    Lock(item.path,item.guid);
                    Require(Digest(item.path+".meta")==item.meta && FileId(item.old,item.guid)==item.id &&
                            Same(item.old,item.next),"final mesh "+item.path);
                }
                foreach(var (key,guid,sha) in Prefabs)
                {
                    string path=Kits+key+".prefab";
                    Lock(path,guid);
                    var original=references[key];
                    var after=Links(key,guid);
                    Require(Digest(path+".meta")==original.meta && after.Count==original.ids.Count &&
                            original.ids.All(pair=>after.TryGetValue(pair.Key,out long id) && id==pair.Value),
                            "changed prefab reference "+key);
                    Debug.Log($"COURT LINKS {key} preserved={original.ids.Count} final={after.Count}");
                }
                if(staged)
                    foreach(var pair in Intermediate)
                        if(!pair.Key.StartsWith(Kits+Shell+"_LOD",StringComparison.Ordinal))
                            Require(Digest(pair.Key)==pair.Value,"unexpected companion edit "+pair.Key);
                LODGroup Group(string name)=>AssetDatabase.LoadAssetAtPath<GameObject>(Kits+name+".prefab").GetComponent<LODGroup>();
                var body=Group(Shell);
                var window=Group(Glass);
                Require(body.size>16 && body.size==window.size &&
                        body.localReferencePoint==window.localReferencePoint &&
                        body.GetLODs().Select(l=>l.screenRelativeTransitionHeight).SequenceEqual(
                        window.GetLODs().Select(l=>l.screenRelativeTransitionHeight)),"unpaired LOD registration");
                RidgeKitTransfer.Verify();
                Debug.Log($"COURT PASS mode={(write?"export":"verify")} meshes={pending.Count} changed={changed.Count} aisle=1.53m z=-1.70..4.48m");
            }
            finally
            {
                foreach(var next in fresh)UnityEngine.Object.DestroyImmediate(next);
            }
        }
    }
}
#endif
