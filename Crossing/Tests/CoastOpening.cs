#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal int PhysicalSpanMask=>CurrentPassages.OpenMask;

        internal static bool CoastalApproaches(DuelView v)=>RidgeOpponent.CoastalApproaches(v);

        internal static bool OffChartDock(DuelView v,bool connected,out Directive order,out int travel)=>
            RidgeOpponent.OffChartDock(v,connected,out order,out travel);

        internal static bool WaitingStation(DuelView v,Contact boat,(int X,int Y) station)=>
            RidgeOpponent.WaitingStation(v,boat,station);

        private sealed partial class RidgeOpponent
        {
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
                // Staged lookout positions isolate denied and legal legs.
                // The inaccessible first goal must not be claimed, retained,
                // or retried when the formation resets its claims.
                planner.search.Add(new Observation(door.X,door.Y){Last=1});
                var sites=new ScoutBatch.Lookout[] {
                    new() { Known=true,X=yard.X,Y=yard.Y }, new() { Known=true,X=door.X,Y=door.Y } };
                var claims=new System.Collections.Generic.HashSet<int> { 1 };
                var bid=planner.ScoutChoice(v,scout,claims,sites,out _);
                if(bid.Goal!=1 || !bid.Reset || claims.Count!=1 || !claims.Contains(1) ||
                    planner.Destination(v,scout)!=0) return false;
                var clear=new DuelView { Seat=v.Seat,Tick=v.Tick,NetworkActive=v.NetworkActive,
                    Fit=v.Fit,Config=v.Config,Layout=open }
                    .WithRoster(RidgeRoster.Pair(v.Participants[0].Faction,v.Participants[1].Faction,false));
                if(planner.ScoutChoice(clear,scout,null,sites,out _).Goal!=0 ||
                    !SurveyLeg(clear,scout,ref x,ref y)) return false;
                planner.search.RemoveAt(1);
                planner.Retry(clear,0);
                planner.observedTick=v.Tick+v.Config.ThinkTicks;
                if(planner.Destination(clear,scout)!=-1) return false;
                planner.observedTick+=v.Config.ThinkTicks;
                return planner.Destination(clear,scout)==0;
            }

            // Probe a legal apron beyond this district. Do not sweep every
            // detached face on behalf of the remote startup crew. An actual
            // worker established there can still bid on the same face.
            private static bool DetachedApron(DuelView v,Contact crew)
            {
                var map=v.Layout;
                int bank=v.BankOf(v.Seat);
                foreach(var p in map.Coast.Beaches(bank,crew.X,crew.Y,true))
                {
                    var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                    if(!map.Fits(lot) || !RidgeFleet.CanLaunch(map,p,v.Seat)) continue;
                    foreach(var q in RidgeSiting.WorkFaces(map,lot))
                    {
                        if(!RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y) || map.MainlandAccess(bank,q.X,q.Y) ||
                            Distance(crew,q.X,q.Y)<=Squared(crew.Speed*LocalHaulSeconds) ||
                            RidgeConvoy.Clear(map,Hull.Worker,crew.X,crew.Y,q.X,q.Y) ||
                            map.ConvoyWalls(Hull.Worker).Portals?.Disconnected(map,crew.X,crew.Y,q.X,q.Y)==true)
                            continue;
                        var local=new Contact { Seat=v.Seat,Kind=Hull.Worker,Speed=crew.Speed,X=q.X,Y=q.Y };
                        return !DockApproach(map,bank,crew,q) && DockApproach(map,bank,local,q);
                    }
                }
                return false;
            }

            // Isolate a real outlying bid. Other piers on the same coast
            // can have perfectly good mainland approaches.
            internal static bool OffChartDock(DuelView v,bool connected,out Directive order,out int travel)
            {
                order=default;
                travel=0;
                using var plan=new Decision(v,null);
                var map=v.Layout;
                int bank=v.BankOf(v.Seat);
                var workers=plan.Workers.OrderBy(c=>c.Id).ToArray();
                if(workers.Length<2 || workers.Any(c=>!RidgeFelling.Ready(c) ||
                    RidgeSiting.Ready(v,c.Id,Hull.Dock).Length!=0)) return false;
                var crew=workers[0];
                var beaches=map.Coast.Beaches(bank,crew.X,crew.Y,true);
                // Prefer a narrow shelf for the negative: every face must
                // fail for every worker, not just the first route in a bid.
                int WorkWidth(ShoreSite z)=>connected ? 0 : RidgeSiting.WorkFaces(map,
                    RidgeSiting.Site(map,0,v.Seat,Hull.Dock,z.X,z.Y,z.Heading,bank)).Count();
                foreach(var p in beaches.OrderBy(WorkWidth).ThenBy(z=>Distance(crew,z.Service.X,z.Service.Y)))
                {
                    if(!RidgeFleet.CanLaunch(map,p,v.Seat) || Blockaded(plan,p) ||
                        plan.UnderFire(p.Service.X,p.Service.Y) || plan.UnderFire(p.Berth.X,p.Berth.Y) ||
                        workers.Any(h=>RidgeSiting.Probe(v,h.Id,Hull.Dock,p.X,p.Y,p.Heading).Length!=0)) continue;
                    var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                    var faces=RidgeSiting.WorkFaces(map,lot).ToArray();
                    var builder=workers.OrderBy(c=>Distance(c,p.Service.X,p.Service.Y)).First();
                    if(faces.Any(q=>workers.Any(h=>DockApproach(map,bank,h,q))) ||
                        !faces.Any(q=>DockFace(map,builder,q) && DockLane(map,p,q))) continue;

                    int offers=0;
                    Directive proposed=default;
                    bool Offer(int seat,Directive bid)
                    {
                        if(bid.Action!=Maneuver.PlaceDock) return false;
                        offers++;
                        proposed=bid;
                        return seat==v.Seat;
                    }
                    Console.WriteLine($"Checking {map.Code} seat={v.Seat} shore={p.X},{p.Y} connected={connected} workers={workers.Length} faces={faces.Length}");
                    var selected=BidDock(plan,new(){p},workers,crew,false,Offer,out bool paid);
                    if(!connected)
                    {
                        // No work face can be reached by this workforce.
                        // The refusal must be local to this site.
                        if(offers!=0 || paid || selected!=null ||
                            faces.Any(q=>workers.Any(h=>FieldRoute(h.X,h.Y,q.X,q.Y,map)!=null))) return false;
                        selected=BeachWork(plan,map.Coast,workers,false,true,Offer,out paid);
                    }
                    if(offers!=1 || !paid || selected==null || selected.Id!=proposed.Unit ||
                        !map.Coast.TryDock(proposed.X,proposed.Y,out var pier,heading:proposed.Heading) ||
                        ((pier.X,pier.Y,pier.Heading)==(p.X,p.Y,p.Heading))!=connected ||
                        !RidgeFleet.CanLaunch(map,pier,v.Seat)) return false;
                    var target=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,pier.X,pier.Y,pier.Heading,bank);
                    foreach(var q in RidgeSiting.WorkFaces(map,target).OrderBy(q=>Distance(selected,q.X,q.Y)))
                    {
                        var path=FieldRoute(selected.X,selected.Y,q.X,q.Y,map);
                        if(path==null) continue;
                        if(connected)
                        {
                            // A winding legal detour must survive the terrain proof.
                            // A known wreck closes this face, not the shore forever.
                            if(path.Count<2 || map.MainlandAccess(bank,q.X,q.Y)) return false;
                            bool OpenFace(RidgeMap current)=>DockFace(current,selected,q) &&
                                !Battlefield.IsolatedApron(current,selected.X,selected.Y,q);
                            var occupied=map.WithWrecks(new[]{q});
                            if(!OpenFace(map) || OpenFace(occupied) ||
                                !OpenFace(occupied.WithWrecks(Array.Empty<(int,int)>()))) return false;
                        }
                        order=proposed;
                        travel=(int)Math.Ceiling(RidgeStanding.RouteLength(selected.X,selected.Y,path)*Rate/selected.Speed);
                        return true;
                    }
                    return false;
                }
                return false;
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
                    Require(facts.Approach(field,rig,null,x,y)==null,"Collector entered an occupied foundation");
            Require(RidgeMap.PickupFailures-misses==goals.Length && RidgeMap.RepeatedPickups-hits==goals.Length,
                "Industrial face rejected without a search or searched twice");
            var (tx,ty)=goals[0];
            rig.Heading=RidgeHeading.QuarterTurn;
            Require(facts.Approach(field,rig,null,tx,ty)==null && RidgeMap.PickupFailures-misses==goals.Length+1,
                "Collector heading reused a different approach");
            rig.Kind=Hull.Thimble;
            Require(facts.Approach(field,rig,null,tx,ty)==null && RidgeMap.PickupFailures-misses==goals.Length+2,
                "Collector role reused a different approach");
            rig.Kind=Hull.Sluice;rig.Heading=0;
            Require(facts.Approach(open,rig,null,tx,ty)?.Last()==(tx,ty),
                "Collector did not retry after a foundation changed");
        }

        // A normal arrival at the mouth leaves a genuinely idle blocker.
        // Refuse a proposed escape, then let the same seat clear it for real.
        private static void IdleCollector(RecordedMatch cut,int seat,int boat,Contact pier)
        {
            var d=Scenario.Fork(cut,cut.EndTick);
            var v=d.View(seat);
            Require(v.Layout.Coast.TryDock(pier.X,pier.Y,out var slip,heading:pier.Heading),"Lost the paid slip");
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
            while(d.Tick<end && Actor(d,seat,boat).Crew.Credits==credit)
            {
                d.Think(seat);
                d.Step();
            }
            Require(Actor(d,seat,boat).Crew.Credits>credit,"Idle collector did not deliver after launch");
        }

        // Check a round trip against the installed dock. A shoal can be
        // inside launch clearance but under the pier's hull exclusion.
        private static bool ShortTrip(RidgeMap field,ShoreSite p,int seat,int node)
        {
            var ore=field.Site(node);
            var mouth=p.Exit;
            return RidgeFleet.InApproach(p,ore.X,ore.Y) && RidgeFleet.CanLaunch(field,p,seat) &&
                RidgeFleet.Navigable(field,ore.X,ore.Y,seat) &&
                RidgeFleet.Clear(field,seat,mouth.X,mouth.Y,ore.X,ore.Y) &&
                RidgeFleet.Clear(field,seat,ore.X,ore.Y,mouth.X,mouth.Y) &&
                RidgeFleet.ExitOptions(p).Any(e=>!RidgeFleet.InApproach(p,e.X,e.Y) &&
                    RidgeFleet.Clear(field,seat,mouth.X,mouth.Y,e.X,e.Y));
        }

        // Keep the signed draw as a negative geometry control. On this
        // shore the hull can launch but the new dock covers a nearby shoal.
        private static void CoveredShoal(RidgeConfig cfg)
        {
            const int draw=-1241888511;
            Require(RidgeMap.TryRollBoard(draw,false,cfg.CoverCount,null,out var board) &&
                board.SourceSeed==(draw&int.MaxValue) &&
                board.SameSurvey(RidgeMap.Generate(draw&int.MaxValue,false,cfg.CoverCount)),
                "Changed signed coastal draw");
            var map=board.ForDeployment();
            for(int node=map.DrySites;node<map.SiteTotal;node++)
            {
                var ore=map.Site(node);
                if(!map.Active(cfg,node) || !RidgeFleet.Navigable(map,ore.X,ore.Y,ore.Seat)) continue;
                foreach(var p in map.Coast.Beaches(ore.Seat,ore.X,ore.Y,true))
                {
                    if(!RidgeFleet.InApproach(p,ore.X,ore.Y)) continue;
                    var dock=RidgeSiting.Site(map,0,ore.Seat,Hull.Dock,p.X,p.Y,p.Heading,ore.Seat);
                    if(!map.Fits(dock) || dock.Distance(ore.X,ore.Y)>map.Marine.HullRadius) continue;
                    var field=map.WithSites(new[]{dock});
                    if(!RidgeFleet.CanLaunch(field,p,ore.Seat)) continue;
                    Require(!RidgeFleet.Navigable(field,ore.X,ore.Y,ore.Seat) &&
                        !ShortTrip(field,p,ore.Seat,node),$"{map.Code}: covered shoal {node} admitted");
                    Console.WriteLine($"PASS {map.Code} shoal {node} open before and covered after dock");
                    return;
                }
            }
            throw new InvalidOperationException($"{map.Code}: missing covered-shoal control");
        }

        // This compact survey has launchable slips whose installed hull
        // excludes every in-lane shoal on the east. A launch is not proof
        // of a usable destination. Check the route and AI station against
        // the same public chart before and after each actual footprint.
        private static void ClosedShortLane(RidgeConfig cfg)
        {
            const int draw=249806689,seat=1;
            Require(RidgeMap.TryRollBoard(draw,true,cfg.CoverCount,null,out var map) &&
                map.SourceSeed==draw,"Missing covered short-haul survey");
            var field=map.ForDeployment();
            int covered=0;
            for(int node=field.DrySites;node<field.SiteTotal;node++)
            {
                var ore=field.Site(node);
                if(ore.Seat!=seat || !field.Active(cfg,node)) continue;
                foreach(var p in field.Coast.Beaches(seat,ore.X,ore.Y,true))
                {
                    if(!RidgeFleet.InApproach(p,ore.X,ore.Y)) continue;
                    var dock=RidgeSiting.Site(field,0,seat,Hull.Dock,p.X,p.Y,p.Heading,seat);
                    if(!field.Fits(dock)) continue;
                    var built=field.WithSites(new[]{dock});
                    if(!RidgeFleet.CanLaunch(built,p,seat)) continue;
                    var mouth=p.Exit;
                    Require(!ShortTrip(built,p,seat,node) && !RidgeFleet.Navigable(built,ore.X,ore.Y,seat) &&
                        RidgeFleet.Route(built,mouth.X,mouth.Y,ore.X,ore.Y,seat)==null,
                        $"{map.Code}: launch into obstructed shoal {node}");
                    if(!RidgeFleet.Navigable(field,ore.X,ore.Y,seat) ||
                        !RidgeFleet.Clear(field,seat,mouth.X,mouth.Y,ore.X,ore.Y)) continue;
                    // Counterfactual mouth query only. No staged hull or
                    // foundation enters the recorded delivery below.
                    var ferry=new Contact { Id=1,Seat=seat,Kind=Hull.Ferry,X=mouth.X,Y=mouth.Y,
                        Speed=cfg.Speed(Hull.Ferry,Side.Custodians) };
                    bool Wait(RidgeMap chart)=>Duel.WaitingStation(
                        new DuelView { Seat=seat,Config=cfg,Layout=chart,Units=new[]{ferry} }
                            .WithRoster(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false)),ferry,(ore.X,ore.Y));
                    Require(dock.Distance(ore.X,ore.Y)<=field.Marine.HullRadius && Wait(field) && !Wait(built),
                        $"{map.Code}: ferry station at covered shoal {node}");
                    covered++;
                }
            }
            Require(covered>0,$"{map.Code}: lost covered in-lane shoals");
            Console.WriteLine($"PASS {map.Code} {covered} formerly reachable stations covered by launchable docks");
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

        // Seek a real short trip on the current survey. Deploy one worker
        // and order this slip normally. The opening below separately tests
        // autonomous site selection and the entire two-bank investment.
        private static (ShoreSite Pier,(int X,int Y) Stand,int Node) ShortSlip(DuelView v,int worker)
        {
            var map=v.Layout;
            int seat=v.Seat,bank=v.BankOf(seat);
            for(int node=map.DrySites;node<map.SiteTotal;node++)
            {
                var ore=map.Site(node);
                if(!map.WetNode(node) || !map.Active(v.Config,node) || ore.Seat!=bank) continue;
                // The departing boat can identify the bar from the mouth.
                // Verify the exact survey separately on its working leg.
                foreach(var p in map.Coast.Beaches(bank,ore.X,ore.Y,true)
                    .Where(p=>RidgeFleet.InApproach(p,ore.X,ore.Y))
                    .OrderBy(p=>Battlefield.Length(ore.X-p.Berth.X,ore.Y-p.Berth.Y)))
                {
                    var site=RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                    if(!map.Fits(site)) continue;
                    var field=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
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
            CoveredShoal(cfg);
            ClosedShortLane(cfg);
            // The western lip on this compact chart has a covered centre,
            // a usable side shelf and a shoal outside the installed hull.
            // Both banks invest autonomously on the wide chart below.
            const int draw=116658273;
            Require(RidgeMap.TryRollBoard(draw,true,cfg.CoverCount,null,out var map) &&
                map.SourceSeed==draw && map.SameSurvey(RidgeMap.Generate(draw,true,cfg.CoverCount)),
                "Missing short-haul survey");
            var d=Scenario.Watch(Side.FarShore,cfg,map,RidgeMap.StartsPerBank).WatchFixture;
            const int seat=0;
            int worker=Own(d,seat,Hull.Worker).Id;
            var opening=d.View(seat);
            var (port,service,shoal)=ShortSlip(opening,worker);
            // A real cliff can close the centre and every quarter-width
            // approach while a worker-sized shelf remains open. Never
            // turn apparent visibility into permission to climb a face.
            var ground=opening.Layout;
            var lot=RidgeSiting.Site(ground,0,seat,Hull.Dock,port.X,port.Y,port.Heading,opening.BankOf(seat));
            var rear=port.Service;
            Require(ground.Visible(rear.X,rear.Y,port.X,port.Y) &&
                !ground.SupportsTravel(Hull.Worker,rear.X,rear.Y,rear.X,rear.Y) &&
                !RidgeHomestead.CanPlaceCrew(opening,worker,rear.X,rear.Y) &&
                !RidgeSiting.WorkFaces(ground,lot).Contains(rear),
                $"{map.Code}: lost the obstructed work face");
            Require(!ground.Coast.Wet(service.X,service.Y) &&
                ground.SupportsTravel(Hull.Worker,service.X,service.Y,service.X,service.Y) &&
                !Duel.BlocksFoundation(lot,opening.Own,Hull.Worker,service.X,service.Y,0) &&
                lot.Distance(service.X,service.Y)<=port.Pier.ServiceDistance-port.Pier.DryLength+1,
                $"{map.Code}: unsupported or remote work face {service}");
            PlaceBridgeCrew(d,seat,worker,service.X,service.Y);
            d.WatchTick();
            Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,worker,port.X,port.Y,port.Heading));
            int held=0,boat=0,source=-1,credit=0;
            Job ticket=default;
            (int X,int Y) departure=default;
            bool launched=false,resumed=false,returning=false,cleared=false;
            // Use the original nine-minute recording as the upper bound.
            while(d.Winner<0 && d.Tick<9*60*Duel.Rate)
            {
                d.WatchTick();
                if(!cfg.PlanDue(d.Tick)) continue;
                var v=d.View(seat);
                var pier=v.Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==Hull.Dock && c.BuildTicks==0);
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
                    int travel=OrderedTravelTicks(approach,seat,boat,(map.Site(source).X,map.Site(source).Y));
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
                if(!launched)
                {
                    launched=v.Units.Any(c=>c.Seat==seat && c.Kind==ticket.Kind);
                    if(launched) credit=skimmer.Crew.Credits;
                    else Require(pier.Jobs.Single().Equals(ticket),"Waiting ticket was lost or replaced");
                }
                if(skimmer.State==Work.Move)
                {
                    // Only one move away from the slip is permitted. Once
                    // launched, the skimmer can sail back to reacquire its
                    // dated survey before issuing the next Gather.
                    var target=(skimmer.TargetX,skimmer.TargetY);
                    var ore=map.Site(source);
                    if(target==departure) cleared=true;
                    if(cleared && launched && v.KnownSeam(source) && target==(ore.X,ore.Y)) returning=true;
                    Require(!resumed && (returning ? target==(ore.X,ore.Y) : target==departure),
                        $"Repeated collector diversion at {d.Tick} to {target}, expected {departure} then {(ore.X,ore.Y)}");
                }
                if(launched && skimmer.State==Work.Gather && skimmer.NodeId==source) resumed=true;
                if(resumed && skimmer.Crew.Credits>credit)
                {
                    Require(cleared && v.SurveyTick(source)>held && v.Units.Count(c=>c.Seat==seat && c.Kind==ticket.Kind)==1 &&
                        pier.Jobs.All(j=>j.Id!=ticket.Id),"Paid ship did not launch once");
                    Console.WriteLine($"PASS short haul {map.Code} shoal {shoal} ticket {ticket.Id} held={held} collector={boat} delivered={d.Tick}");
                    return;
                }
            }
            throw new InvalidOperationException($"Short haul t={d.Tick} held={held} launched={launched} resumed={resumed}");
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
            var shoals=Enumerable.Range(map.DrySites,map.SiteTotal-map.DrySites)
                .Where(i=>map.WetNode(i) && map.Active(v.Config,i))
                .Select(i=>map.Site(i))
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
            int bank=v.BankOf(seat);
            var guards=v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).ToArray();
            var lead=guards[1];
            var islands=map.Coast.Islands.ToArray()
                .Select(a=>(X:(a.L+a.R)/2,Y:(a.T+a.B)/2))
                .Where(q=>(q.X<map.MainCourse(q.Y))==(bank==0) && game.OpenForStage(lead.Id,q.X,q.Y) &&
                    map.Coast.Disconnected(q.X,q.Y,lead.X,lead.Y) && RidgeConvoy.Fits(map,Hull.Patrol,q.X,q.Y))
                .ToArray();
            foreach(var p in map.Coast.Beaches(bank,lead.X,lead.Y,false)
                .OrderBy(p=>Battlefield.Length(lead.X-p.Landing.X,lead.Y-p.Landing.Y)))
            {
                var wet=p.LandingBerth;
                var lip=p.Landing;
                if(!map.MainlandAccess(bank,lip.X,lip.Y) || !RidgeFleet.TryLanding(map,p.X,p.Y,out _) ||
                    !RidgeFleet.TryRamp(map,wet.X,wet.Y,out var rampSite) || rampSite.Landing!=lip ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,lip.X,lip.Y)) continue;
                double Range(int x,int y)=>Battlefield.Length(x-wet.X,y-wet.Y);
                double closest=guards.Where(c=>c.Id!=lead.Id).Min(c=>Range(c.X,c.Y));
                var island=islands.FirstOrDefault(q=>Range(q.X,q.Y)<closest &&
                    map.Coast.Disconnected(q.X,q.Y,lip.X,lip.Y));
                if(island==default) continue;
                Console.WriteLine($"Ferry {map.Code} {seat} ramp={lip} island={island} rejected={lead.Id}");
                game.StageReach(lead.Id,island);
                int ship=game.StageEstuary(seat,Hull.Ferry,wet);
                int Board(Duel match)
                {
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
                    Require(refused==1 && rider!=0 && rider!=lead.Id &&
                        Actor(match,seat,rider).BoardingId==ship,"Failed to reserve a reachable patrol");
                    return rider;
                }
                // The real decks differ. Orders, route and private report must agree.
                var intact=Scenario.Fork(game.Recording!.Capture(),game.Tick);
                game.CutBoth();
                Require(game.PhysicalSpanMask==0 && intact.PhysicalSpanMask==RidgeMap.OriginalPassages,
                    "Missing real bridge contrast for the ferry");
                int passenger=Board(game);
                Require(Board(intact)==passenger && game.View(seat).Layout.OpenMask==RidgeMap.OriginalPassages &&
                    game.OrderedNorth(passenger).SequenceEqual(intact.OrderedNorth(passenger)) &&
                    SeatPacket(game.View(seat)).SequenceEqual(SeatPacket(intact.View(seat))),
                    "Hidden deck loss disclosed by embarkation");
                int walk=OrderedTravelTicks(game,seat,passenger,lip);
                int ramp=RidgeGangway.OpenTicks+Duel.Rate+
                    (int)Math.Ceiling((double)RidgeGangway.Length(v.Own,0,map.Scale)*Duel.Rate/lead.Speed);
                int turns=game.OrderedNorth(passenger).Length;
                Advance(game,walk);
                Until(game,turns+cfg.ThinkTicks+ramp,
                    ()=>game.View(seat).Residents.Any(g=>g.Id==passenger && g.Host==ship && g.Ramp==0),
                    "Alternate patrol missed its ferry");
                Require(!game.View(1-seat).Residents.Any(c=>c.Id==passenger),"Passenger manifest leaked");
                Console.WriteLine($"PASS alternate patrol {passenger} boarded at {game.Tick}, intact and hidden loss agree");
                return;
            }
            throw new InvalidOperationException($"{map.Code}: missing an isolated patrol nearer the ramp ({islands.Length} sites)");
        }

        // Regression for the long, repeatedly failed eastern bids on 615C.
        // Find a real detached work face with a legal diagonal approach on
        // the shelf. Running out of proof space must give the router a turn.
        private static void CheckApron(RidgeConfig cfg)
        {
            Require(RidgeMap.TryRollBoard(615,true,cfg.CoverCount,null,out var survey),"Missing coast survey");
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,survey:survey,
                deployments:RidgeMap.PairedDrawCount-1);
            var v=game.View(1);
            var map=v.Layout;
            var hand=v.Units.First(c=>c.Seat==v.Seat && c.Kind==Hull.Worker);
            int bank=v.BankOf(v.Seat);
            bool deck=false;
            for(int i=0;i<map.SpanCount;i++)
            {
                if(!map.Open(i)) continue;
                var p=new RidgeMap.StraightPassage(map,i,map.Scale.Wall(Hull.Worker));
                int west=(int)Math.Round(p.West),east=(int)Math.Round(p.East);
                if(!RidgeConvoy.Clear(map,Hull.Worker,p.WestX,west,p.EastX,east)) continue;
                Require(!Battlefield.IsolatedApron(map,p.WestX,west,(p.EastX,east)),"Open deck ruled out");
                deck=true;
            }
            Require(deck,"No crossing control");
            foreach(var p in map.Coast.Beaches(bank,hand.X,hand.Y,true))
            {
                var lot=RidgeSiting.Site(map,0,v.Seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                if(!map.Fits(lot) || !RidgeFleet.CanLaunch(map,p,v.Seat)) continue;
                foreach(var q in RidgeSiting.WorkFaces(map,lot))
                {
                    int x=q.X+RidgeMap.ReliefPitch,y=q.Y+RidgeMap.ReliefPitch;
                    if(!RidgeConvoy.Clear(map,Hull.Worker,x,y,q.X,q.Y) ||
                        !Battlefield.IsolatedApron(map,hand.X,hand.Y,q)) continue;
                    Require(!Battlefield.IsolatedApron(map,x,y,q) &&
                        !Battlefield.IsolatedApron(map,hand.X,hand.Y,q,budget:1) &&
                        Duel.FieldRoute(hand.X,hand.Y,q.X,q.Y,map)==null,"Invalid detached shore proof");
                    return;
                }
            }
            throw new InvalidOperationException("No sealed beach with a local approach");
        }

        // Keep the rejection and the successful detour on real occupied
        // openings. The bid is a focused AI decision. Only the selected
        // order is issued, and the live simulation must finish the work.
        private static void OffChartCoasts()
        {
            var cfg=RidgeConfig.Standard;
            CheckApron(cfg);
            void Check(int seed,int seat,bool connected)
            {
                var map=RidgeMap.Generate(seed,true,cfg.CoverCount);
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                Scenario.Order(game,0,Ready);
                Scenario.Order(game,1,Ready);
                game.Step();
                var view=game.View(seat);
                Require(Duel.OffChartDock(view,connected,out var order,out int travel),
                    $"{map.Code}: shore bid disagrees with actual crew access");
                Scenario.Order(game,seat,order);
                var start=game.View(seat);
                var worker=start.ReportedContact(order.Unit);
                Require(worker!=null && worker.State==Work.Build && !worker.RouteHeld &&
                    start.Stock==view.Stock-cfg.Price(Hull.Dock),$"{map.Code}: no paid builder route");
                // Allow one extra trip for yielding or a local diversion.
                int limit=game.Tick+2*travel+cfg.Duration(Hull.Dock);
                while(game.Tick<limit && game.Winner<0)
                {
                    Advance(game,Math.Min(Duel.Rate,limit-game.Tick));
                    var now=game.View(seat);
                    var dock=now.Units.FirstOrDefault(c=>c.Seat==seat && c.Kind==Hull.Dock && c.BuildTicks==0);
                    if(dock==null) continue;
                    Require(dock.X==order.X && dock.Y==order.Y && dock.Heading==order.Heading &&
                        now.Layout.Coast.TryDock(dock.X,dock.Y,out var p,heading:dock.Heading) &&
                        RidgeFleet.CanLaunch(now.Layout,p,seat),$"{map.Code}: lost occupied slip");
                    return;
                }
                throw Scenario.Timeout(game,$"{map.Code}: detour failed to deliver a working pier");
            }
            Check(68231,0,false);
            Check(68231,1,true);
            Check(0,1,false);
            Console.WriteLine("PASS isolated dock rejected, off-chart crew reached a launchable dock");
        }

        // Opt-in opening. Both banks get the same chart and normal economy.
        // Only the tested seat thinks. Its rival commits, then gives no orders.
        internal static void CoastOpening()
        {
            Scenario.Probe(AlternateFerryPickup);
            Scenario.Probe(OffChartCoasts);
            Scenario.Probe(ShortHaul);
            Scenario.Probe(CoastInvestment);
        }

        // On the western approach a legal neighbouring pier covers
        // every boarding point. Use the independent, two-way footprint
        // checks from the opening survey, then require an actual pickup.
        private static void LandingMargin(DuelView view,int hand,ShoreSite selected)
        {
            var map=view.Layout;
            int bank=view.BankOf(view.Seat);
            var worker=view.ReportedContact(hand)!;
            var beaches=map.Coast.Beaches(bank,worker.X,worker.Y,false)
                .Where(p=>RidgeFleet.TryLanding(map,p.X,p.Y,out _) &&
                    RidgeConvoy.Fits(map,Hull.Patrol,p.Landing.X,p.Landing.Y));
            var links=BoardingLinks(map,bank,beaches,Hull.Patrol).Where(p=>p.Turn.HasValue).ToArray();
            int Retained(ShoreSite pier)
            {
                var lot=RidgeSiting.Site(map,0,view.Seat,Hull.Dock,pier.X,pier.Y,pier.Heading,bank);
                return links.Count(s=>BoardingRoom(map,pier,lot,s.Site,s.Turn!.Value,Hull.Patrol));
            }
            int open=Retained(selected);
            Require(open>0,$"{map.Code} paid dock erased all {links.Length} connected boarding points");
            foreach(var site in map.Coast.Beaches(bank,worker.X,worker.Y,true)
                .OrderBy(p=>Battlefield.Length(p.X-selected.X,p.Y-selected.Y)))
            {
                if(Retained(site)>0 || !RidgeFleet.CanLaunch(map,site,view.Seat) ||
                    RidgeSiting.Probe(view,hand,Hull.Dock,site.X,site.Y,site.Heading).Length!=0) continue;
                Console.WriteLine($"PASS {map.Code} boarding points {open}/{links.Length}, blocked at {site.X}/{site.Y}");
                return;
            }
            throw new InvalidOperationException($"{map.Code}: lost the obstructing commercial berth control");
        }

        private static void CoastInvestment()
        {
            var failures=new System.Collections.Generic.List<Exception>();
            for(int seat=0;seat<2;seat++)
            {
                try { Scenario.Probe(()=>CoastBank(seat),$"CoastInvestment bank {seat}"); }
                catch(InvalidOperationException fault) { failures.Add(fault); }
            }
            if(failures.Count!=0) throw new AggregateException(failures);
        }

        private static void CoastBank(int seat)
        {
            var cfg=RidgeConfig.Standard;
            var map=RidgeMap.Generate(615,false);
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
            d.Think(seat);
            Require(d.Apply(1-seat,Ready) && d.BothReady,"Default coastal readiness");
            d.Step();
            var start=d.View(seat);
            string label=$"Coast {map.Code} bank {seat} {start.Own}";
            Require(start.Layout.FreePlacement && cfg.Fog && start.Stock==220 && start.Rare==0 &&
                start.Units.Count(c=>c.Kind==Hull.Base && c.Seat==seat)==1 &&
                !start.Units.Any(c=>c.Kind==Hull.Dock || RidgeStats.Marine(c.Kind)),
                $"{label} invalid default deployment");

            CollectorApproaches(start);
            Require(Duel.CoastalApproaches(start),$"{label} stale or obstructed engineering approach");

            // Allow one bank width for a land expansion and another for
            // detours to the water. Stop on the first unload or failed leg.
            int Walk(int mm)=>mm*Duel.Rate/cfg.Speed(Hull.Worker,start.Own);
            int limit=Walk(map.Margin)+cfg.Duration(Hull.Depot)+cfg.GatherTicks*10;
            int mill=0,cut=0,dispatch=0,foundation=0,commission=0,paid=0,launch=0,pickup=0;
            int builder=0,dockId=0,boatId=0,node=-1;
            int ferry=0,passenger=0;
            bool watchTransfer=false,aboard=false;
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
                        slip.Region==seat && !v.Layout.Structures.Any(s=>s.Kind==Hull.Dock),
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
                            slip.X,slip.Y,slip.Heading,seat)).Any(q=>At(plan,q)),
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
                // The vessel may sail as the ramp closes. Bind the order
                // at the home lip to the same settled rider in the manifest.
                if(seat==0 && !aboard)
                {
                    foreach(var rider in ours)
                    {
                        if(rider.Kind!=Hull.Patrol || rider.BoardingId<=0 ||
                            v.ReportedContact(rider.BoardingId) is not { Kind:Hull.Ferry } vessel ||
                            !RidgeFleet.TryRamp(v.Layout,vessel.X,vessel.Y,out var ramp) || ramp.Region!=seat) continue;
                        ferry=vessel.Id;
                        passenger=rider.Id;
                    }
                    aboard=ferry!=0 && v.Residents.Any(r=>r.Id==passenger && r.Host==ferry &&
                        r.Kind==Hull.Patrol && r.Ramp==0 && !r.Leaving);
                    if(aboard) Console.WriteLine($"PASS {label} patrol #{passenger} aboard ferry #{ferry} at {d.Tick}");
                }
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
                Require(seat!=0 || aboard,$"{label} paid ferry failed to reach a usable pickup");
                Require(pickup>0 && boat.Cargo==40 && sea==40 && At(ship,slip.Berth) &&
                    after.Stock-v.Stock==land+40,$"{label} invalid first receipt");
                Private();
                Console.WriteLine($"PASS {label} autonomous dock #{dockId} skimmer #{boatId} shoal {node} pickup={pickup} unloaded=40 at {d.Tick}");
                return;
            }
            {
                var end=d.View(seat);
                Trace(end,"end");
                var status=string.Join(" ",end.Units.Where(Our)
                    .Where(c=>c.Id==builder || c.Id==dockId || c.Id==boatId || c.Placement)
                    .Select(c=>$"#{c.Id} {c.Kind} {c.State}/{c.Standby} {c.X}/{c.Y} to {c.TargetX}/{c.TargetY} build={c.BuildTicks} job={c.QueueTicks} cargo={c.Cargo}"));
                throw new InvalidOperationException($"{label} stopped {d.Tick} winner={d.Winner} mill={mill} clear={cut} dispatch={dispatch} foundation={foundation} online={commission} job={paid} launch={launch} pickup={pickup} alloy={end.Stock} delivered={end.Delivered} power={end.PowerUsed}/{end.PowerSupply} roster={RidgeRecruitment.From(end).Occupied} {status}");
            }
        }
    }
}
