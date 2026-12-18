#nullable enable
using UnityEngine;

namespace Crossing
{
    // Shared authored objects live under Resources/Valley/Kits. The surface is
    // the actual valley material, including its maps and current wet lighting.
    internal static class RidgeKit
    {
        private const int LiveLayer = 8;

        // The editor can probe for an optional kit during a staged import.
        // All required users share the same Unity resource and failure check.
        internal static GameObject? FindPrefab(string asset) => Resources.Load<GameObject>("Valley/Kits/" + asset);

        internal static GameObject RequirePrefab(string asset)
        {
            var source = FindPrefab(asset);
            if (source == null) throw new System.InvalidOperationException("Missing Ridge kit " + asset);
            return source;
        }

        // The linked stalls and panes keep their own materials. The east
        // district retains authored layers. Live sites skip static cube capture.
        internal static void PlaceMarketRow(Transform site, Vector3 position, Quaternion rotation, bool useLiveLayer)
        {
            var source = Resources.Load<GameObject>("Valley/Assemblies/MarketRow");
            if (source == null) throw new System.InvalidOperationException("Missing Ridge assembly MarketRow");
            var row = Object.Instantiate(source, site, false);
            row.transform.SetLocalPositionAndRotation(position, rotation);
            if (useLiveLayer)
                foreach (var part in row.GetComponentsInChildren<Transform>(true))
                    part.gameObject.layer = LiveLayer;
        }

        public static Transform Place(Transform site, string asset, Vector3 position, Material material)
        {
            Transform root = Object.Instantiate(RequirePrefab(asset), site, false).transform;
            root.name = asset;
            root.localPosition = position;
            bool moves = asset is "PublicLift" or "FreightRack" or "EastLift";
            root.gameObject.layer = moves ? LiveLayer : site.gameObject.layer;
            foreach (var renderer in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                renderer.gameObject.layer = root.gameObject.layer;
                renderer.sharedMaterial = material;
            }
            return root;
        }
    }
}
