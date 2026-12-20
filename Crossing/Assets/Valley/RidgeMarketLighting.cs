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

        // ValleyMesh converts these swatches from sRGB to linear. The court
        // response in ValleySurface gives the diffuser ~3.59/.54/.09
        // before grading. The case strips sit one stop below it in red.
        // Full emission keeps direct sunlight from whitening the light faces.
        internal const uint Diffuser = 0xffab6438, Trim = 0xff803c1a;
        private static readonly Color Spill = new Color32(255, 166, 82, 255);

        internal static void Install(Transform arcade,Transform? row=null)
        {
            // Arcade-local metres. The west strip picks up the stock behind
            // both display windows, including the outboard shelves.
            // The east strip lights the service shelves behind
            // the parked lift. Keep all three beams off the middle pier.
            Vector3 RowPoint(Vector3 point) => row==null ? point :
                row.localPosition+Vector3.Scale(row.localScale,point);
            Aim(arcade, West, RowPoint(new Vector3(RidgeCourtPlan.ScaleX-4.25f,1.30f,-.34f)),6.7f,52f,56,102);
            Aim(arcade, East, new Vector3(3.15f,1.45f,-.36f),5.2f,43f,56,98);

            // Split the middle beam between the jars behind the scale and the fruit
            // on the apron. Bias it away from the pier on the service side.
            Light key = Aim(arcade, Centre, RowPoint(new Vector3(RidgeCourtPlan.ScaleGripX-.55f,.78f,1.30f)),
                5.35f,31f,78,109);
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
            var aim=target-socket.localPosition;
            var direction=Vector3.Scale(arcade.localScale,aim);
            socket.localRotation = Quaternion.LookRotation(direction);
            var lamp = socket.gameObject.AddComponent<Light>();
            lamp.type = LightType.Spot;
            lamp.spotAngle = outer;
            lamp.innerSpotAngle = inner;
            lamp.range = range*(direction.magnitude/aim.magnitude);
            lamp.intensity = intensity;
            lamp.color = Spill;
            lamp.shadows = LightShadows.None;
            return lamp;
        }
    }
}
