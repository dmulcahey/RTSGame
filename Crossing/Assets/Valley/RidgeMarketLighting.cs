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
            // Arcade-local metres. Skim the cabinet faces from opposite sides
            // of the mullions and let the short cones die out before the cart.
            Aim(arcade, West, new Vector3(-4.55f, 1.08f, .60f), 4.1f, 15f, 26, 80);
            Aim(arcade, East, new Vector3(3.12f, 1.08f, .60f), 4.5f, 18f, 34, 92);

            // Aim across the approach to the open door. The scale and the
            // hands at x=.23 catch the penumbra instead of the beam centre.
            Light key = Aim(arcade, Centre, new Vector3(2.16f, 0, 2.56f), 5.8f, 23f, 24, 84);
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
