#nullable enable
using System;

namespace Crossing
{
    // Only the public state of an observed contact reaches these decisions.
    // In particular a held reel must not reveal the private research clock.
    internal sealed partial class DuelDesk
    {
        internal static string DepotCaption(DepotState state) => state switch
        {
            DepotState.None => "",
            DepotState.Linking => " · Linking",
            DepotState.LinkHeld => " · Link held",
            DepotState.Linked => " · Linked",
            DepotState.Offline => " · Offline",
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
    }

    internal sealed partial class RidgeEffects
    {
        // No network still permits ordinary production and grid cues.
        internal static (bool Changed,bool Running,bool Rack,bool Fitting) DepotCue(
            DepotState before,DepotState state,bool online) => state switch
        {
            DepotState.None => (false,online,false,false),
            DepotState.Linking => (state!=before,online,true,true),
            DepotState.LinkHeld => (state!=before,false,true,false),
            DepotState.Linked => (state!=before,online,true,false),
            DepotState.Offline => (state!=before,false,true,false),
            _ => throw new ArgumentOutOfRangeException(nameof(state))
        };
    }

    internal sealed partial class RidgeIndustry
    {
        internal static (bool Rack,bool Reel,bool Turning,bool Active) DepotFittings(DepotState state) =>
            state switch
            {
                DepotState.None => (false,false,false,false),
                DepotState.Linking => (true,true,true,false),
                DepotState.LinkHeld => (true,true,false,false),
                DepotState.Linked => (true,false,false,true),
                DepotState.Offline => (true,false,false,false),
                _ => throw new ArgumentOutOfRangeException(nameof(state))
            };
    }
}
