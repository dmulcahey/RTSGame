#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Price the issued route, independent of movement execution.
        // The destination can be off-axis and require several corners.
        internal int ShopDriveTicks(int seat)
        {
            var path=shopTrips[seat] ?? throw new InvalidOperationException("Missing issued shop path");
            double x=path.X,y=path.Y,millimetres=0;
            foreach(var point in path.Turns)
            {
                millimetres+=Battlefield.Length(point.X-x,point.Y-y);
                x=point.X; y=point.Y;
            }
            return checked((int)Math.Ceiling(millimetres*Rate/Config.WorksSpeed));
        }
    }

    public static partial class DuelChecks
    {
        private static RidgeMap ShopSurvey(int seat) => InvestmentGround(seat,Side.FarShore).WithPrivateDeposits();

        private static int DriveTicks(RidgeConfig cfg,(int X,int Y) from,(int X,int Y) to) =>
            (int)Math.Ceiling(Battlefield.Length(to.X-from.X,to.Y-from.Y)*Duel.Rate/cfg.WorksSpeed);

        private static (int X,int Y) FreeBerth(Duel game,int seat)
        {
            var v=game.View(seat);
            var m=v.Layout;
            var rig=v.HomeWorks.Footprint(seat,v.Own);
            var occupied=game.ResourceFixtureMap;
            int pitch=RidgeMap.ReliefPitch;
            // Keep an off-grid destination. Require a free drive, a full
            // foundation and a usable face for the real attack and repair.
            for(int r=1;r*pitch<=m.Scale.Get("FS-Anchored").Width;r++)
            for(int dx=-r;dx<=r;dx++)
            for(int dy=-r;dy<=r;dy++)
            {
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=r) continue;
                int x=rig.X+dx*pitch+1,y=rig.Y+dy*pitch-1;
                var sweep=Duel.ShopSweep(rig,x,y);
                if(CampusReport.PrimeAt(occupied,x,y) || CampusReport.AnchorPreview(v,x,y)!="" ||
                    !m.Survey.TimberClear(sweep) || !m.Fits(sweep) || !occupied.Fits(sweep) ||
                    !game.IndustrialFootprintClear(sweep)) continue;
                var door=CampusReport.DoorAt(m,v.Own,x,y);
                if(game.OpenProjectStand(Hull.Heavy,door.X,door.Y) &&
                    game.OpenProjectStand(Hull.Worker,door.X,door.Y)) return (x,y);
            }
            throw new InvalidOperationException($"No plain workshop berth on {m.Code} seat {seat}");
        }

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
                // Keep the ReachOrders survey and its validated deposit proposals.
                // A private random draw need not offer a premium berth.
                var board=InvestmentAuthority(seat,Side.FarShore);
                Duel Start(Side faction,RidgeConfig? settings=null)
                {
                    var west=seat==0?faction:faction==Side.FarShore?Side.Custodians:Side.FarShore;
                    var map=faction==Side.FarShore ? board : RidgeMap.Generate(ProjectSeed,seat!=0);
                    var d=Scenario.Open(Arena.Ridge,west,Side.FarShore,settings??cfg,false,map,0,freePlacement:true);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Free works readiness");
                    return d;
                }

                var shop=Start(Side.FarShore);
                var first=shop.View(seat);
                var source=first.HomeWorks.Point(first.Layout,seat);
                // Each end of the real deposit set gives a clean one-mm
                // negative control. No ownership label limits the geology.
                foreach(int sign in new[]{-1,1})
                {
                    var seam=Enumerable.Range(board.FoundingSites,board.DrySites-board.FoundingSites).Select(i=>board.Site(i))
                        .Where(p=>!IsRare(p.Type)).OrderByDescending(p=>sign*p.X).First();
                    int edge=seam.X+sign*board.Scale.Get("FS-Anchored").Width;
                    Require(CampusReport.PrimeAt(board,edge,seam.Y) &&
                        !CampusReport.PrimeAt(board,edge+sign,seam.Y),"Geology radius");
                }
                var p=FreeBerth(shop,seat);
                var drive=new Directive(Maneuver.SiteWorks,0,p.X,p.Y);
                var unseen=SeatPacket(shop.View(rival));
                var folded=board.Scale.Get("FS-Travelling");
                string predicate=$"FreeCampus/{seat}";
                var shopClock=Scenario.TimedGameplay(shop,predicate+"/drive-and-recover");
                Require(first.Layout.FreePlacement && first.HomeWorks.Width(Side.FarShore)==folded.Width &&
                    first.HomeWorks.Depth(Side.FarShore)==folded.Depth &&
                    CampusReport.Preview(first,0,p.X,p.Y)=="" && CampusReport.AnchorPreview(first,p.X,p.Y)=="" &&
                    !shop.Apply(rival,drive) && !shop.Apply(seat,new Directive(Maneuver.SiteWorks,0,source.X,source.Y)) &&
                    !shop.Apply(seat,new Directive(Maneuver.SiteWorks,0,Own(shop,seat,Hull.Base).X,Own(shop,seat,Hull.Base).Y)) &&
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
                Until(shop,DriveTicks(cfg,source,p),()=>shop.View(seat).HomeWorks.Phase==SitePhase.Cold,"Free shop travel");
                Require(shop.View(seat).HomeWorks.Point(first.Layout,seat)==p,"Shop missed the requested coordinates");
                Order(shop,seat,Maneuver.Found,0,1);
                Advance(shop,cfg.WorksSeat);
                var active=ShelterPacket(shop,seat).HomeWorks;
                Require(active.Committed && active.Rack==cfg.WorksStock &&
                    active.Width(Side.FarShore)==board.Scale.Get("FS-Anchored").Width &&
                    active.Point(first.Layout,seat)==p && !shop.Apply(seat,drive),"Free shop ring or reserve");
                var door=active.Door(first.Layout,seat);
                int heavy=shop.CivicFixture(rival,Hull.Heavy,door.X,door.Y);
                var spotted=ShelterPacket(shop,rival).WorksFor(seat);
                Require((spotted.X,spotted.Y)==p && spotted.TargetX==0 && spotted.TargetY==0 &&
                    spotted.Rack==0 && spotted.Builder==0,"Observed shop reports private fields");
                Order(shop,rival,Maneuver.Found,heavy,5);
                shop.Step();
                var disabled=shop.View(seat).HomeWorks.Phase;
                Require(disabled==SitePhase.Disabled,"Off-bay attack");
                shop.StageFarDeparture(heavy);
                int repair=Own(shop,seat,Hull.Worker).Id;
                shop.StageReach(repair,door);
                Order(shop,seat,Maneuver.Found,repair,4);
                Advance(shop,cfg.WorksSeat);
                var restored=shop.View(seat);
                Require(restored.HomeWorks.Online && restored.HomeWorks.Point(restored.Layout,seat)==p &&
                    restored.HomeWorks.Rack==active.Rack && restored.Stock==cfg.StartAlloy-cfg.WorksRecovery,
                    "Off-bay recovery changed site or paid twice");
                shopClock.Dispose();

                // An unseen blocker along the journey must stop the folded
                // hull at contact without refusing the remote destination.
                // The fixed western berth is within the folded shop's usual
                // sight radius. Use short optics for this fog control alone.
                Require(cfg.TrySet(GridField("sightPercent"),50,out var shortSight),"Short optics preset");
                var blocked=Start(Side.FarShore,shortSight);
                var measured=SurveyInvestment(blocked,seat);
                Require(CampusReport.TryDestination(measured,0,true,out int tx,out int ty) &&
                    CampusReport.PrimeAt(measured.Layout,tx,ty),"Missing a surveyed prime destination");
                var far=(X:tx,Y:ty);
                var departure=measured.HomeWorks.Point(measured.Layout,seat);
                Require(!RidgeVision.Current(measured,tx,ty),
                    $"Seat {seat} can see the surveyed destination {far} from {departure} on {board.Code}");
                int obstacle=blocked.CivicFixture(rival,Hull.Worker,tx,ty);
                Require(blocked.View(seat).Units.All(c=>c.Id!=obstacle),"Parked worker already visible");
                var blockedClock=Scenario.TimedGameplay(blocked,predicate+"/held-and-released");
                Order(blocked,seat,Maneuver.SiteWorks,0,far.X,far.Y);
                int trip=blocked.ShopDriveTicks(seat);
                Require(trip>=DriveTicks(shortSight,departure,far),"Shop path shorter than the direct sweep");
                Advance(blocked,trip);
                var held=blocked.View(seat).HomeWorks;
                double gap=held.Footprint(seat,first.Own).Distance(tx,ty);
                int wall=board.Scale.Wall(Hull.Worker);
                Require(held.Phase==SitePhase.Moving && held.Point(board,seat)!=departure &&
                    (held.TargetX,held.TargetY)==far && gap>wall && gap<=wall+shortSight.WorksSpeed/Duel.Rate+2,
                    $"Folded shop lost the order or missed physical contact, gap {gap}");
                blocked.StageFarDeparture(obstacle);
                Until(blocked,trip,()=>blocked.View(seat).HomeWorks.Phase==SitePhase.Cold,"Drive did not resume");
                var arrival=blocked.View(seat).HomeWorks.Point(board,seat);
                Require(arrival==far,"Released drive missed the seam");
                blockedClock.Dispose();

                var cu=Start(Side.Custodians);
                var original=cu.View(seat);
                int worker=Own(cu,seat,Hull.Worker).Id;
                var ground=original.Layout;
                // Fixture selection needs a physically clear foundation.
                // The seat sketch can conceal ore until the crew reaches the door.
                var occupied=cu.OccupiedFixtureGround;
                var plant=ground.Scale.Get("CU-Plant");
                var target=OpenStrip(occupied,plant.HalfY+CampusReport.StandOff,plant.HalfX,
                    anchor:ground.Pad(original.HomePad),accept:(x,y)=>
                {
                    var lot=CampusReport.Proposed(seat,original.Own,x,y,false,scale:ground.Scale);
                    var face=CampusReport.DoorAt(ground,original.Own,x,y);
                    return occupied.Fits(lot) && cu.IndustrialFootprintClear(lot) &&
                        cu.OpenProjectStand(Hull.Worker,x,y) && cu.OpenForStage(worker,face.X,face.Y);
                });
                var buy=new Directive(Maneuver.SiteWorks,worker,target.X,target.Y);
                var clear=SeatPacket(cu.View(rival));
                using var plantClock=Scenario.TimedGameplay(cu,predicate+"/plant-escrow");
                Require(CampusReport.Preview(original,worker,target.X,target.Y)=="" &&
                    !cu.Apply(rival,buy) && cu.Apply(seat,buy) && !cu.Apply(seat,buy),"Free plant request");
                var pending=ShelterPacket(cu,seat);
                Require(pending.HomeWorks.Pending && !pending.HomeWorks.Independent &&
                    (pending.HomeWorks.TargetX,pending.HomeWorks.TargetY)==target &&
                    pending.HomeWorks.Point(pending.Layout,seat)==original.HomeWorks.Point(original.Layout,seat) &&
                    pending.Stock==cfg.StartAlloy-cfg.WorksBuildPrice && SeatPacket(cu.View(rival)).SequenceEqual(clear),
                    "Plant escrow, preclaim or target leak");
                Order(cu,seat,Maneuver.Found,0,3);
                Require(cu.View(seat).Stock==cfg.StartAlloy && !cu.Apply(seat,new Directive(Maneuver.Found,0,3)),
                    "Cancelled plant paid twice");
                var work=pending.HomeWorks.Door(pending.Layout,seat);
                cu.StageReach(worker,work);
                string retry=CampusReport.Preview(cu.View(seat),worker,target.X,target.Y);
                Require(retry=="",$"Plant retry preview changed at {target} on {ground.Code} seat {seat}: {retry}");
                Require(cu.Apply(seat,buy),"Plant second attempt");
                int blocker=cu.CivicFixture(rival,Hull.Worker,target.X,target.Y);
                cu.Step();
                var waiting=cu.View(seat);
                Require(waiting.Stock==pending.Stock && waiting.HomeWorks.Pending && waiting.HomeWorks.Builder==worker &&
                    waiting.HomeWorks.Left==cfg.WorksBuild && Actor(cu,seat,worker).RouteHeld,
                    "Occupied plant lost its paid order or advanced through a blocker");
                Order(cu,seat,Maneuver.Found,0,(int)WorksAction.Cancel);
                Require(cu.View(seat).Stock==cfg.StartAlloy && !cu.View(seat).HomeWorks.Pending &&
                    !cu.Apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Cancel)),"Occupied escrow refund");
                cu.StageFarDeparture(blocker);
                Require(cu.Apply(seat,buy),"Plant clearance retry");
                Advance(cu,cfg.WorksBuild);
                var built=ShelterPacket(cu,seat);
                Require(built.HomeWorks.Phase==SitePhase.Isolated && built.Stock==pending.Stock && built.HomeWorks.Independent &&
                    built.HomeWorks.Point(built.Layout,seat)==target && built.HomeWorks.TargetX==0 && !built.HomeWorks.Pending &&
                    built.HomeWorks.Width(Side.Custodians)==plant.Width && built.HomeWorks.Depth(Side.Custodians)==plant.Depth,
                    "Plant centre, dimensions or one-time settlement");

                ObserveSiting(nameof(FreeCampus),predicate,new { Seat=seat,Disabled=disabled.ToString(),
                    Recovered=restored.HomeWorks.Online,Rack=active.Rack,RecoveredRack=restored.HomeWorks.Rack,
                    Held=held.Phase.ToString(),Arrived=arrival==far,Plant=built.HomeWorks.Phase.ToString(),
                    PlantHeld=waiting.HomeWorks.Builder==worker && waiting.HomeWorks.Pending,
                    PlantDebit=cfg.StartAlloy-built.Stock,PlantQuote=cfg.WorksBuildPrice });
                Console.WriteLine($"PASS free works seat {seat} independent XY, hidden orders, real swept stop, resume, attack, rebuild and plant escrow");
            }
        }
    }
}
