#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
    // Checks only. Report the chart and wire limits independently of the
    // player's SurveyDimensions and generated survey.
    public sealed partial class RidgeMap
    {
        internal static object StageLimits() => new
        {
            Version, LandFields, Extension, Fields, StationStep, MaxStation,
            CompactInset, CatchmentBelts, WidestLand, LowestY, BasinEnd,
            RidgeLayout.MinX, RidgeLayout.MaxX, RidgeLayout.OriginX, RidgeLayout.MaxY,
            RidgeCoast.ShelfReach, RidgeCoast.FlankReach, RidgeCoast.Offing,
            RidgeCoast.Reach, RidgeCoast.ReturnWidth, RidgeCoast.StandOff,
            SoundingMargin=RidgeCoast.StageSoundingMargin
        };
    }

    public sealed partial class RidgeCoast
    {
        internal static int StageSoundingMargin => SoundingMargin;
    }

    // Run the player's loader without opening a personal profile. A batch
    // capture deliberately has a different workload default from a live game.
    internal static class ScenarioLocalSettings
    {
        internal static void Print(string? file, bool batch)
        {
            var options = new List<string>();
            if (batch) options.Add("-batchmode");
            var defaults = new RidgeLocalSettings(options.ToArray());
            if (file != null)
            {
                options.Add("-ridge-local-settings");
                options.Add(Path.GetFullPath(file));
            }
            var settings = new RidgeLocalSettings(options.ToArray());
            var fields = RidgeLocalSettings.Fields.Select(field => new
            {
                key = field.Key, label = field.Label,
                min = field.Min, max = field.Max, step = field.Step,
                initial = defaults[field.Key], value = settings[field.Key],
                display = field.Format(settings[field.Key]), choices = field.Choices,
                allowedValues = field.AllowedValues, locked = settings.IsLocked(field.Key)
            });
            var stage = new
            {
                limits = RidgeMap.StageLimits(), standardRules = RidgeConfig.Standard.Digest,
                guardSpeedMmPerSecond = Duel.GuardProjectileSpeed.Initial,
                aimRevision = RidgeMountGeometry.AimRevision, patrolGeometry = RidgeMountGeometry.Identity(),
                groundedGeometry = RidgeScaleData.GroundedGeometry
            };
            Console.Write(ScenarioFiles.Json(new { batch, ordinaryDefaults=settings.OrdinarySession,
                fields, effective = settings.EffectiveRows(), stage }));
        }
    }
}
