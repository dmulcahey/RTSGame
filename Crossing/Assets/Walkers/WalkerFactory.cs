#nullable enable
using System;
using UnityEngine;

namespace Crossing
{
    /// <summary>
    /// Shared rescue walker assets. Create once per scene and reuse for every instance.
    /// Local +Z is forward. The renderer supplies cumulative travel in metres (_Stride),
    /// gait weight (_Motion, 0 to 1), zero-based ID (_UnitSerial) and simulation time (_FieldTime).
    /// </summary>
    public static class WalkerFactory
    {
        public static Mesh Make(int lod)
        {
            if (lod < 0 || lod > 2)
                throw new ArgumentOutOfRangeException(nameof(lod));

            return new WalkerMesh(lod).Build();
        }

        public static Mesh MakeCarrier() => new WalkerMesh(0).Build(carrier: true);

        // The recovery scene and April use their own carrier. Ridge's moving
        // companies share native assets, including the three packed rig streams.
        public static string RidgeName(bool farShore, int lod)
        {
            if ((uint)lod > 2) throw new ArgumentOutOfRangeException(nameof(lod));
            return (farShore ? "WalkerFS_LOD" : "WalkerCU_LOD") + lod;
        }

        public static Mesh Ridge(bool farShore, int lod)
        {
            string path = "Valley/Kits/" + RidgeName(farShore, lod);
            var mesh = Resources.Load<Mesh>(path);
            if (!mesh) throw new InvalidOperationException("Missing walker mesh " + path);
            return mesh;
        }

        // Mirror WalkerPose.hlsl ChassisPoint for the one serial-zero carrier.
        // The terminal is a separate film mesh. Match the carrier's _FieldTime,
        // including during single-step inspection of a paused simulation.
        internal static readonly Vector3 AprilSeat = new Vector3(0, 1.09f, .319f);

        private static float Phase(float travel) => Mathf.Repeat(travel / .96f, 1) * (2 * Mathf.PI);

        public static Quaternion AprilRotation(float travel, float motion) =>
            AprilRotation(travel, motion, Time.time);

        public static Quaternion AprilRotation(float travel, float motion, float seconds)
        {
            float pitch = Mathf.Lerp(.0028f * Mathf.Sin(1.69f * seconds),
                .017f + .0047f * Mathf.Sin(2 * Phase(travel)), motion);
            return Quaternion.AngleAxis(pitch * Mathf.Rad2Deg, Vector3.right);
        }

        public static Vector3 AprilMount(float travel, float motion) =>
            AprilMount(travel, motion, Time.time);

        public static Vector3 AprilMount(float travel, float motion, float seconds)
        {
            float phase = Phase(travel);
            float bounce = Mathf.Lerp(.0017f * Mathf.Sin(1.69f * seconds),
                .0033f * Mathf.Cos(2 * phase - .27f), motion);
            float sway = .007f * Mathf.Sin(phase - .3f) * Mathf.Clamp01(motion);
            var pivot = Vector3.up * .737f;
            return pivot + new Vector3(sway, bounce, 0) +
                AprilRotation(travel, motion, seconds) * (AprilSeat - pivot);
        }

        // Rest centres in local Y,Z. Mirror Z for the rear assembly.
        public const float HeavyCycle = .60f;
        public static readonly Vector2 HeavyHip = new(.590f, .320f);
        public static readonly Vector2 HeavyKnee = new(.330f, .580f);
        public static readonly Vector2 HeavyAnkle = new(.089f, .675f);

        // Only the two Heavy chassis use these finishes. Keep the legacy
        // carrier, formation and shared light hulls on their authored paint.
        public static Material HeavyPaint(bool farShore)
        {
            var paint = Paint(farShore);
            paint.name = farShore ? "Heavy | Blackened steel" : "Heavy | Ivory enamel";
            paint.SetFloat("_HeavyFinish", 1f);
            paint.SetVector("_HeavyLink", new Vector4(HeavyHip.x, HeavyHip.y, HeavyKnee.x, HeavyKnee.y));
            paint.SetVector("_HeavyFoot", new Vector4(HeavyAnkle.x, HeavyAnkle.y, HeavyCycle, 0f));
            return paint;
        }

        public static Material Paint(bool veteran)
        {
            Shader shader = Resources.Load<Shader>("CrossingWalker");
            if (!shader)
                throw new InvalidOperationException("Missing CrossingWalker shader");

            var paint = new Material(shader)
            {
                name = veteran ? "Rescue | Sunburst" : "Rescue | Glacier",
                enableInstancing = true
            };
            // Alpha flags the veteran’s ochre overhaul on the large removable skins.
            paint.SetVector("_StripeTint", veteran
                ? new Vector4(.83f, .343f, .028f, 1)
                : new Vector4(.012f, .248f, .272f, 0));
            // Share the scanned plate and its filtered mip chain with the valley.
            paint.SetTexture("_Wear", Resources.Load<Texture2D>("Valley/metal_plate_02_Diffuse"));
            return paint;
        }
    }
}
