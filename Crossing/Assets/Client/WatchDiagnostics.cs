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
                var desk = new GameObject("Watch diagnostics").AddComponent<DuelDesk>();
                desk.transform.SetParent(fieldOwner.transform, false);
                desk.enabled = false;
                desk.Open(fieldOwner, "", () => {});
                desk.StartCoroutine(desk.CheckedWatch());
            }
            catch (Exception error) { Debug.LogException(error); Application.Quit(2); }
        }

        private static string Setting(string name) =>
            Environment.GetEnvironmentVariable("CROSSING_WATCH_" + name) ?? throw new ArgumentException(name);

        private static void MemoryPoint(StreamWriter stream, int cycle, string stage, int tick)
        {
            stream.WriteLine($"{cycle},{stage},{tick},{Profiler.GetTotalAllocatedMemoryLong()},{Profiler.GetTotalReservedMemoryLong()},{Profiler.GetMonoUsedSizeLong()},{GC.CollectionCount(0)}");
            stream.Flush();
        }

        private struct FrameSample
        {
            internal int Frame, Tick, Rendered, Collections;
            internal double Wall;
            internal FrameTiming Native;
            internal long Draws, Triangles;

            internal void Write(StreamWriter file, int cycle)
            {
                file.WriteLine(FormattableString.Invariant($"{cycle},{Frame},{Tick},{Wall:R},{Rendered},{(ulong)Native.frameStartTimestamp},{Native.cpuFrameTime:R},{Native.cpuMainThreadFrameTime:R},{Native.cpuRenderThreadFrameTime:R},{Native.gpuFrameTime:R},{Collections},{Draws},{Triangles}"));
            }
        }

        private static long ReadCounter(ProfilerRecorder recorder) =>
            recorder.Valid && recorder.Count > 0 ? recorder.LastValue : -1;

        // Compare ordinary private packets with the checks worker outside the timed loop.
        private static string PacketHash(DuelView report)
        {
            using var bytes = new MemoryStream();
            using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true))
                DiagnosticPacket.Write(writer, report);
            return WatchDigest(bytes.ToArray()).ToUpperInvariant();
        }

        // The optional Atlas overlay is installed only in a disposable diagnostic project.
        partial void PrepareSequence(string source, RenderTexture target, Action submit,
                                     Func<int> rendered, ref IEnumerable? sequence);

        private IEnumerator RecordWatch()
        {
            string folder = Setting("OUTPUT");
            int cycles = int.Parse(Setting("CYCLES")), ticks = int.Parse(Setting("TICKS"));
            var replay = Environment.GetEnvironmentVariable("CROSSING_WATCH_REPLAY");
            var board = replay == null ? RidgeMap.Generate(int.Parse(Setting("SEED")), Setting("COMPACT") == "1") : RidgeMap.Reference;
            int starts = int.Parse(Setting("STARTS"));
            side = Setting("WEST") == "FarShore" ? Side.FarShore : Side.Custodians;
            var lens = ridge!.Lens;
            // URP inherits an offscreen target's format for the intermediate scene.
            // Match the ordinary PC camera so emission survives until grading.
            var color = SystemInfo.GetGraphicsFormat(DefaultFormat.LDR);
            if (lens.allowHDR && GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline
                && pipeline.supportsHDR)
            {
                bool packed = !Graphics.preserveFramebufferAlpha
                    && pipeline.hdrColorBufferPrecision == HDRColorBufferPrecision._32Bits
                    && SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.Blend);
                color = packed ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R16G16B16A16_SFloat;
            }
            var texture = new RenderTexture(1440, 900, 24, color);
            if (!texture.Create()) throw new InvalidOperationException("Could not allocate the Watch frame.");
            Debug.Log($"Watch camera target {texture.graphicsFormat}, {QualitySettings.activeColorSpace} space");
            lens.targetTexture = texture;
            lens.aspect = (float)texture.width / texture.height;
            var cameras = GetComponentsInChildren<Camera>(true).OrderBy(c => c.depth).ToArray();
            var request = new RenderPipeline.StandardRequest();
            // Batch players need explicit URP submissions, including reflection cameras.
            void Submit()
            {
                foreach(var camera in cameras)
                {
                    if(!camera.enabled || !camera.targetTexture) continue;
                    request.destination = camera.targetTexture;
                    RenderPipeline.SubmitRenderRequest(camera, request);
                }
            }
            void Render() { LateUpdate(); Submit(); }
            int rendered = 0;
            void Rendered(ScriptableRenderContext context, Camera camera)
            {
                if (camera == lens && camera.targetTexture == texture) rendered++;
            }
            RenderPipelineManager.endCameraRendering += Rendered;
            int pov = Setting("VIEW") switch { "west" => 0, "east" => 1, _ => RidgeWatch.All };
            if (Environment.GetEnvironmentVariable("CROSSING_WATCH_SEQUENCE") != null)
            {
                IEnumerable? sequence = null;
                PrepareSequence(replay ?? throw new InvalidDataException("A sequence needs a recording."),
                                texture, Submit, () => rendered, ref sequence);
                if (sequence == null) throw new InvalidOperationException("Stage the Watch inspection overlay first.");
                foreach (var frame in sequence) yield return frame;
            }
            else if (replay != null)
            {
                foreach (var frame in ReplayFrames(replay, pov, texture, Render, () => rendered)) yield return frame;
            }
            else
            {
                var timing = new FrameTiming[1];
                var samples = new FrameSample[32768];
                using var draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
                using var triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");
                using (var states = new StreamWriter(Path.Combine(folder, "seats.csv")))
                using (var memory = new StreamWriter(Path.Combine(folder, "memory.csv")))
                using (var frames = new StreamWriter(Path.Combine(folder, "frames.csv")))
                {
                    states.WriteLine("cycle,tick,winner,west,east");
                    memory.WriteLine("cycle,stage,tick,allocated,reserved,monoUsed,collections");
                    frames.WriteLine("cycle,pollFrame,tick,wallSeconds,rendered,stamp,cpuMs,mainMs,renderMs,gpuMs,collections,draws,triangles");
                    // Cycle zero warms shaders and caches. No forced collections.
                    for (int cycle = 0; cycle <= cycles; cycle++)
                    {
                        int used = 0;
                        lastFrame = 0;
                        watch = RidgeWatch.LiveControl(side, board, starts);
                        if (cycle == 0)
                        {
                            File.WriteAllLines(Path.Combine(folder, "player.txt"), new[] {
                                Application.unityVersion, Application.buildGUID, SystemInfo.deviceModel,
                                SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceVersion,
                                QualitySettings.names[QualitySettings.GetQualityLevel()],
                                $"vSync={QualitySettings.vSyncCount} target={Application.targetFrameRate} size={texture.width}x{texture.height}",
                                $"board={board.Code} pov={pov} west={side} starts={starts} rules={watch.RulesDigest}",
                                $"cpuTimerFrequency={FrameTimingManager.GetCpuTimerFrequency()}"
                            });
                        }
                        if (Environment.GetEnvironmentVariable("CROSSING_WATCH_RECORD") == "1")
                            liveDiagnostic = watch.StartRecording();
                        watch.Advance((1000000L + Duel.Rate - 1) / Duel.Rate);
                        SwitchReport(pov);
                        if (pov >= 0) WatchBase(pov);
                        MemoryPoint(memory, cycle, "open", watch.Tick);
                        while (watch.Tick < ticks && watch.Winner < 0)
                        {
                            WatchUpdate();
                            Render();
                            FrameTimingManager.CaptureFrameTimings();
                            bool valid = FrameTimingManager.GetLatestTimings(1, timing) == 1;
                            samples[used++] = new FrameSample
                            {
                                Frame = Time.frameCount, Tick = watch.Tick, Wall = Time.realtimeSinceStartupAsDouble,
                                Rendered = rendered, Native = valid ? timing[0] : default,
                                Collections = GC.CollectionCount(0), Draws = ReadCounter(draws), Triangles = ReadCounter(triangles)
                            };
                            // Short timing runs do all string formatting outside the measured interval.
                            if (used == samples.Length)
                            {
                                for (int i = 0; i < used; i++) samples[i].Write(frames, cycle);
                                used = 0;
                            }
                            yield return null;
                        }
                        MemoryPoint(memory, cycle, "active", watch.Tick);
                        states.WriteLine($"{cycle},{watch.Tick},{watch.Winner},{PacketHash(watch.PrivateReport(0))},{PacketHash(watch.PrivateReport(1))}");
                        states.Flush();
                        PreserveWatch($"cycle-{cycle}.rcm");
                        Leave();
                        for (int idle = 0; idle < 30; idle++) { Render(); yield return null; }
                        MemoryPoint(memory, cycle, "idle", 0);
                        for (int i = 0; i < used; i++) samples[i].Write(frames, cycle);
                        frames.Flush();
                    }
                }
            }
            RenderPipelineManager.endCameraRendering -= Rendered;
            lens.targetTexture = null;
            texture.Release();
            Destroy(texture);
            Application.Quit(0);
        }
    }
}
#endif
