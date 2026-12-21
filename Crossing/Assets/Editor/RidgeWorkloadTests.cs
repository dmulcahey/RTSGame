#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using Local = Crossing.RidgeLocalSettings;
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
        public void RidgeStartsBothModesAndJoinsByInvitation()
        {
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Builds", "Host", "CrossingServer"));
            Check(File.Exists(path), "Build the local helper first with Tools/host.sh");
            string profile = Path.Combine(Path.GetTempPath(), "Crossing-session-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(profile);
            var go = new GameObject("Local Ridge session test");
            go.SetActive(false);
            try
            {
                var desk = go.AddComponent<DuelDesk>();
                desk.ConfigureMatch(path, new[] { "-batchmode" }, profile);
                try
                {
                    using var invalid = desk.CreateSession(false, "bad-invitation");
                    Check(false, "Bad invitation accepted");
                }
                catch (FormatException) { }
                using (var bot = desk.CreateSession(true)) Opening(bot, true);
                using var host = desk.CreateSession(false);
                Wait(host, () => host.Link?.Status == "Waiting for opponent");
                using var guest = desk.CreateSession(false, host.Invite);
                var east = Opening(guest, false);
                var west = Opening(host, false);
                Check(west.Seat != east.Seat, "Ridge seats coincide");
                Check(west.Layout.Blueprint() == east.Layout.Blueprint(), "Ridge guests saw different terrain");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Directory.Delete(profile, true);
            }

            static DuelView Opening(DuelSession session, bool solo)
            {
                Wait(session, () => session.Link?.Latest != null);
                var view = session.Link!.Consume()!;
                Check(view.Map == Arena.Ridge && view.Layout.WorldScale && view.Solo == solo, "Wrong Ridge session");
                // The opening crew is on its own bank. Use level ground as in the aperture
                // tests to exercise real 3D poses without changing the Editor's scene.
                var valley = (ValleyScene)FormatterServices.GetUninitializedObject(typeof(ValleyScene));
                var motion = new RidgeMotion();
                motion.Advance(view, valley, 0, 0, true);
                var lead = Array.Find(view.Units, u => u.Seat == view.Seat && u.Kind == Hull.Lead);
                Check(lead != null && motion.Visible(lead) && motion.Lead(view.Seat) == lead.Id,
                    "Missing command unit in Ridge presentation");
                ref readonly var pose = ref motion[lead!.Id];
                var point = RidgeField.World(lead.X, lead.Y, view.Layout.Station);
                Check(pose.Faction == view.Own && pose.Position.x == point.x && pose.Position.z == point.z &&
                    pose.Height > 0 && pose.Radius > 0, "Incorrect command unit pose");
                return view;
            }

            static void Wait(DuelSession session, Func<bool> ready)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!ready())
                {
                    session.Poll();
                    if (session.Link?.Closed == true || clock.Elapsed.TotalSeconds > 15)
                        throw new InvalidOperationException("Ridge session failed. " + session.Link?.Status);
                    System.Threading.Thread.Sleep(5);
                }
            }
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
                using var fixedMode=new RidgeWorkload(new Local(args));
                Frames(fixedMode,64,40,80,3,95,100,true);
                Check(fixedMode.Rain==1 && fixedMode.Foliage==1 && fixedMode.Reflection==1 &&
                    fixedMode.Reclaim==Stage.Normal,"Reference quality changed under pressure.");
            }
            foreach (var args in new[]{Array.Empty<string>(),new[]{"-batchmode","-ridge-workload","both"}})
            {
                using var live=new RidgeWorkload(new Local(args));
                Frames(live,24,8,40,3,95,100,true);
                Check(live.Reclaim==Stage.Uploads && live.Reflection==.75f && live.Foliage==.75f &&
                    live.Rain==.75f,"The live pressure safeguards were not enabled.");
                Frames(live,120);
                Check(live.Reclaim==Stage.Normal && live.Reflection==1 && live.Foliage==1 &&
                    live.Rain==1,"The live field did not recover.");
            }
            using var control=new RidgeWorkload(new Local(new[]{"-ridge-workload","adaptive"}));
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
            using var floor=new RidgeWorkload(new Local(new[]{"-ridge-workload","adaptive","-ridge-quality-floor","93"}));
            Frames(floor,32,8,31,3,95,100,true);
            Check(floor.Reclaim==Stage.Normal && floor.Rain>=.93f && floor.Foliage>=.93f &&
                floor.Reflection>=.93f,"Minimum quality or independent memory switch ignored.");
            int side=RidgeWeather.RainGrid(floor.Rain);
            Check(side%2==0 && side<96 && side*side>=.93f*96*96 && RidgeWeather.RainGrid(1)==96,
                "The rain grid lost its centre or exceeded the permitted reduction.");
            using var invalid=new RidgeWorkload(new Local(new[]{"-ridge-workload","adaptive","-ridge-quality-floor","101"}));
            Frames(invalid,24,8,31,3);
            Check(invalid.Rain==1 && invalid.Reflection==1,"Malformed minimum reduced quality.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void LocalProfilesAreAtomicAndIsolated()
        {
            var empty=Array.Empty<string>();
            var defaults=new Local(empty);
            string expected=defaults.EffectiveRows();
            var keys=new HashSet<string>();
            foreach (var f in Local.Fields)
            {
                Check(keys.Add(f.Key) && f.Label.Length>0 && f.Format(f.Default).Length>0 &&
                    defaults[f]==f.Default && defaults.TrySet(f.Key,f.Min) && defaults[f]==f.Min &&
                    defaults.TrySet(f.Key,f.Max) && defaults[f]==f.Max &&
                    !defaults.TrySet(f.Key,f.Min-1) && !defaults.TrySet(f.Key,f.Max+1) &&
                    defaults[f]==f.Max,"Invalid local range or key "+f.Key);
            }
            defaults.Reset();
            Check(defaults.EffectiveRows()==expected && !defaults.TrySet("capacity",500) &&
                !defaults.TrySet("QualityFloor",85),"Match rule or unknown key accepted locally.");
            var root=Path.Combine(Path.GetTempPath(),"Crossing-local-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var personal=new Local(empty,root);
                Check(personal.TrySet("effectsDetail",0) && personal.TrySet("defaultPitch",1973) && personal.TrySet("qualityFloor",91) &&
                    personal.TrySet("workload",2) && personal.TrySet("previewMs",1900),"Failed to save valid values.");
                var locked=new Local(new[]{"-ridge-workload","adaptive","-ridge-quality-floor","88"},root);
                Check(locked[Local.Workload]==1 && locked[Local.QualityFloor]==88 && locked.DefaultPitch==1973 &&
                    locked[Local.Preview]==1900 && !locked.TrySet("qualityFloor",99) &&
                    locked.TrySet("regionalMinimum",126),"Launch override did not isolate the persisted layer.");
                var batch=new Local(new[]{"-batchmode"},root);
                Check(batch[Local.Workload]==0 && batch[Local.EffectsDetail]==Local.EffectsDetail.Default &&
                    batch[Local.QualityFloor]==Local.QualityFloor.Default &&
                    batch.DefaultPitch==RidgeFormation.DefaultPitch && batch.TrySet("workload",3),"Batch reused preferences.");
                batch.Reset();
                Check(batch[Local.Workload]==0,"Batch reset enabled live controls.");
                var restored=new Local(empty,root);
                Check(restored[Local.Workload]==2 && restored[Local.EffectsDetail]==0 && restored[Local.QualityFloor]==91 &&
                    restored.RegionalMinimum==126,"A launch override escaped into the profile.");

                const string option="-ridge-local-settings";
                string file=Path.Combine(root,"input.txt");
                string rows="qualityFloor=82\r\ndiamondRings=17\r\n";
                File.WriteAllText(file,rows);
                var imported=new Local(new[]{option,file,"-ridge-workload","both"},root);
                Check(imported.DiamondRings==17 && imported[Local.QualityFloor]==82 && imported[Local.Workload]==3 &&
                    imported.IsLocked("diamondRings") && !imported.TrySet("diamondRings",22) &&
                    imported.DefaultPitch==RidgeFormation.DefaultPitch && imported.TrySet("defaultPitch",1600),
                    "Import did not start clean or lock supplied keys.");
                imported.Reset();
                Check(imported.DiamondRings==17 && File.ReadAllText(file)==rows &&
                    new Local(empty,root).EffectiveRows()==restored.EffectiveRows(),"Import modified its source or profile.");

                void Reject(params string[] args)
                {
                    try { _=new Local(args,root); }
                    catch (InvalidDataException) { return; }
                    throw new InvalidOperationException("Malformed import accepted.");
                }
                Reject(option);
                Reject(option,"relative.txt");
                Reject(option,file,option,file);
                Reject(option,file,"-ridge-quality-floor","82");
                Reject(option,file,"-ridge-workload","unknown");
                Reject(option,file,"-ridge-workload","both","-ridge-workload","fixed");
                foreach (var invalid in new[]{"","defaultPitch=1800\nunknown=1","previewMs=249","workload=0\nworkload=0",
                    "diamondRings=1\n\n","workload=2 ","qualityFloor=70\0","defaultPitch=500.0",new string('x',8193)})
                {
                    File.WriteAllText(file,invalid);
                    Reject(option,file);
                }
                File.WriteAllText(file,expected);
                Check(new Local(new[]{option,file}).EffectiveRows()==expected,"Effective rows do not round-trip.");
                File.WriteAllText(Path.Combine(root,"RidgeLocal.v1"),"qualityFloor=88\nworkload=4\n");
                var broken=new Local(empty,root);
                Check(broken.Status.Length>0 && broken.EffectiveRows()==expected,"Part of a corrupt profile was applied.");
                broken.Reset();
                var clean=new Local(empty,root);
                Check(clean.Status.Length==0 && clean.EffectiveRows()==expected,"Profile reset failed.");
            }
            finally { Directory.Delete(root,true); }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void LiveSettingsRetuneAndRestoreTheMirror()
        {
            // Check both columns against the smallest design viewport. A
            // missing final row must fail before another player is built.
            var layout=new List<Rect>();
            foreach (var field in Local.Fields)
            {
                var row=DuelDesk.LocalRow(0,0,field);
                Check(!string.IsNullOrWhiteSpace(field.Label) && row.x>=0 && row.xMax<=1344 &&
                    row.y>=119 && row.yMax<=633 && !layout.Exists(other=>other.Overlaps(row)),
                    "Missing or overlapping device setting "+field.Key);
                layout.Add(row);
            }
            var settings=new Local(new[]{"-batchmode"});
            using var control=RidgeWorkload.Open(settings);
            Check(settings.TrySet("workload",3) && settings.TrySet("reduceMs",250),"Could not enable safeguards.");
            Frames(control,1,8,40,3,95,100);
            Check(settings.TrySet("previewMs",1000) && settings.TrySet("regionalMinimum",150) &&
                settings.TrySet("effectsDetail",0),"Order or effect settings rejected.");
            Frames(control,1,8,40,3,95,100);
            Check(control.Gpu==1 && control.Reclaim==Stage.Speculation && control.Thermal==1,
                "An unrelated preference erased pressure history.");
            Frames(control,8,8,40,3,95,100);
            Check(control.Reflection==.75f && control.Reclaim==Stage.Uploads,"Live mode change was ignored.");

            var go=new GameObject("Local settings reflection test");
            var camera=go.AddComponent<Camera>();
            camera.enabled=false;
            var mirror=new RenderTexture(128,64,0);
            camera.targetTexture=mirror;
            try
            {
                control.ResizeMirror(camera);
                Check(mirror.width==96 && mirror.height==48,"Adaptive resolution was not applied.");
                Check(settings.TrySet("qualityFloor",95) && control.Reflection==.95f &&
                    settings.TrySet("workload",2) && control.Gpu==0 && control.Reclaim==Stage.Uploads,
                    "The floor or independent mode switch was ignored.");
                control.ResizeMirror(camera);
                Check(mirror.width==128 && mirror.height==64 && camera.targetTexture==mirror,
                    "Switching off adaptation left a reduced reflection target.");
                settings.Reset();
                Frames(control,16,8,40,3,95,100);
                Check(control.Reflection==1 && control.Reclaim==Stage.Normal && !control.Trim,
                    "A disabled safeguard retained pressure.");
                Check(settings.TrySet("workload",1),"Could not restore adaptation.");
                Frames(control,16,8,40);
                int before=control.Gpu;
                control.Dispose();
                control.Dispose();
                settings.Reset();
                using var reopened=RidgeWorkload.Open(settings);
                Frames(reopened,16,8,40,3,95,100);
                Check(before>0 && control.Gpu==before && reopened.Gpu==0 && reopened.Reclaim==Stage.Normal,
                    "A retired controller still owned settings or the new desk retained old signals.");
            }
            finally
            {
                camera.targetTexture=null;
                mirror.Release();
                Object.DestroyImmediate(mirror);
                Object.DestroyImmediate(go);
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void RepeatedTimingAndPresentWaitAreNotNewCpuWork()
        {
            using var c=new RidgeWorkload(new Local(new[]{"-ridge-workload","adaptive"}));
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
            using var c=new RidgeWorkload(new Local(new[]{"-ridge-workload","memory"}));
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
            using var c=new RidgeWorkload(new Local(new[]{"-ridge-workload","memory"}));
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
