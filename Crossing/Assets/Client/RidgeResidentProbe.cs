#if CROSSING_DIAGNOSTICS && !UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing
{
    // Optional public replay stop. Never install this observer for live matches or timing.
    internal sealed partial class DuelDesk
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void ObserveResidentRenderers()
        {
            string? probe = Environment.GetEnvironmentVariable("CROSSING_OCCLUSION_PROBE");
            if (probe == null && Environment.GetEnvironmentVariable("CROSSING_RESIDENT_PROBE") != "1") return;
            if (!Application.isBatchMode || Application.platform != RuntimePlatform.OSXPlayer ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Metal ||
                Environment.GetEnvironmentVariable("CROSSING_WATCH_VIEW") != "all" ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CROSSING_WATCH_STOP")) ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CROSSING_WATCH_REPLAY")))
                throw new InvalidOperationException("Resident diagnostics require a public offscreen Metal replay stop.");

            Action? restore = probe == null ? null : PrepareOcclusionProbe(probe);
            var omitted = probe == "omit" ? new List<MeshRenderer>() : null;
            Action? clearCounters = null;
            int submitted = 0;
            void Observe(ScriptableRenderContext _, Camera lens)
            {
                if (!lens.targetTexture || lens.GetComponentInParent<DuelDesk>()?.ridge?.Lens != lens) return;
                // Use ReplayFrames' settled command-camera submissions only.
                submitted++;
                if (submitted == 1 && GPUResidentDrawer.IsInstanceOcclusionCullingEnabled())
                {
                    if (probe == "count") clearCounters = EnableOcclusionCounters();
                    if (omitted != null) OmitResidentLandscape(lens, omitted);
                }
                if (submitted >= 3) ReportResidentRenderers(lens, submitted, probe);
            }
            RenderPipelineManager.endCameraRendering += Observe;
            void Finish()
            {
                Application.quitting -= Finish;
                RenderPipelineManager.endCameraRendering -= Observe;
                int restored = 0;
                if (omitted != null)
                    foreach (var renderer in omitted)
                        if (renderer) { renderer.forceRenderingOff = false; restored++; }
                clearCounters?.Invoke();
                restore?.Invoke();
                if (probe != null)
                    Debug.Log($"Ridge occlusion cleanup mode={probe} omitted={omitted?.Count ?? 0} restored={restored}");
            }
            Application.quitting += Finish;
        }

        // Only the process-local diagnostic player can override the asset.
        // URP constructs the drawer from this setting when it creates the pipeline.
        private static Action PrepareOcclusionProbe(string mode)
        {
            if (mode is not ("off" or "on" or "count" or "omit"))
                throw new ArgumentException("Unknown camera occlusion probe.");
            var asset = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            bool requested = mode != "off";
            bool prior = asset.gpuResidentDrawerEnableOcclusionCullingInCameras;
            asset.gpuResidentDrawerEnableOcclusionCullingInCameras = requested;
            if (IGPUResidentRenderPipeline.IsGPUResidentDrawerEnabled() &&
                GPUResidentDrawer.IsInstanceOcclusionCullingEnabled() != requested)
                IGPUResidentRenderPipeline.ReinitializeGPUResidentDrawer();
            Debug.Log($"Ridge occlusion request mode={mode} prior={prior} requested={requested}");
            return () =>
            {
                if (asset) asset.gpuResidentDrawerEnableOcclusionCullingInCameras = prior;
            };
        }

        private const BindingFlags ResidentFields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static object ResidentField(object owner, string name) =>
            owner.GetType().GetField(name, ResidentFields)?.GetValue(owner) ?? throw new MissingFieldException(name);

        private static object ResidentDrawer() => typeof(GPUResidentDrawer).GetField("s_Instance",
            BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) ??
            throw new InvalidOperationException("Resident drawer not initialized.");

        // Enable only Core's atomic counters on the isolated drawer. Leave the
        // global debugger, overlays, bounds and test outcomes untouched.
        private static Action EnableOcclusionCounters()
        {
            object drawer = ResidentDrawer();
            var slot = drawer.GetType().GetField("m_DebugDisplaySettings", ResidentFields)!;
            object? previous = slot.GetValue(drawer);
            var debug = new DebugDisplayGPUResidentDrawer();
            typeof(DebugDisplayGPUResidentDrawer).GetProperty("displayBatcherStats", ResidentFields)!
                .SetValue(debug, true);
            slot.SetValue(drawer, debug);
            return () => slot.SetValue(drawer, previous);
        }

        private static void OmitResidentLandscape(Camera lens, List<MeshRenderer> omitted)
        {
            // Dedicated negative control. Affect only this disposable public stop,
            // after enrollment and before the next settled command submission.
            var ids = ResidentRendererIds();
            var planes = GeometryUtility.CalculateFrustumPlanes(lens);
            foreach (var renderer in lens.transform.parent.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!renderer.enabled || renderer.forceRenderingOff ||
                    renderer.gameObject.layer != RiverMirror.Landscape || renderer.HasPropertyBlock() ||
                    !renderer.sharedMaterial || renderer.sharedMaterial.shader.name != "Crossing/ValleySurface" ||
                    !ids.Contains(renderer.GetEntityId()) || !GeometryUtility.TestPlanesAABB(planes, renderer.bounds)) continue;
                renderer.forceRenderingOff = true;
                omitted.Add(renderer);
            }
            Debug.Log($"Ridge occlusion omit frame={Time.frameCount} renderers={omitted.Count}");
        }

        private static string ResidentMatrix(Matrix4x4 matrix)
        {
            var values = new float[16];
            for (int i = 0; i < values.Length; i++) values[i] = matrix[i];
            var bytes = new byte[values.Length * sizeof(float)];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }

        private static void ReportOcclusion(Camera lens, UniversalRenderPipelineAsset asset, string mode,
            int submitted, bool drawer, bool enabled)
        {
            bool supported = asset.GetRenderer(1).supportsGPUOcclusion;
            bool requested = mode != "off";
            string reason = !drawer ? "drawer" : !supported ? "renderer" :
                enabled != requested ? "activation" : "none";
            Debug.Log($"Ridge occlusion camera frame={Time.frameCount} submitted={submitted} mode={mode}" +
                $" supported={supported} enabled={enabled} fallback={reason} camera={lens.GetEntityId()}" +
                $" view={ResidentMatrix(lens.worldToCameraMatrix)} projection={ResidentMatrix(lens.projectionMatrix)}");
            if (mode != "count" || reason != "none") return;

            // EndCameraRendering follows URP's context.Submit. Read only the
            // current camera's pending events before Core clears the buffer.
            // The profiler's latest completed result may belong to an older frame.
            object culler = ResidentField(ResidentDrawer(), "m_Culler");
            object events = ResidentField(culler, "m_OcclusionEventDebugArray");
            object pending = ResidentField(events, "m_PendingInfo");
            int length = (int)pending.GetType().GetProperty("Length")!.GetValue(pending)!;
            var item = pending.GetType().GetProperty("Item")!;
            var counters = (GraphicsBuffer)ResidentField(events, "m_CounterBuffer");
            // Core 17.7 InstanceOcclusionTestDebugCounter has four 32-bit lanes.
            // TestAll, pyramid update, TestCulled, pyramid update, final TestAll.
            const int lanes = 4, passes = 5;
            if (!counters.IsValid() || counters.stride != sizeof(int) || length > counters.count / lanes)
                throw new InvalidOperationException("Unexpected occlusion counter layout.");
            int first = -1, matched = 0;
            for (int i = 0; i < length; ++i)
            {
                object row = item.GetValue(pending, new object[] { i })!;
                if (!((EntityId)ResidentField(row, "viewID")).Equals(lens.GetEntityId())) continue;
                if (first < 0) first = i;
                if (i != first + matched++) throw new InvalidOperationException("Interleaved occlusion cameras.");
                Debug.Log($"Ridge occlusion pass frame={Time.frameCount} camera={lens.GetEntityId()} slot={i}" +
                    $" kind={ResidentField(row, "eventType")} test={ResidentField(row, "occlusionTest")}" +
                    $" version={ResidentField(row, "occluderVersion")} mask={ResidentField(row, "subviewMask")}");
            }
            if (matched != passes)
            {
                Debug.Log($"Ridge occlusion unavailable frame={Time.frameCount} passes={matched}");
                return;
            }
            var data = new int[passes * lanes];
            // One explicit synchronous 80-byte inspection. Never used for timing.
            counters.GetData(data, 0, first * lanes, data.Length);
            Debug.Log($"Ridge occlusion counters frame={Time.frameCount} camera={lens.GetEntityId()} first={first}" +
                $" bytes={data.Length * sizeof(int)} waits=1 values={string.Join(",", data)}");
        }

        // Core 17.7 exposes coverage only with the profiler. Borrow its live ID span
        // in this callback and copy IDs only. Never mutate, dispose or retain the span.
        private static HashSet<EntityId> ResidentRendererIds()
        {
            object world = ResidentField(ResidentField(ResidentDrawer(), "m_InstanceDataSystem"), "m_RenderWorld");
            if (!(world.GetType().GetProperty("instanceIDs", ResidentFields)?.GetValue(world) is NativeArray<EntityId> rows))
                throw new MissingMemberException("RenderWorld.instanceIDs");
            var result = new HashSet<EntityId>();
            foreach (var id in rows) result.Add(id);
            return result;
        }

        private static void ReportResidentRenderers(Camera lens, int submitted, string? probe)
        {
            var asset = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            if (asset.rendererDataList.Length != 2 || asset.rendererDataList[1].name != "RidgeClustered" ||
                lens.GetUniversalAdditionalCameraData().scriptableRenderer != asset.GetRenderer(1))
                throw new InvalidOperationException("Unexpected resident camera renderer.");
            bool eligible = asset.useSRPBatcher && asset.IsGPUResidentDrawerSupportedBySRP(out _, out _) &&
                IGPUResidentRenderPipeline.IsGPUResidentDrawerSupportedByProjectConfiguration() &&
                SystemInfo.supportsInstancing && SystemInfo.supportsComputeShaders;
            bool active = IGPUResidentRenderPipeline.IsGPUResidentDrawerEnabled();
            bool occlusion = GPUResidentDrawer.IsInstanceOcclusionCullingEnabled();
            if (probe != null) ReportOcclusion(lens, asset, probe, submitted, active, occlusion);
            var ids = active ? ResidentRendererIds() : new HashSet<EntityId>();
            var materials = new List<Material>();
            int valley = 0, enrolled = 0, landscape = 0, residentLand = 0;
            int blocks = 0, empty = 0, mixed = 0, other = 0;
            foreach (var renderer in lens.transform.parent.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (!renderer.enabled || renderer.forceRenderingOff) continue;
                renderer.GetSharedMaterials(materials);
                if (!materials.Exists(m => m && m.shader && m.shader.name == "Crossing/ValleySurface")) continue;
                var id = renderer.GetEntityId();
                bool land = renderer.gameObject.layer == RiverMirror.Landscape;
                bool custom = renderer.HasPropertyBlock();
                var mesh = renderer.GetComponent<MeshFilter>()?.sharedMesh;
                valley++;
                if (land) landscape++;
                if (custom) blocks++;
                if (!mesh) empty++;
                if (ids.Contains(id))
                {
                    enrolled++;
                    if (land) residentLand++;
                    if (custom || !mesh) mixed++;
                    continue;
                }
                if (!custom && mesh) other++;
                if (!active) continue;
                // Log observed conditions, not an inferred native exclusion reason.
                string path = renderer.name;
                for (var p = renderer.transform.parent; p && p != lens.transform.parent; p = p.parent)
                    path = p.name + "/" + path;
                Debug.Log($"Ridge resident exclusion frame={Time.frameCount} id={id} layer={renderer.gameObject.layer}" +
                    $" block={custom} mesh={(mesh ? mesh.GetEntityId().ToString() : "none")}" +
                    $" parts={(mesh ? mesh.subMeshCount : 0)} materials={materials.Count} path={Uri.EscapeDataString(path)}");
            }
            Debug.Log($"Ridge resident frame={Time.frameCount} submitted={submitted} eligible={eligible} active={active}" +
                $" mode={asset.gpuResidentDrawerMode} occlusion={occlusion} ids={ids.Count} valley={valley} enrolled={enrolled}" +
                $" landscape={landscape} residentLand={residentLand} blocks={blocks} empty={empty} mixed={mixed} other={other}");
        }
    }
}
#endif
