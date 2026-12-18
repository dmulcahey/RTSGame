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
                (GridField("startRare"), 100), (GridField("capturePercent"), 50));
            foreach (int seat in new[] { 0, 1 })
            foreach (bool interrupted in new[] { true, false })
            {
                int other = 1 - seat;
                var d = Match(settings);
                var (id, worker, _) = RetakeSite(d, seat, Hull.Heavy);
                int shop = d.ExtraWorks(seat);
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
                        !loss.Units.Any(c => c.Seat == seat && c.Kind == Hull.Heavy) && !d.Apply(seat, request),
                        "Lethal workshop hit failed to interrupt final assembly cleanly");
                    // Replace the eligible works only. Restart with the same
                    // worker, exposed hull and balance under the same threat.
                    d.ExtraWorks(seat);
                    Require(d.Apply(seat, request), "Rebuilt shop did not release claim");
                    Advance(d, 2);
                    Require(Actor(d, seat, worker).WorkTicks == 1 && d.View(seat).Stock == settings.StartAlloy,
                        "Interrupted progress or duplicate charge survived");
                    d.Step();
                }
                var done = ShelterPacket(d, seat);
                var vehicle = done.Units.Single(c => c.Seat == seat && c.Kind == Hull.Heavy);
                Require(vehicle.Id != id && vehicle.Rounds == 0 && !done.Wrecks.Any(w => w.Id == id) &&
                    done.Stock == settings.StartAlloy - (settings.Price(Hull.Heavy) + 1) / 2 &&
                    done.Rare == settings.StartRare - (settings.RareCost(Hull.Heavy) + 1) / 2 &&
                    !d.Apply(seat, request), "Wrong identity, ammunition, cost or duplicate assembly");
                int gun = d.SpanFixture(other, Hull.Patrol, 0, seat == 0 ? 5500 : -5500);
                Order(d, other, Maneuver.Attack, gun, vehicle.Id);
                d.Step();
                Require(Actor(d, seat, vehicle.Id).Health < vehicle.Health &&
                    !d.View(seat).Events.Any(ev => ev.Source == vehicle.Id),
                    "Recommissioned vehicle ignored fire or gained a free shot");
            }
            Console.WriteLine("PASS both banks: workshop lost either side of commissioning, restart, one debit and empty recovered vehicle under fire");
        }
    }
}
