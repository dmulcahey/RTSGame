#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;
using Jobs = Crossing.RidgeProjectionJobs;
using Pass = Crossing.RidgeProjectionJobs.Pass;
using Row = Crossing.RidgeCompany.Continuity.Row;

namespace Crossing.Editor
{
    public static class RidgeProjectionTests
    {
        private static void Check(bool value,string message)
        {
            if (!value) throw new InvalidOperationException("Company projection: " + message);
        }

        private static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Projection accepted invalid input, expected " + typeof(T).Name);
        }

        private sealed class Lens : IDisposable
        {
            internal readonly Camera Camera;
            private readonly RenderTexture target;
            internal Lens(int size)
            {
                Camera = new GameObject("Projection check").AddComponent<Camera>();
                target = new RenderTexture(size,size,0);
                Camera.targetTexture = target;
                Camera.orthographic = true;
                Camera.orthographicSize = 4;
                Camera.aspect = 1;
                Camera.nearClipPlane = .1f;
                Camera.farClipPlane = 256;
                Camera.transform.position = new Vector3(0,0,-10);
            }
            public void Dispose()
            {
                Camera.enabled = false;
                Camera.targetTexture = null;
                Object.DestroyImmediate(Camera.gameObject);
                Object.DestroyImmediate(target);
            }
        }

        private static RidgePresentationFrame Sample(ulong sequence,ulong session=1) =>
            new(new DuelView().PairedView(),sequence,session,sequence,1);

        private static Row Walker(RidgeCompany.Chassis body,int id) =>
            new() { Actor=new RidgeActorKey(id,0,Side.Custodians,Hull.Worker,(long)int.MaxValue+1), Body=body,
                    Direct=-1,Mirror=-1,Motion=-1 };

        // Compare each job separately with Unity's camera frustum and the
        // managed policy. A matching result from the other job is no oracle.
        private static (Pass Pass,int Level) Reference(Camera camera,bool mirror,Plane[] planes,
                                                      Bounds bounds,RidgeCompany.Chassis body)
        {
            bool visible = GeometryUtility.TestPlanesAABB(planes,bounds);
            if (!visible)
            {
                bounds.Expand(RidgeProjection.ShadowPadding);
                if (!GeometryUtility.TestPlanesAABB(planes,bounds)) return (Pass.Hidden,-1);
            }
            var view = new RidgeProjection(camera,mirror);
            var profile = body.Policy;
            float depth = view.Depth(bounds.center);
            float size = view.Height(bounds.size.y,profile.Pixels,depth);
            int level = profile.Select(size,-1,!visible,mirror);
            if (level == profile.Count) return (Pass.Hidden,level);
            if (!visible) return (Pass.Shadow,level);
            bool detail = !mirror && profile.Pixels &&
                view.Assist(ref level,body.Articulated,-1,size,bounds.size.x,depth);
            return (detail ? Pass.Inspection : Pass.Color,level);
        }

        private static void Pair(Camera primary,Camera reflection,List<Bounds> boxes,bool requireBurst)
        {
            var body = new RidgeCompany.Chassis(false,false,"WorkerCU");
            var first = GeometryUtility.CalculateFrustumPlanes(primary);
            var second = GeometryUtility.CalculateFrustumPlanes(reflection);
            using var jobs = new Jobs(boxes.Count);
            var sample = Sample(1);
            jobs.Begin(sample,primary,reflection);
            for (int i = 0; i < boxes.Count; ++i)
                jobs.Add(i,boxes[i],boxes[i].size.x,Walker(body,i+1),default);
            Reject<InvalidOperationException>(() => jobs.Add(boxes.Count,boxes[0],1,Walker(body,1),default));
            jobs.Schedule();
            Reject<InvalidOperationException>(() => jobs.Begin(Sample(2),primary,reflection));
            Reject<InvalidOperationException>(() => jobs.Read(sample,0,Walker(body,1).Actor,false));
            jobs.Complete();
            int different = 0;
            var actualOrder = new List<(float cost,int serial)>();
            var expectedOrder = new List<(float cost,int serial)>();
            var burst = new int[2];
            var colors = new int[2];
            var shadows = new int[2];
            var edges = new int[2];
            for (int i = 0; i < boxes.Count; ++i)
            {
                var actor = Walker(body,i+1).Actor;
                Jobs.Decision Validate(int lens,Camera camera,Plane[] frustum)
                {
                    var result = jobs.Read(sample,i,actor,lens != 0);
                    var expected = Reference(camera,lens != 0,frustum,boxes[i],body);
                    Check((result.Pass,result.Level) == expected,
                        $"lens {lens} row {i} expected {expected}, saw {result.Pass}/{result.Level}");
                    if (result.Burst) burst[lens]++;
                    if (result.Boundary) edges[lens]++;
                    if (result.Pass != Pass.Hidden)
                    {
                        var center = boxes[i].center;
                        Check(result.X == Mathf.FloorToInt(center.x / 12) && result.Z == Mathf.FloorToInt(center.z / 12),
                            "Grouping cell changed.");
                    }
                    if (result.Pass == Pass.Shadow) shadows[lens]++;
                    if (result.Pass == Pass.Color || result.Pass == Pass.Inspection) colors[lens]++;
                    return result;
                }
                var direct = Validate(0,primary,first);
                var river = Validate(1,reflection,second);
                if (direct.Pass == Pass.Inspection)
                {
                    // Independent original managed ranking, including the
                    // oblique river fixture where row 199 differed by one ULP.
                    var eye = primary.transform.position;
                    var forward = primary.transform.forward;
                    var delta = boxes[i].center - eye;
                    float depth = primary.orthographic ? 1 : Mathf.Max(RidgeProjection.MinimumDepth,Vector3.Dot(forward,delta));
                    float expected = (delta - forward * depth).sqrMagnitude + .04f * depth * depth;
                    Check(direct.Priority == expected,$"Inspection key changed at {i}: {direct.Priority:G9} vs {expected:G9}.");
                    Check(jobs.Read(sample,i,actor,false).Priority == expected,"Repeated inspection read changed rank.");
                    // Reverse the serials so a symmetric pair must break a
                    // cost tie against the incoming order.
                    actualOrder.Add((direct.Priority,boxes.Count-i));
                    expectedOrder.Add((expected,boxes.Count-i));
                }
                if (direct.Pass != river.Pass || direct.Level != river.Level) different++;
                Check(river.Pass != Pass.Inspection,"Reflection competed for primary detail.");
            }
            Check(different > 0,"Duplicate result streams.");
            actualOrder.Sort();
            expectedOrder.Sort();
            bool tied = false;
            for (int i = 0; i < actualOrder.Count; ++i)
            {
                Check(actualOrder[i] == expectedOrder[i],"Inspection order changed.");
                if (i > 0 && actualOrder[i].cost == actualOrder[i-1].cost)
                {
                    tied = true;
                    Check(actualOrder[i].serial > actualOrder[i-1].serial,"Inspection tie lost stable actor order.");
                }
            }
            if (!primary.orthographic) Check(tied,"Missing equal-cost inspection pair.");
            for (int i = 0; i < 2; ++i)
            {
                Check(colors[i] > 0 && shadows[i] > 0,"Missing color or shadow controls on lens " + i);
                Check(!requireBurst || burst[i] == boxes.Count,"Burst unverified for lens " + i);
            }
            if (primary.orthographic && Environment.GetEnvironmentVariable("CROSSING_PROJECTION_CHECK") != "managed")
                Check(edges[0] >= 2 && edges[1] >= 2,"Tangent controls missed the Unity boundary path.");
            var work=jobs.NativeWork;
            Check(!work.Pending,"Completed camera retained a stream.");
            if(Environment.GetEnvironmentVariable("CROSSING_PROJECTION_CHECK") != "managed")
                Check(work.Partitions>=2 && work.Merged>=edges[0]+edges[1] &&
                    (work.Merged>0 || actualOrder.Count==0),"Missing partition events or unmerged boundary.");
            Debug.Log($"PROJECTION rows={boxes.Count} partitions={work.Partitions} merged={work.Merged} distinct={different} direct={colors[0]} shadow={shadows[0]} " +
                      $"reflected={colors[1]} riverShadow={shadows[1]} directBurst={burst[0]} riverBurst={burst[1]} directBoundary={edges[0]} riverBoundary={edges[1]}");
        }

        private static void Continuity(Camera camera,Camera reflection)
        {
            using var jobs = new Jobs(1);
            var body = new RidgeCompany.Chassis(false,false,"WorkerCU");
            var row = Walker(body,1);
            var previous = row;
            previous.Direct = 0;
            float upper = body.Policy.thresholds[0], lower = body.Policy.fall[0];
            Check(body.Policy.Count > 1 && lower < upper,"Expected a hysteresis band.");
            float pixels = new RidgeProjection(camera,false).Height(1,true,1);
            var bounds = new Bounds(Vector3.zero,new Vector3(1,(lower + upper) / (2 * pixels),1));
            void Run(RidgePresentationFrame frame,Row current,bool retained)
            {
                jobs.Begin(frame,camera,null);
                jobs.Add(0,bounds,1,current,previous);
                jobs.Schedule();
                jobs.Complete();
                var result = jobs.Read(frame,0,current.Actor,false);
                Check((result.Level == 0) == retained,"Unexpected history across an actor or session cut.");
                Reject<InvalidOperationException>(() => jobs.Read(frame,0,current.Actor,true));
                Reject<InvalidOperationException>(() => jobs.Read(Sample(frame.Sequence),0,current.Actor,false));
                Reject<InvalidOperationException>(() => jobs.Read(frame,0,Walker(body,2).Actor,false));
                Reject<InvalidOperationException>(() => jobs.Read(frame,1,current.Actor,false));
            }
            Run(Sample(1),row,false);
            Run(Sample(2),row,true);
            var owner = row;
            owner.Actor = new RidgeActorKey(row.Actor.Id,1,row.Actor.Faction,row.Actor.Kind,row.Actor.Sighting);
            Run(Sample(3),owner,false);
            var rider = row;
            rider.Actor = new RidgeActorKey(row.Actor.Id,0,row.Actor.Faction,row.Actor.Kind,row.Actor.Sighting,9,1);
            Run(Sample(4),rider,false);
            Run(Sample(6),row,false);
            Run(Sample(7,2),row,false);
            jobs.Begin(Sample(8,2),camera,reflection);
            jobs.Add(0,bounds,1,row,previous);
            jobs.Schedule();
            jobs.Clear(); // An interrupted draw still owns both readers.
            jobs.Begin(Sample(9,2),camera,null);
            jobs.Schedule();
            jobs.Complete();
            jobs.Begin(Sample(10,2),camera,reflection);
            jobs.Add(0,bounds,1,row,previous);
            jobs.Schedule();
            jobs.Dispose();
            Reject<ObjectDisposedException>(() => jobs.Begin(Sample(11,2),camera,null));
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyManaged()
        {
            using var primary = new Lens(512);
            using var reflection = new Lens(128);
            var a = primary.Camera;
            var b = reflection.Camera;
            Reject<ArgumentOutOfRangeException>(() => new Jobs(0));
            using var jobs = new Jobs(1);
            Reject<ArgumentException>(() => jobs.Begin(Sample(1),a,a));
            Reject<ArgumentException>(() => jobs.Begin(Sample(1),a,b));
            b.transform.position += 32 * Vector3.right;
            b.enabled = false;
            Reject<ArgumentException>(() => jobs.Begin(Sample(1),a,b));
            b.enabled = true;
            var boxes = new List<Bounds>();
            foreach (float x in new[] { 0,6,32,38,90 }) boxes.Add(new Bounds(Vector3.right * x,Vector3.one));
            // The last visible and shadow-only boxes meet different planes.
            // Include each tangent and both adjacent floating-point centers.
            foreach (Camera camera in new[] { a,b })
            foreach (float padding in new[] { 0,RidgeProjection.ShadowPadding.x })
            {
                float x = camera.transform.position.x + camera.orthographicSize * camera.aspect + .5f * (1 + padding);
                for (int delta = -1; delta <= 1; ++delta)
                {
                    float edge = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(x) + delta);
                    boxes.Add(new Bounds(Vector3.right * edge,Vector3.one));
                }
            }
            Pair(a,b,boxes,false);
            Continuity(a,b);
            ScheduleFailure(a,b);
            CompletedCameras(a,b);
            RetainedRoster(a,b);
            LastSlot(a,b);
        }

        private static void ScheduleFailure(Camera a,Camera b)
        {
            int failures = 0;
            void FailMirror()
            {
                failures++;
                throw new ApplicationException("Deliberate mirror schedule failure.");
            }
            // Exercise the scheduling owner independently of company cleanup.
            using var jobs = new Jobs(1);
            var row = Walker(new RidgeCompany.Chassis(false,false,"WorkerCU"),1);
            void Prepare(RidgePresentationFrame sample)
            {
                jobs.Begin(sample,a,b);
                jobs.Add(0,new Bounds(Vector3.zero,Vector3.one),1,row,default);
            }
            Prepare(Sample(1));
            jobs.BeforeMirrorSchedule = FailMirror;
            Reject<ApplicationException>(jobs.Schedule);
            Check(failures == 1 && jobs.Count == 0 && !jobs.NativeWork.Pending,"Failed mirror left a primary reader or partial sample.");
            Reject<InvalidOperationException>(jobs.Complete);
            jobs.BeforeMirrorSchedule = null;
            var recovered = Sample(2);
            Prepare(recovered);
            jobs.Schedule();
            jobs.Complete();
            Check(jobs.Read(recovered,0,row.Actor,false).Pass != Pass.Hidden &&
                jobs.Read(recovered,0,row.Actor,true).Pass == Pass.Hidden,"Cannot reuse the drained projection.");

            // A new Begin would itself clear an abandoned company, so prove
            // retirement and rejected reuse before requesting another frame.
            int direct = 0, reflected = 0;
            using var company = new RidgeCompany((draw,mesh,count) =>
            {
                if (draw.camera == a) direct += count;
                else if (draw.camera == b) reflected += count;
            });
            void Add(int id,Camera lens) => company.Add(new RidgeActorKey(id,0,Side.Custodians,Hull.Worker,1),
                new Vector3(lens.transform.position.x,0,1),Quaternion.identity,0,0,default,false);
            company.Begin(a,b,Sample(1));
            Add(1,a);
            company.BeforeMirrorSchedule = FailMirror;
            Reject<ApplicationException>(company.Draw);
            Check(failures == 2 && direct == 0 && reflected == 0 && company.Diagnostics.Rows == 0,
                "A failed schedule published or retained company rows.");
            Reject<InvalidOperationException>(() => Add(2,b));
            Reject<InvalidOperationException>(company.Draw);
            company.BeforeMirrorSchedule = null;
            company.Begin(a,b,recovered);
            Add(1,a);
            Add(2,b);
            company.Draw();
            Check(direct == 1 && reflected == 1 && company.Diagnostics.DirtyRows == 2,
                "Recovery inherited a failed reader or lost a lens.");
        }

        private static void RetainedRoster(Camera a,Camera b)
        {
            var watch=new RidgeWatch(Side.Custodians,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            var view=watch.Observe(RidgeWatch.All);
            var worker=view.Units.Find(c=>c.Kind==Hull.Worker && c.Health>0) ??
                throw new InvalidOperationException("Missing worker in public roster.");
            var key=new RidgeActorKey(view,worker);
            int direct=0,mirror=0;
            using var company=new RidgeCompany((draw,mesh,n)=>{
                if(draw.camera==a) direct+=n;
                if(draw.camera==b) mirror+=n;
            });
            ulong sequence=0;
            void Begin(DuelView report,float time=0,float delta=0)
            {
                direct=mirror=0;
                company.Begin(a,b,new RidgePresentationFrame(report,++sequence,1,time,delta));
            }
            void Add() => company.Add(key,Vector3.forward,Quaternion.identity,0,0,default,false);
            Begin(view);
            Check(view.IsPublished && !company.TryRetain(1),"A cold sample reused a pose.");
            Add();
            company.Draw();
            Check(direct==1 && mirror==0,"Incorrect initial visibility.");
            var left=a.transform.position;
            var right=b.transform.position;
            try
            {
                a.transform.position=right;
                b.transform.position=left;
                Begin(view);
                Check(!company.TryRetain(2) && company.TryRetain(1),"Held pose lost its exact extent.");
                company.Draw();
                Check(direct==0 && mirror==1 && company.Diagnostics.DirtyRows==0,
                    "Retained pose reused old visibility or dirtied a transform.");
                Begin(view,1,1);
                Check(!company.TryRetain(1),"Animation advanced on an old transform.");
                Add();
                company.Draw();
                Begin(view.WithEvents(view.Events),1);
                Check(!company.TryRetain(1),"A same-tick replacement retained another report.");
                Add();
                company.Draw();
                var mutable=new DuelView { Units=new[] {worker} }.PairedView();
                Begin(mutable);
                Add();
                company.Draw();
                Begin(mutable);
                Check(!company.TryRetain(1),"Mutable fixture retained an unsealed pose.");
            }
            finally { a.transform.position=left; b.transform.position=right; }
        }

        private static void CompletedCameras(Camera a,Camera b)
        {
            var readers = new RidgeCompany.CameraReaders();
            var data = new RidgeCompany.MetalDiagnostics();
            string first = a.GetEntityId().ToString(), second = b.GetEntityId().ToString();
            readers.Issue(1,a,b);
            readers.Rendered(0,b,ref data);
            Check(data.MainRendered == 0 && data.MirrorRendered == 0 &&
                data.MainCamera == null && data.MirrorCamera == null,"Unfinished cameras were counted.");
            readers.Rendered(1,b,ref data);
            readers.Rendered(1,b,ref data);
            readers.Rendered(1,a,ref data);
            readers.Issue(2,a,null);
            readers.Rendered(2,b,ref data);
            readers.Rendered(2,a,ref data);
            Check(first != second && data.MainCamera == first && data.MirrorCamera == second &&
                data.MainRendered == 2 && data.MirrorRendered == 1,"Inactive mirror lost or duplicated its reader.");
            readers.Issue(3,b,a);
            readers.Rendered(3,b,ref data);
            Check(data.MainCamera == second && data.MirrorCamera == second && data.MirrorRendered == 1,
                "Issuing a replacement lens rewrote a completed camera identity.");
            readers.Rendered(3,a,ref data);
            Check(data.MirrorCamera == first && data.MainRendered == 3 && data.MirrorRendered == 2,
                "Replacement mirror failed to publish its completed identity.");
        }

        // Drive the real submission path to the last slot without filling
        // a draw. Only the final, rotated body is inside either lens.
        private static void LastSlot(Camera a,Camera b)
        {
            int capacity = new RidgeCompany.Continuity().Current.Length;
            int calls = 0;
            using var company = new RidgeCompany((draw,mesh,count) =>
            {
                Check(draw.camera == b && count == 1 && draw.matProps!.GetFloatArray("_UnitSerial")[0] == capacity-1,
                    "Last slot changed camera, count or identity.");
                calls++;
            });
            company.Begin(a,b,Sample(1));
            void Add(int i,float x) => company.Add(new RidgeActorKey(i,0,Side.Custodians,Hull.Worker,1),
                new Vector3(x,0,1),Quaternion.Euler(0,45,0),0,0,Vector4.zero,false);
            for (int i = 1; i < capacity; ++i) Add(i,100);
            Add(capacity,b.transform.position.x);
            Reject<InvalidOperationException>(() => Add(capacity+1,0));
            company.Draw();
            Check(calls == 1 && company.Culled == capacity && company.MirrorOnly == 1 && company.ShadowOnly == 0,
                "Hidden prefix, winding or reflection classification changed.");
        }

        private static void River(bool requireBurst)
        {
            using var source = new Lens(1024);
            var camera = source.Camera;
            camera.orthographic = false;
            camera.fieldOfView = 48;
            camera.transform.position = new Vector3(0,ValleyFall.Water+8,-15);
            camera.transform.LookAt(new Vector3(0,ValleyFall.Water,5));
            using var mirror = new RiverMirror(camera,"ProjectionCheck",wideRiver:true);
            mirror.Prepare();
            var reflected = mirror.Lens;
            Check(mirror.WaterInView && reflected.enabled && reflected.targetTexture != null,"River camera not prepared.");
            Check(reflected.transform.position.y < ValleyFall.Water &&
                  camera.worldToCameraMatrix.determinant * reflected.worldToCameraMatrix.determinant > 0 &&
                  reflected.projectionMatrix.m21 != 0,"Expected an oblique river camera with normal winding.");
            var boxes = new List<Bounds>();
            // Span both banks, the clip plane and the lateral caster margins.
            for (int x = -32; x <= 32; ++x)
                foreach (int y in new[] { -3,1,6 })
                    foreach (int z in new[] { -4,5,32 })
                        boxes.Add(new Bounds(new Vector3(x,ValleyFall.Water+y,z),Vector3.one));
            Pair(camera,reflected,boxes,requireBurst);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen river target")]
#endif
        public static void Verify()
        {
            VerifyManaged();
            River(false);
        }

        public static void VerifyBurst() => River(true);
    }
}
