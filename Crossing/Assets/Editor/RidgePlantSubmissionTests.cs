#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Stream=Crossing.RidgePlantSubmission;

namespace Crossing.Editor
{
    public sealed class RidgePlantSubmissionTests
    {
        private static void Check(bool pass,string issue)
        {
            if (!pass) throw new InvalidOperationException(issue);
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
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SurveyBlocksRetainCompleteDraws()
        {
            Check(Stream.Compatible(3,0) && Stream.Compatible(2,0) && !Stream.Compatible(2,2) &&
                !Stream.Compatible(1,0),"Plant works and winding material contract.");
            Check(Stream.BufferBytes(Stream.Depth*Stream.Blocks,Stream.Depth)<=104L*1024*1024,
                "Planting buffer budget exceeded.");
            var region=new Stream.Region();
            int cursor=0,prior=0;
            for (int repeat=0;repeat<2;repeat++)
                foreach (int group in new[]{400,1200,6500,28000,40000,12500})
                {
                    int batches=0;
                    for (int i=0;i<group;i+=511)
                    {
                        int size=Math.Min(511,group-i);
                        Check(Stream.Place(ref cursor,size,out int start) && start>=prior && cursor==start+size &&
                            start/Stream.BlockRows==(cursor-1)/Stream.BlockRows,"Crossed a live block boundary.");
                        prior=cursor;
                        batches++;
                    }
                    region.Append(group,batches);
                }
            Check(region.Used==177200 && region.Draws>0 && cursor<=Stream.Limit,"Lost a survey group.");
            cursor=Stream.Limit-3;
            Check(!Stream.Place(ref cursor,4,out _) && cursor==Stream.Limit-3,"Overwrote the next page.");
            Check(Stream.Place(ref cursor,3,out _) && cursor==Stream.Limit,"Exact tail refused.");
            Check(!Stream.Place(ref cursor,int.MaxValue,out _) && !Stream.Place(ref cursor,1,out _),
                "Wraparound overwrote a full page.");
            cursor=Stream.BlockRows-1;
            Check(Stream.Place(ref cursor,2,out int next) && next==Stream.BlockRows,"Missing padding.");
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
                Check(span.Open(false) && span.Fits(size,1),"Fresh region denied.");
                int batches=(size+510)/511;
                span.Append(size,batches);
                Check(!span.Open(true),"Age or a stale fence allowed a write.");
                span.Fenced=true;
                Check(!span.Open(false),"Busy fence allowed a write.");
                Check(!span.Fits(Stream.Limit-size+1,1) && !span.Fits(int.MaxValue,int.MaxValue),
                    "Region overflow.");
                Check(span.Open(true) && span.Valid==size && span.Used==0 && span.Draws==0,"Lost high-water mark.");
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
            full.Append(Stream.MaxDraws,Stream.MaxDraws);
            Check(!full.Fits(1,1),"Command overflow.");
            bool rejected=false;
            try { full.Append(1,1); } catch (ArgumentOutOfRangeException) { rejected=true; }
            Check(rejected,"Over-limit command entered the draw list.");
            var m=new Matrix4x4 { m00=-2,m01=.5f,m11=3,m22=4,m33=1 };
            var normals=Stream.Normals.Of(m);
            Check(normals.X.x==-12 && normals.X.y==2 && normals.Y.y==8 && normals.Z.z==6,
                "Signed inverse transpose changed.");
        }

        // Only the test reads GPU data synchronously. The measured player
        // does not request a readback or block on an outstanding page.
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

        private static void VerifyField(Stream stream,Material surface,Transform root)
        {
            var field=new RidgePlanting(surface,8);
            var tile=new ValleyMesh();
            void Add(float x,float y,float size) => tile.AddStand("NurseryGreen",Matrix4x4.TRS(
                new Vector3(x,y,2),Quaternion.Euler(0,17,0),new Vector3(size*.8f,size,size*.9f)));
            for (int i=0;i<513;i++) { Add(1+i*.001f,0,.1f); Add(1+i*.001f,0,2); }
            for (int i=0;i<32;i++) { Add(70+i*.01f,0,.1f); Add(3+i*.01f,2*ValleyFall.Water,.1f); }
            Add(45,0,5);
            field.Add(tile,root);
            int tick=0;
            void Capture(float left,float right,int expected)
            {
                Matrix4x4[]? source=null;
                var views=new List<(RenderParams settings,Mesh mesh,int start,int count)>();
                int size=0;
                field.Inspect(new Vector3(0,0,-8),1,Box(left,right),(settings,mesh,poses,start,count)=>{
                    source=poses;
                    views.Add((settings,mesh,start,count));
                    size+=count;
                });
                Check(size==expected && source!=null,"Unexpected reference visible set.");
                Check(stream.Begin(tick,size,views.Count),"Acquisition failed.");
                foreach (var v in views) stream.Add(v.settings,v.mesh,v.start,v.count);
                int index=0;
                stream.Inspect=(settings,mesh,poses,normals,args,command,start)=>{
                    var batch=views[index++];
                    Check(batch.mesh==mesh && start==batch.start,"Reordered visible set.");
                    VerifySettings(batch.settings,settings,mesh);
                    var cmd=Read<GraphicsBuffer.IndirectDrawIndexedArgs>(args,command,1)[0];
                    Check(cmd.instanceCount==batch.count && cmd.startInstance==0 &&
                        cmd.indexCountPerInstance==mesh.GetIndexCount(0) && cmd.startIndex==mesh.GetIndexStart(0) &&
                        cmd.baseVertexIndex==mesh.GetBaseVertex(0),"Wrong indirect command.");
                    var actual=Read<Matrix4x4>(poses,start,batch.count);
                    var bases=Read<Stream.Normals>(normals,start,batch.count);
                    for (int i=0;i<batch.count;i++) VerifyPose(source![start+i],actual[i],bases[i]);
                };
                Check(stream.Submit(source!) && index==views.Count,"Missing indirect draw.");
                stream.CompleteInspection();
                tick++;
            }
            Capture(0,5,1091); // Initial static probes include all sites.
            Capture(0,5,1059); // 514 close, 513 far, 32 mirror-only.
            Capture(60,80,546);
            Capture(0,5,1059);
            field.ClearGround(new List<Rect>{new Rect(.5f,1,2,2)});
            Capture(0,5,33);
            field.ClearOccupied();
            Capture(0,5,1059);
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
                int[] groups={Stream.BlockRows-7,Stream.BlockRows+11,Stream.BlockRows/2,513};
                var storage=new Matrix4x4[Stream.BlockRows+11];
                var expected=new List<(GraphicsBuffer poses,GraphicsBuffer basis,int row,int count,int code)>();
                int commands=0;
                for (int group=0;group<groups.Length;group++)
                {
                    int size=groups[group];
                    for (int i=0;i<size;i++) storage[i]=Matrix4x4.Translate(new Vector3(group,i,0));
                    Check(stream.Begin(200,size,(size+510)/511),"Survey group refused.");
                    for (int i=0;i<size;i+=511)
                    {
                        var paint=(i/511)%2==0 ? surface : works;
                        stream.Add(new RenderParams(paint),mesh,i,Math.Min(511,size-i));
                    }
                    int seen=0;
                    stream.Inspect=(settings,hull,buffer,basis,args,command,start)=>{
                        var paint=(seen/511)%2==0 ? surface : works;
                        Check(command==commands++ && settings.material.GetFloat("_Surface")==paint.GetFloat("_Surface"),
                            "Lost mixed-material order.");
                        int count=Math.Min(511,size-seen);
                        expected.Add((buffer,basis,start,count,group));
                        seen+=count;
                    };
                    Check(stream.Submit(storage) && seen==size,"Dropped a mixed group.");
                }
                // Read after the last group, so overwriting an earlier group is visible.
                GraphicsBuffer? previous=null;
                var poses=Array.Empty<Matrix4x4>();
                var bases=Array.Empty<Stream.Normals>();
                var visited=new int[groups.Length];
                foreach (var draw in expected)
                {
                    if (previous!=draw.poses)
                    {
                        previous=draw.poses;
                        poses=Read<Matrix4x4>(previous,0,Stream.BlockRows);
                        bases=Read<Stream.Normals>(draw.basis,0,Stream.BlockRows);
                    }
                    for (int i=0;i<draw.count;i++)
                    {
                        var pose=Matrix4x4.Translate(new Vector3(draw.code,visited[draw.code]++,0));
                        VerifyPose(pose,poses[draw.row+i],bases[draw.row+i]);
                    }
                }
                Check(stream.Fallbacks==fallbacks,"Mixed-material fallback.");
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
            Stream.ProbePageCompletion();
            var root=new GameObject("Plant upload diagnostics");
            var surface=new Material(Resources.Load<Shader>("Valley/ValleySurface")) { enableInstancing=true };
            try
            {
                surface.SetFloat("_Surface",3);
                Check(!UnityEditor.ShaderUtil.ShaderHasError(surface.shader),"ValleySurface shader errors.");
                var mesh=RidgeKit.RequirePrefab("NurseryGreen").GetComponent<LODGroup>().GetLODs()[0].renderers[0]
                    .GetComponent<MeshFilter>().sharedMesh;
                foreach (var mode in new[]{Stream.Preparation.Indirect,Stream.Preparation.Jobs,Stream.Preparation.Compute})
                    foreach (bool mapped in new[]{false,true})
                    {
                        using (var field=new Stream(mode,mapped)) VerifyField(field,surface,root.transform);
                        using var stream=new Stream(mode,mapped);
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
            tests.ChangedRangesRemainWithinFencedRegions();
            tests.FourSplitsRetainTheCasterUnion();
            tests.SubmittedBuffersMatchAuthorizedPlantings();
            Debug.Log("Plant submission diagnostics passed.");
        }
    }
}
