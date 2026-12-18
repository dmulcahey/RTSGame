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

        // Pin DL21. Only the three opaque shells may change.
        private static readonly (string key,int lod,string guid,string sha)[] Previous =
        {
            (Shell,0,"1c504076ac93244e6a9e7d0db7849502","1e1343e4bc6a28d6e4b5fcc0120cba0824a6df0fb9cc6f9cf19caa5a5e58dd4d"),
            (Shell,1,"95245c518eaa34487862f0ee84f67d0e","3c9730887d78de92ca483dbf3831deb22192a3d63002e38dc2a2477217d734ed"),
            (Shell,2,"5582ad5c95d764d9cb642a32249d18a7","875685b322ca6247231a52f0000ca4d632958437241817ae54c4aa581c4ea9b9"),
            (Glass,0,"91649dc1c721f4582a35a72625bfffb8","702f3ebc3ba859fcb109b061e0920c58dbb8bc87f8b98c91920179cfe1474d78"),
            (Glass,1,"472a4f33db8654d9e8fa4116daaa6f13","b58378df3c0d83d67d27c5e472a2533864a51770d82409a9c94b10ca3b377b22"),
            (Glass,2,"df69f3445fbc14727bcef56f7bd6e7de","6c0e922f8a46ea699040865238a3def15bfdeb2024165d279335ba790d28f578")
        };
        private static readonly (string key,string guid,string sha)[] Prefabs =
        {
            (Shell,"14a4efb5cfc0b47fd9495c53e10e651f","1b2cae6d05b72630bc2afb0c4807878cd009bb0fae5d25312d1dd06aa4bc558b"),
            (Glass,"f840a52ad7814430eaa3bab0cd62dd91","80a5aab050916a411f4afca4287aaca4acc378dc39ab2fe8e82f331216949898")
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

        // The old front arch had a gasket on each curve subdivision. Only
        // the UV distances on the clear vertical transoms may be replaced.
        // The canopy, folded leaves, returns and all glass geometry are fixed.
        private static void Transoms(Mesh master,Mesh source,int lod)
        {
            Require(SameGeometry(master,source),source.name+" changed glass geometry");
            var before=new List<Vector4>();
            var after=new List<Vector4>();
            master.GetUVs(0,before);
            source.GetUVs(0,after);
            var points=source.vertices;
            var normals=source.normals;
            var colors=source.colors32;
            Require(before.Count==points.Length && after.Count==points.Length,source.name+" glass UV count");
            // Independently measured post centres in arcade-local metres.
            var spans=new (float left,float right,int sections)[] {
                (-5.686f,-3.815f,3),(-3.815f,-1.944f,3),
                (-.579f,.9425f,3),(.9425f,3.420f,3),(3.420f,5.729f,4)
            };
            int[] counts=new int[spans.Length];
            int changes=0;
            for(int i=0;i<points.Length;i++)
            {
                var p=points[i];
                var uv=after[i];
                bool altered=!uv.Equals(before[i]);
                if(Mathf.Abs(p.z-.53f)>.0001f || p.y<2.4099f || normals[i].z<.999f || colors[i].a!=0)
                {
                    Require(!altered,source.name+" changed glazing away from the transoms "+i);
                    continue;
                }
                int panel=Array.FindIndex(spans,s=>Mathf.Abs(p.x-uv.x-s.left)<.001f &&
                                                    Mathf.Abs(p.x+uv.z-s.right)<.001f);
                Require(panel>=0 && Mathf.Abs(p.y-uv.y-2.41f)<.0001f && Mathf.Min(uv.y,uv.w)<.0001f,
                        source.name+" glass edge without a jamb "+i);
                counts[panel]++;
                if(altered)changes++;
            }
            for(int panel=0;panel<counts.Length;panel++)
                Require(counts[panel]==spans[panel].sections*4*(4>>lod),source.name+" transom "+panel);
            Debug.Log($"COURT TRANSOMS {source.name} west=2 east=3 measured={counts.Sum()} UV-only edits={changes}");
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
            foreach(float wing in new[]{-9.02f,9.02f})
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

        // Compare real vertices at the cobalt stations. The rising glass
        // never exceeds its lip. Over each station interval both triangulated
        // surfaces interpolate between the same two X coordinates, so this
        // endpoint bound also protects the interior of every restored face.
        private static void Roll(Mesh shell,Mesh glass)
        {
            var blue=glass.colors32;
            var lips=glass.vertices.Where((v,i)=>blue[i].a==255).GroupBy(v=>v.x)
                .Select(g=>g.OrderByDescending(v=>v.y).ThenByDescending(v=>v.z).First())
                .OrderBy(v=>v.x).ToArray();
            var p=shell.vertices;
            var normal=shell.normals;
            var color=shell.colors32;
            var indices=shell.triangles;
            var faces=new HashSet<(Vector3,Vector3,Vector3)>();
            for(int i=0;i<indices.Length;i+=3)
                faces.Add((p[indices[i]],p[indices[i+1]],p[indices[i+2]]));
            int steps=(lips.Length-1)/12,panels=0;
            float gap=float.PositiveInfinity,lowest=float.PositiveInfinity;
            Vector3[] prior=Array.Empty<Vector3>();
            for(int k=0;k<lips.Length;k++)
            {
                var rim=lips[k];
                Require(p.Contains(rim),$"{shell.name} open return at {rim:F5}");
                if(k<2*steps || k>10*steps)continue;
                var column=new Dictionary<Vector3,Vector3>();
                for(int i=0;i<p.Length;i++)
                {
                    var q=p[i];
                    if(Mathf.Abs(q.x-rim.x)>.00001f || q.z<1.1899f || q.z>rim.z-.3349f ||
                        q.y<4.4f || color[i].a!=0 || color[i].r<155)continue;
                    Require(normal[i].y>0 && (!column.TryGetValue(q,out var prev) ||
                        Vector3.Dot(prev,normal[i])>.9999f),$"{shell.name} roll normal {q:F5}");
                    column[q]=normal[i];
                    gap=Mathf.Min(gap,q.y-rim.y);
                    lowest=Mathf.Min(lowest,q.y);
                }
                var row=column.Keys.OrderBy(v=>v.z).ToArray();
                Require(row.Length==5,$"{shell.name} roll x={rim.x:F5} points={row.Length}");
                if(prior.Length>0)for(int j=0;j<4;j++)
                {
                    Require(faces.Contains((prior[j],prior[j+1],row[j+1])) &&
                            faces.Contains((prior[j],row[j+1],row[j])),
                            $"{shell.name} open roll x={rim.x:F5} row={j}");
                    panels++;
                }
                prior=row;
            }
            Require(gap>.425f && panels==32*steps,$"{shell.name} gap={gap:F5} panels={panels}");
            // The two inner straps of each lamp finish on a mounting pad
            // or, on the coarse mesh, directly on the end of a square pin.
            // Even the lowest corner of the roll must clear all six tops.
            float dx=steps==1?.0155f:.081f, dz=steps==1?.0155f:.049f;
            float highest=0;
            foreach(var (x,z,span) in new[]{(.35f,2.27f,1.24f),(-3.93f,1.38f,1.76f),(3.51f,1.83f,2.18f)})
            for(int s=-1;s<=1;s+=2)
            {
                float pin=x+s*span*.365f,top=0;
                for(int i=0;i<p.Length;i++)
                    if(normal[i].y>.999f && Mathf.Abs(Mathf.Abs(p[i].x-pin)-dx)<.0001f &&
                       Mathf.Abs(Mathf.Abs(p[i].z-z)-dz)<.0001f)top=Mathf.Max(top,p[i].y);
                Require(top>3.36f && top<lowest,$"{shell.name} pin={pin:F4} top={top:F4} roof={lowest:F4}");
                highest=Mathf.Max(highest,top);
            }
            Debug.Log($"COURT ROLL {shell.name} panels={panels} returns={lips.Length} minimumRimClearance={gap:F4}m " +
                $"hangers=6 highest={highest:F4}m lowestRoll={lowest:F4}m clearance={lowest-highest:F4}m");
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

        // The linked prefabs, all component IDs and all four mounts stay untouched.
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

        private static void Process(bool write)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,"editor state");
            var fresh=new List<Mesh>();
            var pending=new List<(Mesh old,Mesh next,string path,string guid,string meta,long id)>();
            var references=new Dictionary<string,(Dictionary<string,long> ids,string meta)>();
            var changed=new List<(Mesh old,Mesh next)>();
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
                    if(key==Glass){Require(Digest(path)==sha && Same(old,next),"glazing changed "+path); Transoms(old,next,lod);}
                    if(!Same(old,next))
                    {
                        Require(write && old.bounds.Equals(next.bounds),"content or bounds "+path);
                        Writable(path,sha);
                        changed.Add((old,next));
                    }
                    pending.Add((old,next,path,guid,Digest(path+".meta"),FileId(old,guid)));
                }
                Require(changed.Count==0 || changed.Count==3 && changed.All(x=>x.old.name.StartsWith(Shell+"_LOD",StringComparison.Ordinal)),"partial shell or glazing transfer");
                foreach(var item in pending.Where(x=>x.next.name.StartsWith(Glass+"_",StringComparison.Ordinal)))
                    Roll(pending.Single(x=>x.next.name==item.next.name.Replace(Glass,Shell)).next,item.next);
                MarketRows();
                foreach(var (key,guid,sha) in Prefabs)
                {
                    string path=Kits+key+".prefab";
                    Lock(path,guid);
                    Require(Digest(path)==sha,"prefab bytes "+path);
                    references.Add(key,(Links(key,guid),Digest(path+".meta")));
                }
                if(changed.Count>0)
                {
                    foreach(var item in changed)
                    {
                        if(item.next.name.StartsWith(Glass+"_",StringComparison.Ordinal))
                        {
                            var uv=new List<Vector4>();
                            item.next.GetUVs(0,uv);
                            item.old.SetUVs(0,uv);
                        }
                        else EditorUtility.CopySerialized(item.next,item.old);
                        EditorUtility.SetDirty(item.old);
                    }
                    foreach(var item in pending)
                        Require(Same(item.old,item.next),"in-memory transfer "+item.path);
                    foreach(var item in changed)AssetDatabase.SaveAssetIfDirty(item.old);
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
                    Require(Digest(path)==sha && Digest(path+".meta")==original.meta && after.Count==original.ids.Count &&
                            original.ids.All(pair=>after.TryGetValue(pair.Key,out long id) && id==pair.Value),
                            "changed prefab reference "+key);
                    Debug.Log($"COURT LINKS {key} preserved={original.ids.Count} final={after.Count}");
                }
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
