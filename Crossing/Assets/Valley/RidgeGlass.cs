#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // CU-W01 and CW-W01. Only the external face is polished. The frame,
    // passengers and room contents remain ordinary, shadow-casting geometry.
    internal static class RidgeGlass
    {
        internal const string PublicCar = "PublicLiftGlass", EastCar = "EastLiftGlass",
                              Counter = "WestCounterGlass";

        internal static Material Clear => Resources.Load<Material>("Valley/RidgeGlass")
            ?? throw new System.InvalidOperationException("Ridge glazing is missing");

        internal static void Place(Transform parent, string asset)
            => Finish(RidgeKit.Place(parent,asset,Vector3.zero,Clear));

        internal static void Finish(Transform panes)
        {
            // Layer 8 reaches both the main lens and the river camera, but
            // never the one-time cubemap capture. Leave the host layer alone.
            foreach (var part in panes.GetComponentsInChildren<MeshRenderer>(true))
            {
                part.gameObject.layer = 8;
                part.shadowCastingMode = ShadowCastingMode.Off;
                part.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
            }
        }

    }
}
