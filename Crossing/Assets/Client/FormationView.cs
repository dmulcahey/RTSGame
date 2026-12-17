#nullable enable
using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    // Rendering has no authority over movement or history. All levels of detail
    // consume the same interpolated positions, including the independent inset.
    internal sealed class FormationView
    {
        private sealed class Batch
        {
            private const int Capacity = 500;
            private static readonly int Stride = Shader.PropertyToID("_Stride");
            private static readonly int Motion = Shader.PropertyToID("_Motion");
            private static readonly int Identity = Shader.PropertyToID("_UnitSerial");
            private readonly float[] serial = new float[Capacity];
            private readonly Mesh mesh;
            private readonly Matrix4x4[] poses = new Matrix4x4[Capacity];
            private readonly float[] stride = new float[Capacity];
            private readonly float[] motion = new float[Capacity];
            private readonly bool animate;
            private RenderParams settings;
            private int count;

            internal Batch(Mesh geometry, Material material, bool animated)
            {
                animate = animated;
                mesh = geometry;
                settings = new RenderParams(material)
                {
                    shadowCastingMode = animated ? ShadowCastingMode.On : ShadowCastingMode.Off,
                    receiveShadows = animated,
                    lightProbeUsage = LightProbeUsage.Off,
                    // RenderMeshInstanced combines the pose bounds of this batch.
                    // The walker mesh already includes its complete stride.
                    matProps = new MaterialPropertyBlock()
                };
            }

            internal void Add(Matrix4x4 pose, float distance, float weight, int member)
            {
                serial[count] = member;
                stride[count] = distance;
                motion[count] = weight;
                poses[count++] = pose;
                if (count == Capacity) Draw();
            }

            internal void Draw()
            {
                if (count == 0) return;
                if (animate)
                {
                    settings.matProps.SetFloatArray(Identity, serial);
                    settings.matProps.SetFloatArray(Stride, stride);
                    settings.matProps.SetFloatArray(Motion, motion);
                }
                Graphics.RenderMeshInstanced(settings, mesh, 0, poses, count);
                count = 0;
            }
        }

        private readonly Batch[] batches;
        private float[] weights = Array.Empty<float>();
        private float[] headings = Array.Empty<float>();
        private int generation;
        public int Rendered { get; private set; }

        private readonly ValleyScene valley;

        public FormationView(ValleyScene landscape)
        {
            valley = landscape;
            var rescue = WalkerFactory.Paint(false);
            var beacon = WalkerFactory.Paint(true);
            Mesh hero = WalkerFactory.Make(0);
            batches = new[]
            {
                new Batch(hero, beacon, true), new Batch(hero, rescue, true),
                new Batch(WalkerFactory.Make(1), rescue, true),
                new Batch(WalkerFactory.Make(2), rescue, false)
            };
        }

        public Vector3 Position(in Walker w, float fraction, float incidentAge)
        {
            float x = (w.PreviousX + fraction * (w.X - w.PreviousX)) * .001f;
            float z = (w.PreviousZ + fraction * (w.Z - w.PreviousZ)) * .001f;
            float lift = 0;
            if (incidentAge >= 0 && incidentAge < .54f && (w.History & Record.Caught) != 0)
            {
                float phase = incidentAge / .54f;
                x = Mathf.Lerp(w.IncidentX * .001f, x, phase);
                lift = 4 * phase * (1 - phase) * 1.25f;
            }
            return new Vector3(x, valley.SurfaceY(x, z) + lift + .002f, z);
        }

        public Vector3 Destination(int mmX, int mmZ)
        {
            float x = mmX * .001f, z = mmZ * .001f;
            return new Vector3(x, valley.SurfaceY(x, z) + .14f, z);
        }

        public void Present(Drill drill, ViewRig cameras, int followed, float fraction, float age)
        {
            if (generation != drill.Generation || weights.Length != drill.Units.Length)
            {
                generation = drill.Generation;
                weights = new float[drill.Units.Length];
                headings = new float[drill.Units.Length];
                Array.Fill(headings, 90f);
            }
            float blend = Mathf.Clamp01(Time.unscaledDeltaTime * 8f);
            float turn = Mathf.Clamp01(Time.unscaledDeltaTime * 12f);
            Vector3 eye = cameras.Tactical.transform.position;
            Vector3 focus = cameras.Close.transform.position;
            bool inset = cameras.Follow;
            float distant = cameras.Quality ? 132 : 90;
            float span = cameras.Distance * 1.5f * Mathf.Max(1, cameras.Tactical.aspect);
            Vector3 centre = cameras.Centre;
            Rendered = 0;
            for (int i = 0; i < drill.Units.Length; i++)
            {
                ref Walker w = ref drill.Units[i];
                if (w.State == Phase.Garrisoned || !w.Alive) continue;
                Vector3 point = Position(w, fraction, age);
                float closeSq = inset ? (point - focus).sqrMagnitude : float.PositiveInfinity;
                if ((point - centre).sqrMagnitude > span * span && closeSq > 180 * 180) continue;
                float distanceSq = (point - eye).sqrMagnitude;
                int level = i == 0 ? 0 : i == followed || closeSq < 7 * 7 || distanceSq < 19 * 19 ? 1 :
                    distanceSq < distant * distant || closeSq < 26 * 26 ? 2 : 3;
                float dx = w.FacingX, dz = w.FacingZ;
                float length = Mathf.Sqrt(dx * dx + dz * dz);
                float weight = 0;
                float stride = w.Distance;
                if (level < 3)
                {
                    headings[i] = Mathf.LerpAngle(headings[i], Mathf.Atan2(dx, dz) * Mathf.Rad2Deg, turn);
                    dx = Mathf.Sin(headings[i] * Mathf.Deg2Rad);
                    dz = Mathf.Cos(headings[i] * Mathf.Deg2Rad);
                    bool moving = w.X != w.PreviousX || w.Z != w.PreviousZ;
                    // Facing persists after stopping. Only interpolate travel
                    // on a step that actually moved the member.
                    if (moving) stride -= (1 - fraction) * Mathf.Min(length, drill.Rules.speed / Drill.Hz);
                    weight = weights[i] = Mathf.Lerp(weights[i], moving ? 1f : 0f, blend);
                }
                else if (length > 0)
                {
                    dx /= length;
                    dz /= length;
                }
                var pose = new Matrix4x4
                {
                    m00 = dz, m02 = dx, m03 = point.x, m11 = 1, m13 = point.y,
                    m20 = -dx, m22 = dz, m23 = point.z, m33 = 1
                };
                batches[level].Add(pose, stride * .001f, weight, i);
                Rendered++;
            }
            foreach (Batch batch in batches) batch.Draw();
        }
    }
}
