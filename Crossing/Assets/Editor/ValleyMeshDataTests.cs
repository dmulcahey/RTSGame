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

        // Crossed shoreline faces can land on the same depth sample. Compare
        // the expanded triangles, since clipping the combined stream can
        // assign different vertex addresses to the same intersections.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TidalBankKeepsDryGroundLast()
        {
            static ValleyMesh Quad(float height,byte color,string plant)
            {
                var m=new ValleyMesh();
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
                var sites=new List<ValleyMesh.Apron>
                {
                    new(new Rect(-.7f,-1,1.1f,1.5f)),new(new Rect(1.4f,.3f,.6f,1.2f))
                };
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
                var picker=Bake(bank.Ground);
                Compare(original,picker);
                int hits=Ground(original,picker);
                Check(bank.Ground.Plants?.Single().Item1=="NurseryGreen" &&
                    bank.Surface.Plants?.Single().Item1=="StrandSedge","Tidal plant source was merged or lost.");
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
                }
                finally { Object.DestroyImmediate(owner); }
                Debug.Log($"Tidal bank order passed dryHits={hits} cutTriangles={cut.GetIndexCount(0)/3} reversed={reversed} aliasRejected={rejected} localRanges=True dryFirst=True");
            }
            finally { foreach(var mesh in owned) Object.DestroyImmediate(mesh); }
        }

        // The same continuous north-facing survey edges as ScaleSea,
        // paired with an owning Custodian report on the selected bank.
        private static (DuelView report,Contact unit,ShoreSite site) TidalFixture(
            int seat,int bearing,bool wide=false,bool deep=false,bool legacy=false)
        {
            static ShoreSite Find(RidgeMap map,int seat,int bearing)
            {
                var sea=map.Coast!;
                foreach(var edge in sea.Shores)
                {
                    if(edge.Region!=seat || edge.DY!=-1)continue;
                    for(int along=15001;along<edge.Length-15000;along+=1447)
                    {
                        var p=edge.At(along);
                        if(sea.TryDock(p.X,p.Y,out var site,heading:bearing) &&
                            sea.TryDock(p.X,p.Y,out _))return site;
                    }
                }
                throw new InvalidOperationException($"Missing tidal test site {seat} at {bearing}.");
            }

            var chart=RidgeMap.Generate(68231,seat==1).WithFrontier(true,true).WithWilds().WithCoast();
            if(wide || deep)
            {
                var dock=chart.Scale.For(Side.Custodians,Hull.Dock);
                chart=chart.WithScale(chart.Scale.With(new RidgeScaleEdit(dock.Key,
                    wide ? dock.Width*11/10 : dock.Width,deep ? dock.Depth*11/10 : dock.Depth)));
            }
            var map=chart.AtScale(!legacy);
            var site=Find(map,seat,bearing);
            var unit=new Contact { Id=1,Kind=Hull.Dock,Health=1,Seat=seat,X=site.X,Y=site.Y,
                Heading=site.Heading,WorldScale=map.WorldScale };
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

        // Look for actual ledge vertices beyond the old turned front plane.
        // Merely retaining the unused original vertices is harmless. Inspect
        // referenced triangles and require their lowered replacements.
        private static void CheckWetLedge(RidgeMap map,ShoreSite site,List<ValleyMesh.Apron> cuts)
        {
            var bank=ValleyTerrain.Estuary(map,map.Coast!).Bank;
            var mesh=bank.Surface.Bake("Survey ledge",true);
            Mesh? clipped=null;
            try
            {
                var vertices=mesh.vertices;
                var ledge=new HashSet<int>();
                var lowered=new HashSet<Vector3>();
                var origin=RidgeField.World(site.X,site.Y,map.Station);
                foreach(int i in mesh.triangles)
                {
                    var p=vertices[i];
                    if(Mathf.Abs(p.x-origin.x)>5 || p.z<=origin.z ||
                       p.z>=origin.z+ValleyTerrain.TalusReach*.001f-.002f)continue;
                    double x=site.X+(p.x-origin.x)*1000,y=site.Y-(p.z-origin.z)*1000;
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

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TidalCutsFollowInstalledDock()
        {
            static void Verify(int seat,int bearing,bool wide=false,bool deep=false,bool legacy=false)
            {
                var (report,unit,site)=TidalFixture(seat,bearing,wide,deep,legacy);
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
                var box=normal.Bounds(-1450,ValleyTerrain.TalusReach,4050);
                var min=RidgeField.World(box.L,box.B,map.Station);
                var max=RidgeField.World(box.R,box.T,map.Station);
                var old=new ValleyMesh.Apron(Rect.MinMaxRect(min.x,min.z,max.x,max.z));
                Check(installed.Same(old)==(bearing==0 && !scaled),"Incorrect cardinal tidal bounds.");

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
                        foreach(int side in new[]{-1,1})
                        {
                            int x=3850*side;
                            var sidePoint=site.At(0,x);
                            double cosine=site.Along(site.X+site.DX,site.Y+site.DY);
                            double edge=(ValleyTerrain.TalusReach-normal.Along(sidePoint.X,sidePoint.Y))/cosine;
                            if(!Lowered((int)Math.Round(edge)-20,x) || Lowered((int)Math.Round(edge)+20,x))return false;
                            var p=site.At(-300);
                            var q=site.At(-300,side*1000);
                            var origin=RidgeField.World(p.X,p.Y,map.Station);
                            var direction=RidgeField.World(q.X,q.Y,map.Station)-origin;
                            if(!collider.Raycast(new Ray(origin-Vector3.up*.45f,direction),out var wall,6) ||
                                Mathf.Abs(wall.distance-(wide ? 4.455f : 4.05f))>.005f)return false;
                        }
                        int outer=bearing>1800 ? -3850 : 3850;
                        return Lowered(-1300,outer) && !Lowered(-1750,-outer) &&
                               Lowered(-300,4280)==wide && Lowered(-1520,330)==deep &&
                               !Lowered(-300,4700) && !Lowered(-1800,330);
                    }
                    finally { Object.DestroyImmediate(owner);Object.DestroyImmediate(mesh); }
                }
                Check(Matches(installed),$"Dock cut missed bearing={bearing}, scaled={scaled}.");
                if(bearing!=0 || scaled)
                    Check(!Matches(old),"A fixed bank rectangle passed a changed dock.");
                if(bearing!=0 && !scaled) CheckWetLedge(map,site,cuts);
                if(!legacy)
                {
                    unit.Heading=(site.Heading+1800)%3600;
                    Expect(0);
                    unit.Heading=site.Heading;
                }
                unit.BuildTotal=10;
                unit.BuildTicks=unit.BuildTotal/2;
                Expect(1);
                report.SwitchPairedViewer(1-seat);
                Expect(0);
                unit.BuildTicks=0;
                Expect(1);
                unit.Seat=1-seat;
                Expect(0);
                unit.Seat=seat;
                unit.Health=0;
                Expect(0);
                unit.Health=1;
                report.Units=Array.Empty<Contact>();
                Expect(0);
            }
            Verify(0,0,legacy:true);
            Verify(0,0);
            Verify(0,73);
            Verify(1,3527);
            Verify(0,0,wide:true);
            Verify(0,0,deep:true);
            Verify(1,3527,wide:true,deep:true);
            Debug.Log("Tidal dock cuts passed legacy, cardinal, both bearings, scaled, hidden and inverted controls.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void TidalProbeRestoresViewer()
        {
            var (report,_,site)=TidalFixture(0,73);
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
            var deckRows=Shader.GetGlobalTexture(DeckShelter.RowsId);
            var deckBounds=Shader.GetGlobalVector(DeckShelter.BoundsId);
            var cover=new DeckShelter();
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
                // A third plant is outside both gameplay frusta. It still
                // belongs to the public survey, even on a prewarmed retry.
                tile.AddStand("StrandSedge",Matrix4x4.Translate(lip+100*Vector3.right));
                strand.Add(tile,owner.transform);
                // An ordinary stand and the viewer-specific ground share one
                // ordered submission after the last static face.
                var ordinary=new RidgePlanting(leaves,owner.layer);
                var garden=new ValleyMesh();
                garden.AddStand("StrandSedge",Matrix4x4.Translate(lip-Vector3.right));
                ordinary.Add(garden,owner.transform);
                var origins=new[]{lip+Vector3.up,lip+100*Vector3.right+Vector3.up};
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
                var inspection=new GameObject("Reported bridge light");
                inspection.transform.SetParent(owner.transform,false);
                var outgoing=probe.gameObject.AddComponent<Light>();
                outgoing.type=LightType.Spot;
                var observers=new RidgeField.ObserverLights();
                observers.Add(outgoing);
                observers.Add(sun); // Already disabled, must remain disabled.
                observers.Add(null);
                var strips=new List<Transform>{inspection.transform};
                cover.Begin();
                cover.Add(lip,Vector3.right,1);
                cover.Publish();
                var liveRows=Shader.GetGlobalTexture(DeckShelter.RowsId);
                var liveBounds=Shader.GetGlobalVector(DeckShelter.BoundsId);
                Check(liveRows!=null && liveBounds.x==1,"Missing viewer shelter for the cut control.");
                var publicMap=report.Layout.Survey;
                var reported=publicMap.WithPassages(publicMap.OpenMask^1);
                inspection.SetActive(reported.Open(0));
                ValleyScene.ProbeTerrain Terrain() =>
                    new(filter,original,leaves,apron,lights,lens.transform.position,sun,publicLight,warmKey,
                        strips,reported);
                void CheckSurveyLight() =>
                    Check(leaves.GetVector("_WearGrid")==Vector4.zero && !outgoing.enabled &&
                        !sun.enabled && lamp.enabled && sun.color.Equals(warmKey) && sun.intensity==publicLight && Shader.GetGlobalFloat(clock)==0 &&
                        Shader.GetGlobalVector(RidgeWeather.Climate).Equals(Vector4.zero) &&
                        Shader.GetGlobalVector(DeckShelter.BoundsId).Equals(Vector4.zero) &&
                        Shader.GetGlobalTexture(DeckShelter.RowsId)==null &&
                        inspection.activeSelf==publicMap.Open(0),
                        "Retained survey inherited the first observer's lighting, bridge, weather or landscape clock.");
                void CheckViewerLight() =>
                    Check(leaves.GetVector("_WearGrid").Equals(wearGrid) && outgoing.enabled &&
                        !sun.enabled && lamp.enabled && sun.color.Equals(cool) && sun.intensity==liveLight && Shader.GetGlobalFloat(clock)==late &&
                        Shader.GetGlobalVector(RidgeWeather.Climate).Equals(climate) &&
                        Shader.GetGlobalVector(DeckShelter.BoundsId).Equals(liveBounds) &&
                        Shader.GetGlobalTexture(DeckShelter.RowsId)==liveRows &&
                        inspection.activeSelf==reported.Open(0),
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
                    excluded.InspectSubmission=(settings,mesh,poses,start,count)=>
                    {
                        Check(settings.layer==layer && settings.camera==null,"Excluded stand escaped into the survey.");
                        rows+=count;
                    };
                    direct.Begin(lens,false,true);
                    direct.Add(excluded);
                    bool denied=false;
                    try { direct.SubmitSurvey(lens.cullingMask,origins); }
                    catch(InvalidOperationException e) when(e.Message.StartsWith("Missing public probe")) { denied=true; }
                    Check(denied,"Capture accepted a gameplay mask.");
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
                    Check(warm==(masked ? 1 : 2),"Invalid prewarmed strand control.");
                    int publicRows=0,privateRows=0;
                    void Viewer(RenderParams settings,Mesh mesh,Matrix4x4[] poses,int start,int count)
                    {
                        CheckViewerLight();
                        Check(settings.camera==null && settings.layer==owner.layer && filter.sharedMesh==visible,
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
                    plants.InspectSubmission=(settings,mesh,poses,start,count)=>
                    {
                        Check(combined,"The ungrouped viewer entered combined dispatch.");
                        Viewer(settings,mesh,poses,start,count);
                    };
                    ordinary.InspectSubmission=strand.InspectSubmission=(settings,mesh,poses,start,count)=>
                    {
                        if(settings.layer==RidgePlanting.SurveyLayer)
                        {
                            Check(settings.camera==null && (probe.cullingMask&surveyBit)!=0,
                                  "Camera-bound plants disappear after the first cubemap face.");
                            Check(filter.sharedMesh==original && privateRows==0,"A static face saw private ground.");
                            publicRows+=count;
                        }
                        else
                        {
                            Check(!combined,"Probe restoration bypassed the viewer scheduler with direct rows.");
                            Viewer(settings,mesh,poses,start,count);
                        }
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
                            Check(camera==probe && count==origins.Length && filter.sharedMesh==original &&
                                  leaves.GetVector("_FootingGrid").w==0 && apron.GetVector("_FootingGrid").w==0 &&
                                  collider.sharedMesh==ground && publicRows==4 && privateRows==0,
                                  "Late public probe omitted a strand or retained the owner's cut.");
                            if(failRender) throw failure;
                        });
                    }
                    catch(InvalidOperationException e) when(ReferenceEquals(e,failure))
                    {
                        failed=true;
                        Check(privateRows==(failRestore ? 0 : warm+1),
                            "Throwing render lost its viewer or a failed restore dispatched partial rows.");
                    }
                    CheckViewerLight();
                    Check(plants.Combining==(combined && !failRestore),"Probe restoration changed the viewer submission policy.");
                    Check(failed==(failRender || failRestore) && filter.sharedMesh==visible && collider.sharedMesh==ground &&
                          leaves.GetVector("_FootingGrid").Equals(stoneGrid) && apron.GetVector("_FootingGrid").Equals(apronGrid) &&
                          privateRows==(failRestore ? 0 : warm+1) && publicRows==4,"A late probe corrupted the returning viewer.");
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
                    reported=distant ? publicMap.WithPassages(publicMap.OpenMask^1) : publicMap;
                    inspection.SetActive(reported.Open(0));
                    var previous=(lamp.shadows,lamp.shadowStrength);
                    Check((previous.shadows==LightShadows.None)==distant,"Lamp controls did not differ.");
                    var rows=new List<(Mesh,Matrix4x4)>();
                    strand.InspectSubmission=(settings,mesh,poses,start,count)=>
                    {
                        if(settings.layer!=RidgePlanting.SurveyLayer) return;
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
                Debug.Log("Tidal late probe passed publicRows=4 viewerRows=3/2 prewarmed=True rejected=True failureRestored=True combined=True pressure=True dispatched=True partialRows=0 observers=2");
            }
            finally
            {
                Shader.SetGlobalFloat(clock,savedSeconds);
                Shader.SetGlobalVector(RidgeWeather.Climate,savedClimate);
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
                    Check(count==start,"The lobby requested workyard probes.");
                    targets[0]=Cube();
                });
                var lobby=probes[0].customBakedTexture;
                Check(lobby!=null && history.Acquired==1 &&
                    history.Outcome(1)==RidgeField.ProbeOutcome.Unavailable &&
                    history.Outcome(start)==RidgeField.ProbeOutcome.Unattempted,"Missing lobby control.");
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
                    Check(failed && partial==null && history.Attempted==start && probes[0].customBakedTexture==lobby &&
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
                var open=second.WithPassages(second.OpenMask^1);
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
