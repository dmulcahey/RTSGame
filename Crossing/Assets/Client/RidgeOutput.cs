#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Local=Crossing.RidgeLocalSettings;

namespace Crossing
{
    // Only the active desk owns the desktop pipeline settings. Render scale
    // affects the scene. The presentation surface, HUD and pointer keep their
    // native dimensions. Check what URP actually selected at each transition.
    internal sealed class RidgeOutput : ScriptableRenderPass, IDisposable
    {
        private static RidgeOutput? current;
        private readonly ViewRig rig;
        private readonly RidgeField field;
        // Camera scopes also end after failed culling. A recorded graph
        // may be abandoned before execution and still receive cleanup.
        private readonly object identity=new();
        private sealed class Receipt
        {
            internal object Owner=null!;
            internal ulong Sequence;
            internal int Frame;
        }

        internal struct InputPass
        {
            private enum Stage { None, Armed, Begun, Recorded, Executed, Finished }
            private Stage stage;
            private int frame;
            private ulong sequence;
            internal void Arm(int value,ulong sample)
            { frame=value; sequence=sample; stage=Stage.Armed; }
            internal bool Begin(int value)
            {
                stage=stage==Stage.Armed && frame==value ? Stage.Begun : Stage.None;
                return stage==Stage.Begun;
            }
            internal ulong Record(int value)
            {
                if(stage!=Stage.Begun || frame!=value) return 0;
                stage=Stage.Recorded;
                return sequence;
            }
            internal void Execute(int value,ulong sample)
            {
                if(stage==Stage.Recorded && value==frame && sample==sequence) stage=Stage.Executed;
            }
            internal void Finish(int value)
            {
                if(stage==Stage.Executed && frame==value) stage=Stage.Finished;
            }
            internal void Observe(LogType type)
            {
                if(stage is Stage.None or Stage.Armed) return;
                if(type is LogType.Error or LogType.Exception or LogType.Assert) stage=Stage.None;
            }
            internal bool Consume(int value,ulong sample)
            {
                bool accept=stage==Stage.Finished && frame==value && sequence==sample;
                stage=Stage.None;
                return accept;
            }
        }
        private readonly Local settings;
        private readonly UniversalRenderPipelineAsset pipeline;
        private readonly RidgeUpscaling upscaling;
        private readonly int originalRate, originalSync;
        private readonly float originalScale;
        private uint generation;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
        private ulong sequence;
#endif
        private float requested = 1;
        private bool inspect, changed = true;
        internal static float Scale { get; private set; } = 1;
        internal static bool Observed => current != null && !current.inspect;
        internal static int Width { get; private set; }
        internal static int Height { get; private set; }
        internal static string Filter => current?.upscaling.Description ?? "Native";

        internal RidgeOutput(ViewRig view, Local local,RidgeField field)
        {
            if (current != null) throw new InvalidOperationException("A desk already owns the presentation surface.");
            pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset ??
                throw new InvalidOperationException("Ridge requires the active desktop URP asset.");
            settings = local;
            rig = view;
            this.field=field;
            upscaling = new RidgeUpscaling(rig.Tactical);
            originalRate = Application.targetFrameRate;
            originalSync = QualitySettings.vSyncCount;
            originalScale = pipeline.renderScale;
            renderPassEvent = RenderPassEvent.AfterRendering;
            current = this;
            settings.OutputChanged += Invalidate;
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            RenderPipelineManager.endCameraRendering += EndCamera;
            Application.logMessageReceived += ObserveCameraError;
            Update(1, null);
        }

        internal static void Pace(Local settings, double refresh)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = settings.TargetFps(refresh);
        }

        private void Invalidate() => changed = true;
        internal void Update(float scale, DuelView? report)
        {
            // A lobby or closed match has no authorized history to reuse.
            if (report == null) scale = 1;
            upscaling.Update(report, scale);
            bool display = generation != RidgeDisplay.Generation;
            if (!changed && !display && scale == requested) return;
            generation = RidgeDisplay.Generation;
            bool quality = settings[Local.Quality] != 0;
            if (changed || display) Pace(settings, RidgeDisplay.RefreshHz);
            if (rig.Quality != quality) rig.SetQuality(quality);
            requested = scale;
            rig.CutHistory();
            inspect = true;
            changed = false;
        }

        private void BeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera != rig.Tactical) return;
            bool armed=field.InputPass.Begin(Time.frameCount);
            // The reflection has its own target and pressure control. Leaving
            // a reduced pipeline scale on it would apply that reduction twice.
            if (requested < 1) upscaling.Begin(pipeline, requested);
            if (armed || inspect)
                camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }

        // URP logs and swallows graph exceptions, clearing the command
        // buffer even if the final scene pass ran. Fail closed only inside
        // the tactical attempt. No messages or stack traces are retained.
        private void ObserveCameraError(string _,string __,LogType type) => field.InputPass.Observe(type);

        private void EndCamera(ScriptableRenderContext context, Camera camera)
        {
            if (camera == rig.Tactical) upscaling.End();
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var data = frame.Get<UniversalCameraData>();
            if (data.camera != rig.Tactical || current != this) return;
            int number=Time.frameCount;
            ulong sample=field.InputPass.Record(number);
            if(sample!=0)
            {
                // After the final scene blit, including when inspection is
                // off. No GPU commands, attachments or readback. This proves
                // CPU graph execution through this point only.
                using var builder=graph.AddUnsafePass<Receipt>("Ridge input submission",out var receipt,profilingSampler);
                receipt.Owner=identity;
                receipt.Frame=number;
                receipt.Sequence=sample;
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (Receipt stamp,UnsafeGraphContext _) =>
                {
                    var output=current;
                    if(output!=null && ReferenceEquals(stamp.Owner,output.identity))
                        output.field.InputPass.Execute(stamp.Frame,stamp.Sequence);
                });
            }
            if(!inspect) return;
            var target = data.cameraTargetDescriptor;
            Scale = data.renderScale;
            Width = target.width;
            Height = target.height;
            inspect = false;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Debug.Log(FormattableString.Invariant($"Watch scene requested={requested:R} scale={Scale:R} width={Width} height={Height} format={target.graphicsFormat} generation={++sequence}"));
#endif
        }

        public override void OnCameraCleanup(CommandBuffer cmd)
        {
            if(current==this) field.InputPass.Finish(Time.frameCount);
        }

        public void Dispose()
        {
            if (current != this) return;
            settings.OutputChanged -= Invalidate;
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            RenderPipelineManager.endCameraRendering -= EndCamera;
            Application.logMessageReceived -= ObserveCameraError;
            upscaling.Dispose();
            if (pipeline) pipeline.renderScale = originalScale;
            QualitySettings.vSyncCount = originalSync;
            Application.targetFrameRate = originalRate;
            current = null;
            Scale = 1;
            Width = Height = 0;
        }
    }
}
