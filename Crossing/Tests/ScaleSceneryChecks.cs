#nullable enable
using System;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // These frame names are used by the client for the four residents
        // and the fixed, rolling and planted civilian assemblies. A second
        // resize must still use the native master as its reference.
        internal static void ScaleScenery()
        {
            foreach (string key in new[]
            {
                "HarborEast", "HarborWest", "FreightEast", "FreightWest",
                "Handcart", "Cart-drums", "Cart-flowers", "Cart-floats", "Forklift",
                "Lift-public", "Lift-east", "Booth-west", "MarketRow", "Canteen",
                "Glasshouse", "Cable-gantry", "Loft", "Market", "Market-with-lift",
                "QuayParasol", "QuayTier", "QuayUpright", "Fir", "FirSlim", "FirWide",
                "Larch", "LarchSlim", "LarchWide"
            })
            {
                var original = RidgeScale.Get(key);
                int x = original.SourceWidth, z = original.SourceDepth, y = original.SourceHeight;
                var first = original.Resized(x + 121, z + 53, y + 74);
                var next = first.Resized(x + 39, z + 83, y + 61);
                Require(next.Key == key && next.Faction == null && next.Kind == null &&
                    next.SourceWidth == x && next.SourceHeight == y && next.SourceDepth == z,
                    key + " lost its civilian master");
                Require(Math.Abs(next.ScaleX * x - (x + 39)) < .01f &&
                    Math.Abs(next.ScaleY * y - (y + 61)) < .01f &&
                    Math.Abs(next.ScaleZ * z - (z + 83)) < .01f,
                    key + " compounded a prior resize or swapped depth and height");
                Require(next.Resized(x, z, y).Unchanged && RidgeScale.Get(key).Equals(original),
                    key + " failed to restore its master or changed other instances");
            }
        }
    }
}
