#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static int Separation(Contact a, Contact b) =>
            a.Kind == Hull.Lead && b.Kind == Hull.Lead ? 1320 :
            a.Kind == Hull.Lead || b.Kind == Hull.Lead ? 2100 : 1700;

        private static void CheckGap(Contact a, Contact b)
        {
            long x = a.X - b.X, y = a.Y - b.Y;
            int gap = Separation(a, b);
            Require(x * x + y * y >= gap * gap, $"Ridge overlap {a.Id} and {b.Id}");
        }

        private static void RidgeTraffic()
        {
            // Park the lead, pass it, then deliberately ask for its occupied
            // point. The mover must resume without a second order.
            var d = DeployedMatch();
            int lead = Own(d, 0, Hull.Lead).Id, guard = Own(d, 0, Hull.Patrol).Id;
            var south = d.View(0).Layout;
            // Stage the queue at the surveyed approach. All movement and yielding use live orders.
            var entry = south.Approach(0, 0);
            d.StageReach(lead, entry);
            d.StageReach(guard, (entry.X - 2 * south.Scale.Gap(Hull.Patrol, Hull.Lead), entry.Y));
            var stationary = d.View(0).Units.Where(u => u.Id != lead && u.Id != guard).ToArray();
            int row = south.SpanY(0);
            var centre = (south.SpanX(0), row);
            March(d, 0, lead, centre);
            Until(d, TravelTicks(d, 0, lead, centre) + 3000, () => At(Actor(d, 0, lead), centre), "South deck parked lead");
            var past = (south.SpanX(0) + 5000, row);
            March(d, 0, guard, past);
            int passing = TravelTicks(d, 0, guard, past) + 1400;
            for (int i = 0; i < passing; i++)
            {
                d.Step();
                var mover = Actor(d, 0, guard);
                CheckGap(mover, Actor(d, 0, lead));
                Require(!south.Blocked(mover.X, mover.Y), "South deck grounding");
            }
            Require(At(Actor(d, 0, guard), past), "Could not pass parked lead");
            March(d, 0, guard, centre);
            Advance(d, 180);
            CheckGap(Actor(d, 0, lead), Actor(d, 0, guard));
            Require(At(Actor(d, 0, lead), centre), "Stationary lead pushed out of the way");
            March(d, 0, lead, (south.SpanX(0) - 4000, row));
            Advance(d, 400);
            Require(At(Actor(d, 0, guard), centre) && At(Actor(d, 0, lead), (south.SpanX(0) - 4000, row)) &&
                stationary.All(u => At(Actor(d, 0, u.Id), (u.X, u.Y))), "Occupied goal did not clear");

            d = DeployedMatch();
            guard = Own(d, 0, Hull.Patrol).Id;
            int left = Own(d, 0, Hull.Worker).Id, right = Own(d, 1, Hull.Worker).Id;
            var north = d.View(0).Layout;
            var west = north.Approach(RidgeMap.Upstream, 0);
            var east = north.Approach(RidgeMap.Upstream, 1);
            d.StageReach(left, west);
            d.StageReach(right, east);
            March(d, 0, left, east);
            March(d, 1, right, west);
            bool sighted = false, crossed = false;
            int crossing = Math.Max(TravelTicks(d, 0, left, east), TravelTicks(d, 1, right, west)) + 2100;
            for (int i = 0; i < crossing; i++)
            {
                d.Step();
                var a = Actor(d, 0, left);
                var b = Actor(d, 1, right);
                CheckGap(a, b);
                Require(!north.Blocked(a.X, a.Y) &&
                    !north.Blocked(b.X, b.Y), "North deck grounding");
                if (Math.Abs(a.X - north.SpanX(RidgeMap.Upstream)) < 100 &&
                    Math.Abs(a.Y - north.SpanY(RidgeMap.Upstream)) <= north.UpstreamDeck.HalfWidth) crossed = true;
                var seen = d.View(0).Units.SingleOrDefault(u => u.Id == right);
                if (seen == null || b.State != Work.Move) continue;
                sighted = true;
                Require(At(seen, (b.X, b.Y)) && At(seen, (seen.TargetX, seen.TargetY)) &&
                    seen.State == Work.Idle && seen.Cargo == 0 && seen.NodeId == -1 && seen.AttackId == -1,
                    "Enemy intentions leaked during crossing");
            }
            Require(sighted && crossed && At(Actor(d, 0, left), east) && At(Actor(d, 1, right), west),
                "Opposing northern traffic did not cross");
            March(d, 0, left, west);
            March(d, 1, right, east);
            Advance(d, crossing);
            Require(At(Actor(d, 0, left), west) && At(Actor(d, 1, right), east) &&
                d.View(0).Units.All(u => u.Seat == 0 && u.FiringAt < 0) &&
                d.View(1).Units.All(u => u.Seat == 1 && u.FiringAt < 0) &&
                !d.Apply(0, new Directive(Maneuver.Attack, guard, right)), "Hidden contact lingered");
            Console.WriteLine("PASS Ridge both spans, opposing traffic, occupied goal release and loss of sight");
        }

        // Exercise HQ recruitment and combat in isolation from the separate
        // depot, research and resupply scenarios.
        private static RidgeConfig SiegeRules() => Preset(
            (GridField("startAlloy"), 400), (GridField("startRare"), RidgeEconomy.RareCost(Hull.Heavy)),
            (GridField("progression"), 0), (GridField("heavyYard"), 0),
            (GridField("siege"), 200), (GridField("Heavy.damage"), 14), (GridField("magazine"), RidgeConfig.MagazineLimit));

        private static int RecruitHeavy(Duel d, int seat)
        {
            int hq = Own(d, seat, Hull.Base).Id;
            var p = d.View(seat).Layout.Approach(RidgeMap.Upstream, seat);
            Scenario.Order(d, seat, new Directive(Maneuver.Rally, hq, p.X, p.Y, flags: OrderFlags.Exact));
            Order(d, seat, Maneuver.Train, hq, (int)Hull.Heavy);
            Advance(d, d.Config.Duration(Hull.Heavy));
            return Own(d, seat, Hull.Heavy).Id;
        }

        // The HQ and lead can engage from their hull edges, even on the
        // northern flank. Keep the drill under orders until the focus shot.
        private static void ApproachHQ(Duel d, int seat, int heavy)
        {
            int enemy = 1 - seat;
            foreach (var unit in d.View(enemy).Units.Where(u => u.Seat == enemy && RidgeStanding.Armed(u.Kind)))
                Order(d, enemy, Maneuver.Stance, unit.Id, (int)FirePolicy.Hold);
            Order(d, seat, Maneuver.Stance, heavy, (int)FirePolicy.Hold);
            var home = new RidgeSite(Own(d, enemy, Hull.Base));
            int range = (d.Config.Range(Hull.Heavy) + d.Config.Range(Hull.Base)) / 2;
            // The deposit may be on either face. Approach from the
            // opposite side and keep the worker between the gun and HQ.
            var v=d.View(enemy);
            int side=v.Layout.Site(RidgeLayout.HomeNode(v.HomePad)).Y<home.Y ? 1 : -1;
            int flank=(enemy==1 ? -1 : 1)*(home.HalfX-RidgeLayout.LaneHalfWidth);
            (int X,int Y) Gun()
            {
                foreach(int direction in new[]{side,-side})
                foreach(int offset in new[]{flank,-flank,0})
                {
                    int x=home.X+offset,y=home.Y+direction*range;
                    int decoy=home.Y+direction*(home.HalfY+home.Scale.Service(Hull.Worker));
                    if(!RidgeConvoy.Fits(v.Layout,Hull.Heavy,x,y) ||
                       !RidgeConvoy.Fits(v.Layout,Hull.Worker,x,decoy) || !v.Layout.FireLine(x,y,home.X,home.Y) ||
                       v.Units.Any(c=>c.Seat==enemy && RidgeStats.Mobile(c.Kind) &&
                           (Duel.TargetOverlap(Hull.Heavy,x,y,c.Kind,c.X,c.Y,home.Scale) ||
                            Duel.TargetOverlap(Hull.Worker,x,decoy,c.Kind,c.X,c.Y,home.Scale)))) continue;
                    if(d.Apply(seat,new Directive(Maneuver.March,heavy,x,y,flags:OrderFlags.Exact|OrderFlags.Direct)))
                        return (x,y);
                }
                throw new InvalidOperationException($"No supported siege flank for {heavy} on {v.Layout.Code}");
            }
            var gun=Gun();
            Until(d, OrderedTravelTicks(d, seat, heavy, gun) + 1000, () =>
                At(Actor(d, seat, heavy), gun) && d.View(seat).Units.Any(c => c.Id == home.Id),
                "Heavy failed to reach and scout the rear HQ");
        }

        private static void RidgeSiege(bool finish)
        {
            var d = OpenUpstream(SiegeRules(), solo: false);
            int builder = Own(d, 1, Hull.Worker).Id;
            int hq = Own(d, 1, Hull.Base).Id;
            // Use the worker on the northern face for the later focus check.
            int other = d.View(1).Units.Where(u => u.Seat == 1 && u.Kind == Hull.Worker && u.Id != builder)
                .OrderBy(u => u.Y).First().Id;
            var lot = UpstreamDepot(d, builder);
            Order(d, 1, Maneuver.PlaceDepot, builder, lot.X, lot.Y);
            var claim = Actor(d, 1, builder);
            var stand = (claim.TargetX, claim.TargetY);
            var lotSite = new RidgeSite(0, 1, Hull.Depot, lot.X, lot.Y, scale: claim.Scale);
            Require(lotSite.WorkFrontage(d.View(1).Layout).Contains(stand), "Invalid depot work position");
            int paid = d.View(1).Stock;
            Require(paid == d.Config.StartAlloy - d.Config.Price(Hull.Depot) &&
                !d.Apply(1, new Directive(Maneuver.PlaceDepot, other, lot.X, lot.Y)) &&
                !d.Apply(0, new Directive(Maneuver.PlaceDepot, other, lot.X, lot.Y)) &&
                !d.Apply(1, new Directive(Maneuver.Build, other, 1, (int)Hull.Depot)) &&
                !d.View(1).Units.Any(u => u.Kind == Hull.Depot), "Duplicate or remote construction");
            Until(d, OrderedTravelTicks(d, 1, builder, stand) + 1000,
                () => Actor(d, 1, builder).FoundationId > 0, "Builder did not arrive");
            var site = Own(d, 1, Hull.Depot);
            Require(At(Actor(d, 1, builder), stand) &&
                At(site, lot) && Actor(d, 1, builder).FoundationId == site.Id && site.BuildTicks > 0 &&
                !d.Apply(1, new Directive(Maneuver.Train, site.Id, (int)Hull.Worker)), "Foundation active too early");
            // Leave a substantial unfinished shell at elimination.
            if (!finish)
            {
                Advance(d, site.BuildTicks * 3 / 4);
                site = Actor(d, 1, site.Id);
                Require(site.BuildTicks > 0 && site.Health > site.Maximum / 2, "Unfinished shell setup");
            }
            Order(d, 1, Maneuver.Stop, builder);
            Advance(d, 60);
            Require(Actor(d, 1, site.Id).BuildTicks == site.BuildTicks &&
                d.View(1).Stock == paid, "Interrupted building advanced or refunded a placed foundation");
            if (finish)
            {
                Order(d, 1, Maneuver.ResumeSite, builder, site.Id);
                Advance(d, site.BuildTicks + 1);
                var depot = Actor(d, 1, site.Id);
                Require(depot.BuildTicks == 0 && depot.Health == depot.Maximum && d.View(1).Stock == paid,
                    "Resuming the paid foundation lost work or spent twice");
            }

            var west = d.View(0).Layout.Approach(RidgeMap.Upstream, 0);
            var east = d.View(0).Layout.Approach(RidgeMap.Upstream, 1);
            int heavy = RecruitHeavy(d, 0);
            Until(d, OrderedTravelTicks(d, 0, heavy, west) + 1000, () => At(Actor(d, 0, heavy), west), "Heavy failed to rally");
            Require(!d.Apply(0, new Directive(Maneuver.Attack, heavy, hq)), "Target acquired through fog");
            Order(d, 0, Maneuver.Stance, heavy, (int)FirePolicy.Hold);
            March(d, 0, heavy, east);
            Until(d, OrderedTravelTicks(d, 0, heavy, east) + 1000, () => At(Actor(d, 0, heavy), east), "Heavy failed to cross north");
            ApproachHQ(d, 0, heavy);
            // Put a second target between the gun and HQ to exercise focus.
            var home = new RidgeSite(Own(d, 1, Hull.Base));
            var gun=Actor(d,0,heavy);
            int side=Math.Sign(gun.Y-home.Y);
            var decoy=(X:gun.X,Y:home.Y+side*(home.HalfY+home.Scale.Service(Hull.Worker)));
            March(d, 1, other, decoy);
            Until(d, OrderedTravelTicks(d, 1, other, decoy) + 300, () => At(Actor(d, 1, other), decoy),
                "Closer target failed to arrive");
            Require(d.View(0).Units.Any(c => c.Id == other) && (Actor(d, 0, heavy).Y - decoy.Y)*side > 0 &&
                (decoy.Y-home.Y)*side > home.HalfY, "Closer worker missing from the firing lane");
            Order(d, 0, Maneuver.Stance, heavy, (int)FirePolicy.Free);
            Order(d, 0, Maneuver.Attack, heavy, hq);
            Until(d, 600, () => d.View(0).Events.Any(e => e.Source == heavy && e.Target == hq),
                "Focus order ignored for closer worker");
            var events = d.View(0).Events;
            int shotIndex = events.FindIndex(e => e.Source == heavy && e.Target == hq);
            var shot = events[shotIndex];
            int damage = shot.Damage;
            Require(shot.Tick == d.Tick && shot.Repaired == 0 && damage == 2 * d.Config.Damage(Hull.Heavy) &&
                Actor(d, 1, other).Health == d.Config.Hits(Hull.Worker) &&
                Actor(d, 1, hq).Health == d.Config.Hits(Hull.Base) - damage, "Siege hit mismatch");
            shot.Damage=0;
            RequireReadOnly(()=>events[shotIndex]=shot);
            Require(events[shotIndex].Damage == damage &&
                d.View(0).Events.Single(e => e.Serial == shot.Serial).Damage == damage,
                "Snapshot mutated event history");
            Advance(d, BattleEvent.RetentionTicks);
            Require(!d.View(0).Events.Any(e => e.Serial == shot.Serial), "Expired fire cue retained");
            Require(events[shotIndex].Serial == shot.Serial && events[shotIndex].Damage == damage,
                "Expired fire cue changed a held snapshot");
            if (!finish)
                Require(Actor(d, 1, site.Id).BuildTicks == site.BuildTicks, "Scaffold lost before the HQ siege");
            Until(d, 2400, () => !d.View(1).Units.Any(u => u.Id == hq), "Enemy HQ survived siege");
            Require(d.View(1).Events.Count(e => e.Target == hq && e.Lethal) == 1,
                "Final HQ impact missing after despawn");
            if (!finish)
            {
                Require(d.Winner == 0 && Actor(d, 1, site.Id).BuildTicks > 0,
                    "Stopped foundation prevented elimination");
                return;
            }
            Require(d.Winner == -1, "Lost HQ ended a match with a surviving depot");
            int workers = d.View(1).Units.Count(u => u.Seat == 1 && u.Kind == Hull.Worker);
            Order(d, 1, Maneuver.Train, site.Id, (int)Hull.Worker);
            Advance(d, d.Config.Duration(Hull.Worker));
            Require(d.View(1).Units.Count(u => u.Seat == 1 && u.Kind == Hull.Worker) == workers + 1,
                "Surviving depot cannot replace workers");
            Order(d, 0, Maneuver.Stance, heavy, (int)FirePolicy.Hold);
            var approach = (lot.X, lot.Y - d.Config.Range(Hull.Heavy));
            March(d, 0, heavy, approach);
            Until(d, OrderedTravelTicks(d, 0, heavy, approach) + 1000, () => At(Actor(d, 0, heavy), approach),
                "Heavy failed to return to surviving depot");
            Order(d, 0, Maneuver.Attack, heavy, site.Id);
            Until(d, 1400, () => d.Winner >= 0, "Surviving depot immune to siege");
            Require(d.Winner == 0 && !d.View(1).Units.Any(u => u.Id == site.Id),
                "Final depot loss did not end the match");
            Console.WriteLine("PASS Ridge paid build, interruption, targeted siege, foundation loss and depot recovery");
        }

        private static void RidgeTrade()
        {
            var d = OpenUpstream(SiegeRules(), solo: true);
            int left = RecruitHeavy(d, 0), right = RecruitHeavy(d, 1);
            int west = Own(d, 0, Hull.Base).Id, east = Own(d, 1, Hull.Base).Id;
            var leftBank = d.View(0).Layout.Approach(RidgeMap.Upstream, 0);
            var rightBank = d.View(1).Layout.Approach(RidgeMap.Upstream, 1);
            int rally = Math.Max(OrderedTravelTicks(d, 0, left, leftBank), OrderedTravelTicks(d, 1, right, rightBank));
            Until(d, rally + 1000, () => At(Actor(d, 0, left), leftBank) && At(Actor(d, 1, right), rightBank),
                "Paired rallies");
            March(d, 0, left, rightBank);
            March(d, 1, right, leftBank);
            int crossing = Math.Max(OrderedTravelTicks(d, 0, left, rightBank), OrderedTravelTicks(d, 1, right, leftBank));
            Until(d, crossing + 1000, () => At(Actor(d, 0, left), rightBank) && At(Actor(d, 1, right), leftBank),
                "Paired northern crossing");
            Advance(d, RidgeStats.Period(Hull.Heavy));
            var wounded = Actor(d, 0, left);
            Require(wounded.Health < wounded.Maximum, "Heavies did not exchange fire");
            Order(d, 0, Maneuver.Pause, 1);
            Order(d, 0, Maneuver.Tune, 8, 150, 0);
            var raised = Actor(d, 0, left);
            Require(raised.Health == (wounded.Health * raised.Maximum + wounded.Maximum / 2) / wounded.Maximum,
                "Tuning did not preserve damaged HP fraction");
            Order(d, 0, Maneuver.Tune, 8, 100, 1);
            Require(Actor(d, 0, left).Health == wounded.Health, "Rounding changed HP under reversed edit");
            Order(d, 0, Maneuver.Pause, 0);
            ApproachHQ(d, 0, left);
            ApproachHQ(d, 1, right);
            Order(d, 0, Maneuver.Attack, left, east);
            Order(d, 1, Maneuver.Attack, right, west);
            Until(d, 2800, () => d.Winner >= 0, "Simultaneous siege stalled");
            foreach (int seat in new[] { 0, 1 })
            {
                var view = d.View(seat);
                Require(view.Winner == RidgeOutcome.Draw && view.Events.Count(e =>
                    e.Tick == d.Tick && e.Lethal && (e.Target == west || e.Target == east)) == 2,
                    "Final volley biased one seat or dropped a lethal hit");
            }
            Console.WriteLine("PASS Ridge live HP fraction and simultaneous destruction draw");
        }

        private static void RidgeOpponent()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                var d = Scenario.Open(Arena.Ridge, Side.FarShore, Side.Custodians, solo: true, freePlacement:false);
                Require(d.Apply(1 - seat, Ready), "Human ready for solo");
                int previous = d.View(seat).Stock;
                int openingId = d.View(seat).Units.Max(c => c.Id);
                bool loaded = false, deposited = false, recruited = false, fought = false;
                for (int i = 0; i < 36000 && d.Winner < 0; i++)
                {
                    d.Think(seat);
                    d.Step();
                    if (i % Rate != 0 && d.Winner < 0) continue;
                    var v = d.View(seat);
                    loaded |= v.Units.Any(c => c.Seat == seat && c.Cargo > 0);
                    deposited |= v.Stock > previous;
                    recruited |= v.Units.Any(c => c.Seat == seat && c.Id > openingId && RidgeStats.Mobile(c.Kind));
                    fought |= v.Events.Any(e => e.Damage > 0 && (e.Source > 0 ||
                        e.Phase == RidgeEventPhase.Impact && e.LaunchSerial > 0 && v.Events.Any(launch =>
                            launch.Serial == e.LaunchSerial && launch.Phase == RidgeEventPhase.Launch && launch.Source > 0)));
                    previous = v.Stock;
                }
                Require(loaded && deposited && recruited && fought && d.Winner == seat &&
                    !d.View(1 - seat).Units.Any(u => u.Seat != seat && !RidgeStats.Mobile(u.Kind) && u.BuildTicks == 0),
                    $"Ridge AI {seat} tick {d.Tick}, result {d.Winner}, cargo {loaded}, paid {deposited}, recruit {recruited}, combat {fought}");
                int end = d.Tick;
                d.Think(1 - seat);
                d.Step();
                Require(d.Tick == end && !d.Apply(seat, new Directive(Maneuver.Concede)) && d.Winner == seat,
                    "AI victory changed after the final volley");
                Console.WriteLine($"PASS Ridge AI bank {seat} harvested, delivered, produced and won at simulation tick {d.Tick}");
            }
        }
    }
}
