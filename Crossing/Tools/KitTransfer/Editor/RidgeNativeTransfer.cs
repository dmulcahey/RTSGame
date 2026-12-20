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
    // Existing rigid kits only. Public lift and current tower masters are
    // native. Evaluate the alternative tower author only when requested.
    public static class RidgeNativeTransfer
    {
        private const string Valley = "Assets/Valley/Resources/Valley/";
        private const string Folder = Valley+"Kits/";
        private static void Require(bool ok,string detail)
        {
            if (!ok) throw new InvalidDataException("Native kit transfer refused "+detail);
        }

        private static string Digest(string path)
        {
            using var sha = SHA256.Create();
            using var file = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-","").ToLowerInvariant();
        }

        private static void Inspect(Mesh mesh,string key)
        {
            Require(mesh && mesh.name==key && mesh.isReadable && mesh.subMeshCount==1 &&
                    mesh.GetTopology(0)==MeshTopology.Triangles && mesh.GetIndexCount(0)>0 && mesh.vertexCount>0,
                    key+" mesh or topology");
            RidgeVertexLayout.Cutwater.CheckNative(mesh);
            RidgeVertexLayout.Edges.Read(mesh);
            if (key[..^5]=="ScoutFanFS")
                Require(mesh!.GetIndexCount(0)==RidgeLod.Part("ScoutFanFS",key[^1]-'0').total,
                        key+" moving part inventory");
            var box = mesh!.bounds;
            box.Expand(.0001f);
            Require(mesh.vertices.All(p=>float.IsFinite(p.sqrMagnitude) && box.Contains(p)) &&
                    mesh.normals.All(n=>Mathf.Abs(n.sqrMagnitude-1)<.002f) &&
                    mesh.triangles.All(v=>(uint)v<mesh.vertexCount), key+" position, normal, bounds or index");
        }

        private static void Links(string family,Dictionary<string,Mesh> meshes)
        {
            var linked = new HashSet<string>();
            foreach (string name in meshes.Keys.Select(k=>k.Split('_')[0]).Distinct())
            {
                var root = AssetDatabase.LoadAssetAtPath<GameObject>(Folder+name+".prefab");
                Require(root && root.name==name,name+" prefab");
                var renderers = root!.GetComponentsInChildren<Renderer>(true);
                int count = meshes.Keys.Count(k=>k.StartsWith(name+"_",StringComparison.Ordinal));
                Require(renderers.Length==count && root.GetComponentsInChildren<MeshFilter>(true).Length==count,
                        name+" extra or missing renderer");
                foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
                {
                    var levels = group.GetLODs();
                    string part = family=="Tower" ? name+"_"+group.name : name;
                    var policy = RidgeLod.For(part);
                    Require(!policy.Pixels && levels.Length==policy.Count && group.size>0 &&
                            levels.Length==meshes.Keys.Count(k=>k.StartsWith(part+"_LOD",StringComparison.Ordinal)),
                            part+" level count");
                    for (int i=0;i<levels.Length;i++)
                    {
                        string key = part+"_LOD"+i;
                        Require(levels[i].screenRelativeTransitionHeight==policy.thresholds[i],key+" transition");
                        var r = levels[i].renderers.Single();
                        Require(r is MeshRenderer && r.name==key && r.GetComponent<MeshFilter>().sharedMesh==meshes[key] &&
                                linked.Add(key) && r.sharedMaterials.Length==1 && r.sharedMaterial,key+" renderer link");
                        var material = r.sharedMaterial;
                        Require(family=="PublicLift"
                            ? AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material,out string _,out long local) && local==10303
                            : AssetDatabase.GetAssetPath(material)==Valley+"RidgeWorks.mat",key+" material");
                    }
                }
                if (family=="Scout")
                    foreach (var (socket,position) in RidgeBodyGeometry.Sockets(name))
                    {
                        var mount = root.transform.Find(socket);
                        Require(mount && mount.localPosition==position && mount.localRotation==Quaternion.identity &&
                                mount.localScale==Vector3.one,name+"/"+socket+" attachment");
                    }
            }
            Require(linked.SetEquals(meshes.Keys),"incomplete or repeated levels");
        }

        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void Process(bool export)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,"editor state");
            string family = Environment.GetEnvironmentVariable("CROSSING_KIT_FAMILY") ?? "";
            Require(family is "Tower" or "Scout" or "PublicLift",family);
            bool direct = Environment.GetEnvironmentVariable("CROSSING_NATIVE_MASTER")=="1";
            Require(family=="Tower" || direct==(family=="PublicLift"),"unexpected master kind");
            var keys = (Environment.GetEnvironmentVariable("CROSSING_KIT_KEYS") ?? "").Split(',');
            var expected = Environment.GetEnvironmentVariable("CROSSING_KIT_BASE")?.Split(',');
            if (export) Require(expected?.Length==keys.Length,"missing sealed inputs");
            var targets = new Dictionary<string,Mesh>();
            var sources = new Dictionary<string,Mesh>();
            RidgeVertexLayout.Cutwater.CheckReader(Valley+"ValleySurface.shader","Input");
            try
            {
                for (int i=0;i<keys.Length;i++)
                {
                    string key = keys[i];
                    Require(key.All(c=>char.IsLetterOrDigit(c) || c=='_') && key.Length>5 &&
                            key[^5..^1]=="_LOD" && (uint)(key[^1]-'0')<RidgeLod.Count(key[..^5]),key);
                    string path = Folder+key+".asset";
                    var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    Inspect(mesh,key);
                    Require(!EditorUtility.IsDirty(mesh) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,
                            out string guid,out long id) && id==4300000 && AssetDatabase.GUIDToAssetPath(guid)==path,
                            key+" identity");
                    targets.Add(key,mesh);
                    if (export) Require(expected![i]==key+"="+Digest(path),key+" changed before transfer");
                    if (direct) continue;
                    var source = family=="Tower" ? RidgeTowersAuthor.Take(key[..^5],key[^1]-'0')
                                 : RidgeBodyGeometry.Take(key[..^5],key[^1]-'0');
                    sources.Add(key,source);
                    Inspect(source,key);
                    Require(!export || AssetDatabase.IsOpenForEdit(path),path+" protected");
                }
                Links(family,targets);
                foreach (var pair in sources)
                {
                    var target = targets[pair.Key];
                    if (!RidgeVertexLayout.Same(target,pair.Value))
                    {
                        Require(export,pair.Key+" source differs on clean reopen");
                        EditorUtility.CopySerialized(pair.Value,target);
                        EditorUtility.SetDirty(target);
                        AssetDatabase.SaveAssetIfDirty(target);
                        Require(RidgeVertexLayout.Same(target,pair.Value),pair.Key+" write mismatch");
                    }
                }
                foreach (var pair in targets)
                    Debug.Log($"KIT UPDATE {pair.Key} guid={AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(pair.Value))}");
                Debug.Log($"KIT UPDATE PASS mode={(export?"export":"verify")} family={family} meshes={targets.Count}");
            }
            finally
            {
                foreach (var mesh in sources.Values) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
    }
}
#endif
