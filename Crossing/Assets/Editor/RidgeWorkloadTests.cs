#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using Stopwatch = System.Diagnostics.Stopwatch;
using Local = Crossing.RidgeLocalSettings;
using UnityEngine;
using Object = UnityEngine.Object;
using Stage = Crossing.RidgeWorkload.Stage;
using Pressure = Crossing.RidgeWorkload.Pressure;
using GpuEvidence = Crossing.RidgeWorkload.GpuEvidence;

namespace Crossing.Editor
{
    public sealed class RidgeWorkloadTests
    {
        private static void Check(bool valid,string reason)
        {
            if (!valid) throw new InvalidOperationException(reason);
        }

        // A one-tick light cut preceded the rain on a held bridge camera.
        // Check the public sample before player capture. Revisit this test if
        // presentation leaves the weather clock or the phase sequence changes.
#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void LightingFollowsThePublicPhaseClock()
        {
            int slot=RidgeConfig.IndexOf("weatherTicks");
            var field=RidgeConfig.Setting(slot);
            int period=field.Step;
            Check(RidgeConfig.Standard.TrySet(slot,period,out var rules),"Short weather control");
            Check(rules.TrySet(slot,0,out var clear),"Fixed weather control");
            Check(!rules.TrySet(slot,field.Max+field.Step,out _),"Invalid weather period");
            int duration=Mathf.RoundToInt(Duel.Rate*RidgeWeather.Lighting.TransitionSeconds);
            Check(duration>1 && duration<period,"Weather samples must span an interior tick");
            var key=new Color(.8f,.6f,.4f);
            RidgeWeather.Lighting At(int tick) => new RidgeWeather.Lighting(rules,tick,key);
            bool Near(float a,float b) => Mathf.Approximately(1+a,1+b);
            var day=At(0);
            Check(day.Key.Equals(key) && day.Strength==1 && day.GradeWeight==0 &&
                day.Conditions.Equals(Vector4.zero),"Opening daylight");
            Check(day.BankReturn==RidgeWeather.Lighting.ClearReturn &&
                At(period+duration).BankReturn>day.BankReturn &&
                At(period+duration).BankReturn<At(2*period+duration).BankReturn,
                "Clear, overcast and night lost the bank return.");
            // A second clear-gain division starved the clouded key and the
            // sky it feeds. Keep the direction's colour out of the grade.
            var rain=At(period+duration);
            Check(Near(rain.Strength/day.Strength,.73f) && rain.Key.r<rain.Key.g && rain.Key.g<rain.Key.b &&
                rain.Filter.Equals(Color.white) && rain.GradeWeight==1 && Near(rain.Exposure,-.25f),
                "Clouded incident light or neutral rain grade changed.");
            // Jump between phases and back. A held or revisited position must
            // not depend on the last sampled weather or a preceding seat.
            foreach (int cycle in new[]{1,3,2,4,1})
            {
                int tick=cycle*period;
                var before=At(tick-1);
                var start=At(tick);
                var end=At(tick+duration);
                Check(start.Key.Equals(before.Key) && start.Strength==before.Strength &&
                    start.BankReturn==before.BankReturn &&
                    start.Conditions.Equals(before.Conditions) && start.GradeWeight==before.GradeWeight,
                    "Light jumped at "+tick);
                Check(start.SettledPhase<0 && end.SettledPhase==RidgeTactics.Phase(rules,tick) &&
                    end.Strength!=before.Strength,"Wrong settled light at "+tick);
                for (int step=1;step<duration;step++)
                {
                    float u=step/(float)duration;
                    float blend=u*u*(3-2*u);
                    var sample=At(tick+step);
                    var c=sample.Conditions;
                    Check(sample.SettledPhase<0 && Near(sample.Strength,
                        Mathf.Lerp(before.Strength,end.Strength,blend)) &&
                        Near(sample.BankReturn,Mathf.Lerp(before.BankReturn,end.BankReturn,blend)) &&
                        sample.Key==Color.Lerp(before.Key,end.Key,blend) &&
                        Near(sample.GradeWeight,Mathf.Lerp(before.GradeWeight,end.GradeWeight,blend)) &&
                        Near(c.x,Mathf.Lerp(before.Conditions.x,end.Conditions.x,blend)) &&
                        Near(c.z,Mathf.Lerp(before.Conditions.z,end.Conditions.z,blend)) &&
                        Near(c.w,Mathf.Lerp(before.Conditions.w,end.Conditions.w,blend)) &&
                        c.y>=0 && c.y<=1,"Discontinuous public weather at "+(tick+step));
                }
                Check(At(tick).Equals(start) && new RidgeWeather.Lighting(clear,tick,key).Equals(day),
                    "Seek or disabled weather retained stale light");
            }
        }

        // The ordinary fresh profile and the fixed batch control use the
        // same client path. No native sensors or real pressure are needed.
        private const int Target=Local.ReferenceFps;
        private static double Step => Local.SampleCap.Default/1000d;
        private static int Steps(Local.Field delay) => (int)Math.Ceiling((double)delay.Default/Local.SampleCap.Default);
        private static FrameTiming Timing(ulong stamp,double cpu,double gpu) => new FrameTiming
            { frameStartTimestamp=stamp, cpuMainThreadFrameTime=cpu, gpuFrameTime=gpu };

        private static void Frames(RidgeWorkload control,int frames,double cpu=8,double gpu=8,
            int heat=0,ulong bytes=0,ulong advice=0,bool warning=false)
        {
            for (int i=0;i<frames;i++)
                control.Observe(Step,Timing(control.TimingStamp+1,cpu,gpu),Target,
                    new Pressure(control.PressureFrame+1,heat,bytes,advice,warning ? 1 : 0,0));
        }

        public static void Run()
        {
            var tests=new RidgeWorkloadTests();
            tests.SeparateSignalsProtectTheReferenceAndFloors();
            tests.RepeatedTimingAndPresentWaitAreNotNewCpuWork();
            tests.CompletionEvidenceIsLocalToTheGpuSample();
            tests.ChannelsLoseAndRecoverTimingIndependently();
            tests.NativeReadingsExpireAndRecoverIndependently();
            tests.MemoryStagesRespectHintsAndRebound();
            tests.ResolutionFollowsConfirmedGpuPressure();
            tests.ReceiptsCountRealSamplesOnly();
            tests.ASlowPollCannotBackdatePressure();
            tests.OneTimingReadPerFrame();
            tests.LightingFollowsThePublicPhaseClock();
            tests.SparseTimingsRequireAgreeingEndpoints();
            Debug.Log("Ridge workload verified ordinary defaults, fixed controls, independent clocks, native pressure, floors and recovery with injected samples.");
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
                desk.CheckSoloPilot(profile, Check, launch:true);
                // The Admin exercise chooses this seed. The speed change
                // lasts one Solo only. The selected survey stays in force.
                var selected=RidgeMap.Generate(68231,false,RidgeConfig.Standard.CoverCount).Blueprint();
                using (var host = desk.CreateSession(false))
                {
                    var owner = WaitForReady(host);
                    WaitForLobby(owner);
                    using var guest = desk.CreateSession(false, host.Invite);
                    var peer = guest.Link ?? throw new InvalidOperationException("Missing guest link.");
                    var elapsed = WaitForOpenings(owner, peer);
                    Debug.Log($"Ridge invitation opening: host {elapsed.First} ms, guest {elapsed.Second} ms, " +
                        $"survey reconstruction {peer.OpeningSurveyMs} ms.");
                    var east = ReadOpening(peer, false);
                    var west = ReadOpening(owner, false);
                    Check(west.Seat != east.Seat, "Ridge seats coincide");
                    Check(west.Layout.Blueprint() == selected && east.Layout.Blueprint() == selected,
                        "Invitation replaced the selected terrain or disagreed across seats");
                    Check(west.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial &&
                        east.GuardSpeedMmPerSecond==Duel.GuardProjectileSpeed.Initial,"Solo draft reached a guest");
                }
                // The invitation must neither use nor consume the one-shot draft.
                var rule=Duel.GuardProjectileSpeed;
                using (var pilot=desk.CreateSession(true))
                {
                    var first=Opening(pilot,true);
                    Check(first.Layout.Blueprint()==selected &&
                        first.GuardSpeedMmPerSecond==rule.Initial-rule.Step,"Pilot draft lost at Solo launch");
                }
                using (var next=desk.CreateSession(true))
                {
                    var second=Opening(next,true);
                    Check(second.Layout.Blueprint()==selected &&
                        second.GuardSpeedMmPerSecond==rule.Initial,"Pilot persisted or reset the map draft");
                }
            }
            finally
            {
                Object.DestroyImmediate(go);
                Directory.Delete(profile, true);
            }

            static DuelView Opening(DuelSession session, bool solo)
            {
                var link = WaitForReady(session);
                WaitForOpenings(link);
                return ReadOpening(link, solo);
            }

            static DuelView ReadOpening(DuelLink link, bool solo)
            {
                var view = link.Consume()!;
                Check(view.Map == Arena.Ridge && view.Layout.Coast.Cuts.Length>0 && view.Solo == solo, "Wrong Ridge session");
                // The opening crew is on its own bank. Use level ground as in the aperture
                // tests to exercise real 3D poses without changing the Editor's scene.
                var valley = (ValleyScene)FormatterServices.GetUninitializedObject(typeof(ValleyScene));
                var motion = new RidgeMotion();
                motion.Advance(view, valley, 0, 0, true);
                var lead = view.Units.Find(u => u.Seat == view.Seat && u.Kind == Hull.Lead);
                Check(lead != null && motion.Visible(lead) && motion.Lead(view.Seat) == lead.Id,
                    "Missing command unit in Ridge presentation");
                ref readonly var pose = ref motion[lead!.Id];
                var point = RidgeField.World(lead.X, lead.Y, view.Layout.Station);
                Check(pose.Faction == view.Own && pose.Position.x == point.x && pose.Position.z == point.z &&
                    pose.Height > 0 && pose.Radius > 0, "Incorrect command unit pose");
                return view;
            }

            static DuelLink WaitForReady(DuelSession session)
            {
                // Poll owns the helper startup deadline and refusal reasons.
                while (session.Link == null)
                {
                    if (session.HostExit != null) throw new InvalidOperationException("Ridge host retired before READY.");
                    session.Poll();
                    if (session.Link == null) System.Threading.Thread.Sleep(5);
                }
                return session.Link;
            }

            static void WaitForLobby(DuelLink owner)
            {
                var clock = Stopwatch.StartNew();
                while (owner.Status != "Waiting for opponent")
                {
                    if (owner.Closed || clock.ElapsedMilliseconds >= DuelLink.FrameTimeoutMs)
                        throw new InvalidOperationException($"Ridge lobby after {clock.ElapsedMilliseconds} ms: {owner.Status}.");
                    System.Threading.Thread.Sleep(5);
                }
            }

            static (long First, long Second) WaitForOpenings(DuelLink first, DuelLink? second = null)
            {
                // DuelLink enforces the frame and local survey deadlines.
                // Use one observation clock with a watchdog for a missing callback.
                var clock = Stopwatch.StartNew();
                long firstMs = -1, secondMs = -1;
                while (firstMs < 0 || second != null && secondMs < 0)
                {
                    if (firstMs < 0) firstMs = Observe(first);
                    if (second != null && secondMs < 0) secondMs = Observe(second);
                    if (firstMs < 0 || second != null && secondMs < 0) System.Threading.Thread.Sleep(5);
                }
                return (firstMs, secondMs);

                long Observe(DuelLink link)
                {
                    bool published = link.Latest != null;
                    long elapsed = clock.ElapsedMilliseconds;
                    if (link.Closed || elapsed >= DuelLink.FrameTimeoutMs + DuelSession.StartupTimeoutMs)
                    {
                        string host = $"first {first.Status}, closed {first.Closed}, report {firstMs} ms, " +
                            $"survey {first.OpeningSurveyMs} ms";
                        string guest = second == null ? "" : $"; guest {second.Status}, closed {second.Closed}, " +
                            $"report {secondMs} ms, survey {second.OpeningSurveyMs} ms";
                        throw new InvalidOperationException($"Ridge opening after {elapsed} ms: {host}{guest}.");
                    }
                    return published ? elapsed : -1;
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
                Frames(live,120,advice:100);
                Check(live.Reclaim==Stage.Normal && live.Reflection==1 && live.Foliage==1 &&
                    live.Rain==1,"The live field did not recover.");
            }
            using var control=new RidgeWorkload(new Local(new[]{"-ridge-workload","adaptive"}));
            Frames(control,16,30,8);
            Check(control.Cpu==2 && control.Gpu==0 && control.Reflection==1 && control.Foliage==1 &&
                control.Rain<1,"A CPU bottleneck reduced resolution.");
            Frames(control,48);
            Check(control.Rain==1,"CPU relief did not restore cosmetics.");
            control.Observe(60,Timing(control.TimingStamp+1,5,45),Target,null);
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
            // A retained NativeGraphicsJobs frame. Unity's main thread
            // counter already excludes its longer target-frame wait.
            var frame=new FrameTiming { frameStartTimestamp=1, cpuFrameTime=16.66175,
                cpuMainThreadFrameTime=3.874125, cpuMainThreadPresentWaitTime=11.586625 };
            Check(c.Timing(frame,out double cpu,out double gpu) && cpu==frame.cpuMainThreadFrameTime && gpu==0,
                "Present wait erased active CPU work.");
            Check(!c.Timing(frame,out cpu,out gpu) && cpu==0 && gpu==0,"Duplicate sample accepted.");
            frame.frameStartTimestamp++;
            frame.cpuMainThreadPresentWaitTime=frame.cpuMainThreadFrameTime/2;
            Check(c.Timing(frame,out cpu,out _) && cpu==frame.cpuMainThreadFrameTime,
                "Shorter Present wait was subtracted twice.");
            frame.frameStartTimestamp++;
            frame.cpuMainThreadPresentWaitTime=double.NaN;
            frame.cpuRenderThreadFrameTime=frame.cpuMainThreadFrameTime*2;
            Check(c.Timing(frame,out cpu,out _) && cpu==frame.cpuRenderThreadFrameTime,
                "Invalid wait time hid independent render work.");
            frame.frameStartTimestamp--;
            Check(!c.Timing(frame,out _,out _),"Out-of-order sample accepted.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void CompletionEvidenceIsLocalToTheGpuSample()
        {
            const ulong ticksPerMs=1000, frequency=ticksPerMs*1000;
            const double busy=2000d/Target;
            var settings=new Local(Array.Empty<string>());
            using var c=new RidgeWorkload(settings,cpuFrequency:frequency);
            int longMs=settings[Local.Restore]+settings[Local.Reduce];
            var sample=Timing(1,busy,longMs);
            sample.cpuFrameTime=busy;
            sample.cpuTimeFrameComplete=sample.frameStartTimestamp+(ulong)longMs*ticksPerMs;
            Check(c.Timing(sample,out double cpu,out double gpu) && cpu==busy && gpu==longMs &&
                c.GpuTiming==GpuEvidence.Consistent,"Long GPU work clipped to CPU frame time or a policy threshold.");
            sample.frameStartTimestamp+=ticksPerMs;
            Check(c.Timing(sample,out cpu,out gpu) && cpu==busy && gpu==0 &&
                c.GpuTiming==GpuEvidence.Contradictory,"GPU duration exceeding its completion envelope accepted.");
            sample.frameStartTimestamp++;
            sample.cpuTimeFrameComplete=sample.frameStartTimestamp-1;
            Check(c.Timing(sample,out cpu,out gpu) && cpu==busy && gpu==0 &&
                c.GpuTiming==GpuEvidence.Contradictory,"Reversed clock poisoned the CPU or admitted GPU work.");
            sample.frameStartTimestamp++;
            sample.cpuTimeFrameComplete=0;
            Check(c.Timing(sample,out cpu,out gpu) && cpu==busy && gpu==longMs &&
                c.GpuTiming==GpuEvidence.Unbounded,"A missing completion was mistaken for a clock contradiction.");
            sample.firstSubmitTimestamp=sample.frameStartTimestamp++;
            Check(c.Timing(sample,out cpu,out gpu) && cpu==busy && gpu==0 &&
                c.GpuTiming==GpuEvidence.Contradictory,"A stale submit was credited to a new frame.");
            sample.frameStartTimestamp++;
            sample.firstSubmitTimestamp=sample.frameStartTimestamp;
            using var unknown=new RidgeWorkload(settings);
            sample.cpuTimeFrameComplete=sample.frameStartTimestamp+1;
            Check(unknown.Timing(sample,out _,out gpu) && gpu==longMs &&
                unknown.GpuTiming==GpuEvidence.Unbounded,"A timer frequency was invented.");
            sample.frameStartTimestamp++;
            sample.gpuFrameTime=double.PositiveInfinity;
            Check(c.Timing(sample,out cpu,out gpu) && cpu==busy && gpu==0 &&
                c.GpuTiming==GpuEvidence.Invalid,"Malformed GPU result became evidence.");

            int reduce=Steps(Local.Reduce);
            foreach (bool absent in new[]{false,true})
            {
                using var signal=new RidgeWorkload(settings,cpuFrequency:frequency);
                for (int i=0;i<reduce;i++)
                {
                    var high=Timing(signal.TimingStamp+1,busy,longMs);
                    high.cpuTimeFrameComplete=absent ? 0 : high.frameStartTimestamp+ticksPerMs;
                    signal.Observe(Step,high,Target,null);
                }
                Check(signal.Cpu==1 && signal.CpuValid && signal.GpuValid==absent,
                    "Unbounded or contradictory GPU results suppressed valid CPU pressure.");
                if (!absent) Check(signal.Gpu==0 && signal.Resolution==1,"A contradicted GPU forced a reduction.");
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void OneTimingReadPerFrame()
        {
            var cache=new RidgeWorkload.TimingCache();
            var live=new FrameTiming[1];
            var watch=new FrameTiming[1];
            int captures=0;
            bool Capture(FrameTiming[] result)
            {
                captures++;
                if (captures==2) return false;
                result[0]=Timing((ulong)captures,1,2);
                return true;
            }
            Check(cache.Read(0,live,Capture),"First timing read failed.");
            live[0]=default;
            Check(cache.Read(0,watch,Capture) && watch[0].frameStartTimestamp==1 && captures==1,
                "Watch fetched another snapshot or reused a modified array.");
            Check(!cache.Read(1,watch,Capture) && !cache.Read(1,live,Capture) &&
                watch[0].frameStartTimestamp==0 && live[0].frameStartTimestamp==0 && captures==2,
                "A failed capture leaked its predecessor or retried within a frame.");
            Check(cache.Read(2,live,Capture) && live[0].frameStartTimestamp==3 && captures==3,
                "The next frame failed to recover.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void SparseTimingsRequireAgreeingEndpoints()
        {
            // Reproduce two Watch sample densities with deliberately controlled
            // endpoints. The counts alone say nothing about the measured load.
            const double dt=1d/Target, busy=2000d/Target, idle=500d/Target;
            foreach (var profile in new[]{(frames:294,cpu:54,gpu:9),(frames:66,cpu:3,gpu:2)})
            {
                using var c=new RidgeWorkload(new Local(Array.Empty<string>()));
                bool Due(int i,int count) => (i+1)*count/profile.frames!=i*count/profile.frames;
                void Window(double cpu,double gpu)
                {
                    for (int i=0;i<profile.frames;i++)
                        c.Observe(dt,Timing(c.TimingStamp+1,Due(i,profile.cpu) ? cpu : 0,
                            Due(i,profile.gpu) ? gpu : 0),Target,null);
                }
                Window(idle,busy);
                Check(c.SampleLog().Contains($" cpu={profile.cpu} gpu={profile.gpu} ") &&
                    (c.Gpu>0)==((profile.gpu-1)*Local.SampleCap.Default>=Local.Reduce.Default),
                    "Sparse readings were counted as continuous or erased before the next poll.");
                int samples=1+Steps(Local.Reduce);
                for (int i=profile.gpu;i<samples;i+=profile.gpu) Window(idle,busy);
                Check(c.Gpu>0 && c.Cpu==0 && c.Resolution<1,"Sustained sparse GPU pressure never reached the controller.");
                int relief=1+c.Gpu*Steps(Local.Restore);
                for (int i=0;i<relief;i+=profile.gpu) Window(0,idle);
                Check(c.Gpu==0 && c.Resolution==1,"Confirmed sparse GPU relief never restored resolution.");
                for (int i=0;i<samples;i+=profile.cpu) Window(busy,0);
                Check(c.Cpu>0 && c.Gpu==0,"Missing GPU erased sustained sparse CPU pressure.");
            }

            using var spikes=new RidgeWorkload(new Local(Array.Empty<string>()));
            // A retained Metal trace returned GPU work longer than each
            // 32-frame gap. These endpoints cannot prove distinct intervals.
            const int period=32;
            for (int i=0;i<period*(Steps(Local.Reduce)+1);i++)
                spikes.Observe(dt,Timing(spikes.TimingStamp+1,idle,i%period==0 ? period*busy : 0),Target,null);
            Check(spikes.Gpu==0 && spikes.Resolution==1,"Overlapping outliers forced a resolution change.");
            Frames(spikes,Steps(Local.Reduce)-1,0,busy);
            Check(spikes.Gpu==0,"An outlier advanced an unrelated level.");
            spikes.Observe(Local.Restore.Default/1000d,default,Target,null);
            Frames(spikes,1,0,busy);
            Check(spikes.Gpu==0,"A stale interval carried a partial reduction.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ChannelsLoseAndRecoverTimingIndependently()
        {
            int reduce=Steps(Local.Reduce), restore=Steps(Local.Restore);
            const double busy=2000d/Target, idle=500d/Target;
            foreach (double missing in new[]{0d,-1,double.NaN,double.PositiveInfinity})
            {
                using var c=new RidgeWorkload(new Local(Array.Empty<string>()));
                Frames(c,reduce,busy,missing);
                Check(c.CpuValid && !c.GpuValid && c.Cpu==1 && c.Gpu==0,"Unavailable GPU vetoed CPU work.");
                Frames(c,reduce,missing,busy);
                Check(!c.CpuValid && c.GpuValid && c.Cpu==1 && c.Gpu==1,"Unavailable CPU vetoed GPU work.");
                Frames(c,restore,missing,idle);
                Check(c.Cpu==1 && c.Gpu==0,"Missing CPU counted as headroom or blocked GPU recovery.");
                Frames(c,restore,idle,missing);
                Check(c.Cpu==0 && c.CpuValid && !c.GpuValid,"CPU recovery required GPU timestamps.");

                Frames(c,reduce-1,busy,missing);
                for (int i=0;i<restore;i++) c.Observe(Step,Timing(c.TimingStamp,busy,busy),Target,null);
                Check(!c.CpuValid && !c.GpuValid && c.Cpu==0 && c.Gpu==0,"Repeated timing credited as fresh work.");
                Frames(c,1,busy,missing);
                Check(c.Cpu==0,"A stale clock bridged the required consecutive samples.");
                for (int i=0;i<reduce;i++) c.Observe(Step,Timing(c.TimingStamp+1,busy,busy),0,null);
                Check(c.Cpu==0 && c.Gpu==0,"Missing frame budget changed pressure.");
                var render=Timing(c.TimingStamp+1,missing,missing);
                render.cpuRenderThreadFrameTime=busy;
                Check(c.Timing(render,out double cpu,out double gpu) && cpu==busy && gpu==0,
                    "Bad main clock hid valid render work.");
            }
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void NativeReadingsExpireAndRecoverIndependently()
        {
            var settings=new Local(Array.Empty<string>());
            using var c=new RidgeWorkload(settings);
            int reduce=Steps(Local.Reduce), restore=Steps(Local.Restore);
            int hot=settings[Local.ThermalHigh], cool=settings[Local.ThermalLow];
            ulong crowded=(ulong)settings[Local.MemoryHigh];
            const ulong advice=100;
            int stamp=0;
            void Read(int heat,ulong bytes,ulong recommended,int warning,int power,int count)
            {
                for (int i=0;i<count;i++)
                    c.Observe(Step,default,Target,new Pressure(++stamp,heat,bytes,recommended,warning,power));
            }

            Read(hot,crowded,advice,0,1,reduce);
            Check(c.Thermal==1 && c.Reclaim==Stage.Speculation && c.PowerValid && c.LowPower &&
                c.Allocated==crowded && c.Recommended==advice,"Ordinary defaults did not consume native readings.");
            var sample=new MatchIssue.FlightFrame{frame=stamp};
            c.Record(ref sample);
            Check(sample.pressureSampled && sample.pressureFrame==stamp && sample.lowPower &&
                !sample.memoryWarning && sample.thermalState==hot,"Complete poll absent from the flight.");
            c.Observe(Step,default,Target,null);
            sample.frame++;
            c.Record(ref sample);
            Check(sample.pressureSampled && sample.pressureFrame==stamp && !c.Trim,"Cached poll counted twice.");
            c.Observe(settings[Local.PressurePoll]/1000d,default,Target,null);
            c.Record(ref sample);
            Check(!sample.pressureSampled && !c.ThermalValid && !c.MemoryValid && !c.PowerValid &&
                !c.WarningValid && !c.LowPower && !c.Trim,"A missed poll was recorded as current.");
            for (int i=0;i<restore;i++)
            {
                c.Observe(Step,default,Target,new Pressure(stamp,cool,0,advice,0,0));
                c.Observe(Step,default,Target,new Pressure(stamp-1,hot,crowded,advice,1,1));
                Check(!c.Trim && !c.MemoryValid && !c.ThermalValid,"Duplicate or older native sample admitted.");
            }
            Check(c.Thermal==1 && c.Reclaim==Stage.Speculation,"Stale data moved a completed level.");
            Read(-1,0,0,0,0,restore);
            Check(!c.ThermalValid && !c.MemoryValid && c.PowerValid && !c.LowPower &&
                c.Thermal==1 && c.Reclaim==Stage.Speculation,"Missing heat or advice counted as relief.");
            Read(Local.ThermalHigh.Max+1,0,advice,-1,-1,restore);
            sample.frame=stamp;
            c.Record(ref sample);
            Check(!c.ThermalValid && !c.PowerValid && !c.WarningValid && !sample.pressureSampled &&
                c.Thermal==1 && c.Speculate,"Missing OS source blocked independent Metal recovery.");
            Read(cool,0,0,1,-1,reduce);
            Check(c.WarningValid && !c.MemoryValid && c.Reclaim==Stage.Speculation,"No warning without Metal.");
            Read(cool,0,advice,-1,1,restore);
            Check(c.Thermal==0 && c.Reclaim==Stage.Speculation && c.LowPower,
                "Fresh Metal data cleared an unobserved OS warning or blocked cooling.");
            Read(cool,0,advice,0,0,restore);
            Check(c.Speculate && c.ThermalValid && c.PowerValid && !c.LowPower,"Fresh native recovery failed.");
            c.Dispose();
            Check(!c.ThermalValid && !c.PowerValid && !c.MemoryValid && !c.WarningValid,"Retired poll remained live.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ResolutionFollowsConfirmedGpuPressure()
        {
            var settings=new Local(Array.Empty<string>());
            using var c=new RidgeWorkload(settings);
            int reduce=Steps(Local.Reduce), restore=Steps(Local.Restore);
            const double busy=2000d/Target, idle=500d/Target;
            Frames(c,reduce,busy,0,settings[Local.ThermalHigh],warning:true);
            Check(c.Cpu>0 && c.Thermal>0 && !c.Speculate && c.Resolution==1,"Non-GPU pressure lowered resolution.");
            Frames(c,reduce-1,0,busy);
            Check(c.Resolution==1,"A transient spike lowered resolution.");
            Frames(c,1,0,busy);
            float held=c.Resolution;
            Check(held<1 && c.Gpu==1,"Ordinary GPU response was disabled.");
            Frames(c,restore,0,0);
            Check(!c.GpuValid && c.Resolution==held,"Stale GPU data changed the active scale.");
            Check(settings.TrySet(Local.DynamicResolution.Key,0) && c.Resolution==1 &&
                settings.TrySet(Local.DynamicResolution.Key,Local.DynamicResolution.Default) && c.Resolution==held,
                "A local resolution override erased pressure or failed to restore native size.");
            Frames(c,reduce*settings[Local.GpuSteps],0,busy);
            Check(c.Gpu==settings[Local.GpuSteps] && c.Resolution==settings[Local.QualityFloor]/100f,
                "GPU pressure escaped the local resolution floor.");
            Frames(c,restore*settings[Local.GpuSteps],0,idle);
            Check(c.Gpu==0 && c.Resolution==1,"Confirmed GPU headroom did not recover resolution.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ReceiptsCountRealSamplesOnly()
        {
            using var c=new RidgeWorkload(new Local(Array.Empty<string>()));
            using var fixedMode=new RidgeWorkload(new Local(new[]{"-batchmode"}));
            var poll=new Pressure(1,Local.ThermalLow.Default,0,100,0,1);
            var cpu=Timing(1,500d/Target,0);
            fixedMode.Observe(Step,cpu,Target,poll);
            Check(c.SampleLog()==fixedMode.SampleLog() && fixedMode.Resolution==1,"Fixed mode collected active readings.");
            c.Observe(Step,cpu,Target,poll);
            c.Observe(Step,cpu,Target,null); // Cached poll and repeated CPU timestamp.
            c.Observe(Step,Timing(2,0,500d/Target),Target,new Pressure(2,-1,0,0,-1,-1));
            c.Observe(Step,default,Target,poll); // Older native read.
            Check(c.SampleLog()=="Ridge workloadSamples frames=4 polls=2 cpu=1 gpu=1 thermal=1 memory=1 warning=1 "+
                "power=1 lowPower=1 trims=0 maxCpu=0 maxGpu=0 maxThermal=0 maxReclaim=0",
                "Watch counted cached, repeated or unavailable signals.");
            Frames(c,Steps(Local.Reduce),0,2000d/Target,Local.ThermalHigh.Default,warning:true);
            Check(c.SampleLog().EndsWith("maxCpu=0 maxGpu=1 maxThermal=1 maxReclaim=1",StringComparison.Ordinal),
                "Watch omitted a confirmed reduction.");
        }

#if UNITY_INCLUDE_TESTS
        [NUnit.Framework.Test]
#endif
        public void ASlowPollCannotBackdatePressure()
        {
            var settings=new Local(Array.Empty<string>());
            Check(settings.TrySet(Local.PressurePoll.Key,Local.PressurePoll.Max),"Rejected valid sensor period.");
            using var c=new RidgeWorkload(settings);
            int span=(int)Math.Ceiling((double)settings[Local.PressurePoll]/settings[Local.SampleCap]);
            void Interval(bool high)
            {
                for (int i=1;i<span;i++) c.Observe(Step,default,Target,null);
                Frames(c,1,heat:high ? settings[Local.ThermalHigh] : settings[Local.ThermalLow],
                    bytes:high ? (ulong)settings[Local.MemoryHigh] : 0,advice:100,warning:high);
            }
            Interval(false);
            Interval(true);
            Check(c.Thermal==0 && c.Speculate,"One fresh spike inherited time from an unrelated poll.");
            Interval(true);
            Check(c.Thermal==1 && c.Reclaim==Stage.Speculation,"Agreeing polls failed to establish pressure.");
            Interval(false);
            Interval(false);
            Check(c.Thermal==1 && c.Reclaim==Stage.Speculation,"Recovery inherited time from pressure.");
            Interval(false);
            Check(c.Thermal==0 && c.Speculate,"Confirmed recovery never released pressure.");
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
                Frames(c,24,advice:100);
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
