#nullable enable
using System;
using System.Linq;
namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void ReachOrdersFirst() => ReachOrders(0);
        private static void ReachOrdersSecond() => ReachOrders(1);

        private static void ReachOrders(int seat)
        {
            var cfg=Preset((GridField("worksSeat"),30),(GridField("worksBuild"),30),(GridField("worksSpeed"),4500),
                (GridField("startAlloy"),500),(GridField("basePower"),2),(GridField("trainPower"),2));
            // Either lawful home geology gets the same finite rack in this
            // timing and partial-load test. The travelling shop checks prime capacity.
            var harvest=Preset((GridField("worksSeat"),30),(GridField("worksStock"),20),(GridField("worksPrime"),20),
                (GridField("startAlloy"),500),(GridField("startRare"),50),(GridField("startingWorkers"),1),
                (GridField("doctrine.ticks"),30),(GridField("doctrine.requiredAlloy"),10),(GridField("doctrine.requiredRare"),5),
                (GridField("fit.ticks"),30),(GridField("fit.requiredAlloy"),10),(GridField("fit.requiredRare"),5),
                (GridField("gatherTicks"),30),(GridField("alloyLoad"),8),(GridField("toolsPercent"),25),
                (GridField("veteranWork"),1),(GridField("veteranPercent"),25),(GridField("fog"),0));
            // The shop needs exposed alloy within a legal swept move. The
            // independent plant needs a second supported foundation.
            // These opportunities need not coexist on every generated survey.
            var district=InvestmentAuthority(1-seat,Side.Custodians);
            Duel Start(RidgeMap map,bool solo=false,RidgeConfig? preset=null)
            {
                var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.FarShore,preset??cfg,solo,map);
                Order(d,0,Maneuver.Commit,1);Order(d,1,Maneuver.Commit,1);
                return d;
            }
            int other=1-seat;
            var d=Start(InvestmentAuthority(seat,Side.FarShore));
            var m=SurveyInvestment(d,seat).Layout;
            int w=Own(d,seat,Hull.Worker).Id,c=Own(d,other,Hull.Worker).Id;
            var h=Own(d,seat,Hull.Base);
            Require(!d.Apply(seat,new Directive(Maneuver.SiteWorks,0,h.X,h.Y)),
                "Folded shop accepted an occupied headquarters");
            Require(!d.Apply(seat,new Directive(Maneuver.Found,c,4)),"enemy founding");
            var visitor=new SeatReceiver();
            var home=new SeatReceiver();
            var hidden=visitor.Read(d.View(other));
            var original=d.View(seat).HomeWorks;
            Require(CampusReport.TryDestination(d.View(seat),0,true,out int tx,out int ty) &&
                CampusReport.PrimeAt(m,tx,ty),"No prime alloy site for the travelling shop");
            var target=(X:tx,Y:ty);
            double distance=Math.Sqrt((double)(target.X-original.X)*(target.X-original.X)+
                (double)(target.Y-original.Y)*(target.Y-original.Y));
            int direct=(int)Math.Ceiling(distance*Duel.Rate/cfg.WorksSpeed);
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.TravelOrBuild);
            Require(visitor.Read(d.View(other)).SequenceEqual(hidden),"remote travel leak");
            Advance(d,2);
            home.Read(d.View(seat),out var underway);
            var moved=underway.HomeWorks;
            long dx=moved.X-original.X,dy=moved.Y-original.Y;
            Require(moved.Phase==SitePhase.Moving && Math.Abs(Math.Sqrt(dx*dx+dy*dy)-2*cfg.WorksSpeed/Duel.Rate)<=1,
                $"Wrong speed at ({dx},{dy})");
            Require(!d.Apply(seat,new Directive(Maneuver.Found,0,1)),"Anchored while travelling");
            Order(d,seat,Maneuver.Found,0,3);
            Require(d.View(seat).HomeWorks.Phase==SitePhase.Cold,"No travel stop");
            Order(d,seat,Maneuver.Found,0,7);
            Until(d,3,()=>d.View(seat).HomeWorks.Phase==SitePhase.Cold,"No shop return");
            Require(d.View(seat).HomeWorks.Point(m,seat)==original.Point(m,seat),"return to original bay");
            Order(d,seat,Maneuver.Found,0,1);
            Advance(d,29);
            Order(d,seat,Maneuver.Found,0,3);
            Require(!d.View(seat).HomeWorks.Committed && d.View(seat).Stock==500,"aborted seal");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.TravelOrBuild);
            int travel=d.ShopDriveTicks(seat);
            Require(travel>=direct,"Issued shop route shorter than the surveyed direct distance");
            Advance(d,travel-1);
            Require(d.View(seat).HomeWorks.Phase==SitePhase.Moving,"Premature arrival");
            d.Step();
            Require(d.View(seat).HomeWorks.Point(m,seat)==target,"Failed traversal");
            Order(d,seat,Maneuver.Found,0,1);
            Advance(d,30);
            home.Read(d.View(seat),out var anchored);
            var k=anchored.HomeWorks;
            int rack=cfg.WorksPrime;
            Require(k.Online && k.Committed && k.Rack==rack && !d.Apply(seat,new Directive(Maneuver.Found,0,2)),"pledge remained transferable");
            var north=k.Ore(m,seat);
            d.StageReach(w,(north.X,north.Y+1000));
            Order(d,seat,Maneuver.Found,w,6);
            Advance(d,30+cfg.GatherTicks);
            var load=Actor(d,seat,w);
            Require(load.Cargo==8 && d.View(seat).Stock==500 && d.View(seat).HomeWorks.Rack==rack-8,"money before delivery");
            int walking=0;
            while(d.View(seat).Stock==500 && walking++<365)d.Step();
            Require(walking>60 && d.View(seat).Stock==508 && d.View(seat).Delivered==8,"northern paid return");
            Order(d,seat,Maneuver.Stop,w);
            home.Read(d.View(seat));

            d=Start(district);
            m=d.View(other).Layout;
            c=Own(d,other,Hull.Worker).Id;
            visitor=new SeatReceiver();
            visitor.Read(d.View(other));
            Order(d,other,Maneuver.Found,c,2);
            visitor.Read(d.View(other),out var pending);
            var cu=pending.HomeWorks;
            Require(cu.Pending && pending.Stock==240,"independent escrow");
            Order(d,other,Maneuver.Stop,c);
            Require(d.View(other).HomeWorks.Phase==SitePhase.Cold && d.View(other).Stock==500,"stopped charge");
            d.StageReach(c,cu.Door(m,other));
            Order(d,other,Maneuver.Found,c,2);
            Advance(d,30);
            visitor.Read(d.View(other),out var v);
            Require(v.HomeWorks.Phase==SitePhase.Isolated && v.PowerSupply==6 && v.Stock==240,"independent output");
            var active=Start(district,true);active.Step();
            w=Own(active,seat,Hull.Worker).Id;
            int worker=Own(active,other,Hull.Worker).Id;
            active.StageReach(worker,cu.Door(m,other));
            Order(active,other,Maneuver.Found,worker,2);
            Adjust(active,GridField("worksBuildPrice"),350);
            Adjust(active,GridField("worksBuild"),300);
            Require(active.View(other).HomeWorks.Left==30 && active.View(other).HomeWorks.Quote==260,"pending quote changed");
            Order(active,other,Maneuver.Found,0,3);
            Require(active.View(other).Stock==500 && !active.Apply(other,new Directive(Maneuver.Found,0,3)),"cancel duplication");
            Order(active,other,Maneuver.Found,0,1);
            Advance(active,30);
            Adjust(active,GridField("worksReserve"),6);
            Adjust(active,GridField("worksPower"),1);
            int producer=Own(active,other,Hull.Base).Id;
            Order(active,other,Maneuver.Train,producer,(int)Hull.Worker);
            Advance(active,35);
            Require(active.View(other).HomeWorks.Arrears==30 && Actor(active,other,producer).GridHeld==0,"civic peak or emergency capacity");
            Adjust(active,GridField("worksPower"),7);
            Advance(active,29);
            Require(active.View(other).HomeWorks.Arrears==1,"incorrect service repayment");
            Require(!RidgeShelter.ProvidesCover(Hull.Worker,Side.Custodians,active.View(other).HomeWorks) &&
                RidgeShelter.ProvidesCover(Hull.Patrol,Side.Custodians,active.View(other).HomeWorks),"arrears cover");
            active.Step();
            Require(active.View(other).HomeWorks.Arrears==0,"arrears did not clear");
            Require(RidgeShelter.ProvidesCover(Hull.Worker,Side.Custodians,active.View(other).HomeWorks) &&
                !RidgeShelter.ProvidesCover(Hull.Worker,Side.FarShore,active.View(other).HomeWorks) &&
                !RidgeShelter.ProvidesCover(Hull.Worker,Side.Custodians,v.HomeWorks),"linked service cover");
            Order(active,seat,Maneuver.Found,0,1);
            Advance(active,30);
            k=active.View(seat).HomeWorks;
            active.StageReach(w,k.Ore(m,seat));
            Order(active,seat,Maneuver.Found,w,6);
            Advance(active,cfg.GatherTicks);
            Require(Actor(active,seat,w).Cargo==8,"quoted load");
            Adjust(active,GridField("worksStock"),10);Adjust(active,GridField("worksStock"),120);
            Require(active.View(seat).HomeWorks.Rack==112,"reserve refill exploit");
            SeatPacket(active.View(0));
            var bot=Start(district);
            bot.AskToFound(0);bot.AskToFound(1);
            Require(bot.View(0).HomeWorks.Phase==SitePhase.Seating && bot.View(1).HomeWorks.Phase==SitePhase.Seating,"opponent did not commit");
            var off=Start(district,false,Preset((GridField("worksEnabled"),0)));
            Require(!off.Apply(seat,new Directive(Maneuver.Found,0,1)) && ShelterPacket(off,seat).HomeWorks.Phase==SitePhase.None,"disabled opening active");
            Console.WriteLine($"PASS Reach FS {seat} on {distance/1000:F1}m course, reversal, abort, seal, 8 ore in {walking} return ticks, CU paid build, quote lock, cancellation, arrears, reserve retention, AI, hidden choice");
            ReachHarvest(Start(RidgeMap.Generate(ProjectSeed,seat!=0),true,harvest),seat);
        }

        private static void ReachHarvest(Duel d,int seat)
        {
            int worker=Own(d,seat,Hull.Worker).Id;
            DuelView V() => d.View(seat);
            Contact W() => Actor(d,seat,worker);
            // Commission against the real opening. A legal depot beside
            // the folded rig can overlap its larger production footprint.
            Require(CampusReport.AnchorPreview(V())=="","Home shop cannot unfold");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,V().Config.WorksSeat);
            var works=V().HomeWorks;
            Require(works.Online && works.Committed && works.Rack==20,"Home shop not commissioned with 20 raw");
            var depot=d.FrontierDepot(seat);
            Require(!depot.Overlaps(works.Footprint(seat,V().Own)),"Staged depot overlaps the working shop");
            int lab=depot.Id;
            d.FieldDelivery(seat,lab,false,10);
            d.FieldDelivery(seat,lab,true,5);
            Order(d,seat,Maneuver.Research,lab,1);
            Advance(d,30);
            Order(d,seat,Maneuver.Research,lab,RidgeAdvance.Tools);
            Advance(d,30);
            Require(V().Fit==RidgeAdvance.Tools && W().Veteran==2,"Missing earned rank or Tools");

            // The same crew first extracts at home. +25% speed means 24 ticks,
            // and two ranks at +25% each raise the eight-unit load to twelve.
            int home=RidgeLayout.HomeNode(V().HomePad);
            d.FieldPickup(worker,home);
            Order(d,seat,Maneuver.Gather,worker,home);
            Advance(d,23);
            Require(W().WorkTicks==1 && W().Cargo==0,"Home gather duration");
            var beforeHome=V();
            d.Step();
            var loaded=W();
            Require(loaded.Cargo==12 && V().Stock==beforeHome.Stock && V().Delivered==beforeHome.Delivered,
                "Home veteran load or early credit");
            var goal=(loaded.TargetX,loaded.TargetY);
            var turns=d.OrderedNorth(worker);
            Require(turns.Length>0 && turns[^1]==goal,$"No loaded home return: {d.CargoRoute(worker)}");
            int deadline=d.Tick+OrderedTravelTicks(d,seat,worker,goal)+turns.Length+2*Duel.Rate;
            while(d.Tick<deadline && W().Cargo!=0) d.Step();
            Require(W().Cargo==0 && V().Stock==beforeHome.Stock+12 && V().Delivered==beforeHome.Delivered+12,
                $"Home delivery by tick {deadline}: {d.CargoRoute(worker)}");
            d.StageReach(worker,V().HomeWorks.Ore(V().Layout,seat));
            Order(d,seat,Maneuver.Found,worker,6);
            d.Step();
            Require(W().WorkTicks==23 && W().Cargo==0 && V().HomeWorks.Builder==worker &&
                V().HomeWorks.Rack==20,"Northern quote did not start before interruption");
            Order(d,seat,Maneuver.Stop,worker);
            Require(W().WorkTicks==0 && W().Cargo==0 && V().HomeWorks.Builder==0 &&
                V().HomeWorks.Rack==20,"Interrupted northern quote");
            Order(d,seat,Maneuver.Found,worker,6);
            foreach(int load in new[]{12,6,2})
            {
                var before=V();
                Until(d,395,()=>W().WorkTicks>0,"No northern gather");
                int ticks=load==12 ? 24 : 48;
                Require(W().WorkTicks==ticks-1,"Northern Tools duration");
                Advance(d,ticks-2);
                if(load==12)
                {
                    Adjust(d,GridField("gatherTicks"),60);
                    Adjust(d,GridField("alloyLoad"),4);
                }
                var rival=Actor(d,1-seat,worker);
                Require(W().WorkTicks==1 && W().Cargo==0 && V().HomeWorks.Rack==before.HomeWorks.Rack &&
                    rival.WorkTicks==0 && rival.Veteran==0,"Early pickup or disclosed quote");
                d.Step();
                Require(W().Cargo==load && V().HomeWorks.Rack==before.HomeWorks.Rack-load &&
                    V().Stock==before.Stock && V().Delivered==before.Delivered,"Northern load, clamp or early credit");
                Until(d,395,()=>W().Cargo==0,"No northern delivery");
                Require(V().Stock==before.Stock+load && V().Delivered==before.Delivered+load,"Northern receipt");
            }
            Require(V().HomeWorks.Rack==0 && V().HomeWorks.Builder==0,"Northern rack not exhausted");
            Console.WriteLine($"PASS Reach FS {seat} veteran Tools at home and north, interrupted and live quotes, 12+6+2 on delivery");
        }
    }
}
