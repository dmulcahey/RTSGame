#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Compare the last approach with and without a lethal volley. Both
        // owners build a dock and launch a real hull from it on the same coast.
        private static byte[] OutpostBerth(int seat,int speed)
        {
            var map=RidgeMap.Generate(615,seat==1);
            var sea=map.Coast!;
            int rival=1-seat;
            var config=Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0),
                (GridField("Dock.ticks"),90),(GridField("Skimmer.ticks"),90),(GridField("Cutter.ticks"),90),
                (GridField("Skimmer.hp"),20),(GridField("Cutter.damage"),48),
                (GridField("skimmerLoad"),17),(GridField("alloyRecovery"),125));
            var watch=Scenario.Watch(Side.FarShore,config,map,0, speed:speed);
            var d=watch.WatchFixture;
            var port=new[]{CoastPoint(map,0,40123),CoastPoint(map,1,40123)};
            var here=port[seat];
            var pier=here.Berth;
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Port readiness");
            foreach(int s in new[]{seat,rival})
            {
                Order(d,s,Maneuver.Found,0,(int)WorksAction.Commission);
                Order(d,s,Maneuver.PlaceDock,Own(d,s,Hull.Worker).Id,port[s].X,port[s].Y);
            }
            Until(d,14000,()=>d.Tick%15==0 && Enumerable.Range(0,2).All(s=>
                d.View(s).Units.Any(c=>c.Seat==s && c.Kind==Hull.Dock && c.BuildTicks==0)),"No second port");
            Order(d,seat,Maneuver.Train,Own(d,seat,Hull.Dock).Id,(int)Hull.Skimmer);
            Order(d,rival,Maneuver.Train,Own(d,rival,Hull.Dock).Id,(int)Hull.Cutter);
            Advance(d,config.Duration(Hull.Skimmer)+config.DeployTicks);
            var ship=Own(d,seat,Hull.Skimmer);
            int boat=ship.Id, gun=Own(d,rival,Hull.Cutter).Id;
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Stop,boat);
            var flank=here.At(13500,seat==0 ? 22500 : -22500);
            Require(At(ship,pier) && !RidgeFleet.InApproach(here,flank.X,flank.Y),"Wrong berth or blocked approach");
            March(d,rival,gun,flank);
            Until(d,8000,()=>
            {
                var s=d.CrewStepSample(gun,boat);
                return (s.X,s.Y)==flank;
            },"Cutter failed to reach a legal firing position");

            int node=Enumerable.Range(0,map.SiteTotal).Single(i=>map.WetNode(i) &&
                (map.Site(i).X,map.Site(i).Y)==sea.Shoals[seat]);
            int left=map.Deposit(config,node,d.SeatCount);
            foreach(bool lethal in new[]{false,true})
            {
                var channel=(here.X,sea.BaseY-69000);
                March(d,seat,boat,channel);
                Until(d,2000,()=>
                {
                    var s=d.CrewStepSample(boat,gun);
                    return (s.X,s.Y)==channel;
                },"Survey did not reach the shoal");
                Require(d.View(seat).Remaining[node]==left,"Wrong starting shoal");
                Order(d,seat,Maneuver.Gather,boat,node);
                Until(d,1500,()=>d.CrewStepSample(boat,gun).Cargo>0,"No sea cargo");
                left-=config.SkimmerLoad;
                Require(d.View(seat).Remaining[node]==left,"Wrong shoal depletion");
                Until(d,2000,()=>
                {
                    var s=d.CrewStepSample(boat,gun);
                    int gap=pier.Y-s.Y;
                    return s.X==pier.X && gap>0 && gap*Rate<=ship.Speed;
                },"No final approach");
                var prev=d.View(seat);
                Require(Actor(d,seat,boat).Cargo==config.SkimmerLoad,"Lost sea load before the berth");
                if(lethal) Order(d,rival,Maneuver.Attack,gun,boat);
                int due=d.Tick+1;
                // Compare three ordinary frames with a single accelerated
                // frame crossing the fatal tick. Control the preceding orders.
                int ticks=lethal ? 3 : 1;
                int frames=speed==10 ? ticks : 1;
                for(int f=0;f<frames;f++)
                    watch.Advance((10000000L*ticks+frames*speed*Rate-1)/(frames*speed*Rate));
                var after=ShelterPacket(d,seat);
                Require(d.Tick==due+ticks-1 && !after.Observed(node) && after.Remaining[node]==left &&
                    after.SurveyTick(node)>=0 && after.SurveyTick(node)<after.Tick,
                    "Wrong arrival tick, lost survey or stale shoal still reported as current");
                if(!lethal)
                {
                    var paid=Actor(d,seat,boat);
                    int amount=config.SkimmerLoad*config.RecoveryRate(false)+prev.AlloyFraction;
                    Require(At(paid,pier) && paid.Cargo==0 && after.Stock==prev.Stock+amount/100 &&
                        after.Delivered==prev.Delivered+amount/100 && after.AlloyFraction==amount%100 &&
                        after.AlloyFraction!=0 && after.HomeWorks.Rack==prev.HomeWorks.Rack,
                        "Sea control failed to pay at the berth");
                    continue;
                }
                Require(after.Events.Count(e=>e.Tick==due && e.Target==boat && e.Lethal && (e.TX,e.TY)==pier)==1 &&
                    after.Units.All(c=>c.Id!=boat) && after.Stock==prev.Stock && after.Delivered==prev.Delivered &&
                    after.AlloyFraction==prev.AlloyFraction && after.HomeWorks.Rack==prev.HomeWorks.Rack,
                    "Lethal berth volley missed the boat or settled its cargo");
                Console.WriteLine($"PASS berth {map.Code} bank {seat} at {speed/10.0}x tick {due} carried {config.SkimmerLoad}, retained {after.AlloyFraction}/100");
            }
            return SeatPacket(d.View(seat));
        }
    }
}
