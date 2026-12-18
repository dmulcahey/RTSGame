#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Crossing.Editor
{
    // Stage in Assets/Editor of an isolated copy. Blender emits evaluated
    // mesh corners with link IDs and finish masks that stock FBX drops.
    public static class RidgeHeavyTransfer
    {
        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void Process(bool export)
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Batch authoring only");
            var folder = Environment.GetEnvironmentVariable("HEAVY_SOURCE");
            foreach (string faction in new[] {"CU","FS"})
            {
                // A planted FS toe reaches 0.768 m off center during a turn.
                // Reserve lateral travel in mesh space for the entire gait.
                // This controls render culling only, including nested levels.
                var motionBounds = new Bounds(new Vector3(0,.43f,0),
                    new Vector3(faction == "FS" ? 1.60f : 1.42f,1.02f,2.20f));
                int previous = int.MaxValue;
                for (int level = 0; level < 3; level++)
                {
                    string key = $"Heavy{faction}_LOD{level}";
                    string path = "Assets/Valley/Resources/Valley/Kits/" + key + ".asset";
                    if (export)
                    {
                        using var input = new BinaryReader(File.OpenRead(Path.Combine(folder,key+".bin")));
                        int count = input.ReadInt32(), length = input.ReadInt32();
                        if (count <= 0 || count > 65535 || length < 3 || length > 500000 || length % 3 != 0)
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
                        }
                        var indices = new int[length];
                        for (int i = 0; i < length; i++) indices[i] = input.ReadUInt16();
                        // Swapping Blender Y/Z reverses handedness. Restore Unity's
                        // front faces and check against the imported corner normals.
                        for (int t = 0; t < length; t += 3)
                        {
                            (indices[t+1],indices[t+2]) = (indices[t+2],indices[t+1]);
                            int a = indices[t], b = indices[t+1], c = indices[t+2];
                            var face = Vector3.Cross(pos[b]-pos[a],pos[c]-pos[a]);
                            if (Vector3.Dot(face,normals[a]+normals[b]+normals[c]) <= 0)
                                throw new InvalidDataException(key+" reversed triangle "+t/3);
                        }
                        if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException(key);
                        var asset = new Mesh { name = key, vertices = pos, normals = normals, colors = colors };
                        asset.SetUVs(0,joints);
                        asset.SetUVs(1,surfaces);
                        asset.SetUVs(2,detail);
                        asset.triangles = indices;
                        asset.bounds = motionBounds;
                        var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                        if (existing) EditorUtility.CopySerialized(asset,existing);
                        else if (File.Exists(path) || File.Exists(path+".meta")) throw new IOException(path);
                        else AssetDatabase.CreateAsset(asset,path);
                    }
                    var mesh = Resources.Load<Mesh>("Valley/Kits/"+key);
                    if (!mesh || mesh.name != key || mesh.vertexCount >= previous || mesh.subMeshCount != 1 ||
                        mesh.bounds.center != motionBounds.center || mesh.bounds.size != motionBounds.size)
                        throw new InvalidDataException(key);
                    previous = mesh.vertexCount;
                    var links = new List<Vector4>();
                    mesh.GetUVs(0,links);
                    int flags = 0, limbs = 0;
                    foreach (var v in links)
                    {
                        if (v.w != (level == 2 ? 2 : -1-level)) throw new InvalidDataException(key);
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
                    if (flags != 61 || limbs != 0xffff || links.Count != previous) throw new InvalidDataException(key);
                    for (int stream = 1; stream <= 2; stream++)
                    {
                        mesh.GetUVs(stream,links);
                        if (links.Count != previous) throw new InvalidDataException(key);
                    }
                    foreach (var v in mesh.vertices)
                        if (!mesh.bounds.Contains(v)) throw new InvalidDataException(key + v);
                    Debug.Log($"HEAVY {key} {previous} vertices {mesh.triangles.Length/3} triangles");
                }
            }
            if (export) AssetDatabase.SaveAssets();
        }
    }
}
#endif
