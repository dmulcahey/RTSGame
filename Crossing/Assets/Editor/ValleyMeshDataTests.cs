#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing.Editor
{
    public sealed class ValleyMeshDataTests
    {
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        // Match the engine's actual buffer bytes, including the packed color and all four
        // components of UV0. Attribute presence alone would miss a changed format or stride.
        private static long Compare(Mesh a, Mesh b)
        {
            string label = a.name;
            Check(a.isReadable && b.isReadable && label == b.name, label + " ownership");
            Check(a.vertexCount == b.vertexCount && a.vertexBufferCount == 1 && b.vertexBufferCount == 1 &&
                  a.GetVertexBufferStride(0) == b.GetVertexBufferStride(0) &&
                  a.GetVertexAttributes().SequenceEqual(b.GetVertexAttributes()) &&
                  a.indexFormat == b.indexFormat, label + " layout");
            Check(a.subMeshCount == 1 && b.subMeshCount == 1 && a.bounds.Equals(b.bounds),
                $"{label} bounds {a.bounds} vs {b.bounds}");
            var x = a.GetSubMesh(0);
            var y = b.GetSubMesh(0);
            Check(x.indexStart == y.indexStart && x.indexCount == y.indexCount && x.topology == y.topology &&
                  x.firstVertex == y.firstVertex && x.vertexCount == y.vertexCount &&
                  x.baseVertex == y.baseVertex && x.bounds.Equals(y.bounds), $"{label} submesh {x} vs {y}");
            using var original = Mesh.AcquireReadOnlyMeshData(a);
            using var candidate = Mesh.AcquireReadOnlyMeshData(b);
            var left = original[0].GetVertexData<byte>();
            var right = candidate[0].GetVertexData<byte>();
            Check(left.Length == right.Length && left.Length == a.vertexCount * 44, label + " vertex size");
            for (int i = 0; i < left.Length; i++)
                if (left[i] != right[i]) throw new InvalidOperationException($"{label} vertex byte {i}");
            var li = original[0].GetIndexData<byte>();
            var ri = candidate[0].GetIndexData<byte>();
            Check(li.Length == ri.Length && li.Length == x.indexCount * (a.indexFormat == IndexFormat.UInt16 ? 2 : 4),
                label + " index size");
            for (int i = 0; i < li.Length; i++)
                if (li[i] != ri[i]) throw new InvalidOperationException($"{label} index byte {i}");
            return left.Length + li.Length;
        }

        private static int Ground(Mesh original, Mesh candidate)
        {
            var owner = new GameObject("Terrain picker");
            try
            {
                var collider = owner.AddComponent<MeshCollider>();
                Bounds bounds = original.bounds;
                int hits = 0;
                var expected = new List<(Ray ray, RaycastHit hit)>();
                collider.sharedMesh = original;
                for (int i = 1; i <= 5; i++)
                for (int j = 1; j <= 5; j++)
                {
                    var ray = new Ray(new Vector3(bounds.min.x + i * .153f * bounds.size.x, bounds.max.y + 5,
                        bounds.min.z + j * .167f * bounds.size.z), Vector3.down);
                    if (collider.Raycast(ray, out var hit, bounds.size.y + 10)) expected.Add((ray,hit));
                }
                Check(expected.Count > 0, original.name + " no control hits");
                collider.sharedMesh = candidate;
                void CheckHits()
                {
                    foreach (var (ray, hit) in expected)
                    {
                        Check(collider.Raycast(ray, out var actual, bounds.size.y + 10) &&
                              actual.point.Equals(hit.point) && actual.normal.Equals(hit.normal) &&
                              actual.triangleIndex == hit.triangleIndex, original.name + " collider");
                        hits++;
                    }
                }
                CheckHits();
                // Probe discarding CPU data only after cooking. Production retains its current policy.
                candidate.UploadMeshData(true);
                CheckHits();
                return hits;
            }
            finally { Object.DestroyImmediate(owner); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void DistantHitsAndFullGradesKeepCommandPrecision()
        {
            // Basin overview ray through a level shelf. Rounding the product
            // first yields 9474 mm from exactly the same three binary32 inputs.
            static float Float(uint bits) => BitConverter.Int32BitsToSingle(unchecked((int)bits));
            float z = ValleyScene.RayCoordinate(Float(0xc3fe6604), Float(0x3f147c01), Float(0x445f62c7));
            Check(Mathf.RoundToInt(z * 1000) == 9473, "Distant ray changed the command coordinate");
            var map = RidgeMap.Generate(68231, false).WithFrontier(true,true).WithCoast().WithBights()
                .AtScale().WithSites(Array.Empty<RidgeSite>());
            float level = map.Terrace(RidgeMap.OuterGate * .001f, (RidgeMap.ShelfEntry + 1000) * .001f);
            foreach (float natural in new[] { 14.6f, 15.3f })
            {
                Check(ValleyTerrain.BlendHeight(natural,level,1) == level, "Full grade missed rated elevation");
                Check(ValleyTerrain.BlendHeight(natural,level,0) == natural, "Ungraded ground moved");
                Check(ValleyTerrain.BlendHeight(natural,level,.5f) == (float)(((double)level+natural)*.5),
                      "Interior grade lost precision");
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void WatershedBatchesPreserveTerrainAndPicking()
        {
            var map = RidgeMap.Generate(68231, false).WithFrontier(true,true).WithCoast().WithBights()
                .AtScale().WithSites(Array.Empty<RidgeSite>());
            foreach (bool jobs in new[] { false, true })
            foreach (bool north in new[] { false, true })
            {
                var pending = new List<(ValleyMesh source, string label, bool keepReadable)>(4);
                int count = 0, vertices = 0, indices = 0, batches = 0, hits = 0, discarded = 0;
                long bytes = 0, staging = 0, peakStaging = 0, peakBatch = 0;
                void Flush()
                {
                    if (pending.Count == 0) return;
                    var results = ValleyMesh.BakeWritable(jobs, pending.ToArray());
                    try
                    {
                        Check(results.Length == pending.Count, "Missing terrain tile");
                        long batchBytes = 0, batchStaging = 0;
                        batches++;
                        for (int i = 0; i < results.Length; i++)
                        {
                            var item = pending[i];
                            var control = item.source.Bake(item.label, true);
                            try
                            {
                                var actual = results[i];
                                batchBytes += Compare(control, actual);
                                if (jobs) batchStaging += control.vertexCount * 44L + control.GetIndexCount(0) * 4L + 8;
                                vertices += control.vertexCount;
                                indices += (int)control.GetIndexCount(0);
                                if (count++ == 0)
                                {
                                    hits = Ground(control, actual);
                                    if (!actual.isReadable) discarded++;
                                }
                            }
                            finally { Object.DestroyImmediate(control); }
                        }
                        bytes += batchBytes;
                        staging += batchStaging;
                        peakBatch = Math.Max(peakBatch, batchBytes);
                        peakStaging = Math.Max(peakStaging, batchStaging);
                    }
                    finally { foreach (var mesh in results) Object.DestroyImmediate(mesh); }
                    pending.Clear();
                }
                foreach (var tile in ValleyTerrain.Hinterland(!north, north, north ? map : null))
                {
                    pending.Add((tile.Stone, tile.Name, true));
                    if (pending.Count == 4) Flush();
                }
                Flush();
                Check(batches > 1 && hits > 0, "Missing terrain coverage");
                Debug.Log($"M13 watershed jobs={jobs} north={north} tiles={count} batches={batches} vertices={vertices} indices={indices} bytes={bytes} peakBatch={peakBatch} staging={staging} peakStaging={peakStaging} hits={hits} discarded={discarded}");
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SmoothedChannelAndDivideRetainNativeLayout()
        {
            var bed = RiverBanks.Bottom(true);
            var ridge = ValleyTerrain.Aprons(true);
            foreach (bool jobs in new[] { false, true })
            {
                var meshes = ValleyMesh.BakeWritable(jobs, (bed,"Bed",true), (ridge,"Divide",true), (bed,"Released",false));
                try
                {
                    var a = bed.Bake("Bed", true);
                    var b = ridge.Bake("Divide", true);
                    var c = bed.Bake("Released");
                    try
                    {
                        long bedBytes = Compare(a, meshes[0]);
                        long ridgeBytes = Compare(b, meshes[1]);
                        Check(a.indexFormat == IndexFormat.UInt16 && b.indexFormat == IndexFormat.UInt32,
                            "Expected narrow bed and wide divide");
                        Check(c.isReadable == meshes[2].isReadable && c.bounds.Equals(meshes[2].bounds) &&
                              c.vertexCount == meshes[2].vertexCount && c.GetIndexCount(0) == meshes[2].GetIndexCount(0),
                              "Released mesh differs");
                        Debug.Log($"M13 smooth jobs={jobs} bed={bedBytes} divide={ridgeBytes} readable={meshes[2].isReadable}");
                    }
                    finally { Object.DestroyImmediate(a); Object.DestroyImmediate(b); Object.DestroyImmediate(c); }
                }
                finally { foreach (var mesh in meshes) Object.DestroyImmediate(mesh); }
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SurveyRebuildReleasesEachGenerationAndReacquiresGround()
        {
            var map = RidgeMap.Generate(68231, false).WithFrontier(true,true).WithCoast().WithBights()
                .AtScale().WithSites(Array.Empty<RidgeSite>());
            const string name = "M18 survey tile";
            var original = ValleyTerrain.Hinterland(false, true, null).First().Stone.Bake(name, true);
            int hits = 0;
            try
            {
                foreach (bool jobs in new[] { false, true })
                foreach (var survey in new RidgeMap?[] { null, map, null })
                {
                    var tile = ValleyTerrain.Hinterland(false, true, survey).First().Stone;
                    var mesh = ValleyMesh.BakeWritable(jobs, (tile, name, true))[0];
                    try
                    {
                        if (survey == null)
                        {
                            Compare(original, mesh);
                            hits += Ground(original, mesh);
                        }
                        else mesh.UploadMeshData(true);
                    }
                    finally { Object.DestroyImmediate(mesh); }
                    Check(mesh == null && original.isReadable, "Earlier survey survived retirement or invalidated another owner");
                }
            }
            finally { Object.DestroyImmediate(original); }
            Check(hits > 0 && !Resources.FindObjectsOfTypeAll<Mesh>().Any(m => m.name == name), "Survey mesh leaked");
            Debug.Log($"M18 rebuild generations=6 hits={hits} leaked=0");
        }

        private static ValleyMesh Triangle(int last = 2)
        {
            var t = new ValleyMesh();
            t.Add(Vector3.zero, Vector3.up, new Color32(23,0,75,1), new Vector4(-4,.5f,3,-2));
            t.Add(Vector3.forward, Vector3.up, new Color32(255,1,0,2));
            t.Add(Vector3.right, Vector3.up, new Color32(0,255,160,255));
            t.Face(0,1,last);
            return t;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void RejectsInvalidIndicesWithoutPublishingPartialMeshes()
        {
            foreach (bool jobs in new[] { false, true })
            {
                var good = Triangle();
                Check(ValleyMesh.BakeWritable(jobs).Length == 0, "Unexpected empty batch outputs");
                foreach (var bad in new[] { Triangle(-1), Triangle(3), Triangle(65538), new ValleyMesh() })
                {
                    bool rejected = false;
                    try
                    {
                        var outputs = ValleyMesh.BakeWritable(jobs, (good,"M13 valid",true), (bad,"M13 invalid",true));
                        foreach (var mesh in outputs) Object.DestroyImmediate(mesh);
                    }
                    catch (InvalidOperationException e) when (e.Message.StartsWith("Invalid terrain vertex ") ||
                                                             e.Message == "Incomplete terrain mesh.") { rejected = true; }
                    Check(rejected && !Resources.FindObjectsOfTypeAll<Mesh>().Any(m => m.name.StartsWith("M13 ")),
                        "Invalid batch accepted or leaked an output");
                }
                var control = good.Bake("Retry", true);
                var actual = ValleyMesh.BakeWritable(jobs, (good,"Retry",true))[0];
                try
                {
                    Compare(control, actual);
                    actual.colors32 = new Color32[3];
                    bool detected = false;
                    try { Compare(control, actual); }
                    catch (InvalidOperationException e) when (e.Message.Contains("vertex byte")) { detected = true; }
                    Check(detected, "Byte comparison missed a changed paint");
                }
                finally { Object.DestroyImmediate(control); Object.DestroyImmediate(actual); }
            }
        }
    }
}
