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
        private readonly Local settings;
        private readonly UniversalRenderPipelineAsset pipeline;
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

        internal RidgeOutput(ViewRig view, Local local)
        {
            if (current != null) throw new InvalidOperationException("A desk already owns the presentation surface.");
            pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset ??
                throw new InvalidOperationException("Ridge requires the active desktop URP asset.");
            settings = local;
            rig = view;
            originalRate = Application.targetFrameRate;
            originalSync = QualitySettings.vSyncCount;
            originalScale = pipeline.renderScale;
            renderPassEvent = RenderPassEvent.AfterRenderingOpaques;
            current = this;
            settings.OutputChanged += Invalidate;
            RenderPipelineManager.beginCameraRendering += BeginCamera;
            Update(1);
        }

        internal static void Pace(Local settings, double refresh)
        {
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = settings.TargetFps(refresh);
        }

        private void Invalidate() => changed = true;
        internal void Update(float scale)
        {
            bool display = generation != RidgeDisplay.Generation;
            if (!changed && !display && scale == requested) return;
            generation = RidgeDisplay.Generation;
            bool quality = settings[Local.Quality] != 0;
            if (changed || display) Pace(settings, RidgeDisplay.RefreshHz);
            if (rig.Quality != quality) rig.SetQuality(quality);
            requested = scale;
            pipeline.renderScale = scale;
            rig.CutHistory();
            inspect = true;
            changed = false;
        }

        private void BeginCamera(ScriptableRenderContext context, Camera camera)
        {
            if (inspect && camera == rig.Tactical)
                camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(this);
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var data = frame.Get<UniversalCameraData>();
            if (data.camera != rig.Tactical || current != this) return;
            var target = data.cameraTargetDescriptor;
            Scale = data.renderScale;
            Width = target.width;
            Height = target.height;
            inspect = false;
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            Debug.Log(FormattableString.Invariant($"Watch scene requested={requested:R} scale={Scale:R} width={Width} height={Height} format={target.graphicsFormat} generation={++sequence}"));
#endif
        }

        public void Dispose()
        {
            if (current != this) return;
            settings.OutputChanged -= Invalidate;
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            if (pipeline) pipeline.renderScale = originalScale;
            QualitySettings.vSyncCount = originalSync;
            Application.targetFrameRate = originalRate;
            current = null;
            Scale = 1;
            Width = Height = 0;
        }
    }
}
