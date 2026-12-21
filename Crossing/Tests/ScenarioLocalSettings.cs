#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Crossing
{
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
            Console.Write(ScenarioFiles.Json(new { batch, ordinaryDefaults=settings.OrdinarySession,
                fields, effective = settings.EffectiveRows() }));
        }
    }
}
