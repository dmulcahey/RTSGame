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
            Reject<ArgumentException>(() => RidgeWalkerCompute.Validate(count,0,levels,count,cells-1,bins));
            Reject<ArgumentOutOfRangeException>(() => RidgeCompany.MetalVisibleRows(count,0));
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
            Check(RidgeWalkerCompute.Supported,"Metal compute required.");
            var main = Lens(0);
            var mirror = Lens(32);
            var held = new Queue<Action<bool>>();
            try
            {
                History(main);
                int cpu = 0;
                using var company = new RidgeCompany((draw,mesh,n) => cpu+=n);
                var seen = new HashSet<(int id,bool mirror,bool caster)>();
                var args = new Args[1];
                var ids = new uint[1];
                var poses = new RidgeMetalPose[1];
                var x = new float[] { 0,32,6,38,16 };
                var coordinates = new float[2];
                bool hold = false, retained = false;
                company.InspectMetal = (draw,mesh,rows,visible,commands,index,count) =>
                {
                    if (hold && index == 0) held.Enqueue(company.HoldMetalInspection());
                    bool reflection = draw.camera == mirror;
                    bool caster = draw.shadowCastingMode == ShadowCastingMode.ShadowsOnly;
                    Check((reflection || draw.camera == main) && draw.material.IsKeywordEnabled(RidgeMetalMaterials.Keyword),
                        "Wrong camera or procedural material.");
                    Check(draw.matProps!.GetInteger("_RidgeWalkerFirst") == index*count,"Visibility offset mismatch.");
                    int positions=draw.matProps.GetInteger("_RidgeWalkerPositions");
                    Check(positions==RidgeWalkerCompute.PositionBase(visible.count,count),"Wrong sample base.");
                    Reject<ArgumentOutOfRangeException>(()=>RidgeMetalMaterials.Bind(
                        new MaterialPropertyBlock(),rows,visible,positions,0,count));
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
                        Check(row.WorldX.w==x[id-1]-1 && row.NormalX.w==x[id-1]+1 &&
                            row.WorldZ.w==-1 && row.NormalZ.w==3 && row.NormalY.w==.5f &&
                            coordinates[0]==x[id-1] && coordinates[1]==1,
                            "A primary, reflection or shadow bin missed the shared GPU position.");
                        Check(seen.Add((id,reflection,caster)),"Repeated worker in one pass.");
                        bool history = id == 1 && retained;
                        Check((poses[0].PreviousGait.w >= 0) == history,"Wrong motion owner.");
                        if (history) Check(row.PreviousX.w==x[id-1] && row.PreviousZ.w==1,
                            "Previous motion inherited an endpoint instead of the displayed pose.");
                        if (!history) Check(poses[0].PreviousX.Equals(Vector4.zero),"Previous pose crossed a cut.");
                    }
                };
                ulong sequence = 0;
                void Present(bool previous,int seat = 0,int viewer = 0,bool reorder = false,bool fallback = false,
                    bool mixed = false)
                {
                    retained = previous;
                    seen.Clear();
                    cpu = 0;
                    var units = new Contact[5];
                    for (int i = 0; i < units.Length; i++)
                        units[i] = new Contact { Id=i+1,Kind=Hull.Worker,Health=1,Maximum=1,Sighting=1,
                            Seat=i == 0 ? seat : i % 2 };
                    var report = new DuelView { Seat=viewer,Units=units }.PairedView(Side.Custodians,
                        mixed ? Side.FarShore : Side.Custodians);
                    company.InspectionFrame++;
                    var sample=new RidgePresentationFrame(report,++sequence,1,sequence,1);
                    company.Begin(main,mirror,sample);
                    for (int i = 0; i < units.Length; i++)
                    {
                        int j = reorder ? units.Length-1-i : i;
                        Vector3 current=new(x[j],0,1), delta=new(1,0,2);
                        company.Add(new RidgeActorKey(report,units[j]),current,Quaternion.identity,i,1,Vector4.one,false,
                            interpolation:new RidgeMotion.Interval(current-delta,current+delta,.5f));
                    }
                    company.Draw();
                    Reject<InvalidOperationException>(()=>company.Begin(main,mirror,sample));
                    if (fallback)
                    {
                        Check(seen.Count == 0 && cpu == 4,"Busy page partially dispatched or dropped a draw.");
                        return;
                    }
                    Check(cpu == 0 && seen.SetEquals(new[] { (1,false,false),(2,true,false),
                        (3,false,true),(4,true,true) }),"Primary, reflected or caster coverage changed.");
                }

                Present(false);
                var native=company.Metal;
                Check(native.NativeSelections==5 && native.NativeRows==2*native.NativeSelections &&
                    native.NativeDirtyRows==native.NativeRows && native.NativeMirrors==2 &&
                    native.DensePublishes==2 && native.SparsePublishes==0 && native.Interpolated==5,
                    "The sweep and pose columns did not both reach Metal.");
                Present(true,reorder:true);
                Present(false,seat:1);
                Present(false,mixed:true);
                Present(true,mixed:true,reorder:true);
                Present(false,seat:1,viewer:1);
                hold = true;
                int depth = company.MetalDepth;
                for (int i = 0; i < depth; i++) Present(true,seat:1,viewer:1);
                hold = false;
                Present(true,seat:1,viewer:1,fallback:true);
                Check(held.Count == depth && company.Metal.Busy > 0,"No table pressure reached.");
                held.Dequeue()(false);
                Present(true,seat:1,viewer:1);
                company.ReclaimMetal();
                while (held.Count != 0) held.Dequeue()(false);
                Check(company.Metal.Pending == 0 && company.Metal.NativeMirrors==company.Metal.ReleasedMirrors,
                    "A released holder still owns graphics or native storage.");
                Present(true,seat:1,viewer:1);
                foreach (var invalid in new[] { new DuelView(),new DuelView
                {
                    Units = new[] { new Contact { Id=1,Kind=Hull.Worker,Health=1,Seat=0,Sighting=2 } }
                } })
                {
                    company.Begin(main,mirror,new RidgePresentationFrame(invalid.PairedView(),++sequence,2,sequence,1));
                    company.Add(new RidgeActorKey(1,0,Side.Custodians,Hull.Worker,1),Vector3.zero,Quaternion.identity,
                        0,0,default,false);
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
