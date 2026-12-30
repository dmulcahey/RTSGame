#if UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing.Editor
{
    // Stage this file and RidgeVertexLayout in Assets/Editor of the disposable copy.
    // The caller owns the source seal, expected edits, isolated launch and clean reopen.
    public static class RidgeBlenderMaster
    {
        private const string Valley = "Assets/Valley/Resources/Valley/";
        private const string Kits = Valley+"Kits/";
        private const string Walkers = "Assets/Walkers/Resources/";
        private static void Require(bool ok,string detail)
        {
            if (!ok) throw new InvalidDataException("Blender master refused "+detail);
        }

        [Serializable]
        private sealed class Seal
        {
            public int version = 0;
            public string path = "";
        }

        private static string Folder(string variable)
        {
            string path = Environment.GetEnvironmentVariable(variable) ?? "";
            Require(Path.IsPathFullyQualified(path) && Directory.Exists(path) && Path.GetFullPath(path)==path,
                    variable+" must be a private absolute directory");
            for (var directory=new DirectoryInfo(path);directory!=null;directory=directory.Parent)
                Require((directory.Attributes & FileAttributes.ReparsePoint)==0,"indirect "+variable);
            return path;
        }

        private static void LocalFile(string path)
        {
            Require(File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0,
                    "missing or indirect file "+path);
        }

        private static void Unchanged(string source,string path)
        {
            LocalFile(path);
            Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(source,path))),
                    "changed sealed input "+path);
        }

        private static void CheckLevels(string kit,int count,IEnumerable<string> supplied,
                                       IEnumerable<string> current,IEnumerable<string> original)
        {
            var expected = new HashSet<string>(Enumerable.Range(0,count).Select(i=>kit+"_LOD"+i));
            Require(expected.SetEquals(supplied),kit+" missing or extra exchange levels");
            Require(expected.SetEquals(current) && expected.SetEquals(original),kit+" missing or extra native levels");
        }

        // A request can select one or several masters. Each supplied kit must
        // carry its complete level set, including all coupled prefab parts.
        private static string[] Inventory(string source,string input)
        {
            const string policy = "Assets/Resources/RidgeLod.json";
            Unchanged(source,policy);
            Unchanged(source,policy+".meta");
            var resource = AssetDatabase.LoadAssetAtPath<TextAsset>(policy);
            Require(resource && Resources.Load<TextAsset>("RidgeLod")==resource,"LOD policy resource");
            var files = Directory.GetFileSystemEntries(input).OrderBy(p=>p,StringComparer.Ordinal).ToArray();
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                LocalFile(file);
                string name = Path.GetFileName(file);
                Require(Regex.IsMatch(name,@"\A[A-Za-z][A-Za-z0-9_]*_LOD[0-9]\.bin\z") &&
                        keys.Add(Path.GetFileNameWithoutExtension(name)),"unexpected file "+name);
            }
            Require(keys.Count>0,"empty level inventory");
            static ILookup<string,string> Native(string directory) =>
                Directory.EnumerateFiles(directory,"*_LOD*.asset").Select(path=>Path.GetFileNameWithoutExtension(path))
                    .ToLookup(key=>key[..key.LastIndexOf("_LOD",StringComparison.Ordinal)]);
            var current = Native(Kits);
            var original = Native(Path.Combine(source,Kits));
            foreach (var kit in keys.GroupBy(k=>k[..^5]))
                CheckLevels(kit.Key,RidgeLod.Count(kit.Key),kit,current[kit.Key],original[kit.Key]);
            return files;
        }

        // Keep both bounds records. Walker submeshes have a zero localAABB and
        // instanced levels have an independently authored motion box.
        private static string[] Boxes(string path)
        {
            return File.ReadLines(path).Where(s=>s.StartsWith("      m_Center:",StringComparison.Ordinal) ||
                s.StartsWith("      m_Extent:",StringComparison.Ordinal) ||
                s.StartsWith("    m_Center:",StringComparison.Ordinal) ||
                s.StartsWith("    m_Extent:",StringComparison.Ordinal)).ToArray();
        }

        private sealed class Level
        {
            internal readonly Mesh Target;
            internal readonly string Key, Guid;
            internal string Kit => Key[..^5];
            internal int Tier => Key[^1]-'0';
            internal readonly bool Instanced, Changed;
            private readonly int count;
            private readonly byte[] vertices;
            private readonly ushort[] indices;
            private readonly SubMeshDescriptor part;
            private readonly Bounds bounds;
            private readonly RidgeVertexLayout layout;

            internal Level(string file,string source,bool apply)
            {
                Key = Path.GetFileNameWithoutExtension(file);
                string path = Kits+Key+".asset";
                LocalFile(path);
                Unchanged(source,path+".meta");
                if (apply) Unchanged(source,path);
                var boxes = Boxes(Path.Combine(source,path));
                Require(boxes.Length==4 && boxes.SequenceEqual(Boxes(path)),Key+" authored bounds");
                Target = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Require(Target && Target.name==Key && Target.isReadable && !EditorUtility.IsDirty(Target) &&
                    Target.subMeshCount==1 && Target.indexFormat==IndexFormat.UInt16 &&
                    Resources.Load<Mesh>("Valley/Kits/"+Key)==Target,Key+" native mesh");
                Require(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Target,out string guid,out long id) &&
                    id==4300000 && AssetDatabase.GUIDToAssetPath(guid)==path,Key+" native identity");
                Guid = guid;
                // The native third UV stream identifies WalkerPose independently of
                // the presentation policy. Validate the complete layout below.
                Instanced = Target.HasVertexAttribute(VertexAttribute.TexCoord2);
                Require(RidgeLod.For(Kit).Pixels==Instanced,Key+" incompatible LOD profile");
                layout = Instanced ? RidgeVertexLayout.Walker : RidgeVertexLayout.Cutwater;
                layout.CheckNative(Target);
                part = Target!.GetSubMesh(0);
                bounds = Target.bounds;
                Require(part.topology==MeshTopology.Triangles && part.indexStart==0 && part.baseVertex==0 &&
                    part.indexCount>0 && part.indexCount%3==0 && Target.vertexCount>0,Key+" submesh");
                using var input = new BinaryReader(File.OpenRead(file));
                count = input.ReadInt32();
                int size = input.ReadInt32();
                Require(count>0 && count<=ushort.MaxValue && size>0 && size%3==0 &&
                    input.BaseStream.Length==8L+count*layout.Stride+2L*size,Key+" invalid stream lengths");
                vertices = input.ReadBytes(count*layout.Stride);
                indices = new ushort[size];
                for (int i=0;i<size;i++) indices[i] = input.ReadUInt16();
                CheckGeometry();
                Changed = !Matches();
                Require(!Changed || apply,Key+" vertex or index bytes differ on reopen");
                Require(!Changed || (AssetDatabase.IsOpenForEdit(path) &&
                        (File.GetAttributes(path)&FileAttributes.ReadOnly)==0),Key+" protected");
            }

            private bool Matches()
            {
                using var data = Mesh.AcquireReadOnlyMeshData(Target);
                return data[0].GetVertexData<byte>().ToArray().AsSpan().SequenceEqual(vertices) &&
                       data[0].GetIndexData<ushort>().ToArray().AsSpan().SequenceEqual(indices);
            }

            private void CheckGeometry()
            {
                var box = bounds;
                var local = part.bounds;
                bool hasLocal = local.size.sqrMagnitude>0;
                box.Expand(.00002f);
                local.Expand(.00002f);
                var positions = new Vector3[count];
                var links = Instanced ? new Vector4[count] : null;
                float F(int offset) => BitConverter.ToSingle(vertices,offset);
                for (int i=0;i<count;i++)
                {
                    int offset = i*layout.Stride;
                    Vector3 p = new(F(offset),F(offset+4),F(offset+8));
                    Vector3 normal = new(F(offset+12),F(offset+16),F(offset+20));
                    if (!float.IsFinite(p.sqrMagnitude) || !box.Contains(p) || (hasLocal && !local.Contains(p)))
                        throw new InvalidDataException($"{Key} vertex {i} outside authored bounds. Review the envelope separately.");
                    if (!(Mathf.Abs(normal.sqrMagnitude-1)<.002f))
                        throw new InvalidDataException($"{Key} invalid normal {i}");
                    // Valley color is four UNorm8 bytes, not a float.
                    for (int j=Instanced?24:28;j<layout.Stride;j+=4)
                        if (!float.IsFinite(F(offset+j))) throw new InvalidDataException($"{Key} invalid channel {i}/{j}");
                    positions[i] = p;
                    if (links!=null) links[i] = new Vector4(F(offset+40),F(offset+44),F(offset+48),F(offset+52));
                }
                if (links!=null)
                {
                    // The shader encodes motion class, not the geometric tier.
                    int motion = RidgeLod.For(Kit).motion[Tier];
                    int code = Kit.StartsWith("Heavy",StringComparison.Ordinal) && motion!=2 ? -1-motion : motion;
                    Require(links.All(v=>v.w==code) &&
                            new HashSet<Vector4>(RidgeVertexLayout.Joint.Read(Target)).SetEquals(links),
                            Key+" changed rigid links or motion class");
                }
                for (int i=0;i<indices.Length;i+=3)
                {
                    int a=indices[i],b=indices[i+1],c=indices[i+2];
                    if (a>=count || b>=count || c>=count ||
                        !(Vector3.Cross(positions[b]-positions[a],positions[c]-positions[a]).sqrMagnitude>0))
                        throw new InvalidDataException($"{Key} invalid triangle {i/3}");
                    if (links!=null && (!links[a].Equals(links[b]) || !links[a].Equals(links[c])))
                        throw new InvalidDataException($"{Key} triangle spans rigid links {i/3}");
                }
                if (Kit is "ScoutFanFS" or "CombatPatrolCU")
                    CheckParts(Kit,RidgeLod.Part(Kit,Tier),Target.GetIndices(0),indices);
            }

            // RidgeRigParts binds motion by index ranges. A matching triangle
            // count alone cannot detect a fixed face swapped into a moving part.
            private static void CheckParts(string kit,RidgeLod.Slice slice,int[] original,ushort[] indices)
            {
                bool fan = kit=="ScoutFanFS";
                Require(indices.Length==slice.total && original.Length==slice.total && (!fan || slice.end<slice.total) &&
                        (slice.stop==0 || fan && slice.stop-slice.axle<slice.end-slice.start),
                        kit+" moving part inventory");
                var ends = slice.stop==0 ? new[] {slice.start,slice.end,slice.total}
                    : new[] {slice.start,slice.axle,slice.stop,slice.end,slice.total};
                int start = 0;
                foreach (int end in ends)
                {
                    var range = Enumerable.Range(start,end-start);
                    Require(new HashSet<int>(range.Select(i=>original[i])).SetEquals(range.Select(i=>(int)indices[i])),
                            kit+" changed moving part membership at "+start);
                    start = end;
                }
            }

            internal void Write()
            {
                if (!Changed) return;
                var shape = part;
                shape.indexCount = indices.Length;
                shape.firstVertex = indices.Min();
                shape.vertexCount = indices.Max()-shape.firstVertex+1;
                const MeshUpdateFlags flags = MeshUpdateFlags.DontRecalculateBounds;
                Target.SetVertexBufferParams(count,Target.GetVertexAttributes());
                Target.SetVertexBufferData(vertices,0,0,vertices.Length,0,flags);
                Target.SetIndexBufferParams(indices.Length,IndexFormat.UInt16);
                Target.SetIndexBufferData(indices,0,0,indices.Length,flags);
                Target.subMeshCount = 1;
                Target.SetSubMesh(0,shape,flags);
                Target.bounds = bounds;
                layout.CheckNative(Target);
                Require(Matches() && Target.bounds.Equals(bounds) && Target.GetSubMesh(0).bounds.Equals(part.bounds),
                        Key+" write mismatch");
                EditorUtility.SetDirty(Target);
                AssetDatabase.SaveAssetIfDirty(Target);
                Require(!EditorUtility.IsDirty(Target) && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(Target,
                    out string guid,out long id) && id==4300000 && guid==Guid,Key+" save identity");
            }
        }

        private static void CheckInstances(IEnumerable<Level> instances)
        {
            RidgeVertexLayout.Walker.CheckReader(Walkers+"WalkerPose.hlsl","WalkerVertex");
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(Walkers+"CrossingWalker.shader");
            foreach (var level in instances)
            {
                bool heavy = level.Kit.StartsWith("Heavy",StringComparison.Ordinal);
                bool shore = level.Kit.EndsWith("FS",StringComparison.Ordinal);
                // Only the common Walker kits also use the side-based loader.
                // Dedicated chassis load by kit name, validated in Level.
                if (level.Kit.StartsWith("Walker",StringComparison.Ordinal))
                    Require(WalkerFactory.Ridge(shore,level.Tier)==level.Target,level.Key+" walker tier");
                var paint = heavy ? WalkerFactory.HeavyPaint(shore) : WalkerFactory.Paint(shore);
                try
                {
                    Require(shader && paint && paint.shader==shader && paint.enableInstancing &&
                            paint.GetTexture("_Wear"),level.Key+" instanced material");
                }
                finally { UnityEngine.Object.DestroyImmediate(paint); }
            }
        }

        private static bool MatchesTier(RidgeLod.Profile profile,int count,int tier,float height) =>
            !profile.Pixels && profile.Count==count && profile.thresholds[tier]==height;

        private static void CheckPrefabs(string source,HashSet<Mesh> selected)
        {
            RidgeVertexLayout.Cutwater.CheckReader(Valley+"ValleySurface.shader","Input");
            RidgeVertexLayout.Cutwater.CheckReader(Valley+"RidgeGlass.shader","Input",true);
            var paths = new HashSet<string>(selected.Select(mesh=>AssetDatabase.GetAssetPath(mesh)));
            var direct = new Dictionary<Mesh,Material>();
            var checkedMaterials = new HashSet<string>();
            // A tier may contain more than one mesh (CampusBogie), and a kit
            // can have multiple groups (tower) or repeat inside an assembly.
            foreach (var folder in new[] {Kits,Valley+"Assemblies/"})
            foreach (string baseline in Directory.EnumerateFiles(Path.Combine(source,folder),"*.prefab"))
            {
                string path = folder+Path.GetFileName(baseline);
                Unchanged(source,path);
                Unchanged(source,path+".meta");
                if (!AssetDatabase.GetDependencies(path,true).Any(paths.Contains)) continue;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                Require(prefab && prefab.name==Path.GetFileNameWithoutExtension(path),path+" prefab");
                void CheckMaterial(Mesh mesh,Renderer renderer)
                {
                    Require(renderer.sharedMaterials.Length==1 && renderer.sharedMaterial,mesh.name+" material slot");
                    var material = renderer.sharedMaterial!;
                    Require(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(material,out string guid,out long id),
                            mesh.name+" material identity");
                    if (folder==Kits)
                    {
                        Require(direct.TryAdd(mesh,material) && File.ReadAllText(baseline).Contains(
                             $"fileID: {id}, guid: {guid},"),mesh.name+" kit material");
                        if (id!=10303 && checkedMaterials.Add(guid))
                        {
                            string asset = AssetDatabase.GetAssetPath(material);
                            Require(id==2100000 && asset.StartsWith(Valley,StringComparison.Ordinal) &&
                                    material.shader,mesh.name+" material asset");
                            Unchanged(source,asset);
                            Unchanged(source,asset+".meta");
                        }
                    }
                    else Require(direct.TryGetValue(mesh,out var original) && material==original,
                                 mesh.name+" nested material");
                }

                var linked = new HashSet<Renderer>();
                foreach (var group in prefab!.GetComponentsInChildren<LODGroup>(true))
                {
                    var tiers = group.GetLODs();
                    Require(group.size>0 && tiers.Length>0,path+" empty group");
                    RidgeLod.Profile? policy = null;
                    var parts = new HashSet<string>();
                    for (int i=0;i<tiers.Length;i++)
                    {
                        var present = new HashSet<string>();
                        foreach (var renderer in tiers[i].renderers)
                        {
                            Require(renderer is MeshRenderer && linked.Add(renderer),path+" missing or repeated renderer");
                            var filter = renderer.GetComponent<MeshFilter>();
                            Require(filter && filter.sharedMesh,path+" missing mesh");
                            var mesh = filter!.sharedMesh!;
                            Require(renderer.name==mesh.name && mesh.name.EndsWith("_LOD"+i,StringComparison.Ordinal),
                                    path+" wrong tier "+mesh.name);
                            string kit = mesh.name[..^5];
                            var profile = RidgeLod.For(kit);
                            policy ??= profile;
                            Require(present.Add(kit) && policy==profile &&
                                    MatchesTier(profile,tiers.Length,i,tiers[i].screenRelativeTransitionHeight),
                                    path+" wrong LOD profile or threshold "+mesh.name);
                            if (kit is "ScoutFanFS" or "CombatPatrolCU")
                                Require(tiers[i].renderers.Length==1 && group.name==kit,
                                        path+" wrong moving renderer "+mesh.name);
                            if (selected.Contains(mesh)) CheckMaterial(mesh,renderer);
                            else Require(folder!=Kits,path+" missing "+mesh.name);
                        }
                        if (i==0) parts = present;
                        Require(present.Count>0 && parts.SetEquals(present),path+" incomplete LOD group "+i);
                    }
                }
                Require(linked.Count==prefab.GetComponentsInChildren<MeshFilter>(true).Length &&
                        linked.Count==prefab.GetComponentsInChildren<Renderer>(true).Length,path+" ungrouped renderer");
            }
            Require(direct.Count==selected.Count,"incomplete prefab links");
        }

        // Only the Python transfer can supply a privately regenerated reference.
        // Check the exact file set it pinned before comparing the Editor inputs.
        private static string SlotReference()
        {
            string root = Folder("RIDGE_MASTER_SLOTS");
            Require(!File.Exists(Path.Combine(root,".crossing-source.json")) &&
                    !Directory.Exists(Path.Combine(root,".git")),"registered draft");
            using var sha = System.Security.Cryptography.SHA256.Create();
            string Hash(byte[] data) => BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
            var inventory = new System.Text.StringBuilder();
            foreach (var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)
                                          .OrderBy(f=>f,StringComparer.Ordinal))
            {
                LocalFile(file);
                inventory.Append(file[(root.Length+1)..]).Append('\0').Append(Hash(File.ReadAllBytes(file))).Append('\n');
            }
            Require(Hash(System.Text.Encoding.UTF8.GetBytes(inventory.ToString()))==Path.GetFileName(root),
                    "tier reference changed");
            return Path.Combine(root,"Crossing");
        }

        public static void Verify() => Run(false);
        public static void Apply() => Run(true);

        private static void Run(bool apply)
        {
            Require(Application.isBatchMode && !EditorApplication.isPlayingOrWillChangePlaymode &&
                    BitConverter.IsLittleEndian,"batch editor required");
            string input = Folder("RIDGE_MASTER_INPUT");
            string root = Folder("RIDGE_MASTER_SOURCE");
            var seal = JsonUtility.FromJson<Seal>(File.ReadAllText(Path.Combine(root,".crossing-source.json")));
            Require(seal.version==1 && seal.path==root,"invalid workspace seal");
            string source = Path.Combine(root,"Crossing");
            var project = Directory.GetParent(Application.dataPath);
            Require(project.FullName!=source && !input.StartsWith(Application.dataPath+"/",StringComparison.Ordinal),
                    "use a separate disposable project");
            bool warm = project.FullName.StartsWith(Path.Combine(source,"Builds/KitTransfer/"),StringComparison.Ordinal)
                        && project.FullName.EndsWith("/editor/Crossing",StringComparison.Ordinal);
            for (var directory=project;directory!=null;directory=directory.Parent)
                Require(((warm && directory.FullName==root) ||
                        !File.Exists(Path.Combine(directory.FullName,".crossing-source.json"))) &&
                        !Directory.Exists(Path.Combine(directory.FullName,".git")) &&
                        !File.Exists(Path.Combine(directory.FullName,".git")) &&
                        (directory.Attributes & FileAttributes.ReparsePoint)==0,"protected project");
            Unchanged(source,"ProjectSettings/ProjectVersion.txt");
            if (Environment.GetEnvironmentVariable("RIDGE_MASTER_SLOTS")!=null)
            {
                Require(!warm,"cold import required for new tiers");
                source = SlotReference();
                Require(source!=project.FullName,"independent tier reference required");
            }
            // Validate the entire request against native data before the first write.
            var levels = Inventory(source,input).Select(file=>new Level(file,source,apply)).ToArray();
            Require(levels.Select(m=>m.Guid).Distinct().Count()==levels.Length,"duplicate native selection");
            if (levels.Any(m=>m.Instanced)) CheckInstances(levels.Where(m=>m.Instanced));
            var prefabs = new HashSet<Mesh>(levels.Where(m=>!m.Instanced).Select(m=>m.Target));
            if (prefabs.Count>0) CheckPrefabs(source,prefabs);
            foreach (var level in levels)
            {
                level.Write();
                Debug.Log($"BLENDER MASTER {level.Key} guid={level.Guid} changed={(level.Changed?1:0)}");
            }
            Debug.Log($"BLENDER MASTER PASS mode={(apply?"apply":"verify")} meshes={levels.Length} changed={levels.Count(m=>m.Changed)}");
        }
    }
}
#endif
