#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void RidgeHarvest()
        {
            // Both banks use all five home lanes. Choose a legal yield which
            // does not divide the finite deposit, so the last load is partial.
            var config = Preset((0, 0), (2, 50), (3, 150), (9, 200), (12, 2200), (15, 2200), (97, 0));
            var d = Match(config);
            int amount = config.Deposit(0), load = config.Load(false);
            int last = amount % load;
            Require(last > 0, "Partial cargo fixture needs a remainder");
            bool[] sawPartial = new bool[2], sawReturn = new bool[2];
            for (int seat = 0; seat < 2; seat++)
            {
                int node = seat * 3;
                var crew = d.View(seat).Units.Where(c => c.Kind == Hull.Worker).ToArray();
                Require(!d.Apply(seat, new Directive(Maneuver.Train, Own(d, seat, Hull.Base).Id,
                    (int)Hull.Worker)), "Spent future ore");
                foreach (var worker in crew) Order(d, seat, Maneuver.Gather, worker.Id, node);
            }

            for (int i = 0; i < 12000; i++)
            {
                d.Step();
                int finished = 0;
                for (int seat = 0; seat < 2; seat++)
                {
                    var v = d.View(seat);
                    int left = v.Remaining[seat * 3], cargo = 0;
                    foreach (var worker in v.Units.Where(c => c.Kind == Hull.Worker))
                    {
                        Require(worker.Cargo >= 0 && worker.Cargo <= load &&
                            !RidgeMap.Reference.Blocked(worker.X, worker.Y), "Invalid ore carrier");
                        if (worker.Cargo == 0) continue;
                        Require(worker.CargoKind == 0 && worker.State == Work.Return, "Invalid return load");
                        cargo += worker.Cargo;
                        if (worker.Cargo == last) sawPartial[seat] = true;
                        if (v.Stock == 0 && worker.Y < RidgeLayout.Pickup(seat, 0, 0).Y &&
                            worker.Y > RidgeLayout.Delivery(seat, false, 0).Y) sawReturn[seat] = true;
                    }
                    Require(left >= 0 && left + cargo + v.Stock == amount && v.Rare == 0,
                        $"Ore balance failed for seat {seat} at tick {d.Tick}");
                    if (v.Stock == amount) finished++;
                }
                if (finished == 2) break;
            }
            Advance(d, 300);
            foreach (int seat in new[] { 0, 1 })
            {
                var v = d.View(seat);
                Require(sawPartial[seat] && sawReturn[seat] && v.Stock == amount &&
                    v.Remaining[seat * 3] == 0 && v.Remaining[(1 - seat) * 3] == -1 &&
                    v.Units.All(u => u.Cargo == 0), $"Incomplete or leaked delivery on bank {seat}");
                var home = Own(d, seat, Hull.Base);
                Require(!d.Apply(seat, new Directive(Maneuver.Train, home.Id, (int)Hull.Heavy)),
                    "Alloy alone funded heavy");
                Order(d, seat, Maneuver.Train, home.Id, (int)Hull.Patrol);
                Require(d.View(seat).Stock == amount - config.Price(Hull.Patrol),
                    "Purchase did not spend the delivery");
            }

            var rare = Match(Preset((0, 400), (97, 0)));
            int mine = RidgeLayout.Mine(0) + 1;
            var carrier = Own(rare, 0, Hull.Worker);
            Order(rare, 0, Maneuver.Build, carrier.Id, RidgeLayout.Yard(0), (int)Hull.Depot);
            Until(rare, 3500, () => rare.View(0).Units.Any(c => c.Kind == Hull.Depot && c.BuildTicks == 0),
                "Worker failed to commission inland yard");
            var producer = Own(rare, 0, Hull.Depot);
            Order(rare, 0, Maneuver.Gather, carrier.Id, mine);
            Until(rare, 600, () => Actor(rare, 0, carrier.Id).Cargo > 0, "Rare mine unreachable");
            var laden = Actor(rare, 0, carrier.Id);
            Require(laden.CargoKind == 1 && laden.Cargo == rare.Config.Load(true) &&
                rare.View(0).Rare == 0 && rare.View(0).Remaining[mine] == rare.Config.Deposit(mine) - laden.Cargo,
                "Rare load was spent at pickup");
            int price = rare.Config.RareCost(Hull.Heavy);
            Until(rare, 6000, () => rare.View(0).Rare >= price, "Rare cargo not delivered");
            Require(!rare.Apply(0, new Directive(Maneuver.Train, Own(rare,0,Hull.Base).Id, (int)Hull.Heavy)),
                "HQ bypassed depot requirement with sufficient funds");
            var funded = rare.View(0);
            Order(rare, 0, Maneuver.Train, producer.Id, (int)Hull.Heavy);
            Require(rare.View(0).Rare == funded.Rare - price &&
                rare.View(0).Stock == funded.Stock - rare.Config.Price(Hull.Heavy), "Heavy double debit");
            Console.WriteLine("PASS Ridge two-bank ore conservation, partial return, rare delivery and spend");
        }

        private static void RidgeProduction()
        {
            // Rally successive recruits to each real exit. Only after every
            // exit is occupied should the next paid worker be held back.
            var d = Match(Preset((0, 800), (4, 50), (6, 150)));
            var hq = Own(d, 0, Hull.Base);
            int opening = d.View(0).Units.Length;
            int duration = d.Config.Duration(Hull.Worker);
            int highest = 0;
            for (int i = 0; i < RidgeLayout.SlotCount; i++)
            {
                var exit = RidgeLayout.Exit(0, false, i);
                Order(d, 0, Maneuver.Rally, hq.Id, exit.X, exit.Y);
                Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Worker);
                var job = Actor(d, 0, hq.Id);
                Require(job.Queued == 1 && job.Next == Hull.Worker && job.QueueTicks == duration,
                    "Producer did not reserve a complete job");
                Advance(d, duration - 1);
                Require(d.View(0).Units.Length == opening + i, "Instant recruit");
                d.Step();
                var child = d.View(0).Units.Single(u => At(u, exit));
                Require(child.Id > highest && child.Kind == Hull.Worker &&
                    (child.TargetX, child.TargetY) == exit, "Rally or identity changed at exit");
                highest = child.Id;
            }

            int before = d.View(0).Stock;
            Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Worker);
            Order(d, 0, Maneuver.Stop, hq.Id);
            Advance(d, duration + 120);
            var held = Actor(d, 0, hq.Id);
            int paid = before - d.Config.Price(Hull.Worker);
            Require(held.Queued == 1 && held.State == Work.Blocked && held.QueueTicks == 0 &&
                d.View(0).Stock == paid && d.View(0).Units.Length == opening + RidgeLayout.SlotCount,
                "Blocked exit discarded a paid order or spawned through a unit");
            var free = RidgeLayout.Exit(0, false, RidgeLayout.SlotCount - 1);
            int occupant = d.View(0).Units.Single(u => At(u, free)).Id;
            March(d, 0, occupant, (free.X, free.Y - 2200));
            Until(d, 90, () => Actor(d, 0, hq.Id).Queued == 0, "Paid order failed to resume");
            var released = d.View(0).Units.Single(u => At(u, free));
            Require(released.Id == highest + 2 && d.View(0).Stock == paid &&
                Actor(d, 0, occupant).Y <= free.Y - 1700, "Blocked spawn reused or skipped an ID, overlapped or charged twice");
            Advance(d, 120);
            Require(d.View(0).Units.Length == opening + RidgeLayout.SlotCount + 1, "Duplicate spawn");
            for (int i = 0; i < d.Config.QueueLimit; i++)
                Order(d, 0, Maneuver.Train, hq.Id, (int)Hull.Worker);
            before = d.View(0).Stock;
            Require(!d.Apply(0, new Directive(Maneuver.Train, hq.Id, (int)Hull.Worker)) &&
                d.View(0).Stock == before, "Queue overflow changed stock");
            Console.WriteLine("PASS Ridge real exits, paid blocked order, release, rally and queue limit");
        }

        private static void CheckRidgeCapacity()
        {
            var d = Match(Preset((0, 2000)));
            // Lose a middle ID before replacing it. New recruits must retain
            // their identity after the casualty compacts the server roster.
            int lost = Own(d, 0, Hull.Worker).Id;
            var hostile = RidgeLayout.Start(1, 7);
            March(d, 0, lost, (hostile.X, hostile.Y - 8500));
            Until(d, TravelTicks(d, 0, lost, (hostile.X, hostile.Y - 8500)) + 3000,
                () => !d.View(0).Units.Any(c => c.Id == lost), "Worker raid did not take a loss");
            Require(!Go(d, 0, lost, RidgeLayout.OriginX, d.View(0).Layout.MainY) && d.View(0).Events.Count(e =>
                e.Target == lost && e.Lethal) == 1, "Casualty accepted orders or lost terminal hit");

            int[] producers = { Own(d, 0, Hull.Base).Id, Own(d, 1, Hull.Base).Id };
            int[] recruits = { 42, 41 };
            for (int i = 0; i < recruits[0]; i++)
            {
                for (int seat = 0; seat < 2; seat++)
                {
                    if (i >= recruits[seat]) continue;
                    Order(d, seat, Maneuver.Train, producers[seat], (int)Hull.Worker);
                    if (i + 1 != recruits[seat]) continue;
                    int stock = d.View(seat).Stock;
                    Require(!d.Apply(seat, new Directive(Maneuver.Train, producers[seat], (int)Hull.Worker)) &&
                        d.View(seat).Stock == stock, "Queued worker did not reserve the last population slot");
                }
                Until(d, d.Config.Duration(Hull.Worker) + 450, () =>
                    Actor(d, 0, producers[0]).Queued == 0 && Actor(d, 1, producers[1]).Queued == 0,
                    $"Full muster stalled at recruit {i + 1}");
                // Orders for replacement IDs beyond the original 100 must
                // still resolve by identity, including at the last free slot.
                for (int seat = 0; seat < 2; seat++)
                {
                    if (i >= recruits[seat]) continue;
                    var unit = d.View(seat).Units.Where(c => c.Seat == seat).MaxBy(c => c.Id)!;
                    if (unit.Id <= 100) continue;
                    var home = RidgeLayout.Home(seat);
                    int offset = i == 40 ? 4500 : 1500;
                    var destination = (home.X + (seat == 0 ? offset : -offset), home.Y - 8500);
                    March(d, seat, unit.Id, destination);
                    Until(d, 600, () => At(Actor(d, seat, unit.Id), destination),
                        $"Replacement {unit.Id} ignored its march");
                }
            }
            var roster = new[] { 0, 1 }.SelectMany(seat =>
                d.View(seat).Units.Where(u => u.Seat == seat && RidgeStats.Mobile(u.Kind))).ToArray();
            Require(roster.Length == 100 && roster.Count(u => u.Seat == 0) == 50 &&
                roster.Select(u => u.Id).Distinct().Count() == roster.Length &&
                roster.All(u => u.Id != lost) && roster.Count(u => u.Id > 100) >= 2,
                "Missing, duplicate or recycled IDs at full muster");
            foreach (var u in roster)
            {
                Require(!RidgeMap.Reference.Blocked(u.X, u.Y), $"Spawned inside terrain {u.Id}");
                foreach (var other in roster.Where(o => o.Id < u.Id)) CheckGap(u, other);
                Order(d, u.Seat, Maneuver.Stop, u.Id);
            }
            foreach (var u in roster)
                Require(At(Actor(d, u.Seat, u.Id), (u.X, u.Y)), "Roster changed during individual orders");
            Console.WriteLine($"PASS Ridge 100 simultaneous mobiles, paid capacity, casualty and stable IDs through {roster.Max(c => c.Id)}");
        }
    }
}
