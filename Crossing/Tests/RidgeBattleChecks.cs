#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;

namespace Crossing
{
    public sealed partial class Duel
    {
        // This control needs two different usable public crossings.
        // The second test site is the most northerly other open reach.
        internal static int OtherReach(RidgeMap map)=>Enumerable.Range(1,map.PublicCount-1)
            .Where(map.Open).OrderBy(map.SpanY).First();
        internal static bool LandingRelease(DuelView view)=>RidgeOpponent.LandingRelease(view);

        private sealed partial class RidgeOpponent
        {
            // Deliberately stage conflicting targets on a real clear deck.
            // Check both exact clearance and command acceptance independently.
            private static bool StopSpacing(DuelView view)
            {
                var map=view.Layout;
                int x=map.SpanX(0),y=map.SpanY(0);
                int step=Math.Max(RidgeFormation.DefaultPitch,map.Scale.Gap(Hull.Patrol,Hull.Patrol));
                Contact Patrol(int id,int from,Work state,int to)=>new Contact{
                    Seat=view.Seat,Kind=Hull.Patrol,Id=id,State=state,
                    X=x+from,Y=y,TargetX=x+to,TargetY=y };
                var parked=Patrol(1,0,Work.Idle,0);
                var arriving=Patrol(2,-2*step,Work.Move,-step/2);
                var queued=Patrol(3,2*step,Work.Move,step/2);
                using var stops=new PatrolStops(view,new[]{parked,arriving,queued});
                if(!stops.Open(parked,x,y) || stops.Open(arriving,x+step-1,y) ||
                    !stops.Open(arriving,x+step,y) || stops.Open(queued,x,y)) return false;
                Directive proposed=default;
                bool Offer(bool accept)=>stops.Offer(view,arriving,x,y,(seat,order)=>{
                    proposed=order;
                    return accept && seat==view.Seat && order.Action==Maneuver.March && order.Unit==arriving.Id;
                });
                if(Offer(false) || proposed.Unit!=arriving.Id ||
                    !stops.Open(queued,proposed.X,proposed.Y) || !Offer(true)) return false;
                // Nine stationary claims occupy the entire first ring, as
                // happens when several ranks reach the same lookout.
                var crowd=new Contact[10];
                for(int i=0;i<9;i++)
                    crowd[i]=new Contact { Id=i+10,Seat=view.Seat,Kind=Hull.Patrol,State=Work.Idle,
                        X=x+(i%3-1)*step,Y=y+(i/3-1)*step };
                crowd[9]=arriving;
                using var dense=new PatrolStops(view,crowd);
                Directive berth=default;
                if(!dense.Offer(view,arriving,x,y,(seat,order)=>{berth=order;return true;}) ||
                    berth.Unit!=arriving.Id || berth.Action!=Maneuver.March ||
                    Math.Max(Math.Abs(berth.X-x),Math.Abs(berth.Y-y))!=2*step ||
                    !RidgeConvoy.Clear(map,Hull.Patrol,x,y,berth.X,berth.Y) ||
                    dense.Open(queued,berth.X,berth.Y)) return false;
                long dx=proposed.X-x,dy=proposed.Y-y;
                return dx*dx+dy*dy>=(long)step*step &&
                    RidgeConvoy.Clear(map,Hull.Patrol,x,y,proposed.X,proposed.Y) &&
                    stops.Open(arriving,proposed.X,proposed.Y) && !stops.Open(queued,proposed.X,proposed.Y);
            }

            // Flip the scoring order, change ranks and withdraw a crossing
            // while a patrol follows a partial survey leg. Its previous goal
            // can only commit it to a crossing still in the current pair.
            private static bool ApproachCommitment(DuelView view)
            {
                var map=view.Layout;
                int home=view.HomePad,wing=OtherReach(map);
                var start=map.Pad(home);
                (int X,int Y) Outside(int span)
                {
                    var first=map.BridgeAnchor(span,0);
                    var last=map.BridgeAnchor(span,1);
                    long DistanceTo((int X,int Y) p)=>Squared(p.X-start.X)+Squared(p.Y-start.Y);
                    return DistanceTo(first)<DistanceTo(last) ? last : first;
                }
                var a=Outside(0);
                var b=Outside(wing);
                var c=new Contact { Seat=view.Seat,Kind=Hull.Patrol,State=Work.Idle,
                    X=(a.X+b.X)/2,Y=(a.Y+b.Y)/2 };
                if(PatrolEntry(map,home,c,0,0,wing)!=a || PatrolEntry(map,home,c,1,0,wing)!=b ||
                    PatrolEntry(map,home,c,0,wing,0)!=a || PatrolEntry(map,home,c,1,wing,0)!=b) return false;
                c.State=Work.Move;
                c.TargetX=(c.X+b.X)/2;
                c.TargetY=(c.Y+b.Y)/2;
                if(PatrolEntry(map,home,c,0,0,wing)!=b || PatrolEntry(map,home,c,0,0,-1)!=a) return false;
                c.TargetX=a.X; c.TargetY=a.Y;
                if(PatrolEntry(map,home,c,1,wing,0)!=a || PatrolEntry(map,home,c,1,wing,-1)!=b) return false;
                c.State=Work.Idle;
                return PatrolEntry(map,home,c,1,0,wing)==b;
            }

            // Deliberate report transitions. A distant observer can confirm
            // our survey, never authorize chasing a different or vanished actor.
            private static bool SiteApproachControls(DuelView view)
            {
                int seat=1-view.Seat;
                int wing=OtherReach(view.Layout);
                var p=view.Layout.BridgeAnchor(wing,1-HomeEnd(view.Layout,view.HomePad,wing));
                var site=new RidgeSite(17,seat,Hull.Tower,p.X,p.Y,scale:view.Layout.Scale);
                var c=new Contact(view.Layout.Scale) { Id=1,Seat=view.Seat,Kind=Hull.Patrol,AttackId=-1,
                    X=view.Layout.SpanX(0),Y=view.Layout.SpanY(0),Health=1,Reach=view.Config.Reach(Hull.Patrol) };
                var foe=new Contact(view.Layout.Scale) { Id=site.Id,Seat=seat,Kind=site.Kind,X=site.X,Y=site.Y,Health=1 };
                bool Approach()=>ApproachSite(view,c,site,false,foe,true);
                if(!Approach() || ApproachSite(view,c,site,false,foe,false) ||
                    ApproachSite(view,c,null,false,foe,true)) return false;
                foe.Id++;
                if(Approach()) return false;
                foe.Id=site.Id;
                foe.X++;
                if(Approach()) return false;
                foe.X=site.X;
                foe.Kind=Hull.Patrol;
                if(Approach()) return false;
                // A real defender has a different identity. Its appearance
                // on the surveyed frontage can preserve a distant march,
                // never a hidden shot, tactical override or unrelated chase.
                foe.Id++;
                foe.X=site.X+site.HalfX+RidgeAdvance.Sight(view,c.Kind);
                if(!Approach() || ApproachSite(view,c,site,false,foe,false) ||
                    ApproachSite(view,c,null,false,foe,true)) return false;
                foe.X++;
                if(Approach()) return false;
                foe.X--;
                foe.Seat=view.Seat;
                if(Approach()) return false;
                foe.Seat=seat;
                c.Fire=FirePolicy.Hold;
                if(Approach()) return false;
                c.Fire=FirePolicy.Free;
                c.EscortId=foe.Id;
                if(Approach()) return false;
                c.EscortId=0;
                foe.Kind=Hull.Skimmer;
                if(Approach()) return false;
                foe.Id=site.Id;
                foe.X=site.X;
                foe.Kind=site.Kind;
                c.RouteHeld=true;
                if(Approach()) return false;
                c.RouteHeld=false;
                c.State=Work.Attack;
                c.AttackId=foe.Id;
                bool Keep()=>KeepSiteAttack(view,c,foe);
                if(Approach() || !Keep() || KeepSiteAttack(view,c,null)) return false;
                // The normal ranker must still break off for a closer gun.
                var threat=new Contact(view.Layout.Scale) { Id=site.Id+1,Seat=seat,Kind=Hull.Heavy,
                    X=c.X+view.Layout.Scale.Gap(Hull.Patrol,Hull.Heavy),Y=c.Y,Health=1 };
                using var rank=new FireSearch();
                var priority=rank.Target(c,new[]{foe,threat},false,view);
                if(priority!=threat || KeepSiteAttack(view,c,priority)) return false;
                c.Fire=FirePolicy.Hold;
                if(Keep()) return false;
                c.Fire=FirePolicy.Free;
                foe.Id++;
                if(Keep()) return false;
                foe.Id=site.Id;
                foe.Health=0;
                if(Keep()) return false;
                foe.Health=1;
                foe.Seat=view.Seat;
                if(Keep()) return false;
                foe.Seat=seat;
                if(!Keep()) return false;
                c.State=Work.Idle;
                if(Keep()) return false;
                c.AttackId=-1;
                foe.Health=0;
                if(Approach()) return false;
                foe.Health=1;
                var captured=new RidgeSite(site.Id,view.Seat,site.Kind,p.X,p.Y,scale:view.Layout.Scale);
                if(ApproachSite(view,c,captured,true,null,false)) return false;
                // A remembered building gives a march destination only.
                // Losing the report as well must withdraw that destination.
                return Approach() && !ApproachSite(view,c,site,false,null,false) &&
                    ApproachSite(view,c,site,true,null,false) && !ApproachSite(view,c,null,true,null,false);
            }

            // Probe both sides of the arrival threshold on the real survey.
            // Alter only the local contact, never the controller or map.
            internal static bool LandingRelease(DuelView view)
            {
                if(!StopSpacing(view) || !ApproachCommitment(view) || !SiteApproachControls(view)) return false;
                var map=view.Layout;
                int end=HomeEnd(map,view.HomePad,0),dir=end==0 ? 1 : -1;
                var exit=map.BridgeAnchor(0,1-end);
                int gap=map.Scale.Gap(Hull.Patrol,Hull.Patrol);
                var c=new Contact { Seat=view.Seat,Kind=Hull.Patrol,State=Work.Move,
                    X=exit.X-2*dir*gap,Y=exit.Y,TargetX=exit.X,TargetY=exit.Y };
                if(!CrossingMarch(view,c,out bool leaving) || leaving ||
                    !DeckLeg(view,c,out var leg) || leg!=(exit.X+dir*gap,exit.Y)) return false;
                c.X=exit.X-dir*gap;
                if(!CrossingMarch(view,c,out leaving) || !leaving) return false;
                c.TargetX=leg.X;
                if(!CrossingMarch(view,c,out leaving) || leaving) return false;
                c.X=exit.X;
                if(!CrossingMarch(view,c,out leaving) || !leaving) return false;
                c.TargetY++;
                if(CrossingMarch(view,c,out _)) return false;
                // A granted inland route can still have a corner on
                // the deck. Keep it, but let an idle patrol move on.
                c.X=exit.X-dir*gap;
                c.TargetX=exit.X+2*dir*gap;
                c.TargetY=exit.Y;
                if(!DeckLeg(view,c,out leg) || leg!=(c.TargetX,c.TargetY)) return false;
                c.State=Work.Idle;
                return DeckLeg(view,c,out leg) && leg==exit;
            }
        }
    }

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
            int crossingId=Duel.OtherReach(north);
            var west = north.Approach(crossingId, 0);
            var east = north.Approach(crossingId, 1);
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
                if(Math.Abs(a.X-north.SpanX(crossingId))<100 &&
                    north.Deck(crossingId).Contains(a.X,a.Y)) crossed=true;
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

        // The assault starts at the end nearest its HQ. In the two-gun
        // drill, explicitly rally the other gun to the opposite landing.
        private static ((int X,int Y) Entry, (int X,int Y) Exit) SiegeCrossing(Duel d)
        {
            var chart = d.View(0).Layout;
            int span = Duel.OtherReach(chart);
            var home = Own(d, 0, Hull.Base);
            int entry = RidgeBridgePermit.EndOf(chart, span, home.X, home.Y);
            return (chart.Approach(span, entry), chart.Approach(span, 1 - entry));
        }

        private static int RecruitHeavy(Duel d, int seat, (int X,int Y) rally)
        {
            int hq = Own(d, seat, Hull.Base).Id;
            Scenario.Order(d, seat, new Directive(Maneuver.Rally, hq, rally.X, rally.Y, flags: OrderFlags.Exact));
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
            var d = OpenCrossingSettlement(SiegeRules(), solo: false);
            int builder = Own(d, 1, Hull.Worker).Id;
            int hq = Own(d, 1, Hull.Base).Id;
            // Use the worker on the northern face for the later focus check.
            int other = d.View(1).Units.Where(u => u.Seat == 1 && u.Kind == Hull.Worker && u.Id != builder)
                .OrderBy(u => u.Y).First().Id;
            var (lot, _, depotApproach) = CrossingDepot(d, builder);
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

            var (entry, exit) = SiegeCrossing(d);
            int heavy = RecruitHeavy(d, 0, entry);
            Until(d, OrderedTravelTicks(d, 0, heavy, entry) + 1000, () => At(Actor(d, 0, heavy), entry), "Heavy failed to rally");
            Require(!d.Apply(0, new Directive(Maneuver.Attack, heavy, hq)), "Target acquired through fog");
            Order(d, 0, Maneuver.Stance, heavy, (int)FirePolicy.Hold);
            March(d, 0, heavy, exit);
            Until(d, OrderedTravelTicks(d, 0, heavy, exit) + 1000, () => At(Actor(d, 0, heavy), exit), "Heavy failed to cross");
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
            March(d, 0, heavy, depotApproach);
            Until(d, OrderedTravelTicks(d, 0, heavy, depotApproach) + 1000, () => At(Actor(d, 0, heavy), depotApproach),
                "Heavy failed to return to surviving depot");
            Order(d, 0, Maneuver.Attack, heavy, site.Id);
            Until(d, 1400, () => d.Winner >= 0, "Surviving depot immune to siege");
            Require(d.Winner == 0 && !d.View(1).Units.Any(u => u.Id == site.Id),
                "Final depot loss did not end the match");
            Console.WriteLine("PASS Ridge paid build, interruption, targeted siege, foundation loss and depot recovery");
        }

        private static void RidgeTrade()
        {
            var d = OpenCrossingSettlement(SiegeRules(), solo: true);
            var (leftBank, rightBank) = SiegeCrossing(d);
            int left = RecruitHeavy(d, 0, leftBank), right = RecruitHeavy(d, 1, rightBank);
            int west = Own(d, 0, Hull.Base).Id, east = Own(d, 1, Hull.Base).Id;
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
            // An occupied survey with both approaches in reach of the
            // normal forces. Neither controller receives the opposing draw.
            Require(RidgeMap.TryRollBoard(615,false,RidgeConfig.Standard.CoverCount,null,out var map),
                "Opponent survey refused in the paired lobby");
            map=map.WithPrivateDeposits();
            // Select the same legal home for the observer and a different
            // hidden home on the other seat. Draw ordering is not geography.
            (int Draw,int Other) Contrast(int seat)
            {
                var choices=new Dictionary<int,(int Draw,int Rival)>();
                for(int i=map.PairedDrawCount-1;i>=0;i--)
                {
                    var pair=map.PairedHomes(i);
                    int own=seat==0 ? pair.First : pair.Second;
                    int rival=seat==0 ? pair.Second : pair.First;
                    if(choices.TryGetValue(own,out var prior) && prior.Rival!=rival)
                        return (prior.Draw,i);
                    choices[own]=(i,rival);
                }
                throw new Exception("Missing a current paired draw with a distinct private rival.");
            }
            Duel Start(int seat,int assignment)
            {
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,solo:true,
                    survey:map,deployments:assignment);
                Require(game.Apply(1-seat,Ready),"Human ready for solo");
                return game;
            }
            foreach(int seat in new[] { 1, 0 })
            {
                var (draw,otherDraw)=Contrast(seat);
                var twin=Start(seat,otherDraw);
                var d=Start(seat,draw);
                var journal=d.Recording ?? throw new InvalidOperationException("Solo needs a live recording");
                var alternate=twin.Recording ?? throw new InvalidOperationException("Missing the hidden draw");
                var opening=d.View(seat);
                Require(Duel.LandingRelease(opening),"Crossing approach failed to release an arriving patrol");
                Require(opening.Layout.FreePlacement && opening.Config.Fog &&
                    d.View(1-seat).HomePad!=twin.View(1-seat).HomePad &&
                    RidgeRoster.PairedReport(opening) &&
                    ObservationBytes(opening).SequenceEqual(ObservationBytes(twin.View(seat))),
                    "An unseen occupied district changed the opening report");
                int openingId=opening.Units.Max(c=>c.Id);
                bool loaded=false,deposited=false,recruited=false;
                Contact? first=null;
                int spotted=-1,lost=-1,line=-1,damage=-1,attack=-1;
                var ourIds=new HashSet<int>();
                var seenIds=new HashSet<int>();
                // Event rows outlive the contact. Attribute impacts only
                // to our own launches, never to incoming or unseen fire.
                var launches=new HashSet<long>();
                // Bound a stalled test by two legal traversals and an
                // opening allowance. HQ separation can be several times
                // shorter than the march around an impassable ridge.
                // Neither controller receives this test-only estimate.
                var own=Own(d,seat,Hull.Patrol);
                var other=Own(d,1-seat,Hull.Patrol);
                var path=RidgeConvoy.Plan(opening.Layout,own.Kind,own.X,own.Y,other.X,other.Y);
                Require(path!=null && own.Speed>0,"Founding patrol has no physical route across the survey");
                int march=checked((int)Math.Ceiling(RidgeStanding.RouteLength(own.X,own.Y,path!)*Rate/own.Speed));
                int budget=checked(2*march+5*60*Rate);
                int compare=30*Rate;
                for(int i=0;i<budget && d.Winner<0;i++)
                {
                    d.Think(seat);
                    d.Step();
                    if(i<compare)
                    {
                        twin.Think(seat);
                        twin.Step();
                        if(i+1==compare)
                            Require(journal.InputCount==alternate.InputCount &&
                                Enumerable.Range(0,journal.InputCount).All(k=>SameReceipt(journal.Input(k),alternate.Input(k))) &&
                                d.OpponentBytes(seat).SequenceEqual(twin.OpponentBytes(seat)) &&
                                ObservationBytes(d.View(seat)).SequenceEqual(ObservationBytes(twin.View(seat))),
                                $"Hidden district changed seat {seat} orders before contact");
                    }
                    if(i%Rate!=0 && d.Winner<0) continue;
                    var v=d.View(seat);
                    loaded|=v.Units.Any(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Cargo>0);
                    deposited|=v.Delivered>opening.Delivered;
                    recruited|=v.Units.Any(c=>c.Seat==seat && c.Id>openingId && RidgeStats.Mobile(c.Kind));
                    // Check the first sighting at each sample. Seeing a scout
                    // briefly says nothing about our ability to hit the target.
                    foreach(var c in v.Units)
                    {
                        if(c.Seat==seat)
                        {
                            ourIds.Add(c.Id);
                            if(line<0 && c.Reach>0 && c.FiringAt>0 &&
                                v.ReportedContact(c.FiringAt) is { } target && v.Hostile(target.Seat) &&
                                RidgeTargeting.Shot(v,c,target).InReach) line=v.Tick;
                        }
                        else if(v.Hostile(c.Seat))
                        {
                            seenIds.Add(c.Id);
                            if(first==null) { first=c; spotted=v.Tick; }
                        }
                    }
                    if(first!=null && lost<0 && !first.SameSighting(v.ReportedContact(first.Id))) lost=v.Tick;
                    if(damage<0)
                        foreach(var e in v.Events)
                        {
                            if(e.Phase==RidgeEventPhase.Launch && ourIds.Contains(e.Source))
                                launches.Add(e.Serial);
                            if(e.Damage>0 && seenIds.Contains(e.Target) &&
                                (ourIds.Contains(e.Source) || e.Phase==RidgeEventPhase.Impact &&
                                 launches.Contains(e.LaunchSerial)))
                            {
                                damage=e.Tick;
                                break;
                            }
                        }
                }
                var last=d.View(seat);
                for(int i=0;i<journal.InputCount;i++)
                {
                    var input=journal.Input(i);
                    if(input.Origin==InputOrigin.Controller && input.Seat==seat &&
                        input.Order.Action==Maneuver.Attack && input.Accepted)
                    {
                        attack=input.Tick;
                        break;
                    }
                }
                string result=$"Ridge AI {seat} {map.Code}/{draw} tick {d.Tick}/{budget}, result {d.Winner}, "+
                    $"cargo {loaded}, paid {last.Delivered}, stock {last.Stock}, recruit {recruited}, "+
                    $"first observed {first?.Kind} at {spotted}, first sight ended {lost}, "+
                    $"accepted attack {attack}, firing line {line}, outgoing damage {damage}";
                Console.WriteLine(result);
                Require(loaded && deposited && recruited && spotted>=0 && attack>=0 && line>=0 &&
                    damage>=0 && d.Winner==seat && !d.View(1-seat).Units.Any(u=>u.Seat!=seat &&
                    !RidgeStats.Mobile(u.Kind) && u.BuildTicks==0),result);
                int end = d.Tick;
                d.Think(1 - seat);
                d.Step();
                Require(d.Tick == end && !d.Apply(seat, new Directive(Maneuver.Concede)) && d.Winner == seat,
                    "AI victory changed after the final volley");
                Console.WriteLine($"PASS Ridge AI seat {seat} harvested, delivered, produced and won at tick {d.Tick}");
            }
        }
    }
}
