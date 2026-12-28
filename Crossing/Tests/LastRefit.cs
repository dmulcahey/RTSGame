#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Same field crew and hull. A real hostile shot removes the only
        // qualified workshop just before, or just after, commissioning.
        internal static void LastRefit()
        {
            var settings = Preset((GridField("progression"), 0), (GridField("captureTicks"), 3),
                (GridField("startAlloy"), RidgeConfig.Standard.Price(Hull.Depot)),
                (GridField("startRare"), 100), (GridField("capturePercent"), 50));
            foreach (int seat in new[] { 0, 1 })
            foreach (bool interrupted in new[] { true, false })
            {
                int other = 1 - seat;
                // Use a surveyed, placeable workshop. A fixed permit box
                // can block the Heavy's line to the actual outer face.
                var (d,shop) = SiegePost(settings,seat,solo:false);
                var lot = Actor(d,seat,shop);
                var (id, worker, _) = RetakeSite(d, seat, Hull.Heavy);
                // RetakeSite uses a Heavy to disable the opposing hull.
                // Account for that gun before testing the new assembly.
                int support = Own(d,seat,Hull.Heavy).Id;
                var request = new Directive(Maneuver.Recover, worker, id, 1);
                var original = ShelterPacket(d, seat).Wrecks.Single(w => w.Id == id);
                Require(d.Apply(seat, request), "Recovery order");
                Advance(d, 2);
                Require(Actor(d, seat, worker).WorkTicks == 1, "Need final service tick");
                if (!interrupted) d.Step();
                d.DamagePost(shop, 1);
                int attacker = d.StageSiege(shop);
                Order(d, other, Maneuver.Attack, attacker, shop);
                d.Step();
                var loss = ShelterPacket(d, seat);
                Require(loss.Events.Any(ev => ev.Target == shop && ev.Lethal) &&
                    loss.Units.All(u => u.Id != shop) && !d.View(other).Units.Single(u => u.Id == worker).Capturing,
                    "Missing workshop casualty or exposed recovery");
                if (interrupted)
                {
                    var crew = Actor(d, seat, worker);
                    Require(crew.Standby == Standby.Research && !crew.Capturing && crew.WreckId == 0 &&
                        loss.Stock == settings.StartAlloy && loss.Rare == settings.StartRare &&
                        loss.Wrecks.Single(w => w.Id == id).Equals(original) &&
                        loss.Units.Single(c => c.Seat == seat && c.Kind == Hull.Heavy).Id == support &&
                        !d.Apply(seat, request),
                        "Lethal workshop hit failed to interrupt final assembly cleanly");
                    // Replace the eligible works only. Restart with the same
                    // worker, exposed hull and balance under the same threat.
                    d.StageLandmarkActor(seat,Hull.Depot,lot.X,lot.Y);
                    Require(d.Apply(seat, request), "Rebuilt shop did not release claim");
                    Advance(d, 2);
                    Require(Actor(d, seat, worker).WorkTicks == 1 && d.View(seat).Stock == settings.StartAlloy,
                        "Interrupted progress or duplicate charge survived");
                    d.Step();
                }
                var done = ShelterPacket(d, seat);
                var vehicle = done.Units.Single(c => c.Seat == seat && c.Kind == Hull.Heavy && c.Id != support);
                Require(vehicle.Id != id && vehicle.Rounds == 0 && !done.Wrecks.Any(w => w.Id == id) &&
                    done.Stock == settings.StartAlloy - (settings.Price(Hull.Heavy) + 1) / 2 &&
                    done.Rare == settings.StartRare - (settings.RareCost(Hull.Heavy) + 1) / 2 &&
                    !d.Apply(seat, request), "Wrong identity, ammunition, cost or duplicate assembly");
                var field = d.View(seat).Layout;
                // Fire off the centre line so the rival crew is clear.
                int gun = TerrainStand(d,field,other,Hull.Patrol,
                    RidgeLayout.OriginX+(seat == 0 ? 5500 : -5500),field.MainY+field.LaneClearance(0)/2);
                Order(d, other, Maneuver.Attack, gun, vehicle.Id);
                d.Step();
                // Guard fire lands after travel. A launch cannot damage
                // the newly assembled vehicle on the order tick.
                Require(Actor(d,seat,vehicle.Id).Health == vehicle.Health, "Immediate Guard damage");
                FinishGuard(d,1);
                var hit = GuardTrace(d.View(seat),gun,vehicle.Id);
                Require(hit.Damage>0 && Actor(d, seat, vehicle.Id).Health < vehicle.Health &&
                    !d.View(seat).Events.Any(ev => ev.Source == vehicle.Id),
                    "Recommissioned vehicle ignored fire or gained a free shot");
            }
            Console.WriteLine("PASS both banks: workshop lost either side of commissioning, restart, one debit and empty recovered vehicle under fire");
        }
    }
}
