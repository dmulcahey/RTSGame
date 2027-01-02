#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // The actor moves at sub-millimetre positions. Rounding a northing
        // or judging an oblique final tick from only one component can
        // submit the shot while the ship is still two ticks out.
        internal bool OutpostArrivalNext(int id,(int X,int Y) pier,int speed)
        {
            var ship=Find(id)!;
            double dx=ship.X-pier.X,dy=ship.Y-pier.Y;
            double gap=dx*dx+dy*dy;
            return gap>0 && gap*Rate*Rate<=(long)speed*speed;
        }
    }

    public static partial class DuelChecks
    {
        // Compare the last approach with and without a lethal volley. Both
        // owners build a dock and launch a real hull from it on the same coast.
        internal static byte[] OutpostBerth(RidgeMap map,int seat,int speed,int draw,string predicate,out OutpostTimingSample sample)
        {
            int rival=1-seat;
            var config=Preset((GridField("startAlloy"),1200),(GridField("weatherTicks"),0),
                (GridField("Dock.ticks"),90),(GridField("Skimmer.ticks"),90),(GridField("Cutter.ticks"),90),
                (GridField("Skimmer.hp"),20),(GridField("Cutter.damage"),48),
                (GridField("skimmerLoad"),17),(GridField("alloyRecovery"),125));
            var watch=Scenario.Watch(Side.FarShore,config,map,draw,speed:speed);
            var d=watch.WatchFixture;
            Require(d.StartDraw==draw,$"Expected coastal pairing {draw} on {map.Code}, got {d.StartDraw}");
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,$"{predicate}/speed-{watch.SpeedTenths}",casePrefix:"OUTPOST");
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Port readiness");
            foreach(int s in new[]{seat,rival}) Order(d,s,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,config.WorksSeat);
            var port=new ShoreSite[RidgeMap.Banks];
            int node=-1;
            (int X,int Y) flank=default;
            (int X,int Y)[] approach=Array.Empty<(int,int)>();
            var stations=new System.Collections.Generic.List<(int X,int Y)>();
            bool Engagement(ShoreSite dock,RidgeMap built)
            {
                // Reach a real shoal far enough for its survey to go stale
                // on return. Leave the actual launch corridor unoccupied.
                var source=Enumerable.Range(map.DrySites,map.SiteTotal-map.DrySites)
                    .Where(i=>map.WetNode(i) && map.Active(config,i) && map.Site(i).Seat==dock.Region)
                    .Select(i=>(i,p:map.Site(i))).OrderBy(o=>CrossingGap(dock.Exit,(o.p.X,o.p.Y)));
                foreach(var (id,p) in source)
                {
                    if(CrossingGap(dock.Berth,(p.X,p.Y))<=2*config.Sight(Hull.Skimmer) ||
                        !RidgeFleet.Navigable(built,p.X,p.Y,seat) ||
                        RidgeFleet.Route(built,dock.Berth.X,dock.Berth.Y,p.X,p.Y,seat)==null ||
                        RidgeFleet.Route(built,p.X,p.Y,dock.Berth.X,dock.Berth.Y,seat)==null) continue;
                    // A narrow cove can close both broadside stations.
                    // Follow each bank of the launch corridor seaward,
                    // preserving lateral clearance, range and actual draft.
                    for(int along=dock.Pier.BerthDistance;along<=dock.Pier.ExitDistance;along+=RidgeMap.ReliefPitch)
                    foreach(int sign in new[]{-1,1})
                    {
                        var spot=dock.At(along,sign*(dock.Pier.DockHalf+built.Marine.StandOff));
                        if(RidgeFleet.InApproach(dock,spot.X,spot.Y) ||
                            CrossingGap(spot,dock.Berth)>config.Range(Hull.Cutter) ||
                            !RidgeFleet.Navigable(built,spot.X,spot.Y,rival))continue;
                        stations.Add(spot);
                    }
                    if(stations.Count==0) continue;
                    node=id;
                    return true;
                }
                return false;
            }
            // On a cut-off peninsula both builders can reach the same
            // coast. Keep the cutter clear of the collector until ordered.
            int tooNear=0,unreachableFlank=0;
            bool OtherPort(ShoreSite dock,RidgeMap built)
            {
                if(CrossingGap(dock.Berth,port[seat].Berth)<=2*config.Sight(Hull.Cutter))
                { tooNear++; return false; }
                // The opposing dock is undisclosed at launch. A route on
                // the Cutter's chart alone can run through the occupied
                // slip. Select a clear broadside without granting any sight.
                var pier=port[seat];
                var lot=RidgeSiting.Site(built,0,seat,Hull.Dock,pier.X,pier.Y,pier.Heading);
                var occupied=built.WithSites(built.Structures.Append(lot).ToArray(),built.Supports);
                var (x,y)=pier.Berth;
                int sep=built.Marine.Separation;
                var traffic=new System.Collections.Generic.List<(int,int,int,int)> { (x-sep,y-sep,x+sep,y+sep) };
                foreach(var spot in stations.OrderBy(p=>CrossingGap(dock.Exit,p)))
                {
                    var path=RidgeFleet.Plan(occupied,dock.Berth.X,dock.Berth.Y,spot.X,spot.Y,rival,traffic);
                    if(path==null) continue;
                    flank=spot;
                    approach=path.ToArray();
                    return true;
                }
                unreachableFlank++;
                return false;
            }
            int budget=0;
            foreach(int s in new[]{seat,rival})
            {
                (int worker,ShoreSite dock) choice;
                try { choice=WorkingPier(d,s,requireFerryRamp:false,accepts:s==seat ? Engagement : OtherPort); }
                catch(InvalidOperationException) when(s==rival)
                {
                    Console.WriteLine($"CUTTER BERTH seat={rival} collector berth={port[seat].Berth} " +
                        $"flank={flank} too near={tooNear} no sailing route={unreachableFlank}");
                    throw;
                }
                var (worker,dock)=choice;
                var hand=Actor(d,s,worker);
                port[s]=dock;
                Scenario.Order(d,s,new Directive(Maneuver.PlaceDock,hand.Id,dock.X,dock.Y,dock.Heading));
                budget=Math.Max(budget,checked((map.Width+map.Height)*1000*Rate/hand.Speed));
            }
            var here=port[seat];
            Console.WriteLine($"PORT {map.Code} seat={seat} lip=({here.X},{here.Y}) flank={flank} shoal={node}");
            var pier=here.Berth;
            Until(d,budget+config.Duration(Hull.Dock),()=>d.Tick%15==0 && Enumerable.Range(0,2).All(s=>
                d.View(s).Units.Any(c=>c.Seat==s && c.Kind==Hull.Dock && c.BuildTicks==0 &&
                    At(c,(port[s].X,port[s].Y)) && c.Heading==port[s].Heading)),"No second port");
            Order(d,seat,Maneuver.Train,Own(d,seat,Hull.Dock).Id,(int)Hull.Skimmer);
            Order(d,rival,Maneuver.Train,Own(d,rival,Hull.Dock).Id,(int)Hull.Cutter);
            Advance(d,config.Duration(Hull.Skimmer)+config.DeployTicks);
            var ship=Own(d,seat,Hull.Skimmer);
            int boat=ship.Id, gun=Own(d,rival,Hull.Cutter).Id;
            Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Stop,boat);
            Require(At(ship,pier) && !RidgeFleet.InApproach(here,flank.X,flank.Y),"Wrong berth or blocked approach");
            // The test knows both planned sites. Issue normal helm orders
            // via open water, leaving the Cutter's own map and fog intact.
            Require(approach.Length>0 && approach[^1]==flank,"Incomplete Cutter approach");
            foreach(var point in approach)
            {
                March(d,rival,gun,point);
                Until(d,Voyage(d,rival,gun,point),()=>
                {
                    var s=d.CrewStepSample(gun,boat);
                    return (s.X,s.Y)==point;
                },"Cutter failed to reach a legal firing position");
            }

            int left=Duel.InitialDeposit(d.ResourceFixtureMap,config,node,d.SeatCount);
            // A lethal event records the nearest surface, not the ship's
            // centre. Use the paid control on this same berth as the aim.
            (int X,int Y) impact=default;
            foreach(bool lethal in new[]{false,true})
            {
                var channel=(map.Site(node).X,map.Site(node).Y);
                March(d,seat,boat,channel);
                Until(d,Voyage(d,seat,boat,channel),()=>
                {
                    var s=d.CrewStepSample(boat,gun);
                    return (s.X,s.Y)==channel;
                },"Survey did not reach the shoal");
                var water=d.View(seat);
                Require(water.Layout.TrySite(node,out var located) && located==map.Site(node) &&
                    water.Observed(node) && water.Remaining[node]==left,"Wrong starting shoal");
                Order(d,seat,Maneuver.Gather,boat,node);
                Until(d,1500,()=>d.CrewStepSample(boat,gun).Cargo>0,"No sea cargo");
                left-=config.SkimmerLoad;
                Require(d.View(seat).Remaining[node]==left,"Wrong shoal depletion");
                Until(d,Voyage(d,seat,boat,pier),()=>d.OutpostArrivalNext(boat,pier,ship.Speed),"No final approach");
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
                    var ray=RidgeTargeting.Line(Actor(d,rival,gun),paid);
                    impact=(ray.TX,ray.TY);
                    Require(ray.Within(d.View(rival).Layout,config.Range(Hull.Cutter)),
                        "No legal fire at the occupied berth");
                    int amount=config.SkimmerLoad*config.RecoveryRate(false)+prev.AlloyFraction;
                    Require(At(paid,pier) && paid.Cargo==0 && after.Stock==prev.Stock+amount/100 &&
                        after.Delivered==prev.Delivered+amount/100 && after.AlloyFraction==amount%100 &&
                        after.AlloyFraction!=0 && after.HomeWorks.Rack==prev.HomeWorks.Rack,
                        "Sea control failed to pay at the berth");
                    // Auto-return to a known shoal can continue. An
                    // explicitly repeated claim still needs current sight.
                    var stale=SeatPacket(d.View(seat));
                    Require(paid.NodeId==node && !d.Apply(seat,new Directive(Maneuver.Gather,boat,node)) &&
                        !d.Apply(seat,new Directive(Maneuver.Gather,boat,node,flags:OrderFlags.Append)) &&
                        stale.SequenceEqual(SeatPacket(d.View(seat))),
                        "A repeated order bypassed the current shoal survey or changed the prior job");
                    continue;
                }
                Require(after.Events.Count(e=>e.Tick==due && e.Target==boat && e.Lethal && (e.TX,e.TY)==impact)==1 &&
                    after.Units.All(c=>c.Id!=boat) && after.Stock==prev.Stock && after.Delivered==prev.Delivered &&
                    after.AlloyFraction==prev.AlloyFraction && after.HomeWorks.Rack==prev.HomeWorks.Rack,
                    "Lethal berth volley missed the boat or settled its cargo");
                Console.WriteLine($"PASS berth {map.Code} bank {seat} at {speed/10.0}x tick {due} carried {config.SkimmerLoad}, retained {after.AlloyFraction}/100");
            }
            sample=new OutpostTimingSample(watch.SpeedTenths,began,d.Tick);
            return SeatPacket(d.View(seat));
        }
    }
}
