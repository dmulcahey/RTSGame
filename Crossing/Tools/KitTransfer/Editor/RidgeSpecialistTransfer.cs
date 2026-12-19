#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Kit = Crossing.Editor.RidgeKitTransfer;

namespace Crossing.Editor
{
    // Run Export once in an isolated copy, then Verify in a fresh editor.
    // Existing industrial collectors and other families are never destinations.
    public static class RidgeSpecialistTransfer
    {
        public static void Export() => Process(true);
        public static void Verify() => Process(false);

        private static void Check(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException("Specialist transfer: " + detail);
        }

        // A pane sits at its shell's origin. Both must switch at the same
        // distance even when the glazing covers only a small cut in the hull.
        private static string Shell(string key) => key.Replace("Glass", "");
        private static float Size(Bounds b) => Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));

        private static void Process(bool write)
        {
            Check(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode,
                "batch authoring copy required");
            var sources = new Dictionary<(string key, int level), Mesh>();
            var streams = new Dictionary<(string key, int level), string>();
            var bounds = new Dictionary<string, Bounds>();
            var ids = new HashSet<string>();
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int panes = 0;

            Kit.Family Prepare(string[] names, int count, Func<string, int, Mesh> take,
                Func<string, (string, Vector3)[]> sockets)
            {
                Check(names.Length == count, "incomplete specialist family");
                var family = new Kit.Family(names, (key, lod) => sources[(key, lod)], sockets, .10f, .025f, 0)
                {
                    Align = (key, group) =>
                    {
                        var b = bounds[Shell(key)];
                        group.localReferencePoint = b.center;
                        group.size = Size(b);
                    }
                };
                foreach (string key in names)
                {
                    Check(keys.Add(key), "duplicate key " + key);
                    string shell = Shell(key);
                    if (key != shell)
                    {
                        Check(Array.IndexOf(names, shell) >= 0, "missing shell for " + key);
                        panes++;
                    }
                    for (int i = 0; i < family.Cut.Length; i++)
                    {
                        var mesh = take(key, i);
                        Kit.RequireObject(mesh, key);
                        Check(!EditorUtility.IsPersistent(mesh), "source is an existing asset " + mesh.name);
                        sources.Add((key, i), mesh);
                        streams.Add((key, i), Inspect(mesh, key, i));
                        if (!bounds.TryGetValue(shell, out var b)) b = mesh.bounds;
                        else b.Encapsulate(mesh.bounds);
                        bounds[shell] = b;
                    }
                }
                return family;
            }

            try
            {
                // Validate every source before the shared all-destination
                // preflight. Verification regenerates only in-memory controls.
                var families = new[]
                {
                    Prepare(RidgeCivicGeometry.Keys, 26, RidgeCivicGeometry.Take, RidgeCivicGeometry.Sockets),
                    Prepare(RidgeKilnGeometry.Keys, 38, RidgeKilnGeometry.Take, RidgeKilnGeometry.Sockets),
                    Prepare(RidgeLandmarkGeometry.Keys, 17, RidgeLandmarkGeometry.Take, RidgeLandmarkGeometry.Sockets)
                };
                Check(panes == 9, "incomplete glazing");
                Kit.Process(write, families);
                foreach (var family in families)
                foreach (string key in family.Keys)
                {
                    var path = Kit.Prefab(key);
                    var root = Read<GameObject>(path, ids);
                    var group = root.GetComponent<LODGroup>();
                    Kit.RequireObject(group, path);
                    var b = bounds[Shell(key)];
                    Check(root.name == key && root.activeSelf && group.enabled &&
                        group.localReferencePoint == b.center && Mathf.Approximately(group.size, Size(b)) &&
                        root.GetComponentsInChildren<Renderer>(true).Length == family.Cut.Length &&
                        root.GetComponentsInChildren<Collider>(true).Length == 0, "hierarchy or LOD bounds " + key);
                    foreach (var (name, point) in family.Sockets(key))
                    {
                        var socket = root.transform.Find(name);
                        Kit.RequireObject(socket, key + "/" + name);
                        Check(socket.gameObject.activeSelf && socket.gameObject.layer == root.layer &&
                            socket.childCount == 0 && socket.localPosition == point, "socket " + key + "/" + name);
                    }
                    var levels = group.GetLODs();
                    for (int i = 0; i < levels.Length; i++)
                    {
                        path = Kit.Asset(key, i);
                        var mesh = Read<Mesh>(path, ids);
                        var r = levels[i].renderers[0];
                        Check(r is MeshRenderer && r.name == mesh.name && r.enabled && r.gameObject.activeSelf &&
                            r.sharedMaterials.Length == 1 && r.lightProbeUsage == LightProbeUsage.Off &&
                            r.GetComponent<MeshFilter>().sharedMesh == mesh, "native binding " + path);
                        string digest = Inspect(mesh, key, i);
                        Check(digest == streams[(key, i)], "changed native mesh " + path);
                        Debug.Log($"SPECIALIST NATIVE {mesh.name} sha256={digest}");
                    }
                }
                Debug.Log($"SPECIALIST PASS mode={(write ? "export" : "verify")} prefabs={keys.Count} " +
                    $"meshes={streams.Count} glass={panes} guids={ids.Count}");
            }
            finally
            {
                foreach (var mesh in sources.Values)
                    if (mesh && !EditorUtility.IsPersistent(mesh)) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        private static T Read<T>(string path, HashSet<string> ids) where T : UnityEngine.Object
        {
            string guid = AssetDatabase.AssetPathToGUID(path);
            var asset = AssetDatabase.LoadAssetAtPath<T>(path);
            Kit.RequireObject(asset, path);
            Check(guid.Length == 32 && ids.Add(guid) && AssetDatabase.GUIDToAssetPath(guid) == path &&
                Resources.Load<T>("Valley/Kits/" + Path.GetFileNameWithoutExtension(path)) == asset,
                "resource identity " + path);
            return asset;
        }

        // Preserve the geometry, winding, authored normals, linear paint,
        // material selector in alpha and all four metric edge distances.
        private static string Inspect(Mesh mesh, string key, int level)
        {
            string name = key + "_LOD" + level;
            bool glass = Shell(key) != key;
            Kit.RequireObject(mesh, name);
            Check(mesh.name == name && mesh.isReadable && mesh.subMeshCount == 1 &&
                mesh.GetTopology(0) == MeshTopology.Triangles, "mesh " + name);
            var p = mesh.vertices;
            var n = mesh.normals;
            var paint = mesh.colors32;
            var uv = new List<Vector4>();
            mesh.GetUVs(0, uv);
            var faces = mesh.triangles;
            Check(p.Length >= 3 && n.Length == p.Length && paint.Length == p.Length && uv.Count == p.Length &&
                faces.Length > 0 && faces.Length % 3 == 0, "streams " + name);
            var low = p[0];
            var high = p[0];
            using var buffer = new MemoryStream();
            using var output = new BinaryWriter(buffer);
            output.Write(p.Length);
            for (int i = 0; i < p.Length; i++)
            {
                var v = p[i];
                var normal = n[i];
                var d = uv[i];
                var c = paint[i];
                float length = normal.sqrMagnitude;
                if (!float.IsFinite(v.sqrMagnitude + length + d.sqrMagnitude) || length < .9f || length > 1.1f)
                    throw new InvalidOperationException(name + " invalid vertex or normal " + i);
                // RidgeGlass accepts neutral panes and its blue light guide.
                if (glass && c.a != 0 && !(c.a == 255 && c.b - c.g >= 109))
                    throw new InvalidOperationException(name + " invalid glazing tag " + i);
                low = Vector3.Min(low, v);
                high = Vector3.Max(high, v);
                output.Write(v.x); output.Write(v.y); output.Write(v.z);
                output.Write(normal.x); output.Write(normal.y); output.Write(normal.z);
                output.Write(c.r); output.Write(c.g); output.Write(c.b); output.Write(c.a);
                output.Write(d.x); output.Write(d.y); output.Write(d.z); output.Write(d.w);
            }
            Check(low == mesh.bounds.min && high == mesh.bounds.max, "mesh bounds " + name);
            output.Write(faces.Length);
            for (int i = 0; i < faces.Length; i += 3)
            {
                int a = faces[i], b = faces[i + 1], c = faces[i + 2];
                var cross = Vector3.Cross(p[b] - p[a], p[c] - p[a]);
                if (cross.sqrMagnitude <= 1e-18f || !(Vector3.Dot(cross, n[a] + n[b] + n[c]) > 0))
                    throw new InvalidOperationException(name + " collapsed or reversed triangle " + i / 3);
                output.Write(a); output.Write(b); output.Write(c);
            }
            output.Flush();
            buffer.Position = 0;
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(buffer)).Replace("-", "");
        }
    }
}
#endif
