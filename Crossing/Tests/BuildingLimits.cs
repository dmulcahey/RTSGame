#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void BuildingLimits()
        {
            // Check each binding independently of the catalogue used by
            // the panel and the command validator. All share one site pool.
            var limits = new[]
            {
                (Key: "hqLimit",    Slot: 184, Role: Hull.Base),
                (Key: "depotLimit", Slot: 185, Role: Hull.Depot),
                (Key: "towerLimit", Slot: 186, Role: Hull.Tower),
                (Key: "dockLimit",  Slot: 187, Role: Hull.Dock)
            };
            int max = RidgeCapacity.Sites;
            var standard = RidgeConfig.Standard;
            Require(standard.BuildingLimit((Hull)255) == 0, "Unknown building role received an allowance");
            var text = standard.ExportText();
            var solo = DeployedMatch(solo: true);
            var pvp = DeployedMatch();
            solo.Step();
            pvp.Step();
            int hq = Own(solo, 0, Hull.Base).Id;
            Order(solo, 0, Maneuver.Train, hq, (int)Hull.Worker);
            var paid = Actor(solo, 0, hq);
            var job = paid.Jobs.Single();
            int balance = solo.View(0).Stock;
            foreach (var (key, slot, role) in limits)
            {
                var field = RidgeConfig.Setting(slot);
                Require(field.Key == key && field.Group == "Buildings" && field.Live &&
                    field.Min == 0 && field.Step == 1 && field.Max == max && field.Initial == 0 && field.Format(0)=="Shared" &&
                    standard.BuildingLimit(role) == RidgeConfig.InitialSites, $"Building control {key}");
                string line = $"{key}={field.Initial}";
                foreach (var invalid in new[] { "", $"{key}=-1", $"{key}={max + 1}", $"{line}\n{line}" })
                    Require(!RidgeConfig.TryImportText(text.Replace(line, invalid), out _, out var error) &&
                        error.Length > 0, $"Malformed {key} loaded");

                int revision = solo.ConfigRevision;
                var change = new Directive(Maneuver.Tune, slot, 1, revision);
                var network = new Directive(Maneuver.Tune, slot, 1, 0);
                Require(!pvp.Apply(0, network) && !pvp.Apply(1, network) && !solo.Apply(1, change) &&
                    !solo.Apply(0, new Directive(Maneuver.TuneActor, hq, RidgeScope.Pack(slot, 1), revision)) &&
                    !solo.Apply(0, new Directive(Maneuver.TuneFuture, slot, 1, revision)) &&
                    !solo.Apply(0, new Directive(Maneuver.Tune, slot, -1, revision)) &&
                    !solo.Apply(0, new Directive(Maneuver.Tune, slot, max + 1, revision)) &&
                    solo.ConfigRevision == revision, $"Invalid or unauthorized {key} edit");
                Adjust(solo, slot, 1);
                Require(!solo.Apply(0, new Directive(Maneuver.Tune, slot, max, revision)),
                    $"Stale {key} edit");
            }
            Require(limits.All(l => solo.Config.BuildingLimit(l.Role) == 1), "Live building allowances");
            Order(solo, 0, Maneuver.Pause, 1);
            foreach (var limit in limits)
            {
                Adjust(solo, limit.Slot, max);
                Require(solo.Config.ConfiguredBuildingLimit(limit.Role)==max &&
                    solo.Config.BuildingLimit(limit.Role)==solo.Config.SiteLimit, "Last legal building allowance denied");
                Adjust(solo, limit.Slot, 0);
                Require(solo.Config.ConfiguredBuildingLimit(limit.Role)==0 &&
                    solo.Config.BuildingLimit(limit.Role)==solo.Config.SiteLimit,"Removed type cap still active");
            }
            var after = Actor(solo, 0, hq);
            int changes=limits.Length*3;
            Require(solo.Tick == 1 && solo.ConfigRevision == changes && pvp.Config.Equals(standard) &&
                solo.Config.Equals(standard) &&
                after.Jobs.Single().Id == job.Id && after.QueueTicks == paid.QueueTicks &&
                after.PaidAlloy == job.Alloy && solo.View(0).Stock == balance,
                "Global limits crossed matches or changed paid production");
            Scenario.ObserveOutcome(nameof(BuildingLimits),new {
                solo.Tick, solo.ConfigRevision, PairedRevision=pvp.ConfigRevision, Job=job.Id,
                after.QueueTicks, after.PaidAlloy, Stock=solo.View(0).Stock
            },RidgeAdminTicket);
            Console.WriteLine("PASS shared site limits lowered and restored, paid training retained, invalid and scoped edits denied");
        }
    }
}
