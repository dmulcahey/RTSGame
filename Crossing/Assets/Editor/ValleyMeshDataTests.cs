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
            var map = RidgeMap.Generate(68231, false)
                .WithSites(Array.Empty<RidgeSite>());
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
            var map = RidgeMap.Generate(68231, false)
                .WithSites(Array.Empty<RidgeSite>());
            foreach (bool jobs in new[] { false, true })
            {
                var pending = new List<(ValleyMesh source, string label, bool keepReadable)>(4);
                int count = 0, vertices = 0, indices = 0, batches = 0, hits = 0, discarded = 0;
                int drowned=0,bays=0,contacts=0,returns=0;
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
                                // A side strip or a second, flat apron can
                                // cover a missing tidal bed. Use vertices
                                // already baked for the lifetime control.
                                float rear=(map.MainY-map.Bottom)*.001f;
                                if(!jobs && actual.bounds.min.z<rear+RidgeMap.TidalReach*.001f)
                                {
                                    float edge=map.LandMargin*.001f;
                                    foreach(var p in actual.vertices)
                                    {
                                        float r=Mathf.Abs(p.x);
                                        int side=p.x<0 ? 1 : 2;
                                        // Check the actual first terrain row outside both
                                        // public returns. The former detached apron dropped
                                        // to open seabed here, even on a high, dry headland.
                                        if(Mathf.Abs(p.z-rear+3)<.001f && r>edge+24 &&
                                            r<ValleyTerrain.FlankLimit(map)*.001f-16)
                                        {
                                            int x=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000);
                                            float h=map.Coast.Grade(x,map.Bottom)*.001f;
                                            if(h>0 && Mathf.Abs(p.y-h)<.5f)returns|=side;
                                        }
                                        if(p.z==-ValleyTerrain.DivideReach && r>.4f*edge &&
                                            r<.8f*edge && p.y<ValleyFall.Water)drowned|=side;
                                        if(r<.2f*edge || r>.8f*edge || p.z<rear-48 ||
                                            p.z>rear+RidgeMap.TidalReach*.001f || p.x%8!=0 || p.z%4!=0)continue;
                                        float grade=map.Terrace(p.x,p.z);
                                        if(Mathf.Abs(grade-p.y)>.0005f)
                                            throw new InvalidOperationException($"Tidal bed {p} expected {grade}.");
                                        if(p.z>rear && grade<ValleyFall.Water)bays|=side;
                                        if(p.z<rear)contacts|=side;
                                    }
                                }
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
                foreach (var tile in ValleyTerrain.Hinterland(map))
                {
                    pending.Add((tile.Stone, tile.Name, true));
                    if (pending.Count == 4) Flush();
                }
                Flush();
                Check(batches > 1 && hits > 0, "Missing terrain coverage");
                if(!jobs)Check(drowned==3 && contacts==3 && bays!=0 && returns==3,
                    $"Missing tidal terrain. Seaward {drowned}, contacts {contacts}, bays {bays}, returns {returns}.");
                Debug.Log($"M13 watershed jobs={jobs} tiles={count} batches={batches} vertices={vertices} indices={indices} bytes={bytes} peakBatch={peakBatch} staging={staging} peakStaging={peakStaging} hits={hits} discarded={discarded}");
            }
        }

        // Survey growth once left HighCity inside the playable lowlands.
        // Recheck both native tiers, the separate return and tree clearances
        // when the divide or HighCity changes. The two courts and the opening
        // below the arcade are independent landmarks in the authored master.
        // Probe the low and high natural beds without a camera or ground bake.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void SkylineFollowsPublicDivide()
        {
            var basin=new GameObject("Skyline placement control");
            var alloy=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                var sites=ValleyTerrain.Skylines(basin.transform,alloy,RiverMirror.Landscape,RiverMirror.Return);
                var groups=basin.GetComponentsInChildren<LODGroup>();
                Check(groups.Length>0,"No authored districts");
                var wide=RidgeMap.Generate(68231);
                var narrow=RidgeMap.Generate(68231,compact:true);
                foreach(var map in new[]{wide,narrow,wide})
                {
                    var footprints=sites.Place(map);
                    Check(footprints.Count==groups.Length,"Lost a district tree clearance");
                    float Ground(float x,float z,float natural,float reserve=100)
                    {
                        float woods=.5f,fines=.5f;
                        return footprints.Headland(x,z,natural,31,reserve,.5f,.5f,ref woods,ref fines);
                    }
                    bool west=false,east=false;
                    foreach(var group in groups)
                    {
                        var root=group.transform;
                        var level=group.GetLODs()[0].renderers.Single();
                        var native=level.GetComponent<MeshFilter>().sharedMesh.bounds;
                        float sign=Mathf.Sign(native.center.x);
                        if(sign<0)west=true; else east=true;
                        float inset=Mathf.Abs(native.center.x)-ValleyTerrain.EstuaryFlank/1000f;
                        float radius=sign*root.TransformPoint(native.center).x;
                        Check(Mathf.Abs(radius-ValleyTerrain.FlankLimit(map)/1000f-inset)<.001f &&
                              root.localScale==Vector3.one && root.localPosition.y==0 && root.localPosition.z==0 &&
                              group.size==native.size.y && group.localReferencePoint==native.center,
                              "District lost its authored scale, hill or LOD centre");
                        Rect site=Rect.MinMaxRect(level.bounds.min.x,level.bounds.min.z,
                                                  level.bounds.max.x,level.bounds.max.z);
                        Check(footprints.Any(r=>(r.min-site.min).sqrMagnitude<.000001f &&
                                                 (r.max-site.max).sqrMagnitude<.000001f),
                              "Tree clearance left on a previous survey");
                        float shift=root.localPosition.x;
                        var court=sign>0 ? new Vector3(706,65,41) : new Vector3(-683,59,39);
                        float x=court.x+shift;
                        float support=Ground(x,court.z,-20);
                        Check(support>court.y-5 && support<court.y &&
                              Ground(x-26*sign,court.z,120)<court.y-12,
                              "Unsupported skyline or buried lower court");
                        Check(Ground(x,court.z,7,0)==7 && Ground(0,court.z,7)==7,
                              "A skyline spur entered a service cut or survey");
                        if(sign>0) Check(Ground(548+shift,29,120)<30,
                            "Blocked the opening beneath the high walk");
                        var surfaces=root.GetComponentsInChildren<MeshRenderer>();
                        Check(surfaces.Count(r=>r.gameObject.layer==RiverMirror.Return)==1 &&
                              surfaces.Count(r=>r.gameObject.layer==RiverMirror.Landscape)==group.lodCount &&
                              surfaces.All(r=>sign*r.bounds.center.x-r.bounds.extents.x>map.Margin*.001f),
                              "Main or reflected skyline entered the map");
                    }
                    Check(west && east,"Lost a district bank");
                }
                var nativeMesh=groups[0].GetLODs()[0].renderers.Single().GetComponent<MeshFilter>().sharedMesh;
                var bad=Object.Instantiate(nativeMesh);
                try
                {
                    bool Refused(Bounds bounds)
                    {
                        bad.bounds=bounds;
                        try { new ValleyTerrain.SkylineFootprints().Add(wide,bad); }
                        catch(System.IO.InvalidDataException) { return true; }
                        return false;
                    }
                    Check(Refused(new Bounds(Vector3.zero,Vector3.one)),
                        "Accepted a skyline inside the authored basin");
                    bad.Clear();
                    bad.vertices=new[]{Vector3.zero,Vector3.right,Vector3.forward};
                    bad.triangles=new[]{0,1,2};
                    Check(Refused(nativeMesh.bounds),
                        "Accepted native skyline bounds with no terrace geometry");
                }
                finally { Object.DestroyImmediate(bad); }
            }
            finally { Object.DestroyImmediate(basin); Object.DestroyImmediate(alloy); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SmoothedChannelAndDivideRetainNativeLayout()
        {
            // This layout control needs an actual channel. A dry sill owns
            // no lower bed, so an empty mesh could not prove stream parity.
            var survey=RidgeMap.Generate(116658273,true,RidgeConfig.Standard.CoverCount);
            var bed=RiverBanks.Bottom(survey);
            Check(survey.SouthOutletHalf>0 && bed.HasFaces,"No open lower channel for the layout control.");
            // Keep a real counterexample beside the live stream. A stale
            // fixed gorge, bottom or inlet current must fail independently.
            var closed=RidgeMap.Generate(11,false,RidgeConfig.Standard.CoverCount);
            Check(closed.NorthOutletHalf==0 && closed.SouthOutletHalf==0 && closed.SoundSpine==0,
                $"{closed.Code} is no longer a two-sill control.");
            CheckMouth(closed);
            CheckFixedChannel(closed);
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
            var map = RidgeMap.Generate(68231, false)
                .WithSites(Array.Empty<RidgeSite>());
            const string name = "M18 survey tile";
            var other=RidgeMap.Generate(68231,true).WithSites(Array.Empty<RidgeSite>());
            var original = ValleyTerrain.Hinterland(map).First().Stone.Bake(name, true);
            int hits = 0;
            try
            {
                foreach (bool jobs in new[] { false, true })
                foreach (var survey in new[] { map, other, map })
                {
                    var tile = ValleyTerrain.Hinterland(survey).First().Stone;
                    var mesh = ValleyMesh.BakeWritable(jobs, (tile, name, true))[0];
                    try
                    {
                        if (ReferenceEquals(survey,map))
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

        private static void CheckInlandPage(ValleyMesh page)
        {
            Check(page.VertexCount>0 && page.VertexCount<=ushort.MaxValue &&
                page.IndexCount==page.VertexCount && page.IndexCount%3==0,
                $"Malformed inland page with {page.VertexCount} vertices and {page.IndexCount} indices.");
        }

        // Drive the real page writer across the last UInt16 triangle and the
        // first spill. Reconstruct every stream in draw order with no retained
        // page references or second copy of the full survey.
        private static void InlandPageTransfers()
        {
            const int limit=ushort.MaxValue, total=limit+6;
            int consumed=0,calls=0;
            static Vector3 Position(int i) => new Vector3(i/3*2+(i%3==2 ? 1 : 0),i/3%19,i%3==1 ? 1 : 0);
            static Vector3 Normal(int i) => i/3%2==0 ? Vector3.up : Vector3.back;
            static Color32 Paint(int i) => new Color32((byte)(i%251),(byte)(i%97),174,(byte)(i%239));
            static Vector4 Edges(int i) => new Vector4(i,-i,i+.5f,21);
            void Receive(ValleyMesh page)
            {
                CheckInlandPage(page);
                Check(consumed<total && page.VertexCount==Math.Min(limit,total-consumed),
                    $"Inland page {calls} split at {consumed}+{page.VertexCount}.");
                var mesh=page.Bake("Inland page transfer",true);
                try
                {
                    var points=mesh.vertices;
                    var normals=mesh.normals;
                    var paints=mesh.colors32;
                    var edges=new List<Vector4>();
                    mesh.GetUVs(0,edges);
                    var indices=mesh.triangles;
                    Check(mesh.indexFormat==IndexFormat.UInt16 && mesh.vertexCount==page.VertexCount &&
                        indices.Length==page.IndexCount,"Inland page changed at upload.");
                    for(int i=0;i<indices.Length;i++)
                    {
                        int expected=consumed+i;
                        if(indices[i]!=i || !points[i].Equals(Position(expected)) ||
                            !normals[i].Equals(Normal(expected)) || !paints[i].Equals(Paint(expected)) ||
                            !edges[i].Equals(Edges(expected)))
                            throw new InvalidOperationException($"Inland page {calls} changed vertex {expected}.");
                    }
                    consumed+=indices.Length;
                    calls++;
                }
                finally { Object.DestroyImmediate(mesh); }
            }

            var pages=new ValleyMesh.InlandPages(Receive);
            pages.Flush();
            for(int i=0;i<total;i+=3)
            {
                var page=pages.BeginTriangle();
                int first=page.VertexCount;
                for(int v=i;v<i+3;v++) page.Add(Position(v),Normal(v),Paint(v),Edges(v));
                page.Face(first,first+1,first+2);
            }
            Check(calls==1 && consumed==limit,"Inland spill did not hand off the full page synchronously.");
            pages.Flush();
            pages.Flush();
            Check(calls==2 && consumed==total,"Inland tail lost or duplicated.");

            var failure=new InvalidOperationException("Injected inland upload failure");
            int attempts=0;
            var rejecting=new ValleyMesh.InlandPages(page=>{ ++attempts; throw failure; });
            void Reject(bool partial,bool reversed)
            {
                var page=rejecting.BeginTriangle();
                Check(page.VertexCount==0 && page.IndexCount==0,"Failed inland handoff left a partial page.");
                page.Add(Vector3.zero,Vector3.up,default);
                if(!partial)
                {
                    page.Add(Vector3.forward,Vector3.up,default);
                    page.Add(Vector3.right,Vector3.up,default);
                    if(reversed) page.Face(1,0,2);
                    else page.Face(0,1,2);
                }
                bool caught=false;
                try { rejecting.Flush(); }
                catch(InvalidOperationException error)
                {
                    caught=ReferenceEquals(error,failure)==(!partial && !reversed);
                }
                Check(caught,"Inland validation or upload failure was lost.");
                rejecting.Flush();
            }
            Reject(true,false);
            Reject(false,true);
            Check(attempts==0,"Invalid inland triangle reached upload.");
            Reject(false,false);
            Check(attempts==1,"Failed inland upload retried or skipped.");
        }

        // The builder owns native allocations up to handoff. Exercise each
        // boundary on the null device, including the sea's attached child.
        // Keep a prior result alive to catch destruction of a shared owner.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void FailedMeshTransfersRetireNativeOwners()
        {
            InlandPageTransfers();
            static void Verify(Func<Mesh> create, bool sea = false, RidgeMap? channel = null)
            {
                var live = create();
                Mesh? failed = null, unexpected = null;
                GameObject? child = null;
                var fault = new InvalidOperationException("Injected mesh transfer failure");
                var prior = ValleyMesh.BeforeTransfer;
                try
                {
                    ValleyMesh.BeforeTransfer = (mesh,host) =>
                    {
                        failed = mesh;
                        child = host;
                        throw fault;
                    };
                    bool propagated = false;
                    try { unexpected = create(); }
                    catch (InvalidOperationException error) when (ReferenceEquals(error,fault)) { propagated = true; }
                    Check(propagated && !ReferenceEquals(failed,null) && failed == null,
                        "Failed transfer must release the native mesh and propagate the original exception");
                    Check(sea == !ReferenceEquals(child,null) && child == null,
                        "Failed transfer must retire only its own sea object");
                    Check(live != null && live.vertexCount > 0, "A failed rebuild destroyed the previous mesh");
                    if(channel!=null)
                        Check(live!=null && live.bounds.max.z>RiverBanks.SurveyJoin &&
                            (channel.SouthOutletHalf==0 ? live.bounds.min.z>RidgeMap.WakeEnd :
                                Mathf.Abs(live.bounds.min.z-RidgeMap.WakeEnd)<.001f),
                            $"{channel.Code} surveyed water missed its southern boundary.");
                    if(sea)
                        Check(live!=null && !live.isReadable && live.GetVertexAttributeDimension(VertexAttribute.Position)==3 &&
                            live.GetVertexAttributeDimension(VertexAttribute.TexCoord0)==4 &&
                            live.GetIndexCount(0)>0 && live.GetIndexCount(0)%3==0 &&
                            live.indexFormat==(live.vertexCount>ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16),
                            "The sealed sea lost its position, current, or indexed water faces.");
                }
                finally
                {
                    ValleyMesh.BeforeTransfer = prior;
                    if (child != null) Object.DestroyImmediate(child);
                    if (failed != null) Object.DestroyImmediate(failed);
                    if (unexpected != null) Object.DestroyImmediate(unexpected);
                    if (live != null) Object.DestroyImmediate(live);
                }
            }

            var floor = TidalFloor(Vector3.zero);
            Verify(() => floor.Bake("Transfer control",true));
            var map = RidgeMap.Generate(68231,false);
            CheckFixedChannel(map);
            bool south=map.SouthOutletHalf>0;
            Verify(() => RiverBanks.UpperSurface(map),channel:map);
            var chart = new ValleySea.Chart(map,map.Coast!);
            // No surface sampling is needed for an ownership test. Run it
            // even in an empty batch-mode project with the null device.
            var water = new Material(Shader.Find("Hidden/InternalErrorShader"));
            var parent = new GameObject("Sea transfer control");
            try
            {
                // Consume the first build's real, indexed footprint. A
                // bounding box includes dry land and would pass the old
                // cut-off side strips. Exclude the fixed gorge as a control.
                var footprint=new RiverMirror.Footprint();
                bool first=true;
                Verify(() =>
                {
                    var sea=ValleySea.Build(parent.transform,map,water,chart,first ? footprint : null);
                    first=false;
                    return sea.GetComponent<MeshFilter>().sharedMesh;
                },true);
                bool Surface(float x,float z)
                {
                    var p=new Vector3(x,ValleyFall.Water,z);
                    var lens=new Plane[6];
                    for(int i=0;i<6;i++)
                    {
                        Vector3 axis=i<2 ? Vector3.right : i<4 ? Vector3.up : Vector3.forward;
                        if((i&1)!=0)axis=-axis;
                        lens[i]=new Plane(axis,p-axis*.125f);
                    }
                    return footprint.Intersects(lens);
                }
                float rear=-ValleyTerrain.DivideReach,reach=map.LandMargin*.0006f;
                Check(Surface(-reach,rear) && Surface(reach,rear) &&
                    Surface(-reach,rear+32) && Surface(reach,rear+32),
                    "Indexed tide did not reach both sides of the rear divide.");
                float tide=(map.MainY-map.Bottom)*.001f;
                float inner=Mathf.Min(tide+RidgeMap.TidalReach*.001f,
                    (RidgeMap.DrainageStart-2*RidgeMap.ReliefPitch)*.001f);
                foreach(int side in new[]{-1,1})
                {
                    Check(Surface(side*reach,inner-1) && !Surface(side*reach,inner+12),
                        "Tidal sheet fell short or crossed the drainage boundary.");
                    int x=side*Mathf.RoundToInt(reach*1000);
                    var inlet=RiverBanks.MouthSample(map,x);
                    var open=ValleySea.EstuaryFlow(map.NorthOutletHalf,x,RidgeCoast.Slope/2,inlet,6,.2f);
                    Check(Mathf.Abs(open.x-6)<.001f && Mathf.Abs(open.z+.2f)<.001f,
                        "The narrow river profile changed the open tidal bay.");
                }
                // Without a lower river the two tidal wings meet on the
                // centreline. An open outlet reserves it for the wake.
                Check(Surface(0,rear) && Surface(0,RiverBanks.Outlet-1) &&
                      Surface(0,RiverBanks.Outlet+12)!=south && Surface(0,tide)!=south &&
                      !Surface(0,inner+12),"Tidal sheet ignored the surveyed southern outlet.");
                if(south)
                    Check(ValleyTerrain.SouthernSound(map,0,rear,0)<ValleyFall.Water-3 &&
                          ValleyTerrain.SouthernSound(map,0,RiverBanks.Outlet,0)==0,
                        "The channel behind the last wake must descend through the divide.");
                // Public works have two reported approaches. A field site
                // cannot leave paint on the public survey, even at a legal end.
                Check(map.PublicCount>=0 && map.PublicCount<=map.SpanCount,
                    $"{map.Code} public approaches escaped the surveyed deck range.");
                for(int slot=-1;slot<=map.SpanCount;slot++)
                for(int end=-1;end<=2;end++)
                {
                    bool publicEnd=slot>=0 && slot<map.PublicCount && (end==0 || end==1);
                    Check(ValleyTerrain.PublicBearing(map,slot,end)==publicEnd,
                        $"{map.Code} public bearing disagrees at span {slot}, end {end}.");
                }
                Check(parent.transform.childCount == 1 && water != null, "Sea transfer changed the caller's owners");
            }
            finally
            {
                Object.DestroyImmediate(parent);
                Object.DestroyImmediate(water);
            }
        }

        private static void CheckFixedChannel(RidgeMap map)
        {
            // Use actual mesh boundaries. Moving the survey in front of a
            // fixed page used to allocate a negative-length channel.
            float seam=RiverBanks.Outlet;
            var fixedWater=new RiverMirror.Footprint();
            foreach(var mesh in RiverBanks.FixedSurfaces(map,fixedWater))
            {
                try
                {
                    var bounds=mesh.bounds;
                    Check(map.SouthOutletHalf>0 && Mathf.Abs(bounds.min.z-seam)<.001f && bounds.max.z>seam,
                        "Overlapping or detached fixed channel page.");
                    seam=bounds.max.z;
                }
                finally { Object.DestroyImmediate(mesh); }
            }
            bool south=map.SouthOutletHalf>0;
            Check(Mathf.Abs(seam-(south ? RidgeMap.WakeEnd : RiverBanks.Outlet))<.001f &&
                seam<RiverBanks.SurveyJoin,"Fixed water missed its last legal row.");
            if(!south)
                Check(RiverBanks.Bottom(map).VertexCount==0,"A closed southern sill retained a river bed.");
        }

        // The null device can verify ownership before transfer without rendering.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void FailedBankMapUploadsPreserveBorrowedTextures()
        {
            var banks = new RiverBanks();
            var live = banks.Bake(true);
            var fault = new InvalidOperationException("Injected bank texture upload failure");
            Texture2D? failed = null, result = null;
            try
            {
                banks.BeforeBankUpload = target => { failed = target; throw fault; };
                void Reject(Texture2D? supplied)
                {
                    failed = null;
                    try { result = banks.Bake(true, supplied); }
                    catch (InvalidOperationException error) when (ReferenceEquals(error, fault)) { return; }
                    throw new InvalidOperationException("Bank upload lost the original exception");
                }
                Reject(null);
                Check(!ReferenceEquals(failed, null) && failed == null, "Failed bank upload leaked its new texture");
                Reject(live);
                Check(ReferenceEquals(failed, live) && live != null, "Failed bank upload destroyed the caller's texture");
                banks.BeforeBankUpload = null;
                result = banks.Bake(true, live);
                Check(ReferenceEquals(result, live) && result.isReadable, "Bank texture could not be reused after failure");
            }
            finally
            {
                if (failed != null) Object.DestroyImmediate(failed);
                if (result != null) Object.DestroyImmediate(result);
                if (live != null) Object.DestroyImmediate(live);
            }
        }

        // Crossed shoreline faces can land on the same depth sample. Compare
        // the expanded triangles, since clipping the combined stream can
        // assign different vertex addresses to the same intersections.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TidalBankKeepsDryGroundLast()
        {
            // Test the actual separate native allocations, not their sum.
            // One short byte must fail for either index width and for vertices.
            static void Fit(int vertices,int elements,long bytes)
            {
                Check(ValleyMesh.FitsTerrainBuffers(vertices,elements,bytes) &&
                    !ValleyMesh.FitsTerrainBuffers(vertices,elements,bytes-1),
                    $"Incorrect terrain buffer limit for {vertices} vertices and {elements} indices.");
            }
            Fit(ushort.MaxValue,3,44L*ushort.MaxValue);
            Fit(3,99,99L*sizeof(ushort));
            Fit(ushort.MaxValue+1,3*262144,3L*262144*sizeof(int));
            Check(!ValleyMesh.FitsTerrainBuffers(int.MaxValue,3,long.MaxValue) &&
                !ValleyMesh.FitsTerrainBuffers(3,2,long.MaxValue),"Rejected terrain sizes became valid.");

            static ValleyMesh Quad(float height,byte color,string plant,ValleyMesh? moved=null)
            {
                var m=moved ?? ValleyMesh.SurveySurface();
                foreach(var p in new[] { new Vector3(-3,height,-2),new Vector3(-3,height,2),
                    new Vector3(3,height,2),new Vector3(3,height,-2) })
                    m.Add(p,Vector3.up,new Color32(color,18,86,0),new Vector4(p.x,height,p.z,21));
                m.Face(0,1,2,3);
                m.AddStand(plant,Matrix4x4.Translate(Vector3.up*height));
                return m;
            }

            static void Ordered(Mesh surface,Mesh first,Mesh second)
            {
                Check(surface.subMeshCount==1 && surface.GetIndexCount(0)==first.GetIndexCount(0)+second.GetIndexCount(0),
                    "Shoreline was split or lost triangles.");
                var actual=surface.triangles;
                using var active=Mesh.AcquireReadOnlyMeshData(surface);
                var bytes=active[0].GetVertexData<byte>();
                int stride=surface.GetVertexBufferStride(0);
                int n=0;
                foreach(var expected in new[] { first,second })
                {
                    Check(stride==expected.GetVertexBufferStride(0) &&
                        surface.GetVertexAttributes().SequenceEqual(expected.GetVertexAttributes()),"Tidal vertex format changed.");
                    using var data=Mesh.AcquireReadOnlyMeshData(expected);
                    var reference=data[0].GetVertexData<byte>();
                    foreach(int index in expected.triangles)
                    {
                        int address=actual[n++]*stride;
                        for(int k=0;k<stride;k++)
                            Check(bytes[address+k]==reference[index*stride+k],"Tidal triangle order or attributes changed.");
                    }
                }
            }

            var dry=Quad(0,45,"NurseryGreen");
            var strata=Quad(.03125f,12,"StrandSedge");
            const string label="Tidal check";
            var owned=new List<Mesh>();
            Mesh Bake(ValleyMesh m)
            {
                var mesh=m.Bake(label,true);
                owned.Add(mesh);
                return mesh;
            }
            try
            {
                var left=new Rect(-.7f,-1,1.1f,1.5f);
                var right=new Rect(1.4f,.3f,.6f,1.2f);
                var sites=new List<ValleyMesh.Apron> { new(left,left),new(right,right) };
                // Carry an actual triangle across each block seam and exercise
                // a 32-bit private cut without constructing an entire world.
                var flat=new ValleyMesh();
                var paged=ValleyMesh.SurveySurface();
                const int count=ushort.MaxValue+3;
                for(int i=0;i<count;i+=3)
                {
                    float x=i==count-3 ? -3 : 10+i/3;
                    var a=new Vector3(x,0,-2);
                    var b=new Vector3(x,0,2);
                    var c=new Vector3(x+6,0,2);
                    uint paint=(uint)(0x447700+i);
                    flat.Triangle(a,b,c,paint);
                    paged.Triangle(a,b,c,paint);
                }
                Check(paged.VertexCount==count && paged.IndexCount==count &&
                    paged.LargestVertexPage<=ushort.MaxValue && paged.LargestIndexPage<=ushort.MaxValue,
                    "Whole-shore allocation returned.");
                var uncut=Bake(paged);
                Compare(Bake(flat),uncut);
                var trimmed=paged.WithoutAprons(sites);
                Check(trimmed.VertexCount>count && trimmed.LargestVertexPage<=ushort.MaxValue &&
                    trimmed.LargestIndexPage<=ushort.MaxValue,"Dock cut lost its sparse vertex extension.");
                Compare(Bake(flat.WithoutAprons(sites)),Bake(trimmed));
                Compare(uncut,Bake(paged));
                var original=Bake(dry);
                var layer=Bake(strata);
                var cutDry=Bake(dry.WithoutAprons(sites));
                var cutStrata=Bake(strata.WithoutAprons(sites));
                Check(cutDry.GetIndexCount(0)>original.GetIndexCount(0) &&
                    cutStrata.GetIndexCount(0)>layer.GetIndexCount(0),"Apron control missed the cut.");
                var bank=new ValleyMesh.TidalBank(dry,strata);
                var surface=Bake(bank.Surface);
                Ordered(surface,layer,original);
                var cut=Bake(bank.Surface.WithoutAprons(sites));
                Ordered(cut,cutStrata,cutDry);
                Compare(surface,Bake(bank.Surface));
                Compare(cut,Bake(bank.Surface.WithoutAprons(sites)));
                var cooked=Bake(bank.Ground);
                Compare(original,cooked);
                int hits=Ground(original,cooked);
                Check(!cooked.isReadable,"Ground did not exercise a released CPU copy.");
                Check(bank.Ground.Plants?.Single().Item1=="NurseryGreen" &&
                    bank.Surface.Plants?.Single().Item1=="StrandSedge","Tidal plant source was merged or lost.");

                // Two coincident dry rock faces, their damp toe, then
                // protected crest, ground, sand, inlet, bed and other tag.
                // Include a rock-coded dry tail to catch a wrong prefix.
                const float lip=RidgeCoast.BankHeight*.001f-ValleyFall.Water;
                var face=new Vector4(0,0,.53f,21);
                static ValleyMesh Samples(params Vector4[] tags)
                {
                    var m=new ValleyMesh();
                    foreach(var e in tags)
                    {
                        int Add(float x,float z)=>m.Add(new Vector3(x,ValleyFall.Water+e.z,z),
                            Vector3.up,new Color32(130,130,130,37),e);
                        m.Face(Add(-3,-2),Add(-3,2),Add(3,2),Add(3,-2));
                    }
                    return m;
                }
                var coupons=new ValleyMesh.TidalBank(Samples(face),Samples(face,
                    new(-1,0,.53f,21),new(0,0,.05f,21),new(0,0,lip,21),new(0,1,.53f,21),
                    new(1,0,.53f,21),new(-2,0,.53f,21),new(0,0,-.14f,21),new(0,0,.53f,20)));
                var plainGround=Bake(coupons.Ground);
                var plain=Bake(coupons.Surface);
                var plainCut=Bake(coupons.Surface.WithoutAprons(sites));
                ValleyMesh.WeatherTidalStone(coupons);
                var dressed=Bake(coupons.Surface);
                var dressedCut=Bake(coupons.Surface.WithoutAprons(sites));
                var colors=dressed.colors32;
                var raw=plain.colors32;
                for(int i=0;i<4;i++)
                    Check(colors[i].Equals(colors[i+4]) && !colors[i+8].Equals(raw[i+8]) &&
                        colors[i].r-colors[i].b >
                        colors[i+8].r-colors[i+8].b,"Dry and wet rock or coincident seams lost their finish.");
                Check(colors.Skip(12).SequenceEqual(raw.Skip(12)),"Repainted a protected bank sample.");
                Compare(plainGround,Bake(coupons.Ground));
                var clipped=dressedCut.colors32;
                Check(dressedCut.triangles.Any(i=>i>=colors.Length && clipped[i].r!=clipped[i].b),
                    "The installed apron lost the rock finish.");
                Compare(dressed,Bake(coupons.Surface));
                Compare(dressedCut,Bake(coupons.Surface.WithoutAprons(sites)));
                static void OnlyRgb(Mesh a,Mesh b)
                {
                    var rgba=a.colors32;
                    Check(rgba.Select(c=>c.a).SequenceEqual(b.colors32.Select(c=>c.a)),"Bank alpha changed.");
                    b.colors32=rgba;
                    Compare(a,b);
                }
                OnlyRgb(plain,dressed);
                OnlyRgb(plainCut,dressedCut);
                bool reversed=false;
                try { Ordered(cut,cutDry,cutStrata); }
                catch (InvalidOperationException e) when(e.Message.StartsWith("Tidal triangle order")) { reversed=true; }
                Check(reversed,"Reversed bank order escaped detection.");
                bool rejected=false;
                try { _=new ValleyMesh.TidalBank(dry,dry); }
                catch(ArgumentException) { rejected=true; }
                Check(rejected,"Accepted a picking surface as its own strata.");

                // Index 3 is just outside the original strata, yet would resolve
                // to dry vertex 0 after appending. A failed merge must be retryable.
                static void Reject(ValleyMesh ground,ValleyMesh layer)
                {
                    try { _=new ValleyMesh.TidalBank(ground,layer); }
                    catch(InvalidOperationException e) when(e.Message.StartsWith("Invalid terrain vertex ") ||
                        e.Message=="Incomplete terrain mesh.") { return; }
                    throw new InvalidOperationException("Merged invalid tidal channels or local indices.");
                }
                var invalid=Triangle(3);
                Reject(dry,invalid);
                Reject(dry,invalid);
                var unchanged=Triangle();
                var before=Bake(unchanged);
                Reject(Triangle(-1),unchanged);
                Reject(new ValleyMesh(),unchanged);
                Compare(before,Bake(unchanged));

                // A large match can return to a different lobby on one
                // presentation. Exercise both transfer and fresh ownership
                // here in the existing Null census, without a second world.
                var retired=new ValleyMesh.TidalBank(paged,Quad(1,22,"Old stand"));
                var (newDry,newStrand)=ValleyMesh.BeginTidalBank(retired.Surface);
                Check(paged.LargestVertexPage==0 && retired.Surface.LargestIndexPage==0 &&
                    newDry.LargestVertexPage>0 && newStrand.LargestIndexPage>0 &&
                    newDry.VertexCount==0 && newStrand.IndexCount==0 &&
                    newDry.Plants==null && newStrand.Plants==null,"Old bank pages or planting leaked across the cut.");
                bool repeated=false;
                try { ValleyMesh.BeginTidalBank(retired.Surface); }
                catch(InvalidOperationException) { repeated=true; }
                Check(repeated,"Transferred the same retired bank twice.");
                var replacement=new ValleyMesh.TidalBank(Quad(0,45,"NurseryGreen",newDry),
                    Quad(.03125f,12,"StrandSedge",newStrand));
                Compare(original,Bake(replacement.Ground));
                Compare(surface,Bake(replacement.Surface));
                Compare(cut,Bake(replacement.Surface.WithoutAprons(sites)));
                var reference=RidgeMap.Reference;
                Check(!ValleyScene.NeedsShelf(reference,reference,false,false) &&
                    ValleyScene.NeedsShelf(reference,reference,true,true) &&
                    !ValleyScene.NeedsShelf(reference,reference,false,true),
                    "The lobby lost its picker or a match reused a bank without an apron source.");

                // The Editor may allow access to an uploaded mesh. Check the
                // component order too, since the player cannot cook that mesh.
                var owner=new GameObject("Tidal bank attachment");
                try
                {
                    surface.UploadMeshData(true);
                    Check(!surface.isReadable,"The tidal visual control must be unreadable.");
                    var (filter,collider)=ValleyScene.AttachTidalBank(owner,original,surface);
                    var components=owner.GetComponents<Component>();
                    Check(Array.IndexOf(components,collider)<Array.IndexOf(components,filter) &&
                        collider.sharedMesh==original && filter.sharedMesh==surface,
                        "Attached a visual mesh before the dry collider.");
                    filter.sharedMesh=cut;
                    Check(collider.sharedMesh==original &&
                        collider.Raycast(new Ray(Vector3.up,Vector3.down),out var hit,2) && hit.point.y==0,
                        "A visual cut changed tidal picking.");
                    var directory=new List<(MeshCollider surface,Rect area)> { (collider,default) };
                    void Refuse(Mesh mesh)
                    {
                        try { ValleyScene.DetachPicker(collider,mesh,directory); }
                        catch(InvalidOperationException) { return; }
                        throw new InvalidOperationException("Detached an active or unrelated picker.");
                    }
                    Refuse(original);
                    owner.SetActive(false);
                    Refuse(cut);
                    Check(directory.Count==1 && original.isReadable && collider.sharedMesh==original,"A refused detach lost ground.");
                    ValleyScene.DetachPicker(collider,original,directory);
                    Check(!original.isReadable && collider.sharedMesh==null && filter.sharedMesh==cut &&
                        cut.isReadable && directory.Count==0,"Retiring the ground left CPU storage or changed a visible bank.");
                    Check(ValleyScene.DetachTile(filter,directory)==cut && cut.isReadable && filter.sharedMesh==null,
                        "A retired tidal tile treated the clipped visual mesh as another picker.");
                    // A watershed tile shares its renderer mesh with PhysX.
                    // Both references and the readable copy must go before
                    // Destroy runs, while other survey pickers stay live.
                    // Ground deliberately discarded its CPU copy after cooking.
                    // A live watershed owns a distinct, still readable mesh.
                    var picker=Bake(bank.Ground);
                    Check(picker!=cooked && picker.isReadable,"Invalid live watershed fixture.");
                    filter.sharedMesh=picker;
                    collider.sharedMesh=picker;
                    directory.Add((collider,default));
                    owner.SetActive(true);
                    bool refused=false;
                    try { ValleyScene.DetachTile(filter,directory); }
                    catch(InvalidOperationException) { refused=true; }
                    Check(refused && directory.Count==1 && picker.isReadable &&
                        collider.sharedMesh==picker && filter.sharedMesh==picker,"Detached a live watershed tile.");
                    owner.SetActive(false);
                    Check(ValleyScene.DetachTile(filter,directory)==picker && !picker.isReadable &&
                        directory.Count==0 && collider.sharedMesh==null && filter.sharedMesh==null && cut.isReadable,
                        "A retired watershed tile retained its reader or consumed another mesh.");
                }
                finally { Object.DestroyImmediate(owner); }
                Debug.Log($"Tidal bank order passed dryHits={hits} cutTriangles={cut.GetIndexCount(0)/3} reversed={reversed} aliasRejected={rejected} localRanges=True dryFirst=True");
            }
            finally { foreach(var mesh in owned) Object.DestroyImmediate(mesh); }
        }

        // Use the same candidate fronts as a shore crew, including cut
        // banks. A fixed bearing is a separate control from finding a drive
        // on the actual shore. Never rotate a requested installation.
        internal static ShoreSite Berth(RidgeMap map,int? seat,int? bearing,Func<ShoreSite,bool>? accept=null)
        {
            var sea=map.Coast;
            var lots=map.FreePlacement ? map : map.WithSites(Array.Empty<RidgeSite>());
            int candidates=0,aligned=0,supported=0,fitting=0;
            // Use a single survey origin to rank candidate fronts. Neither
            // coast implies a starting location or an occupied headquarters.
            var home=map.Pad(map.Homelands[0]);
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                if(seat.HasValue && seat.Value!=bank) continue;
                foreach(var p in sea.Beaches(bank,home.X,home.Y,true))
                {
                    candidates++;
                    int heading=bearing??p.Heading;
                    if(!sea.TryDock(p.X,p.Y,out var site,heading:heading) ||
                        site.Region!=bank || site.Heading!=heading) continue;
                    aligned++;
                    // The finished sill is fixed to the tide. Check the complete
                    // dry plate independently of the lip and worker sample.
                    var pier=site.Pier;
                    var mid=site.At((-pier.DryLength-1)/2);
                    var apron=new RidgeSite(0,bank,Hull.Dock,mid.X,mid.Y,pier.DockHalf,
                        pier.DryLength/2,heading,map.Scale);
                    if(apron.Grade(map).High>RidgeCoast.BankHeight) continue;
                    supported++;
                    if(!lots.Fits(RidgeSiting.Site(lots,21,bank,Hull.Dock,site.X,site.Y,heading))) continue;
                    fitting++;
                    if(accept==null || accept(site)) return site;
                }
            }
            throw new InvalidOperationException($"Missing tidal test site {seat?.ToString()??"either bank"} at {bearing?.ToString()??"survey heading"} on {map.Code}. "+
                $"Survey candidates={candidates} aligned={aligned} sill={supported} fitted={fitting} accepted=0.");
        }

        // A bank-normal snap need not face a grove. Slide within one
        // frontage on an actual supported shelf, then exercise the player's
        // one-degree controls within one coarse (15 degree) turn.
        internal static ShoreSite CurvedService(RidgeMap map,int seat)
        {
            var coast=map.Coast;
            var home=map.Pad(map.Homelands[0]);
            foreach(var anchor in coast.Beaches(seat,home.X,home.Y,true))
            {
                if(!map.Fits(RidgeSiting.Site(map,21,seat,Hull.Dock,anchor.X,anchor.Y,anchor.Heading))) continue;
                for(int d=-coast.DockFrontHalf;d<=coast.DockFrontHalf;d+=RidgeMap.ReliefPitch/4)
                {
                    var point=anchor.At(0,d);
                    if(!coast.TryDock(point.X,point.Y,out var lip,reach:RidgeMap.ReliefPitch/2)) continue;
                    for(int turn=-150;turn<=150;turn+=10)
                    {
                        int heading=(lip.Heading+turn+3600)%3600;
                        if(heading%900==0 || !coast.TryDock(lip.X,lip.Y,out var site,heading:heading) ||
                            site.Region!=seat || !map.Fits(RidgeSiting.Site(map,21,seat,Hull.Dock,site.X,site.Y,heading))) continue;
                        if(RidgeFootingCuts.TryService(map,site,out _,out float bend) &&
                            Mathf.Abs(bend)*.5f>RidgeSettlements.DriveHalfWidth+2*RidgePlanting.WindMargin)
                            return site;
                    }
                }
            }
            throw new InvalidOperationException($"No supported oblique service turn on {map.Code} bank {seat}.");
        }

        internal static (DuelView report,Contact unit,ShoreSite site) TidalFixture(
            int seat,int bearing,bool wide=false,bool deep=false,Func<RidgeMap,ShoreSite,bool>? accept=null)
        {
            // These two current draws supply the west and east working
            // shelves. Recheck the exact bearing after applying the actual
            // scaled footprint. A successful pointer projection is insufficient.
            Check(RidgeMap.TryRollBoard(seat==0 ? 68231 : -288792590,seat==0,
                RidgeConfig.Standard.CoverCount,null,out var chart),"Missing tidal profile survey.");
            if(wide || deep)
            {
                var dock=chart.Scale.For(Side.Custodians,Hull.Dock);
                chart=chart.WithScale(chart.Scale.With(new RidgeScaleEdit(dock.Key,
                    wide ? dock.Width*11/10 : dock.Width,deep ? dock.Depth*11/10 : dock.Depth)));
            }
            var map=chart.WithSites(Array.Empty<RidgeSite>());
            var site=Berth(map,seat,bearing,p=>accept==null || accept(map,p));
            return InstalledDock(map,site);
        }

        private static (DuelView report,Contact unit,ShoreSite site) InstalledDock(RidgeMap map,ShoreSite site)
        {
            int seat=site.Region;
            var unit=new Contact { Id=1,Kind=Hull.Dock,Health=1,Seat=seat,X=site.X,Y=site.Y,
                Heading=site.Heading };
            var report=new DuelView { Seat=seat,Map=Arena.Ridge,Layout=map,Units=new[]{unit} }
                .PairedView(seat==0 ? Side.Custodians : Side.FarShore,seat==1 ? Side.Custodians : Side.FarShore);
            return (report,unit,site);
        }

        private static ValleyMesh TidalFloor(Vector3 centre)
        {
            var floor=new ValleyMesh();
            foreach(var point in new[]{new Vector3(-8,0,-8),new Vector3(-8,0,8),
                new Vector3(8,0,8),new Vector3(8,0,-8)})
                floor.Add(centre+point,Vector3.up,new Color32(90,20,10,0));
            floor.Face(0,1,2,3);
            return floor;
        }

        // A fixed inland split can lift a foot above a curving outer slope.
        // Find an integer centre supported by the public grade to within
        // rounding on NE/SW, with a distinguishable NW/SE counterexample.
        private static void CheckOuterSlope(RidgeMap map,RidgeCoast coast,ValleySea.Chart chart,MeshCollider ground)
        {
            int px=0,py=0,best=0,expected=0,wrong=0;
            var xs=chart.X;
            var ys=chart.Y;
            for (int j=0;j+1<ys.Length && ys[j+1]<coast.ShelfTop;j++)
            {
                int t=ys[j],b=ys[j+1];
                if (t<coast.ShelfTop-coast.MaximumNorthSlope || (b-t)%2!=0 || b-t<RidgeMap.ReliefPitch/2) continue;
                for (int i=0;i+1<xs.Length;i++)
                {
                    int l=xs[i],r=xs[i+1];
                    if (l<RidgeLayout.OriginX-coast.SideStart || r>RidgeLayout.OriginX+coast.SideStart ||
                        (r-l)%2!=0 || r-l<RidgeMap.ReliefPitch/2) continue;
                    int nw=coast.Grade(l,t),ne=coast.Grade(r,t),sw=coast.Grade(l,b),se=coast.Grade(r,b);
                    if (Math.Min(Math.Min(nw,ne),Math.Min(sw,se))<=RidgeCoast.BankHeight) continue;
                    int x=(l+r)/2,y=(t+b)/2,h=coast.Grade(x,y);
                    int error=Math.Abs(nw+se-2*h);
                    if (error<=best || Math.Abs(ne+sw-2*h)>1) continue;
                    best=error; px=x; py=y; expected=h; wrong=nw+se;
                }
            }
            Check(best>4,$"{map.Code} no distinct dry slope control");
            var start=RidgeField.World(px,py,map.Station);
            var bounds=ground.sharedMesh.bounds;
            start.y=bounds.max.y+1;
            Check(ground.Raycast(new Ray(start,Vector3.down),out var hit,bounds.size.y+2),
                $"{map.Code} no dry slope hit at {px},{py}");
            Check(Mathf.Abs(hit.point.y-expected*.001f)<.001f && Mathf.Abs(hit.point.y-wrong*.0005f)>.001f,
                $"{map.Code} slope {px},{py} expected {expected} mm, got {hit.point.y*1000}, fixed {wrong*.5f}");
        }

        // A dry return below zero can be hit after the nominal ground
        // plane but before the tidal datum. Pick a real surveyed station
        // with an unoccluded oblique approach towards the interior.
        private static void CheckReturnPick(RidgeMap map,ValleySea.Chart chart,MeshCollider ground)
        {
            const float angle=35*Mathf.Deg2Rad;
            var axis=new Vector3(Mathf.Cos(angle),-Mathf.Sin(angle),0);
            var sea=map.Coast;
            foreach(int x in chart.X)
            {
                int offset=RidgeLayout.OriginX-sea.SideStart-x;
                if(offset<=0 || offset>3*RidgeMap.ReliefPitch) continue;
                foreach(int y in chart.Y)
                {
                    if(y<=sea.ShelfTop || y>=sea.Bottom) continue;
                    int h=map.Grade(x,y);
                    if(h>=-100 || h<=RidgeCoast.Water+100 || sea.Wet(x,y) || map.Blocked(x,y)) continue;
                    if(offset>=(h-RidgeCoast.Water)/Mathf.Tan(angle)) continue;
                    bool clear=true;
                    for(int d=250;d<16000;d+=250)
                        if(map.Grade(x-d,y)>=h+d*Mathf.Tan(angle)) { clear=false; break; }
                    if(!clear) continue;
                    var target=RidgeField.World(x,y,map.Station);
                    target.y=h*.001f;
                    var ray=new Ray(target-axis*20,axis);
                    float flat=-ray.origin.y/ray.direction.y;
                    float limit=ValleyScene.GroundLimit(ray,map,(map.MainY-map.ShelfTop)*.001f);
                    Check(!ground.Raycast(ray,out _,flat),$"{map.Code} return reached from a flat cut at {x},{y}");
                    Check(ground.Raycast(ray,out var hit,limit) && (hit.point-target).sqrMagnitude<.000004f,
                        $"{map.Code} clipped dry return {x},{y} target {target} got {hit.point} limits {flat}/{limit}");
                    return;
                }
            }
            throw new InvalidOperationException($"Missing exposed negative return on {map.Code}.");
        }

        // A smooth dry return can be steeper than the old cliff heuristic.
        // Use the actual worker footprint. A raised deck and the vertical
        // lip still have to reject inclination on the same survey.
        private static int CheckTreads(RidgeMap map,RidgeCoast coast)
        {
            float reach=RidgeWalkerFit.For(Side.Custodians,Hull.Worker,map.Scale).PlantRadius;
            int span=Mathf.RoundToInt(reach*1000);
            Vector3 Position(int x,int y)
            {
                var p=RidgeField.World(x,y,map.Station);
                p.y=map.Grade(x,y)*.001f;
                return p;
            }
            bool lip=false;
            foreach (var edge in coast.Shores)
            {
                if (edge.Length<2*span) continue;
                var centre=edge.At(edge.Length/2);
                if (!coast.Wet(centre.X+edge.DX*span,centre.Y+edge.DY*span)) continue;
                Check(RidgeMotion.Grade(map,Position(centre.X,centre.Y),reach)==Vector3.up,
                    $"{map.Code} walker followed the vertical shore");
                lip=true;
                break;
            }
            Check(lip,$"{map.Code} missing vertical shore control");
            const int stride=RidgeMap.ReliefPitch;
            int hits=0;
            foreach (int sign in new[]{-1,1})
            {
                // Exercise the steepest reachable dry return on each
                // template, including a slope above the old 0.10 squared
                // gradient where present. A gentler future profile need
                // not retain a particular cliff angle just for this check.
                int best=0,px=0,py=0;
                Vector3 expected=default;
                for (int y=coast.ShelfTop+stride/2;y<coast.Bottom;y+=stride)
                for (int r=coast.SideStart+stride/2;r<coast.MaximumSideEnd;r+=stride)
                {
                    int x=RidgeLayout.OriginX+sign*r;
                    int dx=map.Grade(x+span,y)-map.Grade(x-span,y);
                    int dz=map.Grade(x,y-span)-map.Grade(x,y+span);
                    int square=dx*dx+dz*dz;
                    if (square<=best || map.Blocked(x,y) || !coast.Dry(x,y,span,span)) continue;
                    best=square; px=x; py=y;
                    expected=new Vector3(-dx,2*span,-dz).normalized;
                }
                if (best==0) continue;
                var p=Position(px,py);
                var actual=RidgeMotion.Grade(map,p,reach).normalized;
                Check((expected-actual).sqrMagnitude<1e-8f && expected!=Vector3.up,
                    $"{map.Code} tread at {px},{py} expected {expected}, got {actual}");
                Check(RidgeMotion.Grade(map,p+Vector3.up,reach)==Vector3.up,
                    $"{map.Code} raised deck followed ground at {px},{py}");
                hits++;
            }
            return hits;
        }

        private static (ValleyMesh.TidalBank Bank,(string Name,ValleyMesh Geometry,bool Shadows)[] Scenery)
            CheckedEstuary(RidgeMap map,ValleySea.Chart? chart=null)
        {
            int last=0;
            var basin=ValleyTerrain.Estuary(map,map.Coast!,page=>
            {
                CheckInlandPage(page);
                Check(last==0 || last==ushort.MaxValue,"Inland triangles continued after a partial page.");
                last=page.VertexCount;
            },chart:chart);
            Check(last>0,$"{map.Code} produced no inland rock.");
            return basin;
        }

        // A level survey used to produce an entirely blank dry mineral
        // channel. Check its real mesh against the unmodified public chart.
        private static void CheckEstuary(RidgeMap map,MeshCollider dry,MeshCollider bed)
        {
            var sea=map.Coast!;
            var chart=new ValleySea.Chart(map,sea);
            var basin=CheckedEstuary(map,chart);
            var surface=basin.Bank.Surface.Bake("Estuary ledges",true);
            try
            {
                dry.sharedMesh=basin.Bank.Ground.Bake("Estuary ground",true);
                bed.sharedMesh=basin.Scenery.Single(x=>x.Name=="Submerged cuts").Geometry.Bake("Estuary bed",true);
                const int origin=RidgeLayout.OriginX;
                const float water=ValleyFall.Water,lip=RidgeCoast.BankHeight*.001f;
                int changed=0,cuts=0,mineral=0,mass=0,contact=0,depth=0;
                int flank=0,fracture=0;
                // Exercise the actual menu's longest north-facing working
                // station on each bank. A tall course on a remote cape
                // cannot rescue a blank loading beach at command range.
                var work=new ShoreEdge[RidgeMap.Banks];
                foreach(var e in sea.Shores)
                    if(e.Region<RidgeMap.Banks && e.DY<0 && e.Length>work[e.Region].Length)work[e.Region]=e;
                int turns=0;
                foreach(var cut in sea.Cuts)
                {
                    if(cut.Region>=RidgeMap.Banks)continue;
                    int dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                    if(Math.Min(Math.Abs(dx),Math.Abs(dy))<100)continue;
                    // A probe in each half of the same rectangle. A fill
                    // using only bounding boxes fails at least one.
                    for(int sign=-1;sign<=1;sign+=2)
                    {
                        int x=cut.X+dx/2-sign*Math.Sign(dy)*Math.Abs(dx)/4;
                        int y=cut.Y+dy/2+sign*Math.Sign(dx)*Math.Abs(dy)/4;
                        var p=RidgeField.World(x,y,map.Station);
                        var ray=new Ray(new Vector3(p.x,map.HighGround*.001f+1,p.z),Vector3.down);
                        bool land=dry.Raycast(ray,out var hit,Mathf.Infinity);
                        bool wet=bed.Raycast(ray,out var floor,Mathf.Infinity);
                        Check(land==(sign>0) && wet==(sign<0) && sea.Wet(x,y)==wet &&
                            (land ? Mathf.Abs(hit.point.y-map.Grade(x,y)*.001f)<.001f : floor.point.y<water),
                            $"{map.Code} estuary at {x},{y} dry={land} bed={wet} expected dry={sign>0}");
                        // A solid rectangular fill classifies both halves as land.
                        if(sign<0 && wet && !land) changed|=1<<cut.Region;
                    }
                    cuts++;
                }
                var uv=new List<Vector4>();
                surface.GetUVs(0,uv);
                var pnts=surface.vertices;
                var colors=surface.colors32;
                var faces=surface.triangles;
                int top=pnts.Length-dry.sharedMesh.vertexCount;
                for(int k=0;k<faces.Length;k+=3)
                {
                    int i=faces[k];
                    if(uv[i].w!=21)continue;
                    var a=pnts[i];
                    int side=a.x<0 ? 1 : 2;
                    if(i<top && uv[i].x==-1 && a.y>lip+.12f)
                    {
                        int bank=a.x<0 ? 0 : 1;
                        var edge=work[bank];
                        int along=origin+Mathf.RoundToInt(a.x*1000)-edge.X;
                        int front=edge.Y-map.MainY+Mathf.RoundToInt(a.z*1000);
                        if(front>0 && front<=ValleyTerrain.TalusReach && along>=0 && along<=edge.Length)
                        {
                            int end=Math.Min(along,edge.Length-along);
                            Check(end<map.Marine.LandingHalf,
                                $"{map.Code} raised stone occupying a working ramp {along}/{edge.Length}");
                            turns|=1<<(bank*2+(along>edge.Length/2 ? 1 : 0));
                        }
                    }
                    // Require both outer returns well behind the north-facing cape.
                    if(a.z>(map.MainY-sea.ShelfTop)*.001f || Mathf.Abs(a.x)<=sea.SideStart*.001f)continue;
                    if(i>=top)
                    {
                        if(a.y==lip && colors[i].a>=255*ValleyTerrain.CapeSlate && uv[i].x<1) mineral|=side;
                        // The old renderer stops at level tide flats except
                        // on named northern summits. Inspect both rising
                        // outer returns well inland of any surf contact.
                        if(a.y>lip+.25f && uv[i].x>ValleyTerrain.OutcropSetback &&
                            colors[i].a>=255*ValleyTerrain.CapeSlate) flank|=side;
                        continue;
                    }
                    if(uv[i].x!=-1)continue;
                    var b=pnts[faces[k+1]];var c=pnts[faces[k+2]];
                    var centre=(a+b+c)/3;
                    int x=origin+Mathf.RoundToInt(1000*centre.x);
                    int y=map.MainY-Mathf.RoundToInt(1000*centre.z);
                    float low=Mathf.Min(a.y,Mathf.Min(b.y,c.y)),high=Mathf.Max(a.y,Mathf.Max(b.y,c.y));
                    if(low<water && high>water) contact|=side;
                    if(low<water-RidgeCoast.Draft*.001f)depth|=side;
                    // A mineral tint alone cannot stand in for a fracture.
                    // Compare a real exposed plate on each side against the
                    // picking triangle. Permit 1 mm for collider precision
                    // on the existing 70 mm maximum surface separation.
                    if((fracture&side)==0 && low>lip+.25f && Vector3.Cross(b-a,c-a).y>.01f &&
                        sea.Grade(x,y)>RidgeCoast.BankHeight)
                    {
                        var ray=new Ray(centre+Vector3.up,Vector3.down);
                        if(dry.Raycast(ray,out var ground,2))
                        {
                            float proud=centre.y-ground.point.y;
                            if(proud>.002f && proud<=.071f)fracture|=side;
                        }
                    }
                    if(low<=lip+.12f || !sea.Wet(x,y))continue;
                    // A visible crown on an oblique parcel must remain
                    // inside its wet half and protected from turning hulls.
                    foreach(var cut in sea.Cuts)
                    {
                        var box=cut.Bounds;
                        if(cut.Region>=RidgeMap.Banks || x<box.L || x>box.R || y<box.T || y>box.B)continue;
                        long dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                        long clearance=cut.Cross(x,y)+(Math.Abs(dx)+Math.Abs(dy))*map.Marine.StandOff;
                        Check(clearance>=map.Marine.HullRadius*Math.Sqrt(dx*dx+dy*dy) && !sea.Navigable(x,y),
                            $"{map.Code} exposed course projects into the turning lane at {x},{y}");
                        if(Vector3.Cross(b-a,c-a).y>.01f)mass|=side;
                        break;
                    }
                }
                const int both=(1<<RidgeMap.Banks)-1;
                Check(flank==both && fracture==both,
                    $"{map.Code} rising dry returns need mineral and grounded plates on both banks, got {flank}/{fracture}");
                Check(changed==both &&
                    mineral==both && mass==both && contact==both && depth==both && turns==(1<<(2*RidgeMap.Banks))-1,
                    $"{map.Code} estuary changed={changed} rock={mineral} ledges={mass} wet={contact} depth={depth} turns={turns}");
                Debug.Log($"Estuary {map.Code} cuts={cuts} solidFillRejected={changed} ledges={mass} turns={turns} slopes={flank}/{fracture} triangles={faces.Length/3}");
            }
            finally
            {
                Object.DestroyImmediate(surface);
                foreach(var floor in new[]{dry,bed})
                {
                    var mesh=floor.sharedMesh;
                    floor.sharedMesh=null;
                    if(mesh!=null)Object.DestroyImmediate(mesh);
                }
            }
        }

        // Both surfaces consume these UVs. A matching pair can still feed
        // lateral bank distance into wave height and absorption on both sides.
        private static void CheckMouth(RidgeMap map)
        {
            int half=map.NorthOutletHalf;
            var columns=ValleySea.MouthColumns(map);
            if(half==0)
            {
                // A former inlet sample cannot seed a closed coastal row.
                var stale=new Vector3(9,1,1);
                var tide=ValleySea.EstuaryFlow(half,0,0,stale,6,.2f);
                Check(!map.Coast.Wet(RidgeLayout.OriginX,map.ShelfTop-1) &&
                    columns.Length==1 && columns[0]==0 && RiverBanks.MouthSample(map,0)==Vector3.zero &&
                    tide.x==6 && tide.z==-.2f,$"{map.Code} retained a closed northern inlet.");
                return;
            }
            Check(columns[0]==-half && columns[^1]==half && Array.IndexOf(columns,0)>=0,
                "The surveyed inlet lost a lip or its centre.");
            for(int x=-half;x<=half;x+=RidgeMap.ReliefPitch)
                Check(Array.BinarySearch(columns,x)>=0,$"{map.Code} missing inlet station {x} mm.");
            void Sample(int offset)
            {
                int x=RidgeLayout.OriginX+offset;
                float depth=Mathf.Max(0,RidgeCoast.Water-map.Coast.Bed(x,map.ShelfTop))*.001f;
                var river=RiverBanks.MouthSample(map,offset);
                // A deliberately different offshore value must be ignored
                // exactly on the shared row and taken unchanged beyond it.
                float shoal=depth+1;
                var tie=ValleySea.EstuaryFlow(half,offset,0,river,shoal,.2f);
                var next=ValleySea.EstuaryFlow(half,offset,RidgeMap.ReliefPitch,river,shoal,.2f);
                Check(Mathf.Abs(river.x-depth)<.0005f && tie==river && next.x==shoal,
                    $"{map.Code} inlet x={offset} mm bed={depth} river={river.x} sea={tie.x} next={next.x}");
            }
            foreach(int offset in columns)Sample(offset);
            foreach(int side in new[]{-1,1})
            {
                Sample(side*(half-1));
                int beyond=side*(half+1);
                var inlet=RiverBanks.MouthSample(map,beyond);
                Check(ValleySea.EstuaryFlow(half,beyond,0,inlet,6,.2f).x==6,
                    "River depth leaked past a surveyed lip.");
            }
        }

        // A replacement can have the exact same mouth and station. Check the
        // generation decision and intersect the production cliff at water level
        // independently of the chart and collapsing-deck splash predicate.
        private static bool CheckRiver(RidgeMap map,bool compact)
        {
            var prior=RidgeMap.Generate(compact ? 68231 : 615,compact).WithSites(Array.Empty<RidgeSite>());
            Check(ValleyScene.RiverChanged(prior,map) && ValleyScene.RiverChanged(map,prior) &&
                !ValleyScene.RiverChanged(map,map.WithSites(Array.Empty<RidgeSite>())),
                $"{map.Code} river retirement did not follow the public survey");
            // A disclosed private work must change support without changing
            // the public chart. Choose a real, legal two-ended project.
            ulong cleared=1UL<<RidgeFeature.Grove(0,0);
            var active=map.WithClearings(cleared);
            bool worked=false;
            for(int slot=map.PublicCount;slot<map.SpanCount && !worked;slot++)
            {
                var a=map.BridgeAnchor(slot,0);
                var b=map.BridgeAnchor(slot,1);
                foreach(int delta in new[]{0,1,-1,RidgeMap.ReliefPitch,-RidgeMap.ReliefPitch})
                {
                    if(a.Y==b.Y+delta || !map.CanBridge(slot,a.Y,b.Y+delta)) continue;
                    var built=map.PublicMask.With(slot);
                    var near=Enumerable.Range(0,map.SpanCount).Select(map.SpanNearY).ToArray();
                    var far=Enumerable.Range(0,map.SpanCount).Select(map.SpanFarY).ToArray();
                    far[slot]+=delta;
                    var proposal=map.WithWorks(built,near,built,cleared,farSites:far);
                    var stale=proposal.WithSites(Array.Empty<RidgeSite>());
                    var chart=DuelDesk.InsetGround(proposal);
                    for(int x=a.X;x<b.X;x+=RidgeMap.ReliefPitch/2)
                    {
                        int y=Mathf.RoundToInt((float)proposal.SpanYAt(slot,x));
                        if(!map.RiverWet(x,y) || !stale.TidalSupport(x,y,out _) ||
                            map.TidalSupport(x,y,out _)) continue;
                        Check(!chart.TidalSupport(x,y,out _) &&
                            chart.Blocked(x,y)==map.WithClearings(cleared).Blocked(x,y),
                            $"{map.Code} private deck exposed at {x},{y}");
                        worked=true;
                        active=proposal;
                        break;
                    }
                    if(worked) break;
                }
            }
            var neutral=DuelDesk.InsetGround(active);
            Check(neutral.ClearedMask==cleared && neutral.BuiltMask==map.PublicMask &&
                !ValleyScene.RiverChanged(active,neutral),$"{map.Code} private chart reset");
            // A closed outlet leaves no phantom channel or landing. Where
            // present, the live feeder runs up to the watershed handoff.
            int join=RiverBanks.SurveyJoin;
            float centre=(RidgeMap.WakeEnd+join)*.5f;
            if(map.SouthOutletHalf==0)
            {
                Check(!RiverBanks.InChannel(map,new Vector3(0,ValleyFall.Water,centre)),
                    $"{map.Code} closed outlet drew a feeder");
                return worked;
            }
            foreach(int side in new[]{-1,1})
            foreach(int delta in new[]{-1,1})
            {
                float x=RiverBanks.Lip(side,centre,map)+side*delta*.01f;
                var aim=new Vector3(x,ValleyFall.Water,centre);
                var direction=new Vector3(0,-10,0);
                var ray=new Ray(aim-direction*2,direction);
                float Y(RidgeMap board)=>ValleyScene.RayPoint(ray,ValleyScene.GroundLimit(ray,board,
                    (board.MainY-board.ShelfTop)/1000f)).y;
                Check(RiverBanks.InChannel(map,aim)==(delta<0) &&
                    (delta>0 || Mathf.Abs(Y(map)-ValleyFall.Water)<.0001f),
                    $"{map.Code} feeder ray {side}/{delta}");
            }
            // Crossing the lower plane farther inland cannot extend a ray
            // through a dry landing. Compare a nearby oblique water hit.
            var wet=new Vector3((RiverBanks.Lip(-1,centre,map)+RiverBanks.Lip(1,centre,map))*.5f,
                ValleyFall.Water,centre);
            foreach(int side in new[]{-1,1})
            {
                var level=new Vector3(side*RidgeMap.ReliefShoe*.001f,0,centre);
                var ray=new Ray(level*2-wet,wet-level);
                float limit=ValleyScene.GroundLimit(ray,map,(map.MainY-map.ShelfTop)/1000f);
                Check(Mathf.Abs(ValleyScene.RayPoint(ray,limit).y)<.0001f,
                    $"{map.Code} feeder pick reached through a dry landing");
                var angled=new Ray(wet+new Vector3(side*.2f,4,0),new Vector3(-side*.2f,-4,0));
                limit=ValleyScene.GroundLimit(angled,map,(map.MainY-map.ShelfTop)/1000f);
                Check(Mathf.Abs(ValleyScene.RayPoint(angled,limit).y-ValleyFall.Water)<.0001f,
                    $"{map.Code} missed water on oblique pick");
            }
            // A displaced far bank cannot change the crossing pool. Trace
            // the actual stones, detached bars and sampled wet grid on the
            // same survey with and without observed private works.
            static byte[] Pool(RidgeMap board,out ValleyMesh rocks)
            {
                var leaves=new ValleyMesh();
                var hidden=new ValleyTerrain.Outcrop("Setback",new ValleyMesh(),new ValleyMesh());
                rocks=ValleyTerrain.Cliffs(leaves,true,hidden,hidden,board);
                RidgeBanks.Dress(rocks,leaves,board);
                var banks=new RiverBanks();
                rocks.Waterline(banks);
                RidgeBanks.Bars(rocks,leaves,banks,(board.MainY-board.ShelfTop)*.001f,board);
                var wake=banks.Bake(true);
                try { return wake.GetRawTextureData(); }
                finally { Object.DestroyImmediate(wake); }
            }
            var expected=Pool(neutral,out _);
            var actual=Pool(active,out var activeRocks);
            Check(expected.Length==RiverBanks.Width*RiverBanks.Height*4 &&
                expected.AsSpan().SequenceEqual(actual),$"{map.Code} private work reseeded the crossing pool");
            var cliff=activeRocks.Bake("Feeder cut",true);
            try
            {
                var seen=new HashSet<(int X,int Z)>();
                foreach(var p in cliff.vertices)
                    if(Mathf.Abs(p.y-ValleyFall.Water)<.0001f)
                        seen.Add((Mathf.RoundToInt(p.x*1000),Mathf.RoundToInt(p.z*1000)));
                int lips=0;
                for(int z=RidgeMap.WakeEnd*1000;z<join*1000;z+=RidgeMap.ReliefPitch/2)
                foreach(int side in new[]{-1,1})
                {
                    float world=z*.001f;
                    if(RiverBanks.ForkFloor(map,side,world)<0) continue;
                    float x=RiverBanks.Lip(side,world,map);
                    int mm=Mathf.RoundToInt(x*1000);
                    Check(seen.Contains((mm,z)) || seen.Contains((mm-1,z)) || seen.Contains((mm+1,z)),
                        $"{map.Code} missing connected wet lip {mm},{z}");
                    foreach(int delta in new[]{-1,1})
                    {
                        float test=(mm+side*delta)*.001f;
                        bool inside=delta<0;
                        Check(RiverBanks.InChannel(map,new Vector3(test,ValleyFall.Water,world))==inside &&
                            map.RiverWet(RidgeLayout.OriginX+mm+side*delta,map.MainY-z)==inside,
                            $"{map.Code} disagreement at water edge {mm},{z} offset {delta}");
                    }
                    lips++;
                }
                Check(lips>0,$"{map.Code} missing surveyed feeder");
            }
            finally { Object.DestroyImmediate(cliff); }
            return worked;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void SurveyTrianglesOwnGroundAndCoast()
        {
            // A tall rock fin can pass the 3D aspect check while resting
            // on a sliver of the cliff. Exercise the fitted wall cut before
            // baking, including a steep face with a short, sound footprint.
            // Revisit with changes to the wall projection or scan support.
            {
                var across=Vector3.right;
                var outcrop=Vector3.forward;
                var sliver=outcrop+.002f*Vector3.up;
                Check(!ValleyStrata.Supported(Vector3.zero,across,sliver,outcrop),
                    "Accepted a cliff fin on a two-millimetre footprint");
                var ledge=outcrop+.16f*Vector3.up;
                Check(ValleyStrata.Supported(Vector3.zero,.16f*across,ledge,outcrop) &&
                    !ValleyStrata.Supported(Vector3.zero,ledge,.16f*across,outcrop),
                    "Steep ledge lost its support or reversed winding");
            }
            // Compare real picking geometry with the public millimetre
            // survey. The old east split and the old fixed southern row
            // can pass every grid-corner check while missing a unit's feet.
            const int pitch=RidgeMap.ReliefPitch,half=pitch/2;
            const int origin=RidgeLayout.OriginX;
            int treads=0;
            bool fieldWitness=false;
            foreach (bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(compact ? 615 : 68231,compact).WithSites(Array.Empty<RidgeSite>());
                var coast=map.Coast!;
                Check(map.Tributaries.Length>0 && coast.Cuts.Length>0,"Missing relief or coastal cuts");
                treads+=CheckTreads(map,coast);
                CheckMouth(map);
                fieldWitness|=CheckRiver(map,compact);
                var probes=new List<(int X,int Y,float Height,float Wrong)>();
                foreach (int sign in new[]{-1,1})
                foreach (bool home in new[]{true,false})
                {
                    int px=0,py=0,best=0,good=0,bad=0;
                    for (int y=map.ShelfTop+half;y+pitch<map.Bottom;y+=pitch)
                    {
                        if (home ? y<map.MainY : y+pitch>RidgeLayout.SouthY-RidgeMap.ShelfEntry) continue;
                        for (int r=RidgeMap.ReliefShoe;r+pitch<map.LandMargin-RidgeMap.ReliefCollar;r+=pitch)
                        {
                            int x=origin+sign*r-(sign<0 ? pitch : 0);
                            int nw=map.Grade(x,y),ne=map.Grade(x+pitch,y);
                            int sw=map.Grade(x,y+pitch),se=map.Grade(x+pitch,y+pitch);
                            int error=Math.Abs(nw+se-ne-sw);
                            if (error<=best) continue;
                            best=error; px=x+half; py=y+half; good=nw+se; bad=ne+sw;
                        }
                    }
                    // At the cell centre NW/SE must support the probe.
                    // Require a distinguishable negative control per bank.
                    Check(best>4 && map.Grade(px,py)==(good+1)/2,
                        $"{map.Code} missing nonplanar cell at bank {sign}, home {home}, delta {best}/2 mm");
                    probes.Add((px,py,good*.0005f,bad*.0005f));
                }

                // The variable outer ridge has a knot at every survey
                // station. Check both meshes, including the clipped, odd
                // metre endpoints. A coarser seam may match both corners.
                var inland=new HashSet<(int X,int Y)>();
                foreach (int sign in new[]{-1,1})
                {
                    int side=origin+sign*map.LandMargin;
                    for (int r=map.NorthOutletHalf;r<map.LandMargin;r+=pitch)
                        inland.Add((origin+sign*r,map.ShelfTop));
                    for (int y=map.ShelfTop+half;y<map.Bottom;y+=pitch)
                        inland.Add((side,y));
                    inland.Add((side,map.ShelfTop));
                    inland.Add((side,map.Bottom));
                }
                var tidal=new HashSet<(int X,int Y)>(inland);
                // Check the actual relief-grid shoulders at the southern
                // handoff. There is no radial opening where the arm is closed.
                int feeder=map.MainY-RidgeMap.DrainageStart;
                foreach(int sign in new[]{-1,1})
                {
                    int lip=origin+sign*map.SouthOutletHalf;
                    inland.Add((lip,feeder));
                    int x=lip+sign*pitch/8;
                    int level=map.Grade(x,feeder);
                    probes.Add((x,feeder,level*.001f,(level+pitch)*.001f));
                }
                void Joints(RidgeMap survey,Mesh mesh,HashSet<(int X,int Y)> missing)
                {
                    var vertices=mesh.vertices;
                    foreach (int k in mesh.triangles)
                    {
                        var p=vertices[k];
                        var key=(X:origin+Mathf.RoundToInt(p.x*1000),Y:survey.MainY-Mathf.RoundToInt(p.z*1000));
                        if (missing.Contains(key) && Mathf.Abs(p.y-survey.Grade(key.X,key.Y)*.001f)<.0001f)
                            missing.Remove(key);
                    }
                }
                var owner=new GameObject("Survey triangle controls");
                try
                {
                    var collider=owner.AddComponent<MeshCollider>();
                    foreach (var tile in ValleyTerrain.Hinterland(map))
                    {
                        var mesh=tile.Stone.Bake(tile.Name,true);
                        try
                        {
                            var bounds=mesh.bounds;
                            Joints(map,mesh,inland);
                            for (int k=probes.Count-1;k>=0;k--)
                            {
                                var p=probes[k];
                                var start=RidgeField.World(p.X,p.Y,map.Station);
                                if (start.x<bounds.min.x || start.x>bounds.max.x ||
                                    start.z<bounds.min.z || start.z>bounds.max.z) continue;
                                collider.sharedMesh=mesh;
                                start.y=bounds.max.y+1;
                                if (!collider.Raycast(new Ray(start,Vector3.down),out var hit,bounds.size.y+2)) continue;
                                Check(Mathf.Abs(hit.point.y-p.Height)<.001f && Mathf.Abs(hit.point.y-p.Wrong)>.001f,
                                    $"{map.Code} {tile.Name} {p.X},{p.Y} expected {p.Height}, got {hit.point.y}, reversed {p.Wrong}");
                                probes.RemoveAt(k);
                            }
                        }
                        finally { collider.sharedMesh=null; Object.DestroyImmediate(mesh); }
                        if (probes.Count==0 && inland.Count==0) break;
                    }
                    Check(probes.Count==0,$"{map.Code} missed {probes.Count} interior probes");
                    Check(inland.Count==0,$"{map.Code} inland joints missing {inland.Count}, first {inland.FirstOrDefault()}");

                    // These probes lie strictly inside the two halves of
                    // each oblique patch. A rectangular mesh leaves either
                    // a gap or an overlap. No rendered ornament is a floor.
                    var bed=owner.AddComponent<MeshCollider>();
                    CheckCoast(map);
                    CheckEstuary(map,collider,bed);
                    void CheckCoast(RidgeMap profile)
                    {
                        var sea=profile.Coast!;
                        var chart=new ValleySea.Chart(profile,sea);
                        var basin=CheckedEstuary(profile,chart);
                        int checkedCuts=0,changedBanks=0;
                        var missing=new HashSet<(int X,int Y)>(tidal);
                        try
                        {
                            collider.sharedMesh=basin.Bank.Ground.Bake("Dry survey",true);
                            Joints(profile,collider.sharedMesh,missing);
                            var submerged=basin.Scenery.Single(x=>x.Name=="Submerged cuts");
                            var outcrop=basin.Scenery.Single(x=>x.Name=="Shore outcrops");
                            Check(outcrop.Shadows && !submerged.Shadows,$"{profile.Code} misplaced shore caster");
                            CheckCleavage(profile,sea,collider,outcrop.Geometry);
                            CheckGullyPicks(profile,sea,chart,collider);
                            CheckOutcropPicks(profile,sea,chart,collider);
                            CheckOuterSlope(profile,sea,chart,collider);
                            if(!compact) CheckReturnPick(profile,chart,collider);
                            Check(missing.Count==0,$"{profile.Code} tidal joints missing {missing.Count}, first {missing.FirstOrDefault()}");
                            bed.sharedMesh=submerged.Geometry.Bake("Wet survey",true);
                            // ValleySea visits rows in the opposite order. Its
                            // SW-NE split and the opaque bed must agree inside
                            // a nonplanar wet cell. All four knots pass even
                            // with the wrong split. Stay off the recessed lip.
                            float Sounding(int x,int y) => chart.Band[x,y].Depth(
                                ValleySea.Sounding(sea,chart.X[x],chart.Y[y]));
                            int surveyed=0;
                            for(int j=0;j+1<chart.Y.Length && chart.Y[j+1]<sea.ShelfTop && surveyed!=3;j++)
                            for(int i=0;i+1<chart.X.Length && surveyed!=3;i++)
                            {
                                int side=chart.X[i]<origin ? 1 : 2;
                                if((surveyed&side)!=0 || chart.Band[i,j].Reach==0 ||
                                    chart.Dry[i,j] || chart.Split(i,j,out _) ||
                                    chart.X[i+1]-chart.X[i]<100 || chart.Y[j+1]-chart.Y[j]<100)continue;
                                float nw=Sounding(i,j),ne=Sounding(i+1,j);
                                float sw=Sounding(i,j+1),se=Sounding(i+1,j+1);
                                if(Mathf.Min(Mathf.Min(nw,ne),Mathf.Min(sw,se))<RidgeCoast.Draft*.001f)continue;
                                // Three eighths east and south of the NW knot.
                                // Require the previous NW-SE interpolation to
                                // miss this interior point by at least 2 cm.
                                float expected=.25f*nw+.375f*(ne+sw);
                                float previous=.625f*nw+.375f*se;
                                if(Mathf.Abs(expected-previous)<.02f)continue;
                                var start=Vector3.Lerp(
                                    RidgeField.World(chart.X[i],chart.Y[j],profile.Station),
                                    RidgeField.World(chart.X[i+1],chart.Y[j+1],profile.Station),.375f);
                                start.y=ValleyFall.Water+1;
                                bool found=bed.Raycast(new Ray(start,Vector3.down),out var hit,Mathf.Infinity);
                                float actual=ValleyFall.Water-hit.point.y;
                                Check(found && Mathf.Abs(actual-expected)<.001f && Mathf.Abs(actual-previous)>.01f,
                                    $"{profile.Code} wet cell {i},{j} hit={found} depth={actual}, sounding={expected}, opposite={previous}");
                                surveyed|=side;
                            }
                            Check(surveyed==3,$"{profile.Code} wet diagonal bank coverage {surveyed}");
                            // The visible inlet previously fell in a straight
                            // line while the dry mesh followed an eased grade.
                            // Require every sampled joint in the authored wall,
                            // excluding the dry triangles in that same batch.
                            var rim=new HashSet<(int X,int Y)>();
                            var raised=new HashSet<(int X,int Y)>();
                            var visual=basin.Bank.Surface.Bake("Inlet wall",true);
                            try
                            {
                                float channel=profile.NorthOutletHalf*.001f;
                                float mouth=(profile.MainY-sea.ShelfTop)*.001f;
                                float toe=(profile.MainY-sea.ShelfTop+RidgeCoast.Slope)*.001f;
                                var uv=new List<Vector4>();
                                visual.GetUVs(0,uv);
                                var faces=new HashSet<Vector3>();
                                var vertices=visual.vertices;
                                var deposits=new HashSet<int>();
                                int ledges=0,reefs=0;
                                float height=0;
                                var extensions=new HashSet<(int X,int Y)>();
                                // Only indexed faces on the exposed cut can
                                // witness a rendered return. Exclude the shared
                                // dry tail and decorative rocks in this batch.
                                var indices=visual.triangles;
                                CheckCapeBeds(profile,sea,chart,visual,collider,
                                    bed.sharedMesh,vertices,uv,indices);
                                foreach (int i in indices)
                                {
                                    var v=vertices[i];
                                    if (uv[i].x < -2 && Mathf.Abs(v.x)==channel && v.z>mouth && v.z<toe) faces.Add(v);
                                    if (uv[i].w==21 && uv[i].y==0 && uv[i].x==-1 &&
                                        v.z>(profile.MainY-sea.BaseY)*.001f &&
                                        Mathf.Abs(v.x)>(sea.SideStart+RidgeCoast.DryLength)*.001f &&
                                        Mathf.Abs(v.x)<(sea.SideStart+RidgeCoast.DryLength+2*RidgeCoast.DockHalf)*.001f)
                                        deposits.Add(i);
                                    if (uv[i].w!=21 || uv[i].y!=0 || uv[i].x<0) continue;
                                    float rise=v.y-RidgeCoast.BankHeight*.001f;
                                    var sample=(origin+Mathf.RoundToInt(v.x*1000),profile.MainY-Mathf.RoundToInt(v.z*1000));
                                    if (Mathf.Abs(rise)<.0001f) rim.Add(sample);
                                    if (rise>.001f) raised.Add(sample);
                                    int offset=Math.Abs(sample.Item1-origin)-sea.SideStart;
                                    if(offset<=0 || sample.Item2>=sea.BaseY ||
                                        offset>ValleyTerrain.OutcropReach*1000)continue;
                                    int bit=sample.Item1<origin ? 1 : 2;
                                    float freeboard=v.y-ValleyFall.Water;
                                    height=Mathf.Max(height,rise);
                                    if(rise>ValleyTerrain.TalusReach*.001f)ledges|=bit;
                                    if(freeboard>=-RidgeCoast.Draft*.001f-.001f)
                                        extensions.Add(sample);
                                    else if(freeboard<-.001f*(RidgeCoast.Draft+100) && freeboard>-2)
                                        reefs|=bit;
                                }
                                // The exposed stone is part of the actual cut.
                                // Compare it with the indexed bearing, not a
                                // second copy of the authored section. Test a
                                // flat wall as the negative control on both banks.
                                var anchors=rim.Where(a=>Math.Abs(a.X-origin)>sea.SideStart && a.Y<sea.BaseY).ToArray();
                                bool Sheltered((int X,int Y) p)
                                {
                                    // Dilate the actual public triangle by the
                                    // routing square, then fit the entire hull
                                    // disk, including a turn, within that set.
                                    int r=profile.Marine.HullRadius;
                                    int exclusion=profile.Marine.StandOff;
                                    int gap=exclusion-r;
                                    foreach(var cut in sea.Cuts)
                                    {
                                        if(cut.Region>=RidgeMap.Banks)continue;
                                        var b=cut.Bounds;
                                        if(p.X<b.L-gap || p.X>b.R+gap || p.Y<b.T-gap || p.Y>b.B+gap)continue;
                                        long dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                                        double clearance=cut.Cross(p.X,p.Y)+(Math.Abs(dx)+Math.Abs(dy))*exclusion;
                                        if(clearance>=r*Math.Sqrt(dx*dx+dy*dy))return true;
                                    }
                                    return false;
                                }
                                bool Compact((int X,int Y) p)=>anchors.Any(a=>
                                    ((long)a.X-p.X)*(a.X-p.X)+((long)a.Y-p.Y)*(a.Y-p.Y)<=
                                    ValleyTerrain.TalusReach*ValleyTerrain.TalusReach);
                                int ridges=0;
                                foreach (var p in raised)
                                {
                                    bool attached=Compact(p) || Sheltered(p);
                                    Check(attached && sea.Wet(p.X,p.Y),
                                        $"{profile.Code} detached or inland cut stone at {p}");
                                    int radius=Math.Abs(p.X-origin)-sea.SideStart;
                                    if (radius>=RidgeCoast.DryLength && radius<=RidgeCoast.DryLength+RidgeCoast.DockHalf)
                                        ridges|=p.X<origin ? 1 : 2;
                                }
                                Check(ridges==(1<<RidgeMap.Banks)-1,
                                    $"{profile.Code} missing exposed return, banks={ridges}, raised={raised.Count}");
                                {
                                    // The old narrow ribs had tall vertices
                                    // but no slanted crown broader than a
                                    // station. A collapsed fin cannot pass.
                                    const float lip=RidgeCoast.BankHeight*.001f;
                                    bool Crown(Vector3 a,Vector3 b,Vector3 c)
                                    {
                                        if(Mathf.Min(a.y,Mathf.Min(b.y,c.y))<lip+.31f)return false;
                                        float span=Mathf.Max(a.x,Mathf.Max(b.x,c.x))-Mathf.Min(a.x,Mathf.Min(b.x,c.x));
                                        var face=Vector3.Cross(b-a,c-a);
                                        return span>1 && face.y>.23f && face.normalized.y>.70f &&
                                            Mathf.Abs(face.x)+Mathf.Abs(face.z)>.022f;
                                    }
                                    // Tall ledges alone can leave a smooth wall at the
                                    // quay. On the first quarter of the shortest return,
                                    // require opposing facets across mid-freeboard. Use
                                    // existing indexed rock faces in this same mesh pass.
                                    const float middle=.5f*(lip+ValleyFall.Water);
                                    float turn=sea.SideStart*.001f;
                                    float outer=turn+RidgeCoast.DryLength*.001f/4;
                                    bool Working(Vector3 p)=>Mathf.Abs(p.x)>turn && Mathf.Abs(p.x)<outer &&
                                        p.z>(profile.MainY-sea.BaseY)*.001f;
                                    int Facing(Vector3 a,Vector3 b,Vector3 c)
                                    {
                                        if(Mathf.Min(a.y,Mathf.Min(b.y,c.y))>=middle ||
                                            Mathf.Max(a.y,Mathf.Max(b.y,c.y))<=middle)return 0;
                                        var face=Vector3.Cross(b-a,c-a);
                                        if(face.z<=.01f || RidgeCoast.RockStrike*Mathf.Abs(face.x)<=face.z)return 0;
                                        return face.x<0 ? -1 : 1;
                                    }
                                    // A fin can still have a broad crown. Require a
                                    // bank-facing slope with at least half as much
                                    // run as rise. If the shoulder is subdivided,
                                    // measure across its connected faces instead.
                                    bool Back(Vector3 a,Vector3 b,Vector3 c)
                                    {
                                        if(Mathf.Min(a.y,Mathf.Min(b.y,c.y))>lip ||
                                            Mathf.Max(a.y,Mathf.Max(b.y,c.y))<=lip+ValleyTerrain.TalusReach*.001f)return false;
                                        var face=Vector3.Cross(b-a,c-a);
                                        return face.z<0 && 2*face.y>Mathf.Abs(face.z);
                                    }
                                    var rockColors=visual.colors32;
                                    bool Tinted(Color32 tone)=>tone.r!=tone.g || tone.b!=tone.g;
                                    int backs=0;
                                    int caps=0,planes=0,left=0,right=0,minerals=0;
                                    for(int j=0;j<indices.Length;j+=3)
                                    {
                                        int a=indices[j],b=indices[j+1],c=indices[j+2];
                                        if(uv[a].w!=21 || uv[a].x<0 || uv[a].y!=0)continue;
                                        int bank=vertices[a].x<0 ? 1 : 2;
                                        if(Working(vertices[a]) && Working(vertices[b]) && Working(vertices[c]))
                                        {
                                            int facing=Facing(vertices[a],vertices[b],vertices[c]);
                                            if(facing<0)left|=bank;
                                            if(facing>0)right|=bank;
                                        }
                                        if(Back(vertices[a],vertices[b],vertices[c]))backs|=bank;
                                        if(!Crown(vertices[a],vertices[b],vertices[c]))continue;
                                        if(Tinted(rockColors[a]) || Tinted(rockColors[b]) || Tinted(rockColors[c])) minerals|=bank;
                                        caps|=bank;
                                        planes++;
                                    }
                                    var tide=Vector3.up*ValleyFall.Water;
                                    var rimPoint=Vector3.up*lip;
                                    Check(Facing(tide,tide+Vector3.right,rimPoint)==0 &&
                                        Facing(tide,tide+Vector3.right+Vector3.forward,rimPoint)<0 &&
                                        left==ridges && right==ridges && minerals==ridges,
                                        $"{profile.Code} missing working rock faces on banks {left}/{right}");
                                    var root=new Vector3(0,lip+.67f,0);
                                    var end=root+new Vector3(2,.27f,0);
                                    var nose=root+Vector3.forward;
                                    Check(Crown(root,nose,end) && !Crown(root,nose,end*.2f+root*.8f) &&
                                        caps==ridges,$"{profile.Code} missing inclined broad shoulders on banks {caps}");
                                    Check(Back(rimPoint,nose,rimPoint+Vector3.right) &&
                                        !Back(rimPoint,root,rimPoint+Vector3.right) && backs==ridges,
                                        $"{profile.Code} missing landward rock shoulders on banks {backs}");
                                    int exposed=0,rejected=0;
                                    foreach(var p in extensions)
                                    {
                                        if(Compact(p))continue;
                                        // Test the actual vertices through the
                                        // full draft. Shift one beyond the
                                        // shoulder as a known invalid case.
                                        int r=profile.Marine.HullRadius;
                                        Check(Sheltered(p) && sea.Wet(p.X,p.Y) && !sea.Navigable(p.X,p.Y-r),
                                            $"{profile.Code} open water through ledge at {p}");
                                        exposed++;
                                        if(!Sheltered((p.X,p.Y-2*profile.Marine.StandOff)))rejected++;
                                    }
                                    Check(exposed>0 && rejected>0 && ledges==ridges && reefs==ridges,
                                        $"{profile.Code} missing fractured section {exposed}/{rejected} banks={ledges}/{reefs}");
                                    Debug.Log($"Cape face {profile.Code} raised={height:F3}m sheltered={exposed} " +
                                        $"rejected={rejected} reefs={reefs} caps={planes} vertices={vertices.Length} triangles={indices.Length/3}");
                                }
                                // On the open return, check detached deposits
                                // against the public cut itself. Require both
                                // exposed tops and bases below the drafted toe.
                                int tops=0,roots=0;
                                foreach(int i in deposits)
                                {
                                    var v=vertices[i];
                                    int x=origin+Mathf.RoundToInt(v.x*1000),y=profile.MainY-Mathf.RoundToInt(v.z*1000);
                                    bool near=false;
                                    foreach(var cut in sea.Cuts)
                                    {
                                        if(cut.Region>=RidgeMap.Banks) continue;
                                        long dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y,d2=dx*dx+dy*dy;
                                        long along=(x-cut.X)*dx+(y-cut.Y)*dy;
                                        if(along<0 || along>d2) continue;
                                        double cross=cut.Cross(x,y);
                                        const int reach=ValleyTerrain.TalusReach+1; // Rounded to millimetres.
                                        if(cross<0 && cross*cross<=d2*reach*reach) { near=true; break; }
                                    }
                                    Check(near && sea.Wet(x,y) && v.y<RidgeCoast.BankHeight*.001f,
                                        $"{profile.Code} high, dry or offshore stone at {v}");
                                    int mask=x<origin ? 1 : 2;
                                    if (v.y>ValleyFall.Water) tops|=mask;
                                    if (v.y<ValleyFall.Water-RidgeCoast.Draft*.001f) roots|=mask;
                                }
                                Check(tops==ridges && roots==ridges,$"{profile.Code} cape stone tops={tops}, roots={roots}");
                                Debug.Log($"Cape stone {profile.Code} raised={raised.Count} banks={ridges} depositVertices={deposits.Count}");
                                int west=0,east=0;
                                foreach (var p in collider.sharedMesh.vertices)
                                {
                                    if (channel==0 || Mathf.Abs(p.x)!=channel || p.z<=mouth || p.z>=toe) continue;
                                    Check(faces.Contains(p),$"{profile.Code} disconnected inlet wall at {p}");
                                    if (p.x<0) west++; else east++;
                                }
                                Check(channel==0 ? faces.Count==0 : west>0 && east>0,
                                    $"{profile.Code} inlet walls disagree with the surveyed opening");
                            }
                            finally { Object.DestroyImmediate(visual); }
                            foreach (var cut in sea.Cuts)
                            {
                                Check(rim.Contains((cut.X,cut.Y)) && rim.Contains((cut.EndX,cut.EndY)),
                                    $"{profile.Code} missing rendered lip from {cut.X},{cut.Y} to {cut.EndX},{cut.EndY}");
                                int dx=cut.EndX-cut.X,dy=cut.EndY-cut.Y;
                                // One quarter of the bounding box on either
                                // side of its centre, without float rounding.
                                int x=cut.X+dx/2,y=cut.Y+dy/2;
                                if (Math.Min(Math.Abs(dx),Math.Abs(dy))<16) continue;
                                for (int sign=-1;sign<=1;sign+=2)
                                {
                                    int sx=x-sign*Math.Sign(dy)*Math.Abs(dx)/4;
                                    int sy=y+sign*Math.Sign(dx)*Math.Abs(dy)/4;
                                    var start=RidgeField.World(sx,sy,profile.Station);
                                    start.y=profile.HighGround*.001f+1;
                                    var ray=new Ray(start,Vector3.down);
                                    bool land=collider.Raycast(ray,out var top,Mathf.Infinity);
                                    bool wet=bed.Raycast(ray,out _,Mathf.Infinity);
                                    Check(land==(sign>0) && wet==(sign<0) && sea.Wet(sx,sy)==wet &&
                                        (!land || Mathf.Abs(top.point.y-sea.Grade(sx,sy)*.001f)<.001f),
                                        $"{profile.Code} cut at {sx},{sy} expected dry {sign>0}, ground={land}, bed={wet}, y={top.point.y}");
                                    if (cut.Region<RidgeMap.Banks && sign>0 && land && !wet)
                                        changedBanks|=1<<cut.Region;
                                }
                                checkedCuts++;
                            }
                        }
                        finally
                        {
                            foreach (var floor in new[]{collider,bed})
                            {
                                var mesh=floor.sharedMesh;
                                floor.sharedMesh=null;
                                if (mesh!=null) Object.DestroyImmediate(mesh);
                            }
                        }
                        Check(checkedCuts>0,$"{profile.Code} has no testable oblique patches");
                        Check(changedBanks==(1<<RidgeMap.Banks)-1,$"{profile.Code} an empty cut passed on one bank");
                        Debug.Log($"Survey triangles {profile.Code} wrongDiagonalRejected=4 feeder=2 emptyFillRejected={changedBanks} cuts={checkedCuts}/{sea.Cuts.Length}");
                    }
                }
                finally { Object.DestroyImmediate(owner); }
            }
            Check(fieldWitness,"No oblique, legal private field-deck disclosure control in the selected survey cases.");
            Check(treads==2*RidgeMap.Banks,$"Missing dry return controls, got {treads}");
        }

        // A ray ending above the rock face must miss. A longer ray
        // must hit the actual mesh at the surveyed height.
        private static void CheckOutcropPicks(RidgeMap map,RidgeCoast next,
            ValleySea.Chart chart,MeshCollider floor)
        {
            int banks=0,checks=0;
            float worst=0;
            void Pick(int x,int y,int rise)
            {
                var point=RidgeField.World(x,y,map.Station);
                point.y=map.Grade(x,y)*.001f;
                var axis=new Vector3(x<RidgeLayout.OriginX ? .31f : -.31f,-1,.21f).normalized;
                var ray=new Ray(point-axis*8,axis);
                float limit=ValleyScene.GroundLimit(ray,map,(map.MainY-next.ShelfTop)*.001f);
                bool saw=floor.Raycast(ray,out var hit,limit);
                float error=(hit.point-point).magnitude*1000;
                var start=point;
                start.y=next.Grade(x,y)*.001f+8;
                var vertical=new Ray(start,Vector3.down);
                bool blocked=floor.Raycast(vertical,out _,8+rise*.0005f);
                Check(saw && error<10 && blocked && !floor.Raycast(vertical,out _,8-rise*.0005f),
                    $"{map.Code} outcrop {x},{y} expected={point} hit={hit.point} error={error:F3}mm blocked={blocked}");
                worst=Mathf.Max(worst,error);
                checks++;
            }
            foreach(var p in next.OutcropPeaks)
            {
                int height=next.Grade(p.X,p.Y)-RidgeCoast.BankHeight;
                Check(height>0 && height==next.RockRise(p.X,p.Y) && !next.Wet(p.X,p.Y),
                    $"{map.Code} missing dry outcrop at {p}");
                Pick(p.X,p.Y,height);
                int y=p.Y,rise;
                do
                {
                    y-=RidgeMap.ReliefPitch/8;
                    rise=next.Grade(p.X,y)-RidgeCoast.BankHeight;
                }
                while(y>next.Top && 2*rise>height);
                Check(4*rise>=height && 2*rise<=height && !next.Wet(p.X,y),
                    $"{map.Code} no descending dry face at {p.X},{y}, rise={rise}/{height}");
                Pick(p.X,y,rise);
                banks|=p.X<RidgeLayout.OriginX ? 1 : 2;
            }
            Check(banks==(1<<RidgeMap.Banks)-1,
                $"{map.Code} missing outcrop coverage on banks {banks}");
            // Reconstruct the shorter of the two corner diagonals.
            // Peak and corner probes miss the rise inside this cell.
            var gaps=new (int X,int Y,int Rise,int Miss)[RidgeMap.Banks];
            for(int j=0;j+1<chart.Y.Length;j++)
            {
                int t=chart.Y[j],b=chart.Y[j+1];
                if(!next.CrossesOutcrop(chart.X[0],t,chart.X[chart.X.Length-1],b))continue;
                for(int i=0;i+1<chart.X.Length;i++)
                {
                    int l=chart.X[i],r=chart.X[i+1];
                    if(!next.CrossesOutcrop(l,t,r,b))continue;
                    int nw=next.Grade(l,t),se=next.Grade(r,b);
                    int x=l+(r-l)/2,y=t+(b-t)/2;
                    int rise=next.RockRise(x,y),miss;
                    {
                        int ne=next.Grade(r,t),sw=next.Grade(l,b);
                        int twice=Math.Abs(nw-se)<=Math.Abs(ne-sw) ? nw+se : ne+sw;
                        miss=next.Grade(x,y)-twice/2;
                    }
                    int bank=x<RidgeLayout.OriginX ? 0 : 1;
                    if(miss>gaps[bank].Miss)gaps[bank]=(x,y,rise,miss);
                }
            }
            foreach(var gap in gaps)
            {
                if(map.Expanded)Check(gap.Miss>RidgeMap.ReliefPitch/8 && gap.Rise>RidgeMap.ReliefPitch/8,
                    $"{map.Code} missing outcrop diagonal control {gap}");
                if(gap.Rise>RidgeMap.ReliefPitch/8)Pick(gap.X,gap.Y,gap.Rise);
            }
            Debug.Log($"Outcrop picks {map.Code} probes={checks} worst={worst:F3}mm " +
                $"gaps={gaps[0]}/{gaps[1]}");
        }

        // A filled channel can agree at every summit. Locate a dry
        // concavity on both flanks and aim a ray above its actual floor.
        private static void CheckGullyPicks(RidgeMap map,RidgeCoast next,
            ValleySea.Chart chart,MeshCollider ground)
        {
            const int origin=RidgeLayout.OriginX;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var peak=next.SpurPeak(bank);
                Check(!next.Wet(peak.X,peak.Y) && next.RockRise(peak.X,peak.Y)>0,
                    $"{map.Code} missing dry crest on bank {bank}");
                var best=new (int X,int Y,int Drop)[2];
                foreach(int x in chart.X)
                {
                    if((x<origin ? 0 : 1)!=bank || Math.Abs(x-origin)<=next.SideStart ||
                        Math.Abs(x-origin)>=next.SideStart+ValleyTerrain.OutcropReach*1000)continue;
                    int side=Math.Abs(x-origin)<Math.Abs(peak.X-origin) ? 0 : 1;
                    foreach(int y in chart.Y)
                    {
                        if(y>=peak.Y || y<next.ShelfTop-next.MaximumNorthSlope || next.Wet(x,y))continue;
                        const int reach=RidgeMap.ReliefPitch;
                        if(next.Wet(x-reach,y) || next.Wet(x+reach,y))continue;
                        int drop=(next.Grade(x-reach,y)+next.Grade(x+reach,y))/2-next.Grade(x,y);
                        if(drop>best[side].Drop)best[side]=(x,y,drop);
                    }
                }
                foreach(var p in best)
                {
                    Check(p.Drop>10 && !next.Wet(p.X,p.Y),$"{map.Code} missing cut on bank {bank} at {p}");
                    var target=RidgeField.World(p.X,p.Y,map.Station);
                    target.y=map.Grade(p.X,p.Y)*.001f;
                    var axis=new Vector3(bank==0 ? .31f : -.31f,-1,.21f).normalized;
                    var ray=new Ray(target-axis*8,axis);
                    float limit=ValleyScene.GroundLimit(ray,map,(map.MainY-next.ShelfTop)*.001f);
                    var start=target;
                    start.y=target.y+p.Drop*.001f+8;
                    bool blocked=ground.Raycast(new Ray(start,Vector3.down),out _,8+p.Drop*.0005f);
                    Check(ground.Raycast(ray,out var hit,limit) && (hit.point-target).sqrMagnitude<.000001f &&
                        !blocked,$"{map.Code} gully at {p} target={target}, hit={hit.point}, blocked={blocked}");
                }
                Debug.Log($"Gully picks {map.Code} bank={bank} near={best[0]} outer={best[1]} clearAboveFloor=true");
            }
        }

        // Choose a disclosed grazing shot across a real crest. Intersect
        // rendered edges with its vertical plane. A dry collider alone
        // cannot expose an occluding chip.
        private static void CheckGrazingCrest(RidgeMap map,Vector3[] vertices,int[] faces,List<Vector4> uv)
        {
            const int radius=875;
            int x=0,y=0,clearance=int.MaxValue;
            foreach(var peak in map.Coast.OutcropPeaks)
            {
                int left=map.Grade(peak.X-radius,peak.Y),right=map.Grade(peak.X+radius,peak.Y);
                int above=(left+right)/2+RidgeTactics.SensorHeight-map.Grade(peak.X,peak.Y);
                if(above>0 && above<clearance && map.FireLine(peak.X-radius,peak.Y,peak.X+radius,peak.Y))
                    (x,y,clearance)=(peak.X,peak.Y,above);
            }
            Check(clearance<RidgeTactics.SensorHeight,$"Missing dry grazing line on {map.Code}.");
            var centre=RidgeField.World(x,y,map.Station);
            float leftEye=(map.Grade(x-radius,y)+RidgeTactics.SensorHeight)*.001f;
            float rightEye=(map.Grade(x+radius,y)+RidgeTactics.SensorHeight)*.001f;
            float height=.5f*(leftEye+rightEye);
            bool Blocks(Vector3 a,Vector3 b)
            {
                if(a.z>b.z)(a,b)=(b,a);
                if(a.z>centre.z || b.z<centre.z)return false;
                var p=a.z==b.z ? (a.y>b.y ? a : b) : Vector3.Lerp(a,b,(centre.z-a.z)/(b.z-a.z));
                float t=.5f+500*(p.x-centre.x)/radius;
                return t>=0 && t<=1 && p.y>=Mathf.Lerp(leftEye,rightEye,t);
            }
            var high=centre+Vector3.up*(height+.01f);
            Check(map.FireLine(x-radius,y,x+radius,y) &&
                Blocks(high-Vector3.forward,high+Vector3.forward) &&
                !Blocks(high-Vector3.up,high-Vector3.up+Vector3.forward),
                $"Invalid grazing control on {map.Code}");
            for(int i=0;i<faces.Length;i+=3)
            {
                if(uv[faces[i]].x!=-1 || uv[faces[i]].w!=21)continue;
                var a=vertices[faces[i]];
                var b=vertices[faces[i+1]];
                var c=vertices[faces[i+2]];
                if(Blocks(a,b) || Blocks(b,c) || Blocks(c,a))
                    throw new InvalidOperationException($"{map.Code} visible rock obscures the grazing ray at {a}");
            }
        }

        // The visual rock must close onto the actual surveyed triangles
        // under a worker. Sample half-metre patches for the area check,
        // and seek the required exposures independently on each bank.
        // The deliberately floating sample must fail even over a valid rise.
        private static void CheckCleavage(RidgeMap map,RidgeCoast sea,MeshCollider floor,ValleyMesh rock)
        {
            var mesh=rock.Bake("Shore cleavage",true);
            try
            {
                var uv=new List<Vector4>();
                mesh.GetUVs(0,uv);
                var positions=mesh.vertices;
                var faces=mesh.triangles;
                var seen=new HashSet<(int,int)>();
                int exposed=0,rejected=0,lower=0,upper=0,backs=0;
                int Peak(int bank)
                {
                    var summit=sea.SpurPeak(bank);
                    return sea.RockRise(summit.X,summit.Y);
                }
                int west=Peak(0),east=Peak(1);
                // A flush decal could pass every position and height check.
                // Compare real face angles to the same dry ray, not to world
                // up or the shader's normal map. Reuse the existing half-metre
                // samples. Revisit with changes to the cleavage or collider.
                int fractures=0,inland=0,facets=0,contacts=0;
                int brokenToe=0,brokenShoulder=0;
                // A few fractured peaks used to pass while the road cut
                // ended in a bare wedge. Reuse the same dry rays one
                // survey pitch beyond the last peak on each Foreland bank.
                int returns=0,expectedBacks=0,westEnd=int.MaxValue,eastEnd=int.MaxValue;
                foreach(var peak in sea.OutcropPeaks)
                {
                    expectedBacks|=peak.X<RidgeLayout.OriginX ? 1 : 2;
                    if(peak.X<RidgeLayout.OriginX)westEnd=Math.Min(westEnd,peak.Y);
                    else eastEnd=Math.Min(eastEnd,peak.Y);
                }
                bool RoadCut(int bank,int y,Vector3 bearing) =>
                    y<(bank==1 ? westEnd : eastEnd)-RidgeMap.ReliefPitch &&
                    (bank==1 ? bearing.x : -bearing.x)>Mathf.Abs(bearing.z);
                float cosine=Mathf.Cos(30*Mathf.Deg2Rad);
                bool Broken(Vector3 face,Vector3 ground)=>face.y>0 && Vector3.Dot(face,ground)<cosine;
                // Parallel grooves passed the tilt check. Reuse the same
                // dry rays to measure the fracture axes on each approach.
                // Double the angle so opposite sides of a groove count as
                // one direction. Weight by the actual projected break area.
                Vector3 westCuts=default,eastCuts=default;
                static Vector3 CutAxis(Vector3 face,Vector3 ground)
                {
                    float x=face.x*ground.y-face.y*ground.x,z=face.z*ground.y-face.y*ground.z;
                    float w=Mathf.Sqrt(x*x+z*z);
                    return w>0 ? new Vector3((x*x-z*z)/w,2*x*z/w,w) : Vector3.zero;
                }
                // Two equal breaks must diverge more than the existing
                // 30-degree fracture angle. A field of parallel ribs fails.
                bool Varied(Vector3 cuts)=>cuts.x*cuts.x+cuts.y*cuts.y<cosine*cosine*cuts.z*cuts.z;
                var control=CutAxis(Vector3.up+Vector3.right,Vector3.up);
                Check(!Varied(control+CutAxis(Vector3.up+Vector3.left,Vector3.up)) &&
                    Varied(control+CutAxis(Vector3.up+Vector3.forward,Vector3.up)),
                    "Opposite faces of one groove counted as distinct cuts or crossing cuts rejected");
                bool Touches(Vector3 p,out float lift,out Vector3 bearing)
                {
                    bearing=Vector3.up;
                    lift=0;
                    if(!floor.Raycast(new Ray(p+Vector3.up,Vector3.down),out var hit,2))return false;
                    bearing=hit.normal;
                    lift=p.y-hit.point.y;
                    // 70 mm above the survey and 18 mm below. Allow one
                    // millimetre for the physics engine's ray intersection.
                    return lift>=-.019f && lift<=.071f;
                }
                for(int i=0;i<faces.Length;i+=3)
                {
                    int a=faces[i];
                    if(uv[a].x!=-1 || uv[a].w!=21)continue;
                    var p=(positions[a]+positions[faces[i+1]]+positions[faces[i+2]])/3;
                    int x=RidgeLayout.OriginX+Mathf.RoundToInt(1000*p.x);
                    int y=map.MainY-Mathf.RoundToInt(1000*p.z);
                    int rise=sea.RockRise(x,y);
                    if(rise<=0)continue;
                    bool sample=seen.Add((Mathf.FloorToInt(2*p.x),Mathf.FloorToInt(2*p.z)));
                    int bank=p.x<0 ? 1 : 2;
                    bool shore=Mathf.Abs(x-RidgeLayout.OriginX)>sea.SideStart;
                    bool approach=!shore && y<=sea.ShelfTop-RidgeCoast.Slope;
                    // The first triangle in a patch can be buried or flush
                    // while its neighbour forms the exposed joint. Keep trying
                    // only missing heights, without biasing the area sample.
                    bool toe=approach && rise<RidgeTactics.SensorHeight;
                    bool shoulder=approach && rise>2*RidgeTactics.SensorHeight;
                    if(!sample && !(toe && (brokenToe&bank)==0 || shoulder && (brokenShoulder&bank)==0))
                        continue;
                    Check(Touches(p,out float lift,out var bearing) && !sea.Wet(x,y),
                        $"{map.Code} unsupported dry slate at {p}, lift {lift}");
                    if(lift<=.008f)continue;
                    // Count a distinct break of at least 30 degrees. A
                    // sloping, uniformly lifted patch must still fail.
                    var area=Vector3.Cross(positions[faces[i+1]]-positions[a],
                        positions[faces[i+2]]-positions[a]);
                    bool fracture=Broken(area.normalized,bearing);
                    if(fracture && toe)brokenToe|=bank;
                    if(fracture && shoulder)brokenShoulder|=bank;
                    if(!sample)continue;
                    exposed|=bank;
                    contacts++;
                    if(fracture)
                    {
                        if((fractures&bank)==0)
                            Check(!Broken(bearing,bearing),$"{map.Code} flush mineral read as a fracture");
                        fractures|=bank;
                        facets++;
                    }
                    if(shore)
                    {
                        // Real relief at both ends of the surveyed slope.
                        // A decoration confined to the wet rim cannot pass.
                        int peak=p.x<0 ? west : east;
                        if(3*rise<peak)lower|=bank;
                        if(3*rise>2*peak)upper|=bank;
                    }
                    else if(approach)
                    {
                        backs|=bank;
                        if(RoadCut(bank,y,bearing))returns|=bank;
                        if(fracture)
                        {
                            inland|=bank;
                            if(p.x<0)westCuts+=CutAxis(area,bearing);
                            else eastCuts+=CutAxis(area,bearing);
                        }
                    }
                    if((rejected&bank)==0 && !Touches(p+Vector3.up*.15f,out _,out _))rejected|=bank;
                }
                Check(exposed==(1<<RidgeMap.Banks)-1 && rejected==exposed,
                    $"{map.Code} missing grade-bound cleavage, exposed={exposed} rejected={rejected}");
                // Check actual exposed, dry, contacting triangles on
                // the approach, separate from the high seaward ridge.
                {
                    Check(!RoadCut(1,westEnd,Vector3.right) && !RoadCut(2,eastEnd,-Vector3.right) &&
                        returns==expectedBacks,$"{map.Code} road cut lost end stone {returns}/{expectedBacks}");
                }
                {
                    Check(brokenToe==expectedBacks && brokenShoulder==expectedBacks,
                        $"{map.Code} incomplete road cut at toe {brokenToe}, shoulder {brokenShoulder}");
                    if(map.Expanded) CheckGrazingCrest(map,positions,faces,uv);
                }
                Check(backs==expectedBacks,$"{map.Code} dry approach {backs}, expected {expectedBacks}");
                Check(upper==exposed && lower==exposed,
                    $"{map.Code} dry cleavage limited to one height upper={upper} lower={lower}");
                Check(fractures==exposed && inland==expectedBacks,
                    $"{map.Code} flat mineral on bank {fractures}/{exposed} or approach {inland}/{expectedBacks}");
                Check(((expectedBacks&1)==0 || Varied(westCuts)) && ((expectedBacks&2)==0 || Varied(eastCuts)),
                    $"{map.Code} parallel approach grooves west {westCuts} east {eastCuts}");
                Debug.Log($"Cape cleavage {map.Code} patches={seen.Count} exposed={exposed} rejected={rejected} " +
                    $"upper={upper} lower={lower} vertices={positions.Length} triangles={faces.Length/3} " +
                    $"contacts={contacts} fractures={facets} approach={inland}");
            }
            finally { Object.DestroyImmediate(mesh); }
        }

        // Reuse the two surveyed sizes, the physical grade and the
        // actual assembled triangle stream. A material confined to the
        // grid used to miss every split vertex along the diagonal lip.
        private static void CheckCapeBeds(RidgeMap map,RidgeCoast sea,ValleySea.Chart chart,
            Mesh visual,MeshCollider ground,Mesh submerged,Vector3[] vertices,
            List<Vector4> uv,int[] indices)
        {
            const int origin=RidgeLayout.OriginX;
            const float lip=RidgeCoast.BankHeight*.001f;
            int tail=vertices.Length-ground.sharedMesh.vertexCount;
            var normals=ground.sharedMesh.normals;
            var colors=visual.colors32;
            var points=new Dictionary<int,float>();
            void Mark(int x,int y)
            {
                int radius=Math.Abs(x-origin)-sea.SideStart;
                if(radius==RidgeCoast.DockHalf || radius==RidgeCoast.DryLength)
                    points[x-origin]=(map.MainY-y)*.001f;
            }
            foreach (var cut in sea.Cuts)
            {
                if (cut.Region>=RidgeMap.Banks || Math.Max(cut.Y,cut.EndY)>=sea.BaseY) continue;
                Mark(cut.X,cut.Y);
                Mark(cut.EndX,cut.EndY);
            }
            int width=chart.X.Length;
            Color32 Grid(int k)=>chart.Band[k%width,k/width].Deposit;
            var seams=new Dictionary<Vector2,Color32>();
            foreach (var s in chart.Seam)
                seams[new Vector2(s.X,s.Z)]=Color32.Lerp(Grid(s.A),Grid(s.B),s.T);
            // The unraised run between woodland and beach is a material
            // contact only. Check against the sealed survey, including the
            // actual pier size, independent of the material selector.
            int service=RidgePier.For(map.Scale).ServiceDistance;
            int last=sea.ShelfTop-RidgeCoast.Slope;
            foreach (var seam in sea.Seams)
                last=Math.Min(last,seam.Y-service-Mathf.CeilToInt(1000*ValleyTerrain.StrandRadius));
            int fans=0;
            bool Eligible(Vector3 p,Vector4 edge)
            {
                float radius=Math.Abs(p.x)-sea.SideStart*.001f;
                bool shelf=p.y==lip && edge.x<ValleyTerrain.OutcropDepth;
                if(edge.w!=21 || edge.y<1 || edge.y>2)return false;
                if(radius<0 && p.y==lip)
                {
                    int x=origin+Mathf.RoundToInt(p.x*1000),y=map.MainY-Mathf.RoundToInt(p.z*1000);
                    return -radius<RidgeCoast.Slope*.001f && edge.x*1000>service+RidgeMap.ReliefPitch &&
                        sea.ShelfTop-y>=RidgeCoast.Slope && y>last && sea.Dry(x,y,service,service) &&
                        sea.Grade(x,y)==RidgeCoast.BankHeight;
                }
                if(radius<0 && p.y>lip)
                    return sea.RockRise(origin+Mathf.RoundToInt(1000*p.x),map.MainY-Mathf.RoundToInt(1000*p.z))>0;
                return (shelf || p.y>lip) && radius>ValleyTerrain.OutcropSetback &&
                    radius<ValleyTerrain.OutcropReach;
            }
            // Compare the actual stored float coordinates on both sides.
            // Mono can keep an inline mm-to-m product at extra precision
            // after the mesh coordinate has already rounded to binary32.
            // Rounded mm alone would also admit an off-station midpoint.
            var column=Array.ConvertAll(chart.X,x=>RidgeField.World(x,map.MainY,map.Station).x);
            var row=Array.ConvertAll(chart.Y,y=>RidgeField.World(origin,y,map.Station).z);
            bool Station(Vector3 p,int a,int b)=>
                a>=0 && b>=0 && p.x==column[a] && p.z==row[b];
            var known=RidgeField.World(chart.X[0],chart.Y[0],map.Station);
            var near=known+new Vector3(.00025f,0,0);
            Check(Station(known,0,0) && !Station(known,-1,0) &&
                Mathf.RoundToInt(near.x*1000)==Mathf.RoundToInt(known.x*1000) &&
                !Station(near,0,0),$"{map.Code} dry station accepted a submillimetre displacement");
            var seen=new HashSet<int>();
            var corners=new HashSet<Vector3>();
            // Measure surveyed knots and the interiors of actual chart cells.
            // A flattened or cosmetic rise fails the collider witness.
            var summits=new Dictionary<int,(int X,int Y,int Rise)>();
            int interior=0,forest=0,refined=0,samples=0,worstX=0,worstY=0;
            float worst=0,unrefined=0;
            float Contact(int x,int y)
            {
                int height=sea.Grade(x,y);
                var point=RidgeField.World(x,y,map.Station);
                point.y=height*.001f;
                var ray=new Ray(point+Vector3.up*8,Vector3.down);
                float limit=ValleyScene.GroundLimit(ray,map,(map.MainY-sea.ShelfTop)*.001f);
                Check(ground.Raycast(ray,out var hit,limit),$"{map.Code} missed headland at {x},{y}");
                return Mathf.Abs(hit.point.y-point.y)*1000;
            }
            // Sample a real exposed face from each side. A low light
            // segment must meet both the collider and the visible caster,
            // while a ray above the summit stays clear.
            const int eye=RidgeTactics.SensorHeight,step=RidgeMap.ReliefPitch/8;
            foreach(int side in new[]{-1,1})
            {
                bool crossed=false;
                foreach(var peak in sea.OutcropPeaks)
                {
                    if(sea.RockRise(peak.X,peak.Y)<=2*eye) continue;
                    int y=peak.Y,reach=step;
                    while(reach<=RidgeCoast.DockHalf && sea.RockRise(peak.X-side*reach,y)>0) reach+=step;
                    int lane=peak.X-side*reach;
                    if(reach>RidgeCoast.DockHalf || Math.Abs(lane-origin)>=sea.SideStart ||
                        sea.Wet(lane,y) || map.Grade(lane,y)!=RidgeCoast.BankHeight) continue;
                    int first=0,rise=0;
                    float error=0;
                    for(int d=0;d<=reach;d+=step)
                    {
                        int x=lane+side*d;
                        rise=map.Grade(x,y)-RidgeCoast.BankHeight;
                        bool mineral=ValleyTerrain.ForeshoreSlate(map,sea,x,y,out float slate);
                        error=Mathf.Max(error,Contact(x,y));
                        Check(!sea.Wet(x,y) && rise==sea.RockRise(x,y) && error<10 &&
                            mineral==(rise>0) && (mineral || slate==0) && (rise==0 || d>0),
                            $"{map.Code} exposed face {x},{y} rise={rise} mineral={mineral} error={error:F3}mm");
                        if(rise>0 && first==0) first=d;
                    }
                    Check(first>0 && rise>2*eye,$"{map.Code} missing slope transition on side {side}");
                    var start=RidgeField.World(lane,y,map.Station);
                    start.y=lip+2*eye*.001f;
                    var axis=new Vector3(side*reach,-eye,0)*.001f;
                    bool shaded=ground.Raycast(new Ray(start,axis),out var hit,axis.magnitude);
                    start.y=ground.sharedMesh.bounds.max.y+2*eye*.001f;
                    Check(shaded && !ground.Raycast(new Ray(start,axis),out _,axis.magnitude),
                        $"{map.Code} wrong crest shadow geometry on side {side}, shaded={shaded}");
                    int k=indices.Length-(int)ground.sharedMesh.GetIndexCount(0)+3*hit.triangleIndex;
                    int a=indices[k],b=indices[k+1],c=indices[k+2];
                    var w=hit.barycentricCoordinate;
                    var cast=w.x*vertices[a]+w.y*vertices[b]+w.z*vertices[c];
                    Check(a>=tail && b>=tail && c>=tail && (cast-hit.point).sqrMagnitude<.000001f,
                        $"{map.Code} visual crest caster at {cast} missed contact {hit.point}");
                    crossed=true;
                    break;
                }
                Check(crossed,$"Missing exposed approach from side {side} on {map.Code}.");
            }
            void Rise(int a,int b,int bank)
            {
                int x=chart.X[a],y=chart.Y[b];
                int rise=sea.RockRise(x,y);
                if(rise<=0)return;
                if(!summits.TryGetValue(bank,out var old) || rise>old.Rise)summits[bank]=(x,y,rise);
                if(a+1>=chart.X.Length || b+1>=chart.Y.Length || chart.Split(a,b,out _) ||
                    chart.X[a+1]-x<2 || chart.Y[b+1]-y<2)return;
                x+=(chart.X[a+1]-x)/2;
                y+=(chart.Y[b+1]-y)/2;
                if(sea.Wet(x,y) || sea.RockRise(x,y)<=0)return;
                // Reconstruct the former, shorter unrefined diagonal at
                // exact centres. It must still fail on the same profile.
                if(((chart.X[a+1]-chart.X[a])&1)==0 && ((chart.Y[b+1]-chart.Y[b])&1)==0)
                {
                    int u=sea.Grade(chart.X[a],chart.Y[b]),v=sea.Grade(chart.X[a+1],chart.Y[b]);
                    int s=sea.Grade(chart.X[a+1],chart.Y[b+1]),t=sea.Grade(chart.X[a],chart.Y[b+1]);
                    float chord=Mathf.Abs(u-s)<=Mathf.Abs(v-t) ? (u+s)*.5f : (v+t)*.5f;
                    unrefined=Mathf.Max(unrefined,Mathf.Abs(chord-sea.Grade(x,y)));
                }
                float error=Contact(x,y);
                if(error>worst) { worst=error; worstX=x; worstY=y; }
                samples++;
                interior|=bank;
            }
            int tips=0,fronts=0,inland=0,split=0;
            foreach(int i in indices)
            {
                var p=vertices[i];
                int bank=p.x<0 ? 1 : 2;
                // Both adjacent chords must meet in the same projecting
                // brow. Two copies of the top normal alone cannot pass.
                if(i<tail && uv[i].w==21 && uv[i].y==0 && uv[i].x>=0 && p.y>lip+.12f &&
                    points.TryGetValue(Mathf.RoundToInt(1000*p.x),out float at) &&
                    p.z>at+.34f && seen.Add(i) && !corners.Add(p))
                    tips|=bank;
                if(colors[i].a==0)continue;
                Check(i>=tail && Eligible(p,uv[i]),$"{map.Code} exposed stone outside the dry cape at {p}");
                if(!seen.Add(i))continue;
                Vector3 n=normals[i-tail];
                Check(n.y>=Mathf.Max(Mathf.Abs(n.x),Mathf.Abs(n.z)),
                    $"{map.Code} exposed bed normal outside ground projection {n} at {p}");
                int tolerance=0;
                if(!seams.TryGetValue(new Vector2(p.x,p.z),out var original))
                {
                    int x=origin+Mathf.RoundToInt(1000*p.x),y=map.MainY-Mathf.RoundToInt(1000*p.z);
                    int a=Array.BinarySearch(chart.X,x),b=Array.BinarySearch(chart.Y,y);
                    bool grid=Station(p,a,b);
                    if(grid)original=chart.Band[a,b].Deposit;
                    else
                    {
                        // The midpoint inherits the four real samples, not
                        // another mineral scan. Allow only byte rounding
                        // in the two successive interpolation directions.
                        float sx=origin+p.x/.001f,sy=map.MainY-p.z/.001f;
                        int Below(int found,float at,int rounded)=>found<0 ? ~found-1 :
                            found-(at<rounded ? 1 : 0);
                        a=Below(a,sx,x);
                        b=Below(b,sy,y);
                        Check(a>=0 && a+1<width && b>=0 && b+1<chart.Y.Length &&
                            chart.Dry[a,b] && !chart.Split(a,b,out _),$"{map.Code} refined wet cell at {p}");
                        float u=(sx-chart.X[a])/(chart.X[a+1]-chart.X[a]);
                        float v=(sy-chart.Y[b])/(chart.Y[b+1]-chart.Y[b]);
                        Color32 Row(int n)=>Color32.Lerp(chart.Band[a,n].Deposit,chart.Band[a+1,n].Deposit,u);
                        original=Color32.Lerp(Row(b),Row(b+1),v);
                        tolerance=2;
                        refined++;
                    }
                    if(p.y>lip)
                    {
                        Check(Mathf.Abs(p.y-sea.Grade(x,y)*.001f)<.001f,$"{map.Code} ungrounded exposed bed at {p}");
                        if(Math.Abs(x-origin)<sea.SideStart)forest|=bank;
                        if(grid)Rise(a,b,bank);
                    }
                }
                else
                {
                    Check(p.y==lip,$"{map.Code} raised landing lip at {p}");
                    split|=bank;
                }
                var c=colors[i];
                Check(Math.Abs(c.r-original.r)<=tolerance && Math.Abs(c.g-original.g)<=tolerance &&
                    Math.Abs(c.b-original.b)<=tolerance,
                    $"{map.Code} exposure rewrote sediment, cover or reach at {p}");
                if (p.y==lip && Mathf.Abs(p.x)<sea.SideStart*.001f)
                {
                    Check(n==Vector3.up && !Eligible(p,new Vector4(service*.001f-.01f,1,uv[i].z,21)),
                        $"{map.Code} raised a flat bed or accepted it inside the service apron at {p}");
                    if (c.a>=128) fans|=bank;
                }
                if(c.a>=192 && uv[i].x<1)fronts|=bank;
                if(c.a>=64 && uv[i].x>3)inland|=bank;
            }
            int both=(1<<RidgeMap.Banks)-1;
            {
                Check(interior==both && summits.Count==RidgeMap.Banks,
                    $"{map.Code} no exposed headland interior={interior} summits={summits.Count}");
                foreach(var t in summits.Values)
                {
                    float error=Contact(t.X,t.Y);
                    Check(error<1 && t.Rise-error>1,
                        $"{map.Code} summit {t.X},{t.Y} rise={t.Rise}mm error={error}mm");
                    Debug.Log($"Headland knot {map.Code} {t.X},{t.Y} rise={t.Rise}mm error={error:F3}mm");
                }
                Check(forest==both && refined>0,$"{map.Code} unregistered forest={forest}, refined={refined}");
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    var peak=sea.SpurPeak(bank);
                    float error=Contact(peak.X,peak.Y);
                    Check(sea.RockRise(peak.X,peak.Y)>0 && error<10,$"{map.Code} peak {bank} error={error}mm");
                }
                Debug.Log($"Headland cells {map.Code} count={samples} exposedMidpoints={refined} " +
                    $"coarse={unrefined:F3}mm worst={worst:F3}mm at {worstX},{worstY}");
                Check(unrefined>10 && worst<10,$"{map.Code} headland contact coarse={unrefined}, actual={worst} mm");
            }
            // A hard cut to a fixed turf colour made the survey envelope
            // visible. Exercise the actual contact mesh and its wet control
            // in this existing bake, without a second UV copy of the bed.
            static bool Bound(float lane,int opening)=>
                Mathf.Abs(lane-(1+opening/1000f))<.00001f;
            int open=0;
            for(int i=tail;i<vertices.Length;i++)
            {
                var p=vertices[i];
                int x=origin+Mathf.RoundToInt(p.x*1000);
                int y=map.MainY-Mathf.RoundToInt(p.z*1000);
                int opening=p.y>ValleyFall.Water ? map.MeadowLight(x,y) : 0;
                if(uv[i].w!=21 || !Bound(uv[i].y,opening))
                    throw new InvalidOperationException($"{map.Code} cape {p} expected opening {opening}, got {uv[i]}");
                if(opening>0)open|=p.x<0 ? 1 : 2;
            }
            Check(open==both && Bound(1,0) && Bound(2,1000) && !Bound(1,1000) && !Bound(2,0),
                $"{map.Code} lost dry meadow or accepted wet meadow light");
            using(var beds=Mesh.AcquireReadOnlyMeshData(submerged))
            {
                const VertexAttribute lane=VertexAttribute.TexCoord0;
                int stream=submerged.GetVertexAttributeStream(lane);
                int stride=submerged.GetVertexBufferStride(stream)/sizeof(float);
                int offset=submerged.GetVertexAttributeOffset(lane)/sizeof(float);
                var data=beds[0].GetVertexData<float>(stream);
                for(int i=0;i<submerged.vertexCount;i++)
                    if(!Bound(data[i*stride+offset+1],0))
                        throw new InvalidOperationException($"{map.Code} dry meadow light in submerged bed at {i}");
            }
            Check(submerged.colors32.All(c=>c.a==0),$"{map.Code} mineral mask in submerged bed");
            Check(tips==both && fronts==both && inland==both && split==both,
                $"{map.Code} broken formation tips={tips} fronts={fronts} inland={inland} split={split}");
            var example=new Vector3((sea.SideStart+RidgeCoast.DockHalf)*.001f,lip,0);
            var land=new Vector4(0,1,lip-ValleyFall.Water,21);
            Check(Eligible(example,land) && !Eligible(example,land-new Vector4(0,1,0,0)) &&
                !Eligible(new Vector3(sea.SideStart*.001f,lip,0),land) &&
                !Eligible(example-Vector3.up,land),"Cape controls missed the wet face, apron or false grade.");
            Debug.Log($"Cape beds {map.Code} tips={tips} fronts={fronts} inland={inland} split={split} " +
                $"dryVertices={ground.sharedMesh.vertexCount} dryTriangles={ground.sharedMesh.GetIndexCount(0)/3}");
        }

        // Look for actual ledge vertices beyond the old turned front plane.
        // Merely retaining the unused original vertices is harmless. Inspect
        // referenced triangles and require their lowered replacements.
        private static void CheckWetLedge(RidgeMap map,ShoreSite site,List<ValleyMesh.Apron> cuts)
        {
            var bank=CheckedEstuary(map).Bank;
            var mesh=bank.Surface.Bake("Survey ledge",true);
            Mesh? clipped=null;
            try
            {
                var vertices=mesh.vertices;
                var ledge=new HashSet<int>();
                var lowered=new HashSet<Vector3>();
                var origin=RidgeField.World(site.X,site.Y,map.Station);
                var normal=site.Normal;
                foreach(int i in mesh.triangles)
                {
                    var p=vertices[i];
                    double x=site.X+(p.x-origin.x)*1000,y=site.Y-(p.z-origin.z)*1000;
                    double wet=(x-site.X)*normal.X+(y-site.Y)*normal.Y;
                    if(wet<=0 || wet>=ValleyTerrain.TalusReach-2)continue;
                    if(Math.Abs(site.Across(x,y))>=4000 ||
                       site.Along(x,y)<=ValleyTerrain.TalusReach+2) continue;
                    ledge.Add(i);
                    lowered.Add(p-Vector3.up*.94f);
                }
                Check(ledge.Count>0,$"No exposed wet ledge at {site.Heading}.");
                clipped=bank.Surface.WithoutAprons(cuts).Bake("Cut ledge",true);
                var output=clipped.vertices;
                foreach(int i in clipped.triangles)
                {
                    Check(!ledge.Contains(i),"A wet ledge survived the dock cut.");
                    lowered.Remove(output[i]);
                }
                Check(lowered.Count==0,"The toe lost its submerged floor.");
                Debug.Log($"Tidal wet ledge bearing={site.Heading} lowered={ledge.Count}");
            }
            finally
            {
                if(clipped!=null) Object.DestroyImmediate(clipped);
                Object.DestroyImmediate(mesh);
            }
        }

        // A visible stratum pierced the starboard paving about eight
        // metres from the centre of DockCU. Stage small detached chips,
        // including controls on either side of the rated wing and rear.
        private static void CheckPaving(RidgeMap map,ShoreSite site,ValleyMesh.Apron cut,ValleyMesh.Apron narrow,
            bool shoe=true)
        {
            var source=new ValleyMesh();
            var probes=new List<(Vector3 point,bool removed,bool lowered)>();
            int Corner(int u,int v,bool lower,float material=-1,float top=0)
            {
                const float height=RidgeCoast.BankHeight*.001f+.12f;
                var p=site.At(v,u);
                var world=RidgeField.World(p.X,p.Y,map.Station);
                world.y=height;
                probes.Add((world,lower,lower && material!=-1));
                return source.Add(world,Vector3.up,new Color32(91,97,99,0),
                    new Vector4(material,top,height-ValleyFall.Water,21));
            }
            void Chip(int x,int z,bool lower,float material=-1,float top=0)
            {
                int Add(int u,int v)=>Corner(u,v,lower,material,top);
                source.Face(Add(x,z),Add(x,z+35),Add(x+35,z));
            }
            var pier=site.Pier;
            // A detached course erupted through the port plate in DockFS.
            // Probe its centre plus the unbroken dry bearing at the loading toe.
            Chip(-7900,-3500,true);
            Chip(0,-430,shoe,0,1);
            foreach(int side in new[]{-1,1})
            {
                Chip(side*7800,-1000,true);
                Chip(side*(pier.DockHalf-100),-pier.DryLength/3,true);
                Chip(side*(pier.DockHalf+100),-pier.DryLength/3,true);
                Chip(side*7800,-pier.DryLength+100,true);
                Chip(side*7800,-pier.DryLength-100,true);
                {
                    // The Cullane drive exposed the gap between the hull
                    // and the galvanised channel 425 mm beyond the sill.
                    // Check rear and side drains, their underlying receiver,
                    // both outside edges and the unaffected offshore width.
                    Chip(side*6800,-pier.DryLength-425,true);
                    Chip(side*7000,-pier.DryLength-425,false,0,1);
                    Chip(side*(pier.DockHalf+425),-pier.DryLength/2,true);
                    Chip(side*(pier.DockHalf+2500),-pier.DryLength/2,true);
                    Chip(side*(pier.DockHalf+2700),-pier.DryLength/2,false);
                    Chip(side*8200,-pier.DryLength-2100,true);
                    Chip(side*8200,-pier.DryLength-2300,false);
                    Chip(side*(pier.DockHalf+425),pier.WetLength/2,false);
                    // One fragment crosses both cuts. Preserve only its
                    // unoccupied wet corner, even at an oblique bearing.
                    source.Face(Corner(side*(pier.DockHalf+425),-540,true),
                        Corner(side*(pier.DockHalf-310),480,true),
                        Corner(side*(pier.DockHalf+425),480,false));
                }
                Chip(side*7100,-1000,false,0);
                Chip(side*6800,-1000,false,0,1);
                {
                    // A high detached course would pierce the installed
                    // slip beyond the old 560 mm cutoff. The dry bearing
                    // under that same triangle must remain untouched.
                    Chip(side*2200,pier.WetLength/2,true);
                    Chip(side*2400,pier.WetLength/2,false,0,1);
                    Chip(side*6400,pier.WetLength-100,true);
                    Chip(side*6400,pier.WetLength+100,false);
                }
            }
            bool Matches(ValleyMesh.Apron apron)
            {
                var mesh=source.WithoutAprons(new List<ValleyMesh.Apron>{apron}).Bake("Dock paving",true);
                try
                {
                    var vertices=mesh.vertices;
                    var indexed=new HashSet<Vector3>();
                    foreach(int i in mesh.triangles) indexed.Add(vertices[i]);
                    foreach(var (point,removed,lowered) in probes)
                        if (indexed.Contains(point)==removed ||
                            indexed.Contains(point-Vector3.up*.94f)!=lowered) return false;
                    return true;
                }
                finally { Object.DestroyImmediate(mesh); }
            }
            Check(!Matches(narrow) && Matches(cut),$"Incorrect stone under dock wings at {site.Heading}");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TidalCutsFollowInstalledDock()
        {
            static void Verify(int seat,int bearing,bool wide=false,bool deep=false)
            {
                var (report,unit,site)=TidalFixture(seat,bearing,wide,deep);
                var map=report.Layout;
                bool scaled=wide || deep;
                var cuts=new List<ValleyMesh.Apron>();
                void Expect(int count)
                {
                    ValleyScene.ObserveAprons(report,cuts);
                    Check(cuts.Count==count,$"Tidal report mismatch bearing={bearing} scaled={scaled} expected={count}.");
                }
                Expect(1);
                var installed=cuts.Single();
                Expect(1);
                Check(installed.Same(cuts.Single()),"Unchanged bearing invalidated the tidal batch.");
                Check(map.Coast!.TryDock(site.X,site.Y,out var normal),"Missing axis control.");
                Rect Area(int back,int width)
                {
                    var box=normal.Bounds(back,ValleyTerrain.TalusReach,width);
                    var min=RidgeField.World(box.L,box.B,map.Station);
                    var max=RidgeField.World(box.R,box.T,map.Station);
                    return Rect.MinMaxRect(min.x,min.z,max.x,max.z);
                }
                var ramp=Area(-1450,4050);
                var old=new ValleyMesh.Apron(ramp,Area(-RidgeCoast.DryLength,RidgeCoast.DockHalf));
                bool oriented=bearing%900!=0 || (site.DX!=0 && site.DY!=0) || scaled;
                Check(!installed.Same(old) && installed.FullPier && installed.Firm.HasValue &&
                    installed.Oriented==oriented,"Incorrect full pier or cardinal tidal bounds.");
                var narrow=new ValleyMesh.Apron(ramp,ramp);
                Check(!installed.Same(narrow),"Missing dock wing footprint in presentation cache");
                CheckPaving(map,site,installed,narrow);

                var centre=RidgeField.World(site.X,site.Y,map.Station);
                var floor=TidalFloor(centre);
                bool Matches(ValleyMesh.Apron cut)
                {
                    var mesh=floor.WithoutAprons(new List<ValleyMesh.Apron>{cut}).Bake("Installed tidal cut",true);
                    var owner=new GameObject("Tidal clip test");
                    try
                    {
                        var collider=owner.AddComponent<MeshCollider>();
                        collider.sharedMesh=mesh;
                        bool Lowered(int forward,int across)
                        {
                            var p=site.At(forward,across);
                            var origin=RidgeField.World(p.X,p.Y,map.Station)+Vector3.up;
                            Check(collider.Raycast(new Ray(origin,Vector3.down),out var hit,3),
                                "Tidal clip opened a hole.");
                            return hit.point.y<-.5f;
                        }
                        // Shore-normal reach stays fixed while both side
                        // walls and the rear follow the installed shoe.
                        var n=site.Normal;
                        double cosine=site.Along(site.X+n.X,site.Y+n.Y);
                        double Front(int across)
                        {
                            var p=site.At(0,across);
                            double projected=(p.X-site.X)*n.X+(p.Y-site.Y)*n.Y;
                            return (ValleyTerrain.TalusReach-projected)/cosine;
                        }
                        // An oblique bank can truncate one wall behind the lip.
                        // Test width on a full cross-section of the unscaled
                        // and scaled shoes. Never use the cut as its own oracle.
                        const int outside=4700;
                        double nearest=Math.Min(Front(-outside),Front(outside));
                        int section=(int)Math.Round((-1450+nearest)/2);
                        Check(-1450<section && section<nearest,
                            $"No complete shoe section at {site.Heading} on {map.Code}.");
                        foreach(int side in new[]{-1,1})
                        {
                            int x=3850*side;
                            double edge=Front(x);
                            if(!Lowered((int)Math.Round(edge)-20,x) || Lowered((int)Math.Round(edge)+20,x))return false;
                            var p=site.At(section);
                            var q=site.At(section,side*1000);
                            var origin=RidgeField.World(p.X,p.Y,map.Station);
                            var direction=RidgeField.World(q.X,q.Y,map.Station)-origin;
                            if(!collider.Raycast(new Ray(origin-Vector3.up*.45f,direction),out var wall,6) ||
                                Mathf.Abs(wall.distance-(wide ? 4.455f : 4.05f))>.005f)return false;
                            if(Lowered(section,side*4280)!=wide || Lowered(section,side*outside) ||
                                !Lowered(-1300,x) || Lowered(-1750,x))return false;
                        }
                        return Lowered(-1520,330)==deep && !Lowered(-1800,330);
                    }
                    finally { Object.DestroyImmediate(owner);Object.DestroyImmediate(mesh); }
                }
                Check(Matches(installed),$"Dock cut missed bearing={bearing}, scaled={scaled}.");
                if(oriented)
                    Check(!Matches(old),"A fixed bank rectangle passed a changed dock.");
                if(bearing!=0 && !scaled) CheckWetLedge(map,site,cuts);
                {
                    unit.Heading=(site.Heading+1800)%3600;
                    Expect(0);
                    unit.Heading=site.Heading;
                }
                unit.BuildTotal=10;
                unit.BuildTicks=unit.BuildTotal/2;
                Expect(0);
                unit.BuildTicks=1;
                Expect(0);
                report.SwitchPairedViewer(1-seat);
                Expect(0);
                unit.BuildTicks=0;
                Expect(1);
                unit.Seat=1-seat;
                Expect(1);
                Check(!cuts[0].Same(installed) && !cuts[0].CutShoe,"Far Shore loaded a Custodian excavation.");
                CheckPaving(map,site,cuts[0],narrow,shoe:false);
                unit.Seat=seat;
                unit.Health=0;
                Expect(0);
                unit.Health=1;
                report.Units=Array.Empty<Contact>();
                Expect(0);
            }
            Verify(0,0);
            Verify(0,73);
            Verify(1,3527);
            Verify(0,0,wide:true);
            Verify(0,0,deep:true);
            Verify(1,3527,wide:true,deep:true);
            foreach(int bearing in new[]{0,73})
            {
                var (report,unit,site)=TidalFixture(0,bearing);
                var observed=new List<ValleyMesh.Apron>();
                ValleyScene.ObserveAprons(report,observed);
                var pier=observed.Single();
                bool oriented=bearing%900!=0 || (site.DX!=0 && site.DY!=0);
                Check(pier.FullPier && pier.Oriented==oriented,"Missing full estuary slip.");
                Check(pier.Firm.HasValue,"Missing dry service clearance.");
                var old=new ValleyMesh.Apron(pier.Area,oriented ? pier.Area : pier.Paving,true);
                Check(!pier.Same(old),"Paved landing change retained the old hull-only cut.");
                CheckPaving(report.Layout,site,pier,old);
                unit.Seat=1;
                ValleyScene.ObserveAprons(report,observed);
                var flush=observed.Single();
                Check(!flush.Same(pier) && flush.FullPier && !flush.CutShoe,
                    "Reusing the same berth retained the wrong ground cut.");
                CheckPaving(report.Layout,site,flush,pier,shoe:false);
            }
            Debug.Log("Tidal dock cuts passed cardinal, both bearings, scaled, hidden and inverted controls.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TidalProbeRestoresViewer()
        {
            var map=RidgeMap.Generate(68231).WithSites(Array.Empty<RidgeSite>());
            var (report,_,site)=InstalledDock(map,Berth(map,null,73));
            var occupied=map.WithSites(new[]{RidgeSiting.Site(map,1,site.Region,Hull.Dock,site.X,site.Y,site.Heading)});
            Check(!occupied.Fits(RidgeSiting.Site(occupied,2,site.Region,Hull.Dock,site.X,site.Y,site.Heading)) &&
                !map.Coast.TryDock(site.X,site.Y,out _,heading:(site.Heading+1800)%3600),
                "An occupied or reversed tidal installation passed.");
            bool missing=false;
            int vetoes=0;
            try { Berth(report.Layout,null,73,_=>{ vetoes++; return false; }); }
            catch(InvalidOperationException e) when(e.Message.StartsWith("Missing tidal test site ")) { missing=true; }
            Check(vetoes>0 && missing,"A missing test berth was replaced or accepted despite a veto.");
            var cuts=new List<ValleyMesh.Apron>();
            ValleyScene.ObserveAprons(report,cuts);
            Check(cuts.Count==1,"Late probe needs an owner's observed dock.");
            var lip=RidgeField.World(site.X,site.Y,report.Layout.Station);
            var floor=TidalFloor(lip);
            var owner=new GameObject("Tidal probe");
            var probe=new GameObject("Late probe").AddComponent<Camera>();
            var lens=new GameObject("Seat view").AddComponent<Camera>();
            var leaves=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            var apron=new Material(leaves);
            var stoneGrid=new Vector4(1,2,3,4);
            var apronGrid=new Vector4(2,3,4,5);
            var wearGrid=new Vector4(-12,13,.75f,16);
            leaves.SetVector("_WearGrid",wearGrid);
            leaves.SetVector("_FootingGrid",stoneGrid);
            apron.SetVector("_FootingGrid",apronGrid);
            var direct=new RidgePlanting.Submissions(leaves,leaves,false);
            // An unused, non-instanced wood slot keeps the combined draw on
            // the CPU. Observe Submit at its graphics sink without a drawable.
            apron.enableInstancing=false;
            var supported=new RidgePlanting.Submissions(apron,leaves,true);
            var original=floor.Bake("Public shore");
            var visible=floor.WithoutAprons(cuts).Bake("Private cut");
            var ground=floor.Bake("Picker",true);
            const string clock="_ValleySeconds";
            float savedSeconds=Shader.GetGlobalFloat(clock);
            var savedClimate=Shader.GetGlobalVector(RidgeWeather.Climate);
            float savedWaterCount=Shader.GetGlobalFloat(RidgeEffects.WaterCount);
            var deckRows=Shader.GetGlobalTexture(DeckShelter.RowsId);
            var deckBounds=Shader.GetGlobalVector(DeckShelter.BoundsId);
            var cover=new DeckShelter(1);
            try
            {
                probe.enabled=lens.enabled=false;
                int surveyBit=1<<RidgePlanting.SurveyLayer;
                lens.cullingMask &= ViewRig.ViewerMask(false);
                Check((lens.cullingMask&surveyBit)==0 && (ViewRig.ViewerMask(true)&surveyBit)==0,
                      "A gameplay lens could see the probe-only plants.");
                lens.aspect=1;
                lens.transform.SetPositionAndRotation(lip+new Vector3(0,1,-4),Quaternion.Euler(14,0,0));
                var (filter,collider)=ValleyScene.AttachTidalBank(owner,ground,visible);
                var strand=new RidgePlanting(leaves,owner.layer);
                var tile=new ValleyMesh();
                tile.AddStand("StrandSedge",Matrix4x4.Translate(lip));
                tile.AddStand("StrandSedge",Matrix4x4.Translate(lip+Vector3.right));
                // A close offscreen sedge can still cast. Place the third one
                // beyond its authored casting tier, but inside the public cube.
                var group=RidgeKit.RequirePrefab("StrandSedge").GetComponent<LODGroup>();
                var lods=group.GetLODs();
                float projected=QualitySettings.lodBias/(2*Mathf.Tan(lens.fieldOfView*Mathf.Deg2Rad*.5f));
                var scale=group.transform.localScale;
                float diameter=group.size*Mathf.Max(scale.x,Mathf.Max(scale.y,scale.z));
                Check(lods.Length>1 && lods[0].screenRelativeTransitionHeight>0 &&
                    lods[lods.Length-1].screenRelativeTransitionHeight==0,"Missing distant sedge tier.");
                float radius=diameter*projected/lods[0].screenRelativeTransitionHeight;
                var remote=lip+Vector3.right*Mathf.Max(8,Mathf.Ceil(radius+diameter));
                tile.AddStand("StrandSedge",Matrix4x4.Translate(remote));
                strand.Add(tile,owner.transform);
                var rotation=lens.transform.rotation;
                lens.transform.LookAt(remote);
                int distantRows=0;
                strand.Inspect(lens,QualitySettings.lodBias,(settings,_,poses,start,n)=>{
                    for(int i=start;i<start+n;i++)
                        if(poses[i].m03==remote.x && settings.shadowCastingMode==ShadowCastingMode.Off) distantRows++;
                });
                lens.transform.rotation=rotation;
                Check(distantRows==1,"Missing noncasting plant outside the restored view.");
                // An ordinary stand and the viewer-specific ground share one
                // ordered submission after the last static face.
                var ordinary=new RidgePlanting(leaves,owner.layer);
                var garden=new ValleyMesh();
                garden.AddStand("StrandSedge",Matrix4x4.Translate(lip-Vector3.right));
                ordinary.Add(garden,owner.transform);
                var origins=new[]{lip+Vector3.up};
                var lamp=owner.AddComponent<Light>();
                lamp.type=LightType.Spot;
                var lights=new List<(Light,Vector3)>{(lamp,lip)};
                ValleyScene.SetShopShadows(lights,lens.transform.position);
                float nearStrength=lamp.shadowStrength;
                Check(nearStrength>0 && lamp.shadows==LightShadows.Soft,"Missing near lamp control.");
                var sun=lens.gameObject.AddComponent<Light>();
                sun.enabled=false;
                sun.type=LightType.Directional;
                const float publicLight=2,liveLight=.75f,late=47.25f;
                var warmKey=new Color(1,.875f,.75f);
                var cool=new Color(.5f,.75f,1);
                sun.color=cool;
                sun.intensity=liveLight;
                Shader.SetGlobalFloat(clock,late);
                var climate=new Vector4(0,.75f,1,0);
                Shader.SetGlobalVector(RidgeWeather.Climate,climate);
                var outgoing=probe.gameObject.AddComponent<Light>();
                outgoing.type=LightType.Spot;
                var observers=new RidgeField.ObserverLights();
                observers.Add(outgoing);
                observers.Add(sun); // Already disabled, must remain disabled.
                observers.Add(null);
                // Water stays public. Previous wakes and the impact count do not.
                var foam=new GameObject("Observed foam",typeof(ParticleSystem));
                foam.transform.SetParent(probe.transform,false);
                foam.layer=4;
                var wake=foam.GetComponent<ParticleSystemRenderer>();
                wake.enabled=true;
                observers.AddWake(wake);
                observers.AddWake(null);
                Shader.SetGlobalFloat(RidgeEffects.WaterCount,2);
                var strips=new List<Transform>();
                cover.Begin();
                cover.Add(lip,Vector3.right,1);
                cover.Publish();
                var liveRows=Shader.GetGlobalTexture(DeckShelter.RowsId);
                var liveBounds=Shader.GetGlobalVector(DeckShelter.BoundsId);
                Check(liveRows!=null && liveBounds.x==1,"Missing viewer shelter for the cut control.");
                var publicMap=report.Layout.Survey;
                var reported=publicMap;
                // One pair per public crossing in survey slot order. No
                // field permits, stale viewer states or assumed first slot.
                for(int slot=0;slot<publicMap.PublicCount;slot++)
                    for(int end=0;end<2;end++)
                    {
                        var light=new GameObject($"Reported span {slot} strip {end}");
                        light.transform.SetParent(owner.transform,false);
                        strips.Add(light.transform);
                    }
                var prior=new bool[strips.Count];
                void SetReport(bool closed)
                {
                    reported=closed && publicMap.PublicCount>0
                        ? publicMap.WithPassages(publicMap.OpenMask.Without(publicMap.PublicCount-1))
                        : publicMap;
                    for(int i=0;i<strips.Count;i++)
                    {
                        prior[i]=reported.Open(i/2);
                        strips[i].gameObject.SetActive(prior[i]);
                    }
                }
                bool MatchStrips(bool survey)
                {
                    for(int slot=0;slot<publicMap.PublicCount;slot++)
                        for(int end=0;end<2;end++)
                        {
                            int index=slot*2+end;
                            if(strips[index].gameObject.activeSelf!=(survey ? publicMap.Open(slot) : prior[index]))
                                return false;
                        }
                    return strips.Count==2*publicMap.PublicCount;
                }
                SetReport(true);
                ValleyScene.ProbeTerrain Terrain(List<Transform>? mounted=null) =>
                    new(filter,original,leaves,apron,lights,lens.transform.position,sun,publicLight,warmKey,
                        mounted??strips,reported);
                // The public lamp list is empty while the first cut mounts.
                // A survey must also restore independently masked mates.
                var dark=Terrain(new List<Transform>());
                dark.ShowSurvey(true);
                dark.ShowSurvey(false);
                Check(MatchStrips(false),"Empty public lighting changed a live strip.");
                if(strips.Count>0)
                {
                    prior[0]=!prior[0];
                    strips[0].gameObject.SetActive(prior[0]);
                }
                void CheckSurveyLight() =>
                    Check(leaves.GetVector("_WearGrid")==Vector4.zero && !outgoing.enabled &&
                        !wake.enabled && Shader.GetGlobalFloat(RidgeEffects.WaterCount)==0 &&
                        !sun.enabled && lamp.enabled && sun.color.Equals(warmKey) && sun.intensity==publicLight && Shader.GetGlobalFloat(clock)==0 &&
                        Shader.GetGlobalVector(RidgeWeather.Climate).Equals(Vector4.zero) &&
                        Shader.GetGlobalVector(DeckShelter.BoundsId).Equals(Vector4.zero) &&
                        Shader.GetGlobalTexture(DeckShelter.RowsId)==null &&
                        MatchStrips(true),
                        "Retained survey inherited the first observer's lighting, bridge, weather or landscape clock.");
                void CheckViewerLight() =>
                    Check(leaves.GetVector("_WearGrid").Equals(wearGrid) && outgoing.enabled &&
                        wake.enabled && Shader.GetGlobalFloat(RidgeEffects.WaterCount)==2 &&
                        !sun.enabled && lamp.enabled && sun.color.Equals(cool) && sun.intensity==liveLight && Shader.GetGlobalFloat(clock)==late &&
                        Shader.GetGlobalVector(RidgeWeather.Climate).Equals(climate) &&
                        Shader.GetGlobalVector(DeckShelter.BoundsId).Equals(liveBounds) &&
                        Shader.GetGlobalTexture(DeckShelter.RowsId)==liveRows &&
                        MatchStrips(false),
                        "Returning observer lost the live lighting, bridge, weather or landscape clock.");
                bool reserved=false;
                try { _=new RidgePlanting(leaves,RidgePlanting.SurveyLayer); }
                catch(ArgumentOutOfRangeException) { reserved=true; }
                Check(reserved,"Viewer plants claimed the reserved probe layer.");
                // Filtering after remapping would bake moving poses or the
                // river proxy into every face. Both must survive restoration.
                foreach(int layer in new[]{8,RiverMirror.Return})
                {
                    var excluded=new RidgePlanting(leaves,layer);
                    excluded.Add(garden,owner.transform);
                    int rows=0;
                    direct.InspectSubmission=(settings,mesh,poses,start,count)=>
                    {
                        Check(settings.layer==layer && settings.camera==lens,"Excluded stand escaped into the survey.");
                        rows+=count;
                    };
                    direct.InspectPublic=(_,_,_,_,_)=>throw new InvalidOperationException("Excluded layer was observed.");
                    direct.Begin(lens,false,true);
                    direct.Add(excluded);
                    bool denied=false;
                    try { direct.SubmitSurvey(lens.cullingMask,origins); }
                    catch(InvalidOperationException e) when(e.Message.StartsWith("Missing public probe")) { denied=true; }
                    Check(denied && direct.Deferred && !direct.SurveyStarted,"Capture accepted a gameplay mask.");
                    // Failure closes the generation. A fresh one must reject
                    // multiple origins and then accept a single public slot.
                    direct.Begin(lens,false,true);
                    direct.Add(excluded);
                    denied=false;
                    try { direct.SubmitSurvey(RidgeField.SurveyMask,new[]{origins[0],origins[0]+Vector3.right}); }
                    catch(InvalidOperationException e) when(e.Message.StartsWith("One public probe")) { denied=true; }
                    Check(denied && direct.Deferred && !direct.SurveyStarted,"Multiple probe admissions.");
                    direct.Begin(lens,false,true);
                    direct.Add(excluded);
                    RidgeField.CaptureSurvey(Terrain(),direct,probe,origins,observers,(camera,count)=>
                        Check(rows==0 && (camera.cullingMask&(1<<layer))==0,"A filtered owner was submitted."));
                    Check(rows==1,"Filtered stand lost on viewer restoration.");
                }
                foreach(var (plants,pressure,combined) in new[]
                    {(direct,false,false),(supported,true,false),(supported,false,true)})
                foreach(bool masked in new[]{false,true})
                foreach(var (failRender,failRestore) in new[]{(false,false),(true,false),(false,true)})
                {
                    var exclusions=new List<Rect>();
                    if(masked) exclusions.Add(new Rect(lip.x-.2f,lip.z-.2f,.4f,.4f));
                    strand.ClearGround(exclusions,all:true);
                    strand.Inspect(lens,QualitySettings.lodBias,(_,_,_,_,_)=>{});
                    int warm=0;
                    strand.Inspect(lens,QualitySettings.lodBias,(_,_,_,_,count)=>warm+=count);
                    Check(warm==(masked ? 1 : 2),$"Invalid prewarmed strand control. Masked={masked} rows={warm}.");
                    int publicRows=0,privateRows=0,remoteRows=0;
                    void Viewer(RenderParams settings,Mesh mesh,Matrix4x4[] poses,int start,int count)
                    {
                        CheckViewerLight();
                        Check(settings.camera==lens && settings.layer==owner.layer && filter.sharedMesh==visible,
                              "Viewer lost its cut or layer.");
                        for(int i=start;i<start+count;i++)
                        {
                            float x=privateRows==0 ? lip.x-1 : masked || privateRows==2 ? lip.x+1 : lip.x;
                            Check(poses[i].m03==x,"Viewer changed owner order or retained a public stand.");
                            privateRows++;
                        }
                    }
                    var failure=new InvalidOperationException("Probe dispatch control");
                    plants.BeforeRestore=field=>
                    {
                        if(failRestore && field==strand) throw failure;
                    };
                    plants.InspectSubmission=Viewer;
                    plants.InspectPublic=(settings,mesh,poses,start,count)=>
                    {
                        Check(settings.layer==RidgePlanting.SurveyLayer && settings.camera==null &&
                              (probe.cullingMask&surveyBit)!=0,"Static camera lost its private layer.");
                        Check(filter.sharedMesh==original && privateRows==0,"A static face saw private ground.");
                        for(int i=start;i<start+count;i++) if(poses[i].m03==remote.x) remoteRows++;
                        publicRows+=count;
                    };
                    plants.Begin(lens,pressure,true);
                    plants.Add(ordinary);
                    if(masked)
                    {
                        bool refused=false;
                        try { plants.Add(strand); }
                        catch(InvalidOperationException e) when(e.Message.StartsWith("Private ground")) { refused=true; }
                        Check(refused,"A private strand reached the unfiltered static path.");
                    }
                    plants.AddGround(strand);
                    bool early=false;
                    try { plants.Submit(); }
                    catch(InvalidOperationException e) when(e.Message.StartsWith("Viewer submission")) { early=true; }
                    Check(early && !plants.Combining && publicRows==0 && privateRows==0,
                        "Viewer or public rows escaped before the static camera.");
                    bool failed=false;
                    try
                    {
                        RidgeField.CaptureSurvey(Terrain(),plants,probe,origins,observers,(camera,count)=>
                        {
                            CheckSurveyLight();
                            Check(!plants.SurveyStarted && camera==probe && count==origins.Length && filter.sharedMesh==original &&
                                  leaves.GetVector("_FootingGrid").w==0 && apron.GetVector("_FootingGrid").w==0 &&
                                  collider.sharedMesh==ground && publicRows==4 && remoteRows==1 && privateRows==0,
                                  "Late public probe omitted a strand or retained the owner's cut.");
                            if(failRender) throw failure;
                        });
                    }
                    catch(InvalidOperationException e) when(ReferenceEquals(e,failure))
                    {
                        failed=true;
                        Check(privateRows==0 && plants.Deferred,
                            "Failed survey or restoration dispatched partial rows.");
                    }
                    CheckViewerLight();
                    Check(plants.Combining==(combined && !failed),"Probe restoration changed the viewer submission policy.");
                    Check(failed==(failRender || failRestore) && filter.sharedMesh==visible && collider.sharedMesh==ground &&
                          leaves.GetVector("_FootingGrid").Equals(stoneGrid) && apron.GetVector("_FootingGrid").Equals(apronGrid) &&
                          privateRows==(failed ? 0 : warm+1) && publicRows==4,"A late probe corrupted the returning viewer.");
                    // A failed restore must also leave the next ordinary frame
                    // able to submit exactly once without a retained public row.
                    privateRows=0;
                    plants.BeforeRestore=null;
                    plants.Begin(lens,pressure,false);
                    plants.Add(ordinary);
                    plants.AddGround(strand);
                    plants.Submit();
                    Check(publicRows==4 && privateRows==warm+1,"Ordinary viewer missing or submitted twice.");
                }
                // Compare actual mesh choices and poses with the first
                // observer outside every plant LOD and shop shadow range.
                var reference=new List<(Mesh,Matrix4x4)>();
                foreach(bool distant in new[]{false,true})
                {
                    if(distant)
                    {
                        lens.transform.position=lip+Vector3.up*probe.farClipPlane;
                        lens.fieldOfView=110;
                    }
                    ValleyScene.SetShopShadows(lights,lens.transform.position);
                    SetReport(distant);
                    var previous=(lamp.shadows,lamp.shadowStrength);
                    Check((previous.shadows==LightShadows.None)==distant,"Lamp controls did not differ.");
                    var rows=new List<(Mesh,Matrix4x4)>();
                    direct.InspectSubmission=(settings,mesh,poses,start,count)=>
                        Check(settings.camera==lens && settings.layer==owner.layer,"Unscoped viewer after survey.");
                    direct.InspectPublic=(settings,mesh,poses,start,count)=>
                    {
                        Check(settings.layer==RidgePlanting.SurveyLayer,"Public rows on a viewer layer.");
                        for(int i=start;i<start+count;i++) rows.Add((mesh,poses[i]));
                    };
                    direct.Begin(lens,false,true);
                    direct.AddGround(strand);
                    var failure=new InvalidOperationException("Distant observer");
                    try
                    {
                        RidgeField.CaptureSurvey(Terrain(),direct,probe,origins,observers,(camera,count)=>
                        {
                            CheckSurveyLight();
                            Check(rows.Count==3 && (!distant || rows.SequenceEqual(reference)),
                                  "Probe selection inherited the viewer's eye or zoom.");
                            Check(lamp.shadows==LightShadows.Soft && lamp.shadowStrength==nearStrength,
                                  "Probe inherited the viewer's shop shadows.");
                            if(distant) throw failure;
                            reference.AddRange(rows);
                        });
                    }
                    catch(InvalidOperationException ex) when(ReferenceEquals(ex,failure)) { }
                    CheckViewerLight();
                    Check((lamp.shadows,lamp.shadowStrength)==previous,"Lost the viewer's lamp fade.");
                }
                Debug.Log("Tidal late probe passed publicRows=4 viewerRows=3/2 prewarmed=True rejected=True failureRestored=True combined=True pressure=True observed=True dispatched=False partialRows=0 observers=2");
            }
            finally
            {
                Shader.SetGlobalFloat(clock,savedSeconds);
                Shader.SetGlobalVector(RidgeWeather.Climate,savedClimate);
                Shader.SetGlobalFloat(RidgeEffects.WaterCount,savedWaterCount);
                cover.Dispose();
                Shader.SetGlobalTexture(DeckShelter.RowsId,deckRows);
                Shader.SetGlobalVector(DeckShelter.BoundsId,deckBounds);
                direct.Clear();
                supported.Clear();
                Object.DestroyImmediate(owner);Object.DestroyImmediate(probe.gameObject);
                Object.DestroyImmediate(lens.gameObject);Object.DestroyImmediate(leaves);Object.DestroyImmediate(apron);
                Object.DestroyImmediate(ground);Object.DestroyImmediate(original);Object.DestroyImmediate(visible);
            }
        }

        // All local volumes depend on the public map. Hold the previous
        // survey across failure, reuse it on return, then force eviction.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TidalProbeBatchIsAtomic()
        {
            var first=TidalFixture(0,73).report.Layout;
            var second=TidalFixture(1,3527).report.Layout;
            Check(!ValleyScene.SameSurvey(first,second),"Retry needs a different survey.");
            const int start=RidgeField.FirstWorkyard;
            var probes=new ReflectionProbe[start+3];
            var sky=new Cubemap(16,TextureFormat.RGBA32,false);
            var history=new RidgeField.SurveyReflections();
            static RenderTexture Cube()
            {
                var cube=new RenderTexture(16,16,0) { dimension=TextureDimension.Cube };
                Check(cube.Create(),"Probe control needs live native storage.");
                return cube;
            }
            bool Needs(RidgeMap map,bool menu,int n) =>
                history.Select(map,menu,n)==RidgeField.SurveyReflections.Work.Acquire;
            void Present(RidgeMap map,bool menu,ReflectionProbe[] slots,Texture? fallback,
                Action<int,RenderTexture?[]>? capture)
            {
                var work=history.Select(map,menu,slots.Length);
                Check((work==RidgeField.SurveyReflections.Work.Acquire)==(capture!=null),"Wrong probe operation.");
                history.Present(work,map,menu,slots,fallback,capture);
            }
            try
            {
                for(int i=0;i<probes.Length;i++)
                {
                    var go=new GameObject("Probe commit control");
                    go.SetActive(false);
                    probes[i]=go.AddComponent<ReflectionProbe>();
                    probes[i].mode=ReflectionProbeMode.Custom;
                    probes[i].customBakedTexture=null;
                }
                Present(RidgeMap.Reference,true,probes,null,(count,targets)=>
                {
                    Check(count==probes.Length,"Lobby omitted surveyed workyard probes.");
                    targets[0]=Cube();
                });
                var lobby=probes[0].customBakedTexture;
                Check(lobby!=null && history.Acquired==1 &&
                    history.Outcome(1)==RidgeField.ProbeOutcome.Unavailable &&
                    history.Outcome(start)==RidgeField.ProbeOutcome.Unavailable,"Missing lobby control.");
                Check(Needs(RidgeMap.Reference,false,probes.Length),"A match reused the menu.");
                foreach(int completed in new[]{1,start+1,probes.Length})
                {
                    bool failed=false;
                    RenderTexture? partial=null;
                    try
                    {
                        Present(first,false,probes,sky,(count,targets)=>
                        {
                            Check(count==probes.Length && probes[0].customBakedTexture==sky,
                                "A public capture sampled the lobby.");
                            for(int i=0;i<completed;i++) targets[i]=Cube();
                            partial=targets[completed-1];
                            Check(probes[start].customBakedTexture==null,"Published a partial capture.");
                            throw new InvalidOperationException("Workyard capture control");
                        });
                    }
                    catch(InvalidOperationException e) when(e.Message=="Workyard capture control") { failed=true; }
                    Check(failed && partial==null && history.Attempted==probes.Length && probes[0].customBakedTexture==lobby &&
                        !Needs(RidgeMap.Reference,true,probes.Length) && Needs(first,false,probes.Length),
                        "Failed batch changed its owner or lobby.");
                    for(int i=start;i<probes.Length;i++)
                        Check(probes[i].customBakedTexture==null,"A workyard escaped rollback.");
                }
                Present(second,false,probes,sky,(count,targets)=>
                {
                    Check(count==probes.Length && targets.All(t=>t==null),"Retry retained stale faces.");
                    targets[0]=Cube();
                    var rejected=Cube();
                    try
                    {
                        Check(RidgeField.SurveyReflections.Stage(targets,start,true,Cube()) &&
                            !RidgeField.SurveyReflections.Stage(targets,start+1,false,rejected) &&
                            !RidgeField.SurveyReflections.Stage(targets,start+2,true,null),
                            "A failed or missing cube was counted as acquired.");
                    }
                    finally { Object.DestroyImmediate(rejected); }
                });
                var bridge=probes[0].customBakedTexture;
                var yard=probes[start].customBakedTexture;
                Check(history.Attempted==probes.Length && history.Acquired==2 && bridge!=lobby && bridge!=sky &&
                    history.Outcome(start)==RidgeField.ProbeOutcome.Acquired &&
                    history.Outcome(start+1)==RidgeField.ProbeOutcome.SkyFallback &&
                    history.Outcome(start+2)==RidgeField.ProbeOutcome.SkyFallback &&
                    probes[start+1].customBakedTexture==sky && probes[start+2].customBakedTexture==sky,
                    "Acquisition and fallback were conflated.");
                Check(second.PublicCount>0,"Mutable reflection control needs an actual surveyed bridge.");
                var open=second.WithPassages(second.OpenMask.Without(second.PublicCount-1));
                var free=second.WithSites(Array.Empty<RidgeSite>());
                Check(!Needs(open,false,probes.Length) && Needs(free,false,probes.Length) &&
                    Needs(first,false,probes.Length),"A mutable observation changed the public key.");
                Present(open,false,probes,sky,null);
                Present(RidgeMap.Reference,true,probes,null,null);
                Check(probes[0].customBakedTexture==lobby && probes[start].customBakedTexture==null &&
                    probes[start+1].customBakedTexture==null,"Lobby inherited a match.");
                Present(second,false,probes,sky,null);
                Check(probes[0].customBakedTexture==bridge && probes[start].customBakedTexture==yard &&
                    probes[start+1].customBakedTexture==sky,"Return lost the active targets or fallback.");
                ((RenderTexture)yard!).Release();
                Check(Needs(second,false,probes.Length),"Held a cube without native storage.");
                var failedRepair=new InvalidOperationException("Lost target");
                try
                {
                    Present(second,false,probes,sky,(count,targets)=>
                    {
                        targets[0]=Cube();
                        throw failedRepair;
                    });
                }
                catch(InvalidOperationException ex) when(ReferenceEquals(ex,failedRepair)) { }
                Check(bridge==null && yard==null && history.Acquired==0 && history.Attempted==0 &&
                    probes[0].customBakedTexture==sky && probes[start].customBakedTexture==null &&
                    !Needs(RidgeMap.Reference,true,probes.Length) && Needs(second,false,probes.Length),
                    "Failed repair rebound a lost cube or evicted the lobby.");
                Present(second,false,probes,sky,(count,targets)=>targets[0]=Cube());
                Check(bridge==null && yard==null && !Needs(RidgeMap.Reference,true,probes.Length),
                    "Repair retained a broken cube or evicted the lobby.");
                bridge=probes[0].customBakedTexture;
                Present(RidgeMap.Reference,true,probes,null,null);
                ((RenderTexture)bridge!).Release();
                Check(Needs(second,false,probes.Length),"Reactivated a cube without native storage.");
                Present(second,false,probes,sky,(count,targets)=>{ targets[0]=Cube(); targets[start]=Cube(); });
                Check(bridge==null,"Lost target retained across failed residency.");
                bridge=probes[0].customBakedTexture;
                yard=probes[start].customBakedTexture;
                Present(first,false,probes,sky,(count,targets)=>targets[0]=Cube());
                Check(lobby==null && bridge!=null && yard!=null && probes[0].customBakedTexture!=bridge &&
                    Needs(RidgeMap.Reference,true,probes.Length),"Retained a third survey or evicted the wrong one.");
                history.Clear(probes);
                Check(bridge==null && yard==null && sky!=null && history.Attempted==0 &&
                    probes.All(p=>p.customBakedTexture==null),"Owned cube escaped retirement or released a borrowed sky.");
                Debug.Log("Tidal public probes passed rollback=3 fullReplacement=True return=True eviction=True fallback=True loss=held+rollback+return");
            }
            finally
            {
                history.Clear(probes);
                foreach(var probe in probes) if(probe!=null) Object.DestroyImmediate(probe.gameObject);
                Object.DestroyImmediate(sky);
            }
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
