#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // CoastChannels' accessible central island is not connected by land.
        // The closer worker stands there. Only the worker at the mainland HQ
        // can reach the BeachConvoy lot and DockOrders slip.
        internal static void PlacementSelection()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),2),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                var map=RidgeMap.Generate(68231,compact).WithFrontier(true,true).WithWilds().WithCoast();
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map,worldScale:false);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Placement selection readiness");
                game.Step();
                var sea=map.Coast ?? throw new InvalidOperationException("Missing coast");
                ShoreSite Landing(int region,int x)
                {
                    foreach(var edge in sea.Shores)
                        if(edge.Region==region && edge.DY==-1 && x>=edge.X && x<=edge.X+edge.Length &&
                            sea.TryLanding(x,edge.Y,out var shore)) return shore;
                    throw new InvalidOperationException($"Missing shore for {region} on {map.Code}");
                }
                var ids=game.View(seat).Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker)
                    .Select(c=>c.Id).ToArray();
                game.StageReach(ids[0],Landing(2,OriginX+3171).Landing);
                var v=ShelterPacket(game,seat);
                var home=Own(game,seat,Hull.Base);
                var lot=Landing(seat,OriginX+(seat==0?-44849:44849)).At(-9600);
                var dock=DockTrialShore(v,ids[1]);
                Require(RidgeSiting.SelectBuilder(v,ids,Hull.Depot,home.X,home.Y,out var reason)==null &&
                    reason.Length!=0,"A different worker bypassed an occupied site");

                void Choose(Hull kind,Maneuver action,int x,int y)
                {
                    long Distance(int id)
                    {
                        var u=v.Units.Single(c=>c.Id==id);
                        long dx=u.X-x,dy=u.Y-y;
                        return dx*dx+dy*dy;
                    }
                    Require(Distance(ids[0])<Distance(ids[1]) &&
                        v.Units.Where(c=>ids.Contains(c.Id)).All(c=>c.State==Work.Idle) &&
                        RidgeSiting.Ready(v,ids[0],kind).Length==0 &&
                        RidgeSiting.SelectBuilder(v,new[]{ids[0]},kind,x,y,out var blocked)==null &&
                        blocked.Length!=0,"The closer worker must be idle, funded and isolated");
                    var rival=SeatPacket(game.View(1-seat));
                    var best=RidgeSiting.SelectBuilder(v,ids,kind,x,y,out var need);
                    Require(best!=null && best.Id==ids[1] && need.Length==0 &&
                        !game.Apply(seat,new Directive(action,ids[0],x,y)) &&
                        game.Apply(seat,new Directive(action,best.Id,x,y)),
                        $"Wrong mainland builder or refused {kind} on {map.Code}");
                    var paid=ShelterPacket(game,seat);
                    var worker=paid.Units.Single(c=>c.Id==ids[1]);
                    Require(paid.Stock==v.Stock-cfg.Price(kind) && worker.Placement &&
                        (worker.PlannedKind,worker.PlannedX,worker.PlannedY)==(kind,x,y) &&
                        rival.SequenceEqual(SeatPacket(game.View(1-seat))),"Wrong fee, position or rival disclosure");
                    Order(game,seat,Maneuver.Stop,ids[1]);
                    var stopped=ShelterPacket(game,seat);
                    Require(stopped.Stock==v.Stock,"Unstarted placement did not refund");
                    v=stopped;
                }
                Choose(Hull.Depot,Maneuver.PlaceDepot,lot.X,lot.Y);
                Choose(Hull.Dock,Maneuver.PlaceDock,dock.X,dock.Y);
                // The wet edge is 21 m out. A ferry needs another 9.5 m
                // of centre clearance, including on the two sideways piers.
                var pier=RidgeSiting.Site(v.Layout,0,seat,Hull.Dock,dock.X,dock.Y);
                var edge=dock.At(30500);
                var clear=dock.At(30501);
                Require(Duel.OccupiesSite(pier,Hull.Ferry,edge.X,edge.Y) &&
                    !Duel.OccupiesSite(pier,Hull.Ferry,clear.X,clear.Y),"Incorrect launch clearance");
                int other=Own(game,1-seat,Hull.Worker).Id;
                var quiet=SeatPacket(game.View(seat));
                game.StageReach(other,dock.At(-5000));
                var hidden=ShelterPacket(game,seat);
                Require(quiet.SequenceEqual(SeatPacket(game.View(seat))) &&
                    !hidden.Units.Any(c=>c.Id==other) && !RidgeSiting.InUse(hidden,pier,ids[1]) &&
                    RidgeSiting.Probe(hidden,ids[1],Hull.Dock,dock.X,dock.Y).Length==0,
                    "A hidden obstruction changed the preview");
                game.StageReach(ids[1],dock.At(-17000));
                game.Step();
                var seen=ShelterPacket(game,seat);
                Require(seen.Units.Any(c=>c.Id==other) && RidgeSiting.InUse(seen,pier,ids[1]) &&
                    RidgeSiting.Probe(seen,ids[1],Hull.Dock,dock.X,dock.Y).Length==0 &&
                    game.Apply(seat,new Directive(Maneuver.PlaceDock,ids[1],dock.X,dock.Y)),
                    "A visible apron occupant must warn without vetoing dispatch");
                Console.WriteLine($"PASS {map.Code} seat {seat} reachable mainland depot and dock, private apron warning");
            }
        }
    }
}
