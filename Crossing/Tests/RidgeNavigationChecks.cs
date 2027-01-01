#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using static Crossing.RidgeLayout;
using static Crossing.RidgeRouteSignal;

namespace Crossing
{
    // Choose genuine survey features for controls whose inputs require a
    // crossing. Ordinary map acceptance has no minimum number of bridges.
    internal static class SurveyedTrip
    {
        internal static (int X,int Y) Midpoint(RidgeMap map)
        {
            int id=Enumerable.Range(0,map.PublicCount).Where(map.Open)
                .OrderByDescending(i=>map.Spans[i].Length).First();
            return (map.SpanX(id),map.SpanY(id));
        }

        internal static IEnumerable<int> StraightLanes(RidgeMap map,Hull kind)
        {
            foreach(int id in Enumerable.Range(0,map.PublicCount).OrderBy(i=>map.Spans[i].Length))
            {
                if(!map.Open(id) || map.SpanNearY(id)!=map.SpanFarY(id)) continue;
                var a=map.Approach(id,0);
                var b=map.Approach(id,1);
                if(RidgeConvoy.Clear(map,kind,a.X,a.Y,b.X,b.Y) &&
                    RidgeConvoy.Clear(map,kind,b.X,b.Y,a.X,a.Y)) yield return id;
            }
        }

        internal static int Straight(RidgeMap map,Hull kind)
        {
            foreach(int id in StraightLanes(map,kind)) return id;
            throw new InvalidOperationException($"No straight two-way {kind} control on {map.Code}");
        }

        // Closing a bridge need not disconnect the whole map. Isolate the
        // failed section with real walls inside the deck width. The obstacle
        // forces a turn onto the centreline, with both turn points on steel.
        internal static (int Deck,int From,int Row,int To,(int,int,int,int)[] Walls)
            CornerLane(RidgeMap map,bool exerciseCache=false)
        {
            int id=Straight(map,Hull.Worker);
            int x=map.SpanX(id),y=map.SpanY(id),gap=map.GapHalf(id);
            int width=map.LaneClearance(id),offset=Math.Min(1000,width/2);
            int left=OriginX-map.Margin,right=OriginX+map.Margin;
            const int pad=Battlefield.CornerPad;
            int start=x-gap-offset,end=x+gap+offset,row=y+offset;
            // Each barrier contributes only the two centreline corners.
            // The other two lie beyond the corridor. Include the goal.
            int count=exerciseCache ? (Battlefield.SmallGraph+1)/2 : 1;
            var walls=Enumerable.Repeat((x-gap,y+pad,x+gap,y+width+pad),count)
                .Append((left,map.Top,right,y-width)).Append((left,y+width,right,map.Bottom))
                .ToArray();
            bool Clear(int a,int b,int c,int d) =>
                Battlefield.Clear(walls,a,b,c,d,survey:map,halfX:0,halfY:0);
            if(offset<=pad || Clear(start,row,end,row) ||
                !Clear(start,row,x-gap-pad,y) || !Clear(x-gap-pad,y,x+gap+pad,y) ||
                !Clear(x+gap+pad,y,end,row))
                throw new InvalidOperationException($"Missing open bent lane over deck {id} on {map.Code}");
            return (id,start,row,end,walls);
        }

        internal static bool TryDetour(RidgeMap map,out int entry,out int backup)
        {
            foreach(int id in Enumerable.Range(0,map.PublicCount).OrderBy(i=>map.Spans[i].Length))
            {
                if(!map.Open(id) || map.SpanNearY(id)!=map.SpanFarY(id)) continue;
                var a=map.Approach(id,0);
                var b=map.Approach(id,1);
                var cut=map.WithPassages(map.OpenMask.Without(id));
                var outwards=RidgeConvoy.Plan(cut,Hull.Patrol,a.X,a.Y,b.X,b.Y);
                if(outwards==null) continue;
                var back=RidgeConvoy.Plan(cut,Hull.Patrol,b.X,b.Y,a.X,a.Y);
                if(back==null) continue;
                for(int j=0;j<map.PublicCount;j++)
                {
                    if(!cut.Open(j) || !Duel.CrossesDeck(cut,j,a.X,a.Y,outwards) ||
                        !Duel.CrossesDeck(cut,j,b.X,b.Y,back)) continue;
                    entry=id; backup=j; return true;
                }
            }
            entry=backup=-1;
            return false;
        }

        internal static (int X,int Y) ReachableExit(RidgeMap map,Hull kind,double x,double y)
        {
            var open=Enumerable.Range(0,map.PublicCount).Where(map.Open).OrderBy(i=>
                Math.Abs(x-map.SpanX(i))+Math.Abs(y-map.SpanY(i))).ToArray();
            int attempts=0,incomplete=0,reachable=0;
            // The worker portal may sit too close to a lip for another hull.
            // Also price its supported exit beyond that landing. A different
            // open deck can be the physical way to reach the same objective.
            foreach(int advance in new[]{0,map.Scale.Gap(kind,kind)})
            foreach(int i in open)
            foreach(int end in new[]{0,1})
            {
                var target=map.Approach(i,end);
                if(advance!=0)
                {
                    int tx=target.X+(end==0 ? -advance : advance);
                    target=(tx,(int)Math.Round(map.SpanYAt(i,tx)));
                    if(!RidgeConvoy.Fits(map,kind,target.X,target.Y)) continue;
                }
                var leg=RidgeConvoy.PlanLeg(null,map,kind,x,y,target.X,target.Y);
                attempts++;
                if(leg.Resolution==Battlefield.RouteResolution.Incomplete) incomplete++;
                var path=leg.AsStack();
                if(path==null) continue;
                reachable++;
                if(path.Count>1 && open.Any(deck=>Duel.CrossesDeck(map,deck,x,y,path))) return target;
            }
            throw new InvalidOperationException($"No {kind} crossing witness from {(x,y)} on {map.Code}: "+
                $"{open.Length} open, {reachable}/{attempts} reached, {incomplete} incomplete");
        }
    }

    public static partial class Battlefield
    {
        // The old corner graph is directed. Learning a denial on one
        // clearance must not hide an exit from a moved origin, a new goal,
        // or a graph with the same coordinates after a clearance change.
        internal static void CheckForwardCut()
        {
            var turns=new Turn[]{default,new Turn(10,0,-1),new Turn(20,0,-1),new Turn(30,0,-1)};
            var rows=new ForwardCorners(turns,30,1,1,1);
            bool Clear(double x,double y,double tx,double ty)=>
                x==0 && tx==10 || x==10 && tx==20 || x==40 && tx==10 ||
                x==20 && tx==41 || x==-1 && tx==30 || x==30 && tx==40;
            var seen=new Corner[turns.Length];
            seen[1].Settled=seen[2].Settled=1;
            rows.Exhausted(seen,0,0);
            Array.Clear(seen,0,seen.Length);
            if(!rows.Separated(0,0,40,0,Clear) || !rows.Separated(1,0,40,0,Clear) ||
                rows.Separated(-1,0,40,0,Clear) || rows.Separated(0,0,41,0,Clear) ||
                new ForwardCorners(turns,30,1,1,1).Separated(0,0,40,0,Clear))
                throw new InvalidOperationException("Directed corner cut crossed an opening or a clearance change");

            // Reorder old turns and add a chain of two new tangents.
            // The second may expose the goal or a route via the far side.
            var parked=new Turn[]{default,turns[3],new Turn(12,0,-1),turns[1],new Turn(15,0,-1),turns[2]};
            bool Blocked(int exit)
            {
                bool Live(double x,double y,double tx,double ty)=>Clear(x,y,tx,ty) ||
                    x==20 && tx==12 || x==12 && tx==15 || x==30 && tx==15 || x==15 && tx==exit;
                return rows.Separated(0,0,40,0,Live,parked);
            }
            if(!Blocked(10) || Blocked(30) || Blocked(40) || !rows.Separated(0,0,40,0,Clear))
                throw new InvalidOperationException("Traffic tangent changed a directed denial or hid an exit");
        }

        // An exact unsuccessful leg to a second crossing cannot deny a
        // nearby order, reversed travel, or a fresh obstacle snapshot.
        internal static void CheckApproachDenial()
        {
            var turns=new Turn[]{default,new Turn(10,0,-1)};
            var rows=new ForwardCorners(turns,10,1,1,1);
            rows.StopHere(.25,0,10,0,RouteResolution.Incomplete);
            if(rows.Stopped(.25,0,10,0)!=RouteResolution.Incomplete || rows.Stopped(.26,0,10,0)!=null || rows.Stopped(.25,1,10,0)!=null ||
                rows.Stopped(.25,0,10,1)!=null || rows.Stopped(.25,0,11,0)!=null || rows.Stopped(10,0,0,0)!=null ||
                rows.FailedApproach(.25,0,10,0)!=null || new ForwardCorners(turns,10,1,1,1).Stopped(.25,0,10,0)!=null)
                throw new InvalidOperationException("Repeated terrain refusal escaped the exact input.");
            for(int i=0;i<ForwardCorners.RecentStops;i++) rows.StopHere(i,0,i+1,0,RouteResolution.Unreachable);
            if(rows.Stopped(.25,0,10,0)!=null || rows.Stopped(0,0,1,0)!=RouteResolution.Unreachable)
                throw new InvalidOperationException("Wrong eviction order in the recent terrain refusals.");
            rows.RefusedApproach(.25,0,10,0,RouteResolution.Incomplete);
            rows.RefusedApproach(.25,0,20,0,RouteResolution.Unreachable);
            if(rows.FailedApproach(.25,0,20,0)!=RouteResolution.Unreachable || rows.FailedApproach(.25,0,20,1)!=null)
                throw new InvalidOperationException("Paired bridge ends confused.");
            var second=rows.BridgeSearch;
            second.SaveCut(true,new TrailCut(.25,0,0,0,10,0,1024));
            if(rows.TraceCut(true)!=null || rows.BridgeSearch.TraceCut(true)==null ||
                rows.BridgeSearch.TraceCut(false)!=null || new ForwardCorners(turns,10,1,1,1).BridgeSearch.TraceCut(true)!=null)
                throw new InvalidOperationException("Approach lattice escaped its own direction or clearance.");
            if(rows.FailedApproach(.25,0,10,0)!=RouteResolution.Incomplete || rows.FailedApproach(.5,0,10,0)!=null ||
                rows.FailedApproach(.25,1,10,0)!=null || rows.FailedApproach(.25,0,10,1)!=null ||
                rows.FailedApproach(.25,0,11,0)!=null || rows.FailedApproach(10,0,0,0)!=null ||
                new ForwardCorners(turns,10,1,1,1).FailedApproach(.25,0,10,0)!=null)
                throw new InvalidOperationException("Leaked an alternate crossing refusal");
        }

        // Explicit directed edges are the oracle. The winding route is
        // legal, but the forward search can spend its slots on dead ends.
        internal static void CheckBoundedTrail(RidgeMap map)
        {
            const int step=RidgeMap.ReliefPitch;
            var start=(X:OriginX-8*step,Y:map.Top+8*step);
            var turn=(X:start.X-step,Y:start.Y);
            var bend=(X:turn.X,Y:turn.Y-step);
            var goal=(X:start.X,Y:bend.Y);
            var dead=(X:start.X+step,Y:start.Y);
            var extra=(X:dead.X,Y:dead.Y+step);
            var path=new Stack<(int X,int Y)>();
            bool shortExit=false,cut=false;
            bool Sweep(double x,double y,double tx,double ty)
            {
                var a=(x,y);
                var b=(tx,ty);
                return a==start && (b==turn || b==dead || b==extra) ||
                    a==turn && (shortExit ? b==goal : !cut && b==bend) ||
                    a==bend && b==goal;
            }
            (bool Found,bool Full) Search(int limit,bool reverse=false)
            {
                path.Clear();
                path.Push(goal);
                bool found=SeekTrail(map,start.X,start.Y,goal.X,goal.Y,Sweep,path,limit,reverse,out bool full);
                return (found,full);
            }
            if(Search(3)!=(false,true) || Search(3,reverse:true)!=(true,false) ||
                !path.SequenceEqual(new[]{turn,bend,goal}))
                throw new InvalidOperationException("A spent forward budget hid a valid directed winding route.");

            shortExit=true;
            if(!Search(3).Found || !path.SequenceEqual(new[]{turn,goal}))
                throw new InvalidOperationException("Filling scratch abandoned a reachable turn already on the heap.");

            shortExit=false;
            cut=true;
            if(Search(8)!=(false,false) || Search(8,reverse:true)!=(false,false))
                throw new InvalidOperationException("Changed clearance left a route through a removed edge.");

            var cache=new SharedDestination();
            cache.Reset(goal.X,goal.Y,default);
            cache.Remember(start.X,start.Y,Leg.Incomplete);
            if(!cache.Copy(start.X,start.Y,path,out var result) || result!=RouteResolution.Incomplete || path.Count!=0)
                throw new InvalidOperationException("A repeat query lost its incomplete outcome.");
            cache.Reset(goal.X,goal.Y,default);
            if(cache.Copy(start.X,start.Y,path,out _))
                throw new InvalidOperationException("An incomplete query survived replacement of its owning inputs.");
        }

        internal static void CheckJoinedFineTrail(RidgeMap map)
        {
            const int step=RidgeMap.ReliefPitch/2,limit=3;
            int left=OriginX-map.Margin+8*step,y=map.Top+8*step;
            int goal=left+4*step;
            var path=new Stack<(int X,int Y)>();
            var expected=Enumerable.Range(1,4).Select(i=>(left+i*step,y)).ToArray();
            bool blocked=false;
            bool Sweep(double x,double sy,double tx,double ty) => sy==y && ty==y &&
                x>=left && tx<=goal && tx==x+step && (!blocked || x!=left+2*step);
            (bool Found,bool Front,bool Back) Search(int start,int end,bool join)
            {
                path.Clear();
                path.Push((end,y));
                bool found=SeekFineTrail(map,start,y,end,y,Sweep,path,limit,join,out bool front,out bool back);
                return (found,front,back);
            }
            if(Search(left,goal,join:false)!=(false,true,true) || !Search(left,goal,join:true).Found ||
                !path.SequenceEqual(expected))
                throw new InvalidOperationException("The same bounded fine strips lost their shared directed turn.");
            if(Search(goal,left,join:true).Found)
                throw new InvalidOperationException("Joining a fine strip reversed a directed sweep.");
            blocked=true;
            if(Search(left,goal,join:true).Found || path.Count!=1)
                throw new InvalidOperationException("Joining a fine strip crossed a changed clearance.");
        }

        internal static void CheckCoarseTrailRoot(RidgeMap map)
        {
            const int step=2*RidgeMap.AccessPitch,limit=5;
            int start=OriginX-map.Margin+8*step,goal=start+4*step;
            int y=map.Top+8*step+step/2;
            var path=new Stack<(int X,int Y)>();
            bool blocked=false;
            bool Sweep(double x,double sy,double tx,double ty) => sy==y && ty==y &&
                x>=start && tx<=goal && tx==x+step && (!blocked || x!=start);
            bool Search(bool retry)
            {
                path.Clear();
                path.Push((goal,y));
                return SeekTrail(map,start,y,goal,y,Sweep,path,limit,false,out _,step,finalAttempt:retry);
            }
            var expected=Enumerable.Range(1,4).Select(i=>(start+i*step,y));
            if(Search(retry:false) || !Search(retry:true) || !path.SequenceEqual(expected))
                throw new InvalidOperationException("A coarse retry lost its clear first edge on another survey phase.");
            blocked=true;
            if(Search(retry:true) || path.Count!=1)
                throw new InvalidOperationException("A coarse retry bypassed a blocked first edge.");
        }

        internal static void CheckLatticeCut(RidgeMap map)
        {
            const int step=RidgeMap.AccessPitch, limit=CornerRows.Limit;
            int x=RidgeLayout.OriginX-2*SmallGraph*step;
            int y=map.Top+2*step*((map.Bottom-map.Top)/(4*step));
            // The inner square exceeds the short strip, but fits the long
            // one. The only link across its edge points into the pocket.
            bool Inside(double a,double b)=>Math.Max(Math.Abs(a-x),Math.Abs(b-y))<=18*step;
            foreach(bool reverse in new[]{false,true})
            {
                var path=new Stack<(int X,int Y)>();
                var turns=new ForwardCorners(new Turn[]{default},1,1,1,1);
                int calls=0;
                double start=x+1.25,goal=x+24*step;
                bool pinned=false,parked=false;
                bool Clear(double ax,double ay,double bx,double by)
                {
                    calls++;
                    if(pinned && (reverse ? bx : ax)==start) return false;
                    if(parked && Math.Min(ax,bx)<=x+16*step && Math.Max(ax,bx)>=x+16*step) return false;
                    return reverse ? !Inside(bx,by) || Inside(ax,ay) : !Inside(ax,ay) || Inside(bx,by);
                }
                (bool Found,bool Full) Search(double a,double b,bool shortStrip=false,bool traffic=false)
                {
                    calls=0; path.Clear();
                    bool ok=SeekTrail(map,reverse?b:a,y,reverse?a:b,y,Clear,path,
                        shortStrip ? limit+SmallGraph : 2*limit,reverse,out bool full,step,
                        finalAttempt:!shortStrip,paired:shortStrip,attempts:turns,traffic:traffic);
                    return (ok,full);
                }
                if(Search(start,goal,true)!=(false,true) || turns.TraceCut(reverse)!=null ||
                    Search(start,goal)!=(false,false) || turns.TraceCut(reverse)==null ||
                    turns.TraceCut(!reverse)!=null)
                    throw new InvalidOperationException("Incomplete lattice search certified a denial");
                int cold=calls;
                if(Search(start+step,goal+step)!=(false,false) || calls>=cold ||
                    Search(start,goal+step,true)!=(false,true) || calls>=cold ||
                    !Search(start,x+17*step).Found || !Search(x+20*step,goal).Found)
                    throw new InvalidOperationException("Survey cut lost an opening or the next strip");

                // A vehicle beside the origin makes the same paired
                // strip empty. A parked row cuts off a previously open
                // goal. Neither may contaminate the published search.
                var prior=turns.TraceCut(reverse);
                pinned=true;
                if(Search(start,goal,true,traffic:true)!=(false,false))
                    throw new InvalidOperationException("Traffic inherited static strip overflow");
                pinned=false; parked=true;
                if(Search(start+step,goal,traffic:true)!=(false,false) || calls>=cold ||
                    Search(start,x+17*step,traffic:true)!=(false,false) ||
                    !ReferenceEquals(prior,turns.TraceCut(reverse)))
                    throw new InvalidOperationException("Live lattice changed a directed survey proof");
                parked=false;
                if(!Search(start,x+17*step).Found)
                    throw new InvalidOperationException("Released traffic still closed a route");
            }
        }

        // Real survey, both axes, both directions. Every cross-section
        // rejection must also fail the independent complete clearance.
        internal static void CheckCrossSections(RidgeMap map)
        {
            var layer=map.ConvoyWalls(Hull.Patrol);
            if(layer.HalfX<CrossSections.Minimum) return;
            using var cuts=new CrossSections(map,layer);
            int refused=0,accepted=0;
            void Check(int x,int y,int tx,int ty)
            {
                bool blocked=cuts.Blocked(x,y,tx,ty);
                bool free=Clear(layer.Boxes,x,y,tx,ty,survey:map,halfX:layer.HalfX,
                    halfY:layer.HalfY,index:layer.Index);
                if(blocked && free) throw new InvalidOperationException("Cross section hid a legal leg");
                if(blocked) refused++;
                if(free) accepted++;
            }
            int tile=1<<RidgeTileRanges.Shift;
            for(int y=map.Top+tile;y<map.Bottom-tile;y+=4*tile)
            for(int x=RidgeLayout.OriginX-map.Margin+tile;x<RidgeLayout.OriginX+map.Margin-tile;x+=4*tile)
            {
                Check(x-tile,y,x+tile,y+tile/2);
                Check(x+tile,y+tile/2,x-tile,y);
                Check(x,y-tile,x-tile/2,y+tile);
                Check(x-tile/2,y+tile,x,y-tile);
            }
            if(refused==0 || accepted==0)
                throw new InvalidOperationException("Missing open or obstructed survey crossings");
        }

        internal static bool ClosedLoadingPocket(RidgeMap map,(int X,int Y) from,(int X,int Y) to) =>
            TerrainPocket(map,from.X,from.Y,to.X,to.Y,map.Scale.Wall(Hull.Worker));

        // Occupied loading row. Both ends fit but the selected worker
        // cannot get to the loading row across the relief saddle.
        internal static void CheckLoadingBasin(RidgeMap map,(int X,int Y) from,(int X,int Y) face)
        {
            var layer=map.ConvoyWalls(Hull.Worker);
            int half=layer.HalfX;
            if(!RidgeConvoy.Fits(map,Hull.Worker,from.X,from.Y) || !RidgeConvoy.Fits(map,Hull.Worker,face.X,face.Y) ||
                TerrainPocket(map,from.X,from.Y,face.X,face.Y,half,1) ||
                !TerrainPocket(map,from.X,from.Y,face.X,face.Y,half) ||
                RidgeConvoy.PlanLeg(null,map,Hull.Worker,from.X,from.Y,face.X,face.Y).Resolution!=RouteResolution.Unreachable)
                throw new InvalidOperationException("Missing occupied loading basin or exhausted search treated as proof");

            // An actual clear diagonal through the point shared by four
            // closed cells must survive the component proof in both directions.
            const int pitch=RidgeMap.ReliefPitch;
            int x0=from.X-(from.X-(OriginX-map.Margin))%pitch;
            int y0=from.Y-(from.Y-map.Top)%pitch;
            for(int y=y0;y<=y0+pitch;y+=pitch)
            for(int x=x0;x<=x0+pitch;x+=pitch)
            {
                if(!RidgeConvoy.Clear(map,Hull.Worker,x-.25,y-.25,x+1,y+1) ||
                   !RidgeConvoy.Clear(map,Hull.Worker,x+1,y+1,x-1,y-1)) continue;
                if(TerrainPocket(map,x-.25,y-.25,x+1,y+1,half) || TerrainPocket(map,x+1,y+1,x-1,y-1,half))
                    throw new InvalidOperationException("Closed a clear corner crossing");
                return;
            }
            throw new InvalidOperationException("Missing clear corner control");
        }

        internal static void CheckReceivingBasin(RidgeMap map)
        {
            const int x=1549868,y=-910906,tx=238919,ty=-719081;
            const int step=RidgeMap.ReliefPitch;
            int half=map.Scale.Wall(Hull.Worker);
            // Loading and the manual advisory both reach this basin's
            // southern boundary. Neither route exists. A short flood
            // still has to report an incomplete proof.
            if(!IsolatedWorkerApproach(map,(tx,ty),(x,y)) ||
                !IsolatedWorkerApproach(map,(tx,ty),(x,y),survey:true) ||
                TerrainPocket(map,tx,ty,x,y,Clearance,TrailSide,surveyBoundary:true))
                throw new InvalidOperationException("Wrong occupied receiver or advisory coverage");
            bool boundary=false;
            for(int col=OriginX-map.Margin+half;col+step<=OriginX+map.Margin-half;col+=step)
            {
                var from=(X:col,Y:map.Bottom);
                var to=(X:col+step,Y:map.Bottom);
                if(!map.Clear(from.X,from.Y,to.X,to.Y) || !map.Clear(to.X,to.Y,from.X,from.Y)) continue;
                if(TerrainPocket(map,from.X,from.Y,to.X,to.Y,Clearance,surveyBoundary:true) ||
                    TerrainPocket(map,to.X,to.Y,from.X,from.Y,Clearance,surveyBoundary:true))
                    throw new InvalidOperationException("Closed a legal public survey along the field edge");
                boundary=true;
                break;
            }
            if(!boundary) throw new InvalidOperationException("Missing public survey boundary sweep");
        }

        // The first field order on occupied 68231W, draw 165. Both ends
        // fit and share a dry district, but the worker's steep basin reaches
        // the south map edge. The old proof abandoned this command and ran
        // every remote approach on each face before returning NoLane.
        internal static void CheckBridgeBasin(RidgeMap map)
        {
            const int x=1549868,y=-910906,tx=238919,ty=-719081;
            const int step=RidgeMap.ReliefPitch;
            var layer=map.ConvoyWalls(Hull.Worker);
            int half=layer.HalfX;
            if(!RidgeConvoy.Fits(map,Hull.Worker,x,y) || !RidgeConvoy.Fits(map,Hull.Worker,tx,ty) ||
                layer.Portals==null || layer.Portals.Disconnected(map,x,y,tx,ty) ||
                TerrainPocket(map,x,y,tx,ty,step/2+1) || TerrainPocket(map,x,y,tx,ty,half,TrailSide) ||
                !TerrainPocket(map,x,y,tx,ty,half))
                throw new InvalidOperationException("Missing large closed worker basin or incomplete proof used");
            using(var sample=new ClearanceSample(layer,false))
                if(RidgeConvoy.PlanLeg(null,map,Hull.Worker,x,y,tx,ty).Resolution!=RouteResolution.Unreachable ||
                    sample.Selected!=2 || sample.Unindexed!=0)
                    throw new InvalidOperationException("Sealed bridge order reopened a remote approach search");

            // Use the real directed body sweeps, independent of the flood.
            // Keep the outer shelf and the final legal mm at the border.
            bool Both((int X,int Y) a,(int X,int Y) b)
            {
                if(!RidgeConvoy.Clear(map,Hull.Worker,a.X,a.Y,b.X,b.Y) ||
                   !RidgeConvoy.Clear(map,Hull.Worker,b.X,b.Y,a.X,a.Y)) return false;
                if(TerrainPocket(map,a.X,a.Y,b.X,b.Y,half) || TerrainPocket(map,b.X,b.Y,a.X,a.Y,half))
                    throw new InvalidOperationException($"Physical closure hid a clear sweep from {a} to {b}");
                return true;
            }

            // Occupied draw 165, clear survey, tick 114. Reconstruct
            // the disclosed ore face from the recorded first pickup,
            // not the survey's proposed deposit before match placement.
            const int handX=-1281264,handY=-639634,oreX=-769036,oreY=-255463,node=25;
            var source=map.Survey.Site(node);
            var face=map.Survey.PickupAt(node,0);
            var field=map.Survey.WithDeposits(new[]{(node,source.X+oreX-face.X,source.Y+oreY-face.Y)},false)
                .ForDeployment();
            var pickupLayer=field.ConvoyWalls(Hull.Worker);
            if(!RidgeConvoy.Fits(field,Hull.Worker,handX,handY))
                throw new InvalidOperationException("Worker start missing on disclosed survey");
            bool local=false;
            for(int i=0;i<SlotCount;i++)
            {
                var p=field.PickupAt(node,i);
                if(!RidgeConvoy.Fits(field,Hull.Worker,p.X,p.Y) ||
                    TerrainPocket(field,handX,handY,p.X,p.Y,half,TrailSide) ||
                    !TerrainPocket(field,p.X,p.Y,handX,handY,half,TrailSide) ||
                    !TerrainPocket(field,handX+.25,handY-.25,p.X,p.Y,half))
                    throw new InvalidOperationException($"Missing opposite-side pickup closure at {p}");
                if(i==0 || !RidgeConvoy.Clear(field,Hull.Worker,oreX+.25,oreY-.25,p.X,p.Y)) continue;
                if(TerrainPocket(field,oreX+.25,oreY-.25,p.X,p.Y,half))
                    throw new InvalidOperationException("Closed a clear local pickup lane");
                local=true;
            }
            if(!local) throw new InvalidOperationException("No local sweep between disclosed pickups");
            using(var sample=new ClearanceSample(pickupLayer,false))
                if(RidgeConvoy.Plan(field,Hull.Worker,handX,handY,oreX,oreY)!=null ||
                    sample.Selected!=2 || sample.Unindexed!=0)
                    throw new InvalidOperationException($"Isolated pickup reopened crossing search ({sample.Selected})");

            bool edge=false,shelf=false,steel=false;
            int row=map.Bottom-half;
            for(int col=OriginX-map.Margin+half;col+2*step<=OriginX+map.Margin-half;col+=step)
                if(Both((col,row),(col+2*step,row)))
                {
                    if(RidgeConvoy.Clear(map,Hull.Worker,col,row+1,col+2*step,row+1))
                        throw new InvalidOperationException("Crossed the last legal boundary millimetre");
                    edge=true;
                    break;
                }
            var grid=map.ReliefSurface;
            foreach(var shore in map.Coast.Shores)
            {
                var p=shore.At(shore.Length/2).Service;
                if(p.Y>=grid.Top && p.X>=grid.Left && p.X<=grid.Right) continue;
                if(!Both(p,(p.X+step,p.Y)) && !Both(p,(p.X-step,p.Y)) &&
                   !Both(p,(p.X,p.Y+step)) && !Both(p,(p.X,p.Y-step))) continue;
                shelf=true;
                break;
            }
            var breached=map.WithPassages(default);
            foreach(int id in map.OpenMask)
            {
                var a=map.Approach(id,0);
                var b=map.Approach(id,1);
                if(map.InlandGrade(map.SpanX(id),map.SpanY(id))>=RidgeCoast.Water ||
                   !Both(a,b)) continue;
                if(RidgeConvoy.Clear(breached,Hull.Worker,a.X,a.Y,b.X,b.Y) ||
                   RidgeConvoy.Clear(breached,Hull.Worker,b.X,b.Y,a.X,a.Y) || !Both(a,b))
                    throw new InvalidOperationException("Breach leaked between directed clearance reports");
                steel=true;
                break;
            }
            if(!edge || !shelf || !steel)
                throw new InvalidOperationException($"Missing directed bridge control edge={edge} shelf={shelf} steel={steel}");
            Console.WriteLine("PASS closed 68231W approach, legal border and shelf travel, raised and breached deck");
        }

        internal static void CheckBridgeTrafficOrder()
        {
            var parked=new List<(int L,int T,int R,int B)>{(10,10,20,20)};
            if(!TrafficAtStart(parked,8,12,100,100) ||
                TrafficAtStart(parked,100,100,8,12) ||
                TrafficAtStart(parked,0,0,30,30) ||
                TrafficAtStart(null,8,12,100,100))
                throw new InvalidOperationException("Bridge traffic ordering lost closer obstacles or stable ties");

            var map=RidgeMap.Reference;
            var portals=map.ConvoyWalls(Hull.Patrol).Portals ??
                throw new InvalidOperationException("Bridge order control needs real surveyed turning portals");
            (int X,int Y) entry=default,exit=default;
            bool found=false;
            foreach(var pair in portals.Forward)
            {
                if(!pair.Turns || !OffLattice(pair.From.Turn) || !OffLattice(pair.To.Turn)) continue;
                (entry,exit)=(pair.From.Turn,pair.To.Turn);
                found=true;
                break;
            }
            if(!found) throw new InvalidOperationException("Bridge order control needs a non-lattice surveyed pair");
            var start=(X:entry.X+7,Y:entry.Y+9);
            var goal=(X:exit.X+43,Y:exit.Y+17);

            // Admit exactly one directed split and no implicit lattice
            // shortcut. Independently check its two emitted turns and
            // ensure a blocked start never prices the valid far leg.
            foreach(bool open in new[]{false,true})
            foreach(bool approachFirst in new[]{false,true})
            {
                int arrival=0;
                bool Directed(double ax,double ay,double bx,double by)
                {
                    if((ax,ay)==start && (bx,by)==entry) return open;
                    if((ax,ay)==entry && (bx,by)==exit) return true;
                    if((ax,ay)!=exit || (bx,by)!=goal) return false;
                    arrival++;
                    return true;
                }
                var path=new Stack<(int X,int Y)>();
                path.Push(goal);
                if((Trail(map,start.X,start.Y,goal.X,goal.Y,Directed,path,portals,out _,
                    traffic:true,approachFirst:approachFirst)==RouteResolution.Found)!=open ||
                    (open ? !path.SequenceEqual(new[]{entry,exit,goal}) : path.Count!=1) ||
                    (arrival>0)!=(open || !approachFirst))
                    throw new InvalidOperationException("Bridge leg order changed the escape or evaluated a ruled-out exit");
            }

            // Each leg needs its own bend one step off the leg origin.
            // The two surveyed portals must still be joined explicitly.
            const int step=RidgeMap.ReliefPitch;
            var nearTurn=(X:start.X,Y:start.Y+step);
            var farTurn=(X:exit.X,Y:exit.Y+step);
            if(!map.Contains(nearTurn.X,nearTurn.Y) || !map.Contains(farTurn.X,farTurn.Y))
                throw new InvalidOperationException("Bridge assembly control needs room for both turns");

            foreach(bool approachFirst in new[]{false,true})
            {
                var path=new Stack<(int X,int Y)>();
                path.Push(goal);
                bool sawFarTurn=false;
                if(Route(false,true) || path.Count!=1 || path.Peek()!=goal || sawFarTurn==approachFirst)
                    throw new InvalidOperationException($"Denied bridge entry leaked turns or searched the wrong leg (approach first {approachFirst})");
                if(Route(true,false) || path.Count!=1 || path.Peek()!=goal)
                    throw new InvalidOperationException($"Denied bridge arrival leaked turns (approach first {approachFirst})");
                if(!Route(true,true) || !path.SequenceEqual(new[]{nearTurn,entry,exit,farTurn,goal}))
                    throw new InvalidOperationException($"Bridge traversal lost the exact order of turns (approach first {approachFirst})");

                Console.WriteLine($"PASS Directed bridge approachFirst={approachFirst} restored={path.Count} turns after entry and arrival denials");

                bool Route(bool entryOpen,bool arrivalOpen)
                {
                    bool Directed(double ax,double ay,double bx,double by)
                    {
                        var from=(ax,ay);
                        var to=(bx,by);
                        if(from==start) return to==nearTurn;
                        if(from==nearTurn) return to==entry && entryOpen;
                        if(from==entry) return to==exit;
                        if(from==exit && to==farTurn) { sawFarTurn=true; return true; }
                        return from==farTurn && to==goal && arrivalOpen;
                    }
                    return Trail(map,start.X,start.Y,goal.X,goal.Y,Directed,path,portals,out _,
                        traffic:true,approachFirst:approachFirst)==RouteResolution.Found;
                }
            }

            bool OffLattice((int X,int Y) p)
            {
                const int pitch=RidgeMap.ReliefPitch/2;
                return (p.X-(RidgeLayout.OriginX-map.Margin))%pitch!=0 || (p.Y-map.Top)%pitch!=0;
            }
        }

        internal static void CheckTrailWitness(RidgeMap map)
        {
            // Directed interior links, a fractional endpoint and the exact
            // terminal tile boundary. No inferred edge on a reversed route.
            int pitch=RidgeMap.ReliefPitch, gx=RidgeLayout.OriginX-92000, gy=map.MainY;
            double goal=gx+pitch*3+.25;
            bool Rejected(bool forward) =>
                ClosedTrailEnd(map,gx,gy,pitch,goal,gy,(x,y,bx,by)=>
                    y==gy && by==gy && (x==gx+3*pitch && bx==goal ||
                    x==gx+2*pitch && bx==gx+3*pitch ||
                    (forward ? x==gx+pitch && bx==gx+2*pitch : bx==gx+pitch && x==gx+2*pitch)));
            if(!Rejected(false) || Rejected(true) ||
                ClosedTrailEnd(map,gx,gy,pitch,goal,gy,(x,y,bx,by)=>true) ||
                ClosedTrailEnd(map,gx,gy,pitch,gx+pitch+(1<<RidgeTileRanges.Shift),gy,
                    (x,y,bx,by)=>x==gx+pitch && y==gy))
                throw new InvalidOperationException("Directed closure, budget or last-tile boundary");
        }

        // The ordinary survey lattice fills its budget at a closed
        // entrance. A legal double-length step may still cross the gap.
        internal static void CheckPairedTrail(RidgeMap map)
        {
            const int step=RidgeMap.AccessPitch,coarse=2*step;
            // The two grids share the survey bounds as their phase.
            int west=RidgeLayout.OriginX-map.Margin;
            int x=west+coarse*(map.Margin/coarse-SmallGraph);
            int y=map.Top+coarse*((map.Bottom-map.Top)/(2*coarse));
            int join=x+coarse,goal=join+coarse;
            if(!map.Contains(x,y) || !map.Contains(goal,y))
                throw new InvalidOperationException("Narrow approach control needs room for both sweeps");

            foreach(bool traffic in new[]{false,true})
            foreach(bool open in new[]{false,true})
            {
                bool Directed(double ax,double ay,double bx,double by)
                {
                    if(bx==goal && by==y) return open && ax==join && ay==y;
                    return bx!=join || by!=y || open && ax==x && ay==y;
                }
                var path=new Stack<(int X,int Y)>();
                if(SeekTrail(map,x,y,goal,y,Directed,path,CornerRows.Limit+SmallGraph,
                    false,out bool full,step,paired:true,traffic:traffic) || full!=open || path.Count!=0)
                    throw new InvalidOperationException(
                        $"Incorrect survey retry after narrow approach (open {open}, traffic {traffic}, full {full}, turns {path.Count})");
                if(open && (!SeekTrail(map,x,y,goal,y,Directed,path,CornerRows.Limit,
                    false,out _,coarse,finalAttempt:true) || path.Count!=1 || path.Peek()!=(join,y)))
                    throw new InvalidOperationException($"Lost a legal coarse approach (traffic {traffic})");
            }
        }

        [ThreadStatic] internal static int GraphUses;
        static partial void RestoredCorners() => ++GraphUses;
        [ThreadStatic] internal static Action<bool>? RoutingSample;
        static partial void RouteWork(bool reusedEdge)=>RoutingSample?.Invoke(reusedEdge);
        [ThreadStatic] internal static Action<bool,int>? PassSample;
        static partial void RoutePass(bool limited,int candidates)=>PassSample?.Invoke(limited,candidates);
    }

    public sealed partial class Duel
    {
        // Detached controls in an open strip on the real survey. The live
        // delivery regression also needs an existing build order to survive.
        internal void CheckDeliveryYield(int seat,int x,int y)
        {
            int gap=Scale.Gap(Hull.Worker,Hull.Worker);
            Unit Worker(int owner,int offset,int goal,Work state)
            {
                var c=new Unit(1+offset,owner,Hull.Worker,x+offset*gap,y,Side.FarShore)
                    { State=state,TargetX=x+goal*gap,TargetY=y,Stalled=Rate };
                c.SetPath(new Stack<(int,int)>(new[]{(c.TargetX,c.TargetY)}));
                return c;
            }
            var builder=Worker(seat,1,0,Work.Build);
            var carrier=Worker(seat,0,3,Work.Return);
            var foreign=Worker(1-seat,0,3,Work.Return);
            foreign.Cargo=1;
            if(YieldToDelivery(builder,foreign) || YieldToDelivery(builder,carrier))
                throw new InvalidOperationException("Used a foreign or empty order for right of way");
            carrier.Cargo=1;
            builder.Stalled--;
            if(YieldToDelivery(builder,carrier)) throw new InvalidOperationException("Yielded during ordinary passing");
            builder.Stalled++;
            carrier.RouteHeld=true;
            if(YieldToDelivery(builder,carrier)) throw new InvalidOperationException("Yielded to a suspended return");
            carrier.RouteHeld=false;
            if(builder.Path!.Count!=1 || !YieldToDelivery(builder,carrier) || builder.Path.Count!=2 ||
                builder.Path.Peek().X<carrier.TargetX+gap || builder.State!=Work.Build ||
                builder.TargetX!=x || builder.TargetY!=y || builder.X!=x+gap || builder.Y!=y ||
                carrier.Cargo!=1 || carrier.Path!.Count!=1)
                throw new InvalidOperationException("Worker yield changed an order, teleported or left no clearance");
            builder.Path.Pop();
            if(builder.Path.Peek()!=(x,y)) throw new InvalidOperationException("Lost the outbound clearance leg");
        }

        internal void StageConvoyAxis(int id,int dx,int dy)
        {
            using var edit=new Scenario.Edit(this);
            Find(id)!.SetFacing(dx,dy);
        }

        // Deliberate controls on a copy. Never read a different seat's
        // intentions or move a parked neighbour to free a turn.
        internal void CheckConvoyYield(int worker,int truck)
        {
            var u=Find(worker)!;
            var v=Find(truck)!;
            u.AvoidId=v.Id;
            v.AvoidId=u.Id;
            v.Stalled=Rate;
            if(!YieldToConvoy(u,v) || YieldToConvoy(v,u))
                throw new InvalidOperationException("Wrong right of way in a mutual convoy stall");
            var foreign=new Unit(v.Id,1-v.Seat,v.Kind,v.MapX,v.MapY,Side.FarShore);
            foreign.SetPath(new Stack<(int,int)>(new[]{(v.TargetX,v.TargetY)}));
            foreign.Stalled=v.Stalled;
            foreign.AvoidId=u.Id;
            if(YieldToConvoy(u,foreign)) throw new InvalidOperationException("Used another seat's stall");
            v.Stalled--;
            if(YieldToConvoy(u,v)) throw new InvalidOperationException("Yielded to a brief hold");
            v.Stalled=Rate;
            v.AvoidId=0;
            if(YieldToConvoy(u,v)) throw new InvalidOperationException("Unrelated traffic took priority");
            v.AvoidId=u.Id;
            u.AvoidId=0;
            if(YieldToConvoy(u,v)) throw new InvalidOperationException("One-way blockage took priority");
            u.AvoidId=v.Id;
            v.SetPath(null);
            if(YieldToConvoy(u,v)) throw new InvalidOperationException("Parked vehicle took priority");
        }

        // Staged on a disposable copy. Keep the actual march and release
        // below on the recorded game, with no edits to its traffic state.
        internal void CheckSharedLanding(int rear,int lead,int owner)
        {
            var u=Find(rear)!;
            var v=Find(lead)!;
            using var scratch=new DetourScratch(this);
            var boxes=scratch.Boxes;
            (bool Queue,bool Held) Landing()
            {
                boxes.Clear();
                return Parked(u,u.X,u.Y,null,boxes);
            }
            v.Stalled=Rate;
            if(Landing()!=(true,true)) throw new InvalidOperationException("Missed occupied shared landing");
            var occupant=Find(owner)!;
            int gap=Gap(u,occupant);
            occupant.State=Work.Move;
            occupant.TargetX=u.TargetX;
            occupant.TargetY=u.TargetY;
            occupant.SetPath(new Stack<(int,int)>(new[]{(u.TargetX,u.TargetY)}));
            occupant.Stalled=Rate;
            occupant.Y=u.TargetY+gap-1;
            if(!Landing().Held) throw new InvalidOperationException("A stalled guard inside the gap was ignored");
            occupant.Y=u.TargetY+gap;
            if(Landing().Held) throw new InvalidOperationException("A legal edge contact blocked the destination");
            occupant.Y=u.TargetY+gap-1;
            occupant.Stalled=0;
            if(Landing().Held) throw new InvalidOperationException("A passing guard locked the landing");
            occupant.Stalled=Rate;
            occupant.TargetY++;
            if(Landing().Held) throw new InvalidOperationException("An unrelated move locked the landing");
            var route=u.Path!;
            route.Push((u.MapX+1,u.MapY));
            if(!Landing().Queue) throw new InvalidOperationException("Short sidestep lost the column");
            route.Push((u.MapX+LocalReach+1,u.MapY));
            if(Landing().Queue) throw new InvalidOperationException("A remote corner lost its wider search");
            route.Pop();
            route.Pop();
            v.TargetX=u.MapX;
            if(Landing().Queue) throw new InvalidOperationException("Opposing directions shared the same queue");
            v.TargetX=u.TargetX;
            v.State=Work.Idle;
            v.SetPath(null);
            if(Landing().Queue) throw new InvalidOperationException("A parked guard suppressed the wider search");

            int delay=Rate+u.Id%11,prior=Tick,first=0,second=0;
            if(WiderSearch(-1,Tick,u.Id,u.Speed,0)) throw new InvalidOperationException("New arrival widened");
            // Miss exact retry ticks to exercise other actors using the budget.
            for(int i=0;i<500;i++)
            {
                int next=prior+delay+(i%3);
                if(WiderSearch(prior,next,u.Id,u.Speed,i))
                {
                    if(first==0) first=next;
                    else { second=next; break; }
                }
                prior=next;
            }
            if(first==0 || second-first<2*delay || !WiderSearch(Tick,second+delay,u.Id,u.Speed,Rate))
                throw new InvalidOperationException("Wider retries starved or repeated on each attempt");
        }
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
            Battlefield.CheckForwardCut();
            Battlefield.CheckApproachDenial();
            Battlefield.CheckJoinedFineTrail(RidgeMap.Reference);
            Battlefield.CheckCoarseTrailRoot(RidgeMap.Reference);
            Battlefield.CheckLatticeCut(RidgeMap.Reference);
            Battlefield.CheckCrossSections(RidgeMap.Reference);
            Battlefield.CheckTrailWitness(RidgeMap.Reference);
            Battlefield.CheckPairedTrail(RidgeMap.Reference);
            Battlefield.CheckBridgeTrafficOrder();
            ClosedBasin();
            LocalWallWords();
            WallQueries();
            RouteClearance();
            RouteWithdrawal();
            RouteQueue();
            SharedLanding();
            ConvoyStandoff();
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
            EnclosedDestination(false);
            EnclosedDestination(true);
        }

        private static void EnclosedDestination(bool crowded)
        {
            const int x=OriginX-92000;
            var map=RidgeMap.Reference.WithSites(Array.Empty<RidgeSite>());
            var divider=(x-3,-45,x+3,45);
            var distant=Enumerable.Range(1,crowded ? Battlefield.CornerRows.Limit/4+1 : 32).Select(i=>(x-400-i*40,300,x-390-i*40,310));
            var walls=distant.Prepend(divider).ToArray();
            var index=Battlefield.WallIndex.Build(walls);
            var parked=new List<(int,int,int,int)>
            {
                (x-80,-85,x+80,-80),(x-80,80,x+80,85),(x+75,-85,x+80,85),(x-80,-85,x-75,85)
            };
            // Two more stationary bodies add eight reachable turns
            // inside the sealed pocket. Keep its last wall removable.
            if(crowded)
                foreach(int dx in new[]{-47,47})
                    parked.Insert(0,(x+dx-2,15,x+dx+2,20));
            Stack<(int,int)>? Travel(int start) => Battlefield.Route(x+start,0,x+20,0,
                parked,map,walls,halfX:0,halfY:0,index:index);
            var expected=Battlefield.Route(x-20,0,x+20,0,null,map,new[]{divider},halfX:0,halfY:0);
            bool retry=false;
            int expanded=0;
            Battlefield.PassSample=(limited,_)=>retry=!limited;
            Battlefield.RoutingSample=hit=>{ if(retry && !hit) expanded++; };
            try
            {
                // No way in from the left. The larger graph must also avoid a world search.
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

        // Keep the paired renewal's real workers and inaccessible pickup.
        // Check that the closed basin remains inaccessible on the current survey.
        // Pin two legal paths independently of roster IDs and cache state.
        private static void ClosedBasin()
        {
            const int people=256;
            var game=RosterOpening(people,RidgeCapacity.PairedSeats,computers:false);
            CommitRoster(game);
            game.StageWatchRoster(people,false,RenewalOpeningTicks(game,2*RenewalWindow),maneuvers:true);
            var map=game.View(1).Layout;
            const int x=58342,y=-879100;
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
            const int tx=88342,ty=-749100;
            (int X,int Y)[] expected={ (86342,-767100),(86342,-763100),(90342,-757100),(tx,ty) };
            (int X,int Y)[] neighbour={ (86440,-767100),(86440,-763100),(90440,-757100),(tx,ty) };
            Require(RidgeConvoy.Fits(map,Hull.Worker,tx,ty) &&
                !Battlefield.CornerRows.WithinReach(x,y,tx,ty) &&
                !map.GroundPassage(x,y,tx,ty,layer.HalfX,layer.HalfY),
                "Expected a nonlocal route around unsupported ground");
            var blocked=new List<(int,int,int,int)>{(x-100,y-100,x+100,y+100)};
            Require(RidgeConvoy.Plan(game,map,Hull.Worker,x,y,tx,ty,blocked)==null,
                "Occupied start bypassed clearance");
            foreach(var terrain in new[]{map,map.WithPassages(PassageSet.Only(0))})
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
            Require(pair.Length==2 && (pair[0].X,pair[0].Y)==(x,y) &&
                (pair[1].X,pair[1].Y)==(56440,y),"Missing distinct Watch workers in the closed basin");
            // A matching route list cannot certify its own clearances. Check
            // each fixed leg, in order, with the actual worker's swept body.
            void Sweep(Contact worker,(int X,int Y)[] turns)
            {
                int sx=worker.X,sy=worker.Y;
                foreach(var turn in turns)
                {
                    Require(RidgeConvoy.Clear(map,worker.Kind,sx,sy,turn.X,turn.Y),
                        $"Blocked basin witness {sx}/{sy} to {turn} on {map.Code}");
                    (sx,sy)=turn;
                }
                Require((sx,sy)==(tx,ty),"Basin witness missed the ordered destination");
            }
            Sweep(pair[0],expected);
            Sweep(pair[1],neighbour);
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
            Require(game.DeliveredTurns(pair[0].Id).SequenceEqual(expected) &&
                game.DeliveredTurns(pair[1].Id).SequenceEqual(neighbour),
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
            // Keep the tiny boxes and the 2^55 mm ray on the same
            // eight-mm phase. The goal and all corner candidates need
            // support, even though the synthetic origin is off the map.
            int y=map.MainY;
            var tiny=new[] { (OriginX-8,y-3,OriginX-1,y+7), (OriginX+12,y-11,OriginX+31,y+7) };
            const double far=OriginX-(double)(1L<<55);
            Require(!map.Blocked(OriginX+4,y-19) && !map.Blocked(OriginX+100,y) &&
                Battlefield.Route(far,y,OriginX+100,y,null,map.WithPassages(default),tiny)==null,
                "The precision control needs a supported open deck and a blocked closed one");
            var distant=Battlefield.Route(far,y,OriginX+100,y,null,map,tiny);
            Require(distant!=null && distant.SequenceEqual(new[] { (OriginX+4,y-19),(OriginX+100,y) }),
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
            // The zero point is fixed by the value-type control. Use a
            // genuinely dry survey here instead of forcing steel at zero.
            var deck=PassageBoard(m=>m.RiverClear(-100,0,100,0,31,31) &&
                m.SupportsTravel(Hull.Worker,-100,0,100,0),"dry zero-point");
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
            Battlefield.CheckBridgeBasin(open);
            var lane=SurveyedTrip.CornerLane(open);
            var barrier=lane.Walls;
            Stack<(int,int)>? Across(RidgeMap ground)=>Battlefield.Route(
                lane.From,lane.Row,lane.To,lane.Row,null,ground,barrier,halfX:0,halfY:0);
            var first=Across(open);
            Require(first!=null && Duel.CrossesDeck(open,lane.Deck,lane.From,lane.Row,first) &&
                Across(open)?.SequenceEqual(first)==true &&
                Across(open.WithPassages(default))==null && Across(open)?.SequenceEqual(first)==true,
                "A blocked crossing reused another map's route");
            Console.WriteLine("PASS exact corner ties, traffic, clearance and immutable site replacements");
        }

        private static void RouteClearance()
        {
            int Skew(RidgeMap m)=>FieldSlot(m,i=>m.SpanNearY(i)!=m.SpanFarY(i));
            var ground=PassageBoard(m=>Skew(m)>=0 && Enumerable.Range(0,m.PublicCount).Any(i=>
                m.SpanNearY(i)==m.SpanFarY(i)),"straight and oblique withdrawal",true).ForDeployment();
            int field=Skew(ground),fixedId=SurveyedTrip.Straight(ground,Hull.Worker);
            var pair=ground.Spans[field];
            var paid=PassageSet.Only(field);
            var existing=PassageSet.Only(fixedId);
            var map=ground.WithGround(ground.OpenMask.Union(paid),field,pair.Y,0,farY:pair.TY);
            int worker=map.Scale.Wall(Hull.Worker);
            int heavy=map.Scale.Wall(Hull.Heavy);
            int row=map.SpanY(fixedId),end=map.SpanX(fixedId)-map.GapHalf(fixedId)-heavy;
            Require(worker<heavy && map.AffectedPassage(existing,heavy,end-1000,row,end,row) &&
                !map.AffectedPassage(existing,worker,end-1000,row,end,row) &&
                !map.AffectedPassage(existing,heavy,end-1000,row,end-1,row),
                "A withdrawal did not respect actual body clearance at the inclusive edge");
            int miss=(int)Math.Ceiling((map.FullHalfWidth(field)+2*heavy+1)/pair.Cos);
            Require(map.AffectedPassage(paid,heavy,pair.X,pair.Y,pair.TX,pair.TY) &&
                !map.AffectedPassage(existing,heavy,pair.X,pair.Y,pair.TX,pair.TY) &&
                !map.AffectedPassage(paid,heavy,pair.X,pair.Y+miss,pair.TX,pair.TY+miss),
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
            twin.CutPublicSpans();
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
            d.CutPublicSpans();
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

        // A loaded road can legally put a worker just beyond an oblique
        // bumper, inside the vehicle's turning circle. Keep the relative
        // millimetre offsets of that grazing encounter on generated ground.
        private static void ConvoyStandoff()
        {
            const int seat=1,dx=7800,dy=-900;
            var d=CapacityGame(CapacityRules(("fog",0)),solo:false);
            using var record=Scenario.Record(d,30,10,seed:68231);
            CapacityStart(d);
            d.StageScaleDuel();
            var map=d.View(seat).Layout;
            int gap=map.Scale.Gap(Hull.Thimble,Hull.Worker);
            int wall=map.Scale.Wall(Hull.Worker);
            var (x,y)=OpenStrip(map,3*gap,dx,anchor:map.Pad(d.View(seat).HomePad),accept:(a,b)=>
                map.OpenTravel(Hull.Thimble,a-gap,b-3*gap,a+dx,b+3*gap));
            Duel.RestoreState(d.SaveState()).CheckDeliveryYield(seat,x,y);
            var nose=RidgeConvoy.SweepBody(Hull.Thimble,x,y,x,y,RidgeConvoy.Bearing(dx,dy),map.Scale);
            var start=(X:x+2142,Y:y-231);
            Require(!nose.IntersectsPath(start.X,start.Y,start.X,start.Y,wall,wall,false) &&
                Battlefield.Length(start.X-x,start.Y-y)<gap,"Expected legal close contact ahead of the bumper");
            int truck=d.StageScaleActor(seat,Hull.Thimble,(x,y));
            int worker=d.StageScaleActor(seat,Hull.Worker,start);
            d.StageConvoyAxis(truck,dx,dy);
            var goal=(X:x+2133,Y:y+3678);
            void Move(int actor,int px,int py)=>Scenario.Order(d,seat,
                new Directive(Maneuver.March,actor,px,py,flags:OrderFlags.Direct|OrderFlags.Exact));
            Move(truck,x+dx,y+dy);
            Move(worker,goal.X,goal.Y);
            Duel.RestoreState(d.SaveState()).CheckConvoyYield(worker,truck);
            for(int i=0;i<Rate/2;i++) d.Step();
            Require(At(Actor(d,seat,truck),(x,y)) && !At(Actor(d,seat,worker),goal),
                "Oblique encounter did not exercise the initial traffic jam");
            int limit=5*Rate+Rate*3*gap/Math.Min(Actor(d,seat,truck).Speed,Actor(d,seat,worker).Speed);
            Until(d,limit,()=>At(Actor(d,seat,worker),goal) && Actor(d,seat,truck).X>x+gap,
                "A tangential worker stalled the crossing freight order");
            CapacityReplay(record,d);
            Console.WriteLine("PASS legal oblique service contact, worker escape, freight progress and replay");
        }

        // A bridge order can send several guards to one point. Keep
        // occupied goals pending and resume when both leaders move on.
        private static void SharedLanding()
        {
            var d=CapacityGame(CapacityRules(("fog",0)),solo:false);
            using var record=Scenario.Record(d,30,10,seed:68231);
            CapacityStart(d);
            d.StageScaleDuel();
            var map=d.View(0).Layout;
            int step=map.Scale.Gap(Hull.Patrol,Hull.Patrol)+100;
            for(int y=map.Bottom-step;y>map.Top+step;y-=3*step)
            for(int x=OriginX-map.Margin+step;x<OriginX-10*step;x+=5*step)
            {
                if(!RidgeConvoy.Clear(map,Hull.Patrol,x,y,x+8*step,y) ||
                    !RidgeConvoy.Clear(map,Hull.Patrol,x+3*step,y,x+3*step,y+step)) continue;
                int Place(int n)=>d.StageScaleActor(0,Hull.Patrol,(x+n*step,y),hold:true);
                int rear=Place(0),lead=Place(1),owner=Place(3);
                var goal=(X:x+3*step,Y:y);
                void Go(int id,int n)=>Scenario.Order(d,0,new Directive(Maneuver.March,id,x+n*step,y,
                    flags:OrderFlags.Direct|OrderFlags.Exact));
                Go(lead,3);
                Go(rear,3);
                Duel.RestoreState(d.SaveState()).CheckSharedLanding(rear,lead,owner);
                Go(owner,8);
                Go(lead,6);
                int speed=Actor(d,0,rear).Speed;
                Until(d,4*Rate+Rate*8*step/speed,()=>At(Actor(d,0,rear),goal),"Shared landing after release");
                CapacityReplay(record,d);
                Console.WriteLine("PASS occupied landing, clear boundary, short and distant corners, opposing traffic, delayed retries, release and replay");
                return;
            }
            throw new InvalidOperationException("Missing a clear column approach");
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
