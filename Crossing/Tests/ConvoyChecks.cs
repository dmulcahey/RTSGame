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
        // Complete the prerequisite lots and doctrine in the fixture. The
        // home, grid, paid ticket, emergence and orders use ordinary play.
        internal int StageConvoy(int seat,Hull kind)
        {
            using var edit = new Scenario.Edit(this);
            study[seat].Branch=seat+1;
            Hull host=kind==Hull.Procession ? Hull.Substation : Hull.Crane;
            int Lot(Hull role,int radial,int north)
            {
                var p=layout.SurveyPoint(seat,radial,north);
                if (!CurrentPassages.Fits(new RidgeSite(0,seat,role,p.X,p.Y)))
                    throw new InvalidOperationException($"Invalid {role} test lot on bank {seat}.");
                var site=RidgeAdd(seat,role,p);
                RefreshBuildings();
                return site.Id;
            }
            int id=Lot(host,151000,143000);
            Lot(host,55000,234000);
            Lot(kind==Hull.Procession ? Hull.Clinic : Hull.Radiator,69000,139000);
            return id;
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
        private static RidgeMap ConvoyBoard(int seed) => RidgeMap.Generate(seed,false)
            .WithFrontier(true,true).WithWilds(RidgeMap.FeederVersion).WithCoast();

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

            // One open field crossing. Both endpoints remain legal on both
            // boards, so the refusal is due to the span itself.
            int y=SouthY-156347;
            var positions=Enumerable.Range(0,map.SpanCount).Select(map.SpanY).ToArray();
            positions[2]=y;
            var steel=map.WithWorks(4,positions,7,0);
            var cable=map.WithWorks(4,positions,7,0,4);
            ConvoyClearance(steel,positions);
            foreach (int direction in new[]{1,-1})
            foreach (var kind in new[]{Hull.Thimble,Hull.Shuttle,Hull.Cradle,Hull.Mover})
            {
                int from=OriginX-24000*direction, to=OriginX+24000*direction;
                Require(RidgeConvoy.Fits(cable,kind,from,y) && RidgeConvoy.Fits(cable,kind,to,y) &&
                    (RidgeConvoy.Plan(steel,kind,from,y,to,y)!=null)==(kind is Hull.Thimble or Hull.Shuttle) &&
                    (RidgeConvoy.Plan(cable,kind,from,y,to,y)!=null)==(kind==Hull.Thimble),
                    $"{kind} used a narrow deck or missed a clear deck.");
            }
        }

        // Focused terrain control. The last legal centre on the steel deck
        // must fail at the same coordinate after either widening or closure.
        // Count candidates only for clear integer rays that visit every row.
        private static void ConvoyClearance(RidgeMap steel,int[] positions)
        {
            const Hull kind=Hull.Shuttle;
            const int span=2;
            int y=steel.SpanY(span), room=steel.LaneClearance(span)-steel.Scale.Radius(kind);
            int edge=y+room, west=OriginX-Bank, east=OriginX+Bank;
            var size=steel.Scale.Site(kind);
            var wider=steel.Scale.With(new RidgeScaleEdit(size.Key,width:size.Width+size.Width/4));
            var resized=steel.Survey.WithScale(wider).WithSites(Array.Empty<RidgeSite>())
                .WithWorks(steel.OpenMask,positions,steel.BuiltMask,steel.ClearedMask);
            var lost=steel.WithPassages(0);
            var reopened=lost.WithPassages(steel.OpenMask);
            var endpoint=new RidgeConvoy.Endpoint();
            int candidates=0,total=0;
            void Probe(RidgeMap map,bool open)
            {
                bool cold=endpoint.Fits(map,kind,OriginX,edge,out bool reused);
                var layer=map.ConvoyWalls(kind);
                Require(cold==open && !reused &&
                    endpoint.Fits(map,kind,OriginX,edge,out reused)==open && reused &&
                    map.ConvoyWalls(kind)==layer && Battlefield.Clear(layer.Boxes,west,edge,east,edge)==open,
                    "A changed deck or turning radius reused stale endpoint clearance");
                foreach(bool direct in new[]{false,true})
                {
                    using var sample=new Battlefield.ClearanceSample(layer,direct);
                    Require(RidgeConvoy.Fits(map,kind,OriginX,edge)==open &&
                        RidgeConvoy.Clear(map,kind,west,edge,east,edge)==open &&
                        RidgeConvoy.Clear(map,kind,east,edge,west,edge)==open,
                        "Point or segment changed the last legal centre");
                    Require(sample.Selected==(map.Blocked(OriginX,edge) ? 2 : 3) && sample.Unindexed==0,
                        "Point or segment skipped indexed clearance");
                    Require(!RidgeConvoy.Clear(map,kind,west,edge+.5,east,edge+.5) && sample.Unindexed==1 &&
                        !RidgeConvoy.Fits(map,kind,OriginX,edge+1),"Convoy lost fractional fallback or clipped the edge");
                    if (!open) continue;
                    int start=sample.Visits;
                    var lanes=new[]{y-room,y,edge};
                    foreach(int at in lanes)
                        Require(RidgeConvoy.Clear(map,kind,west,at,east,at),"Clear deck ray rejected");
                    int visits=sample.Visits-start;
                    if (direct)
                    {
                        Require(visits==lanes.Length*layer.Boxes.Length,"Incomplete direct deck scan");
                        total+=visits;
                    }
                    else candidates+=visits;
                }
            }
            Probe(steel,true);
            Probe(resized,false);
            Probe(steel,true);
            Probe(lost,false);
            Probe(reopened,true);
            Require(candidates<total,"Short deck crossings scanned every distant obstacle");
            Console.WriteLine($"PASS convoy clearance candidates {candidates}/{total} on clear integer crossings");
        }

        // These surveyed roads admit the full width when facing along the
        // road. The same long machine cannot turn inside either cutting.
        private static void ConvoyGate(RidgeMap map,Hull kind,int x)
        {
            int reach=RidgeConvoy.Radius(kind)+8;
            int north=SouthY-RidgeMap.ShelfEntry-reach, south=MinY+reach, mid=(north+south)/2;
            var blocked=new List<(int,int,int,int)> { (x-5000,mid-9000,x+5000,mid-8000) };
            Require(!RidgeConvoy.Fits(map,kind,x,mid) && !RidgeConvoy.Clear(map,kind,x,mid,x+1,mid) &&
                RidgeConvoy.Plan(map,kind,x,mid,x,north,blocked)==null &&
                RidgeConvoy.Plan(map,kind,x,mid,x,north)!=null &&
                RidgeConvoy.Plan(map,kind,x,mid,x,south)!=null,
                $"{kind} turned against the cutting, passed through traffic or failed to back out.");
            foreach (var (from,to) in new[]{(north,south),(south,north)})
            {
                Stack<(int X,int Y)>? expected=null;
                foreach(bool direct in new[]{false,true})
                {
                    using var sample=new Battlefield.ClearanceSample(map.ConvoyWalls(kind,true),direct);
                    Require(RidgeConvoy.Clear(map,kind,x,from,x,to) && sample.Selected==1,
                        $"{kind} skipped aligned clearance through the gate.");
                    var route=RidgeConvoy.Plan(map,kind,x,from,x,to);
                    Require(route!=null && sample.Selected>1 && sample.Unindexed==0 &&
                        (!direct || expected!=null && route.SequenceEqual(expected)) &&
                        route.All(p=>p.X==x) && route.Last()==(x,to), $"{kind} changed the aligned gate transfer.");
                    expected=route;
                }
                int side=(RidgeDesigns.Get(kind).Width+1)/2;
                Require(map.Clear(x-side,from,x-side,to) && map.Clear(x+side,from,x+side,to),
                    $"{kind} swept into the hillside.");
            }
        }

        // Stop a real carrier inside the cutting. The heading constraint
        // must also survive a replaced order, not just a graph query.
        private static void ConvoyReversal(RidgeMap board)
        {
            var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,
                RidgeConfig.Default,false,board,freePlacement:true,worldScale:false);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Gate readiness");
            int x=OriginX+board.GateRadius(1), reach=RidgeConvoy.Radius(Hull.Mover)+8;
            int north=SouthY-RidgeMap.ShelfEntry-reach, south=MinY+reach;
            int id=d.FleetActor(1,Hull.Mover,(x,south));
            March(d,1,id,(x,north));
            Advance(d,35*Duel.Rate);
            Order(d,1,Maneuver.Stop,id);
            var stopped=Actor(d,1,id);
            Require(stopped.X==x && stopped.Y<MinY && stopped.Y>SouthY-RidgeMap.ShelfEntry &&
                !Go(d,1,id,x-500,stopped.Y),"The mover stalled at the gate or turned inside it.");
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
        }

        private static void ConvoyTraffic(RidgeMap board,int seat)
        {
            var d=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,
                Preset((GridField("fog"),1)),false,board,freePlacement:true,worldScale:false);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Traffic readiness");
            var start=board.SurveyPoint(seat,151000,123000);
            var centre=board.SurveyPoint(seat,151000,154000);
            var goal=board.SurveyPoint(seat,151000,167000);
            Hull moving=seat==0 ? Hull.Mover : Hull.Worker;
            Hull parked=seat==0 ? Hull.Worker : Hull.Mover;
            int id=d.FleetActor(seat,moving,start), obstacle=d.FleetActor(1-seat,parked,centre);
            int gap=Duel.Gap(moving,parked);
            Require(RidgeFleet.Obstructs(0,gap-1,-gap,0,gap,0,gap) &&
                !RidgeFleet.Obstructs(0,gap,-gap,0,gap,0,gap),"Bad swept contact boundary.");
            Require(d.View(seat).Units.All(c=>c.Id!=obstacle),$"{parked} already in view before departure.");
            March(d,seat,id,goal);
            bool seen=false;
            for (int i=0;i<180;i++)
            {
                var view=d.View(seat);
                var actor=view.Units.Single(c=>c.Id==id);
                seen|=view.Units.Any(c=>c.Id==obstacle);
                long dx=actor.X-centre.X, dy=actor.Y-centre.Y;
                Require((seen || dx==0) && dx*dx+dy*dy>=(long)(gap-2)*(gap-2),
                    $"{moving} anticipated a hidden {parked} or crossed its footprint.");
                if (At(actor,goal))
                {
                    Require(seen && At(Actor(d,1-seat,obstacle),centre),"Displaced the parked vehicle.");
                    return;
                }
                Advance(d,Duel.Rate/2);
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

        private static void ConvoyPaid(RidgeMap board,int seat,Hull kind)
        {
            var own=RidgeDesigns.Get(kind).Side;
            var rival=own==Side.Custodians ? Side.FarShore : Side.Custodians;
            var cfg=Preset((GridField("startAlloy"),1800),(GridField("startRare"),200),
                (GridField("basePower"),8),(GridField("baseCompute"),8));
            var d=Scenario.Open(Arena.Ridge,seat==0 ? own : rival,seat==1 ? own : rival,
                cfg,false,board,freePlacement:true,worldScale:false);
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Convoy readiness");
            Order(d,seat,Maneuver.Found,0,(int)WorksAction.Commission);
            Advance(d,cfg.WorksSeat+2);
            int host=d.StageConvoy(seat,kind);
            d.Step();
            var before=d.View(seat);
            var map=before.Layout;
            var bay=new RidgeSite(Actor(d,seat,host));
            var goal=kind==Hull.Procession ? board.SurveyPoint(seat,166000,202000) :
                board.SurveyPoint(seat,120000,201000);
            Order(d,seat,Maneuver.Rally,host,goal.X,goal.Y);
            Order(d,seat,Maneuver.Train,host,(int)kind);
            var paid=d.View(seat);
            int ticket=Actor(d,seat,host).Jobs.Single().Id;
            Require(before.Stock-paid.Stock==cfg.Price(kind) && before.Rare-paid.Rare==cfg.RareCost(kind),
                $"{kind} did not debit one project.");
            var unblock=d.OccupyConvoyDoors(host,kind);
            Until(d,4*cfg.Duration(kind)+cfg.DeployTicks+1,()=>Actor(d,seat,host).State==Work.Blocked,
                $"{kind} did not wait in its bay.");
            Advance(d,3);
            Require(Actor(d,seat,host).Jobs.Single().Id==ticket && d.View(seat).Units.All(c=>c.Kind!=kind),
                $"Blocked {kind} lost a paid job or emerged on a worker.");
            unblock();
            Until(d,2*Duel.Rate,()=>Actor(d,seat,host).Queued==0,$"{kind} did not release.");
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
            Require(!map.Blocked(small.X,small.Y) && !Go(d,seat,machine.Id,small.X,small.Y) &&
                !Go(d,seat,machine.Id,OriginX,map.MainY),$"{kind} accepted a worker's exit or narrow bridge.");
            for (int i=0;i<300;i++)
            {
                var current=Actor(d,seat,machine.Id);
                ConvoySweep(current,raw);
                if (At(current,goal)) return;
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
            ConvoyGeometry(free);
            ConvoyGate(free,Hull.Mover,OriginX+free.GateRadius(1));
            var west=ConvoyBoard(7634).WithSites(Array.Empty<RidgeSite>());
            ConvoyGate(west,Hull.Procession,OriginX-west.GateRadius(1)+3498);
            ConvoyReversal(board);
            Console.WriteLine("PASS full turning bounds, narrow decks, aligned gates and interrupted transit");
            foreach (int seat in new[]{0,1})
            {
                ConvoyTraffic(board,seat);
                foreach (var kind in new[]{Hull.Procession,Hull.Mover}) ConvoyPaid(board,seat,kind);
            }
            Console.WriteLine("PASS both banks, hidden traffic, staged supports, paid jobs, obstructed release and field marches");
        }
    }
}
