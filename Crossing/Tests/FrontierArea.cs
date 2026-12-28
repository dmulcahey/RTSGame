#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // A future anchor can be larger than the folded shop. Check the
        // occupied and unoccupied views in the existing two-bank survey
        // sweep. Neither a move nor a preview has permission to clear trees.
        private static bool FrontierAnchorage(RidgeMap field)
        {
            bool witnessed=false;
            for(int bank=0;bank<RidgeMap.Banks;bank++)
            {
                var a=field.Campus(bank,0);
                var b=field.Campus(bank,1);
                var first=CampusReport.Proposed(bank,Side.FarShore,a.X,a.Y,true,scale:field.Scale);
                var second=CampusReport.Proposed(bank,Side.FarShore,b.X,b.Y,true,scale:field.Scale);
                var folded=CampusReport.Proposed(bank,Side.FarShore,b.X,b.Y,false,scale:field.Scale);
                Require(!first.Overlaps(second) && field.Fits(first) && field.Fits(second) &&
                    field.TimberClear(first) && field.Fits(folded) && field.TimberClear(folded),
                    $"Unusable physical anchors {field.Code} bank {bank} at {a} and {b}");
                if(field.TimberClear(second)) continue;

                var wrong=CampusReport.Proposed(bank,Side.FarShore,b.X+1,b.Y,true,scale:field.Scale);
                Require(!field.TimberClear(wrong) && !field.Fits(wrong),
                    $"Moved anchor displaced standing timber {field.Code} bank {bank}");
                var empty=Array.Empty<RidgeSite>();
                var occupied=field.WithSites(empty,new[]{second});
                var released=occupied.WithSites(empty);
                Require(occupied.TimberClear(second) && !released.TimberClear(second) &&
                    !field.TimberClear(second) && second.Foundation(occupied)==second.Foundation(field),
                    $"Anchor occupation leaked outside its own footprint or changed terrain {field.Code} bank {bank}");
                witnessed=true;
            }
            return witnessed;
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

        // The first northern host order on 68231 and both reserve claims
        // on 615 previously failed before the keeper could assign a lane.
        private static void FrontierClaims(RidgeMap map,bool reserve)
        {
            var game=Scenario.Open(Arena.Ridge,Side.FarShore,Side.Custodians,survey:map);
            Require(game.Apply(0,Ready) && game.Apply(1,Ready),"Claim readiness");
            game.Step();
            for(int seat=0;seat<RidgeMap.Banks;seat++)
            {
                var worker=Own(game,seat,Hull.Worker);
                int node=reserve ? seat*3+1 : 19+2*seat;
                Order(game,seat,Maneuver.Gather,worker.Id,node);
                var issued=Actor(game,seat,worker.Id);
                Require(issued.NodeId==node && issued.State==Work.Gather && !issued.RouteHeld,
                    $"{map.Code} lost claim {node} by worker {worker.Id}");
                SurveyTrip(game.View(seat).Layout,(issued.X,issued.Y),(issued.TargetX,issued.TargetY),
                    game.OrderedNorth(worker.Id),$"{map.Code} claim {node}");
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
                var stock=new int[4];
                for(int i=0;i<4;i++)
                {
                    var survey=i==0 ? basis : RidgeMap.Generate(seed,compact,expanded:i>=2,rich:(i&1)!=0);
                    var field=survey.ForDeployment();
                    var west=RidgeHomestead.Opening(field,0,Candidate(0,0),cfg);
                    var east=RidgeHomestead.Opening(field,1,Candidate(1,0),cfg);
                    Require(west.Allowed && east.Allowed,$"{survey.Code} opening {west.Reason} {east.Reason}");
                    var m=field.WithSites(new[]{west.Site,east.Site});
                    FrontierBerths(m);
                    if(i==3 && (seed==ProjectSeed || seed==615)) FrontierClaims(survey,seed==615);
                    Require(m.Expanded==(i>=2) && m.Rich==((i&1)!=0) && m.SourceSeed==basis.SourceSeed,
                        "Resource settings changed the source seed or count");
                    var ids=Enumerable.Range(0,m.DrySites).Where(id=>m.Active(cfg,id) &&
                        (m.Site(id).Type!=0 || id==HomeNode(Candidate(m.Site(id).Seat,0)))).ToArray();
                    for(int k=0;k<4;k++)
                    {
                        var total=ids.Where(id=>m.Site(id).Seat==k/2 && IsRare(m.Site(id).Type)==(k%2!=0))
                            .Sum(id=>m.Deposit(cfg,id));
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
                    int start=Link(west.Crew[1],1);
                    Require(start>=0,"Home outside the measured component");
                    var q=new Queue<int>();
                    long radius=cfg.Sight(Hull.Scout);
                    void Flood(int first)
                    {
                        if(first<0) return;
                        q.Enqueue(first);grid[first]=2;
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
                    Require(Joined(west.Crew[1],east.Crew[1]),$"{m.Code} home exits disconnected");
                    if(i==0) Require(!Joined(west.Crew[1],(west.Site.X,west.Site.Y)),
                        $"{m.Code} accepted an occupied foundation as reachable");
                    int pickup=ids.Count(id=>Joined((m.Site(id).Seat==0 ? west : east).Crew[1],m.PickupAt(id,0)));
                    int connected=grid.Count(z=>z==2);
                    Console.WriteLine($"AREA seed={seed} compact={(compact?1:0)} profile={i} board={m.Code} base={basis.Code} total={4*open} connected={4*connected} north={4*north} nearby={4*close} radius={radius} sites={ids.Length} pickup={pickup} trips={trips} stock={string.Join("/",stock)}");
                    Require(pickup==ids.Length,$"{m.Code} reached {pickup}/{ids.Length} loading berths");
                }
            }
            Console.WriteLine("PASS Frontier area 8 matched blocks times 4 resource settings, both home exits and dry loading berths, per-bank stock");
        }
    }
}
