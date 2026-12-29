#if (CROSSING_DIAGNOSTICS || CROSSING_CHECKS) && !UNITY_EDITOR
#nullable enable
using System;
using System.IO;

namespace Crossing
{
    public sealed partial class DuelView
    {
        // The motion and live desk probes must use the same admitted fresh
        // survey as the terrain-only camera. Python checks the sealed result
        // separately before reuse. No release player depends on these samples.
        public static bool AdmittedLandscape(RidgeMap board, int draw)
        {
            ulong? stamp = draw switch
            {
                905595137 => 0xE81A115E43BEE41BUL,
                615 => 0x7BA3A49A767B1CDAUL,
                68231 => 0x1F412888DA4DEE81UL,
                249806689 => 0x76F58C19E86EE8D3UL,
                _ => null
            };
            bool compact = draw == 615 || draw == 249806689;
            return stamp.HasValue && board.SourceSeed == draw && board.SurveyStamp == stamp.Value &&
                board.CoverCount == RidgeConfig.Standard.CoverCount &&
                (board.Width, board.Height) == RidgeMap.SurveyDimensions(compact);
        }

#if CROSSING_DIAGNOSTICS
        // A terrain-only diagnostic, with no match, deployment, commands or private state.
        // LiveBoard(lobby:true) supplies the ordinary map. Use its actual public layout
        // and normal detached report barrier. Do not deserialize a historic board.
        public static DuelView LandscapeOnly(RidgeMap board, int draw, string lookSky = "Day")
        {
            var config = RidgeConfig.Standard;
            // Sample one second into the public shower, beyond the ordinary
            // half-second blend. Dry relighting stays at opening daylight.
            int tick = lookSky switch
            {
                "Day" or "Low" or "Angled" or "High" or "Overcast" => 0,
                "Rain" when config.WeatherTicks > Duel.Rate => checked(config.WeatherTicks + Duel.Rate),
                _ => throw new InvalidDataException("Unsupported landscape sky.")
            };
            if (!AdmittedLandscape(board, draw))
                throw new InvalidDataException("Unexpected fresh survey.");
            var layout = board.ForDeployment();
            if (!ReferenceEquals(layout.Survey, board.Survey) || !layout.FreePlacement)
                throw new InvalidDataException("Public survey changed during binding.");
            var features = new RidgeFeature[RidgeFeature.Limit];
            for (int i = 0; i < features.Length; i++)
                if (RidgeFeature.Exists(layout, i))
                    features[i] = new RidgeFeature { Seen = true, Health = RidgeFeature.Strength(config, i) };
            var amounts = new int[layout.SiteTotal];
            SeamMask seams = default;
            for (int i = 0; i < amounts.Length; i++)
                if (layout.Active(config, i))
                {
                    amounts[i] = layout.Deposit(config, i, RidgeCapacity.PairedSeats);
                    seams = seams.With(i);
                }
            return new DuelView
            {
                Layout = layout, Map = Arena.Ridge, Seat = 0, PublicAudience = true,
                Tick = tick, Paused = true, Config = config, FutureStats = config,
                Features = features, Remaining = amounts, ObservedSeams = seams
            }.WithRoster(RidgeRoster.Pair(Side.Custodians, Side.FarShore, false)).PublishDetached();
        }
#endif
    }
}
#endif
