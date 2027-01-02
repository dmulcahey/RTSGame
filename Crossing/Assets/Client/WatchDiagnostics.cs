#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
#nullable enable
using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using Unity.Profiling;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        // Batch mode normally starts the drill. Install the real lobby before Start,
        // without a server, synthetic inputs or a second simulation clock.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void RunDiagnostics()
        {
            try
            {
                var fieldOwner = UnityEngine.Object.FindAnyObjectByType<CommandPost>();
                fieldOwner.enabled = false;
                if (!Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                    throw new InvalidOperationException("Diagnostics requires offscreen graphics.");
#if ENABLE_IL2CPP
                const string backend = "IL2CPP";
#else
                const string backend = "Mono";
#endif
                Debug.Log($"Watch runtime backend={backend} device={SystemInfo.graphicsDeviceType} graphics={SystemInfo.renderingThreadingMode} workers={Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount}");
                var desk = new GameObject("Watch diagnostics").AddComponent<DuelDesk>();
                desk.transform.SetParent(fieldOwner.transform, false);
                desk.enabled = false;
                desk.Open(fieldOwner, "", () => {});
                WatchCombatAudio.Begin(desk.gameObject, RidgeLocalSettings.OrdinaryDefaults);
                desk.StartCoroutine(desk.CheckedWatch());
            }
            catch (Exception error) { Debug.LogException(error); Application.Quit(2); }
        }

        private static string Setting(string name) =>
            Environment.GetEnvironmentVariable("CROSSING_WATCH_" + name) ?? throw new ArgumentException(name);

        // Deliberate functional actions after preserving the production
        // journal. Hold the live simulation and poll actual offline renders.
        private IEnumerable VerifyListenerCut(WatchCombatAudio probe, int cycle, int pov, Action render)
        {
            var live = watch!;
            bool mute = cycle == 1;
            int destination = mute ? pov : (pov + 1) % live.SeatCount;
            int tick = live.Tick;
            long applied = live.Applied;
            int sight = view!.SightMask, control = view.ControlMask;
            double deadline = Time.realtimeSinceStartupAsDouble + int.Parse(Setting("TIMEOUT"));
            // PreserveWorkload can precede the final frame's first mixer
            // pull. Let the listener run without presenting or advancing again.
            var gated = probe.Running(pov);
            while (!gated.HasValue)
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline) throw new TimeoutException("Missing live voice gate.");
                yield return null;
                gated = probe.Running(pov);
            }
            var running = gated.Value;
            long before = probe.Pulls, samples = probe.Samples, mutedBefore = probe.MutedPulls;

            void CheckView(int seat)
            {
                if (!ReferenceEquals(watch, live) || live.Playback || live.Tick != tick || live.Applied != applied ||
                    watchPov != seat || view == null || view.IsAllSeatsObserver || view.Tick != tick || view.Seat != seat ||
                    !RidgeSelection.SamePerspective(view, live.PrivateReport(seat)) ||
                    (view.SightMask != sight) != (seat != pov) || (view.ControlMask != control) != (seat != pov))
                    throw new InvalidDataException("Listener audience, grants or live position changed unexpectedly.");
            }

            CheckView(pov);
            long quiet;
            try
            {
                if (mute) ToggleMatchSound();
                else SwitchReport(destination);
                CheckView(destination);
                while (probe.Samples == samples)
                {
                    if (Time.realtimeSinceStartupAsDouble >= deadline) throw new TimeoutException("Missing listener render.");
                    render();
                    yield return null;
                }
                probe.Quiet(mute);
                quiet = probe.Pulls;
                samples = probe.Samples;
            }
            finally
            {
                if (mute && audioBus.mute) ToggleMatchSound();
                else if (!mute) SwitchReport(pov);
            }
            CheckView(pov);
            while (probe.Samples == samples)
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline) throw new TimeoutException("Missing restored listener render.");
                render();
                yield return null;
            }
            probe.Quiet(false);
            CheckView(pov);
            Debug.Log(FormattableString.Invariant($"Watch listenerCut cycle={cycle} generation={running.Generation} seat={pov} destination={destination} restored={watchPov} grantsChanged={destination != pov} tick={tick} applied={applied} running={running.Slots} before={before} quiet={quiet} restoredPull={probe.Pulls} muted={probe.MutedPulls - mutedBefore}"));
        }

        private static void MemoryPoint(StreamWriter stream, int cycle, string stage, int tick)
        {
            stream.WriteLine($"{cycle},{stage},{tick},{Profiler.GetTotalAllocatedMemoryLong()},{Profiler.GetTotalReservedMemoryLong()},{Profiler.GetMonoUsedSizeLong()},{GC.CollectionCount(0)}");
            stream.Flush();
        }

        private struct FrameSample
        {
            internal int Frame, Tick, Rendered, Collections;
            internal double Wall;
            internal double Step, Read, Update, Present, Submit;
            internal double WorkerStep, WorkerReport, Publish, WorkerQueue, ReadyToPoll, ReportAge;
            internal int Contacts, Events;
            internal FrameTiming Native;
            internal long Draws, Triangles;
            internal long ProducerStepBytes, ProducerReportBytes, NestedStepBytes, NestedReportBytes;

            internal void Write(StreamWriter file, int cycle, ulong frequency)
            {
                file.WriteLine(FormattableString.Invariant($"{cycle},{Frame},{Tick},{Wall:R},{Rendered},{(ulong)Native.frameStartTimestamp},{Native.cpuFrameTime:R},{Native.cpuMainThreadFrameTime:R},{Native.cpuRenderThreadFrameTime:R},{Native.gpuFrameTime:R},{Collections},{Draws},{Triangles},{Step:F5},{Read:F5},{Update:F5},{Present:F5},{Submit:F5},{Contacts},{Events},{WorkerStep:F5},{WorkerReport:F5},{Publish:F5},{WorkerQueue:F5},{ReadyToPoll:F5},{ReportAge:F5},{Native.cpuMainThreadPresentWaitTime:R},{(ulong)Native.cpuTimePresentCalled},{(ulong)Native.cpuTimeFrameComplete},{Native.firstSubmitTimestamp},{RidgeWorkload.InspectGpu(Native,frequency)},{ProducerStepBytes},{ProducerReportBytes},{NestedStepBytes},{NestedReportBytes}"));
            }
        }

        private double watchStepMs, watchReadMs;

        private static long ReadCounter(ProfilerRecorder recorder) =>
            recorder.Valid && recorder.Count > 0 ? recorder.LastValue : -1;

        // Sample only after the last submission. Do not insert readback or a
        // frame wait inside the measured update loop. Render requests own
        // their resources through the final camera, including the river.
        private IEnumerable FinishWalkers(string folder, string label)
        {
            var company = ridge?.Company;
            if (company == null) yield break;
            double deadline = Time.realtimeSinceStartupAsDouble + int.Parse(Setting("TIMEOUT"));
            var report = company.Metal;
            while (true)
            {
                // Viewer markers can retire before the last instance reader.
                // Witness every remaining wait and the handoff to the lobby.
                if (liveDesk)
                    Debug.Log(FormattableString.Invariant($"LIVE WALKERS cycle={label} frame={Time.frameCount} pending={report.Pending}"));
                if (report.Pending == 0) break;
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    throw new TimeoutException("Outstanding Metal instance readers.");
                yield return null;
                report = company.Metal;
            }
            File.WriteAllText(Path.Combine(folder, $"walkers-{label}.json"), JsonUtility.ToJson(report, true));
            if (report.Errors != 0 || report.Pending != 0)
                throw new InvalidDataException("Walker GPU reader failure.");
        }

        // Compare ordinary private packets with the checks worker outside the timed loop.
        private static string PacketHash(DuelView report)
        {
            using var bytes = new MemoryStream();
            using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
                DiagnosticPacket.Write(writer, report);
            return WatchDigest(bytes.ToArray()).ToUpperInvariant();
        }

        private void PreserveOrdinary(int cycle, int pov, RidgeMap board, int requested, int starts, string[] packets, StreamWriter receipts)
        {
            var live = watch ?? throw new InvalidOperationException("Missing live Watch.");
            if (watchPov != pov || view == null || view.Tick != live.Tick ||
                (view.IsAllSeatsObserver ? RidgeWatch.All : view.Seat) != pov)
                throw new InvalidDataException("The displayed live perspective changed.");
            PreserveWatch($"cycle-{cycle}.rcm", verify: (saved, bytes) =>
            {
                var replay = live.VerifyOrdinary(saved, board, side, starts, out int decisions, out string fullHash);
                for (int seat = 0; seat < replay.SeatCount; seat++)
                    if (PacketHash(replay.View(seat)) != packets[seat])
                        throw new InvalidDataException($"Watch packet disagrees with the replay at seat {seat}.");
                receipts.WriteLine(FormattableString.Invariant(
                    $"{cycle},{saved.StartTick},{saved.EndTick},{live.Applied},{live.Winner},{watchPov},{live.SpeedTenths},{saved.Staged},Watch,{decisions},{saved.InputCount-decisions},{OrdinarySeed},{saved.Seed},{requested},{starts},{side},{board.Code},{board.SurveyStamp:X16},{RidgeMap.Version},{replay.Config.Digest},{saved.FinalFingerprint},{fullHash},{string.Join("|", packets)},{WatchDigest(bytes)},{replay.WatchPopulation.Row()}"));
                receipts.Flush();
            });
        }

        private static string ActivityRow(in RidgeWatchActivity a) => FormattableString.Invariant(
            $"{a.Movement},{a.Combat},{a.Economy},{a.Directed},{a.Sensing},{a.Actors},{a.Minimum},{a.Maximum},{a.Steps},{a.ActorTicks}");

        private void PreserveWorkload(RidgeWatchWorkload workload, int cycle, int pov, StreamWriter receipts)
        {
            var live = watch ?? throw new InvalidOperationException("Missing staged Watch.");
            var journal = audienceCapture ?? throw new InvalidOperationException("Missing staged journal.");
            if (live.Playback || watchPov != pov || view == null || view.Tick != live.Tick ||
                (view.IsAllSeatsObserver ? RidgeWatch.All : view.Seat) != pov)
                throw new InvalidDataException("The displayed staged perspective changed.");
            // The same validator compares the live journal's canonical body, including
            // all decisions and their acceptance, with the .NET cut. DEFLATE may differ.
            var history = workload.Validate(live, journal, out var activity);
            var full = live.Observe(RidgeWatch.All);
            var path = Path.Combine(Setting("OUTPUT"), $"cycle-{cycle}.rcm");
            File.WriteAllBytes(path, history.Encode());
            var bytes = workload.ReadCompletedCycle(path);
            receipts.WriteLine(FormattableString.Invariant(
                $"{cycle},{history.StartTick},{history.EndTick},{live.Applied},{live.Winner},{watchPov},{live.SpeedTenths},{history.Staged},{workload.Controller},{workload.Decisions},{workload.Controllers},{workload.Moved(full)},{workload.EventDelta(full)},{live.WorkloadDamage},{workload.Mobile(full)},{history.FinalFingerprint},{workload.FullDigest(full)},{workload.CanonicalHash},{WatchDigest(bytes)},{ActivityRow(activity)},{workload.Population.Row()}"));
            receipts.Flush();
            audienceCapture = null;
            journal.Dispose();
        }

        // The optional Atlas overlay is installed only in a disposable diagnostic project.
        partial void PrepareSequence(string source, RenderTexture target, Action submit,
                                     Func<int> rendered, ref IEnumerable? sequence);
        partial void PrepareLandscape(string landscape,RidgeMap board,RenderTexture texture,
                                      Action render,Func<int> rendered,ref IEnumerable? frames);

        private void DescribeDevice(string phase, RenderTexture texture)
        {
            var local = localSettings;
            if (local.OrdinarySession != RidgeLocalSettings.OrdinaryDefaults)
                throw new InvalidDataException("Watch loaded a different device configuration.");
            string configuration = local.OrdinarySession ? "defaults" : "fixed";
            if (phase == "start")
            {
                // Use the same catalogue and batch policy as the game. Compare
                // these with both effective snapshots after the run.
                string defaults = string.Join(",", RidgeLocalSettings.Fields.Select(f => $"{f.Key}:{f.Default}"));
                string initial = string.Join(",", RidgeLocalSettings.Fields.Select(f => $"{f.Key}:{local.Initial(f)}"));
                Debug.Log(FormattableString.Invariant($"Watch profile defaults={defaults} initial={initial} hdr={local.HdrMode} target={local.TargetFps(double.NaN)}"));
            }
            bool high = ridge!.AppliedQuality;
            var aa = ridge.Lens.GetUniversalAdditionalCameraData().antialiasing;
            bool dynamicScale = local[RidgeLocalSettings.DynamicResolution] != 0;
            string input = Setting("VERIFY_LIVE_ISSUES") == "1" ? "synthetic" : "none";
            string values = string.Join(",", RidgeLocalSettings.Fields.Select(f => $"{f.Key}:{local[f]}"));
            string locked = string.Join(",", RidgeLocalSettings.Fields.Where(f => local.IsLocked(f.Key)).Select(f => f.Key));
            if (locked.Length == 0) locked = "none";
            Debug.Log(FormattableString.Invariant($"Watch device phase={phase} configuration={configuration} width={texture.width} height={texture.height} scale={RidgeOutput.Scale:R} fps={Application.targetFrameRate} vsync={QualitySettings.vSyncCount} high={high} aa={aa} dynamic={dynamicScale} profile=isolated input={input} presentation=offscreen capture=linearFP16 settings={values} locked={locked}"));
        }

        private WatchPlantWindow? watchViewer;
        private bool liveDesk, freshMenu;
        private readonly int[] observedDraws=new int[2];
        private int observedDraw=-1;

        // Observe, never override, the menu's real entropy. The signed Stage
        // implementation of this partial is excluded from Diagnostics.
        partial void StageDraw(ref int value)
        {
            if(observedDraw<0) return;
            if(observedDraw>=observedDraws.Length)
                throw new InvalidDataException("Unexpected extra menu draw.");
            observedDraws[observedDraw++]=value;
        }

        private int OrdinarySeed => freshMenu ? observedDraws[0]&int.MaxValue : int.Parse(Setting("SEED"));

        private RidgeMap OpenFreshMenu(RenderTexture target,out int requested,out int starts)
        {
            if(!liveDesk || !freshMenu || board!=null || view!=null || session!=null || watch!=null ||
               CurrentSheet()!=Sheet.Lobby || side!=Side.FarShore || !localSettings.OrdinarySession ||
               adminNext.Digest!=RidgeConfig.Standard.Digest || library==null || library.List().Length!=0 ||
               observedDraw!=-1 || audienceCapture!=null || hudSettings.Profile!=HudProfile.Balanced ||
               !RidgeLocalSettings.Fields.All(f=>localSettings[f]==f.Default && !localSettings.IsLocked(f.Key)))
                throw new InvalidDataException("Expected a fresh ordinary menu.");
            ui.LayoutOnly=true;
            try
            {
                ui.Begin(-Vector2.one);
                ui.BeginLayout(target.width,target.height,-Vector2.one);
                DrawRidge();
                var centre=ui.Actual(new Rect(ui.W-248,ui.H*.5f+225,1,1)).center;
                observedDraw=0;
                if(!SheetReady || FieldPointer || !ui.Hit(centre,false) || !ui.Hit(centre,true))
                    throw new InvalidDataException("Watch AI vs AI menu control was unavailable.");
            }
            finally { ui.LayoutOnly=false; }
            if(observedDraw!=2 || watch==null || watch.Playback || watch.SpeedTenths!=RidgeWatch.Minimum ||
               watch.Tick!=1 || watchPov!=RidgeWatch.All || view==null || !view.IsAllSeatsObserver ||
               session!=null || board!=null || audienceCapture==null || !watch.Paired ||
               view.Config.Digest!=RidgeConfig.Standard.Digest || !view.Config.Fog ||
               view.GuardSpeedMmPerSecond!=Duel.GuardProjectileSpeed.Initial)
                throw new InvalidDataException("Missing ordinary live audience or changed defaults: "+message);
            observedDraw=-1;
            watch.VerifyDisplay=true;
            var map=view.Layout.Survey;
            // Compare the actual roll with an independent construction before
            // the first submission. This never supplies the displayed map.
            var fresh=RidgeMap.Generate(OrdinarySeed,false,RidgeConfig.Standard.CoverCount);
            if(!map.SameSurvey(fresh) || map.Code!=fresh.Code || map.Span!=0 ||
               (map.Width,map.Height)!=RidgeMap.SurveyDimensions(false) || !map.Expanded || !map.Rich ||
               !map.AcceptsRoster(RidgeCapacity.PairedSeats) || !view.Layout.FreePlacement || map.GroveCount<=0 ||
               map.Tributaries.Length==0 || map.CliffWalls.Length==0 ||
               map.Capacity!=map.Homelands.Length || !map.Homelands.SequenceEqual(fresh.Homelands) ||
               map.PairedDrawCount<=0 || map.PairedDrawCount!=fresh.PairedDrawCount ||
               !Enumerable.Range(0,map.PairedDrawCount).All(i=>map.PairedHomes(i)==fresh.PairedHomes(i)) ||
               map.ActivePads!=fresh.ActivePads ||
               map.FoundingSites!=fresh.FoundingSites || map.SiteTotal!=fresh.SiteTotal ||
               !Enumerable.Range(0,map.ActivePads).All(i=>map.Pad(i)==fresh.Pad(i)) ||
               !Enumerable.Range(0,map.SiteTotal).All(i=>map.DepositClass(i)==fresh.DepositClass(i) &&
                    map.ProspectArea(i)==fresh.ProspectArea(i)) ||
               !map.HighlandForest().SequenceEqual(fresh.HighlandForest()) ||
               map.Tributaries.Length!=fresh.Tributaries.Length || map.CliffWalls.Length!=fresh.CliffWalls.Length)
                throw new InvalidDataException("Unexpected menu survey or geometry.");
            requested=new System.Random(observedDraws[1]).Next(fresh.PairedDrawCount);
            starts=watch.AssignedOpening;
            if((uint)starts>=map.PairedDrawCount || !watch.AppliedOpening(requested))
                throw new InvalidDataException("Menu draw and accepted opening do not match this survey.");
            Debug.Log(FormattableString.Invariant($"LIVE MENU draws={observedDraws[0]},{observedDraws[1]} requested={requested} starts={starts} board={map.Code} stamp={map.SurveyStamp:X16} expected={fresh.Code} expectedStamp={fresh.SurveyStamp:X16} width={map.Width} height={map.Height} version={RidgeMap.Version} rules={RidgeConfig.Standard.Digest} guard={view.GuardSpeedMmPerSecond} cliffs={map.CliffWalls.Length} reaches={map.Tributaries.Length}"));
            return map;
        }

        // Preparation advances the replay desk without queuing a scene pass.
        // A real update holds both viewer slots before entering the field.
        private void WatchPresent(bool draw)
        {
            var current=watchViewer ?? throw new InvalidOperationException("No offscreen Watch owner.");
            current.Begin(draw);
            LateUpdate();
            current.Presented();
        }

        // Offscreen trial only. Copy one pixel of the actual completed camera
        // surface into a private slot. A marker can outlive this iterator but
        // never owns its camera, render target or scene. No synchronous waits.
        private sealed class WatchPlantWindow : IDisposable
        {
            // The surveyed motion and stills have one exact target. Ordinary
            // Watch may also use the smaller reference surface. Keep larger
            // and differently shaped requests closed until separately bounded.
            internal static bool Supports(bool landscape,int width,int height) =>
                (width==1920 && height==1080) || (!landscape && width==1440 && height==900);
            private const int MirrorWidth=1280,MirrorHeight=720;
            private readonly bool landscape;
            private readonly int width,height,timeout;
            private double markerDeadline;
            private readonly PlantPass.Window window=new();
            private readonly Marker[] markers=new Marker[PlantPass.Window.Slots];
            private readonly Camera[] active=new Camera[2];
            private readonly DuelDesk desk;
            private readonly RidgeField field;
            private readonly Camera lens,mirror;
            private readonly RenderTexture command,water;
            private readonly UniversalAdditionalCameraData lensData,mirrorData;
            private Matrix4x4 lensView,lensProjection,mirrorView,mirrorProjection;
            private bool failed;
            private Camera? rendering;
            private int completed,submitted,probeFaces;
            private bool probePass;

            internal WatchPlantWindow(DuelDesk desk,RenderTexture command,bool landscape)
            {
                if(RidgePlanting.Submissions.CensusOnly || !RidgePlanting.Submissions.BudgetsKnown ||
                    !Application.isBatchMode || PlantPass.Admission!=null || PlantPass.Requested!=null ||
                    PlantPass.Surfaces!=null ||
                    !SystemInfo.supportsAsyncGPUReadback ||
                    (SystemInfo.copyTextureSupport & CopyTextureSupport.Basic)==0)
                    throw new InvalidOperationException("Offscreen viewer completion unavailable.");
                this.desk=desk;
                this.command=command;
                this.landscape=landscape;
                width=command.width;
                height=command.height;
                timeout=int.Parse(Setting("TIMEOUT"));
                if(!Supports(landscape,width,height) || timeout<=0 || RidgePlanting.LandscapeEnvelope.Active)
                    throw new InvalidOperationException("Unexpected initial Watch scope or surface.");
                field=desk.ridge ?? throw new InvalidOperationException("Missing Watch field.");
                lens=field.Lens;
                mirror=field.EffectMirror;
                water=mirror.targetTexture;
                lensData=lens.GetUniversalAdditionalCameraData();
                mirrorData=mirror.GetUniversalAdditionalCameraData();
                // PrepareLandscape validates the camera and survey after this allocation.
                ValidateTargets();
                for(int i=0;i<markers.Length;i++) markers[i]=new Marker(window,i);
                PlantPass.Admission=Admit;
                PlantPass.Surfaces=window;
                desk.watchViewer=this;
                RenderPipelineManager.beginCameraRendering+=Starting;
                RenderPipelineManager.endCameraRendering+=Finished;
            }

            private void Validate()
            {
                if(landscape!=RidgePlanting.LandscapeEnvelope.Active || field.ProbeCapture!=null ||
                   (landscape && (field.ProbeInFlight || field.ProbeRendered)) ||
                   (!landscape && !RidgeField.ProbeAllowed))
                    throw new InvalidOperationException("Unexpected Watch owner or public probe.");
                ValidateTargets();
            }

            private void ValidateTargets()
            {
                // Both paths use the original linear command and river
                // surfaces. Refuse extra active cameras, including display-only
                // ones added after Watch started, and any changed destination.
                if(failed || window.Failed || desk.ridge!=field || !lens || !mirror || lens==mirror ||
                    !lens.isActiveAndEnabled || !command || !water || command==water ||
                    lens.targetTexture!=command || mirror.targetTexture!=water ||
                    lens.clearFlags!=CameraClearFlags.Skybox || mirror.clearFlags!=CameraClearFlags.Skybox ||
                    lensData.renderType!=CameraRenderType.Base || mirrorData.renderType!=CameraRenderType.Base ||
                    lensData.cameraStack is {Count:>0} || mirrorData.cameraStack is {Count:>0} ||
                    lens.cullingMask!=ViewRig.ViewerMask(true) ||
                    (mirror.isActiveAndEnabled && (mirror.depth>=lens.depth ||
                        mirror.cullingMask!=RidgePlanting.Submissions.MirrorLayers(lens.cullingMask))) ||
                    command.width!=width || command.height!=height || water.width!=MirrorWidth || water.height!=MirrorHeight ||
                    water.graphicsFormat!=ViewRig.SceneFormat || command.graphicsFormat!=ViewRig.SceneFormat ||
                    !command.IsCreated() || Camera.allCamerasCount>active.Length)
                    throw new InvalidOperationException("Unexpected Watch camera, pass or target.");
                int n=Camera.GetAllCameras(active);
                bool Found(Camera target)=>(n>0 && active[0]==target) || (n>1 && active[1]==target);
                PlantPass.Window.CheckViews(n,Found(lens),Found(mirror),mirror.isActiveAndEnabled);
            }

            internal void Begin(bool draw)
            {
                Validate();
                if(window.Pending!=0 || field.ProbeInFlight || (draw && landscape && !ValleyComposite.GroundReady))
                    throw new InvalidOperationException("Unretired Watch work before presentation.");
                probeFaces=0;
                window.Begin(draw);
                if(draw)
                {
                    markerDeadline=Time.realtimeSinceStartupAsDouble+timeout;
                    markers[window.Direct].Prepare(command);
                    markers[window.Mirror].Prepare(water);
                }
            }

            private bool Admit(Camera direct,Camera reflected)
            {
                Validate();
                if(direct!=lens || reflected!=mirror)
                    throw new InvalidOperationException("Watch field changed during presentation.");
                lensView=lens.worldToCameraMatrix;
                lensProjection=lens.projectionMatrix;
                return window.Bind();
            }

            internal void Presented()
            {
                window.Presented();
                if(rendering!=null) failed=true;
                PlantPass.Window.CheckFaces(probeFaces,field.ProbeRendered);
                if(probeFaces!=0)
                    Debug.Log($"PUBLIC CUBE faces={PlantPass.Window.CubeSides} mask={probeFaces} frame={Time.frameCount} pending={field.ProbeInFlight}");
                mirrorView=mirror.worldToCameraMatrix;
                mirrorProjection=mirror.projectionMatrix;
                Validate();
            }

            // Unlike the optional profiling clock, these observations remain
            // active through setup, seeks and drains. Never credit another
            // camera or an automatic pipeline pass as explicit completion.
            private void Starting(ScriptableRenderContext context,Camera camera)
            {
                if(rendering!=null) failed=true;
                // RenderToCubemap is synchronous at the callback boundary. The
                // final mip fences the GPU before another viewer is admitted.
                probePass=!landscape && camera==field.ProbeCapture && field.ProbeCapture!=null;
                if(probePass)
                {
                    if(!RidgeField.ProbeAllowed || PlantPass.Requested!=null || !field.ProbeInFlight ||
                       field.ProbeFace==0 || window.Direct<0 || window.Mirror<0 ||
                       camera.cullingMask!=RidgeField.SurveyMask) failed=true;
                }
                else if((camera!=lens && camera!=mirror) || PlantPass.Requested!=camera || completed!=0)
                    failed=true;
                rendering=camera;
            }

            private void Finished(ScriptableRenderContext context,Camera camera)
            {
                if(rendering!=camera) failed=true;
                if(probePass)
                {
                    if(field.ProbeCapture!=camera) failed=true;
                    probePass=false;
                    try { probeFaces=PlantPass.Window.RecordFace(probeFaces,field.ProbeFace); }
                    catch(InvalidOperationException) { failed=true; }
                }
                else if(PlantPass.Requested==camera) completed++;
                else failed=true;
                rendering=null;
            }

            internal sealed class Marker
            {
                private readonly PlantPass.Window window;
                private readonly int index;
                private RenderTexture? proof;
                private readonly Action<AsyncGPUReadbackRequest> callback;
                private bool retired,issued;
                internal Marker(PlantPass.Window state,int index)
                {
                    window=state;
                    this.index=index;
                    callback=Completed;
                }

                internal void Prepare(RenderTexture source)
                {
                    if(source.dimension!=TextureDimension.Tex2D || source.antiAliasing!=1)
                        throw new InvalidOperationException("Unsupported plant completion target.");
                    if(proof!=null && proof.graphicsFormat!=source.graphicsFormat) Release();
                    if(proof==null)
                    {
                        proof=new RenderTexture(1,1,0,source.graphicsFormat);
                        if(!proof.Create() || proof.graphicsFormat!=source.graphicsFormat)
                            throw new InvalidOperationException("Invalid offscreen plant marker.");
                    }
                }

                internal void Seal(RenderTexture source)
                {
                    if(!source.IsCreated()) throw new InvalidOperationException("Missing plant camera surface.");
                    issued=true;
                    Graphics.CopyTexture(source,0,0,0,0,1,1,proof!,0,0,0,0);
                    var signal=AsyncGPUReadback.Request(proof!,0,callback);
                    if(signal.hasError) throw new InvalidOperationException("Plant marker not accepted.");
                }

                internal void Quarantine()
                {
                    if(window.Held(index)) window.Resolve(index,false);
                }

                private void Completed(AsyncGPUReadbackRequest result)
                {
                    bool proven=result.done && !result.hasError && result.width==1 && result.height==1;
                    window.Resolve(index,proven);
                    Debug.Log($"PILOT CAMERA slot={index} proven={proven} frame={Time.frameCount}");
                    if(!window.Held(index))
                    {
                        issued=false;
                        if(retired) Release();
                    }
                }

                private void Release()
                {
                    if(proof==null) return;
                    proof.Release();
                    UnityEngine.Object.Destroy(proof);
                    proof=null;
                }

                internal void Retire()
                {
                    retired=true;
                    if(!issued) Release();
                }
            }

            internal void Submit(RenderPipeline.StandardRequest request,GpuClock? clock)
            {
                Validate();
                bool river=clock?.River==true;
                float proof=landscapeReceiverProof;
                const string receiver="_RidgeReceiverProof";
                if((!landscape && (river || proof!=0 || Shader.GetGlobalFloat(receiver)!=0)) ||
                   (proof!=0 && (proof!=1 && proof!=2 || clock!=null || Shader.GetGlobalFloat(receiver)!=0)))
                    throw new InvalidOperationException("Invalid, inherited or measured receiver proof.");
                bool requestedMirror=mirror.isActiveAndEnabled;
                if(river && ((!requestedMirror && !clock!.VariableMirror) || Shader.GetGlobalFloat(receiver)!=0))
                    throw new InvalidOperationException("Unexpected river timing input.");
                if(!lens.worldToCameraMatrix.Equals(lensView) || !lens.projectionMatrix.Equals(lensProjection) ||
                   mirror.isActiveAndEnabled && (!mirror.worldToCameraMatrix.Equals(mirrorView) ||
                                                 !mirror.projectionMatrix.Equals(mirrorProjection)))
                    throw new InvalidOperationException("Watch camera changed after plant preflight.");
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
#if CROSSING_COMMAND_LOCAL
                field.Valley.ValidateCommand(lens,mirror);
#endif
                RidgePlanting.LandscapeEnvelope.View(lens,mirror);
                // Only the approved static path defers its plant upload to Watch.
                // The ordinary field already submitted plants and blades in Present.
                if(landscape) field.SubmitSkyViewer();
#endif
                if(mirror.isActiveAndEnabled) Send(mirror,water,true);
                else window.CancelUnsubmitted(window.Take(true));
                Send(lens,command,false);
                submitted=checked(submitted+1);
                if(river) clock!.ConfirmRiverPair(lens,mirror,requestedMirror);

                void Send(Camera camera,RenderTexture surface,bool reflected)
                {
                    int index=window.Take(reflected);
                    var marker=markers[index];
                    completed=0;
                    request.destination=surface;
                    try
                    {
                        if(!river) clock?.Mark(camera,false);
                        Debug.Log($"PILOT CAMERA slot={index} mirror={reflected} begin frame={Time.frameCount}");
                        window.MarkSubmitted(index);
                        PlantPass.Requested=camera;
                        try
                        {
                            if(!reflected && proof!=0)
                            {
                                if(Shader.GetGlobalFloat(receiver)!=0)
                                    throw new InvalidOperationException("Receiver proof inherited at main submission.");
                                try
                                {
                                    Shader.SetGlobalFloat(receiver,proof);
                                    RenderPipeline.SubmitRenderRequest(camera,request);
                                }
                                finally { Shader.SetGlobalFloat(receiver,0); }
                            }
                            else
                            {
                                if(river && reflected) clock!.OpenMirror(camera,lens);
                                RenderPipeline.SubmitRenderRequest(camera,request);
                                if(river && reflected) clock!.CloseMirror(camera);
                            }
                        }
                        finally { PlantPass.Requested=null; }
                        if(!river) clock?.Mark(camera,true);
                        if(failed || completed!=1 || rendering!=null || camera.targetTexture!=surface)
                            throw new InvalidOperationException("Missing, repeated or unexpected Watch pass.");
                        marker.Seal(surface);
                        Debug.Log($"PILOT CAMERA slot={index} marker=sent frame={Time.frameCount}");
                    }
                    catch { marker.Quarantine(); throw; }
                }
            }

            internal bool Pending
            {
                get
                {
                    if(failed || window.Failed || window.Direct!=-1 || window.Mirror!=-1 || rendering!=null)
                        throw new InvalidOperationException("Plant viewer completion failed.");
                    return window.Pending!=0 || field.ProbeInFlight;
                }
            }

            // Ordinary Watch yields between presentations. Advance its desk only
            // after both used slots have proved completion. The supervised study
            // owns its own per-pose waits and ordered image readbacks.
            internal bool WaitForViewer()
            {
                if(landscape || !Pending) return false;
                if(desk.liveDesk) Debug.Log($"LIVE DRAIN frame={Time.frameCount}");
                if(Time.realtimeSinceStartupAsDouble>=markerDeadline)
                    throw new TimeoutException("Ordinary Watch camera markers did not complete.");
                return true;
            }

            internal void ConfirmActive(int cycle,int pov,RidgeMap board)
            {
                Validate();
                if(landscape || failed || field.ProbeInFlight)
                    throw new InvalidOperationException("Unverified active Watch survey.");
                field.ConfirmSurvey(cycle,pov,board);
            }

            internal void Confirm(int rendered)
            {
                Validate();
                if(!landscape) field.ConfirmSurvey();
                if(failed || Pending || submitted<=0 || rendered!=submitted || (landscape && !field.SkyCommandActive))
                    throw new InvalidOperationException("Unverified Watch viewer or camera completions.");
            }

            public void Dispose()
            {
                RenderPipelineManager.beginCameraRendering-=Starting;
                RenderPipelineManager.endCameraRendering-=Finished;
                PlantPass.Admission=null;
                PlantPass.Requested=null;
                desk.watchViewer=null;
                window.WhenIdle(static ()=>PlantPass.Surfaces=null);
                foreach(var marker in markers) WatchReadbackOwner.Attempt(marker.Retire,Debug.LogException);
            }
        }

        private System.Collections.Generic.IEnumerator<object?> RecordWatch(WatchReadbackOwner owner)
        {
            string folder = Setting("OUTPUT");
            int cycles = int.Parse(Setting("CYCLES")), ticks = int.Parse(Setting("TICKS"));
            var replay = Environment.GetEnvironmentVariable("CROSSING_WATCH_REPLAY");
            var source = Environment.GetEnvironmentVariable("CROSSING_WATCH_WORKLOAD");
            bool lobby = replay == null && Setting("LOBBY") == "1";
            var board = RidgeMap.Reference;
            var landscape=Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE");
            var freshRequest=Environment.GetEnvironmentVariable("CROSSING_WATCH_FRESH_MENU");
            freshMenu=freshRequest=="1";
            var originKey = Environment.GetEnvironmentVariable("CROSSING_WATCH_SAME_OPENING_SHA256");
            var initialState = Environment.GetEnvironmentVariable("CROSSING_WATCH_INITIAL_STATE");
            if ((originKey == null) != (initialState == null) ||
                originKey != null && (freshMenu || replay != null || source != null ||
                    landscape != null || Setting("VERIFY_LIVE_ISSUES") != "0"))
                throw new InvalidDataException("A worker opening requires a dedicated live comparison.");
            if(freshRequest!=null && (!freshMenu || !lobby || source!=null ||
                Environment.GetEnvironmentVariable("CROSSING_WATCH_LIVE_DESK")!="1" ||
                Environment.GetEnvironmentVariable("CROSSING_WATCH_SEED")!=null ||
                Environment.GetEnvironmentVariable("CROSSING_WATCH_STARTS")!=null ||
                Environment.GetEnvironmentVariable("CROSSING_STAGE_DRAWS")!=null ||
                Setting("VIEW")!="all" || cycles!=0))
                throw new InvalidDataException("Fresh menu requires one unconfigured live game.");
            int requested = 0, assigned = -1;
            RidgeWatchWorkload? workload = null;
            long validationStart = System.Diagnostics.Stopwatch.GetTimestamp();
            if (source != null)
            {
                if (replay != null || lobby || Setting("VERIFY_LIVE_ISSUES") != "0" || Setting("RECORD") != "1" ||
                    Setting("VIEW") is "west" or "east" || int.Parse(Setting("WARMUP_TICKS")) != ticks)
                    throw new InvalidDataException("A staged workload needs dedicated live cycles.");
                var movement=Environment.GetEnvironmentVariable("CROSSING_WATCH_MOVEMENT");
                var proof=Environment.GetEnvironmentVariable("CROSSING_WATCH_EXPECTED_MOVEMENT");
                if (movement!=null && movement!="1") throw new InvalidDataException("Invalid staged movement selector.");
                var shares=Array.ConvertAll(Setting("OPENING_MOBILES").Split(','),int.Parse);
                workload = RidgeWatchWorkload.Read(source, int.Parse(Setting("ACTIVE")), int.Parse(Setting("SEATS")), ticks, movement=="1",shares);
                if (workload.MovementProof!=proof) throw new InvalidDataException("Movement reference changed.");
                if (proof!=null) Debug.Log("Watch movement proof="+proof);
                if (workload.SourceSha256 != Setting("SOURCE_SHA256") || workload.CanonicalHash != Setting("CANONICAL_HASH") ||
                    workload.Damage != long.Parse(Setting("EXPECTED_DAMAGE")) ||
                    workload.Population.Row()!=Setting("EXPECTED_POPULATION") ||
                    ActivityRow(workload.Activity) != Setting("EXPECTED_ACTIVITY"))
                    throw new InvalidDataException("The staged input changed.");
                Debug.Log(FormattableString.Invariant($"Watch validated hash={workload.SourceSha256} canonical={workload.CanonicalHash} start={workload.OpeningFingerprint} ticks={System.Diagnostics.Stopwatch.GetTimestamp()-validationStart} frequency={System.Diagnostics.Stopwatch.Frequency}"));
            }
            else
            {
                if (replay == null && !freshMenu)
                {
                    int seed = int.Parse(Setting("SEED"));
                    bool compact = Setting("COMPACT") == "1";
                    board = RidgeWatch.LiveBoard(seed, compact, lobby);
                }
                if(!freshMenu)
                {
                    requested = int.Parse(Setting("STARTS"));
                    if(replay==null && (uint)requested>=board.PairedDrawCount)
                        throw new InvalidDataException($"Opening {requested} is outside this survey's {board.PairedDrawCount} paired choices.");
                    side = Setting("WEST") == "FarShore" ? Side.FarShore : Side.Custodians;
                    // LandscapeOnly needs the public survey, before either seat deploys.
                    if (replay == null && landscape == null)
                        board = originKey == null ? RidgeWatch.LiveOpening(board, side) :
                            RidgeWatch.ReadOpening(board, side, Path.Combine(folder, "origin.bin"), originKey);
                }
            }
            var lens = ridge!.Lens;
            // URP inherits an offscreen target's format for the intermediate scene.
            // Match the ordinary PC camera so emission survives until grading.
            if (!lens.allowHDR || QualitySettings.activeColorSpace != ColorSpace.Linear ||
                !(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline) ||
                !pipeline.supportsHDR || pipeline.hdrColorBufferPrecision != HDRColorBufferPrecision._64Bits)
                throw new InvalidOperationException("Watch requires the ordinary linear FP16 scene pipeline.");
            if(landscape==null && (Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE_SHA256")!=null ||
               Environment.GetEnvironmentVariable("CROSSING_WATCH_LANDSCAPE_STUDY")!=null ||
               Environment.GetEnvironmentVariable("CROSSING_WATCH_STUDY_SHA256")!=null ||
               Environment.GetEnvironmentVariable("CROSSING_WATCH_RIVER_QUEUE")!=null))
                throw new InvalidDataException("Unbound landscape controls in ordinary Watch.");
            int width = int.Parse(Setting("WIDTH")), height = int.Parse(Setting("HEIGHT"));
            var preview=Environment.GetEnvironmentVariable("CROSSING_WATCH_LIVE_DESK");
            liveDesk=preview=="1";
            var interval=Environment.GetEnvironmentVariable("CROSSING_WATCH_DESK_INTERVAL");
            if(interval!=null && (interval!="1" || !liveDesk || freshMenu))
                throw new InvalidDataException("Camera intervals require the isolated west desk.");
            if(preview!=null && (!liveDesk || !lobby || landscape!=null || workload!=null || requested!=0 ||
                Setting("WEST")!="FarShore" ||
                !freshMenu && (Setting("SEED")!="905595137" || Setting("VIEW")!="west" ||
                    !DuelView.AdmittedLandscape(board,905595137) || cycles!=1) ||
                Setting("SPEED")!="10" || Setting("COMPACT")!="0" || Setting("RECORD")!="1" ||
                Setting("DEFAULTS")!="1" || Setting("VERIFY_LIVE_ISSUES")!="0" ||
                ticks!=60 || Setting("WARMUP_TICKS")!="60" || width!=1920 || height!=1080 ||
                Setting("LIVE_CENSUS_SHA256").Length!=64 ||
                Environment.GetEnvironmentVariable("CROSSING_WATCH_SEQUENCE")!=null ||
                Environment.GetEnvironmentVariable("CROSSING_GPU_TAGS")=="1"))
                throw new InvalidDataException("Live desk requires a qualified ordinary west lobby, camera and controls.");
            if (!WatchPlantWindow.Supports(landscape!=null,width,height) ||
                width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
                throw new InvalidDataException("Watch surface is outside the measured envelope.");
            var priorTarget = lens.targetTexture;
            var priorActive = RenderTexture.active;
            var priorAspect = lens.aspect;
            var priorDelta = Time.captureDeltaTime;
            var texture = new RenderTexture(width, height, 24, ViewRig.SceneFormat);
            // The owner restores the camera before asking for retirement. If
            // a submitted request outlives Watch, defer only the surface.
            owner.ReleaseTarget = () => PlantPass.RetireSurface(texture);
            if (!texture.Create() || texture.graphicsFormat != ViewRig.SceneFormat || texture.sRGB ||
                texture.width != width || texture.height != height)
                throw new InvalidOperationException("Could not allocate the requested linear FP16 Watch frame.");
            Debug.Log($"Watch camera target {texture.graphicsFormat}, {QualitySettings.activeColorSpace} space");
            owner.RestoreCamera = () =>
            {
                if (replay != null) Time.captureDeltaTime = priorDelta;
                if (RenderTexture.active == texture) RenderTexture.active = priorActive;
                if (!lens || lens.targetTexture != texture) return;
                lens.targetTexture = priorTarget;
                // Watch starts with the ordinary command lens in automatic
                // aspect mode. Do not pin it to the last offscreen shape.
                if (priorTarget) lens.aspect = priorAspect;
                else lens.ResetAspect();
            };
            lens.targetTexture = texture;
            lens.aspect = (float)texture.width / texture.height;
            using var viewerWindow = new WatchPlantWindow(this,texture,landscape!=null);
            var request = new RenderPipeline.StandardRequest();
            // Batch players need explicit URP submissions, including reflection cameras.
            void Submit() => SubmitCameras(null);
            void SubmitCameras(GpuClock? clock)=>viewerWindow.Submit(request,clock);
            void Render() { WatchPresent(true); Submit(); }
            int rendered = 0;
            void Rendered(ScriptableRenderContext context, Camera camera)
            {
                if (camera == lens && camera.targetTexture == texture) rendered++;
            }
            RenderPipelineManager.endCameraRendering += Rendered;
            owner.RemoveObserver = () => RenderPipelineManager.endCameraRendering -= Rendered;
            int pov = Setting("VIEW") switch
            {
                "west" => 0, "east" => 1, "all" => RidgeWatch.All,
                string token when int.TryParse(token,out int seat) && seat>=0 => seat,
                _ => throw new InvalidDataException("Unknown Watch perspective.")
            };
            if(Environment.GetEnvironmentVariable("CROSSING_WATCH_RIVER_QUEUE")!=null &&
                (landscape==null || landscapeReceiverProof!=0))
                throw new InvalidDataException("River queue requires a separate, unmodified landscape run.");
            if(landscape!=null)
            {
                if(!lobby || replay!=null || workload!=null || pov!=RidgeWatch.All ||
                    Environment.GetEnvironmentVariable("CROSSING_WATCH_SEQUENCE")!=null)
                    throw new InvalidDataException("A landscape needs a fresh ordinary draw.");
                using var river=GpuClock.OpenRiver(folder,ridge!);
                void RenderLandscape() { WatchPresent(true); SubmitCameras(river); }
                IEnumerable? frames=null;
                PrepareLandscape(landscape,board,texture,RenderLandscape,()=>rendered,ref frames);
                if(frames==null) throw new InvalidOperationException("Missing private landscape input.");
                foreach(var frame in frames) yield return frame;
                if(river!=null)
                    foreach(var wait in river.Finish(int.Parse(Setting("TIMEOUT")))) yield return wait;
                foreach(var wait in FinishWalkers(folder,"landscape")) yield return wait;
            }
            else if (Environment.GetEnvironmentVariable("CROSSING_WATCH_SEQUENCE") != null)
            {
                IEnumerable? sequence = null;
                PrepareSequence(replay ?? throw new InvalidDataException("A sequence needs a recording."),
                                texture, Submit, () => rendered, ref sequence);
                if (sequence == null) throw new InvalidOperationException("Stage the Watch inspection overlay first.");
                foreach (var frame in sequence) yield return frame;
                foreach (var wait in FinishWalkers(folder,"sequence")) yield return wait;
            }
            else if (replay != null)
            {
                foreach (var frame in ReplayFrames(replay, pov, texture, Render, () => rendered)) yield return frame;
                foreach (var wait in FinishWalkers(folder,"stop")) yield return wait;
            }
            else
            {
                // StartCoroutine runs its first slice synchronously in AfterSceneLoad.
                // Enter the player loop before opening the match. The loading
                // frame can advance without an EndOfFrameAsync callback.
                // Include every cold scene draw in the first live poll.
                yield return null;
                DescribeDevice("start", texture);
                int speed = int.Parse(Setting("SPEED"));
                if (speed < RidgeWatch.Minimum || speed > RidgeWatch.Maximum)
                    throw new ArgumentOutOfRangeException("SPEED");
                int warmup = int.Parse(Setting("WARMUP_TICKS"));
                if (Setting("VERIFY_LIVE_ISSUES") == "1")
                    foreach (var frame in VerifyLiveIssues(folder, board, requested, speed, Render)) yield return frame;
                var listenerProbe = GetComponent<WatchCombatAudio>();
                bool checkCuts = listenerProbe != null && listenerProbe.CheckCuts;
                if (checkCuts && (workload == null || cycles != 1 || pov < 0 || workload.SeatCount < RidgeCapacity.PairedSeats))
                    throw new InvalidDataException("Listener cuts require one private staged cycle and its warmup.");
                using var clock = GpuClock.Open(folder, ridge!);
                var timing = new FrameTiming[1];
                ulong frequency = FrameTimingManager.GetCpuTimerFrequency();
                // Reserve the entire cycle at the requested frame rate, with
                // one second for startup. Formatting during play stalls the
                // observer and distorts the next update's catch-up work.
                int framesPerSecond = Math.Max(Application.targetFrameRate, Duel.Rate);
                int capacity = checked((int)((long)ticks * framesPerSecond * RidgeWatch.Scale /
                    (Duel.Rate * speed)) + framesPerSecond);
                var samples = new FrameSample[Math.Max(32768, capacity)];
                using var draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
                using var triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
                using var receipts = workload == null ? null : new StreamWriter(Path.Combine(folder, "workload.csv"));
                using var ordinary = workload == null && Setting("RECORD") == "1" ?
                    new StreamWriter(Path.Combine(folder, "ordinary.csv")) : null;
                ordinary?.WriteLine("cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,seed,rolledSeed,requested,starts,west,board,surveyStamp,survey,rules,finalFingerprint,fullHash,seatHashes,recordingSha256,population");
                receipts?.WriteLine("cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,moved,events,damage,mobile,finalFingerprint,fullHash,canonicalHash,recordingSha256,movement,combat,economy,directed,sensing,actors,minimum,maximum,steps,actorTicks,population");
                using (var states = new StreamWriter(Path.Combine(folder, "seats.csv")))
                using (var memory = new StreamWriter(Path.Combine(folder, "memory.csv")))
                using (var frames = new StreamWriter(Path.Combine(folder, "frames.csv")))
                {
                    states.WriteLine("cycle,tick,winner,seat,hash");
                    memory.WriteLine("cycle,stage,tick,allocated,reserved,monoUsed,collections");
                    frames.WriteLine("cycle,pollFrame,tick,wallSeconds,rendered,stamp,cpuMs,mainMs,renderMs,gpuMs,collections,draws,triangles,stepMs,reportMs,updateMs,presentMs,submitMs,contacts,events,workerStepMs,workerReportMs,publishMs,workerQueueMs,readyToPollMs,reportAgeMs,presentWaitMs,presentCalledStamp,completeStamp,firstSubmitStamp,gpuEvidence,producerStepBytes,producerReportBytes,nestedStepBytes,nestedReportBytes");
                    // Cycle zero warms shaders and caches. No forced collections.
                    for (int cycle = 0; cycle <= cycles; cycle++)
                    {
                        int used = 0;
                        int target = workload?.EndTick ?? (cycle == 0 ? warmup : ticks);
                        // The first tick is already published by LiveControl setup.
                        // Observe the actual player clock. Never supply elapsed time to the simulation.
                        var measured=interval!=null && cycle==1 ?
                            new (double Begin,double Submitted,double Ready,int Frame,ulong Stamp)[samples.Length] : null;
                        int nextProgress = Duel.Rate * 60;
                        lastFrame = 0;
                        long restoreStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        if(freshMenu)
                            board=OpenFreshMenu(texture,out requested,out _);
                        else if (workload == null)
                        {
                            watch = RidgeWatch.LiveControl(side, board, requested, initialState);
                            initialState ??= watch.InitialState;
                        }
                        else
                        {
                            // Open the same pre-decision checkpoint for every cycle. The
                            // normal worker advances the game using fresh computers or recorded player orders.
                            watch = workload.Open(out audienceCapture);
                            board = watch.Observe(RidgeWatch.All).Layout;
                            if (watch.Playback || watch.Tick != workload.StartTick || watch.Applied != 0 ||
                                watch.DisplayFingerprint != workload.OpeningFingerprint)
                                throw new InvalidDataException("Incorrect staged opening.");
                        }
                        if(watch==null || !watch.CanObserve(pov)) throw new InvalidDataException("Viewer is outside the live roster.");
                        if(workload==null)
                        {
                            int actual=watch.AssignedOpening;
                            if((uint)actual>=board.PairedDrawCount || !watch.AppliedOpening(requested) ||
                               assigned>=0 && assigned!=actual)
                                throw new InvalidDataException("The live game could not use the requested opening pair.");
                            assigned=actual;
                        }
                        watch.LiveStop = target;
                        if (cycle == 0)
                        {
                            if(workload==null)
                                Debug.Log(FormattableString.Invariant($"Watch openings pairedDraws={board.PairedDrawCount} requested={requested} assigned={assigned} stamp={board.SurveyStamp:X16}"));
                            string origin = workload == null
                                ? $"west={side} requested={requested} starts={assigned} pairedDraws={board.PairedDrawCount} seed={OrdinarySeed} compact={Setting("COMPACT")}"
                                : $"seed={workload.Seed} active={workload.Active} startTick={watch.Tick} firstApplied={watch.Applied} openingFingerprint={workload.OpeningFingerprint} sourceSha256={workload.SourceSha256}";
                            string comparison = originKey == null ? "" :
                                $" privateOpening={originKey} initialState={watch.InitialState}";
                            File.WriteAllLines(Path.Combine(folder, "player.txt"), new[] {
                                Application.unityVersion, Application.buildGUID, SystemInfo.deviceModel,
                                SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceVersion,
                                QualitySettings.names[QualitySettings.GetQualityLevel()],
                                $"vSync={QualitySettings.vSyncCount} target={Application.targetFrameRate} size={texture.width}x{texture.height}",
                                $"board={board.Code} stamp={board.SurveyStamp:X16} pov={pov} rules={watch.RulesDigest} seats={watch.SeatCount} paired={watch.Paired} draw={RidgeOutcome.Draw}{comparison}",
                                $"lobby={lobby} speedTenths={speed} rate={Duel.Rate} warmupTicks={warmup} survey={RidgeMap.Version} {origin}",
                                $"graphics={SystemInfo.renderingThreadingMode} workers={Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount}",
                                $"cpuTimerFrequency={frequency}"
                            });
                        }
                        if (workload == null && !freshMenu)
                        {
                            if (Environment.GetEnvironmentVariable("CROSSING_WATCH_RECORD") == "1")
                                audienceCapture = watch.StartRecording();
                            watch.Advance((1000000L + Duel.Rate - 1) / Duel.Rate);
                        }
                        SwitchReport(pov);
                        SetWatchSpeed(speed);
                        if (pov >= 0) WatchBase(pov);
                        MemoryPoint(memory, cycle, "open", watch.Tick);
                        long runStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        // No extra match or alternate world. Keep the normal opening,
                        // then use the same authorized perspective and home controls
                        // at the final live tick while the ordinary worker is stopped.
                        int observedViews=0;
                        bool startEastPan=false;
                        while ((watch.Tick < target || freshMenu && observedViews<3) && watch.Winner < 0)
                        {
                            if(freshMenu && observedViews>0 && pov!=observedViews-1)
                            {
                                viewerWindow.ConfirmActive(cycle,pov,board);
                                pov=observedViews-1;
                                SwitchReport(pov);
                                startEastPan=pov==1;
                            }
                            clock?.Begin(cycle, used);
                            double begin = Time.realtimeSinceStartupAsDouble;
                            WatchUpdate();
                            double updated = Time.realtimeSinceStartupAsDouble;
                            var highland=freshMenu && watch.Tick==target ?
                                ridge!.Valley.InspectHighland(lens,view!) : null;
                            WatchPresent(true);
                            double prepared = Time.realtimeSinceStartupAsDouble;
                            ulong deskStamp=0;
                            if(liveDesk)
                            {
                                // A decorated recording or a pending sky fallback cannot qualify
                                // the live desk. Keep the actual seat, lens, report and plant owner.
                                if(clock!=null || watch.Playback || watchPov!=pov || view==null ||
                                   view.IsAllSeatsObserver!=(freshMenu && pov==RidgeWatch.All) ||
                                   !view.IsAllSeatsObserver && view.Seat!=pov || view.Tick!=watch.Tick ||
                                   view.Contacts.Length==0 || !RidgeField.ProbeAllowed || ValleyComposite.Outstanding ||
                                   !ridge!.AppliedQuality || ridge.CameraPath.DiagnosticPose.HasValue)
                                    throw new InvalidOperationException("Live desk lost its active camera, viewer or ground.");
                                bool framed=true;
                                if(freshMenu && watch.Tick==target)
                                {
                                    if(!activeLedger.HasHome || activeLedger.Seat!=Math.Max(pov,0))
                                        throw new InvalidDataException("Missing live home.");
                                    // SwitchObserver keeps the old lens and cancels any
                                    // incomplete flight. Issue Home only after that cut.
                                    if(startEastPan) { WatchBase(pov); startEastPan=false; }
                                    var focus=ridge.CameraPath.SurveyCentre;
                                    var home=RidgeField.World(activeLedger.HomeX,activeLedger.HomeY,board.Station);
                                    framed=Mathf.Abs(home.x-focus.x)<1 && Mathf.Abs(home.z-focus.z)<1;
                                    if(!framed && (pov!=1 || used>=Duel.Rate*10))
                                        throw new InvalidDataException("The ordinary command lens missed the active home.");
                                }
                                if(watch.Tick==target && framed)
                                {
                                    if(ridge.SurveyPending)
                                        throw new InvalidOperationException("Live desk reflection survey not yet published.");
                                    deskStamp=RenderLiveDesk(cycle,used,pov,texture,folder,Submit);
                                    if(freshMenu)
                                        Debug.Log($"LIVE HIGHLAND pov={pov} tick={watch.Tick} mainCrown={highland!.Read()} pixels=unknown");
                                    observedViews++;
                                }
                                else if(measured!=null)
                                    deskStamp=RenderLiveDesk(cycle,used,pov,texture,folder,Submit,endpoint:false);
                                else Submit();
                            }
                            else SubmitCameras(clock);
                            clock?.CloseFrame(watch.Tick);
                            double submittedAt = Time.realtimeSinceStartupAsDouble;
                            bool valid = RidgeWorkload.ReadTiming(timing);
                            samples[used++] = new FrameSample
                            {
                                Frame = Time.frameCount, Tick = watch.Tick, Wall = Time.realtimeSinceStartupAsDouble,
                                Step = watchStepMs, Read = watchReadMs, Update = (updated - begin) * 1000,
                                WorkerStep = watch.WorkerStepMs, WorkerReport = watch.WorkerReportMs, Publish = watch.PublishMs,
                                ProducerStepBytes = watch.ProducerStepBytes, ProducerReportBytes = watch.ProducerReportBytes,
                                NestedStepBytes = watch.NestedStepBytes, NestedReportBytes = watch.NestedReportBytes,
                                WorkerQueue = watch.WorkerQueueMs, ReadyToPoll = watch.ReadyToPollMs, ReportAge = watch.ReportAgeMs,
                                Present = (prepared - updated) * 1000, Submit = (submittedAt - prepared) * 1000,
                                Contacts = view!.Contacts.Length, Events = view.Events.Length,
                                Rendered = rendered, Native = valid ? timing[0] : default,
                                Collections = GC.CollectionCount(0), Draws = ReadCounter(draws), Triangles = ReadCounter(triangles)
                            };
                            if (watch.Tick >= nextProgress)
                            {
                                Debug.Log(FormattableString.Invariant($"Watch cycle={cycle} tick={watch.Tick} applied={watch.Applied} contacts={view.Contacts.Length} stepMs={watchStepMs:F2} workerStepMs={watch.WorkerStepMs:F2} workerReportMs={watch.WorkerReportMs:F2} wall={submittedAt:F3}"));
                                nextProgress += Duel.Rate * 60;
                            }
                            if (used == samples.Length && watch.Tick < target && watch.Winner < 0)
                                throw new InvalidDataException("Watch exceeded its frame budget. Check the target frame rate.");
                            yield return null;
                            // CheckedWatch resumes only when the paired markers and any
                            // probe have drained, including the last view before Leave().
                            if(measured!=null)
                            {
                                if(viewerWindow.Pending || deskStamp==0)
                                    throw new InvalidOperationException("Incomplete painted Watch interval.");
                                measured[used-1]=(begin,submittedAt,Time.realtimeSinceStartupAsDouble,Time.frameCount,deskStamp);
                            }
                            clock?.CheckFrame();
                        }
                        if(freshMenu && (observedViews!=3 || watch.Tick!=target || pov!=1))
                            throw new InvalidDataException("Incomplete menu audience or seat witnesses.");
                        long proofStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        // A later lobby draw cannot certify the active match.
                        viewerWindow.ConfirmActive(cycle,pov,board);
                        MemoryPoint(memory, cycle, "active", watch.Tick);
                        string[]? packets = ordinary == null ? null : new string[watch.SeatCount];
                        for (int seat = 0; seat < watch.SeatCount; ++seat)
                        {
                            var report = watch.PrivateReport(seat);
                            if (report.IsAllSeatsObserver || report.Seat != seat || report.Tick != watch.Tick ||
                                report.Winner != watch.Winner || report.SeatCount != watch.SeatCount)
                                throw new InvalidDataException("Mismatched final Watch report.");
                            string hash = PacketHash(report);
                            if (packets != null) packets[seat] = hash;
                            states.WriteLine(FormattableString.Invariant(
                                $"{cycle},{report.Tick},{report.Winner},{seat},{hash}"));
                        }
                        states.Flush();
                        if (workload != null)
                        {
                            PreserveWorkload(workload, cycle, pov, receipts!);
                            Debug.Log(FormattableString.Invariant($"Watch costs cycle={cycle} opening={workload.OpeningFingerprint} restoreAndSetup={runStart-restoreStart} live={proofStart-runStart} verifyAndSave={System.Diagnostics.Stopwatch.GetTimestamp()-proofStart}"));
                        }
                        else if (ordinary != null) PreserveOrdinary(cycle, pov, board, requested, assigned, packets!, ordinary);
                        if (checkCuts)
                            foreach (var frame in VerifyListenerCut(listenerProbe!, cycle, pov, Render)) yield return frame;
                        foreach (var wait in FinishWalkers(folder,cycle.ToString())) yield return wait;
                        Leave();
                        for (int idle = 0; idle < 30; idle++) { Render(); yield return null; }
                        MemoryPoint(memory, cycle, "idle", 0);
                        for (int i = 0; i < used; i++) samples[i].Write(frames, cycle, frequency);
                        frames.Flush();
                        if(measured!=null)
                        {
                            for(int i=0;i<used;i++)
                            {
                                var span=measured[i];
                                Debug.Log(FormattableString.Invariant($"HUD INTERVAL frame={samples[i].Frame} tick={samples[i].Tick} stamp={span.Stamp} begin={span.Begin:R} submitted={span.Submitted:R} ready={span.Ready:R} resumed={span.Frame}"));
                            }
                        }
                    }
                }
                if (clock != null)
                    foreach (var wait in clock.Finish(int.Parse(Setting("TIMEOUT")))) yield return wait;
                if (!RidgeOutput.Observed) throw new InvalidOperationException("No observed Watch scene dimensions.");
                DescribeDevice("end", texture);
                if (checkCuts) listenerProbe!.CheckShutdown();
            }
            // Retire a final synchronous turn even if no loop yielded afterward.
            double markerDeadline=Time.realtimeSinceStartupAsDouble+int.Parse(Setting("TIMEOUT"));
            while(viewerWindow.Pending)
            {
                if(Time.realtimeSinceStartupAsDouble>=markerDeadline)
                    throw new TimeoutException("Offscreen plant markers did not complete.");
                yield return null;
            }
            viewerWindow.Confirm(rendered);
        }
    }
}
#endif
