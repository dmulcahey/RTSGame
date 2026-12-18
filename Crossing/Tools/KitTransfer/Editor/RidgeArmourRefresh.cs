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

        private const string HeavyFS="CombatHeavyFS", MantleFS="CombatMantleFS", PatrolFS="CombatPatrolFS";

        // Freeze DL21's post-axle CU masters and the corresponding FS
        // originals. A complete, already-matching set is an idempotent no-op.
        // Unknown edits or an interrupted export require a clean authoring copy.
        private static readonly (string key,int lod,string guid,string sha)[] Previous =
        {
            (Heavy,0,"1fe82718e44954d63bcd267e2b1c0844","689d8263403d81a66301116a8d2fe4a46819a4a08a72346fdb41b60c11d18a79"),
            (Heavy,1,"d23cf2feecbaf4ff9a3ec00ddaea5e05","96641e8dab43efc5b4ff7fd94d8d9bb12ed2d5bf864aae1ad0a57b9d3569c822"),
            (Heavy,2,"aac2e4e2987cc468a8f8b3811092660a","002ba1fc46166a42de84f7cf93a594ce07d8658cb935f0637ffab976c34fcbae"),
            (HeavyFS,0,"4eabb13d380ca4692a08635953cef41d","a2b292bf7cfe8b8d10c2e86641d845ecba8214474d2996fc54c49d1bddfd7592"),
            (HeavyFS,1,"7abfd6b5332b6476f816efb119df4350","65222c5af13c346227d403396744bf5f1642b50c08126c4b80250919af8519b5"),
            (HeavyFS,2,"05e6ada12992847ee95742c576144c53","72e26b2afa6732b0ea6d674df0927165ef21702b8cc7b8544be6c5d16dd778c7"),
            (Mantle,0,"56c1ba35686004d899eedb917fcfbf36","9fd299e05536c9bc0d1f7ed6d7d555a19dcd511755de20629c66de84f28fb4ed"),
            (Mantle,1,"e7cbc01ef8ede4a6ab8883ade167210f","170bb482d395838859632d7651a7517f46c1d1fe99996a3e5760301ccba96fca"),
            (Mantle,2,"2a3b3082c6cf845de937d7fec0375a38","9e6108d5be0b755c19287f2d273c025e15a719eb801736296db87ec57f905a2c"),
            (MantleFS,0,"2f27666a9893e43358528a6f8b1430b6","e4654d20acd604f57851d977313c2b56ac3410652c618bcc96c39aab96b0815b"),
            (MantleFS,1,"b32bc7d525b2c4388aa5ad77a4d6479c","ae64a42fbe150c67a745913d0c2c6ed547f67e1d3a243a992c576c36439b4932"),
            (MantleFS,2,"11155264b55cf4b6dbf878036b96b132","c95fff1fc2ae472dc8ea4a818c43eb87b2049b914c1270852862bb1850ba3543"),
            (Patrol,0,"e198bcae91af94b22af99ab086113f46","b2b63072329b75890eeff14ccd3561e7e0130870ddf5d099453290cdaa5b1d0d"),
            (Patrol,1,"e5381ff3f8a01436dba162bdd244d3f9","e3d7a02043ddb2fa4923b228073fb3e0c48ae0f246dc4f12e08d9118646d2f10"),
            (Patrol,2,"8118f12a729ee4a6bb6bbbd14645aade","c28fd028a501c725f527e24ac456794bc898105e23e81ed06a83f6f669688b83"),
            (PatrolFS,0,"8b2dcac5fcd884fbc8a0635010041614","df1288af72055fdefb19a862fcb43b64bacf3f90caa4c8168625f8cfcb0fd565"),
            (PatrolFS,1,"9f5831fa7ee9c472290e6fcdd2dd572b","8753fd9b9e400db5818e0c6e15c950a6b4d6951d1b69e80910587b9dca724d95"),
            (PatrolFS,2,"20342a95c130f45cb9728bd7779e1f20","0cbda5fa9254ff3cc9972e30d1cdb9059bc1c5deb802b529287ca649ee012698")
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

        private static void FitCartridge(string key,Mesh head,Vector3[] points)
        {
            bool flat=key==Heavy;
            var center=new Vector3(0,flat ? .384f : .397f,-.032f);
            Vector3 axis=flat ? Vector3.up : Vector3.forward;
            float half=flat ? .055f : .143f, radius=flat ? .171f : .106f;
            // Both native spool LODs include their own axle. Verify the
            // authored end seats touch it, without a second shaft through
            // the empty well. Allow one millimetre of bearing engagement.
            bool Touch(float sign) => points.Any(p=>
                (p-center-axis*(sign*(half-.001f))).sqrMagnitude<1e-8f);
            Require(Touch(-1) && (flat || Touch(1)),head.name+" reel seating");
            foreach(var p in points)
            {
                var q=p-center;
                float along=Vector3.Dot(q,axis);
                Require(Mathf.Abs(along)>=half-.002f ||
                        (q-axis*along).sqrMagnitude>radius*radius,head.name+" well intrusion");
            }
            for(int lod=0;lod<2;lod++)
            {
                string path=Kits+"QuayReel_LOD"+lod+".asset";
                var source=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                RidgeKitTransfer.RequireObject(source,path);
                Bounds drum=source.bounds;
                Require(drum.center.sqrMagnitude<1e-8f && (drum.extents-
                        new Vector3(.51f,.51f,.58f)).sqrMagnitude<1e-8f,path+" spindle bounds");
                float previous=0;
                foreach(int count in new[]{1,16,60})
                {
                    var pose=RidgeCombatGeometry.Cartridge(key,drum,count);
                    var extent=Vector3.Scale(drum.extents,pose.scale);
                    Require((pose.center-center).sqrMagnitude<1e-8f &&
                        Vector3.Dot(pose.turn*Vector3.forward,axis)>.99999f &&
                        Mathf.Abs(extent.z-half)<.00001f && Mathf.Abs(extent.x-extent.y)<.00001f &&
                        extent.x>previous,head.name+" cartridge pose "+count);
                    previous=extent.x;
                }
                Require(Mathf.Abs(previous-radius)<.00001f,head.name+" reel flange");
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
            if(key==Heavy || key==HeavyFS) FitCartridge(key,mesh,p);
            if(key==Heavy)
            {
                Require(mesh.bounds.max.y<=.465f && p.Any(v=>v.y>.45f && v.x>.19f) &&
                        p.Any(v=>v.y>.45f && v.x<-.19f),mesh.name+" low spindle or cobalt lip");
                Require(p.Any(v=>v.z>.361f && v.y>.37f) && p.Any(v=>v.z>.361f && v.y<.335f),
                        mesh.name+" two lip returns");
                foreach(float x in new[]{-.058f,.058f})
                    ClearPort(p,t,new Vector3(x,.353f,.362f),mesh.name);
            }
            if(key==Patrol)
            {
                Require(Mathf.Abs(mesh.bounds.max.z-.648f)<.0001f && mesh.bounds.size.x>.72f,
                        mesh.name+" crescent or muzzle");
                ClearPort(p,t,new Vector3(0,.425f,.648f),mesh.name);
            }
            if(key==HeavyFS || key==PatrolFS)
            {
                bool isGuard=key==PatrolFS;
                var end=isGuard ? new Vector3(0,.354f,.623f) : new Vector3(0,.346f,.795f);
                Require(Mathf.Abs(mesh.bounds.max.z-end.z)<.0001f,mesh.name+" tip");
                if(isGuard)
                {
                    Require(mesh.bounds.size.x>.80f && p.Any(v=>v.y>.46f),
                            mesh.name+" folded sector or hub");
                }
                else
                {
                    Require(p.Any(v=>v.x>.22f && v.y>.435f && v.z<0) &&
                            p.Any(v=>v.x<-.22f && v.y>.435f && v.z<0),
                            mesh.name+" raised receiver");
                }
                ClearPort(p,t,end,mesh.name);
            }
            if(key==Mantle || key==MantleFS)
                Require(mesh.bounds.size.x>.86f && mesh.bounds.max.y<=.224f && mesh.bounds.max.z>.45f,
                        mesh.name+" chipped shoulders or bearing clearance");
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
                        Require(write && (key==Heavy || key==HeavyFS) && Digest(path)==sha && AssetDatabase.IsOpenForEdit(path) &&
                            (File.GetAttributes(path)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))==0,
                            "unrecognized original "+path);
                        previous++;
                    }
                    pending.Add((master,next,path,guid,Digest(path+".meta")));
                }
                Require(previous==0 || previous==Previous.Count(item=>item.key==Heavy || item.key==HeavyFS),"partial transfer");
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
