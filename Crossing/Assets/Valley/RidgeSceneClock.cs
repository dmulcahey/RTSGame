#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // Update only the active waterfronts before the water camera renders.
    internal sealed class RidgeSceneClock : MonoBehaviour
    {
        private readonly List<RidgeWaterfront> sites = new();
        private readonly RidgeBuildingCabin cabins = new();

        // Keep one set of public cabin meshes across rebuilds of lots and
        // districts. Standalone previews can have no running field clock.
        internal static RidgeBuildingCabin Cabins(Transform site)
        {
            var clock=site.GetComponentInParent<RidgeSceneClock>(true);
            if(clock==null) clock=site.root.gameObject.AddComponent<RidgeSceneClock>();
            return clock.cabins;
        }

        internal static RidgeScaleSnapshot ScaleOf(Transform owner) =>
            owner.GetComponentInParent<RidgeSceneClock>(true)?.cabins.Scale ?? RidgeScalePresentation.Default;

        // Repeated deployment moves can retire a ward without a revision.
        // Drop its bindings as soon as the owner deactivates the hierarchy.
        internal static void Release(Transform retiring) =>
            retiring.GetComponentInParent<RidgeSceneClock>(true)?.cabins.Release(retiring);

        internal void Replace(RidgeScaleSnapshot next) => cabins.Replace(next);
        internal void Collect() => cabins.Collect();

        void OnDestroy() => cabins.Dispose();

        internal void Register(RidgeWaterfront site) => sites.Add(site);
        internal void Unregister(RidgeWaterfront site) => sites.Remove(site);

        internal void Present(float seconds)
        {
            // Absolute time also handles a paused single step or a replay cut.
            foreach (var site in sites) site.Present(seconds);
        }
    }
}
