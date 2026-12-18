#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // #149. One reference board, stock rules, two live economies. Phase barriers
        // synchronize the fixture. Each order uses the issuing seat's own survey,
        // crew and current contacts. Only the negative checks reuse a lost contact.
        internal static void CombinedOrders()
        {
            var d = Match();
            var m = d.View(0).Layout;
            var c = d.View(0).Config;
            int[] seats = { 0, 1 };
            int[] builder = new int[2], raider = new int[2], depot = new int[2], guard = new int[2];
            int[] enemyPost = new int[2], threat = new int[2], rareBefore = new int[2];
            int[] front = seats.Select(s => Enumerable.Range(0, PadCount).Single(p =>
                Owner(p) == s && Structure(p) == Hull.Depot && m.Pad(p) == m.Expansion(s))).ToArray();
            int[] seam = seats.Select(s => Enumerable.Range(0, SiteCount).Single(n =>
                (m.Site(n).X, m.Site(n).Y) == m.Rare(s))).ToArray();
            int Sign(int s) => Math.Sign(m.Expansion(s).X - OriginX);
            (int X, int Y) Mouth(int s) => (OriginX + Sign(s) * Bank, s == 0 ? m.MainY : m.BypassY);
            (int X, int Y) Lookout(int s)
            {
                var site = m.Expansion(1 - s);
                // Overlook the public apron from the corresponding bridge approach.
                return (site.X + Sign(s) * (c.Reach(Hull.Patrol) - 1200), site.Y + (s == 0 ? 3500 : -3500));
            }
            Contact Owned(DuelView v, int id) => v.Units.Single(u => u.Seat == v.Seat && u.Id == id);
            // Avoid allocating two full snapshots every tick of a long worker march.
            void Both(string phase, int budget, Func<int, DuelView, bool> done)
            {
                int end = d.Tick + budget;
                while (true)
                {
                    int pending = Array.FindIndex(seats, s => !done(s, d.View(s)));
                    if (pending < 0) return;
                    Require(d.Tick < end && d.Winner < 0, $"combined {phase} seat {pending} stalled at tick {d.Tick}");
                    Advance(d, Math.Min(Duel.Rate / 3, end - d.Tick));
                }
            }
            int road = Duel.Rate * (m.Margin / Math.Min(c.Speed(Hull.Worker, Side.FarShore),
                c.Speed(Hull.Worker, Side.Custodians)) + 35);
            const int branch = 1;
            foreach (int s in seats)
            {
                var v = d.View(s);
                var crew = v.Units.Where(u => u.Seat == s && u.Kind == Hull.Worker)
                    .OrderBy(u => Math.Abs(u.X - OriginX)).ToArray();
                builder[s] = crew[0].Id;
                int lane = Mouth(s).Y;
                raider[s] = v.Units.Where(u => u.Seat == s && u.Kind == Hull.Patrol)
                    .OrderBy(u => Math.Abs(u.Y - lane)).First().Id;
                Require(v.Stock < c.Price(Hull.Depot) && v.Delivered == 0 &&
                    !d.Apply(s, new Directive(Maneuver.Build, builder[s], front[s], (int)Hull.Depot)),
                    $"seat {s} could expand before any income");
                foreach (var worker in crew) Order(d, s, Maneuver.Gather, worker.Id, HomeNode(v.HomePad));
                Order(d, s, Maneuver.Stance, raider[s], (int)FirePolicy.Hold);
                March(d, s, raider[s], Mouth(s));
            }
            Both("first deliveries", 3 * c.GatherTicks, (s, v) => v.Stock >= c.Price(Hull.Depot));
            foreach (int s in seats)
            {
                var v = d.View(s);
                Require(v.Stock == c.StartAlloy + v.Delivered && Owned(v, builder[s]).Cargo == 0,
                    $"seat {s} unpaid or duplicate home load");
                Order(d, s, Maneuver.Build, builder[s], front[s], (int)Hull.Depot);
                Require(d.View(s).Stock == v.Stock - c.Price(Hull.Depot), $"seat {s} missing depot payment");
            }
            Both("front works", road + c.Duration(Hull.Depot), (s, v) =>
                At(Owned(v, raider[s]), Mouth(s)) && v.Units.Any(u => u.Seat == s && u.Kind == Hull.Depot &&
                    u.Pad == front[s] && u.BuildTicks == 0));
            foreach (int s in seats)
            {
                var v = d.View(s);
                depot[s] = Own(d, s, Hull.Depot).Id;
                Require(v.DeliveredRare == 0 && v.Observed(seam[s]) && v.Remaining[seam[s]] > 0 &&
                    !d.Apply(s, new Directive(Maneuver.Research, depot[s], branch)),
                    $"seat {s} missing rare sight or premature doctrine");
                Order(d, s, Maneuver.Gather, builder[s], seam[s]);
            }
            Both("rare return", 90 * Duel.Rate, (s, v) =>
                RidgeAdvance.CanStudy(v, Owned(v, depot[s]), branch));
            foreach (int s in seats)
            {
                var v = d.View(s);
                Order(d, s, Maneuver.Research, depot[s], branch);
                var paid = d.View(s);
                Require(v.DeliveredRare >= c.RequiredRare(branch) && v.Delivered >= c.RequiredAlloy(branch) &&
                    paid.Stock == v.Stock - c.ProjectAlloy(branch) && paid.Rare == v.Rare - c.ProjectRare(branch) &&
                    paid.ResearchSite == depot[s] && !d.Apply(s, new Directive(Maneuver.Train, depot[s], (int)Hull.Patrol)),
                    $"seat {s} unpaid or nonexclusive doctrine");
            }
            Advance(d, c.ProjectTicks(branch));
            foreach (int s in seats)
            {
                var v = d.View(s);
                Require(v.Doctrine == branch && !d.Apply(s, new Directive(Maneuver.Research, depot[s], 2)),
                    $"seat {s} doctrine did not commit");
                var post = m.ExitAt(front[s], 0);
                Order(d, s, Maneuver.Rally, depot[s], post.X, post.Y);
                Order(d, s, Maneuver.Train, depot[s], (int)Hull.Patrol);
                Require(d.View(s).Stock == v.Stock - c.Price(Hull.Patrol), $"seat {s} unpaid guard");
            }
            Advance(d, c.Duration(Hull.Patrol) + c.DeployTicks);
            foreach (int s in seats)
            {
                var v = d.View(s);
                guard[s] = v.Units.Single(u => u.Seat == s && u.Kind == Hull.Patrol && At(u, m.ExitAt(front[s], 0))).Id;
                Order(d, s, Maneuver.Stance, guard[s], (int)FirePolicy.Hold);
                rareBefore[s] = v.DeliveredRare;
            }

            // A probe inflicts one hit, then breaks contact. No firing on memory.
            // On the return, manually focus each newly trained guard on the intruder.
            for (int wave = 0; wave < 2; wave++)
            {
                foreach (int s in seats) March(d, s, raider[s], Lookout(s));
                Both("crossing", 45 * Duel.Rate, (s, v) => At(Owned(v, raider[s]), Lookout(s)));
                foreach (int s in seats)
                {
                    var v = d.View(s);
                    var site = v.Units.Single(u => u.Seat != s && u.Kind == Hull.Depot && u.Pad == front[1 - s]);
                    enemyPost[s] = site.Id;
                    Order(d, s, Maneuver.Attack, raider[s], site.Id);
                }
                d.Step();
                foreach (int s in seats)
                {
                    var v = d.View(s);
                    var hit = v.Events.Single(e => e.Tick == v.Tick && e.Target == depot[s] && e.Damage > 0);
                    threat[s] = v.Units.Single(u => u.Seat != s && u.Kind == Hull.Patrol && u.Id == hit.Source).Id;
                    Require(Owned(v, guard[s]).Fire == FirePolicy.Hold && Owned(v, depot[s]).Health < Owned(v, depot[s]).Maximum,
                        $"seat {s} guard stance or site damage");
                    if (wave == 0) March(d, s, raider[s], Mouth(s));
                    else Order(d, s, Maneuver.Attack, guard[s], threat[s]);
                }
                if (wave != 0) break;
                Both("withdrawal", 45 * Duel.Rate, (s, v) => At(Owned(v, raider[s]), Mouth(s)));
                foreach (int s in seats)
                    Require(d.View(s).Units.All(u => u.Id != threat[s] && u.Id != enemyPost[s]) &&
                        !d.Apply(s, new Directive(Maneuver.Attack, guard[s], threat[s])) &&
                        !d.Apply(s, new Directive(Maneuver.Attack, raider[s], enemyPost[s])),
                        $"seat {s} stale focus through fog");
            }
            int shots = 1 + c.Hits(Hull.Patrol) / c.Damage(Hull.Patrol);
            Both("counterfire", shots * c.Period(Hull.Patrol), (s, v) => v.Events.Any(e =>
                e.Source == guard[s] && e.Target == threat[s] && e.Lethal));
            foreach (int s in seats)
            {
                var v = d.View(s);
                Require(v.DeliveredRare > rareBefore[s] && v.Units.All(u => u.Id != raider[s]) &&
                    Owned(v, guard[s]).Health > 0, $"seat {s} lost supply or failed counterattack");
            }

            // Finish the physical return before switching the same crew to service.
            foreach (int s in seats)
            {
                int before = d.View(s).DeliveredRare;
                Until(d, 25 * Duel.Rate, () => d.View(s).DeliveredRare > before, $"seat {s} contested delivery");
                var v = d.View(s);
                var works = Owned(v, depot[s]);
                int damage = works.Maximum - works.Health;
                Require(damage > c.RepairAmount && Owned(v, builder[s]).Cargo == 0 &&
                    Enumerable.Range(0, SlotCount).Any(i => At(Owned(v, builder[s]), m.DeliveryAt(front[s], i, true))),
                    $"seat {s} missing damage or remote return");
                Order(d, s, Maneuver.Repair, builder[s], works.Id);
                int patches = (damage + c.RepairAmount - 1) / c.RepairAmount;
                Until(d, 10 * Duel.Rate + patches * c.RepairTicks, () => Actor(d, s, works.Id).Health == works.Maximum,
                    $"seat {s} repair did not finish");
                var end = d.View(s);
                Require(end.Stock - end.Delivered == v.Stock - v.Delivered - patches * c.RepairCost &&
                    end.Events.Any(e => e.Tick == end.Tick && e.Source == builder[s] && e.Target == works.Id && e.Repaired > 0) &&
                    end.Winner < 0, $"seat {s} service charge, repair event or unexpected end");
                Order(d, s, Maneuver.Gather, builder[s], seam[s]);
                Until(d, 25 * Duel.Rate, () => d.View(s).DeliveredRare > end.DeliveredRare, $"seat {s} failed restart");
                Console.WriteLine($"PASS combined {v.Own} seat {s}: paid works, {RidgeAdvance.Name(v.Own, branch)}, " +
                    $"lost sight, guard {guard[s]} countered {threat[s]}, repaired {damage} HP in {patches} patches, rare resumed");
            }
        }
    }
}
