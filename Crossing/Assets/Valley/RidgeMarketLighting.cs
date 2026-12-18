#nullable enable
using UnityEngine;

namespace Crossing
{
    // CU-W01 and CU-Y21. The opaque strips supply the visible luminance.
    // The same warm colour reaches the stock and wet apron through URP.
    internal static class RidgeMarketLighting
    {
        internal const string West = "PendantWest", East = "PendantEast";
        internal const uint Diffuser = 0xdfffc88a;

        internal static void Install(Transform arcade)
        {
            // Targets in arcade-local metres. The side lamps graze the two
            // shelves clear of the mullions. The centre reaches out past
            // the scale to the paving, leaving the cobalt arch in cool fill.
            Aim(arcade, West, new Vector3(-4.55f, .95f, .60f), range: 4.1f, intensity: 10.5f);
            Aim(arcade, East, new Vector3(3.12f, .95f, .60f), range: 4.5f, intensity: 12f);
            Aim(arcade, "Pendant", new Vector3(0, 0, 4.10f), range: 5.8f, intensity: 14f);
        }

        private static void Aim(Transform arcade, string name, Vector3 target, float range, float intensity)
        {
            var socket = arcade.Find(name);
            if (!socket) throw new System.InvalidOperationException("Missing market light socket " + name);
            // Use the existing sockets on the live court instance. They leave
            // with its survey and never consume additional shadow atlas tiles.
            socket.localRotation = Quaternion.LookRotation(target - socket.localPosition);
            var lamp = socket.gameObject.AddComponent<Light>();
            lamp.type = LightType.Spot;
            lamp.spotAngle = 106;
            lamp.innerSpotAngle = 40;
            lamp.range = range;
            lamp.intensity = intensity;
            lamp.color = new Color32((byte)((Diffuser >> 16) & 255), (byte)((Diffuser >> 8) & 255),
                                     (byte)(Diffuser & 255), 255);
            lamp.shadows = LightShadows.None;
        }
    }
}
