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
        // A purely cardinal enumeration loses every mainland slip on
        // 68231. Keep a mixed survey too. Revisit with the working face,
        // draft or vessel dimensions. No world scan is needed per tick.
        internal static void ObliqueBeaches()
        {
            foreach(int seed in new[]{68231,615})
            foreach(bool compact in new[]{false,true})
            {
                var map=RidgeMap.Generate(seed,compact).WithSites(Array.Empty<RidgeSite>());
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
                        destination.Region==1-bank,label+" loaded ferry has no real destination");
                }
            }
        }
    }
}
