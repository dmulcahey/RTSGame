// Staged together with the *actual* game builders in a private Editor copy.
// This file and the probes in stage.py never enter a player or live Assets.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    public static class GeneratedShapes
    {
        [Serializable] class Attribute
        {
            public string name, format;
            public int width, stream, offset;
            public Attribute(Mesh mesh, VertexAttributeDescriptor v)
            {
                name = v.attribute.ToString();
                format = v.format.ToString();
                width = v.dimension;
                stream = v.stream;
                offset = mesh.GetVertexAttributeOffset(v.attribute);
            }
        }

        [Serializable] class Part
        {
            public string label;
            public int vertex, index;
            public float[] origin;
            public Part(string label, int vertex, int index, Vector3 origin)
            {
                this.label = label;
                this.vertex = vertex;
                this.index = index;
                this.origin = V(origin);
            }
        }

        [Serializable] class Fit
        {
            public int start, count;
            public float scale, offset, lower;
            [NonSerialized] public Vector3[] points = Array.Empty<Vector3>(), normals = Array.Empty<Vector3>();
        }

        [Serializable] class Finish
        {
            public string name, shader;
            public float[] color, emission;
            public float metal, gloss;
            public Finish(Material m)
            {
                name = m.name;
                shader = m.shader.name;
                color = Tint("_BaseColor", Color.white);
                emission = Tint("_EmissionColor", Color.black);
                metal = Value("_Metallic");
                gloss = Value("_Smoothness");
                float Value(string key) => m.HasProperty(key) ? m.GetFloat(key) : 0;
                float[] Tint(string key, Color fallback)
                {
                    Color c = m.HasProperty(key) ? m.GetColor(key) : fallback;
                    return new[]{ c.r, c.g, c.b, c.a };
                }
            }
        }

        [Serializable] class Shape
        {
            public string key = "", label = "";
            public int vertices, indexSize;
            public int[] counts = Array.Empty<int>(), strides = Array.Empty<int>();
            public float[] center = Array.Empty<float>(), extents = Array.Empty<float>();
            public Attribute[] attributes = Array.Empty<Attribute>();
            public Finish[] materials = Array.Empty<Finish>();
            public List<Part> parts = new();
            public List<Fit> fits = new();
        }

        [Serializable] class Stand
        {
            public string kit = "";
            public float[] pose = Array.Empty<float>();
        }

        [Serializable] class Node
        {
            public int parent, layer;
            public string label = "", binding = "", mesh = "", material = "", shadows = "";
            public bool active;
            public float[] p = Array.Empty<float>(), q = Array.Empty<float>(), s = Array.Empty<float>(),
                thresholds = Array.Empty<float>();
            public Stand[] stands = Array.Empty<Stand>();
        }

        [Serializable] class Group
        {
            public string id = "";
            public List<Shape> shapes = new();
            public List<Node> nodes = new();
        }

        static Group group = null!;
        static string destination = "", input = "";
        static bool reopen;
        static readonly Dictionary<object,Shape> builders = new();
        static readonly Dictionary<Mesh,Shape> baked = new();
        static readonly Dictionary<Transform,Stand[]> stands = new();
        static readonly HashSet<string> permitted = new(), changed = new();
        static readonly Dictionary<string,Mesh> pending = new();
        static readonly Dictionary<string,List<MeshFilter>> bindings = new();
        static readonly Dictionary<string,ValleyMesh> footings = new();
        static readonly Dictionary<Mesh,string> keys = new();
        static Material works = null!, leaf = null!, stone = null!;
        static Transform root = null!;

        static float[] V(Vector3 v) => new[]{v.x, v.y, v.z};
        static Shape Source(object author)
        {
            if (!builders.TryGetValue(author, out var row)) builders.Add(author, row = new());
            return row;
        }

        // Probe only at existing part boundaries, before batch concatenation.
        internal static void Mark(object author, int vertex, int index, string label, Vector3 origin = default)
            => Source(author).parts.Add(new Part(label, vertex, index, origin));

        internal static void FitPart(ValleyMesh author, List<Vector3> positions, List<Vector3> normals,
            int start, float scale, float offset, float lower)
        {
            int count = positions.Count - start;
            Source(author).fits.Add(new Fit{start=start, count=count, scale=scale, offset=offset, lower=lower,
                points=positions.GetRange(start,count).ToArray(), normals=normals.GetRange(start,count).ToArray()});
        }

        internal static void Plant(Transform site, ValleyMesh author)
        {
            if (author.Plants == null) return;
            stands.Add(site, author.Plants.Select(pair => new Stand{kit = pair.Item1,
                pose = Enumerable.Range(0,16).Select(i => pair.Item2[i]).ToArray()}).ToArray());
        }

        internal static void Track(object author, Mesh mesh) => baked.Add(mesh, Source(author));

        static void Require(bool ok, string problem)
        {
            if (!ok) throw new InvalidDataException(group.id + " " + problem);
        }

        static byte[] Bytes(Mesh mesh)
        {
            using var data = Mesh.AcquireReadOnlyMeshData(mesh);
            using var bytes = new MemoryStream();
            for (int i=0; i<mesh.vertexBufferCount; i++)
            {
                byte[] vertices = data[0].GetVertexData<byte>(i).ToArray();
                bytes.Write(vertices,0,vertices.Length);
            }
            byte[] indices = data[0].GetIndexData<byte>().ToArray();
            bytes.Write(indices,0,indices.Length);
            return bytes.ToArray();
        }

        static void Save(Mesh mesh, Material[] paints, string name)
        {
            var row = baked.TryGetValue(mesh, out var data) ? data : new Shape();
            string key = group.id + "-" + name;
            row.key = key;
            row.label = mesh.name;
            row.vertices = mesh.vertexCount;
            row.indexSize = mesh.indexFormat == IndexFormat.UInt16 ? 2 : 4;
            row.counts = Enumerable.Range(0,mesh.subMeshCount).Select(i => (int)mesh.GetIndexCount(i)).ToArray();
            row.strides = Enumerable.Range(0,mesh.vertexBufferCount).Select(mesh.GetVertexBufferStride).ToArray();
            row.attributes = mesh.GetVertexAttributes().Select(v => new Attribute(mesh,v)).ToArray();
            row.materials = paints.Select(m => new Finish(m)).ToArray();
            row.center = V(mesh.bounds.center);
            row.extents = V(mesh.bounds.extents);
            Require(paints.Length == mesh.subMeshCount && mesh.vertexCount > 0, key+" slots");
            int first=0;
            for (int i=0; i<row.counts.Length; i++)
            {
                var sub = mesh.GetSubMesh(i);
                Require(sub.topology == MeshTopology.Triangles && sub.baseVertex == 0 &&
                    sub.indexStart == first && sub.indexCount > 0 && sub.indexCount%3 == 0, key+" topology");
                first += sub.indexCount;
            }
            keys.Add(mesh,key);
            group.shapes.Add(row);
            var original = Bytes(mesh);
            var rest = original;
            // Keep one unseated master. The game is still responsible for
            // fitting piers to rail clearances before tracing the river.
            if (row.fits.Count != 0)
            {
                var source = Object.Instantiate(mesh);
                var p = source.vertices;
                var n = source.normals;
                foreach (var fit in row.fits)
                {
                    Array.Copy(fit.points,0,p,fit.start,fit.count);
                    Array.Copy(fit.normals,0,n,fit.start,fit.count);
                }
                source.vertices=p;
                source.normals=n;
                rest = Bytes(source);
                File.WriteAllBytes(Path.Combine(destination,key+".seated"),original);
            }
            File.WriteAllBytes(Path.Combine(destination,key+".mesh"),rest);
            if (input.Length > 0) Reopen(mesh,row,original,rest);
        }

        static void Reopen(Mesh baseline, Shape row, byte[] expected, byte[] rest)
        {
            string key=row.key;
            byte[] candidate = File.ReadAllBytes(Path.Combine(input,key+".mesh"));
            bool edit = !candidate.AsSpan().SequenceEqual(rest);
            Require(candidate.Length==rest.Length && edit==permitted.Contains(key), key+" unexpected change");
            var copy = new Mesh{name=baseline.name};
            copy.SetVertexBufferParams(row.vertices,baseline.GetVertexAttributes());
            int offset = 0;
            for (int i=0; i<row.strides.Length; i++)
            {
                int bytes = row.vertices*row.strides[i];
                copy.SetVertexBufferData(candidate,offset,0,bytes,i);
                offset += bytes;
            }
            Require(candidate.AsSpan(offset).SequenceEqual(rest.AsSpan(offset)),key+" indices changed");
            if (edit)
            {
                int stride = row.strides.Single();
                for (int i=0; i<row.vertices; i++)
                {
                    int start=i*stride;
                    Require(candidate.AsSpan(start+24,stride-24).SequenceEqual(rest.AsSpan(start+24,stride-24)),
                        key+" shader attributes changed");
                    if (!candidate.AsSpan(start+12,12).SequenceEqual(rest.AsSpan(start+12,12)))
                    {
                        var n=new Vector3(BitConverter.ToSingle(candidate,start+12),
                            BitConverter.ToSingle(candidate,start+16),BitConverter.ToSingle(candidate,start+20));
                        Require(Mathf.Abs(n.sqrMagnitude-1)<.002f,key+" invalid normal");
                    }
                }
            }
            copy.SetIndexBufferParams(row.counts.Sum(),baseline.indexFormat);
            copy.SetIndexBufferData(candidate,offset,0,candidate.Length-offset);
            copy.subMeshCount = baseline.subMeshCount;
            for (int i=0; i<copy.subMeshCount; i++)
                copy.SetSubMesh(i,baseline.GetSubMesh(i),MeshUpdateFlags.DontRecalculateBounds);
            copy.bounds=baseline.bounds;
            Require(Bytes(copy).AsSpan().SequenceEqual(candidate), key+" native import");
            if (row.fits.Count != 0)
            {
                var p = copy.vertices;
                var n = copy.normals;
                foreach (var fit in row.fits)
                {
                    // Call the real inverse-scale implementation a second time.
                    ValleyMesh.ProbeSeat(p,n,fit.start,fit.count,fit.scale,fit.offset,fit.lower);
                }
                copy.vertices=p;
                copy.normals=n;
            }
            Require(edit || Bytes(copy).AsSpan().SequenceEqual(expected), key+" seated bytes");
            if (edit)
            {
                changed.Add(key);
                var actual = copy.vertices;
                var swept = baseline.bounds;
                swept.Expand(.0001f);
                var original = baseline.vertices;
                for (int i=0; i<actual.Length; i++)
                    Require(actual[i].Equals(original[i]) || swept.Contains(actual[i]), key+" vertex outside approved bounds");
                var triangles=baseline.triangles;
                for (int i=0; i<triangles.Length; i+=3)
                {
                    int a=triangles[i], b=triangles[i+1], c=triangles[i+2];
                    if (actual[a].Equals(original[a]) && actual[b].Equals(original[b]) &&
                        actual[c].Equals(original[c])) continue;
                    var cross=Vector3.Cross(actual[b]-actual[a],actual[c]-actual[a]);
                    Require(cross.sqrMagnitude>0 && float.IsFinite(cross.sqrMagnitude),key+" collapsed triangle");
                }
            }
            pending.Add(key,copy);
        }

        static void NativeHandoff()
        {
            const string folder="Assets/Editor/GeneratedHandoff";
            if (!reopen)
            {
                Require(!Directory.Exists(folder) && !File.Exists(folder+".meta"),"occupied destination");
                var labels=pending.ToDictionary(p=>p.Key,p=>p.Value.name);
                AssetDatabase.CreateFolder("Assets/Editor","GeneratedHandoff");
                AssetDatabase.StartAssetEditing();
                try
                {
                    foreach (var pair in pending)
                        AssetDatabase.CreateAsset(pair.Value,folder+"/"+pair.Key+".asset");
                }
                finally { AssetDatabase.StopAssetEditing(); }
                // CreateAsset adopts the filename. Restore builder labels,
                // including duplicate labels at different physical pivots.
                foreach (var pair in pending)
                {
                    pair.Value.name=labels[pair.Key];
                    EditorUtility.SetDirty(pair.Value);
                }
                AssetDatabase.SaveAssets();
                Debug.Log("GENERATED NATIVE "+pending.Count);
                return;
            }
            int instances=0;
            foreach (var pair in pending)
            {
                var mesh=pair.Value;
                string path=folder+"/"+pair.Key+".asset";
                var data=Bytes(mesh);
                var attrs=mesh.GetVertexAttributes();
                var bounds=mesh.bounds;
                var format=mesh.indexFormat;
                var parts=Enumerable.Range(0,mesh.subMeshCount).Select(mesh.GetSubMesh).ToArray();
                var check=AssetDatabase.LoadAssetAtPath<Mesh>(path);
                Require(check && check!=mesh && check.name==mesh.name,pair.Key+" imported identity");
                Require(check.bounds.Equals(bounds),pair.Key+" imported bounds");
                Require(check.indexFormat==format && check.GetVertexAttributes().SequenceEqual(attrs) &&
                    check.subMeshCount==parts.Length,pair.Key+" imported layout");
                Require(Bytes(check).AsSpan().SequenceEqual(data),pair.Key+" native bytes");
                for (int i=0; i<parts.Length; i++)
                    Require(check.GetSubMesh(i).Equals(parts[i]),pair.Key+" submesh readback "+i);
                foreach (var filter in bindings[pair.Key])
                {
                    var renderer=filter.GetComponent<MeshRenderer>();
                    var palette=renderer.sharedMaterials;
                    var pose=filter.transform.localToWorldMatrix;
                    filter.sharedMesh=check;
                    Require(filter.sharedMesh==check && palette.Length==check.subMeshCount &&
                        renderer.sharedMaterials.SequenceEqual(palette) && pose.Equals(filter.transform.localToWorldMatrix),
                        pair.Key+" renderer binding");
                    instances++;
                }
                if (footings.TryGetValue(pair.Key,out var support))
                {
                    float station=pair.Key.EndsWith("-Bypass",StringComparison.Ordinal) ? RidgeMap.Reference.BypassZ : 0;
                    var banks=new RiverBanks();
                    banks.Take(check.vertices.ToList(),check.triangles.ToList(),station);
                    Require(banks.ProbeMatches(new RiverBanks().WithFootings(support,station)),pair.Key+" waterline");
                }
            }
            Debug.Log("GENERATED BINDINGS "+instances+" SHORE "+footings.Count);
            Debug.Log("GENERATED REOPEN "+pending.Count);
        }

        static Transform Anchor(string label, Vector3 point=default)
        {
            var node=new GameObject(label).transform;
            node.SetParent(root,false);
            node.localPosition=point;
            return node;
        }

        static Transform Draw(string label, Mesh mesh, Material material, Vector3 point=default)
        {
            var node = Anchor(label,point);
            node.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
            node.gameObject.AddComponent<MeshRenderer>().sharedMaterial=material;
            Save(mesh,new[]{material},label);
            return node;
        }

        static Transform Draw(string label, ValleyMesh tile, Vector3 point=default, Material? material=null)
        {
            var node = Draw(label,tile.Bake(label),material??works,point);
            if (group.id=="Bridge" && label!="Sills") footings.Add(group.id+"-"+label,tile);
            tile.PlaceChildren(node,material??works);
            return node;
        }

        static void Visit(Transform current, int parent)
        {
            var q=current.localRotation;
            var node=new Node{label=current.name, parent=parent, p=V(current.localPosition),
                q=new[]{q.x,q.y,q.z,q.w}, s=V(current.localScale), layer=current.gameObject.layer,
                active=current.gameObject.activeSelf};
            if (stands.TryGetValue(current,out var plants)) node.stands=plants;
            var lod=current.GetComponent<LODGroup>();
            if (lod) node.thresholds=lod.GetLODs().Select(level=>level.screenRelativeTransitionHeight).ToArray();
            var filter=current.GetComponent<MeshFilter>();
            var renderer=current.GetComponent<Renderer>();
            var mesh=filter ? filter.sharedMesh : (renderer as SkinnedMeshRenderer)?.sharedMesh;
            if (renderer)
            {
                node.shadows=renderer.shadowCastingMode.ToString();
                if (renderer.sharedMaterial) node.material=renderer.sharedMaterial.name;
            }
            if (mesh)
            {
                if (baked.ContainsKey(mesh!) && !keys.ContainsKey(mesh!))
                {
                    Require(renderer!=null,current.name+" renderer");
                    Save(mesh!,renderer!.sharedMaterials,group.shapes.Count.ToString("D2"));
                }
                if (keys.TryGetValue(mesh!,out var key))
                {
                    node.binding=key;
                    if (!bindings.TryGetValue(key,out var targets)) bindings.Add(key,targets=new());
                    targets.Add(filter!);
                }
                else node.mesh=mesh!.name;
            }
            int index=group.nodes.Count;
            group.nodes.Add(node);
            foreach (Transform child in current) Visit(child,index);
        }

        static void Collect(string id, Action build)
        {
            group=new Group{id=id};
            root=new GameObject(id).transform;
            root.gameObject.SetActive(false);
            baked.Clear();
            builders.Clear();
            keys.Clear();
            stands.Clear();
            build();
            Visit(root,-1);
            Require(baked.Keys.All(m=>keys.ContainsKey(m)),id+" unbound baked mesh");
            File.WriteAllText(Path.Combine(destination,id+".json"),JsonUtility.ToJson(group));
            Debug.Log($"GENERATED {id} {group.shapes.Count} meshes {group.nodes.Count} nodes");
        }

        static void Lab()
        {
            var template=Resources.Load<Material>("RiverLit");
            var lab=new DuelModels(template);
            foreach (Side side in new[]{Side.Custodians,Side.FarShore})
            foreach (Hull kind in new[]{Hull.Base,Hull.Patrol,Hull.Heavy})
            {
                var go=lab.Create(root,side,kind);
                var mesh=go.GetComponent<MeshFilter>().sharedMesh;
                Save(mesh,go.GetComponent<MeshRenderer>().sharedMaterials,side+"-"+kind);
            }
            var quad=GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.transform.SetParent(root,false);
            quad.transform.rotation=Quaternion.Euler(90,0,0);
            var deck=new Material(template){name="Command surface"};
            deck.SetFloat("_Metallic",.04f);
            deck.SetFloat("_Smoothness",.15f);
            quad.GetComponent<MeshRenderer>().sharedMaterial=deck;
            Save(quad.GetComponent<MeshFilter>().sharedMesh,new[]{deck},"Deck");
        }

        static void Rescue()
        {
            var paint=WalkerFactory.Paint(false);
            for (int i=0; i<=2; i++) Draw("Lark-LOD"+i,WalkerFactory.Make(i),paint);
            var carrier=WalkerFactory.Paint(false);
            carrier.SetVector("_StripeTint",new Vector4(.045f,.19f,.62f,0));
            var seat=Draw("Carrier",WalkerFactory.MakeCarrier(),carrier);
            var socket=Anchor("TerminalSeat");
            socket.SetParent(seat,false);
            socket.localPosition=WalkerFactory.AprilSeat;
        }

        static void Bridge()
        {
            Draw("Rescue",ValleyWorks.Foundations(false));
            foreach (bool free in new[]{false,true})
            {
                var bypass=new ValleyMesh();
                string prefix=free ? "Free" : "Ridge";
                Draw(prefix+"-Primary",ValleyWorks.Foundations(true,bypass,free));
                Draw(prefix+"-Bypass",bypass,Vector3.forward*RidgeMap.Reference.BypassZ);
            }
            Draw("Sills",ValleyWorks.FieldSills());
        }

        static void Sections()
        {
            for (int i=0; i<ValleyCollapse.Sections; i++)
            {
                var p=ValleyCollapse.Center(i);
                Draw("Flush-"+i, ValleyWorks.Span(i,false,true),p);
                Draw("Rescue-"+i, ValleyWorks.Span(i,false),p);
                Draw("North-"+i, ValleyWorks.Span(i,true),p+Vector3.forward*RidgeMap.Reference.BypassZ);
            }
            Draw("Interlock",ValleyWorks.Barricades());
            Draw("Stubs",ValleyCollapse.Stubs());
            _ = new ValleyDebris(root,works,new List<Object>());
        }

        static void Relay()
        {
            var station=new Vector3(32,0,-7);
            var panes=new ValleyMesh();
            Draw("Rescue",ValleyWorks.Relay(),station);
            var office=Draw("Ridge",ValleyWorks.Relay(panes),station);
            var band=Draw("Windows",panes,default,RidgeGlass.Clear);
            band.SetParent(office,false);
            RidgeGlass.Finish(band);
            Draw("Aerial",ValleyWorks.Aerial(),station+Vector3.up*4.73f);
            Draw("Halo",ValleyWorks.Halo(),station);
        }

        public static void Extract()
        {
            destination=Environment.GetEnvironmentVariable("CROSSING_SHAPES_OUT") ?? throw new IOException("No output");
            input=Environment.GetEnvironmentVariable("CROSSING_SHAPES_IN") ?? "";
            reopen=Environment.GetEnvironmentVariable("CROSSING_SHAPES_REOPEN")=="1";
            foreach (string key in (Environment.GetEnvironmentVariable("CROSSING_SHAPES_EDIT") ?? "")
                .Split(new[]{','},StringSplitOptions.RemoveEmptyEntries)) permitted.Add(key);
            Material Surface(string label, int kind)
            {
                var material=new Material(Resources.Load<Shader>("Valley/ValleySurface")){name=label};
                material.SetFloat("_Surface",kind);
                material.SetFloat("_FlushDeck",1);
                return material;
            }
            works=Surface("Field works",2);
            leaf=Surface("Wind breaks",3);
            stone=Surface("Basalt",1);
            Collect("Lab",Lab);
            Collect("Walkers",Rescue);
            Collect("Bridge",Bridge);
            Collect("Sections",Sections);
            Collect("Relay",Relay);
            Collect("Fixtures",()=>{
                Draw("LoadingSlab",RidgeIndustry.ProbeSlab(),Resources.Load<Material>("Valley/RidgeWorks"));
                Draw("Reflector",ProbeMarker(),default,stone);
            });
            Collect("Access",()=>RidgeWaterfront.Build(root,works,leaf));
            Collect("Verge",()=>RidgeVerge.Build(root,works,leaf,stone));
            Collect("Homes",()=>{
                RidgeSettlements.HomeWard(root,works,leaf,Side.Custodians,0,Vector3.zero,RidgeMap.Reference);
                RidgeSettlements.HomeWard(root,works,leaf,Side.FarShore,1,Vector3.zero,RidgeMap.Reference);
            });
            Collect("Quays",()=>RidgeSettlements.Build(root,works,leaf,new RidgePlanting(leaf,0)));
            Collect("East",()=>RidgeEast.Build(root,works,leaf,stone,new RidgePlanting(leaf,0)));
            Collect("West",()=>RidgeWest.Build(root,works,leaf,stone));
            Require(changed.SetEquals(permitted),"declared edit missing");
            if (input.Length>0) NativeHandoff();
            Debug.Log("GENERATED PASS edited="+changed.Count);
        }

        static ValleyMesh ProbeMarker()
        {
            var Rock=new ValleyMesh();
            var marker=Vector3.zero;
            Vector3 Up(float v) => Vector3.up*v;
            // PROBE_MARKER
            return Rock;
        }
    }
}
