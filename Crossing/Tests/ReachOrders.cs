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
            foreach(int seat in new[]{0,1})
            {
                Duel Start(bool solo=false,RidgeConfig? preset=null)
                {
                    var map=RidgeMap.Generate(68231,seat!=0);
                    var d=new Duel(Arena.Ridge,seat==0?Side.FarShore:Side.Custodians,Side.FarShore,preset??cfg,solo,map,0);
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
                active.Step();
                Require(active.View(other).HomeWorks.Arrears==0,"arrears did not clear");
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
            }
        }
    }
}
