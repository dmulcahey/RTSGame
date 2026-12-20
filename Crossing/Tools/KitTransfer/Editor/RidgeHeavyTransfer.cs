#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing.Editor
{
    // Stage in Assets/Editor of an isolated copy. Blender emits evaluated
    // mesh corners with link IDs and finish masks that stock FBX drops.
    public static class RidgeHeavyTransfer
    {
        [Serializable]
        private sealed class Envelope
        {
            public int version = 0, samples = 0;
            public string key = "", sha256 = "";
            public string[] rig = Array.Empty<string>();
            public float[] center = Array.Empty<float>(), size = Array.Empty<float>(), required = Array.Empty<float>();
        }

        private static string Digest(string path)
        {
            using var input = File.OpenRead(path);
            using var sha = System.Security.Cryptography.SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(input)).Replace("-","").ToLowerInvariant();
        }

        private static IEnumerable<(string name,int level,int joint)> Levels()
        {
            foreach (string name in new[] {"HeavyCU","HeavyFS"})
            {
                var profile = RidgeLod.For(name);
                for (int level=0; level<profile.Count; level++)
                {
                    int motion = profile.motion[level];
                    // WalkerPose reads a negative flag for articulated Heavy links.
                    yield return (name,level,motion==2 ? 2 : -1-motion);
                }
            }
        }

        // Check the entire cohort before changing any asset. Mesh bounds only.
        private static Dictionary<string,Bounds> ReadBounds(string folder)
        {
            var inputs = new[] { Digest("Assets/Walkers/WalkerFactory.cs"),
                Digest("Assets/Walkers/Resources/WalkerPose.hlsl"), Digest("Assets/Client/RidgeMotion.cs") };
            var result = new Dictionary<string,Bounds>();
            foreach (var (name,level,joint) in Levels())
            {
                string key = $"{name}_LOD{level}";
                var path = Path.Combine(folder,key+".bounds.json");
                var e = JsonUtility.FromJson<Envelope>(File.ReadAllText(path));
                if (e == null || e.version != 1 || e.key != key || e.samples < (joint>0 ? 1 : 13) ||
                    e.sha256 != Digest(Path.Combine(folder,key+".bin")) ||
                    e.rig.Length!=3 || e.center.Length!=3 || e.size.Length!=3 || e.required.Length!=3)
                    throw new InvalidDataException("Missing or stale motion envelope "+key);
                for (int i=0; i<3; i++)
                    if (inputs[i]!=e.rig[i] || !(e.required[i]>0 && e.size[i]>=2*e.required[i] && e.size[i]<10))
                        throw new InvalidDataException("Stale rig or invalid motion extent "+key);
                var center = new Vector3(e.center[0],e.center[1],e.center[2]);
                var size = new Vector3(e.size[0],e.size[1],e.size[2]);
                if (center != new Vector3(0,.43f,0) || (level>0 && size!=result[$"{name}_LOD0"].size))
                    throw new InvalidDataException("Inconsistent motion envelope "+key);
                result.Add(key,new Bounds(center,size));
            }
            return result;
        }

        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void ReadSource(string source, Mesh asset, Bounds motionBounds)
        {
            string key = asset.name;
            using var input = new BinaryReader(File.OpenRead(source));
            int count = input.ReadInt32(), length = input.ReadInt32();
            if (count <= 0 || count > 65535 || length < 3 || length > 500000 || length % 3 != 0 ||
                input.BaseStream.Length != 8L + RidgeVertexLayout.Walker.Stride*count + 2L*length)
                throw new InvalidDataException(key);
            var pos = new Vector3[count];
            var normals = new Vector3[count];
            var colors = new Color[count];
            var joints = new List<Vector4>(count);
            var surfaces = new List<Vector4>(count);
            var detail = new List<Vector4>(count);
            Vector3 V3() => new(input.ReadSingle(),input.ReadSingle(),input.ReadSingle());
            Vector4 V4() => new(input.ReadSingle(),input.ReadSingle(),input.ReadSingle(),input.ReadSingle());
            for (int i = 0; i < count; i++)
            {
                pos[i] = V3();
                normals[i] = V3();
                colors[i] = V4();
                joints.Add(V4());
                surfaces.Add(V4());
                detail.Add(V4());
                var c = colors[i];
                if (!float.IsFinite(pos[i].sqrMagnitude) || !motionBounds.Contains(pos[i]) ||
                    !(Mathf.Abs(normals[i].sqrMagnitude-1)<.002f) || !float.IsFinite(c.r+c.g+c.b+c.a))
                    throw new InvalidDataException(key+" invalid corner "+i);
            }
            var indices = new int[length];
            for (int i = 0; i < length; i++)
            {
                indices[i] = input.ReadUInt16();
                if (indices[i]>=count) throw new InvalidDataException(key+" index "+i);
            }
            // Swapping Blender Y/Z reverses handedness. Restore Unity's
            // front faces and check against the imported corner normals.
            for (int t = 0; t < length; t += 3)
            {
                (indices[t+1],indices[t+2]) = (indices[t+2],indices[t+1]);
                int a = indices[t], b = indices[t+1], c = indices[t+2];
                var face = Vector3.Cross(pos[b]-pos[a],pos[c]-pos[a]);
                if (!(Vector3.Dot(face,normals[a]+normals[b]+normals[c]) > 0))
                    throw new InvalidDataException(key+" reversed triangle "+t/3);
            }
            if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException(key);
            asset.vertices = pos;
            asset.normals = normals;
            asset.colors = colors;
            RidgeVertexLayout.Joint.Write(asset,joints);
            RidgeVertexLayout.Surface.Write(asset,surfaces);
            RidgeVertexLayout.Detail.Write(asset,detail);
            asset.triangles = indices;
            asset.bounds = motionBounds;
        }

        private static void Inspect(Mesh mesh, int joint)
        {
            string key = mesh.name;
            RidgeVertexLayout.Walker.CheckNative(mesh);
            var links = RidgeVertexLayout.Joint.Read(mesh);
            RidgeVertexLayout.Surface.Read(mesh);
            RidgeVertexLayout.Detail.Read(mesh);
            int flags = 0, limbs = 0;
            foreach (var v in links)
            {
                if (v.w != joint) throw new InvalidDataException(key+" wrong motion class");
                if (v.x == 0)
                {
                    if (v.y != 0 || v.z != 0) throw new InvalidDataException(key+" fixed link");
                }
                else
                {
                    if (v.x < 2 || v.x > 5 || (int)v.x != v.x || Mathf.Abs(v.y) != 1 || Mathf.Abs(v.z) != 1)
                        throw new InvalidDataException(key+" articulated link");
                    limbs |= 1 << (4*((int)v.x-2) + (v.y>0 ? 2 : 0) + (v.z>0 ? 1 : 0));
                }
                flags |= 1 << (int)v.x;
            }
            if (flags != 61 || limbs != 0xffff || links.Count != mesh.vertexCount) throw new InvalidDataException(key);
        }

        private static void Process(bool export)
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Batch authoring only");
            RidgeVertexLayout.Walker.CheckReader("Assets/Walkers/Resources/WalkerPose.hlsl","WalkerVertex");
            var folder = Environment.GetEnvironmentVariable("HEAVY_SOURCE");
            var envelopes = ReadBounds(folder);
            var sources = new List<Mesh>();
            var targets = new List<(Mesh target,string path,string guid,string metadata,int joint)>();
            var seen = new HashSet<string>();
            try
            {
                // Validate every stream, native identity and tier ordering before
                // writing. The independent reopen uses the same signed inputs.
                int previous = int.MaxValue;
                foreach (var (name,level,joint) in Levels())
                {
                    string key = $"{name}_LOD{level}";
                    string path = "Assets/Valley/Resources/Valley/Kits/" + key + ".asset";
                    var target = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    if (!target || target.name!=key || !target.isReadable ||
                        Resources.Load<Mesh>("Valley/Kits/"+key)!=target ||
                        !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target,out string id,out long local) ||
                        !seen.Add(id) || AssetDatabase.GUIDToAssetPath(id)!=path || local!=4300000 ||
                        (export && (!AssetDatabase.IsOpenForEdit(path) || EditorUtility.IsDirty(target) ||
                        (File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint))!=0)))
                        throw new InvalidDataException(key+" missing or changed destination");
                    targets.Add((target,path,id,Digest(path+".meta"),joint));
                    var source = new Mesh { name = key };
                    sources.Add(source);
                    ReadSource(Path.Combine(folder,key+".bin"),source,envelopes[key]);
                    Inspect(source,joint);
                    if (level>0 && source.vertexCount>=previous) throw new InvalidDataException(key+" tier order");
                    previous = source.vertexCount;
                }

                for (int i = 0; i < sources.Count; i++)
                {
                    var source = sources[i];
                    var (mesh,path,id,metadata,joint) = targets[i];
                    if (export && !RidgeVertexLayout.Same(mesh,source))
                    {
                        EditorUtility.CopySerialized(source,mesh);
                        EditorUtility.SetDirty(mesh);
                        AssetDatabase.SaveAssetIfDirty(mesh);
                    }
                    Inspect(mesh,joint);
                    if (!RidgeVertexLayout.Same(mesh,source) || mesh.indexFormat!=IndexFormat.UInt16 ||
                        Digest(path+".meta")!=metadata || AssetDatabase.AssetPathToGUID(path)!=id)
                        throw new InvalidDataException(mesh.name+" native values, indices or identity differ from source");
                    Debug.Log($"HEAVY {mesh.name} {mesh.vertexCount} vertices {mesh.triangles.Length/3} triangles");
                }
            }
            finally
            {
                foreach (var source in sources) UnityEngine.Object.DestroyImmediate(source);
            }
        }
    }
}
#endif
