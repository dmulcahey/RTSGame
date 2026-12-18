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
    // Batch-only refresh on a disposable authoring copy. Retain all native
    // Mesh objects, metadata, prefab links, sockets, materials and LOD cuts.
    public static class RidgeArmourRefresh
    {
        private const string Kits="Assets/Valley/Resources/Valley/Kits/";
        private const string Heavy="CombatHeavyCU", Mantle="CombatMantleCU", Patrol="CombatPatrolCU";

        // Independent locks on the nine previous serialized files. Never
        // overwrite edited assets or a partially updated set on a retry.
        private static readonly (string key,int lod,string guid,string sha)[] Previous =
        {
            (Heavy,0,"1fe82718e44954d63bcd267e2b1c0844","f107b27cf69b6805f16a91a6f32cdba7f1113e33ecf3c8dd71eb9630676c5362"),
            (Heavy,1,"d23cf2feecbaf4ff9a3ec00ddaea5e05","fdf64540d144c4b78d5b904d9a1c7ff202e0aecf8eeb692a2e177ce296f8f75c"),
            (Heavy,2,"aac2e4e2987cc468a8f8b3811092660a","41a35cdd853fda338bf355b2f1dff3cac060338530a4e535e77a9e1c716ad30b"),
            (Mantle,0,"56c1ba35686004d899eedb917fcfbf36","ef95263c4bd6f04eac63941a27c074cb5e65206ac1a58486432e57bb813225cf"),
            (Mantle,1,"e7cbc01ef8ede4a6ab8883ade167210f","b699b334e8f2286bdcdb62b3f0924935f654342676dbe38392c6bd1f5815c59f"),
            (Mantle,2,"2a3b3082c6cf845de937d7fec0375a38","0eb94f2796d6e66f06da6c53816a6441e2567919a19e6b16165f7d3becc3c74b"),
            (Patrol,0,"e198bcae91af94b22af99ab086113f46","b7a840be2764c9af94a4818071647fc456a67b19ad9c3fc8953117d212da4025"),
            (Patrol,1,"e5381ff3f8a01436dba162bdd244d3f9","924694c93c2d8128367aff10f2524744d8b4da8a1fa0d4adfd0f0ea217962150"),
            (Patrol,2,"8118f12a729ee4a6bb6bbbd14645aade","db996ab983944804532101cc99a79d41cfab08693567624d419c4626819aa764")
        };

        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void Require(bool ok,string reason)
        {
            if(!ok) throw new InvalidOperationException("Armour refresh refused "+reason);
        }

        private static string Digest(string path)
        {
            using var sha=SHA256.Create();
            using var input=File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }

        private static bool Same(Mesh master, Mesh source)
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

        // Project every non-edge-on triangle into the firing plane. A
        // forward sample starting just inside the mouth must never hit a
        // return or the fascia, including faces whose vertices lie outside.
        private static void ClearPort(Vector3[] points,int[] indices,Vector3 port,string name)
        {
            for(int i=0;i<indices.Length;i+=3)
            {
                Vector3 a=points[indices[i]], u=points[indices[i+1]]-a,
                        v=points[indices[i+2]]-a, q=port-a;
                float area=Vector3.Cross(u,v).z;
                if(Mathf.Abs(area)<1e-10f) continue;
                float x=Vector3.Cross(q,v).z/area;
                float y=Vector3.Cross(u,q).z/area;
                if(x>=0 && y>=0 && x+y<=1)
                    Require(a.z+u.z*x+v.z*y < port.z-.003f,name+" blocked discharge "+port.ToString("F4"));
            }
        }

        private static void Fit(string key,Mesh mesh)
        {
            // Independent endpoint values guard against an accidentally
            // relocated emitter or a silhouette enlarged beyond the rig.
            var p=mesh.vertices;
            Require(p.Length>0 && p.All(v=>float.IsFinite(v.sqrMagnitude) &&
                    Mathf.Abs(v.x)<.46f && v.y>=-.026f && v.y<.625f &&
                    v.z>=-.32f && v.z<.8f),mesh.name+" envelope");
            Require(mesh.normals.Length==p.Length && mesh.normals.All(n=>Mathf.Abs(n.sqrMagnitude-1)<.002f)
                 && mesh.colors32.Length==p.Length && mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4,
                    mesh.name+" streams");
            var t=mesh.triangles;
            for(int i=0;i<t.Length;i+=3)
            {
                Vector3 a=p[t[i]], b=p[t[i+1]], c=p[t[i+2]];
                Require(Vector3.Cross(b-a,c-a).sqrMagnitude>1e-15f,mesh.name+" degenerate face");
            }
            if(key==Heavy)
            {
                Require(p.Any(v=>v.y>.52f && v.x>.19f) && p.Any(v=>v.y>.52f && v.x<-.19f),
                        mesh.name+" axle support");
                Require(p.Any(v=>v.z>.790f && v.y>.37f) && p.Any(v=>v.z>.790f && v.y<.335f),
                        mesh.name+" two lip returns");
                foreach(float x in new[]{-.058f,.058f})
                    ClearPort(p,t,new Vector3(x,.353f,.795f),mesh.name);
            }
            if(key==Patrol)
            {
                Require(Mathf.Abs(mesh.bounds.max.z-.648f)<.0001f && mesh.bounds.size.x>.72f,
                        mesh.name+" crescent or muzzle");
                ClearPort(p,t,new Vector3(0,.425f,.648f),mesh.name);
            }
            Debug.Log($"ARMOUR MASTER {mesh.name} vertices={p.Length} triangles={t.Length/3} min={mesh.bounds.min:F4} max={mesh.bounds.max:F4}");
        }

        private static void Process(bool write)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "editor state");
            // Verify checks the prefab sockets, material, moving layer, LOD
            // renderer references and paths without rewriting any prefab.
            RidgeKitTransfer.Verify();
            var pending=new List<(Mesh master,Mesh next,string path,string guid,string meta)>();
            var fresh=new List<Mesh>();
            int previous=0;
            try
            {
                foreach(var (key,lod,guid,sha) in Previous)
                {
                    string name=key+"_LOD"+lod;
                    string path=Kits+name+".asset";
                    Require(AssetDatabase.AssetPathToGUID(path)==guid && AssetDatabase.GUIDToAssetPath(guid)==path,
                            "identity "+path);
                    var master=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    RidgeKitTransfer.RequireObject(master,path);
                    Require(master.name==name && master.isReadable && !EditorUtility.IsDirty(master),path);
                    var next=RidgeCombatGeometry.Take(key,lod);
                    fresh.Add(next);
                    Fit(key,next);
                    if(!Same(master,next))
                    {
                        Require(write && Digest(path)==sha && AssetDatabase.IsOpenForEdit(path) &&
                            (File.GetAttributes(path)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))==0,
                            "unrecognized original "+path);
                        previous++;
                    }
                    pending.Add((master,next,path,guid,Digest(path+".meta")));
                }
                Require(previous==0 || previous==Previous.Length,"partial transfer");
                if(previous>0)
                {
                    foreach(var item in pending)
                    {
                        EditorUtility.CopySerialized(item.next,item.master);
                        EditorUtility.SetDirty(item.master);
                    }
                    foreach(var item in pending)
                        Require(Same(item.master,item.next),"in-memory transfer "+item.path);
                    foreach(var item in pending)
                        AssetDatabase.SaveAssetIfDirty(item.master);
                }
                foreach(var item in pending)
                    Require(AssetDatabase.AssetPathToGUID(item.path)==item.guid &&
                            Digest(item.path+".meta")==item.meta && Same(item.master,item.next),
                            "final identity or payload "+item.path);
                Debug.Log($"ARMOUR PASS mode={(write ? "export" : "verify")} meshes={pending.Count} changed={previous}");
            }
            finally
            {
                foreach(var mesh in fresh) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
    }
}
#endif
