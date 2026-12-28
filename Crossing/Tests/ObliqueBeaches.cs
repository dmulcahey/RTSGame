#nullable enable
using System;
using System.Linq;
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
        // just the proposal. One production launch per bank and width.
        // Revisit the two-width bound when the chart or fleet scale changes.
        private static void FerryPassage(RidgeMap chart,int seat)
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0));
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,chart);
            var start=d.View(seat);
            var map=start.Layout;
            var sea=map.Coast;
            int bank=start.BankOf(seat);
            var patrol=Own(d,seat,Hull.Patrol);
            var hand=Own(d,seat,Hull.Worker);
            var tag=$"Ferry {map.Code} seat {seat}";

            // Pay for a real departure. Start the patrol at an accessible
            // inlet near the channel. Do not prescribe its pickup or exit.
            var ramps=sea.Beaches(bank,OriginX,map.ShelfTop,false)
                .Where(p=>(p.Landing.X<map.MainCourse(p.Landing.Y))==(bank==0) &&
                    RidgeFleet.TryLanding(map,p.X,p.Y,out _) &&
                    RidgeHomestead.CanPlaceCrew(start,patrol.Id,p.Landing.X,p.Landing.Y))
                .OrderBy(p=>Math.Abs(p.X-OriginX));
            var ports=sea.Beaches(bank,OriginX,map.ShelfTop,true)
                .Where(p=>RidgeFleet.CanLaunch(map,p,seat))
                .Select(p=>(p,lot:RidgeSiting.Site(map,0,seat,Hull.Dock,p.X,p.Y,p.Heading,bank)))
                .Where(c=>map.Fits(c.lot))
                .SelectMany(c=>RidgeSiting.WorkFaces(map,c.lot)
                    .Where(q=>RidgeHomestead.CanPlaceCrew(start,hand.Id,q.X,q.Y))
                    .Take(1).Select(q=>(c.p,c.lot,q))).ToArray();
            (ShoreSite Port,(int X,int Y) Face,ShoreSite Ramp) Departure()
            {
                foreach(var ramp in ramps)
                foreach(var (p,lot,q) in ports.OrderBy(c=>Battlefield.Length(c.p.X-ramp.X,c.p.Y-ramp.Y)))
                {
                    var stop=ramp.LandingBerth;
                    if(lot.Distance(ramp.Landing.X,ramp.Landing.Y)>=map.Marine.Separation &&
                        !RidgeFleet.InApproach(p,stop.X,stop.Y) &&
                        RidgeFleet.Clear(map,seat,p.Exit.X,p.Exit.Y,stop.X,stop.Y)) return (p,q,ramp);
                }
                throw new InvalidOperationException(tag+" missing paid departure");
            }
            var (port,face,ramp)=Departure();
            PlaceBridgeCrew(d,seat,hand.Id,face.X,face.Y);
            PlaceBridgeCrew(d,seat,patrol.Id,ramp.Landing.X,ramp.Landing.Y);
            Scenario.Order(d,0,Ready);
            Scenario.Order(d,1,Ready);
            d.Step();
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
                voyage.Unit==ship.Id && goal.Region==1-bank,tag+" incorrect shore");
            var lip=goal.Landing;
            Require((lip.X<map.MainCourse(lip.Y))!=(bank==0) && !sea.Wet(lip.X,lip.Y) &&
                RidgeConvoy.Fits(aboard.Layout,Hull.Patrol,lip.X,lip.Y),tag+" inaccessible landing "+lip);
            // Check every legal lip on this bank independently. The
            // surveyed district need not reach the sea on either width.
            bool connected=map.MainlandAccess(1-bank,lip.X,lip.Y);
            if(!connected)
                Require(!sea.Beaches(1-bank,ship.X,ship.Y,false).Any(p=>
                    (p.Landing.X<map.MainCourse(p.Landing.Y))!=(bank==0) &&
                    map.MainlandAccess(1-bank,p.Landing.X,p.Landing.Y) &&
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
            // Issue a real follow-through order. A turn at the gangway
            // alone cannot prove a patrol can make progress inland.
            var v=d.View(seat);
            rider=Actor(d,seat,patrol.Id);
            int depth=connected ? RidgeMap.AccessPitch : RidgeAdvance.Sight(v,Hull.Patrol);
            var leg=Enumerable.Range(-1,3).Select(i=>goal.At(-goal.Step-depth,i*depth))
                .Where(q=>(q.X<map.MainCourse(q.Y))!=(bank==0) &&
                    (!connected || map.MainlandAccess(1-bank,q.X,q.Y)) &&
                    RidgeConvoy.Clear(v.Layout,Hull.Patrol,rider.X,rider.Y,q.X,q.Y))
                .OrderBy(q=>Battlefield.Length(q.X-rider.X,q.Y-rider.Y)).ToArray();
            Require(leg.Length!=0,tag+" no onward route at "+lip);
            var dest=leg[0];
            Order(d,seat,Maneuver.March,patrol.Id,dest.X,dest.Y);
            int ticks=(int)Math.Ceiling(Battlefield.Length(dest.X-rider.X,dest.Y-rider.Y)*Duel.Rate/(double)rider.Speed);
            Until(d,ticks+Duel.Rate,()=>At(Actor(d,seat,patrol.Id),dest),tag+" inland march");
            Console.WriteLine($"PASS {tag} paid ship {ship.Id}, guard {patrol.Id}, landed {lip} and reached {dest} mainland={connected} at {d.Tick}");
        }

        // A purely cardinal enumeration loses every mainland slip on
        // 68231. Keep a mixed survey too. Revisit with the working face,
        // draft or vessel dimensions. No world scan is needed per tick.
        internal static void ObliqueBeaches()
        {
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            {
                var chart=RidgeMap.Generate(seed,compact);
                var map=chart.WithSites(Array.Empty<RidgeSite>());
                var sea=map.Coast;
                for(int bank=0;bank<RidgeMap.Banks;bank++)
                {
                    var home=map.Pad(Candidate(bank,0));
                    bool Cut(ShoreSite p)=>p.Region==bank && p.DX!=0 && p.DY!=0;
                    var docks=sea.Beaches(bank,home.X,home.Y,true).Where(Cut)
                        .Where(p=>RidgeFleet.CanLaunch(map,p,bank) && !map.Blocked(p.Service.X,p.Service.Y) &&
                           map.Fits(RidgeSiting.Site(map,0,bank,Hull.Dock,p.X,p.Y,p.Heading))).ToArray();
                    var beaches=sea.Beaches(bank,home.X,home.Y,false).Where(Cut)
                        .Where(p=>RidgeFleet.TryLanding(map,p.X,p.Y,out _)).ToArray();
                    var label=$"{seed}/{compact}/{bank}";
                    Console.WriteLine($"Oblique {label} docks={docks.Length} beaches={beaches.Length}");
                    Require(docks.Length>0 && beaches.Length>0,label+" no viable oblique frontage");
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
                    foreach(var p in docks)
                    {
                        var lot=RidgeSiting.Site(map,0,bank,Hull.Dock,p.X,p.Y,p.Heading);
                        var reverse=(p.Heading+RidgeHeading.HalfTurn)%RidgeHeading.Turn;
                        var offshore=p.At(p.Pier.BerthDistance);
                        Require(RidgeSiting.TryShore(map,lot,out var lip) && lip.Berth==p.Berth && lip.Service==p.Service &&
                            !sea.TryDock(p.X,p.Y,out _,heading:reverse) &&
                            !sea.TryDock(offshore.X,offshore.Y,out _),label+" dock bearing or exact lip");
                    }
                    var a=docks[0];
                    CoastSweep(sea,a.Berth,label);
                    CoastSweep(sea,beaches[0].LandingBerth,label);
                    // Place two hands on separate clear service points. No
                    // opposing reports, private reserves or synthesized sites.
                    var config=RidgeConfig.Standard;
                    var v=new DuelView{Seat=bank,Layout=map,Config=config,Stock=config.Price(Hull.Dock)}
                        .WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
                    Contact Hand(int id,ShoreSite p)=>new Contact{Id=id,Seat=bank,Kind=Hull.Worker,
                        Speed=config.Speed(Hull.Worker,v.Own),Health=config.Hits(Hull.Worker),
                        X=p.Service.X,Y=p.Service.Y,State=Work.Idle};
                    v.Units=new[]{Hand(1,a),Hand(2,docks[^1])};
                    var order=Duel.CoastalDecision(v);
                    Require(order.HasValue,label+" no coastal work assigned");
                    var job=order!.Value;
                    var crew=v.ReportedContact(job.Unit)!;
                    Require(sea.TryDock(job.X,job.Y,out var berth,heading:job.Heading) && berth.Region==bank &&
                        RidgeFleet.CanLaunch(map,berth,bank) &&
                        RidgeSiting.Probe(v,job.Unit,Hull.Dock,job.X,job.Y,job.Heading).Length==0 &&
                        RidgeSiting.WorkFaces(map,RidgeSiting.Site(map,0,bank,Hull.Dock,job.X,job.Y,job.Heading))
                            .Any(q=>map.Route(crew.X,crew.Y,q.X,q.Y)!=null),label+" AI could not reach or launch");
                    v.Stock=0;
                    Require(!Duel.CoastalDecision(v).HasValue,label+" AI spent unavailable alloy");

                    // Pilot, passenger and the reserve patrol have distinct
                    // roles. A lone patrol must not abandon the home bank.
                    Contact AtLip(int id,Hull kind,(int X,int Y) p)=>new Contact{Id=id,Seat=bank,Kind=kind,
                        Speed=config.Speed(kind,v.Own),Health=config.Hits(kind),X=p.X,Y=p.Y,State=Work.Idle};
                    var front=beaches.First(p=>(p.Landing.X<map.MainCourse(p.Landing.Y))==(bank==0));
                    var ferry=AtLip(3,Hull.Ferry,front.LandingBerth);
                    var rider=AtLip(4,Hull.Patrol,front.Landing);
                    var reserve=AtLip(5,Hull.Patrol,beaches.Last(p=>(p.Landing.X<map.MainCourse(p.Landing.Y))==(bank==0)).Landing);
                    v.Units=new[]{ferry,rider};
                    Require(!Duel.FerryDecision(v).HasValue,label+" lone guard boarded");
                    v.Units=new[]{ferry,rider,reserve};
                    var board=Duel.FerryDecision(v);
                    Require(board.HasValue && board.Value.Action==Maneuver.Shelter &&
                        board.Value.X==ferry.Id && board.Value.Unit==rider.Id,label+" no pick-up at angled ramp");
                    var remote=sea.Beaches(1-bank,home.X,home.Y,false).First(p=>
                    {
                        var seaStop=p.At(p.Marine.FerryDistance+p.Marine.Separation);
                        return RidgeFleet.TryLanding(map,p.X,p.Y,out _) &&
                            sea.Clear(seaStop.X,seaStop.Y,p.LandingBerth.X,p.LandingBerth.Y);
                    });
                    ferry=AtLip(3,Hull.Ferry,remote.At(remote.Marine.FerryDistance+remote.Marine.Separation));
                    v.Units=new[]{ferry};
                    v.Residents=new[]{new Resident{Id=rider.Id,Host=ferry.Id,Kind=rider.Kind}};
                    var land=Duel.FerryDecision(v);
                    Require(land.HasValue && land.Value.Unit==ferry.Id && land.Value.Action==Maneuver.Land &&
                        RidgeFleet.TryLanding(map,land.Value.X,land.Value.Y,out var destination) &&
                        destination.Region==1-bank &&
                        (destination.Landing.X<map.MainCourse(destination.Landing.Y))!=(bank==0) &&
                        RidgeConvoy.Fits(map,Hull.Patrol,destination.Landing.X,destination.Landing.Y),
                        label+" loaded ferry has no usable destination");
                    if(seed==68231) FerryPassage(chart,bank);
                }
            }
        }
    }
}
