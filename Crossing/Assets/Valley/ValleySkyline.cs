#nullable enable
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Crossing
{
    internal static partial class ValleyTerrain
    {
        // Public geography in basin coordinates. Each side is one static batch per
        // camera. The main and reflected views use disjoint layers, so a mirror
        // never changes the main camera's LOD or draws the full district as well.
        internal static List<Rect> Skylines(Transform basin, Material alloy, int mainLayer, int reflectionOnlyLayer)
        {
            const string folder = "Valley/Horizons/";
            if ((uint)mainLayer >= 32 || (uint)reflectionOnlyLayer >= 32 || mainLayer == reflectionOnlyLayer)
                throw new InvalidDataException("Expected separate skyline and reflection layers");
            var policy = new RidgeLod.Catalogue(Resources.Load<TextAsset>(folder + "HorizonLod").text);
            if (policy.Maximum != RidgeLod.Maximum)
                throw new InvalidDataException("Skyline and kit LOD limits disagree");

            var footprints = new List<Rect>();
            foreach (string district in policy.Names)
            {
                var profile = policy.For(district);
                if (profile.Pixels)
                    throw new InvalidDataException("Use a relative skyline profile for " + district);
                var root = new GameObject(district) { layer = mainLayer };
                root.transform.SetParent(basin, false);
                var group = root.AddComponent<LODGroup>();
                var levels = new LOD[profile.Count];
                Bounds bounds = default;
                for (int i = 0; i < levels.Length; i++)
                {
                    string key = district + "_LOD" + i;
                    var mesh = Resources.Load<Mesh>(folder + key);
                    if (!mesh || mesh.subMeshCount != 1)
                        throw new InvalidDataException("Expected one skyline mesh for " + key);
                    var surface = Attach(root.transform, mesh, mainLayer);
                    levels[i] = new LOD(profile.thresholds[i], new Renderer[] { surface });
                    if (i == profile.reflection)
                        Attach(root.transform, mesh, reflectionOnlyLayer);
                    if (i == 0) bounds = mesh.bounds;
                }
                group.SetLODs(levels);
                // Use the projected vertical extent. The long, low skirts
                // along the valley would otherwise keep the near tier live.
                group.localReferencePoint = bounds.center;
                group.size = bounds.size.y;
                // Keep crowns out of the authored abutments, even at the
                // coarsest tree level. Both meshes use basin coordinates.
                footprints.Add(Rect.MinMaxRect(bounds.min.x,bounds.min.z,bounds.max.x,bounds.max.z));
            }
            return footprints;

            MeshRenderer Attach(Transform parent, Mesh mesh, int layer)
            {
                var child = new GameObject(mesh.name) { layer = layer };
                child.transform.SetParent(parent, false);
                child.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = child.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = alloy;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                return renderer;
            }
        }
    }
}
