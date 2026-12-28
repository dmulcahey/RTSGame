#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;
using static Crossing.RidgeRouteSignal;

namespace Crossing
{
    public static partial class Battlefield
    {
        [ThreadStatic] internal static int GraphUses;
        static partial void RestoredCorners() => ++GraphUses;
        [ThreadStatic] internal static Action<bool>? RoutingSample;
        static partial void RouteWork(bool reusedEdge)=>RoutingSample?.Invoke(reusedEdge);
        [ThreadStatic] internal static Action<bool,int>? PassSample;
        static partial void RoutePass(bool limited,int candidates)=>PassSample?.Invoke(limited,candidates);
    }

    public static partial class DuelChecks
    {
        internal static void RidgeNavigationChecks()
        {
            CornerPaths();
            CornerWork();
            CornerReuse();
            LongerDetour();
            EnclosedDestination();
            ClosedBasin();
            LocalWallWords();
            WallQueries();
            RouteClearance();
            RouteWithdrawal();
            RouteQueue();
            HiddenWithdrawal();
        }

        private static void LongerDetour()
        {
            const int x=OriginX-92000;
            var map=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var barrier=(x-8,-240,x+8,240);
            var distant=Enumerable.Range(1,32).Select(i=>(x-400-i*40,300,x-390-i*40,310));
            var walls=distant.Prepend(barrier).ToArray();
            var expected=Battlefield.Route(x-100,0,x+100,0,null,map,new[]{barrier},halfX:0,halfY:0);
            var passes=new List<(bool Local,int Count)>();
            Battlefield.PassSample=(local,count)=>passes.Add((local,count));
            try
            {
                var actual=Battlefield.Route(x-100,0,x+100,0,null,map,walls,halfX:0,halfY:0,
                    index:Battlefield.WallIndex.Build(walls));
                Require(expected!=null && actual!=null && actual.SequenceEqual(expected) &&
                        passes.Count==2 && passes[0].Local && !passes[1].Local && passes[0].Count<passes[1].Count,
                    "A long detour lost the unrestricted search or changed tie order");
            }
            finally { Battlefield.PassSample=null; }
        }

        private static void EnclosedDestination()
        {
            const int x=OriginX-92000;
            var map=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var divider=(x-3,-45,x+3,45);
            var distant=Enumerable.Range(1,32).Select(i=>(x-400-i*40,300,x-390-i*40,310));
            var walls=distant.Prepend(divider).ToArray();
            var index=Battlefield.WallIndex.Build(walls);
            var parked=new List<(int,int,int,int)>
            {
                (x-80,-85,x+80,-80),(x-80,80,x+80,85),(x+75,-85,x+80,85),(x-80,-85,x-75,85)
            };
            Stack<(int,int)>? Travel(int start) => Battlefield.Route(x+start,0,x+20,0,
                parked,map,walls,halfX:0,halfY:0,index:index);
            var expected=Battlefield.Route(x-20,0,x+20,0,null,map,new[]{divider},halfX:0,halfY:0);
            bool retry=false;
            int expanded=0;
            Battlefield.PassSample=(limited,_)=>retry=!limited;
            Battlefield.RoutingSample=hit=>{ if(retry && !hit) expanded++; };
            try
            {
                // Four reachable interior corners, but no way in from the left.
                Require(Travel(-140)==null && retry && expanded==0,
                    "Sealed destination searched the rest of the map");
                // Both endpoints are inside. Their only connection leaves
                // the local ellipse, so the reverse check must test the start.
                var inside=Travel(-20);
                Require(retry && expected!=null && inside!=null && inside.SequenceEqual(expected),
                    "Destination check cut a legal path inside a pocket");
                parked.RemoveAt(parked.Count-1);
                Require(Travel(-140)!=null,"Leaving traffic did not reopen the approach");
            }
            finally { Battlefield.PassSample=null; Battlefield.RoutingSample=null; }
        }

        // The paired renewal's worker 249 requested six pickups outside
        // its basin. Keep a real failed request and a cold-solve witness
        // across the same slopes. Regenerate both if the survey changes.
        private static void ClosedBasin()
        {
            const int people=256;
            var game=RosterOpening(people,RidgeCapacity.PairedSeats,computers:false,bankTeams:false);
            CommitRoster(game);
            game.StageWatchRoster(people,false,RenewalOpeningTicks(game,2*RenewalWindow),maneuvers:true);
            var map=game.View(1).Layout;
            const int x=58342,y=-974232;
            var target=map.PickupAt(7,0);
            var layer=map.ConvoyWalls(Hull.Worker);
            Require(RidgeConvoy.Fits(map,Hull.Worker,x,y) &&
                RidgeConvoy.Fits(map,Hull.Worker,target.X,target.Y) &&
                layer.Portals is { } portals && !portals.Disconnected(map,x,y,target.X,target.Y) &&
                !map.GroundPassage(x,y,target.X,target.Y,layer.HalfX,layer.HalfY),
                "Expected two legal endpoints across steep terrain with the main crossing open");
            using(var clearance=new Battlefield.ClearanceSample(layer,false))
            {
                // The straight leg fails the grade check before wall lookup.
                // Only the two endpoint checks should reach installed walls.
                Require(RidgeConvoy.Plan(game,map,Hull.Worker,x,y,target.X,target.Y)==null &&
                    clearance.Selected==2 && clearance.Unindexed==0,
                    "Closed terrain pocket admitted a path or retried the terrain and corner searches");
            }
            (int X,int Y)[] expected={ (54342,-966232),(52342,-958232),(58342,-954232),
                (110342,-960232),(128342,-950232),(140342,-952232),(144342,-954232),(168342,-974232) };
            int tx=expected[^1].X,ty=expected[^1].Y;
            Require(!Battlefield.CornerRows.WithinReach(x,y,tx,ty) &&
                !map.GroundPassage(x,y,tx,ty,layer.HalfX,layer.HalfY),
                "Expected a nonlocal route around unsupported ground");
            var blocked=new List<(int,int,int,int)>{(x-100,y-100,x+100,y+100)};
            Require(RidgeConvoy.Plan(game,map,Hull.Worker,x,y,tx,ty,blocked)==null,
                "Occupied start bypassed clearance");
            foreach(var terrain in new[]{map,map.WithPassages(1)})
            {
                var path=RidgeConvoy.Plan(game,terrain,Hull.Worker,x,y,tx,ty);
                Require(path!=null && path.SequenceEqual(expected),
                    "Terrain proof changed the legal detour after traffic or a deck update");
            }

            // Stage demand on the actual Watch workers. Different starts
            // and one valid destination must not reopen a whole-map corner
            // search per actor or let a refusal poison the next detour.
            var pair=game.View(1).Units.Where(u=>u.Seat==1 && u.Kind==Hull.Worker)
                .OrderBy(u=>Math.Abs(u.X-x)+Math.Abs(u.Y-y)).ThenBy(u=>u.Id).Take(2).ToArray();
            // The role bands moved these two starts south of the original
            // eight-turn witness above. Keep both exact routes independent
            // of the planner and of the actors' changing roster IDs.
            Require(pair.Length==2 && (pair[0].X,pair[0].Y)==(58342,-879100) &&
                (pair[1].X,pair[1].Y)==(56440,-879100),"Missing distinct Watch workers in the closed basin");
            void March(int gx,int gy,bool reachable)
            {
                var orders=pair.Select(u=>new Directive(Maneuver.March,u.Id,gx,gy,flags:OrderFlags.Direct)).ToArray();
                var before=game.PreparedMarchWork;
                game.BeginPreparedMarch(1,orders);
                try
                {
                    foreach(var order in orders)
                        Require(game.Apply(1,order)==reachable,"Prepared basin order changed its result");
                }
                finally { game.EndPreparedMarch(); }
                var work=game.PreparedMarchWork;
                Require(work.Used-before.Used==pair.Length && work.Aliases==before.Aliases &&
                    work.NoPath-before.NoPath==(reachable ? 0 : pair.Length) && work.Scans==before.Scans,
                    "Grouped basin orders repeated a corner search or bypassed the prepared result");
            }
            March(target.X,target.Y,false);
            March(tx,ty,true);
            Require(game.DeliveredTurns(pair[0].Id).SequenceEqual(new[]{
                    (114342,-935100),(140342,-951100),(tx,ty) }) &&
                game.DeliveredTurns(pair[1].Id).SequenceEqual(new[]{
                    (110440,-933100),(140440,-951100),(tx,ty) }),
                "Grouped basin detour changed its ordered turns");
        }

        // The local range belongs to one immutable index. Exercise both
        // byte limits and the first fallback, including an empty prefix and
        // a moving blocker. Row order matters to other users of this index.
        private static void LocalWallWords()
        {
            const int last=byte.MaxValue*32;
            foreach(int count in new[] { 32,33,97,last,last+1 })
            {
                var walls=Enumerable.Repeat((3100,3100,3111,3111),count).ToArray();
                walls[0]=(0,0,2,2);
                walls[count-1]=(1000,1000,1050,1050);
                var index=Battlefield.WallIndex.Build(walls)!;
                int words=(count+31)>>5;
                bool local=count>32 && count<=last;
                var rows=new Battlefield.WallIndex.Rows(index,1010,1010,1020,1010);
                Require(rows.RemainingWords==(local ? 1 : words) && rows.Next()==count-1 &&
                    rows.Next()==count && !Battlefield.Clear(walls,1020,1010,1010,1010,index:index),
                    "Local clearance lost the final wall word");
                rows=new Battlefield.WallIndex.Rows(index,400,400,401,400);
                var traffic=walls.Append((401,400,402,401)).ToArray();
                Require(rows.RemainingWords==(local ? 0 : words) && rows.Next()==count &&
                    Battlefield.Clear(walls,400,400,401,400,index:index) &&
                    !Battlefield.Clear(traffic,400,400,401,400,index:index),
                    "Empty local prefix bypassed current traffic");
                rows=new Battlefield.WallIndex.Rows(index,1600,1010,400,1010);
                Require(rows.RemainingWords==words && rows.Next()==count-1 && rows.Next()==count,
                    "Cross-bin segment lost its interior wall");
                if(count!=97) continue;
                var edit=walls.ToArray();
                edit[32]=edit[33]=edit[count-1];
                var changed=Battlefield.WallIndex.Build(edit)!;
                rows=new Battlefield.WallIndex.Rows(changed,1010,1010,1010,1010);
                Require(rows.RemainingWords==3 && rows.Next()==32 && rows.Next()==33 &&
                    rows.Next()==96 && rows.Next()==count,"Local wall order or intervening word changed");
                rows=new Battlefield.WallIndex.Rows(index,1010,1010,1010,1010);
                Require(rows.Next()==96 && rows.Next()==count,"A replacement index changed a prior survey");
            }
        }

        private static void WallQueries()
        {
            // A point on a bin boundary, exact half-mm grazes, reversed rays,
            // out-of-board starts and a partial last word all use the same
            // closed interval as an unindexed movement or visibility test.
            const int count=67;
            var walls=new (int L,int T,int R,int B)[count];
            for(int i=0;i<count;i++)
                walls[i]=(i*32,2*i,i*32+7,2*i+8);
            var index=Battlefield.WallIndex.Build(walls) ?? throw new Exception("Missing wall index");
            if(Battlefield.WallIndex.Build(Array.Empty<(int,int,int,int)>())!=null)
                throw new Exception("Unexpected index on empty terrain");
            void Compare(double x,double y,double tx,double ty)
            {
                bool expected=Battlefield.Clear(walls,x,y,tx,ty);
                Require(expected==Battlefield.Clear(walls,x,y,tx,ty,index:index),"Indexed wall mismatch");
                var rows=new Battlefield.WallIndex.Rows(index,x,y,tx,ty);
                int last=-1;
                for(int next=rows.Next();next<count;next=rows.Next())
                {
                    Require(next>last,"Repeated or unordered wall");
                    last=next;
                }
            }
            foreach(var w in walls)
            {
                Compare(w.L-.5,w.T-.5,w.L-.5,w.T-.5);
                Compare(w.R+.5,w.B+.5,w.L-.5,w.B+.5);
                Compare(w.R+.5,w.T-.51,w.L-.5,w.T-.51);
                Compare(w.R+.5,w.B+32,w.R+.5,w.T-32);
            }
            Compare(1L<<55,0,-(double)(1L<<55),0);
            // Clip can round the ratio to exactly one when a fractional
            // endpoint falls just short of a closed face. Match that verdict.
            void Ratio(double start,double finish,int face,int far)
            {
                var boxes=Enumerable.Repeat((0,10,far,11),count).ToArray();
                boxes[0]=(face,-1,face+2,1);
                var selection=Battlefield.WallIndex.Build(boxes);
                Require(!Battlefield.Clear(boxes,start,0,finish,0) &&
                    !Battlefield.Clear(boxes,start,0,finish,0,index:selection),
                    "Indexed clipping lost the closed endpoint after ratio rounding");
            }
            Ratio(-12,500.49999999999994,501,16015);
            Ratio(-(double)(1L<<55),0,1,15);
            var local=new Battlefield.WallIndex.Rows(index,0,0,1,1);
            int visits=0;
            while(local.Next()<count) visits++;
            Require(visits>0 && visits<count/4,"Local movement scanned distant walls");
            // Parked actors change on every retry, beyond the static prefix.
            var traffic=walls.Append((-80,-30,-60,30)).ToArray();
            Require(Battlefield.Clear(walls,-100,0,-50,0,index:index) &&
                !Battlefield.Clear(traffic,-100,0,-50,0,index:index),"Traffic omitted by spatial query");
            var random=new Random(68231);
            for(int i=0;i<512;i++)
                Compare(random.Next(-50,2200)+.25,random.Next(-40,175)-.5,
                    random.Next(-50,2200),random.Next(-40,175));
        }

        // The second box is behind the start. Dijkstra would visit those
        // corners too. A* needs at most the four useful corners and the goal.
        private static void CornerWork()
        {
            const int x=OriginX-92000;
            var map=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var walls=new[] { (x-40,-15,x+40,15), (x-150,-65,x-145,65) };
            Stack<(int,int)>? Route(int sx)=>Battlefield.Route(sx,0,x+100,0,
                null,map,walls,halfX:0,halfY:0);
            // The exact same start can return a completed route without
            // expanding a corner. Compare that hit, then shift one mm to
            // exercise the edge table against its own cold reference.
            int start=x-100,nearby=start-1;
            var expected=Route(nearby);
            Battlefield.ColdRoutes();
            var cold=Route(start);
            var filled=Route(start);
            int copies=Battlefield.RouteCopies;
            var again=Route(start);
            Require(cold!=null && filled!=null && again!=null && cold.SequenceEqual(filled) &&
                cold.SequenceEqual(again) && Battlefield.RouteCopies==copies+1,
                "Repeated start did not reuse its completed route");
            int expanded=0,reused=0;
            Battlefield.RoutingSample=hit=>{ if(hit) reused++; else expanded++; };
            try
            {
                var hot=Route(nearby);
                Require(expected!=null && hot!=null && expected.SequenceEqual(hot) &&
                    expanded>0 && expanded<=5 && reused>0,
                    $"Unexpected corner work: {expanded} expansions, {reused} repeated edges");
            }
            finally { Battlefield.RoutingSample=null; }
        }

        private static void CornerReuse()
        {
            const int x=OriginX-92000;
            RidgeMap Board()=>RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var map=Board();
            var walls=new[] { (x-20,-20,x+20,20), (x-1,-31,x+1,-29) };
            void Check(int goal, bool reused, List<(int,int,int,int)>? parked=null, int size=0)
            {
                // A fresh survey supplies an independently cold search.
                var cold=Battlefield.Route(x-100,0,x+goal,0,parked,Board(),walls,halfX:size,halfY:size);
                int previous=Battlefield.GraphUses;
                var hot=Battlefield.Route(x-100,0,x+goal,0,parked,map,walls,halfX:size,halfY:size);
                Require(cold!=null && hot!=null && cold.SequenceEqual(hot) && hot.Last()==(x+goal,0),
                    $"Stale static corners for destination {goal} at clearance {size}");
                Require(Battlefield.GraphUses==previous+(reused ? 1 : 0),
                    $"Wrong static corner reuse for goal {goal}, traffic {parked?.Count}, clearance {size}");
            }
            Check(100,false);
            Check(100,false);
            Check(110,true);
            Check(110,false,new(){(x-1,-31,x+1,-28)});
            Check(110,true,new());
            Check(120,false,size:1);
            walls[1]=(x-1,-31,x+1,-28);
            Check(110,false);
            Check(115,false);
            Check(120,true);
            map=Board();
            Check(120,false);
        }

        private static void CornerPaths()
        {
            // Synthetic millimetre boxes on one bank isolate the graph from
            // generated terrain. Equivalent-length approaches to the same
            // corner must retain the old distance-then-index predecessor.
            const int x=OriginX-92000;
            var map=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var tie=new[] { (x,-80,x+60,0), (x-120,-10,x-40,50),
                (x-90,-20,x-50,60), (x-100,-10,x-20,50) };
            var expected=new[] { (x-128,-18), (x-98,-28), (x-12,-18), (x-8,8), (x+130,0) };
            for(int repeat=0;repeat<3;repeat++)
            {
                var path=Battlefield.Route(x-130,0,x+130,0,null,map,tie,halfX:0,halfY:0);
                Require(path!=null && path.SequenceEqual(expected),"Equal-cost corner changed predecessor");
            }

            // Keep result ownership explicit. A straight request needs no
            // stack at the actor, while preview callers own independent
            // stacks. Neither a detour nor denial can take that shortcut.
            Battlefield.Leg Plan((int,int,int,int)[] boxes,int goal) =>
                Battlefield.Resolve(x-130,0,goal,0,null,map,boxes,null,0,0,null,null,null,null,null,null);
            var direct=Plan(Array.Empty<(int,int,int,int)>(),x+130);
            Require(direct.Direct==(x+130,0) && direct.Path==null,"Direct leg allocated a turn stack");
            var one=direct.AsStack()!;
            var two=direct.AsStack()!;
            Require(one.Pop()==(x+130,0) && two.Count==1 && two.Peek()==(x+130,0),
                "A detached caller shared the direct result");
            var blocked=Plan(tie,x+130);
            Require(blocked.Direct==null && blocked.Path!=null && blocked.Path.SequenceEqual(expected),
                "A detour bypassed the canonical forward resolver");
            var refused=Plan(tie,x+5);
            Require(refused.Direct==null && refused.Path==null && refused.AsStack()==null,
                "An obstructed destination became a direct leg");

            // Beyond the precision envelope, distinct positive edges can
            // round to zero. Preserve even the original first arrival there.
            // Translate this synthetic ray to dry land. Its off-map
            // origin exercises the plain box graph, without asking the
            // survey to support a physical journey of 2^55 millimetres.
            var tiny=new[] { (x-8,-3,x-1,7), (x+12,-11,x+31,7) };
            var distant=Battlefield.Route(x-(double)(1L<<55),0,x+100,0,null,map,tiny);
            Require(distant!=null && distant.SequenceEqual(new[] { (x+4,-19),(x+100,0) }),
                "Zero-estimate search changed first arrival");

            // The same directed edge is clear with one mm of space and
            // blocked when a traffic box touches it. Neither verdict sticks.
            var centre=(x-20,-20,x+20,20);
            var above=(x-1,-31,x+1,-29);
            var touching=(x-1,-31,x+1,-28);
            var walls=new[] { centre,above };
            void Check(RidgeMap owner,(int,int,int,int)[] boxes,int size,int y,
                List<(int,int,int,int)>? traffic=null,int axis=x)
            {
                var path=Battlefield.Route(axis-100,0,axis+100,0,traffic,owner,boxes,
                    halfX:size,halfY:size);
                Require(path!=null && path.SequenceEqual(new[] { (axis-28,y), (axis+28,y), (axis+100,0) }),
                    $"Stale corner clearance at {axis}, {size} mm, expected y={y}, actual {(path==null ? "denied" : string.Join(",",path))}");
            }
            Check(map,walls,0,-28);
            Check(map,walls,0,28,new() { touching });
            Check(map,walls,0,-28,new() { above });
            walls[1]=touching;
            Check(map,walls,0,28);
            walls[1]=above;
            Check(map,walls,0,-28);

            // Replace only the site generation. The broad test box is unchanged.
            RidgeSite Site(int y)=>new RidgeSite(1,0,Hull.Base,x,y,1,2);
            var known=map.WithSites(new[] { Site(-31) });
            var report=known;
            var lots=Enumerable.Repeat(centre,report.Terrain().Length+1).ToArray();
            lots[^1]=(x-3,-35,x+3,-24);
            Check(report,lots,0,-28);
            Check(report,lots,0,-28);
            Check(report,lots,1,28);
            Check(report,lots,1,28);
            report=report.WithSites(new[]{Site(-30)});
            Check(report,lots,0,28);
            Check(known,lots,0,-28);
            report=report.WithSites(new[]{Site(-31)});
            Check(report,lots,0,-28);

            // The all-zero value has no rotation axes. Even a point with
            // the same public dimensions has a real orientation. Keep the
            // same broad box so a stale exact edge would remain visible.
            var point=new RidgeSite(0,0,Hull.Base,0,0,0,0);
            // The all-zero site cannot move. Place a real deck across
            // the river at that coordinate for this private calculation.
            const int slot=RidgeMap.PassageCount-1;
            var deck=map.WithGround(RidgeMap.OriginalPassages|(1<<slot),slot,0,map.ClearedMask);
            var edited=deck.WithSites(new[] { point });
            var boxes=Enumerable.Repeat((-20,-20,20,20),edited.Terrain().Length+1).ToArray();
            boxes[^1]=(-1,-31,1,-28);
            Check(edited,boxes,0,-28,axis:0);
            Check(edited,boxes,0,-28,axis:0);
            edited=edited.WithSites(new[]{default(RidgeSite)});
            Check(edited,boxes,0,28,axis:0);
            edited=edited.WithSites(new[]{point});
            Check(edited,boxes,0,-28,axis:0);

            // Equal wall arrays can belong to different bridge snapshots.
            var open=RidgeMap.Generate(68231,false)
                .WithSites(Array.Empty<RidgeSite>());
            int top=open.MainY;
            var barrier=new[] { (OriginX-Bank,top+8,OriginX+Bank,top+5000) };
            Stack<(int,int)>? Across(RidgeMap ground)=>Battlefield.Route(
                OriginX-Bank-5000,top+1000,OriginX+Bank+5000,top+1000,
                null,ground,barrier,halfX:0,halfY:0);
            var first=Across(open);
            Require(first!=null && Across(open)?.SequenceEqual(first)==true &&
                Across(open.WithPassages(0))==null && Across(open)?.SequenceEqual(first)==true,
                "A blocked crossing reused another map's route");
            Console.WriteLine("PASS exact corner ties, traffic, clearance and immutable site replacements");
        }

        private static void RouteClearance()
        {
            var ground=ConvoyBoard(68231).WithSites(Array.Empty<RidgeSite>());
            const int west=HighField,east=west+10501;
            var map=ground.WithGround(7,2,west,0,farY:east);
            int worker=map.Scale.Wall(Hull.Worker);
            int heavy=map.Scale.Wall(Hull.Heavy);
            int end=OriginX-RidgeMap.GapHalf(0)-heavy;
            Require(worker<heavy && map.AffectedPassage(1,heavy,end-1000,map.MainY,end,map.MainY) &&
                !map.AffectedPassage(1,worker,end-1000,map.MainY,end,map.MainY) &&
                !map.AffectedPassage(1,heavy,end-1000,map.MainY,end-1,map.MainY),
                "A withdrawal did not respect actual body clearance at the inclusive edge");
            Require(map.AffectedPassage(4,heavy,OriginX-Bank,west,OriginX+Bank,east) &&
                !map.AffectedPassage(1,heavy,OriginX-Bank,west,OriginX+Bank,east) &&
                !map.AffectedPassage(4,heavy,OriginX-Bank,west+10000,OriginX+Bank,east+10000),
                "Changed oblique and unchanged fixed decks were confused");
        }

        private static void HiddenWithdrawal()
        {
            var game=new Duel(Arena.Ridge,Side.Custodians,Side.FarShore,
                RiverSettings(true),survey:RidgeMap.Generate(68231,false));
            using var capture=Scenario.Record(game,30,10,seed:68231);
            CapacityStart(game);
            game.StageScaleDuel();
            int id=game.SpanFixture(0,Hull.Worker,0,-46000,ore:true);
            int y=game.View(0).Layout.MainY;
            var order=new Directive(Maneuver.March,id,OriginX+18000,y,flags:OrderFlags.Direct|OrderFlags.Exact);
            Require(game.Apply(0,order),"Fogged approach rejected");
            var twin=Scenario.Fork(capture.Capture(),game.Tick);
            var trace=new List<RidgeRouteSignal>();
            twin.RouteObserved+=(actor,result)=>{ if(actor==id) trace.Add(result); };
            twin.CutBoth();
            Require(trace.Count==0 && twin.View(0).Layout.Open(0) && twin.Apply(0,order) &&
                trace.SequenceEqual(new[]{Cached}) && game.Apply(0,order),
                "Unseen closure changed a route or order decision");
            Advance(twin,Rate);
            Advance(game,Rate);
            var a=Actor(game,0,id);
            var b=Actor(twin,0,id);
            Require(At(a,(b.X,b.Y)) && a.X>OriginX-46000 && game.KnowledgePath(id).SequenceEqual(twin.KnowledgePath(id)) &&
                SeatPacket(game.View(0)).SequenceEqual(SeatPacket(twin.View(0))),
                "Hidden loss disclosed through a stalled march");
            twin.SpanFixture(0,Hull.Scout,0,-6000);
            Require(trace.Contains(PassageInvalidated) && !twin.View(0).Layout.Open(0) && Actor(twin,0,id).Cargo==7 &&
                !Actor(game,0,id).RouteHeld,"Authorized sight failed to distinguish the lost bridge");
            Console.WriteLine("PASS fogged collapse preserves seat route until a scout sees it");
        }

        private static void RouteWithdrawal()
        {
            var d=IntentRiver();
            using var record=Scenario.Record(d,90,30,seed:68231);
            CapacityStart(d);
            int actor=d.SpanFixture(0,Hull.Worker,0,-16000,ore:true);
            // The local control needs a legal four-metre approach outside
            // the lost bridge, independent of the generated woodland.
            var map=d.View(0).Layout;
            int y=map.MainY;
            const int stride=4000;
            int start=OriginX-24000;
            while(start>=OriginX-map.LandMargin &&
                !(RidgeConvoy.Fits(map,Hull.Heavy,start,y) && RidgeConvoy.Fits(map,Hull.Heavy,start+stride,y) &&
                  RidgeConvoy.Clear(map,Hull.Heavy,start,y,start+stride,y))) start-=stride;
            Require(start>=OriginX-map.LandMargin,"Missing a clear local Heavy approach");
            int local=d.SpanFixture(0,Hull.Heavy,0,start-OriginX);
            int blocker=d.SpanFixture(1,Hull.Patrol,0,18000);
            var goal=(X:OriginX+18000,Y:y);
            var journey=new Directive(Maneuver.March,actor,goal.X,goal.Y,flags:OrderFlags.Direct|OrderFlags.Exact);
            var trace=new List<(int Actor,RidgeRouteSignal Result)>();
            d.RouteObserved+=(id,result)=>trace.Add((id,result));
            Require(d.Apply(0,journey) && d.Apply(0,journey) && trace.Contains((actor,Cached)),
                "Repeated move discarded an active path");
            March(d,0,local,(start+stride,y));
            var path=d.KnowledgePath(local);
            Require(!d.Apply(0,new Directive(Maneuver.March,local,OriginX,y+9000)) &&
                trace.Contains((local,DestinationInvalid)) && d.KnowledgePath(local).SequenceEqual(path),
                "Invalid destination disturbed the original move");
            d.CutBoth();
            Require(trace.Contains((actor,PassageInvalidated)) && !trace.Contains((local,PassageChecked)) &&
                d.KnowledgePath(local).SequenceEqual(path) && Actor(d,0,actor).RouteHeld,
                "Lost span invalidated unrelated traffic or missed the crossing");
            Advance(d,Rate);
            Require(trace.Contains((actor,Failed)) && Actor(d,0,actor).Cargo==7,
                "An isolated valid destination was confused with an invalid one");
            d.RestoreIntentPassage();
            Until(d,30*Rate,()=>trace.Contains((actor,DestinationOccupied)),"Arrival at occupied far bank");
            Advance(d,2*Rate);
            Require(At(Actor(d,1,blocker),goal) && !At(Actor(d,0,actor),goal) &&
                !trace.Contains((actor,RetryPlanned)) && !trace.Contains((actor,RetryFailed)) &&
                Actor(d,0,actor).Cargo==7 && d.View(0).Delivered==0,
                "The occupied endpoint triggered a search, displaced its owner or gave free delivery");
            March(d,1,blocker,(OriginX+22000,y));
            Until(d,4*Rate,()=>At(Actor(d,0,actor),goal),"Original loaded march after release");
            Require(Actor(d,0,actor).Cargo==7 && d.View(0).Delivered==0,"Cargo changed on a manual march");
            CapacityReplay(record,d);
            Console.WriteLine($"PASS one interrupted route, unchanged local route, occupied far bank and release at {d.Tick}");
        }

        // Each moving heavy starts at its legal gap from three stationary
        // workers. Only the player can clear the forward obstruction.
        private static void RouteQueue()
        {
            var d=CapacityGame(CapacityRules(("fog",0)),solo:false);
            using var record=Scenario.Record(d,30,10,seed:68231);
            CapacityStart(d);
            d.StageScaleDuel();
            var map=d.View(0).Layout;
            int gap=map.Scale.Gap(Hull.Heavy,Hull.Worker);
            var moves=new List<(int Heavy,int Front,int X,int Y)>();
            using (var deployment=new Scenario.Edit(d))
            for(int y=map.Bottom-6500;y>map.Top+6500 && moves.Count<8;y-=18000)
            for(int x=OriginX-map.Margin+6000;x<OriginX-26000 && moves.Count<8;x+=28000)
            {
                if (!RidgeConvoy.Clear(map,Hull.Heavy,x,y,x+10000,y) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x,y-gap) || !RidgeConvoy.Fits(map,Hull.Worker,x,y+gap)) continue;
                int Add(Hull kind,int dx,int dy)=>
                    d.StageScaleActor(0,kind,(x+dx,y+dy),hold:RidgeStanding.Armed(kind));
                moves.Add((Add(Hull.Heavy,0,0),Add(Hull.Worker,gap,0),x,y));
                Add(Hull.Worker,0,-gap);
                Add(Hull.Worker,0,gap);
            }
            Require(moves.Count==8,"Missing simultaneous legal approach slots");
            var retried=new List<(int Id,int Tick)>();
            var deferred=new HashSet<int>();
            d.RouteObserved+=(id,result)=>
            {
                if(result==RetryPlanned || result==RetryFailed) retried.Add((id,d.Tick));
                if(result==RetryDeferred) deferred.Add(id);
            };
            foreach(var m in moves) March(d,0,m.Heavy,(m.X+5400,m.Y));
            Advance(d,8);
            Require(deferred.Count>0 && retried.Select(r=>r.Id).Distinct().Count()==moves.Count &&
                retried.GroupBy(r=>r.Tick).All(g=>g.Count()<=2) &&
                moves.All(m=>At(Actor(d,0,m.Heavy),(m.X,m.Y)) && At(Actor(d,0,m.Front),(m.X+gap,m.Y))),
                $"Retry budget or voluntary obstruction changed at {d.Tick}: {retried.Count} tried, {deferred.Count} deferred");
            foreach(var m in moves) March(d,0,m.Front,(m.X+10000,m.Y));
            int speed=Math.Min(Actor(d,0,moves[0].Heavy).Speed,Actor(d,0,moves[0].Front).Speed);
            Until(d,2*Rate+Rate*5400/speed,()=>moves.All(m=>At(Actor(d,0,m.Heavy),(m.X+5400,m.Y))),"Freed heavy queue");
            CapacityReplay(record,d);
            Console.WriteLine($"PASS {deferred.Count} eligible deferrals, {retried.Count} attempts and {moves.Count} arrivals");
        }
    }
}
