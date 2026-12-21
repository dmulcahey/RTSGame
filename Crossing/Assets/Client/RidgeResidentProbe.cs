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
            if (Environment.GetEnvironmentVariable("CROSSING_RESIDENT_PROBE") != "1") return;
            if (!Application.isBatchMode || Application.platform != RuntimePlatform.OSXPlayer ||
                SystemInfo.graphicsDeviceType != GraphicsDeviceType.Metal ||
                Environment.GetEnvironmentVariable("CROSSING_WATCH_VIEW") != "all" ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CROSSING_WATCH_STOP")) ||
                string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CROSSING_WATCH_REPLAY")))
                throw new InvalidOperationException("Resident diagnostics require a public offscreen Metal replay stop.");

            int submitted = 0;
            void Observe(ScriptableRenderContext _, Camera lens)
            {
                if (!lens.targetTexture || lens.GetComponentInParent<DuelDesk>()?.ridge?.Lens != lens) return;
                // Use ReplayFrames' settled command-camera submissions only.
                if (++submitted >= 3) ReportResidentRenderers(lens, submitted);
            }
            RenderPipelineManager.endCameraRendering += Observe;
            Application.quitting += () => RenderPipelineManager.endCameraRendering -= Observe;
        }

        // Core 17.7 exposes coverage only with the profiler. Borrow its live ID span
        // in this callback and copy IDs only. Never mutate, dispose or retain the span.
        private static HashSet<EntityId> ResidentRendererIds()
        {
            const BindingFlags fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            static object Read(object owner, string name) =>
                owner.GetType().GetField(name, fields)?.GetValue(owner) ?? throw new MissingFieldException(name);
            object active = typeof(GPUResidentDrawer).GetField("s_Instance",
                BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) ??
                throw new InvalidOperationException("Resident drawer not initialized.");
            object world = Read(Read(active, "m_InstanceDataSystem"), "m_RenderWorld");
            if (!(world.GetType().GetProperty("instanceIDs", fields)?.GetValue(world) is NativeArray<EntityId> rows))
                throw new MissingMemberException("RenderWorld.instanceIDs");
            var result = new HashSet<EntityId>();
            foreach (var id in rows) result.Add(id);
            return result;
        }

        private static void ReportResidentRenderers(Camera lens, int submitted)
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
