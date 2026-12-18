#nullable enable
using UnityEngine;

namespace Crossing
{
    // Shared authored objects live under Resources/Valley/Kits. The surface is
    // the actual valley material, including its maps and current wet lighting.
    internal static class RidgeKit
    {
        public static Transform Place(Transform site, string asset, Vector3 position, Material material)
        {
            var source = Resources.Load<GameObject>("Valley/Kits/" + asset);
            if (!source) throw new System.InvalidOperationException("Missing Ridge kit " + asset);
            Transform root = Object.Instantiate(source, site, false).transform;
            root.name = asset;
            root.localPosition = position;
            bool moves = asset is "PublicLift" or "FreightRack" or "EastLift";
            root.gameObject.layer = moves ? 8 : site.gameObject.layer;
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                renderer.gameObject.layer = root.gameObject.layer;
                renderer.sharedMaterial = material;
            }
            return root;
        }
    }
}
