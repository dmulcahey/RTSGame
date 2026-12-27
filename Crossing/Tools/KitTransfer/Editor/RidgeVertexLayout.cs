#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing.Editor
{
    // All sources are evaluated per triangle corner before the importer creates
    // a single, interleaved vertex buffer. UV destinations belong to the shader.
    internal sealed class RidgeVertexLayout
    {
        internal sealed class Field
        {
            internal readonly string Name;
            internal readonly VertexAttributeDescriptor Descriptor;
            internal Field(string name, VertexAttribute attribute, int width = 4,
                VertexAttributeFormat format = VertexAttributeFormat.Float32)
            {
                Name = name;
                Descriptor = new VertexAttributeDescriptor(attribute, format, width);
            }

            internal int Bytes => Descriptor.dimension * (Descriptor.format==VertexAttributeFormat.UNorm8 ? 1 : 4);
            private int Channel => (int)Descriptor.attribute - (int)VertexAttribute.TexCoord0;
            internal void Write(Mesh mesh, List<Vector4> corners) => mesh.SetUVs(Channel,corners);
            internal List<Vector4> Read(Mesh mesh)
            {
                var data = new List<Vector4>(mesh.vertexCount);
                mesh.GetUVs(Channel,data);
                if (data.Count != mesh.vertexCount || data.Any(v => !float.IsFinite(v.sqrMagnitude)))
                    throw new InvalidDataException(mesh.name+" missing or invalid "+Name);
                return data;
            }
        }

        // WalkerPose.WalkerVertex. The three channels carry rigid link + tier,
        // material response and wear + treatment + local treatment coordinates.
        internal static readonly Field Joint = new("joint",VertexAttribute.TexCoord0);
        internal static readonly Field Surface = new("surface",VertexAttribute.TexCoord1);
        internal static readonly Field Detail = new("detail",VertexAttribute.TexCoord2);
        internal static readonly RidgeVertexLayout Walker = new(
            new Field("positionOS",VertexAttribute.Position,3), new Field("normalOS",VertexAttribute.Normal,3),
            new Field("albedo",VertexAttribute.Color), Joint, Surface, Detail);

        // Cutwater hull and glazing. FBX transports the four measured distances
        // in two float2 layers. Neither layer is an artist texture unwrap.
        private static readonly Field Near = new("PlateNear",VertexAttribute.TexCoord0,2);
        private static readonly Field Far = new("PlateFar",VertexAttribute.TexCoord1,2);
        internal static readonly Field Edges = new("edges",VertexAttribute.TexCoord0);
        internal static readonly RidgeVertexLayout Cutwater = new(
            new Field("local",VertexAttribute.Position,3), new Field("normal",VertexAttribute.Normal,3),
            new Field("color",VertexAttribute.Color,4,VertexAttributeFormat.UNorm8), Edges);

        internal static List<Vector4> PlateDistances(Mesh mesh)
        {
            if (mesh.vertexAttributeCount != 4 || !mesh.HasVertexAttribute(VertexAttribute.Position) ||
                !mesh.HasVertexAttribute(VertexAttribute.Normal))
                throw new InvalidDataException(mesh.name+" unexpected FBX streams");
            foreach (var field in new[] {Near,Far})
            {
                var d = field.Descriptor;
                if (!mesh.HasVertexAttribute(d.attribute) || mesh.GetVertexAttributeDimension(d.attribute)!=d.dimension ||
                    mesh.GetVertexAttributeFormat(d.attribute)!=d.format)
                    throw new InvalidDataException(mesh.name+" missing or truncated "+field.Name);
            }
            var near = Near.Read(mesh);
            var far = Far.Read(mesh);
            for (int i = 0; i < near.Count; i++)
                near[i] = new Vector4(near[i].x,near[i].y,far[i].x,far[i].y);
            return near;
        }

        private readonly Field[] fields;
        internal int Stride { get; }
        private RidgeVertexLayout(params Field[] fields)
        {
            this.fields = fields;
            Stride = fields.Sum(field => field.Bytes);
        }

        // Inspect the consumed input struct, never the vertex-to-fragment varyings.
        internal void CheckReader(string path, string input, bool glass = false)
        {
            var text = Regex.Replace(File.ReadAllText(path),@"/\*(?s:.*?)\*/|//[^\r\n]*","");
            var body = Regex.Match(text,@"\bstruct\s+"+input+@"\s*\{([^}]*)\}").Groups[1].Value;
            var declarations = Regex.Matches(body,@"\b(\w+)\s+(\w+)\s*:\s*(\w+)\s*;");
            // The indirect plant variant declares a system value inline.
            // The runtime supplies it. It consumes no native mesh channel.
            // Other semantics, a second ID or a different ID type must still
            // fail alongside missing, duplicate or truncated vertex data.
            int instances = declarations.Cast<Match>().Count(m =>
                m.Groups[1].Value=="uint" && m.Groups[3].Value=="SV_InstanceID");
            if (instances>1 || declarations.Count!=fields.Length+instances ||
                declarations.Cast<Match>().Select(m => m.Groups[2].Value).Distinct().Count()!=declarations.Count)
                throw new InvalidDataException(path+" changed "+input+" inputs");
            foreach (var field in fields)
            {
                var d = field.Descriptor;
                string name = field.Name, type = "float"+d.dimension;
                if (glass && d.attribute==VertexAttribute.Position) name = "position";
                if (glass && d.attribute==VertexAttribute.Color) { name = "coating"; type = "half4"; }
                string semantic = d.attribute.ToString().ToUpperInvariant();
                if (!declarations.Cast<Match>().Any(m => m.Groups[1].Value==type && m.Groups[2].Value==name &&
                    m.Groups[3].Value==semantic))
                    throw new InvalidDataException($"{path} expected {input}.{name} {type} {semantic}");
            }
        }

        internal void CheckNative(Mesh mesh)
        {
            var attributes = mesh.GetVertexAttributes();
            if (mesh.vertexBufferCount!=1 || attributes.Length!=fields.Length)
                throw new InvalidDataException(mesh.name+" unexpected vertex streams");
            int offset = 0;
            for (int i = 0; i < fields.Length; i++)
            {
                var d = fields[i].Descriptor;
                if (!attributes[i].Equals(d) || mesh.GetVertexAttributeOffset(d.attribute)!=offset)
                    throw new InvalidDataException($"{mesh.name} expected {fields[i].Name} {d} at {offset}, got {attributes[i]}");
                offset += fields[i].Bytes;
            }
            if (mesh.GetVertexBufferStride(0)!=Stride)
                throw new InvalidDataException(mesh.name+" unexpected vertex stride");
        }

        internal static bool Same(Mesh a, Mesh b)
        {
            if (a.name!=b.name || a.indexFormat!=b.indexFormat || !a.bounds.Equals(b.bounds) ||
                a.subMeshCount!=1 || b.subMeshCount!=1 || a.GetTopology(0)!=b.GetTopology(0) ||
                a.GetIndexStart(0)!=b.GetIndexStart(0) || a.GetIndexCount(0)!=b.GetIndexCount(0) ||
                a.GetBaseVertex(0)!=b.GetBaseVertex(0) || !a.GetVertexAttributes().SequenceEqual(b.GetVertexAttributes())) return false;
            using var left = Mesh.AcquireReadOnlyMeshData(a);
            using var right = Mesh.AcquireReadOnlyMeshData(b);
            return left[0].GetVertexData<byte>().ToArray().SequenceEqual(right[0].GetVertexData<byte>().ToArray()) &&
                   left[0].GetIndexData<byte>().ToArray().SequenceEqual(right[0].GetIndexData<byte>().ToArray());
        }
    }
}
#endif
