#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A future anchor can be larger than the folded shop. Only
        // the occupied surveyed footprint can displace standing timber.
        private static bool FrontierAnchorage(RidgeMap field)
        {
            bool witnessed=false;
            var tested=new HashSet<(int Slot,int X,int Y)>();
            foreach(int pad in field.Homelands)
            {
                // The same physical worksite must fit either participant.
                for(int owner=0;owner<RidgeCapacity.PairedSeats;owner++)
                {
                    if(field.TryCampusForHome(pad,0,out var a))
                    {
                        var b=field.CampusForHome(pad,1);
                        var first=CampusReport.Proposed(owner,Side.FarShore,a.X,a.Y,true,scale:field.Scale);
                        var second=CampusReport.Proposed(owner,Side.FarShore,b.X,b.Y,true,scale:field.Scale);
                        var folded=CampusReport.Proposed(owner,Side.FarShore,b.X,b.Y,false,scale:field.Scale);
                        Require(!first.Overlaps(second) && field.Fits(folded) && field.TimberClear(folded),
                            $"Unusable physical anchors {field.Code} home {pad} at {a} and {b}");
                        Check(first,0);
                        witnessed|=Check(second,1);
                    }
                    if(field.TryCampusForHome(pad,2,out _))
                    {
                        Check(CampusReport.Landed(owner,field,pad),2);
                        Check(CampusReport.ServiceForHome(owner,field,pad),3);
                    }
                }
            }
            return witnessed;

            bool Check(RidgeSite support,int slot)
            {
                Require(field.Fits(support),$"Unusable footprint {field.Code} owner {support.Seat} {support.Id}");
                if(!tested.Add((slot,support.X,support.Y)) || field.TimberClear(support)) return false;
                RidgeSite Shift(int dx)=>new RidgeSite(support.Id,support.Seat,support.Kind,
                    support.X+dx,support.Y,support.LocalHalfX,support.LocalHalfY,scale:field.Scale);
                var wrong=Shift(1);
                if(field.TimberClear(wrong)) wrong=Shift(-1);
                Require(!field.TimberClear(wrong) && !field.Fits(wrong),
                    $"Moved footprint displaced standing timber {field.Code} support {support.Id}");
                var empty=Array.Empty<RidgeSite>();
                var occupied=field.WithSites(empty,new[]{support});
                var released=occupied.WithSites(empty);
                Require(occupied.TimberClear(support) && !released.TimberClear(support) &&
                    !field.TimberClear(support) && support.Foundation(occupied)==support.Foundation(field),
                    $"Footprint clearance leaked or changed terrain {field.Code} support {support.Id}");
                return true;
            }
        }

        // A deposit can sit on dry ground and still block another
        // deposit's loading row. Check the actual occupied map before a
        // whole-board traversal, independently of the siting search.
        private static void FrontierBerths(RidgeMap map)
        {
            for(int id=0;id<map.DrySites;id++)
            for(int slot=0;slot<SlotCount;slot++)
            {
                var p=map.PickupAt(id,slot);
                if(map.Blocked(p.X,p.Y) || !RidgeConvoy.Fits(map,Hull.Worker,p.X,p.Y))
                    throw new InvalidOperationException($"{map.Code} deposit {id} berth {slot} blocked at {p}");
            }
        }

        // Test both original series even where a founding crew is cut off.
        // A separate crew position on the far side earns no home-route credit.
        private static void FrontierClaims(RidgeMap map,bool reserve,bool compact)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,survey:map);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Claim readiness");
            game.Step();
            // The number of opening seams varies with terrain. The
            // regression is the two front alloys (615), or the last
            // satellite in each rare series (68231), independent of the
            // opening sites and of who may legally make the claim.
            var targets=Enumerable.Range(0,map.DrySites)
                .Where(id=>!map.CoastNode(id) && map.DepositClass(id).Type==(reserve?1:4))
                .GroupBy(map.ReserveBase).OrderBy(g=>g.Key).Select(g=>g.Last()).ToArray();
            Require(targets.Length>=game.SeatCount,$"{map.Code} omitted an expansion series");
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var worker=Own(game,seat,Hull.Worker);
                int node=targets[seat];
                var start=game.View(seat);
                Require(start.Layout.SameSurvey(map) && (uint)node<start.Layout.DrySites && !start.Layout.CoastNode(node) &&
                    start.Layout.Active(start.Config,node),$"{map.Code} missing claim site {node}");
                if(start.Remaining[node]<0)
                {
                    // Deliberately stage a second worker on an open berth.
                    // Only real sight may authorize the original claimant.
                    Require(!game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node)),
                        $"{map.Code} allowed an unsurveyed claim on {node}");
                    var eye=start.Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker && c.Id!=worker.Id);
                    var berth=game.ResourceFixtureMap.PickupAt(node,SlotCount/2);
                    game.StageReach(eye.Id,berth);
                    game.Step();
                    var seen=game.View(seat);
                    Require(seen.Observed(node) && seen.SurveyTick(node)==game.Tick && seen.Remaining[node]>0,
                        $"{map.Code} worker did not survey {node} at {berth}");
                    game.StageReach(eye.Id,(eye.X,eye.Y));
                    var known=game.View(seat);
                    Require(known.SurveyTick(node)==seen.SurveyTick(node) && known.Remaining[node]==seen.Remaining[node] &&
                        At(Actor(game,seat,worker.Id),(worker.X,worker.Y)),
                        $"{map.Code} lost dated survey {node} or moved claimant {worker.Id}");
                }
                var knownView=game.View(seat);
                var claimant=knownView.Units.Single(u=>u.Id==worker.Id);
                Require(RidgeStanding.WorkerGatherEligibility(knownView,claimant,node).Length==0,
                    $"{map.Code} seat {seat} not authorized after survey of {node}");
                // These separate components were checked on the occupied
                // terrain. The static proof must hold before staging a worker.
                bool detached=compact || seat==(reserve ? 1 : 0);
                if(detached)
                {
                    var field=knownView.Layout;
                    for(int slot=0;slot<SlotCount;slot++)
                    {
                        var face=field.PickupAt(node,slot);
                        var trip=RidgeConvoy.PlanLeg(null,field,Hull.Worker,worker.X,worker.Y,face.X,face.Y);
                        Require(trip.Resolution==Battlefield.RouteResolution.Unreachable,
                            $"{map.Code} {seat} unproved separation at {node}/{slot}");
                    }
                    // A disconnected expansion must not mask a blocked
                    // departure at these same occupied works.
                    Claim(HomeNode(knownView.HomePad));
                    var assigned=Actor(game,seat,worker.Id);
                    var prior=game.OrderedNorth(worker.Id);
                    Require(At(assigned,(worker.X,worker.Y)) && prior.Length>0 &&
                        (assigned.TargetX,assigned.TargetY)!=(worker.X,worker.Y),
                        $"{map.Code} did not dispatch worker {worker.Id} from its occupied start");
                    Require(!game.Apply(seat,new Directive(Maneuver.Gather,worker.Id,node)),
                        $"{map.Code} accepted unreachable claim {node}");
                    var after=Actor(game,seat,worker.Id);
                    Require(At(after,(worker.X,worker.Y)) && after.State==assigned.State &&
                        after.NodeId==assigned.NodeId && after.RouteHeld==assigned.RouteHeld &&
                        (after.TargetX,after.TargetY)==(assigned.TargetX,assigned.TargetY) &&
                        prior.SequenceEqual(game.OrderedNorth(worker.Id)),
                        $"{map.Code} refusal changed worker {worker.Id}");
                    var middle=field.PickupAt(node,SlotCount/2);
                    int r=field.Scale.Service(Hull.Worker);
                    // Use an actual, reachable dry stand beyond the loading row.
                    // It must leave the claimant a nonzero route in both directions.
                    var approach=(from depth in new[]{4,3,2}
                                  from offset in new[]{2,-2,1,-1,0}
                                  let at=(X:middle.X+offset*r,Y:middle.Y+depth*r)
                                  where game.OpenForStage(worker.Id,at.X,at.Y) &&
                                      RidgeConvoy.Clear(field,Hull.Worker,at.X,at.Y,middle.X,middle.Y) &&
                                      RidgeConvoy.Clear(field,Hull.Worker,middle.X,middle.Y,at.X,at.Y)
                                  select at).Take(1).ToArray();
                    Require(approach.Length!=0,$"{map.Code} no local approach at {node}");
                    game.StageReach(worker.Id,approach[0]);
                }
                Claim(node);

                void Claim(int target)
                {
                    Order(game,seat,Maneuver.Gather,worker.Id,target);
                    var issued=Actor(game,seat,worker.Id);
                    Require(issued.NodeId==target && issued.State==Work.Gather && !issued.RouteHeld,
                        $"{map.Code} lost claim {target} by worker {worker.Id}");
                    var view=game.View(seat);
                    var occupied=view.Layout;
                    // The seated district on compact 68231 severed a worker
                    // corridor. A bare survey hides that failure.
                    if(view.Own==Side.Custodians)
                    {
                        var hall=view.HomeWorks.Footprint(seat,view.Own);
                        var service=view.HomeWorks.Service(seat,map);
                        Require(occupied.Supports.Any(s=>s.SameOccupancy(hall)) &&
                            occupied.Supports.Any(s=>s.SameOccupancy(service)),
                            $"{map.Code} claim {target} missing occupied civic works");
                    }
                    var from=(issued.X,issued.Y);
                    var to=(issued.TargetX,issued.TargetY);
                    var path=game.OrderedNorth(worker.Id);
                    Require(Enumerable.Range(0,SlotCount).Any(slot=>occupied.PickupAt(target,slot)==to),
                        $"{map.Code} claim {target} did not target a berth at {to}");
                    SurveyTrip(occupied,from,to,path,$"{map.Code} claim {target}");
                    foreach(var p in path)
                    {
                        Require(RidgeConvoy.Clear(occupied,Hull.Worker,from.X,from.Y,p.X,p.Y) &&
                            RidgeConvoy.Clear(occupied,Hull.Worker,p.X,p.Y,from.X,from.Y),
                            $"{map.Code} claim {target} worker passage blocked between {from} and {p}");
                        from=p;
                    }
                }
            }
        }

        // Keep the four resource settings together. They compare against
        // the same initial ore allocation on one terrain and width.
        internal static void FrontierArea()
        {
            foreach(var probe in FrontierAreaBlocks()) probe();
        }

        internal static IEnumerable<Action> FrontierAreaBlocks()
        {
            yield return FrontierArea68231Wide;
            yield return FrontierArea68231Compact;
            yield return FrontierArea615Wide;
            yield return FrontierArea615Compact;
            yield return FrontierArea972Wide;
            yield return FrontierArea972Compact;
            yield return FrontierArea25619Wide;
            yield return FrontierArea25619Compact;
        }

        private static void FrontierArea68231Wide()=>CheckFrontierArea(68231,false);
        private static void FrontierArea68231Compact()=>CheckFrontierArea(68231,true);
        private static void FrontierArea615Wide()=>CheckFrontierArea(615,false);
        private static void FrontierArea615Compact()=>CheckFrontierArea(615,true);
        private static void FrontierArea972Wide()=>CheckFrontierArea(972,false);
        private static void FrontierArea972Compact()=>CheckFrontierArea(972,true);
        private static void FrontierArea25619Wide()=>CheckFrontierArea(25619,false);
        private static void FrontierArea25619Compact()=>CheckFrontierArea(25619,true);

        private const int AreaStep=RidgeMap.ReliefPitch/2;

        // Each query owns one occupied field and one source. Exhaust an
        // upper bound on possible worker centres at most once per exit.
        // A reachable grid cell alone never establishes a real route.
        private static Func<(int X,int Y),string?> LoadingBarrier(RidgeMap m,(int X,int Y) from)
        {
            var layer=m.ConvoyWalls(Hull.Worker);
            int support=layer.HalfX-AreaStep/2-1;
            int inner=layer.HalfX-(int)Math.Ceiling(Math.Sqrt(.5)*AreaStep)-1;
            Require(!RidgeConvoy.Large(Hull.Worker) && layer.HalfX==layer.HalfY && inner>0 &&
                layer.HalfX>AreaStep,"Census requires the installed worker clearance");
            int width=2*m.Margin/AreaStep,height=(m.Bottom-m.Top)/AreaStep;
            int X(int col)=>OriginX-m.Margin+AreaStep/2+AreaStep*col;
            int Y(int row)=>m.Top+AreaStep/2+AreaStep*row;
            bool[]? marks=null;
            int Cell((int X,int Y) p)
            {
                int col=(p.X-(OriginX-m.Margin))/AreaStep,row=(p.Y-m.Top)/AreaStep;
                Require((uint)col<width && (uint)row<height,$"{m.Code} clipped loading point");
                return row*width+col;
            }

            // A full-sized worker can only cross the common edge at
            // a point at which its complete sweep is supported. When a
            // coarse cell admits a possible route, prove exclusion on
            // smaller closed subintervals. The square and disc common
            // to every crossing at distance <= offset lose exactly that
            // radius. Keep any interval we cannot rule out.
            bool Shut(int x,int y,int dx,int dy,int offset)
            {
                int radius=layer.HalfX-offset;
                if(m.BlocksCentre(x,y,radius,radius,true)) return true;
                if(offset==1 || !m.BlocksCentre(x,y,layer.HalfX,layer.HalfX,true)) return false;
                // Divide the metre grid exactly on decimal boundaries.
                // Overlap the last pair if the interval is odd.
                int half=offset%5==0 ? offset/5 : (offset+1)/2;
                for(int k=half-offset;k<offset-half;k+=2*half)
                    if(!Shut(x+k*dx,y+k*dy,dx,dy,half)) return false;
                return Shut(x+(offset-half)*dx,y+(offset-half)*dy,dx,dy,half);
            }

            bool[] Possible()
            {
                var reached=new bool[checked(width*height)];
                var q=new Queue<int>();
                int root=Cell(from);
                q.Enqueue(root);
                reached[root]=true;
                while(q.Count>0)
                {
                    int cell=q.Dequeue(),c=cell%width,r=cell/width;
                    void Visit(int a,int b)
                    {
                        if((uint)a>=width || (uint)b>=height) return;
                        int index=b*width+a;
                        if(reached[index] || m.BlocksCentre(X(a),Y(b),support,inner,true) ||
                            Shut((X(a)+X(c))/2,(Y(b)+Y(r))/2,b-r,a-c,AreaStep/2)) return;
                        reached[index]=true;
                        q.Enqueue(index);
                    }
                    Visit(c-1,r); Visit(c+1,r); Visit(c,r-1); Visit(c,r+1);
                }
                return reached;
            }

            return to=>
            {
                if(layer.Portals?.Disconnected(m,from.X,from.Y,to.X,to.Y)==true) return "portals";
                marks??=Possible();
                if(!marks[Cell(to)]) return "cell barrier";
                return Battlefield.ClosedLoadingPocket(m,from,to) ? "local pocket" : null;
            };
        }

        private static void JoinedHomeControl(RidgeMap survey)
        {
            // Same wide survey as the separated control. Both starts must
            // really be assigned, and no direct sweep may join their exits.
            const int draw=3;
            var pair=RidgeDeployment.CreatePair(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false),
                survey,RidgeConfig.Standard,draw);
            var field=OccupiedPair(pair);
            var firstExit=pair.Home(0).Crew[1];
            var secondExit=pair.Home(1).Crew[1];
            Require(pair.AssignedDraw==draw && survey.PairedHomes(draw)==(pair[0].Pad,pair[1].Pad),
                "The joined exit control was redrawn");
            Trip(firstExit,secondExit);
            Trip(secondExit,firstExit);

            void Trip((int X,int Y) from,(int X,int Y) to)
            {
                string label=$"{field.Code} occupied exit {from} -> {to}";
                Require(!RidgeConvoy.Clear(field,Hull.Worker,from.X,from.Y,to.X,to.Y),
                    label+" lost its obstructed direct approach");
                var leg=RidgeConvoy.PlanLeg(null,field,Hull.Worker,from.X,from.Y,to.X,to.Y);
                var turns=leg.AsStack();
                Require(leg.Resolution==Battlefield.RouteResolution.Found && turns is { Count:>1 },
                    label+" lost its non-direct route: "+leg.Resolution);
                SurveyTrip(field,from,to,turns!,label);
                var last=from;
                foreach(var point in turns!)
                {
                    Require(RidgeConvoy.Clear(field,Hull.Worker,last.X,last.Y,point.X,point.Y),
                        label+$" blocked worker sweep {last} -> {point}");
                    last=point;
                }
                Require(last==to,label+" ended before its destination");
                string? barrier=LoadingBarrier(field,from)(to);
                Require(barrier==null,label+" wrongly separated by "+barrier);
            }
        }

        // Counting unblocked cells alone may include isolated pockets.
        // Use the real footprint and swept segments on occupied terrain.
        private static void CheckFrontierArea(int seed,bool compact)
        {
            var cfg=RidgeConfig.Standard;
            var unresolved=new List<string>();
            var basis=RidgeMap.Generate(seed,compact,expanded:false,rich:false);
            if(seed==68231 && !compact) Battlefield.CheckReceivingBasin(basis.WithSites(Array.Empty<RidgeSite>()));
            var stock=new int[2*RidgeMap.Banks];
            for(int i=0;i<4;i++)
            {
                var survey=i==0 ? basis : RidgeMap.Generate(seed,compact,expanded:i>=2,rich:(i&1)!=0);
                // Area, berth and order checks must consume the same
                // authorized deposits, including after occupied grading.
                survey=Scenario.Situation.Proposals(survey);
                var deployment=RidgeDeployment.CreatePair(RidgeRoster.Pair(Side.FarShore,Side.Custodians,false),
                    survey,cfg,0);
                var first=deployment.Home(0);
                var second=deployment.Home(1);
                var m=OccupiedPair(deployment);
                FrontierBerths(m);
                if(i==3 && (seed==ProjectSeed || seed==615)) FrontierClaims(survey,seed==615,compact);
                Require(m.Expanded==(i>=2) && m.Rich==((i&1)!=0) && m.SourceSeed==basis.SourceSeed,
                    "Resource settings changed the source seed or count");
                var occupiedNodes=new[]{HomeNode(deployment[0].Pad),HomeNode(deployment[1].Pad)};
                var active=Enumerable.Range(0,m.DrySites).Where(id=>m.Active(cfg,id)).ToArray();
                var otherStarters=active.Where(id=>m.Site(id).Type==0 && !occupiedNodes.Contains(id)).ToArray();
                var ids=active.Except(otherStarters).ToArray();
                foreach(int pad in new[]{deployment[0].Pad,deployment[1].Pad})
                    Require(ids.Contains(HomeNode(pad)) && m.Deposit(cfg,HomeNode(pad),deployment.Roster.Count)>0,
                        $"Missing occupied opening stock {survey.Code}, pad {pad}");
                // Reserve palettes determine grants, never which participant can work the deposit.
                for(int k=0;k<stock.Length;k++)
                {
                    var total=ids.Where(id=>m.DepositClass(id).Type!=0 && m.DepositClass(id).Bank==k/2 &&
                        IsRare(m.DepositClass(id).Type)==(k%2!=0))
                        .Sum(id=>survey.Deposit(cfg,id,RidgeCapacity.PairedSeats));
                    if(i==0) stock[k]=total;
                    Require(total==stock[k],"Resource split changed starting supply");
                }
                // Resolve narrow ground between relief samples. Each
                // link, including a diagonal, requires an actual sweep.
                const int step=AreaStep;
                long SquareMetres(int cells)=>(long)cells*step*step/1_000_000;
                int width=2*m.Margin/step, height=(m.Bottom-m.Top)/step;
                int X(int col)=>OriginX-m.Margin+step/2+step*col;
                int Y(int row)=>m.Top+step/2+step*row;
                var grid=new byte[width*height];
                const byte free=1, firstArea=2, secondArea=4, bothAreas=firstArea|secondArea;
                int open=0;
                for(int cell=0;cell<grid.Length;cell++)
                    if(RidgeConvoy.Fits(m,Hull.Worker,X(cell%width),Y(cell/width))) {grid[cell]=free;open++;}
                int Link((int X,int Y) p, byte state,Func<int,int,bool>? accept=null)
                {
                    int col=(p.X-X(0)+step/2)/step,row=(p.Y-Y(0)+step/2)/step;
                    for(int a=Math.Max(0,col-2);a<=Math.Min(width-1,col+2);a++)
                    for(int b=Math.Max(0,row-2);b<=Math.Min(height-1,row+2);b++)
                        if((grid[b*width+a]&state)!=0 && (accept==null || accept(a,b)) &&
                            RidgeConvoy.Clear(m,Hull.Worker,p.X,p.Y,X(a),Y(b)))return b*width+a;
                    return -1;
                }
                // A loading row must be approachable in the direction
                // of travel. Link also checks the return to that cell.
                bool Served((int X,int Y) point,byte area) => Link(point,area,
                    (a,b)=>RidgeConvoy.Clear(m,Hull.Worker,X(a),Y(b),point.X,point.Y))>=0;
                var start=first.Crew[1];
                var other=second.Crew[1];
                if(seed==68231 && compact && i==0)
                    Battlefield.CheckLoadingBasin(m,start,m.PickupAt(1,0));
                if(seed==615 && !compact && i==3)
                    Battlefield.CheckLoadingBasin(m,start,m.PickupAt(27,0));
                int firstCell=Link(start,free),secondCell=Link(other,free);
                Require(firstCell>=0 && secondCell>=0,$"{m.Code} occupied home outside the measured worker components");
                var q=new Queue<int>();
                long radius=cfg.Sight(Hull.Scout);
                void Flood(int source,byte area)
                {
                    if(source<0 || (grid[source]&area)==area) return;
                    q.Enqueue(source);grid[source]|=area;
                    while(q.Count>0)
                    {
                        int cell=q.Dequeue(),c=cell%width,r=cell/width,x=X(c),y=Y(r);
                        void Visit(int a,int b)
                        {
                            if((uint)a>=width || (uint)b>=height)return;
                            int j=b*width+a;
                            if((grid[j]&free)==0 || (grid[j]&area)==area ||
                                !RidgeConvoy.Clear(m,Hull.Worker,x,y,X(a),Y(b)))return;
                            grid[j]|=area;q.Enqueue(j);
                        }
                        Visit(c-1,r); Visit(c+1,r); Visit(c,r-1); Visit(c,r+1);
                        Visit(c-1,r-1); Visit(c+1,r-1); Visit(c-1,r+1); Visit(c+1,r+1);
                    }
                }
                var fromFirst=LoadingBarrier(m,start);
                var fromSecond=LoadingBarrier(m,other);
                Flood(firstCell,firstArea);
                // The area lattice misses narrow paths between samples.
                // For an unlinked exit or berth require a real worker
                // trip from a connected exit on this occupied field.
                // Only its checked endpoint may seed a further flood.
                int trips=0;
                bool Joined((int X,int Y) from,(int X,int Y) to,byte area,
                    out Battlefield.RouteResolution resolution,bool tryReverse=false)
                {
                    resolution=Battlefield.RouteResolution.Found;
                    if(Served(to,area)) return true;
                    var leg=RidgeConvoy.PlanLeg(null,m,Hull.Worker,from.X,from.Y,to.X,to.Y);
                    var turns=leg.AsStack();
                    resolution=leg.Resolution;
                    string label=$"{m.Code} {from} -> {to}";
                    if(turns==null && tryReverse)
                    {
                        // The area query asks whether the exits share a
                        // component. A reverse witness still has to pass
                        // every forward sweep from the original exit.
                        var back=RidgeConvoy.PlanLeg(null,m,Hull.Worker,to.X,to.Y,from.X,from.Y);
                        if(back.AsStack() is { } reverse)
                        {
                            SurveyTrip(m,to,from,reverse,label+" reverse");
                            var points=reverse.Take(reverse.Count-1).Prepend(to);
                            turns=new Stack<(int X,int Y)>(points);
                            resolution=Battlefield.RouteResolution.Found;
                        }
                        else if(back.Resolution==Battlefield.RouteResolution.Incomplete)
                            resolution=Battlefield.RouteResolution.Incomplete;
                    }
                    if(turns==null) return false;
                    SurveyTrip(m,from,to,turns,label);
                    var a=from;
                    foreach(var b in turns)
                    {
                        Require(!m.Blocked(b.X,b.Y) && RidgeConvoy.Clear(m,Hull.Worker,a.X,a.Y,b.X,b.Y),
                            $"Obstructed worker turn {label} {a} -> {b}");
                        a=b;
                    }
                    Flood(Link(to,free),area);
                    trips++;
                    return true;
                }
                bool shared=Joined(start,other,firstArea,out var homeLink,tryReverse:true);
                string? proof=null;
                if(shared)
                {
                    for(int cell=0;cell<grid.Length;cell++)
                        if((grid[cell]&firstArea)!=0) grid[cell]|=secondArea;
                    Flood(secondCell,bothAreas);
                }
                else
                {
                    proof=fromFirst(other);
                    if(proof==null)
                        unresolved.Add($"{m.Code} unresolved access between occupied exits ({homeLink})");
                    Flood(secondCell,secondArea);
                }
                if(seed==68231 && !compact && i==0)
                {
                    Require(!shared && homeLink==Battlefield.RouteResolution.Unreachable,
                        $"{m.Code} lost the two physically separate occupied home components");
                    JoinedHomeControl(survey);
                }
                if(i==0) Require(!RidgeConvoy.Fits(m,Hull.Worker,first.Site.X,first.Site.Y) &&
                    !Joined(start,(first.Site.X,first.Site.Y),firstArea,out var fit) &&
                    fit==Battlefield.RouteResolution.Unreachable,
                    $"{m.Code} failed to reject an occupied foundation");
                Require(Joined(first.Crew[first.Hauler],first.Pickup,shared ? bothAreas:firstArea,out _) &&
                    Joined(second.Crew[second.Hauler],second.Pickup,shared ? bothAreas:secondArea,out _),
                    $"{m.Code} an occupied home cannot reach its own loading face");
                var missed=new List<string>();
                int actualPickups=0,localPickups=0;
                foreach(int id in ids)
                {
                    var site=m.Site(id);
                    bool ReachFace(int slot,out string outcome,out bool disconnected)
                    {
                        var berth=m.PickupAt(id,slot);
                        if(Served(berth,bothAreas))
                        {
                            outcome=$"{slot}@{berth}:linked";
                            disconnected=false;
                            return true;
                        }
                        // A proved separation is independent of the turn search.
                        // Avoid burning both search budgets at every cut-off face.
                        if(fromFirst(berth) is {} aBlock && fromSecond(berth) is {} bBlock)
                        {
                            outcome=$"{slot}@{berth}:{aBlock}/{bBlock}";
                            disconnected=true;
                            return false;
                        }
                        if(Joined(start,berth,shared ? bothAreas:firstArea,out var a,tryReverse:true))
                        {
                            outcome=$"{slot}@{berth}:{a}/not needed";
                            disconnected=false;
                            return true;
                        }
                        bool reached=Joined(other,berth,shared ? bothAreas:secondArea,out var b,tryReverse:true);
                        outcome=$"{slot}@{berth}:{a}/{b}";
                        disconnected=false;
                        return reached;
                    }
                    if(ReachFace(0,out var faceZero,out bool zeroDisconnected))
                    {
                        actualPickups++;
                        continue;
                    }
                    var outcomes=new List<string>{faceZero};
                    int alternate=-1;
                    bool allDisconnected=zeroDisconnected;
                    for(int slot=1;slot<SlotCount;slot++)
                    {
                        // If a later face were reachable, this verified
                        // sweep would also reach the first. Do not repeat
                        // cold searches or promote an unfinished search.
                        var berth=m.PickupAt(id,slot);
                        if(zeroDisconnected && ClearBoth(berth,m.PickupAt(id,0)))
                        {
                            Require(!Served(berth,bothAreas),$"{m.Code} connected face contradicts closed row {id}/{slot}");
                            outcomes.Add($"{slot}@{berth}:joined to closed first face");
                            continue;
                        }
                        if(ReachFace(slot,out var outcome,out bool disconnected) && alternate<0) alternate=slot;
                        allDisconnected&=disconnected;
                        outcomes.Add(outcome);
                    }
                    string detail=$"{id} type={site.Type} at ({site.X},{site.Y}) coast={m.CoastNode(id)} " +
                        $"stock={Duel.InitialDeposit(m,cfg,id,deployment.Roster.Count)} faces={string.Join(" ",outcomes)}";
                    if(alternate>=0)
                    {
                        // An alternate proves deposit access, but the
                        // original first-face check remains a separate duty.
                        if(!zeroDisconnected) unresolved.Add($"{m.Code} served site {id} unresolved first face: {faceZero}");
                        actualPickups++;
                        Console.WriteLine($"AREA alternate berth {m.Code} face={alternate} {detail}");
                        continue;
                    }

                    // Expansions promise local extraction ground, not
                    // service from a particular occupied headquarters.
                    var middle=m.PickupAt(id,SlotCount/2);
                    bool publicHomeAccess=Enumerable.Range(0,SlotCount).Any(slot=>
                    {
                        var face=m.PickupAt(id,slot);
                        return m.MainlandAccess(deployment[0].Pad,face.X,face.Y) ||
                            m.MainlandAccess(deployment[1].Pad,face.X,face.Y);
                    });
                    bool ClearBoth((int X,int Y) a,(int X,int Y) b) =>
                        RidgeConvoy.Clear(m,Hull.Worker,a.X,a.Y,b.X,b.Y) && RidgeConvoy.Clear(m,Hull.Worker,b.X,b.Y,a.X,a.Y);
                    bool LocalApproach(int a,int b)
                    {
                        var stand=(X(a),Y(b));
                        if((grid[b*width+a]&bothAreas)!=0 || !ClearBoth(middle,stand)) return false;
                        bool Extends(int c,int d) => (uint)c<width && (uint)d<height && grid[d*width+c]==free &&
                            ClearBoth(stand,(X(c),Y(d)));
                        return Extends(a-1,b) || Extends(a+1,b) || Extends(a,b-1) || Extends(a,b+1);
                    }
                    bool localService=site.Type!=0 && m.ExtractionAccess(middle.X,middle.Y) &&
                        ClearBoth(m.PickupAt(id,0),m.PickupAt(id,SlotCount-1)) && Link(middle,free,LocalApproach)>=0;
                    if(allDisconnected && !publicHomeAccess && localService)
                    {
                        localPickups++;
                        Console.WriteLine($"AREA local expansion only {m.Code}, no occupied route: {detail}");
                    }
                    else missed.Add($"{detail} alternate={alternate} localService={localService} publicHomeAccess={publicHomeAccess} " +
                        $"homeRoute={(allDisconnected ? "unreachable" : "unresolved")}");
                }
                int connected=0, north=0, close=0, firstCount=0, secondCount=0;
                for(int cell=0;cell<grid.Length;cell++)
                {
                    if((grid[cell]&bothAreas)==0) continue;
                    connected++;
                    if((grid[cell]&firstArea)!=0) firstCount++;
                    if((grid[cell]&secondArea)!=0) secondCount++;
                    int x=X(cell%width),y=Y(cell/width);
                    if(y<MinY) north++;
                    foreach(int id in ids)
                    {
                        var site=m.Site(id);
                        long dx=x-site.X,dy=y-site.Y;
                        if(dx*dx+dy*dy<=radius*radius) { close++; break; }
                    }
                }
                Console.WriteLine($"AREA seed={seed} compact={(compact?1:0)} profile={i} board={m.Code} base={basis.Code} total={SquareMetres(open)} connected={SquareMetres(connected)} north={SquareMetres(north)} nearby={SquareMetres(close)} radius={radius} sites={ids.Length} pickup={actualPickups} localOnly={localPickups} unresolved={missed.Count} trips={trips} stock={string.Join("/",stock)} first={SquareMetres(firstCount)} second={SquareMetres(secondCount)} homeLink={homeLink} proof={proof??(shared ? "sweeps" : "unresolved")} unselectedStarter={string.Join("/",otherStarters)} inactive={m.DrySites-active.Length}");
                if(seed==68231 && !compact && i==0)
                    Require(firstCount+secondCount==connected,$"{m.Code} separate home areas share a reachable cell");
                Require(actualPickups+localPickups+missed.Count==ids.Length,$"{m.Code} unaccounted loading face");
                foreach(string miss in missed)
                {
                    string failure=$"{m.Code} missing verified loading access: {miss}";
                    Console.Error.WriteLine(failure);
                    unresolved.Add(failure);
                }
            }
            Require(unresolved.Count==0,string.Join(Environment.NewLine,unresolved));
            Console.WriteLine($"PASS Frontier area {seed} compact={compact}, four resource settings, occupied exits and loading berths");
        }
    }
}
