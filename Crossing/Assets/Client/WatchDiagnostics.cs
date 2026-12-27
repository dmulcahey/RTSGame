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
            int tick = live.Tick, applied = live.Applied;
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
                    watchPov != seat || view == null || view.PublicAudience || view.Tick != tick || view.Seat != seat ||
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
            while (company.Metal.Pending != 0)
            {
                if (Time.realtimeSinceStartupAsDouble >= deadline)
                    throw new TimeoutException("Outstanding Metal instance readers.");
                yield return null;
            }
            var report = company.Metal;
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

        private void PreserveOrdinary(int cycle, int pov, RidgeMap board, int starts, string[] packets, StreamWriter receipts)
        {
            var live = watch ?? throw new InvalidOperationException("Missing live Watch.");
            if (watchPov != pov || view == null || view.Tick != live.Tick ||
                (view.PublicAudience ? RidgeWatch.All : view.Seat) != pov)
                throw new InvalidDataException("The displayed live perspective changed.");
            PreserveWatch($"cycle-{cycle}.rcm", verify: (saved, bytes) =>
            {
                var replay = live.VerifyOrdinary(saved, board, side, starts, out int decisions, out string fullHash);
                for (int seat = 0; seat < replay.SeatCount; seat++)
                    if (PacketHash(replay.View(seat)) != packets[seat])
                        throw new InvalidDataException($"Watch packet disagrees with the replay at seat {seat}.");
                receipts.WriteLine(FormattableString.Invariant(
                    $"{cycle},{saved.StartTick},{saved.EndTick},{live.Applied},{live.Winner},{watchPov},{live.SpeedTenths},{saved.Staged},Watch,{decisions},{saved.InputCount-decisions},{Setting("SEED")},{saved.Seed},{starts},{side},{board.Code},{board.BoardVersion},{replay.Config.Digest},{saved.FinalFingerprint},{fullHash},{string.Join("|", packets)},{WatchDigest(bytes)}"));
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
                (view.PublicAudience ? RidgeWatch.All : view.Seat) != pov)
                throw new InvalidDataException("The displayed staged perspective changed.");
            // The same validator compares the live journal's canonical body, including
            // all decisions and their acceptance, with the .NET cut. DEFLATE may differ.
            var history = workload.Validate(live, journal, out var activity);
            var full = live.Observe(RidgeWatch.All);
            var path = Path.Combine(Setting("OUTPUT"), $"cycle-{cycle}.rcm");
            File.WriteAllBytes(path, history.Encode());
            var bytes = workload.ReadCompletedCycle(path);
            receipts.WriteLine(FormattableString.Invariant(
                $"{cycle},{history.StartTick},{history.EndTick},{live.Applied},{live.Winner},{watchPov},{live.SpeedTenths},{history.Staged},{workload.Controller},{workload.Decisions},{workload.Controllers},{workload.Moved(full)},{workload.EventDelta(full)},{live.WorkloadDamage},{workload.Mobile(full)},{history.FinalFingerprint},{workload.FullDigest(full)},{workload.CanonicalHash},{WatchDigest(bytes)},{ActivityRow(activity)}"));
            receipts.Flush();
            audienceCapture = null;
            journal.Dispose();
        }

        // The optional Atlas overlay is installed only in a disposable diagnostic project.
        partial void PrepareSequence(string source, RenderTexture target, Action submit,
                                     Func<int> rendered, ref IEnumerable? sequence);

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
                Debug.Log(FormattableString.Invariant($"Watch profile defaults={defaults} initial={initial} hdr={local.HdrMode} target={local.TargetFps(double.NaN)} pairedDraws={RidgeMap.PairedDrawCount}"));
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

        private System.Collections.Generic.IEnumerator<object?> RecordWatch(WatchReadbackOwner owner)
        {
            string folder = Setting("OUTPUT");
            int cycles = int.Parse(Setting("CYCLES")), ticks = int.Parse(Setting("TICKS"));
            var replay = Environment.GetEnvironmentVariable("CROSSING_WATCH_REPLAY");
            var source = Environment.GetEnvironmentVariable("CROSSING_WATCH_WORKLOAD");
            bool lobby = replay == null && Setting("LOBBY") == "1";
            var board = RidgeMap.Reference;
            int starts = 0;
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
                workload = RidgeWatchWorkload.Read(source, int.Parse(Setting("ACTIVE")), int.Parse(Setting("SEATS")), ticks, movement=="1");
                if (workload.MovementProof!=proof) throw new InvalidDataException("Movement reference changed.");
                if (proof!=null) Debug.Log("Watch movement proof="+proof);
                if (workload.SourceSha256 != Setting("SOURCE_SHA256") || workload.CanonicalHash != Setting("CANONICAL_HASH") ||
                    workload.Damage != long.Parse(Setting("EXPECTED_DAMAGE")) ||
                    ActivityRow(workload.Activity) != Setting("EXPECTED_ACTIVITY"))
                    throw new InvalidDataException("The staged input changed.");
                Debug.Log(FormattableString.Invariant($"Watch validated hash={workload.SourceSha256} canonical={workload.CanonicalHash} start={workload.OpeningFingerprint} ticks={System.Diagnostics.Stopwatch.GetTimestamp()-validationStart} frequency={System.Diagnostics.Stopwatch.Frequency}"));
            }
            else
            {
                if (replay == null)
                {
                    if (int.Parse(Setting("PAIRED_DRAWS")) != RidgeMap.PairedDrawCount)
                        throw new InvalidDataException("The paired deployment catalogue changed.");
                    int seed = int.Parse(Setting("SEED"));
                    bool compact = Setting("COMPACT") == "1";
                    board = RidgeWatch.LiveBoard(seed, compact, lobby);
                }
                starts = int.Parse(Setting("STARTS"));
                side = Setting("WEST") == "FarShore" ? Side.FarShore : Side.Custodians;
            }
            var lens = ridge!.Lens;
            // URP inherits an offscreen target's format for the intermediate scene.
            // Match the ordinary PC camera so emission survives until grading.
            if (!lens.allowHDR || QualitySettings.activeColorSpace != ColorSpace.Linear ||
                !(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline) ||
                !pipeline.supportsHDR || pipeline.hdrColorBufferPrecision != HDRColorBufferPrecision._64Bits)
                throw new InvalidOperationException("Watch requires the ordinary linear FP16 scene pipeline.");
            int width = int.Parse(Setting("WIDTH")), height = int.Parse(Setting("HEIGHT"));
            if (width < 1 || height < 1 || width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
                throw new InvalidDataException("Watch surface exceeds the device texture dimensions.");
            var priorTarget = lens.targetTexture;
            var priorActive = RenderTexture.active;
            var priorAspect = lens.aspect;
            var priorDelta = Time.captureDeltaTime;
            var texture = new RenderTexture(width, height, 24, ViewRig.SceneFormat);
            owner.DestroyTarget = () => Destroy(texture);
            owner.ReleaseTarget = texture.Release;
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
            var cameras = GetComponentsInChildren<Camera>(true).OrderBy(c => c.depth).ToArray();
            var request = new RenderPipeline.StandardRequest();
            // Batch players need explicit URP submissions, including reflection cameras.
            void Submit() => SubmitCameras(null);
            void SubmitCameras(GpuClock? clock)
            {
                foreach(var camera in cameras)
                {
                    if(!camera.enabled || !camera.targetTexture) continue;
                    request.destination = camera.targetTexture;
                    clock?.Mark(camera, false);
                    RenderPipeline.SubmitRenderRequest(camera, request);
                    clock?.Mark(camera, true);
                }
            }
            void Render() { LateUpdate(); Submit(); }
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
            if (Environment.GetEnvironmentVariable("CROSSING_WATCH_SEQUENCE") != null)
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
                    foreach (var frame in VerifyLiveIssues(folder, board, starts, speed, Render)) yield return frame;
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
                ordinary?.WriteLine("cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,seed,rolledSeed,starts,west,board,survey,rules,finalFingerprint,fullHash,seatHashes,recordingSha256");
                receipts?.WriteLine("cycle,startTick,endTick,applied,winner,pov,speedTenths,staged,controller,decisions,controllers,moved,events,damage,mobile,finalFingerprint,fullHash,canonicalHash,recordingSha256,movement,combat,economy,directed,sensing,actors,minimum,maximum,steps,actorTicks");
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
                        int nextProgress = Duel.Rate * 60;
                        lastFrame = 0;
                        long restoreStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        if (workload == null)
                            watch = RidgeWatch.LiveControl(side, board, starts);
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
                        if(!watch.CanObserve(pov)) throw new InvalidDataException("Viewer is outside the live roster.");
                        watch.LiveStop = target;
                        if (cycle == 0)
                        {
                            string origin = workload == null
                                ? $"west={side} starts={starts} seed={Setting("SEED")} compact={Setting("COMPACT")}"
                                : $"seed={workload.Seed} active={workload.Active} startTick={watch.Tick} firstApplied={watch.Applied} openingFingerprint={workload.OpeningFingerprint} sourceSha256={workload.SourceSha256}";
                            File.WriteAllLines(Path.Combine(folder, "player.txt"), new[] {
                                Application.unityVersion, Application.buildGUID, SystemInfo.deviceModel,
                                SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceVersion,
                                QualitySettings.names[QualitySettings.GetQualityLevel()],
                                $"vSync={QualitySettings.vSyncCount} target={Application.targetFrameRate} size={texture.width}x{texture.height}",
                                $"board={board.Code} pov={pov} rules={watch.RulesDigest} seats={watch.SeatCount} paired={watch.Paired} draw={RidgeOutcome.Draw}",
                                $"lobby={lobby} speedTenths={speed} rate={Duel.Rate} warmupTicks={warmup} survey={board.BoardVersion} {origin}",
                                $"graphics={SystemInfo.renderingThreadingMode} workers={Unity.Jobs.LowLevel.Unsafe.JobsUtility.JobWorkerCount}",
                                $"cpuTimerFrequency={frequency}"
                            });
                        }
                        if (workload == null)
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
                        while (watch.Tick < target && watch.Winner < 0)
                        {
                            clock?.Begin(cycle, used);
                            double begin = Time.realtimeSinceStartupAsDouble;
                            WatchUpdate();
                            double updated = Time.realtimeSinceStartupAsDouble;
                            LateUpdate();
                            double prepared = Time.realtimeSinceStartupAsDouble;
                            SubmitCameras(clock);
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
                            clock?.CheckFrame();
                        }
                        long proofStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        MemoryPoint(memory, cycle, "active", watch.Tick);
                        string[]? packets = ordinary == null ? null : new string[watch.SeatCount];
                        for (int seat = 0; seat < watch.SeatCount; ++seat)
                        {
                            var report = watch.PrivateReport(seat);
                            if (report.PublicAudience || report.Seat != seat || report.Tick != watch.Tick ||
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
                        else if (ordinary != null) PreserveOrdinary(cycle, pov, board, starts, packets!, ordinary);
                        if (checkCuts)
                            foreach (var frame in VerifyListenerCut(listenerProbe!, cycle, pov, Render)) yield return frame;
                        foreach (var wait in FinishWalkers(folder,cycle.ToString())) yield return wait;
                        Leave();
                        for (int idle = 0; idle < 30; idle++) { Render(); yield return null; }
                        MemoryPoint(memory, cycle, "idle", 0);
                        for (int i = 0; i < used; i++) samples[i].Write(frames, cycle, frequency);
                        frames.Flush();
                    }
                }
                if (clock != null)
                    foreach (var wait in clock.Finish(int.Parse(Setting("TIMEOUT")))) yield return wait;
                if (!RidgeOutput.Observed) throw new InvalidOperationException("No observed Watch scene dimensions.");
                DescribeDevice("end", texture);
                if (checkCuts) listenerProbe!.CheckShutdown();
            }
        }
    }
}
#endif
