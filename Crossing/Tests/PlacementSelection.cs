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
            // Keep the oblique compact pier and the two wide berths.
            // Search the other coast when no home berth fits both roles.
            foreach(var map in new[]{false,true}.Select(compact=>RidgeMap.Generate(615,compact)))
            foreach(int seat in new[]{0,1})
            {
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
                int pad=v.HomePad;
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
                        if(!layout.MainlandAccess(pad,face.X,face.Y)) continue;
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
                var land=layout.MainlandSites(pad).ToArray();
                var islands=sea.Islands.ToArray()
                    .Select(a=>(X:(a.L+a.R)/2,Y:(a.T+a.B)/2))
                    .Where(q=>sea.Disconnected(q.X,q.Y,mainland.X,mainland.Y) &&
                        RidgeConvoy.Fits(layout,Hull.Worker,q.X,q.Y)).ToArray();
                Require(islands.Length>0,$"No supported isolated worker on {map.Code} seat {seat}");
                (ShoreSite Dock,(int X,int Y) Lot,(int X,int Y) Walk,(int X,int Y) Plug,
                    (int X,int Y) Island,(int X,int Y) Far) Choices()
                {
                    long Nearest(ShoreSite p)=>islands.Min(q=>Distance(q.X,q.Y,p.X,p.Y));
                    bool Reach((int X,int Y) from,(int X,int Y) to)=>from==to ||
                        RidgeConvoy.Plan(layout,Hull.Worker,from.X,from.Y,to.X,to.Y)!=null;
                    foreach(var p in DockCandidates(v,mainland).OrderBy(Nearest))
                    {
                        var dockSite=RidgeSiting.Site(layout,0,seat,Hull.Dock,p.X,p.Y,p.Heading);
                        if(!Apron(p,dockSite,out var walk,out var plug)) continue;
                        var near=islands.OrderBy(q=>Distance(q.X,q.Y,p.X,p.Y)).First();
                        long gap=Distance(near.X,near.Y,p.X,p.Y);
                        var stand=(mainland.X,mainland.Y);
                        if(Distance(stand.X,stand.Y,p.X,p.Y)<=gap)
                        {
                            // A farther recommendation must still lie in
                            // this seat's permitted founding region.
                            stand=land
                                .Where(q=>layout.InHomeland(pad,q.X,q.Y) && Distance(q.X,q.Y,p.X,p.Y)>gap)
                                .OrderBy(q=>Distance(q.X,q.Y,mainland.X,mainland.Y))
                                .FirstOrDefault(q=>RidgeHomestead.CanPlaceCrew(v,ids[1],q.X,q.Y));
                            if(stand==default) continue;
                        }
                        if(!Reach(stand,walk)) continue;
                        foreach(var q in land.OrderBy(q=>Distance(q.X,q.Y,p.X,p.Y)))
                        {
                            if(Distance(near.X,near.Y,q.X,q.Y)>=Distance(stand.X,stand.Y,q.X,q.Y))continue;
                            var site=RidgeSiting.Site(layout,0,seat,Hull.Depot,q.X,q.Y);
                            if(!site.Overlaps(dockSite) && RidgeSiting.Probe(v,mainland.Id,Hull.Depot,q.X,q.Y)=="" &&
                                RidgeSiting.WorkFaces(layout,site).Any(face=>Reach(stand,face)))
                                return (p,q,walk,plug,near,stand);
                        }
                    }
                    throw new InvalidOperationException($"No supported mainland projects on {map.Code} seat {seat}");
                }
                var (dock,lot,walk,plug,islandStand,far)=Choices();
                if(far!=(mainland.X,mainland.Y))
                    Require(RidgeConvoy.Plan(layout,Hull.Worker,mainland.X,mainland.Y,far.X,far.Y)!=null,
                        $"Unreachable mainland stand {map.Code} seat {seat} {far}");
                PlaceBridgeCrew(game,seat,ids[1],far.X,far.Y);
                // Keep the occupied mainland draw. The detached island
                // must be refused without changing either seat report.
                var before=game.View(seat);
                var mine=new SeatReceiver();
                var theirs=new SeatReceiver();
                var own=mine.ReadSnapshot(before);
                var otherOpening=theirs.ReadSnapshot(game.View(1-seat));
                DuelView Report()
                {
                    mine.ReadSnapshot(game.View(seat),out var report);
                    return report;
                }
                var (ix,iy)=islandStand;
                Require(At(before.ReportedContact(ids[1])!,far),"Mainland crew moved off the selected stand");
                Require(!layout.MainlandAccess(pad,ix,iy) && !layout.InHomeland(pad,ix,iy) &&
                    !RidgeHomestead.CanPlaceCrew(before,ids[0],ix,iy) &&
                    !game.Apply(seat,new Directive(Maneuver.FoundHome,ids[0],ix,iy,flags:OrderFlags.Exact)) &&
                    own.SequenceEqual(mine.ReadSnapshot(game.View(seat))) &&
                    otherOpening.SequenceEqual(theirs.ReadSnapshot(game.View(1-seat))),
                    $"Invalid island opening accepted or disclosed on {map.Code} seat {seat}");
                Require(game.Apply(0,Ready) && game.Apply(1,Ready) && game.AllActiveSeatsReady,"Placement selection readiness");
                game.Step();
                // Stage an isolated survivor after a legal opening. The
                // position must be physically free, and cannot have a
                // walking route from the occupied mainland.
                Require(game.OpenForStage(ids[0],ix,iy) &&
                    Duel.FieldRoute(far.X,far.Y,ix,iy,game.View(seat).Layout,Hull.Worker)==null,
                    $"No isolated stand on {map.Code} seat {seat} at {islandStand}");
                game.StageReach(ids[0],islandStand);
                game.Step();
                Console.WriteLine($"PLACEMENT {map.Code} seat={seat} refused island={islandStand} staged after opening, "+
                    $"mainland={far} depot={lot} dock={dock.X}/{dock.Y}");
                v=Report();
                mainland=v.Units.Single(c=>c.Id==ids[1]);
                Require(RidgeSiting.SelectBuilder(v,ids,Hull.Depot,home.X,home.Y,out var reason)==null &&
                    reason.Length!=0,"A different worker bypassed an occupied site");

                void Choose(Hull kind,Maneuver action,int x,int y,int heading=0)
                {
                    var near=v.Units.Single(c=>c.Id==ids[0]);
                    Require(At(near,islandStand) && At(mainland,far) &&
                        Distance(near.X,near.Y,x,y)<Distance(mainland.X,mainland.Y,x,y) &&
                        v.Units.Where(c=>ids.Contains(c.Id)).All(c=>c.State==Work.Idle) &&
                        RidgeSiting.Ready(v,ids[0],kind).Length==0 &&
                        RidgeSiting.SelectBuilder(v,ids,kind,x,y,out var reason,heading:heading)?.Id==ids[0] &&
                        reason.Length==0,"Unexpected selection for a closer, idle island worker");
                    foreach(int id in ids)
                    {
                        bool island=id==ids[0];
                        var rival=theirs.ReadSnapshot(game.View(1-seat));
                        Require(RidgeSiting.SelectBuilder(v,new[]{id},kind,x,y,out var need,heading:heading)?.Id==id &&
                            need.Length==0 && game.Apply(seat,new Directive(action,id,x,y,heading)),
                            $"Worker {id} refused {kind} on {map.Code}");
                        var paid=Report();
                        var worker=paid.Units.Single(c=>c.Id==id);
                        Require(paid.Stock==v.Stock-cfg.Price(kind) && paid.Rare==v.Rare-cfg.RareCost(kind) &&
                            worker.PaidAlloy==cfg.Price(kind) && worker.PaidRare==cfg.RareCost(kind) &&
                            worker.Placement && worker.FoundationId==0 &&
                            worker.State==Work.Build && worker.RouteHeld==island &&
                            (!island || worker.Standby==Standby.NoLane) &&
                            (worker.PlannedKind,worker.PlannedX,worker.PlannedY,worker.PlannedHeading)==(kind,x,y,heading) &&
                            rival.SequenceEqual(theirs.ReadSnapshot(game.View(1-seat))),
                            $"Wrong {kind} order {id} on {map.Code}: fee={worker.PaidAlloy}/{worker.PaidRare}, " +
                            $"held={worker.RouteHeld}/{worker.Standby}, planned={worker.PlannedX}/{worker.PlannedY}/{worker.PlannedHeading}");
                        if(!island)
                        {
                            var site=RidgeSiting.Site(paid.Layout,0,seat,kind,x,y,heading);
                            var target=(worker.TargetX,worker.TargetY);
                            Require(RidgeSiting.WorkFaces(paid.Layout,site).Contains(target) &&
                                OrderedTravelTicks(game,seat,id,target)>0,
                                $"Unreachable {kind} work face on {map.Code} seat {seat} from {far} to {target}");
                        }
                        int otherWorker=island ? ids[1] : ids[0];
                        Require(RidgeSiting.SelectBuilder(paid,new[]{otherWorker},kind,x,y,out var busy,heading:heading)==null &&
                            busy.Length!=0 && !game.Apply(seat,new Directive(action,otherWorker,x,y,heading)),
                            "A second worker took a paid site");
                        var held=mine.ReadSnapshot(game.View(seat));
                        Require(!game.Apply(1-seat,new Directive(Maneuver.Stop,id)) &&
                            held.SequenceEqual(mine.ReadSnapshot(game.View(seat))),"A rival cancelled a private reservation");
                        Order(game,seat,Maneuver.Stop,id);
                        var stopped=Report();
                        var cleared=stopped.Units.Single(c=>c.Id==id);
                        Require(stopped.Stock==v.Stock && stopped.Rare==v.Rare && !cleared.Placement &&
                            cleared.PaidAlloy==0 && cleared.PaidRare==0,
                            "Unstarted placement did not release its site and refund exactly once");
                        Order(game,seat,Maneuver.Stop,id);
                        v=Report();
                        Require(v.Stock==stopped.Stock && v.Rare==stopped.Rare,"Repeat stop refunded escrow twice");
                    }
                }
                Choose(Hull.Depot,Maneuver.PlaceDepot,lot.X,lot.Y);
                Choose(Hull.Dock,Maneuver.PlaceDock,dock.X,dock.Y,dock.Heading);
                var pier=RidgeSiting.Site(v.Layout,0,seat,Hull.Dock,dock.X,dock.Y,dock.Heading);
                CheckArmClearance(v,pier,dock);
                // Stage the obstruction and then its observer. Compare
                // reports before and after the observer can see the apron.
                int other=Own(game,1-seat,Hull.Worker).Id;
                var quiet=mine.ReadSnapshot(game.View(seat));
                game.StageReach(other,plug);
                var hidden=Report();
                Require(quiet.SequenceEqual(mine.ReadSnapshot(game.View(seat))) &&
                    !hidden.Units.Any(c=>c.Id==other) && !RidgeSiting.InUse(hidden,pier,ids[1]) &&
                    RidgeSiting.Probe(hidden,ids[1],Hull.Dock,dock.X,dock.Y,dock.Heading).Length==0,
                    "A hidden obstruction changed the preview");
                game.StageReach(ids[1],walk);
                game.Step();
                var seen=Report();
                Require(seen.Units.Any(c=>c.Id==other) && RidgeSiting.InUse(seen,pier,ids[1]) &&
                    RidgeSiting.Probe(seen,ids[1],Hull.Dock,dock.X,dock.Y,dock.Heading).Length==0 &&
                    game.Apply(seat,new Directive(Maneuver.PlaceDock,ids[1],dock.X,dock.Y,dock.Heading)),
                    "A visible apron occupant must warn without vetoing dispatch");
                Scenario.ObserveOutcome($"placement/{(map.Span==RidgeMap.CompactInset ? "C" : "W")}-seat-{seat}",
                    new { Seat=seat, map.SurveyStamp, MapSpan=map.Span, game.Tick, Worker=ids[1], RivalWorker=other,
                         InitiallyHidden=!hidden.Units.Any(c=>c.Id==other), Revealed=seen.Units.Any(c=>c.Id==other) }, casePrefix: "ESTUARY.");
                Console.WriteLine($"PASS {map.Code} seat {seat} held island order, reachable mainland depot and dock, private apron warning");
            }
        }

        // A rounded firing line falsely closed a real gap at the 615
        // compact west pier. Compare the actual snapped arm centre and
        // parallel ferry support along the installed axis. Keep the same
        // half-millimetre contact boundary as the ground sweep.
        private static void CheckArmClearance(DuelView view,RidgeSite pier,ShoreSite dock)
        {
            var map=view.Layout;
            var ship=map.Scale.For(view.Own,Hull.Ferry);
            int wet=dock.Pier.WetLength,depth=wet/2;
            int arm=(dock.Pier.DockHalf+dock.Pier.SlipHalf)/2;
            double angle=dock.Heading*Math.PI/RidgeHeading.HalfTurn;
            double east=Math.Sin(angle),south=-Math.Cos(angle);
            Require(RidgeConvoy.Bearing(dock.DX,dock.DY)==dock.Heading,"Ferry probe misaligned");
            bool Occupied((int X,int Y) p)=>Duel.OnFootprint(map,pier,view.Own,Hull.Ferry,
                p.X,p.Y,dock.Heading,dock.DX,dock.DY);
            foreach(int side in new[]{-arm,arm})
            {
                var centre=dock.At(wet-depth,side);
                bool inside=false,touch=false,clear=false;
                // Adjacent one-mm rows sample tangency even when an
                // oblique forward step changes both world coordinates.
                for(int lateral=-1;lateral<=1;lateral++)
                for(int mm=-2;mm<=2;mm++)
                {
                    int run=wet+ship.HalfY+mm;
                    var p=dock.At(run,side+lateral);
                    double gap=(p.X-centre.X)*east+(p.Y-centre.Y)*south-depth-ship.HalfY;
                    bool contact=Occupied(p);
                    Require(contact==(gap<=.5) && !Occupied(dock.At(run)) &&
                        (mm!=-2 || contact) && (mm!=2 || !contact),
                        $"Ferry arm {map.Code} at {dock.X}/{dock.Y} heading {dock.Heading} "+
                        $"side {side} row {lateral} offset {mm} gap {gap:F4} contact {contact}");
                    inside|=gap<-.5;
                    touch|=Math.Abs(gap)<=.5;
                    clear|=gap>.5;
                }
                Require(inside && touch && clear,"Missing ferry penetration, contact or clearance witness");
            }
        }
    }
}
