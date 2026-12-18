#nullable enable
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace Crossing
{
    // CU-W01 and CU-Y21. Keep the pendant, case and canopy strips visible
    // against the cobalt soffit, with one physical source per pendant.
    internal static class RidgeMarketLighting
    {
        internal const string West = "PendantWest", East = "PendantEast", Centre = "Pendant";

        // ValleyMesh converts these swatches from sRGB to linear. The 5.3x
        // signal in ValleySurface then gives the diffuser ~2.16/.67/.21
        // before grading. The case strips sit one stop below it in red.
        // Full emission keeps direct sunlight from whitening the light faces.
        internal const uint Diffuser = 0xffab6438, Trim = 0xff803c1a;
        private static readonly Color Spill = new Color32(255, 179, 106, 255);

        internal static void Install(Transform arcade)
        {
            // Arcade-local metres. Aim through the glass toward the recessed
            // stock. West spans both racks in the freight bay. East picks up
            // the flasks outside the folded door and leaves the aisle clear.
            Aim(arcade, West, new Vector3(-3.77f, 1.33f, -.12f), 4.1f, 27f, 58, 100);
            Aim(arcade, East, new Vector3(4.35f, 1.22f, -.06f), 4.5f, 28f, 38, 92);

            // Centre the pool on the flags just outside the sill at z=1.19.
            // The scale sits in the feathered edge of the same shadow cone.
            Light key = Aim(arcade, Centre, new Vector3(2.16f, RidgeCourtPlan.Floor, 1.57f),
                5.8f, 34f, 34, 84);
            if (!Application.isPlaying) return;
            key.GetUniversalAdditionalLightData().additionalLightsShadowResolutionTier =
                UniversalAdditionalLightData.AdditionalLightsShadowResolutionTierMedium;
            key.shadowNearPlane = .08f;
            key.shadows = LightShadows.Soft;
        }

        private static Light Aim(Transform arcade, string name, Vector3 target, float range, float intensity,
            float inner, float outer)
        {
            var socket = arcade.Find(name);
            if (!socket) throw new System.InvalidOperationException("Missing market light socket " + name);
            socket.localRotation = Quaternion.LookRotation(target - socket.localPosition);
            var lamp = socket.gameObject.AddComponent<Light>();
            lamp.type = LightType.Spot;
            lamp.spotAngle = outer;
            lamp.innerSpotAngle = inner;
            lamp.range = range;
            lamp.intensity = intensity;
            lamp.color = Spill;
            lamp.shadows = LightShadows.None;
            return lamp;
        }
    }
}
