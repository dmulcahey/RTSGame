#nullable enable
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Crossing.Editor
{
    // The fallback renderer participates in URP eligibility even when the
    // command and mirror cameras use RidgeClustered. Check both before packaging.
    internal sealed class RidgeResidentBuild : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.StandaloneOSX) return;
            if (!(GraphicsSettings.defaultRenderPipeline is UniversalRenderPipelineAsset asset) ||
                !asset.useSRPBatcher || asset.gpuResidentDrawerMode != GPUResidentDrawerMode.InstancedDrawing ||
                asset.smallMeshScreenPercentage != 0 || asset.shadowSmallMeshScreenPercentages.sqrMagnitude != 0)
                throw new BuildFailedException("Mac requires resident drawing without small-mesh culling in camera or shadow passes.");
            // Camera occlusion is independent of small-mesh thresholds. Both
            // settings need the same compatible renderer list and GRD variants.
            if (!asset.IsGPUResidentDrawerSupportedBySRP(out var message, out _))
                throw new BuildFailedException(message);
        }
    }
}
