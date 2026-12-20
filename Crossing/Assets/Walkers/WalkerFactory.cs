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
        // companies share native assets, including the packed rig streams.
        internal static string RidgeKey(bool farShore) => farShore ? "WalkerFS" : "WalkerCU";

        public static string RidgeName(bool farShore, int lod)
        {
            string key = RidgeKey(farShore);
            if ((uint)lod >= RidgeLod.Count(key)) throw new ArgumentOutOfRangeException(nameof(lod));
            return key + "_LOD" + lod;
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
        internal static readonly Vector3 AprilSole = new Vector3(0,0,-.012f);

        public const float LightCycle = .96f;
        private static float Phase(float travel) => Mathf.Repeat(travel / LightCycle, 1) * (2 * Mathf.PI);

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

        // All measurements are in the Heavy master's metres, before company scale.
        // The longer rescue cycle would exceed the telescopic sleeve overlap.
        public const float HeavyCycle = .40f;

        // Shared with the per-material link solver. The wider rear bearing
        // bounds the entire diagonal, including a simultaneous planted turn.
        private static Vector2 HeavyAnkle(bool shore) =>
            shore ? new Vector2(.110f,.714f) : new Vector2(.089f,.737f);
        private static Vector4 HeavySplay(bool shore) => shore
            ? new Vector4(.424f,.076f,.076f,.32f) : new Vector4(.385f,0f,.047f,.32f);
        private const float LightTrack = .395f, LightAnkle = .382f;

        internal static float PlantRadius(bool armoured,bool shore,Vector3 size)
        {
            var splay = HeavySplay(shore);
            float x = armoured ? splay.x + Mathf.Max(splay.y,splay.z) : LightTrack;
            float z = armoured ? HeavyAnkle(shore).y : LightAnkle;
            return new Vector2(size.x*x,size.z*z).magnitude;
        }

        // Only the two Heavy chassis use these finishes. Keep the legacy
        // carrier, formation and shared light hulls on their authored paint.
        public static Material HeavyPaint(bool farShore)
        {
            var paint = Paint(farShore);
            paint.name = farShore ? "Heavy | Blackened steel" : "Heavy | Ivory enamel";
            paint.SetFloat("_HeavyFinish", 1f);
            // Hip, knee and ankle in forward local Y,Z. The rear CU pair
            // opens 47 mm at the ankle. Both Far Shore pairs open 76 mm.
            Vector2 hip = farShore ? new Vector2(.570f, .334f) : new Vector2(.588f, .320f);
            Vector2 knee = farShore ? new Vector2(.383f, .589f) : new Vector2(.350f, .600f);
            Vector2 ankle = HeavyAnkle(farShore);
            paint.SetVector("_HeavyLink", new Vector4(hip.x, hip.y, knee.x, knee.y));
            paint.SetVector("_HeavyFoot", new Vector4(ankle.x, ankle.y, HeavyCycle, .050f));
            paint.SetVector("_HeavySplay", HeavySplay(farShore));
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
            // The contact solver, body sway and carrier mount share this stride.
            paint.SetVector("_HeavyFoot", new Vector4(.089f, LightAnkle, LightCycle, .083f));
            paint.SetVector("_HeavySplay", new Vector4(LightTrack,0,0,0));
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
