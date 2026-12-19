#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void PortDenial()
        {
            // FreeSupply's one-volley control. The gun can reach over the dry
            // apron. Keep normal ship dimensions, travel, quotes and fog.
            var cfg = Preset((GridField("startAlloy"), 1000), (GridField("startingWorkers"), 2),
                (GridField("startingGuards"), 1), (GridField("weatherTicks"), 0),
                (GridField("Dock.hp"), 30), (GridField("Patrol.rangeMm"), 12500),
                (GridField("Patrol.damage"), 48), (GridField("guardVsBuilding"), 100));
            foreach (int seat in new[] { 0, 1 })
            {
                var map = RidgeMap.Generate(615, seat == 1).WithFrontier(true, true).WithCoast();
                PortDenialBank(map, cfg, seat, delayed: seat == 1);
            }
        }

        private static void PortDenialBank(RidgeMap map, RidgeConfig cfg, int seat, bool delayed)
        {
            var sea = map.Coast ?? throw new InvalidOperationException("Port denial needs a coastal survey");
            int rival = 1 - seat;
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, false, map, freePlacement: true);
            // Use the two open beaches from CoastChecks. The offers are exact,
            // asymmetric millimetre offsets, never a predetermined dock socket.
            ShoreSite Choose(bool outer)
            {
                int innerX = OriginX + (seat == 0 ? -40123 : 40123);
                foreach (var edge in sea.Shores)
                {
                    if (edge.Region != seat || edge.DY != -1) continue;
                    if (outer && (Math.Abs(edge.X + edge.Length / 2 - OriginX) <= 130000 || edge.Length < 35000)) continue;
                    int along = outer ? edge.Length / 2 + 83 : innerX - edge.X;
                    if ((uint)along > edge.Length) continue;
                    var q = edge.At(along);
                    if (sea.TryDock(q.X, q.Y, out var shore)) return shore;
                }
                throw new InvalidOperationException($"No port offer seat {seat}, outer={outer}");
            }
            var near = Choose(false);
            var spare = Choose(true);
            var shoal = sea.Shoals[seat];
            int node = Enumerable.Range(0, map.SiteTotal).Single(i => map.WetNode(i) &&
                (map.Site(i).X, map.Site(i).Y) == shoal);
            var ore = map.Site(node);
            int[] hands = d.View(seat).Units.Where(u => u.Seat == seat && u.Kind == Hull.Worker).Select(u => u.Id).ToArray();
            int gun = Own(d, rival, Hull.Patrol).Id, lead = Own(d, seat, Hull.Lead).Id;
            // Stage only opening actors before either player commits. Every
            // building, vessel, load and lethal hit comes from a public order.
            d.StageReach(hands[0], near.Service);
            d.StageReach(hands[1], spare.Service);
            d.StageReach(gun, near.At(-RidgeCoast.ServiceDistance, 3500));
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), "Port admission");
            Order(d, rival, Maneuver.Stance, gun, (int)FirePolicy.Hold);
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Order(d, rival, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, cfg.WorksSeat);
            Require(d.View(seat).HomeWorks.Online && d.View(rival).HomeWorks.Online, "Port support offline");
            int cash = cfg.StartAlloy;
            Contact Build(int worker, ShoreSite q)
            {
                string reason = RidgeSiting.Probe(d.View(seat), worker, Hull.Dock, q.X, q.Y);
                Require(reason.Length == 0, $"Port seat {seat} anchor {q.X},{q.Y}: {reason}");
                Order(d, seat, Maneuver.PlaceDock, worker, q.X, q.Y);
                cash -= cfg.Price(Hull.Dock);
                var w = Actor(d, seat, worker);
                Require(w.Placement && w.PlannedKind == Hull.Dock && (w.PlannedX, w.PlannedY) == (q.X, q.Y) &&
                    d.View(seat).Stock == cash, "Dock order moved or unpaid");
                d.Step();
                int foundationId = Actor(d, seat, worker).FoundationId;
                var foundation = Actor(d, seat, foundationId);
                Require(foundation.Kind == Hull.Dock && foundation.BuildTicks > 0 && At(foundation, (q.X, q.Y)),
                    "No physical dock foundation at the offer");
                Advance(d, foundation.BuildTicks);
                var ready = Actor(d, seat, foundationId);
                Require(ready.BuildTicks == 0 && ready.Health == ready.Maximum && At(ready, (q.X, q.Y)) &&
                    d.View(seat).Stock == cash && d.View(seat).Delivered == 0, "Construction or delivery charged incorrectly");
                return ready;
            }
            var first = Build(hands[0], near);
            Contact? second = delayed ? null : Build(hands[1], spare);
            Order(d, seat, Maneuver.Train, first.Id, (int)Hull.Skimmer);
            cash -= cfg.Price(Hull.Skimmer);
            Advance(d, cfg.Duration(Hull.Skimmer) + cfg.DeployTicks);
            var boat = Own(d, seat, Hull.Skimmer);
            Require(At(boat, near.Berth) && boat.Speed > 0 && d.View(seat).Stock == cash, "Unpaid or remote Skimmer launch");
            int id = boat.Id, load = cfg.SkimmerLoad;
            int stride = (boat.Speed + Duel.Rate - 1) / Duel.Rate;
            int budget = Duel.Rate * (2 * map.Margin / boat.Speed + 60);
            var prev = d.CrewStepSample(id, lead);
            void SailUntil(Func<int, int, int, bool> arrived, string label, bool pay = false)
            {
                for (int left = budget; left > 0 && d.Winner < 0; left--)
                {
                    d.Step();
                    var now = d.CrewStepSample(id, lead);
                    long dx = now.X - prev.X, dy = now.Y - prev.Y;
                    bool landed = pay && now.Cargo == 0;
                    if (dx * dx + dy * dy > (long)(stride + 2) * (stride + 2) ||
                        now.Stock != cash + (landed ? load : 0) || prev.Cargo == load && !landed && now.Cargo != load ||
                        landed && (now.X, now.Y) != spare.Berth)
                        throw new InvalidOperationException($"Port {seat} {label} at {d.Tick}: {prev} -> {now}, stock {cash}");
                    prev = now;
                    if (arrived(now.X, now.Y, now.Cargo)) return;
                }
                throw new InvalidOperationException($"Port {seat} {label} stalled at {prev} tick {d.Tick}");
            }

            // A public channel is navigable blind. A live extraction order
            // requires a sighting, including after a successful delivery.
            void Survey(int expected)
            {
                var hidden = d.View(seat);
                Require(!hidden.Observed(node) && hidden.Remaining[node] == -1 &&
                    !d.Apply(seat, new Directive(Maneuver.Gather, id, node)), "Unseen shoal authorized a fresh claim");
                var channel = (near.X, sea.BaseY - 69000);
                March(d, seat, id, channel);
                SailUntil((x, y, _) => (x, y) == channel, "survey");
                var seen = d.View(seat);
                Require(seen.Observed(node) && seen.Remaining[node] == expected && !d.View(rival).Observed(node) &&
                    d.View(rival).Remaining[node] == -1, "Shoal disclosure or depletion mismatch");
                Order(d, seat, Maneuver.Gather, id, node);
            }
            Survey(cfg.ShoalAlloy);
            SailUntil((_, _, cargo) => cargo > 0, "harvest");
            var loaded = Actor(d, seat, id);
            Require(At(loaded, (ore.X, ore.Y)) && loaded.State == Work.Return && loaded.Cargo == load &&
                (loaded.TargetX, loaded.TargetY) == near.Berth && d.View(seat).Delivered == 0 &&
                d.View(seat).Remaining[node] == cfg.ShoalAlloy - load, "Wrong extraction, destination or premature payment");

            // The berth leg is axial. Order the volley while exactly one step
            // remains. Both the impact and arrival must occur on the next tick.
            SailUntil((x, y, _) => x == near.Berth.X && near.Berth.Y - y > 0 && near.Berth.Y - y <= stride, "inbound");
            Require(!d.View(seat).Observed(node) && d.View(seat).Remaining[node] == -1 &&
                d.View(rival).Units.Any(u => u.Id == first.Id && u.Kind == Hull.Dock), "Missing fog transition or dock sight");
            Order(d, rival, Maneuver.Attack, gun, first.Id);
            SailUntil((_, _, _) => true, "lethal volley");
            var hit = d.View(seat);
            Require((prev.X, prev.Y) == near.Berth && prev.Cargo == load && hit.Delivered == 0 &&
                hit.Units.All(u => u.Id != first.Id) && hit.Events.Any(e =>
                    e.Tick == hit.Tick && e.Target == first.Id && e.Source == gun && e.Lethal),
                $"Seat {seat} receiver must die on physical arrival without settling cargo");
            if (second == null)
            {
                var stopped = Actor(d, seat, id);
                Require(stopped.Standby == Standby.NoReceiver && stopped.State == Work.Return, "Missing no-port hold");
                SailUntil((x, y, _) =>
                {
                    Require((x, y) == near.Berth, "Held cargo drifted without a receiver");
                    return d.Tick >= hit.Tick + 2 * Duel.Rate;
                }, "no port");
                second = Build(hands[1], spare);
                Require(At(Actor(d, seat, id), near.Berth) && Actor(d, seat, id).Cargo == load,
                    "Unfinished replacement admitted a delivery");
                Until(d, Duel.Rate + 1, () => Actor(d, seat, id).TargetX == spare.Berth.X, "No retry after completion");
            }
            var diverted = Actor(d, seat, id);
            Require((diverted.TargetX, diverted.TargetY) == spare.Berth && diverted.Cargo == load &&
                diverted.Crew.Credits == 0 && d.View(seat).Delivered == 0, "Expected same cargo diverted to working port");
            SailUntil((_, _, cargo) => cargo == 0, "replacement", pay: true);
            cash += load; // Default conversion is 1:1. Marine loads never draw from the civic rack.
            var paid = d.View(seat);
            int receiver = second.Id;
            Require(paid.Units.Any(u => u.Id == receiver && u.Health > 0 && u.BuildTicks == 0) &&
                paid.Stock == cash && paid.Delivered == load && paid.AlloyFraction == 0 &&
                Actor(d, seat, id).Crew.Credits == 1, "Skimmer receipt did not settle exactly once");
            Order(d, seat, Maneuver.Stop, id);
            Advance(d, 2 * Duel.Rate);
            Survey(cfg.ShoalAlloy - load);
            Require(d.View(seat).Delivered == load && Actor(d, seat, id).Crew.Credits == 1 &&
                Actor(d, seat, id).NodeId == node, "Reacquisition repeated a receipt or lost the order");
            Console.WriteLine($"PASS port seat {seat} {map.Code} dock {first.Id} fell at berth tick {hit.Tick}, " +
                $"{(delayed ? "held until rebuild" : "diverted")} to {receiver}, cargo {load} paid once, shoal rediscovered");
        }
    }
}
