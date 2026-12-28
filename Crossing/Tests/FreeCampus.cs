#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Use off-grid destinations away from the opening campus. Actor
        // staging shortens the walks; all orders and settlement are public.
        internal static void FreeCampus()
        {
            var cfg=Preset((GridField("startAlloy"),500),(GridField("worksSeat"),30),
                (GridField("worksBuild"),30),(GridField("worksSpeed"),4500),
                (GridField("worksHP"),50),(GridField("worksRecovery"),65),
                (GridField("Heavy.damage"),48),(GridField("siege"),200));
            foreach(int seat in new[]{0,1})
            {
                int rival=1-seat;
                var board=RidgeMap.Generate(68231,seat!=0);
                Duel Start(Side faction)
                {
                    var west=seat==0?faction:faction==Side.FarShore?Side.Custodians:Side.FarShore;
                    var d=Scenario.Open(Arena.Ridge,west,Side.FarShore,cfg,false,board,0,freePlacement:true);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Free works readiness");
                    return d;
                }

                var shop=Start(Side.FarShore);
                var first=shop.View(seat);
                var source=first.HomeWorks.Point(first.Layout,seat);
                int sign=seat==0?-1:1;
                // Probe the outermost source so another seam cannot cover the rejected millimetre.
                var seam=Enumerable.Range(SiteCount,board.DrySites-SiteCount).Select(i=>board.Site(i))
                    .Where(p=>p.Seat==seat && !IsRare(p.Type)).OrderByDescending(p=>sign*p.X).First();
                int edge=seam.X+sign*board.Scale.Get("FS-Anchored").Width;
                Require(CampusReport.PrimeAt(board,edge,seam.Y) &&
                    !CampusReport.PrimeAt(board,edge+sign,seam.Y),"Geology radius");
                var p=board.SurveyPoint(seat,149137,198743);
                var drive=new Directive(Maneuver.SiteWorks,0,p.X,p.Y);
                var unseen=SeatPacket(shop.View(rival));
                Require(first.Layout.FreePlacement && first.HomeWorks.Width(Side.FarShore)==26000 &&
                    CampusReport.Preview(first,0,p.X,p.Y)=="" && CampusReport.AnchorPreview(first,p.X,p.Y)=="" &&
                    !shop.Apply(rival,drive) && !shop.Apply(seat,new Directive(Maneuver.SiteWorks,0,OriginX,p.Y)) &&
                    !shop.Apply(seat,new Directive(Maneuver.SiteWorks,0,int.MinValue,int.MaxValue)) &&
                    shop.Apply(seat,drive) && !shop.Apply(seat,drive),"Free shop destinations");
                var travel=ShelterPacket(shop,seat).HomeWorks;
                Require((travel.TargetX,travel.TargetY)==p && (travel.X,travel.Y)==source &&
                    SeatPacket(shop.View(rival)).SequenceEqual(unseen),"Shop order changed real position or leaked a private destination");
                Advance(shop,5);
                Order(shop,seat,Maneuver.Found,0,3);
                var stop=shop.View(seat).HomeWorks;
                Require(stop.Phase==SitePhase.Cold && stop.Point(first.Layout,seat)!=source &&
                    stop.TargetX==0 && stop.TargetY==0,"Shop stop");
                Order(shop,seat,Maneuver.Found,0,7);
                Advance(shop,8);
                Require(shop.View(seat).HomeWorks.Point(first.Layout,seat)==source,"Free shop reversal");
                Order(shop,seat,Maneuver.SiteWorks,0,p.X,p.Y);
                Until(shop,185,()=>shop.View(seat).HomeWorks.Phase==SitePhase.Cold,"Free shop travel");
                Require(shop.View(seat).HomeWorks.Point(first.Layout,seat)==p,"Shop missed the requested coordinates");
                Order(shop,seat,Maneuver.Found,0,1);
                Advance(shop,30);
                var active=ShelterPacket(shop,seat).HomeWorks;
                Require(active.Committed && active.Rack==cfg.WorksStock && active.Width(Side.FarShore)==35000 &&
                    active.Point(first.Layout,seat)==p && !shop.Apply(seat,drive),"Free shop ring or reserve");
                var door=active.Door(first.Layout,seat);
                int heavy=shop.SpanFixture(rival,Hull.Heavy,0,door.X-OriginX,door.Y-board.MainY);
                var spotted=ShelterPacket(shop,rival).WorksFor(seat);
                Require((spotted.X,spotted.Y)==p && spotted.TargetX==0 && spotted.TargetY==0 &&
                    spotted.Rack==0 && spotted.Builder==0,"Observed shop reports private fields");
                Order(shop,rival,Maneuver.Found,heavy,5);
                shop.Step();
                Require(shop.View(seat).HomeWorks.Phase==SitePhase.Disabled,"Off-bay attack");
                shop.StageReach(heavy,board.SurveyPoint(rival,170000,150000));
                int repair=Own(shop,seat,Hull.Worker).Id;
                shop.StageReach(repair,door);
                Order(shop,seat,Maneuver.Found,repair,4);
                Advance(shop,30);
                var restored=shop.View(seat);
                Require(restored.HomeWorks.Online && restored.HomeWorks.Point(restored.Layout,seat)==p &&
                    restored.HomeWorks.Rack==active.Rack && restored.Stock==435,"Off-bay recovery changed site or paid twice");

                // An unseen blocker along the journey must stop the folded
                // hull at contact without refusing the remote destination.
                var blocked=Start(Side.FarShore);
                var obstacle=board.SurveyPoint(seat,140833,198743);
                var far=board.SurveyPoint(seat,107621,198743);
                blocked.SpanFixture(rival,Hull.Worker,0,obstacle.X-OriginX,obstacle.Y-board.MainY);
                Order(blocked,seat,Maneuver.SiteWorks,0,far.X,far.Y);
                Advance(blocked,170);
                var held=blocked.View(seat).HomeWorks;
                Require(held.Phase==SitePhase.Cold && Math.Abs(held.X-obstacle.X)>14150 &&
                    Math.Abs(held.X-obstacle.X)<=14300 && held.TargetX==0,"Folded shop crossed a worker or stopped remotely");

                var cu=Start(Side.Custodians);
                var original=cu.View(seat);
                int worker=Own(cu,seat,Hull.Worker).Id;
                var target=board.SurveyPoint(seat,166483,196729);
                var buy=new Directive(Maneuver.SiteWorks,worker,target.X,target.Y);
                var clear=SeatPacket(cu.View(rival));
                Require(CampusReport.Preview(original,worker,target.X,target.Y)=="" &&
                    !cu.Apply(rival,buy) && cu.Apply(seat,buy) && !cu.Apply(seat,buy),"Free plant request");
                var pending=ShelterPacket(cu,seat);
                Require(pending.HomeWorks.Pending && !pending.HomeWorks.Independent &&
                    (pending.HomeWorks.TargetX,pending.HomeWorks.TargetY)==target &&
                    pending.HomeWorks.Point(pending.Layout,seat)==original.HomeWorks.Point(original.Layout,seat) &&
                    pending.Stock==240 && SeatPacket(cu.View(rival)).SequenceEqual(clear),"Plant escrow, preclaim or target leak");
                Order(cu,seat,Maneuver.Found,0,3);
                Require(cu.View(seat).Stock==500 && !cu.Apply(seat,new Directive(Maneuver.Found,0,3)),
                    "Cancelled plant paid twice");
                var work=pending.HomeWorks.Door(pending.Layout,seat);
                cu.StageReach(worker,work);
                Require(cu.Apply(seat,buy),"Plant second attempt");
                int blocker=cu.SpanFixture(rival,Hull.Worker,0,target.X-OriginX,target.Y-board.MainY);
                cu.Step();
                Require(cu.View(seat).Stock==500 && cu.View(seat).HomeWorks.Phase==SitePhase.Cold &&
                    !cu.View(seat).HomeWorks.Pending,"Occupied plant consumed escrow or retained its worker");
                cu.StageReach(blocker,board.SurveyPoint(rival,170000,150000));
                Require(cu.Apply(seat,buy),"Plant clearance retry");
                Advance(cu,30);
                var built=ShelterPacket(cu,seat);
                Require(built.HomeWorks.Phase==SitePhase.Isolated && built.Stock==240 && built.HomeWorks.Independent &&
                    built.HomeWorks.Point(built.Layout,seat)==target && built.HomeWorks.TargetX==0 && !built.HomeWorks.Pending &&
                    built.HomeWorks.Width(Side.Custodians)==32000 && built.HomeWorks.Depth(Side.Custodians)==24000,
                    "Plant centre, dimensions or one-time settlement");

                Console.WriteLine($"PASS free works bank {seat} independent XY, hidden orders, real swept stop, 35 m ring, attack, rebuild and plant escrow");
            }
        }
    }
}
