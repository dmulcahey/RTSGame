#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal PassageSet PhysicalSpanMask=>CurrentPassages.OpenMask;

        internal static (int Id,int X,int Y)[] CoastalGoals(DuelView view)=>RidgeOpponent.ChartedShoals(view);

        internal static bool CoastalApproaches(DuelView v)=>RidgeOpponent.CoastalApproaches(v);

        internal static bool OffChartDock(DuelView v,ShoreSite pier,int local,out Directive order)=>
            RidgeOpponent.OffChartDock(v,pier,local,out order);

        internal static bool OpenDockStand(RidgeMap map,Contact hand,(int X,int Y) q)=>
            RidgeOpponent.OpenDockStand(map,hand,q);

        internal static bool WaitingStation(DuelView v,Contact boat,(int X,int Y) station)=>
            RidgeOpponent.WaitingStation(v,boat,station);

        // A closed pocket is sufficient. An open search frontier is inconclusive.
        // For the compact district require a completed negative on the bare
        // survey and the occupied lane. Keep the wide fast-path witness intact.
        internal static bool DetachedStand(RidgeMap map,Contact crew,(int X,int Y) face)
        {
            if(Battlefield.IsolatedApron(map,crew.X,crew.Y,face)) return true;
            bool Closed(RidgeMap ground)=>RidgeConvoy.PlanLeg(null,ground,Hull.Worker,
                crew.X,crew.Y,face.X,face.Y).Resolution==Battlefield.RouteResolution.Unreachable;
            return map.Span==RidgeMap.CompactInset && Closed(map.ForDeployment()) && Closed(map);
        }

        private sealed partial class RidgeOpponent
        {
            internal static (int Id,int X,int Y)[] ChartedShoals(DuelView view)=>WaterGoals(view).ToArray();

            internal static bool WaitingStation(DuelView v,Contact boat,(int X,int Y) station)=>
                OpenStation(v,boat,station);

            // A real foundation blocks the probe, then only the chart changes.
            // A live refusal is transient even when nothing in the report moved.
            private static bool ScoutRetries(DuelView v,RidgeMap open,RidgeSite yard)
            {
                var door=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(yard,Hull.Scout,i))
                    .First(p=>RidgeConvoy.Fits(v.Layout,Hull.Scout,p.X,p.Y) &&
                        RidgeConvoy.Clear(open,Hull.Scout,p.X,p.Y,yard.X,yard.Y));
                var scout=new Contact { Kind=Hull.Scout,Seat=v.Seat,X=door.X,Y=door.Y,
                    State=Work.Idle,TargetX=door.X,TargetY=door.Y };
                var planner=new RidgeOpponent { observedTick=v.Tick };
                planner.search.Add(new Observation(yard.X,yard.Y));
                int x=yard.X,y=yard.Y;
                if(planner.Destination(v,scout)!=0 || SurveyLeg(v,scout,ref x,ref y)) return false;
                // The blocked goal must not displace existing claims when a
                // scout falls back to sharing a legal lookout.
                planner.search.Add(new Observation(door.X,door.Y){Last=1});
                var home=v.Layout.Pad(v.HomePad);
                planner.search.Add(new Observation(home.X,home.Y){Last=2});
                var sites=new ScoutBatch.Lookout[] {
                    new() { Side=LookoutSide(scout.X,yard.X),X=yard.X,Y=yard.Y },
                    new() { Side=LookoutSide(scout.X,door.X),X=door.X,Y=door.Y },
                    new() { Side=LookoutSide(scout.X,home.X),X=home.X,Y=home.Y } };
                var claims=new System.Collections.Generic.HashSet<int> { 1,2 };
                var bid=planner.ScoutChoice(v,scout,claims,sites,out _);
                if(bid.Goal!=1 || !claims.SetEquals(new[]{1,2}) ||
                    planner.Destination(v,scout)!=0) return false;
                var clear=new DuelView { Seat=v.Seat,Tick=v.Tick,NetworkActive=v.NetworkActive,
                    Fit=v.Fit,Config=v.Config,Layout=open }
                    .WithRoster(RidgeRoster.Pair(v.Participants[0].Faction,v.Participants[1].Faction,false));
                if(planner.ScoutChoice(clear,scout,null,sites,out _).Goal!=0 ||
                    !SurveyLeg(clear,scout,ref x,ref y)) return false;
                ScoutLookoutSides(clear,yard);
                planner.search.RemoveRange(1,2);
                planner.Retry(clear,0);
                planner.observedTick=v.Tick+v.Config.ThinkTicks;
                if(planner.Destination(clear,scout)!=-1) return false;
                planner.observedTick+=v.Config.ThinkTicks;
                return planner.Destination(clear,scout)==0;
            }

            private static void ScoutLookoutSides(DuelView view,RidgeSite yard)
            {
                var map=view.Layout;
                int pitch=RidgeMap.ReliefPitch;
                int sight=RidgeAdvance.Sight(view,Hull.Scout);
                var steps=new (int X,int Y)[] { (-pitch,0),(pitch,0),(0,-pitch),(0,pitch) };
                var planner=new RidgeOpponent { observedTick=view.Tick };
                foreach(var goal in Nearest((yard.X,yard.Y),long.MaxValue))
                {
                    if(map.Blocked(goal.X,goal.Y)) continue;
                    planner.search.Clear();
                    planner.search.Add(new Observation(goal.X,goal.Y));
                    var west=Scout(-1,out var westLookout);
                    var east=Scout(1,out var eastLookout);
                    if(west==null || east==null) continue;

                    // Share the actual prepared row across both sides and
                    // return to the first side in the same planning cut.
                    var prepared=new ScoutBatch.Lookout[1];
                    Check(west,westLookout,prepared);
                    Check(east,eastLookout,prepared);
                    Check(west,westLookout,prepared);
                    return;

                    Contact? Scout(int side,out (int X,int Y) point)
                    {
                        Contact At(int x,int y)=>new() { Id=side<0 ? 1 : 2,Kind=Hull.Scout,Seat=view.Seat,
                            X=x,Y=y,State=Work.Idle,TargetX=x,TargetY=y };
                        point=planner.Lookout(view,At(goal.X+side*pitch,goal.Y),0,0,out bool blocked);
                        if(blocked || side*(point.X-goal.X)<=0 ||
                            !RidgeConvoy.Fits(map,Hull.Scout,point.X,point.Y)) return null;
                        foreach(var origin in Nearest(point,Squared(sight)))
                        {
                            if(origin==point || side*(origin.X-goal.X)<=0 ||
                                !RidgeConvoy.Clear(map,Hull.Scout,origin.X,origin.Y,point.X,point.Y)) continue;
                            var scout=At(origin.X,origin.Y);
                            int x=point.X,y=point.Y;
                            if(SurveyLeg(view,scout,ref x,ref y) && (x,y)==point) return scout;
                        }
                        return null;
                    }

                    void Check(Contact scout,(int X,int Y) expected,ScoutBatch.Lookout[] sites)
                    {
                        var choice=planner.ScoutChoice(view,scout,null,sites,out var order);
                        if(choice.Goal!=0 || choice.Slot<0 || order.Action!=Maneuver.March ||
                            order.Unit!=scout.Id || (order.X,order.Y)!=expected)
                            throw new InvalidOperationException($"{map.Code} seat {view.Seat}: scout {scout.Id} " +
                                $"reused an opposite lookout; expected {expected}, got ({order.X},{order.Y})");
                    }
                }
                throw new InvalidOperationException($"{map.Code} seat {view.Seat}: missing lawful approaches to both sides of a lookout");

                IEnumerable<(int X,int Y)> Nearest((int X,int Y) centre,long radiusSquared)
                {
                    var pending=new SortedSet<(long Distance,int X,int Y)>();
                    var seen=new HashSet<(int X,int Y)>();
                    Add(centre.X,centre.Y);
                    while(pending.Count>0)
                    {
                        var next=pending.Min;
                        pending.Remove(next);
                        yield return (next.X,next.Y);
                        foreach(var step in steps) Add(next.X+step.X,next.Y+step.Y);
                    }

                    void Add(int x,int y)
                    {
                        long square=Squared(x-centre.X)+Squared(y-centre.Y);
                        if(square<=radiusSquared && map.Contains(x,y) && seen.Add((x,y)))
                            pending.Add((square,x,y));
                    }
                }
            }

            // Probe a legal apron beyond this district. Do not sweep every
            // detached face on behalf of the remote startup crew. An actual
            // worker established there can still bid on the same face.
            private static bool DetachedApron(DuelView v,Contact crew)
            {
                var map=v.Layout;
                int pad=v.HomePad;
                foreach(var p in map.Coast.Beaches(crew.X,crew.Y,dock:true))
                {
                    var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading);
                    if(!map.Fits(lot) || !RidgeFleet.CanLaunch(map,p,v.Seat)) continue;
                    foreach(var q in RidgeSiting.WorkFaces(map,lot))
                    {
                        if(!RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y) || map.MainlandAccess(pad,q.X,q.Y) ||
                            Distance(crew,q.X,q.Y)<=Squared(crew.Speed*LocalHaulSeconds) ||
                            RidgeConvoy.Clear(map,Hull.Worker,crew.X,crew.Y,q.X,q.Y) ||
                            map.ConvoyWalls(Hull.Worker).Portals?.Disconnected(map,crew.X,crew.Y,q.X,q.Y)==true)
                            continue;
                        var local=new Contact { Seat=v.Seat,Kind=Hull.Worker,Speed=crew.Speed,X=q.X,Y=q.Y };
                        return !DockApproach(map,pad,crew,q) && DockApproach(map,pad,local,q);
                    }
                }
                return false;
            }

            internal static bool OpenDockStand(RidgeMap map,Contact hand,(int X,int Y) q)=>
                DockFace(map,hand,q) && !Battlefield.IsolatedApron(map,hand.X,hand.Y,q);

            // Price the same detached shore before and after a crew is
            // present on its shelf. No mainland hint, direct ray or free order.
            internal static bool OffChartDock(DuelView v,ShoreSite pier,int local,out Directive order)
            {
                order=default;
                using var plan=new Decision(v,null);
                var map=v.Layout;
                int pad=v.HomePad;
                var workers=plan.Workers.OrderBy(c=>c.Id).ToArray();
                if(workers.Length<2 || workers.Any(c=>!RidgeFelling.Ready(c) ||
                    RidgeSiting.Ready(v,c.Id,Hull.Dock).Length!=0 ||
                    RidgeSiting.Probe(v,c.Id,Hull.Dock,pier.X,pier.Y,pier.Heading).Length!=0)) return false;
                var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,pier.X,pier.Y,pier.Heading);
                var faces=DockBidFaces(v,lot).Distinct().ToArray();
                if(Blockaded(plan,pier) || !RidgeFleet.CanLaunch(RidgeSiting.ForPlacement(v,lot),pier,v.Seat) ||
                    plan.UnderFire(pier.Service.X,pier.Service.Y) || plan.UnderFire(pier.Berth.X,pier.Berth.Y) ||
                    faces.Any(q=>workers.Any(h=>DockApproach(map,pad,h,q))) ||
                    !faces.Any(q=>DockLane(map,pier,q) && workers.Any(h=>DockFace(map,h,q)))) return false;
                int offers=0;
                bool accept=false;
                Directive proposed=default;
                bool Offer(int seat,Directive bid)
                {
                    offers++;
                    proposed=bid;
                    return accept && seat==v.Seat && bid.Action==Maneuver.PlaceDock;
                }
                Contact? Price(out bool paid)=>BidDock(plan,new(){pier},workers,workers[0],false,Offer,out paid);
                if(Price(out bool paid)!=null || paid) return false;
                // The unreachable case must not even request payment.
                if(local==0)
                {
                    // Prove every stand separated for every hand, then check
                    // the closest approach independently with the real router.
                    if(offers!=0 || faces.Any(q=>workers.Any(h=>!DetachedStand(map,h,q)))) return false;
                    var (hand,face)=(from q in faces from h in workers orderby Distance(h,q.X,q.Y) select (h,q)).First();
                    Console.WriteLine($"Checking {map.Code} disconnected shore {pier.X},{pier.Y} hands={workers.Length} faces={faces.Length}");
                    return FieldRoute(hand.X,hand.Y,face.X,face.Y,map)==null;
                }
                // A refused payment cannot poison the next legal bid.
                if(offers!=1 || proposed.Unit!=local || proposed.Action!=Maneuver.PlaceDock) return false;
                accept=true;
                var selected=Price(out paid);
                if(offers!=2 || !paid || selected?.Id!=local || proposed.Unit!=local ||
                    (proposed.X,proposed.Y,proposed.Heading)!=(pier.X,pier.Y,pier.Heading)) return false;
                order=proposed;
                return true;
            }

            // Counterfactual charts only. Prove the static staging query
            // cannot keep a failed approach when the terrain changes, or
            // send a rig through a foundation after a successful offer.
            internal static bool CoastalApproaches(DuelView v)
            {
                var crew=v.Units.First(c=>c.Seat==v.Seat && c.Kind==Hull.Worker);
                var field=v.Layout;
                var yard=field.Structures.Single(s=>s.Seat==v.Seat && s.Kind==Hull.Base);
                var open=field.WithSites(field.Structures.Where(s=>s.Id!=yard.Id).ToArray(),field.Supports);
                var access=new BridgeAccess();
                bool Aim(RidgeMap map)=>access.Reaches(map,crew,yard.Y,yard.X,yard.Y);
                return DetachedApron(v,crew) && ScoutRetries(v,open,yard) &&
                    RidgeConvoy.Fits(open,crew.Kind,yard.X,yard.Y) &&
                    !RidgeConvoy.Fits(field,crew.Kind,yard.X,yard.Y) &&
                    Aim(open) && Aim(open) && !Aim(field) && !Aim(field) && Aim(open);
            }
        }
    }

    public static partial class DuelChecks
    {
        // A stationary collector prices more than a worker's four pickup
        // points. Use the real startup footprint as an invalid set of goals,
        // then remove it only from a counterfactual route query. No staged
        // actor or foundation enters either recorded match.
        private static void CollectorApproaches(DuelView v)
        {
            var field=v.Layout;
            var yard=field.Structures.Single(s=>s.Seat==v.Seat && s.Kind==Hull.Base);
            var open=field.WithSites(field.Structures.Where(s=>s.Id!=yard.Id).ToArray(),field.Supports);
            var faces=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(yard,Hull.Sluice,i)).ToArray();
            var door=faces.First(p=>RidgeConvoy.Fits(field,Hull.Sluice,p.X,p.Y) &&
                RidgeConvoy.Clear(open,Hull.Sluice,p.X,p.Y,yard.X,yard.Y));
            var rig=new Contact { Seat=v.Seat,Kind=Hull.Sluice,X=door.X,Y=door.Y,Heading=0 };
            var facts=new RidgeHarvestFacts(v);
            var goals=faces.Select(p=>((p.X+yard.X)/2,(p.Y+yard.Y)/2)).Distinct().ToArray();
            int misses=RidgeMap.PickupFailures,hits=RidgeMap.RepeatedPickups;
            for(int pass=0;pass<2;pass++)
                foreach(var (x,y) in goals)
                    Require(facts.Approach(field,rig,null,facts.Departure(rig),x,y)==null,"Collector entered an occupied foundation");
            Require(RidgeMap.PickupFailures-misses==goals.Length && RidgeMap.RepeatedPickups-hits==goals.Length,
                "Industrial face rejected without a search or searched twice");
            var (tx,ty)=goals[0];
            rig.Heading=RidgeHeading.QuarterTurn;
            Require(facts.Approach(field,rig,null,facts.Departure(rig),tx,ty)==null && RidgeMap.PickupFailures-misses==goals.Length+1,
                "Collector heading reused a different approach");
            rig.Kind=Hull.Thimble;
            Require(facts.Approach(field,rig,null,facts.Departure(rig),tx,ty)==null && RidgeMap.PickupFailures-misses==goals.Length+2,
                "Collector role reused a different approach");
            rig.Kind=Hull.Sluice;rig.Heading=0;
            Require(facts.Approach(open,rig,null,facts.Departure(rig),tx,ty)?.Last()==(tx,ty),
                "Collector did not retry after a foundation changed");
        }

        // A normal arrival at the mouth leaves a genuinely idle blocker.
        // Refuse a proposed escape, then let the same seat clear it for real.
        private static void IdleCollector(RecordedMatch cut,int seat,int boat,Contact pier)
        {
            var d=Scenario.Fork(cut,cut.EndTick);
            var v=d.View(seat);
            Require(v.Layout.Coast.TryDock(pier.X,pier.Y,out var slip,heading:pier.Heading),"Lost the paid slip");
            int source=Actor(d,seat,boat).NodeId;
            Require(v.Layout.TrySite(source,out var deposit),"Idle control lost the collector's known source");
            March(d,seat,boat,slip.Exit);
            int budget=2*60*Duel.Rate;
            Until(d,budget,()=>d.Config.PlanDue(d.Tick) && Actor(d,seat,boat).State==Work.Idle,"Boat did not reach mouth");
            var idle=Actor(d,seat,boat);
            Require(At(idle,slip.Exit) && idle.Cargo==0 && idle.Flags==OrderFlags.None &&
                Actor(d,seat,pier.Id).State==Work.Blocked,"Expected idle boat blocking the paid launch");
            int attempts=0;
            Duel.TrialOpponent()(d.View(seat),(owner,order)=>
            {
                if(order.Unit==boat)
                {
                    Require(owner==seat && order.Action==Maneuver.March &&
                        !RidgeFleet.InApproach(slip,order.X,order.Y),"Invalid escape");
                    attempts++;
                }
                return false;
            });
            Require(attempts==1 && Actor(d,seat,boat).State==Work.Idle &&
                Actor(d,seat,pier.Id).Jobs.Single().Equals(pier.Jobs.Single()),"Refused idle escape changed the ticket");
            d.Think(seat);
            Require(Actor(d,seat,boat).State==Work.Move,"No idle release");
            Until(d,budget,()=>Actor(d,seat,pier.Id).Queued==0,"Paid departure did not recover");
            Require(At(Own(d,seat,Hull.Cutter),slip.Berth),"Paid cutter did not use its berth");
            int credit=Actor(d,seat,boat).Crew.Credits;
            int end=d.Tick+budget;
            int gather=-1,visit=-1,loaded=-1,arrival=-1;
            int commissioned=0,ferry=0;
            bool safeFerry=false;
            bool ClearService((int X,int Y) p)=>!RidgeFleet.InApproach(slip,p.X,p.Y) &&
                !RidgeFleet.Obstructs(p.X,p.Y,slip.Exit.X,slip.Exit.Y,deposit.X,deposit.Y,slip.Marine.Separation);
            void ObserveLaunch(RidgeOrderResult receipt)
            {
                if(receipt.Seat==seat && receipt.Unit==pier.Id && receipt.Stage==RidgeOrderStage.Completed)
                    commissioned=receipt.Actor;
            }
            void Trace(string phase)
            {
                var report=d.View(seat);
                Console.WriteLine($"Idle collector {phase} t={d.Tick}/{end} node={source} " +
                    $"observed={report.Observed(source)} survey={report.SurveyTick(source)} " +
                    $"remaining={report.Remaining[source]} first gather={gather} visit={visit} loaded={loaded} arrival={arrival}");
                foreach(var actor in report.Units.Where(c=>c.Seat==seat &&
                    (RidgeStats.Marine(c.Kind) || c.Kind==Hull.Dock)))
                {
                    var route=d.OrderedNorth(actor.Id);
                    Console.WriteLine($"  {actor.Kind} {actor.Id} {actor.State}/{actor.Standby} " +
                        $"at=({actor.X},{actor.Y}) target=({actor.TargetX},{actor.TargetY}) " +
                        $"route={string.Join(">",route)} held={actor.RouteHeld} queued={actor.Queued} " +
                        $"node={actor.NodeId} cargo={actor.Cargo} credits={actor.Crew.Credits}" +
                        (actor.Id==boat ? $" receiver={d.HarvestSample(boat).Receiver}" : ""));
                }
            }
            var current=Actor(d,seat,boat);
            d.OrderChanged+=ObserveLaunch;
            try
            {
                while(d.Tick<end && (!safeFerry || current.Crew.Credits==credit))
                {
                    d.Think(seat);
                    d.Step();
                    current=Actor(d,seat,boat);
                    if(commissioned>0 && !safeFerry)
                    {
                        var launch=Actor(d,seat,commissioned);
                        commissioned=0;
                        if(launch.Kind==Hull.Ferry)
                        {
                            var stop=(X:launch.TargetX,Y:launch.TargetY);
                            Require(!pier.HasRally && At(launch,slip.Berth) &&
                                (stop==slip.Exit || ClearService(stop)),
                                $"Paid Ferry {launch.Id} departure targets {stop} on the known node {source} approach");
                            ferry=launch.Id;
                        }
                    }
                    if(ferry>0 && !safeFerry)
                    {
                        var launched=Actor(d,seat,ferry);
                        var target=(X:launched.TargetX,Y:launched.TargetY);
                        // With no free parking turn, the paid launch may
                        // initially stop at its mouth. Only an actual exit
                        // from the harvesting lane proves recovery.
                        if(launched.State==Work.Move && target!=slip.Exit)
                            Require(ClearService(target),$"Ferry {ferry} escaped the mouth into known node {source}'s approach at {target}");
                        safeFerry=ClearService((launched.X,launched.Y));
                    }
                    if(visit<0 && At(current,(deposit.X,deposit.Y))) visit=d.Tick;
                    if(loaded<0 && current.Cargo>0) loaded=d.Tick;
                    if(arrival<0 && At(current,slip.Berth)) arrival=d.Tick;
                    if(gather<0 && current.State==Work.Gather)
                    {
                        gather=d.Tick;
                        Trace("resumed gather");
                    }
                }
            }
            finally { d.OrderChanged-=ObserveLaunch; }
            if(current.Crew.Credits==credit) Trace("creditless deadline");
            Require(current.Crew.Credits>credit,"Idle collector did not deliver after launch");
            Require(safeFerry,"Missing the paid Ferry that could block the yielded collector's return to work");
        }

        // Check a round trip against the installed dock. A shoal can be
        // inside launch clearance but under the pier's hull exclusion.
        private static bool ShortTrip(RidgeMap field,ShoreSite p,int seat,int node)
        {
            var ore=field.Site(node);
            return ShortTrip(field,p,seat,(ore.X,ore.Y));
        }

        private static bool ShortTrip(RidgeMap field,ShoreSite p,int seat,(int X,int Y) shoal)=>
            RidgeFleet.InApproach(p,shoal.X,shoal.Y) && ShoalRoundTrip(field,p,seat,shoal);

        private static bool ShoalRoundTrip(RidgeMap field,ShoreSite p,int seat,(int X,int Y) shoal)
        {
            var mouth=p.Exit;
            return RidgeFleet.CanLaunch(field,p,seat) && RidgeFleet.Navigable(field,shoal.X,shoal.Y,seat) &&
                RidgeFleet.Clear(field,seat,mouth.X,mouth.Y,shoal.X,shoal.Y) &&
                RidgeFleet.Clear(field,seat,shoal.X,shoal.Y,mouth.X,mouth.Y) &&
                RidgeFleet.ExitOptions(p).Any(e=>!RidgeFleet.InApproach(p,e.X,e.Y) &&
                    RidgeFleet.Clear(field,seat,mouth.X,mouth.Y,e.X,e.Y));
        }

        // Keep the signed survey and the paid Cutter's recorded dock.
        // The geometric point is separate from the actual resource proof.
        private static void CoveredShoal(RidgeConfig cfg)
        {
            const int draw=-1241888511;
            Require(RidgeMap.TryRollBoard(draw,false,cfg.CoverCount,null,out var board) &&
                board.SourceSeed==(draw&int.MaxValue) &&
                board.SameSurvey(RidgeMap.Generate(draw&int.MaxValue,false,cfg.CoverCount)),
                "Changed signed coastal draw");
            const int seat=0;
            var map=board.ForDeployment();
            const int x=1213579,y=-376392,heading=1703;
            Require(map.Coast.TryDock(x,y,out var p,heading:heading),$"{map.Code}: missing recorded Cutter dock");
            var dock=RidgeSiting.Site(map,0,seat,Hull.Dock,x,y,heading);
            Require(map.Fits(dock),$"{map.Code}: recorded dock no longer fits");
            var shoal=p.At((p.Pier.BerthDistance+p.Pier.WetLength)/2);
            bool openTrip=ShortTrip(map,p,seat,shoal);
            Require(shoal!=p.Berth && map.Coast.Depth(shoal.X,shoal.Y)>=RidgeCoast.Draft &&
                dock.Distance(shoal.X,shoal.Y)<=map.Marine.HullRadius &&
                openTrip,$"{map.Code}: missing open shoal approach at {shoal}");
            var field=map.WithSites(new[]{dock});
            var mouth=p.Exit;
            bool wetLaunch=RidgeFleet.CanLaunch(field,p,seat);
            bool coveredNavigable=RidgeFleet.Navigable(field,shoal.X,shoal.Y,seat);
            bool coveredRoute=RidgeFleet.Route(field,mouth.X,mouth.Y,shoal.X,shoal.Y,seat)!=null;
            bool coveredTrip=ShortTrip(field,p,seat,shoal);
            Require(wetLaunch && !coveredNavigable && !coveredRoute && !coveredTrip,$"{map.Code}: covered shoal {shoal} admitted");

            Scenario.ObserveOutcome("covered-water-route",new { Board=map.Code, Survey=map.SurveyStamp, Seed=map.SourceSeed, Seat=seat,
                X=shoal.X, Y=shoal.Y, OpenTrip=openTrip, WetLaunch=wetLaunch,
                CoveredNavigable=coveredNavigable, CoveredRoute=coveredRoute, CoveredTrip=coveredTrip });
            Console.WriteLine($"PASS {map.Code} water point {shoal} open before and covered after dock");

            // The physical witness is valid water even though this real
            // shoal cannot be assigned there. Exercise both production
            // readers and keep the authorized active resource unchanged.
            const int activeNode=66;
            var records=Enumerable.Range(0,board.SiteTotal).Select(id=>
            {
                var ore=board.Site(id);
                return (Id:id,ore.X,ore.Y);
            }).ToArray();
            var active=records[activeNode];
            Require(board.WetNode(activeNode) && board.Active(cfg,activeNode) &&
                board.Contains(shoal.X,shoal.Y) &&
                board.ProspectArea(shoal.X,shoal.Y)!=board.ProspectArea(activeNode) &&
                records.Where(row=>row.Id!=activeNode && board.WetNode(row.Id)).All(row=>
                    Math.Max(Math.Abs(row.X-shoal.X),Math.Abs(row.Y-shoal.Y))>=2*board.Marine.StandOff),
                $"{map.Code}: signed active prospect does not distinguish resource placement from hull coverage");
            var yields=new ushort[records.Length];
            var authority=board.WithDeposits(records,true,yields);
            var report=board.WithDeposits(new[]{active},false).ForDeployment();
            var occupied=report.WithSites(new[]{dock});
            bool reported=report.TrySite(activeNode,out var before);
            bool retained=occupied.TrySite(activeNode,out var after);
            Require(authority.HasPrivateDeposits && !report.HasPrivateDeposits && !report.DepositProposal &&
                reported && (before.X,before.Y)==(active.X,active.Y) && retained && before==after &&
                RidgeFleet.Navigable(report,active.X,active.Y,seat) &&
                RidgeFleet.Navigable(occupied,active.X,active.Y,seat),
                $"{map.Code}: legal active shoal was lost when the recorded pier was added");
            bool Refused(Action attempt)
            {
                try { attempt(); }
                catch(ArgumentException error) when(error.ParamName=="rows") { return true; }
                return false;
            }
            var moved=(Id:activeNode,shoal.X,shoal.Y);
            bool seatRefused=Refused(()=>board.WithDeposits(new[]{moved},false));
            Require(seatRefused,$"{map.Code}: seat accepted wet node {activeNode} outside its prospect");
            records[activeNode]=moved;
            bool hostRefused=Refused(()=>board.WithDeposits(records,true,yields));
            Require(hostRefused,$"{map.Code}: host accepted wet node {activeNode} outside its prospect");
            Scenario.ObserveOutcome("covered-resource-retained",new { Board=occupied.Code, Survey=occupied.SurveyStamp, Seat=seat,
                Node=activeNode, BeforeX=before.X, BeforeY=before.Y, AfterX=after.X, AfterY=after.Y,
                SeatRefused=seatRefused, HostRefused=hostRefused });
            Console.WriteLine($"PASS {map.Code} active wet node {activeNode} preserved, out-of-prospect row refused by host and seat");
        }

        internal sealed record CoveredShortLaneInputs(int Seat,int Worker,int Node,int DockX,int DockY,
            int Heading,int ShoalX,int ShoalY,int StandX,int StandY);

        internal static (Duel Game,CoveredShortLaneInputs Inputs) AuthorCoveredShortLane(RecordedMatch history)
        {
            Require(!history.Staged && history.StartTick==0 && history.EndTick==0 && history.InputCount==0,
                "Expected the original unstaged ShortHaul opening");
            var game=history.Fork(history.EndTick,history.InputCount);
            const int seat=0,node=62,x=1232000,y=-803708,heading=272;
            var view=game.View(seat);
            var map=view.Layout;
            int worker=Own(game,seat,Hull.Worker).Id;
            var dock=RidgeSiting.Site(map,0,seat,Hull.Dock,x,y,heading);
            Require(map.Fits(dock),"Retained ShortHaul dock no longer fits");
            var stand=RidgeSiting.WorkFaces(map,dock).First(p=>game.OpenForStage(worker,p.X,p.Y));
            var inputs=new CoveredShortLaneInputs(seat,worker,node,x,y,heading,1237745,-818310,stand.X,stand.Y);
            Require(AtCoveredShortLaneCut(game,inputs),"Wrong retained ShortHaul boundary");
            return (game,inputs);
        }

        internal static bool AtCoveredShortLaneCut(Duel game,CoveredShortLaneInputs inputs)
        {
            if(game.Tick!=0 || game.Solo || game.SeatCount!=2 || inputs.Seat!=0 ||
                !game.Config.Equals(RidgeConfig.Standard)) return false;
            var view=game.View(inputs.Seat);
            var authority=game.CheckpointTerrain;
            return view.HomePad==38 && view.Own==Side.FarShore && view.Layout.Code=="CA10FB3A" &&
                view.Layout.SurveyStamp==0xAC473D896657C6B3UL &&
                authority.HasPrivateDeposits && authority.SameSurvey(view.Layout) &&
                authority.WetNode(inputs.Node) && authority.Active(game.Config,inputs.Node) &&
                authority.TrySite(inputs.Node,out var ore) && (ore.X,ore.Y)==(inputs.ShoalX,inputs.ShoalY) &&
                view.Units.Any(c=>c.Seat==inputs.Seat && c.Id==inputs.Worker && c.Kind==Hull.Worker) &&
                !view.Units.Any(c=>c.Kind is Hull.Dock or Hull.Skimmer);
        }

        // Pay for an ordinary dock over a real deposit from the original
        // opening. The only placed actor is the worker at the surveyed apron.
        private static void ClosedShortLane()
        {
            var (game,inputs)=Scenario.Situation.Load<CoveredShortLaneInputs>("coast-covered-shoal");
            int seat=inputs.Seat,node=inputs.Node;
            var cfg=game.Config;
            if(!game.AllActiveSeatsReady) CommitRoster(game);
            var opening=game.View(seat);
            var authority=game.CheckpointTerrain;
            var source=authority.Site(node);
            var point=(X:inputs.ShoalX,Y:inputs.ShoalY);
            Require(opening.Layout.Coast.TryDock(inputs.DockX,inputs.DockY,out var pier,heading:inputs.Heading),
                "Lost the retained coastal frontage");
            var dock=RidgeSiting.Site(opening.Layout,0,seat,Hull.Dock,pier.X,pier.Y,pier.Heading);
            var stand=(X:inputs.StandX,Y:inputs.StandY);
            Require(opening.Layout.Fits(dock) && RidgeSiting.WorkFaces(opening.Layout,dock).Contains(stand) &&
                game.OpenForStage(inputs.Worker,stand.X,stand.Y) && point!=pier.Berth &&
                dock.Distance(point.X,point.Y)<=opening.Layout.Marine.HullRadius,
                "ShortHaul lost its legal work face or physical overlap");

            // This sparse counterfactual report is local to the route probe.
            // Normal play must still observe and survey the concealed ore.
            var disclosed=authority.WithDisclosedDeposits(default(SeamMask).With(node));
            var open=disclosed.WithSites(opening.Layout.Structures,opening.Layout.Supports);
            var mouth=pier.Exit;
            var ferry=new Contact { Id=1,Seat=seat,Kind=Hull.Ferry,X=mouth.X,Y=mouth.Y,
                Speed=cfg.Speed(Hull.Ferry,opening.Own) };
            bool Wait(RidgeMap chart)=>Duel.WaitingStation(
                new DuelView { Seat=seat,Config=cfg,Layout=chart,Units=new[]{ferry} }
                    .WithRoster(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false)),ferry,point);
            Require(!open.HasPrivateDeposits && ShortTrip(open,pier,seat,node) && Wait(open) &&
                RidgeFleet.Route(open,mouth.X,mouth.Y,point.X,point.Y,seat)!=null,
                "Original wet source had no valid short station or route");

            game.StageReach(inputs.Worker,stand);
            Scenario.Order(game,seat,new Directive(Maneuver.PlaceDock,inputs.Worker,pier.X,pier.Y,pier.Heading));
            var escrow=game.View(seat);
            var builder=Actor(game,seat,inputs.Worker);
            Require(escrow.Stock==opening.Stock-cfg.Price(Hull.Dock) && builder.State==Work.Build &&
                !builder.RouteHeld && escrow.HomeWorks.Phase==SitePhase.Cold,
                "Wrong dock escrow or missing cold shop before commissioning");
            int dockTravel=OrderedTravelTicks(game,seat,builder.Id,(builder.TargetX,builder.TargetY));
            Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Require(game.View(seat).HomeWorks.Phase==SitePhase.Seating && game.View(seat).Stock==escrow.Stock,
                "Starting the home works changed dock escrow or credited a shipment");
            int home=RidgeLayout.HomeNode(opening.HomePad);
            int gatherTravel=-1;
            foreach(var worker in opening.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Id!=inputs.Worker))
            {
                if(!game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,home,flags:OrderFlags.Direct))) continue;
                var hauling=Actor(game,seat,worker.Id);
                gatherTravel=Math.Max(gatherTravel,OrderedTravelTicks(game,seat,hauling.Id,(hauling.TargetX,hauling.TargetY)));
            }
            Require(gatherTravel>=0,"No legal home shipment to fund a Skimmer");
            Contact? OwnKind(Hull kind)=>game.View(seat).Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==kind);
            Until(game,checked(2*dockTravel+cfg.Duration(Hull.Dock)+Duel.Rate),
                ()=>OwnKind(Hull.Dock)?.BuildTicks==0,"Paid dock did not finish from its verified apron");
            int shipCost=cfg.Price(Hull.Skimmer);
            int fraction=0;
            int oneLoad=cfg.Refine(false,cfg.Load(false),ref fraction);
            Require(oneLoad>0,"Home load cannot fund a Skimmer under these rules");
            int loads=(Math.Max(0,shipCost-escrow.Stock)+oneLoad-1)/oneLoad;
            Until(game,checked(cfg.WorksSeat+loads*(4*gatherTravel+cfg.GatherTicks+Duel.Rate)),
                ()=>game.View(seat).HomeWorks.Online && game.View(seat).Stock>=shipCost,
                "Commissioned works did not credit the hauled alloy for a Skimmer");
            var paid=OwnKind(Hull.Dock)!;
            var occupied=game.View(seat);
            var built=disclosed.WithSites(occupied.Layout.Structures,occupied.Layout.Supports);
            Require((paid.X,paid.Y,paid.Heading)==(pier.X,pier.Y,pier.Heading) &&
                occupied.Delivered>0 && game.CheckpointTerrain.Site(node)==source &&
                built.TrySite(node,out var unchanged) && unchanged==source && built.Active(cfg,node) &&
                RidgeFleet.CanLaunch(built,pier,seat) && !RidgeFleet.Navigable(built,point.X,point.Y,seat) &&
                !ShortTrip(built,pier,seat,node) && !Wait(built) &&
                RidgeFleet.Route(built,mouth.X,mouth.Y,point.X,point.Y,seat)==null,
                "Paid dock changed the source, opened the covered route, or closed the legitimate launch");

            Order(game,seat,Maneuver.Train,paid.Id,(int)Hull.Skimmer);
            Require(game.View(seat).Stock==occupied.Stock-shipCost &&
                Actor(game,seat,paid.Id).Jobs.Single().Kind==Hull.Skimmer,"Missing paid Skimmer ticket");
            Until(game,cfg.Duration(Hull.Skimmer),()=>OwnKind(Hull.Skimmer)!=null,"Paid slip failed to launch");
            var ship=OwnKind(Hull.Skimmer)!;
            Require(At(ship,pier.Berth) && Actor(game,seat,paid.Id).Queued==0,
                "Skimmer launched at the wrong berth or left its ticket behind");
            Until(game,5*Duel.Rate,()=>game.View(seat).Observed(node),
                "Launched Skimmer did not survey the covered shoal");
            int remaining=game.View(seat).Remaining[node];
            Require(remaining>0,"Missing remaining ore at the confirmed covered shoal");
            bool gatherAccepted=game.Apply(seat,new Directive(Maneuver.Gather,ship.Id,node));
            int remainingAfter=game.View(seat).Remaining[node];
            int claimed=Actor(game,seat,ship.Id).NodeId;
            Require(!gatherAccepted && remainingAfter==remaining && claimed!=node,
                "A confirmed covered shoal accepted a claim or consumed ore");
            Scenario.ObserveOutcome("paid-launch-covered-claim",new { Board=opening.Layout.Code, Survey=opening.Layout.SurveyStamp, Seat=seat,
                Dock=paid.Id, Collector=ship.Id, Node=node, Remaining=remaining, RemainingAfter=remainingAfter,
                Claimed=claimed, GatherAccepted=gatherAccepted, Delivered=occupied.Delivered });
            Console.WriteLine($"PASS {opening.Layout.Code} paid dock {paid.Id} launched Skimmer {ship.Id} and refused the covered active shoal {node}");
        }

        // Keep the live station unchanged. In a separate seat report
        // introduce a moored or inbound vessel, one at a time.
        private static void StationConflict(DuelView v,Contact boat,ShoreSite port,Directive order)
        {
            var p=(order.X,order.Y);
            Require(!RidgeFleet.InApproach(port,p.X,p.Y) && Duel.WaitingStation(v,boat,p),
                "Collector's proposed station is unusable");
            foreach(bool occupied in new[]{true,false})
            {
                var start=occupied ? p : port.Berth;
                var ship=new Contact { Id=v.Units.Max(c=>c.Id)+1,Seat=v.Seat,Kind=Hull.Cutter,
                    X=start.X,Y=start.Y,TargetX=p.X,TargetY=p.Y,State=occupied ? Work.Idle : Work.Move };
                var busy=new DuelView { Seat=v.Seat,Tick=v.Tick,Config=v.Config,Layout=v.Layout,
                    Units=v.Units.Append(ship).ToArray() }
                    .WithRoster(RidgeRoster.Pair(v.Participants[0].Faction,v.Participants[1].Faction,false));
                Require(!Duel.WaitingStation(busy,boat,p),$"Collector ignored station conflict occupied={occupied}");
            }
        }

        // The retained authority has a bent voyage at the normal bearing.
        // The oblique dock fits the same lip and keeps the real source in
        // the launch approach without obstructing its round trip.
        private static (ShoreSite Pier,(int X,int Y) Stand,int Node) ShortSlip(Duel game,int seat,int worker)
        {
            var opening=game.View(seat);
            var map=opening.Layout;
            var occupied=game.CheckpointTerrain;
            const int node=67;
            bool known=occupied.TrySite(node,out var ore);
            Require(occupied.SameSurvey(map) && occupied.HasPrivateDeposits &&
                occupied.WetNode(node) && occupied.Active(game.Config,node) &&
                known && (ore.X,ore.Y)==(1055433,-367626),
                "Missing the retained active ShortHaul source");
            Require(map.Coast.TryDock(1070499,-336081,out var pier,heading:38),
                "The retained oblique ShortHaul dock lost its surveyed lip");
            var lot=RidgeSiting.Site(map,0,seat,Hull.Dock,pier.X,pier.Y,pier.Heading);
            Require(map.Fits(lot),"The retained oblique ShortHaul dock no longer fits");
            var installed=occupied.WithSites(map.Structures.Append(lot).ToArray(),map.Supports);
            Require(RidgeFleet.InApproach(pier,ore.X,ore.Y) &&
                Battlefield.Length(ore.X-pier.Exit.X,ore.Y-pier.Exit.Y)<=game.Config.Sight(Hull.Skimmer) &&
                ShoalRoundTrip(installed,pier,seat,(ore.X,ore.Y)),
                "The retained ShortHaul source is outside the paid launch approach or has no round trip");
            var stand=RidgeSiting.WorkFaces(map,lot).FirstOrDefault(p=>p!=pier.Service &&
                !map.Coast.Wet(p.X,p.Y) && map.SupportsTravel(Hull.Worker,p.X,p.Y,p.X,p.Y) &&
                !Duel.BlocksFoundation(lot,opening.Own,Hull.Worker,p.X,p.Y,0) &&
                lot.Distance(p.X,p.Y)<=pier.Pier.ServiceDistance-pier.Pier.DryLength+1 &&
                game.OpenForStage(worker,p.X,p.Y));
            Require(stand!=default,"No supported side work face for the retained oblique dock");
            return (pier,stand,node);
        }

        // A covered source alone cannot rule out another usable launch
        // frontage in that region. Enumerate the installed deposits here.
        // Only the counterfactual station report sees the selected source.
        private static void CoveredRegion()
        {
            var (game,_)=Scenario.Situation.Load<CoveredShortLaneInputs>(
                "coast-covered-shoal",startGameplay:false);
            int retainedSeed=game.SourceSeed ?? throw new InvalidOperationException("Missing covered-region recording seed");
            Require(retainedSeed==116658273 && game.SeatCount==2 && game.InPlay(0) && game.InPlay(1),
                "Changed covered-region recording or participants");
            var retained=game.CheckpointTerrain.ForDeployment();
            var retainedRows=RegionalDepositRows(retained);
            for(int seat=0;seat<game.SeatCount;seat++)
                CheckCoveredRegion(retained,game.Participants,game.ActiveMask,seat,game.Config,retainedSeed,retainedRows);

            const int draw=249806689;
            Require(RidgeMap.TryRollBoard(draw,true,game.Config.CoverCount,null,out var original) &&
                original.SourceSeed==draw,"Missing covered short-haul survey");
            CheckRefusedRegionalFrontage(Scenario.Situation.Proposals(original).ForDeployment(),game.Config,draw);
        }

        private static void CheckCoveredRegion(RidgeMap deposits,RidgeRoster roster,int active,int seat,
            RidgeConfig cfg,int seed,string depositRows)
        {
            var faction=roster[seat].Faction;
            var regions=new SortedDictionary<int,(int Covered,bool Usable)>();
            foreach(var shore in deposits.Coast.Shores) regions[shore.Region]=default;
            foreach(var cut in deposits.Coast.Cuts) regions[cut.Region]=default;
            Require(Enumerable.Range(0,RidgeMap.Banks).All(regions.ContainsKey),
                $"{deposits.Code}: missing a mainland shore region");
            for(int node=deposits.DrySites;node<deposits.SiteTotal;node++)
            {
                if(!deposits.Active(cfg,node)) continue;
                var field=deposits.WithDisclosedDeposits(default(SeamMask).With(node));
                var ore=field.Site(node);
                foreach(var p in field.Coast.Beaches(ore.X,ore.Y,true))
                {
                    if(!RidgeFleet.InApproach(p,ore.X,ore.Y)) continue;
                    var dock=RidgeSiting.Site(field,0,seat,Hull.Dock,p.X,p.Y,p.Heading);
                    if(!field.Fits(dock)) continue;
                    var built=field.WithSites(new[]{dock});
                    if(!RidgeFleet.CanLaunch(built,p,seat)) continue;
                    var mouth=p.Exit;
                    var region=regions[p.Region];
                    if(RidgeFleet.Navigable(built,ore.X,ore.Y,seat))
                    {
                        regions[p.Region]=(region.Covered,true);
                        continue;
                    }
                    Require(!ShortTrip(built,p,seat,node) &&
                        RidgeFleet.Route(built,mouth.X,mouth.Y,ore.X,ore.Y,seat)==null,
                        $"{deposits.Code}: launch into obstructed shoal {node}");
                    if(!RidgeFleet.Navigable(field,ore.X,ore.Y,seat) ||
                        !RidgeFleet.Clear(field,seat,mouth.X,mouth.Y,ore.X,ore.Y)) continue;
                    // Counterfactual mouth query only. No staged hull or
                    // foundation enters the recorded delivery below.
                    var ferry=new Contact { Id=1,Seat=seat,Kind=Hull.Ferry,X=mouth.X,Y=mouth.Y,
                        Speed=cfg.Speed(Hull.Ferry,faction) };
                    bool Wait(RidgeMap chart)=>Duel.WaitingStation(
                        new DuelView { Seat=seat,Config=cfg,Layout=chart,Units=new[]{ferry} }
                            .WithRoster(roster,active),ferry,(ore.X,ore.Y));
                    Require(dock.Distance(ore.X,ore.Y)<=field.Marine.HullRadius && Wait(field) && !Wait(built),
                        $"{deposits.Code}: ferry station at covered shoal {node}");
                    regions[p.Region]=(region.Covered+1,region.Usable);
                }
            }
            var rows=regions.Select(r=>new { Region=r.Key, r.Value.Covered, r.Value.Usable }).ToArray();
            Scenario.ObserveOutcome($"covered-region-seat-{seat}",new { Board=deposits.Code,
                Survey=deposits.SurveyStamp, Seed=seed, Seat=seat, Faction=faction.ToString(),
                DepositRows=depositRows, Regions=rows });
            Require(rows.Any(r=>r.Region<RidgeMap.Banks && r.Covered>0 && !r.Usable),
                $"{deposits.Code}: lost the fully blocked mainland in-lane shoal control for seat {seat} " +
                $"regions={string.Join(",",rows.Select(r=>$"{r.Region}:{r.Covered}/{r.Usable}"))}");
            Console.WriteLine($"PASS {deposits.Code} {rows.Sum(r=>r.Covered)} formerly reachable stations covered by launchable docks seat {seat}");
        }

        private static string RegionalDepositRows(RidgeMap authority)
        {
            Require(authority.HasPrivateDeposits,"Missing regional deposit authority");
            using var rows=new System.IO.MemoryStream();
            using(var writer=new System.IO.BinaryWriter(rows,System.Text.Encoding.UTF8,leaveOpen:true))
            {
                for(int id=0;id<authority.SiteTotal;id++)
                {
                    var row=authority.Site(id);
                    writer.Write(id);
                    writer.Write(row.X);
                    writer.Write(row.Y);
                    writer.Write((int)authority.DepositYield(id));
                }
            }
            return ScenarioFiles.Hash(rows.ToArray());
        }

        // On the original compact survey, the dock can launch in a
        // footprint projection but may not be placed over the high apron.
        private static void CheckRefusedRegionalFrontage(RidgeMap deposits,RidgeConfig cfg,int seed)
        {
            const int seat=1,node=57;
            var depositRows=RegionalDepositRows(deposits);
            Require(deposits.WetNode(node) && deposits.Active(cfg,node),"Changed compact in-lane shoal");
            var field=deposits.WithDisclosedDeposits(default(SeamMask).With(node));
            var ore=field.Site(node);
            Require(field.Coast.TryDock(-640796,-1329500,out var inLane,heading:2970),
                "Changed compact in-lane frontage");
            bool inApproach=RidgeFleet.InApproach(inLane,ore.X,ore.Y);

            foreach(int owner in new[]{seat,0})
            {
                // The physical counterfactual keeps the survey and source
                // fixed. Only the owner and launching seat change together.
                var dock=RidgeSiting.Site(field,0,owner,Hull.Dock,inLane.X,inLane.Y,inLane.Heading);
                var probe=ProbeRegionalDock(field,dock,inLane);
                bool open=RidgeFleet.Navigable(field,ore.X,ore.Y,owner);
                bool covered=dock.Distance(ore.X,ore.Y)<=field.Marine.HullRadius &&
                    !RidgeFleet.Navigable(probe.Occupied,ore.X,ore.Y,owner);
                Require(inApproach && open && covered && probe.Service && probe.Work && probe.Launch &&
                    probe.Apron>RidgeCoast.BankHeight && !probe.Fits,
                    $"{field.Code}: unsafe in-lane apron admitted or the physical control was lost for seat {owner}");
                Scenario.ObserveOutcome($"covered-region-illegal-seat-{owner}",new { Board=field.Code,
                    Survey=field.SurveyStamp, Seed=seed, Seat=owner, DepositRows=depositRows, Region=inLane.Region,
                    Node=node, ShoalX=ore.X, ShoalY=ore.Y, DockX=inLane.X, DockY=inLane.Y, inLane.Heading,
                    InLane=inApproach, Open=open, Covered=covered, probe.Service, probe.Apron,
                    ApronLimit=RidgeCoast.BankHeight, probe.Work, probe.Fits, probe.Launch });
            }

            var bare=deposits.WithDisclosedDeposits(default);
            Require(bare.Coast.TryDock(906500,-1305758,out var outside,heading:331),
                "Changed compact legal frontage");
            bool servesShoal=false;
            for(int id=deposits.DrySites;id<deposits.SiteTotal;id++)
            {
                if(!deposits.Active(cfg,id)) continue;
                var source=deposits.Site(id);
                servesShoal|=RidgeFleet.InApproach(outside,source.X,source.Y);
            }
            var lawful=RidgeSiting.Site(bare,0,seat,Hull.Dock,outside.X,outside.Y,outside.Heading);
            var control=ProbeRegionalDock(bare,lawful,outside);
            Require(!servesShoal && control.Service && control.Work && control.Launch && control.Fits &&
                control.Apron<=RidgeCoast.BankHeight,"Compact valid frontage did not remain usable outside every active shoal lane");
            Scenario.ObserveOutcome("covered-region-valid-outside",new { Board=bare.Code, Survey=bare.SurveyStamp,
                Seed=seed, Seat=seat, DepositRows=depositRows, Region=outside.Region, DockX=outside.X, DockY=outside.Y,
                outside.Heading, InLane=servesShoal, control.Service, control.Apron, ApronLimit=RidgeCoast.BankHeight,
                control.Work, control.Fits, control.Launch });
        }

        private static (int Apron,bool Service,bool Work,bool Fits,bool Launch,RidgeMap Occupied)
            ProbeRegionalDock(RidgeMap field,RidgeSite dock,ShoreSite frontage)
        {
            Require(RidgeSiting.TryShore(field,dock,out var shore) && shore.X==frontage.X && shore.Y==frontage.Y &&
                shore.Heading==frontage.Heading,"Regional dock did not resolve to the surveyed lip");
            var size=field.Scale.Site(Hull.Dock);
            Require(field.FreePlacement && dock.LocalHalfX==size.HalfX && dock.LocalHalfY==size.HalfY &&
                field.SiteObstaclesClear(dock),"Regional control did not retain a clear dock footprint");
            var pier=shore.Pier;
            int apron=shore.Strip(-pier.DryLength,-1,pier.DockHalf).Grade(field).High;
            var occupied=field.WithSites(new[]{dock});
            return (apron,RidgeFleet.ServiceSlip(field,shore,dock),RidgeSiting.WorkFaces(field,dock).Any(),
                field.Fits(dock),RidgeFleet.CanLaunch(occupied,shore,dock.Seat),occupied);
        }

        // Stage the supported dock and one parked hull. Both launches are
        // ordinary paid orders from the same retained world. Only one crew
        // sails out to acquire a lawful survey before returning to the same stop.
        private static void ShortHaulHiddenDeparture()
        {
            var (game,inputs)=Scenario.Situation.Load<CoveredShortLaneInputs>(
                "coast-covered-shoal",startGameplay:false);
            int seat=inputs.Seat;
            if(!game.AllActiveSeatsReady) CommitRoster(game);
            var (port,_,node)=ShortSlip(game,seat,inputs.Worker);
            var ore=game.CheckpointTerrain.Site(node);
            var stops=RidgeFleet.ExitOptions(port).Take(2).ToArray();
            var right=stops[0];
            var left=stops[1];
            int separation=port.Marine.Separation;
            bool BlocksSource((int X,int Y) p)=>RidgeFleet.Obstructs(p.X,p.Y,port.Exit.X,port.Exit.Y,
                ore.X,ore.Y,separation);
            Require(!BlocksSource(right) && BlocksSource(left),"Missing the opposed parking controls");
            int dock=game.StageEstuaryDock(seat,port);
            int scout=game.StageEstuary(seat,Hull.Cutter,right);
            Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Until(game,game.Config.WorksSeat+Duel.Rate,()=>game.View(seat).HomeWorks.Online,
                "The departure control did not commission its home works");
            var cut=game.Recording!.Capture().Window(game.Tick,game.Tick);

            void Check(bool surveyed)
            {
                var branch=Scenario.Fork(cut,cut.EndTick);
                Require(!branch.View(seat).KnownSeam(node),"The undisclosed source was already known");
                if(surveyed)
                {
                    void Sail((int X,int Y) goal)
                    {
                        March(branch,seat,scout,goal);
                        Until(branch,Voyage(branch,seat,scout,goal),()=>At(Actor(branch,seat,scout),goal),
                            "The lawful survey voyage did not reach its exact destination");
                    }
                    Sail((ore.X,ore.Y));
                    var reading=branch.View(seat);
                    Require(reading.Observed(node) && reading.Remaining[node]>0,"The Cutter did not survey the active source");
                    Sail(right);
                }
                var before=branch.View(seat);
                Require(before.KnownSeam(node)==surveyed && !before.Observed(node) &&
                    before.Layout.TrySite(node,out _)==surveyed &&
                    At(Actor(branch,seat,scout),right) && !Actor(branch,seat,dock).HasRally,
                    "The paired departure lost its matching parking or seat-specific survey");
                int price=branch.Config.Price(Hull.Ferry);
                Order(branch,seat,Maneuver.Train,dock,(int)Hull.Ferry);
                int debit=before.Stock-branch.View(seat).Stock;
                Require(debit==price && Actor(branch,seat,dock).Jobs.Single().Kind==Hull.Ferry,"Missing the ordinary paid Ferry ticket");
                Until(branch,branch.Config.Duration(Hull.Ferry)+Duel.Rate,
                    ()=>Actor(branch,seat,dock).Queued==0,"The paired paid departure did not launch");
                var ferry=Own(branch,seat,Hull.Ferry);
                var stop=(X:ferry.TargetX,Y:ferry.TargetY);
                Require(At(ferry,port.Berth) && stop!=port.Exit &&
                    !RidgeFleet.InApproach(port,stop.X,stop.Y) &&
                    (surveyed ? !BlocksSource(stop) : stop==left && BlocksSource(stop)) &&
                    branch.View(seat).KnownSeam(node)==surveyed,
                    $"Automatic departure crossed the survey boundary: surveyed={surveyed}, stop={stop}");
                Scenario.ObserveOutcome(surveyed ? "disclosed-paid-departure" : "hidden-paid-departure",new { Board=before.Layout.Code, Survey=before.Layout.SurveyStamp, Seat=before.Seat,
                    Node=node, Dock=dock, Ferry=ferry.Id, StockDebit=debit,
                    KnownBefore=before.KnownSeam(node), KnownAfter=branch.View(seat).KnownSeam(node),
                    BlocksSource=BlocksSource(stop), UsesNormalStop=stop==left, StopX=stop.X, StopY=stop.Y });
            }

            Check(surveyed:false);
            Check(surveyed:true);
            Console.WriteLine("PASS paid Ferry used normal hidden parking and spared the same shore's disclosed harvesting approach");
        }

        // Seek a real short trip on the current survey. Deploy one worker
        // and order this slip normally. The opening below separately tests
        // autonomous site selection and both players' investments.
        private static (ShoreSite Pier,(int X,int Y) Stand,int Node) FoundingSlip(DuelView v,int worker,RidgeMap occupied)
        {
            var map=v.Layout;
            // Only the fixture uses the host's installed bed to stage this
            // launch. The controller receives the ordinary occupied report.
            int seat=v.Seat;
            Require(occupied.SameSurvey(map) && occupied.HasPrivateDeposits,"Missing installed short-haul survey");
            for(int node=map.DrySites;node<map.SiteTotal;node++)
            {
                if(!map.WetNode(node) || !map.Active(v.Config,node)) continue;
                var ore=occupied.Site(node);
                // The departing boat can identify the bar from the mouth.
                // Verify the exact survey separately on its working leg.
                foreach(var p in map.Coast.Beaches(ore.X,ore.Y,true)
                    .Where(p=>RidgeFleet.InApproach(p,ore.X,ore.Y))
                    .OrderBy(p=>Battlefield.Length(ore.X-p.Berth.X,ore.Y-p.Berth.Y)))
                {
                    var site=RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading);
                    if(!map.Fits(site)) continue;
                    var field=occupied.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                    if(!ShortTrip(field,p,seat,node) ||
                        Battlefield.Length(ore.X-p.Exit.X,ore.Y-p.Exit.Y)>v.Config.Sight(Hull.Skimmer)) continue;
                    var rear=p.Service;
                    if(!map.Visible(rear.X,rear.Y,p.X,p.Y) ||
                        map.SupportsTravel(Hull.Worker,rear.X,rear.Y,rear.X,rear.Y)) continue;
                    foreach(var stand in RidgeSiting.WorkFaces(map,site))
                        if(RidgeHomestead.CanPlaceCrew(v,worker,stand.X,stand.Y)) return (p,stand,node);
                }
            }
            throw new InvalidOperationException($"{map.Code}: no legal short trip with an open waiting station");
        }

        // Fresh Watch decisions after the player's dock order. The rejected
        // submission is a read-only control on the same recorded traffic.
        private static void ShortHaul()
        {
            var cfg=RidgeConfig.Standard;
            var (d,inputs)=Scenario.Situation.Load<CoveredShortLaneInputs>(
                "coast-covered-shoal",startGameplay:false);
            const int draw=116658273;
            var opening=d.View(inputs.Seat);
            var map=opening.Layout;
            Require(d.SourceSeed==draw,"Missing original short-haul recording seed");
            Require(RidgeMap.TryRollBoard(draw,true,cfg.CoverCount,null,out var survey) &&
                survey.SourceSeed==draw && survey.SameSurvey(RidgeMap.Generate(draw,true,cfg.CoverCount)) &&
                map.SameSurvey(survey),"Changed short-haul survey");
            int seat=inputs.Seat,worker=inputs.Worker;
            var (port,service,shoal)=FoundingSlip(opening,worker,d.CheckpointTerrain);
            // A real cliff can close the centre and every quarter-width
            // approach while a worker-sized shelf remains open. Never
            // turn apparent visibility into permission to climb a face.
            var ground=opening.Layout;
            var lot=RidgeSiting.Site(ground,0,seat,Hull.Dock,port.X,port.Y,port.Heading);
            var rear=port.Service;
            bool rearPlacable=RidgeHomestead.CanPlaceCrew(opening,worker,rear.X,rear.Y);
            Require(ground.Visible(rear.X,rear.Y,port.X,port.Y) &&
                !ground.SupportsTravel(Hull.Worker,rear.X,rear.Y,rear.X,rear.Y) &&
                !rearPlacable &&
                !RidgeSiting.WorkFaces(ground,lot).Contains(rear),
                $"{map.Code}: lost the obstructed work face");
            Require(!ground.Coast.Wet(service.X,service.Y) &&
                ground.SupportsTravel(Hull.Worker,service.X,service.Y,service.X,service.Y) &&
                !Duel.BlocksFoundation(lot,opening.Own,Hull.Worker,service.X,service.Y,0) &&
                lot.Distance(service.X,service.Y)<=port.Pier.ServiceDistance-port.Pier.DryLength+1,
                $"{map.Code}: unsupported or remote work face {service}");
            PlaceBridgeCrew(d,seat,worker,service.X,service.Y);
            Require(At(Actor(d,seat,worker),service),"The assigned crew did not occupy its legal side face");
            var assigned=Actor(d,seat,worker);
            Scenario.ObserveOutcome("ordinary-side-face",new { Board=map.Code, Survey=map.SurveyStamp, Seat=opening.Seat,
                District=opening.HomePad, Worker=assigned.Id, Shoal=shoal, RearPlacable=rearPlacable,
                RearX=rear.X, RearY=rear.Y, X=assigned.X, Y=assigned.Y, FaceX=service.X, FaceY=service.Y });
            Console.WriteLine($"PASS {map.Code}: district {opening.HomePad} ordinary founding refused the cliff centre and accepted the side face {service}");
            d.WatchTick();
            PaidShortHaul(d,seat,worker,port,shoal,staged:false);
        }

        // Isolate the paid cycle if no starting district can use a natural
        // cliff-side face. This cannot satisfy the ordinary founding case.
        private static void ShortHaulStaged()
        {
            var (d,inputs)=Scenario.Situation.Load<CoveredShortLaneInputs>(
                "coast-covered-shoal",startGameplay:false);
            int seat=inputs.Seat,worker=inputs.Worker;
            var (port,service,shoal)=ShortSlip(d,seat,worker);
            var start=d.View(seat);
            var before=Actor(d,seat,worker);
            Require(!start.Layout.InHomeland(start.HomePad,service.X,service.Y) &&
                !RidgeHomestead.CanPlaceCrew(start,worker,service.X,service.Y),
                "Missing detached side shelf for the staged placement control");
            bool found=d.Apply(seat,new Directive(Maneuver.FoundHome,worker,service.X,service.Y,flags:OrderFlags.Exact));
            var afterFound=Actor(d,seat,worker);
            Require(!found && At(afterFound,(before.X,before.Y)),
                "FoundHome must not silently deploy a worker on the detached side shelf");
            d.WatchTick();
            d.StageReach(worker,service);
            var staged=Actor(d,seat,worker);
            Scenario.ObserveOutcome("staged-side-face",new { Board=start.Layout.Code,
                Survey=start.Layout.SurveyStamp, Seat=start.Seat, Worker=staged.Id, Shoal=shoal,
                Found=found, BeforeX=before.X, BeforeY=before.Y, AfterFoundX=afterFound.X,
                AfterFoundY=afterFound.Y, X=staged.X, Y=staged.Y, FaceX=service.X, FaceY=service.Y });
            PaidShortHaul(d,seat,worker,port,shoal,staged:true);
        }

        private static void PaidShortHaul(Duel d,int seat,int worker,ShoreSite port,int shoal,bool staged)
        {
            var cfg=d.Config;
            var ready=d.View(seat);
            var map=ready.Layout;
            Require(RidgeSiting.Probe(ready,worker,Hull.Dock,port.X,port.Y,port.Heading).Length==0,
                "The worker could not order the short-haul dock");
            Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,worker,port.X,port.Y,port.Heading));
            var builder=Actor(d,seat,worker);
            Require(builder.State==Work.Build && builder.PaidAlloy==cfg.Price(Hull.Dock) &&
                d.View(seat).Stock==ready.Stock-cfg.Price(Hull.Dock),
                "The worker did not pay for the exact dock");
            int held=0,boat=0,source=-1,credit=0;
            Job ticket=default;
            (int X,int Y) departure=default;
            bool sawCommission=false,resumed=false,diverting=false,returning=false;
            var diversions=new HashSet<int>();
            var commissioned=new Dictionary<int,int>();
            int dock=0;
            void ObserveShip(RidgeOrderResult receipt)
            {
                if(receipt.Unit==dock && receipt.Seat==seat && receipt.Ticket>0 &&
                    receipt.Stage==RidgeOrderStage.Completed)
                    Require(commissioned.TryAdd(receipt.Ticket,receipt.Actor),"Paid ticket commissioned twice");
            }
            // Use the original nine-minute recording as the upper bound.
            while(d.Winner<0 && d.Tick<9*60*Duel.Rate)
            {
                d.WatchTick();
                if(!cfg.PlanDue(d.Tick)) continue;
                var v=d.View(seat);
                var pier=v.Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==Hull.Dock && c.BuildTicks==0 &&
                    (c.X,c.Y,c.Heading)==(port.X,port.Y,port.Heading));
                var skimmer=v.Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==Hull.Skimmer);
                if(pier==null || skimmer==null) continue;
                if(held==0)
                {
                    if(pier.State!=Work.Blocked) continue;
                    // A collector already extracting or carrying ore must
                    // finish its paid trip before an automatic diversion.
                    if(skimmer.WorkTicks>0 || skimmer.Cargo>0 || skimmer.State==Work.Return) continue;
                    held=d.Tick; boat=skimmer.Id; source=skimmer.NodeId; credit=skimmer.Crew.Credits;
                    ticket=pier.Jobs.Single();
                    dock=pier.Id;
                    d.OrderChanged+=ObserveShip;
                    Require(ticket.Kind==Hull.Cutter && ticket.Alloy==cfg.Price(ticket.Kind) &&
                        credit>0 && skimmer.State==Work.Gather && skimmer.Cargo==0 &&
                        source==shoal && v.SurveyTick(source)>=0 && RidgeFleet.InApproach(port,skimmer.X,skimmer.Y),
                        $"{map.Code}: expected paid cutter and credited skimmer in lane at {shoal}, "+
                        $"got {ticket.Kind}, {skimmer.State} at {source}, visibility={v.Observed(source)}, "+
                        $"credit={credit}, tick={held}");
                    int attempts=0;
                    Directive yieldOrder=default;
                    Duel.TrialOpponent()(v,(owner,order)=>
                    {
                        if(order.Unit==boat && order.Action==Maneuver.March) { attempts++; yieldOrder=order; }
                        return false;
                    });
                    Require(attempts==1 && Actor(d,seat,boat).NodeId==source && Actor(d,seat,pier.Id).Jobs.Single().Equals(ticket),
                        $"Refused yield lost work or repeated {attempts} proposals");
                    StationConflict(v,skimmer,port,yieldOrder);
                    departure=(yieldOrder.X,yieldOrder.Y);
                    // Unlike the full seat report above, actual controller
                    // inputs are compact. Exercise both submission paths.
                    // Seek the held instant once. Each intent probe
                    // restores the same verified knowledge and input cut.
                    var cut=(d.Recording??Scenario.Record(d)).Capture().Window(held,held);
                    IdleCollector(cut,seat,boat,pier);
                    var stopped=Scenario.Fork(cut,held);
                    Order(stopped,seat,Maneuver.Stop,boat);
                    stopped.ThinkControllers();
                    Require(stopped.Participants[seat].Controller==RidgeController.Human &&
                        Actor(stopped,seat,boat).State==Work.Idle,"A player stop triggered automatic departure");
                    // A dated survey can sustain the existing trip. A fresh
                    // claim needs another close look, even within sight.
                    Require(!v.Observed(source) && v.SurveyTick(source)<held &&
                        !stopped.Apply(seat,new Directive(Maneuver.Gather,boat,source)) &&
                        !stopped.Apply(seat,new Directive(Maneuver.Gather,boat,source,flags:OrderFlags.Append)),
                        "Expected a dated shoal reading with no new claim");
                    var approach=Scenario.Fork(cut,held);
                    int travel=OrderedTravelTicks(approach,seat,boat,(v.Layout.Site(source).X,v.Layout.Site(source).Y));
                    Until(approach,travel+cfg.ThinkTicks,()=>approach.View(seat).Observed(source),
                        "Credited skimmer failed to survey its bar again");
                    int seen=approach.Tick;
                    Require(Actor(approach,seat,pier.Id).State==Work.Blocked &&
                        Actor(approach,seat,boat).State==Work.Gather,"Lost the working slip before fresh survey");
                    var observed=approach.Recording!.Capture().Window(seen,seen);
                    foreach(var policy in new[]{OrderFlags.Direct,OrderFlags.Cautious})
                    {
                        var directed=Scenario.Fork(observed,seen);
                        Scenario.Order(directed,seat,new Directive(Maneuver.Gather,boat,source,flags:policy));
                        directed.Think(seat);
                        var protectedJob=Actor(directed,seat,boat);
                        Require(protectedJob.State==Work.Gather && protectedJob.NodeId==source && protectedJob.Flags==policy,
                            $"Diverted a {policy} gather");
                    }
                    foreach(bool batch in new[]{false,true})
                    foreach(bool append in new[]{false,true})
                    {
                        var fork=Scenario.Fork(observed,seen);
                        var flags=append ? OrderFlags.Append : OrderFlags.Direct|OrderFlags.Exact;
                        Scenario.Order(fork,seat,new Directive(Maneuver.March,boat,yieldOrder.X,yieldOrder.Y,flags:flags));
                        if(append) Scenario.Order(fork,seat,new Directive(Maneuver.Gather,boat,source,flags:flags));
                        fork.CheckControllerInputs();
                        var before=Actor(fork,seat,boat);
                        if(batch) fork.ThinkControllers(watch:true); else fork.Think(seat);
                        var after=Actor(fork,seat,boat);
                        Require(before.Orders.Length==(append ? 2 : 0) && after.Orders.SequenceEqual(before.Orders) &&
                            after.State==before.State && after.Flags==before.Flags &&
                            after.TargetX==before.TargetX && after.TargetY==before.TargetY,
                            $"Collector intent overwritten, batch={batch} append={append}");
                    }
                    continue;
                }
                Require(boat==skimmer.Id,"The working collector was replaced");
                bool launched=commissioned.TryGetValue(ticket.Id,out int cutter);
                if(!launched) Require(pier.Jobs.Single().Equals(ticket),"Waiting ticket was lost or replaced");
                else if(!sawCommission)
                {
                    credit=skimmer.Crew.Credits;
                    sawCommission=true;
                }
                if(skimmer.State==Work.Move)
                {
                    var target=(skimmer.TargetX,skimmer.TargetY);
                    var ore=v.Layout.Site(source);
                    if(!staged)
                    {
                        // The founding case allows a single diversion, then
                        // the collector may return to the same surveyed bed.
                        if(launched && diversions.Contains(ticket.Id) && v.KnownSeam(source) &&
                            target==(ore.X,ore.Y)) returning=true;
                        Require(!resumed && target==(returning ? (ore.X,ore.Y) : departure),
                            $"Repeated collector diversion at {d.Tick} to {target}");
                    }
                    if(target==departure && !diverting)
                    {
                        var blocked=pier.Jobs.FirstOrDefault();
                        // Consecutive paid ships may each need the lane.
                        // Require their own blocked ticket and actual
                        // commissioning of the previous ship before yielding.
                        Require(pier.State==Work.Blocked && blocked.Id>0 &&
                            (blocked.Id==ticket.Id || staged && launched && blocked.Kind==Hull.Ferry) &&
                            blocked.Alloy==cfg.Price(blocked.Kind) &&
                            diversions.All(commissioned.ContainsKey) && diversions.Add(blocked.Id),
                            $"Collector diverted again without a distinct blocked paid ticket at {d.Tick}");
                        diverting=true;
                    }
                    else if(target==(ore.X,ore.Y))
                    {
                        Require(launched && diversions.Contains(ticket.Id) && v.KnownSeam(source),
                            "Collector returned before the paid Cutter cleared the lane");
                        diverting=false;
                    }
                    else Require(target==departure && diverting,
                        $"Unexpected collector diversion to {target} at {d.Tick}");
                }
                else diverting=false;
                if(launched && skimmer.State==Work.Gather && skimmer.NodeId==source) resumed=true;
                if(resumed && skimmer.Crew.Credits>credit)
                {
                    Require(launched && diversions.Contains(ticket.Id) && diversions.All(commissioned.ContainsKey) &&
                        v.SurveyTick(source)>held && v.Units.Count(c=>c.Seat==seat && c.Kind==ticket.Kind)==1 &&
                        Actor(d,seat,cutter).Kind==ticket.Kind &&
                        pier.Jobs.All(j=>j.Id!=ticket.Id),"Paid ship did not launch once");
                    d.OrderChanged-=ObserveShip;
                    Scenario.ObserveOutcome("short-haul-delivery",new { Board=map.Code, Survey=map.SurveyStamp, Seat=v.Seat,
                        Worker=worker, Shoal=source, Ticket=ticket.Id, Held=held, Collector=skimmer.Id,
                        Delivered=d.Tick, CreditBefore=credit, CreditAfter=skimmer.Crew.Credits,
                        SurveyTick=v.SurveyTick(source), Diversions=diversions.Count, Staged=staged });
                    Console.WriteLine($"PASS {(staged ? "staged " : "")}short haul {map.Code} shoal {shoal} ticket {ticket.Id} held={held} collector={boat} delivered={d.Tick}");
                    return;
                }
            }
            d.OrderChanged-=ObserveShip;
            throw Scenario.Timeout(d,$"Short haul t={d.Tick} held={held} launched={commissioned.ContainsKey(ticket.Id)} resumed={resumed}");
        }

        // The northern basin width is not the sailing distance to a flank
        // shoal. Freeze the budget at launch. Use only the public chart and
        // the actor's automatic departure, never a hidden stock or a later
        // destination, retry or delivery time. Count each turn separately.
        private static int FirstSeaCycle(DuelView v,ShoreSite dock,Contact boat)
        {
            var map=v.Layout;
            int speed=v.Config.Speed(Hull.Skimmer,v.Own);
            int Travel((int X,int Y) a,(int X,int Y) b)
            {
                var route=RidgeFleet.Route(map,a.X,a.Y,b.X,b.Y,v.Seat);
                if(route==null) return -1;
                int ticks=0;
                foreach(var q in route)
                {
                    double x=q.X-a.X,y=q.Y-a.Y;
                    ticks+=(int)Math.Ceiling(Math.Sqrt(x*x+y*y)*Duel.Rate/speed);
                    a=q;
                }
                Require(a==b,$"{map.Code}: incomplete skimmer route to {b}");
                return ticks;
            }

            // The opening also buys a cutter and a ferry. Each can hold
            // the one shared slip from the berth until one full hull
            // spacing beyond the mouth. Budget one departure each.
            int clearance=dock.Pier.ExitDistance-dock.Pier.BerthDistance+dock.Marine.Separation;
            int Leave(Hull kind)=>(int)Math.Ceiling((double)clearance*Duel.Rate/v.Config.Speed(kind,v.Own));
            int traffic=Leave(Hull.Cutter)+Leave(Hull.Ferry);
            var station=(X:boat.TargetX,Y:boat.TargetY);
            int launch=Travel(dock.Berth,station);
            Require(launch>=0 && (station==dock.Exit || RidgeFleet.ExitOptions(dock).Contains(station)),
                $"{map.Code}: invalid automatic departure {station}");
            var shoals=Duel.CoastalGoals(v)
                .Where(p=>map.WetNode(p.Id) && map.Active(v.Config,p.Id))
                .OrderBy(p=>Battlefield.Length(p.X-station.X,p.Y-station.Y));
            foreach(var p in shoals)
            {
                int outward=Travel(station,(p.X,p.Y));
                if(outward<0) continue;
                int back=Travel((p.X,p.Y),dock.Berth);
                if(back<0) continue;
                // One decision after clearing the slip, another when the
                // survey reveals the deposit. No extra budget for stalling.
                return launch+outward+v.Config.SkimmerTicks+back+2*v.Config.ThinkTicks+traffic;
            }
            throw new InvalidOperationException($"{map.Code}: no round trip from {dock.Berth}");
        }

        // The closest guard may be across open water. Stage one real
        // patrol on an isolated shelf and a waiting ferry at a mainland
        // ramp. The other guards use their actual occupied starting ground.
        private static void AlternateFerryPickup()
        {
            const int seat=0;
            var cfg=RidgeConfig.Standard;
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,
                RidgeMap.Generate(1228173954,false,cfg.CoverCount));
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            game.Step();
            var v=game.View(seat);
            var map=v.Layout;
            int pad=v.HomePad;
            var guards=v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ToArray();
            var lead=guards[1];
            var homeGuards=guards.Where(c=>c.Id!=lead.Id && map.InHomeland(pad,c.X,c.Y)).ToArray();
            Require(homeGuards.Length>=2,$"{map.Code}: missing two home patrols for the retry");
            var closed=map.WithPassages(map.OpenMask.Except(map.PublicMask));
            bool SurvivesDeckLoss(Contact rider,IEnumerable<(int X,int Y)> route)
            {
                var from=(rider.X,rider.Y);
                foreach(var to in route)
                {
                    if(!RidgeConvoy.Clear(closed,rider.Kind,from.X,from.Y,to.X,to.Y)) return false;
                    from=to;
                }
                return true;
            }
            int wall=map.Scale.Wall(Hull.Patrol)+1;
            var islands=map.Coast.Islands.ToArray()
                .Where(a=>a.R-a.L>=2*wall && a.B-a.T>=2*wall)
                .ToArray();
            // Project from the islands as well as the opening. The nearest
            // usable ramp and the nearest fitting island stand may both
            // fall between the survey's regularly sampled positions.
            var ramps=map.Coast.Beaches(lead.X,lead.Y,false)
                .Concat(islands.SelectMany(a=>map.Coast.Beaches((a.L+a.R)/2,(a.T+a.B)/2,false)))
                .DistinctBy(p=>(p.X,p.Y,p.Region));
            foreach(var p in ramps
                .OrderBy(p=>Battlefield.Length(lead.X-p.Landing.X,lead.Y-p.Landing.Y)))
            {
                var wet=p.LandingBerth;
                var lip=p.Landing;
                if(map.Coast.Island(lip.X,lip.Y) || !RidgeFleet.TryLanding(map,p.X,p.Y,out _) ||
                    !RidgeFleet.TryRamp(map,wet.X,wet.Y,out var rampSite) || rampSite.Landing!=lip ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,lip.X,lip.Y)) continue;
                double Range(int x,int y)=>Battlefield.Length(x-wet.X,y-wet.Y);
                double closest=guards.Where(c=>c.Id!=lead.Id).Min(c=>Range(c.X,c.Y));
                var island=(from a in islands
                    let x=Math.Clamp(wet.X,a.L+wall,a.R-wall)
                    let y=Math.Clamp(wet.Y,a.T+wall,a.B-wall)
                    let midX=(a.L+a.R)/2
                    let midY=(a.T+a.B)/2
                    from q in new[] { (X:x,Y:y),(X:midX,Y:y),(X:x,Y:midY),(X:midX,Y:midY) }
                    where Range(q.X,q.Y)<closest && !map.InHomeland(pad,q.X,q.Y) &&
                        map.Coast.Disconnected(q.X,q.Y,lip.X,lip.Y) &&
                        RidgeConvoy.Fits(map,Hull.Patrol,q.X,q.Y) && game.OpenForStage(lead.Id,q.X,q.Y)
                    select ((int X,int Y)?)q).FirstOrDefault();
                if(island is not { } isolated) continue;
                // The closest eligible Patrol makes the real walk. The
                // simulated refusal only needs a second route on the
                // reported chart, as checked by the independent retry.
                var preferred=homeGuards.OrderBy(c=>Range(c.X,c.Y)).First();
                if(Duel.FieldRoute(preferred.X,preferred.Y,lip.X,lip.Y,map,preferred.Kind)==null) continue;
                int step=map.Scale.Gap(Hull.Patrol,Hull.Patrol)/2;
                var near=(from offset in new[] { (In:step,Across:0),(In:step,Across:step),
                        (In:step,Across:-step),(In:0,Across:step),(In:0,Across:-step) }
                    let q=p.At(-p.Step-offset.In,offset.Across)
                    where q!=lip && game.OpenForStage(preferred.Id,q.X,q.Y) &&
                        RidgeConvoy.Clear(closed,Hull.Patrol,q.X,q.Y,lip.X,lip.Y)
                    select ((int X,int Y)?)q).FirstOrDefault();
                if(near is not { } pickup) continue;
                Console.WriteLine($"Ferry {map.Code} {seat} ramp={lip} island={island} rejected={lead.Id}");
                Require(Duel.FieldRoute(isolated.X,isolated.Y,lip.X,lip.Y,map,Hull.Patrol)==null,
                    "Isolated patrol has a route to the boarding lip");
                game.StageReach(lead.Id,isolated);
                int ship=game.StageEstuary(seat,Hull.Ferry,wet);
                int Board(Duel match)
                {
                    // An isolated guard is no longer an eligible home guard.
                    // A direct order must also fail on the actual route.
                    Require(!match.Apply(seat,new Directive(Maneuver.Shelter,lead.Id,ship)),
                        "Detached patrol boarded across open water");
                    // Exercise the bounded retry independently. Refuse the
                    // nearest eligible offer and require a distinct, reachable
                    // substitute on the same report before normal embarkation.
                    int first=0,next=0;
                    Duel.PlanHarbour(match.View(seat),false,(owner,o)=>
                    {
                        Require(owner==seat && o.Action==Maneuver.Shelter && o.X==ship &&
                            o.Unit!=lead.Id && next==0,"Ineligible or repeated boarding proposal");
                        if(first==0) { first=o.Unit;return false; }
                        var candidate=Actor(match,seat,o.Unit);
                        Require(o.Unit!=first && Duel.FieldRoute(candidate.X,candidate.Y,lip.X,lip.Y,
                            match.View(seat).Layout,candidate.Kind)!=null,"No reachable second patrol");
                        next=o.Unit;
                        return true;
                    });
                    Require(first!=0 && next!=0,"Nearest refusal abandoned the boarding attempt");
                    int refused=0,rider=0;
                    Duel.PlanHarbour(match.View(seat),false,(owner,o)=>
                    {
                        Require(owner==seat && o.Action==Maneuver.Shelter && o.X==ship && rider==0,
                            "Ferry abandoned a reachable patrol");
                        if(match.Apply(owner,o)) { rider=o.Unit; return true; }
                        Require(o.Unit==lead.Id,"Unexpected ramp refusal");
                        refused++;
                        return false;
                    });
                    Require(refused==0 && rider==first && rider!=lead.Id &&
                        Actor(match,seat,rider).BoardingId==ship,"Failed to reserve a reachable patrol");
                    return rider;
                }
                // The real decks differ. Orders, route and private report must agree.
                var intact=Scenario.Fork(game.Recording!.Capture(),game.Tick);
                game.CutPublicSpans();
                Require(!map.PublicMask.IsEmpty && game.PhysicalSpanMask.IsEmpty && intact.PhysicalSpanMask==map.PublicMask,
                    "Missing real bridge contrast for the ferry");
                int passenger=Board(game);
                Require(passenger==preferred.Id,"The ferry chose a different rider than the verified walk");
                int intactPassenger=Board(intact);
                bool sameWalk=game.OrderedNorth(passenger).SequenceEqual(intact.OrderedNorth(passenger));
                bool sameReport=SeatPacket(game.View(seat)).SequenceEqual(SeatPacket(intact.View(seat)));
                Require(intactPassenger==passenger && game.View(seat).Layout.OpenMask==map.PublicMask &&
                    sameWalk && sameReport,"Hidden deck loss disclosed by embarkation");
                Scenario.ObserveOutcome("hidden-loss-matching-orders",new { Board=map.Code, Survey=map.SurveyStamp, Seat=seat, Ferry=ship,
                    Passenger=passenger, IntactPassenger=intactPassenger, SameWalk=sameWalk, SameReport=sameReport,
                    CutClosed=game.PhysicalSpanMask.IsEmpty, IntactClosed=intact.PhysicalSpanMask.IsEmpty });
                bool Finish(Duel match,bool allowsHold)
                {
                    var start=Actor(match,seat,passenger);
                    int travel=OrderedTravelTicks(match,seat,passenger,lip);
                    int ramp=RidgeGangway.OpenTicks+Duel.Rate+
                        (int)Math.Ceiling((double)RidgeGangway.Length(v.Own,0,map.Scale)*Duel.Rate/start.Speed);
                    int grace=match.OrderedNorth(passenger).Length+cfg.ThinkTicks+ramp;
                    int arrival=match.Tick+travel;
                    bool aboard=false;
                    Until(match,travel+grace,()=>
                    {
                        if(match.Tick<arrival && match.Tick%Duel.Rate!=0) return false;
                        var poll=new Duel.ScenarioPoll(match,seat);
                        if(poll.Actor(passenger) is not { } crew)
                            return aboard=poll.View.Residents.Any(g=>g.Id==passenger && g.Host==ship && g.Ramp==0);
                        if(crew.BoardingId==ship) return false;
                        Require(allowsHold && crew.State==Work.Idle && crew.RouteHeld &&
                            crew.Standby==Standby.Unsafe && !At(crew,(start.X,start.Y)) && !At(crew,lip),
                            $"Unexpected boarding interruption at {match.Tick} {crew.State}/{crew.Standby} ({crew.X},{crew.Y})");
                        return true;
                    },"Alternate patrol missed its ferry");
                    Require(!match.View(1-seat).Residents.Any(c=>c.Id==passenger),"Passenger manifest leaked");
                    return aboard;
                }
                bool usesCutDeck=!SurvivesDeckLoss(Actor(game,seat,passenger),game.OrderedNorth(passenger));
                var accepted=usesCutDeck ? game.Recording!.Capture() : null;
                if(!Finish(game,usesCutDeck))
                {
                    // Keep the full opening: the real hidden loss stopped the
                    // march. Verify the same claim in a separate restored
                    // cut from a dry approach to this exact ramp.
                    var held=Actor(game,seat,passenger);
                    Scenario.ObserveOutcome("hidden-loss-held",new { Board=map.Code, Survey=map.SurveyStamp, Seat=seat, Ferry=ship,
                        Passenger=held.Id, Tick=game.Tick, RouteHeld=held.RouteHeld });
                    Console.WriteLine($"PASS {map.Code} boarding patrol {passenger} held after reaching the hidden loss at {game.Tick}");
                    var local=Scenario.Fork(accepted!,accepted!.EndTick);
                    Require(local.PhysicalSpanMask.IsEmpty && Actor(local,seat,passenger).BoardingId==ship &&
                        At(Actor(local,seat,ship),wet),"Wrong restored ferry or passage state");
                    local.StageReach(passenger,pickup);
                    int issued=0;
                    Duel.PlanHarbour(local.View(seat),false,(owner,o)=>
                    {
                        Require(owner==seat && o.Action==Maneuver.Shelter && o.Unit==passenger &&
                            o.X==ship && issued==0,"Planner did not choose the original patrol and ferry at the local pickup");
                        if(!local.Apply(owner,o)) return false;
                        issued++;
                        return true;
                    });
                    var ready=Actor(local,seat,passenger);
                    Require(issued==1 && At(ready,pickup) && ready.BoardingId==ship &&
                        ready.Standby==Standby.Ready && local.OrderedNorth(passenger).Length>0 &&
                        SurvivesDeckLoss(ready,local.OrderedNorth(passenger)),"No valid local boarding walk or reservation");
                    Require(Finish(local,false),"Restored local patrol did not board");
                    var resident=local.View(seat).Residents.Single(g=>g.Id==passenger && g.Host==ship && g.Ramp==0);
                    Scenario.ObserveOutcome("restored-local-boarding",new { Board=local.View(seat).Layout.Code, Survey=local.View(seat).Layout.SurveyStamp,
                        Seat=seat, Passenger=resident.Id, Ferry=resident.Host, Tick=local.Tick,
                        RestoreTick=accepted!.EndTick, CutClosed=local.PhysicalSpanMask.IsEmpty });
                    Console.WriteLine($"PASS alternate patrol {passenger} boarded ferry {ship} from a restored local approach at {local.Tick}");
                }
                else
                {
                    var resident=game.View(seat).Residents.Single(g=>g.Id==passenger && g.Host==ship && g.Ramp==0);
                    Scenario.ObserveOutcome("uninterrupted-boarding",new { Board=game.View(seat).Layout.Code, Survey=game.View(seat).Layout.SurveyStamp,
                        Seat=seat, Passenger=resident.Id, Ferry=resident.Host, Tick=game.Tick });
                    Console.WriteLine($"PASS alternate patrol {passenger} boarded at {game.Tick}, intact and hidden loss agree");
                }
                return;
            }
            throw new InvalidOperationException(
                $"{map.Code}: no ramp with a closer isolated patrol, an opening route and a clear local pickup ({islands.Length} island sites)");
        }

        // Occupied 68231W. The second crew exhausted its search at five
        // faces behind standing woodland and five on the rich survey
        // where the inland relief origin misses a barrier by half a cell.
        // Remove only the cuttable obstacles on a separate chart. Losing a
        // proof of closure does not by itself prove a route or a paid cut.
        private static void CheckWoodedShelf(RidgeConfig cfg)
        {
            CheckShelf(cfg,rich:false,node:42);
            CheckShelf(cfg,rich:true,node:33);
        }

        private static void CheckShelf(RidgeConfig cfg,bool rich,int node)
        {
            var survey=Scenario.Situation.Proposals(RidgeMap.Generate(68231,false,expanded:false,rich:rich));
            var deployment=RidgeDeployment.CreatePair(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false),
                survey,cfg,0);
            var map=OccupiedPair(deployment);
            var worker=deployment.Home(1).Crew[1];
            Require(map.CoastNode(node) && !map.WetNode(node) && map.Active(cfg,node),"Missing dry coastal witness");
            var resolutions=new string[RidgeLayout.SlotCount];
            for(int slot=0;slot<RidgeLayout.SlotCount;slot++)
            {
                var face=map.PickupAt(node,slot);
                Require(RidgeConvoy.Fits(map,Hull.Worker,face.X,face.Y) &&
                    Battlefield.IsolatedApron(map,worker.X,worker.Y,face),$"Unresolved occupied woodland edge {node}/{slot}");
                var resolution=RidgeConvoy.PlanLeg(null,map,Hull.Worker,worker.X,worker.Y,face.X,face.Y).Resolution;
                Require(resolution==Battlefield.RouteResolution.Unreachable,$"Unresolved occupied woodland edge {node}/{slot}");
                resolutions[slot]=resolution.ToString();
            }
            var mid=map.PickupAt(node,RidgeLayout.SlotCount/2);
            var side=map.PickupAt(node,0);
            bool budgetProvedClosure=Battlefield.IsolatedApron(map,worker.X,worker.Y,mid,budget:1);
            bool localClear=RidgeConvoy.Clear(map,Hull.Worker,side.X,side.Y,mid.X,mid.Y);
            Require(!budgetProvedClosure && !Battlefield.IsolatedApron(map,side.X,side.Y,mid) &&
                localClear,"Refused a local loading row or an unfinished search");
            Scenario.ObserveOutcome(rich ? "rich-wooded-work-faces" : "wooded-work-faces",new { Board=map.Code, Survey=map.SurveyStamp, Seed=map.SourceSeed,
                Rich=rich, Node=node, Resolutions=resolutions, BudgetProvedClosure=budgetProvedClosure,
                LocalClear=localClear });
            // Only the first witness specifically depends on removable woodland.
            if(rich) return;
            ulong cuts=map.ClearedMask;
            for(int district=0;district<RidgeMap.Banks;district++)
            {
                for(int k=0;k<map.CoverCount;k++) cuts|=1UL<<(district*RidgeFeature.PerBank+k);
                for(int k=0;k<map.GroveCount;k++) cuts|=1UL<<RidgeFeature.Grove(district,k);
            }
            var cleared=map.WithClearings(cuts);
            bool clearedClosed=Battlefield.IsolatedApron(cleared,worker.X,worker.Y,mid);
            bool occupiedClosed=Battlefield.IsolatedApron(map,worker.X,worker.Y,mid);
            Require(!clearedClosed && occupiedClosed,"Closure leaked between occupied and cleared charts");
            Scenario.ObserveOutcome("woodland-removal-contrast",new { Board=map.Code, Survey=map.SurveyStamp, Node=node,
                ClearedClosed=clearedClosed, OccupiedClosed=occupiedClosed });
        }

        // Find a real detached work face with a legal diagonal approach on
        // the shelf. Running out of proof space must give the router a turn.
        private static void CheckApron(RidgeConfig cfg)
        {
            Require(RidgeMap.TryRollBoard(615,true,cfg.CoverCount,null,out var survey),"Missing coast survey");
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,survey:survey,
                deployments:survey.PairedDrawCount-1);
            var map=game.View(1).Layout;
            int openDecks=0;
            for(int i=0;i<map.SpanCount;i++)
            {
                if(!map.Open(i)) continue;
                var p=new RidgeMap.StraightPassage(map,i,map.Scale.Wall(Hull.Worker));
                int west=(int)Math.Round(p.West),east=(int)Math.Round(p.East);
                if(!RidgeConvoy.Clear(map,Hull.Worker,p.WestX,west,p.EastX,east)) continue;
                Require(!Battlefield.IsolatedApron(map,p.WestX,west,(p.EastX,east)),"Open deck ruled out");
                openDecks++;
            }
            Require(openDecks>0,"No crossing control");
            Scenario.ObserveOutcome("apron-open-decks",new { Board=map.Code, Survey=map.SurveyStamp, Seed=map.SourceSeed,
                Compact=map.Span==RidgeMap.CompactInset, OpenDecks=openDecks });

            // The compact draw has a traversable deck. Use the wide
            // survey to exercise a detached work face on an actual shore.
            Require(RidgeMap.TryRollBoard(615,false,cfg.CoverCount,null,out var wide),"Missing wide survey");
            var chart=Scenario.Situation.Proposals(wide);
            var shelf=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,survey:chart,
                deployments:chart.PairedDrawCount-1);
            var v=shelf.View(1);
            map=v.Layout;
            var hand=v.Units.First(c=>c.Seat==v.Seat && c.Kind==Hull.Worker);
            foreach(var p in map.Coast.Beaches(hand.X,hand.Y,true))
            {
                var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading);
                if(!map.Fits(lot) || !RidgeFleet.CanLaunch(map,p,v.Seat)) continue;
                foreach(var q in RidgeSiting.WorkFaces(map,lot))
                {
                    int x=q.X+RidgeMap.ReliefPitch,y=q.Y+RidgeMap.ReliefPitch;
                    if(!RidgeConvoy.Clear(map,Hull.Worker,x,y,q.X,q.Y) ||
                        !Battlefield.IsolatedApron(map,hand.X,hand.Y,q)) continue;
                    bool localClosed=Battlefield.IsolatedApron(map,x,y,q);
                    bool budgetProvedClosure=Battlefield.IsolatedApron(map,hand.X,hand.Y,q,budget:1);
                    bool inlandRoute=Duel.FieldRoute(hand.X,hand.Y,q.X,q.Y,map)!=null;
                    Require(!localClosed && !budgetProvedClosure && !inlandRoute,"Invalid detached shore proof");
                    Scenario.ObserveOutcome("apron-detached-approach",new { Board=map.Code, Survey=map.SurveyStamp, Seed=map.SourceSeed,
                        Seat=v.Seat, Compact=map.Span==RidgeMap.CompactInset, Worker=hand.Id,
                        LocalClosed=localClosed, BudgetProvedClosure=budgetProvedClosure, InlandRoute=inlandRoute });
                    return;
                }
            }
            throw new InvalidOperationException("No sealed beach with a local approach");
        }

        // A detached shelf can support a port even when no founding crew
        // can reach it. Stage only a worker already ashore. The bid, turns,
        // construction, payment and launch checks use the occupied match.
        private static void OffChartCoast(int seed,int seat,(int First,int Second)? mainland,bool compact=true)
        {
            var cfg=RidgeConfig.Standard;
            bool detached=!mainland.HasValue;
            var map=Scenario.Situation.Proposals(RidgeMap.Generate(seed,compact,cfg.CoverCount));
            Require(map.SourceSeed==seed && map.Span==(compact ? RidgeMap.CompactInset : 0),
                "Wrong off-chart survey or width");
            // The original compact off-chart case opened at draw zero.
            // Only the separate wide witness uses the final district pair.
            int draw=mainland is { } pads ? RidgeDeployment.PairedDraw(map,pads.First,pads.Second) :
                compact ? 0 : map.PairedDrawCount-1;
            Require(draw>=0,$"{map.Code}: missing mainland districts {mainland}");
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,deployments:draw);
            Scenario.Order(game,0,Ready);
            Scenario.Order(game,1,Ready);
            game.Step();
            var view=game.View(seat);
            if(mainland.HasValue)
                Require((game.View(0).HomePad,game.View(1).HomePad)==mainland.Value,
                    $"{map.Code}: occupied start differs from mainland draw {mainland}");
            Directive order;
            if(detached)
            {
                var shore=view.Layout;
                var hand=Own(game,seat,Hull.Worker);
                // Freeze the two surveyed approaches. Recheck their physical
                // separation and the local winding route on every invocation.
                var lip=compact ? (X:290206,Y:-1159017,Heading:3136) : (X:539000,Y:-1148999,Heading:3010);
                var at=compact ? (X:320172,Y:-1129431) : (X:566429,Y:-1123334);
                Require(shore.Coast.TryDock(lip.X,lip.Y,out var pier,heading:lip.Heading) &&
                    (pier.X,pier.Y,pier.Heading)==lip,$"{map.Code}: missing detached surveyed port");
                Require(Duel.OffChartDock(view,pier,0,out _),$"{map.Code}: detached bid reached from inland");
                var lot=RidgeSiting.Site(shore,0,seat,Hull.Dock,pier.X,pier.Y,pier.Heading);
                var faces=RidgeSiting.WorkFaces(shore,lot).ToArray();
                Require(game.OpenForStage(hand.Id,at.X,at.Y) && !shore.MainlandAccess(view.HomePad,at.X,at.Y) &&
                    faces.Length>0 && faces.All(q=>!RidgeConvoy.Clear(shore,Hull.Worker,at.X,at.Y,q.X,q.Y)) &&
                    faces.Any(q=>RidgeConvoy.PlanLeg(null,shore,Hull.Worker,at.X,at.Y,q.X,q.Y)
                        .Resolution==Battlefield.RouteResolution.Found),
                    $"{map.Code}: missing detached winding worker pose");
                game.StageReach(hand.Id,at);
                view=game.View(seat);
                Require(Duel.OffChartDock(view,pier,hand.Id,out order),$"{map.Code}: winding local approach refused");
            }
            else order=Duel.CoastalDecision(view) ??
                throw new InvalidOperationException($"{map.Code}: no occupied coastal offer for seat {seat}");
            int dock=CompleteCoastalOrder(game,seat,order,detached);
            var completed=Actor(game,seat,dock);
            Scenario.ObserveOutcome("off-chart-paid-dock",new { Board=map.Code, Survey=map.SurveyStamp, Seed=game.SourceSeed,
                Compact=map.Span==RidgeMap.CompactInset, Seat=view.Seat, Detached=detached, Dock=completed.Id,
                RemainingBuild=completed.BuildTicks, Tick=game.Tick,
                WestPad=game.View(0).HomePad, EastPad=game.View(1).HomePad });
            Console.WriteLine($"PASS coastal order seed={seed} compact={compact} seat={seat} detached={detached} board={map.Code} dock={dock} tick={game.Tick}");
        }

        private static int CompleteCoastalOrder(Duel game,int seat,Directive order,bool detached)
        {
            var view=game.View(seat);
            var map=view.Layout;
            var cfg=view.Config;
            Scenario.Order(game,seat,order);
            var start=game.View(seat);
            var worker=Actor(game,seat,order.Unit);
            var route=game.OrderedNorth(order.Unit);
            var target=(X:worker.TargetX,Y:worker.TargetY);
            Require(worker.State==Work.Build && !worker.RouteHeld && route.Length>0 &&
                start.Stock==view.Stock-cfg.Price(Hull.Dock),$"{map.Code}: no paid builder route");
            if(detached)
            {
                var land=view.Layout;
                var occupied=land.WithWrecks(new[]{target});
                Require(route.Length>1 && !land.MainlandAccess(view.HomePad,target.X,target.Y) &&
                    Duel.OpenDockStand(land,worker,target) && !Duel.OpenDockStand(occupied,worker,target) &&
                    Duel.OpenDockStand(occupied.WithWrecks(Array.Empty<(int,int)>()),worker,target),
                    $"{map.Code}: detour, wreck or reopened face lost");
            }
            // Use the assigned face and actual turns for the travel bound.
            int travel=OrderedTravelTicks(game,seat,order.Unit,target);
            Console.WriteLine($"Checking {map.Code} seat={seat} detached={detached} worker={worker.Id} target={target} turns={route.Length} travel={travel}");
            int limit=game.Tick+2*travel+cfg.Duration(Hull.Dock);
            while(game.Tick<limit && game.Winner<0)
            {
                Advance(game,Math.Min(Duel.Rate,limit-game.Tick));
                var now=game.View(seat);
                // A real obstruction can become known during the walk.
                // A blind delay alone never authorizes a refund or a new site.
                if(now.DepositBlocksPlan(order.Unit))
                {
                    var held=Actor(game,seat,order.Unit);
                    Require(held.RouteHeld && held.FoundationId==0 && held.PaidAlloy==cfg.Price(Hull.Dock) &&
                        now.Stock==start.Stock && !game.View(1-seat).DepositBlocksPlan(order.Unit),
                        $"{map.Code}: blocked job changed escrow or escaped its seat");
                    Scenario.Order(game,seat,new Directive(Maneuver.Stop,order.Unit));
                    var refunded=game.View(seat);
                    Require(refunded.Stock==view.Stock && Actor(game,seat,order.Unit).PaidAlloy==0 &&
                        RidgeSiting.Probe(refunded,order.Unit,Hull.Dock,order.X,order.Y,order.Heading).Length!=0,
                        $"{map.Code}: expected one refund and an obstructed site");
                    var next=Duel.CoastalDecision(refunded) ??
                        throw new InvalidOperationException($"{map.Code}: no lawful alternative to the obstructed dock");
                    Require((next.X,next.Y,next.Heading)!=(order.X,order.Y,order.Heading) &&
                        RidgeSiting.Probe(refunded,next.Unit,Hull.Dock,next.X,next.Y,next.Heading).Length==0,
                        $"{map.Code}: repeated an obstructed dock");
                    Scenario.Order(game,seat,next);
                    var revised=Actor(game,seat,next.Unit);
                    Require(revised.State==Work.Build && !revised.RouteHeld &&
                        revised.PaidAlloy==cfg.Price(Hull.Dock) && game.View(seat).Stock==start.Stock &&
                        (revised.PlannedX,revised.PlannedY,revised.PlannedHeading)==(next.X,next.Y,next.Heading),
                        $"{map.Code}: changed order failed to commit to the approved site");
                    order=next;
                    continue; // Keep the original travel and construction deadline.
                }
                var dock=now.Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==Hull.Dock && c.BuildTicks==0);
                if(dock==null) continue;
                Require(dock.X==order.X && dock.Y==order.Y && dock.Heading==order.Heading &&
                    now.Layout.Coast.TryDock(dock.X,dock.Y,out var p,heading:dock.Heading) &&
                    RidgeFleet.CanLaunch(now.Layout,p,seat),$"{map.Code}: lost occupied slip");
                return dock.Id;
            }
            throw Scenario.Timeout(game,$"{map.Code}: detour failed to deliver a working pier");
        }

        // Opt-in opening. Both seats get the same chart and normal economy.
        // Only the tested seat thinks. Its rival commits, then gives no orders.
        internal static void CoastOpening() => global::Checks.RunFamilies("COAST_OPENING");

        internal static IEnumerable<global::Checks.Family> CoastOpeningCases()
        {
            yield return global::Checks.Family.Probe(AlternateFerryPickup);
            yield return global::Checks.Family.Probe(() => CheckWoodedShelf(RidgeConfig.Standard), "WoodedShelf");
            yield return global::Checks.Family.Probe(() => CheckApron(RidgeConfig.Standard), "Apron");
            yield return global::Checks.Family.Probe(() => OffChartCoast(615,1,null), "OffChart.Detached615");
            yield return global::Checks.Family.Probe(() => OffChartCoast(615,1,null,false), "OffChart.Detached615Wide");
            yield return global::Checks.Family.Probe(() => OffChartCoast(68231,0,(34,0)), "OffChart.Mainland68231.0");
            yield return global::Checks.Family.Probe(() => OffChartCoast(68231,1,(14,34)), "OffChart.Mainland68231.1");
            yield return global::Checks.Family.Probe(() => OffChartCoast(0,1,(3,36)), "OffChart.Mainland0.1");
            yield return global::Checks.Family.Probe(() => CoveredShoal(RidgeConfig.Standard), nameof(CoveredShoal));
            yield return global::Checks.Family.Probe(ClosedShortLane);
            yield return global::Checks.Family.Probe(ShortHaulStaged);
            yield return global::Checks.Family.Probe(ShortHaulHiddenDeparture);
            yield return global::Checks.Family.Probe(CoveredRegion);
            yield return global::Checks.Family.Probe(ShortHaul);
            foreach(int seat in new[]{0,1})
                yield return global::Checks.Family.Probe(() => CoastSeat(seat), $"CoastInvestment.{seat}");
        }

        // On this approach a legal neighbouring pier covers
        // every boarding point. Use the independent, two-way footprint
        // checks from the opening survey, then require an actual pickup.
        private static void LandingMargin(DuelView view,int hand,ShoreSite selected)
        {
            var map=view.Layout;
            var worker=view.ReportedContact(hand)!;
            var beaches=map.Coast.Beaches(worker.X,worker.Y,false)
                .Where(p=>RidgeFleet.TryLanding(map,p.X,p.Y,out _) &&
                    RidgeConvoy.Fits(map,Hull.Patrol,p.Landing.X,p.Landing.Y));
            var links=BoardingLinks(map,view.HomePad,beaches,Hull.Patrol).Where(p=>p.Turn.HasValue).ToArray();
            int Retained(ShoreSite pier)
            {
                var lot=RidgeSiting.Site(map,0,view.Seat,Hull.Dock,pier.X,pier.Y,pier.Heading);
                return links.Count(s=>BoardingRoom(map,pier,lot,s.Site,s.Turn!.Value,Hull.Patrol));
            }
            int open=Retained(selected);
            Require(open>0,$"{map.Code} paid dock erased all {links.Length} connected boarding points");
            foreach(var site in map.Coast.Beaches(worker.X,worker.Y,true)
                .OrderBy(p=>Battlefield.Length(p.X-selected.X,p.Y-selected.Y)))
            {
                if(Retained(site)>0 || !RidgeFleet.CanLaunch(map,site,view.Seat) ||
                    RidgeSiting.Probe(view,hand,Hull.Dock,site.X,site.Y,site.Heading).Length!=0) continue;
                Console.WriteLine($"PASS {map.Code} boarding points {open}/{links.Length}, blocked at {site.X}/{site.Y}");
                return;
            }
            throw new InvalidOperationException($"{map.Code}: lost the obstructing commercial berth control");
        }

        private static void CoastSeat(int seat)
        {
            var cfg=RidgeConfig.Standard;
            var map=RidgeMap.Generate(615,false);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            d.Think(seat);
            Require(d.Apply(1-seat,Ready) && d.AllActiveSeatsReady,"Default coastal readiness");
            d.Step();
            var start=d.View(seat);
            string label=$"Coast {map.Code} seat {seat} {start.Own}";
            Require(start.Layout.FreePlacement && cfg.Fog && start.Stock==220 && start.Rare==0 &&
                start.Units.Count(c=>c.Kind==Hull.Base && c.Seat==seat)==1 &&
                !start.Units.Any(c=>c.Kind==Hull.Dock || RidgeStats.Marine(c.Kind)),
                $"{label} invalid default deployment");

            CollectorApproaches(start);
            Require(Duel.CoastalApproaches(start),$"{label} stale or obstructed engineering approach");

            // Allow one district width for a land expansion and another for
            // detours to the water. Stop on the first unload or failed leg.
            int Walk(int mm)=>mm*Duel.Rate/cfg.Speed(Hull.Worker,start.Own);
            int limit=Walk(map.Margin)+cfg.Duration(Hull.Depot)+cfg.GatherTicks*10;
            int mill=0,cut=0,dispatch=0,foundation=0,commission=0,paid=0,launch=0,pickup=0;
            int builder=0,dockId=0,boatId=0,node=-1;
            int ferryPaid=0,ferry=0,passenger=0;
            Job ferryTicket=default;
            bool watchTransfer=false,aboard=false,pickupOrdered=false;
            ShoreSite slip=default;
            bool Our(Contact c)=>c.Seat==seat;
            void Private()
            {
                var other=d.View(1-seat);
                Require(other.Stock==start.Stock && other.Delivered==0 &&
                    other.Residents.Length==0 && !other.Layout.Structures.Any(s=>s.Kind==Hull.Dock) &&
                    !other.Units.Any(c=>c.Placement || c.Kind==Hull.Dock || RidgeStats.Marine(c.Kind)) &&
                    Enumerable.Range(map.DrySites,map.SiteTotal-map.DrySites)
                        .All(i=>!other.Observed(i) && other.Remaining[i]==-1),
                    $"{label} hidden coast or receipts leaked at {d.Tick}");
            }

            // Observe only the seat snapshots already used here. The order
            // trace is the public effect of Think, not its private planner.
            // A geometric route does not imply clearance through traffic.
            string lastFleet="";
            int lastTrace=0;
            void Trace(DuelView view,string phase)
            {
                if(commission==0) return;
                var berth=slip.Berth;
                var exit=slip.Exit;
                var ships=view.Units.Where(c=>RidgeStats.Marine(c.Kind)).OrderBy(c=>c.Id).ToArray();
                var pier=view.Units.FirstOrDefault(c=>c.Id==dockId);
                string jobs=pier==null ? "lost" : $"{pier.State}/{pier.Standby} "+
                    string.Join(",",pier.Jobs.Select(j=>$"{j.Id}:{j.Kind}"));
                string crew=string.Join(",",view.Residents.Where(r=>ships.Any(s=>s.Id==r.Host))
                    .Select(r=>$"{r.Kind}#{r.Id}@{r.Host} leaving={r.Leaving}"));
                // Distance to the slip centre segment in local shore axes.
                // This is a geometric candidate, not a private 'waiting' bit.
                double LaneGap(Contact c)
                {
                    double along=slip.Along(c.X,c.Y),across=slip.Across(c.X,c.Y);
                    double end=along-Math.Clamp(along,slip.Pier.BerthDistance,slip.Pier.ExitDistance);
                    return Math.Sqrt(across*across+end*end)-slip.Marine.Separation;
                }
                string OrderOf(Contact c)=>$"{c.Kind}#{c.Id} {c.State}/{c.Standby} goal={c.TargetX}/{c.TargetY} "+
                    $"node={c.NodeId} cargo={c.Cargo} target={c.AttackId}";
                string key=jobs+"|"+crew+"|"+string.Join(" ",ships.Select(c=>
                    $"{OrderOf(c)} berth={At(c,berth)} lane={LaneGap(c)<0}"));
                if(phase!="end" && key==lastFleet && view.Tick-lastTrace<10*cfg.ThinkTicks) return;
                lastFleet=key; lastTrace=view.Tick;
                string Route(Contact c,(int X,int Y) goal)
                {
                    if(!Our(c)) return "rival";
                    var path=RidgeFleet.Route(view.Layout,c.X,c.Y,goal.X,goal.Y,seat);
                    return path==null ? "none" : string.Join(">",path.Select(p=>$"{p.X}/{p.Y}"));
                }
                Console.WriteLine($"{label} tick={view.Tick} {phase} dock#{dockId} {jobs} left={pier?.QueueTicks} "+
                    $"berth={berth} exit={exit} occupants=[{string.Join(",",ships.Where(c=>At(c,berth)).Select(c=>c.Id))}] "+
                    $"slip overlaps=[{string.Join(",",ships.Where(c=>LaneGap(c)<0).Select(c=>c.Id))}] residents=[{crew}]");
                foreach(var c in ships)
                    Console.WriteLine($"  {OrderOf(c)} at={c.X}/{c.Y} laneGapMm={LaneGap(c):F0} "+
                        $"water={view.Layout.Coast.Navigable(c.X,c.Y)} toGoal={Route(c,(c.TargetX,c.TargetY))} "+
                        $"toBerth={Route(c,berth)} toExit={Route(c,exit)}");
            }

            void ObserveFerry(DuelView view,DuelView? before,Contact[] own,Contact? dock)
            {
                if(seat!=0) return;
                if(ferryPaid==0 && dock!=null && dock.Queued>0 && dock.Jobs[0].Kind==Hull.Ferry)
                {
                    ferryTicket=dock.Jobs[0];
                    Require(before!=null && before.Stock-view.Stock>=cfg.Price(Hull.Ferry) &&
                        ferryTicket.Alloy==cfg.Price(Hull.Ferry),
                        $"{label} opening ferry was not paid");
                    ferryPaid=view.Tick;
                }

                var vessel=own.FirstOrDefault(c=>c.Kind==Hull.Ferry && (ferry==0 || c.Id==ferry));
                if(vessel==null) return;
                if(ferry==0)
                {
                    Require(ferryPaid>0 && view.Tick-ferryPaid>=ferryTicket.Duration+ferryTicket.DeployTicks &&
                        dock!=null && dock.Jobs.All(job=>job.Id!=ferryTicket.Id),
                        $"{label} ferry launched without completing the paid ticket");
                    ferry=vessel.Id;
                }

                if(!pickupOrdered && vessel.State==Work.Land)
                {
                    Require(RidgeFleet.TryRamp(view.Layout,vessel.TargetX,vessel.TargetY,out _),
                        $"{label} ferry ordered an invalid pickup");
                    pickupOrdered=true;
                }

                if(aboard) return;
                if(passenger==0)
                {
                    foreach(var rider in own)
                    {
                        if(rider.Kind!=Hull.Patrol || rider.BoardingId!=ferry ||
                            !RidgeFleet.TryRamp(view.Layout,vessel.X,vessel.Y,out var ramp) ||
                            Duel.FieldRoute(rider.X,rider.Y,ramp.Landing.X,ramp.Landing.Y,view.Layout,rider.Kind)==null)
                            continue;
                        passenger=rider.Id;
                        break;
                    }
                }
                aboard=passenger!=0 && view.Residents.Any(r=>r.Id==passenger && r.Host==ferry &&
                    r.Kind==Hull.Patrol && r.Ramp==0 && !r.Leaving);
                if(aboard)
                {
                    Scenario.ObserveOutcome("investment-boarding",new { Board=view.Layout.Code, Survey=view.Layout.SurveyStamp, Seat=view.Seat,
                        Faction=view.Own.ToString(), Dock=dockId, Passenger=passenger, Ferry=ferry,
                        Ticket=ferryTicket.Id, Paid=ferryPaid, Tick=view.Tick });
                    Console.WriteLine($"PASS {label} patrol #{passenger} aboard ferry #{ferry} at {d.Tick}");
                }
            }

            Private();
            while(d.Tick<=limit && d.Winner<0)
            {
                bool decision=(d.Tick-1)%cfg.ThinkTicks==0;
                var before=decision ? d.View(seat) : null;
                // Capture the quote, never the purchase. Replay the same
                // decision under an explicit site suspension below.
                Duel.RecordingCheckpoint? offer=before!=null && paid==0 &&
                    before.Units.Any(c=>Our(c) && c.Kind==Hull.Dock && c.BuildTicks==0 && c.Queued==0)
                    ? d.CaptureCheckpoint() : null;
                d.Think(seat);
                if(!decision && !watchTransfer) { d.Step(); continue; }
                var v=d.View(seat);
                var ours=v.Units.Where(Our).ToArray();
                if(mill==0 && ours.Any(c=>c.Kind==Hull.Depot && c.BuildTicks==0)) mill=d.Tick;
                var fell=ours.FirstOrDefault(c=>c.State==Work.Fell);
                if(fell!=null && cut==0)
                {
                    Require(before!=null && RidgeFelling.Visible(before,fell.AimSite),
                        $"{label} attempted blind clearance");
                    cut=d.Tick;
                }
                var plan=ours.SingleOrDefault(c=>c.Placement && c.PlannedKind==Hull.Dock);
                if(dispatch==0 && plan!=null)
                {
                    Require(before!=null && before.Stock-v.Stock>=180 && plan.PaidAlloy==180 &&
                        plan.FoundationId==0 && map.Coast.TryDock(plan.PlannedX,plan.PlannedY,out slip,heading:plan.PlannedHeading) &&
                        RidgeFleet.CanLaunch(v.Layout,slip,seat) && !v.Layout.Structures.Any(s=>s.Kind==Hull.Dock),
                        $"{label} dock escrow, location or premature footprint");
                    builder=plan.Id;
                    if(seat==0) LandingMargin(before!,builder,slip);
                    dispatch=d.Tick;
                    limit=dispatch+Walk(map.Bottom-map.Coast.BaseY+map.Margin)+cfg.Duration(Hull.Dock);
                    Console.WriteLine($"{label} mill={mill} clear={cut} builder={builder} paid={dispatch} shore={slip.X}/{slip.Y}");
                    Private();
                }
                var dock=ours.SingleOrDefault(c=>c.Kind==Hull.Dock);
                if(dock!=null && foundation==0)
                {
                    Require(dispatch>0 && plan!=null && plan.Id==builder && plan.FoundationId==dock.Id &&
                        dock.Heading==slip.Heading && (dock.X,dock.Y)==(slip.X,slip.Y) && dock.BuildTicks>0 &&
                        RidgeSiting.WorkFaces(start.Layout,RidgeSiting.Site(start.Layout,0,seat,Hull.Dock,
                            slip.X,slip.Y,slip.Heading)).Any(q=>At(plan,q)),
                        $"{label} missing original worker or foundation at the quoted shore");
                    foundation=d.Tick;
                    dockId=dock.Id;
                }
                if(dock!=null && dock.BuildTicks==0 && commission==0)
                {
                    Require(dockId==dock.Id && foundation>0,$"{label} changed dock identity");
                    commission=d.Tick;
                    limit=commission+cfg.Duration(Hull.Skimmer)+cfg.ThinkTicks*20;
                    Private();
                }
                if(dock!=null && dock.Queued>0 && paid==0)
                {
                    Require(commission>0 && before!=null && before.Stock-v.Stock>=60 &&
                        dock.Jobs[0].Kind==Hull.Skimmer && dock.Jobs[0].Alloy==60,
                        $"{label} first naval purchase was not a paid workboat");
                    paid=d.Tick;
                    Require(offer!=null,$"{label} missing pre-order coast decision");
                    var suspended=offer!.Value.Restore();
                    Order(suspended,seat,Maneuver.Grid,dock.Id,RidgeGrid.Suspended);
                    suspended.Think(seat);
                    var idle=Actor(suspended,seat,dock.Id);
                    Require(idle.GridMode==RidgeGrid.Suspended && idle.Queued==0,
                        $"{label} ordered a ship through a suspended dock");
                }
                if(before!=null) Trace(before,"before Think");
                Trace(v,decision ? "after Think" : "transfer");
                ObserveFerry(v,before,ours,dock);
                // Follow the paid launch even when a new survey justifies
                // a second workboat before the first one gets back.
                var boat=ours.SingleOrDefault(c=>c.Kind==Hull.Skimmer && (boatId==0 || c.Id==boatId));
                if(boat==null)
                {
                    Require(boatId==0,$"{label} lost the first paid collector #{boatId}");
                    d.Step();
                    continue;
                }
                if(launch==0)
                {
                    Require(paid>0 && d.Tick-paid>=cfg.Duration(Hull.Skimmer) && boat.Cargo==0,
                        $"{label} unpaid, early or loaded launch");
                    boatId=boat.Id;
                    launch=d.Tick;
                    limit=launch+FirstSeaCycle(v,slip,boat);
                    Console.WriteLine($"{label} foundation={foundation} online={commission} paid boat={paid} launched={launch} deadline={limit}");
                    Private();
                }
                if(node<0 && boat.NodeId>=0)
                {
                    node=boat.NodeId;
                    Require(before!=null && map.WetNode(node) && before.Observed(node) &&
                        before.Remaining[node]>0,$"{label} first gather preceded discovery");
                }
                // Only sample each step within one decision of a pickup or receipt.
                int reach=boat.Speed*cfg.ThinkTicks/Duel.Rate+1;
                watchTransfer=boat.WorkTicks>0 && boat.WorkTicks<=cfg.ThinkTicks ||
                    boat.Cargo>0 && Math.Abs(boat.X-slip.Berth.X)<=reach && Math.Abs(boat.Y-slip.Berth.Y)<=reach;
                d.Step();
                if(boat.Cargo==0 && boat.WorkTicks!=1) continue;
                var after=d.View(seat);
                var ship=after.Units.Single(c=>c.Id==boatId);
                if(boat.Cargo==ship.Cargo) continue;

                // Isolate this one physical transaction even if a land
                // carrier or civic rack settles on exactly the same tick.
                int land=ours.Where(c=>c.Kind==Hull.Worker && c.CargoKind==0 && c.Cargo>0 &&
                    after.Units.Any(a=>a.Id==c.Id && a.Cargo==0)).Sum(c=>c.Cargo);
                if(v.Own==Side.Custodians) land+=v.HomeWorks.Rack-after.HomeWorks.Rack;
                int sea=after.Delivered-v.Delivered-land;
                if(ship.Cargo>0)
                {
                    Require(node>=0 && ship.Cargo==40 && ship.State==Work.Return &&
                        v.Remaining[node]-after.Remaining[node]==40 && sea==0,
                        $"{label} extraction stock or early credit");
                    pickup=d.Tick;
                    continue;
                }
                Require(seat!=0 || aboard,$"{label} paid ferry failed to reach a usable pickup by the first receipt at {d.Tick}");
                Require(pickup>0 && boat.Cargo==40 && sea==40 && At(ship,slip.Berth) &&
                    after.Stock-v.Stock==land+40,$"{label} invalid first receipt");
                Private();
                Scenario.ObserveOutcome("investment-delivery",new { Board=after.Layout.Code, Survey=after.Layout.SurveyStamp, Seat=after.Seat,
                    Faction=after.Own.ToString(), Dock=dockId, Skimmer=ship.Id, Node=node, Paid=paid,
                    Launch=launch, Pickup=pickup, Tick=after.Tick, Loaded=boat.Cargo, CargoAfter=ship.Cargo,
                    Delivered=sea, AlloyDelta=after.Stock-v.Stock-land });
                Console.WriteLine($"PASS {label} autonomous dock #{dockId} skimmer #{boatId} shoal {node} pickup={pickup} unloaded=40 at {d.Tick}");
                return;
            }
            {
                var end=d.View(seat);
                Trace(end,"end");
                var status=string.Join(" ",end.Units.Where(Our)
                    .Where(c=>c.Id==builder || c.Id==dockId || c.Id==boatId || c.Placement)
                    .Select(c=>$"#{c.Id} {c.Kind} {c.State}/{c.Standby} {c.X}/{c.Y} to {c.TargetX}/{c.TargetY} build={c.BuildTicks} job={c.QueueTicks} cargo={c.Cargo}"));
                throw new InvalidOperationException($"{label} stopped {d.Tick} winner={d.Winner} mill={mill} clear={cut} dispatch={dispatch} foundation={foundation} online={commission} job={paid} launch={launch} pickup={pickup} ferryPaid={ferryPaid} ferry={ferry} pickupOrdered={pickupOrdered} passenger={passenger} alloy={end.Stock} delivered={end.Delivered} power={end.PowerUsed}/{end.PowerSupply} roster={RidgeRecruitment.From(end).Occupied} {status}");
            }
        }
    }
}
