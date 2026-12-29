#nullable enable
using System;
using System.Linq;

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
                // This survey has two mainland ports at each width. The
                // detached eastern district on 68231 is a refusal control
                // in CoastOpening, unsuitable for the two positive orders.
                var map=RidgeMap.Generate(615,compact);
                var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,map);
                var sea=map.Coast ?? throw new InvalidOperationException("Missing coast");
                var ids=game.View(seat).Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker)
                    .Select(c=>c.Id).ToArray();
                var v=game.View(seat);
                var home=Own(game,seat,Hull.Base);
                var mainland=v.Units.Single(c=>c.Id==ids[1]);
                static long Distance(int x,int y,int tx,int ty)
                {
                    long dx=(long)x-tx,dy=(long)y-ty;
                    return dx*dx+dy*dy;
                }
                int bank=v.BankOf(seat);
                var layout=v.Layout;
                // Place the observer on a supported work face with an
                // actual sight line to a body in the apron. The six-metre
                // construction approach is covered separately by DockOrders.
                bool Apron(ShoreSite p,RidgeSite site,out (int X,int Y) walk,out (int X,int Y) plug)
                {
                    int gap=layout.Scale.Gap(Hull.Worker,Hull.Worker);
                    int sight=RidgeAdvance.Sight(v,Hull.Worker);
                    foreach(var face in DockStations(layout,p,site))
                    {
                        if(!layout.MainlandAccess(bank,face.X,face.Y)) continue;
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
                // Select the contest together: a connected face, buildable
                // land and an isolated worker closer to both than the mainland
                // hand. A good berth by the home need not admit that contest.
                var land=layout.MainlandSites(bank).ToArray();
                var islands=sea.Islands.ToArray()
                    .Select(a=>(X:(a.L+a.R)/2,Y:(a.T+a.B)/2))
                    .Where(q=>sea.Disconnected(q.X,q.Y,mainland.X,mainland.Y) &&
                        RidgeConvoy.Fits(layout,Hull.Worker,q.X,q.Y)).ToArray();
                Require(islands.Length>0,$"No supported isolated worker on {map.Code} seat {seat}");
                (ShoreSite Dock,(int X,int Y) Lot,(int X,int Y) Walk,(int X,int Y) Plug,
                    (int X,int Y) Island,(int X,int Y) Far) Choices()
                {
                    long Nearest(ShoreSite p)=>islands.Min(q=>Distance(q.X,q.Y,p.X,p.Y));
                    foreach(var p in DockCandidates(v,mainland).OrderBy(Nearest))
                    {
                        var dockSite=RidgeSiting.Site(layout,0,seat,Hull.Dock,p.X,p.Y,p.Heading,bank);
                        if(!Apron(p,dockSite,out var walk,out var plug)) continue;
                        var near=islands.OrderBy(q=>Distance(q.X,q.Y,p.X,p.Y)).First();
                        long gap=Distance(near.X,near.Y,p.X,p.Y);
                        var stand=(mainland.X,mainland.Y);
                        if(Distance(stand.X,stand.Y,p.X,p.Y)<=gap)
                        {
                            // The open bridges can put a farther worker on
                            // the same mainland beyond the local catchment.
                            stand=land.Concat(layout.MainlandSites(1-bank))
                                .Where(q=>Distance(q.X,q.Y,p.X,p.Y)>gap)
                                .OrderBy(q=>Distance(q.X,q.Y,mainland.X,mainland.Y))
                                .FirstOrDefault(q=>RidgeHomestead.CanPlaceCrew(v,ids[1],q.X,q.Y));
                            if(stand==default) continue;
                        }
                        foreach(var q in land.OrderBy(q=>Distance(q.X,q.Y,p.X,p.Y)))
                        {
                            if(Distance(near.X,near.Y,q.X,q.Y)>=Distance(stand.X,stand.Y,q.X,q.Y))continue;
                            var site=RidgeSiting.Site(layout,0,seat,Hull.Depot,q.X,q.Y,bank:bank);
                            if(!site.Overlaps(dockSite) && RidgeSiting.Probe(v,mainland.Id,Hull.Depot,q.X,q.Y)=="" &&
                                RidgeSiting.WorkFaces(layout,site).Any(face=>layout.MainlandAccess(bank,face.X,face.Y)))
                                return (p,q,walk,plug,near,stand);
                        }
                    }
                    throw new InvalidOperationException($"No supported mainland projects on {map.Code} seat {seat}");
                }
                var (dock,lot,walk,plug,islandStand,far)=Choices();
                if(far!=(mainland.X,mainland.Y))
                {
                    Require(RidgeConvoy.Plan(layout,Hull.Worker,mainland.X,mainland.Y,far.X,far.Y)!=null,
                        $"Unreachable mainland stand {map.Code} seat {seat} {far}");
                    PlaceBridgeCrew(game,seat,ids[1],far.X,far.Y);
                }
                PlaceBridgeCrew(game,seat,ids[0],islandStand.X,islandStand.Y);
                Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.BothReady,"Placement selection readiness");
                game.Step();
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
                // Stage only the obstruction and its observation. The paid
                // placements above started from legal opening deployments.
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
