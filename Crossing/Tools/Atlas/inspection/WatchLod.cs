// Added only to the disposable Watch diagnostic by stage.py --watch --lod.
// Keep declared memberships separate from actual lens draws and batch submissions.
#nullable enable
using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal sealed partial class DuelDesk
    {
        private sealed partial class StopRow
        {
            public WatchLod.Snapshot? lod;
        }

        private sealed partial class StopPart
        {
            // Only the runtime changes. The host still verifies the original
            // positions of a split rig and the complete index list of a fit.
            public string liveIndices = "", livePositions = "";
            internal void RecordVariant(Mesh source)
            {
                if (!source.isReadable || !mesh.Contains("_LOD") || !mesh.Contains(" ")) return;
                string Encoded(Array values)
                {
                    var bytes = new byte[Buffer.ByteLength(values)];
                    Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
                    return Convert.ToBase64String(bytes);
                }
                livePositions = Encoded(source.vertices.SelectMany(v => new[] {v.x, v.y, v.z}).ToArray());
                liveIndices = Encoded(source.GetIndices(0));
            }
        }

        private static string? lodSource;
        internal static string LodSource => lodSource ??= WatchDigest(Resources.Load<TextAsset>("RidgeLod").bytes);
    }

    internal static class WatchLod
    {
        [Serializable] internal sealed class Level
        {
            public float threshold;
            public string[] paths = Array.Empty<string>(), meshes = Array.Empty<string>();
            public bool[] available = Array.Empty<bool>();
        }

        [Serializable] internal sealed class Group
        {
            public string path = "";
            public Vector3 centre, scale;
            public float size;
            public bool active;
            public Level[] levels = Array.Empty<Level>();
        }

        [Serializable] internal sealed class Body
        {
            public int actor, frame, tier = -1, submitted, prior, selected, motion, shadows;
            public Vector3 centre, extent;
            public float height, breadth, pixels, detail, articulated, assist = RidgeCompany.AssistHysteresis;
            public string[] meshes = Array.Empty<string>();
            public string mesh = "", shadow = "";
            public bool suppressed;
        }

        [Serializable] internal sealed class Snapshot
        {
            public string source = DuelDesk.LodSource;
            public float bias = QualitySettings.lodBias;
            public int maximumLODLevel = QualitySettings.maximumLODLevel;
            public Group[] groups = Array.Empty<Group>();
            public Body? body;
        }

        private static Camera? main;
        private static int actor;
        private static bool absent;
        private static Body? body;

        internal static void Follow(Camera lens, int target, string label)
        {
            main = lens;
            actor = target;
            absent = label.StartsWith("lod-", StringComparison.Ordinal) &&
                label.EndsWith("-hide-body", StringComparison.Ordinal);
            body = null;
        }

        internal static void Measure(Camera lens, int serial, Bounds bounds, float breadth, float pixels,
                                     float detail, float articulated, int prior, int selected, Mesh[] levels)
        {
            if (lens == main && actor == serial + 1)
                body = new Body { frame = Time.frameCount, actor = actor, centre = bounds.center,
                    extent = bounds.extents, height = bounds.size.y, breadth = breadth, pixels = pixels,
                    detail = detail, meshes = levels.Select(m => m.name).ToArray(),
                    articulated = articulated, prior = prior, selected = selected };
        }

        // Remove only this serial on an explicit control. Keep the actor in
        // the simulation and in selection, promotion and history.
        internal static bool Suppress(RenderParams draw, int serial, Mesh mesh, int motion)
        {
            if (body == null || draw.camera != main || actor != serial + 1) return false;
            if (draw.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
            {
                body.tier = Array.IndexOf(body.meshes, mesh.name);
                body.motion = motion;
                body.suppressed = absent;
            }
            return absent;
        }

        internal static void Submitted(RenderParams draw, Mesh mesh, float[] serial, int count)
        {
            if (body == null || draw.camera != main) return;
            for (int i = 0; i < count; i++)
                if (actor == serial[i] + 1)
                {
                    if (draw.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                    {
                        body.submitted++;
                        body.mesh = mesh.name;
                    }
                    if (draw.shadowCastingMode != ShadowCastingMode.Off)
                    {
                        body.shadows++;
                        body.shadow = mesh.name;
                    }
                }
        }

        internal static Snapshot Capture(Transform? root)
        {
            var result = new Snapshot { body = body };
            if (!root) return result;
            string PathOf(Transform t) => AtlasDrawWitness.PathOf(t, root);
            string MeshName(Renderer r)
            {
                var mesh = r is SkinnedMeshRenderer skin ? skin.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                return mesh ? mesh.name : "";
            }
            result.groups = root!.GetComponentsInChildren<LODGroup>(true).Select(g => new Group {
                path = PathOf(g.transform), active = g.enabled && g.gameObject.activeInHierarchy,
                scale = g.transform.lossyScale, centre = g.transform.TransformPoint(g.localReferencePoint),
                size = g.size, levels = g.GetLODs().Select(level => new Level {
                    threshold = level.screenRelativeTransitionHeight,
                    paths = level.renderers.Select(r => PathOf(r.transform)).ToArray(),
                    meshes = level.renderers.Select(MeshName).ToArray(),
                    available = level.renderers.Select(r =>
                        r.enabled && r.gameObject.activeInHierarchy && !r.forceRenderingOff).ToArray()
                }).ToArray()
            }).ToArray();
            return result;
        }
    }
}
