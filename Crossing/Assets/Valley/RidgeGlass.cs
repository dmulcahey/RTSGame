#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // CU-W01 windows, FS-M01 screens and CW-W01 counters. Only the backlit
    // canopy has a visible underside. Frames and occupants cast shadows.
    internal static class RidgeGlass
    {
        internal const string PublicCar = "PublicLiftGlass", EastCar = "EastLiftGlass",
                              Counter = "WestCounterGlass";

        internal static Material Clear => Resources.Load<Material>("Valley/RidgeGlass")
            ?? throw new System.InvalidOperationException("Ridge glazing is missing");

        private static Material Smoke => Resources.Load<Material>("Valley/RidgeGlassSmoke")
            ?? throw new System.InvalidOperationException("Counter glazing is missing");

        private static Material Court => Resources.Load<Material>("Valley/RidgeGlassCourt")
            ?? throw new System.InvalidOperationException("Arcade glazing is missing");

        private static Material Lift => Resources.Load<Material>("Valley/RidgeGlassLift")
            ?? throw new System.InvalidOperationException("Lift glazing is missing");

        internal static void Place(Transform parent, string asset, bool cabin=false)
        {
            var clear = Clear;
            // The same PublicLiftGlass is also used on static observation
            // rooms and booths. Only the car travels under the ring light.
            var finish = asset == "CampusGlazing" || (cabin && asset == PublicCar) ? Lift : clear;
            if (asset == RidgeCourtPlan.Skylight)
            {
                // The public arcade already contains the linked MarketRow.
                // Its five single-pane displays sit behind the vestibule.
                // Never change the source prefab or a neighbouring row.
                finish = Court;
                if (parent.name == RidgeCourtPlan.Arcade)
                    foreach (var part in parent.GetComponentsInChildren<MeshRenderer>(true))
                        if (part.sharedMaterial == clear) part.sharedMaterial = finish;
            }
            Finish(RidgeKit.Place(parent,asset,Vector3.zero,finish));
        }

        internal static void Finish(Transform panes)
        {
            // RidgeKit.Place preserves the key as the root name. Both the
            // FS receiving jamb and the west booking counter use smoke glass.
            // Rear stock windows, including the FS depot's, stay clear.
            var guard = panes.name == Counter ? Smoke : null;
            // Layer 8 reaches both the main lens and the river camera, but
            // never the one-time cubemap capture. Leave the host layer alone.
            foreach (var part in panes.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (guard != null) part.sharedMaterial = guard;
                part.gameObject.layer = 8;
                part.shadowCastingMode = ShadowCastingMode.Off;
                part.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
            }
        }

    }
}
