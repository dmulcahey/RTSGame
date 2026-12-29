#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        public static void RidgeScaledBridgeChecks()
        {
            // These controls exercise independent sites on generated surveys.
            // Ordinary surveys need neither a fixed count nor any public span.
            for(int seat=0;seat<2;seat++)
            {
                var survey=BridgeSurvey(seat!=0);
                var ground=survey.ForDeployment();
                Require(survey.FieldCount+survey.PublicCount==survey.SpanCount && survey.DeckSiteCount==2*survey.SpanCount &&
                    !survey.FreePlacement && survey.BuiltMask==survey.PublicMask && ground.FreePlacement,
                    "Survey lost crossing identity or disclosed unbuilt steel");
                int id=MeasuredSkew(ground);
                ServiceDetours(survey);
                ScaledBridgeGround(survey,id,seat);
                ReliefRiverGround(survey,id,seat);
                InletArmTravel(seat!=0);
                ScaledBridgeWork(BridgeSurvey(true),seat);
                ScaledSpecialistBridge(survey,seat);
                if(seat==0) ScaledIndependentOrders(survey);
                else DividedRoute(survey);
            }
            var straight=RidgeMap.Generate(68231,true);
            for(int seat=0;seat<2;seat++) ScaledBlockedApproach(straight,seat);
            Console.WriteLine("PASS surveyed bridge anchors, angled clearance, flush obstacles, specialists, both crews, escrow, packets, restoration, collapse and repair");
        }

        private static RidgeMap SeatedSpan(RidgeMap m,int i,bool cable=false) =>
            m.WithGround(m.OpenMask.With(i),i,m.SpanNearY(i),m.ClearedMask,cable,m.SpanFarY(i));

        // Independent end projection in signed mm. The dry turn is outside
        // the footprint and rounds outwards along X before projecting Y.
        private static (int X,int Y) TurnAt(RidgeMap m,int i,Hull body,int end,int extra=0)
        {
            var a=m.BridgeAnchor(i,0);
            var b=m.BridgeAnchor(i,1);
            double slope=(b.Y-a.Y)/(double)(b.X-a.X);
            int step=(int)Math.Ceiling((m.Scale.Wall(body)+Battlefield.CornerPad+extra)/Math.Sqrt(1+slope*slope));
            int x=end==0 ? a.X-step : b.X+step;
            return (x,(int)Math.Round(a.Y+(x-a.X)*slope));
        }

        private static int MeasuredSkew(RidgeMap m)
        {
            int chosen=FieldSlot(m,i=>
            {
                var s=m.Spans[i];
                if(s.TY==s.Y || !m.RiverWet(m.SpanX(i),m.SpanY(i)))return false;
                foreach(int end in new[]{0,1})
                {
                    var p=TurnAt(m,i,Hull.Shuttle,end);
                    var q=CrewStand(m,i,end);
                    if(!RidgeConvoy.Fits(m,Hull.Shuttle,p.X,p.Y) || !RidgeConvoy.Fits(m,Hull.Worker,q.X,q.Y))return false;
                }
                return true;
            });
            Require(chosen>=0,$"Missing skew work site on {m.Code}");
            return chosen;
        }

        // Two genuinely reachable cables. Enclose the launch ends with
        // traffic, leaving a single opening over wet ground on each tread.
        // There need be no global river division or assigned bank.
        private static void DividedRoute(RidgeMap survey)
        {
            var field=survey.ForDeployment();
            const Hull hull=Hull.Shuttle;
            int first=MeasuredSkew(field);
            var one=SeatedSpan(field.WithPassages(default),first,true);
            var start=TurnAt(one,first,hull,0);
            var exit=TurnAt(one,first,hull,1);
            int last=FieldSlot(one,i=>
            {
                if(i==first || !one.RiverWet(one.SpanX(i),one.SpanY(i)))return false;
                var near=TurnAt(one,i,hull,0);
                var far=TurnAt(one,i,hull,1);
                return near.Y-start.Y>Math.Abs(one.SpanY(first)-start.Y)+2*RidgeMap.ReliefPitch &&
                    one.TurnClear(hull,start.X,start.Y,near.X,near.Y) &&
                    one.TurnClear(hull,exit.X,exit.Y,far.X,far.Y);
            });
            Require(last>=0,$"Missing pair of independent approaches on {field.Code}");
            var map=SeatedSpan(one,last,true);
            var swapped=SeatedSpan(SeatedSpan(field.WithPassages(default),last,true),first,true);
            var mask=map.OpenMask;
            var finish=TurnAt(map,last,hull,0);
            var portals=map.ConvoyWalls(hull).Portals!;
            var other=swapped.ConvoyWalls(hull).Portals!;
            Require(!portals.Through && portals.Straight.Length==2 && portals.NarrowDirections==4 &&
                other.NarrowDirections==4,"Missing separate inline lanes");
            for(int i=0;i<portals.NarrowDirections;i++)
            {
                var a=portals.NarrowDirection(i);
                var b=other.NarrowDirection(i);
                Require(a.Span==b.Span && a.Feature==b.Feature && a.From.Turn==b.From.Turn &&
                    a.To.Turn==b.To.Turn && a.Check(map,hull)==RidgeMap.LandPassage.Clear &&
                    a.Check(swapped,hull)==RidgeMap.LandPassage.Invalid,
                    "An installation changed identity or a stale landing survived replacement");
            }
            foreach(int bad in new[]{-1,portals.NarrowDirections})
            {
                bool rejected=false;
                try { portals.NarrowDirection(bad); }
                catch(ArgumentOutOfRangeException) { rejected=true; }
                Require(rejected,"An invalid directed landing borrowed another deck");
            }
            var barriers=new List<(int L,int T,int R,int B)>();
            foreach(int i in new[]{first,last})
            {
                var turn=TurnAt(map,i,hull,0);
                int x=map.SpanX(i),y=map.SpanY(i);
                int l=turn.X-RidgeSite.Access,t=Math.Min(turn.Y,y)-RidgeSite.Access,b=Math.Max(turn.Y,y)+RidgeSite.Access;
                barriers.Add((l,t,l,b));
                barriers.Add((l,t,x,t));
                barriers.Add((l,b,x,b));
                barriers.Add((x,t,x,y-2));
                barriers.Add((x,y+2,x,b));
            }
            Require(map.TurnRoute(hull,start.X,start.Y,finish.X,finish.Y,barriers)==null,
                "A turn bypassed the traffic cordon");
            (int X,int Y)[] Detour(RidgeMap known,(int X,int Y) from,(int X,int Y) to)
            {
                var path=RidgeConvoy.Plan(known,hull,from.X,from.Y,to.X,to.Y,barriers);
                Require(path!=null,$"No cable detour for {known.Code} around the closure");
                var p=from;
                PassageSet crossed=default;
                foreach(var q in path!)
                {
                    Require(p!=q && RidgeConvoy.Clear(known,hull,p.X,p.Y,q.X,q.Y) &&
                        Battlefield.Clear(barriers.ToArray(),p.X,p.Y,q.X,q.Y),
                        "A cable detour turned through traffic or lost physical support");
                    foreach(int i in new[]{first,last})
                        if(CrossesDeck(known,i,p.X,p.Y,q.X,q.Y)) crossed=crossed.With(i);
                    p=q;
                }
                Require(crossed==mask && p==to,"The bypass missed a deck or destination");
                return path.ToArray();
            }
            var reference=Detour(map,start,finish);
            Detour(map,finish,start);
            Require(reference.SequenceEqual(Detour(swapped,start,finish)),
                "Installation order changed a physical route");
            foreach(int only in new[]{first,last})
            {
                var closed=map.WithPassages(PassageSet.Only(only));
                var a=TurnAt(closed,only,hull,0);
                var b=TurnAt(closed,only,hull,1);
                Require(RidgeConvoy.Plan(closed,hull,start.X,start.Y,finish.X,finish.Y,barriers)==null &&
                    RidgeConvoy.Plan(closed,hull,a.X,a.Y,b.X,b.Y,barriers) is { Count:1 } single &&
                    single.Peek()==b,"A single surviving cable completed two crossings or lost a valid straight order");
                Require(reference.SequenceEqual(Detour(closed.WithPassages(mask),start,finish)),
                    "A repaired route inherited the prior denial");
            }
            int cx=map.SpanX(first),cy=map.SpanY(first);
            barriers.Add((cx,cy-2,cx,cy+2));
            Require(RidgeConvoy.Plan(map,hull,start.X,start.Y,finish.X,finish.Y,barriers)==null,
                "The cable planner ignored traffic at the centre of the crossing");
            barriers.RemoveAt(barriers.Count-1);
            Require(reference.SequenceEqual(Detour(map,start,finish)),"Traffic contaminated the next route");
            int bearing=RidgeConvoy.Bearing(exit.X-start.X,exit.Y-start.Y);
            var resume=RidgeConvoy.Plan(map,hull,cx,cy,finish.X,finish.Y,barriers,bearing);
            Require(resume!=null && resume.Peek()==exit && resume.Last()==finish,
                "A partial crossing ignored its bearing or chose the stranded landing");
            var road=map.TurnRoute(hull,start.X,start.Y,finish.X,finish.Y,null);
            var ordinary=Duel.FieldRoute(start.X,start.Y,finish.X,finish.Y,map,hull);
            Require(ordinary is {Count:1} && ordinary.Peek()==finish && road!=null &&
                RidgeStanding.RouteLength(start.X,start.Y,ordinary)<=RidgeStanding.RouteLength(start.X,start.Y,road),
                "An ordinary order lost a shorter open road");
        }

        private static void ServiceDetours(RidgeMap survey)
        {
            var open=survey.ForDeployment();
            foreach(var hull in new[]{Hull.Worker,Hull.Ward,Hull.Sluice})
            {
                int controls=0;
                for(int i=0;i<open.PublicCount && controls<2;i++)
                {
                    var a=TurnAt(open,i,hull,0);
                    var b=TurnAt(open,i,hull,1);
                    var deck=open.Deck(i);
                    if(!RidgeConvoy.Fits(open,hull,a.X,a.Y) || !RidgeConvoy.Fits(open,hull,b.X,b.Y) ||
                        !RidgeConvoy.Clear(open,hull,a.X,a.Y,b.X,b.Y))continue;
                    var cut=open.WithPassages(open.OpenMask.Without(i));
                    Require(RidgeConvoy.Clear(open,hull,deck.X,deck.Y,deck.TX,deck.TY) &&
                        !RidgeConvoy.Clear(cut,hull,deck.X,deck.Y,deck.TX,deck.TY) &&
                        !RidgeConvoy.Clear(cut,hull,a.X,a.Y,b.X,b.Y) &&
                        RidgeConvoy.Fits(cut,hull,a.X,a.Y) && RidgeConvoy.Fits(cut,hull,b.X,b.Y),
                        $"Physical turn or breach {open.Code} {hull} bridge {i}");
                    int centre=open.SpanX(i),y=open.SpanY(i);
                    int bearing=RidgeConvoy.Bearing(b.X-a.X,b.Y-a.Y);
                    Require(!RidgeConvoy.Fits(cut,hull,centre,y,bearing) &&
                        open.TurnClear(hull,centre,y,centre,y)==(open.Scale.Wall(hull)*(Math.Abs(deck.Sin)+deck.Cos)<=deck.HalfWidth),
                        $"Turn or breach admitted the wrong body {hull} on {open.Code} {i} shut={RidgeConvoy.Fits(cut,hull,centre,y,bearing)} turn={open.TurnClear(hull,centre,y,centre,y)} wall={open.Scale.Wall(hull)}");
                    if(hull==Hull.Worker)
                        foreach(int sign in new[]{-1,1})
                        {
                            int x=centre+sign*open.GapHalf(i),z=(int)Math.Round(open.SpanYAt(i,x));
                            int next=x+sign,v=(int)Math.Round(open.SpanYAt(i,next));
                            Require(open.OnFailedSection(i,x,z) && !open.OnFailedSection(i,next,v) &&
                                !cut.TidalSupport(x,z,out _) && cut.TidalSupport(next,v,out _),
                                $"Breach removed a ramp or retained a false lip on {open.Code} span {i} sign {sign} gap={open.OnFailedSection(i,x,z)}/{open.OnFailedSection(i,next,v)} support={cut.TidalSupport(x,z,out _)}/{cut.TidalSupport(next,v,out _)}");
                        }
                    if(open.Scale.Wall(hull)>deck.HalfWidth)
                    {
                        var row=open.ConvoyWalls(hull).Portals!.Straight.ToArray().Single(p=>p.Id==i);
                        Require(row.WestX==a.X && row.EastX==b.X && Math.Round(row.West)==a.Y && Math.Round(row.East)==b.Y &&
                            !cut.ConvoyWalls(hull).Portals!.Straight.ToArray().Any(p=>p.Id==i),
                            "In-line turns did not follow the surveyed and breached landings");
                    }
                    var direct=RidgeConvoy.Plan(open,hull,a.X,a.Y,b.X,b.Y);
                    Require(direct is { Count:1 } && direct.Peek()==b,$"Lost aligned {hull} crossing {i}");
                    controls++;
                }
                Require(controls==2,$"Missing two commercial turns on {open.Code} for {hull}");
            }
        }

        // A fresh survey supplies the water. Probe its public geometry before
        // deployment, with deliberately invalid travel, sites and bridge shoes.
        // A route to the far side must use dry land without blocking vision.
        private static void InletArmTravel(bool compact)
        {
            // Both surveys have a dry loop around an isolated tongue,
            // as well as channels that cannot be tiptoed around locally.
            int seed=compact ? 7634 : 905595137;
            Require(RidgeMap.TryRollBoard(seed,compact,RidgeConfig.Standard.CoverCount,null,out var board)
                && !board.Tributaries.IsEmpty,"Missing fresh inlet for arm travel");
            var map=board.WithSites(Array.Empty<RidgeSite>());
            Require(!map.TidalWalls.IsEmpty && map.TidalWalls.SequenceEqual(board.TidalWalls) &&
                map.TidalWalls.SequenceEqual(map.Survey.TidalWalls),"Changed or missing public arm water");
            int span=FieldSlot(map);
            Require(span>=0,"No candidate for the inlet check");
            var site=map.Spans[span];
            var runs=map.BridgeRanges(span);
            int radius=map.Scale.Wall(Hull.Worker);
            var van=map.Scale.Site(Hull.Shuttle);
            bool bearing=false,landing=false;
            int reach=0,at=0,from=0,to=0;
            foreach(var w in map.TidalWalls)
            {
                int x=(w.L+w.R)/2,y=(w.T+w.B)/2;
                if(map.RiverWet(site.X,y) || map.RiverWet(site.TX,y))
                {
                    Require(!map.BridgeCoordinate(span,y,y) && !map.CanBridge(span,y) &&
                        !runs.Any(run=>run.Min<=y && y<=run.Max),"Proposed an unsupported ramp over an arm");
                    landing=true;
                }
                int offset=Math.Abs(x-OriginX);
                if(map.TidalSupport(x,y,out _) || !map.TributaryWet(x,y)) continue;
                if(!bearing)
                {
                    // Same parked centre. A lengthwise body clips the water,
                    // a broadside body clears it, a turn needs the full sweep.
                    for(int side=-1;side<=1;side+=2)
                    {
                        int edge=side<0 ? w.T : w.B;
                        for(int cy=edge+side*(van.HalfX+1);side*(cy-y)>0;cy-=side*(RidgeMap.ReliefPitch/4))
                        {
                            var longBody=new RidgeSite(-1,0,Hull.Shuttle,x,cy,0,scale:map.Scale);
                            var broad=new RidgeSite(-1,0,Hull.Shuttle,x,cy,RidgeHeading.QuarterTurn,scale:map.Scale);
                            if(longBody.Grade(map).Low>RidgeCoast.Water || broad.Grade(map).Low<=RidgeCoast.Water ||
                                !RidgeConvoy.Fits(map,Hull.Shuttle,x,cy,RidgeHeading.QuarterTurn)) continue;
                            Require(!RidgeConvoy.Fits(map,Hull.Shuttle,x,cy,0) &&
                                !RidgeConvoy.Fits(map,Hull.Shuttle,x,cy),"Lost the occupied width at an arm");
                            bearing=true;
                            break;
                        }
                        if(bearing) break;
                    }
                }
                if(reach!=0) continue;
                // A water wall is one raster row, not the entire inlet.
                // Extend across adjacent wet rows until both ends are dry.
                int a=w.T-2*radius,b=w.B+2*radius;
                const int pitch=RidgeMap.ReliefPitch;
                for(int n=0;n<16 && !RidgeConvoy.Fits(map,Hull.Worker,x,a);n++) a-=pitch;
                for(int n=0;n<16 && !RidgeConvoy.Fits(map,Hull.Worker,x,b);n++) b+=pitch;
                if(!map.Visible(x,a,x,b) || !RidgeConvoy.Fits(map,Hull.Worker,x,a) ||
                    !RidgeConvoy.Fits(map,Hull.Worker,x,b) || !map.TributaryWet(x,(a+b)/2)) continue;
                // Select a local tongue of water with a demonstrably dry
                // way around it. A detached island is a different case.
                bool flank=false;
                for(int n=1;n<=24 && !flank;n++)
                for(int sign=-1;sign<=1;sign+=2)
                {
                    int u=x+sign*n*RidgeMap.ReliefPitch/2;
                    flank|=RidgeConvoy.Clear(map,Hull.Worker,x,a,u,a) &&
                        RidgeConvoy.Clear(map,Hull.Worker,u,a,u,b) &&
                        RidgeConvoy.Clear(map,Hull.Worker,u,b,x,b);
                }
                if(!flank) continue;
                reach=offset; at=x; from=a; to=b;
            }
            Require(landing && bearing && reach>0 && map.TryBridgeSite(span,site.Y,out int dry,out int far) &&
                map.CanBridge(span,dry,far),$"{map.Code} arm controls landing={landing} bearing={bearing} reach={reach}");
            int middle=(from+to)/2;
            var lot=new RidgeSite(1,0,Hull.Tower,at,middle,RidgeHeading.QuarterTurn/2,map.Scale);
            Require(map.Blocked(at,middle) && !lot.Foundation(map).Supported && !map.Fits(lot) &&
                !map.Clear(at,from,at,to) && !map.OpenTravel(Hull.Worker,at,from,at,to) &&
                !RidgeConvoy.Clear(map,Hull.Worker,at,from,at,to) &&
                !RidgeConvoy.Clear(map,Hull.Shuttle,at,from,at,to,0),
                $"{map.Code} dry movement or foundation crossed arm at {at},{middle}");
            var route=RidgeConvoy.Plan(map,Hull.Worker,at,from,at,to);
            Require(route is {Count:>1},$"{map.Code} no dry flank around arm at {at},{middle}");
            var prev=(X:at,Y:from);
            foreach(var p in route!)
            {
                Require(map.Clear(prev.X,prev.Y,p.X,p.Y),"Detour cut through an arm");
                prev=p;
            }
            Require(prev==(at,to),"Detour did not reach the opposite bank");
            var layer=map.ConvoyWalls(Hull.Worker);
            if(layer.Forward!=null || map.GroundPassage(at,from,at,to,radius,radius,layer.Grade) &&
                layer.Boxes.Length>Battlefield.CornerRows.Limit)
                InletDetourReuse(map,layer,at,from,to,route!.Peek());
        }

        // The ordered forward fallback stays outside the dense matrix.
        // Compare a new goal with ordinary uncached A*, then obstruct a
        // previously selected corner. A moving blocker must rebuild turns.
        private static void InletDetourReuse(RidgeMap map,RidgeMap.ClearanceLayer layer,
            int x,int from,int to,(int X,int Y) bend)
        {
            var saved=layer.Forward;
            Require(saved!=null && map.WithPassages(default).ConvoyWalls(Hull.Worker).Forward==null &&
                map.ConvoyWalls(Hull.Shuttle).Forward==null,"A deck report or wider hull inherited arm turns");
            int uses=Battlefield.GraphUses;
            var back=RidgeConvoy.Plan(map,Hull.Worker,x,to,x,from);
            Require(Battlefield.GraphUses==uses+1,"A repeated arm detour rebuilt all static corners");
            // An unregistered clearance has no installed portals or
            // cached forward search. Supply the terrain clearance too,
            // otherwise a valid cliff detour has no independent witness.
            var cold=new RidgeMap.ClearanceLayer(map,layer.Slot,layer.HalfX,layer.HalfY,layer.Boxes);
            var expected=Battlefield.Route(x,to,x,from,null,map,cold.Boxes,
                halfX:cold.HalfX,halfY:cold.HalfY,index:cold.Index,land:cold);
            Require(back!=null && expected!=null && back.SequenceEqual(expected),
                "Ordered arm detour depended on the previous goal");
            var parked=new System.Collections.Generic.List<(int,int,int,int)>{(bend.X,bend.Y,bend.X,bend.Y)};
            uses=Battlefield.GraphUses;
            var detour=RidgeConvoy.Plan(map,Hull.Worker,x,from,x,to,parked);
            Require(Battlefield.GraphUses==uses && layer.Forward==saved &&
                (detour==null || !detour.Contains(bend)),"Parked traffic reused or replaced static turns");
        }

        private static void ReliefRiverGround(RidgeMap survey,int id,int seat)
        {
            var ground=survey.ForDeployment();
            var d=ground.Spans[id];
            int sign=seat==0 ? -1 : 1;
            var band=ground.BridgeBand(id);
            int limit=sign<0 ? band.Min-d.TY : band.Max-d.TY;
            int good=0,bad=limit+sign;
            // Locate an actual last legal ordinate, even when the interval
            // contains holes. The oracle needs adjacent valid/invalid points.
            while(Math.Abs(good-bad)>1)
            {
                int mid=good+(bad-good)/2;
                if(ground.CanBridge(id,d.Y,d.TY+mid))good=mid;
                else bad=mid;
            }
            Require(ground.CanBridge(id,d.Y,d.TY+good) && !ground.CanBridge(id,d.Y,d.TY+bad) &&
                !ground.BridgeCoordinate(id,band.Min-1,d.TY) && !ground.BridgeCoordinate(id,d.Y,band.Max+1),
                $"{survey.Code} admitted an unsupported field landing");
            var live=SeatedSpan(ground,id);
            var lost=live.WithPassages(ground.OpenMask);
            Require(!ground.Clear(d.X,d.Y,d.TX,d.TY) && live.Clear(d.X,d.Y,d.TX,d.TY) &&
                !lost.Clear(d.X,d.Y,d.TX,d.TY) && !ground.Open(id),
                $"{survey.Code} oblique travel or hidden span");
            foreach(bool across in new[]{false,true})
            {
                int offset=4*RidgeMap.ReliefPitch;
                var (x,y)=OpenStrip(ground,offset,Clearance,across);
                int dx=across ? offset : 0,dy=across ? 0 : offset;
                foreach(var chart in new[]{ground,live,lost})
                    Require(!chart.RiverWet(x,y) && chart.Clear(x-dx,y-dy,x+dx,y+dy),
                        $"{survey.Code} dry approach changed at {x},{y}");
            }
            foreach(var run in ground.BridgeRanges(id))
                foreach(int y in new[]{run.Min,run.Max})
                    Require(ground.CanBridge(id,y) && !ground.RiverWet(d.X,y) && !ground.RiverWet(d.TX,y) &&
                        !ground.DryTidalSweep(d.X,y,d.TX,y,0,0) || ground.CanBridge(id,y) &&
                            ground.CrossesWake(d.X,y,d.TX,y,0,0),$"Unsupported straight suggestion {id} at {y}");
            int moved=0;
            for(int y=ground.ShelfTop;y<=ground.Bottom;y+=RidgeMap.ReliefPitch/2)
            {
                int half=ground.SouthOutletHalf;
                if(y>=ground.MainY-RidgeMap.WakeEnd*1000)
                {
                    int edge=OriginX+sign*half;
                    Require(ground.RiverWet(edge,y)==(half>0 || ground.TributaryWet(edge,y)) &&
                        ground.RiverWet(edge+sign,y)==ground.TributaryWet(edge+sign,y),
                        $"{survey.Code} wet or displaced wake at {y}");
                }
                for(int dx=-RidgeMap.ReliefShoe;dx<=RidgeMap.ReliefShoe;dx+=1000)
                {
                    int x=OriginX+dx;
                    bool wet=survey.RiverWet(x,y);
                    if(ground.RiverWet(x,y)!=wet || live.RiverWet(x,y)!=wet || lost.RiverWet(x,y)!=wet)
                        Require(false,$"{survey.Code} private deck altered channel at {x},{y}");
                    if(wet && Math.Abs(dx)>half && !ground.TidalSupport(x,y,out _))
                    {
                        Require(ground.Blocked(x,y) && (!survey.SurveyedDrainage(y) ||
                            survey.TidalBank(x,y) && survey.InlandGrade(x,y)<=RidgeCoast.Water),
                            $"{survey.Code} feeder on open land {x},{y}");
                        moved++;
                    }
                }
            }
            Require(moved>0,$"{survey.Code} fixed-width proxy replaced the feeder");
        }

        private static void ScaledSpecialistBridge(RidgeMap survey,int seat)
        {
            var cfg=RiverSettings();
            var game=CrossingMatch(survey,cfg);
            var map=game.View(seat).Layout;
            bool cable=seat==0;
            var kind=cable ? Hull.Shuttle : Hull.Cradle;
            // Require a clear approach for the chassis as well as actual
            // room for its surveyor or the commissioning hall.
            int sign=cable ? -1 : 1;
            (int X,int Y) start=default,support=default;
            int id=FieldSlot(map,i=>
            {
                var s=map.Spans[i];
                if(Math.Abs(s.TY-s.Y)<=cfg.ScanRadius) return false;
                var p=CrewStand(map,i,seat,kind);
                var q=(X:p.X+sign*3*RidgeMap.ReliefPitch,Y:p.Y);
                if(!RidgeConvoy.Clear(map,kind,q.X,q.Y,p.X,p.Y) || !game.OpenProjectStand(kind,q.X,q.Y))return false;
                start=q;
                if(cable)
                {
                    support=CrewStand(map,i,1,Hull.Thimble);
                    return game.OpenProjectStand(Hull.Thimble,support.X,support.Y);
                }
                support=(q.X+map.Scale.Site(Hull.Hall).HalfX+map.Scale.Service(kind),q.Y);
                return map.Fits(new RidgeSite(0,seat,Hull.Hall,support.X,support.Y,0,map.Scale));
            });
            Require(id>=0,$"Missing specialist work and support clearance for {kind} on {map.Code}");
            int west=map.SpanNearY(id),east=map.SpanFarY(id);
            int rig=TerrainStand(game,map,seat,kind,start.X,start.Y);
            var order=RidgeBridgePermit.Place(map,rig,id,west,east);
            CheckPermit(game,seat,order,false);
            if(cable)
            {
                int marker=TerrainStand(game,map,seat,Hull.Thimble,support.X,support.Y);
                Order(game,seat,Maneuver.Operate,marker,(int)FieldOp.Survey);
                Until(game,300,()=>Actor(game,seat,marker).Detail.Deployed,"Missing Thimble survey");
                CheckPermit(game,seat,order,false);
                Order(game,seat,Maneuver.Found,0,(int)WorksAction.Commission);
                Advance(game,cfg.WorksSeat);
                var surveyReport=ShelterPacket(game,seat);
                Require(!RidgeActions.Surveyed(surveyReport,map.Spans[id].X,west) &&
                    !RidgeActions.Surveyed(surveyReport,map.Spans[id].TX,west) &&
                    RidgeActions.Surveyed(surveyReport,map.Spans[id].TX,east),"Wrong work face surveyed");
                CheckPermit(game,seat,RidgeBridgePermit.Place(map,rig,id,west,west),false);
            }
            else
            {
                int hall=game.CivicFixture(seat,Hull.Hall,support.X,support.Y);
                Order(game,seat,Maneuver.Operate,rig,(int)FieldOp.BridgeKit,hall);
                Advance(game,cfg.RepairTicks);
            }
            var before=ShelterPacket(game,seat);
            CheckPermit(game,seat,order,true);
            Until(game,600,()=>game.View(seat).Layout.Open(id),"Specialist missed its sloping work face");
            var after=ShelterPacket(game,seat);
            Require(after.Layout.SpanNearY(id)==west && after.Layout.SpanFarY(id)==east &&
                after.Layout.Cable(id)==cable && after.Stock==before.Stock-cfg.BridgePrice(before.Own,true),
                "Specialist bridge changed its alignment, rating or payment");
        }

        private static void ScaledBlockedApproach(RidgeMap survey,int seat)
        {
            var game=CrossingMatch(survey,RiverSettings());
            var map=game.View(seat).Layout;
            int sign=seat==0 ? -1 : 1;
            int half=map.Scale.Site(Hull.Tower).HalfX;
            int wallX=0,origin=0,service=0;
            bool Sealed(int i,int at)
            {
                int anchor=map.BridgeAnchor(i,seat).X;
                wallX=anchor+sign*half;
                service=anchor+sign*map.Scale.Service(Hull.Worker);
                origin=service+sign*2*half;
                var lot=new RidgeSite(-1,seat,Hull.Tower,wallX,at,0,map.Scale);
                return map.Fits(lot) && !map.MeetsLanding(i,at,at,lot) &&
                    RidgeConvoy.Clear(map,Hull.Worker,origin,at,service,at) &&
                    Enumerable.Range(0,RidgeBridgePermit.BridgeFaces).All(face=>
                    {
                        var p=RidgeBridgePermit.BridgeFace(map,i,seat,at,at,Hull.Worker,face);
                        return RidgeConvoy.Blocks(lot,Hull.Worker,p.X,p.Y);
                    });
            }
            var (id,y)=StraightLanding(map,Sealed);
            int wall=game.CivicFixture(seat,Hull.Tower,wallX,y);
            int worker=TerrainStand(game,map,seat,Hull.Worker,origin,y);
            var before=game.View(seat);
            Require(RidgeConvoy.Fits(before.Layout,Hull.Worker,origin,y) &&
                !RidgeConvoy.Fits(before.Layout,Hull.Worker,service,y) &&
                RidgeConvoy.Clear(map,Hull.Worker,origin,y,service,y),
                "Tower did not close an otherwise usable bridge work face");
            var order=RidgeBridgePermit.Place(map,worker,id,y,y);
            Require(RidgeBridgePermit.Allows(before,order) && game.Apply(seat,order),"A remote route vetoed a valid site");
            Advance(game,150);
            var held=game.View(seat);
            int cost=before.Config.BridgePrice(before.Own,true);
            Require(held.Passages[id].Builder==worker && held.Passages[id].Left==held.Passages[id].Total &&
                Actor(game,seat,worker).PaidAlloy==cost && Actor(game,seat,worker).RouteHeld &&
                held.Stock==before.Stock-cost && !held.Layout.Open(id),"The inaccessible bridge moved or lost payment");
            game.DamagePost(wall,0);
            Until(game,900,()=>game.View(seat).Layout.Open(id),"Reopened approach did not resume the same paid project");
            var result=game.View(seat);
            Require(result.Layout.SpanNearY(id)==y && result.Layout.SpanFarY(id)==y && result.Stock==held.Stock,
                "Resumed project moved or consumed another payment");
        }

        private static void ScaledIndependentOrders(RidgeMap survey)
        {
            var game=CrossingMatch(survey,RiverSettings());
            int[] slots=new int[2];
            for(int seat=0;seat<2;seat++)
            {
                var map=game.View(seat).Layout;
                int slot=FieldSlot(map,i=>
                {
                    var p=CrewStand(map,i,seat);
                    return (seat==0 || i!=slots[0] && Math.Abs(map.SpanY(i)-map.SpanY(slots[0]))>
                        2*game.Config.Sight(Hull.Worker)) && game.OpenProjectStand(Hull.Worker,p.X,p.Y);
                });
                Require(slot>=0,"Missing independent crew locations");
                slots[seat]=slot;
                var stand=CrewStand(map,slot,seat);
                int worker=TerrainStand(game,map,seat,Hull.Worker,stand.X,stand.Y);
                var order=RidgeBridgePermit.Place(map,worker,slot,map.SpanNearY(slot),map.SpanFarY(slot));
                Require(RidgeBridgePermit.Allows(game.View(seat),order) && game.Apply(seat,order),
                    "An unobserved private order affected the opposite seat");
            }
            Advance(game,120);
            for(int seat=0;seat<2;seat++)
            {
                var report=game.View(seat);
                int i=slots[seat];
                var p=report.Passages[i];
                Require(p.Built && p.Open && p.Y==survey.SpanNearY(i) && p.FarY==survey.SpanFarY(i) &&
                    !report.Passages[slots[1-seat]].Built && report.Stock==1000-report.Config.BridgePrice(report.Own,true),
                    "Independent sites collided, moved, leaked or charged twice");
            }
        }

        private static void ScaledBridgeGround(RidgeMap survey,int id,int seat)
        {
            var ground=survey.ForDeployment();
            var d=ground.Spans[id];
            int west=d.Y,east=d.TY;
            var plan=new DuelView { Seat=seat, Layout=ground, Config=RidgeConfig.Standard }
                .WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            var choices=Enumerable.Range(ground.PublicCount,ground.FieldCount)
                .Where(i=>ground.CanBridge(i,ground.SpanNearY(i),ground.SpanFarY(i))).ToArray();
            Require(choices.Length>=4,"Missing separate legal commitments");
            var booked=choices.Take(3).Aggregate(default(PassageSet),(mask,i)=>mask.With(i));
            int next=RidgeBridgePermit.NextSpan(plan,booked);
            Require(RidgeBridgePermit.Limit(ground,plan.Config)==Math.Min(plan.Config.OuterLimit,ground.FieldCount) &&
                ground.IsField(next) && !booked.Contains(next),"Standard retained a legacy permit count");
            plan.Config=RiverSettings();
            Require(RidgeBridgePermit.Limit(ground,plan.Config)==2 &&
                RidgeBridgePermit.NextSpan(plan,booked)==-1,"Explicit outer limit lost");
            Require(ground.CanBridge(id,west,east) && !ground.CanBridge(id,west,int.MaxValue) &&
                !ground.CanBridge(id,int.MinValue,east) && !ground.CanBridge(ground.SpanCount,west,east) &&
                !ground.CanBridge(-1,west,east),"Shore coverage or unsupported sloping ramp");
            var bridge=SeatedSpan(ground,id);
            var broken=bridge.WithPassages(ground.OpenMask);
            int cx=bridge.SpanX(id),cy=bridge.SpanY(id);
            var middle=new RidgeSite(-1,seat,Hull.Tower,cx,cy,100,100,0);
            Require(bridge.BridgeOverlap(middle) && !broken.BridgeOverlap(middle),
                "Collapsed field bridge still occupied open water");
            Require(cy==west+(east-west)/2 && bridge.SpanNearY(id)==west && bridge.SpanFarY(id)==east &&
                bridge.BridgeAnchor(id,0)==(d.X,west) && bridge.BridgeAnchor(id,1)==(d.TX,east) &&
                !broken.CanBridge(id,west,east+1) && broken.CanBridge(id,west,east) &&
                !ground.Open(id) && ground.BuiltMask==ground.PublicMask,
                "Rotated span lost either anchor, identity or permanent support");
            int heading=RidgeConvoy.Bearing(d.TX-d.X,east-west);
            bool Clip(RidgeMap.TidalSpan plate,int hx,int hy,int yaw)
            {
                double enter=0,leave=1;
                return plate.Clip(d.X,west,d.TX,east,hx,hy,ref enter,ref leave,heading:yaw) &&
                    enter<=.5 && leave>=.5;
            }
            var axis=bridge.Deck(id);
            Require(bridge.Clear(d.X,west,d.TX,east) && Clip(axis,2300,4000,heading) &&
                !Clip(axis,2300,4000,(heading+900)%3600) && !Clip(axis,axis.HalfWidth+1,axis.HalfWidth+1,heading) &&
                !broken.Clear(d.X,west,d.TX,east) && bridge.Route(d.X,west,d.TX,east)!=null,
                "Deck clipping admitted a sideways or oversized vehicle");
            var anchor=bridge.BridgeAnchor(id,seat);
            int sign=seat==0 ? -1 : 1;
            RidgeSite Thin(int angle) => new RidgeSite(73,seat,Hull.Tower,
                anchor.X+sign*(int)Math.Round(d.Cos*1000),anchor.Y+sign*(int)Math.Round(d.Sin*1000),2000,100,angle);
            var penetrating=Thin(d.Sin>0 ? 450 : 3150);
            var clear=Thin(d.Sin>0 ? 3150 : 450);
            Require(penetrating.HalfX==clear.HalfX && penetrating.HalfY==clear.HalfY &&
                bridge.BridgeOverlap(penetrating) && broken.BridgeOverlap(penetrating) &&
                !bridge.BridgeOverlap(clear) && !broken.BridgeOverlap(clear) &&
                !survey.WithSites(new[]{penetrating}).CanBridge(id,west,east) &&
                survey.WithSites(new[]{clear}).CanBridge(id,west,east),
                "The same broad box must permit only the clear oriented lot, including after collapse");
            var memory=survey.WithSites(new[]{penetrating});
            var report=new DuelView { Seat=1-seat,Layout=memory }.WithRoster(RidgeRoster.Pair(Side.Custodians,Side.FarShore,false));
            Require(memory.BridgeIssue(id,west,east,report).Length==0,"A stale address vetoed a remote order");
            report.Units=new[]{new Contact { Seat=seat,Id=penetrating.Id,Health=1,Kind=Hull.Tower }};
            Require(memory.BridgeIssue(id,west,east,report).Length!=0,"A disclosed obstruction was ignored");
            var single=bridge.WithPassages(PassageSet.Only(id));
            var narrow=SeatedSpan(ground.WithPassages(default),id,true);
            CheckBridgePortals(single,id,west,east,seat);
            int wide=RidgeMap.CableHalfWidth+1;
            bool refused=false;
            try { ground.WithPassages(ground.OpenMask.With(id)); } catch(ArgumentOutOfRangeException){refused=true;}
            Require(refused && Clip(axis,wide,wide,heading) && !Clip(narrow.Deck(id),wide,wide,heading) &&
                Clip(narrow.Deck(id),RidgeMap.CableHalfWidth-1,RidgeMap.CableHalfWidth-1,heading) &&
                !narrow.RiverCorners(wide,wide).Except(single.RiverCorners(wide,wide)).Any() &&
                single.RiverCorners(wide,wide).Except(narrow.RiverCorners(wide,wide)).Any() &&
                broken.WithPassages(bridge.OpenMask).RiverCorners().SequenceEqual(bridge.RiverCorners()),
                "A passage reused another report's rating, alignment or build state");
            var more=bridge;
            foreach(int i in choices.Where(i=>i!=id))
            {
                if(!more.CanBridge(i,more.SpanNearY(i),more.SpanFarY(i))) continue;
                more=SeatedSpan(more,i);
                if(RidgeBridgePermit.CountOuter(more,more.BuiltMask)==3)break;
            }
            Require(RidgeBridgePermit.CountOuter(more,more.BuiltMask)==3 && more.Open(id) &&
                more.SpanNearY(id)==west && more.SpanFarY(id)==east &&
                RidgeBridgePermit.CountOuter(bridge,bridge.BuiltMask)==1,"A second project replaced an unrelated footing");
            int[] ys=Enumerable.Range(0,ground.SpanCount).Select(ground.SpanNearY).ToArray();
            int[] far=Enumerable.Range(0,ground.SpanCount).Select(ground.SpanFarY).ToArray();
            ys[id]++;
            refused=false;
            try { bridge.WithWorks(bridge.OpenMask,ys,bridge.BuiltMask,0,default,far); }
            catch(ArgumentException) { refused=true; }
            Require(refused,"Packet moved an installed landing");
        }

        // Compiled rows can be reused for the same reported decks, but
        // never lend another seat a crossing or bypass its occupied turn.
        private static void DirectedCrossings(RidgeMap open,RidgeMap shut,RidgeMap repaired,
            int span,int west,int east,int seat)
        {
            const Hull body=Hull.Worker;
            var graph=open.ConvoyWalls(body).Portals!;
            var closed=shut.ConvoyWalls(body).Portals!;
            var rebuilt=repaired.ConvoyWalls(body).Portals!;
            var westFoot=open.BridgeAnchor(span,0);
            var eastFoot=open.BridgeAnchor(span,1);
            Require(open.TryRegion(westFoot.X,westFoot.Y,out var left) &&
                left.Valid &&
                !open.TryRegion(open.SpanX(span),open.SpanY(span),out _) &&
                !open.TryRegion(int.MinValue,0,out _) && !open.TryRegion(0,int.MaxValue,out _) &&
                graph.Outgoing(default).IsEmpty && closed.Outgoing(left).IsEmpty,
                "Channel, outside coordinate or closed report advertised a dry crossing");
            Require(shut.TryRegion(eastFoot.X,eastFoot.Y,out var right) &&
                right.Valid && graph.Outgoing(left).Length==(left.Equals(right) ? 2 : 1) &&
                graph.Outgoing(left).Length==graph.Outgoing(right).Length &&
                graph.Incoming(left).Length==graph.Outgoing(left).Length &&
                graph.Incoming(right).Length==graph.Outgoing(right).Length,
                "Seat-independent geography or directed crossing count changed");
            RidgeMap.CrossingLeg Leg(ReadOnlySpan<RidgeMap.CrossingLeg> rows,(int X,int Y) anchor) =>
                rows.ToArray().Single(r=>r.From.Anchor==anchor);
            var forward=Leg(graph.Outgoing(left),westFoot);
            var reverse=Leg(graph.Outgoing(right),eastFoot);
            Require(forward.Feature==(open.SurveyStamp,westFoot,eastFoot) &&
                reverse.Feature==forward.Feature && forward.Span==span && reverse.Span==span &&
                forward.From.Turn==reverse.To.Turn && forward.To.Turn==reverse.From.Turn &&
                Leg(graph.Incoming(left),eastFoot).From.Turn==reverse.From.Turn &&
                Leg(graph.Incoming(right),westFoot).From.Turn==forward.From.Turn &&
                forward.Check(shut,body)==RidgeMap.LandPassage.Invalid &&
                forward.Check(repaired,body)==RidgeMap.LandPassage.Invalid &&
                forward.Check(open,Hull.Ferry)==RidgeMap.LandPassage.Invalid &&
                Leg(rebuilt.Outgoing(left),westFoot).Feature==forward.Feature,
                "A stale, reversed or non-land crossing survived disclosure replacement");
            var p=TurnAt(open,span,body,0);
            var q=TurnAt(open,span,body,1);
            Require(forward.From.Turn==p && forward.To.Turn==q && forward.Turns &&
                RidgeConvoy.Fits(open,body,p.Item1,p.Item2) && RidgeConvoy.Fits(open,body,q.Item1,q.Item2) &&
                RidgeConvoy.Clear(open,body,p.Item1,p.Item2,q.Item1,q.Item2) &&
                forward.Check(open,body)==RidgeMap.LandPassage.Clear &&
                reverse.Check(open,body)==RidgeMap.LandPassage.Clear,
                "Directed turn or sweep disagreed with the installed oblique deck");
            var occupied=open.WithSites(new[]{new RidgeSite(97,seat,Hull.Tower,
                p.Item1,p.Item2,0,open.Scale)});
            Require(forward.Check(occupied,body)==RidgeMap.LandPassage.StartBlocked &&
                reverse.Check(occupied,body)==RidgeMap.LandPassage.ExitBlocked &&
                forward.Check(open,body)==RidgeMap.LandPassage.Clear,
                "An occupied turn contaminated the held map or an empty map hid the obstacle");
            // A slot is now a surveyed reach. Changing one reported
            // latitude must invalidate both old ports, including their turns.
            var baseMap=open.Survey.ForDeployment();
            int delta=new[]{1,-1,137,-137}.First(k=>baseMap.CanBridge(span,west+k,east+k));
            var moved=baseMap.WithGround(PassageSet.Only(span),span,west+delta,0,farY:east+delta);
            var changed=moved.ConvoyWalls(body).Portals!;
            Require(moved.TryRegion(westFoot.X,westFoot.Y+delta,out var shifted) &&
                Leg(changed.Outgoing(shifted),(westFoot.X,westFoot.Y+delta)).Feature!=forward.Feature &&
                forward.Check(moved,body)==RidgeMap.LandPassage.Invalid,"Shifted footings retained stale ports");
        }

        // A closed report may cut the unheaded search only. A narrow
        // bridge can still take a vehicle moving in line. Compare the
        // actual order of every turn against a fresh, uncached graph.
        private static void CheckBridgePortals(RidgeMap open,int id,int west,int east,int seat)
        {
            var shut=open.WithPassages(default);
            var reopened=shut.WithPassages(open.OpenMask);
            var cable=open.WithGround(open.OpenMask,id,west,0,cable:true,farY:east);
            var cleared=open.WithClearings(1UL<<RidgeFeature.Grove(0,0));
            DirectedCrossings(open,shut,reopened,id,west,east,seat);
            var lot=open.WithSites(new[]{new RidgeSite(97,seat,Hull.Tower,
                open.Spans[id].X-3*RidgeMap.BridgeHalfWidth,west,0,open.Scale)});
            for(int h=0;h<RidgeConfig.RoleCount;h++)
            {
                var kind=(Hull)h;
                if(!RidgeStats.Mobile(kind) || RidgeStats.Marine(kind)) continue;
                var saved=open.ConvoyWalls(kind).Portals!;
                Require(saved!=null && saved==cleared.ConvoyWalls(kind).Portals &&
                    saved==lot.ConvoyWalls(kind).Portals && saved!=shut.ConvoyWalls(kind).Portals &&
                    saved!=cable.ConvoyWalls(kind).Portals,"A placement edit rebuilt portals or an altered bridge reused them");
                int r=open.Scale.Wall(kind);
                foreach(var map in new[]{open,shut,cable,reopened})
                {
                    var p=map.ConvoyWalls(kind).Portals!;
                    Require(p.Matches(map,r,r) && !p.Matches(map,r+1,r) &&
                        p.Through==(map.Open(id) && map.LaneClearance(id)>=r) &&
                        p.Corners.SequenceEqual(map.RiverCorners(r,r).ToArray()) &&
                        p.Straight.Length==(map.Open(id) && map.LaneClearance(id)<r ? 1 : 0),
                        $"Wrong installed approaches for {kind}");
                }
            }

            const Hull van=Hull.Shuttle;
            var narrow=cable.ConvoyWalls(van).Portals!;
            var entry=TurnAt(open,id,van,seat);
            var exit=TurnAt(open,id,van,1-seat);
            var start=TurnAt(open,id,van,seat,2*RidgeMap.ReliefPitch);
            var goal=TurnAt(open,id,van,1-seat,2*RidgeMap.ReliefPitch);
            int x=start.X,tx=goal.X,y=start.Y+1200,ty=goal.Y+1200;
            var row=narrow.Straight[0];
            Require(!narrow.Through && narrow.Straight.Length==1 &&
                (row.WestX,(int)Math.Round(row.West))==TurnAt(open,id,van,0) &&
                (row.EastX,(int)Math.Round(row.East))==TurnAt(open,id,van,1) &&
                row.Id==id && row.Width==RidgeMap.CableHalfWidth &&
                !cable.TurnClear(van,x,y,tx,ty) &&
                RidgeConvoy.Plan(cable,van,x,y,tx,ty) is { } across &&
                across.SequenceEqual(new[]{entry,exit,(tx,ty)}),
                "In-line traversal lost an angled cable or the turning disc fitted through it");
            int offset=seat==0 ? 61 : -61;
            int mid=open.SpanX(id);
            int nearY=open.SpanY(id)+offset;
            double bias=nearY-open.SpanYAt(id,mid);
            int farY=(int)Math.Round(open.SpanYAt(id,exit.X)+bias);
            Require(RidgeConvoy.Plan(cable,van,mid,nearY,tx,ty) is { } resume &&
                resume.SequenceEqual(new[]{(exit.X,farY),(tx,ty)}),
                "A vehicle resuming on a slope lost its displacement before rounding");

            // Force a real turn for the worker as well. Its disc can cut
            // the shorter cable approach directly on the wider road.
            const Hull walker=Hull.Worker;
            y=start.Y+2*LaneHalfWidth; ty=goal.Y+2*LaneHalfWidth;
            var withdrawn=shut.ConvoyWalls(walker);
            var stale=withdrawn.Portals!;
            Require(!stale.Disconnected(shut,x,shut.ShelfTop-1,tx,ty) &&
                !stale.Disconnected(shut,x,y,tx,shut.Bottom+1),"A point outside the map claimed connectivity");
            try
            {
                foreach(var map in new[]{open,shut,reopened})
                {
                    int r=map.Scale.Wall(walker);
                    var layer=map.ConvoyWalls(walker);
                    Battlefield.ColdRoutes();
                    var exact=Battlefield.Route(x,y,tx,ty,null,map,layer.Boxes,halfX:r,halfY:r,index:layer.Index);
                    Require(Battlefield.DirectPortals==1 && Battlefield.PortalCount>0 &&
                        (map==shut || exact!=null),$"Exact bridge detour open={map!=shut} legs={exact?.Count} direct={Battlefield.DirectPortals} visits={Battlefield.PortalCount}");
                    Battlefield.ColdRoutes();
                    // Resolve the same complete corner graph on both sides.
                    // Ordinary TurnRoute can instead finish in the terrain pass.
                    var fast=Battlefield.Resolve(x,y,tx,ty,null,map,layer.Boxes,null,r,r,null,
                        layer.Index,null,null,null,layer,whole:true).AsStack();
                    // A bent mouth may touch the chart's centre line.
                    // Only a certified division may elide the closed-bank
                    // search. Otherwise the full search must prove failure.
                    bool divided=map==shut && layer.Portals!.Disconnected(map,x,y,tx,ty);
                    Require(Battlefield.DirectPortals==0 && (divided ?
                        fast==null && exact==null && Battlefield.CompiledPortals==0 && Battlefield.PortalCount==0 :
                        Battlefield.CompiledPortals==1 && (fast==null ? exact==null :
                        exact!=null && fast.SequenceEqual(exact))),
                        $"Portal parity open={map.Open(id)} divided={divided} direct={Battlefield.DirectPortals} compiled={Battlefield.CompiledPortals} visits={Battlefield.PortalCount} exact={exact?.Count} fast={fast?.Count} forward={layer.Forward!=null}");
                    if(map==shut) continue;
                    var play=map.TurnRoute(walker,x,y,tx,ty,null);
                    Require(play!=null && play.Last()==(tx,ty),"The ordinary terrain route lost a legal crossing");
                    var from=(X:x,Y:y);
                    foreach(var point in play!)
                    {
                        Require(RidgeConvoy.Clear(map,walker,from.X,from.Y,point.X,point.Y),
                            "A terrain shortcut bypassed the clearance of an ordinary turn");
                        from=point;
                    }
                    Battlefield.ColdRoutes();
                    var recovered=Battlefield.Route(x,y,tx,ty,null,map,layer.Boxes,halfX:r,halfY:r,
                        index:layer.Index,land:withdrawn);
                    Require(Battlefield.DirectPortals==1 && recovered!=null && recovered.SequenceEqual(exact!),
                        "A stale closed bridge stranded a legal order");
                }
            }
            finally { Battlefield.ColdRoutes(); }
        }

        private static void ScaledBridgeWork(RidgeMap survey,int seat)
        {
            var game=CrossingMatch(survey,RiverSettings());
            var before=game.View(seat);
            var map=before.Layout;
            int sign=seat==0 ? -1 : 1;
            int shift=seat==0 ? 137 : -137;
            // Find a real, short enough field crossing for a heavy to
            // shell the middle while standing on the surviving approach.
            int id=FieldSlot(map,i=>
            {
                var deck=map.Spans[i];
                if(deck.Y==deck.TY || !map.CanBridge(i,deck.Y+shift,deck.TY+shift)) return false;
                int step=map.GapHalf(i)+map.Scale.Wall(Hull.Heavy)+1;
                if(step/deck.Cos>=game.Config.Range(Hull.Heavy))return false;
                var built=map.WithGround(map.OpenMask.With(i),i,deck.Y+shift,0,farY:deck.TY+shift);
                var a=CrewStand(built,i,seat);
                var b=CrewStand(built,i,1-seat);
                var park=TurnAt(built,i,Hull.Heavy,seat,2*RidgeMap.ReliefPitch);
                return game.OpenProjectStand(Hull.Worker,a.X,a.Y) && game.OpenProjectStand(Hull.Heavy,park.X,park.Y) &&
                    RidgeConvoy.Clear(built,Hull.Worker,a.X,a.Y,b.X,b.Y);
            });
            Require(id>=0,$"No supported occupied skew crossing on {map.Code} for seat {seat}");
            int west=map.SpanNearY(id)+shift,east=map.SpanFarY(id)+shift;
            var face=RidgeBridgePermit.BridgeFace(map,id,seat,west,east,Hull.Worker,0);
            int worker=TerrainStand(game,map,seat,Hull.Worker,face.X,face.Y);
            int cost=before.Config.BridgePrice(before.Own,true);
            var order=RidgeBridgePermit.Place(map,worker,id,west,east);
            void Try(Directive action,bool expected) => CheckPermit(game,seat,action,expected);
            Try(new Directive(Maneuver.SiteBridge,worker,id,west,flags:OrderFlags.Exact,x2:int.MinValue,y2:east),false);
            Try(RidgeBridgePermit.Place(map,worker,id,west,int.MaxValue),false);
            Try(order,true);
            Try(order,true);
            Try(RidgeBridgePermit.Place(map,worker,id,west,east-1),false);
            var pending=ShelterPacket(game,seat).Passages[id];
            var hidden=ShelterPacket(game,1-seat).Passages[id];
            Require(pending.Builder==worker && pending.Y==west && pending.FarY==east &&
                game.View(seat).Stock==before.Stock-cost && hidden.Builder==0 && !hidden.Built &&
                hidden.Y==survey.SpanNearY(id) && hidden.FarY==survey.SpanFarY(id),
                "Duplicate payment, moved proposal or remote disclosure");
            Order(game,seat,Maneuver.Stop,worker);
            Require(game.View(seat).Stock==before.Stock,"Cancelled approach did not release exactly one reservation");
            Try(order,true);
            var escrow=game.CaptureCheckpoint();
            var fork=escrow.Restore();
            using var restored=Scenario.Record(fork);
            Require(fork.StagedSource && escrow.State.SequenceEqual(fork.SaveState()),"Paid bridge changed during restoration");
            Until(game,600,()=>game.View(seat).Layout.Open(id),"Crew did not open the requested sloping bridge");
            Advance(fork,game.Tick-fork.Tick);
            Require(fork.SaveState().SequenceEqual(game.SaveState()),"Paid bridge diverged after restoration");
            var open=ShelterPacket(game,seat);
            Require(open.Stock==before.Stock-cost && open.Layout.SpanNearY(id)==west &&
                open.Layout.SpanFarY(id)==east && open.Passages[id].Builder==0,"Completion changed payment or shore");
            var exit=CrewStand(open.Layout,id,1-seat);
            March(game,seat,worker,exit);
            Until(game,TravelTicks(game,seat,worker,exit)+600,()=>At(Actor(game,seat,worker),exit),
                "Actual worker did not cross the skew span");
            int cx=map.SpanX(id),gap=map.GapHalf(id);
            int exposedX=cx-sign*(gap-map.Scale.Wall(Hull.Worker));
            int exposedY=(int)Math.Round(open.Layout.SpanYAt(id,exposedX));
            int exposed=TerrainStand(game,open.Layout,seat,Hull.Worker,exposedX,exposedY);
            Require(Math.Abs(exposedY-open.Layout.SpanY(id))>LaneHalfWidth &&
                open.Layout.OnFailedSection(id,exposedX,exposedY),"Collapse witness outside the actual sloping deck");
            int sx=cx+sign*(gap+map.Scale.Wall(Hull.Heavy)+1);
            int sy=(int)Math.Round(open.Layout.SpanYAt(id,sx));
            int gun=TerrainStand(game,open.Layout,seat,Hull.Heavy,sx,sy);
            Try(new Directive(Maneuver.Breach,gun,id),true);
            Until(game,360,()=>!game.View(seat).Layout.Open(id),"Skew bridge did not collapse");
            Require(!game.View(seat).Units.Any(c=>c.Id==exposed) && Actor(game,seat,worker).Health>0,
                "Collapse missed a skewed lane occupant or removed an actor on dry land");
            var broken=ShelterPacket(game,seat);
            Require(broken.Passages[id].Built && !broken.Layout.Open(id) &&
                broken.Layout.SpanNearY(id)==west && broken.Layout.SpanFarY(id)==east,
                "Collapsed span lost its permanent footings in transit");
            Try(RidgeBridgePermit.Place(map,worker,id,west,east+1),false);
            Try(new Directive(Maneuver.Engineer,worker,id),true);
            Until(game,300,()=>Actor(game,seat,worker).Standby==Standby.Unsafe,"Crew built over the gun");
            Advance(game,120);
            Require(Actor(game,seat,worker).PaidAlloy==cost && !game.View(seat).Layout.Open(id) &&
                game.View(seat).Stock==before.Stock-cost*2,"Blocked work consumed or refunded its ticket");
            var clear=TurnAt(open.Layout,id,Hull.Heavy,seat,2*RidgeMap.ReliefPitch);
            March(game,seat,gun,clear);
            Until(game,TravelTicks(game,seat,gun,clear)+600,()=>game.View(seat).Layout.Open(id),"Opposite end repair failed");
            var repaired=ShelterPacket(game,seat);
            Require(repaired.Layout.SpanNearY(id)==west && repaired.Layout.SpanFarY(id)==east &&
                repaired.Stock==before.Stock-cost*2,"Repair changed original anchors or billed twice");
        }
    }
}
