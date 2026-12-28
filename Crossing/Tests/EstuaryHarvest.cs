#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Start a short trip beside an almost exhausted shoal. Launch,
        // construction and dock denial have separate paid-order checks.
        internal (int Id, ShoreSite Shore) HarvestBoat(int seat,int node)
        {
            using var edit = new Scenario.Edit(this);
            var sea=layout.Coast;
            var p=layout.Site(node);
            foreach(var edge in sea.Shores)
            {
                if(edge.Region!=seat || edge.Length<2*sea.Pier.DockHalf) continue;
                // The closest point on this beach may put the dry corner in
                // a grove. Search the same lateral window for a real opening.
                int low=sea.Pier.DockHalf, high=edge.Length-low;
                int lateral=(p.Y-edge.Y)*edge.DX-(p.X-edge.X)*edge.DY;
                int nearest=Math.Clamp(lateral,low,high);
                for(int probe=0;probe<=144;probe++)
                {
                    int along=nearest+(probe%2==0?probe/2:-(probe+1)/2)*250;
                    if(along<low || along>high) continue;
                    var at=edge.At(along);
                    if(Math.Abs(along-lateral)>18000 || !sea.TryDock(at.X,at.Y,out var site) ||
                       !sea.Clear(p.X,p.Y,site.Exit.X,site.Exit.Y) ||
                       !RidgeSiting.FitsDock(layout,RidgeSiting.Site(layout,0,seat,Hull.Dock,site.X,site.Y,site.Heading))) continue;
                    Console.WriteLine($"Harvest berth {seat}: shore {site.X},{site.Y} lateral {along-lateral}mm");
                    RidgeAdd(seat,Hull.Dock,(site.X,site.Y),heading:site.Heading);
                    RefreshBuildings();
                    mined[node]=453;
                    RefreshSeams();
                    return (RidgeAdd(seat,Hull.Skimmer,(p.X,p.Y)).Id,site);
                }
            }
            throw new InvalidOperationException("No clear outer mainland workboat berth");
        }
    }

    public static partial class DuelChecks
    {
        internal static void EstuaryHarvest()
        {
            foreach(int seat in new[]{0,1})
            {
                var m=RidgeMap.Generate(615,seat==1);
                var stock=RidgeConfig.Standard;
                Require(m.DrySites==RidgeLayout.MaxInlandSites+RidgeMap.MaxShoreSeams &&
                    m.SiteTotal==RidgeLayout.MaxSites &&
                    Enumerable.Range(0,RidgeLayout.MaxInlandSites).All(i=>!m.CoastNode(i)) &&
                    Enumerable.Range(RidgeLayout.MaxInlandSites,RidgeMap.MaxShoreSeams).All(i=>
                        m.CoastNode(i) && !m.WetNode(i) && m.Deposit(stock,i)==
                            (RidgeLayout.IsRare(m.Site(i).Type) ? stock.CoastRare : stock.CoastAlloy)),
                    "Coastal resources diluted inland seams or changed dry budgets");
                Require(Enumerable.Range(m.DrySites,RidgeMap.MaxWaterShoals).All(i=>
                    m.WetNode(i) && m.Deposit(stock,i)==stock.ShoalAlloy &&
                    m.Site(i).Seat==(i-m.DrySites)%RidgeMap.Banks && !RidgeLayout.IsRare(m.Site(i).Type)),
                    "Wrong independent shoal budgets or material");
                var open=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                    Preset((GridField("fog"),0)),false,m);
                Require(open.Apply(0,Ready) && open.Apply(1,Ready),"Open water readiness");
                var packet=ShelterPacket(open,seat);
                Require(packet.Remaining.Length==m.SiteTotal && packet.Observed(m.SiteTotal-1) &&
                    packet.Remaining[m.SiteTotal-1]==stock.ShoalAlloy,
                    "Last shoal missing from seat packet");

                var cfg=Preset((GridField("worksEnabled"),0),(GridField("weatherTicks"),0),
                    (GridField("shoalAlloy"),500),(GridField("skimmerTicks"),15),
                    (GridField("renewTicks"),30),(GridField("gatherTicks"),15));
                var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,true,m);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Harvest readiness");
                var start=d.View(seat);
                int worker=Own(d,seat,Hull.Worker).Id;
                int rare=Enumerable.Range(RidgeLayout.MaxInlandSites,RidgeMap.MaxShoreSeams)
                    .First(i=>m.Site(i).Seat==seat && RidgeLayout.IsRare(m.Site(i).Type) && !start.Observed(i));
                int wet=m.DrySites+RidgeMap.Banks+seat;
                Require(!start.Observed(rare) && !start.Observed(wet) &&
                    start.Remaining[rare]==-1 && start.Remaining[wet]==-1 &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,worker,rare)),
                    "An unobserved coast became a private seam");
                d.StageReach(worker,m.PickupAt(rare,2));
                var (boat,shore)=d.HarvestBoat(seat,wet);
                Contact Ship()=>Actor(d,seat,boat);
                int Cargo()=>d.CrewStepSample(boat,worker).Cargo;
                int hidden=Enumerable.Range(m.DrySites,RidgeMap.MaxWaterShoals)
                    .First(i=>m.Site(i).Seat==seat && !d.View(seat).Observed(i));
                Require(d.View(seat).Observed(rare) && d.View(seat).Observed(wet) &&
                    d.View(1-seat).Remaining[wet]==-1 &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,worker,wet)) &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,boat,rare)) &&
                    !d.Apply(seat,new Directive(Maneuver.Gather,boat,hidden)),
                    "Cross-role or unseen gathering");
                Order(d,seat,Maneuver.Gather,worker,rare);
                Order(d,seat,Maneuver.Gather,boat,wet);
                d.Step();
                Require(Ship().WorkTicks==14 && Actor(d,seat,worker).WorkTicks>0,"No work started");
                Adjust(d,GridField("coastSeams"),1);
                Adjust(d,GridField("shoalPairs"),1);
                Require(Ship().NodeId<0 && Actor(d,seat,worker).NodeId<0 &&
                    d.View(seat).Remaining[wet]==0 && d.View(seat).Remaining[rare]==0,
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
                    Until(d,90*Duel.Rate,()=>Cargo()==0,"Skimmer did not return");
                    Require(At(Ship(),shore.Berth) && d.View(seat).Stock==start.Stock+sum &&
                        d.View(seat).Delivered==sum,"Off-berth credit or wrong delivery total");
                }
                Receipt(40);
                Until(d,90*Duel.Rate,()=>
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
                Console.WriteLine($"PASS Estuary harvest bank {seat} {m.SiteTotal} sites, dry renewal, finite sea, quoted 40+7 at berth");
            }
        }
    }
}
