#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A packed building leaves the live roster. A paused type edit must
        // still reach it without exposing a second target or healing damage.
        internal static void FreightProfiles()
        {
            foreach (var payload in new[] { Hull.Workshop, Hull.Radiator })
            foreach (bool returning in new[] { false, true })
            {
                var (d, mover, _, _, lot) = ProjectRoad(0, Hull.Mover, payload, fog: true, solo: true);
                string key = payload + ".hp";
                int field = GridField(key);
                string predicate=$"FreightProfiles/{payload}/{(returning ? "return" : "advance")}";
                int started=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate);
                ChangeActor(d, lot, key, 750);
                d.DamagePost(lot, 375);
                var start = Actor(d, 0, lot);
                var load = DispatchShop(d, 0, mover, lot);
                Require(load.Health == 375 && load.Maximum == 750, "Missing personal freight profile");
                Advance(d, 60);
                Order(d, 0, Maneuver.Pause, 1);
                int tick = d.Tick;
                Adjust(d, GridField("repairCost"), d.Config.RepairCost + 1);
                Require(!d.Apply(0, new Directive(Maneuver.TuneActor, lot,
                    RidgeScope.Pack(field, 900), d.ConfigRevision)), "Detached shop remained individually editable");
                int expected = 750;
                if (returning)
                {
                    // A repeat of the base value clears the hidden override.
                    Adjust(d, field, d.Config[field]);
                    Require(Actor(d, 0, mover).Detail.Maximum == d.Config[field], "Skipped loaded type reset");
                    expected = 800;
                    Adjust(d, field, expected);
                }
                var cargo = ShelterPacket(d, 0).Units.Single(c => c.Id == mover).Detail;
                Require(d.Tick == tick && cargo.Load == lot && cargo.Maximum == expected &&
                    cargo.Health == expected / 2, "Cargo report changed identity, fraction or tick");
                Order(d, 0, Maneuver.Pause, 0);
                if (returning) ProjectOp(d, 0, mover, FieldOp.Return);
                Until(d, 2200, () => Actor(d, 0, mover).Detail.Load == 0, "Freight never unloaded");
                // An unrelated setting left in the actor overlay would make
                // the first post-unload packet fail strict profile decoding.
                var report = ShelterPacket(d, 0);
                var restored = report.Units.Single(c => c.Id == lot);
                Require(((restored.X, restored.Y) == (start.X, start.Y)) == returning &&
                    restored.Maximum == expected && restored.Health == expected / 2 &&
                    (restored.ActorStats ?? report.Config)[field] == expected,
                    "Returned cargo identity, scoped maximum or damage changed");
                Scenario.ObserveOutcome(predicate,new { Payload=payload.ToString(), Returning=returning, Lot=lot, restored.Maximum, restored.Health, Started=started, d.Tick },
                    "RIDGE_ROLES.DuelChecks.LandmarkChecks");
            }
            Console.WriteLine("PASS loaded workshop and radiator edits, private profiles, delivery and return");
        }
    }
}
