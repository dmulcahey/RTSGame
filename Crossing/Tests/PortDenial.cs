#nullable enable
using System;
using System.Linq;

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
                var map = RidgeMap.Generate(615, seat == 1);
                PortDenialBank(map, cfg, seat, delayed: seat == 1);
            }
        }

        private static void PortDenialBank(RidgeMap map, RidgeConfig cfg, int seat, bool delayed)
        {
            var sea = map.Coast ?? throw new InvalidOperationException("Port denial needs a coastal survey");
            int rival = 1 - seat;
            var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, cfg, false, map, freePlacement: true);
            var shoal = sea.Shoals[seat];
            int node = Enumerable.Range(0, map.SiteTotal).Single(i => map.WetNode(i) &&
                (map.Site(i).X, map.Site(i).Y) == shoal);
            // The public bar identifies the resource; the retained match owns its actual coordinates.
            var deposits = d.ResourceFixtureMap;
            var ore = deposits.Site(node);
            int initialStock = Duel.InitialDeposit(deposits, cfg, node, d.SeatCount);
            // The same public deposit must be invisible at both docks.
            // Use actual headings, dry service stands, a clear patrol stand
            // and two distinct slips in order of navigable return length.
            var field = d.View(seat).Layout;
            int sight = Math.Max(RidgeAdvance.Sight(d.View(seat), Hull.Skimmer),
                RidgeAdvance.Sight(d.View(seat), Hull.Dock));
            double Range((int X, int Y) q) => Math.Sqrt((double)(q.X-ore.X)*(q.X-ore.X) +
                (double)(q.Y-ore.Y)*(q.Y-ore.Y));
            RidgeSite Lot(ShoreSite q) => RidgeSiting.Site(field, 0, seat, Hull.Dock, q.X, q.Y, q.Heading);
            var gunView=d.View(rival);
            var marksman=Own(d,rival,Hull.Patrol);
            bool Battery(ShoreSite p, (int X,int Y) aim, (int X,int Y) work)
            {
                if (Range(aim)<=sight || !d.OpenProjectStand(Hull.Patrol, aim.X, aim.Y)) return false;
                int gap=map.Scale.Gap(Hull.Patrol,Hull.Worker);
                if ((long)(aim.X-work.X)*(aim.X-work.X)+(long)(aim.Y-work.Y)*(aim.Y-work.Y)<(long)gap*gap)
                    return false;
                var gunner = new Contact(map.Scale){Seat=rival,Kind=Hull.Patrol,Reach=marksman.Reach,X=aim.X,Y=aim.Y};
                var receiver = new Contact(map.Scale){Seat=seat,Kind=Hull.Dock,Heading=p.Heading,X=p.X,Y=p.Y};
                return RidgeTargeting.Shot(gunView,gunner,receiver).InReach;
            }
            // Search the surveyed coast. Seat authority still governs launch and return.
            var options = sea.Beaches(ore.X, ore.Y, true)
                .Where(p => Range(p.Berth) > sight && Range(p.Service) > sight &&
                    Range((p.X,p.Y)) > sight + p.Pier.DockHalf &&
                    RidgeFleet.CanLaunch(field, p, seat) && field.Fits(Lot(p)) &&
                    RidgeSiting.WorkFaces(field, Lot(p)).Any(q=>d.OpenProjectStand(Hull.Worker,q.X,q.Y)))
                .OrderBy(p => Range(p.Exit)).ToArray();
            double Trip(ShoreSite q)
            {
                var path = RidgeFleet.Route(field, ore.X, ore.Y, q.Exit.X, q.Exit.Y, seat);
                return path == null ? double.PositiveInfinity : RidgeStanding.RouteLength(ore.X, ore.Y, path);
            }
            (int X,int Y) Worker(ShoreSite p) => RidgeSiting.WorkFaces(field, Lot(p))
                .First(q=>d.OpenProjectStand(Hull.Worker,q.X,q.Y));
            (ShoreSite, ShoreSite, (int X,int Y)) Receivers()
            {
                foreach (var first in options)
                {
                    var work=Worker(first);
                    var aims=RidgeSiting.WorkFaces(field,Lot(first)).Where(q=>Battery(first,q,work)).ToArray();
                    if (aims.Length==0) continue;
                    double primary = Trip(first);
                    if (double.IsInfinity(primary)) continue;
                    foreach (var other in options)
                    {
                        if (Lot(first).Distance(other.X, other.Y) < first.Pier.ExitDistance ||
                            Range(other.Exit) <= primary || double.IsInfinity(Trip(other))) continue;
                        if (RidgeFleet.Route(field, first.Berth.X, first.Berth.Y, other.Exit.X, other.Exit.Y, seat) != null)
                            return (first, other, aims[0]);
                    }
                }
                throw new InvalidOperationException($"No two hidden working approaches on {map.Code} bank {seat}");
            }
            var (near, spare, battery) = Receivers();
            int[] hands = d.View(seat).Units.Where(u => u.Seat == seat && u.Kind == Hull.Worker).Select(u => u.Id).ToArray();
            int gun = Own(d, rival, Hull.Patrol).Id, lead = Own(d, seat, Hull.Lead).Id;
            // Validate the original founding lanes before moving the opening actors.
            // Buildings, vessels, loads and lethal hits still require public orders.
            Require(d.Apply(0, Ready) && d.Apply(1, Ready) && d.AllActiveSeatsReady, "Port admission");
            d.StageReach(hands[0], Worker(near));
            d.StageReach(hands[1], Worker(spare));
            d.StageReach(gun, battery);
            Order(d, rival, Maneuver.Stance, gun, (int)FirePolicy.Hold);
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Commission);
            Order(d, rival, Maneuver.Found, 0, (int)WorksAction.Commission);
            Advance(d, cfg.WorksSeat);
            Require(d.View(seat).HomeWorks.Online && d.View(rival).HomeWorks.Online, "Port support offline");
            int cash = cfg.StartAlloy;
            Contact Build(int worker, ShoreSite q)
            {
                string reason = RidgeSiting.Probe(d.View(seat), worker, Hull.Dock, q.X, q.Y, q.Heading);
                Require(reason.Length == 0, $"Port seat {seat} anchor {q.X},{q.Y}: {reason}");
                Scenario.Order(d, seat, new Directive(Maneuver.PlaceDock, worker, q.X, q.Y, q.Heading));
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

            // A public channel is navigable blind. A shoal needs a current survey
            // for a fresh claim even when a dated measurement remains visible.
            int surveyedAt = -1;
            bool LastSurvey(DuelView view, int expected) =>
                !view.Observed(node) && view.KnownSeam(node) && view.Remaining[node] == expected &&
                view.SurveyTick(node) >= surveyedAt && view.SurveyTick(node) < view.Tick;

            void Survey(int expected)
            {
                var hidden = d.View(seat);
                bool noLiveReading = surveyedAt < 0
                    ? !hidden.Observed(node) && hidden.Remaining[node] == -1 && hidden.SurveyTick(node) == -1
                    : LastSurvey(hidden, expected);
                Require(noLiveReading && !d.Apply(seat, new Directive(Maneuver.Gather, id, node)),
                    "Unseen shoal authorized a fresh claim or let its reading drift");
                var channel = (ore.X, ore.Y);
                March(d, seat, id, channel);
                SailUntil((x, y, _) => (x, y) == channel, "survey");
                var seen = d.View(seat);
                var opponent = d.View(rival);
                Require(seen.Observed(node) && seen.Remaining[node] == expected &&
                    seen.SurveyTick(node) == seen.Tick && seen.Tick > surveyedAt &&
                    !opponent.Observed(node) && opponent.Remaining[node] == -1 && opponent.SurveyTick(node) == -1,
                    "Shoal disclosure or depletion mismatch");
                surveyedAt = seen.Tick;
                Order(d, seat, Maneuver.Gather, id, node);
            }
            Survey(initialStock);
            SailUntil((_, _, cargo) => cargo > 0, "harvest");
            var loaded = Actor(d, seat, id);
            Require(At(loaded, (ore.X, ore.Y)) && loaded.State == Work.Return && loaded.Cargo == load &&
                (loaded.TargetX, loaded.TargetY) == near.Berth && d.View(seat).Delivered == 0 &&
                d.View(seat).Remaining[node] == initialStock - load, "Wrong extraction, destination or premature payment");

            // Measure the two independent outcomes from the same admitted
            // approach. A real guard shot can travel for several ticks. Keep
            // the lethal impact and physical arrival on exactly the same one.
            SailUntil((x, y, _) => Math.Abs(near.Across(x,y)) <= 1 &&
                near.Along(x,y) > near.Pier.BerthDistance &&
                near.Along(x,y) - near.Pier.BerthDistance <= boat.Speed, "inbound");
            bool DockImpact(DuelView report, BattleEvent hit) => hit.Tick == report.Tick &&
                hit.Phase == RidgeEventPhase.Impact && hit.Target == first.Id && hit.Lethal;
            bool DockHit(DuelView report) => report.Events.Any(hit =>
                DockImpact(report, hit) && hit.LaunchSerial > 0 &&
                report.Events.Any(launch => launch.Phase == RidgeEventPhase.Launch &&
                    launch.Serial == hit.LaunchSerial && launch.Source == gun && launch.Tick < hit.Tick));
            // The private lenses can report a neutral hit after loss of flight disclosure.
            // Use the full authority history to correlate the launch and impact.
            Scenario.Audience(d);
            var approach = d.CaptureCheckpoint();
            var ordinary = Scenario.Staged(approach.Restore());
            Until(ordinary, Duel.Rate + 1, () => ordinary.View(seat).Delivered == load, "No ordinary delivery");
            Require(At(Actor(ordinary, seat, id), near.Berth) && ordinary.View(seat).Stock == cash + load,
                "Ordinary return did not settle at first port");
            var strike = Scenario.Staged(approach.Restore());
            Order(strike, rival, Maneuver.Attack, gun, first.Id);
            Until(strike, Duel.Rate, () => DockHit(strike.AudienceView()), "No port strike");
            int leadTicks = strike.Tick - d.Tick;
            int fire = ordinary.Tick - leadTicks;
            Require(leadTicks > 0 && fire >= d.Tick && strike.View(seat).Delivered == 0, "Late denial control");
            if (fire > d.Tick) SailUntil((_, _, _) => d.Tick == fire, "launch window");
            Require(LastSurvey(d.View(seat), initialStock - load) &&
                d.View(rival).Units.Any(u => u.Id == first.Id && u.Kind == Hull.Dock), "Missing fog transition or dock sight");
            Order(d, rival, Maneuver.Attack, gun, first.Id);
            SailUntil((_, _, _) => d.Tick == ordinary.Tick, "lethal volley");
            var hit = d.View(seat);
            Require((prev.X, prev.Y) == near.Berth && prev.Cargo == load && hit.Delivered == 0 &&
                hit.Units.All(u => u.Id != first.Id) && hit.Events.Any(e => DockImpact(hit, e)) &&
                DockHit(d.AudienceView()),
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
                Until(d, Duel.Rate + 1, () => (Actor(d, seat, id).TargetX, Actor(d, seat, id).TargetY) == spare.Berth, "No retry after completion");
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
            Survey(initialStock - load);
            Require(d.View(seat).Delivered == load && Actor(d, seat, id).Crew.Credits == 1 &&
                Actor(d, seat, id).NodeId == node, "Reacquisition repeated a receipt or lost the order");
            Scenario.ObserveOutcome($"port-denial/seat-{seat}-{(delayed ? "delayed" : "early")}",
                new { Seat=seat, map.SurveyStamp, MapSpan=map.Span, Delayed=delayed, LostDock=first.Id, Receiver=receiver,
                     HitTick=hit.Tick, PaidTick=paid.Tick, paid.Delivered, Credits=Actor(d,seat,id).Crew.Credits }, casePrefix: "ESTUARY.");
            Console.WriteLine($"PASS port seat {seat} {map.Code} dock {first.Id} fell at berth tick {hit.Tick}, " +
                $"{(delayed ? "held until rebuild" : "diverted")} to {receiver}, cargo {load} paid once, shoal rediscovered");
        }
    }
}
