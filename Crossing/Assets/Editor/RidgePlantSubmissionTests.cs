#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Stream=Crossing.RidgePlantSubmission;

namespace Crossing.Editor
{
    public sealed class RidgePlantSubmissionTests
    {
        private static void Check(bool pass,string issue)
        {
            if (!pass) throw new InvalidOperationException(issue);
        }

        // Keep the production byte and dispatch ceilings coupled to the
        // admitted viewer. No graphics device is required for these checks.
        private static void CheckViewPlan()
        {
            var (rows,batches)=RidgePlanting.Submissions.ViewCapacity;
            // Replay allocations from the rising seat transition without
            // allocating poses. A retained tail never grants more draw rows.
            const int mapRows=22*65536;
            int Retain(int current,int need)=>RidgePlanting.Submissions.ViewerPoseCapacity(current,need);
            Check(Retain(0,0)==0 && Retain(0,5709)==5709 && Retain(5709,5710)==8192 &&
                Retain(8192,5742)==8192 && Retain(8192,8192)==8192 &&
                Retain(131072,131073)==131073+rows && Retain(215531,256283)==262144 &&
                Retain(1048576,mapRows-1)==mapRows && Retain(mapRows,1)==mapRows &&
                Retain(0,mapRows)==mapRows, "Unbounded or stale direct plant staging.");
            foreach(var (held,need) in new[]{(0,-1),(-1,1),(mapRows+1,1),(mapRows,mapRows+1)})
            {
                bool rejected=false;
                try { Retain(held,need); } catch(ArgumentOutOfRangeException) { rejected=true; }
                Check(rejected,"Viewer pose storage exceeded the broad envelope.");
            }
            // Independent measured floors: confluence at the start of the pan
            // and the oblique crag. Recheck if shadow partitioning changes.
            Check(rows>=68113+1381 && batches>=862 &&
                Stream.Viewer.Bytes(rows,batches,Stream.Depth)<=Stream.BufferBudget,
                "Paired plant views exceed their admitted storage.");
            long bytes=(long)rows*Stream.MatrixBytes;
            Check(Stream.Viewer.Supported(true,Stream.Depth,bytes,rows,batches) &&
                !Stream.Viewer.Supported(false,Stream.Depth,bytes,rows,batches) &&
                !Stream.Viewer.Supported(true,Stream.Depth+1,bytes,rows,batches) &&
                !Stream.Viewer.Supported(true,Stream.Depth,bytes-1,rows,batches) &&
                !Stream.Viewer.Supported(true,Stream.Depth,long.MaxValue,rows*2,batches) &&
                !Stream.Viewer.Supported(true,Stream.Depth,bytes,0,batches) &&
                !Stream.Viewer.Supported(true,Stream.Depth,bytes,rows,0),
                "GPU plant page budget, supported depth or undersized graphics buffer.");
            // A real four-page Metal flight submitted 295,005 rows. Just
            // 2,082 direct and 5,968 reflected rows were even single-lens.
            // Use all 810 draws as a conservative bound before filtering.
            const int pages=4;
            var full=Stream.Viewer.PageCapacity(Stream.Depth);
            var flight=Stream.Viewer.PageCapacity(pages);
            Check(full.Rows==rows && full.Batches==batches &&
                flight.Batches==batches && flight.Rows<rows &&
                Stream.Viewer.Fits(flight,2082+5968,810) &&
                !Stream.Viewer.Fits(flight,295005,810) &&
                Stream.Viewer.Fits(flight,flight.Rows,flight.Batches) &&
                !Stream.Viewer.Fits(flight,flight.Rows+1,flight.Batches) &&
                !Stream.Viewer.Fits(flight,flight.Rows,flight.Batches+1) &&
                !Stream.Viewer.Fits(flight,0,0),
                "The indexed subset must fit independently of direct rows and commands.");
            long largest=(long)flight.Rows*Stream.MatrixBytes;
            Check(Stream.Viewer.Supported(true,pages,largest,flight.Rows,batches) &&
                Stream.Viewer.Bytes(flight.Rows,batches,pages)<=Stream.BufferBudget &&
                Stream.Viewer.Bytes(flight.Rows+1,batches,pages)>Stream.BufferBudget &&
                !Stream.Viewer.Supported(true,pages,long.MaxValue,flight.Rows+1,batches) &&
                !Stream.Viewer.Supported(true,pages,largest-1,flight.Rows,batches) &&
                !Stream.Viewer.Supported(false,pages,largest,flight.Rows,batches) &&
                !Stream.Viewer.Supported(true,pages+1,largest,1,1) &&
                Stream.Viewer.PageCapacity(pages+1).Rows==0,
                "A four-page viewer must charge actual storage and reject unknown queues.");
            Check(Marshal.SizeOf<Stream.Viewer.Site>()==8*sizeof(float) &&
                Marshal.SizeOf<Stream.Viewer.Run>()==8*sizeof(uint) &&
                2*RidgePlanting.Capacity<=Stream.Viewer.Lanes*Stream.Viewer.Lanes,
                "Plant shader layout or words per group.");
            var unsealed=new RidgePresentationFrame(new DuelView(),3,2,4,.5f);
            Check(!Stream.Viewer.Current(unsealed,unsealed),"An unpublished viewer acquired a GPU grant.");
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var report=DuelView.EditorAudience(roster,0,Array.Empty<Contact>());
            var sample=new RidgePresentationFrame(report,3,2,4,.5f);
            Check(Stream.Viewer.Current(sample,sample) &&
                !Stream.Viewer.Current(default,default) &&
                !Stream.Viewer.Current(sample,new RidgePresentationFrame(DuelView.EditorAudience(roster,1,Array.Empty<Contact>()),3,2,4,.5f)) &&
                !Stream.Viewer.Current(sample,new RidgePresentationFrame(report,4,2,4,.5f)) &&
                !Stream.Viewer.Current(sample,new RidgePresentationFrame(report,3,3,4,.5f)) &&
                !Stream.Viewer.Current(sample,new RidgePresentationFrame(report,3,2,5,.5f)) &&
                !Stream.Viewer.Current(sample,new RidgePresentationFrame(report,3,2,4,0)),
                "A plant grant survived an audience, sequence, session or sample change.");
        }

        private sealed class Column : IDisposable
        {
            private readonly bool fail;
            internal int Calls;
            internal Column(bool fail=false) { this.fail=fail; }
            public void Dispose()
            {
                Calls++;
                if(fail && Calls==1) throw new InvalidOperationException("Injected plant column failure.");
            }
        }

        private static void CheckViewDenials()
        {
            // A fast camera can produce more callbacks than Metal pages
            // before a readback arrives. Exercise the original fourth refusal
            // with small packets, then exhaust the unchanged total grant.
            var envelope=new PlantPass.Limit(64,16,960,480,1920,960,128);
            var small=new PlantRoutes { Work=new SurveyPlantCount {
                Rows=16,Batches=4,Indices=240,CasterIndices=120 }, MainIndices=240,MirrorIndices=240 };
            int cost=Stream.Viewer.DirectCost(small,envelope);
            Check(cost==1,"A quarter packet consumed a whole device page.");
            var projected=new Stream.Viewer.Admission();
            for(int i=0;i<4*Stream.Depth;i++)
                Check(!projected.Accept(false,i,i+1,Stream.Depth,0,cost),"A busy reader granted indexed storage.");
            ExpectStorageRefusal(()=>projected.DirectCut(1,Stream.Depth,0,default,default,cost));
            Check(projected.Stalled,"Small cameras escaped the collective ceiling by changing audience.");
            var split=small;
            split.Work.CasterIndices+=3;
            Check(Stream.Viewer.DirectCost(split,envelope)==2,"Split casters escaped the busy charge.");
            split=small;
            split.MirrorIndices+=3;
            Check(Stream.Viewer.DirectCost(split,envelope)==2,"Reflected work escaped the busy charge.");
            split=small;
            split.Work.Batches++;
            Check(Stream.Viewer.DirectCost(split,envelope)==2,"Command count escaped the busy charge.");
            split=small;
            split.Work.Rows++;
            Check(Stream.Viewer.DirectCost(split,envelope)==2,"Pose bytes escaped the busy charge.");
            split.Work.Rows=envelope.Rows+1;
            ExpectStorageRefusal(()=>Stream.Viewer.DirectCost(split,envelope));
            ExpectStorageRefusal(()=>Stream.Viewer.DirectCost(small,default));
            var mixed=new Stream.Viewer.Admission();
            ExpectStorageRefusal(()=>mixed.Accept(false,0,1,Stream.Depth,0,0));
            for(int i=0;i<Stream.Depth-1;i++)
                mixed.DirectCut(i,Stream.Depth,0,default,default,Stream.Viewer.FullPacket);
            Check(!mixed.Accept(false,0,1,Stream.Depth,0,cost),"An outstanding observer released a page.");
            ExpectStorageRefusal(()=>mixed.Accept(false,1,2,Stream.Depth,0,Stream.Viewer.FullPacket));
            Check(mixed.Stalled,"A partial busy charge let a full draw exceed the bound.");
            var gate=new Stream.Viewer.Admission();
            ExpectStorageRefusal(()=>gate.Accept(false,1,1,Stream.Depth,0,RidgePlantSubmission.Viewer.FullPacket));
            ExpectStorageRefusal(()=>gate.Accept(true,1,1,Stream.Depth,1,RidgePlantSubmission.Viewer.FullPacket));
            Check(!gate.Accept(false,0,1,Stream.Depth,0,RidgePlantSubmission.Viewer.FullPacket) &&
                gate.Accept(true,1,1,Stream.Depth,0,RidgePlantSubmission.Viewer.FullPacket),"A busy viewer could not resume.");
            for(int n=0;n<Stream.Depth;n++)
                Check(!gate.Accept(false,n,n+1,Stream.Depth,0,RidgePlantSubmission.Viewer.FullPacket),"Busy reader was mistaken for an open page.");
            ExpectStorageRefusal(()=>gate.Accept(false,Stream.Depth,Stream.Depth+1,Stream.Depth,0,RidgePlantSubmission.Viewer.FullPacket));
            ExpectStorageRefusal(()=>gate.Accept(true,0,0,Stream.Depth,0,RidgePlantSubmission.Viewer.FullPacket));
            Check(gate.Stalled,"An unresolved GPU queue escaped quarantine.");

            var cut=new Stream.Viewer.Admission();
            cut.RequireReady(false,Stream.Depth);
            for(int i=0;i<Stream.Depth;i++)
            {
                ExpectStorageRefusal(()=>cut.RequireReady(true,Stream.Depth));
                Check(!cut.Stalled,"A pending camera cut suppressed normal GPU shutdown proof.");
            }
            ExpectStorageRefusal(()=>cut.RequireReady(true,Stream.Depth));
            Check(cut.Stalled,"A hung last reader escaped quarantine.");
            var budget=Stream.Viewer.Budget;
            Check(budget.Count==0,"Viewer test requires an idle plant owner.");
            using(var held=budget.Reserve(1,1))
            {
                ExpectStorageRefusal(()=>budget.Reserve(1,1));
                Check(RidgePlanting.StorageBlocked,"Viewer charge missing from plant shutdown guard.");
                ExpectStorageRefusal(()=>Stream.Viewer.CheckStorage(true));
                ExpectStorageRefusal(()=>Stream.Viewer.CheckStorage(false));
            }
            Stream.Viewer.CheckStorage(true);
        }

        private static void CheckColumnCleanup()
        {
            var left=new Column();
            var middle=new Column(true);
            var right=new Column();
            IDisposable?[] columns={left,middle,right};
            Stream.Cleanup.Finish(()=>RidgeMetalFrame.ReleaseColumns(columns));
            Check(RidgePlanting.StorageBlocked && left.Calls==1 && middle.Calls==1 && right.Calls==0,
                "Partial column failure did not hold storage.");
            Stream.Cleanup.Retry();
            Check(!RidgePlanting.StorageBlocked && left.Calls==1 && middle.Calls==2 && right.Calls==1,
                "A successful lease was released twice or an owned column was skipped.");
        }

        // Explicit Metal reader only. GeometryUtility supplies the independent
        // oracle. Exercise the final bit of each full run, a partial word,
        // omitted rows, changed views, zero survivors and exact recovery.
        private static void CheckViewCommands()
        {
            var shader=Resources.Load<ComputeShader>(Stream.Viewer.Resource);
            int kernel=Stream.Viewer.Kernel(shader);
            const int size=RidgePlanting.Capacity;
            var sites=new Stream.Viewer.Site[2*size];
            var runs=new[]{new Stream.Viewer.Run { First=0,Length=size,Other=size,Command=0,
                IndexCount=30,StartIndex=3,BaseVertex=1,Lens=1 }};
            var planes=new Vector4[12];
            var result=new GraphicsBuffer.IndirectDrawIndexedArgs[2];
            var visible=new uint[sites.Length];
            using var empty=new NativeArray<GraphicsBuffer.IndirectDrawIndexedArgs>(result.Length,Allocator.Temp,
                NativeArrayOptions.ClearMemory);
            using var inputs=new GraphicsBuffer(GraphicsBuffer.Target.Structured,sites.Length,Marshal.SizeOf<Stream.Viewer.Site>());
            using var groups=new GraphicsBuffer(GraphicsBuffer.Target.Structured,runs.Length,Marshal.SizeOf<Stream.Viewer.Run>());
            using var output=new GraphicsBuffer(GraphicsBuffer.Target.Structured,sites.Length,sizeof(uint));
            using var commands=new GraphicsBuffer(GraphicsBuffer.Target.Structured|GraphicsBuffer.Target.IndirectArguments,
                result.Length,GraphicsBuffer.IndirectDrawIndexedArgs.size);
            groups.SetData(runs);
            void Run(bool cut)
            {
                var lenses=new[]{Box(-4,-1),Box(1,4)};
                var expected=new[]{new List<uint>(),new List<uint>()};
                for(int lens=0;lens<2;lens++)
                {
                    for(int p=0;p<6;p++)
                    {
                        var plane=lenses[lens][p];
                        planes[6*lens+p]=new Vector4(plane.normal.x,plane.normal.y,plane.normal.z,plane.distance);
                    }
                    for(int n=0;n<size;n++)
                    {
                        int row=lens*size+n;
                        float x=cut || n%7==2 ? 8 : lens==0 ? -2 : 2;
                        var box=new Bounds(new Vector3(x,0,0),Vector3.one);
                        int grant=n%11==3 ? 2-lens : lens+1;
                        sites[row]=new Stream.Viewer.Site(box,grant);
                        if(grant==lens+1 && GeometryUtility.TestPlanesAABB(lenses[lens],box))
                            expected[lens].Add((uint)row);
                    }
                }
                inputs.SetData(sites);
                Stream.Viewer.Dispatch(shader,kernel,inputs,groups,output,commands,empty,runs.Length,result.Length,sites.Length,planes);
                commands.GetData(result);
                output.GetData(visible);
                for(int lens=0;lens<2;lens++)
                {
                    var args=result[lens];
                    Check(args.instanceCount==expected[lens].Count && args.indexCountPerInstance==runs[0].IndexCount &&
                        args.startIndex==runs[0].StartIndex && args.baseVertexIndex==runs[0].BaseVertex &&
                        args.startInstance==0,"Plant GPU count or geometry differed from the independent camera list.");
                    for(int n=0;n<expected[lens].Count;n++)
                        Check(visible[lens*size+n]==expected[lens][n],"Plant GPU order, omission or cross-lens leak.");
                }
            }
            // An earlier larger audience left a drawable command for each lens.
            // Omit the next dispatch entirely, then omit just one arm. Dirty
            // row IDs are harmless only while no command can consume them.
            void Empty(int lens)
            {
                var v=result[lens];
                Check(v.instanceCount==0 && v.indexCountPerInstance==0 && v.startIndex==0 &&
                    v.baseVertexIndex==0 && v.startInstance==0,"An omitted plant arm reused a previous command.");
            }
            Run(false);
            Check(result[0].instanceCount>0 && result[1].instanceCount>0,"Missing reuse control.");
            bool denied=false;
            try { Stream.Viewer.Dispatch(null!,kernel,inputs,groups,output,commands,empty,1,2,size,planes); }
            catch(ArgumentException) { denied=true; }
            Check(denied,"Missing plant kernel accepted.");
            commands.GetData(result);
            Empty(0);
            Empty(1);

            Run(false);
            var original=runs[0];
            runs[0].Other=0;
            groups.SetData(runs);
            Stream.Viewer.Dispatch(shader,kernel,inputs,groups,output,commands,empty,1,2,size,planes);
            commands.GetData(result);
            Check(result[0].instanceCount>0,"Single arm command failed.");
            Empty(1);
            // The next claim is smaller than the same page. Neither an
            // oversized run nor a skipped group can publish orphaned rows.
            void Rejected(Stream.Viewer.Run malformed,int rows)
            {
                groups.SetData(new[]{malformed});
                Stream.Viewer.Dispatch(shader,kernel,inputs,groups,output,commands,empty,1,2,rows,planes);
                commands.GetData(result);
                Empty(0);
                Empty(1);
            }
            Rejected(original,size);
            var bad=original; bad.First=-1; Rejected(bad,sites.Length);
            bad=original; bad.Lens=3; Rejected(bad,sites.Length);
            bad=original; bad.Command=1; Rejected(bad,sites.Length);
            bad=original; bad.Length=size+1; bad.Other=0; Rejected(bad,sites.Length);
            runs[0]=original;
            groups.SetData(runs);
            Run(true);
            Run(false);
        }

        private static void ExpectStorageRefusal(Action attempt)
        {
            try { attempt(); }
            catch(Stream.StorageUnavailable) { return; }
            throw new InvalidOperationException("A stalled plant catalogue admitted a replacement or untracked fallback.");
        }

        private static Plane[] Box(float left,float right,float bottom=-3,float top=24) => new[] {
            new Plane(Vector3.right,-left),new Plane(Vector3.left,right),
            new Plane(Vector3.up,-bottom),new Plane(Vector3.down,top),
            new Plane(Vector3.forward,3),new Plane(Vector3.back,8)
        };

        // This needs actual light-space caster planes (including extrusion),
        // never camera receiver distances. RenderMeshIndirect cannot carry a
        // BRG splitVisibilityMask, so keep this oracle outside the renderer.
        private static byte SplitMask(Bounds box,Plane[][]? light,Plane[][]? mirror=null)
        {
            bool Hit(Plane[] planes)
            {
                if (planes==null || planes.Length==0) return true;
                foreach (var plane in planes)
                {
                    var n=plane.normal;
                    var e=box.extents;
                    float r=Math.Abs(n.x)*e.x+Math.Abs(n.y)*e.y+Math.Abs(n.z)*e.z;
                    if (Vector3.Dot(n,box.center)+plane.distance+r<-.0001f) return false;
                }
                return true;
            }
            if (light==null || light.Length!=4 || mirror!=null && mirror.Length!=4) return 15;
            byte result=0;
            for (int i=0;i<4;i++)
                if (Hit(light[i]) || mirror!=null && Hit(mirror[i])) result|=(byte)(1<<i);
            return result;
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void FourSplitsRetainTheCasterUnion()
        {
            var direct=new Plane[4][];
            var mirror=new Plane[4][];
            for (int i=0;i<4;i++)
            {
                direct[i]=Box(i*10,(i+1)*10,-2,2);
                mirror[i]=Box(i*10,(i+1)*10,-10,-6);
            }
            Bounds At(float x,float y=0) => new Bounds(new Vector3(x,y,0),new Vector3(2,2,2));
            Check(SplitMask(At(9),direct)==3,"Threshold contact lost next split.");
            Check(SplitMask(At(8.99995f),direct)==3,"Rounding guard lost threshold.");
            Check(SplitMask(At(8.99f),direct)==1,"Separated split leaked.");
            Check(SplitMask(At(20),direct)==6,"Crossing must cover both sides.");
            Check(SplitMask(At(35,-8),direct)==0 && SplitMask(At(35,-8),direct,mirror)==8,
                "Mirror-only caster lost.");
            Check(SplitMask(At(100),null)==15,"Unknown volume must keep the caster.");
            int combined=0,split=0,kept=0;
            for (int y=-12;y<=4;y++)
                for (int x=-10;x<=50;x++)
                {
                    byte mask=SplitMask(At(x,y),direct,mirror);
                    // Independent analytic interval intersections for the same four boxes.
                    bool vertical=Math.Abs(y)<=3 || Math.Abs(y+8)<=3;
                    bool union=vertical && x>=-1 && x<=41;
                    Check((mask!=0)==union,"Split mask differs from the caster union.");
                    if (union) { kept++; combined+=4; }
                    for (int i=0;i<4;i++)
                    {
                        bool intersects=vertical && x+1>=i*10 && x-1<=(i+1)*10;
                        Check(((mask>>i)&1)==(intersects ? 1 : 0),"Wrong split membership.");
                        if (intersects) split++;
                    }
                }
            Check(kept==602 && split==728 && combined==2408,"Unexpected split fixture.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CompletionRequiresTheDeviceCapabilities()
        {
            CheckViewPlan();
            CheckViewDenials();
            CheckColumnCleanup();
            // Detached resident buffers must stay charged until proven idle.
            // Exercise the aggregate byte boundary independently of generation
            // count, including overflow and a duplicate late completion.
            var budget=new Stream.StorageBudget("test");
            var first=budget.Reserve(long.MaxValue-1,long.MaxValue);
            var final=budget.Reserve(1,long.MaxValue);
            ExpectStorageRefusal(()=>budget.Reserve(1,long.MaxValue));
            ExpectStorageRefusal(()=>budget.Check(true));
            Check(budget.Bytes==long.MaxValue && budget.Count==2,"Failed reservation changed the live charge.");
            first.Dispose();
            first.Dispose();
            budget.Check(false);
            var next=budget.Reserve(long.MaxValue-1,long.MaxValue);
            final.Dispose();
            next.Dispose();
            Check(budget.Bytes==0 && budget.Count==0,"Retirement left a charge or released twice.");
            // Simulate delayed completion without creating native buffers or
            // waiting on a device. A busy generation cannot switch to direct
            // draws to get around a refusal. Only proof of release reopens it.
            var queue=new Stream.StorageBudget.Reservation[Stream.Depth];
            for(int i=0;i<queue.Length;i++) queue[i]=budget.Reserve(1,long.MaxValue);
            budget.Check(false);
            ExpectStorageRefusal(()=>budget.Reserve(1,long.MaxValue));
            ExpectStorageRefusal(()=>budget.Check(true));
            Check(budget.Blocked && budget.Count==Stream.Depth,"Unconfirmed catalogue lost its charge.");
            queue[0].Dispose();
            budget.Check(true);
            queue[0]=budget.Reserve(1,long.MaxValue);
            ExpectStorageRefusal(()=>budget.Check(true));
            foreach(var entry in queue) entry.Dispose();
            Check(!budget.Blocked && budget.Bytes==0 && budget.Count==0,"Released catalogues remain blocked.");
            // Once work is safe to dispose, a failed handle must neither
            // release its generation nor prevent the other handles retiring.
            var partial=budget.Reserve(7,7);
            int attempts=0,siblings=0;
            var cleanup=new Stream.Cleanup(partial.Dispose,
                ()=>siblings++,()=>{ if(++attempts==1) throw new InvalidOperationException("Injected disposer failure."); },
                ()=>siblings++);
            cleanup.Run();
            Check(Stream.Cleanup.Blocked && attempts==1 && siblings==2 && budget.Bytes==7 && budget.Count==1,
                "Throwing disposer orphaned a handle, a sibling or the storage charge.");
            Stream.Cleanup.Retry();
            Stream.Cleanup.Retry();
            Check(!Stream.Cleanup.Blocked && attempts==2 && siblings==2 && budget.Bytes==0 && budget.Count==0,
                "Cleanup retried a successful handle or never returned the charge.");
            for (int flags=0;flags<8;flags++)
            {
                bool fences=(flags&1)!=0, asyncCompute=(flags&2)!=0, readback=(flags&4)!=0;
                var chosen=Stream.SelectCompletion(fences,asyncCompute,readback);
                Check((chosen==Stream.Completion.Fence)==(flags==3 || flags==7),"Unsupported fence query.");
                Check((chosen==Stream.Completion.Readback)==(flags==4 || flags==5 || flags==6),
                    "Missed nonblocking completion on a device without queue support.");
                Check((chosen==Stream.Completion.Unsupported)==(flags<=2),"Missing capability fallback.");
            }
            var markers=new Stream.Markers();
            markers.Submit();
            markers.Submit();
            markers.Resolve(false);
            Check(!markers.Complete,"Earlier context released a busy buffer.");
            markers.Resolve(false);
            Check(markers.Complete,"Completed contexts held the page.");
            markers.Submit();
            markers.Submit();
            markers.Resolve(true);
            markers.Resolve(false);
            Check(!markers.Complete && markers.Pending==0,"Later success hid a failed readback.");
            int releases=0;
            markers.Close(()=>releases++);
            markers.Close(()=>releases++);
            Check(releases==1,"Retirement did not release a failed page exactly once.");
            markers=new Stream.Markers();
            markers.Submit();
            markers.Submit();
            markers.Close(()=>releases++);
            markers.Resolve(true);
            Check(releases==1 && markers.Pending==1,"Released before the final callback.");
            markers.Resolve(false);
            Check(releases==2 && !markers.Complete,"Retired storage became writable.");
            bool rejected=false;
            try { markers.Submit(); } catch(ObjectDisposedException) { rejected=true; }
            Check(rejected,"A closed holder accepted another reader.");
            rejected=false;
            try { markers.Resolve(false); } catch(InvalidOperationException) { rejected=true; }
            Check(rejected && releases==2,"A duplicate callback released the same holder twice.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SurveyBlocksRetainCompleteDraws()
        {
            Check(Stream.Compatible(3,0) && Stream.Compatible(2,0) && !Stream.Compatible(2,2) &&
                !Stream.Compatible(1,0),"Plant works and winding material contract.");
            Check(Stream.BufferBytes(Stream.PoolBlocks,Stream.Depth)<=Stream.BufferBudget &&
                Stream.BufferBytes(Stream.PoolBlocks+1,Stream.Depth)>Stream.BufferBudget &&
                Stream.BufferBudget<=104L*1024*1024,"Incorrect planting buffer budget.");
            var region=new Stream.Region();
            Check(region.Open(false,Stream.Blocks),"Cannot open survey region.");
            int cursor=0,prior=0;
            for (int repeat=0;repeat<2;repeat++)
                foreach (int group in new[]{400,1200,6500,28000,40000,12500})
                {
                    int batches=0;
                    for (int i=0;i<group;i+=511)
                    {
                        int size=Math.Min(511,group-i);
                        Check(region.Place(ref cursor,size,out int start) && start>=prior && cursor==start+size &&
                            start/Stream.BlockRows==(cursor-1)/Stream.BlockRows,"Crossed a live block boundary.");
                        prior=cursor;
                        batches++;
                    }
                    region.Append(group,batches);
                }
            Check(region.Used==177200 && region.Draws>0 && cursor<=Stream.Limit,"Lost a survey group.");
            cursor=Stream.Limit-3;
            Check(!region.Place(ref cursor,4,out _) && cursor==Stream.Limit-3,"Overwrote the next page.");
            Check(region.Place(ref cursor,3,out _) && cursor==Stream.Limit,"Exact tail refused.");
            Check(!region.Place(ref cursor,int.MaxValue,out _) && !region.Place(ref cursor,1,out _),
                "Wraparound overwrote a full page.");
            cursor=Stream.BlockRows-1;
            Check(region.Place(ref cursor,2,out int next) && next==Stream.BlockRows,"Missing padding.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void RepeatedRangesKeepAllCandidates()
        {
            // The first two full NurseryGreen draws use the same sites at
            // different scales. The third candidate only changes one interior
            // transform. One value per endpoint key loses earlier matches.
            const int full=511, tail=37;
            var mirror=new Matrix4x4[Math.Max(3*full+tail,Stream.MaxDraws)];
            ReadOnlySpan<Matrix4x4> ReadRows(int start,int length) => mirror.AsSpan(start,length);
            var index=new Stream.Locations(ReadRows);
            var mutable=new Matrix4x4[full];
            for (int batch=0;batch<4;batch++)
            {
                int length=batch==3 ? tail : full;
                for (int i=0;i<length;i++)
                {
                    float scale=batch==1 ? 2f : .1f;
                    mutable[i]=new Matrix4x4 { m00=.8f*scale,m11=scale,m22=.9f*scale,m33=1,
                        m03=1+i*.001f,m23=2 };
                }
                if (batch==2) mutable[full/2].m01=.25f;
                var rows=mutable.AsSpan(0,length);
                Check(!index.Find(rows,out _),"A distinct pose range aliased another candidate.");
                rows.CopyTo(mirror.AsSpan(batch*full,length));
                index.Remember(rows,batch*full);
            }
            int repeated=0;
            foreach (int batch in new[]{0,1,3,2})
            {
                int length=batch==3 ? tail : full;
                var rows=mutable.AsSpan(0,length);
                ReadRows(batch*full,length).CopyTo(rows);
                Check(index.Find(rows,out int start) && start==batch*full,
                    "A matching same-position draw was evicted.");
                if (batch!=2) repeated+=length;
                rows[length/2].m10=-1;
                Check(!index.Find(rows,out _),"A new interior was accepted by position.");
            }
            Check(repeated==1059,"The settled field did not reuse every pose.");
            index.Clear();
            Check(!index.Find(ReadRows(0,full),out _),"Stale location survived a frame switch.");

            // Exercise the oldest candidate at the entire page's command bound.
            for (int i=0;i<Stream.MaxDraws;i++)
            {
                mirror[i]=new Matrix4x4 { m00=i+1,m11=1,m22=1,m33=1 };
                index.Remember(ReadRows(i,1),i);
            }
            Check(index.Find(ReadRows(0,1),out int first) && first==0,"Collision chain was truncated.");
            bool rejected=false;
            try { index.Remember(ReadRows(0,1),0); } catch (InvalidOperationException) { rejected=true; }
            Check(rejected,"Location table exceeded the command budget.");
        }

        // 69 groups, with differently sized tiers and two large, moving
        // visible sets. The middle draw of group 65 changes only internally.
        private static int SurveySize(int group,int pass) => group switch {
            <64 => 100, 64 => 512, 65 => 1218, 66 => 28100, 67 => 40000, _ => 10100-pass*73
        };

        private static Matrix4x4 SurveyPose(int group,int pass,int row)
        {
            int camera=group>=66 || group==65 && row==700 ? pass : 0;
            return new Matrix4x4 { m00=1,m11=1,m22=1,m33=1,m03=group,m13=row,m23=camera };
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ThreePresentationsRespectResidentRows()
        {
            var region=new Stream.Region();
            Check(region.Open(false,Stream.PoolBlocks),"Cannot open shared block pool.");
            var before=new Matrix4x4[511];
            var after=new Matrix4x4[511];
            int cursor=0,groups=0;
            for (int pass=0;pass<3;pass++)
                for (int group=0;group<69;group++)
                {
                    int size=SurveySize(group,pass),reused=0,commands=0;
                    for (int first=0;first<size;first+=511)
                    {
                        int length=Math.Min(511,size-first);
                        for (int i=0;i<length;i++)
                        {
                            before[i]=SurveyPose(group,pass-1,first+i);
                            after[i]=SurveyPose(group,pass,first+i);
                        }
                        var oldRange=before.AsSpan(0,length);
                        var nextRange=after.AsSpan(0,length);
                        bool same=Stream.Key(oldRange).Equals(Stream.Key(nextRange)) && Stream.Same(oldRange,nextRange);
                        Check(same==(group<65 || group==65 && first!=511),"Changed interior reused a live draw.");
                        if (pass>0 && same) reused+=length;
                        else Check(region.Place(ref cursor,length,out _),"Three simultaneous visits lost a draw.");
                        commands++;
                    }
                    region.Append(size,commands,reused);
                    groups++;
                }
            Check(groups==207 && region.Presented==258771 && region.Used==243533 &&
                region.Used>Stream.Limit && cursor<=8*Stream.BlockRows,"Incorrect three-pass occupancy.");
            Check(!region.Open(true,Stream.PoolBlocks),"Live page returned storage early.");
            region.Fenced=true;
            Check(!region.Open(false,Stream.PoolBlocks),"Unfinished page returned storage.");
            Check(region.Open(true,0) && !region.Place(ref cursor,1,out _) &&
                !region.Fits(1,1,1),"Empty page borrowed a stale range.");
            Check(region.Open(false,1),"Cannot reopen idle page.");
            region.Append(Stream.BlockRows,65);
            Check(!region.Fits(1,1) && region.Fits(1,1,1) && !region.Fits(1,1,2),
                "A full block must only accept proven repeats.");
            region.Fenced=true;
            region.Append(1,1,1);
            Check(!region.Open(true,1),"Repeated draw reused the previous fence.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ChangedRangesRemainWithinFencedRegions()
        {
            Check(Marshal.SizeOf<Stream.Normals>()==48 && Marshal.SizeOf<Matrix4x4>()==64,"Buffer stride.");
            foreach (int size in new[] { 100,511,512,1000,4000,10000,25000,50000 })
            {
                var span=new Stream.Region();
                Check(span.Open(false,Stream.Blocks) && span.Fits(size,1),"Fresh region denied.");
                int batches=(size+510)/511;
                span.Append(size,batches);
                Check(!span.Open(true,Stream.Blocks),"Age or a stale fence allowed a write.");
                span.Fenced=true;
                Check(!span.Open(false,Stream.Blocks),"Busy fence allowed a write.");
                Check(!span.Fits(Stream.Limit-size+1,1) && !span.Fits(int.MaxValue,int.MaxValue),
                    "Region overflow.");
                Check(span.Open(true,Stream.Blocks) && span.Valid==size && span.Used==0 && span.Draws==0,"Lost high-water mark.");
                var flags=new byte[size];
                for (int round=0;round<4;round++)
                {
                    int expected=0;
                    for (int i=0;i<size;i++)
                    {
                        bool changed=round==0 || round==1 && (i%127==1 || i%127==2 || i==size-1) ||
                            round==2 && i%2==0;
                        flags[i]=(byte)(changed ? 1 : 0);
                        if (changed) expected++;
                    }
                    int cursor=0,actual=0,prior=-1;
                    while (Stream.Next(flags,ref cursor,out int start))
                    {
                        Check(start>prior && cursor>start && cursor<=size,"Overlapping or empty dirty span.");
                        for (int i=start;i<cursor;i++) Check(flags[i]!=0,"Unchanged pose in dirty span.");
                        prior=cursor;
                        actual+=cursor-start;
                    }
                    Check(cursor==size && actual==expected,"Skipped a changed pose.");
                    var writes=new Vector2Int[3];
                    int scheduled=Stream.Plan(flags,writes,out int exact);
                    Check(expected==exact && scheduled<=3,"Fragmented write budget.");
                    if (round==2) Check(scheduled==1 && writes[0].x==0 && writes[0].y==size,
                        "Alternating writes were not bounded.");
                    if (round==3) Check(scheduled==0,"Static poses uploaded.");
                }
            }
            var full=new Stream.Region();
            Check(full.Open(false,Stream.Blocks),"Cannot open command region.");
            full.Append(Stream.MaxDraws,Stream.MaxDraws);
            Check(!full.Fits(1,1),"Command overflow.");
            bool rejected=false;
            try { full.Append(1,1); } catch (ArgumentOutOfRangeException) { rejected=true; }
            Check(rejected,"Over-limit command entered the draw list.");
            var m=new Matrix4x4 { m00=-2,m01=.5f,m11=3,m22=4,m33=1 };
            const int bytes=RidgePlanting.Capacity*Stream.MatrixBytes;
            Check(RidgePlanting.Submissions.FitsTable(RidgePlanting.Capacity,bytes) &&
                !RidgePlanting.Submissions.FitsTable(RidgePlanting.Capacity,bytes-1) &&
                !RidgePlanting.Submissions.FitsTable(RidgePlanting.Capacity+1,bytes) &&
                !RidgePlanting.Submissions.FitsTable(int.MaxValue,int.MaxValue),"Plant buffer overflow.");
            // Two packed 3x4 columns per pose and a zero-filled two-matrix
            // header. The last indexed row must fit the raw buffer exactly.
            const int packed=(2+2*RidgePlanting.Capacity)*12*sizeof(float);
            Check(RidgePlanting.FitsGroup(RidgePlanting.Capacity,packed) &&
                !RidgePlanting.FitsGroup(RidgePlanting.Capacity,packed-1) &&
                !RidgePlanting.FitsGroup(RidgePlanting.Capacity+1,packed) &&
                !RidgePlanting.FitsGroup(0,packed) && !RidgePlanting.FitsGroup(int.MaxValue,long.MaxValue),
                "BRG row arithmetic exceeded the buffer.");
            Check(!Stream.Normals.TryAffine(default,out _),"Degenerate plant pose admitted.");
            var normals=Stream.Normals.Of(m);
            Check(normals.X.x==-12 && normals.X.y==2 && normals.Y.y==8 && normals.Z.z==6,
                "Signed inverse transpose changed.");
        }

        // Only the test reads poses synchronously. The player uses completion
        // signals and never waits synchronously for an outstanding page.
        private static T[] Read<T>(GraphicsBuffer buffer,int offset,int length) where T:struct
        {
            var result=new T[length];
            buffer.GetData(result,0,offset,length);
            return result;
        }

        private static void VerifyPose(Matrix4x4 expected,Matrix4x4 actual,Stream.Normals normals)
        {
            Check(expected.Equals(actual),"A different pose was uploaded.");
            var test=new Vector3(.26f,-.71f,.95f);
            var reference=expected.inverse.transpose.MultiplyVector(test).normalized;
            Vector3 transformed=normals.X*test.x+normals.Y*test.y+normals.Z*test.z;
            Check(Vector3.Dot(reference,transformed.normalized)>.99999f,"Incorrect inverse transpose.");
        }

        private static void VerifySettings(RenderParams expected,RenderParams actual,Mesh mesh)
        {
            Check(actual.material!=expected.material && actual.material.IsKeywordEnabled("CROSSING_PLANT_INDIRECT") &&
                !expected.material.IsKeywordEnabled("CROSSING_PLANT_INDIRECT") &&
                actual.layer==expected.layer && actual.camera==expected.camera &&
                actual.receiveShadows==expected.receiveShadows && actual.shadowCastingMode==expected.shadowCastingMode &&
                actual.lightProbeUsage==expected.lightProbeUsage && actual.worldBounds.Equals(expected.worldBounds) &&
                actual.material.shader==expected.material.shader && actual.material.GetFloat("_Surface")==expected.material.GetFloat("_Surface") &&
                mesh!=null,"Lost material, pass or bounds.");
        }

        // A previous graphics test used to initialize URP implicitly. The
        // isolated fixture needs the same active batcher as the player.
        // Check activation independently of asset settings and device support.
        private static void RequirePlantPipeline()
        {
            bool cold=RenderPipelineManager.currentPipeline==null;
            bool before=GraphicsSettings.useScriptableRenderPipelineBatching;
            bool configured=GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset { useSRPBatcher:true };
            if(cold && configured)
            {
                // No pixels are inspected. This small target only starts URP.
                const int side=64;
                var target=RenderTexture.GetTemporary(side,side,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                try { ValleyCompositeTests.RenderEmptyTarget(target); }
                finally { RenderTexture.ReleaseTemporary(target); }
            }
            bool running=RenderPipelineManager.currentPipeline is UniversalRenderPipeline;
            bool active=GraphicsSettings.useScriptableRenderPipelineBatching;
            var buffer=BatchRendererGroup.BufferTarget;
            Debug.Log($"Plant pipeline device={SystemInfo.graphicsDeviceType} cold={cold} configured={configured} " +
                $"batcherBefore={before} urp={running} batcherActive={active} buffer={buffer}");
            Check(configured && running && active && buffer==BatchBufferTarget.RawBuffer,
                "Plant BRG requires active URP with the configured SRP Batcher and raw buffers.");
        }

        // Inspect the real Metal buffers separately from the visual replay.
        private static void ResidentSites(Material leaves,Transform root)
        {
            RequirePlantPipeline();
            var lens=new GameObject("Plantation camera").AddComponent<Camera>();
            lens.enabled=false;
            lens.transform.SetPositionAndRotation(new Vector3(0,20,-65),Quaternion.Euler(18,0,0));
            lens.fieldOfView=60;
            lens.aspect=1.6f;
            var works=new Material(leaves);
            works.SetFloat("_Surface",2);
            var table=new RidgePlanting.Submissions(works,leaves,true);
            try
            {
                const int limit=RidgePlanting.Capacity;
                void Add(RidgePlanting field,int count,float x,float height=6)
                {
                    var tile=new ValleyMesh();
                    for(int i=0;i<count;i++)
                        tile.AddStand("NurseryGreen",Matrix4x4.TRS(
                            new Vector3(x,0,1+i*.001f),Quaternion.Euler(0,i,0),new Vector3(3,height,4)));
                    field.Add(tile,root);
                }

                int CheckRows(int expected,params RidgePlanting[] fields)
                {
                    table.Begin(lens,false,false);
                    foreach(var field in fields) table.Add(field);
                    var poses=new List<Matrix4x4>();
                    foreach(var field in fields)
                        field.Inspect(lens,QualitySettings.lodBias,(_,_,data,start,n)=>{
                            for(int i=0;i<n;i++) poses.Add(data[start+i]);
                        });
                    Check(poses.Count==expected,"Unexpected visible row count.");
                    int total=0;
                    int drawn=table.InspectTable((transforms,basis,rows)=>{
                        total=transforms.Length;
                        var seen=new HashSet<int>();
                        Check(rows.Length==expected,"Truncated plant row stream.");
                        for(int i=0;i<rows.Length;i++)
                        {
                            int slot=rows[i];
                            Check((uint)slot<total && seen.Add(slot),"Missing or duplicated visible plant.");
                            var pose=poses[i];
                            VerifyPose(pose,transforms[slot],basis[slot]);
                            Matrix4x4 inv=default;
                            Check(Matrix4x4.Inverse3DAffine(pose,ref inv) &&
                                inv.GetRow(0).Equals(basis[slot].X) && inv.GetRow(1).Equals(basis[slot].Y) &&
                                inv.GetRow(2).Equals(basis[slot].Z),"Plant normal differed from affine inverse.");
                        }
                    });
                    Check(drawn==expected,"Expected a resident plant draw.");
                    return total;
                }

                var grove=new RidgePlanting(leaves,8,false);
                var bank=new RidgePlanting(leaves,7,false);
                var casts=new RidgePlanting(leaves,8,true);
                Add(grove,limit+1,1);
                Add(bank,1,3);
                Add(casts,1,4,32);
                void Select()
                {
                    table.Begin(lens,false,false);
                    table.Add(grove);
                    table.Add(bank);
                    table.Add(casts);
                }
                Select();
                var expected=new List<Matrix4x4>();
                grove.Inspect(lens,QualitySettings.lodBias,(_,_,data,start,n)=>{
                    for(int i=0;i<n;i++) expected.Add(data[start+i]);
                });
                Check(expected.Count==limit+1,"Unexpected BRG fixture LOD.");
                var all=Box(-20,20,-20,50);
                table.InspectGroup(all,1u<<8,(data,rows,draws,stored,area)=>{
                    Check(rows.Length==expected.Count && stored==limit+2 && draws==1 &&
                        table.GroupRows==stored,"Missing overflow row, merged layers or admitted caster.");
                    const int words=12,header=2*words;
                    for(int i=0;i<header;i++) Check(data[i]==0,"Nonzero DOTS default.");
                    int inverse=(data.Length+header)/2;
                    for(int i=0;i<rows.Length;i++)
                    {
                        var pose=expected[i];
                        var inv=Matrix4x4.identity;
                        Check(Matrix4x4.Inverse3DAffine(pose,ref inv) && area.Contains(pose.GetColumn(3)),
                            "Degenerate pose or group bounds missed a site.");
                        for(int c=0;c<4;c++)
                        for(int r=0;r<3;r++)
                        {
                            int offset=rows[i]*words+c*3+r;
                            Check(data[header+offset]==pose[r,c] && data[inverse+offset]==inv[r,c],
                                "Published BRG transform differed from the selected pose.");
                        }
                    }
                });
                table.InspectGroup(all,1u<<7,(_,rows,draws,_,_)=>Check(rows.Length==1 && draws==1,
                    "Layer-filtered camera reused another camera's selection."));
                table.InspectGroup(Box(500,600),uint.MaxValue,(_,rows,draws,_,_)=>Check(rows.Length==0 && draws==0,
                    "An excluded camera emitted stale draws."));
                grove.ClearGround(new List<Rect>{new Rect(.9f,.5f,.2f,2)},true);
                Select();
                table.InspectGroup(all,uint.MaxValue,(_,rows,_,stored,_)=>Check(rows.Length==1 &&
                    table.GroupRows==1 && stored==limit+2,"Occupancy left obsolete BRG selections."));
                grove.ClearGround(new List<Rect>(),true);
                Select();
                table.InspectGroup(all,uint.MaxValue,(_,rows,_,stored,_)=>Check(rows.Length==limit+2 && stored==rows.Length,
                    "Restoring occupancy duplicated resident poses."));
                Action? release=null;
                var prior=table.DeferGroupRelease(action=>release=action);
                table.Begin(lens,true,false);
                Check(table.GroupRows==0 && prior.IsValid() && release!=null,
                    "Pressure retained old selections or freed a queued group.");
                table.Begin(lens,false,false);
                table.Add(bank);
                table.InspectGroup(all,uint.MaxValue,(_,rows,_,stored,_)=>Check(stored==1 && rows.Length==1 &&
                    rows[0]==0,"An observer replacement inherited another field's BRG rows."));
                Action? finish=null;
                var current=table.DeferGroupRelease(action=>finish=action);
                release!();
                Check(!prior.IsValid() && current.IsValid() && table.GroupRows==1,
                    "A late BRG completion crossed into the new observer.");
                table.Clear();
                Check(table.GroupRows==0 && current.IsValid() && finish!=null,
                    "A retired field retained BRG draws or released storage too early.");
                finish!();
                Check(!current.IsValid(),"A completed BRG buffer remained live.");

                // Real Metal generations on the existing tiny fixture. A
                // missing completion must block replacement across owners.
                var heldGroups=new List<GraphicsBuffer>();
                var completedGroups=new List<Action>();
                int dispatched=0;
                table.InspectSubmission=(_,_,_,_,count)=>dispatched+=count;
                bank.InspectSubmission=(_,_,_,_,_)=>throw new InvalidOperationException("Unscoped BRG fallback.");
                void OpenGroup()
                {
                    table.Begin(lens,false,false);
                    table.Add(bank);
                    table.InspectGroup(all,uint.MaxValue,(_,rows,_,_,_)=>Check(rows.Length==1,"Lost test plant."));
                }
                try
                {
                    for(int i=0;i<Stream.Depth;i++)
                    {
                        OpenGroup();
                        heldGroups.Add(table.DeferGroupRelease(completedGroups.Add));
                        if(i<Stream.Depth-1) table.Clear();
                    }
                    // DeferGroupRelease already marked the last group in flight.
                    // Retire its owner, then exercise normal scoped submission
                    // while every queued buffer is still waiting for completion.
                    Check(!table.Deferred && table.GroupRows==1,"Third generation failed before the camera cut.");
                    table.Clear();
                    table.Begin(lens,false,false);
                    table.Add(bank);
                    table.Submit();
                    Check(table.Deferred && RidgePlanting.StorageBlocked && completedGroups.Count==Stream.Depth && heldGroups.TrueForAll(b=>b.IsValid()) &&
                        table.GroupRows==0 && table.DirectRows.Count==0,"BRG backpressure crossed a queued observer.");
                    table.Begin(lens,true,false);
                    table.Add(bank);
                    table.Submit();
                    Check(table.Deferred && table.GroupRows==0 && dispatched==0,
                        "Pressure bypassed a refused same-frame submission.");
                }
                finally
                {
                    table.Clear();
                    foreach(var done in completedGroups) done();
                }
                Check(!RidgePlanting.StorageBlocked && heldGroups.TrueForAll(b=>!b.IsValid()),"A delayed BRG release failed.");
                table.Begin(lens,false,false);
                table.Add(bank);
                table.Submit();
                Check(!table.Deferred && dispatched==1,"Completed observer failed to resume bounded dispatch.");
                table.Clear();
                table.InspectSubmission=null;
                bank.InspectSubmission=null;
                OpenGroup();
                Check(!table.Deferred && table.GroupRows==1,"An unchanged camera reused retired BRG flags.");
                table.Clear();
                var first=new RidgePlanting(leaves,8,false);
                var next=new RidgePlanting(leaves,8,false);
                var last=new RidgePlanting(leaves,8,false);
                Add(first,limit-1,1);
                Add(next,1,2);
                Add(last,1,3);
                Check(CheckRows(limit+1,first,next,last)==limit+1,"Last site missing.");
                Check(table.SelectionWrites==limit+1,"First plant upload missed a row.");
                lens.transform.position+=Vector3.right*.001f;
                CheckRows(limit+1,first,next,last);
                Check(table.SelectionWrites==0,"Unchanged plant rows were uploaded on a pan.");
                next.ClearGround(new List<Rect>{new Rect(1.9f,.5f,.2f,1)},true);
                CheckRows(limit,first,next,last);
                Check(table.SelectionWrites==1,"Hiding one plant rewrote the unchanged prefix.");
                next.ClearGround(new List<Rect>(),true);
                CheckRows(limit+1,first,next,last);
                CheckRows(limit+1,first,last,next);
                CheckRows(limit,first,last);
                CheckRows(limit,first,next);
                Add(first,1,1);
                CheckRows(limit+1,first,next);
                table.Begin(lens,true,false);
                Check(table.Retained==0,"Plant resources survived pressure.");
                CheckRows(limit+1,first,next);
                table.Clear();
                Check(table.Retained==0,"Plant resources survived a cut.");
                CheckRows(1,last);
                works.SetFloat("_BronzeFinish",2);
                table.Begin(lens,false,false);
                table.Add(last);
                Check(table.InspectTable((_,_,_)=>throw new InvalidOperationException("Invalid shader admitted."))==0,
                    "Material change lost its direct fallback.");
                works.SetFloat("_BronzeFinish",0);
                CheckRows(1,last);
                table.Clear();
                int attempts=0;
                GraphicsBuffer? partial=null;
                table.Allocation=(count,stride)=>{
                    if(++attempts==2) throw new OutOfMemoryException("Injected normal buffer failure.");
                    return partial=new GraphicsBuffer(GraphicsBuffer.Target.Structured,count,stride);
                };
                for(int pan=0;pan<2;pan++)
                {
                    lens.transform.position+=Vector3.right*.001f;
                    table.Begin(lens,false,false);
                    table.Add(first);
                    table.Add(last);
                    Check(table.InspectTable((_,_,_)=>throw new InvalidOperationException("Partial table admitted."))==0 &&
                        table.DirectRows.Count==limit+1 && attempts==2 && partial!=null && !partial.IsValid(),
                        "Allocation failure leaked buffers, lost rows or retried during a pan.");
                    for(int i=0;i<=limit;i++)
                        Check(table.DirectRows.Array![i].m03==(i<limit ? 1 : 3),"Fallback plant order changed.");
                }
                table.Allocation=null;
                table.Begin(lens,true,false);
                CheckRows(1,last);
                CheckRows(1,last);
                Check(table.SelectionWrites==0,"A repeated lens reported a previous upload.");
                table.Clear();
                var generations=new List<GraphicsBuffer>();
                table.Allocation=(count,stride)=>{
                    var buffer=new GraphicsBuffer(GraphicsBuffer.Target.Structured,count,stride);
                    generations.Add(buffer);
                    return buffer;
                };
                var releases=new List<Action?>();
                void Complete(int slot)
                {
                    var done=releases[slot];
                    releases[slot]=null;
                    done?.Invoke();
                }
                try
                {
                    CheckRows(1,next);
                    table.DeferResidentRelease(releases.Add);
                    CheckRows(1,last);
                    Check(releases.Count==1 && generations.Count==6 && generations.TrueForAll(b=>b.IsValid()),
                        "Equal-size viewer replacement reused or freed queued storage.");
                    table.DeferResidentRelease(releases.Add);
                    table.Begin(lens,true,false);
                    Check(releases.Count==2 && table.Retained==0 && generations.TrueForAll(b=>b.IsValid()),
                        "Pressure freed a queued table or retained its selection.");
                    CheckRows(1,next);
                    table.DeferResidentRelease(releases.Add);
                    ExpectStorageRefusal(()=>CheckRows(1,last));
                    // A new owner cannot evade a stalled device by using the
                    // unsupported renderer path or by opening a public cube.
                    var alternate=new RidgePlanting.Submissions(works,leaves,false);
                    alternate.Begin(lens,false,false);
                    alternate.Add(last);
                    alternate.Submit();
                    table.Begin(lens,false,true);
                    Check(alternate.Deferred && table.Deferred && RidgePlanting.StorageBlocked &&
                        releases.Count==Stream.Depth && generations.Count==3*Stream.Depth &&
                        generations.TrueForAll(b=>b.IsValid()) && table.DirectRows.Count==0,
                        "A fourth generation allocated, bypassed the guard or freed queued storage.");
                    Complete(1);
                    CheckRows(1,last);
                    Complete(0);
                    Complete(2);
                    for(int i=0;i<generations.Count;i++)
                        Check(generations[i].IsValid()==(i>=3*Stream.Depth),"A late callback crossed into the replacement table.");
                    CheckRows(1,last);
                }
                finally
                {
                    table.Clear();
                    for(int i=0;i<releases.Count;i++) Complete(i);
                }
                Check(generations.TrueForAll(b=>!b.IsValid()),"A submitted or idle table survived disposal.");
                Debug.Log("Resident plant slots, partial writes, allocation fallback, substitutions, cuts and pressure passed.");
            }
            finally
            {
                table.Clear();
                UnityEngine.Object.DestroyImmediate(lens.gameObject);
                UnityEngine.Object.DestroyImmediate(works);
            }
        }

        private static void VerifyField(Stream stream,Material surface,Transform root)
        {
            var field=new RidgePlanting(surface,8);
            var tile=new ValleyMesh();
            // The short roots are well inside or outside the horizontal
            // cuts, with the submerged row visible only in reflection.
            // Keep both tall caster sets even when outside both lenses.
            var roots=new List<(Matrix4x4 pose,bool casts)>();
            void Add(float x,float y,float size,bool casts=false)
            {
                var pose=Matrix4x4.TRS(new Vector3(x,y,2),Quaternion.Euler(0,17,0),
                    new Vector3(size*.8f,size,size*.9f));
                tile.AddStand("NurseryGreen",pose);
                roots.Add((pose,casts));
            }
            for (int i=0;i<513;i++) { Add(1+i*.001f,0,.1f); Add(1+i*.001f,0,2,true); }
            for (int i=0;i<32;i++) { Add(70+i*.01f,0,.1f); Add(3+i*.01f,2*ValleyFall.Water,.1f); }
            Add(45,0,5,true);
            field.Add(tile,root);
            int tick=0;
            var clearing=new Rect(.5f,1,2,2);
            bool occupied=false;
            void Capture(float left,float right,int expected,bool finish=true)
            {
                var required=new Dictionary<Matrix4x4,bool>();
                foreach(var (pose,casts) in roots)
                    if((casts || pose.m03>=left && pose.m03<=right) &&
                        !(occupied && clearing.Contains(new Vector2(pose.m03,pose.m23))))
                        required.Add(pose,casts);
                Check(required.Count==expected,$"Field fixture [{left},{right}] expected {expected}, planned {required.Count}.");
                Matrix4x4[]? source=null;
                var views=new List<(RenderParams settings,Mesh mesh,int start,int count)>();
                int size=0;
                field.Inspect(new Vector3(0,0,-8),1,Box(left,right),(settings,mesh,poses,start,count)=>{
                    for(int i=start;i<start+count;i++)
                    {
                        var pose=poses[i];
                        Check(required.TryGetValue(pose,out bool casts) && required.Remove(pose) &&
                            settings.shadowCastingMode==(casts ? ShadowCastingMode.On : ShadowCastingMode.Off),
                            $"Unexpected, duplicate or mistiered plant at {pose.GetColumn(3)} in [{left},{right}] tick {tick}.");
                    }
                    source=poses;
                    views.Add((settings,mesh,start,count));
                    size+=count;
                });
                Check(size==expected && source!=null && required.Count==0,
                    $"Field [{left},{right}] tick {tick} expected {expected} rows, saw {size}, missing {required.Count}.");
                Check(stream.Begin(tick,size,views.Count),"Acquisition failed.");
                foreach (var v in views) stream.Add(v.settings,v.mesh,v.start,v.count);
                int index=0;
                stream.Inspect=(settings,mesh,poses,normals,args,command,start)=>{
                    var batch=views[index++];
                    Check(batch.mesh==mesh && settings.matProps.GetInteger("_PlantFirst")==start,"Reordered visible set.");
                    VerifySettings(batch.settings,settings,mesh);
                    var cmd=Read<GraphicsBuffer.IndirectDrawIndexedArgs>(args,command,1)[0];
                    Check(cmd.instanceCount==batch.count && cmd.startInstance==0 &&
                        cmd.indexCountPerInstance==mesh.GetIndexCount(0) && cmd.startIndex==mesh.GetIndexStart(0) &&
                        cmd.baseVertexIndex==mesh.GetBaseVertex(0),"Wrong indirect command.");
                    var actual=Read<Matrix4x4>(poses,start,batch.count);
                    var bases=Read<Stream.Normals>(normals,start,batch.count);
                    for (int i=0;i<batch.count;i++) VerifyPose(source![batch.start+i],actual[i],bases[i]);
                };
                Check(stream.Submit(source!) && index==views.Count,"Missing indirect draw.");
                if (finish) { stream.CompleteInspection(); tick++; }
            }
            // Inspect is a viewer even on its first frame. Keep the full
            // population through a real wide view in the same upload page.
            Capture(0,5,1059,false);
            Capture(0,80,1091,false);
            Capture(0,5,1059,false); // AfterPosition includes mirror-only sites.
            long reused=stream.Reused, uploaded=stream.Uploaded, draws=stream.Draws;
            Capture(0,5,1059); // First settled render, still in the same frame.
            Check(stream.Reused-reused==1059 && stream.Uploaded==uploaded && stream.Draws>draws,
                $"Repeated field expected 1059 reused rows, got {stream.Reused-reused}, " +
                $"{stream.Uploaded-uploaded} uploaded and {stream.Draws-draws} submitted draws.");
            Capture(60,80,546);
            Capture(0,5,1059);
            field.ClearGround(new List<Rect>{clearing});
            occupied=true;
            Capture(0,5,33);
            field.ClearOccupied();
            occupied=false;
            Capture(0,5,1059);
        }

        private static void VerifyBoundedWrites(Stream stream,Material surface,Mesh mesh,bool compute)
        {
            // Exceed the disjoint-run metadata by exactly one run. The full
            // upload must also regenerate every unchanged normal from scratch.
            const int runs=Stream.ExtraRanges+2;
            var poses=new Matrix4x4[runs*2];
            for(int i=0;i<poses.Length;i++) poses[i]=Matrix4x4.Translate(Vector3.right*i);
            int draws=(poses.Length+RidgePlanting.Capacity-1)/RidgePlanting.Capacity;
            for(int pass=0;pass<3;pass++)
            {
                if(pass==1)
                    for(int i=0;i<poses.Length;i+=2) poses[i].m00=2;
                long before=stream.Changed,uploaded=stream.Uploaded,forced=stream.FullTransfers;
                long bytes=stream.PayloadBytes,commands=stream.CommandWrites;
                Check(stream.Begin(pass*Stream.Depth,poses.Length,draws),"Failed to reuse a completed page.");
                for(int i=0;i<poses.Length;i+=RidgePlanting.Capacity)
                    stream.Add(new RenderParams(surface),mesh,i,Math.Min(RidgePlanting.Capacity,poses.Length-i));
                stream.Inspect=(_,_,transforms,basis,_,command,_)=>{
                    if(command!=0) return;
                    var actual=Read<Matrix4x4>(transforms,0,poses.Length);
                    var normals=Read<Stream.Normals>(basis,0,poses.Length);
                    for(int i=0;i<poses.Length;i++) VerifyPose(poses[i],actual[i],normals[i]);
                };
                Check(stream.Submit(poses),"Fragmented pose update failed.");
                int writes=pass==2 ? 0 : poses.Length;
                Check(stream.Changed-before==(pass==1 ? runs : writes) && stream.Uploaded-uploaded==writes &&
                    stream.FullTransfers-forced==(pass==1 ? 1 : 0),"Dirty and full ranges were conflated.");
                Check(stream.CommandWrites-commands==1 && stream.PayloadBytes-bytes==
                    writes*(Stream.MatrixBytes+(compute ? 0 : Stream.NormalBytes))+
                    draws*GraphicsBuffer.IndirectDrawIndexedArgs.size,"Incorrect plant payload accounting.");
                stream.CompleteInspection();
            }
        }

        private static void VerifyFinalSignal()
        {
            // Use a real successful camera marker before the final one fails.
            // That earlier marker must never authorize release by itself.
            var source=new GraphicsBuffer(GraphicsBuffer.Target.Structured,1,sizeof(uint));
            try
            {
                source.SetData(new uint[]{1});
                if(SystemInfo.supportsAsyncGPUReadback)
                {
                    int callbacks=0;
                    var owned=new Stream.Readback(result=>{
                        Check(result.done && !result.hasError && result.GetData<uint>()[0]==1,
                            "An owned readback completed without the expected data.");
                        callbacks++;
                    });
                    owned.Request(source,sizeof(uint));
                    owned.Request(source,sizeof(uint));
                    owned.Finish();
                    owned.Finish();
                    Check(callbacks==2,"A two-camera drain lost or repeated a callback.");
                }
                int released=0,issues=0,errors=0;
                var generation=new Stream.Consumption(_=>{},()=>errors++);
                Check(generation.Seal(source),"Could not issue the first camera marker.");
                generation.FinishProbe(source);
                Action? advanced=null;
                generation.InspectNextFrame=continuation=>advanced=continuation;
                Action<bool>? recovery=null;
                generation.InspectFinal=complete=>{
                    if(++issues==1) throw new InvalidOperationException("Rejected final GPU marker.");
                    recovery=complete;
                };
                generation.Retire(source,true,()=>released++);
                Check(advanced!=null && issues==0 && released==0 && !generation.Complete,
                    "A same-frame retirement trusted a marker before the last explicit camera.");
                advanced!();
                Check(issues==2 && errors==1 && recovery!=null && generation.Retired &&
                    !generation.Complete && released==0 && source.IsValid(),
                    "An earlier successful camera retired a failed final submission.");
                recovery!(false);
                generation.Retire(source,false,()=>released++);
                Check(released==1 && !generation.Complete,"The successful recovery did not retire exactly once.");

                // A failed callback and a rejected retry leave the generation
                // quarantined, even after its last unrelated observer finishes.
                var held=new Stream.Consumption(_=>{},()=>errors++);
                var storage=new Stream.StorageBudget("failed proof");
                var charge=storage.Reserve(sizeof(uint),sizeof(uint));
                var older=held.Hold();
                held.InspectFinal=complete=>complete(true);
                held.Retire(source,false,()=>{ charge.Dispose(); released++; });
                older(false);
                Check(released==1 && errors==3 && held.Pending==0 && held.Retired && !held.Complete,
                    "A failed recovery released GPU storage without proof.");
                ExpectStorageRefusal(()=>storage.Reserve(sizeof(uint),sizeof(uint)));
                held.FinishInspection();
                Check(released==2 && !held.Complete && storage.Bytes==0 && storage.Count==0,
                    "A scoped final read did not release the quarantined generation.");
                int disposalAttempts=0;
                var broken=new Stream.Consumption();
                broken.InspectFinal=done=>done(false);
                broken.Retire(source,false,()=>{
                    if(++disposalAttempts==1) throw new InvalidOperationException("Injected confirmed retirement failure.");
                });
                Check(Stream.Cleanup.Blocked && disposalAttempts==1,"A confirmed disposer was forgotten.");
                Stream.Cleanup.Retry();
                Check(!Stream.Cleanup.Blocked && disposalAttempts==2,"Failed retirement did not retain its release handle.");

                var poll=new Stream.Consumption(_=>{},()=>errors++);
                poll.InspectFencePassed=()=>false;
                Check(!poll.Complete && !poll.Retired,"An unsignalled fence released the page.");
                poll.InspectFencePassed=()=>true;
                Check(poll.Complete,"A completed fence was ignored.");
                poll.InspectFencePassed=()=>throw new InvalidOperationException("Lost graphics fence.");
                Check(!poll.Complete && poll.Retired && errors==4,"Fence failure escaped quarantine.");
                poll.InspectFencePassed=()=>true;
                Check(!poll.Complete && errors==4,"A faulted fence was polled again.");
                poll.InspectFinal=done=>done(false);
                poll.Retire(source,false,()=>released++);
                Check(released==3,"A fresh proof could not release a failed fence.");
            }
            finally { source.Dispose(); }
        }

        private static void VerifyRetirement(Material surface,Mesh mesh)
        {
            using var stream=new Stream(Stream.Preparation.Indirect,false);
            var identity=stream.Identity;
            var resources=new List<(GraphicsBuffer poses,GraphicsBuffer basis,GraphicsBuffer args,Material variant)>();
            bool Live(int index)
            {
                var item=resources[index];
                bool valid=item.poses.IsValid();
                Check(valid==item.basis.IsValid() && valid==item.args.IsValid() && valid==(item.variant!=null),
                    "The page released only part of its draw resources.");
                return valid;
            }
            void Issue(int frame)
            {
                Check(stream.Begin(frame,1,1),"Could not acquire an independent page.");
                stream.Add(new RenderParams(surface),mesh,0,1);
                stream.Inspect=(settings,_,poses,basis,args,_,_)=>{
                    VerifyPose(Matrix4x4.identity,Read<Matrix4x4>(poses,0,1)[0],Read<Stream.Normals>(basis,0,1)[0]);
                    resources.Add((poses,basis,args,settings.material));
                };
                Check(stream.Submit(new[]{Matrix4x4.identity}),"Missing inspected draw.");
                stream.CompleteInspection();
            }
            Issue(0);
            var first=stream.DeferReadback();
            var last=stream.DeferReadback();
            Check(!stream.Begin(Stream.Depth,1,1) && stream.Refused(Stream.Refusal.InFlight)==1,
                "Frame age granted access to an unresolved page.");
            stream.Reclaim();
            Check(stream.LeasedBlocks==1 && Live(0) && !stream.Begin(Stream.Depth,1,1),
                "Pressure returned a live block or command page to the pool.");
            Issue(1);
            var other=stream.DeferReadback();
            Check(stream.Reused==0 && stream.LeasedBlocks==2 && Live(0) && Live(1),
                "The new generation borrowed a retiring range.");
            stream.Dispose();
            first(true);
            other(false);
            Check(Live(0) && !Live(1) && stream.LeasedBlocks==1 && (identity==null || identity.IsValid()),
                "A failed or out-of-order callback released the other camera's resources.");
            last(false);
            Check(!Live(0) && stream.LeasedBlocks==0 && (identity==null || !identity.IsValid()),
                "The final callback leaked the old lease or shared identity.");
        }

        private static void VerifyScale(Stream stream,Material surface,Mesh mesh)
        {
            int tick=0;
            var settings=new RenderParams(surface) { worldBounds=new Bounds(Vector3.zero,Vector3.one*2000),
                layer=8,shadowCastingMode=ShadowCastingMode.On,receiveShadows=true,lightProbeUsage=LightProbeUsage.Off };
            var poses=new Matrix4x4[3*Stream.BlockRows];
            for (int i=0;i<poses.Length;i++)
            {
                var pose=Matrix4x4.TRS(new Vector3(i%251,0,i/251),Quaternion.Euler(0,i%350,0),
                    new Vector3(i%9==0 ? -1.3f : 1.3f,.7f,.9f));
                pose.m01+=.15f;
                poses[i]=pose;
            }
            foreach (int n in new[]{100,1000,4000,10000,25000,50000,poses.Length})
            {
                int draws=(n+510)/511;
                for (int round=0;round<=Stream.Depth+1;round++)
                {
                    if (round==Stream.Depth+1)
                    {
                        poses[0].m03+=.125f;
                        poses[n/2].m03+=.125f;
                        poses[n-1].m03+=.125f;
                    }
                    long before=stream.Changed, transferred=stream.Uploaded;
                    Check(stream.Begin(tick,n,draws),"Unusable ring page.");
                    for (int first=0;first<n;first+=511) stream.Add(settings,mesh,first,Math.Min(511,n-first));
                    int observed=0;
                    GraphicsBuffer? previous=null;
                    GraphicsBuffer.IndirectDrawIndexedArgs[] commands=Array.Empty<GraphicsBuffer.IndirectDrawIndexedArgs>();
                    Matrix4x4[] stored=Array.Empty<Matrix4x4>();
                    Stream.Normals[] bases=Array.Empty<Stream.Normals>();
                    stream.Inspect=(actual,hull,buffer,normal,args,command,start)=>{
                        VerifySettings(settings,actual,hull);
                        Check(actual.matProps.GetInteger("_PlantFirst")==start,"Wrong pose base.");
                        if (command==0) commands=Read<GraphicsBuffer.IndirectDrawIndexedArgs>(args,0,draws);
                        if (previous!=buffer)
                        {
                            Check(start==0,"New block begins at the wrong offset.");
                            previous=buffer;
                            int available=Math.Min(n-observed,Stream.BlockRows);
                            stored=Read<Matrix4x4>(buffer,0,available);
                            bases=Read<Stream.Normals>(normal,0,available);
                        }
                        int length=(int)commands[command].instanceCount;
                        for (int i=0;i<length;i++) VerifyPose(poses[observed+i],stored[start+i],bases[start+i]);
                        observed+=length;
                    };
                    Check(stream.Submit(poses) && observed==n,"Staged population mismatch.");
                    if (round==Stream.Depth) Check(stream.Changed==before && stream.Uploaded==transferred,
                        "Unchanged slice uploaded twice.");
                    if (round==Stream.Depth+1) Check(stream.Changed-before==3 && stream.Uploaded-transferred==3,
                        "Sparse changes were not isolated.");
                    stream.CompleteInspection();
                    tick++;
                }
            }
            Check(!stream.Begin(tick,Stream.Limit+1,1) && stream.Refused(Stream.Refusal.Rows)==1,
                "Accepted out-of-budget population.");
            Check(!stream.Begin(tick,Stream.MaxDraws+1,Stream.MaxDraws+1) && stream.Refused(Stream.Refusal.Commands)==1,
                "Unclassified command overflow.");
        }

        private static void SurveyFrame(Stream stream,Material surface,Mesh mesh)
        {
            var works=new Material(surface);
            works.SetFloat("_Surface",2);
            try
            {
                int fallbacks=stream.Fallbacks;
                long reused=stream.Reused, presented=stream.Poses;
                var storage=new Matrix4x4[40000];
                var expected=new List<(GraphicsBuffer poses,GraphicsBuffer basis,int row,int count,int group,int pass,int first)>();
                int commands=0;
                for (int pass=0;pass<3;pass++)
                    for (int group=0;group<69;group++)
                    {
                        int size=SurveySize(group,pass);
                        for (int i=0;i<size;i++) storage[i]=SurveyPose(group,pass,i);
                        Check(stream.Begin(200,size,(size+510)/511),"Survey group refused.");
                        for (int i=0;i<size;i+=511)
                        {
                            var paint=(i/511+pass)%2==0 ? surface : works;
                            stream.Add(new RenderParams(paint),mesh,i,Math.Min(511,size-i));
                        }
                        int seen=0;
                        stream.Inspect=(settings,hull,buffer,basis,args,command,start)=>{
                            var paint=(seen/511+pass)%2==0 ? surface : works;
                            Check(command==commands++ && settings.material.GetFloat("_Surface")==paint.GetFloat("_Surface"),
                                "Lost mixed-material order.");
                            int count=Math.Min(511,size-seen);
                            expected.Add((buffer,basis,start,count,group,pass,seen));
                            seen+=count;
                        };
                        Check(stream.Submit(storage) && seen==size,"Dropped a mixed group.");
                    }
                // The same input array was overwritten 207 times. Read the
                // original GPU ranges only after the final camera submission.
                var blocks=new HashSet<GraphicsBuffer>();
                GraphicsBuffer? previous=null;
                var poses=Array.Empty<Matrix4x4>();
                var bases=Array.Empty<Stream.Normals>();
                foreach (var draw in expected)
                {
                    if (previous!=draw.poses)
                    {
                        previous=draw.poses;
                        blocks.Add(previous);
                        poses=Read<Matrix4x4>(previous,0,Stream.BlockRows);
                        bases=Read<Stream.Normals>(draw.basis,0,Stream.BlockRows);
                    }
                    for (int i=0;i<draw.count;i++)
                    {
                        var pose=SurveyPose(draw.group,draw.pass,draw.first+i);
                        VerifyPose(pose,poses[draw.row+i],bases[draw.row+i]);
                    }
                }
                Check(stream.Fallbacks==fallbacks && stream.Poses-presented==258771 &&
                    stream.Reused-reused==15238 && blocks.Count==8,"Wrong three-pass residency or fallback.");
                stream.CompleteInspection();
            }
            finally { UnityEngine.Object.DestroyImmediate(works); }
        }

        private static void SharedFrame(Stream stream,Material surface,Mesh mesh)
        {
            var settings=new RenderParams(surface) { worldBounds=new Bounds(Vector3.zero,Vector3.one*12) };
            var a=Matrix4x4.Translate(new Vector3(-2,1,0));
            var b=Matrix4x4.Translate(new Vector3(2,1,0));
            var first=new[]{a,b};
            var second=new[]{b,a,b};
            var unsupported=settings;
            unsupported.matProps=new MaterialPropertyBlock();
            long before=stream.Draws;
            Check(stream.Begin(100,2,1),"Cannot open shared frame.");
            stream.Add(unsupported,mesh,0,2);
            Check(!stream.Submit(first) && stream.Draws==before && stream.Refused(Stream.Refusal.Properties)==1,
                "Lost caller override or partial draw.");
            int inspected=0;
            stream.Inspect=(actual,hull,buffer,normal,args,command,start)=>{
                Check(start==(inspected==0 ? 0 : 2) && command==inspected++,"Overlapping commands.");
                if (start!=2) return;
                var poses=Read<Matrix4x4>(buffer,0,5);
                var bases=Read<Stream.Normals>(normal,0,5);
                var commands=Read<GraphicsBuffer.IndirectDrawIndexedArgs>(args,0,2);
                Check(commands[0].instanceCount==2 && commands[1].instanceCount==3,"Overwritten command.");
                for (int i=0;i<5;i++) VerifyPose(i<2 ? first[i] : second[i-2],poses[i],bases[i]);
            };
            foreach (var block in new[]{first,second})
            {
                Check(stream.Begin(100,block.Length,1),"Second planting was refused.");
                stream.Add(settings,mesh,0,block.Length);
                Check(stream.Submit(block),"Lost shared-frame planting.");
            }
            Check(inspected==2,"Missing shared command.");
            stream.CompleteInspection();
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
        [NUnit.Framework.Explicit("Requires the diagnostic ValleySurface variants and a graphics device.")]
#endif
        public void SubmittedBuffersMatchAuthorizedPlantings()
        {
            Check(SystemInfo.supportsComputeShaders && SystemInfo.supportsIndirectArgumentsBuffer &&
                Stream.DeviceCompletion!=Stream.Completion.Unsupported && SystemInfo.graphicsShaderLevel>=45,
                "Requires graphics-enabled offscreen Metal or equivalent.");
            CheckViewCommands();
            Stream.ProbePageCompletion();
            VerifyFinalSignal();
            var root=new GameObject("Plant upload diagnostics");
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface")) { enableInstancing=true };
            try
            {
                surface.SetFloat("_Surface",3);
                ResidentSites(surface,root.transform);
                Check(!UnityEditor.ShaderUtil.ShaderHasError(surface.shader),"ValleySurface shader errors.");
                var mesh=RidgeKit.RequirePrefab("NurseryGreen").GetComponent<LODGroup>().GetLODs()[0].renderers[0]
                    .GetComponent<MeshFilter>().sharedMesh;
                VerifyRetirement(surface,mesh);
                foreach (var mode in new[]{Stream.Preparation.Indirect,Stream.Preparation.Jobs,Stream.Preparation.Compute})
                    foreach (bool mapped in new[]{false,true})
                    {
                        using (var field=new Stream(mode,mapped)) VerifyField(field,surface,root.transform);
                        using var stream=new Stream(mode,mapped);
                        VerifyBoundedWrites(stream,surface,mesh,mode==Stream.Preparation.Compute);
                        VerifyScale(stream,surface,mesh);
                        SharedFrame(stream,surface,mesh);
                        SurveyFrame(stream,surface,mesh);
                        stream.Dispose();
                        bool rejected=false;
                        try { stream.Begin(0,1,1); } catch (ObjectDisposedException) { rejected=true; }
                        Check(rejected,"Reused disposed GPU resources.");
                    }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(surface);
            }
        }

        public static void Run()
        {
            var tests=new RidgePlantSubmissionTests();
            tests.CompletionRequiresTheDeviceCapabilities();
            tests.SurveyBlocksRetainCompleteDraws();
            tests.RepeatedRangesKeepAllCandidates();
            tests.ThreePresentationsRespectResidentRows();
            tests.ChangedRangesRemainWithinFencedRegions();
            tests.FourSplitsRetainTheCasterUnion();
            tests.SubmittedBuffersMatchAuthorizedPlantings();
            Debug.Log("Plant submission diagnostics passed.");
        }
    }
}
