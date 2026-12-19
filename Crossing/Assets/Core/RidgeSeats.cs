#nullable enable
using System;

namespace Crossing
{
    // Seats grant access. A faction describes a roster, a bank describes
    // terrain, and the local audience is never a playable seat.
    internal static class RidgeSeats
    {
        internal static bool Player(int seat) => (uint)seat < RidgeMap.Players;
        internal static int Rival(int seat) => Player(seat) ? 1 - seat :
            throw new ArgumentOutOfRangeException(nameof(seat));
        internal static Side OtherFaction(Side side) => side switch
        {
            Side.Custodians => Side.FarShore,
            Side.FarShore => Side.Custodians,
            _ => throw new ArgumentOutOfRangeException(nameof(side))
        };

        internal static void CheckPerspective(int pov)
        {
            if (pov != RidgeWatch.All && !Player(pov))
                throw new ArgumentOutOfRangeException(nameof(pov));
        }
    }
}
