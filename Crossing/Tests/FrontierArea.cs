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

        // Counting unblocked cells alone may include isolated pockets.
        // Use Core's real blocked points AND swept segments to count the
        // component connected to a home exit. This is a horizontal estimate.
        internal static void FrontierArea()
        {
            var cfg=RidgeConfig.Standard;
            foreach(int seed in new[]{68231,615,972,25619})
            foreach(bool compact in new[]{false,true})
            {
                var basis=RidgeMap.Generate(seed,compact,expanded:false,rich:false);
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
                    if(seed==68231 && compact && i==0)
                        Battlefield.CheckLoadingBasin(m,first.Crew[1],m.PickupAt(1,0));
                    if(seed==615 && !compact && i==3)
                        Battlefield.CheckLoadingBasin(m,first.Crew[1],m.PickupAt(27,0));
                    if(i==3 && (seed==ProjectSeed || seed==615)) FrontierClaims(survey,seed==615,compact);
                    Require(m.Expanded==(i>=2) && m.Rich==((i&1)!=0) && m.SourceSeed==basis.SourceSeed,
                        "Resource settings changed the source seed or count");
                    var ids=Enumerable.Range(0,m.DrySites).Where(id=>m.Active(cfg,id) &&
                        (m.Site(id).Type!=0 || id==HomeNode(deployment[0].Pad) || id==HomeNode(deployment[1].Pad))).ToArray();
                    foreach(int pad in new[]{deployment[0].Pad,deployment[1].Pad})
                        Require(ids.Contains(HomeNode(pad)) && m.Deposit(cfg,HomeNode(pad),deployment.Roster.Count)>0,
                            $"Missing occupied opening stock {survey.Code}, pad {pad}");
                    // Reserve palettes determine grants, never which participant can work the deposit.
                    for(int k=0;k<stock.Length;k++)
                    {
                        var total=ids.Where(id=>m.DepositClass(id).Type!=0 && m.DepositClass(id).Seat==k/2 &&
                            IsRare(m.DepositClass(id).Type)==(k%2!=0))
                            .Sum(id=>survey.Deposit(cfg,id,RidgeCapacity.PairedSeats));
                        if(i==0) stock[k]=total;
                        Require(total==stock[k],"Resource split changed starting supply");
                    }
                    const int step=2000;
                    int width=2*m.Margin/step, height=(m.Bottom-m.Top)/step;
                    int X(int col)=>OriginX-m.Margin+step/2+step*col;
                    int Y(int row)=>m.Bottom-step/2-step*row;
                    var grid=new byte[width*height];
                    int open=0, north=0, close=0;
                    for(int cell=0;cell<grid.Length;cell++)
                        if(!m.Blocked(X(cell%width),Y(cell/width))) {grid[cell]=1;open++;}
                    int Link((int X,int Y) p, byte state)
                    {
                        int col=(p.X-X(0)+step/2)/step,row=(Y(0)-p.Y+step/2)/step;
                        for(int a=Math.Max(0,col-2);a<=Math.Min(width-1,col+2);a++)
                        for(int b=Math.Max(0,row-2);b<=Math.Min(height-1,row+2);b++)
                            if(grid[b*width+a]==state && m.Clear(p.X,p.Y,X(a),Y(b)))return b*width+a;
                        return -1;
                    }
                    int start=Link(first.Crew[1],1);
                    Require(start>=0,"Home outside the measured component");
                    var q=new Queue<int>();
                    long radius=cfg.Sight(Hull.Scout);
                    void Flood(int source)
                    {
                        if(source<0) return;
                        q.Enqueue(source);grid[source]=2;
                        while(q.Count>0)
                        {
                            int cell=q.Dequeue(),c=cell%width,r=cell/width,x=X(c),y=Y(r);
                            if(y<MinY)north++;
                            foreach(int id in ids)
                            {
                                var site=m.Site(id);
                                long dx=x-site.X,dy=y-site.Y;
                                if(dx*dx+dy*dy<=radius*radius) { close++; break; }
                            }
                            void Visit(int a,int b)
                            {
                                if((uint)a>=width || (uint)b>=height)return;
                                int j=b*width+a;
                                if(grid[j]!=1 || !m.Clear(x,y,X(a),Y(b)))return;
                                grid[j]=2;q.Enqueue(j);
                            }
                            Visit(c-1,r); Visit(c+1,r); Visit(c,r-1); Visit(c,r+1);
                        }
                    }
                    Flood(start);
                    // The area lattice misses narrow paths between samples.
                    // For an unlinked exit or berth require a real worker
                    // trip from a connected exit on this occupied field.
                    // Only its checked endpoint may seed a further flood.
                    int trips=0;
                    bool Joined((int X,int Y) from,(int X,int Y) to)
                    {
                        if(Link(to,2)>=0) return true;
                        var turns=RidgeConvoy.Plan(m,Hull.Worker,from.X,from.Y,to.X,to.Y);
                        string label=$"{m.Code} {from} -> {to}";
                        if(turns==null) return false;
                        SurveyTrip(m,from,to,turns,label);
                        var a=from;
                        foreach(var b in turns)
                        {
                            Require(!m.Blocked(b.X,b.Y) && RidgeConvoy.Clear(m,Hull.Worker,a.X,a.Y,b.X,b.Y),
                                $"Obstructed worker turn {label} {a} -> {b}");
                            a=b;
                        }
                        Flood(Link(to,1));
                        trips++;
                        return true;
                    }
                    Require(Joined(first.Crew[1],second.Crew[1]),$"{m.Code} home exits disconnected");
                    if(i==0) Require(!Joined(first.Crew[1],(first.Site.X,first.Site.Y)),
                        $"{m.Code} accepted an occupied foundation as reachable");
                    int pickup=ids.Count(id=>Joined(first.Crew[1],m.PickupAt(id,0)) ||
                        Joined(second.Crew[1],m.PickupAt(id,0)));
                    int connected=grid.Count(z=>z==2);
                    Console.WriteLine($"AREA seed={seed} compact={(compact?1:0)} profile={i} board={m.Code} base={basis.Code} total={4*open} connected={4*connected} north={4*north} nearby={4*close} radius={radius} sites={ids.Length} pickup={pickup} trips={trips} stock={string.Join("/",stock)}");
                    Require(pickup==ids.Length,$"{m.Code} reached {pickup}/{ids.Length} loading berths");
                }
            }
            Console.WriteLine("PASS Frontier area 8 matched blocks times 4 resource settings, both home exits and dry loading berths, physical supply groups");
        }
    }
}
