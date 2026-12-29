#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;
using Args = UnityEngine.GraphicsBuffer.IndirectDrawIndexedArgs;

namespace Crossing.Editor
{
    public static class RidgeMetalWalkersTests
    {
        private static void Check(bool valid,string issue)
        {
            if (!valid) throw new InvalidOperationException("Walker submission: " + issue);
        }

        private static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException("Expected rejected walker input: " + typeof(T).Name);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void Capacity()
        {
            int count = RidgeCapacity.Render.Walkers;
            int levels = RidgeLod.For("WorkerCU").Count;
            int bins = levels*2;
            int cells = RidgeCompany.MetalVisibleRows(count,bins);
            RidgeWalkerCompute.Validate(count,0,levels,count,cells,bins);
            Reject<ArgumentOutOfRangeException>(() => RidgeCompany.MetalVisibleRows(count+1,bins));
            Reject<ArgumentException>(() => RidgeWalkerCompute.Validate(count+1,0,levels,count+1,int.MaxValue,bins));
            Reject<ArgumentException>(() => RidgeWalkerCompute.Validate(count,0,levels,count-1,cells,bins));
            Reject<ArgumentException>(() => RidgeWalkerCompute.Validate(count,0,levels,count,cells,int.MinValue));
            Reject<ArgumentException>(() => RidgeWalkerCompute.Validate(count,0,levels,count,cells-1,bins));
            Reject<ArgumentOutOfRangeException>(() => RidgeCompany.MetalVisibleRows(count,0));
        }

        // A few missing contacts must not reindex the surviving suffix.
        // Verify the original slot independently of the current slot: the
        // two lens levels and motion belong to the full actor identity.
        private static void RemovedActors()
        {
            var rows=new RidgeCompany.Continuity();
            var body=new RidgeCompany.Chassis(false,false,"WorkerCU");
            var original=new[]{1,2,3,4,5,6};
            RidgeActorKey Key(int id,long sight=1)=>new(id,0,Side.Custodians,Hull.Worker,sight);
            void Seed()
            {
                rows.Clear();
                rows.Begin();
                foreach(int id in original)
                {
                    int index=rows.Add(Key(id),body,out _);
                    rows.Current[index].Direct=index%body.Policy.Count;
                    rows.Current[index].Mirror=(index+1)%body.Policy.Count;
                    rows.Current[index].Motion=index;
                }
                rows.Begin();
            }
            void Read(int id,bool sameSlot=false,long sight=1)
            {
                int i=rows.Add(Key(id,sight),body,out var prior);
                bool continuous=id<=original.Length && sight==1;
                Check(rows.SameSlot(i)==sameSlot &&
                    (prior.Direct,prior.Mirror,prior.Motion)==
                        (continuous ? ((id-1)%body.Policy.Count,id%body.Policy.Count,id-1) : (-1,-1,-1)),
                    "Removed or moved actor inherited the wrong camera history.");
            }
            Seed();
            Read(1,true); Read(3); Read(4); Read(6);
            Check(rows.IndexedRows==2,"A removal indexed surviving walkers.");
            Read(2); Read(5,sight:2);
            Seed();
            Read(7); Read(6); Read(2); Read(1); Read(4);
            Seed();
            foreach(int id in original) Read(id,true);
            Read(7);
            Check(rows.IndexedRows==0,"An appended walker reindexed the previous roster.");
        }

        private static Camera Lens(float x)
        {
            var go = new GameObject("Walker indirect control");
            go.SetActive(false);
            var camera = go.AddComponent<Camera>();
            camera.targetTexture = new RenderTexture(1024,1024,0);
            camera.orthographic = true;
            camera.orthographicSize = 4;
            camera.aspect = 1;
            camera.transform.position = new Vector3(x,0,-10);
            camera.depthTextureMode = DepthTextureMode.MotionVectors;
            return camera;
        }

        private static void Families(Camera main,Camera mirror)
        {
            using var company=new RidgeCompany((draw,mesh,n)=>throw new InvalidOperationException("Indirect family fell back."));
            var kinds=new[] {Hull.Worker,Hull.Scout,Hull.Patrol,Hull.Heavy};
            var actors=new Contact[kinds.Length*2];
            for(int i=0;i<actors.Length;++i)
                actors[i]=new Contact { Id=i+1,Seat=i%2,Kind=kinds[i/2],Health=1,Maximum=1,Sighting=1 };
            var report=new DuelView { Units=actors }.PairedView();
            var seen=new HashSet<int>();
            var args=new Args[1];
            var slot=new uint[1];
            company.InspectMetal=(draw,mesh,poses,indices,commands,bin,count)=>
            {
                commands.GetData(args,0,bin,1);
                for(int i=0;i<args[0].instanceCount;i++)
                {
                    indices.GetData(slot,0,bin*count+i,1);
                    int j=(int)slot[0];
                    var actor=actors[j];
                    var side=report.FactionOf(actor.Seat);
                    bool heavy=RidgeCompany.Armoured(actor.Kind,side);
                    string family=heavy ? "Heavy" : actor.Kind==Hull.Worker ? "Worker" :
                        actor.Kind==Hull.Patrol ? "Patrol" : "Walker";
                    string key=family+(side==Side.Custodians ? "CU" : "FS");
                    bool matched=false;
                    for(int level=0;level<RidgeLod.For(key).Count;level++)
                        matched|=mesh==Resources.Load<Mesh>("Valley/Kits/"+key+"_LOD"+level);
                    Check(matched &&
                        draw.material.GetFloat("_HeavyFinish")== (heavy ? 1 : 0),
                        "A family used another chassis or finish.");
                    Check((draw.camera==mirror)==(j%2==1) && seen.Add(j),
                        "Duplicate or wrong-lens family submission.");
                }
            };
            company.Begin(main,mirror,new RidgePresentationFrame(report,1,1,0,0));
            foreach(var actor in actors)
            {
                var key=new RidgeActorKey(report,actor);
                company.Add(key,new Vector3(actor.Seat==0 ? 0 : 32,0,1),Quaternion.identity,
                    0,0,default);
            }
            company.Draw();
            Check(seen.Count==actors.Length,"Missing mixed walker family.");
            long submitted=0;
            foreach(var usage in company.Metal.Families)
            {
                Check(usage.Primary==1 && usage.Mirror==1 && usage.Levels==RidgeLod.For(usage.Id).Count,
                    "Incorrect primary or mirror family accounting.");
                submitted+=usage.Rows;
            }
            Check(submitted==actors.Length,"Duplicated enrollment.");
        }

        // Exercise the same immutable report and camera feedback as a held
        // Watch stop. Read a real command on every frame, including retained
        // frames. Selection, motion and page ownership are independent gates.
        private static void HeldInputs(Camera main,Camera mirror)
        {
            var watch=new RidgeWatch(Side.Custodians,RidgeConfig.Standard,RidgeMap.Generate(68231),7);
            var report=watch.Observe(RidgeWatch.All);
            var worker=report.Units.Find(c=>c.Kind==Hull.Worker && c.Health>0) ??
                throw new InvalidOperationException("Missing worker in public roster.");
            var key=new RidgeActorKey(report,worker);
            int cpu=0, gpu=0;
            using var company=new RidgeCompany((draw,mesh,n)=>
            {
                if (draw.shadowCastingMode!=ShadowCastingMode.ShadowsOnly) cpu+=n;
            });
            var holds=new Queue<Action<bool>>();
            var args=new Args[1];
            var expected=main;
            var probe=new RidgeMetalPose[1];
            bool? expectMotion=null;
            bool pin=false,checkBuffers=false;
            GraphicsBuffer? priorPoses=null,priorVisible=null,priorArgs=null;
            company.InspectMetal=(draw,mesh,poses,visible,commands,bin,count)=>
            {
                if (checkBuffers)
                    Check(priorPoses==poses && priorVisible==visible && priorArgs==commands,
                        "A busy redraw switched generations between lenses.");
                priorPoses=poses; priorVisible=visible; priorArgs=commands;
                if (pin && bin==0) holds.Enqueue(company.HoldMetalInspection());
                commands.GetData(args,0,bin,1);
                if (draw.shadowCastingMode==ShadowCastingMode.ShadowsOnly || args[0].instanceCount==0) return;
                Check(draw.camera==expected && args[0].instanceCount==1,"An old lens consumed the held worker.");
                if (expectMotion.HasValue)
                {
                    poses.GetData(probe,0,0,1);
                    Check(expectMotion.Value
                        ? probe[0].PreviousGait.w==0 && probe[0].PreviousZ.w==1
                        : probe[0].PreviousGait.w==-1 && probe[0].PreviousZ.Equals(Vector4.zero),
                        "A held worker lost its prior pose or borrowed one across a cut.");
                }
                gpu++;
            };
            ulong sequence=0;
            void Present(bool retain=true,bool heavy=false,bool fallback=false)
            {
                cpu=gpu=0;
                company.InspectionFrame++;
                company.Begin(main,mirror,new RidgePresentationFrame(report,++sequence,1,0,0));
                if (retain) Check(company.TryRetain(1),"The published worker did not retain its pose.");
                else if (heavy) company.AddIncompatibleBody(key,Vector3.forward,Quaternion.identity);
                else company.Add(key,Vector3.forward,Quaternion.identity,0,0,default);
                company.Draw();
                Check(fallback ? cpu==1 && gpu==0 : gpu==1 && cpu==0,"Wrong held walker path or draw count.");
            }
            var left=main.transform.position;
            var right=mirror.transform.position;
            var mode=main.depthTextureMode;
            try
            {
                main.depthTextureMode=DepthTextureMode.None;
                Present(false);
                Present(); // Previous detail level settles after the cold draw.
                var warm=company.Metal;
                Present();
                var held=company.Metal;
                Check(warm.RetainedInputFrames==0 && held.RetainedInputFrames==1 && held.RetainedInputRows==1 &&
                    held.BytesUploaded==warm.BytesUploaded && held.Dispatches>warm.Dispatches &&
                    held.StablePublishes==warm.StablePublishes+2,
                    "Identical held inputs were rebuilt or their dispatch was skipped.");
                expected=mirror;
                main.transform.position=right;
                mirror.transform.position=left;
                Present();
                Check(company.Metal.RetainedInputFrames==1,"A lens change reused the old passes.");
                main.transform.position=left;
                mirror.transform.position=right;
                expected=main;
                main.depthTextureMode=DepthTextureMode.MotionVectors;
                expectMotion=false;
                Present();
                RidgeMetalHistory.Cut(mirror);
                expectMotion=true;
                Present();
                RidgeMetalHistory.Cut(main);
                expectMotion=false;
                Present();
                expectMotion=true;
                Present();
                expectMotion=null;
                main.depthTextureMode=DepthTextureMode.None;
                Present();
                Check(company.Metal.RetainedInputFrames==1,"A motion transition retained old history.");
                // Deliberately select an incompatible body for the same row.
                Present(false,heavy:true,fallback:true);
                Present(false);
                Present();
                Check(company.Metal.RetainedInputFrames==1,"A CPU-only body supplied GPU generation data.");
                pin=true;
                for (int i=0;i<company.MetalDepth;i++) Present();
                pin=false;
                var full=company.Metal;
                Check(full.RetainedInputFrames==1+company.MetalDepth && holds.Count==company.MetalDepth &&
                    full.SharedPublishes>=2*(company.MetalDepth-1),"Held input readers lost their independent pages.");
                Present(fallback:true);
                Check(company.Metal.Busy==full.Busy+1 && company.Metal.Frames==full.Frames,
                    "A held submission overwrote a busy output page.");
                holds.Dequeue()(false);
                Present();
                Check(company.Metal.RetainedInputFrames==full.RetainedInputFrames,
                    "A busy frame bridged the retained submission sequence.");

                // Give the same inspection a real end-of-frame marker. Hold
                // every output, then compare the live indirect buffers and
                // commands while both lenses consume the prior generation.
                while (holds.Count!=0) holds.Dequeue()(false);
                company.InspectMetalTail=true;
                bool readback=RidgePlantSubmission.DeviceCompletion==RidgePlantSubmission.Completion.Readback;
                void Fill()
                {
                    pin=true;
                    for (int i=0;i<company.MetalDepth;i++) Present();
                    pin=false;
                    Check(holds.Count==company.MetalDepth,"The redraw control did not fill the output ring.");
                }
                void Drain()
                {
                    while (holds.Count!=0) holds.Dequeue()(false);
                    company.FinishMetalTail();
                }
                Fill();
                var generated=company.Metal;
                checkBuffers=true;
                Present(fallback:!readback);
                checkBuffers=false;
                var redrawn=company.Metal;
                if (readback)
                {
                    var usage=Array.Find(redrawn.Families,item=>item.RedrawPrimary>0);
                    Check(redrawn.Frames==generated.Frames+1 && redrawn.Busy==generated.Busy &&
                        redrawn.RedrawFrames==1 && redrawn.RedrawRows==1 && redrawn.Waits==0 &&
                        redrawn.Dispatches==generated.Dispatches && redrawn.Commands==generated.Commands &&
                        redrawn.BytesUploaded==generated.BytesUploaded && redrawn.BytesCopied==generated.BytesCopied &&
                        redrawn.TailMarkers==generated.TailMarkers+1 && redrawn.SharedPublishes==generated.SharedPublishes+2 &&
                        usage.RedrawPrimary==1 && usage.RedrawMirror==1 && usage.RedrawRows==1,
                        "A held busy redraw recomputed, transferred, or missed a camera reader.");
                }
                else Check(redrawn.Busy==generated.Busy+1 && redrawn.RedrawFrames==0,
                    "An unproved completion mechanism shared a busy page.");
                Debug.Log($"Walker busy control DeviceCompletion={RidgePlantSubmission.DeviceCompletion} " +
                    $"path={(readback ? "read-only" : "fallback")} RedrawFrames={redrawn.RedrawFrames} " +
                    $"RedrawRows={redrawn.RedrawRows}");
                Present(fallback:true);
                Check(company.Metal.Busy==redrawn.Busy+1,"A second redraw stacked another outstanding tail.");
                Drain();
                Fill();
                main.transform.position=right;
                mirror.transform.position=left;
                expected=mirror;
                Present(fallback:true);
                Check(company.Metal.RedrawFrames==redrawn.RedrawFrames,"A changed camera borrowed stale arguments.");
                Drain();
                Fill();
                main.depthTextureMode=DepthTextureMode.MotionVectors;
                Present(fallback:true);
                Check(company.Metal.RedrawFrames==redrawn.RedrawFrames,"A motion pass borrowed a held page.");
                Drain();
                Check(company.Metal.Pending==0 && company.Metal.Errors==0,"A redraw left an outstanding camera reader.");
            }
            finally
            {
                while (holds.Count!=0) holds.Dequeue()(false);
                main.depthTextureMode=mode;
                main.transform.position=left;
                mirror.transform.position=right;
            }
        }

        private static void History(Camera camera)
        {
            DuelView Report(long sighting) => new DuelView { Units=new[] {
                new Contact { Id=1,Seat=0,Kind=Hull.Worker,Health=1,Sighting=sighting }
            } }.PairedView();
            var first=Report(1);
            using var retired=new RidgeMetalHistory(camera);
            retired.Prepare(first,false,1);
            retired.Dispose();
            using var next=new RidgeMetalHistory(camera);
            next.Prepare(first,false,1);
            Reject<InvalidOperationException>(()=>retired.Complete(true));
            next.Complete(true);
            next.Prepare(Report(1),false,1);
            Check(!next.Reset,"Unchanged membership cut temporal history.");
            next.Complete(false);
            next.Prepare(Report(2),false,1);
            Check(next.Reset,"A new sighting retained another actor's temporal history.");
            next.Complete(true);
            next.Prepare(new DuelView().PairedView(),false,1);
            Check(next.Reset,"A lost sighting remained in temporal history.");
            RidgeMetalHistory.Cut(camera);
            Reject<InvalidOperationException>(()=>next.Complete(true));
            Check(next.Generation==2 && retired.Generation==0,"A stale or cut owner consumed a reset.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal")]
#endif
        public static void Run()
        {
            Capacity();
            RemovedActors();
            Check(RidgeWalkerCompute.Supported,"Metal compute required.");
            var main = Lens(0);
            var mirror = Lens(32);
            var held = new Queue<Action<bool>>();
            try
            {
                History(main);
                Families(main,mirror);
                HeldInputs(main,mirror);
                int cpu = 0;
                using var company = new RidgeCompany((draw,mesh,n) => cpu+=n);
                var seen = new HashSet<(int id,bool mirror,bool caster)>();
                var args = new Args[1];
                var ids = new uint[1];
                var poses = new RidgeMetalPose[1];
                var x = new float[] { 0,32,6,38,16 };
                var coordinates = new float[2];
                bool hold = false, retained = false;
                Material? paint = null;
                float fraction=.5f, seconds=0, previousSeconds=0;
                DuelView? previousReport=null;
                company.InspectMetal = (draw,mesh,rows,visible,commands,index,count) =>
                {
                    if (index == 0)
                    {
                        paint=draw.material;
                        if (hold) held.Enqueue(company.HoldMetalInspection());
                    }
                    bool reflection = draw.camera == mirror;
                    bool caster = draw.shadowCastingMode == ShadowCastingMode.ShadowsOnly;
                    Check((reflection || draw.camera == main) && draw.material.IsKeywordEnabled(RidgeMetalMaterials.Keyword),
                        "Wrong camera or procedural material.");
                    Check(rows.stride==RidgeMetalPose.Bytes,"Stale walker pose stride reached the draw.");
                    Check(draw.matProps!.GetInteger("_RidgeWalkerFirst") == index*count,"Visibility offset mismatch.");
                    int positions=draw.matProps.GetInteger("_RidgeWalkerPositions");
                    Check(positions==RidgeWalkerCompute.PositionBase(visible.count,count),"Wrong sample base.");
                    Reject<ArgumentOutOfRangeException>(()=>RidgeMetalMaterials.Bind(
                        new MaterialPropertyBlock(),rows,visible,positions,0,count,0));
                    commands.GetData(args,0,index,1);
                    Check(args[0].indexCountPerInstance == mesh.GetIndexCount(0) && args[0].startInstance == 0 &&
                        args[0].instanceCount <= count,"Mismatched mesh command.");
                    for (int j = 0; j < args[0].instanceCount; j++)
                    {
                        visible.GetData(ids,0,index*count+j,1);
                        Check(ids[0] < count,"Generated index out of range.");
                        rows.GetData(poses,0,(int)ids[0],1);
                        int id = (int)poses[0].State.w+1;
                        visible.GetData(coordinates,0,positions+2*(int)ids[0],2);
                        var row=poses[0];
                        Check(row.WorldX.w==x[id-1]-2*fraction && row.NormalX.w==x[id-1]+2*(1-fraction) &&
                            row.WorldZ.w==1-4*fraction && row.NormalZ.w==1+4*(1-fraction) && row.NormalY.w==fraction &&
                            coordinates[0]==x[id-1] && coordinates[1]==1,
                            "A primary, reflection or shadow bin missed the shared GPU position.");
                        Check(seen.Add((id,reflection,caster)),"Repeated worker in one pass.");
                        bool history = id == 1 && retained;
                        Check((poses[0].PreviousGait.w >= 0) == history,"Wrong motion owner.");
                        if (history) Check(row.PreviousX.w==x[id-1] && row.PreviousZ.w==1 &&
                            row.PreviousGait.w==0 && draw.matProps.GetFloat("_RidgeWalkerPreviousTime")==previousSeconds,
                            "Previous motion lost its displayed pose or exact previous clock.");
                        if (!history) Check(row.PreviousX.Equals(Vector4.zero) && row.PreviousSupport.Equals(Vector4.zero),
                            "Previous pose or ramp support crossed a cut.");
                    }
                };
                ulong sequence = 0;
                void Present(bool previous,int seat = 0,int viewer = 0,bool reorder = false,bool fallback = false,
                    bool mixed = false,bool repeat = false,bool freeze = false,bool turn = false)
                {
                    retained = previous;
                    seen.Clear();
                    cpu = 0;
                    if (!repeat)
                    {
                        var contacts = new Contact[5];
                        for (int i = 0; i < contacts.Length; i++)
                            contacts[i] = new Contact { Id=i+1,Kind=Hull.Worker,Health=1,Maximum=1,Sighting=1,
                                Seat=i == 0 ? seat : i % 2 };
                        previousReport = new DuelView { Seat=viewer,Units=contacts }.PairedView(Side.Custodians,
                            mixed ? Side.FarShore : Side.Custodians);
                    }
                    var report=previousReport!;
                    var units=report.Units;
                    company.InspectionFrame++;
                    previousSeconds=seconds;
                    if (!freeze) seconds++;
                    var sample=new RidgePresentationFrame(report,++sequence,1,seconds,freeze ? 0 : 1);
                    company.Begin(main,mirror,sample);
                    for (int i = 0; i < units.Length; i++)
                    {
                        int j = reorder ? units.Length-1-i : i;
                        Vector3 current=new(x[j],0,1), delta=new(1,0,2);
                        var heading=turn && j==0 ? Quaternion.Euler(0,10,0) : Quaternion.identity;
                        company.Add(new RidgeActorKey(report,units[j]),current,heading,i,1,Vector4.one,
                            interpolation:new RidgeMotion.Interval(current-delta*(2*fraction),current+delta*(2*(1-fraction)),fraction));
                    }
                    company.Draw();
                    Reject<InvalidOperationException>(()=>company.Begin(main,mirror,sample));
                    if (fallback)
                    {
                        Check(seen.Count == 0 && cpu == 4,"Busy page partially dispatched or dropped a draw.");
                        return;
                    }
                    Check(cpu == 0 && seen.SetEquals(mirror.enabled ?
                        new[] { (1,false,false),(2,true,false),(3,false,true),(4,true,true) } :
                        new[] { (1,false,false),(3,false,true) }),"Primary, reflected or caster coverage changed.");
                }

                Present(false);
                var native=company.Metal;
                Check(native.NativeSelections==5 && native.NativeRows==2*native.NativeSelections &&
                    native.NativeDirtyRows==native.NativeRows && native.NativeMirrors==2 &&
                    native.DensePublishes==2 && native.SparsePublishes==0 && native.Interpolated==5,
                    "The sweep and pose columns did not both reach Metal.");
                // Same report, first motion history, then two identical input tables.
                Present(true,repeat:true,freeze:true);
                var firstHistory=company.Metal;
                Check(firstHistory.RepeatedFrames==1 && firstHistory.RepeatedPoseBytes>0 &&
                    firstHistory.RepeatedPoseBytes+firstHistory.RepeatedSweepBytes==firstHistory.BytesUploaded-native.BytesUploaded,
                    "New motion history on the same report did not reach Metal.");
                Present(true,repeat:true,freeze:true);
                var stable=company.Metal;
                Check(stable.RepeatedFrames==2 && stable.RepeatedEnrolled==2*native.Enrolled &&
                    stable.RepeatedSelections==2*native.NativeSelections && stable.RepeatedInterpolated==2*native.Interpolated &&
                    stable.RepeatedInversesReused==stable.RepeatedEnrolled &&
                    stable.RepeatedStablePublishes-firstHistory.RepeatedStablePublishes==2 &&
                    stable.BytesUploaded==firstHistory.BytesUploaded && stable.Dispatches>firstHistory.Dispatches,
                    "Stable inputs were uploaded again or suppressed the draws.");
                // Independently vary interpolation, camera membership and history time.
                fraction=.25f;
                Present(true,repeat:true,freeze:true);
                var moving=company.Metal;
                Check(moving.RepeatedPoseBytes-stable.RepeatedPoseBytes==native.Enrolled*RidgeMetalPose.Bytes &&
                    moving.RepeatedSweepBytes==stable.RepeatedSweepBytes,
                    "Changed interpolation missed a pose or dirtied the static sweep.");
                mirror.enabled=false;
                Present(true,repeat:true,freeze:true);
                Check(company.Metal.RepeatedSweepBytes>moving.RepeatedSweepBytes,
                    "Disabling reflection inherited a previous camera selection.");
                mirror.enabled=true;
                fraction=.5f;
                Present(true,repeat:true);
                var advancing=company.Metal;
                Present(true,repeat:true);
                Check(company.Metal.RepeatedPoseBytes==advancing.RepeatedPoseBytes && previousSeconds<seconds,
                    "A clock-only update dirtied resident poses.");
                var straight=company.Metal;
                Present(true,repeat:true,turn:true);
                Check(company.Metal.RepeatedInversesReused-straight.RepeatedInversesReused==native.Enrolled-1,
                    "A turn reused its previous normal matrix.");
                var turned=company.Metal;
                Present(true,repeat:true,reorder:true);
                Check(company.Metal.RepeatedInversesReused-turned.RepeatedInversesReused==1,
                    "The reversed five-row roster reused another actor's slot.");
                long repeats=company.Metal.RepeatedFrames;
                Present(true,reorder:true);
                Present(false,seat:1);
                Check(company.Metal.RepeatedFrames==repeats,"A same-tick replacement was mistaken for the same report.");
                Present(false,mixed:true);
                Present(true,mixed:true,reorder:true);
                Present(false,seat:1,viewer:1);
                hold = true;
                int depth = company.MetalDepth;
                long shared=company.Metal.SharedPublishes;
                for (int i = 0; i < depth; i++) Present(true,repeat:true);
                Check(company.Metal.SharedPublishes>shared && company.Metal.SharedInputBytes>0,
                    "Equal inputs on distinct pending frames did not share resident storage.");
                hold = false;
                var full=company.Metal;
                Present(true,seat:1,viewer:1,fallback:true,repeat:true);
                Check(held.Count == depth && company.Metal.Busy > 0 &&
                    company.Metal.RepeatedFallbacks==full.RepeatedFallbacks+1 &&
                    company.Metal.RepeatedFrames==full.RepeatedFrames && company.Metal.BytesUploaded==full.BytesUploaded,
                    "Busy fallback was counted as repeated GPU work.");
                held.Dequeue()(false);
                Present(true,repeat:true);
                Check(company.Metal.RepeatedInversesReused==full.RepeatedInversesReused,
                    "A busy frame supplied a stale inverse after recovery.");
                // Keep one older viewer's reader through successive cuts. In
                // this synchronous Editor probe, the final release destroys
                // the real indirect material immediately. A global barrier
                // would retain every subsequent copy behind that one reader.
                var older=paint;
                company.ReclaimMetal();
                while (held.Count > 1) held.Dequeue()(false);
                Check(older && held.Count==1,"A cut destroyed material still in use.");
                for (int i=0;i<2;i++)
                {
                    Present(true,repeat:true);
                    Check(paint && paint!=older,"A new submission borrowed a retired material.");
                    company.ReclaimMetal();
                    Check(!paint && older && company.Metal.Pending==1,
                        "An unrelated old reader pinned a completed material generation.");
                }
                held.Dequeue()(false);
                Check(!older && company.Metal.Pending == 0 && company.Metal.NativeMirrors==company.Metal.ReleasedMirrors,
                    "A released holder still owns graphics or native storage.");
                var reclaimed=company.Metal;
                Present(true,repeat:true);
                Check(company.Metal.RepeatedInversesReused==reclaimed.RepeatedInversesReused &&
                    company.Metal.RepeatedPoseBytes>reclaimed.RepeatedPoseBytes &&
                    company.Metal.RepeatedSweepBytes>reclaimed.RepeatedSweepBytes,
                    "Reclamation retained stale CPU or GPU state.");
                foreach (var invalid in new[] { new DuelView(),new DuelView
                {
                    Units = new[] { new Contact { Id=1,Kind=Hull.Worker,Health=1,Seat=0,Sighting=2 } }
                } })
                {
                    company.Begin(main,mirror,new RidgePresentationFrame(invalid.PairedView(),++sequence,2,sequence,1));
                    company.Add(new RidgeActorKey(1,0,Side.Custodians,Hull.Worker,1),Vector3.zero,Quaternion.identity,
                        0,0,default);
                    Reject<InvalidOperationException>(() => company.Draw());
                }
                Check(company.Metal.Errors == 0,"Unexpected readback error.");
                Debug.Log("Walker indirect GPU submissions, camera roles, motion cuts and busy fallback passed.");
            }
            finally
            {
                while (held.Count != 0) held.Dequeue()(false);
                foreach (var camera in new[] {main,mirror})
                {
                    var target = camera.targetTexture;
                    camera.targetTexture = null;
                    Object.DestroyImmediate(camera.gameObject);
                    Object.DestroyImmediate(target);
                }
            }
        }
    }
}
