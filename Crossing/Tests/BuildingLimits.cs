#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void BuildingLimits()
        {
            // Check each setting against the v14 contract, independently
            // of the catalogue used by the panel and the command validator.
            var limits = new[]
            {
                (Key: "hqLimit",    Slot: 184, Role: Hull.Base,  Initial: 2, Max: 4),
                (Key: "depotLimit", Slot: 185, Role: Hull.Depot, Initial: 6, Max: 12),
                (Key: "towerLimit", Slot: 186, Role: Hull.Tower, Initial: 6, Max: 8),
                (Key: "dockLimit",  Slot: 187, Role: Hull.Dock,  Initial: 2, Max: 4)
            };
            var standard = RidgeConfig.Default;
            Require(RidgeConfig.MaxLandBuildingsPerSide == 24 && RidgeConfig.MaxDocks == 4 &&
                RidgeConfig.MaxBuildingsPerSide == 28 && standard.BuildingLimit((Hull)255) == 0,
                "Building transport capacity or unknown role");
            var text = standard.ExportText();
            var solo = Match(solo: true);
            var pvp = Match();
            solo.Step();
            pvp.Step();
            int hq = Own(solo, 0, Hull.Base).Id;
            Order(solo, 0, Maneuver.Train, hq, (int)Hull.Worker);
            var paid = Actor(solo, 0, hq);
            var job = paid.Jobs.Single();
            int balance = solo.View(0).Stock;
            foreach (var (key, slot, role, initial, max) in limits)
            {
                var field = RidgeConfig.Setting(slot);
                Require(field.Key == key && field.Group == "Buildings" && field.Live &&
                    field.Min == 1 && field.Step == 1 && field.Max == max && field.Initial == initial &&
                    standard.BuildingLimit(role) == initial, $"Building control {key}");
                string line = $"{key}={initial}";
                foreach (var invalid in new[] { "", $"{key}=0", $"{key}={max + 1}", $"{line}\n{line}" })
                    Require(!RidgeConfig.TryImportText(text.Replace(line, invalid), out _, out var error) &&
                        error.Length > 0, $"Malformed {key} loaded");

                int revision = solo.ConfigRevision;
                var change = new Directive(Maneuver.Tune, slot, 1, revision);
                var network = new Directive(Maneuver.Tune, slot, 1, 0);
                Require(!pvp.Apply(0, network) && !pvp.Apply(1, network) && !solo.Apply(1, change) &&
                    !solo.Apply(0, new Directive(Maneuver.TuneActor, hq, RidgeScope.Pack(slot, 1), revision)) &&
                    !solo.Apply(0, new Directive(Maneuver.TuneFuture, slot, 1, revision)) &&
                    !solo.Apply(0, new Directive(Maneuver.Tune, slot, 0, revision)) &&
                    !solo.Apply(0, new Directive(Maneuver.Tune, slot, max + 1, revision)) &&
                    solo.ConfigRevision == revision, $"Invalid or unauthorized {key} edit");
                Adjust(solo, slot, 1);
                Require(!solo.Apply(0, new Directive(Maneuver.Tune, slot, max, revision)),
                    $"Stale {key} edit");
            }
            Require(limits.All(l => solo.Config.BuildingLimit(l.Role) == 1), "Live building allowances");
            Order(solo, 0, Maneuver.Pause, 1);
            foreach (var limit in limits) Adjust(solo, limit.Slot, limit.Max);
            var after = Actor(solo, 0, hq);
            Require(solo.Tick == 1 && solo.ConfigRevision == 8 && pvp.Config.Equals(standard) &&
                limits.All(l => solo.Config.BuildingLimit(l.Role) == l.Max) &&
                after.Jobs.Single().Id == job.Id && after.QueueTicks == paid.QueueTicks &&
                after.PaidAlloy == job.Alloy && solo.View(0).Stock == balance,
                "Global limits crossed matches or changed paid production");
            Console.WriteLine("PASS Building limits 2/6/6/2, live 1/1/1/1, paused 4/12/8/4, paid training retained, invalid and scoped edits denied");
        }
    }
}
