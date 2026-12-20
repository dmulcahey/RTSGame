#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;
using Stage = Crossing.RidgeWorkload.Stage;

namespace Crossing.Editor
{
    public sealed class RidgeWorkloadTests
    {
        private static void Check(bool valid,string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

        private static void Frames(RidgeWorkload control,int frames,double cpu=8,double gpu=8,
            int heat=0,ulong bytes=0,ulong advice=0,bool warning=false)
        {
            for (int i=0;i<frames;i++) control.Observe(.125,cpu,gpu,60,heat,bytes,advice,warning);
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SeparateSignalsProtectTheReferenceAndFloors()
        {
            foreach (var args in new[]{new[]{"-batchmode"},new[]{"-ridge-workload","fixed"},
                new[]{"-ridge-workload"},new[]{"-ridge-workload","invalid"},
                new[]{"-ridge-workload","both","-ridge-workload","adaptive"}})
            {
                using var fixedMode=new RidgeWorkload(args);
                Frames(fixedMode,64,40,80,3,95,100,true);
                Check(fixedMode.Rain==1 && fixedMode.Foliage==1 && fixedMode.Reflection==1 &&
                    fixedMode.Reclaim==Stage.Normal,"Reference quality changed under pressure.");
            }
            foreach (var args in new[]{Array.Empty<string>(),new[]{"-batchmode","-ridge-workload","both"}})
            {
                using var live=new RidgeWorkload(args);
                Frames(live,24,8,40,3,95,100,true);
                Check(live.Reclaim==Stage.Uploads && live.Reflection==.75f && live.Foliage==.75f &&
                    live.Rain==.75f,"The live pressure safeguards were not enabled.");
                Frames(live,120);
                Check(live.Reclaim==Stage.Normal && live.Reflection==1 && live.Foliage==1 &&
                    live.Rain==1,"The live field did not recover.");
            }
            using var control=new RidgeWorkload(new[]{"-ridge-workload","adaptive"});
            Frames(control,16,30,8);
            Check(control.Cpu==2 && control.Gpu==0 && control.Reflection==1 && control.Foliage==1 &&
                control.Rain<1,"A CPU bottleneck reduced resolution.");
            Frames(control,48);
            Check(control.Rain==1,"CPU relief did not restore cosmetics.");
            control.Observe(60,5,45,60,0,0,0,false);
            Frames(control,2,8,30);
            Check(control.Gpu==0,"A hitch triggered a reduction.");
            Frames(control,1,8,double.NaN);
            Frames(control,12,8,30);
            Check(control.Gpu==3 && control.Reflection==.75f && control.Rain==.75f &&
                control.Foliage==.75f,"Sustained GPU load failed to reduce optional work.");
            for (int n=0;n<20;n++)
            {
                Frames(control,23);
                Frames(control,1,8,16);
            }
            Check(control.Gpu==3,"The deadband allowed oscillation.");
            Frames(control,24);
            Check(control.Gpu==2 && control.Reflection==.875f,"Recovery skipped a level.");
            Frames(control,48);
            Check(control.Reflection==1 && control.Foliage==1 && control.Rain==1,"Incomplete recovery.");
            Frames(control,12,0,0,2);
            Check(control.Thermal==3 && control.Foliage<1 && control.Reflection==1,
                "Thermal-only response depended on graphics telemetry.");
            Frames(control,72,8,8,1);
            Check(control.Thermal==3,"A warm machine restored too soon.");
            Frames(control,72);
            Check(control.Thermal==0 && control.Rain==1,"Cool state did not recover.");
            using var floor=new RidgeWorkload(new[]{"-ridge-workload","adaptive","-ridge-quality-floor","93"});
            Frames(floor,32,8,31,3,95,100,true);
            Check(floor.Reclaim==Stage.Normal && floor.Rain>=.93f && floor.Foliage>=.93f &&
                floor.Reflection>=.93f,"Minimum quality or independent memory switch ignored.");
            int side=RidgeWeather.RainGrid(floor.Rain);
            Check(side%2==0 && side<96 && side*side>=.93f*96*96 && RidgeWeather.RainGrid(1)==96,
                "The rain grid lost its centre or exceeded the permitted reduction.");
            using var invalid=new RidgeWorkload(new[]{"-ridge-workload","adaptive","-ridge-quality-floor","101"});
            Frames(invalid,24,8,31,3);
            Check(invalid.Rain==1 && invalid.Reflection==1,"Malformed minimum reduced quality.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void RepeatedTimingAndPresentWaitAreNotNewCpuWork()
        {
            using var c=new RidgeWorkload(new[]{"-ridge-workload","adaptive"});
            var frame=new FrameTiming { frameStartTimestamp=42, cpuFrameTime=31,
                cpuMainThreadFrameTime=28, cpuMainThreadPresentWaitTime=20, cpuRenderThreadFrameTime=6, gpuFrameTime=9 };
            Check(c.Timing(frame,out double cpu,out double gpu) && cpu==8 && gpu==9,
                "Present wait was counted as work.");
            Check(!c.Timing(frame,out cpu,out gpu) && cpu==0 && gpu==0,"Duplicate sample accepted.");
            frame.frameStartTimestamp=41;
            Check(!c.Timing(frame,out _,out _),"Out-of-order sample accepted.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void MemoryStagesRespectHintsAndRebound()
        {
            using var c=new RidgeWorkload(new[]{"-ridge-workload","memory"});
            Frames(c,30,30,40,3,ulong.MaxValue);
            Check(c.Reclaim==Stage.Normal && c.Reflection==1 && c.Rain==1,"Absent advice became pressure.");
            Frames(c,3,bytes:90,advice:100);
            Frames(c,1,bytes:89,advice:100);
            Check(c.Speculate,"Transient memory spike suppressed speculative work.");
            for (int step=1;step<=5;step++)
            {
                Frames(c,4,bytes:90,advice:100);
                Check((int)c.Reclaim==step && !c.Speculate,"Pressure advanced out of order.");
            }
            for (int n=0;n<5;n++)
            {
                Frames(c,23,bytes:69,advice:100);
                Frames(c,1,bytes:70,advice:100);
            }
            Check(c.Reclaim==Stage.Uploads,"The memory deadband churned.");
            for (int step=4;step>=0;step--)
            {
                Frames(c,24);
                Check((int)c.Reclaim==step,"A recovery stage was skipped.");
            }
            c.LowMemory();
            Frames(c,20);
            Check(c.Reclaim==Stage.Uploads,"A single low-memory notice expired before reclamation.");
            Frames(c,152);
            Check(c.Speculate,"The low-memory pulse never expired.");
            Frames(c,4,warning:true);
            Check(!c.Speculate,"The OS warning was ignored without Metal advice.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void AChangedBudgetInvalidatesOnlyTheScenicDrawCache()
        {
            const string key="NurseryGreen";
            var root=new GameObject("Workload cache");
            var material=new Material(Resources.Load<Shader>("Valley/ValleySurface"));
            try
            {
                var plants=new RidgePlanting(material,8);
                var tile=new ValleyMesh();
                tile.AddStand(key,Matrix4x4.identity);
                plants.Add(tile,root.transform);
                var prefab=RidgeKit.RequirePrefab(key);
                var group=prefab.GetComponent<LODGroup>();
                var levels=group.GetLODs();
                var first=levels[0].renderers[0].GetComponent<MeshFilter>().sharedMesh;
                var factor=RidgePlanting.PlantFactor(key,prefab.transform.localScale);
                float size=group.size*Mathf.Max(factor.x,Mathf.Max(factor.y,factor.z));
                Vector3 anchor=Vector3.Scale(factor,group.localReferencePoint);
                var planes=new Plane[6]; // Inclusive half spaces.
                void Draw(float distance,float fraction,bool full,bool reused)
                {
                    int drawn=0;
                    float scale=1.01f*distance*levels[0].screenRelativeTransitionHeight/size;
                    bool hit=plants.Inspect(anchor-Vector3.forward*distance,scale,planes,
                        (settings,mesh,poses,start,count)=>{
                            Check((mesh==first)==full,"Wrong scenic LOD after pressure or recovery.");
                            drawn+=count;
                        },fraction);
                    Check(hit==reused && drawn==1,"Missing, repeated or stale plant submission.");
                }
                Draw(100,1,true,false);
                Draw(100,1,true,false);
                Draw(100,1,true,true);
                Draw(100,.75f,false,false);
                Draw(100,.75f,false,true);
                Check(plants.RetireDrawCache() && !plants.RetireDrawCache(),"Repeated retirement.");
                Draw(100,.75f,false,false);
                Draw(100,1,true,false);
                Draw(10,.75f,true,false);
            }
            finally
            {
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(root);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ReclaimOnlyTheNativeUploadCopyAndRebuildOnDemand()
        {
            using var c=new RidgeWorkload(new[]{"-ridge-workload","memory"});
            var owner=new List<Object>();
            Texture2D? map=null;
            try
            {
                // One native 4 KiB upload at a time. No physical pressure,
                // readback, rendering, imported source or retained asset.
                for (int i=0;i<32;i++)
                {
                    RidgeWorkload.PrepareWrite(ref map,owner);
                    Check(map==null && owner.Count==0,"Old survey stayed in the ownership list.");
                    map=new Texture2D(32,32,TextureFormat.RGBA32,false,true);
                    owner.Add(map);
                    var data=map.GetPixelData<Color32>(0);
                    Check(data.Length==1024,"Unexpected native upload size.");
                    data[0]=new Color32((byte)i,0,0,255);
                    map.Apply(false,false);
                    Frames(c,17,warning:true);
                    Check(c.Reclaim==Stage.Inactive && !c.DropUpload(map) && map.isReadable,
                        "A live material copy was dropped out of order.");
                    var identity=map;
                    RidgeWorkload.PrepareWrite(ref map,owner);
                    Check(ReferenceEquals(identity,map) && owner.Count==1,"Writable upload replaced unnecessarily.");
                    Frames(c,4,warning:true);
                    Check(c.DropUpload(map) && !identity.isReadable && identity.width==32 && identity.height==32 &&
                        !c.DropUpload(map),"CPU copy was not retired exactly once.");
                    Frames(c,128);
                    Check(c.Speculate && ReferenceEquals(identity,map) && identity && !identity.isReadable &&
                        owner.Count==1,"Recovery reallocated or discarded a bound texture.");
                }
                RidgeWorkload.PrepareWrite(ref map,owner);
                Check(map==null && owner.Count==0,"Unreleased upload after cycling.");
            }
            finally { foreach (var item in owner) Object.DestroyImmediate(item); }
        }
    }
}
