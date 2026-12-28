#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal static bool CoastalApproaches(DuelView v)=>RidgeOpponent.CoastalApproaches(v);

        private sealed partial class RidgeOpponent
        {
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
                // Prefer the nearest berth. A longer trip can leave the
                // shoal out of sight when the player reissues Gather.
                foreach(var p in map.Coast.Beaches(bank,ore.X,ore.Y,true)
                    .Where(p=>RidgeFleet.InApproach(p,ore.X,ore.Y))
                    .OrderBy(p=>Battlefield.Length(ore.X-p.Berth.X,ore.Y-p.Berth.Y)))
                {
                    var site=RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                    if(!map.Fits(site)) continue;
                    var field=map.WithSites(map.Structures.Append(site).ToArray(),map.Supports);
                    if(!ShortTrip(field,p,seat,node)) continue;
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
            // Exercise a compact draw with a productive lane. The full
            // two-bank investment below independently uses the wide chart.
            const int draw=249806689;
            Require(RidgeMap.TryRollBoard(draw,true,cfg.CoverCount,null,out var map) &&
                map.SourceSeed==draw && map.SameSurvey(RidgeMap.Generate(draw,true,cfg.CoverCount)),
                "Missing short-haul survey");
            var d=Scenario.Watch(Side.FarShore,cfg,map,RidgeMap.StartsPerBank).WatchFixture;
            const int seat=1;
            int worker=Own(d,seat,Hull.Worker).Id;
            var (port,service,shoal)=ShortSlip(d.View(seat),worker);
            PlaceBridgeCrew(d,seat,worker,service.X,service.Y);
            d.WatchTick();
            Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,worker,port.X,port.Y,port.Heading));
            int held=0,boat=0,source=-1,credit=0;
            Job ticket=default;
            (int X,int Y)? departure=null;
            bool launched=false,resumed=false;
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
                        source==shoal && v.Observed(source) && RidgeFleet.InApproach(port,skimmer.X,skimmer.Y),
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
                    foreach(var policy in new[]{OrderFlags.Direct,OrderFlags.Cautious})
                    {
                        var directed=Scenario.Fork(cut,held);
                        Scenario.Order(directed,seat,new Directive(Maneuver.Gather,boat,source,flags:policy));
                        directed.Think(seat);
                        var protectedJob=Actor(directed,seat,boat);
                        Require(protectedJob.State==Work.Gather && protectedJob.NodeId==source && protectedJob.Flags==policy,
                            $"Diverted a {policy} gather");
                    }
                    foreach(bool batch in new[]{false,true})
                    foreach(bool append in new[]{false,true})
                    {
                        var fork=Scenario.Fork(cut,held);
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
                    departure??=(skimmer.TargetX,skimmer.TargetY);
                    Require(!resumed && departure.Value==(skimmer.TargetX,skimmer.TargetY),"Repeated collector diversion");
                }
                if(launched && skimmer.State==Work.Gather && skimmer.NodeId==source) resumed=true;
                if(resumed && skimmer.Crew.Credits>credit)
                {
                    Require(departure!=null && v.Units.Count(c=>c.Seat==seat && c.Kind==ticket.Kind)==1 &&
                        pier.Jobs.All(j=>j.Id!=ticket.Id),"Paid ship did not launch once");
                    Console.WriteLine($"PASS short haul {map.Code} shoal {shoal} ticket {ticket.Id} held={held} collector={boat} delivered={d.Tick}");
                    return;
                }
            }
            throw new InvalidOperationException($"Short haul t={d.Tick} held={held} launched={launched} resumed={resumed}");
        }

        // Opt-in opening. Both banks get the same chart and normal economy.
        // Only the tested seat thinks. Its rival commits, then gives no orders.
        internal static void CoastOpening()
        {
            ShortHaul();
            var map=RidgeMap.Generate(68231,false);
            var cfg=RidgeConfig.Standard;
            var failures=new System.Collections.Generic.List<Exception>();
            for(int seat=0;seat<2;seat++)
            {
                try { Opening(seat); }
                catch(InvalidOperationException fault) { failures.Add(fault); }
            }
            if(failures.Count!=0) throw new AggregateException(failures);

            void Opening(int seat)
            {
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
                bool watchTransfer=false;
                ShoreSite slip=default;
                bool Our(Contact c)=>c.Seat==seat;
                void Private()
                {
                    var other=d.View(1-seat);
                    Require(other.Stock==start.Stock && other.Delivered==0 &&
                        !other.Layout.Structures.Any(s=>s.Kind==Hull.Dock) &&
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
                    var boat=ours.SingleOrDefault(c=>c.Kind==Hull.Skimmer);
                    if(boat==null) { d.Step(); continue; }
                    if(launch==0)
                    {
                        Require(paid>0 && d.Tick-paid>=cfg.Duration(Hull.Skimmer) && boat.Cargo==0,
                            $"{label} unpaid, early or loaded launch");
                        boatId=boat.Id;
                        launch=d.Tick;
                        limit=launch+cfg.SkimmerTicks+2*RidgeCoast.Basin*Duel.Rate/cfg.Speed(Hull.Skimmer,start.Own);
                        Console.WriteLine($"{label} foundation={foundation} online={commission} paid boat={paid} launched={launch}");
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
}
