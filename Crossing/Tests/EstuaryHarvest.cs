#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        internal bool HarvestStandOpen(int actor,(int X,int Y) at) => RidgeOpen(Find(actor)!,at.X,at.Y);

        // Start a short trip beside an almost exhausted shoal. Launch,
        // construction and dock denial have separate paid-order checks.
        internal int HarvestBoat(int seat,int node,ShoreSite site)
        {
            using var edit = new Scenario.Edit(this);
            var p=layout.Site(node);
            RidgeAdd(seat,Hull.Dock,(site.X,site.Y),heading:site.Heading);
            RefreshBuildings();
            // One complete pickup and a final seven-unit fragment.
            int raw=Config.SkimmerLoad+7;
            int initial=InitialDeposit(layout,Config,node,SeatCount);
            if(initial<raw) throw new InvalidOperationException("Insufficient shoal for the partial-load control");
            mined[node]=initial-raw;
            RefreshSeams();
            if(remaining[node]!=raw) throw new InvalidOperationException("Staged shoal did not retain the two loads");
            return RidgeAdd(seat,Hull.Skimmer,(p.X,p.Y)).Id;
        }
    }

    public static partial class DuelChecks
    {
        private const int HarvestTripSeconds=90, OffshoreRangeMm=40000, OffshoreTicks=2, FerryRangeMm=27000;

        // The pair switch must remove the source. HullPriority also needs
        // space for a two-leg return still over 40 m out after two ticks.
        private static (int Node,ShoreSite Shore) HarvestLane(Duel game,DuelView start)
        {
            int seat=start.Seat;
            var m=start.Layout;
            // Locate a physical fixture on the host. Neither fogged seat
            // may know the shoal before the collector is actually staged.
            var host=game.ResourceFixtureMap;
            var physical=game.OccupiedFixtureGround;
            var other=game.View(1-seat);
            var sea=m.Coast;
            var regions=sea.Shores.ToArray().Select(edge=>edge.Region).Distinct().ToArray();
            var reduced=Preset((GridField("shoalPairs"),1));
            int speed=start.Config.Speed(Hull.Skimmer,start.Own);
            // The second receipt must include the round trip and reload.
            double roundTrip=(HarvestTripSeconds-(double)start.Config.SkimmerTicks/Duel.Rate)*speed;
            for(int node=m.DrySites;node<m.SiteTotal;node++)
            {
                var p=host.Site(node);
                if(!m.Active(start.Config,node) || m.Active(reduced,node) || start.KnownSeam(node) ||
                   other.KnownSeam(node) || !sea.Navigable(p.X,p.Y)) continue;
                // A coarse beach sample can leave the apron behind a
                // cliff. Probe adjacent lip stations with the same public
                // snap, then require exact fit for the returned heading.
                const int step=RidgeMap.ReliefPitch/2;
                int radius=sea.DockFrontHalf/step;
                var lips=sea.Beaches(p.X,p.Y,true);
                var beaches=regions.SelectMany(region=>lips.Where(q=>q.Region==region))
                    .Where(q=>Battlefield.Length(p.X-q.X,p.Y-q.Y)<=
                        roundTrip/2+q.Pier.BerthDistance+sea.DockFrontHalf+step)
                    .OrderBy(q=>Battlefield.Length(p.X-q.Exit.X,p.Y-q.Exit.Y)).ToArray();
                foreach(int shift in Enumerable.Range(-radius,2*radius+1).OrderBy(i=>Math.Abs(i)))
                foreach(var lip in beaches)
                {
                    var at=lip.At(0,shift*step);
                    if(!sea.TryDock(at.X,at.Y,out var site,shift==0 ? 0 : step)) continue;
                    // Keep the inbound leg outside the slip. The near
                    // claim alone must delay the launch, not a collision.
                    double distance=Battlefield.Length(p.X-site.Exit.X,p.Y-site.Exit.Y);
                    if(distance<=OffshoreRangeMm+(double)OffshoreTicks*speed/Duel.Rate ||
                       2*(distance+site.Pier.ExitDistance-site.Pier.BerthDistance)>=roundTrip ||
                       site.Along(p.X,p.Y)<=site.Pier.ExitDistance || Math.Abs(site.Across(p.X,p.Y))<=1) continue;
                    var lot=RidgeSiting.Site(m,0,seat,Hull.Dock,site.X,site.Y,site.Heading);
                    if(!m.Fits(lot) || !physical.Fits(lot) || !RidgeSiting.WorkFaces(physical,lot).Any()) continue;
                    var built=physical.WithSites(physical.Structures.Append(lot).ToArray(),physical.Supports);
                    if(!RidgeFleet.CanLaunch(built,site,seat) ||
                       !RidgeFleet.Clear(built,seat,p.X,p.Y,site.Exit.X,site.Exit.Y)) continue;
                    Console.WriteLine($"Harvest berth {seat} node {node} shore {site.X},{site.Y} heading {site.Heading} approach {distance:F0} mm");
                    return (node,site);
                }
            }
            throw new InvalidOperationException($"No clear returning workboat berth on {m.Code} for seat {seat}");
        }

        internal static void EstuaryHarvest()
        {
            foreach(int seat in new[]{0,1})
            {
                var m=DirectedFrontage(RidgeMap.Generate(615,seat==1));
                var stock=RidgeConfig.Standard;
                int inland=RidgeLayout.MaxInlandSites-(RidgeMap.MaxHomelands-m.Homelands.Length);
                Require(m.Rich && m.Expanded && m.DrySites==inland+RidgeMap.MaxShoreSeams &&
                    m.SiteTotal==m.DrySites+RidgeMap.MaxWaterShoals &&
                    Enumerable.Range(0,inland).All(i=>!m.CoastNode(i)) &&
                    Enumerable.Range(inland,RidgeMap.MaxShoreSeams).All(i=>
                        m.CoastNode(i) && !m.WetNode(i) && m.Deposit(stock,i,RidgeCapacity.PairedSeats)==
                            ExpectedShore(stock,RidgeLayout.IsRare(m.Site(i).Type))),
                    "Coastal resources diluted inland seams or changed dry budgets");
                // Nominal material classes alternate in storage. They do
                // not describe discovery, geography or a harvesting right.
                Require(Enumerable.Range(m.DrySites,RidgeMap.MaxWaterShoals).All(i=>
                    m.WetNode(i) && m.Deposit(stock,i,RidgeCapacity.PairedSeats)==ExpectedShoal(stock) &&
                    m.Site(i).Bank==(i-m.DrySites)%RidgeMap.Banks && !RidgeLayout.IsRare(m.Site(i).Type)),
                    "Wrong independent shoal budgets or material");
                var open=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                    Preset((GridField("fog"),0)),false,m);
                Require(open.Apply(0,Ready) && open.Apply(1,Ready),"Open water readiness");
                var packet=ShelterPacket(open,seat);
                Require(packet.Remaining.Length==m.SiteTotal && packet.Observed(m.SiteTotal-1) &&
                    packet.Remaining[m.SiteTotal-1]==ExpectedShoal(stock),
                    "Last shoal missing from seat packet");

                var cfg=Preset((GridField("frontierReserve"),0),(GridField("worksEnabled"),0),(GridField("weatherTicks"),0),
                    (GridField("shoalAlloy"),500),(GridField("skimmerTicks"),15),
                    (GridField("renewTicks"),30),(GridField("gatherTicks"),15));
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,m);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Harvest readiness");
                var start=d.View(seat);
                int worker=Own(d,seat,Hull.Worker).Id;
                Require(d.ResourceFixtureMap.SameDeposits(m),"Staged control changed the realized deposits");
                const int middle=RidgeLayout.SlotCount/2;
                int rare=Enumerable.Range(inland,RidgeMap.MaxShoreSeams)
                    .First(i=>m.Active(cfg,i) && RidgeLayout.IsRare(m.Site(i).Type) && !start.KnownSeam(i) &&
                        d.HarvestStandOpen(worker,m.PickupAt(i,middle)));
                var (wet,shore)=HarvestLane(d,start);
                Require(!start.Observed(rare) && !start.Observed(wet) &&
                    !start.Layout.TrySite(rare,out _) && !start.Layout.TrySite(wet,out _) &&
                    start.Remaining[rare]==-1 && start.Remaining[wet]==-1 &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,worker,rare)),
                    "An unobserved coast became a private seam");
                d.StageReach(worker,m.PickupAt(rare,middle));
                int boat=d.HarvestBoat(seat,wet,shore);
                Contact Ship()=>Actor(d,seat,boat);
                int Cargo()=>d.CrewStepSample(boat,worker).Cargo;
                var discovered=d.View(seat);
                int hidden=Enumerable.Range(m.DrySites,RidgeMap.MaxWaterShoals)
                    .First(i=>m.Active(cfg,i) && !discovered.KnownSeam(i));
                Require(!discovered.Layout.TrySite(hidden,out _) && discovered.Remaining[hidden]==-1,
                    "An undiscovered active shoal disclosed its geometry or reserve");
                Require(discovered.Observed(rare) && discovered.Observed(wet) &&
                    discovered.Layout.Site(wet)==m.Site(wet) && discovered.Layout.Site(rare)==m.Site(rare) &&
                    d.View(1-seat).Remaining[wet]==-1 &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,worker,wet)) &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,boat,rare)) &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,boat,hidden)),
                    "Cross-role or unseen gathering");
                using var gameplay=Scenario.TimedGameplay(d,$"harvest/seat-{seat}");
                Order(d,seat,Maneuver.Gather,worker,rare);
                Order(d,seat,Maneuver.Gather,boat,wet);
                d.Step();
                Require(Ship().WorkTicks==14 && Actor(d,seat,worker).WorkTicks>0,"No work started");
                Adjust(d,GridField("coastSeams"),1);
                Adjust(d,GridField("shoalPairs"),1);
                var closed=d.View(seat);
                Require(Ship().NodeId<0 && Actor(d,seat,worker).NodeId<0 &&
                    d.SeamStock(wet)==0 && d.SeamStock(rare)==0 &&
                    closed.Remaining[wet]==-1 && closed.Remaining[rare]==-1 &&
                    !closed.Layout.TrySite(wet,out _) && !closed.Layout.TrySite(rare,out _),
                    "A disabled site kept an empty claimant");
                Adjust(d,GridField("coastSeams"),2);
                Adjust(d,GridField("shoalPairs"),3);
                Require(d.View(seat).Remaining[wet]==47,"Switching pairs restored spent ore");
                Order(d,seat,Maneuver.Gather,worker,rare);
                Order(d,seat,Maneuver.Gather,boat,wet);
                Advance(d,14);
                Adjust(d,GridField("skimmerLoad"),20);
                Adjust(d,GridField("skimmerTicks"),30);
                Order(d,seat,Maneuver.Gather,boat,wet);
                Require(Ship().WorkTicks==1 && Cargo()==0 && d.View(seat).Remaining[wet]==47,
                    "Stale quote or early extraction");
                d.Step();
                var carrying=Actor(d,seat,worker);
                Require(carrying.Cargo==cfg.Load(true) && carrying.CargoKind==1 &&
                    Cargo()==40 && Ship().State==Work.Return && d.View(seat).Stock==start.Stock &&
                    d.View(seat).Remaining[wet]==7,"Load changed or credited at pickup");
                Order(d,seat,Maneuver.Stop,worker);
                Order(d,seat,Maneuver.Stop,boat);
                int excavated=d.View(seat).Remaining[rare];
                Advance(d,30);
                Require(d.View(seat).Remaining[rare]==excavated+1 && d.View(seat).Remaining[wet]==7 &&
                    Ship().NodeId==wet && Cargo()==40,"Sea renewal, missing land renewal or hidden load");
                Adjust(d,GridField("shoalAlloy"),600);
                Require(d.View(seat).Remaining[wet]==107,"Raw stock edit forgot previous mining");
                Adjust(d,GridField("shoalAlloy"),500);
                Order(d,seat,Maneuver.Gather,boat,wet);
                void Receipt(int sum)
                {
                    Until(d,HarvestTripSeconds*Duel.Rate,()=>Cargo()==0,"Skimmer did not return");
                    Require(At(Ship(),shore.Berth) && d.View(seat).Stock==start.Stock+sum &&
                        d.View(seat).Delivered==sum,"Off-berth credit or wrong delivery total");
                }
                Receipt(40);
                Until(d,HarvestTripSeconds*Duel.Rate,()=>
                {
                    var p=d.CrewStepSample(boat,worker);
                    return (p.X,p.Y)==(m.Site(wet).X,m.Site(wet).Y);
                },"No repeat voyage");
                Require(Ship().WorkTicks==29,"Next pickup ignored revised duration");
                Advance(d,29);
                Require(Cargo()==7 && d.View(seat).Remaining[wet]==0 &&
                    d.View(seat).Stock==start.Stock+40,"Partial load lost, duplicated or credited early");
                Adjust(d,GridField("shoalPairs"),1);
                Order(d,seat,Maneuver.Stop,boat);
                Order(d,seat,Maneuver.Gather,boat,wet);
                Receipt(47);
                var leave=Ship();
                Require(leave.State==Work.Move && leave.NodeId<0,"Collector held the empty launch lane");
                if(seat==0)
                {
                    Until(d,60*Duel.Rate,()=>
                    {
                        var p=d.CrewStepSample(boat,worker);
                        return (p.X,p.Y)==(leave.TargetX,leave.TargetY);
                    },"No physical departure");
                    long dx=leave.TargetX-shore.Exit.X,dy=leave.TargetY-shore.Exit.Y;
                    Require(dx*dx+dy*dy>=19002L*19002L,"Hull still blocks the launch");
                }
                else Order(d,seat,Maneuver.Stop,boat);
                Adjust(d,GridField("shoalPairs"),3);
                Adjust(d,GridField("fog"),0);
                Advance(d,31);
                Require(d.View(seat).Remaining[wet]==0 && d.View(seat).Stock==start.Stock+47 &&
                    Ship().NodeId<0 && (seat==0 || At(Ship(),shore.Berth)) &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,boat,wet)),
                    "Exhausted shoal paid or reopened");
                Scenario.ObserveOutcome($"harvest/seat-{seat}",
                    new { Seat=seat, m.SurveyStamp, MapSpan=m.Span, d.Tick, Worker=worker, Boat=boat, Shoal=wet,
                         Delivered=d.View(seat).Delivered, Reserve=d.View(seat).Remaining[wet], Cargo=Cargo() }, casePrefix: "ESTUARY.");
                Console.WriteLine($"PASS Estuary harvest seat {seat} {m.SiteTotal} sites, dry renewal, finite sea, quoted 40+7 at berth");
            }
        }
    }
}
