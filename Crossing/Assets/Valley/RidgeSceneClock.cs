#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace Crossing
{
    // A field can create and retire individual wards, crews and dock interiors
    // as sight changes. Drive only the active residents of this field. They
    // must see the same pose as the hulls before the water camera renders.
    internal sealed class RidgeSceneClock : MonoBehaviour
    {
        private readonly List<RidgeWaterfront> residents = new();

        internal void Register(RidgeWaterfront resident) => residents.Add(resident);
        internal void Unregister(RidgeWaterfront resident) => residents.Remove(resident);

        internal void Present(float seconds)
        {
            // Absolute time also handles a paused single step or a replay cut.
            // A new resident can appear without the simulation tick changing.
            foreach (var resident in residents) resident.Present(seconds);
        }
    }
}
