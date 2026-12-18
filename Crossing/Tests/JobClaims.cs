#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A paid order is identified independently from the slot it now occupies.
        // Use the same setup and shelter lane as the garrison checks.
        private static void JobClaims()
        {
            var setup = Preset((GridField("startAlloy"), 1200), (GridField("startRare"), 200),
                (GridField("progression"), 0), (GridField("fog"), 0),
                (GridField("deployTicks"), 15), (GridField("queueLimit"), 3));
            foreach (int seat in new[] { 0, 1 })
            {
                int rival = 1 - seat;
                var d = Match(setup, solo: true);
                int site = d.ExtraWorks(seat);
                int hq = Own(d, seat, Hull.Base).Id;
                int alloy = d.View(seat).Stock, rare = d.View(seat).Rare;
                int fee = setup.Price(Hull.Heavy), premium = setup.RareCost(Hull.Heavy);
                var old = d.View(seat).Units.Select(u => u.Id).ToArray();
                for (int i = 0; i < 3; i++) Order(d, seat, Maneuver.Train, site, (int)Hull.Heavy);
                Advance(d, 5);
                // A solo helper cannot serialize seat 1. Read both wire views
                // from identically issued jobs in a genuine two-seat game.
                var peer=Match(setup);
                var peerSite=peer.ExtraWorks(seat);
                for(int k=0;k<3;k++) Order(peer,seat,Maneuver.Train,peerSite,(int)Hull.Heavy);
                Advance(peer,5);
                Require(peerSite==site && Actor(d,seat,site).Jobs.SequenceEqual(Actor(peer,seat,site).Jobs),
                    "Fixture must agree before applying solo tuning");
                var first = ShelterPacket(peer, seat).Units.Single(u => u.Id == site);
                var ids = first.Jobs.Select(j => j.Id).ToArray();
                Require(ids.Length == 3 && ids.Distinct().Count() == 3 &&
                    first.Jobs.All(j => j.Kind == Hull.Heavy && j.Alloy == fee && j.Rare == premium &&
                        j.Duration == setup.Duration(j.Kind) && j.DeployTicks == 15) &&
                    !ShelterPacket(peer, rival).Units.Single(u => u.Id == site).Jobs.Any(),
                    "Duplicate orders lost identity, quote or privacy");
                Directive Cancel(int i) => new Directive(Maneuver.CancelJob, site, ids[i]);
                var next = new Directive(Maneuver.Train, site, (int)Hull.Worker);
                Require(!d.Apply(rival, Cancel(0)) && !d.Apply(seat,
                    new Directive(Maneuver.CancelJob, hq, ids[0])) && !d.Apply(seat, next),
                    "Foreign cancellation, misplaced ticket or overbooking");
                // Queue depth and terms change while the current order is in progress.
                Adjust(d, GridField("costPercent"), 150);
                Adjust(d, GridField("trainPercent"), 50);
                Adjust(d, GridField("deployTicks"), 3);
                Adjust(d, GridField("queueLimit"), 1);
                Require(Actor(d, seat, site).Queued == 3 && d.Apply(seat, Cancel(1)) &&
                    !d.Apply(seat, Cancel(1)) && Actor(d, seat, site).QueueTicks == first.QueueTicks &&
                    Actor(d, seat, site).Jobs.Select(j => j.Id).SequenceEqual(new[] { ids[0], ids[2] }) &&
                    d.View(seat).Stock == alloy - 2 * fee && d.View(seat).Rare == rare - 2 * premium,
                    "Middle cancellation disturbed paid terms or refunded twice");
                Require(d.Apply(seat, Cancel(0)) && !d.Apply(seat, Cancel(0)) && !d.Apply(seat, next) &&
                    Actor(d, seat, site).Jobs.Single().Id == ids[2] &&
                    d.View(seat).Stock == alloy - fee && d.View(seat).Rare == rare - premium,
                    "Stale head cancellation reached its successor or repriced the refund");
                Advance(d, setup.Duration(Hull.Heavy));
                var ready = Actor(d, seat, site);
                Require(ready.QueueTicks == 0 && ready.DeployTicks == 15 && ready.State != Work.Blocked,
                    "Quoted dispatch delay lost or confused with a blocked exit");
                var plugs = d.PlugDoors(site);
                Advance(d, ready.DeployTicks + 1);
                var held = Actor(d, seat, site);
                Require(held.State == Work.Blocked && held.DeployTicks == 0 &&
                    held.Jobs.Single().Id == ids[2], "Blocked dispatch lost its ticket");
                d.StrikeSite(plugs[0]);
                Until(d, 8, () => Actor(d, seat, site).Queued == 0, "Exit did not release");
                Advance(d, 20);
                Require(d.View(seat).Units.Count(u => u.Seat == seat && u.Kind == Hull.Heavy &&
                    !old.Contains(u.Id)) == 1 && !d.Apply(seat, Cancel(2)) &&
                    d.View(seat).Stock == alloy - fee && d.View(seat).Rare == rare - premium,
                    "Release duplicated a recruit, recharged or allowed a post-deployment refund");
                Order(d, seat, Maneuver.Train, site, (int)Hull.Worker);
                var fresh = Actor(d, seat, site).Jobs.Single();
                Require(!ids.Contains(fresh.Id) && fresh.Alloy == d.Config.Price(Hull.Worker) &&
                    fresh.Duration == d.Config.Duration(Hull.Worker) && fresh.DeployTicks == 3,
                    "Next order failed to use the new quote");
                int balance = d.View(seat).Stock;
                d.DamagePost(site, 1);
                int attacker = d.StageSiege(site);
                Order(d, rival, Maneuver.Attack, attacker, site);
                Until(d, 12, () => d.View(seat).Units.All(u => u.Id != site), "Attack did not destroy producer");
                Advance(d, fresh.Duration + fresh.DeployTicks + 1);
                Require(!d.Apply(seat, new Directive(Maneuver.CancelJob, site, fresh.Id)) &&
                    d.View(seat).Stock == balance && d.View(seat).Rare == rare - premium &&
                    d.View(seat).Units.Where(u => u.Seat == seat && u.Kind == Hull.Worker)
                        .All(u => old.Contains(u.Id) || plugs.Contains(u.Id)),
                    "Producer death granted cash or an orphan recruit");
            }
            Console.WriteLine("PASS both banks: quoted jobs, private IDs, cancel/replay, deployment, blocked release and producer loss");
        }
    }
}
