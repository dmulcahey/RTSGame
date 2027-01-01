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
                    Check((collider.cookingOptions & MeshColliderCookingOptions.UseFastMidphase)==0,
                        "The tidal picker retained fast midphase cooking for a large dry mesh.");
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

        // Use the production lot query for the exact lip and installed bearing.
        // The survey's ordinary samples try useful fronts first. A nearby legal
        // lip can fit between those samples, including on a cut bank.
        private static bool TryBerth(RidgeMap map,int? bank,int? bearing,Func<ShoreSite,bool>? accept,
            out ShoreSite site,out string evidence,Func<ShoreSite,IEnumerable<int>>? turns=null,int owner=0)
        {
            var coast=map.Coast;
            var lots=map.FreePlacement ? map : map.WithSites(Array.Empty<RidgeSite>());
            var home=map.Pad(map.Homelands[0]);
            var sampled=new HashSet<(int X,int Y,int Bank)>();
            var tried=new HashSet<(int X,int Y,int Heading)>();
            ShoreSite chosen=default;
            int aligned=0,fitted=0,vetoed=0,inverseDrop=0,launchDrop=0,raisedSill=0,otherFitDrop=0;
            bool Fit(int x,int y,int region,int heading,int reach)
            {
                if(!coast.TryDock(x,y,out var candidate,reach,heading) || candidate.Region!=region ||
                    !tried.Add((candidate.X,candidate.Y,heading))) return false;
                aligned++;
                var lot=RidgeSiting.Site(lots,21,owner,Hull.Dock,candidate.X,candidate.Y,heading);
                if(!lots.Fits(lot))
                {
                    // Diagnose the refusal after the real placement query.
                    // A measured point above the tide is sufficient evidence
                    // of a raised sill. Other failures stay unclassified.
                    if(!RidgeSiting.TryShore(lots,lot,out _)) inverseDrop++;
                    else if(!RidgeFleet.CanLaunch(lots,candidate,owner)) launchDrop++;
                    else if(RaisedApron(lots,candidate)) raisedSill++;
                    else otherFitDrop++;
                    return false;
                }
                fitted++;
                if(accept!=null && !accept(candidate))
                {
                    vetoed++;
                    return false;
                }
                chosen=candidate;
                return true;
            }
            bool Offer(int x,int y,int region,int reach)
            {
                if(region>=RidgeMap.Banks || (bank.HasValue && bank.Value!=region) ||
                    !sampled.Add((x,y,region))) return false;
                if(bearing.HasValue) return Fit(x,y,region,bearing.Value,reach);
                if(!coast.TryDock(x,y,out var normal,reach) || normal.Region!=region) return false;
                if(turns==null) return Fit(normal.X,normal.Y,region,normal.Heading,0);
                foreach(int heading in turns(normal))
                    if(Fit(normal.X,normal.Y,region,heading,0)) return true;
                return false;
            }
            bool Search()
            {
                for(int region=0;region<RidgeMap.Banks;region++)
                {
                    if(bank.HasValue && bank.Value!=region) continue;
                    foreach(var p in coast.Beaches(region,home.X,home.Y,true))
                        if(Offer(p.X,p.Y,region,0)) return true;
                }
                int margin=coast.DockFrontHalf;
                const int step=RidgeMap.ReliefPitch/2;
                foreach(var edge in coast.Shores)
                {
                    if(edge.Region>=RidgeMap.Banks || (bank.HasValue && bank.Value!=edge.Region)) continue;
                    for(int d=margin;d<=edge.Length-margin;d+=step)
                    {
                        var p=edge.At(d);
                        if(Offer(p.X,p.Y,edge.Region,0)) return true;
                    }
                }
                foreach(var cut in coast.Cuts)
                {
                    if(cut.Region>=RidgeMap.Banks || (bank.HasValue && bank.Value!=cut.Region)) continue;
                    long dx=cut.EndX-(long)cut.X,dy=cut.EndY-(long)cut.Y;
                    double length=Math.Sqrt(dx*dx+dy*dy);
                    for(int d=margin;d<=length-margin;d+=step)
                    {
                        int x=cut.X+(int)Math.Round(d*dx/length),y=cut.Y+(int)Math.Round(d*dy/length);
                        // Use pointer projection to snap from the rounded
                        // sample. Fit always revalidates the exact dry lip.
                        if(Offer(x,y,cut.Region,2)) return true;
                    }
                }
                return false;
            }
            bool found=Search();
            site=chosen;
            evidence=$"Survey {map.Code} candidates={sampled.Count} aligned={aligned} fitted={fitted} " +
                $"featureRejected={vetoed} inverseDrop={inverseDrop} launchDrop={launchDrop} " +
                $"raisedSill={raisedSill} otherFitDrop={otherFitDrop}.";
            return found;
        }

        // A caller testing an exact bearing never gets a rotated substitute.
        internal static ShoreSite Berth(RidgeMap map,int? seat,int? bearing,Func<ShoreSite,bool>? accept=null)
        {
            if(TryBerth(map,seat,bearing,accept,out var site,out string evidence)) return site;
            throw new InvalidOperationException($"Missing tidal test site {seat?.ToString()??"either bank"} at " +
                $"{bearing?.ToString()??"survey heading"}. {evidence}");
        }

        private static bool RaisedApron(RidgeMap map,ShoreSite site)
        {
            var pier=site.Pier;
            foreach(int depth in new[]{1,pier.DryLength/2,pier.DryLength})
            foreach(int side in new[]{-1,0,1})
            {
                var p=site.At(-depth,side*pier.DockHalf);
                if(map.Grade(p.X,p.Y)>RidgeCoast.BankHeight) return true;
            }
            return false;
        }

        // Fixed, bounded production inputs already used by the terrain and
        // coast controls. An admitted roll still has to furnish the requested
        // geometry. Seat and preferred geography are chosen independently.
        private static IEnumerable<(int seed,bool compact)> TidalSurveys(bool compact)
        {
            int[] seeds=compact ? new[]{68231,615,-288792590,9} : new[]{-288792590,68231,615,9};
            foreach(int seed in seeds) yield return (seed,compact);
            foreach(int seed in seeds) yield return (seed,!compact);
        }

        private static IEnumerable<int> ServiceBearings(ShoreSite lip)
        {
            yield return lip.Heading;
            const int degree=RidgeHeading.Turn/360;
            for(int turn=degree;turn<=15*degree;turn+=degree)
            {
                yield return (lip.Heading+turn)%RidgeHeading.Turn;
                yield return (lip.Heading-turn+RidgeHeading.Turn)%RidgeHeading.Turn;
            }
        }

        private static RidgeMap? RollTidalSurvey(int seed,bool compact) =>
            RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var chart) ? chart : null;

        private static RidgeMap ServiceSurvey(bool compact=true,Func<int,bool,RidgeMap?>? roll=null)
        {
            var chart=(roll??RollTidalSurvey)(68231,compact) ??
                throw new InvalidOperationException("Missing dock service survey.");
            return chart.WithSites(Array.Empty<RidgeSite>());
        }

        private static bool FittedDock(RidgeMap map,int x,int y,int heading,out ShoreSite site)
        {
            if(!map.Coast.TryDock(x,y,out site,heading:heading)) return false;
            var lot=RidgeSiting.Site(map,21,0,Hull.Dock,x,y,heading);
            if(!map.Fits(lot)) return false;
            var occupied=map.WithSites(new[]{lot});
            var duplicate=RidgeSiting.Site(occupied,22,0,Hull.Dock,x,y,heading);
            return RidgeFleet.CanLaunch(occupied,site,0) && !occupied.Fits(duplicate) &&
                !map.Coast.TryDock(x,y,out _,heading:(heading+RidgeHeading.HalfTurn)%RidgeHeading.Turn);
        }

        internal static (RidgeMap map,ShoreSite site) StraightService(bool cardinal)
        {
            var map=ServiceSurvey(compact:!cardinal);
            var (x,y,heading)=cardinal ? (1449501,-675561,RidgeHeading.HalfTurn) : (-1062500,-1045880,3518);
            Check(FittedDock(map,x,y,heading,out var site) &&
                RidgeFootingCuts.TryService(map,site,out float run,out float bend) &&
                bend==0 && run>=2*RidgeSettlements.DriveReach && run*1000<RidgeCoast.Slope,
                $"Missing occupied straight service approach on {map.Code} at {x},{y},{heading}.");
            return (map,site);
        }

        internal const float ServiceVergeFraction=.75f;

        internal static (RidgeMap map,ShoreSite site) CurvedService()
        {
            var map=ServiceSurvey();
            // Witnesses from the current survey. Revalidate the installed
            // berth and the production-selected drive before using either.
            foreach(var (x,y,heading) in new[]{(-809428,-1200060,3214),
                (-808569,-1201000,3214),(-809428,-1200060,3184)})
            {
                if(!FittedDock(map,x,y,heading,out var site) ||
                    !RidgeFootingCuts.TryService(map,site,out float run,out float bend)) continue;
                const float t=ServiceVergeFraction;
                float separation=Mathf.Abs(bend)*t*t*(3-2*t);
                if(separation<=RidgeSettlements.DriveHalfWidth+2*RidgePlanting.WindMargin) continue;
                Debug.Log($"Curved service {map.Code} {x},{y} bearing={heading} run={run:F3} bend={bend:F3}");
                return (map,site);
            }
            throw new InvalidOperationException($"No occupied oblique service turn on {map.Code}.");
        }

        internal static (RidgeMap map,ShoreSite site) BlockedService()
        {
            var evidence=new List<string>();
            foreach(var (seed,compact) in TidalSurveys(false))
            {
                if(!RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var survey))
                {
                    evidence.Add($"Seed {seed}/{compact} rejected by survey roll.");
                    continue;
                }
                var map=survey.WithSites(Array.Empty<RidgeSite>());
                bool Matches(ShoreSite site)=>!RidgeFootingCuts.TryService(map,site,out _,out _) && BlockedDrive(map,site);
                if(TryBerth(map,null,null,Matches,out var normal,out _)) return (map,normal);
                if(TryBerth(map,null,null,Matches,out var berth,out string result,ServiceBearings))
                {
                    Debug.Log($"Blocked service {map.Code} near {berth.X},{berth.Y} at {berth.Heading}. {result}");
                    return (map,berth);
                }
                evidence.Add(result);
            }
            throw new InvalidOperationException($"Missing supported dock with blocked service track. {string.Join(" ",evidence)}");
        }

        private static bool BlockedDrive(RidgeMap map,ShoreSite site)
        {
            const int half=(int)(RidgeSettlements.DriveHalfWidth*1000);
            const int minimum=(int)(2*RidgeSettlements.DriveReach*1000);
            var pier=site.Pier;
            for(int d=half;d<=minimum;d+=RidgeMap.ReliefPitch/4)
            for(int side=-1;side<=1;side++)
            {
                var p=site.At(-pier.DryLength-d,side*half);
                if(map.Blocked(p.X,p.Y) || map.Grade(p.X,p.Y)<=RidgeCoast.Water) return true;
            }
            return false;
        }

        internal static (DuelView report,Contact unit,ShoreSite site) TidalFixture(
            int seat,int bearing,bool wide=false,bool deep=false,Func<RidgeMap,ShoreSite,bool>? accept=null,
            Func<int,bool,RidgeMap?>? roll=null)
        {
            const int turn=RidgeHeading.Turn;
            int angle=bearing>RidgeHeading.HalfTurn ? bearing-turn : bearing;
            bool cardinal=angle==0;
            // A cardinal bearing can rest on an oblique coast. Placement
            // authority decides whether the actual dry and wet ends fit.
            IEnumerable<int> Bearings(ShoreSite p)
            {
                if(cardinal)
                {
                    if(p.Heading%RidgeHeading.QuarterTurn==0) yield return p.Heading;
                    if(p.Heading!=bearing) yield return bearing;
                    yield break;
                }
                int heading=(p.Heading+angle+turn)%turn;
                if(heading%RidgeHeading.QuarterTurn!=0) yield return heading;
            }
            var evidence=new List<string>();
            foreach(var (seed,compact) in TidalSurveys(seat==0))
            {
                var chart=(roll??RollTidalSurvey)(seed,compact);
                if(chart==null)
                {
                    evidence.Add($"Seed {seed}/{compact} rejected by survey roll.");
                    continue;
                }
                if(wide || deep)
                {
                    var dock=chart.Scale.For(Side.Custodians,Hull.Dock);
                    chart=chart.WithScale(chart.Scale.With(new RidgeScaleEdit(dock.Key,
                        wide ? dock.Width*11/10 : dock.Width,deep ? dock.Depth*11/10 : dock.Depth)));
                }
                var map=chart.WithSites(Array.Empty<RidgeSite>());
                bool Matches(ShoreSite p)=>accept==null || accept(map,p);
                // Preserve the original preferred bank for known controls.
                // A second section can supply the same legal player pose.
                foreach(int bank in new[]{seat,1-seat})
                {
                    if(TryBerth(map,bank,null,Matches,out var site,out string result,Bearings,owner:seat))
                    {
                        Debug.Log($"Tidal fixture {map.Code} seat={seat} bank={site.Region} at {site.X},{site.Y} " +
                            $"heading={site.Heading} turn={angle} wide={wide} deep={deep}. {result}");
                        return InstalledDock(map,site,seat);
                    }
                    evidence.Add($"bank {bank}: {result}");
                }
            }
            throw new InvalidOperationException($"Missing tidal test site for seat {seat}, turn {angle}, " +
                $"wide={wide}, deep={deep}. {string.Join(" ",evidence)}");
        }

        private static (DuelView report,Contact unit,ShoreSite site) InstalledDock(RidgeMap map,ShoreSite site,int seat)
        {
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
        // plane but before tide. Test an ordinary oblique approach and a
        // second one whose tidal point crosses the side of the sea chart.
        private static void CheckReturnPick(RidgeMap map,ValleySea.Chart chart,MeshCollider ground)
        {
            const float angle=35*Mathf.Deg2Rad,standoff=20,tolerance=.002f;
            const int sample=RidgeMap.ReliefPitch/8,guard=100;
            var sea=map.Coast;
            float mouth=(map.MainY-sea.ShelfTop)*.001f;
            bool ordinary=false,seam=false;
            foreach(int x in chart.X)
            {
                int radius=Math.Abs(x-RidgeLayout.OriginX);
                if(radius<=sea.SideStart || radius>sea.MaximumSideEnd) continue;
                int side=Math.Sign(x-RidgeLayout.OriginX);
                foreach(int y in chart.Y)
                {
                    if(y<=sea.ShelfTop || y>=sea.Bottom) continue;
                    int height=map.Grade(x,y);
                    if(height>=-guard || height<=RidgeCoast.Water+guard || sea.Wet(x,y)) continue;
                    var target=RidgeField.World(x,y,map.Station);
                    target.y=height*.001f;
                    bool Try(Vector3 direction,bool crossesSeam)
                    {
                        var ray=new Ray(target-direction*standoff,direction);
                        float flat=ValleyScene.GroundLimit(ray,null,mouth);
                        float tide=(ValleyFall.Water-ray.origin.y)/ray.direction.y;
                        if(flat<=0 || flat>=standoff || tide<=standoff)return false;
                        if(crossesSeam)
                        {
                            int zero=RidgeLayout.OriginX+Mathf.RoundToInt(ray.GetPoint(flat).x*1000);
                            int low=RidgeLayout.OriginX+Mathf.RoundToInt(ray.GetPoint(tide).x*1000);
                            if(zero<sea.Left || zero>sea.Right || Math.Abs(zero-RidgeLayout.OriginX)<sea.SideStart ||
                                Math.Abs(low-RidgeLayout.OriginX)>=sea.SideStart) return false;
                        }
                        float slope=-direction.y/Mathf.Abs(direction.x);
                        int run=Mathf.FloorToInt(standoff*Mathf.Abs(direction.x)*1000);
                        for(int d=sample;d<run;d+=sample)
                            if(map.Grade(x+side*d,y)>=height+d*slope)return false;
                        if(map.Grade(x+side*run,y)>=height+run*slope)return false;

                        // The obsolete zero-plane limit must miss the same
                        // dry surface. Test the ordinary reader's full ray.
                        Check(!ground.Raycast(ray,out _,flat),$"{map.Code} return reached before zero at {x},{y}");
                        float limit=ValleyScene.GroundLimit(ray,map,mouth);
                        Check(Mathf.Abs(limit-tide)<tolerance &&
                            ground.Raycast(ray,out var hit,limit) &&
                            (hit.point-target).sqrMagnitude<tolerance*tolerance,
                            $"{map.Code} clipped dry return {x},{y} target {target:F5}, " +
                            $"zero={flat:F4} limit={limit:F4} tide={tide:F4} acrossSeam={crossesSeam}");
                        Debug.Log($"Dry return {map.Code} at {x},{y} height={height}mm " +
                            $"zero={flat:F4} tide={tide:F4} acrossSeam={crossesSeam}");
                        return true;
                    }

                    if(!ordinary && !map.Blocked(x,y))
                        ordinary=Try(new Vector3(-side*Mathf.Cos(angle),-Mathf.Sin(angle),0),false);
                    if(!seam)
                    {
                        // Aim half a survey cell inside the boundary at
                        // tide, deriving the angle from the actual terrain.
                        int inside=RidgeLayout.OriginX+side*(sea.SideStart-RidgeMap.ReliefPitch/2);
                        var direction=new Vector3(inside-x,RidgeCoast.Water-height,0).normalized;
                        seam=Try(direction,true);
                    }
                    if(ordinary && seam)return;
                }
            }
            throw new InvalidOperationException($"Missing exposed negative return on {map.Code}, ordinary={ordinary}, acrossSeam={seam}.");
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
        private static void CheckEstuary(RidgeMap map,Mesh surface,MeshCollider dry,MeshCollider bed,
            Action<string,bool,string> Expect)
        {
            var sea=map.Coast!;
            const int origin=RidgeLayout.OriginX;
            const float water=ValleyFall.Water,lip=RidgeCoast.BankHeight*.001f;
            int changed=0,cuts=0,mineral=0,mass=0,contact=0,depth=0;
            int flank=0,fracture=0;
            // Use the same legal fitted sites as the dock controls. A
            // longest axis-aligned edge can disappear on an oblique map.
            var work=new ShoreSite[RidgeMap.Banks];
            int fitted=0,rocky=0,left=0,right=0;
            var shoreStrips=new int[RidgeMap.Banks];
            var crossingFaces=new int[RidgeMap.Banks];
            var joinedStrip=new int[RidgeMap.Banks];
            Array.Fill(joinedStrip,-1);
            var negativeExposure=new double[RidgeMap.Banks];
            var positiveExposure=new double[RidgeMap.Banks];
            var maxNegative=new double[RidgeMap.Banks];
            var maxPositive=new double[RidgeMap.Banks];
            const double workingArea=.01/2;
            bool Rocky(ShoreSite site)
            {
                var normal=site.Normal;
                const int foot=5400;
                int x=site.X-(int)Math.Round(foot*normal.X),y=site.Y-(int)Math.Round(foot*normal.Y);
                int head=sea.DryGrade(site.X,site.Y);
                // An emerged ledge or a backed bench can carry rock.
                // A flat low working beach can deliberately shed its ribs.
                return head>RidgeCoast.Water+170 || sea.DryGrade(x,y)-head>210;
            }
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                bool found=TryBerth(map,bank,null,null,out var site,out string evidence,ServiceBearings,bank);
                Expect("working berth",found,evidence);
                if(!found)continue;
                fitted|=1<<bank;
                var exit=site.Exit;
                Expect("protected working launch",RidgeFleet.CanLaunch(map,site,bank) &&
                    sea.Navigable(exit.X,exit.Y) &&
                    !sea.TryDock(site.X,site.Y,out _,heading:(site.Heading+RidgeHeading.HalfTurn)%RidgeHeading.Turn),
                    $"{map.Code} berth at {site.X},{site.Y} bearing {site.Heading}, exit={exit}");
                bool carriesRock=Rocky(site) ||
                    TryBerth(map,bank,null,Rocky,out site,out _,ServiceBearings,bank);
                if(!carriesRock)continue;
                work[bank]=site;
                rocky|=1<<bank;
            }
            double FacingArea(Vector3 a,Vector3 b,Vector3 c,double east,double south,float level)
            {
                if(Mathf.Min(a.y,Mathf.Min(b.y,c.y))>=level ||
                    Mathf.Max(a.y,Mathf.Max(b.y,c.y))<=level)return 0;
                var face=Vector3.Cross(b-a,c-a);
                double outward=face.x*east-face.z*south,sideways=face.x*south+face.z*east;
                return outward>0 && RidgeCoast.RockStrike*Math.Abs(sideways)>outward
                    ? Math.Sign(sideways)*outward*.5 : 0;
            }
            var basePoint=Vector3.up*water;
            var highPoint=basePoint+Vector3.up;
            var angle=basePoint+Vector3.right+Vector3.forward;
            float controlLevel=water+.01f;
            double whole=FacingArea(basePoint,angle,highPoint,0,-1,controlLevel),pieces=0;
            for(int part=0;part<8;part++)
                pieces+=FacingArea(Vector3.Lerp(basePoint,angle,part/8f),
                    Vector3.Lerp(basePoint,angle,(part+1)/8f),highPoint,0,-1,controlLevel);
            Expect("working face adverse control",
                FacingArea(basePoint,basePoint+Vector3.right,highPoint,0,-1,controlLevel)==0 &&
                whole>workingArea && Math.Abs(whole-pieces)<1e-6,
                $"{map.Code} smooth wall, inclined face or subdivided copy selected incorrectly");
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
                    bool supported=land==(sign>0) && wet==(sign<0) && sea.Wet(x,y)==wet;
                    Expect("working cut halves",supported,$"{map.Code} estuary at {x},{y} dry={land} bed={wet} expected dry={sign>0}");
                    if(supported && land)
                        Expect("working cut public grade",Mathf.Abs(hit.point.y-map.Grade(x,y)*.001f)<.001f,
                            $"{map.Code} dry cut at {x},{y}, grade={map.Grade(x,y)}mm picker={hit.point.y*1000:F3}mm");
                    if(supported && wet)
                        Expect("working cut submerged depth",floor.point.y<water,$"{map.Code} wet cut at {x},{y} bed={floor.point.y:F5}");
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
                const int rows=13,lipRow=3,strip=(rows-1)*6;
                if(i+2*rows<=top && k+strip<=faces.Length && uv[i].x>=0 && uv[i].y==0 &&
                    faces[k+1]==i+1 && faces[k+2]==i+rows+1)
                {
                    var near=pnts[i+lipRow];var far=pnts[i+rows+lipRow];
                    var anchor=.5f*(near+far);
                    for(int bank=0;bank<RidgeMap.Banks;bank++)
                    {
                        if((rocky&(1<<bank))==0)continue;
                        var site=work[bank];var normal=site.Normal;
                        double eastOfSite=origin+anchor.x*1000.0-site.X,southOfSite=map.MainY-anchor.z*1000.0-site.Y;
                        double across=southOfSite*normal.X-eastOfSite*normal.Y;
                        // The strip is a public coast tangent, independent
                        // of the potentially rotated installed gangway.
                        if(Math.Abs(eastOfSite*normal.X+southOfSite*normal.Y)>ValleyTerrain.TalusReach ||
                            Math.Abs(across)>site.Pier.DockHalf)continue;
                        bool indexed=true;
                        for(int r=0;r<rows-1;r++)
                        {
                            int j=k+6*r,u=i+r,v=u+1,w=v+rows,z=u+rows;
                            indexed&=faces[j]==u && faces[j+1]==v && faces[j+2]==w &&
                                faces[j+3]==u && faces[j+4]==w && faces[j+5]==z;
                        }
                        if(!indexed)continue;
                        shoreStrips[bank]++;
                        if(joinedStrip[bank]!=i)
                        {
                            negativeExposure[bank]=0;
                            positiveExposure[bank]=0;
                        }
                        joinedStrip[bank]=i+rows;
                        Vector3 tangent=far-near;
                        tangent.y=0;
                        if(tangent.sqrMagnitude<=0)continue;
                        for(int j=k+6*lipRow;j<k+6*8;j+=3)
                        {
                            var u=pnts[faces[j]];var v=pnts[faces[j+1]];var w=pnts[faces[j+2]];
                            var mid=(u+v+w)/3;
                            float t=Mathf.Clamp01(Vector3.Dot(mid-near,tangent)/tangent.sqrMagnitude);
                            float height=Mathf.Lerp(near.y,far.y,t);
                            if(height<=water)continue;
                            float plane=.5f*(water+height);
                            if(Mathf.Min(u.y,Mathf.Min(v.y,w.y))<plane &&
                                Mathf.Max(u.y,Mathf.Max(v.y,w.y))>plane)crossingFaces[bank]++;
                            double facing=FacingArea(u,v,w,normal.X,normal.Y,plane);
                            if(facing<0)negativeExposure[bank]-=facing;
                            if(facing>0)positiveExposure[bank]+=facing;
                        }
                        maxNegative[bank]=Math.Max(maxNegative[bank],negativeExposure[bank]);
                        maxPositive[bank]=Math.Max(maxPositive[bank],positiveExposure[bank]);
                        if(negativeExposure[bank]>workingArea)left|=1<<bank;
                        if(positiveExposure[bank]>workingArea)right|=1<<bank;
                    }
                }
                // Require both outer returns well behind the north-facing cape.
                if(a.z>(map.MainY-sea.ShelfTop)*.001f || Mathf.Abs(a.x)<=sea.SideStart*.001f)continue;
                if(i>=top)
                {
                    int gx=origin+Mathf.RoundToInt(a.x*1000),gy=map.MainY-Mathf.RoundToInt(a.z*1000);
                    if(a.y>water && colors[i].a>=255*ValleyTerrain.CapeSlate && uv[i].x<1 &&
                        Mathf.Abs(a.y-sea.DryGrade(gx,gy)*.001f)<.001f)mineral|=side;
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
                    Expect("turning lane clearance",clearance>=map.Marine.HullRadius*Math.Sqrt(dx*dx+dy*dy) && !sea.Navigable(x,y),
                        $"{map.Code} exposed course projects into the turning lane at {x},{y}");
                    if(Vector3.Cross(b-a,c-a).y>.01f)mass|=side;
                    break;
                }
            }
            const int both=(1<<RidgeMap.Banks)-1;
            Expect("rising dry returns",flank==both && fracture==both,
                $"{map.Code} rising dry returns need mineral and grounded plates on both banks, got {flank}/{fracture}");
            Expect("working estuary coverage",changed==both && mineral==both && mass==both && contact==both && depth==both,
                $"{map.Code} estuary changed={changed} rock={mineral} ledges={mass} wet={contact} depth={depth}");
            Expect("working rock faces",fitted==both && rocky==both && left==both && right==both,
                $"{map.Code} fitted banks={fitted}, rocky banks={rocky}, opposed faces={left}/{right}, " +
                $"strips={shoreStrips[0]}/{shoreStrips[1]}, crossed mid-freeboard={crossingFaces[0]}/{crossingFaces[1]}, " +
                $"projected area west {maxNegative[0]:F4}/{maxPositive[0]:F4}m², east {maxNegative[1]:F4}/{maxPositive[1]:F4}m², " +
                $"sites={work[0].X},{work[0].Y}/{work[1].X},{work[1].Y}");
            Debug.Log($"Estuary {map.Code} cuts={cuts} solidFillRejected={changed} ledges={mass} fitted={fitted} " +
                $"working faces={left}/{right} slopes={flank}/{fracture} triangles={faces.Length/3}");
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
            var capeFailures=new List<string>();
            var failures=new Dictionary<(string Survey,string Check),(int Count,string First)>();
            void Expect(string survey,string check,bool passed,string message)
            {
                if(passed)return;
                var key=(survey,check);
                if(failures.TryGetValue(key,out var prior))failures[key]=(prior.Count+1,prior.First);
                else failures.Add(key,(1,message));
            }
            void Observe(string survey,string check,Action verify)
            {
                try { verify(); }
                catch(InvalidOperationException error) { Expect(survey,check,false,error.Message); }
            }
            int treads=0;
            bool fieldWitness=false;
            foreach (bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(compact ? 615 : 68231,compact).WithSites(Array.Empty<RidgeSite>());
                var coast=map.Coast!;
                Expect(map.Code,"survey inputs",map.Tributaries.Length>0 && coast.Cuts.Length>0,
                    "Missing relief or coastal cuts");
                Observe(map.Code,"return treads",()=>treads+=CheckTreads(map,coast));
                Observe(map.Code,"inlet handoff",()=>CheckMouth(map));
                Observe(map.Code,"river and private deck",()=>fieldWitness|=CheckRiver(map,compact));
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
                    bool distinct=best>4 && map.Grade(px,py)==(good+1)/2;
                    Expect(map.Code,"interior fixture",distinct,
                        $"Missing nonplanar cell at bank {sign}, home {home}, delta {best}/2 mm");
                    if(!distinct)continue;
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
                                Expect(map.Code,"interior triangle",Mathf.Abs(hit.point.y-p.Height)<.001f && Mathf.Abs(hit.point.y-p.Wrong)>.001f,
                                    $"{map.Code} {tile.Name} {p.X},{p.Y} expected {p.Height}, got {hit.point.y}, reversed {p.Wrong}");
                                probes.RemoveAt(k);
                            }
                        }
                        finally { collider.sharedMesh=null; Object.DestroyImmediate(mesh); }
                        if (probes.Count==0 && inland.Count==0) break;
                    }
                    Expect(map.Code,"interior probe coverage",probes.Count==0,$"{map.Code} missed {probes.Count} interior probes");
                    Expect(map.Code,"inland joints",inland.Count==0,$"{map.Code} inland joints missing {inland.Count}, first {inland.FirstOrDefault()}");

                    // These probes lie strictly inside the two halves of
                    // each oblique patch. A rectangular mesh leaves either
                    // a gap or an overlap. No rendered ornament is a floor.
                    var bed=owner.AddComponent<MeshCollider>();
                    Observe(map.Code,"coastal structural prerequisites",()=>CheckCoast(map));
                    void CheckCoast(RidgeMap profile)
                    {
                        var sea=profile.Coast!;
                        var chart=new ValleySea.Chart(profile,sea);
                        var basin=CheckedEstuary(profile,chart);
                        ValleyMesh.WeatherTidalStone(basin.Bank);
                        int checkedCuts=0,changedBanks=0;
                        var missing=new HashSet<(int X,int Y)>(tidal);
                        var shoreOwner=new GameObject("Tidal survey contact controls");
                        Mesh? ground=null,visual=null;
                        try
                        {
                            ground=basin.Bank.Ground.Bake("Dry survey",true);
                            visual=basin.Bank.Surface.Bake("Inlet wall",true);
                            // The runtime picker disables the fast PhysX cook
                            // before assigning this large mesh. Test that same path.
                            var (filter,picker)=ValleyScene.AttachTidalBank(shoreOwner,ground,visual);
                            Joints(profile,picker.sharedMesh,missing);
                            var submerged=basin.Scenery.Single(x=>x.Name=="Submerged cuts");
                            var outcrop=basin.Scenery.Single(x=>x.Name=="Shore outcrops");
                            Expect(profile.Code,"shore caster",outcrop.Shadows && !submerged.Shadows,"Misplaced shore caster");
                            Observe(profile.Code,"cleavage",()=>CheckCleavage(profile,sea,picker,outcrop.Geometry));
                            Observe(profile.Code,"gully picks",()=>CheckGullyPicks(profile,sea,chart,picker));
                            Observe(profile.Code,"outcrop picks",()=>CheckOutcropPicks(profile,sea,chart,picker));
                            Observe(profile.Code,"outer slope",()=>CheckOuterSlope(profile,sea,chart,picker));
                            if(!compact) Observe(profile.Code,"dry return",()=>CheckReturnPick(profile,chart,picker));
                            Expect(profile.Code,"tidal joints",missing.Count==0,
                                $"Missing {missing.Count}, first {missing.FirstOrDefault()}");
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
                                Expect(profile.Code,"wet triangle",found && Mathf.Abs(actual-expected)<.001f && Mathf.Abs(actual-previous)>.01f,
                                    $"{profile.Code} wet cell {i},{j} hit={found} depth={actual}, sounding={expected}, opposite={previous}");
                                surveyed|=side;
                            }
                            Expect(profile.Code,"wet triangle coverage",surveyed==3,$"{profile.Code} wet diagonal bank coverage {surveyed}");
                            // The visible inlet previously fell in a straight
                            // line while the dry mesh followed an eased grade.
                            // Require every sampled joint in the authored wall,
                            // excluding the dry triangles in that same batch.
                            var rim=new HashSet<(int X,int Y)>();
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
                                int reefs=0;
                                float height=0;
                                // Only indexed faces on the exposed cut can
                                // witness a rendered return. Exclude the shared
                                // dry tail and decorative rocks in this batch.
                                var indices=visual.triangles;
                                Observe(profile.Code,"cape prerequisites",()=>CheckCapeBeds(profile,sea,chart,visual,picker,
                                    bed.sharedMesh,vertices,uv,indices,capeFailures));
                                Observe(profile.Code,"estuary prerequisites",()=>CheckEstuary(profile,visual,picker,bed,
                                    (name,passed,detail)=>Expect(profile.Code,name,passed,detail)));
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
                                    // This face test is about the lateral foreland.
                                    // The same tag also marks ordinary inland shore
                                    // sweeps and their intentionally backed heels.
                                    if(Mathf.Abs(v.y*1000-sea.DryGrade(sample.Item1,sample.Item2))<1)
                                        rim.Add(sample);
                                    int offset=Math.Abs(sample.Item1-origin)-sea.SideStart;
                                    if(offset<=0 || sample.Item2>=sea.BaseY ||
                                        offset>ValleyTerrain.OutcropReach*1000)continue;
                                    int bit=sample.Item1<origin ? 1 : 2;
                                    float freeboard=v.y-ValleyFall.Water;
                                    height=Mathf.Max(height,rise);
                                    if(freeboard<-.001f*(RidgeCoast.Draft+100) && freeboard>-2)
                                        reefs|=bit;
                                }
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
                                    const int bothBanks=(1<<RidgeMap.Banks)-1;
                                    int backs=0;
                                    int caps=0,planes=0,minerals=0;
                                    const float stainLimit=RidgeCoast.BankHeight*.001f-ValleyFall.Water;
                                    for(int j=0;j<indices.Length;j+=3)
                                    {
                                        int a=indices[j],b=indices[j+1],c=indices[j+2];
                                        if(uv[a].w!=21 || uv[a].x<0 || uv[a].y!=0)continue;
                                        int bank=vertices[a].x<0 ? 1 : 2;
                                        if(uv[a].x<1 && uv[a].z>0 && uv[a].z<stainLimit && Tinted(rockColors[a]))
                                            minerals|=bank;
                                        if(Back(vertices[a],vertices[b],vertices[c]))backs|=bank;
                                        if(!Crown(vertices[a],vertices[b],vertices[c]))continue;
                                        Expect(profile.Code,"unweathered upper crest",!Tinted(rockColors[a]) &&
                                            !Tinted(rockColors[b]) && !Tinted(rockColors[c]),
                                            $"Protected crest has shoreline stain at {vertices[a]:F5}");
                                        caps|=bank;
                                        planes++;
                                    }
                                    var rimPoint=Vector3.up*lip;
                                    Expect(profile.Code,"weathered tidal faces",minerals==bothBanks,
                                        $"{profile.Code} stain on eligible tidal faces={minerals}");
                                    var root=new Vector3(0,lip+.67f,0);
                                    var end=root+new Vector3(2,.27f,0);
                                    var nose=root+Vector3.forward;
                                    Expect(profile.Code,"inclined broad shoulders",Crown(root,nose,end) && !Crown(root,nose,end*.2f+root*.8f) &&
                                        caps==bothBanks,$"{profile.Code} missing inclined broad shoulders on banks {caps}");
                                    Expect(profile.Code,"landward shoulders",Back(rimPoint,nose,rimPoint+Vector3.right) &&
                                        !Back(rimPoint,root,rimPoint+Vector3.right) && backs==bothBanks,
                                        $"{profile.Code} missing landward rock shoulders on banks {backs}");
                                    CheckForelandDraft(profile,sea,vertices,uv,indices,
                                        (name,passed,detail)=>Expect(profile.Code,name,passed,detail));
                                    Debug.Log($"Cape face {profile.Code} raised={height:F3}m reefs={reefs} caps={planes} " +
                                        $"vertices={vertices.Length} triangles={indices.Length/3}");
                                }
                                Observe(profile.Code,"cape stone prerequisites",()=>CheckCapeStones(profile,sea,picker,
                                    vertices,uv,indices,deposits,(name,passed,detail)=>Expect(profile.Code,name,passed,detail)));
                                int west=0,east=0;
                                foreach (var p in picker.sharedMesh.vertices)
                                {
                                    if (channel==0 || Mathf.Abs(p.x)!=channel || p.z<=mouth || p.z>=toe) continue;
                                    Expect(profile.Code,"inlet wall contact",faces.Contains(p),$"{profile.Code} disconnected inlet wall at {p}");
                                    if (p.x<0) west++; else east++;
                                }
                                Expect(profile.Code,"inlet wall coverage",channel==0 ? faces.Count==0 : west>0 && east>0,
                                    $"{profile.Code} inlet walls disagree with the surveyed opening");
                            }
                            finally
                            {
                                filter.sharedMesh=null;
                                Object.DestroyImmediate(visual);
                                visual=null;
                            }
                            foreach (var cut in sea.Cuts)
                            {
                                Expect(profile.Code,"rendered lip",rim.Contains((cut.X,cut.Y)) && rim.Contains((cut.EndX,cut.EndY)),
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
                                    bool land=picker.Raycast(ray,out var top,Mathf.Infinity);
                                    bool wet=bed.Raycast(ray,out _,Mathf.Infinity);
                                    bool supported=land==(sign>0) && wet==(sign<0) && sea.Wet(sx,sy)==wet;
                                    Expect(profile.Code,"coastal cut halves",supported,
                                        $"{profile.Code} cut at {sx},{sy} expected dry {sign>0}, ground={land}, bed={wet}");
                                    if(supported && land)
                                        Expect(profile.Code,"coastal cut public grade",
                                            Mathf.Abs(top.point.y-sea.Grade(sx,sy)*.001f)<.001f,
                                            $"{profile.Code} dry cut at {sx},{sy}, grade={sea.Grade(sx,sy)}mm picker={top.point.y*1000:F3}mm");
                                    if (cut.Region<RidgeMap.Banks && sign>0 && land && !wet)
                                        changedBanks|=1<<cut.Region;
                                }
                                checkedCuts++;
                            }
                        }
                        finally
                        {
                            Object.DestroyImmediate(shoreOwner);
                            if(ground!=null) Object.DestroyImmediate(ground);
                            if(visual!=null) Object.DestroyImmediate(visual);
                            var submerged=bed.sharedMesh;
                            bed.sharedMesh=null;
                            if(submerged!=null) Object.DestroyImmediate(submerged);
                        }
                        Expect(profile.Code,"oblique cut fixture",checkedCuts>0,$"{profile.Code} has no testable oblique patches");
                        Expect(profile.Code,"oblique cut coverage",changedBanks==(1<<RidgeMap.Banks)-1,$"{profile.Code} an empty cut passed on one bank");
                        Debug.Log($"Survey triangles {profile.Code} wrongDiagonalRejected=4 feeder=2 emptyFillRejected={changedBanks} cuts={checkedCuts}/{sea.Cuts.Length}");
                    }
                }
                finally { Object.DestroyImmediate(owner); }
            }
            Expect("both","field-deck witness",fieldWitness,"No oblique legal private field-deck disclosure control");
            Expect("both","dry return coverage",treads==2*RidgeMap.Banks,$"Missing dry return controls, got {treads}");
            Check(failures.Count==0 && capeFailures.Count==0,string.Join("\n",failures.Select(p=>
                $"{p.Key.Survey} {p.Key.Check}: {p.Value.Count} failed; {p.Value.First}").Concat(capeFailures)));
        }

        private static void CheckCapeStones(RidgeMap map,RidgeCoast sea,MeshCollider dry,
            Vector3[] v,List<Vector4> uv,int[] ix,HashSet<int> deposits,Action<string,bool,string> Expect)
        {
            const int both=(1<<RidgeMap.Banks)-1;
            const float tide=ValleyFall.Water,draft=tide-RidgeCoast.Draft*.001f;
            float turn=sea.SideStart*.001f,edge=(map.MainY-sea.BaseY)*.001f;
            bool Window(Vector3 p)=>p.z>edge && Mathf.Abs(p.x)>turn &&
                Mathf.Abs(p.x)<turn+ValleyTerrain.OutcropReach;
            bool Tagged(int k)=>uv[k].w==21 && uv[k].y==0 && uv[k].x==-1;
            var adjacent=new Dictionary<(Vector3,Vector3),int>();
            var parent=new Dictionary<int,int>();
            int Find(int k)
            {
                while(parent[k]!=k){parent[k]=parent[parent[k]];k=parent[k];}
                return k;
            }
            void Join(int face,Vector3 a,Vector3 b)
            {
                if(a.Equals(b))return;
                if(adjacent.TryGetValue((b,a),out int other))parent[Find(face)]=Find(other);
                else adjacent[(a,b)]=face;
            }
            var faces=new List<int>();
            for(int i=0;i<ix.Length;i+=3)
            {
                int a=ix[i],b=ix[i+1],c=ix[i+2];
                if(!Tagged(a) && !Tagged(b) && !Tagged(c))continue;
                if(!Window(v[a]) && !Window(v[b]) && !Window(v[c]))continue;
                Expect("whole stone tag",Tagged(a)&&Tagged(b)&&Tagged(c),$"partial tag at face {i/3}");
                faces.Add(i);parent.Add(i,i);
                Join(i,v[a],v[b]);Join(i,v[b],v[c]);Join(i,v[c],v[a]);
            }
            // Finite chord, including the endpoint bisector. Keep both the authored
            // reach and the effective hull clearance. No angular inflation.
            double Shortest(int x,int y)
            {
                double nearest=double.PositiveInfinity;
                void Include(int ax,int ay,int bx,int by)
                {
                    double dx=bx-ax,dy=by-ay;
                    double t=Math.Clamp(((x-ax)*dx+(y-ay)*dy)/(dx*dx+dy*dy),0,1);
                    double u=x-ax-t*dx,w=y-ay-t*dy;
                    nearest=Math.Min(nearest,Math.Sqrt(u*u+w*w));
                }
                foreach(var c in sea.Cuts)
                    if(c.Region<RidgeMap.Banks)Include(c.X,c.Y,c.EndX,c.EndY);
                foreach(var e in sea.Shores)
                {
                    if(e.Region>=RidgeMap.Banks)continue;
                    var end=e.At(e.Length);Include(e.X,e.Y,end.X,end.Y);
                }
                return nearest;
            }
            bool Protected(double run)=>run<=ValleyTerrain.TalusReach+1 &&
                run<map.Marine.StandOff-map.Marine.HullRadius;
            bool Veneer(float lift)=>lift>=-.019f && lift<=.071f;
            bool Span(bool crossing,float high,float low)=>crossing && high>tide && low<draft;
            Expect("stone adverse",Veneer(.05f) && !Veneer(.08f) &&
                Protected(ValleyTerrain.TalusReach) && !Protected(ValleyTerrain.TalusReach+2) &&
                Span(true,tide+.1f,draft-.1f) && !Span(true,tide+.1f,draft) &&
                !Span(false,tide+.1f,draft-.1f),"floating veneer, offshore stone or missing keel accepted");
            int paired=0,nearby=0,anyWet=0,anyRoots=0,anyTop=0;
            var seen=new HashSet<int>();
            foreach(var piece in faces.GroupBy(Find))
            {
                bool sampled=false,wet=false,land=false,seated=false,skin=true,crossing=false;
                float high=float.NegativeInfinity,low=float.PositiveInfinity;
                var first=v[ix[piece.Key]];
                foreach(int i in piece)
                {
                    var a=v[ix[i]];var b=v[ix[i+1]];var c=v[ix[i+2]];
                    float lo=Mathf.Min(a.y,Mathf.Min(b.y,c.y)),hi=Mathf.Max(a.y,Mathf.Max(b.y,c.y));
                    crossing|=lo<tide && hi>tide;
                    low=Mathf.Min(low,lo);high=Mathf.Max(high,hi);
                    var mid=(a+b+c)/3;
                    if(skin) skin=dry.Raycast(new Ray(mid+Vector3.up,Vector3.down),out var h,2) &&
                        Veneer(mid.y-h.point.y);
                    for(int j=0;j<3;j++)
                    {
                        int k=ix[i+j];
                        if(deposits.Contains(k)){sampled=true;seen.Add(k);}
                        var p=v[k];
                        int x=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),y=map.MainY-Mathf.RoundToInt(p.z*1000);
                        if(!sea.Wet(x,y))
                        {
                            land=true;
                            seated|=p.y<=sea.DryGrade(x,y)*.001f+.001f;
                            continue;
                        }
                        wet=true;
                        double run=Shortest(x,y);
                        Expect("stone wet bearing",Protected(run) && !sea.Navigable(x,y),
                            $"piece {first:F5}, vertex {p:F5}, shore {run:F2}mm");
                    }
                }
                int mask=first.x<0 ? 1 : 2;
                bool rooted=low<draft;
                bool full=wet && Span(crossing,high,low);
                if(full)nearby|=mask;
                if(!sampled)continue;
                // A buried dry heel may support a sloping shelf. All-wet detached
                // debris has no landward support and keeps the original height cap.
                bool support=land ? skin || seated || rooted : rooted && high<RidgeCoast.BankHeight*.001f;
                Expect("detached deposit support",support,
                    $"piece {first:F5} dry={land} wet={wet} veneer={skin} seated={seated} range={low:F4}..{high:F4}");
                if(wet)anyWet|=mask;
                if(rooted)anyRoots|=mask;
                if(high>tide)anyTop|=mask;
                if(full && support)paired|=mask;
            }
            Expect("stone accounting",seen.SetEquals(deposits),$"checked {seen.Count}/{deposits.Count} tagged vertices");
            Expect("detached deposit height coverage",paired==both,
                $"wet={anyWet} tops={anyTop} roots={anyRoots} connected={paired} full foreland={nearby}");
        }

        // The continuous shore strip owns thirteen rows, including the
        // deliberately landward heel. Identify complete indexed strips
        // before assigning draft coverage to their seaward rows.
        private static void CheckForelandDraft(RidgeMap map,RidgeCoast sea,
            Vector3[] vertices,List<Vector4> uv,int[] indices,Action<string,bool,string> Expect)
        {
            const int rows=13,rimRow=3,shallowToe=8,stripIndices=(rows-1)*6;
            const float rounding=.001f;
            const int both=(1<<RidgeMap.Banks)-1;
            int hullGap=map.Marine.StandOff-map.Marine.HullRadius;
            var stations=new HashSet<int>();
            var cuts=sea.Cuts.ToArray().Where(c=>c.Region<RidgeMap.Banks && c.Bounds.T<sea.BaseY).ToArray();
            var joints=new HashSet<Vector2>();
            foreach(var cut in cuts)
            {
                joints.Add(new Vector2((cut.X-RidgeLayout.OriginX)*.001f,(map.MainY-cut.Y)*.001f));
                joints.Add(new Vector2((cut.EndX-RidgeLayout.OriginX)*.001f,(map.MainY-cut.EndY)*.001f));
            }
            int neutral=0,knees=0;
            static bool Contained(Vector2 start,Vector2 end,Vector2 probe,float tolerance)
            {
                var segment=end-start;
                float t=segment.sqrMagnitude>0 ? Vector2.Dot(probe-start,segment)/segment.sqrMagnitude : 0;
                return (probe-Vector2.Lerp(start,end,t)).sqrMagnitude<=tolerance*tolerance;
            }
            Expect("ledge knee control",Contained(Vector2.zero,Vector2.right,Vector2.right*.5f,rounding) &&
                !Contained(Vector2.zero,Vector2.right,Vector2.right*(1+2*rounding),rounding) &&
                !Contained(Vector2.zero,Vector2.right,Vector2.right*.5f+Vector2.up*(2*rounding),rounding),
                "Midpoint, displaced or overextended knee");
            int seaward=0,deep=0,raised=0;
            bool Foreland(Vector3 p)
            {
                float offset=Mathf.Abs(p.x)-sea.SideStart*.001f;
                return offset>0 && offset<ValleyTerrain.OutcropReach && p.z>(map.MainY-sea.BaseY)*.001f;
            }
            static double Segment(double x,double y,int ax,int ay,int bx,int by)
            {
                double dx=(double)bx-ax,dy=(double)by-ay;
                double t=Math.Clamp(((x-ax)*dx+(y-ay)*dy)/(dx*dx+dy*dy),0,1);
                double u=x-ax-t*dx,v=y-ay-t*dy;
                return Math.Sqrt(u*u+v*v);
            }
            bool Protected(double distance)=>distance<hullGap;
            Expect("draft adverse control",Protected(Segment(15395,14605,0,0,30000,30000)) &&
                !Protected(Segment(15707,14293,0,0,30000,30000)) &&
                Segment(-300,400,0,0,0,-1000)==500,
                "Oblique hull margin or finite segment endpoint");
            bool Strip(int at,int lower)
            {
                for(int row=0;row<rows-1;row++)
                {
                    int i=at+6*row,a=lower+row,b=a+1,c=b+rows,d=a+rows;
                    if(indices[i]!=a || indices[i+1]!=b || indices[i+2]!=c ||
                        indices[i+3]!=a || indices[i+4]!=c || indices[i+5]!=d)return false;
                }
                return true;
            }
            for(int i=0;i+stripIndices<=indices.Length;i+=3)
            {
                int at=indices[i];
                if(indices[i+1]!=at+1 || indices[i+2]!=at+rows+1 || at+2*rows>vertices.Length ||
                    uv[at].w!=21 || uv[at].y!=0 || uv[at].x<0)continue;
                if(!Foreland(vertices[at+rimRow]) && !Foreland(vertices[at+rows+rimRow]))continue;
                if(!Strip(i,at))continue;
                if(stations.Add(at))CheckStation(at);
                if(stations.Add(at+rows))CheckStation(at+rows);
                i+=stripIndices-3;
            }
            void CheckStation(int at)
            {
                var rim=vertices[at+rimRow];
                if(!Foreland(rim))return;
                int bank=rim.x<0 ? 1 : 2;
                double x=RidgeLayout.OriginX+rim.x*1000.0,y=map.MainY-rim.z*1000.0;
                double nearest=double.PositiveInfinity;
                foreach(var cut in cuts)
                {
                    var b=cut.Bounds;
                    if(x<b.L-1 || x>b.R+1 || y<b.T-1 || y>b.B+1)continue;
                    nearest=Math.Min(nearest,Segment(x,y,cut.X,cut.Y,cut.EndX,cut.EndY));
                }
                foreach(var edge in sea.Shores)
                {
                    var end=edge.At(edge.Length);
                    if(x<Math.Min(edge.X,end.X)-1 || x>Math.Max(edge.X,end.X)+1 ||
                        y<Math.Min(edge.Y,end.Y)-1 || y>Math.Max(edge.Y,end.Y)+1)continue;
                    nearest=Math.Min(nearest,Segment(x,y,edge.X,edge.Y,end.X,end.Y));
                }
                Expect("profile rim support",nearest<1,$"Rim {rim:F5} is {nearest:F3}mm from the finite shore");
                if(nearest>=1)return;
                // In plan the exposed knee stays inside its rooted shoulder
                // and washline. The two incident sections meet without a
                // fracture at an actual chart endpoint. Preserve the original
                // gravel interpolation there, independently of mineral grade.
                Vector2 Plan(int row)=>new(vertices[at+row].x,vertices[at+row].z);
                var shoulder=Plan(rimRow+1);
                var knee=Plan(rimRow+2);
                var washline=Plan(rimRow+3);
                Expect("ledge knee bounds",Contained(shoulder,washline,knee,rounding),
                    $"Rim {rim:F5}, shoulder {shoulder:F5}, knee {knee:F5}, washline {washline:F5}");
                knees++;
                if(joints.Contains(Plan(rimRow)) && (washline-shoulder).magnitude>4*rounding)
                {
                    var original=Vector2.Lerp(shoulder,washline,.44f);
                    Expect("neutral ledge joint",(knee-original).magnitude<=rounding,
                        $"Rim {rim:F5}, knee {knee:F5}, neutral {original:F5}");
                    neutral|=bank;
                }
                var heel=vertices[at];
                int hx=RidgeLayout.OriginX+Mathf.RoundToInt(heel.x*1000),hy=map.MainY-Mathf.RoundToInt(heel.z*1000);
                bool buried=heel.y<=sea.DryGrade(hx,hy)*.001f+rounding;
                var toe=vertices[at+shallowToe];
                float ox=toe.x-rim.x,oz=toe.z-rim.z;
                bool landward=(heel.x-rim.x)*ox+(heel.z-rim.z)*oz<=rounding*rounding;
                Expect("landward heel",buried && landward,
                    $"Heel {heel:F5} lacks backed landward support relative to rim {rim:F5}");
                float offset=Mathf.Abs(rim.x)-sea.SideStart*.001f;
                if(buried && landward && offset>=RidgeCoast.DryLength*.001f &&
                    offset<=(RidgeCoast.DryLength+RidgeCoast.DockHalf)*.001f &&
                    Mathf.Max(vertices[at+1].y,vertices[at+2].y)>rim.y+rounding)
                    raised|=bank;
                for(int row=rimRow+1;row<=shallowToe;row++)
                {
                    var p=vertices[at+row];
                    double dx=(p.x-rim.x)*1000.0,dz=(p.z-rim.z)*1000.0;
                    double run=Math.Sqrt(dx*dx+dz*dz);
                    int px=RidgeLayout.OriginX+Mathf.RoundToInt(p.x*1000),py=map.MainY-Mathf.RoundToInt(p.z*1000);
                    bool wet=run<=1 || sea.Wet(px,py);
                    // The point is within the stand-off minus hull margin
                    // of a true shore segment. Triangle inequality rules
                    // out a legal hull centre reaching its above-draft face.
                    bool safe=run<=ValleyTerrain.TalusReach+1 && Protected(run+nearest) && wet;
                    Expect("foreland draft",safe,$"Rim {rim:F5}, row {row} at {p:F5}, outward run={run:F3}mm wet={wet}");
                    if(safe && run>1)seaward|=bank;
                }
                for(int row=shallowToe+1;row<rows;row++)
                {
                    var p=vertices[at+row];
                    bool below=p.y<ValleyFall.Water-RidgeCoast.Draft*.001f;
                    Expect("foreland reef depth",below,$"Rim {rim:F5}, reef row {row} at {p:F5}");
                    if(below)deep|=bank;
                }
            }
            Expect("neutral ledge coverage",neutral==both,$"Real chart joint banks {neutral}");
            Debug.Log($"Ledge knees {map.Code} stations={knees} neutral banks={neutral}");
            Expect("foreland draft coverage",seaward==both && deep==both,
                $"Stations={stations.Count}, shallow coverage={seaward}, deep coverage={deep}");
            Expect("exposed return",raised==both,$"Stations={stations.Count}, raised local crowns={raised}");
        }

        // Separate the mineral bed from the combined dry grade. The
        // crest and falling face select the rock; the collider must meet
        // the complete surveyed surface at both.
        private static void CheckOutcropPicks(RidgeMap map,RidgeCoast next,
            ValleySea.Chart chart,MeshCollider floor)
        {
            const int toleranceMillimetres=10,minContrast=2*toleranceMillimetres;
            int banks=0,checks=0;
            float worst=0;
            void Pick(int x,int y,int rise)
            {
                var point=RidgeField.World(x,y,map.Station);
                point.y=next.Grade(x,y)*.001f;
                var axis=new Vector3(x<RidgeLayout.OriginX ? .31f : -.31f,-1,.21f).normalized;
                var ray=new Ray(point-axis*8,axis);
                float limit=ValleyScene.GroundLimit(ray,map,(map.MainY-next.ShelfTop)*.001f);
                bool saw=floor.Raycast(ray,out var hit,limit);
                float error=(hit.point-point).magnitude*1000;
                var vertical=new Ray(point+Vector3.up*8,Vector3.down);
                bool blocked=floor.Raycast(vertical,out _,8+rise*.0005f);
                Check(saw && error<toleranceMillimetres && blocked &&
                    !floor.Raycast(vertical,out _,8-rise*.0005f),
                    $"{map.Code} outcrop {x},{y} expected={point} hit={hit.point} error={error:F3}mm blocked={blocked}");
                worst=Mathf.Max(worst,error);
                checks++;
            }
            foreach(var p in next.OutcropPeaks)
            {
                int height=next.RockRise(p.X,p.Y);
                Check(height>0 && !next.Wet(p.X,p.Y),$"{map.Code} missing dry outcrop at {p}");
                Check(map.Grade(p.X,p.Y)==next.Grade(p.X,p.Y),$"{map.Code} outcrop ground disagrees at {p}");
                Pick(p.X,p.Y,height);
                int y=p.Y,rise;
                do
                {
                    y-=RidgeMap.ReliefPitch/8;
                    rise=next.RockRise(p.X,y);
                }
                while(y>next.Top && 2*rise>height);
                Check(4*rise>=height && 2*rise<=height && !next.Wet(p.X,y),
                    $"{map.Code} no descending dry face at {p.X},{y}, rock rise={rise}/{height}");
                Pick(p.X,y,rise);
                banks|=p.X<RidgeLayout.OriginX ? 1 : 2;
            }
            Check(banks==(1<<RidgeMap.Banks)-1,
                $"{map.Code} missing outcrop coverage on banks {banks}");

            // Reconstruct the old corner-only chord independently of
            // PhysX and the mesh refiner. The same chord must also cut
            // across the mineral bed; a stronger terrain-only mismatch
            // would not exercise the interrupted rock.
            var gaps=new (int X,int Y,int Rock,int Grade,int Chord,int RockDelta,int Signal)[RidgeMap.Banks];
            for(int j=0;j+1<chart.Y.Length;j++)
            {
                int t=chart.Y[j],b=chart.Y[j+1];
                if(!next.CrossesOutcrop(chart.X[0],t,chart.X[chart.X.Length-1],b))continue;
                for(int i=0;i+1<chart.X.Length;i++)
                {
                    int l=chart.X[i],r=chart.X[i+1];
                    if(!chart.Dry[i,j] || chart.Split(i,j,out _) || !next.CrossesOutcrop(l,t,r,b))continue;
                    int x=l+(r-l)/2,y=t+(b-t)/2;
                    int rock=next.RockRise(x,y);
                    if(rock<=minContrast || next.Wet(x,y))continue;
                    int nw=next.Grade(l,t),ne=next.Grade(r,t),sw=next.Grade(l,b),se=next.Grade(r,b);
                    bool primary=Math.Abs(nw-se)<=Math.Abs(ne-sw);
                    int chord=(primary ? nw+se : ne+sw)/2;
                    int rockChord=(primary ? next.RockRise(l,t)+next.RockRise(r,b) :
                        next.RockRise(r,t)+next.RockRise(l,b))/2;
                    int grade=next.Grade(x,y),delta=grade-chord,rockDelta=rock-rockChord;
                    if(Math.Sign(delta)!=Math.Sign(rockDelta))continue;
                    int bank=x<RidgeLayout.OriginX ? 0 : 1;
                    int signal=Math.Min(Math.Abs(delta),Math.Abs(rockDelta));
                    if(signal>gaps[bank].Signal)gaps[bank]=(x,y,rock,grade,chord,rockDelta,signal);
                }
            }
            foreach(var gap in gaps)
            {
                if(map.Expanded)Check(gap.Signal>minContrast,
                    $"{map.Code} missing rock-specific outcrop chord control {gap}");
                if(gap.Signal<=minContrast)continue;
                Pick(gap.X,gap.Y,gap.Rock);

                // A ray stopping halfway between the two levels gives
                // opposite results on the real grade and the old chord.
                var point=RidgeField.World(gap.X,gap.Y,map.Station);
                point.y=Math.Max(gap.Grade,gap.Chord)*.001f+8;
                var vertical=new Ray(point,Vector3.down);
                float cut=point.y-(gap.Grade+gap.Chord)*.0005f;
                bool blocked=floor.Raycast(vertical,out _,cut);
                Check(blocked==(gap.Grade>gap.Chord) &&
                    floor.Raycast(vertical,out var hit,point.y-gap.Grade*.001f+.01f) &&
                    Mathf.Abs(hit.point.y*1000-gap.Grade)<toleranceMillimetres &&
                    Mathf.Abs(hit.point.y*1000-gap.Chord)>toleranceMillimetres,
                    $"{map.Code} outcrop chord {gap} blocked={blocked}");
            }
            Debug.Log($"Outcrop picks {map.Code} probes={checks} worst={worst:F3}mm " +
                $"gaps={gaps[0]}/{gaps[1]}");
        }

        // Bin the uncooked faces once. The normal and ray intersection
        // use double precision on the original mesh vertices, independently
        // of PhysX. Only faces in the projected ray's small footprint matter.
        private sealed class GullyRayReference
        {
            private readonly Vector3[] vertices;
            private readonly int[] faces;
            private readonly Dictionary<(int X,int Z),List<int>> cells=new();

            private static int Cell(double metres)=>(int)Math.Floor(metres/8);

            internal GullyRayReference(Mesh mesh)
            {
                vertices=mesh.vertices;
                faces=mesh.triangles;
                for(int face=0;face<faces.Length;face+=3)
                {
                    var a=vertices[faces[face]];
                    var b=vertices[faces[face+1]];
                    var c=vertices[faces[face+2]];
                    int left=Cell(Math.Min(a.x,Math.Min(b.x,c.x)));
                    int right=Cell(Math.Max(a.x,Math.Max(b.x,c.x)));
                    int near=Cell(Math.Min(a.z,Math.Min(b.z,c.z)));
                    int far=Cell(Math.Max(a.z,Math.Max(b.z,c.z)));
                    for(int x=left;x<=right;x++)
                    for(int z=near;z<=far;z++)
                    {
                        if(!cells.TryGetValue((x,z),out var bucket))
                            cells.Add((x,z),bucket=new List<int>());
                        bucket.Add(face);
                    }
                }
            }

            internal (double Front,double Back) First(Ray ray,double limit)
            {
                var origin=ray.origin;
                var axis=ray.direction;
                double endX=origin.x+axis.x*limit,endZ=origin.z+axis.z*limit;
                double front=double.PositiveInfinity,back=double.PositiveInfinity;
                for(int x=Cell(Math.Min(origin.x,endX));x<=Cell(Math.Max(origin.x,endX));x++)
                for(int z=Cell(Math.Min(origin.z,endZ));z<=Cell(Math.Max(origin.z,endZ));z++)
                {
                    if(!cells.TryGetValue((x,z),out var bucket))continue;
                    foreach(int face in bucket)
                    {
                        var a=vertices[faces[face]];
                        var b=vertices[faces[face+1]];
                        var c=vertices[faces[face+2]];
                        // Solve the ray against the face plane and its
                        // barycentric domain. Positive determinant faces the eye.
                        double ex=(double)b.x-a.x,ey=(double)b.y-a.y,ez=(double)b.z-a.z;
                        double fx=(double)c.x-a.x,fy=(double)c.y-a.y,fz=(double)c.z-a.z;
                        double px=axis.y*fz-axis.z*fy,py=axis.z*fx-axis.x*fz,pz=axis.x*fy-axis.y*fx;
                        double det=ex*px+ey*py+ez*pz;
                        if(det==0)continue;
                        double dx=(double)origin.x-a.x,dy=(double)origin.y-a.y,dz=(double)origin.z-a.z;
                        double u=(dx*px+dy*py+dz*pz)/det;
                        if(u<0 || u>1)continue;
                        double qx=dy*ez-dz*ey,qy=dz*ex-dx*ez,qz=dx*ey-dy*ex;
                        double v=(axis.x*qx+axis.y*qy+axis.z*qz)/det;
                        if(v<0 || u+v>1)continue;
                        double t=(fx*qx+fy*qy+fz*qz)/det;
                        if(t<0 || t>limit)continue;
                        if(det>0)front=Math.Min(front,t);
                        else back=Math.Min(back,t);
                    }
                }
                return (front,back);
            }
        }

        // A filled channel can agree at every summit. Test the maximum
        // concavity even if its floor is hidden along the fixed oblique ray,
        // then test the strongest exposed concavity on that same flank.
        private static void CheckGullyPicks(RidgeMap map,RidgeCoast next,
            ValleySea.Chart chart,MeshCollider ground)
        {
            const int origin=RidgeLayout.OriginX;
            const float range=8,tolerance=.001f;
            var reference=new GullyRayReference(ground.sharedMesh);
            Check(!Physics.queriesHitBackfaces,$"{map.Code} gully picker querying back faces");
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var peak=next.SpurPeak(bank);
                Check(!next.Wet(peak.X,peak.Y) && next.RockRise(peak.X,peak.Y)>0,
                    $"{map.Code} missing dry crest on bank {bank}");
                var candidates=new[]{new List<(int X,int Y,int Drop)>(),new List<(int X,int Y,int Drop)>()};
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
                        if(drop>10)candidates[side].Add((x,y,drop));
                    }
                }
                var axis=new Vector3(bank==0 ? .31f : -.31f,-1,.21f).normalized;
                for(int side=0;side<candidates.Length;side++)
                {
                    var flank=candidates[side];
                    Check(flank.Count>0,$"{map.Code} missing cut on bank {bank} flank {side}");
                    bool maximum=true,visible=false;
                    foreach(var p in flank.OrderByDescending(p=>p.Drop))
                    {
                        var target=RidgeField.World(p.X,p.Y,map.Station);
                        target.y=map.Grade(p.X,p.Y)*.001f;
                        var ray=new Ray(target-axis*range,axis);
                        float limit=ValleyScene.GroundLimit(ray,map,(map.MainY-next.ShelfTop)*.001f);
                        Check(limit>=range,$"{map.Code} gully {p} clipped before floor at {limit:F4}m");
                        var expected=reference.First(ray,limit);
                        bool exposed=expected.Front< double.PositiveInfinity &&
                            (ray.GetPoint((float)expected.Front)-target).sqrMagnitude<tolerance*tolerance;
                        if(!maximum && !exposed)continue;

                        var vertical=new Ray(target+Vector3.up*(range+p.Drop*.001f),Vector3.down);
                        Check(!ground.Raycast(vertical,out _,range+p.Drop*.0005f) &&
                            ground.Raycast(vertical,out var direct,range+p.Drop*.001f+tolerance) &&
                            (direct.point-target).sqrMagnitude<tolerance*tolerance,
                            $"{map.Code} gully {p} lost the dry floor or filled the cut at {target:F5}");

                        bool found=ground.Raycast(ray,out var hit,limit);
                        if(exposed)
                        {
                            Check(found && (hit.point-target).sqrMagnitude<tolerance*tolerance,
                                $"{map.Code} exposed gully {p} expected {target:F5}, " +
                                $"reference={expected.Front:F5}m, PhysX found={found} {hit.point:F5}");
                            Debug.Log($"Gully picks {map.Code} bank={bank} flank={side} exposed={p} maximum={maximum}");
                            visible=true;
                            break;
                        }

                        bool nearFace=expected.Front<range-tolerance;
                        bool backFace=expected.Back<=range+tolerance;
                        double sky=ground.sharedMesh.bounds.max.y-ray.origin.y+1;
                        bool buriedEye=sky>0 &&
                            reference.First(new Ray(ray.origin,Vector3.up),sky).Back<double.PositiveInfinity;
                        Check(nearFace || backFace || buriedEye,
                            $"{map.Code} gully {p} has no independent occluder, front={expected.Front:F5}m " +
                            $"back={expected.Back:F5}m target {target:F5}");
                        Check(found==!double.IsPositiveInfinity(expected.Front) &&
                            (!found || ((hit.point-target).sqrMagnitude>=tolerance*tolerance &&
                                Math.Abs(hit.distance-expected.Front)<tolerance)),
                            $"{map.Code} hidden gully {p} geometry front={expected.Front:F5}m " +
                            $"back={expected.Back:F5}m, PhysX found={found} {hit.point:F5} at {hit.distance:F5}m");
                        Debug.Log($"Gully picks {map.Code} bank={bank} flank={side} hidden maximum={p} " +
                            $"front={expected.Front:F5}m back={expected.Back:F5}m buriedEye={buriedEye}");
                        maximum=false;
                    }
                    Check(visible,$"{map.Code} no exposed cut on bank {bank} flank {side} at the fixed angle");
                }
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
        private readonly struct CapeFront
        {
            internal readonly Vector3 Position;
            internal readonly float Alpha,Gap,Freeboard;
            internal CapeFront(Vector3 position,float alpha,float gap,float freeboard)
            { Position=position; Alpha=alpha; Gap=gap; Freeboard=freeboard; }
            internal static CapeFront Blend(CapeFront a,CapeFront b,float t)=>
                new(Vector3.LerpUnclamped(a.Position,b.Position,t),Mathf.LerpUnclamped(a.Alpha,b.Alpha,t),
                    Mathf.LerpUnclamped(a.Gap,b.Gap,t),Mathf.LerpUnclamped(a.Freeboard,b.Freeboard,t));
        }

        // Shader inputs interpolate over the indexed dry face. A fully
        // pigmented vertex below the crest gate cannot witness exposure.
        // Conversely, no single stored vertex needs to satisfy every gate
        // if a positive-area piece of its physical face satisfies them.
        private static bool CapeFrontArea(CapeFront a,CapeFront b,CapeFront c,
            int side,float inner,float outer,float crest,float lip,out Vector3 witness)
        {
            const float alpha=192;
            witness=default;
            Span<CapeFront> from=stackalloc CapeFront[8],to=stackalloc CapeFront[8];
            from[0]=a; from[1]=b; from[2]=c;
            int length=3;
            float Distance(CapeFront p,int edge)=>edge switch
            {
                0=>p.Alpha-alpha,1=>p.Freeboard-crest,2=>lip-p.Gap,
                3=>side*p.Position.x-inner,_=>outer-side*p.Position.x
            };
            for(int edge=0;edge<5;edge++)
            {
                int clipped=0;
                var prior=from[length-1];
                float previous=Distance(prior,edge);
                for(int i=0;i<length;i++)
                {
                    var p=from[i];
                    float distance=Distance(p,edge);
                    if((previous<0)!=(distance<0))to[clipped++]=CapeFront.Blend(prior,p,previous/(previous-distance));
                    if(distance>=0)to[clipped++]=p;
                    prior=p;
                    previous=distance;
                }
                if(clipped<3)return false;
                var swap=from; from=to; to=swap;
                length=clipped;
            }
            for(int i=1;i+1<length;i++)
            {
                var p=from[0];var q=from[i];var r=from[i+1];
                var area=Vector3.Cross(q.Position-p.Position,r.Position-p.Position);
                if(area.y<=0)continue;
                var mid=CapeFront.Blend(CapeFront.Blend(p,q,.5f),r,1f/3);
                if(mid.Alpha<alpha || mid.Freeboard<=crest || mid.Gap>=lip ||
                    side*mid.Position.x<=inner || side*mid.Position.x>=outer)continue;
                witness=mid.Position;
                return true;
            }
            return false;
        }

        private static void CheckCapeBeds(RidgeMap map,RidgeCoast sea,ValleySea.Chart chart,
            Mesh visual,MeshCollider ground,Mesh submerged,Vector3[] vertices,
            List<Vector4> uv,int[] indices,List<string> failures)
        {
            const int origin=RidgeLayout.OriginX;
            const float lip=RidgeCoast.BankHeight*.001f,water=ValleyFall.Water;
            int tail=vertices.Length-ground.sharedMesh.vertexCount;
            var normals=ground.sharedMesh.normals;
            var colors=visual.colors32;
            const VertexAttribute normalLane=VertexAttribute.Normal;
            Check(visual.GetVertexAttributeFormat(normalLane)==VertexAttributeFormat.Float32 &&
                visual.GetVertexAttributeDimension(normalLane)==3,$"{map.Code} cape visual normal layout");
            using var visualData=Mesh.AcquireReadOnlyMeshData(visual);
            int normalStream=visualData[0].GetVertexAttributeStream(normalLane);
            int normalStride=visualData[0].GetVertexBufferStride(normalStream)/sizeof(float);
            int normalOffset=visualData[0].GetVertexAttributeOffset(normalLane)/sizeof(float);
            var visualNormalData=visualData[0].GetVertexData<float>(normalStream);
            var points=new HashSet<(int X,int Y)>();
            void Mark(int x,int y)
            {
                int radius=Math.Abs(x-origin)-sea.SideStart;
                if(radius==RidgeCoast.DockHalf || radius==RidgeCoast.DryLength)
                    points.Add((x,y));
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
            var pier=RidgePier.For(map.Scale);
            int service=pier.ServiceDistance;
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
            // The dry top also carries scour on the real tidal fringe and
            // mineral on sloping returns. Those follow the water line and
            // public coastal land, including terrain below the old bank lip.
            var workingShore=sea.Shores.ToArray().Where(e=>e.Region<RidgeMap.Banks &&
                e.Length>=2*sea.DockFrontHalf).ToArray();
            bool ShoreExposure(Vector3 p,Vector3 normal,int x,int y,int a,int b)
            {
                var band=chart.Band[a,b];
                if(p.y<=lip && band.Gap<ValleyTerrain.OutcropDepth && y<sea.Bottom)return true;

                int radius=Math.Abs(x-origin);
                if((radius<=sea.SideStart && y>=sea.ShelfTop) || y>=sea.Bottom || band.Gap<=0 ||
                    (map.NorthOutletHalf>0 && radius<=map.NorthOutletHalf) ||
                    (y<sea.ShelfTop && sea.RockRise(x,y)>0))return false;
                if(p.y>lip && normal.y<.999f)return true;
                foreach(var edge in workingShore)
                {
                    int dx=x-edge.X,dy=y-edge.Y;
                    int landward=-edge.DX*dx-edge.DY*dy;
                    int along=-edge.DY*dx+edge.DX*dy;
                    if(landward>0 && landward<=pier.DryLength+RidgeCoast.Slope &&
                        Math.Max(-along,along-edge.Length)<ValleyTerrain.OutcropDepth*1000)return true;
                }
                return false;
            }
            float PublicHeight(int x,int y,bool clipped)
            {
                if(clipped)return sea.DryGrade(x,y)*.001f;
                // These two shared borders retain the straight segment
                // joining the inland relief knots, even when the chart
                // inserts an extra station for a shore chord elsewhere.
                int radius=Math.Abs(x-origin);
                bool mouth=y==sea.ShelfTop && radius<=sea.SideStart;
                if(!mouth && (y<sea.ShelfTop || radius!=sea.SideStart))return sea.Grade(x,y)*.001f;
                const int pitch=RidgeMap.ReliefPitch;
                int at=mouth ? x : y;
                int offset=at-(mouth ? origin : RidgeLayout.SouthY);
                int cell=(int)Math.Floor(offset/(double)pitch)*pitch+(mouth ? origin : RidgeLayout.SouthY);
                int left=Math.Max(cell,mouth ? origin-sea.SideStart : sea.ShelfTop);
                int right=Math.Min(cell+pitch,mouth ? origin+sea.SideStart : sea.Bottom);
                if(at<=left || at>=right)return sea.Grade(x,y)*.001f;
                int from=mouth ? sea.Grade(left,y) : sea.Grade(x,left);
                int to=mouth ? sea.Grade(right,y) : sea.Grade(x,right);
                return (float)(from+(to-from)*(at-left)/(double)(right-left))*.001f;
            }
            // The shader blends three bedding projections using the
            // surveyed normal. A steep dry crest can legitimately face
            // more across the coast than upward. Check both meshes against
            // the public grade tangents, including the irregular split edge.
            static bool MatchesNormal(Vector3 expected,Vector3 actual)=>
                (expected-actual).sqrMagnitude<1e-8f;
            Vector3 SurveyNormal(int x,int y)
            {
                const int reach=250;
                var east=new Vector3(2*reach,sea.DryGrade(x+reach,y)-sea.DryGrade(x-reach,y),0);
                var north=new Vector3(0,sea.DryGrade(x,y-reach)-sea.DryGrade(x,y+reach),2*reach);
                return Vector3.Cross(north,east).normalized;
            }
            var steep=new Vector3(1,2,3).normalized;
            Check(!MatchesNormal(steep,Vector3.up) && !MatchesNormal(steep,-steep),
                $"{map.Code} flattened or reversed dry normal admitted");
            // Compare the actual stored float coordinates on both sides.
            // Mono can keep an inline mm-to-m product at extra precision
            // after the mesh coordinate has already rounded to binary32.
            // Rounded mm alone would also admit an off-station midpoint.
            var column=Array.ConvertAll(chart.X,x=>RidgeField.World(x,map.MainY,map.Station).x);
            var row=Array.ConvertAll(chart.Y,y=>RidgeField.World(origin,y,map.Station).z);
            bool Station(Vector3 p,int a,int b)=>
                a>=0 && b>=0 && p.x==column[a] && p.z==row[b];
            // Exact grade seams can introduce dry vertices into a
            // partially clipped chart cell. Require real parcel bounds,
            // a survey lattice crossing and the closed dry polygon.
            var publicCuts=sea.Cuts.ToArray();
            bool CutContact(Vector3 point,int x,int y,int a,int b,out int columnIndex,out int rowIndex)
            {
                const int pitch=RidgeMap.ReliefPitch;
                int dx=x-sea.Left,dy=y-sea.Top;
                int diagonal=Math.Abs((dx-dy)%pitch);
                columnIndex=a;rowIndex=b;
                if(dx%pitch!=0 && dy%pitch!=0 && diagonal>1 && diagonal<pitch-1)return false;
                bool parcel=false;
                foreach(var cut in publicCuts)
                {
                    var bounds=cut.Bounds;
                    if(x>=bounds.L && x<=bounds.R && y>=bounds.T && y<=bounds.B &&
                        cut.Cross(x,y)>=-(Math.Abs((long)cut.EndX-cut.X)+Math.Abs((long)cut.EndY-cut.Y)))
                    { parcel=true;break; }
                }
                if(!parcel)return false;
                Vector2 Position(int k)
                {
                    if(k>=0)return new Vector2(column[k%width],row[k/width]);
                    var seam=chart.Seam[~k];
                    return new Vector2(seam.X,seam.Z);
                }
                bool Contains(int[] land)
                {
                    bool positive=false,negative=false;
                    for(int k=0;k<land.Length;k++)
                    {
                        var u=Position(land[k]);var v=Position(land[(k+1)%land.Length]);
                        double vx=(double)v.x-u.x,vz=(double)v.y-u.y;
                        double cross=vx*(point.z-(double)u.y)-vz*(point.x-(double)u.x);
                        // Compare closed geometry at the half-mm rounding
                        // boundary of the public integer survey.
                        double rounding=.0005*(Math.Abs(vx)+Math.Abs(vz));
                        positive|=cross>rounding;
                        negative|=cross< -rounding;
                    }
                    return land.Length>=3 && !(positive && negative);
                }
                for(int j=Math.Max(0,b-1);j<=Math.Min(row.Length-2,b+1);j++)
                for(int i=Math.Max(0,a-1);i<=Math.Min(width-2,a+1);i++)
                {
                    if(point.x<column[i] || point.x>column[i+1] || point.z>row[j] || point.z<row[j+1])continue;
                    if(chart.Split(i,j,out var cell) ? !Contains(cell.Land) : !chart.Dry[i,j])continue;
                    columnIndex=i;rowIndex=j;
                    return true;
                }
                return false;
            }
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
            // Sample a real exposed face from each side. Establish the
            // obstructed approach on the survey, then test the physical
            // and visual triangles with the same low and lifted rays.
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
                    if(reach>RidgeCoast.DockHalf || Math.Abs(lane-origin)>=sea.SideStart || sea.Wet(lane,y)) continue;
                    int from=map.Grade(lane,y)+2*eye,to=map.Grade(peak.X,y)-eye;
                    int obstruction=-1,obstructionRock=0;
                    double penetration=0;
                    bool dry=true;
                    for(int d=0;d<=reach;d+=step/2)
                    {
                        int x=lane+side*d;
                        dry&=!sea.Wet(x,y);
                        double line=((long)(reach-d)*from+(long)d*to)/(double)reach;
                        double excess=map.Grade(x,y)-line;
                        penetration=Math.Max(penetration,excess);
                        if(obstruction>=0 || excess<0)continue;
                        obstruction=d;
                        obstructionRock=sea.RockRise(x,y);
                    }
                    if(!dry || obstruction<=0 || obstructionRock<=0)continue;

                    int first=0,rise=0;
                    float error=0;
                    for(int d=0;d<=reach;d+=step)
                    {
                        int x=lane+side*d;
                        rise=sea.RockRise(x,y);
                        bool mineral=ValleyTerrain.ForeshoreSlate(map,sea,x,y,out float slate);
                        error=Mathf.Max(error,Contact(x,y));
                        Check(!sea.Wet(x,y) && map.Grade(x,y)==sea.Grade(x,y) && error<10 &&
                            mineral==(rise>0) && (mineral || slate==0) && (rise==0 || d>0),
                            $"{map.Code} exposed face {x},{y} rock={rise} mineral={mineral} error={error:F3}mm");
                        if(rise>0 && first==0) first=d;
                    }
                    Check(first>0 && rise>2*eye,$"{map.Code} missing slope transition on side {side}");
                    var start=RidgeField.World(lane,y,map.Station);
                    start.y=from*.001f;
                    var axis=new Vector3(side*reach,to-from,0)*.001f;
                    bool shaded=ground.Raycast(new Ray(start,axis),out var hit,axis.magnitude);
                    start.y+=(float)(penetration+2*eye)*.001f;
                    bool clear=!ground.Raycast(new Ray(start,axis),out _,axis.magnitude);
                    int hitX=origin+Mathf.RoundToInt(hit.point.x*1000);
                    Check(shaded && clear && sea.RockRise(hitX,y)>0 &&
                        Mathf.Abs(hit.point.y*1000-sea.Grade(hitX,y))<10,
                        $"{map.Code} wrong crest shadow geometry on side {side}, " +
                        $"survey obstruction={obstruction}mm rock={obstructionRock}mm, shaded={shaded} clear={clear} hit={hit.point}");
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
            // Independent material and support checks share this bake.
            // Keep one example and a count per check and bank, and never use
            // an invalid vertex as proof of coverage in the same pass.
            var violations=new Dictionary<(string Kind,int Bank),(int Count,string Detail)>();
            void Violation(string kind,int bank,string detail)
            {
                var key=(kind,bank);
                if(violations.TryGetValue(key,out var prior))violations[key]=(prior.Count+1,prior.Detail);
                else violations.Add(key,(1,detail));
            }
            bool MineralCarrier(Vector3 p,Vector4 edge,bool dryTail)=>
                dryTail && edge.w==21 && edge.y>=1 && edge.y<=2 &&
                (p.y>water || edge.y==1) && Mathf.Abs(edge.z-(p.y-water))<.001f;
            var belowTide=Vector3.up*(water-.075f);
            var belowTag=new Vector4(0,1,belowTide.y-water,21);
            if(!MineralCarrier(belowTide,belowTag,true) || MineralCarrier(belowTide,belowTag,false) ||
                MineralCarrier(belowTide,belowTag+new Vector4(0,.01f,0,0),true) ||
                MineralCarrier(belowTide,belowTag+new Vector4(0,0,.01f,0),true))
                Violation("tidal mineral control",0,"dry ownership, meadow light or freeboard");
            int tips=0,fronts=0,inland=0,split=0,shoreExposure=0,tidalCarriers=0;
            var frontPigment=new int[RidgeMap.Banks];
            var frontVertices=new HashSet<int>();
            var materialSeen=new HashSet<int>();
            foreach(int i in indices)
            {
                var p=vertices[i];
                int bank=p.x<0 ? 1 : 2;
                // The adjacent indexed shore sections must meet at their
                // surveyed joint even when the tide leaves a low bank here.
                // The separate crown tests check the projecting silhouette.
                if(i<tail && uv[i].w==21 && uv[i].y==0 && uv[i].x>=0)
                {
                    int jointX=origin+Mathf.RoundToInt(1000*p.x);
                    int jointY=map.MainY-Mathf.RoundToInt(1000*p.z);
                    if(points.Contains((jointX,jointY)) && Mathf.Abs(p.y*1000-sea.DryGrade(jointX,jointY))<1 &&
                        seen.Add(i) && !corners.Add(p))
                        tips|=bank;
                }
                if(colors[i].a==0 || !materialSeen.Add(i))continue;
                var edge=uv[i];
                bool immersed=p.y<=water;
                // A triangle can straddle tide. Its dry-tail vertices keep
                // continuous mineral inputs and signed freeboard, while the
                // shader enables exposure only on the emerged fragments.
                if(!MineralCarrier(p,edge,i>=tail))
                {
                    Violation("mineral carrier",bank,$"{p:F5}, tag={edge}, dryTail={i>=tail}");
                    continue;
                }
                int x=origin+Mathf.RoundToInt(p.x*1000),y=map.MainY-Mathf.RoundToInt(p.z*1000);
                int a=Array.BinarySearch(chart.X,x),b=Array.BinarySearch(chart.Y,y);
                bool grid=Station(p,a,b);
                bool clipped=seams.TryGetValue(new Vector2(p.x,p.z),out var original);
                int sampleColumn=a<0 ? ~a-1 : a,sampleRow=b<0 ? ~b-1 : b;
                bool refinedCut=!grid && !clipped &&
                    CutContact(p,x,y,sampleColumn,sampleRow,out sampleColumn,out sampleRow);
                Vector3 n=normals[i-tail];
                var expected=p.y==lip ? Vector3.up : SurveyNormal(x,y);
                int vertex=i*normalStride+normalOffset;
                var rendered=new Vector3(visualNormalData[vertex],visualNormalData[vertex+1],visualNormalData[vertex+2]);
                bool normal=MatchesNormal(expected,n) && MatchesNormal(expected,rendered);
                if(!normal) Violation("dry bed normal",bank,
                    $"{p:F5}, survey={expected:F5}, picker={n:F5}, visual={rendered:F5}");
                bool cape=Eligible(p,edge);
                bool shore=grid && ShoreExposure(p,expected,x,y,a,b);
                float height=PublicHeight(x,y,clipped || refinedCut);
                bool support=(clipped && edge.x==0 || refinedCut || sea.Dry(x,y,0,0) && (cape || shore)) &&
                    Mathf.Abs(p.y-height)<.001f && n.y>0;
                if(!support) Violation("surveyed dry support",bank,
                    $"{p:F5}, grade={height:F5}, seam={clipped}, grid={grid}, cape={cape}, shore={shore}, normal={n}");
                int tolerance=0;
                bool splitChart=clipped;
                if(!clipped)
                {
                    if(grid)original=chart.Band[a,b].Deposit;
                    else
                    {
                        // The midpoint inherits the four real samples, not
                        // another mineral scan. Allow only byte rounding
                        // in the two successive interpolation directions.
                        float sx=origin+p.x/.001f,sy=map.MainY-p.z/.001f;
                        int Below(int found,float value,int rounded)=>found<0 ? ~found-1 :
                            found-(value<rounded ? 1 : 0);
                        a=refinedCut ? sampleColumn : Below(a,sx,x);
                        b=refinedCut ? sampleRow : Below(b,sy,y);
                        if(!refinedCut && (a<0 || a+1>=width || b<0 || b+1>=chart.Y.Length ||
                            !chart.Dry[a,b] || chart.Split(a,b,out _)))
                        {
                            Violation("refined dry cell",bank,$"{p:F5}, cell={a},{b}");
                            continue;
                        }
                        float u=(sx-chart.X[a])/(chart.X[a+1]-chart.X[a]);
                        float v=(sy-chart.Y[b])/(chart.Y[b+1]-chart.Y[b]);
                        Color32 Row(int index)=>Color32.Lerp(chart.Band[a,index].Deposit,chart.Band[a+1,index].Deposit,u);
                        original=Color32.Lerp(Row(b),Row(b+1),v);
                        tolerance=2;
                    }
                }
                var c=colors[i];
                bool sediment=Math.Abs(c.r-original.r)<=tolerance && Math.Abs(c.g-original.g)<=tolerance &&
                    Math.Abs(c.b-original.b)<=tolerance;
                if(!sediment) Violation("sediment, cover or reach",bank,$"{p:F5}, actual={c}, expected={original}");
                if(!support || !normal || !sediment)continue;
                if(immersed)tidalCarriers++;
                if(shore && !cape)shoreExposure|=bank;
                if(splitChart && !immersed)split|=bank;
                if(cape && !splitChart)
                {
                    if(!grid)refined++;
                    if(p.y>lip)
                    {
                        if(Math.Abs(x-origin)<sea.SideStart)forest|=bank;
                        if(grid)Rise(a,b,bank);
                    }
                }
                if(cape && p.y==lip && Mathf.Abs(p.x)<sea.SideStart*.001f)
                {
                    if(n!=Vector3.up || Eligible(p,new Vector4(service*.001f-.01f,1,edge.z,21)))
                        Violation("flat terrace or service apron",bank,$"{p:F5}, normal={n}");
                    if (c.a>=128) fans|=bank;
                }
                if((cape || shore || splitChart || refinedCut) && !immersed && edge.x<1 &&
                    Mathf.Abs(p.x)>sea.SideStart*.001f &&
                    Mathf.Abs(p.x)<sea.SideStart*.001f+ValleyTerrain.OutcropReach)
                {
                    int bankIndex=p.x<0 ? 0 : 1;
                    frontPigment[bankIndex]=Math.Max(frontPigment[bankIndex],c.a);

                }
                if((cape || shore || splitChart || refinedCut) && c.a>=192)frontVertices.Add(i);
                if(!cape)continue;
                if(c.a>=64 && edge.x>3)inland|=bank;
            }
            int both=(1<<RidgeMap.Banks)-1;
            {
                if(interior!=both || summits.Count!=RidgeMap.Banks)
                    Violation("headland interior",both,$"interior={interior} summits={summits.Count}");
                foreach(var t in summits.Values)
                {
                    float error=Contact(t.X,t.Y);
                    if(!(error<1 && t.Rise-error>1))
                        Violation("summit contact",t.X<origin ? 1 : 2,$"at {t.X},{t.Y}, rise={t.Rise}mm error={error}mm");
                    Debug.Log($"Headland knot {map.Code} {t.X},{t.Y} rise={t.Rise}mm error={error:F3}mm");
                }
                if(forest!=both || refined==0) Violation("forest relief",both,$"forest={forest}, refined={refined}");
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    var peak=sea.SpurPeak(bank);
                    float error=Contact(peak.X,peak.Y);
                    if(!(sea.RockRise(peak.X,peak.Y)>0 && error<10))
                        Violation("peak contact",1<<bank,$"at {peak.X},{peak.Y}, error={error}mm");
                }
                Debug.Log($"Headland cells {map.Code} count={samples} exposedMidpoints={refined} " +
                    $"coarse={unrefined:F3}mm worst={worst:F3}mm at {worstX},{worstY}");
                if(!(unrefined>10 && worst<10))
                    Violation("headland contact",both,$"coarse={unrefined}, actual={worst} mm at {worstX},{worstY}");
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
                    Violation("dry-top meadow",p.x<0 ? 1 : 2,$"{p:F5}, expected opening={opening}, actual={uv[i]}");
                if(opening>0)open|=p.x<0 ? 1 : 2;
            }
            if(!(open==both && Bound(1,0) && Bound(2,1000) && !Bound(1,1000) && !Bound(2,0)))
                Violation("meadow control",both,$"open banks={open}");
            using(var beds=Mesh.AcquireReadOnlyMeshData(submerged))
            {
                const VertexAttribute lane=VertexAttribute.TexCoord0;
                int stream=submerged.GetVertexAttributeStream(lane);
                int stride=submerged.GetVertexBufferStride(stream)/sizeof(float);
                int offset=submerged.GetVertexAttributeOffset(lane)/sizeof(float);
                var data=beds[0].GetVertexData<float>(stream);
                for(int i=0;i<submerged.vertexCount;i++)
                    if(!Bound(data[i*stride+offset+1],0))
                        Violation("submerged meadow",0,$"vertex {i}");
            }
            int wetMineral=submerged.colors32.Count(c=>c.a!=0);
            if(wetMineral>0) Violation("submerged mineral",0,$"vertices={wetMineral}");
            CapeFront Sample(int index)=>new(vertices[index],colors[index].a,uv[index].x,uv[index].z);
            CapeFront Control(float x,float z,float freeboard,float pigment)=>
                new(new Vector3(x,water+freeboard,z),pigment,.2f,freeboard);
            const float crest=.45f,lipBand=1;
            var pigment=Control(11,0,.40f,255);
            bool Low(float threshold)=>CapeFrontArea(pigment,Control(11,1,.40f,255),Control(12,0,.40f,255),
                1,10,13,threshold,lipBand,out _);
            if(!Low(0) || Low(crest) ||
                !CapeFrontArea(pigment,Control(11,1,.60f,128),Control(12,0,.60f,128),1,10,13,crest,lipBand,out _) ||
                CapeFrontArea(Control(11,0,.60f,191),Control(11,1,.60f,191),Control(12,0,.60f,191),
                    1,10,13,crest,lipBand,out _))
                Violation("front exposure control",both,"low pigment, weak crest or interpolated exposed area");
            float inner=sea.SideStart*.001f,outer=inner+ValleyTerrain.OutcropReach;
            float capeBase=(map.MainY-sea.BaseY)*.001f;
            // A low alluvial lip can carry mineral without reaching the
            // shader crest. Ask the public grade, independently of paint
            // and the rendered freeboard, where both can occupy one face.
            CapeFront Survey(int i)
            {
                var p=vertices[i];
                int x=origin+Mathf.RoundToInt(p.x*1000),y=map.MainY-Mathf.RoundToInt(p.z*1000);
                return new CapeFront(p,255,uv[i].x,(sea.DryGrade(x,y)-RidgeCoast.Water)*.001f);
            }
            bool Pick(int a,int b,int c,int side,float threshold,float band,float minZ)
            {
                if(!CapeFrontArea(Sample(a),Sample(b),Sample(c),side,inner,outer,threshold,band,out var point) ||
                    point.z<=minZ)return false;
                var ray=new Ray(point+Vector3.up,Vector3.down);
                return ground.Raycast(ray,out var hit,2) && Mathf.Abs(hit.point.y-point.y)<.001f;
            }
            int lipPigment=0,possible=0,atLip=0;
            for(int i=0;i<indices.Length;i+=3)
            {
                int a=indices[i],b=indices[i+1],c=indices[i+2];
                if(a<tail || b<tail || c<tail)continue;
                float gap=Mathf.Min(uv[a].x,Mathf.Min(uv[b].x,uv[c].x));
                if(gap>=ValleyTerrain.OutcropDepth)continue;
                int side=vertices[a].x<0 ? -1 : 1,bank=side<0 ? 1 : 2;
                float x=side*vertices[a].x,y=side*vertices[b].x,z=side*vertices[c].x;
                if(Mathf.Min(x,Mathf.Min(y,z))>=outer || Mathf.Max(x,Mathf.Max(y,z))<=inner)continue;
                if(gap<lipBand && (possible&bank)==0 &&
                    CapeFrontArea(Survey(a),Survey(b),Survey(c),side,inner,outer,crest,lipBand,out _))possible|=bank;
                if(!frontVertices.Contains(a) && !frontVertices.Contains(b) && !frontVertices.Contains(c))continue;
                if(gap<lipBand && (atLip&bank)==0 && Pick(a,b,c,side,crest,lipBand,float.NegativeInfinity))
                    atLip|=bank;
                // A lateral return far south can meet the joint gate.
                // It cannot stand in for either northern cape witness.
                if(gap<lipBand && (lipPigment&bank)==0 && Pick(a,b,c,side,0,lipBand,capeBase))lipPigment|=bank;
                if((fronts&bank)==0 && Pick(a,b,c,side,crest,ValleyTerrain.OutcropDepth,capeBase))fronts|=bank;
            }
            if(tips!=both || fronts!=both || inland!=both || split!=both || lipPigment!=both || atLip!=possible)
                Violation("cape formation",both,$"tips={tips} fronts={fronts} inland={inland} split={split}, " +
                    $"emerged pigment maxima={frontPigment[0]}/{frontPigment[1]}, cape lip={lipPigment}, " +
                    $"crest at lip picked={atLip}, surveyed={possible}");
            var example=new Vector3((sea.SideStart+RidgeCoast.DockHalf)*.001f,lip,0);
            var land=new Vector4(0,1,lip-ValleyFall.Water,21);
            if(!(Eligible(example,land) && !Eligible(example,land-new Vector4(0,1,0,0)) &&
                !Eligible(new Vector3(sea.SideStart*.001f,lip,0),land) && !Eligible(example-Vector3.up,land)))
                Violation("cape adverse control",both,"wet face, apron or false grade");
            if(violations.Count>0)
            {
                string detail=string.Join("\n",violations.Select(p=>
                    $"{map.Code} {p.Key.Kind}, bank mask {p.Key.Bank}, count={p.Value.Count}: {p.Value.Detail}"));
                Debug.Log(detail);
                failures.Add(detail);
            }
            Debug.Log($"Cape beds {map.Code} tips={tips} fronts={fronts} inland={inland} split={split} " +
                $"lipPigment={lipPigment} crestAtLip={atLip}/{possible} shoreExposure={shoreExposure} tidalCarriers={tidalCarriers} " +
                $"dryVertices={ground.sharedMesh.vertexCount} dryTriangles={ground.sharedMesh.GetIndexCount(0)/3}");
        }

        // Find a real indexed floor under the toe. The triangle test uses
        // world coordinates so a readback can check the actual floor even
        // at a shared edge, where a physics ray can miss a closed mesh.
        private static void CoveredToe(HashSet<Vector2> points,Vector3[] vertices,int[] triangles)
        {
            if(points.Count==0) return;
            var pending=points.ToArray();
            for(int i=0;i<triangles.Length && points.Count>0;i+=3)
            {
                var a=vertices[triangles[i]];
                var b=vertices[triangles[i+1]];
                var c=vertices[triangles[i+2]];
                if(Mathf.Min(a.y,Mathf.Min(b.y,c.y))>=ValleyFall.Water) continue;
                float left=Mathf.Min(a.x,Mathf.Min(b.x,c.x)),right=Mathf.Max(a.x,Mathf.Max(b.x,c.x));
                float back=Mathf.Min(a.z,Mathf.Min(b.z,c.z)),front=Mathf.Max(a.z,Mathf.Max(b.z,c.z));
                double ux=b.x-(double)a.x,uz=b.z-(double)a.z;
                double vx=c.x-(double)a.x,vz=c.z-(double)a.z;
                double det=ux*vz-uz*vx;
                if(det>=0) continue;
                foreach(var p in pending)
                {
                    if(p.x<left || p.x>right || p.y<back || p.y>front || !points.Contains(p)) continue;
                    double x=p.x-(double)a.x,z=p.y-(double)a.z;
                    double u=x*vz-z*vx,v=ux*z-uz*x;
                    if(u>0 || v>0 || det-u-v>0) continue;
                    double depth=a.y+(u*(b.y-(double)a.y)+v*(c.y-(double)a.y))/det;
                    if(depth<ValleyFall.Water) points.Remove(p);
                }
            }
        }

        // Look for real ledge vertices beyond the old turned front plane.
        // A continuous bank face supplies its own lowered floor. A detached
        // stone is removed from the paving and needs underlying contact.
        private static void CheckWetLedge(RidgeMap map,ShoreSite site,List<ValleyMesh.Apron> cuts)
        {
            var basin=CheckedEstuary(map);
            var mesh=basin.Bank.Surface.Bake("Survey ledge",true);
            Mesh? clipped=null;
            var needsFloor=new HashSet<Vector2>();
            int removed=0,lowered=0,detached=0;
            try
            {
                var vertices=mesh.vertices;
                var indices=mesh.triangles;
                var uv=new List<Vector4>();
                mesh.GetUVs(0,uv);
                var ledge=new HashSet<int>();
                var bank=new HashSet<int>();
                var origin=RidgeField.World(site.X,site.Y,map.Station);
                var normal=site.Normal;
                bool Detached(int i)=>uv[i].w==21 && uv[i].y==0 && uv[i].x==-1;
                for(int tri=0;tri<indices.Length;tri+=3)
                {
                    bool rock=Detached(indices[tri]) && Detached(indices[tri+1]) && Detached(indices[tri+2]);
                    for(int k=0;k<3;k++)
                    {
                        int i=indices[tri+k];
                        var p=vertices[i];
                        double x=site.X+(p.x-origin.x)*1000,y=site.Y-(p.z-origin.z)*1000;
                        double wet=(x-site.X)*normal.X+(y-site.Y)*normal.Y;
                        if(wet<=0 || wet>=ValleyTerrain.TalusReach-2) continue;
                        if(Math.Abs(site.Across(x,y))>=4000 || site.Along(x,y)<=ValleyTerrain.TalusReach+2) continue;
                        ledge.Add(i);
                        if(!rock) bank.Add(i);
                    }
                }
                Check(ledge.Count>0,$"No exposed wet ledge at {site.Heading}.");
                removed=ledge.Count;
                lowered=bank.Count;
                var loweredBank=new HashSet<Vector3>();
                foreach(int i in ledge)
                {
                    var p=vertices[i];
                    if(bank.Contains(i)) loweredBank.Add(p-Vector3.up*.94f);
                    else needsFloor.Add(new Vector2(p.x,p.z));
                }
                detached=needsFloor.Count;
                clipped=basin.Bank.Surface.WithoutAprons(cuts).Bake("Cut ledge",true);
                var output=clipped.vertices;
                var drawn=clipped.triangles;
                foreach(int i in drawn)
                {
                    Check(!ledge.Contains(i),"A wet ledge survived the dock cut.");
                    loweredBank.Remove(output[i]);
                }
                Check(loweredBank.Count==0,$"The toe lost {loweredBank.Count} lowered bank vertices at {site.Heading}.");
                CoveredToe(needsFloor,output,drawn);
            }
            finally
            {
                if(clipped!=null) Object.DestroyImmediate(clipped);
                Object.DestroyImmediate(mesh);
            }
            int bedContacts=needsFloor.Count;
            if(bedContacts>0)
            {
                var bed=basin.Scenery.Single(x=>x.Name=="Submerged cuts").Geometry.Bake("Submerged toe floor",true);
                try { CoveredToe(needsFloor,bed.vertices,bed.triangles); }
                finally { Object.DestroyImmediate(bed); }
                Check(needsFloor.Count==0,$"The toe lacks indexed submerged contact at {site.Heading}: " +
                    $"{string.Join(", ",needsFloor.Take(4))}.");
            }
            Debug.Log($"Tidal wet ledge bearing={site.Heading} removed={removed} loweredBank={lowered} " +
                $"detachedContacts={detached} submergedBedContacts={bedContacts}");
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
            // Share the fixed production rolls only. Each control still fits its own berth
            // on the required dimensions and creates a fresh report and mutable contact.
            var surveys=new Dictionary<(int Seed,bool Compact),RidgeMap?>();
            RidgeMap? Roll(int seed,bool compact)
            {
                var key=(seed,compact);
                if(!surveys.TryGetValue(key,out var chart))
                {
                    chart=RollTidalSurvey(seed,compact);
                    surveys.Add(key,chart);
                }
                return chart;
            }

            void Verify(int seat,int bearing,bool wide=false,bool deep=false,
                (DuelView report,Contact unit,ShoreSite site)? fixture=null)
            {
                var (report,unit,site)=fixture??TidalFixture(seat,bearing,wide,deep,roll:Roll);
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
                bool Matches(ValleyMesh.Apron cut,(double X,double Y) n)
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
                Check(Matches(installed,site.Normal),$"Dock cut missed bearing={bearing}, scaled={scaled}.");
                if(oriented)
                    Check(!Matches(old,site.Normal),"A fixed bank rectangle passed a changed dock.");
                if(!scaled && site.Heading==0 && site.DX!=0 && site.DY!=0)
                {
                    // Geometry-only control. Keep the lawful occupied pose
                    // above and explicitly supply an exact north normal to
                    // the same reader for its world-rectangle contract.
                    var exact=ValleyScene.DockApron(map,unit,Side.Custodians,site,(0,-1));
                    Rect North(int rear,int half,int front)
                    {
                        var a=RidgeField.World(site.X-half,site.Y-rear,map.Station);
                        var b=RidgeField.World(site.X+half,site.Y-front,map.Station);
                        return Rect.MinMaxRect(a.x,a.z,b.x,b.z);
                    }
                    var pier=site.Pier;
                    Check(!exact.Oriented && exact.FullPier && exact.CutShoe &&
                        exact.Area==North(-1450,4050,ValleyTerrain.TalusReach) &&
                        exact.Paving==North(-pier.DryLength,pier.DockHalf,pier.WetLength) &&
                        exact.Firm==North(-pier.ServiceDistance-200,pier.DockHalf+2600,0),
                        "Exact cardinal shoal lost its survey-millimetre corners.");
                    const double almost=0.001;
                    var oblique=ValleyScene.DockApron(map,unit,Side.Custodians,site,
                        (almost,-Math.Sqrt(1-almost*almost)));
                    Check(oblique.Oriented && Matches(exact,(0,-1)) && !Matches(exact,site.Normal),
                        "The exact-normal geometry and the occupied slanted toe were not distinguished.");
                    CheckPaving(map,site,exact,narrow);
                    Debug.Log($"Exact cardinal clip geometry passed on {map.Code} with a supplied axis normal.");
                }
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
            var cardinal=ServiceSurvey(roll:Roll);
            Check(FittedDock(cardinal,-1062500,-1045880,0,out var cardinalCut) &&
                cardinalCut.DX!=0 && cardinalCut.DY!=0,"Missing occupied cardinal dock on its oblique coast.");
            Verify(0,0,fixture:InstalledDock(cardinal,cardinalCut,0));
            IEnumerable<int> ExactAxis(ShoreSite p)=>p.Heading%RidgeHeading.QuarterTurn==0 ?
                new[]{p.Heading} : Array.Empty<int>();
            if(TryBerth(cardinal,null,null,p=>p.DX==0 || p.DY==0,out var axis,out _,ExactAxis))
                Verify(0,0,fixture:InstalledDock(cardinal,axis,0));
            Verify(0,73);
            Verify(1,3527);
            Verify(0,0,wide:true);
            Verify(0,0,deep:true);
            Verify(1,3527,wide:true,deep:true);
            foreach(int bearing in new[]{0,73})
            {
                var (report,unit,site)=TidalFixture(0,bearing,roll:Roll);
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
            var (report,_,site)=TidalFixture(0,73);
            var map=report.Layout;
            var occupied=map.WithSites(new[]{RidgeSiting.Site(map,1,site.Region,Hull.Dock,site.X,site.Y,site.Heading)});
            Check(!occupied.Fits(RidgeSiting.Site(occupied,2,site.Region,Hull.Dock,site.X,site.Y,site.Heading)) &&
                !map.Coast.TryDock(site.X,site.Y,out _,heading:(site.Heading+1800)%3600),
                "An occupied or reversed tidal installation passed.");
            bool missing=false;
            int vetoes=0;
            try { Berth(map,site.Region,site.Heading,_=>{ vetoes++; return false; }); }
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
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal cubemap storage")]
#endif
        public static void TidalProbeBatchIsAtomic()
        {
            var first=TidalFixture(0,73).report.Layout;
            var (secondReport,secondDock,secondBerth)=TidalFixture(1,3527);
            var second=secondReport.Layout;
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
                int span=second.PublicCount-1;
                Check(second.Open(span),"Mutable reflection control needs an open surveyed bridge.");
                var closed=second.WithPassages(second.OpenMask.Without(span));
                var occupied=second.WithSites(new[]{RidgeSiting.Site(second,secondDock.Id,secondReport.Seat,
                    Hull.Dock,secondBerth.X,secondBerth.Y,secondBerth.Heading)});
                Check(!closed.Open(span) && second.Structures.Length==0 && occupied.Structures.Length==1,
                    "Bridge and dock controls must change the observed layout.");
                Check(!Needs(closed,false,probes.Length),"A closed bridge changed the public key.");
                Check(!Needs(occupied,false,probes.Length),"An observed dock changed the public key.");
                var fixedPlacement=second.Survey;
                Check(second.FreePlacement && !fixedPlacement.FreePlacement,
                    "Placement control must change the placement mode.");
                Check(Needs(fixedPlacement,false,probes.Length),"A different placement mode reused public probes.");
                Check(Needs(first,false,probes.Length),"A different survey reused public probes.");
                Present(closed,false,probes,sky,null);
                Present(occupied,false,probes,sky,null);
                Check(probes[0].customBakedTexture==bridge && probes[start].customBakedTexture==yard,
                    "An observation replaced the committed public probes.");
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
