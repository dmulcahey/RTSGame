#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
#if UNITY_STANDALONE_OSX
using UnityEngine.Rendering.MetalFX;
#endif

namespace Crossing
{
    // URP selects a filter for the pipeline, but history, exposure and motion
    // belong to a single camera. Borrow the pipeline only during that render.
    internal sealed class RidgeUpscaling : ScriptableRenderPass, IDisposable
    {
        private readonly Camera lens;
        private DuelView? report;
        private RidgeMetalHistory? history;
        private UniversalRenderPipelineAsset? active;
        private UniversalRenderPipeline? owner;
        private float savedScale;
        private string? previous;
        private DepthTextureMode added;
        private bool pending;
        internal string Description { get; private set; } = "Native";
#if UNITY_STANDALONE_OSX
        private readonly MetalFXTemporalUpscaler device = new();
#endif

        internal RidgeUpscaling(Camera camera)
        {
            lens = camera;
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing;
            ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Motion);
        }

        internal static bool Fits(in UpscalerResolutionInfo limits, Vector2Int size) =>
            size.x > 0 && size.y > 0 && limits.constraint switch
            {
                UpscalerResolutionConstraint.None => true,
                UpscalerResolutionConstraint.Fixed => size == limits.qualityModeResolution,
                UpscalerResolutionConstraint.Range =>
                    size.x >= limits.minResolution.x && size.y >= limits.minResolution.y &&
                    size.x <= limits.maxResolution.x && size.y <= limits.maxResolution.y,
                _ => false
            };

        internal void Update(DuelView? next, float scale)
        {
            // Restore even after an interrupted render with no end callback.
            if (active != null) End();
            report = scale < 1 ? next : null;
            if (report == null)
            {
                Retire();
                Description = "Native";
                return;
            }
#if UNITY_STANDALONE_OSX
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Metal &&
                lens.GetUniversalAdditionalCameraData().renderPostProcessing &&
                !lens.orthographic && !lens.allowDynamicResolution && device.isSupportedOnDevice)
            {
                var display = new Vector2Int(lens.pixelWidth, lens.pixelHeight);
                var size = new Vector2Int((int)(display.x * scale), (int)(display.y * scale));
                // MetalFX reports device bounds independently of presets.
                if (display.x > 0 && display.y > 0 && Fits(device.GetResolutionInfo(display, null!), size))
                {
                    if (history == null)
                    {
                        history = new RidgeMetalHistory(lens);
                        added = (DepthTextureMode.Depth | DepthTextureMode.MotionVectors) & ~lens.depthTextureMode;
                        lens.depthTextureMode |= added;
                        Description = "MetalFX pending";
                    }
                    return;
                }
                Description = "Spatial (scale outside MetalFX range)";
            }
            else
#endif
                Description = "Spatial (temporal unavailable)";
            Retire();
        }

        internal void Begin(UniversalRenderPipelineAsset pipeline, float scale)
        {
            if (active != null) throw new InvalidOperationException("Overlapping scene render.");
            active = pipeline;
            savedScale = pipeline.renderScale;
            try
            {
                pipeline.renderScale = scale;
                if (history == null || report == null) return;
                if (RenderPipelineManager.currentPipeline is UniversalRenderPipeline urp)
                {
                    // Save the actual prior selection. An unknown third-party
                    // filter cannot be safely restored or temporarily replaced.
                    previous = RidgeMetalHistory.RestoreId(urp.activeUpscalerName, urp.availableUpscalerIds);
                    if (previous != null)
                    {
                        owner = urp;
                        if (urp.SetUpscaler(RidgeMetalHistory.Temporal))
                        {
                            var data = lens.GetUniversalAdditionalCameraData();
                            history.Prepare(report, false, scale);
                            pending = true;
                            history.Arm(data);
                            data.scriptableRenderer.EnqueuePass(this);
                            return;
                        }
                        RestoreFilter();
                        Description = "Spatial (MetalFX not registered)";
                    }
                    else Description = "Spatial (cannot restore camera filter)";
                }
                else Description = "Spatial (URP unavailable)";
                Retire();
            }
            catch { End(); throw; }
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            if (!pending || history == null || frame.Get<UniversalCameraData>().camera != lens) return;
#if UNITY_STANDALONE_OSX
            if (!frame.Contains<UpscalingIO>()) return;
            var io = frame.Get<UpscalingIO>();
            if (io.context is not MetalFXTemporalContext || !io.cameraColor.IsValid() ||
                !io.motionVectorColor.IsValid() || !io.cameraDepth.IsValid() ||
                io.cameraColor.GetDescriptor(graph).name != "_MetalFXTemporalOutput") return;
            history.Complete(io.resetHistory);
            pending = false;
            Description = "MetalFX Temporal";
#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
            if (io.resetHistory)
                Debug.Log($"Watch temporal reset={history.Generation} source={io.preUpscaleResolution.x}x{io.preUpscaleResolution.y} output={io.postUpscaleResolution.x}x{io.postUpscaleResolution.y}");
#endif
#endif
        }

        private void RestoreFilter()
        {
            if (owner != null && previous != null && !owner.SetUpscaler(previous))
                throw new InvalidOperationException("Could not restore the previous camera upscaler.");
            previous = null;
            owner = null;
        }

        internal void End()
        {
            if (active == null) return;
            active.renderScale = savedScale;
            active = null;
            if (pending)
            {
                Description = "Temporal output unobserved";
                Retire();
            }
            RestoreFilter();
        }

        private void Retire()
        {
            if (history == null) return;
            if (lens) lens.depthTextureMode &= ~added;
            history.Dispose();
            history = null;
            pending = false;
        }

        public void Dispose()
        {
            End();
            Retire();
            report = null;
        }
    }
}
