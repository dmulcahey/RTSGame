#nullable enable
using System;

namespace Crossing
{
    // Seats grant access. A faction describes a roster, a bank describes
    // terrain, and the local audience is never a playable seat.
    internal static class RidgeSeats
    {
        internal static Side OtherFaction(Side side) => side switch
        {
            Side.Custodians => Side.FarShore,
            Side.FarShore => Side.Custodians,
            _ => throw new ArgumentOutOfRangeException(nameof(side))
        };
    }
}
