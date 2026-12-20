#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Kit = Crossing.Editor.RidgeKitTransfer;

namespace Crossing.Editor
{
    // Disposable authoring project only. Stage with the marine transfer scripts.
    // Unity reads the FBX. Retain the original material names on embedded
    // subassets so a later submesh lookup never depends on callback order.
    internal sealed class CutwaterImport : AssetPostprocessor
    {
        private void OnPreprocessModel()
        {
            if (assetPath != RidgeCutwaterTransfer.Source) return;
            var m = (ModelImporter)assetImporter;
            m.materialLocation = ModelImporterMaterialLocation.InPrefab;
            m.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            m.materialName = ModelImporterMaterialName.BasedOnMaterialName;
            m.useFileScale = true;
            m.globalScale = 1;
            m.preserveHierarchy = true;
            m.bakeAxisConversion = false;
            m.isReadable = true;
            m.meshCompression = ModelImporterMeshCompression.Off;
            m.indexFormat = ModelImporterIndexFormat.Auto;
            m.importNormals = ModelImporterNormals.Import;
            m.importTangents = ModelImporterTangents.None;
            m.generateSecondaryUV = false;
            m.swapUVChannels = false;
            m.importAnimation = m.importLights = m.importCameras = false;
            m.animationType = ModelImporterAnimationType.None;
        }

        private Material? OnAssignMaterialModel(Material material, Renderer renderer)
        {
            if (assetPath == RidgeCutwaterTransfer.Source)
                RidgeCutwaterTransfer.Paint(material.name, renderer.name);
            // Leave assignment to Unity. The temporary callback object cannot
            // be retained. SearchAndRemapMaterials would replace local names.
            return null;
        }
    }

    // CU-N03. Edit the existing native levels in a disposable authoring
    // project. Verify from a separate import without the FBX or author cache.
    public static class RidgeCutwaterTransfer
    {
        internal const string Source = "Assets/Editor/Cutwater.fbx";
        private const string Hull = "Cutwater", Glass = "CutwaterGlass";
        // Keep the original published references. Every destination, including
        // further authored tiers, must also match the sealed workspace metadata.
        private static readonly Dictionary<(string,int),string> Pinned = new()
        {
            [(Hull,0)]="9d323c3e0275f44fc9572f73e829d686",
            [(Hull,1)]="be113fe34f3384746ba3f7fb0649a962",
            [(Hull,2)]="9224484e4f39b4c7bb59e0ba3c226921",
            [(Glass,0)]="8161b918afead4fcb8e92c2cfefff925",
            [(Glass,1)]="57043823db3c64f1ba6f8affdb55211e",
            [(Glass,2)]="026474d79024f4e17bf496987513079a"
        };

        private static (string key,int lod)[] Targets() => new[] { Hull, Glass }
            .SelectMany(key => Enumerable.Range(0,RidgeLod.Count(key)).Select(lod => (key,lod))).ToArray();

        private static void Require(bool valid, string detail)
        {
            if (!valid) throw new InvalidOperationException("Cutwater transfer refused " + detail);
        }

        private static string Sha(string path)
        {
            using var sha = SHA256.Create();
            using var file = File.OpenRead(path);
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
        }

        private static string Identity(string path, string guid, string origin)
        {
            Require(File.Exists(path) && File.Exists(path + ".meta") &&
                guid.Length==32 && Sha(path+".meta")==Sha(Path.Combine(origin,path+".meta")) &&
                AssetDatabase.AssetPathToGUID(path) == guid && AssetDatabase.GUIDToAssetPath(guid) == path,
                $"{path} expected GUID {guid}");
            return Sha(path);
        }

        private static Mesh[] Native((string key,int lod)[] targets, bool writing)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode, "editor state");
            string workspace = Environment.GetEnvironmentVariable("CROSSING_KIT_ORIGIN") ?? "";
            Require(Path.IsPathRooted(workspace), "missing sealed origin");
            string origin = Path.GetFullPath(Path.Combine(workspace,"Crossing"));
            Require(origin!=Path.GetFullPath("."), "origin is the mutable project");
            Require(Identity(Kit.Prefab(Hull), "69aab74fc413749be8979224675ac42c", origin) ==
                Sha(Path.Combine(origin,Kit.Prefab(Hull))), "changed hull prefab");
            Require(Identity(Kit.Prefab(Glass), "23d7fb17c391a4e229e68b84e53acaf9", origin) ==
                Sha(Path.Combine(origin,Kit.Prefab(Glass))), "changed glass prefab");
            var result = new Mesh[targets.Length];
            // The sealed, reviewed source supplies all current digests.
            // Never infer permission to write from the contents of the destination.
            var expected = Environment.GetEnvironmentVariable("CROSSING_KIT_BASE")?.Split(',');
            if (writing) Require(expected?.Length == result.Length, "missing sealed source digests");
            for (int i = 0; i < result.Length; i++)
            {
                var (key,lod) = targets[i];
                string path = Kit.Asset(key,lod);
                string guid = Pinned.TryGetValue((key,lod),out var pin) ? pin : AssetDatabase.AssetPathToGUID(path);
                string digest = Identity(path,guid,origin);
                if (writing) Require(expected![i] == $"{key}_LOD{lod}={digest}", $"{path} differs from sealed input");
                var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Kit.RequireObject(mesh,path);
                Require(mesh.isReadable && mesh.name == key + "_LOD" + lod && !EditorUtility.IsDirty(mesh) &&
                    AssetDatabase.TryGetGUIDAndLocalFileIdentifier(mesh,out string id,out long local) &&
                    id == guid && local == 4300000, path + " unreadable, dirty or changed file ID");
                if (writing)
                    Require(AssetDatabase.IsOpenForEdit(path) &&
                        (File.GetAttributes(path) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) == 0,
                        path + " protected or indirect");
                else Debug.Log($"CUTWATER NATIVE {mesh.name} guid={guid} sha256={digest}");
                result[i] = mesh;
            }
            return result;
        }

        internal static Color32 Paint(string name, string owner)
        {
            if (name.Length < 12 || !name.StartsWith("P_",StringComparison.Ordinal) || name[10] != '_' ||
                string.IsNullOrWhiteSpace(name.Substring(11)) ||
                !uint.TryParse(name.Substring(2,8),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out uint argb))
                throw new InvalidOperationException($"{owner} expected P_AARRGGBB_semantic, received '{name}'");
            // Same conversion as ValleyMesh.Swatch. The upper byte is linear.
            Color color = new Color32((byte)(argb >> 16),(byte)(argb >> 8),(byte)argb,(byte)(argb >> 24));
            return color.linear;
        }

        private static Matrix4x4 Frame(GameObject root)
        {
            var nodes = root.GetComponentsInChildren<Transform>(true);
            Vector3 Marker(string name)
            {
                var found = nodes.Where(t => t.name == name).ToArray();
                Require(found.Length == 1 && !found[0].GetComponent<Renderer>(),
                    $"{name} expected one empty, found {found.Length}");
                return found[0].position;
            }
            var o = Marker("OriginCheck");
            var x = Marker("StarboardCheck") - o;
            var y = Marker("UpCheck") - o;
            var z = Marker("BowCheck") - o;
            var frame = new Matrix4x4(x,y,z,new Vector4(o.x,o.y,o.z,1));
            Debug.Log($"CUTWATER FRAME origin={o:F6} starboard={x:F6} up={y:F6} bow={z:F6} det={frame.determinant:F6}");
            Require(float.IsFinite(o.sqrMagnitude) && Mathf.Abs(x.magnitude-1) < .001f &&
                Mathf.Abs(y.magnitude-1) < .001f && Mathf.Abs(z.magnitude-1) < .001f &&
                Mathf.Abs(Vector3.Dot(x,y)) < .001f && Mathf.Abs(Vector3.Dot(y,z)) < .001f &&
                Mathf.Abs(Vector3.Dot(z,x)) < .001f, "non-metric or skewed calibration, see CUTWATER FRAME");
            return frame.inverse;
        }

        private static IndexFormat Format(int count, int lod, string name)
        {
            Require(count > 0 && (count <= 65534 || lod == 0), $"{name} {count} split vertices at LOD{lod}");
            return count <= 65534 ? IndexFormat.UInt16 : IndexFormat.UInt32;
        }

        private static void Convert(MeshFilter filter, Matrix4x4 frame, int lod, Mesh output)
        {
            var mesh = filter.sharedMesh;
            string label = filter.name;
            Kit.RequireObject(mesh,label);
            var renderer = filter.GetComponent<MeshRenderer>();
            Kit.RequireObject(renderer,label + " renderer");
            var slots = renderer.sharedMaterials;
            Require(mesh.isReadable && AssetDatabase.GetAssetPath(mesh) == Source &&
                mesh.subMeshCount == slots.Length && slots.Length > 0,
                $"{label} source={AssetDatabase.GetAssetPath(mesh)} slots={slots.Length} submeshes={mesh.subMeshCount}");
            var p = mesh.vertices;
            var n = mesh.normals;
            var distances = RidgeVertexLayout.PlateDistances(mesh);
            Require(n.Length == p.Length, label+" missing corner normals");
            var toHull = frame * filter.transform.localToWorldMatrix;
            Require(float.IsFinite(toHull.determinant) && toHull.determinant != 0, label + " singular transform");
            var toNormal = toHull.inverse.transpose;
            bool flip = toHull.determinant < 0;
            var points = new List<Vector3>(p.Length);
            var normals = new List<Vector3>(p.Length);
            var edges = new List<Vector4>(p.Length);
            var colors = new List<Color32>(p.Length);
            var triangles = new List<int>();
            // A source vertex may serve several paint slots. Split only where
            // the actual colour differs, retaining UV and hard-normal splits.
            var indices = new Dictionary<(int, Color32), int>(p.Length);
            for (int slot = 0; slot < slots.Length; slot++)
            {
                var m = slots[slot];
                Require(m && AssetDatabase.GetAssetPath(m) == Source &&
                    mesh.GetTopology(slot) == MeshTopology.Triangles, $"{label} external material or topology at {slot}");
                var paint = Paint(m!.name,label);
                int Corner(int v)
                {
                    if (indices.TryGetValue((v,paint),out int found)) return found;
                    int index = points.Count;
                    indices.Add((v,paint),index);
                    points.Add(toHull.MultiplyPoint3x4(p[v]));
                    normals.Add(toNormal.MultiplyVector(n[v]).normalized);
                    edges.Add(distances[v]);
                    colors.Add(paint);
                    return index;
                }
                var t = mesh.GetTriangles(slot,true);
                Require(t.Length > 0 && t.Length % 3 == 0, $"{label} empty or incomplete slot {slot} {m.name}");
                for (int j = 0; j < t.Length; j += 3)
                {
                    triangles.Add(Corner(t[j]));
                    triangles.Add(Corner(t[j + (flip ? 2 : 1)]));
                    triangles.Add(Corner(t[j + (flip ? 1 : 2)]));
                }
            }
            output.indexFormat = Format(points.Count,lod,label);
            output.SetVertices(points);
            output.SetNormals(normals);
            output.SetColors(colors);
            RidgeVertexLayout.Edges.Write(output,edges);
            output.SetTriangles(triangles,0);
            output.UploadMeshData(false);
            Debug.Log($"CUTWATER FBX {label} sourceVertices={p.Length} slots={slots.Length} mirrored={flip} det={toHull.determinant:G7}");
        }

        private static Mesh[] ReadSource((string key,int lod)[] targets, List<Mesh> temporary)
        {
            Require(AssetImporter.GetAtPath(Source) is ModelImporter importer &&
                importer.materialLocation == ModelImporterMaterialLocation.InPrefab &&
                importer.GetExternalObjectMap().Count == 0 && importer.importNormals == ModelImporterNormals.Import &&
                !importer.generateSecondaryUV && !importer.swapUVChannels && importer.useFileScale &&
                importer.globalScale == 1 && importer.meshCompression == ModelImporterMeshCompression.Off,
                Source + " missing, externally remapped or imported without CutwaterImport");
            var root = AssetDatabase.LoadAssetAtPath<GameObject>(Source);
            Kit.RequireObject(root,Source);
            var filters = root.GetComponentsInChildren<MeshFilter>(true);
            Require(filters.Length == targets.Length && root.GetComponentsInChildren<Renderer>(true).Length == filters.Length &&
                !AssetDatabase.LoadAllAssetsAtPath(Source).OfType<Texture>().Any(),
                $"{Source} expected {targets.Length} rigid meshes and no textures, found [{string.Join(", ",filters.Select(f=>f.name))}]");
            var frame = Frame(root);
            foreach (var (key,lod) in targets)
            {
                string name = key + "_LOD" + lod;
                var matches = filters.Where(f => f.name == name).ToArray();
                Require(matches.Length == 1, $"{Source} expected one {name}, found {matches.Length}");
                var mesh = new Mesh { name = name };
                temporary.Add(mesh);
                Convert(matches[0],frame,lod,mesh);
            }
            return temporary.ToArray();
        }

        // Test a vertical line through the retained yaw spindle against real
        // faces, including large polygons without a vertex at the centre.
        private static float BearingSurface(Vector3 pivot, Vector3[] p, int[] triangles)
        {
            float top = float.NegativeInfinity;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = p[triangles[i]];
                var b = p[triangles[i+1]] - a;
                var c = p[triangles[i+2]] - a;
                var d = pivot - a;
                float area = Vector3.Cross(b,c).y;
                if (area <= 1e-9f) continue;
                float u = Vector3.Cross(d,c).y / area, v = Vector3.Cross(b,d).y / area;
                if (u >= -.00001f && v >= -.00001f && u + v <= 1.00001f)
                    top = Mathf.Max(top,a.y + b.y*u + c.y*v);
            }
            return top;
        }

        // Each triangle of a measured quad has exactly two boundary edges.
        // Recompute their opposite distances in metres, independent of UV order.
        private static void CheckPlate(string key, int triangle, Vector3[] points, List<Vector4> d, int a, int b, int c)
        {
            if (d[a].sqrMagnitude==0 && d[b].sqrMagnitude==0 && d[c].sqrMagnitude==0) return;
            const float tolerance = .00001f;
            bool Boundary(int x, int y, int z, int edge)
            {
                if (d[x][edge]>tolerance || d[y][edge]>tolerance) return false;
                var line = points[y]-points[x];
                float distance = Vector3.Cross(line,points[z]-points[x]).magnitude/line.magnitude;
                if (!(Mathf.Abs(distance-d[z][edge])<=tolerance))
                    throw new InvalidDataException($"{key} stale panel distance on triangle {triangle} edge {edge}");
                return true;
            }
            int boundaries = 0;
            for (int edge = 0; edge < 4; edge++)
                if (Boundary(a,b,c,edge) || Boundary(b,c,a,edge) || Boundary(c,a,b,edge)) boundaries++;
            Require(boundaries==2, $"{key} incomplete panel distances on triangle {triangle}");
        }

        private static void Audit((string key,int lod)[] targets, Mesh[] levels)
        {
            const string valley = "Assets/Valley/Resources/Valley/";
            RidgeVertexLayout.Cutwater.CheckReader(valley+"ValleySurface.shader","Input");
            RidgeVertexLayout.Cutwater.CheckReader(valley+"RidgeGlass.shader","Input",true);
            var pivot = AssetDatabase.LoadAssetAtPath<GameObject>(Kit.Prefab(Hull)).transform.Find("Bearing");
            Kit.RequireObject(pivot,"Cutwater/Bearing");
            for (int i = 0; i < levels.Length; i++)
            {
                var (key,lod) = targets[i];
                var mesh = levels[i];
                var p = mesh.vertices;
                var normals = mesh.normals;
                var colors = mesh.colors32;
                RidgeVertexLayout.Cutwater.CheckNative(mesh);
                var uv = RidgeVertexLayout.Edges.Read(mesh);
                var t = mesh.triangles;
                Require(mesh.indexFormat == Format(p.Length,lod,mesh.name) && mesh.subMeshCount == 1 &&
                    mesh.GetTopology(0) == MeshTopology.Triangles && t.Length > 0 && t.Length % 3 == 0 &&
                    normals.Length == p.Length && uv.Count == p.Length && colors.Length == p.Length,
                    mesh.name + " expected native position, normal, RGBA8 and UV0.xyzw");
                int bands = 0;
                bool portTip = false, starboardTip = false;
                for (int v = 0; v < p.Length; v++)
                {
                    var point = p[v];
                    var d = uv[v];
                    if (!float.IsFinite(point.sqrMagnitude) || Mathf.Abs(point.x) > 2.001f ||
                        Mathf.Abs(point.z) > 5.751f || point.y < -.901f ||
                        !(Mathf.Abs(normals[v].sqrMagnitude-1) < .002f))
                        throw new InvalidOperationException($"{mesh.name} vertex {v} outside envelope or bad normal at {point:F6} n={normals[v]:F6}");
                    bool band = d.x+d.z > .0001f && d.y+d.w > .0001f;
                    if (!float.IsFinite(d.sqrMagnitude) || d.x < 0 || d.y < 0 || d.z < 0 || d.w < 0 ||
                        (!band && d.sqrMagnitude > 0) || (key == Glass && (band || colors[v].a != 0)) ||
                        (band && ((d.x==0)==(d.z==0) || (d.y==0)==(d.w==0))))
                        throw new InvalidOperationException($"{mesh.name} edge or emission at vertex {v} UV={d:F6} color={colors[v]}");
                    if (band) bands++;
                    if (point.z >= 5.7385f)
                    {
                        portTip |= point.x < 0;
                        starboardTip |= point.x > 0;
                    }
                }
                for (int j = 0; j < t.Length; j += 3)
                {
                    int a = t[j], b = t[j+1], c = t[j+2];
                    CheckPlate(mesh.name,j/3,p,uv,a,b,c);
                    var face = Vector3.Cross(p[b]-p[a],p[c]-p[a]);
                    if (!(Vector3.Dot(face,normals[a]+normals[b]+normals[c]) > 0))
                        throw new InvalidOperationException($"{mesh.name} collapsed or inverted triangle {j/3} at {p[a]:F6}, {p[b]:F6}, {p[c]:F6}");
                }
                var box = mesh.bounds;
                if (key == Hull)
                {
                    Require((lod >= 2 || bands > 0) && box.min.z <= -5.7385f && portTip && starboardTip &&
                        box.min.y < -.10f && box.max.y > .6f && box.size.x > 3.80f,
                        $"{mesh.name} incomplete shell {box:F5} edge vertices={bands} portTip={portTip} starboardTip={starboardTip}");
                    float seat = BearingSurface(pivot.localPosition,p,t);
                    Require(Mathf.Abs(seat-pivot.localPosition.y) <= .01f,
                        $"{mesh.name} bearing surface y={seat:F6} expected at {pivot.localPosition:F6}");
                }
                Debug.Log($"CUTWATER MESH {mesh.name} vertices={p.Length} indices={mesh.indexFormat} triangles={t.Length/3} edgeVertices={bands} palette={colors.Distinct().Count()} min={box.min:F5} max={box.max:F5}");
            }
        }

        public static void Export()
        {
            var targets = Targets();
            var target = Native(targets,true);
            var temporary = new List<Mesh>();
            try
            {
                var source = ReadSource(targets,temporary);
                Audit(targets,source);
                RidgeMarineTransfer.Verify();
                // The inputs, destinations, prefabs and marine assemblies
                // have passed before changing any destination. No CreateAsset,
                // prefab save, material extraction or project-wide SaveAssets.
                var metadata = target.Select(m => Sha(AssetDatabase.GetAssetPath(m) + ".meta")).ToArray();
                for (int i = 0; i < target.Length; i++)
                {
                    if (RidgeVertexLayout.Same(target[i],source[i])) continue;
                    EditorUtility.CopySerialized(source[i],target[i]);
                    EditorUtility.SetDirty(target[i]);
                }
                for (int i = 0; i < target.Length; i++)
                    Require(RidgeVertexLayout.Same(target[i],source[i]), target[i].name + " in-memory stream mismatch");
                foreach (var mesh in target) AssetDatabase.SaveAssetIfDirty(mesh);
                var saved = Native(targets,false);
                for (int i = 0; i < saved.Length; i++)
                    Require(RidgeVertexLayout.Same(saved[i],source[i]) && Sha(AssetDatabase.GetAssetPath(saved[i]) + ".meta") == metadata[i],
                        saved[i].name + " saved stream or metadata mismatch");
                Debug.Log($"CUTWATER PASS mode=export meshes={saved.Length} sourceSHA256={Sha(Source)}");
            }
            finally
            {
                foreach (var mesh in temporary) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        public static void Verify()
        {
            Require(!File.Exists(Source) && !AssetDatabase.LoadMainAssetAtPath(Source), "remove disposable " + Source + " before reopening");
            var targets = Targets();
            var saved = Native(targets,false);
            Audit(targets,saved);
            RidgeMarineTransfer.Verify();
            Debug.Log($"CUTWATER PASS mode=verify meshes={saved.Length} prefabLinks={saved.Length} nativeOnly=true");
        }
    }
}
#endif
