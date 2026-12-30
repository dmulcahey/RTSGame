#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Focused staged report. Run the production planner and its seat-
        // scoped validation separately from the legal economy in ReliefFishing.
        internal static Directive? CoastalDecision(DuelView view)=>RidgeOpponent.CoastalDecision(view);
        internal static Directive? FerryDecision(DuelView view)=>RidgeOpponent.FerryDecision(view);
        private sealed partial class RidgeOpponent
        {
            internal static Directive? FerryDecision(DuelView view)
            {
                Directive? sent=null;
                bool Submit(int seat,Directive order)
                {
                    if(seat!=view.Seat || sent.HasValue)
                        throw new InvalidOperationException("Wrong seat or duplicate ferry order");
                    sent=order;
                    return true;
                }
                using var plan=new Decision(view,Submit);
                new RidgeOpponent().FleetOrders(plan,view.Layout.Coast,plan.Army,plan.Issue);
                return sent;
            }

            internal static Directive? CoastalDecision(DuelView view)
            {
                Directive? sent=null;
                bool Submit(int seat,Directive order)
                {
                    if(seat!=view.Seat || sent.HasValue || order.Action!=Maneuver.PlaceDock)
                        throw new InvalidOperationException("Wrong seat, duplicate order or wrong work");
                    sent=order;
                    return true;
                }
                using var plan=new Decision(view,Submit);
                var hand=BeachWork(plan,view.Layout.Coast,plan.Workers,false,true,Submit,out bool paid);
                if(paid!=sent.HasValue || hand?.Id!=sent?.Unit)
                    throw new InvalidOperationException("Wrong coastal worker or payment");
                return sent;
            }
        }
    }

    public static partial class DuelChecks
    {
        // A lip labelled with the other region can lie back across the
        // meander. Exercise the selected transfer through release, not
        // just the proposal. Exercise both widths and the narrow-frontage case.
        // Revisit the two-width bound when the chart or fleet scale changes.
        private static void FerryPassage(RidgeMap chart,int seat,int draw=0)
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,chart,draw);
            Scenario.Order(d,0,Ready);
            Scenario.Order(d,1,Ready);
            d.Step();
            var start=d.View(seat);
            var map=start.Layout;
            var sea=map.Coast;
            int homePad=start.HomePad;
            var patrol=Own(d,seat,Hull.Patrol);
            var hand=Actor(d,seat,RidgeHomestead.OpeningId(seat,SlotCount-1));
            var tag=$"Ferry {map.Code} seat {seat}";

            // An inland homeland need not contain either shore station.
            // Find a service face and a boarding approach reachable by
            // these actual crews, then walk both under the live rules.
            bool Possible(Contact u,(int X,int Y) q)=>
                map.ConvoyWalls(u.Kind).Portals?.Disconnected(map,u.X,u.Y,q.X,q.Y)!=true;
            bool Inland((int X,int Y) q)=>map.MainlandAccess(homePad,q.X,q.Y);
            var ramps=BoardingLinks(map,homePad,ChartBeaches(sea,patrol.X,patrol.Y,false)
                .Where(p=>Possible(patrol,p.Landing) && RidgeFleet.TryLanding(map,p.X,p.Y,out _) &&
                    RidgeConvoy.Fits(map,patrol.Kind,p.Landing.X,p.Landing.Y)),patrol.Kind);
            var ports=ChartBeaches(sea,hand.X,hand.Y,true)
                .Where(p=>RidgeFleet.CanLaunch(map,p,seat) &&
                    RidgeSiting.Probe(start,hand.Id,Hull.Dock,p.X,p.Y,p.Heading).Length==0)
                .Select(p=>(p,lot:RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading)))
                .Where(c=>map.Fits(c.lot))
                .SelectMany(c=>DockStations(map,c.p,c.lot).Where(q=>Possible(hand,q))
                    .Select((q,i)=>(c.p,c.lot,q,i)))
                .OrderByDescending(c=>Inland(c.q)).ThenBy(c=>c.i)
                .ThenBy(c=>Battlefield.Length(c.q.X-hand.X,c.q.Y-hand.Y));
            (ShoreSite Port,(int X,int Y) Face,ShoreSite Ramp,(int X,int Y) Approach) Departure()
            {
                // Both units walk before construction. Price a common
                // approach once, but test every launch on its seated map.
                var marches=new Dictionary<(int X,int Y),bool>();
                bool Reaches((int X,int Y) point)
                {
                    if(marches.TryGetValue(point,out var found)) return found;
                    return marches[point]=Duel.FieldRoute(patrol.X,patrol.Y,point.X,point.Y,map,patrol.Kind)!=null;
                }
                var seats=ports.ToArray();
                var seen=new HashSet<(int X,int Y,int Heading)>();
                var walks=new Dictionary<(int X,int Y),bool>();
                Console.WriteLine($"{tag} faces={seats.Length} ramps={ramps.Length} linked={ramps.Count(r=>r.Turn.HasValue)}");
                foreach(bool connected in new[]{true,false})
                {
                    seen.Clear();
                    foreach(var (p,lot,q,_) in seats)
                    {
                        var key=(p.X,p.Y,p.Heading);
                        if(seen.Contains(key)) continue;
                        var options=ramps.Where(r=>!connected || r.Turn is { } turn &&
                                BoardingRoom(map,p,lot,r.Site,turn,patrol.Kind))
                            .OrderByDescending(r=>Inland(r.Site.Landing))
                            .ThenBy(r=>Battlefield.Length(r.Site.X-p.X,r.Site.Y-p.Y)).ToArray();
                        if(options.Length==0) continue;
                        if(!walks.TryGetValue(q,out var fits))
                            fits=walks[q]=Duel.FieldRoute(hand.X,hand.Y,q.X,q.Y,map,hand.Kind)!=null;
                        if(!fits) continue;
                        seen.Add(key);
                        var built=map.WithSites(map.Structures.Append(lot).ToArray(),map.Supports);
                        foreach(var (ramp,waypoint) in options)
                        {
                            var stop=ramp.LandingBerth;
                            var lip=ramp.Landing;
                            if(lot.Distance(lip.X,lip.Y)<map.Marine.Separation || RidgeFleet.InApproach(p,stop.X,stop.Y) ||
                                !RidgeFleet.TryLanding(built,ramp.X,ramp.Y,out _)) continue;
                            var approach=lip;
                            if(!Reaches(lip))
                            {
                                if(waypoint is not { } bend || !Reaches(bend)) continue;
                                approach=bend;
                            }
                            if(RidgeFleet.Clear(built,seat,p.Exit.X,p.Exit.Y,stop.X,stop.Y) ||
                                RidgeFleet.Route(built,p.Exit.X,p.Exit.Y,stop.X,stop.Y,seat)!=null)
                                return (p,q,ramp,approach);
                        }
                    }
                }
                throw new InvalidOperationException($"{tag} missing paid departure walks={walks.Count} approaches={marches.Count}");
            }
            var (port,face,ramp,approach)=Departure();
            int Walk(Contact u,(int X,int Y) q)
            {
                Scenario.Order(d,seat,new Directive(Maneuver.March,u.Id,q.X,q.Y,flags:OrderFlags.Direct|OrderFlags.Exact));
                return OrderedTravelTicks(d,seat,u.Id,q);
            }
            // Use the issued directed legs. A traffic detour can replace
            // the original path entirely. Reprice only a changed path to
            // the same goal, with a shared survey-sized stop as in WalkSlips.
            // On 68231 wide east a local blocker once replaced 33 turns
            // with 576. Reject that route before burning the whole budget.
            int budget=checked((map.Width+map.Height)*1000*Duel.Rate)/Math.Min(hand.Speed,patrol.Speed);
            int stop=checked(d.Tick+budget);
            Func<bool> Journey(Contact u,(int X,int Y) goal)
            {
                int Due(int travel,int turns)
                {
                    Console.WriteLine($"{tag} {u.Kind} {u.Id} t={d.Tick} to {goal}, ticks={travel}, turns={turns}");
                    if(travel>stop-d.Tick)
                        throw Scenario.Timeout(d,$"{tag} {u.Kind} route needs {travel} ticks, remaining {stop-d.Tick}");
                    return checked(d.Tick+travel+turns*Duel.Rate+cfg.ThinkTicks);
                }
                int initial=Walk(u,goal);
                var path=d.OrderedNorth(u.Id);
                int due=Due(initial,path.Length);
                return ()=>
                {
                    var now=Actor(d,seat,u.Id);
                    if(At(now,goal)) return true;
                    if(d.Tick%cfg.ThinkTicks!=0 && d.Tick<due) return false;
                    var next=d.OrderedNorth(u.Id);
                    if(now.RouteHeld || now.State!=Work.Move || (now.TargetX,now.TargetY)!=goal || next.Length==0)
                        throw Scenario.Timeout(d,$"{tag} lost {u.Kind} order at {now.X}/{now.Y} to {goal}");
                    if(next.Length>path.Length || !path.AsSpan(path.Length-next.Length).SequenceEqual(next))
                        due=Due(OrderedTravelTicks(d,seat,u.Id,goal),next.Length);
                    path=next;
                    if(d.Tick>=due) throw Scenario.Timeout(d,$"{tag} stalled {u.Kind} at {now.X}/{now.Y} to {goal}");
                    return false;
                };
            }
            var workerAtDock=Journey(hand,face);
            var patrolAtRamp=Journey(patrol,approach);
            // On the wide second departure a real parked unit blocks the
            // first patrol corner. Check the occupied turn independently
            // of the elapsed travel bound. Keep the original route beyond
            // the bypass without prescribing a turn count or bypass length.
            if(seat==1 && map.Width==RidgeMap.SurveyDimensions(false).Width)
            {
                var original=d.OrderedNorth(patrol.Id);
                Require(original.Length>1 && RidgeConvoy.Clear(map,patrol.Kind,patrol.X,patrol.Y,
                    original[0].X,original[0].Y),tag+" no terrain-clear first turn");
                bool Occupied(Contact u)
                {
                    long dx=u.X-original[0].X,dy=u.Y-original[0].Y;
                    long gap=map.Scale.Gap(patrol.Kind,u.Kind);
                    return dx*dx+dy*dy<gap*gap;
                }
                var parked=start.Units.FirstOrDefault(u=>u.Seat==seat && u.Id!=patrol.Id && u.Id!=hand.Id &&
                    u.Speed>0 && !RidgeStats.Marine(u.Kind) && Occupied(u)) ??
                    throw new InvalidOperationException(tag+" missing occupied first turn");
                d.Step();
                var next=d.OrderedNorth(patrol.Id);
                int shared=0;
                while(shared<Math.Min(original.Length,next.Length) &&
                    original[original.Length-1-shared]==next[next.Length-1-shared]) shared++;
                Require(At(Actor(d,seat,parked.Id),(parked.X,parked.Y)) && shared>1 && shared<original.Length,
                    tag+" bypass lost the approach or retained the obstructed turn");
                var from=(patrol.X,patrol.Y);
                foreach(var turn in next.Take(next.Length-shared+1))
                {
                    Require(RidgeConvoy.Clear(map,patrol.Kind,from.X,from.Y,turn.X,turn.Y) &&
                        !RidgeFleet.Obstructs(parked.X,parked.Y,from.X,from.Y,turn.X,turn.Y,
                            map.Scale.Gap(patrol.Kind,parked.Kind)),tag+" blocked bypass to "+turn);
                    from=turn;
                }
            }
            // Evaluate both on each tick even while the worker is walking.
            Until(d,stop-d.Tick,()=>workerAtDock() & patrolAtRamp(),tag+" approach");
            if(approach!=ramp.Landing)
            {
                var leg=Journey(Actor(d,seat,patrol.Id),ramp.Landing);
                Until(d,stop-d.Tick,leg,tag+" final boarding approach");
            }
            Scenario.Order(d,seat,new Directive(Maneuver.PlaceDock,hand.Id,port.X,port.Y,port.Heading));
            Until(d,cfg.Duration(Hull.Dock)+2*cfg.ThinkTicks,
                ()=>d.View(seat).Units.Any(u=>u.Seat==seat && u.Kind==Hull.Dock && u.BuildTicks==0),tag+" paid dock");
            Order(d,seat,Maneuver.Train,Own(d,seat,Hull.Dock).Id,(int)Hull.Ferry);
            Advance(d,cfg.Duration(Hull.Ferry)+cfg.DeployTicks);
            var ship=Own(d,seat,Hull.Ferry);
            Require(d.View(seat).Stock==start.Stock-cfg.Price(Hull.Dock)-cfg.Price(Hull.Ferry) &&
                !d.Apply(1-seat,new Directive(Maneuver.Land,ship.Id,ramp.X,ramp.Y)) &&
                !d.Apply(seat,new Directive(Maneuver.Land,ship.Id,ramp.LandingBerth.X,ramp.LandingBerth.Y)),
                tag+" unpaid ship, stolen order or wet landing");

            // Fresh production fleet decisions. Real orders, positions and
            // simulation clock, with the other commanders left idle.
            int end=d.Tick+4*map.Margin*Duel.Rate/ship.Speed;
            Directive Next(Maneuver action)
            {
                while(d.Tick<end && d.Winner<0)
                {
                    if(!cfg.PlanDue(d.Tick)) { d.Step();continue; }
                    if(Duel.FerryDecision(d.View(seat)) is Directive order)
                    {
                        Require(order.Action==action,tag+" expected "+action+" got "+order.Action);
                        Scenario.Order(d,seat,order);
                        d.Step();
                        return order;
                    }
                    Advance(d,cfg.ThinkTicks);
                }
                throw Scenario.Timeout(d,tag+" AI "+action);
            }
            var pickup=Next(Maneuver.Land);
            var board=Next(Maneuver.Shelter);
            Require(pickup.Unit==ship.Id && board.Unit==patrol.Id && board.X==ship.Id,
                tag+" wrong pickup or passenger");
            var voyage=Next(Maneuver.Land);
            var aboard=d.View(seat);
            Require(aboard.Residents.Count(c=>c.Id==patrol.Id && c.Host==ship.Id)==1 &&
                !aboard.Units.Any(c=>c.Id==patrol.Id) && !d.View(1-seat).Residents.Any(),
                tag+" duplicated or exposed rider");
            Require(RidgeFleet.TryLanding(aboard.Layout,voyage.X,voyage.Y,out var goal) &&
                voyage.Unit==ship.Id && goal.Landing!=ramp.Landing,tag+" incorrect shore");
            var lip=goal.Landing;
            bool BeyondHome((int X,int Y) q)=>!map.InHomeland(homePad,q.X,q.Y);
            Require(BeyondHome(lip) && !sea.Wet(lip.X,lip.Y) &&
                RidgeFleet.TryRamp(aboard.Layout,goal.LandingBerth.X,goal.LandingBerth.Y,out var back) &&
                back.Region==goal.Region && back.Landing==lip &&
                RidgeConvoy.Fits(aboard.Layout,Hull.Patrol,lip.X,lip.Y),tag+" inaccessible landing "+lip);
            // Connectivity to a real public district matters even when
            // several candidates share one continuous mainland.
            int[] pads=map.Homelands.ToArray();
            bool Connected((int X,int Y) q)=>pads.Any(pad=>map.MainlandAccess(pad,q.X,q.Y));
            bool connected=Connected(lip);
            if(!connected)
                Require(!ChartBeaches(sea,ship.X,ship.Y,false).Any(p=>
                    BeyondHome(p.Landing) &&
                    Connected(p.Landing) &&
                    RidgeFleet.TryLanding(aboard.Layout,p.X,p.Y,out _) &&
                    RidgeConvoy.Fits(aboard.Layout,Hull.Patrol,p.Landing.X,p.Landing.Y)),
                    tag+" skipped a mainland landing");
            Until(d,end-d.Tick,()=>new Duel.ScenarioPoll(d,seat).Actor(patrol.Id)!=null,tag+" release");
            var rider=Actor(d,seat,patrol.Id);
            var landed=d.View(seat);
            Require(At(rider,lip) && rider.Crew.Lineage>0 && rider.Crew.Lineage==patrol.Crew.Lineage &&
                landed.Residents.Length==0 && landed.Evacuated==1 && landed.LostCrew==0 &&
                At(Actor(d,seat,ship.Id),goal.LandingBerth),tag+" passenger or berth changed");
            Until(d,cfg.ThinkTicks,()=>!At(Actor(d,seat,patrol.Id),lip),tag+" patrol could not leave ramp");
            // Issue a separate inland order beyond the automatic gangway
            // step. A patrol may need to turn round a rock or a stand of
            // trees. Prove the actual trip instead of requiring a straight
            // ray along one of three headings from the first movement tick.
            var v=d.View(seat);
            rider=Actor(d,seat,patrol.Id);
            int sight=RidgeAdvance.Sight(v,rider.Kind);
            int stride=map.Scale.Gap(rider.Kind,rider.Kind)+2;
            int minimum=connected ? Math.Max(RidgeMap.AccessPitch,2*stride) : Math.Max(sight,2*stride);
            var legs=new[]{sight,sight/2,minimum}.Where(n=>n>=minimum).Distinct()
                .SelectMany(depth=>Enumerable.Range(-2,5).Select(i=>goal.At(-goal.Step-depth,i*depth/2)))
                .Where(q=>BeyondHome(q) && (!connected || Connected(q)) &&
                    RidgeConvoy.Fits(v.Layout,rider.Kind,q.X,q.Y))
                .OrderByDescending(q=>RidgeConvoy.Clear(v.Layout,rider.Kind,rider.X,rider.Y,q.X,q.Y));
            foreach(var dest in legs)
            {
                if(Duel.FieldRoute(rider.X,rider.Y,dest.X,dest.Y,v.Layout,rider.Kind)==null) continue;
                int ticks=Walk(rider,dest);
                Until(d,2*ticks+Duel.Rate,()=>At(Actor(d,seat,patrol.Id),dest),tag+" inland march");
                Console.WriteLine($"PASS {tag} paid ship {ship.Id}, guard {patrol.Id}, landed {lip} and reached {dest} mainland={connected} at {d.Tick}");
                return;
            }
            throw new InvalidOperationException($"{tag} no onward route at {lip}, mainland={connected}, rider {rider.X}/{rider.Y}");
        }

        // Exercise real diagonal lips on both seats and widths. Keep the
        // deck, the worker's approach and the ramp as separate checks.
        internal static void ObliqueBeaches()
        {
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            {
                var chart=RidgeMap.Generate(seed,compact);
                var game=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,survey:chart);
                // A valid dry ferry ramp is not a licence to deploy a
                // patrol there. Check the actual founding command before
                // making the separate paid journey from occupied ground.
                if(seed==68231)
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    var open=game.View(seat);
                    var field=open.Layout;
                    var guard=Own(game,seat,Hull.Patrol);
                    var dry=ChartBeaches(field.Coast,guard.X,guard.Y,false).First(site=>
                        !field.InHomeland(open.HomePad,site.Landing.X,site.Landing.Y) &&
                        RidgeFleet.TryLanding(field,site.X,site.Y,out _) &&
                        RidgeConvoy.Fits(field,guard.Kind,site.Landing.X,site.Landing.Y)).Landing;
                    Require(!RidgeHomestead.CanPlaceCrew(open,guard.Id,dry.X,dry.Y) &&
                        !game.Apply(seat,new Directive(Maneuver.FoundHome,guard.Id,dry.X,dry.Y,flags:OrderFlags.Exact)) &&
                        At(Actor(game,seat,guard.Id),(guard.X,guard.Y)),field.Code+" patrol deployed on a remote ramp");
                }
                Scenario.Order(game,0,Ready);
                Scenario.Order(game,1,Ready);
                game.Step();
                for(int seat=0;seat<game.SeatCount;seat++)
                {
                    var v=game.View(seat);
                    var map=v.Layout;
                    var sea=map.Coast;
                    Require(!v.IsAllSeatsObserver && v.Seat==seat && map.AcceptsHome(v.HomePad) && v.Passages.Length==map.SpanCount,
                        $"Incomplete private coastal report {seed}/{compact}/{seat}");
                    var home=RidgeHomestead.FoundingHQ(v,seat) ??
                        throw new InvalidOperationException($"Missing occupied HQ on {map.Code} seat {seat}");
                    var guard=Own(game,seat,Hull.Patrol);
                    bool BeyondHome(ShoreSite p)=>!map.InHomeland(v.HomePad,p.Landing.X,p.Landing.Y);
                    bool Cut(ShoreSite p)=> p.DX!=0 && p.DY!=0;
                    var docks=ChartBeaches(sea,home.X,home.Y,true).Where(Cut)
                        .Where(p=>RidgeFleet.CanLaunch(map,p,seat))
                        .Select(p=>(p,lot:RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading)))
                        .Where(c=>map.Fits(c.lot))
                        .SelectMany(c=>DockStations(map,c.p,c.lot)
                            .Where(q=>RidgeConvoy.Fits(map,Hull.Worker,q.X,q.Y))
                            .Take(1).Select(q=>(c.p,q))).ToArray();
                    var beaches=ChartBeaches(sea,home.X,home.Y,false).Where(Cut)
                        .Where(p=>RidgeFleet.TryLanding(map,p.X,p.Y,out _)).ToArray();
                    var label=$"{seed}/{compact}/{seat}";
                    Console.WriteLine($"Oblique {label} docks={docks.Length} beaches={beaches.Length}");
                    Require(docks.Length>1 && beaches.Length>0,label+" no viable oblique frontage");
                    foreach(var landing in beaches)
                    {
                        var p=landing.Landing;
                        var q=landing.LandingBerth;
                        Require(!sea.Wet(p.X,p.Y) && !map.Blocked(p.X,p.Y) && sea.Wet(q.X,q.Y) &&
                            sea.Depth(q.X,q.Y)>=RidgeCoast.Draft && sea.Clear(q.X,q.Y,q.X,q.Y) &&
                            RidgeFleet.TryRamp(map,q.X,q.Y,out var lip) && lip.Landing==p &&
                            lip.X==landing.X && lip.Y==landing.Y,label+" non-invertible ferry landing");
                        var shortStop=landing.At(landing.Marine.FerryDistance-2);
                        Require(!RidgeFleet.TryRamp(map,shortStop.X,shortStop.Y,out _),label+" automatic ramp moved a stopped boat");
                    }
                    foreach(var (p,_) in docks)
                    {
                        var lot=RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading);
                        var reverse=(p.Heading+RidgeHeading.HalfTurn)%RidgeHeading.Turn;
                        var offshore=p.At(p.Pier.BerthDistance);
                        Require(RidgeSiting.TryShore(map,lot,out var lip) && lip.Berth==p.Berth && lip.Service==p.Service &&
                            !sea.TryDock(p.X,p.Y,out _,heading:reverse) &&
                            !sea.TryDock(offshore.X,offshore.Y,out _),label+" dock bearing or exact lip");
                    }
                    var a=docks[0].p;
                    CoastSweep(sea,a.Berth,label);
                    CoastSweep(sea,beaches[0].LandingBerth,label);
                    // Stage just the hands and payment in this seat's report.
                    // Keep its real known obstacles, prospects and crossings.
                    var config=v.Config;
                    v.Stock=config.Price(Hull.Dock);
                    Contact Hand(int id,(int X,int Y) q)=>new Contact(map.Scale){Id=id,Seat=seat,Kind=Hull.Worker,
                        Speed=config.Speed(Hull.Worker,v.Own),Health=config.Hits(Hull.Worker),
                        X=q.X,Y=q.Y,State=Work.Idle};
                    var first=docks[0].q;
                    var second=docks.Last(c=>c.q!=first).q;
                    v.Units=new[]{Hand(1,first),Hand(2,second)};
                    var order=Duel.CoastalDecision(v);
                    Require(order.HasValue,label+" no coastal work assigned");
                    var job=order!.Value;
                    var crew=v.ReportedContact(job.Unit)!;
                    Require(sea.TryDock(job.X,job.Y,out var berth,heading:job.Heading) &&
                        RidgeFleet.CanLaunch(map,berth,seat) &&
                        RidgeSiting.Probe(v,job.Unit,Hull.Dock,job.X,job.Y,job.Heading).Length==0 &&
                        RidgeSiting.WorkFaces(map,RidgeSiting.Site(map,0,seat,Hull.Dock,job.X,job.Y,job.Heading))
                            .Any(q=>RidgeConvoy.Plan(map,Hull.Worker,crew.X,crew.Y,q.X,q.Y)!=null),label+" AI could not reach or launch");
                    v.Stock=0;
                    Require(!Duel.CoastalDecision(v).HasValue,label+" AI spent unavailable alloy");

                    // Pilot, passenger and the reserve patrol have distinct
                    // roles. Retain a reserve at the actual occupied homeland.
                    Contact AtLip(int id,Hull kind,(int X,int Y) p)=>new Contact(map.Scale){Id=id,Seat=seat,Kind=kind,
                        Speed=config.Speed(kind,v.Own),Health=config.Hits(kind),X=p.X,Y=p.Y,State=Work.Idle};
                    var front=beaches.Where(p=>RidgeConvoy.Fits(map,Hull.Patrol,p.Landing.X,p.Landing.Y))
                        .OrderBy(BeyondHome).ThenBy(p=>Battlefield.Length(p.Landing.X-guard.X,p.Landing.Y-guard.Y)).First();
                    var ferry=AtLip(3,Hull.Ferry,front.LandingBerth);
                    var rider=AtLip(4,Hull.Patrol,front.Landing);
                    Require(map.InHomeland(v.HomePad,guard.X,guard.Y),label+" missing home reserve");
                    var reserve=AtLip(5,Hull.Patrol,(guard.X,guard.Y));
                    v.Units=new[]{ferry,rider};
                    Require(!Duel.FerryDecision(v).HasValue,label+" lone guard boarded");
                    v.Units=new[]{ferry,rider,reserve};
                    var board=Duel.FerryDecision(v);
                    Require(board.HasValue && board.Value.Action==Maneuver.Shelter &&
                        board.Value.X==ferry.Id && board.Value.Unit==rider.Id,label+" no pick-up at angled ramp");
                    var remote=ChartBeaches(sea,home.X,home.Y,false).Where(BeyondHome).First(p=>
                    {
                        var seaStop=p.At(p.Marine.FerryDistance+p.Marine.Separation);
                        return RidgeFleet.TryLanding(map,p.X,p.Y,out _) &&
                            sea.Clear(seaStop.X,seaStop.Y,p.LandingBerth.X,p.LandingBerth.Y);
                    });
                    ferry=AtLip(3,Hull.Ferry,remote.At(remote.Marine.FerryDistance+remote.Marine.Separation));
                    v.Units=new[]{ferry};
                    v.Residents=new[]{new Resident{Id=rider.Id,Host=ferry.Id,Kind=rider.Kind}};
                    var land=Duel.FerryDecision(v);
                    Require(land.HasValue && land.Value.Unit==ferry.Id && land.Value.Action==Maneuver.Land,
                        label+" loaded ferry missing landing order");
                    var delivery=land!.Value;
                    Require(RidgeFleet.TryLanding(map,delivery.X,delivery.Y,out var destination) &&
                        BeyondHome(destination) && destination.Landing!=front.Landing &&
                        RidgeConvoy.Fits(map,Hull.Patrol,destination.Landing.X,destination.Landing.Y),
                        label+" loaded ferry has no usable destination");
                    // Stage the issued order at its actual wet berth.
                    // Preserve the course until a friendly occupies the dry
                    // handoff. The existing passenger then needs another
                    // clear ramp or a stop, never an overlapping release.
                    ferry=ferry.Fork();
                    ferry.State=Work.Land;
                    (ferry.TargetX,ferry.TargetY)=destination.LandingBerth;
                    v.Units=new[]{ferry};
                    Require(!Duel.FerryDecision(v).HasValue,label+" clear ferry order changed");
                    int need=map.Scale.Gap(rider.Kind,Hull.Patrol);
                    void RequireDiversion((int X,int Y) q)
                    {
                        v.Units=new[]{ferry,AtLip(6,Hull.Patrol,q)};
                        var change=Duel.FerryDecision(v);
                        Require(change.HasValue && change.Value.Unit==ferry.Id,
                            $"{label} handoff {destination.Landing} retained with guard {q} inside {need} mm");
                        var divert=change!.Value;
                        if(divert.Action==Maneuver.Stop) return;
                        Require(RidgeFleet.TryLanding(map,divert.X,divert.Y,out var diverted) && divert.Action==Maneuver.Land,
                            label+" invalid diversion");
                        long dx=diverted.Landing.X-q.X,dy=diverted.Landing.Y-q.Y;
                        long clearance=dx*dx+dy*dy;
                        Require(BeyondHome(diverted) && clearance>=(long)need*need,
                            $"{label} guard {q}, proposed {diverted.Landing} gap={Math.Sqrt(clearance)}/{need}");
                    }
                    RequireDiversion(destination.Landing);
                    if(seed==68231 && !compact && seat==0)
                    {
                        // The same dry lip once admitted a patrol inside
                        // the swept clearance. Use integer axis offsets so
                        // rounding an oblique normal cannot mask one mm.
                        var lip=destination.Landing;
                        bool tested=false;
                        foreach(var (x,y) in new[]{(1,0),(-1,0),(0,1),(0,-1)})
                        {
                            (int X,int Y) AtGap(int gap)=>(lip.X+x*gap,lip.Y+y*gap);
                            var clear=AtGap(need);
                            var overlap=AtGap(need-1);
                            if(!RidgeConvoy.Fits(map,Hull.Patrol,clear.X,clear.Y) ||
                                !RidgeConvoy.Fits(map,Hull.Patrol,overlap.X,overlap.Y)) continue;
                            bool CanLeave(int along,int across)
                            {
                                var step=destination.At(-destination.Step-along,across);
                                return RidgeConvoy.Clear(map,rider.Kind,lip.X,lip.Y,step.X,step.Y) &&
                                    !RidgeFleet.Obstructs(clear.X,clear.Y,lip.X,lip.Y,step.X,step.Y,need);
                            }
                            if(!RidgeGangway.Disperse(need,0,CanLeave)) continue;
                            v.Units=new[]{ferry,AtLip(6,Hull.Patrol,clear)};
                            Require(!Duel.FerryDecision(v).HasValue,$"{label} clear handoff rejected at {need} mm");
                            RequireDiversion(overlap);
                            tested=true;
                            break;
                        }
                        Require(tested,label+" no legal patrol pair at the handoff boundary");
                    }
                    // Both directions on each width, including the
                    // second compact departure. Keep an independent
                    // occupied draw on a second compact coastline.
                    if(seed==68231)
                    {
                        FerryPassage(chart,seat);
                        if(compact && seat==1)
                        {
                            var other=RidgeMap.Generate(905595137,true);
                            FerryPassage(other,seat,other.PairedDrawCount-1);
                        }
                    }
                    else if(seed==615 && !compact && seat==0)
                    {
                        // Narrow frontage can share one inland exit.
                        // Prove a paid crossing, not a second port claim.
                        FerryPassage(chart,seat);
                    }
                }
            }
        }
    }
}
