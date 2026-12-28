#nullable enable
using System;
using System.Runtime.InteropServices;
using UnityEngine;
using Args = UnityEngine.GraphicsBuffer.IndirectDrawIndexedArgs;
using Input = Crossing.RidgeWalkerCompute.Input;
using Object = UnityEngine.Object;
using Row = Crossing.RidgeCompany.Continuity.Row;

namespace Crossing.Editor
{
    public static class RidgeWalkerComputeTests
    {
        private static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException("Walker GPU visibility: " + message);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("Walker GPU visibility accepted an undersized buffer.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public static void VerifyManaged()
        {
            Check(Marshal.SizeOf<Input>() == Input.Stride && Marshal.OffsetOf<Input>(nameof(Input.Id)).ToInt32() == 32 &&
                Marshal.OffsetOf<Input>(nameof(Input.Direct)).ToInt32() == 48,"Metal sweep layout changed.");
            int words=4*sizeof(float);
            Check(Marshal.SizeOf<RidgeMetalPose>()==RidgeMetalPose.Bytes &&
                Marshal.OffsetOf<RidgeMetalPose>(nameof(RidgeMetalPose.NormalY)).ToInt32()==4*words &&
                Marshal.OffsetOf<RidgeMetalPose>(nameof(RidgeMetalPose.PreviousX)).ToInt32()==10*words &&
                Marshal.OffsetOf<RidgeMetalPose>(nameof(RidgeMetalPose.PreviousGait)).ToInt32()==13*words &&
                Marshal.OffsetOf<RidgeMetalPose>(nameof(RidgeMetalPose.PreviousSupport)).ToInt32()==17*words,
                "Interpolation aliased normal or prior-pose storage.");
            // Compare the entire shader row to an independent fresh pack.
            // Translation and clock changes never preserve old endpoints.
            var pads=new Vector4(1,2,3,4);
            RidgeMetalPose Pack(Matrix4x4 matrix,float tick,in RidgeMetalPose cached,bool adjacent,out bool reused,bool cut=false) =>
                new RidgeMetalPose(matrix,1,tick,1,0,default,default,default,
                    Matrix4x4.identity,new Vector4(1,1,0,cut ? -1 : tick),default,default,default,pads,
                    new RidgeMotion.Interval(Vector3.left,Vector3.right,tick),cached,adjacent,out reused);
            var basis=Matrix4x4.TRS(Vector3.zero,Quaternion.Euler(5,20,10),new Vector3(1,2,3));
            var prior=Pack(basis,.25f,default,false,out _);
            var cutPose=Pack(basis,.25f,prior,true,out _,cut:true);
            Check(prior.PreviousSupport.Equals(pads) && cutPose.PreviousSupport.Equals(Vector4.zero) &&
                cutPose.PreviousGait.w<0 && cutPose.PreviousX.Equals(Vector4.zero),
                "Ramp history was lost on handoff or retained across a motion cut.");
            basis.m03=3;
            basis.m23=9;
            var fresh=new[]{Pack(basis,.5f,default,false,out _)};
            var copied=new[]{Pack(basis,.5f,prior,true,out bool copiedInverse)};
            Check(copiedInverse && MemoryMarshal.AsBytes(fresh.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(copied.AsSpan())),
                "Reused inverse changed the packed shader row.");
            Pack(basis,.5f,prior,false,out bool afterCut);
            basis.m00*=2;
            Pack(basis,.5f,prior,true,out bool afterScale);
            Check(!afterCut && !afterScale,"A cut or changed basis retained an old inverse.");
            int levels = RidgeLod.Maximum;
            int n = sizeof(uint)*8+1;
            int first = 2*levels;
            int commands = first+2*levels;
            int visible = commands*n+RidgeWalkerCompute.ScratchCount(n);
            RidgeWalkerCompute.Validate(n,first,levels,n,visible,commands);
            Check(RidgeWalkerCompute.PositionBase(visible,n)==visible-2*n &&
                RidgeWalkerCompute.PositionBase(visible,n)>commands*n,"Position output overlaps visible slots.");
            Reject(()=>RidgeWalkerCompute.PositionBase(2*n-1,n));
            Reject(() => RidgeWalkerCompute.Validate(n,first,levels,n-1,visible,commands));
            Reject(() => RidgeWalkerCompute.Validate(n,first,levels,n,visible-1,commands));
            Reject(() => RidgeWalkerCompute.Validate(n,first,levels,n,visible,commands-1));
            Reject(() => RidgeWalkerCompute.Validate(n,first,levels+1,n,visible,commands));
            Reject(() => RidgeWalkerCompute.Validate(0,first,levels,n,visible,commands));
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test, NUnit.Framework.Explicit("Requires offscreen Metal and readback")]
#endif
        public static void Verify()
        {
            VerifyManaged();
            Check(RidgeWalkerCompute.Supported && SystemInfo.supportsAsyncGPUReadback,"Metal unavailable.");
            var source = new GameObject("GPU walker control").AddComponent<Camera>();
            var target = new RenderTexture(1024,1024,24);
            try
            {
                source.targetTexture = target;
                source.fieldOfView = 48;
                source.aspect = 1;
                source.farClipPlane = 256;
                source.transform.position = new Vector3(0,ValleyFall.Water+8,-15);
                source.transform.LookAt(new Vector3(0,ValleyFall.Water,5));
                using var river = new RiverMirror(source,"WorkerCompute",wideRiver:true);
                river.Prepare(RiverMirrorFormatTests.WaterAt(new Vector3(0, ValleyFall.Water, 5)));
                Check(river.Lens.enabled,"River projection unavailable.");
                Dispatch(source,river.Lens);
            }
            finally
            {
                source.enabled = false;
                source.targetTexture = null;
                Object.DestroyImmediate(source.gameObject);
                Object.DestroyImmediate(target);
            }
        }

        private static void Dispatch(Camera primary,Camera mirror)
        {
            var body = new RidgeCompany.Chassis(false,false,"WorkerCU");
            var sample = new RidgePresentationFrame(new DuelView().PairedView(),1,1,0,0);
            var compute = new RidgeWalkerCompute { SynchronousInspection=true };
            int[] heights = { -3,1,6 }, depths = { -4,5,32 };
            const int halfWidth = 32;
            int n = (2*halfWidth+1)*heights.Length*depths.Length;
            var reference = new Input[n];
            using var projection = new RidgeProjectionJobs(n);
            projection.Begin(sample,primary,mirror);
            var actors = new RidgeActorKey[n];
            int index = 0, center = -1;
            for (int x = -halfWidth; x <= halfWidth; ++x)
            foreach (int y in heights)
            foreach (int z in depths)
            {
                var actor = new RidgeActorKey(index+1,0,Side.Custodians,Hull.Worker,(long)int.MaxValue+index);
                if (x == 0 && y == 1 && z == 5) center = index;
                actors[index] = actor;
                var bounds = new Bounds(new Vector3(x,ValleyFall.Water+y,z),Vector3.one);
                projection.Add(index++,bounds,1,new Row { Actor=actor,Body=body },default);
            }
            projection.Schedule();
            projection.Complete();
            int omit = -1, other = -1, different = 0;
            int levels = body.Policy.Count;
            uint colors = (1u << levels)-1;
            for (int i = 0; i < n; ++i)
            {
                var row = projection.GpuInput(sample,i,actors[i],false,out bool primaryColor,out var bounds);
                Check(primaryColor == ((row.DirectMask & colors) != 0) && bounds.Equals(projection.WorldBounds(i)),
                    "The shared projection changed motion eligibility or world bounds.");
                reference[i] = row;
                if (row.DirectMask != row.MirrorMask) different++;
                if ((row.DirectMask & colors) != 0) { other = omit; omit = i; }
            }
            Check(other >= 0 && different > 0,"Missing independent visible controls.");
            int bins = 2*levels, commands = 2*bins;
            var structured = GraphicsBuffer.Target.Structured;
            using var source = new GraphicsBuffer(structured,n,Input.Stride);
            using var poses = new GraphicsBuffer(structured,n,RidgeMetalPose.Bytes);
            using var visible = new GraphicsBuffer(structured,commands*n+RidgeWalkerCompute.ScratchCount(n),sizeof(uint));
            using var args = new GraphicsBuffer(structured | GraphicsBuffer.Target.IndirectArguments,commands,Args.size);
            source.SetData(reference);
            var packed=new RidgeMetalPose[n];
            var positions=new Vector2[n];
            for (int i=0;i<n;i++)
            {
                var from=projection.WorldBounds(i).center;
                var to=from+new Vector3(2,0,-4);
                float t=(i%4)*.25f;
                var current=Vector3.Lerp(from,to,t);
                positions[i]=new Vector2(current.x,current.z);
                packed[i]=new RidgeMetalPose(Matrix4x4.Translate(current),i,0,0,0,default,default,default,
                    default,new Vector4(0,0,0,-1),default,default,default,default,
                    t==0 ? default : new RidgeMotion.Interval(from,to,t),default,false,out _);
            }
            poses.SetData(packed);
            using (var stale=new GraphicsBuffer(structured,n,RidgeMetalPose.Bytes+4*sizeof(float)))
            {
                Reject(()=>compute.Dispatch(projection,body,Side.Custodians,false,source,stale,visible,args,n,0));
                Reject(()=>RidgeMetalMaterials.Bind(new MaterialPropertyBlock(),stale,visible,0,0,n,0));
            }
            using (var shortPoses=new GraphicsBuffer(structured,n-1,RidgeMetalPose.Bytes))
                Reject(()=>compute.Dispatch(projection,body,Side.Custodians,false,source,shortPoses,visible,args,n,0));
            Reject(()=>compute.Dispatch(projection,body,Side.Custodians,false,source,source,visible,args,n,0));
            Reject(()=>compute.Patch(poses,poses,visible,n,n));
            Reject(()=>compute.Patch(poses,source,visible,n,n));
            using (var updates=new GraphicsBuffer(structured,n,RidgeMetalPose.Bytes))
            {
                Reject(()=>compute.Patch(poses,updates,visible,n,n-1));
                Reject(()=>compute.Patch(poses,updates,source,n,n));
            }
            void Run(bool reflection)
            {
                compute.Dispatch(projection,body,Side.Custodians,reflection,source,poses,visible,args,n,reflection ? bins : 0);
            }
            int inspections = 0,checks=0;
            (int color,int shadow) Inspect(bool reflection,bool omitted,bool wrong = false,bool stalePosition=false)
            {
                ++inspections;
                if (!reflection) checks++;
                int completions = 0, color = -1, shadow = -1;
                bool failed = false, exact = false;
                long bytes = 0;
                compute.Verify(body,Side.Custodians,reflection,visible,args,n,reflection ? bins : 0,reference,
                    (error,c,s,b,confirmed) => { ++completions; failed = error; color = c; shadow = s; bytes = b; exact = confirmed; },
                    wrong ? other : omitted ? omit : -1,reflection ? null : positions);
                Check(completions == 1 && exact == (omitted && !wrong && !stalePosition) && color > 0 && shadow > 0 &&
                      failed == (omitted || stalePosition) &&
                      bytes == bins*(Args.size+n*sizeof(uint))+(reflection ? 0 : n*2*sizeof(float)),
                      "Readback mismatch or missing control.");
                return (color,shadow);
            }
            // Read both only after the second pass has reused the scratch
            // tail. A wrong command base can no longer pass in isolation.
            Run(false);
            Run(true);
            var a = Inspect(false,false);
            var b = Inspect(true,false);
            positions[n-1]+=Vector2.one;
            Inspect(false,false,stalePosition:true);
            positions[n-1]-=Vector2.one;
            var changed = (Input[])reference.Clone();
            changed[omit] = default;
            source.SetData(changed);
            Run(false);
            Check(Inspect(false,true) == (a.color-1,a.shadow),"Omission was not isolated to one color row.");
            Inspect(false,true,true); // a different missing row must fail the witness
            // Keep the uploaded CPU mask deliberately stale. Moving the
            // bounds alone must cull a row whose tag remains active. Then
            // shrink it in place and require a different GPU-selected LOD.
            omit = center;
            var original = reference[center];
            var actorKey = actors[center];
            var decision = projection.Read(sample,center,actorKey,false);
            Check(!decision.Boundary && (original.DirectMask & colors) != 0 && decision.Level < levels-1,
                "Missing non-boundary LOD control.");
            Input WithBounds(Bounds bounds,RidgeProjectionJobs.Decision selection) =>
                new(actorKey,body.Family,bounds,1,levels,body.Policy.shadow,-1,-1,selection,default,false);
            var sweep = projection.WorldBounds(center);
            var displaced = sweep;
            displaced.center += Vector3.right * primary.farClipPlane;
            Array.Copy(reference,changed,n);
            changed[center] = WithBounds(displaced,decision);
            Check(changed[center].DirectMask == original.DirectMask,"Stale visibility control changed the mask.");
            source.SetData(changed);
            Run(false);
            Check(Inspect(false,true) == (a.color-1,a.shadow),"Visible slots ignored the changed GPU sweep.");
            var lens = projection.Primary;
            float pixels = lens.Height(sweep.size.y,true,lens.Depth(sweep.center));
            float reduced = Mathf.Min(body.Policy.thresholds[levels-2],lens.articulatedHeight)*.5f;
            sweep.size = new Vector3(sweep.size.x,sweep.size.y * reduced / pixels,sweep.size.z);
            changed[center] = WithBounds(sweep,decision);
            var far = new RidgeProjectionJobs.Decision { Pass=RidgeProjectionJobs.Pass.Color,Level=levels-1 };
            reference[center] = WithBounds(sweep,far);
            Check(changed[center].DirectMask == original.DirectMask &&
                reference[center].DirectMask != original.DirectMask,"Missing stale CPU LOD control.");
            source.SetData(changed);
            Run(false);
            Check(Inspect(false,false) == a,"GPU did not reclassify the reduced sweep.");
            reference[center] = original;
            source.SetData(reference);
            Run(false);
            Check(Inspect(false,false) == a && Inspect(true,false) == b,"Restoration or second lens changed.");
            Check(compute.Readbacks == 2*inspections+checks && compute.ConstantWrites > 0 &&
                compute.PositionMismatches==1 && compute.VerifiedPositions==checks*n-1,
                "Position mismatch or missing physical request counters.");
            Debug.Log($"WALKER COMPUTE verified rows={n} commands={compute.Commands} dispatches={compute.Dispatches} " +
                $"primary={a} mirror={b} distinct={different} omission=1 staleBounds=true staleLod=true restored=true");
        }
    }
}
