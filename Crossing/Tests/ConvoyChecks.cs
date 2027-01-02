#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class Battlefield
    {
        [ThreadStatic] private static ClearanceSample? clearance;

        internal sealed class ClearanceSample : IDisposable
        {
            internal readonly RidgeMap.ClearanceLayer Layer;
            internal readonly bool Bypass;
            internal int Selected,Unindexed,Visits;

            internal ClearanceSample(RidgeMap.ClearanceLayer layer,bool bypass)
            {
                Layer=layer;
                Bypass=bypass;
                clearance=this;
            }
            public void Dispose() => clearance=null;
        }

        static partial void ClearanceWork(Array walls,ref WallIndex? index,bool visit)
        {
            if (clearance is not { } sample || !ReferenceEquals(walls,sample.Layer.Boxes)) return;
            if (visit) sample.Visits++;
            else if (index==null) sample.Unindexed++;
            else
            {
                if (index!=sample.Layer.Index) throw new InvalidOperationException("Wrong convoy clearance index");
                sample.Selected++;
                if (sample.Bypass) index=null;
            }
        }
    }

    public sealed partial class Duel
    {
        internal void CheckRetreat(int vehicle,int crew,bool expected)
        {
            if(LeaveSquare(Find(vehicle)!,Find(crew)!).HasValue!=expected)
                throw new InvalidOperationException(expected ? "Blocked a clear diagonal" : "Escaped an occupied goal");
        }

        internal void CheckMixedTurn(int vehicle,int crew)
        {
            var truck=Find(vehicle)!;
            var worker=Find(crew)!;
            var next=new Stride(truck.X,truck.Y,truck.Path!.Peek(),truck.Speed);
            double back=truck.X-(double)truck.Speed/Rate;
            if(!Walkable(truck,next.X,next.Y) || Conflict(truck,next.X,next.Y)!=worker ||
                !Walkable(truck,back,truck.Y) || Conflict(truck,back,truck.Y)!=null)
                throw new InvalidOperationException("Expected a blocked turn and a clear axial retreat");
        }

        // Complete the prerequisite lots and doctrine in the fixture. The
        // home, grid, paid ticket, emergence and orders use ordinary play.
        internal int StageConvoy(int seat,Hull kind,Func<RidgeSite,RidgeSite>? exact=null)
        {
            var __semanticPoint = exact == null ? Scenario.SemanticSetup.Before(this) : null;
            var __semanticResult = StageConvoySemanticCore(seat, kind, exact);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.StageConvoyPreparation(tick, cursor, sha, seat, kind, __semanticResult));
            return __semanticResult;
        }

        private int StageConvoySemanticCore(int seat,Hull kind,Func<RidgeSite,RidgeSite>? exact=null)
        {
            using var edit = new Scenario.Edit(this);
            study[seat].Branch=seat+1;
            Hull host=kind==Hull.Procession ? Hull.Substation : Hull.Crane;
            int Lot(Hull role,(int X,int Y) p)
            {
                var lot=new RidgeSite(0,seat,role,p.X,p.Y,scale:Scale);
                if (!CurrentPassages.Fits(lot) || !WorksClear(lot))
                    throw new InvalidOperationException($"Invalid {role} test lot on bank {seat}.");
                var site=RidgeAdd(seat,role,p);
                RefreshBuildings();
                return site.Id;
            }
            var lay=DuelChecks.ConvoyYard(this,CurrentPassages,seat,kind,host,exact);
            int id=Lot(host,lay.Bay);
            Lot(host,lay.Other);
            Lot(lay.Support,lay.Pad);
            return id;
        }

        internal void StageConvoyTowers(RidgeSite[] pair)
        {
            using var edit=new Scenario.Edit(this);
            foreach(var site in pair)
            {
                if(!CurrentPassages.Fits(site)) throw new InvalidOperationException("Obstructed convoy tower");
                RidgeAdd(site.Seat,site.Kind,(site.X,site.Y));
                RefreshBuildings();
            }
        }

        internal Action OccupyConvoyDoors(int id,Hull kind)
        {
            using var edit = new Scenario.Edit(this);
            var host=SiteOf(Find(id)!);
            var plugs=new List<Unit>();
            for (int i=0;i<RidgeSite.ExitCount;i++)
            {
                var p=RidgeConvoy.Door(host,kind,i);
                if (RidgeConvoy.Fits(CurrentPassages,kind,p.X,p.Y))
                    plugs.Add(RidgeAdd(host.Seat,Hull.Worker,p));
            }
            if (plugs.Count==0) throw new InvalidOperationException("No usable launch platform.");
            return () =>
            {
                using var release = new Scenario.Edit(this);
                foreach (var plug in plugs) units.Remove(plug);
            };
        }
    }

    public static partial class DuelChecks
    {
        private static RidgeMap ConvoyBoard(int seed) => RidgeMap.Generate(seed,false);

        private static void ConvoyGeometry(RidgeMap map)
        {
            var bay = new RidgeSite(81,0,Hull.Crane,OriginX-151000,SouthY-143000);
            foreach (var design in RidgeDesigns.All)
            {
                if (design.Speed==0) continue;
                var kind=design.Kind;
                int radius=RidgeConvoy.Radius(kind);
                Require(4L*radius*radius >= (long)design.Width*design.Width+(long)design.Depth*design.Depth &&
                    Duel.Gap(kind,Hull.Worker)>=radius+Clearance && Duel.Gap(kind,kind)>=2*radius,
                    $"{kind} has insufficient separation to turn.");
                var p=RidgeConvoy.Door(bay,kind,0);
                Require(p.X>bay.X+bay.HalfX+radius && !RidgeConvoy.Blocks(bay,kind,p.X,p.Y) &&
                    RidgeConvoy.Blocks(bay,kind,bay.X+bay.HalfX+radius,bay.Y),
                    $"{kind} clips the bay or permits a foundation inside its body.");
            }

            // Keep the exact horizontal turning-edge control. Choose a real,
            // supported field slot before the route planner is exercised.
            static int Rated(RidgeMap m)=>FieldSlot(m,i=>m.SpanNearY(i)==m.SpanFarY(i));
            if(Rated(map)<0) map=PassageBoard(m=>Rated(m.ForDeployment())>=0,
                "steel and cable clearance").ForDeployment();
            int span=Rated(map),y=map.SpanY(span),centre=map.SpanX(span);
            var steel=map.WithGround(PassageSet.Only(span),span,y,map.ClearedMask);
            var cable=map.WithGround(PassageSet.Only(span),span,y,map.ClearedMask,cable:true);
            ConvoyClearance(steel,span);
            foreach (int direction in new[]{1,-1})
            foreach (var kind in new[]{Hull.Thimble,Hull.Shuttle,Hull.Bailiff,Hull.Cradle,Hull.Mover})
            {
                // Large hulls require dry turning pads on both banks. The
                // first such clear point is chosen before asking for a path.
                int End(int sign)
                {
                    int start=map.SpanHalfLength(span)+map.Scale.Wall(kind)+Battlefield.CornerPad;
                    for(int dist=start;dist<map.LandMargin;dist+=RidgeMap.ReliefPitch)
                    {
                        int x=centre+sign*dist;
                        if(RidgeConvoy.Fits(cable,kind,x,y) && RidgeConvoy.Fits(steel,kind,x,y)) return x;
                    }
                    throw new InvalidOperationException($"No dry {kind} approach on {sign}");
                }
                int from=End(-direction),to=End(direction);
                // The 2.6 m Shuttle passes a 3 m cable in line but cannot
                // turn on it. The 3.2 m Bailiff fits only the wider steel.
                bool steelPass=kind is Hull.Thimble or Hull.Shuttle or Hull.Bailiff;
                bool cablePass=kind is Hull.Thimble or Hull.Shuttle;
                int west=steel.Spans[span].X,east=steel.Spans[span].TX;
                Require(RidgeConvoy.Clear(steel,kind,west,y,east,y)==steelPass,
                    $"{kind} steel aligned clearance");
                Require(RidgeConvoy.Clear(cable,kind,west,y,east,y)==cablePass &&
                    RidgeConvoy.Fits(cable,kind,centre,y)==(kind==Hull.Thimble),
                    $"{kind} cable body or turn clearance");
                void CheckRoute(RidgeMap field,bool deckPass,string material)
                {
                    var leg=RidgeConvoy.PlanLeg(null,field,kind,from,y,to,y);
                    Require(leg.Resolution!=Battlefield.RouteResolution.Incomplete,
                        $"{kind} {material} search incomplete from {from} to {to}");
                    // A Bailiff reaches the opposite cable landing by a
                    // dry detour even though the cable cannot carry it.
                    if(leg.Resolution==Battlefield.RouteResolution.Unreachable)
                    {
                        Require(!deckPass && kind!=Hull.Bailiff,
                            $"{kind} {material} lost its passage or dry detour");
                        return;
                    }
                    var closed=field.WithPassages(default);
                    var last=(X:from,Y:y);
                    bool usesDeck=false;
                    foreach(var point in leg.AsStack()!)
                    {
                        Require(RidgeConvoy.Clear(field,kind,last.X,last.Y,point.X,point.Y),
                            $"{kind} {material} planned a blocked segment");
                        usesDeck|=!RidgeConvoy.Clear(closed,kind,last.X,last.Y,point.X,point.Y);
                        last=point;
                    }
                    Require(last==(to,y) && usesDeck==deckPass,
                        $"{kind} {material} used the wrong crossing from {from} to {to}");
                }
                CheckRoute(steel,steelPass,"steel");
                CheckRoute(cable,cablePass,"cable");
            }
        }

        // Focused terrain control. The last legal centre on the steel deck
        // must fail at the same coordinate after either widening or closure.
        // Count candidates only for clear integer rays that visit every row.
        private static void ConvoyClearance(RidgeMap steel,int span)
        {
            const Hull kind=Hull.Shuttle;
            int centre=steel.SpanX(span);
            int y=steel.SpanY(span), room=steel.LaneClearance(span)-steel.Scale.Radius(kind);
            // Keep the turning probe under the installed decking. Standing
            // timber beyond a ramp is an independent obstruction.
            int edge=y+room,west=steel.Spans[span].X,east=steel.Spans[span].TX;
            var size=steel.Scale.Site(kind);
            var wider=steel.Scale.With(new RidgeScaleEdit(size.Key,width:size.Width+size.Width/4));
            var changed=steel.Survey.WithScale(wider).WithSites(Array.Empty<RidgeSite>());
            int slot=FieldSlot(changed,i=>changed.Spans[i].X==west && changed.Spans[i].TX==east &&
                changed.CanBridge(i,y));
            Require(slot>=0,"The scale control must exercise the same surveyed landing pair");
            var resized=changed.WithGround(PassageSet.Only(slot),slot,y,steel.ClearedMask);
            var lost=steel.WithPassages(default);
            var reopened=lost.WithPassages(steel.OpenMask);
            var endpoint=new RidgeConvoy.Endpoint();
            int candidates=0,total=0;
            void Probe(RidgeMap map,bool open,bool pointReachesIndex)
            {
                bool cold=endpoint.Fits(map,kind,centre,edge,out bool reused);
                var layer=map.ConvoyWalls(kind);
                Require(cold==open && !reused &&
                    endpoint.Fits(map,kind,centre,edge,out reused)==open && reused &&
                    map.ConvoyWalls(kind)==layer && Battlefield.Clear(layer.Boxes,west,edge,east,edge,
                        survey:map,halfX:layer.HalfX,halfY:layer.HalfY)==open,
                    "A changed deck or turning radius reused stale endpoint clearance");
                foreach(bool direct in new[]{false,true})
                {
                    using var sample=new Battlefield.ClearanceSample(layer,direct);
                    int indexedPoints=pointReachesIndex ? 1 : 0;
                    Require(RidgeConvoy.Fits(map,kind,centre,edge)==open &&
                        sample.Selected==indexedPoints && sample.Unindexed==0,
                        "Point changed the last legal centre or its clearance path");
                    Require(map.TurnClear(kind,west,edge,east,edge)==open &&
                        map.TurnClear(kind,east,edge,west,edge)==open &&
                        sample.Selected==indexedPoints+(open ? 2 : 0) && sample.Unindexed==0,
                        "Ray changed the last legal centre or its clearance path");
                    // A larger turning disc or missing deck cannot keep the
                    // original edge; an aligned body may still fit.
                    Require(!map.TurnClear(kind,west,edge+.5,east,edge+.5) &&
                        !RidgeConvoy.Fits(map,kind,centre,edge+1),"Convoy clipped the turning edge");
                    // A raw horizontal ray sees closed boxes, including
                    // water bounds the surveyed query can clear with a deck.
                    // Check interval overlap independently of segment clipping.
                    double outside=edge+.5;
                    int FirstRawHit(double end) => Array.FindIndex(layer.Boxes,w=>
                        w.L-.5<=end && w.R+.5>=west && w.T-.5<=outside && w.B+.5>=outside);
                    int first=FirstRawHit(east),beforeRaw=sample.Visits;
                    Require(Battlefield.Clear(layer.Boxes,west,outside,east,outside,index:layer.Index)==(first<0) &&
                        sample.Unindexed==1 && sample.Visits-beforeRaw==(first<0 ? layer.Boxes.Length : first+1),
                        "Convoy lost fractional fallback");
                    if (!open) continue;
                    // The short ray stays at the dry entrance of the same deck.
                    double entrance=west+Battlefield.ClipMargin;
                    int beforeEntrance=sample.Visits;
                    Require(FirstRawHit(entrance)<0 &&
                        Battlefield.Clear(layer.Boxes,west,outside,entrance,outside,index:layer.Index) &&
                        sample.Unindexed==2 && sample.Visits-beforeEntrance==layer.Boxes.Length,
                        "Clear fractional approach skipped the full fallback scan");
                    int start=sample.Visits;
                    var lanes=new[]{y-room,y,edge};
                    foreach(int at in lanes)
                        Require(map.TurnClear(kind,west,at,east,at),"Clear deck ray rejected");
                    int visits=sample.Visits-start;
                    if (direct)
                    {
                        Require(visits==lanes.Length*layer.Boxes.Length,$"Incomplete direct deck scan {visits}/{lanes.Length*layer.Boxes.Length}");
                        total+=visits;
                    }
                    else candidates+=visits;
                }
            }
            Probe(steel,true,pointReachesIndex:true);
            // The resized point reaches the tidal boxes. The entire ray
            // fails the surveyed passage check before indexing.
            Probe(resized,false,pointReachesIndex:true);
            Probe(steel,true,pointReachesIndex:true);
            Probe(lost,false,pointReachesIndex:false);
            Probe(reopened,true,pointReachesIndex:true);
            Require(candidates<total,"Short deck crossings scanned every distant obstacle");
            Console.WriteLine($"PASS convoy clearance candidates {candidates}/{total} on clear integer crossings");
        }

        // A staged pair of towers on surveyed ground leaves room for the
        // body in line but no turning disc. Neither bank has a reserved road.
        private static (int X,int Y,int Run,RidgeSite[] Towers) ConvoyLane(RidgeMap map,Hull kind,int bank)
        {
            int radius=map.Scale.Radius(kind);
            var tower=map.Scale.Site(Hull.Tower);
            int run=radius+tower.HalfY+RidgeMap.ReliefPitch;
            int wall=RidgeConvoy.Half(map.Scale.Site(kind).Width)+Clearance+Battlefield.CornerPad;
            RidgeSite[] Sites(int x,int y)=>new[]{
                new RidgeSite(1,bank,Hull.Tower,x-wall-tower.HalfX,y,scale:map.Scale),
                new RidgeSite(2,bank,Hull.Tower,x+wall+tower.HalfX,y,scale:map.Scale)};
            var p=OpenStrip(map,run,wall,anchor:FleetOrigin(map,bank),accept:(x,y)=>
                map.TurnClear(kind,x,y-run,x,y+run) && Sites(x,y).All(site=>map.Fits(site)));
            return (p.X,p.Y,run,Sites(p.X,p.Y));
        }

        private static void ConvoyPass(RidgeMap terrain,Hull kind,int bank)
        {
            var (x,mid,run,towers)=ConvoyLane(terrain,kind,bank);
            var map=terrain.WithSites(towers);
            int north=mid-run,south=mid+run;
            var blocked=new List<(int,int,int,int)> { (x-Clearance,mid-run/2,x+Clearance,mid-run/2) };
            Require(!RidgeConvoy.Fits(map,kind,x,mid) &&
                RidgeConvoy.Fits(map,kind,x,mid,0) &&
                !RidgeConvoy.Clear(map,kind,x,mid,x+1,mid,0) &&
                RidgeConvoy.Plan(map,kind,x,mid,x,north,blocked,0)==null &&
                RidgeConvoy.Plan(map,kind,x,mid,x,north,heading:0)!=null &&
                RidgeConvoy.Plan(map,kind,x,mid,x,south,heading:0)!=null,
                $"{kind} turned in a narrow opening, passed through traffic or failed to back out.");
            foreach (var (from,to) in new[]{(north,south),(south,north)})
            {
                Stack<(int X,int Y)>? expected=null;
                foreach(bool direct in new[]{false,true})
                {
                    using var sample=new Battlefield.ClearanceSample(map.ConvoyWalls(kind),direct);
                    Require(RidgeConvoy.Clear(map,kind,x,from,x,to) && sample.Selected==1,
                        $"{kind} skipped aligned clearance between towers.");
                    var route=RidgeConvoy.Plan(map,kind,x,from,x,to);
                    // The aligned planner sweeps the occupied rectangle. Check
                    // its whole result again with the indexed turn test enabled
                    // and bypassed, including both interrupted approaches.
                    Require(route!=null && route.Count==1 && route.Peek()==(x,to) &&
                        (!direct || expected!=null && route.SequenceEqual(expected)) &&
                        RidgeConvoy.Clear(map,kind,x,from,x,mid,0) &&
                        RidgeConvoy.Clear(map,kind,x,mid,x,to,0) &&
                        sample.Selected>=3 && sample.Unindexed==0, $"{kind} changed the aligned transfer.");
                    expected=route;
                }
                int side=(RidgeDesigns.Get(kind).Width+1)/2;
                Require(map.Clear(x-side,from,x-side,to) && map.Clear(x+side,from,x+side,to),
                    $"{kind} swept into a foundation.");
            }
        }

        // Stop the carrier while its turning circle intersects a real
        // structure, then replace the order without changing its bearing.
        private static void ConvoyReversal(RidgeMap board)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                RidgeConfig.Standard,false,board,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Convoy readiness");
            var (x,mid,run,towers)=ConvoyLane(d.View(1).Layout,Hull.Mover,1);
            d.StageConvoyTowers(towers);
            int north=mid-run,south=mid+run;
            int id=d.FleetActor(1,Hull.Mover,(x,south));
            string predicate=nameof(ConvoyReversal);
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            March(d,1,id,(x,north));
            Until(d,100*Duel.Rate,()=>Actor(d,1,id).Y<=mid,"Mover did not enter the constriction");
            Order(d,1,Maneuver.Stop,id);
            var stopped=Actor(d,1,id);
            Require(stopped.X==x && !RidgeConvoy.Fits(d.View(1).Layout,Hull.Mover,x,stopped.Y) &&
                !Go(d,1,id,x-500,stopped.Y),"The mover failed to stop in line or turned through a tower.");
            foreach (int y in new[]{south,north})
            {
                March(d,1,id,(x,y));
                for (int i=0;i<100;i++)
                {
                    Advance(d,Duel.Rate);
                    var actor=Actor(d,1,id);
                    Require(actor.X==x && actor.FaceX==0,"Unaligned mover in a narrow road.");
                    if (actor.Y==y) break;
                }
                Require(At(Actor(d,1,id),(x,y)),"The aligned mover could not reach the turning apron.");
            }
            Scenario.ObserveOutcome(predicate,new { Mover=id, North=north, South=south, d.Tick },
                "RIDGE_ROLES.DuelChecks.ConvoyChecks");
        }

        // A worker may stop just beyond the bumper while retaining its path.
        // The west opening exposed a pair that stayed there for 14,950 ticks.
        // Stage only the relative offsets, on a supported patch of this survey.
        private static void MixedConvoyTurn(RidgeMap board)
        {
            var cfg=RidgeConfig.Standard;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Mixed traffic readiness");
            var map=d.View(0).Layout;
            int wall=map.Scale.Wall(Hull.Worker);
            int offset=map.Scale.Site(Hull.Eccentric).HalfY+wall+50;
            int side=3*map.Scale.Gap(Hull.Eccentric,Hull.Worker)/4;
            // The building bearing patch does not cover either full march.
            // Check both sweeps, the retreat and the control destinations
            // on occupied ground before staging the original bumper gap.
            const int west=27000,east=14100,rise=8800;
            var (x,y)=OpenStrip(map,west,rise,across:true,accept:(a,b)=>
                d.OpenProjectStand(Hull.Eccentric,a,b) && d.OpenProjectStand(Hull.Worker,a+offset,b+150) &&
                map.TurnClear(Hull.Worker,a+offset,b+150,a-west,b+1450) &&
                map.TurnClear(Hull.Eccentric,a,b,a+east,b-rise) &&
                map.TurnClear(Hull.Eccentric,a-side,b,a,b) &&
                map.TurnClear(Hull.Eccentric,a,b,a+offset,b+150) &&
                map.TurnClear(Hull.Eccentric,a,b,a+offset+side,b+150-side));
            var workerStart=(X:x+offset,Y:y+150);
            var workerGoal=(X:x-west,Y:y+1450);
            var truckGoal=(X:x+east,Y:y-rise);
            Require(RidgeConvoy.Clear(map,Hull.Worker,workerStart.X,workerStart.Y,workerGoal.X,workerGoal.Y) &&
                RidgeConvoy.Clear(map,Hull.Eccentric,x,y,truckGoal.X,truckGoal.Y,RidgeHeading.QuarterTurn),
                "Mixed traffic needs unobstructed ground");
            int worker=d.FleetActor(0,Hull.Worker,workerStart);
            int truck=d.FleetActor(0,Hull.Eccentric,(x,y));
            // At three quarters of the gap on both axes the destination
            // clears the true turn radius while staying in its bounding box.
            string predicate=nameof(MixedConvoyTurn);
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            March(d,0,truck,workerStart);
            d.CheckRetreat(truck,worker,false);
            March(d,0,truck,(workerStart.X+side,workerStart.Y-side));
            d.CheckRetreat(truck,worker,true);
            March(d,0,worker,workerGoal);
            March(d,0,truck,truckGoal);
            d.CheckMixedTurn(truck,worker);
            // Twice the longer free run leaves time to yield and turn.
            int limit=(int)Math.Ceiling(2d*Duel.Rate*(workerStart.X-workerGoal.X)/cfg.Speed(Hull.Worker,Side.FarShore));
            for(int tick=0;tick<=limit;tick++)
            {
                var v=d.View(0);
                var a=v.Units.Single(u=>u.Id==truck);
                var b=v.Units.Single(u=>u.Id==worker);
                Require((a.TargetX,a.TargetY)==truckGoal && (b.TargetX,b.TargetY)==workerGoal &&
                    !new RidgeSite(a).Blocks(b.X,b.Y,wall),"Detour changed an order or clipped the worker");
                if(At(a,truckGoal) && At(b,workerGoal))
                {
                    Scenario.ObserveOutcome(predicate,new { Truck=truck, Worker=worker, d.Tick },
                        "RIDGE_ROLES.DuelChecks.ConvoyChecks");
                    return;
                }
                d.Step();
            }
            throw new InvalidOperationException($"Stalled mixed traffic on {map.Code} after {limit} ticks");
        }

        // A lateral pass is temporary. Its straight hull can fit closer
        // to a wall than a subsequent turn. Keep room to rejoin the route.
        private static void ConvoyTangent(RidgeMap board)
        {
            var cfg=RidgeConfig.Standard;
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,cfg,false,board,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Tangent readiness");
            var field=d.View(0).Layout;
            int step=cfg.Speed(Hull.Eccentric,Side.FarShore)/Duel.Rate;
            int gap=field.Scale.Gap(Hull.Eccentric,Hull.Worker);
            int shift=field.Scale.Site(Hull.Tower).HalfY+field.Scale.Wall(Hull.Eccentric)+step/2;
            // Only the tower should remove the turning circle. Prove the
            // whole lane supports it before installing the obstruction.
            var (x,y)=OpenStrip(field,2*gap,shift+step,across:true,accept:(a,b)=>
                field.Fits(new RidgeSite(0,0,Hull.Tower,a,b)) &&
                d.OpenProjectStand(Hull.Worker,a+gap,b+shift) &&
                d.OpenProjectStand(Hull.Eccentric,a,b+shift) &&
                field.TurnClear(Hull.Eccentric,a-step,b+shift,a+2*gap,b+shift) &&
                field.TurnClear(Hull.Eccentric,a,b+shift-step,a+2*gap,b+shift-step) &&
                field.TurnClear(Hull.Eccentric,a,b+shift,a,b+shift+step));
            var tower=new RidgeSite(0,0,Hull.Tower,x,y);
            d.StageConvoyTowers(new[]{tower});
            var map=d.View(0).Layout;
            int lane=y+tower.HalfY+map.Scale.Wall(Hull.Eccentric)+step/2;
            Require(map.TurnClear(Hull.Eccentric,x,lane,x,lane) &&
                !map.TurnClear(Hull.Eccentric,x,lane-step,x,lane-step) &&
                RidgeConvoy.Clear(map,Hull.Eccentric,x,lane,x,lane-step,RidgeHeading.QuarterTurn),
                $"Tangent fixture needs a clear straight slot without turning room {y} {lane} {step}");
            int worker=d.FleetActor(0,Hull.Worker,(x+gap,lane));
            int truck=d.FleetActor(0,Hull.Eccentric,(x,lane));
            March(d,0,truck,(x+2*gap,lane-step));
            d.CheckMixedTurn(truck,worker);
            d.Step();
            var after=Actor(d,0,truck);
            Require(after.Y>lane && map.TurnClear(Hull.Eccentric,after.X,after.Y,after.X,after.Y) &&
                At(Actor(d,0,worker),(x+gap,lane)),
                $"Tangent stranded a hull or moved a parked worker. Expected Y > {lane}, got {after.Y}");
            Scenario.ObserveOutcome(nameof(ConvoyTangent),new { Truck=truck, Worker=worker, Lane=lane, AfterY=after.Y, d.Tick },
                "RIDGE_ROLES.DuelChecks.ConvoyChecks");
        }

        private static void ConvoyTraffic(RidgeMap board,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                Preset((GridField("fog"),1)),false,board,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Traffic readiness");
            // Keep both original sight distances. Terrain must admit the
            // direct path and a full detour on either side before staging.
            var field=d.View(seat).Layout;
            const int run=22000;
            int flank=field.Scale.Gap(Hull.Mover,Hull.Worker)+RidgeMap.ReliefPitch;
            var (x,y)=OpenStrip(field,run,flank,accept:(a,b)=>
                field.TurnClear(Hull.Mover,a,b-run,a,b+run) &&
                field.TurnClear(Hull.Mover,a-flank,b-run,a-flank,b+run) &&
                field.TurnClear(Hull.Mover,a+flank,b-run,a+flank,b+run));
            var start=(X:x,Y:y-run);
            var centre=(X:x,Y:y+9000);
            var goal=(X:x,Y:y+run);
            Hull moving=seat==0 ? Hull.Mover : Hull.Worker;
            Hull parked=seat==0 ? Hull.Worker : Hull.Mover;
            int id=d.FleetActor(seat,moving,start), obstacle=d.FleetActor(1-seat,parked,centre);
            int gap=Duel.Gap(moving,parked);
            Require(RidgeFleet.Obstructs(0,gap-1,-gap,0,gap,0,gap) &&
                !RidgeFleet.Obstructs(0,gap,-gap,0,gap,0,gap),"Bad swept contact boundary.");
            Require(d.View(seat).Units.All(c=>c.Id!=obstacle),$"{parked} already in view before departure.");
            string predicate=$"ConvoyTraffic/seat-{seat}";
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            March(d,seat,id,goal);
            bool seen=false;
            var stopped=Actor(d,1-seat,obstacle);
            int wall=field.Scale.Wall(Hull.Worker);
            var machine=moving==Hull.Mover ? Actor(d,seat,id) : stopped;
            int heading=machine.Heading;
            Require(heading==RidgeConvoy.Bearing(machine.FaceX,machine.FaceY),
                "Published convoy and physical bearing disagree at departure");
            for (int i=0;i<90*Duel.Rate;i++)
            {
                var actor=Actor(d,seat,id);
                seen=seen || d.View(seat).Units.Any(c=>c.Id==obstacle);
                long dx=actor.X-centre.X, dy=actor.Y-centre.Y;
                // Straight traffic uses the oriented body. Turning needs
                // its full circle, even alongside a motionless worker.
                var truck=moving==Hull.Mover ? actor : stopped;
                var worker=moving==Hull.Worker ? actor : stopped;
                Require((seen || dx==0) && !new RidgeSite(truck).Blocks(worker.X,worker.Y,wall) &&
                    (RidgeHeading.SameAxis(heading,truck.Heading) || dx*dx+dy*dy>=(long)(gap-2)*(gap-2)),
                    $"{moving} anticipated a hidden {parked} or crossed its footprint at tick {d.Tick}");
                heading=truck.Heading;
                if (At(actor,goal))
                {
                    Require(seen && At(Actor(d,1-seat,obstacle),centre),"Displaced the parked vehicle.");
                    Scenario.ObserveOutcome(predicate,new { Seat=seat, Moving=moving.ToString(), Parked=parked.ToString(), Seen=seen, d.Tick },
                        "RIDGE_ROLES.DuelChecks.ConvoyChecks");
                    return;
                }
                d.Step();
            }
            throw new InvalidOperationException($"{moving} did not get past the parked {parked}.");
        }

        // Check actual chassis corners at sixteen headings against bare
        // obstacles, independently of the inflated route geometry.
        private static void ConvoySweep(Contact body,(int L,int T,int R,int B)[] raw)
        {
            var design=RidgeDesigns.Get(body.Kind);
            for (int i=0;i<16;i++)
            {
                double c=Math.Cos(i*Math.PI/8), s=Math.Sin(i*Math.PI/8);
                double x=body.X+(c*design.Width-s*design.Depth)/2;
                double y=body.Y+(s*design.Width+c*design.Depth)/2;
                Require(Battlefield.Clear(raw,x,y,x,y),$"{body.Kind} clipped a lot, support or hillside.");
            }
        }

        // Test public connected ground before placing any lots or ordering
        // the job. Only the producing building has a launch constraint.
        private const int ConvoyRun=30000;
        internal static ((int X,int Y) Bay,(int X,int Y) Other,
            Hull Support,(int X,int Y) Pad) ConvoyYard(Duel game,RidgeMap map,int seat,Hull kind,Hull host,
                Func<RidgeSite,RidgeSite>? exact)
        {
            Hull support=kind==Hull.Procession ? Hull.Clinic : Hull.Radiator;
            int padId=game.View(seat).HomePad;
            RidgeSite? FindLot(Hull role,Func<RidgeSite,bool> usable)
            {
                foreach(var p in map.MainlandSites(padId))
                {
                    var lot=new RidgeSite(0,seat,role,p.X,p.Y,scale:map.Scale);
                    if(usable(lot) && map.Fits(lot) && game.IndustrialFootprintClear(lot)) return lot;
                }
                return null;
            }
            InvalidOperationException Missing(Hull role) =>
                new InvalidOperationException($"{map.Code} homeland {padId} lacks a usable {role} for {kind}");
            bool Launch(RidgeSite producer,bool southLaunch)
            {
                if(exact!=null)
                {
                    var body=exact(producer);
                    return !body.Overlaps(producer) &&
                        RidgeConvoy.Fits(map,kind,body.X,body.Y,body.Heading) &&
                        game.IndustrialFootprintClear(body) && game.OpenProjectStand(Hull.Worker,body.X,body.Y);
                }
                // Fabrication uses the north door, a tower on its edge
                // and a side exit. The paid convoy rallies to the south.
                var north=RidgeConvoy.Door(producer,kind,2);
                var alternate=RidgeConvoy.Door(producer,kind,0);
                var south=RidgeConvoy.Door(producer,kind,3);
                int edge=north.Y-map.Scale.Radius(kind)/2;
                bool northOpen=game.OpenProjectStand(kind,north.X,north.Y);
                if(southLaunch)
                {
                    // The north stand remains an adverse fixture. The actual
                    // south fabrication lot must fit the body and be clear.
                    var body=RidgeFabrication.Lot(producer,4);
                    if(northOpen || body.Overlaps(producer) ||
                        !RidgeConvoy.Fits(map,kind,body.X,body.Y,body.Heading) ||
                        !game.IndustrialFootprintClear(body)) return false;
                }
                else if(!northOpen) return false;
                return RidgeConvoy.Fits(map,kind,alternate.X,alternate.Y) &&
                    map.TurnClear(kind,south.X,south.Y,producer.X,producer.Y+ConvoyRun) &&
                    map.Fits(new RidgeSite(0,seat,Hull.Tower,north.X,edge,scale:map.Scale));
            }
            var bay=FindLot(host,p=>Launch(p,false)) ??
                (kind==Hull.Procession && exact==null ? FindLot(host,p=>Launch(p,true)) : null) ?? throw Missing(host);
            // Pairing and grid power are seat-wide. Site each prerequisite
            // independently, outside the actual body or the rally envelope.
            int sweep=Math.Max(ConvoyRun,Math.Max(bay.HalfX,bay.HalfY)+map.Scale.Service(kind))+
                map.Scale.Wall(kind)+Battlefield.CornerPad;
            var reserved=exact!=null ? exact(bay) :
                new RidgeSite(0,seat,kind,bay.X,bay.Y,sweep,sweep,scale:map.Scale);
            bool Spare(RidgeSite lot)=>!lot.Overlaps(bay) && !lot.Overlaps(reserved);
            var other=FindLot(host,Spare) ?? throw Missing(host);
            var pad=FindLot(support,lot=>Spare(lot) && !lot.Overlaps(other)) ?? throw Missing(support);
            return ((bay.X,bay.Y),(other.X,other.Y),support,(pad.X,pad.Y));
        }

        private static void ConvoyPaid(RidgeMap board,int seat,Hull kind)
        {
            var own=RidgeDesigns.Get(kind).Side;
            var rival=own==Side.Custodians ? Side.FarShore : Side.Custodians;
            var cfg=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("basePower"),8),(GridField("baseCompute"),8));
            var d=Scenario.Open(Arena.Ridge,seat==0 ? own : rival,seat==1 ? own : rival,
                cfg,false,board,freePlacement:true);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Convoy readiness");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat+2);
            PayAndDriveConvoy(d,seat,kind);
        }

        private static void PayAndDriveConvoy(Duel d,int seat,Hull kind)
        {
            var cfg=d.Config;
            int host=d.StageConvoy(seat,kind);
            d.Step();
            var before=d.View(seat);
            var map=before.Layout;
            var bay=new RidgeSite(Actor(d,seat,host));
            var goal=(X:bay.X,Y:bay.Y+ConvoyRun);
            var north=RidgeConvoy.Door(bay,kind,2);
            var south=RidgeConvoy.Door(bay,kind,3);
            bool southLaunch=kind==Hull.Procession && !d.OpenProjectStand(kind,north.X,north.Y);
            string predicate=$"ConvoyPaid/seat-{seat}/{kind}";
            using var gameplay=Scenario.TimedGameplay(d,predicate);
            Order(d,seat,Maneuver.Rally,host,goal.X,goal.Y);
            Order(d,seat,Maneuver.Train,host,(int)kind);
            var paid=d.View(seat);
            var producer=Actor(d,seat,host);
            var job=producer.Jobs.Single();
            if(southLaunch)
                Require(!d.OpenProjectStand(kind,north.X,north.Y) &&
                    RidgeFabrication.Location(producer)==south && producer.PlannedHeading==bay.Heading,
                    "The paid Procession used a different assembly lot or admitted the blocked north stand.");
            Require(before.Stock-paid.Stock==cfg.Price(kind) && before.Rare-paid.Rare==cfg.RareCost(kind),
                $"{kind} did not debit one project.");
            int remaining=paid.Units.Single(c=>c.Id==host).QueueTicks;
            int budget=4*job.Duration+job.DeployTicks+1;
            var unblock=d.OccupyConvoyDoors(host,kind);
            Until(d,budget,()=>Actor(d,seat,host).State==Work.Blocked,
                $"{kind} did not wait in its bay.");
            Advance(d,3);
            var waiting=Actor(d,seat,host);
            Require(waiting.Jobs.Single().Equals(job) && waiting.QueueTicks==remaining &&
                d.View(seat).Units.All(c=>c.Kind!=kind),
                $"Blocked {kind} lost a paid job or emerged on a worker.");
            unblock();
            // A jammed assembly pauses its paid work, including fabrication.
            // Release must resume the same ticket before it can emerge.
            Until(d,2*Duel.Rate,()=>Actor(d,seat,host).QueueTicks<remaining,
                $"{kind} did not resume an unobstructed ticket.");
            Require(Actor(d,seat,host).Jobs.Single().Equals(job),"Resumption replaced the paid assembly");
            Until(d,budget,()=>Actor(d,seat,host).Queued==0,$"{kind} did not release.");
            var machine=Own(d,seat,kind);
            var raw=map.Terrain().Concat(map.Footprints(0)).Concat(map.Supports.Select(
                s=>(s.X-s.HalfX,s.Y-s.HalfY,s.X+s.HalfX,s.Y+s.HalfY))).ToArray();
            ConvoySweep(machine,raw);
            if (kind==Hull.Procession)
            {
                Require(!Go(d,seat,machine.Id,goal.X,goal.Y),"An unpowered Procession departed.");
                Order(d,seat,Maneuver.Operate,machine.Id,(int)FieldOp.Service);
                d.Step();
            }
            March(d,seat,machine.Id,goal);
            var small=bay.Exit(0);
            int narrow=Enumerable.Range(0,map.PublicCount).First(i=>map.Open(i) &&
                map.Scale.Site(kind).Width>2*map.LaneClearance(i));
            Require(!map.Blocked(small.X,small.Y) && !Go(d,seat,machine.Id,small.X,small.Y) &&
                !Go(d,seat,machine.Id,map.SpanX(narrow),map.SpanY(narrow)),$"{kind} accepted a worker's exit or narrow bridge.");
            for (int i=0;i<300;i++)
            {
                var current=Actor(d,seat,machine.Id);
                ConvoySweep(current,raw);
                if (At(current,goal))
                {
                    Scenario.ObserveOutcome(predicate,new { Seat=seat, Kind=kind.ToString(), Machine=machine.Id, d.Tick },
                        "RIDGE_ROLES.DuelChecks.ConvoyChecks");
                    return;
                }
                Require(!current.RouteHeld && (current.TargetX,current.TargetY)==goal,
                    $"Rejected move displaced the valid {kind} order.");
                Advance(d,Duel.Rate/2);
            }
            throw new InvalidOperationException($"{kind} stalled after deployment on bank {seat}.");
        }

        public static void ConvoyChecks()
        {
            var board=ConvoyBoard(68231);
            var free=board.WithSites(Array.Empty<RidgeSite>());
            MixedConvoyTurn(board);
            ConvoyTangent(board);
            ConvoyGeometry(free);
            ConvoyPass(free,Hull.Mover,1);
            var west=ConvoyBoard(7634).WithSites(Array.Empty<RidgeSite>());
            ConvoyPass(west,Hull.Procession,0);
            ConvoyReversal(board);
            Console.WriteLine("PASS full turning bounds, narrow decks, aligned openings and interrupted transit");
            foreach (int seat in new[]{0,1})
            {
                ConvoyTraffic(board,seat);
                foreach (var kind in new[]{Hull.Procession,Hull.Mover}) ConvoyPaid(board,seat,kind);
            }
            Console.WriteLine("PASS both banks, hidden traffic, staged supports, paid jobs, obstructed release and field marches");
        }
    }
}
