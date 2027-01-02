#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // Read the actual order's pending corners, not another route search.
        internal (int X,int Y)[] OrderedNorth(int actor) =>
            Find(actor)!.Path?.ToArray() ?? Array.Empty<(int,int)>();
        private sealed partial class RidgeOpponent
        {
            internal int KnownBuilding(DuelView view)
            {
                int target=Destination(view,null);
                return target<0 ? 0 : search[target].BuildingId;
            }
        }

        internal static Func<DuelView,int> RecallFrontier()
        {
            var brain=new RidgeOpponent();
            return view=>
            {
                brain.Survey(view,view.Units.Where(c=>c.Seat!=view.Seat).ToArray());
                return brain.KnownBuilding(view);
            };
        }
        internal bool SurveyedNorth(int seat,int x,int y)=>RidgeVisible(seat,x,y);
        // Stage a second real receiving foundation on a supportable
        // approach, independent of the result of any navigation query.
        internal RidgeSite FrontierDepot(int seat)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            var __semanticResult = FrontierDepotSemanticCore(seat);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.FrontierDepotPreparation(tick, cursor, sha, seat, __semanticResult.Id, __semanticResult.Seat, __semanticResult.Kind, __semanticResult.X, __semanticResult.Y, __semanticResult.Heading, __semanticResult.HalfX, __semanticResult.HalfY, __semanticResult.LocalHalfX, __semanticResult.LocalHalfY));
            return __semanticResult;
        }

        private RidgeSite FrontierDepotSemanticCore(int seat)
        {
            using var edit=new Scenario.Edit(this);
            var map=CurrentPassages;
            var home=SiteOf(units.First(u=>u.Seat==seat && u.Kind==Hull.Base && u.Health>0));
            var receive=home.Delivery(0,false);
            var k=works[seat];
            var shop=CampusReport.Proposed(seat,sides[seat],k.X,k.Y,true,k.Heading,map.Scale);
            // Eight bearings missed every legal foundation on the 615
            // opening. Search complete rings on the relief grid, preserving
            // the receiving faces and the room needed to unfold the kiln.
            const int pitch=RidgeMap.ReliefPitch;
            for(int ring=1;ring<=2*RidgeHomestead.Radius/pitch;ring++)
            for(int dx=-ring;dx<=ring;dx++)
            for(int dy=-ring;dy<=ring;dy++)
            {
                if(Math.Max(Math.Abs(dx),Math.Abs(dy))!=ring) continue;
                int x=home.X+dx*pitch,y=home.Y+dy*pitch;
                var site=RidgeSiting.Site(map,0,seat,Hull.Depot,x,y);
                var face=site.Delivery(0,false);
                if(site.Blocks(receive.X,receive.Y) ||
                    k.Phase==SitePhase.Cold && sides[seat]==Side.FarShore && site.Overlaps(shop) ||
                    !map.Fits(site) || !WorksClear(site) || map.Blocked(face.X,face.Y) ||
                    !RidgeSiting.WorkFaces(map,site).Any()) continue;
                var depot=RidgeAdd(seat,Hull.Depot,(x,y));
                RefreshBuildings();
                return SiteOf(depot);
            }
            throw new InvalidOperationException($"No free depot foundation on {map.Code} near {(home.X,home.Y)}");
        }

        internal bool OpenForStage(int actor,int x,int y)=>RidgeOpen(Find(actor)!,x,y);

        internal int StageReceivingDepot(RidgeSite site)
        {
            if(!CurrentPassages.Fits(site) || !WorksClear(site))
                throw new InvalidOperationException("Receiving control needs a clear depot foundation");
            using var edit=new Scenario.Edit(this);
            var depot=RidgeAdd(site.Seat,Hull.Depot,(site.X,site.Y));
            RefreshBuildings();
            return depot.Id;
        }

        internal static bool InReceiverTrafficRange(int dx,int dy) =>
            Math.Abs(dx)<=TrafficX && Math.Abs(dy)<=TrafficY;

        internal bool ReportsParkedWorker(int carrier,int blocker)
        {
            var worker=Find(carrier)!;
            var body=Find(blocker)!;
            using var scratch=new DetourScratch(this);
            Parked(worker,worker.X,worker.Y,PositionCandidates(),scratch.Boxes,keepDestination:false);
            int r=Gap(worker,body)+2;
            return scratch.Boxes.Contains((body.MapX-r,body.MapY-r,body.MapX+r,body.MapY+r));
        }

        internal void CheckReceivingEdgeMemo(int carrier,int blocker,int yard,(int X,int Y) firstTurn)
        {
            var worker=Find(carrier)!;
            var parked=Find(blocker)!;
            var from=(X:worker.MapX,Y:worker.MapY);
            var map=PassagePlan(worker,from.X,from.Y);
            using var traffic=new DetourScratch(this);
            Parked(worker,from.X,from.Y,PositionCandidates(),traffic.Boxes,keepDestination:false);
            int radius=Gap(worker,parked)+2;
            int box=traffic.Boxes.IndexOf((parked.MapX-radius,parked.MapY-radius,parked.MapX+radius,parked.MapY+radius));
            if(box<0 || map.ConvoyWalls(worker.Kind).Boxes.Length<=Battlefield.CornerRows.Limit)
                throw new InvalidOperationException("Receiving edge control needs an oversized graph and the reported parked body.");
            // Use a clear part of the existing terrain leg. Another visible
            // occupant may invalidate its far end even when the saved blocker
            // itself leaves that entire leg open.
            var boxes=traffic.Boxes.ToArray();
            (int X,int Y)? clearPoint=null;
            for(int i=8;i>0;i--)
            {
                var point=(X:from.X+(firstTurn.X-from.X)*i/8,Y:from.Y+(firstTurn.Y-from.Y)*i/8);
                if(Math.Max(Math.Abs(point.X-from.X),Math.Abs(point.Y-from.Y))<=radius ||
                    !RidgeConvoy.Clear(map,worker.Kind,from.X,from.Y,point.X,point.Y) ||
                    !RidgeConvoy.Clear(map,worker.Kind,point.X,point.Y,from.X,from.Y) ||
                    !Battlefield.Clear(boxes,from.X,from.Y,point.X,point.Y) ||
                    !Battlefield.Clear(boxes,point.X,point.Y,from.X,from.Y)) continue;
                clearPoint=point;
                break;
            }
            if(clearPoint is not { } target)
                throw new InvalidOperationException("Receiving edge control needs an open prefix of the observed terrain leg.");

            int hits=0;
            var previous=Battlefield.RoutingSample;
            Battlefield.RoutingSample=hit=>
            {
                previous?.Invoke(hit);
                if(hit) hits++;
            };
            try
            {
                void Check(RidgeMap board,List<(int L,int T,int R,int B)> parkedBoxes,
                    (int X,int Y) start,(int X,int Y) end,int expectedHits,bool blocked=false)
                {
                    hits=0;
                    var leg=RidgeConvoy.PlanLeg(this,board,worker.Kind,start.X,start.Y,end.X,end.Y,parkedBoxes);
                    if(hits!=expectedHits || (blocked ? leg.Resolution!=Battlefield.RouteResolution.Unreachable :
                        leg.Resolution!=Battlefield.RouteResolution.Found || leg.Direct!=end))
                        throw new InvalidOperationException($"Receiving edge {start}->{end} reused {hits} instead of " +
                            $"{expectedHits}; route {leg.Resolution} to {leg.Direct}, blocked control {blocked}.");
                }

                Check(map,traffic.Boxes,from,target,0);
                using(Navigation.Receive(this,map,worker.Kind,traffic.Boxes))
                {
                    if(Navigation.Receiving==null) throw new InvalidOperationException("Receiving memo was not admitted.");
                    Check(map,traffic.Boxes,from,target,0);
                    Check(map,traffic.Boxes,from,target,1);
                    // Equal geometry from a different traffic owner or a
                    // changed occupied map must still resolve its own edge.
                    Check(map,new(traffic.Boxes),from,target,0);
                    var changedMap=map.WithSites(map.Structures.Where(s=>s.Id!=yard).ToArray(),map.Supports);
                    if(ReferenceEquals(changedMap,map) || changedMap.SurveyStamp!=map.SurveyStamp)
                        throw new InvalidOperationException("Expected a different occupied layer on the same survey.");
                    Check(changedMap,traffic.Boxes,from,target,0);

                    var original=traffic.Boxes[box];
                    traffic.Boxes[box]=(target.X-radius,target.Y-radius,target.X+radius,target.Y+radius);
                    Check(map,traffic.Boxes,from,target,0,blocked:true);
                    traffic.Boxes[box]=original;
                    Check(map,traffic.Boxes,from,target,1);
                    Check(map,traffic.Boxes,target,from,0);
                    Check(map,traffic.Boxes,target,from,1);
                }
                if(Navigation.Receiving!=null) throw new InvalidOperationException("Receiving memo escaped its request.");
                Check(map,traffic.Boxes,from,target,0);
            }
            finally { Battlefield.RoutingSample=previous; }
        }
    }

    public static partial class DuelChecks
    {
        // Search all surveyed ground at the relief pitch. The optional
        // starting point orders the search only, never clips it to a side.
        private static IEnumerable<(int X,int Y)> SurveyStands(RidgeMap map,(int X,int Y)? anchor=null)
        {
            int pitch=RidgeMap.ReliefPitch;
            var (cx,cy)=anchor ?? (OriginX,map.Top+(map.Bottom-map.Top)/2);
            if(!map.Contains(cx,cy)) throw new ArgumentOutOfRangeException(nameof(anchor));
            yield return (cx,cy);
            int extent=Math.Max(map.Margin+Math.Abs(cx-OriginX),Math.Max(cy-map.Top,map.Bottom-cy));
            for(int radius=pitch;radius<=extent;radius+=pitch)
            for(int t=-radius;t<radius;t+=pitch)
            {
                if(map.Contains(cx+t,cy-radius)) yield return (cx+t,cy-radius);
                if(map.Contains(cx+radius,cy+t)) yield return (cx+radius,cy+t);
                if(map.Contains(cx-t,cy+radius)) yield return (cx-t,cy+radius);
                if(map.Contains(cx-radius,cy-t)) yield return (cx-radius,cy-t);
            }
        }

        // Probe public geometry only. Never use the planner to choose the
        // test corridor or silently discard a bad result after routing.
        private static (int X,int Y) OpenStrip(RidgeMap map,int length,int width,
            bool across=false,Func<int,int,bool>? accept=null,(int X,int Y)? anchor=null)
        {
            int dx=across ? length : width,dy=across ? width : length;
            foreach(var (x,y) in SurveyStands(map,anchor))
            {
                if(!map.Contains(x-dx,y-dy,Clearance) || !map.Contains(x+dx,y+dy,Clearance)) continue;
                bool Strip(int u,int v,int a,int b)=>across
                    ? map.Clear(x+v,y+u,x+b,y+a)
                    : map.Clear(x+u,y+v,x+a,y+b);
                if(Strip(0,-length,0,length) && Strip(-width,-length,-width,length) &&
                    Strip(width,-length,width,length) && Strip(-width,-length,width,-length) &&
                    Strip(-width,length,width,length) && (accept==null || accept(x,y))) return (x,y);
            }
            throw new InvalidOperationException($"{map.Code} lacks open ground for {length} by {width} near {anchor}");
        }

        // Staged disclosure fixture. The hostile weapon is outside firing
        // range but inside the worker's reaction margin, in actual sight.
        private static Contact CoverWorker(Duel d,int seat,int carrier,int side)
        {
            var v=d.View(seat);
            var worker=Actor(d,seat,carrier);
            var gun=Own(d,1-seat,Hull.Patrol);
            int range=v.Config.Range(gun.Kind),reach=range+worker.Speed*FrontierCampus.ReactionSeconds;
            int gap=(range+reach)/2;
            foreach(var (dx,dy) in new[]{(side,0),(0,-1),(0,1),(-side,0)})
            {
                int x=worker.X+gap*dx,y=worker.Y+gap*dy;
                if(!d.OpenForStage(gun.Id,x,y) || !v.Layout.FireLine(x,y,worker.X,worker.Y) ||
                    !RidgeVision.Current(v,x,y)) continue;
                d.StageReach(gun.Id,(x,y));
                var seen=d.View(seat).Units.Single(c=>c.Id==gun.Id);
                Require(!RidgeTargeting.Within(v.Layout,seen,worker.X,worker.Y,range) &&
                    RidgeTargeting.Within(v.Layout,seen,worker.X,worker.Y,reach),"Bad hold distance");
                return gun;
            }
            throw new InvalidOperationException($"No exposed hold at {worker.X},{worker.Y} on seat {seat}");
        }

        private static void SurveyTrip(RidgeMap map,(int X,int Y) from,(int X,int Y) to,
            IEnumerable<(int X,int Y)> path,string label)
        {
            var a=from;
            foreach(var b in path)
            {
                Require(map.Clear(a.X,a.Y,b.X,b.Y),label+$" illegal travel {a} to {b}");
                a=b;
            }
            Require(a==to,label+$" final {a} expected {to}");
        }

        // Two opposite disclosed gun positions must force opposite detours.
        // Before disclosure both movements must leave the exact route alone.
        private static void FrontierAlternates(Duel d,int seat,string label)
        {
            var v=d.View(seat);
            var map=v.Layout;
            int speed=Own(d,seat,Hull.Worker).Speed;
            int range=v.Config.Range(Hull.Patrol);
            int reach=range+speed*FrontierCampus.ReactionSeconds;
            int eyeDistance=range+speed;
            var guns=d.View(1-seat).Units.Where(c=>c.Seat!=seat && c.Kind==Hull.Patrol).Take(2).ToArray();
            var eyes=v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).Take(2).ToArray();
            int Offset(int i)=>i==0 ? -reach/2 : reach/2;

            // A clear centreline and side rails can still enclose a blocked
            // diagonal. Require a real choice on each flank of either patrol
            // before asking for a route. Check both directions independently.
            int radius=reach+RidgeBody.Bound(Hull.Patrol,map.Scale)+Battlefield.CornerPad;
            bool Leg(int x0,int y0,int x1,int y1)=>
                RidgeConvoy.Clear(map,Hull.Worker,x0,y0,x1,y1) &&
                RidgeConvoy.Clear(map,Hull.Worker,x1,y1,x0,y0);
            bool Flank(int a,int b,int side)=>
                Leg(a,b+2*reach,side,b+radius) && Leg(side,b+radius,side,b-radius) &&
                Leg(side,b-radius,a,b-2*reach);
            var (x,y)=OpenStrip(map,2*reach,reach/2+RidgeMap.ReliefPitch,anchor:map.Pad(v.HomePad),accept:(a,b)=>
            {
                for(int i=0;i<2;i++)
                {
                    int at=a+Offset(i);
                    if(!d.OpenForStage(guns[i].Id,at,b) || !d.OpenForStage(eyes[i].Id,at,b+eyeDistance) ||
                        !map.FireLine(at,b,a,b) || !map.FireLine(at,b,at,b+eyeDistance) ||
                        RidgeVision.Current(v,at,b) ||
                        !Flank(a,b,at-radius) || !Flank(a,b,at+radius)) return false;
                }
                return true;
            });
            var from=(X:x,Y:y+2*reach);
            var to=(X:x,Y:y-2*reach);
            Stack<(int X,int Y)>? Plan((int X,int Y) a,(int X,int Y) b)=>
                FrontierCampus.Plan(d.View(seat),speed,a.X,a.Y,b.X,b.Y);
            var baseline=Plan(from,to);
            Require(baseline?.Count==1 && baseline.Peek()==to,label+" no direct public route");
            for(int i=0;i<2;i++)
            {
                int at=x+Offset(i);
                d.StageReach(guns[i].Id,(at,y));
                Require(!d.View(seat).Units.Any(c=>c.Id==guns[i].Id) &&
                    Plan(from,to)!.SequenceEqual(baseline!),label+" hidden patrol changed path");
                d.StageReach(eyes[i].Id,(at,y+eyeDistance));
                var sighted=d.View(seat);
                Require(sighted.Units.Any(c=>c.Id==guns[i].Id),label+" missing patrol sight");
                Require(!FrontierCampus.Safe(sighted,speed,from.X,from.Y,baseline!),
                    label+" revealed patrol left direct route safe");
                foreach(bool reverse in new[]{false,true})
                {
                    var a=reverse ? to : from;
                    var b=reverse ? from : to;
                    var path=Plan(a,b);
                    Require(path is {Count:>1} && FrontierCampus.Safe(sighted,speed,a.X,a.Y,path),
                        label+" no covered detour");
                    SurveyTrip(map,a,b,path!,label);
                    bool crossed=false;
                    foreach(var p in path!)
                    {
                        Require(RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,p.X,p.Y),
                            label+$" worker blocked {a} to {p}");
                        if((a.Y<y)!=(p.Y<y))
                        {
                            double cut=a.X+(double)(p.X-a.X)*(y-a.Y)/(p.Y-a.Y);
                            Require((cut-at)*(i==0 ? 1 : -1)>reach,label+" wrong exposed crossing");
                            crossed=true;
                        }
                        a=p;
                    }
                    Require(crossed,label+" missing crossing");
                }
                d.StageReach(eyes[i].Id,(eyes[i].X,eyes[i].Y));
                d.StageReach(guns[i].Id,(guns[i].X,guns[i].Y));
            }
        }

        private const string FrontierReceivingRecipe="frontier-receiving-traffic";
        internal sealed record FrontierReceivingInputs(int Tick,ulong Survey,int Home,int Node,int Crew,
            int Yard,int Carrier,int Gun,int Scout,int X,int Y,int ParkX,int ParkY);

        private static RidgeConfig FrontierReceivingRules() =>
            Preset((GridField("fog"),1),(GridField("sightPercent"),50),
                (GridField("highSight"),0),(GridField("startingWorkers"),1),
                (GridField("startingGuards"),0),(GridField("startAlloy"),0));

        internal static (Duel Game,FrontierReceivingInputs Inputs) AuthorFrontierReceivingTraffic()
        {
            const int seat=0;
            var config=FrontierReceivingRules();
            var game=CrossingMatch(Scenario.Situation.Proposals(RidgeMap.Generate(ProjectSeed)),config);
            var opening=game.View(seat);
            var map=opening.Layout;
            var crew=Own(game,seat,Hull.Worker);
            int node=HomeNode(opening.HomePad);
            int reach=config.Range(Hull.Patrol)+crew.Speed*FrontierCampus.ReactionSeconds;
            int run=2*reach;
            int radius=reach+RidgeBody.Bound(Hull.Patrol,map.Scale)+Battlefield.CornerPad;
            int inset=reach/3;
            int sight=config.Sight(Hull.Scout);
            int depth=map.Scale.Site(Hull.Depot).HalfY+map.Scale.Service(Hull.Worker);
            RidgeSite Depot(int a,int b)=>new RidgeSite(0,seat,Hull.Depot,a,b-run-depth,scale:map.Scale);
            bool Clear(int a,int b,int c,int d)=>RidgeConvoy.Clear(map,Hull.Worker,a,b,c,d);
            var origin=map.Pad(opening.HomePad);
            var (x,y)=OpenStrip(map,run,radius+inset,anchor:origin,accept:(a,b)=>
            {
                if(!map.Fits(Depot(a,b)) || map.PickupAt(node,SlotCount/2).Y<=Depot(a,b).Y ||
                    Battlefield.Length(a-origin.X,b-origin.Y)<3*reach ||
                    !game.OpenForStage(crew.Id,a,b+run) ||
                    !RidgeConvoy.Fits(map,Hull.Patrol,a-inset,b) ||
                    !RidgeConvoy.Fits(map,Hull.Scout,a-inset,b-sight*3/4) ||
                    !map.FireLine(a-inset,b-sight*3/4,a-inset,b)) return false;
                return new[]{a-inset-radius,a-inset+radius}.All(flank=>
                    Clear(a,b+run,flank,b+radius) &&
                    Clear(flank,b+radius,flank,b-radius) &&
                    Clear(flank,b-radius,a,b-run));
            });
            var from=(X:x,Y:y+run);
            int yard=game.StageReceivingDepot(Depot(x,y));
            int carrier=game.StageCrossingActor(seat,Hull.Worker,from.X,from.Y,ore:true);
            int gun=game.StageCrossingActor(1-seat,Hull.Patrol,x-inset,y);
            int scout=game.StageCrossingActor(seat,Hull.Scout,x-inset,y-sight*3/4);
            var report=game.View(seat);
            Require(report.ReportedContact(gun)!=null,"Receiving control lacks the disclosed gun");
            var probe=game.CaptureCheckpoint().Restore();
            probe.RestoreKnowledge(game.CaptureKnowledge());
            (int X,int Y)[] unblocked;
            using(Scenario.TimingFixture(probe))
                unblocked=DispatchReceivingTraffic(probe,carrier,node,yard);
            var physical=ReceivingTerrainRoute(report,crew.Speed,from,unblocked[^1]);
            int clearance=Duel.Gap(Hull.Worker,Hull.Worker,map.Scale);
            // Pick a legal, unobserved position on a real detour. Keep the
            // original approach clear so only the threat reroute must change.
            var end=from;
            foreach(var corner in unblocked)
            {
                for(int fraction=1;fraction<=8;fraction++)
                {
                    var p=(X:end.X+(corner.X-end.X)*fraction/8,Y:end.Y+(corner.Y-end.Y)*fraction/8);
                    if(!ReceivingParkingFits(game,report,carrier,from,p,clearance,physical)) continue;
                    return (game,new FrontierReceivingInputs(game.Tick,game.CheckpointTerrain.SurveyStamp,
                        opening.HomePad,node,crew.Id,yard,carrier,gun,scout,from.X,from.Y,p.X,p.Y));
                }
                end=corner;
            }
            throw new InvalidOperationException("Receiving control did not find a hidden parking position on the detour");
        }

        internal static bool AtFrontierReceivingTrafficCut(Duel game,FrontierReceivingInputs inputs)
        {
            const int seat=0;
            if(game.Tick!=inputs.Tick || game.SourceSeed!=ProjectSeed ||
                game.CheckpointTerrain.SurveyStamp!=inputs.Survey || !game.StagedSource ||
                !game.AllActiveSeatsReady || game.Solo || !game.Config.Equals(FrontierReceivingRules())) return false;
            var report=game.View(seat);
            return report.HomePad==inputs.Home && HomeNode(report.HomePad)==inputs.Node &&
                report.HomeWorks.Phase==SitePhase.Cold && report.Stock==0 && report.Delivered==0 &&
                report.ReportedContact(inputs.Crew) is {Seat:seat,Kind:Hull.Worker,Cargo:0} &&
                report.ReportedContact(inputs.Carrier) is {Seat:seat,Kind:Hull.Worker,Cargo:7,State:Work.Idle} carrier &&
                (carrier.X,carrier.Y)==(inputs.X,inputs.Y) && game.OrderedNorth(inputs.Carrier).Length==0 &&
                report.ReportedContact(inputs.Yard) is {Seat:seat,Kind:Hull.Depot,BuildTicks:0} &&
                report.ReportedContact(inputs.Gun) is {Seat:1,Kind:Hull.Patrol} &&
                report.ReportedContact(inputs.Scout) is {Seat:seat,Kind:Hull.Scout} &&
                !RidgeVision.Current(report,inputs.ParkX,inputs.ParkY);
        }

        private static (int X,int Y)[] DispatchReceivingTraffic(Duel game,int carrier,int node,int yard)
        {
            Order(game,0,Maneuver.Gather,carrier,node);
            var load=game.HarvestSample(carrier);
            var path=game.OrderedNorth(carrier);
            Require(load.Cargo==7 && load.Receiver==yard && path.Length>1,
                "Loaded return did not choose the test depot and a detour");
            return path;
        }

        private static Stack<(int X,int Y)> ReceivingTerrainRoute(DuelView report,int speed,
            (int X,int Y) from,(int X,int Y) target)
        {
            var route=RidgeConvoy.Plan(report.Layout,Hull.Worker,from.X,from.Y,target.X,target.Y);
            Require(route!=null && !FrontierCampus.Safe(report,speed,from.X,from.Y,route),
                "The disclosed gun did not require a detour to the same receiving stand");
            return route!;
        }

        private static (int L,int T,int R,int B) ReceivingTrafficBox((int X,int Y) body,int clearance)
        {
            int padding=clearance+2;
            return (body.X-padding,body.Y-padding,body.X+padding,body.Y+padding);
        }

        private static bool ReceivingParkingFits(Duel game,DuelView report,int carrier,(int X,int Y) from,
            (int X,int Y) body,int clearance,IEnumerable<(int X,int Y)> physical)
        {
            if(!Duel.InReceiverTrafficRange(body.X-from.X,body.Y-from.Y) ||
                Battlefield.Length(body.X-from.X,body.Y-from.Y)<=clearance ||
                RidgeVision.Current(report,body.X,body.Y) || !game.OpenForStage(carrier,body.X,body.Y)) return false;
            var walls=new[]{ReceivingTrafficBox(body,clearance)};
            var a=from;
            foreach(var b in physical)
            {
                if(!Battlefield.Clear(walls,a.X,a.Y,b.X,b.Y)) return false;
                a=b;
            }
            return true;
        }

        // The loaded order should steer around both the disclosed gun and the
        // parked worker on the usual detour. The same foreign body is staged
        // outside all authorized sight in the comparison.
        private static void FrontierReceivingTraffic()
        {
            const int seat=0;
            var (game,inputs)=Scenario.Situation.Load<FrontierReceivingInputs>(FrontierReceivingRecipe,startGameplay:false);
            Require(AtFrontierReceivingTrafficCut(game,inputs),"Wrong loaded return before Gather");
            var config=game.Config;
            var view=game.View(seat);
            var crew=Actor(game,seat,inputs.Crew);
            var prepared=game.CaptureCheckpoint();
            var knowledge=game.CaptureKnowledge();
            var from=(X:inputs.X,Y:inputs.Y);
            var body=(X:inputs.ParkX,Y:inputs.ParkY);
            int carrier=inputs.Carrier,gun=inputs.Gun;
            int clearance=Duel.Gap(Hull.Worker,Hull.Worker,view.Layout.Scale);
            (int X,int Y)[] unblocked;
            using(Scenario.TimedGameplay(game,"receiving-unblocked"))
                unblocked=DispatchReceivingTraffic(game,carrier,inputs.Node,inputs.Yard);
            var target=unblocked[^1];
            var physical=ReceivingTerrainRoute(view,crew.Speed,from,target);
            bool Hits(IEnumerable<(int X,int Y)> path,(int X,int Y) point)
            {
                var a=from;
                foreach(var b in path)
                {
                    double dx=b.X-a.X,dy=b.Y-a.Y;
                    double share=Math.Clamp(((point.X-a.X)*dx+(point.Y-a.Y)*dy)/
                        Math.Max(1,dx*dx+dy*dy),0,1);
                    if(Battlefield.Length(point.X-a.X-share*dx,point.Y-a.Y-share*dy)<clearance)
                        return true;
                    a=b;
                }
                return false;
            }
            Require(Hits(unblocked,body),"The parking position does not obstruct the unblocked detour");

            foreach(bool known in new[]{false,true})
            {
                var branch=prepared.Restore();
                branch.RestoreKnowledge(knowledge);
                if(!known)
                    Require(ReceivingParkingFits(branch,view,carrier,from,body,clearance,physical),
                        "Saved parking position is exposed or blocks the original approach");
                int blocker=branch.StageCrossingActor(known ? seat : 1-seat,Hull.Worker,body.X,body.Y);
                using var recording=Scenario.Record(branch);
                string mode=known ? "reported-worker" : "undisclosed-worker";
                Scenario.Situation.CompareBranch(FrontierReceivingRecipe,branch,mode);
                using var timing=Scenario.TimedGameplay(branch,mode);
                var report=branch.View(seat);
                Require((report.ReportedContact(blocker)!=null)==known &&
                    branch.ReportsParkedWorker(carrier,blocker)==known && report.ReportedContact(gun)!=null,
                    "Parked body and gun did not have the intended disclosure");
                if(known)
                {
                    using(Scenario.TimingVerification())
                        branch.CheckReceivingEdgeMemo(carrier,blocker,inputs.Yard,physical.Peek());
                    // Prove the chosen depot still offers a swept, covered leg
                    // even when the reported obstruction participates.
                    var alternate=FrontierCampus.Plan(new FrontierCampus.Survey(report),crew.Speed,
                        from.X,from.Y,target.X,target.Y,new(){ReceivingTrafficBox(body,clearance)});
                    Require(alternate!=null && !Hits(alternate,body),
                        "Fixture blocks all protected paths into the chosen receiving stand");
                }
                var path=DispatchReceivingTraffic(branch,carrier,inputs.Node,inputs.Yard);
                if(!known)
                {
                    Require(path.SequenceEqual(unblocked),"Undisclosed worker changed the loaded route");
                    continue;
                }
                Require(!Hits(path,body) && FrontierCampus.Safe(report,crew.Speed,from.X,from.Y,
                    new Stack<(int X,int Y)>(path.Reverse())),
                    "Loaded return's threat detour ran through reported parked traffic");
                var before=branch.View(seat);
                var stand=path[path.Length-1];
                int ticks=(int)Math.Ceiling(RidgeStanding.RouteLength(from.X,from.Y,
                    new Stack<(int X,int Y)>(path.Reverse()))*Duel.Rate/crew.Speed);
                try
                {
                    Until(branch,ticks+5*Duel.Rate,()=>
                        At(Actor(branch,seat,carrier),stand) && branch.OrderedNorth(carrier).Length==0,
                        "Loaded return did not reach its receiving face");
                    Advance(branch,1);
                    var atDoor=Actor(branch,seat,carrier);
                    var held=branch.View(seat);
                    Require(At(atDoor,stand) && atDoor.Health==atDoor.Maximum &&
                        held.HomeWorks.Phase==SitePhase.Cold && held.Stock==before.Stock &&
                        held.Delivered==before.Delivered && branch.HarvestSample(carrier).Cargo==7,
                        "An uncommissioned shop must hold the intact load at its receiver");

                    // Commission through the ordinary command. The parked
                    // traffic and gun stay in place during arrival and payment.
                    Order(branch,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                    Until(branch,config.WorksSeat+1,()=>
                        branch.View(seat).Delivered>before.Delivered,
                        "The commissioned shop did not release the waiting delivery");
                    var delivered=branch.View(seat);
                    Require(delivered.HomeWorks.Online && delivered.Delivered==before.Delivered+7 &&
                        delivered.Stock==before.Stock+7 && branch.HarvestSample(carrier).Cargo==0,
                        "Delivery did not credit the seven-unit carried load exactly once");
                }
                catch(InvalidOperationException)
                {
                    var cut=branch.View(seat);
                    var actor=cut.ReportedContact(carrier);
                    int receiver=actor==null ? -1 : branch.HarvestSample(carrier).Receiver;
                    Console.WriteLine($"CHECK receiving tick={branch.Tick} actor={carrier} " +
                        $"position={actor?.X},{actor?.Y} stand={stand} health={actor?.Health} " +
                        $"state={actor?.State} standby={actor?.Standby} cargo={actor?.Cargo} " +
                        $"receiver={receiver} works={cut.HomeWorks.Phase} " +
                        $"worksLeft={cut.HomeWorks.Left} stock={cut.Stock} delivered={cut.Delivered}");
                    throw;
                }
            }
            Console.WriteLine("PASS loaded return preserved disclosed parked traffic through threat detour");
        }

        public static void FrontierRoutes()
        {
            foreach(int seat in new[]{0,1})
            {
                var cfg=Preset((GridField("worksSeat"),30),(GridField("startAlloy"),0));
                foreach(bool expanded in new[]{false,true})
                foreach(bool rich in new[]{false,true})
                {
                    var board=RidgeMap.Generate(ProjectSeed,seat!=0,expanded:expanded,rich:rich);
                    var west=seat==0 ? Side.FarShore:Side.Custodians;
                    var d=Scenario.Open(Arena.Ridge,west,Side.FarShore,cfg,false,board);
                    const string ticket="FRONTIER.DuelChecks.FrontierRoutes";
                    string predicate=$"FrontierRoutes/seat-{seat}/{(expanded?"expanded":"base")}/{(rich?"rich":"normal")}";
                    int began=d.Tick;
                    using var gameplay=Scenario.TimedGameplay(d,predicate,casePrefix:ticket);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Frontier readiness");
                    Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                    Advance(d,cfg.WorksSeat);
                    var depot=d.FrontierDepot(seat);
                    var v=d.View(seat);
                    var map=v.Layout;
                    var ore=v.HomeWorks.Ore(map,seat);
                    var crew=Own(d,seat,Hull.Worker);
                    string label=$"seat {seat} profile {expanded}/{rich}";
                    Require(v.HomeWorks.HasNorthernOre(v.Own),label+" unsupported workshop");
                    FrontierAlternates(d,seat,label);

                    // Check the live HQ receiving stand and a working yard
                    // approach in each direction, without prescribing turns.
                    var home=new RidgeSite(RidgeHomestead.FoundingHQ(v,seat)!);
                    var start=home.Delivery(0,false);
                    var yard=depot.Delivery(0,false);
                    foreach(var from in new[]{start,yard})
                    foreach(bool reverse in new[]{false,true})
                    {
                        var a=reverse?ore:from;
                        var b=reverse?from:ore;
                        var path=FrontierCampus.Plan(d.View(seat),crew.Speed,a.X,a.Y,b.X,b.Y);
                        Require(path!=null,label+$" no route {a} to {b}, blocked {map.Blocked(a.X,a.Y)}/{map.Blocked(b.X,b.Y)}");
                        SurveyTrip(map,a,b,path!,label);
                    }
                    void Observe() => Scenario.ObserveOutcome(predicate,new { Seat=seat,board.Expanded,board.Rich,
                        Board=board.Code,Started=began,Ended=d.Tick },casePrefix:ticket);
                    if(!expanded || !rich)
                    {
                        Observe();
                        continue;
                    }
                    int carrier=d.FleetActor(seat,Hull.Worker,ore,loaded:true);
                    var gun=CoverWorker(d,seat,carrier,ore.X<home.X ? -1 : 1);
                    Order(d,seat,Maneuver.Gather,carrier,HomeNode(v.HomePad));
                    var held=Actor(d,seat,carrier);
                    Require(held.RouteHeld && held.Cargo==7 && held.Standby==Standby.Unsafe &&
                        d.OrderedNorth(carrier).Length==0,label+" unsafe paid load lost");
                    Advance(d,Duel.Rate/2);
                    Require(At(Actor(d,seat,carrier),ore) && d.View(seat).Stock==0,label+" premature movement or sale");
                    d.StageReach(gun.Id,(gun.X,gun.Y));
                    Advance(d,Duel.Rate/2);
                    var moving=Actor(d,seat,carrier);
                    Require(!moving.RouteHeld && !At(moving,ore) && moving.Cargo==7,label+" retained return did not start");
                    SurveyTrip(map,(moving.X,moving.Y),(moving.TargetX,moving.TargetY),d.OrderedNorth(carrier),label);
                    March(d,seat,carrier,ore);
                    Require(Actor(d,seat,carrier).State==Work.Move && Actor(d,seat,carrier).Cargo==7,label+" order override");

                    // The controller must spare a real worker for the project.
                    d.FleetActor(seat,Hull.Worker,start);
                    d.AskToFound(seat);
                    var now=d.View(seat);
                    Require(now.HomeWorks.Builder!=0,label+" safe northern dispatch rejected");
                    var courier=Actor(d,seat,now.HomeWorks.Builder);
                    Require(courier.State==Work.Commission,label+" controller route mismatch");
                    SurveyTrip(map,(courier.X,courier.Y),ore,d.OrderedNorth(courier.Id),label);
                    Advance(d,2);
                    Require(!At(Actor(d,seat,courier.Id),(courier.X,courier.Y)),label+" crew did not start");
                    Observe();
                }
                Console.WriteLine($"PASS Frontier seat {seat} four surveys, HQ/yard both ways, hidden and seen patrols, cargo hold/release, override and AI");
                FrontierSurvey(seat);
            }
        }

        private static void FrontierSurvey(int seat)
        {
            var d=DeployedMatch();
            var v=d.View(seat);
            var map=v.Layout;
            int id=map.ServiceId(v.HomePad);
            Require(RidgeFeature.Relay(id) && v.Features[id].RelaySight,"Occupied home has no relay");
            var relay=map.ServicePoint(id);
            Require(d.SurveyedNorth(seat,relay.X,relay.Y) && RidgeVision.Current(v,relay.X,relay.Y),"Missing relay");
            v.Units=Array.Empty<Contact>();
            // The cold workshop can overlap the relay. Isolate each eye on this cut.
            var workshop=v.HomeWorks;
            v.HomeWorks=default;
            Require(RidgeVision.Current(v,relay.X,relay.Y),"Service alone lost observation");
            var signal=v.Features[id];
            signal.Health=0;
            signal.RelaySight=false;
            v.Features[id]=signal;
            Require(!RidgeVision.Current(v,relay.X,relay.Y),"Dead relay invented observation");
            // A cold Far Shore workshop also supplies legal observation.
            // Prove its contribution and isolate the patrol before measuring.
            v.HomeWorks=workshop;
            if(RidgeActions.ShopVision(v.Own,v.HomeWorks,v.Config,v.Tick)>0)
            {
                var shop=v.HomeWorks.Point(map,seat);
                Require(RidgeVision.Current(v,shop.X,shop.Y),"Live workshop lost observation");
                v.HomeWorks=default;
                Require(!RidgeVision.Current(v,shop.X,shop.Y),"Retired workshop retained observation");
            }
            var patrol=Own(d,seat,Hull.Patrol);
            var reported=(patrol.X,patrol.Y,patrol.Health,patrol.BuildTicks);
            var eye=patrol.Fork();
            v.Units=new[]{eye};
            int radius=RidgeAdvance.Sight(v,eye);
            int limit=RidgeTactics.MaximumSight(v.Config,radius);
            int distance=(radius+limit+1)/2;
            var (a,b,y,dir)=Downhill();
            (int,int,int,int) Downhill()
            {
                foreach(var (high,z) in SurveyStands(map,(patrol.X,patrol.Y)))
                foreach(int sign in new[]{1,-1})
                {
                    int low=high-sign*distance;
                    if(map.Contains(high-sign*(limit+1),z) &&
                        map.Grade(high,z)-map.Grade(low,z)>=FirstRise &&
                        map.Clear(high,z,low,z) && map.FireLine(high,z,low,z)) return(high,low,z,sign);
                }
                throw new InvalidOperationException("No clear downhill sight witness");
            }
            eye.X=a; eye.Y=y;
            Require(RidgeVision.Current(v,b,y),"Downhill sight lost");
            // Reconstruct a sight radius independently of the bounded query.
            // Change eligibility without advancing time or replacing the array.
            var observers=new RidgeVision.Observers(v);
            Require(observers.Next(out var source) && source.Id==eye.Id && source.Elevated &&
                !observers.Next(out _),"Observer list lost the only patrol or retained a dead relay");
            foreach(int step in new[]{radius-1,radius,radius+1,limit-1,limit,limit+1})
            {
                int x=a-dir*step;
                bool visible=step<=RidgeTactics.Sight(v,eye,x,y) && map.FireLine(a,y,x,y);
                Require(RidgeVision.Current(v,x,y)==visible && source.Covers(v,x,y)==visible,
                    $"Elevation band changed near {step} on seat {seat}");
            }
            int health=eye.Health;
            eye.Health=0;
            Require(!RidgeVision.Current(v,b,y),"Lost observer still saw terrain");
            eye.Health=health;
            eye.BuildTicks=1;
            Require(!RidgeVision.Current(v,b,y),"Uncommissioned observer saw terrain");
            Require(!eye.SharesPresentation(patrol) && reported==(patrol.X,patrol.Y,patrol.Health,patrol.BuildTicks),
                "Staged survey changed the reported patrol");
            eye.BuildTicks=0;
            Require(RidgeVision.Current(v,b,y),"Reinstated observer did not recover on the same tick");
            eye.X=b;
            Require(!RidgeVision.Current(v,a,y),"Uphill sight invented");
            var rock=Enumerable.Range(0,RidgeMap.Banks).SelectMany(region=>
                Enumerable.Range(0,map.CoverCount).Select(index=>map.Cover(region,index)))
                .OrderBy(body=>Battlefield.Length(body.X-patrol.X,body.Y-patrol.Y)).First();
            eye.X=rock.X-rock.Width-1200; eye.Y=rock.Y;
            Require(!RidgeVision.Current(v,rock.X+rock.Width+1200,rock.Y),"Survey passed through rock");
            // The controller follows only the seat's remembered foundations.
            // Observe an occupied depot, lose sight, then remove it behind fog
            // and legally scout the same empty position on a fresh game.
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Depot observation readiness");
            var depot=game.FrontierDepot(1-seat);
            var scout=Own(game,seat,Hull.Patrol);
            var approach=Enumerable.Range(0,RidgeSite.Faces).Select(i=>depot.Approach(i))
                .First(p=>game.OpenForStage(scout.Id,p.X,p.Y) &&
                    game.View(1-seat).Layout.FireLine(p.X,p.Y,depot.X,depot.Y));
            var opponent=Duel.RecallFrontier();
            int Target(bool known)
            {
                var report=game.View(seat);
                Require(report.Layout.Structures.Any(site=>site.Id==depot.Id)==known,"Wrong remembered depot");
                // Isolate this objective from other legitimate sightings near
                // the hostile base. Keep player and AI knowledge identical.
                report.Layout=report.Layout.WithSites(report.Layout.Structures
                    .Where(site=>site.Seat==seat || site.Id==depot.Id).ToArray(),report.Layout.Supports);
                report.Units=report.Units.Where(unit=>unit.Seat==seat || unit.Id==depot.Id).ToArray();
                return opponent(report);
            }
            game.ApproachSurveyWall(scout.Id,approach);
            Require(game.View(seat).Units.Any(c=>c.Id==depot.Id) && Target(true)==depot.Id,"Depot never registered");
            game.ApproachSurveyWall(scout.Id,(scout.X,scout.Y));
            game.RetireSurveyWall(depot.Id);
            Require(!game.View(seat).Units.Any(c=>c.Id==depot.Id) && Target(true)==depot.Id,
                "Concealed depot removal erased a confirmed report");
            game.ApproachSurveyWall(scout.Id,approach);
            Require(Target(false)!=depot.Id,"Scouted empty site retained a stale priority");
            Scenario.ObserveOutcome($"FrontierSurvey/{seat}",new { Seat=seat,Relay=id,Depot=depot.Id,game.Tick },
                casePrefix:"FRONTIER.DuelChecks.FrontierRoutes");
            Console.WriteLine($"PASS Frontier seat {seat} {distance} mm elevation sight, occlusion, relay on/off, reported depot retained then cleared");
        }
    }
}
