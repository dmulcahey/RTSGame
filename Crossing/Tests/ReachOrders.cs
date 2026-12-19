#nullable enable
using System;
using System.Linq;
namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void ReachOrders()
        {
            var cfg=Preset((GridField("worksSeat"),30),(GridField("worksBuild"),30),(GridField("worksSpeed"),4500),
                (GridField("startAlloy"),500),(GridField("basePower"),2),(GridField("trainPower"),2));
            var harvest=Preset((GridField("worksSeat"),30),(GridField("worksStock"),20),
                (GridField("startAlloy"),500),(GridField("startRare"),50),(GridField("startingWorkers"),1),
                (GridField("doctrine.ticks"),30),(GridField("doctrine.requiredAlloy"),10),(GridField("doctrine.requiredRare"),5),
                (GridField("fit.ticks"),30),(GridField("fit.requiredAlloy"),10),(GridField("fit.requiredRare"),5),
                (GridField("gatherTicks"),30),(GridField("alloyLoad"),8),(GridField("toolsPercent"),25),
                (GridField("veteranWork"),1),(GridField("veteranPercent"),25),(GridField("fog"),0));
            foreach(int seat in new[]{0,1})
            {
                Duel Start(bool solo=false,RidgeConfig? preset=null)
                {
                    var map=RidgeMap.Generate(68231,seat!=0);
                    var d=Scenario.Open(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.FarShore,preset??cfg,solo,map,0, freePlacement:false);
                    Order(d,0,Maneuver.Commit,1);Order(d,1,Maneuver.Commit,1);
                    return d;
                }
                int other=1-seat;
                var d=Start();
                var m=d.View(seat).Layout;
                int w=Own(d,seat,Hull.Worker).Id,c=Own(d,other,Hull.Worker).Id;
                int h=Own(d,seat,Hull.Base).Id;
                Require(!d.Apply(seat,new Directive(Maneuver.Found,c,4)),"enemy founding");
                var hidden=SeatPacket(d.View(other));
                Order(d,seat,Maneuver.Found,0,2);
                Require(SeatPacket(d.View(other)).SequenceEqual(hidden),"remote travel leak");
                Advance(d,2);
                Require(ShelterPacket(d,seat).HomeWorks.Radial==168700,"150mm per step");
                Order(d,seat,Maneuver.Found,0,3);
                Require(!d.Apply(seat,new Directive(Maneuver.Found,0,1)),"roadside anchoring");
                Order(d,seat,Maneuver.Found,0,7);
                Advance(d,2);
                Require(d.View(seat).HomeWorks.Radial==169000,"return to original bay");
                Order(d,seat,Maneuver.Found,0,1);
                Advance(d,29);
                Order(d,seat,Maneuver.Found,0,3);
                Require(!d.View(seat).HomeWorks.Committed && d.View(seat).Stock==500,"aborted seal");
                Order(d,seat,Maneuver.Found,0,2);
                Advance(d,734);
                Require(d.View(seat).HomeWorks.Radial==59000,"failed traversal");
                Order(d,seat,Maneuver.Found,0,1);
                Advance(d,30);
                var k=ShelterPacket(d,seat).HomeWorks;
                Require(k.Online && k.Committed && k.Rack==200 && !d.Apply(seat,new Directive(Maneuver.Found,0,2)),"pledge remained transferable");
                var north=k.Ore(m,seat);
                d.StageReach(w,(north.X,north.Y+1000));
                Order(d,seat,Maneuver.Found,w,6);
                Advance(d,30+cfg.GatherTicks);
                var load=Actor(d,seat,w);
                Require(load.Cargo==8 && d.View(seat).Stock==500 && d.View(seat).HomeWorks.Rack==192,"money before delivery");
                int walking=0;
                while(d.View(seat).Stock==500 && walking++<365)d.Step();
                Require(walking>60 && d.View(seat).Stock==508 && d.View(seat).Delivered==8,"northern paid return");
                Order(d,seat,Maneuver.Stop,w);
                SeatPacket(d.View(seat));
                Order(d,other,Maneuver.Found,c,2);
                Require(ShelterPacket(d,other).Stock==240,"independent escrow");
                Order(d,other,Maneuver.Stop,c);
                Require(d.View(other).HomeWorks.Phase==SitePhase.Cold && d.View(other).Stock==500,"stopped charge");
                var cu=d.View(other).HomeWorks;cu.Radial=RidgeMap.BayOuter;
                d.StageReach(c,cu.Door(m,other));
                Order(d,other,Maneuver.Found,c,2);
                Advance(d,30);
                var v=ShelterPacket(d,other);
                Require(v.HomeWorks.Phase==SitePhase.Isolated && v.PowerSupply==6 && v.Stock==240,"independent output");
                var active=Start(true);active.Step();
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
                var bot=Start();
                bot.AskToFound(0);bot.AskToFound(1);
                Require(bot.View(0).HomeWorks.Phase==SitePhase.Seating && bot.View(1).HomeWorks.Phase==SitePhase.Seating,"opponent did not commit");
                var off=Start(false,Preset((GridField("worksEnabled"),0)));
                Require(!off.Apply(seat,new Directive(Maneuver.Found,0,1)) && ShelterPacket(off,seat).HomeWorks.Phase==SitePhase.None,"disabled opening active");
                Console.WriteLine($"PASS Reach FS {seat} on 110m course, reversal, abort, seal, 8 ore in {walking} return ticks, CU paid build, quote lock, cancellation, arrears, reserve retention, AI, hidden choice");
                ReachHarvest(Start(true,harvest),seat);
            }
        }

        private static void ReachHarvest(Duel d,int seat)
        {
            int worker=Own(d,seat,Hull.Worker).Id, lab=d.ExtraWorks(seat);
            DuelView V() => d.View(seat);
            Contact W() => Actor(d,seat,worker);
            Order(d,seat,Maneuver.Found,0,1);
            Advance(d,30);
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
            d.Step();
            Require(W().Cargo==12,"Home veteran load");
            Until(d,180,()=>W().Cargo==0,"Home delivery");
            d.StageReach(worker,V().HomeWorks.Ore(V().Layout,seat));
            Order(d,seat,Maneuver.Found,worker,6);
            d.Step();
            Order(d,seat,Maneuver.Stop,worker);
            Require(W().WorkTicks==0 && V().HomeWorks.Builder==0 && V().HomeWorks.Rack==20,"Interrupted northern quote");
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
