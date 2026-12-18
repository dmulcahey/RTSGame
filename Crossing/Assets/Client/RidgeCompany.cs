#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Crossing
{
    // The server supplies every walker. RidgeMotion samples terrain and
    // interpolates the poses used for both selection and rendering.
    internal sealed class RidgeCompany : IDisposable
    {
        // Either lead may be lost and its population slot filled by a walker.
        private const int Capacity = RidgeEconomy.Capacity * 2;
        // Stock swept XZ extents (.57, .97) give a .844 m turning radius
        // at this scale, leaving .112 m between envelopes at 1.8 m pitch.
        // Scale travel with the legs.
        internal const float Scale = .75f;
        private const int Hidden = -2, Shadow = -1;
        private readonly Mesh[] meshes = { WalkerFactory.Make(0), WalkerFactory.Make(1), WalkerFactory.Make(2) };
        private readonly Material cobalt = WalkerFactory.Paint(false);
        private readonly Material gold = WalkerFactory.Paint(true);
        private readonly Bounds swept;
        private readonly View main = new View(), river = new View();
        private bool reflecting;

        // Main lens only. MirrorOnly and ShadowOnly are disjoint subsets of Culled.
        public int Close { get; private set; }
        public int Medium { get; private set; }
        public int Far { get; private set; }
        public int Culled { get; private set; }
        public int MirrorOnly { get; private set; }
        public int ShadowOnly { get; private set; }

        public RidgeCompany(ValleyScene valley)
        {
            if (valley == null) throw new ArgumentNullException(nameof(valley));
            cobalt.SetVector("_StripeTint", new Vector4(.045f, .19f, .62f, 0));
            // Keep one conservative envelope through LOD changes and turns.
            Bounds allLevels = meshes[0].bounds;
            for (int i = 1; i < meshes.Length; i++) allLevels.Encapsulate(meshes[i].bounds);
            swept = allLevels;
        }

        public void Begin(Camera lens, Camera mirror)
        {
            Close = Medium = Far = Culled = MirrorOnly = ShadowOnly = 0;
            main.Begin(lens);
            reflecting = mirror.enabled;
            if (reflecting) river.Begin(mirror);
            else river.Clear();
        }

        public void Clear()
        {
            Close = Medium = Far = Culled = MirrorOnly = ShadowOnly = 0;
            reflecting = false;
            main.Clear();
            river.Clear();
        }

        public void Add(int id, Side faction, Vector3 position, Quaternion heading, float distance, float weight)
        {
            var pose = Matrix4x4.TRS(position, heading, Vector3.one * Scale);
            // Project the actual animated mesh bounds onto world axes, including
            // toe travel through a turn. One test per actor precedes batching.
            Vector3 size = swept.size;
            var bounds = new Bounds(pose.MultiplyPoint3x4(swept.center), new Vector3(
                Mathf.Abs(pose.m00) * size.x + Mathf.Abs(pose.m01) * size.y + Mathf.Abs(pose.m02) * size.z,
                Mathf.Abs(pose.m10) * size.x + Mathf.Abs(pose.m11) * size.y + Mathf.Abs(pose.m12) * size.z,
                Mathf.Abs(pose.m20) * size.x + Mathf.Abs(pose.m21) * size.y + Mathf.Abs(pose.m22) * size.z));
            var walker = new Walker { Pose = pose, Serial = id - 1, Stride = distance / Scale, Motion = weight };
            int direct = main.Submit(faction, bounds, walker);
            int reflected = reflecting ? river.Submit(faction, bounds, walker) : Hidden;
            switch (direct)
            {
                case 0: Close++; break;
                case 1: Medium++; break;
                case 2: Far++; break;
                default:
                    Culled++;
                    if (reflected >= 0) MirrorOnly++;
                    else if (direct == Shadow || reflected == Shadow) ShadowOnly++;
                    break;
            }
        }

        public void Draw()
        {
            main.Draw(meshes, cobalt, gold);
            if (reflecting) river.Draw(meshes, cobalt, gold);
        }

        public void Dispose()
        {
            foreach (Mesh mesh in meshes) Object.Destroy(mesh);
            Object.Destroy(cobalt);
            Object.Destroy(gold);
        }

        private struct Walker
        {
            internal Matrix4x4 Pose;
            internal int Serial, Next;
            internal float Stride, Motion;
        }

        // FormationView's RenderMeshInstanced path with a separate visibility
        // list for each lens. The river has its own resolution and oblique clip.
        private sealed class View
        {
            private static readonly int Identity = Shader.PropertyToID("_UnitSerial");
            private static readonly int Stride = Shader.PropertyToID("_Stride");
            private static readonly int Motion = Shader.PropertyToID("_Motion");
            private readonly Plane[] planes = new Plane[6];
            private Dictionary<int,byte> previous = new(Capacity), current = new(Capacity);
            private readonly Walker[] instances = new Walker[Capacity];
            private readonly Dictionary<(int x, int z, Side side, int lod, bool shadow), int> cells =
                new Dictionary<(int, int, Side, int, bool), int>(Capacity);
            private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
            private readonly Matrix4x4[] poses = new Matrix4x4[Capacity];
            private readonly float[] serial = new float[Capacity], stride = new float[Capacity], motion = new float[Capacity];
            private Camera lens = null!;
            private Vector3 eye, forward;
            private float focalPixels;
            private bool orthographic;
            private int count;

            internal void Clear()
            {
                cells.Clear();
                count = 0;
                current.Clear();
                previous.Clear();
            }

            internal void Begin(Camera camera)
            {
                cells.Clear();
                count = 0;
                (previous,current) = (current,previous);
                current.Clear();
                lens = camera;
                eye = camera.transform.position;
                forward = camera.transform.forward;
                orthographic = camera.orthographic;
                focalPixels = .5f * camera.pixelHeight * Mathf.Abs(camera.projectionMatrix.m11);
                GeometryUtility.CalculateFrustumPlanes(camera, planes);
            }

            internal int Submit(Side faction, Bounds bounds, Walker walker)
            {
                bool visible = GeometryUtility.TestPlanesAABB(planes, bounds);
                if (!visible)
                {
                    // Keep nearby offscreen casters only in the shadow pass.
                    // The 1.02 m crown projects ~2 m in the valley sun or up
                    // to 3.14 m along the deck under the 3.58 m work lights.
                    bounds.Expand(new Vector3(6.6f, 0, 6.6f));
                    if (!GeometryUtility.TestPlanesAABB(planes, bounds)) return Hidden;
                }

                Vector3 center = bounds.center;
                float depth = orthographic ? 1 : Mathf.Max(.01f, Vector3.Dot(forward, center - eye));
                float pixels = bounds.size.y * focalPixels / depth;
                // Hysteresis follows the unit's ID across cells, regardless of
                // submission order. Full rig for inspection, articulated hull
                // at command scale, 24-triangle walker only at tiny sizes.
                // Only a submission on the immediately preceding frame can
                // supply hysteresis. Recruits need no fixed fleet index.
                previous.TryGetValue(walker.Serial,out byte prior);
                float close = prior == 1 ? 144 : 168;
                float medium = prior == 3 ? 17 : 14;
                int lod = pixels >= close ? 0 : pixels >= medium ? 1 : 2;
                current[walker.Serial] = (byte)(lod + 1);
                var cell = (Mathf.FloorToInt(center.x / 12), Mathf.FloorToInt(center.z / 12), faction, lod, !visible);
                walker.Next = cells.TryGetValue(cell, out int head) ? head : -1;
                instances[count] = walker;
                cells[cell] = count++;
                return visible ? lod : Shadow;
            }

            internal void Draw(Mesh[] meshes, Material cobalt, Material gold)
            {
                foreach (var pair in cells)
                {
                    int n = 0;
                    for (int i = pair.Value; i >= 0; i = instances[i].Next)
                    {
                        ref Walker walker = ref instances[i];
                        poses[n] = walker.Pose;
                        serial[n] = walker.Serial;
                        stride[n] = walker.Stride;
                        motion[n++] = walker.Motion;
                    }
                    properties.SetFloatArray(Identity, serial);
                    properties.SetFloatArray(Stride, stride);
                    properties.SetFloatArray(Motion, motion);
                    var cell = pair.Key;
                    // Unity derives a tight combined bound per occupied cell.
                    // Layer 8 also keeps the walkers out of the static deck probe.
                    var draw = new RenderParams(cell.side == Side.FarShore ? gold : cobalt)
                    {
                        camera = lens, layer = 8, matProps = properties,
                        shadowCastingMode = cell.shadow ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.On,
                        receiveShadows = true, lightProbeUsage = LightProbeUsage.Off
                    };
                    Graphics.RenderMeshInstanced(draw, meshes[cell.lod], 0, poses, n);
                }
            }
        }
    }
}
