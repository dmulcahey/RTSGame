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
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians);
            var m = d.View(0).Layout.ForDeployment();
            var c = d.View(0).Config;
            int[] seats = { 0, 1 };
            int[] builder = new int[2], raider = new int[2], depot = new int[2], guard = new int[2];
            int[] enemyPost = new int[2], threat = new int[2], rareBefore = new int[2];
            // Use survey geometry alone for staging. The worker must actually
            // observe the stock before receiving a gather order.
            (RidgeSite Site, int Seam, (int X, int Y) Post, (int X, int Y) Aim, (int X, int Y) Rear) Front(int bank)
            {
                int pitch = RidgeMap.ReliefPitch, range = c.Range(Hull.Patrol), reach = range + c.Sight(Hull.Patrol);
                int run = reach - range / 2;
                // Compare every active share at the same distance before widening
                // the search. A distant first seam can exhaust the drill's haul time.
                for (int row = 0; row <= RidgeHomestead.Radius / pitch; row++)
                for (int node = Mine(bank) + 1; node < m.DrySites; node++)
                {
                    if (m.CoastNode(node) || m.ReserveBase(node) != Mine(bank) + 1 || !m.Active(c, node)) continue;
                    var source = m.PickupAt(node, SlotCount / 2);
                    for (int i = 0; i <= 2 * row; i++)
                    {
                        int column = (i + 1) / 2 * (i % 2 == 0 ? 1 : -1);
                        var site = RidgeSiting.Site(m, 0, bank, Hull.Depot, source.X + column * pitch,
                            source.Y + m.Scale.Site(Hull.Depot).HalfY + 2 * Clearance + row * pitch);
                        var door = site.Delivery(SlotCount / 2, true);
                        if (!m.Fits(site) || !RidgeSiting.WorkFaces(m, site).Any() ||
                            !RidgeConvoy.Clear(m, Hull.Worker, source.X, source.Y, door.X, door.Y)) continue;
                        // Use an offset door to leave the centre line clear for the probe.
                        for (int index = 0; index < RidgeSite.ExitCount; index++)
                        {
                            var point = RidgeConvoy.Door(site, Hull.Patrol, index);
                            if (point.X == site.X || point.Y == site.Y || point.Y < site.Y - site.LocalHalfY) continue;
                            int dx = Math.Abs(point.X - site.X) > site.LocalHalfX ? Math.Sign(point.X - site.X) : 0;
                            int dy = dx == 0 ? 1 : 0;
                            int x = site.X + dx * site.LocalHalfX, y = site.Y + dy * site.LocalHalfY;
                            var aim = (X: x + dx * (range / 2), Y: y + dy * (range / 2));
                            if (!RidgeConvoy.Fits(m, Hull.Patrol, point.X, point.Y) ||
                                !m.FireLine(aim.X, aim.Y, x, y) || !m.FireLine(point.X, point.Y, aim.X, aim.Y)) continue;
                            // The withdrawal needs a clear sweep out of sight. A
                            // straight extension of the door normal can hit timber.
                            for (int j = 0; j <= 2 * (run / pitch); j++)
                            {
                                int side = (j + 1) / 2 * (j % 2 == 0 ? pitch : -pitch);
                                int along = (int)Math.Sqrt((long)run * run - (long)side * side);
                                var rear = (X: aim.X + dx * along - dy * side, Y: aim.Y + dy * along + dx * side);
                                if (site.Distance(rear.X, rear.Y) <= c.Sight(Hull.Depot) ||
                                    Battlefield.Length(rear.X - point.X, rear.Y - point.Y) <= c.Sight(Hull.Patrol) ||
                                    Battlefield.Length(rear.X - source.X, rear.Y - source.Y) <= c.Sight(Hull.Worker) ||
                                    !RidgeConvoy.Clear(m, Hull.Patrol, aim.X, aim.Y, rear.X, rear.Y)) continue;
                                Console.WriteLine($"Combined {m.Code} bank {bank} seam {node} pickup {source}, depot {(site.X, site.Y)}, post {point}, aim {aim}, withdrawal {rear}");
                                return (site, node, point, aim, rear);
                            }
                        }
                    }
                }
                throw new InvalidOperationException($"No supported combined drill on bank {bank} of {m.Code}");
            }
            var sites = seats.Select(Front).ToArray();
            (int X, int Y) Lookout(int s) => sites[1 - s].Aim;
            (int X, int Y) Withdraw(int s) => sites[1 - s].Rear;
            // Ordinary homeland deployment excludes a raid from the far bank.
            // Reject the old shortcut explicitly, then stage only the two
            // approach positions per seat after committing the real opening.
            foreach (int s in seats)
            {
                builder[s] = Own(d, s, Hull.Worker).Id;
                raider[s] = Own(d, s, Hull.Patrol).Id;
                var from = Withdraw(s);
                Require(!d.Apply(s, new Directive(Maneuver.FoundHome, raider[s], from.X, from.Y, flags: OrderFlags.Exact)),
                    $"seat {s} deployed a hostile-bank raider");
            }
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Combined deployment");
            foreach (int s in seats)
            {
                d.StageReach(builder[s], m.PickupAt(sites[s].Seam, SlotCount / 2));
                d.StageReach(raider[s], Withdraw(s));
            }
            Contact Owned(DuelView v, int id) => v.Units.Single(u => u.Seat == v.Seat && u.Id == id);
            // Check both seats on every pass. Otherwise a first kill can
            // age out of one seat's history while the other is still firing.
            void Both(string phase, int budget, Func<int, DuelView, bool> done)
            {
                int end = d.Tick + budget;
                while (true)
                {
                    int pending = -1;
                    foreach (int seat in seats) if (!done(seat, d.View(seat))) pending = seat;
                    if (pending < 0) return;
                    if (d.Tick >= end || d.Winner >= 0 || d.Paused)
                        throw Scenario.Timeout(d, $"combined {phase} seat {pending}");
                    Advance(d, Math.Min(Duel.Rate / 3, end - d.Tick));
                }
            }
            int road = 2 * RidgeHomestead.Radius * Duel.Rate / seats.Min(s => d.MarchSpeed(builder[s]));
            int cycle = c.GatherTicks + road;
            int patrol = (c.Range(Hull.Patrol) + c.Sight(Hull.Patrol)) * Duel.Rate / seats.Min(s => d.MarchSpeed(raider[s]));
            const int branch = 1;
            foreach (int s in seats)
            {
                var v = d.View(s);
                var site = sites[s].Site;
                RidgeSiting.Probe(v, builder[s], Hull.Depot, site.X, site.Y, 0, out var reason);
                Require(v.Stock < c.Price(Hull.Depot) && v.Delivered == 0 && reason == RidgeReason.Budget &&
                    !d.Apply(s, new Directive(Maneuver.PlaceDepot, builder[s], site.X, site.Y)),
                    $"seat {s} could expand before any income");
                Order(d, s, Maneuver.Found, 0, (int)WorksAction.Commission);
                foreach (var worker in v.Units.Where(u => u.Seat == s && u.Kind == Hull.Worker && u.Id != builder[s]))
                    Order(d, s, Maneuver.Gather, worker.Id, HomeNode(v.HomePad));
                Order(d, s, Maneuver.Stance, raider[s], (int)FirePolicy.Hold);
            }
            int batch = (c.StartingWorkers - 1) * c.Load(false); // One builder per forward site.
            int trips = (c.Price(Hull.Depot) - c.StartAlloy + batch - 1) / batch;
            Both("first deliveries", c.WorksSeat + trips * cycle, (s, v) =>
                v.HomeWorks.Online && v.Stock >= c.Price(Hull.Depot));
            foreach (int s in seats)
            {
                var v = d.View(s);
                Require(v.Stock == c.StartAlloy + v.Delivered && Owned(v, builder[s]).Cargo == 0,
                    $"seat {s} unpaid or duplicate home load");
                int seam = sites[s].Seam;
                Require(v.Observed(seam) && v.Remaining[seam] > 0, $"seat {s} missing close rare survey");
                Order(d, s, Maneuver.PlaceDepot, builder[s], sites[s].Site.X, sites[s].Site.Y);
                Require(d.View(s).Stock == v.Stock - c.Price(Hull.Depot), $"seat {s} missing depot payment");
            }
            Both("front works", road + c.Duration(Hull.Depot), (s, v) =>
                At(Owned(v, raider[s]), Withdraw(s)) && v.Units.Any(u => u.Seat == s && u.Kind == Hull.Depot &&
                    u.X == sites[s].Site.X && u.Y == sites[s].Site.Y && u.BuildTicks == 0));
            foreach (int s in seats)
            {
                var v = d.View(s);
                depot[s] = Own(d, s, Hull.Depot).Id;
                // Construction can take the worker outside close survey range.
                // A dated stock reading on the same bank still authorizes work.
                int seam = sites[s].Seam;
                Require(v.KnownSeam(seam) && v.SurveyTick(seam) >= 0 && v.Remaining[seam] > 0,
                    $"seat {s} lost inland rare survey");
                Require(v.DeliveredRare == 0 && !d.Apply(s, new Directive(Maneuver.Research, depot[s], branch)),
                    $"seat {s} premature doctrine");
                Order(d, s, Maneuver.Gather, builder[s], seam);
            }
            // Reserve actual ore for the raid and recovery. The fast receiver
            // can otherwise drain its entire share during the other seat's study.
            int rare = Math.Max(c.RequiredRare(branch), c.ProjectRare(branch));
            int rareTrips = (rare + c.Load(true) - 1) / c.Load(true);
            Both("rare return", rareTrips * cycle, (s, v) =>
            {
                if (v.DeliveredRare >= c.RequiredRare(branch) && v.Rare >= c.ProjectRare(branch) &&
                    Owned(v, builder[s]).State == Work.Gather)
                    Order(d, s, Maneuver.Stop, builder[s]);
                return RidgeAdvance.CanStudy(v, Owned(v, depot[s]), branch);
            });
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
                Order(d, s, Maneuver.Rally, depot[s], sites[s].Post.X, sites[s].Post.Y);
                Order(d, s, Maneuver.Train, depot[s], (int)Hull.Patrol);
                Require(d.View(s).Stock == v.Stock - c.Price(Hull.Patrol), $"seat {s} unpaid guard");
            }
            Both("guard rally", c.Duration(Hull.Patrol) + c.DeployTicks + road, (s, v) =>
                v.Units.Any(u => u.Seat == s && u.Kind == Hull.Patrol && At(u, sites[s].Post)));
            foreach (int s in seats)
            {
                var v = d.View(s);
                guard[s] = v.Units.Single(u => u.Seat == s && u.Kind == Hull.Patrol && At(u, sites[s].Post)).Id;
                Order(d, s, Maneuver.Stance, guard[s], (int)FirePolicy.Hold);
                rareBefore[s] = v.DeliveredRare;
                // Commit this occupied route explicitly. A delegated worker
                // can legitimately stop when the hostile patrol appears.
                Scenario.Order(d, s, new Directive(Maneuver.Gather, builder[s], sites[s].Seam, flags: OrderFlags.Direct));
                Require(Actor(d, s, builder[s]).Flags == OrderFlags.Direct, $"seat {s} lost supply commitment");
            }

            // A probe inflicts one hit, then breaks contact. No firing on memory.
            // On the return, manually focus each newly trained guard on the intruder.
            for (int wave = 0; wave < 2; wave++)
            {
                foreach (int s in seats) March(d, s, raider[s], Lookout(s));
                Both("raid approach", patrol, (s, v) => At(Owned(v, raider[s]), Lookout(s)));
                foreach (int s in seats)
                {
                    var v = d.View(s);
                    var target = sites[1 - s].Site;
                    var site = v.Units.Single(u => u.Seat != s && u.Kind == Hull.Depot && At(u, (target.X, target.Y)));
                    enemyPost[s] = site.Id;
                    Order(d, s, Maneuver.Attack, raider[s], site.Id);
                }
                int fire = d.Tick;
                Both("depot hit", RidgeFlightPath.LongestLife + 1, (s, v) => v.Events.Any(e =>
                    e.Tick > fire && e.Phase == RidgeEventPhase.Impact && e.Target == depot[s] && e.Damage > 0));
                foreach (int s in seats)
                {
                    var v = d.View(s);
                    var hit = v.Events.Single(e => e.Tick > fire && e.Phase == RidgeEventPhase.Impact &&
                        e.Target == depot[s] && e.Damage > 0);
                    // Impacts are anonymous. Only the same observer’s linked
                    // launch and a still-visible shooter authorize a response.
                    var shot = v.Events.Single(e => e.Serial == hit.LaunchSerial && e.Phase == RidgeEventPhase.Launch);
                    threat[s] = v.Units.Single(u => u.Seat != s && u.Kind == Hull.Patrol && u.Id == shot.Source).Id;
                    Require(shot.Tick > fire && shot.Tick < hit.Tick &&
                        GuardTrace(v, threat[s], depot[s], shot.Serial).Serial == hit.Serial,
                        $"seat {s} missing depot strike launch");
                    Require(Owned(v, guard[s]).Fire == FirePolicy.Hold && Owned(v, depot[s]).Health < Owned(v, depot[s]).Maximum,
                        $"seat {s} guard stance or site damage");
                    if (wave == 0) March(d, s, raider[s], Withdraw(s));
                    else Order(d, s, Maneuver.Attack, guard[s], threat[s]);
                }
                if (wave != 0) break;
                Both("withdrawal", patrol, (s, v) => At(Owned(v, raider[s]), Withdraw(s)));
                foreach (int s in seats)
                    Require(d.View(s).Units.All(u => u.Id != threat[s] && u.Id != enemyPost[s]) &&
                        !d.Apply(s, new Directive(Maneuver.Attack, guard[s], threat[s])) &&
                        !d.Apply(s, new Directive(Maneuver.Attack, raider[s], enemyPost[s])),
                        $"seat {s} stale focus through fog");
            }
            int shots = c.Hits(Hull.Patrol); // Hull protection can reduce a hit to one point.
            bool[] defeated = new bool[seats.Length];
            Both("counterfire", shots * c.Period(Hull.Patrol) + RidgeFlightPath.LongestLife, (s, v) =>
            {
                if (defeated[s]) return true;
                foreach (var e in v.Events)
                    if (e.Phase == RidgeEventPhase.Impact && e.Target == threat[s] && e.Lethal)
                        defeated[s] = GuardTrace(v, guard[s], threat[s], e.LaunchSerial).Serial == e.Serial;
                return defeated[s];
            });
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
                Until(d, cycle, () => d.View(s).DeliveredRare > before, $"seat {s} contested delivery");
                var v = d.View(s);
                var works = Owned(v, depot[s]);
                int damage = works.Maximum - works.Health;
                var carrier = Owned(v, builder[s]);
                Require(damage > c.RepairAmount && carrier.Cargo == 0 && SupplyFace(works, (carrier.X, carrier.Y)),
                    $"seat {s} missing damage or remote return");
                Order(d, s, Maneuver.Repair, builder[s], works.Id);
                int patches = (damage + c.RepairAmount - 1) / c.RepairAmount;
                Until(d, 10 * Duel.Rate + patches * c.RepairTicks, () => Actor(d, s, works.Id).Health == works.Maximum,
                    $"seat {s} repair did not finish");
                var end = d.View(s);
                Require(end.Stock - end.Delivered == v.Stock - v.Delivered - patches * c.RepairCost &&
                    end.Events.Any(e => e.Tick == end.Tick && e.Source == builder[s] && e.Target == works.Id && e.Repaired > 0) &&
                    end.Winner < 0, $"seat {s} service charge, repair event or unexpected end");
                Order(d, s, Maneuver.Gather, builder[s], sites[s].Seam);
                Until(d, cycle, () => d.View(s).DeliveredRare > end.DeliveredRare, $"seat {s} failed restart");
                Console.WriteLine($"PASS combined {v.Own} seat {s}: paid works, {RidgeAdvance.Name(v.Own, branch)}, " +
                    $"lost sight, guard {guard[s]} countered {threat[s]}, repaired {damage} HP in {patches} patches, rare resumed");
            }
        }
    }
}
