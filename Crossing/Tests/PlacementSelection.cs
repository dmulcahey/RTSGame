#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Dispatch accepts an isolated worker's order and holds the paid
        // project for a route. Only its owner can free this site. The same
        // placement must start normally from the mainland.
        internal static void PlacementSelection()
        {
            var cfg=Preset((GridField("startAlloy"),1200),(GridField("startingWorkers"),2),
                (GridField("startingGuards"),0),(GridField("weatherTicks"),0));
            foreach(bool compact in new[]{false,true})
            foreach(int seat in new[]{0,1})
            {
                var map=RidgeMap.Generate(68231,compact);
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Placement selection readiness");
                game.Step();
                var sea=map.Coast ?? throw new InvalidOperationException("Missing coast");
                var ids=game.View(seat).Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker)
                    .Select(c=>c.Id).ToArray();
                var v=ShelterPacket(game,seat);
                var home=Own(game,seat,Hull.Base);
                var mainland=v.Units.Single(c=>c.Id==ids[1]);
                static long Distance(int x,int y,int tx,int ty)
                {
                    long dx=(long)x-tx,dy=(long)y-ty;
                    return dx*dx+dy*dy;
                }
                // Survey a real dock with a supported inland depot. An
                // angled bank need not have level ground a fixed distance
                // behind its apron, even when the apron itself is clear.
                int bank=v.BankOf(seat);
                var layout=v.Layout;
                // Place the observer on a supported work face with an
                // actual sight line to a body in the apron. The six-metre
                // construction approach is covered separately by DockOrders.
                bool Apron(ShoreSite p,RidgeSite site,out (int X,int Y) walk,out (int X,int Y) plug)
                {
                    int gap=layout.Scale.Gap(Hull.Worker,Hull.Worker);
                    int sight=RidgeAdvance.Sight(v,Hull.Worker);
                    foreach(var face in RidgeSiting.WorkFaces(layout,site))
                    {
                        if(!RidgeConvoy.Fits(layout,Hull.Worker,face.X,face.Y)) continue;
                        foreach(var q in ApronStands(v,p,site))
                        {
                            long d=Distance(face.X,face.Y,q.X,q.Y);
                            if(d<(long)gap*gap || d>(long)sight*sight ||
                                !layout.FireLine(face.X,face.Y,q.X,q.Y)) continue;
                            walk=face; plug=q;
                            return true;
                        }
                    }
                    walk=plug=default;
                    return false;
                }
                (ShoreSite Dock,(int X,int Y) Lot,(int X,int Y) Walk,(int X,int Y) Plug) Choices()
                {
                    var shape=map.Scale.For(v.Own,Hull.Depot);
                    int stride=2*shape.HalfX+Clearance;
                    foreach(var p in DockCandidates(v,mainland))
                    {
                        if(!layout.MainlandAccess(bank,p.Service.X,p.Service.Y)) continue;
                        var dockSite=RidgeSiting.Site(layout,0,seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                        if(!Apron(p,dockSite,out var walk,out var plug)) continue;
                        for(int back=p.Pier.DryLength+shape.HalfY+Clearance;back<=RidgeCoast.Apron;back+=stride)
                        foreach(int side in new[]{0,-1,1,-2,2})
                        {
                            var q=p.At(-back,stride*side);
                            if(!layout.MainlandAccess(bank,q.X,q.Y) ||
                                RidgeSiting.Probe(v,mainland.Id,Hull.Depot,q.X,q.Y)!="") continue;
                            var site=RidgeSiting.Site(layout,0,seat,Hull.Depot,q.X,q.Y,bank:bank);
                            if(RidgeSiting.WorkFaces(layout,site).Any(face=>layout.MainlandAccess(bank,face.X,face.Y)))
                                return (p,q,walk,plug);
                        }
                    }
                    throw new InvalidOperationException($"No supported mainland projects on {map.Code} seat {seat}");
                }
                var (dock,lot,walk,plug)=Choices();
                // Stage the selection contest only. The closer isolated
                // worker must still need a ferry. When home is closer than
                // every island, put the other worker farther down its same
                // surveyed mainland. Both actual dispatches check travel.
                var islandStand=sea.Islands.ToArray()
                    .Select(a=>(X:(a.L+a.R)/2,Y:(a.T+a.B)/2))
                    .Where(q=>sea.Disconnected(q.X,q.Y,mainland.X,mainland.Y) &&
                        RidgeConvoy.Fits(layout,Hull.Worker,q.X,q.Y))
                    .OrderBy(q=>Distance(q.X,q.Y,dock.X,dock.Y)).FirstOrDefault();
                Require(islandStand!=default,$"No supported isolated worker on {map.Code} seat {seat}");
                bool Farther(int x,int y)=>
                    Distance(x,y,dock.X,dock.Y)>Distance(islandStand.X,islandStand.Y,dock.X,dock.Y) &&
                    Distance(x,y,lot.X,lot.Y)>Distance(islandStand.X,islandStand.Y,lot.X,lot.Y);
                if(!Farther(mainland.X,mainland.Y))
                {
                    var far=layout.MainlandSites(bank).Where(q=>Farther(q.X,q.Y))
                        .OrderBy(q=>Distance(q.X,q.Y,mainland.X,mainland.Y))
                        .FirstOrDefault(q=>RidgeConvoy.Fits(layout,Hull.Worker,q.X,q.Y));
                    Require(far!=default && RidgeConvoy.Plan(layout,Hull.Worker,mainland.X,mainland.Y,far.X,far.Y)!=null,
                        $"Unreachable mainland stand {map.Code} seat {seat} {far}");
                    game.StageReach(ids[1],far);
                }
                game.StageReach(ids[0],islandStand);
                v=ShelterPacket(game,seat);
                mainland=v.Units.Single(c=>c.Id==ids[1]);
                Require(RidgeSiting.SelectBuilder(v,ids,Hull.Depot,home.X,home.Y,out var reason)==null &&
                    reason.Length!=0,"A different worker bypassed an occupied site");

                void Choose(Hull kind,Maneuver action,int x,int y,int heading=0)
                {
                    var near=v.Units.Single(c=>c.Id==ids[0]);
                    Require(Distance(near.X,near.Y,x,y)<Distance(mainland.X,mainland.Y,x,y) &&
                        v.Units.Where(c=>ids.Contains(c.Id)).All(c=>c.State==Work.Idle) &&
                        RidgeSiting.Ready(v,ids[0],kind).Length==0 &&
                        RidgeSiting.SelectBuilder(v,ids,kind,x,y,out var reason,heading:heading)?.Id==ids[0] &&
                        reason.Length==0,"Unexpected selection for a closer, idle island worker");
                    foreach(int id in ids)
                    {
                        bool island=id==ids[0];
                        var rival=SeatPacket(game.View(1-seat));
                        Require(RidgeSiting.SelectBuilder(v,new[]{id},kind,x,y,out var need,heading:heading)?.Id==id &&
                            need.Length==0 && game.Apply(seat,new Directive(action,id,x,y,heading)),
                            $"Worker {id} refused {kind} on {map.Code}");
                        var paid=ShelterPacket(game,seat);
                        var worker=paid.Units.Single(c=>c.Id==id);
                        Require(paid.Stock==v.Stock-cfg.Price(kind) && worker.Placement && worker.FoundationId==0 &&
                            worker.State==Work.Build && worker.RouteHeld==island &&
                            (!island || worker.Standby==Standby.NoLane) &&
                            (worker.PlannedKind,worker.PlannedX,worker.PlannedY,worker.PlannedHeading)==(kind,x,y,heading) &&
                            rival.SequenceEqual(SeatPacket(game.View(1-seat))),
                            $"Wrong fee, route, position or rival disclosure for {id} on {map.Code}");
                        int otherWorker=island ? ids[1] : ids[0];
                        Require(RidgeSiting.SelectBuilder(paid,new[]{otherWorker},kind,x,y,out var busy,heading:heading)==null &&
                            busy.Length!=0 && !game.Apply(seat,new Directive(action,otherWorker,x,y,heading)),
                            "A second worker took a paid site");
                        Order(game,seat,Maneuver.Stop,id);
                        var stopped=ShelterPacket(game,seat);
                        Require(stopped.Stock==v.Stock && !stopped.Units.Single(c=>c.Id==id).Placement,
                            "Unstarted placement did not release its site and refund exactly once");
                        v=stopped;
                    }
                }
                Choose(Hull.Depot,Maneuver.PlaceDepot,lot.X,lot.Y);
                Choose(Hull.Dock,Maneuver.PlaceDock,dock.X,dock.Y,dock.Heading);
                // Touch the tip of a real arm along the ferry's long axis.
                // The center of the open slip is not a collision surface.
                var pier=RidgeSiting.Site(v.Layout,0,seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
                int extent=dock.Pier.WetLength+map.Scale.For(v.Own,Hull.Ferry).HalfY;
                int arm=(dock.Pier.DockHalf+dock.Pier.SlipHalf)/2;
                bool Occupied(int distance,int lateral)
                {
                    var point=dock.At(distance,lateral);
                    return Duel.OnFootprint(v.Layout,pier,v.Own,Hull.Ferry,point.X,point.Y,
                        dock.Heading,dock.DX,dock.DY);
                }
                // An oblique arm and a moving capsule each quantize to the
                // nearest millimetre. Check the transition at 1 mm intervals
                // across their combined rounding envelope, including both arms.
                foreach(int side in new[]{-arm,arm})
                {
                    bool gap=false;
                    for(int mm=-2;mm<=2;mm++)
                    {
                        bool contact=Occupied(extent+mm,side);
                        Require(!Occupied(extent+mm,0) && !(gap && contact) &&
                            (mm!=-2 || contact) && (mm!=2 || !contact),
                            "Incorrect launch clearance or filled dock slip");
                        gap=!contact;
                    }
                }
                int other=Own(game,1-seat,Hull.Worker).Id;
                var quiet=SeatPacket(game.View(seat));
                game.StageReach(other,plug);
                var hidden=ShelterPacket(game,seat);
                Require(quiet.SequenceEqual(SeatPacket(game.View(seat))) &&
                    !hidden.Units.Any(c=>c.Id==other) && !RidgeSiting.InUse(hidden,pier,ids[1]) &&
                    RidgeSiting.Probe(hidden,ids[1],Hull.Dock,dock.X,dock.Y,dock.Heading).Length==0,
                    "A hidden obstruction changed the preview");
                game.StageReach(ids[1],walk);
                game.Step();
                var seen=ShelterPacket(game,seat);
                Require(seen.Units.Any(c=>c.Id==other) && RidgeSiting.InUse(seen,pier,ids[1]) &&
                    RidgeSiting.Probe(seen,ids[1],Hull.Dock,dock.X,dock.Y,dock.Heading).Length==0 &&
                    game.Apply(seat,new Directive(Maneuver.PlaceDock,ids[1],dock.X,dock.Y,dock.Heading)),
                    "A visible apron occupant must warn without vetoing dispatch");
                Console.WriteLine($"PASS {map.Code} seat {seat} held island order, reachable mainland depot and dock, private apron warning");
            }
        }
    }
}
