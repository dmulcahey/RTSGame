#nullable enable
using System;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class ValleyMesh
    {
        // The regular builder still owns its streams for cuts, placements and waterline queries.
        // This candidate changes only the final conversion of completed, nonempty terrain batches.
        [StructLayout(LayoutKind.Sequential)]
        private struct SurfaceVertex
        {
            public Vector3 Position, Normal;
            public Color32 Paint;
            public Vector4 Edges;
        }

        private static readonly VertexAttributeDescriptor[] TerrainLayout =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Color, VertexAttributeFormat.UNorm8, 4),
            new(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4)
        };

        private void Prepare(Mesh.MeshData data)
        {
            int count = positions.Count;
            if (count == 0 || indices.Count == 0 || indices.Count % 3 != 0 ||
                normals.Count != count || paints.Count != count || edgeDistances.Count != count)
                throw new InvalidOperationException("Incomplete terrain mesh.");

            data.SetVertexBufferParams(count, TerrainLayout);
            data.SetIndexBufferParams(indices.Count,
                count > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16);
        }

        // Check the full signed index before any narrowing conversion.
        private int Index(int at)
        {
            int index = indices[at];
            if ((uint)index >= (uint)positions.Count)
                throw new InvalidOperationException($"Invalid terrain vertex {index} at index {at}.");
            return index;
        }

        private void WriteTerrain(Mesh.MeshData data)
        {
            var vertices = data.GetVertexData<SurfaceVertex>();
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = new SurfaceVertex
                {
                    Position = positions[i], Normal = normals[i], Paint = paints[i], Edges = edgeDistances[i]
                };

            if (data.indexFormat == IndexFormat.UInt32)
            {
                var dst = data.GetIndexData<int>();
                for (int i = 0; i < dst.Length; i++) dst[i] = Index(i);
            }
            else
            {
                var dst = data.GetIndexData<ushort>();
                for (int i = 0; i < dst.Length; i++) dst[i] = (ushort)Index(i);
            }
        }

        // Each scheduled item owns exactly one destination. No overlapping writes, pinned
        // managed arrays or disabled safety checks. The staging cost is part of this comparison.
        private struct PackTiles : IJobParallelFor
        {
            public Mesh.MeshDataArray Output;
            [ReadOnly] public NativeArray<Vector2Int> Starts;
            [ReadOnly] public NativeArray<Vector3> Positions, Normals;
            [ReadOnly] public NativeArray<Color32> Colors;
            [ReadOnly] public NativeArray<Vector4> Edges;
            [ReadOnly] public NativeArray<int> Indices;

            public void Execute(int i)
            {
                var tile = Output[i];
                var start = Starts[i];
                var vertices = tile.GetVertexData<SurfaceVertex>();
                for (int j = 0; j < vertices.Length; j++)
                {
                    int k = start.x + j;
                    vertices[j] = new SurfaceVertex
                    {
                        Position = Positions[k], Normal = Normals[k], Paint = Colors[k], Edges = Edges[k]
                    };
                }
                if (tile.indexFormat == IndexFormat.UInt32)
                {
                    var dst = tile.GetIndexData<int>();
                    for (int j = 0; j < dst.Length; j++) dst[j] = Indices[start.y + j];
                }
                else
                {
                    var dst = tile.GetIndexData<ushort>();
                    for (int j = 0; j < dst.Length; j++) dst[j] = (ushort)Indices[start.y + j];
                }
            }
        }

        private static void WriteScheduled(Mesh.MeshDataArray data,
            (ValleyMesh source, string label, bool keepReadable)[] batch)
        {
            int vc = 0, ic = 0;
            checked
            {
                foreach (var item in batch) { vc += item.source.positions.Count; ic += item.source.indices.Count; }
            }
            const Allocator temp = Allocator.TempJob;
            const NativeArrayOptions raw = NativeArrayOptions.UninitializedMemory;
            using var offsets = new NativeArray<Vector2Int>(batch.Length, temp, raw);
            using var p = new NativeArray<Vector3>(vc, temp, raw);
            using var n = new NativeArray<Vector3>(vc, temp, raw);
            using var c = new NativeArray<Color32>(vc, temp, raw);
            using var e = new NativeArray<Vector4>(vc, temp, raw);
            using var t = new NativeArray<int>(ic, temp, raw);
            var job = new PackTiles
            {
                Output = data, Starts = offsets, Positions = p, Normals = n, Colors = c, Edges = e, Indices = t
            };
            int v = 0, ix = 0;
            for (int i = 0; i < batch.Length; i++)
            {
                var source = batch[i].source;
                job.Starts[i] = new Vector2Int(v, ix);
                for (int j = 0; j < source.positions.Count; j++, v++)
                {
                    job.Positions[v] = source.positions[j];
                    job.Normals[v] = source.normals[j];
                    job.Colors[v] = source.paints[j];
                    job.Edges[v] = source.edgeDistances[j];
                }
                for (int j = 0; j < source.indices.Count; j++) job.Indices[ix++] = source.Index(j);
            }
            job.Schedule(batch.Length, 1).Complete();
        }

        internal static Mesh[] BakeWritable(bool jobs, params (ValleyMesh source, string label, bool keepReadable)[] batch)
        {
            if (batch.Length == 0) return Array.Empty<Mesh>();
            var output = new Mesh[batch.Length];
            var data = Mesh.AllocateWritableMeshData(batch.Length);
            bool applied = false;
            try
            {
                for (int i = 0; i < batch.Length; i++) batch[i].source.Prepare(data[i]);
                if (jobs) WriteScheduled(data, batch);
                else for (int i = 0; i < batch.Length; i++) batch[i].source.WriteTerrain(data[i]);
                for (int i = 0; i < batch.Length; i++)
                {
                    var tile = data[i];
                    tile.subMeshCount = 1;
                    tile.SetSubMesh(0, new SubMeshDescriptor(0, batch[i].source.indices.Count));
                }
                for (int i = 0; i < batch.Length; i++) output[i] = new Mesh { name = batch[i].label };
                Mesh.ApplyAndDisposeWritableMeshData(data, output);
                applied = true;
                for (int i = 0; i < batch.Length; i++)
                {
                    var mesh = output[i];
                    if (batch[i].source.SmoothSharedVertices) mesh.RecalculateNormals();
                    mesh.RecalculateBounds();
                    mesh.UploadMeshData(!batch[i].keepReadable);
                }
                return output;
            }
            catch
            {
                if (!applied) data.Dispose();
                foreach (var mesh in output)
                {
                    if (mesh == null) continue;
#if UNITY_EDITOR
                    if (!Application.isPlaying) { UnityEngine.Object.DestroyImmediate(mesh); continue; }
#endif
                    UnityEngine.Object.Destroy(mesh);
                }
                throw;
            }
        }
    }
}
