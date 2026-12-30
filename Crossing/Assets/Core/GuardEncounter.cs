#if CROSSING_CHECKS || UNITY_EDITOR
#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // Shared live-fire fixture. The test director coordinates two seats.
    // Each route uses only that seat's report. No state or start is injected.
    public static class GuardEncounter
    {
        private static Contact Gun(DuelView view,int id)
        {
            var unit=view.ReportedContact(id);
            if(unit==null || unit.Kind!=Hull.Patrol || unit.Health<=0 || unit.Seat!=view.Seat)
                throw new InvalidOperationException($"Missing opening Guard {id} for seat {view.Seat}.");
            return unit;
        }

        private static DuelView Owner(Duel game,int id)
        {
            for(int seat=0;seat<game.SeatCount;seat++)
            {
                var view=game.View(seat);
                if(view.ReportedContact(id)?.Seat==seat)return view;
            }
            throw new InvalidOperationException($"No owner reports Guard {id}.");
        }

        private static double Distance(int x,int y,int tx,int ty)
        {
            double dx=tx-x,dy=ty-y;
            return Math.Sqrt(dx*dx+dy*dy);
        }

        public static (int X,int Y)[] Goals(Duel game,int first,int second)
        {
            var left=Owner(game,first);
            var right=Owner(game,second);
            var a=Gun(left,first);
            var b=Gun(right,second);
            if(!left.Hostile(b.Seat) || !right.Hostile(a.Seat))
                throw new InvalidOperationException("Guard encounter requires mutually hostile owners.");
            var map=left.Layout.Survey;
            var goals=new (int X,int Y)[game.SeatCount];
            // Leave several in-flight observations at the slow Guard setting.
            // The effective weapon reach determines the separation.
            double half=.41*game.Config.Range(Hull.Patrol);
            bool TryLine(double x,double y,double vx,double vy)
            {
                double norm=Math.Sqrt(vx*vx+vy*vy);
                if(norm==0)return false;
                if(vx*(b.X-a.X)+vy*(b.Y-a.Y)<0)norm=-norm;
                int dx=(int)Math.Round(half*vx/norm),dy=(int)Math.Round(half*vy/norm);
                int cx=(int)Math.Round(x),cy=(int)Math.Round(y);
                goals[a.Seat]=(cx-dx,cy-dy);
                goals[b.Seat]=(cx+dx,cy+dy);
                bool Fits(DuelView view,Contact target)
                {
                    var p=goals[view.Seat];
                    var q=goals[target.Seat];
                    return RidgeConvoy.Fits(view.Layout,Hull.Patrol,p.X,p.Y) &&
                        view.Layout.FireLine(p.X,p.Y,q.X,q.Y);
                }
                bool Reaches(DuelView view,Contact unit)
                {
                    var p=goals[unit.Seat];
                    return RidgeConvoy.Plan(view.Layout,Hull.Patrol,unit.X,unit.Y,p.X,p.Y)!=null;
                }
                return Fits(left,b) && Fits(right,a) && Reaches(left,a) && Reaches(right,b);
            }

            for(int i=0;i<map.PublicCount;i++)
            {
                var p=map.BridgeAnchor(i,0);
                var q=map.BridgeAnchor(i,1);
                if(map.Open(i) && TryLine(.5*((long)p.X+q.X),.5*((long)p.Y+q.Y),q.X-p.X,q.Y-p.Y))
                    return goals;
            }
            // A bridge is unnecessary when the two patrols have a dry route.
            // Work outwards from its middle, away from the founding sites.
            var route=RidgeConvoy.Plan(map,Hull.Patrol,a.X,a.Y,b.X,b.Y);
            if(route!=null)
            {
                var legs=new List<(int X,int Y,int TX,int TY,double Along)>();
                int x=a.X,y=a.Y;
                double run=0;
                foreach(var point in route)
                {
                    double step=Distance(x,y,point.X,point.Y);
                    legs.Add((x,y,point.X,point.Y,run+step*.5));
                    run+=step;
                    x=point.X;
                    y=point.Y;
                }
                legs.Sort((p,q)=>Math.Abs(p.Along-run*.5).CompareTo(Math.Abs(q.Along-run*.5)));
                foreach(var leg in legs)
                    if(TryLine(.5*((long)leg.X+leg.TX),.5*((long)leg.Y+leg.TY),
                        leg.TX-leg.X,leg.TY-leg.Y))return goals;
            }
            throw new InvalidOperationException("No legal two-way Guard approach on "+map.Code);
        }

        // Pick an ordinary paired founding draw that can exercise the
        // combat contract. The recording owns that exact real deployment.
        // Keep private deposits fixed across candidates, with fresh games.
        public static (Duel Game,(int X,int Y)[] Goals) Opening(RidgeMap map,RidgeConfig rules,
            int first,int second,Action<string,int>? mark=null)
        {
            var authority=map.WithPrivateDeposits();
            var roster=RidgeRoster.Pair(Side.Custodians,Side.FarShore,false);
            var draws=new List<(int Draw,double Distance)>();
            for(int i=0;i<authority.PairedDrawCount;i++)
            {
                var homes=authority.PairedHomes(i);
                var p=authority.Pad(homes.First);
                var q=authority.Pad(homes.Second);
                draws.Add((i,Distance(p.X,p.Y,q.X,q.Y)));
            }
            draws.Sort((a,b)=>a.Distance!=b.Distance ? a.Distance.CompareTo(b.Distance) : a.Draw.CompareTo(b.Draw));
            // Preserve the original adverse discovery separately. Probe just
            // the recorded early-exit predicates, with no slow bridge retries.
            if(mark!=null)
            {
                try
                {
                    var old=RidgeDeployment.CreatePair(roster,authority,rules,0);
                    var control=new Duel(old,Duel.GuardProjectileSpeed.Min);
                    var prior=Owner(control,first);
                    var next=Owner(control,second);
                    var a=Gun(prior,first);
                    var b=Gun(next,second);
                    bool Fits(RidgeMap shape,Contact unit) =>
                        RidgeConvoy.Fits(shape,Hull.Patrol,unit.X,unit.Y);
                    mark($"original.draw requested=0 assigned={old.AssignedDraw} "+
                        $"first=({a.X},{a.Y}) ownFits={Fits(prior.Layout,a)} surveyFits={Fits(authority.Survey,a)} "+
                        $"second=({b.X},{b.Y}) ownFits={Fits(next.Layout,b)} surveyFits={Fits(authority.Survey,b)}",0);
                }
                catch(ArgumentException error) when(RidgeMap.IsUnavailable(error))
                {
                    mark($"original.draw unavailable={error.Message}",0);
                }
            }
            var tried=new HashSet<int>();
            foreach(var choice in draws)
            {
                RidgeDeployment deployed;
                try { deployed=RidgeDeployment.CreatePair(roster,authority,rules,choice.Draw); }
                catch(ArgumentException error) when(RidgeMap.IsUnavailable(error))
                {
                    mark?.Invoke($"draw.unavailable draw={choice.Draw} reason={error.Message}",0);
                    continue;
                }
                if(!tried.Add(deployed.AssignedDraw))continue;
                mark?.Invoke($"draw.begin requested={choice.Draw} assigned={deployed.AssignedDraw} "+
                    $"requestedAnchorDistanceMm={choice.Distance:F0}",0);
                var game=new Duel(deployed,Duel.GuardProjectileSpeed.Min);
                var left=Owner(game,first);
                var right=Owner(game,second);
                var a=Gun(left,first);
                var b=Gun(right,second);
                var start=(X:a.X,Y:a.Y);
                var end=(X:b.X,Y:b.Y);
                mark?.Invoke($"draw.actors first={start} second={end}",0);
                var goals=new (int X,int Y)[game.SeatCount];
                double distance=Distance(a.X,a.Y,b.X,b.Y);
                double half=.41*game.Config.Range(Hull.Patrol);
                bool TryContact(double x,double y,double dx,double dy,
                    (int X,int Y) fromFirst,(int X,int Y) fromSecond)
                {
                    double length=Math.Sqrt(dx*dx+dy*dy);
                    if(length==0)return false;
                    if(dx*(b.X-a.X)+dy*(b.Y-a.Y)<0)length=-length;
                    int ox=(int)Math.Round(half*dx/length),oy=(int)Math.Round(half*dy/length);
                    var p=(X:(int)Math.Round(x)-ox,Y:(int)Math.Round(y)-oy);
                    var q=(X:(int)Math.Round(x)+ox,Y:(int)Math.Round(y)+oy);
                    if(p==start || q==end || !RidgeConvoy.Fits(left.Layout,Hull.Patrol,p.X,p.Y) ||
                       !RidgeConvoy.Fits(right.Layout,Hull.Patrol,q.X,q.Y) ||
                       !left.Layout.FireLine(p.X,p.Y,q.X,q.Y) || !right.Layout.FireLine(q.X,q.Y,p.X,p.Y) ||
                       !GuardSweep(left.Layout,fromFirst,p) || !GuardSweep(right.Layout,fromSecond,q))return false;
                    goals[a.Seat]=p;
                    goals[b.Seat]=q;
                    return true;
                }
                bool ContactAlong(List<(int X,int Y)> path)
                {
                    int front=0,rear=path.Count-1;
                    while(front+1<path.Count && GuardSweep(left.Layout,path[front],path[front+1]))front++;
                    while(rear>0 && GuardSweep(right.Layout,path[rear],path[rear-1]))rear--;
                    mark?.Invoke($"draw.prefix nodes={path.Count} westLast={front} eastFirst={rear}",0);
                    // Prefer the middle of the actual witness so both march.
                    var legs=new List<(int Index,double Along)>();
                    double total=0;
                    for(int i=0;i+1<path.Count;i++)
                    {
                        var p=path[i];
                        var q=path[i+1];
                        double length=Distance(p.X,p.Y,q.X,q.Y);
                        if(i<=front && i+1>=rear)legs.Add((i,total+length/2));
                        total+=length;
                    }
                    legs.Sort((p,q)=>Math.Abs(p.Along-total/2).CompareTo(Math.Abs(q.Along-total/2)));
                    foreach(var leg in legs)
                    {
                        var p=path[leg.Index];
                        var q=path[leg.Index+1];
                        if(TryContact(.5*((long)p.X+q.X),.5*((long)p.Y+q.Y),q.X-p.X,q.Y-p.Y,p,q))
                            return true;
                    }
                    return false;
                }
                bool TryRoute(RidgeMap forward,RidgeMap reverse,(int X,int Y) from,(int X,int Y) to,bool back)
                {
                    var open=MutualShoe(forward,reverse,from,to);
                    if(!open.HasValue)return false;
                    mark?.Invoke($"draw.route.begin seat={(back ? b.Seat : a.Seat)} from={from} end={open.Value}",0);
                    var trail=Battlefield.GuardOpeningStrip(forward,from.X,from.Y,open.Value.X,open.Value.Y);
                    mark?.Invoke($"draw.route.end turns={trail?.Count ?? 0}",0);
                    if(trail==null)return false;
                    var path=new List<(int X,int Y)>(trail.Count+2) { from };
                    path.AddRange(trail);
                    if(path[path.Count-1]!=to)path.Add(to);
                    if(back)path.Reverse();
                    return ContactAlong(path);
                }
                bool ShortContact()
                {
                    if(distance==0)return false;
                    double dx=b.X-a.X,dy=b.Y-a.Y;
                    // Finite samples in the shared corridor near the centre.
                    // The search scale comes from the actual founding radius.
                    for(int offset=0;offset<=RidgeHomestead.Radius;offset+=RidgeMap.ReliefPitch)
                    for(int sign=-1;sign<=1;sign+=2)
                    {
                        if(offset==0 && sign<0)continue;
                        double x=.5*((long)a.X+b.X)+sign*offset*dy/distance;
                        double y=.5*((long)a.Y+b.Y)-sign*offset*dx/distance;
                        if(TryContact(x,y,dx,dy,start,end))return true;
                    }
                    return false;
                }
                if(ShortContact() || TryRoute(left.Layout,right.Layout,start,end,false) ||
                    TryRoute(right.Layout,left.Layout,end,start,true))
                {
                    mark?.Invoke($"draw.selected draw={deployed.AssignedDraw} west={goals[a.Seat]} east={goals[b.Seat]}",0);
                    return (game,goals);
                }
                mark?.Invoke($"draw.unproved draw={deployed.AssignedDraw}",0);
            }
            throw new InvalidOperationException($"No legal Guard contact was proved on {map.Code}. "+
                "This finite fixture search does not establish disconnected terrain.");
        }

        private static bool GuardSweep(RidgeMap map,(int X,int Y) p,(int X,int Y) q) =>
            RidgeConvoy.Clear(map,Hull.Patrol,p.X,p.Y,q.X,q.Y);

        // A public survey can omit the founder's graded support. Join
        // near the other Guard at a point both seat reports really support.
        private static (int X,int Y)? MutualShoe(RidgeMap first,RidgeMap second,
            (int X,int Y) from,(int X,int Y) to)
        {
            bool Fits((int X,int Y) p) =>
                RidgeConvoy.Fits(first,Hull.Patrol,p.X,p.Y) &&
                RidgeConvoy.Fits(second,Hull.Patrol,p.X,p.Y) && GuardSweep(second,to,p) &&
                GuardSweep(second,p,to);
            if(Fits(to))return to;
            double length=Distance(from.X,from.Y,to.X,to.Y);
            int pitch=RidgeMap.ReliefPitch;
            for(int step=pitch;step<=RidgeHomestead.SearchReach && step<length;step+=pitch)
            {
                double cx=to.X+(from.X-to.X)*(step/length);
                double cy=to.Y+(from.Y-to.Y)*(step/length);
                for(int side=-1;side<=1;side++)
                {
                    var p=((int)Math.Round(cx+side*pitch*(from.Y-to.Y)/length),
                        (int)Math.Round(cy-side*pitch*(from.X-to.X)/length));
                    if(Fits(p))return p;
                }
            }
            return null;
        }

        public static void Approach(Duel game,int first,int second,Action<string,int>? mark=null,
            (int X,int Y)[]? chosen=null)
        {
            void Issue(int seat,Directive order)
            {
                if(!game.Apply(seat,order))
                    throw new InvalidOperationException($"Seat {seat} failed {order.Action} for Guard {order.Unit} at {game.Tick}.");
            }
            if(!game.Participants.Paired)
                throw new InvalidOperationException("The recorded Guard approach requires a paired lobby.");
            for(int seat=0;seat<game.SeatCount;seat++)Issue(seat,new Directive(Maneuver.Commit,1));
            if(!game.AllActiveSeatsReady)throw new InvalidOperationException("Guard deployment did not commit.");
            mark?.Invoke("goals.begin",game.Tick);
            var goals=chosen ?? Goals(game,first,second);
            mark?.Invoke($"goals.end west={goals[0]} east={goals[1]}",game.Tick);
            int firstOwner=Owner(game,first).Seat,secondOwner=Owner(game,second).Seat;
            int travel=0;
            void March(int seat,int id)
            {
                var view=game.View(seat);
                var unit=Gun(view,id);
                var goal=goals[seat];
                mark?.Invoke($"route.begin seat={seat} from=({unit.X},{unit.Y}) to={goal}",game.Tick);
                var route=RidgeConvoy.Plan(view.Layout,Hull.Patrol,unit.X,unit.Y,goal.X,goal.Y)
                    ?? throw new InvalidOperationException("Guard route no longer available.");
                int x=unit.X,y=unit.Y,ticks=0;
                foreach(var p in route)
                {
                    ticks+=checked((int)Math.Ceiling(Distance(x,y,p.X,p.Y)*Duel.Rate/unit.Speed));
                    x=p.X;
                    y=p.Y;
                }
                travel=Math.Max(travel,ticks);
                mark?.Invoke($"route.end seat={seat} estimatedTicks={ticks}",game.Tick);
                Issue(seat,new Directive(Maneuver.Stance,id,(int)FirePolicy.Hold));
                mark?.Invoke($"march.begin seat={seat}",game.Tick);
                Issue(seat,new Directive(Maneuver.March,id,goal.X,goal.Y));
                mark?.Invoke($"march.accepted seat={seat}",game.Tick);
            }
            March(firstOwner,first);
            March(secondOwner,second);
            int sightLogged=0,arrivalLogged=0;
            mark?.Invoke($"travel.begin estimatedTicks={travel} limit={checked(2*travel+100*Duel.Rate)}",game.Tick);
            bool Ready(int seat,int id,int target)
            {
                var view=game.View(seat);
                var unit=Gun(view,id);
                var other=view.ReportedContact(target);
                if(mark!=null)
                {
                    int bit=1<<seat;
                    double remaining=Distance(unit.X,unit.Y,goals[seat].X,goals[seat].Y);
                    if(game.Tick%(10*Duel.Rate)==0)
                        mark($"travel.progress seat={seat} at=({unit.X},{unit.Y}) remainingMm={remaining:F0}",game.Tick);
                    if(other!=null && other.Health>0 && (sightLogged&bit)==0)
                    {
                        sightLogged|=bit;
                        mark($"sight.firstSample seat={seat} remainingMm={remaining:F0}",game.Tick);
                    }
                    if((unit.X,unit.Y)==goals[seat] && (arrivalLogged&bit)==0)
                    {
                        arrivalLogged|=bit;
                        mark($"arrival.firstSample seat={seat}",game.Tick);
                    }
                }
                return (unit.X,unit.Y)==goals[seat] && other!=null && other.Health>0 &&
                    view.Layout.FireLine(unit.X,unit.Y,other.X,other.Y);
            }
            // Poll the observations once per simulated second. Preserve every
            // intervening tick and allow for turning and friendly congestion.
            for(int ticks=0;ticks<checked(2*travel+100*Duel.Rate) && game.Winner<0;ticks++)
            {
                game.Step();
                if(game.Tick%Duel.Rate!=0)continue;
                if(Ready(firstOwner,first,second) && Ready(secondOwner,second,first))
                {
                    mark?.Invoke("travel.mutualSightAtGoals",game.Tick);
                    return;
                }
            }
            throw new InvalidOperationException($"Guards failed to occupy {goals[firstOwner]} and {goals[secondOwner]} under Hold Fire by tick {game.Tick}.");
        }
    }
    public static partial class Battlefield
    {
        // Reuse the two ordinary first terrain strips as a positive proof.
        // Exhaustion here excludes no production route or founding choice.
        internal static Stack<(int X,int Y)>? GuardOpeningStrip(RidgeMap map,int x,int y,int tx,int ty)
        {
            if(!RidgeConvoy.Fits(map,Hull.Patrol,x,y) || !RidgeConvoy.Fits(map,Hull.Patrol,tx,ty))return null;
            bool Sweep(double a,double b,double c,double d) => RidgeConvoy.Clear(map,Hull.Patrol,a,b,c,d);
            var path=new Stack<(int X,int Y)>();
            path.Push((tx,ty));
            if(Sweep(x,y,tx,ty))return path;
            int strips=1+((Math.Abs(tx-x)+Math.Abs(ty-y))>>RidgeTileRanges.Shift);
            int limit=Math.Max(CornerRows.Limit,checked(strips*TrailCells*TrailCells));
            return SeekTrail(map,x,y,tx,ty,Sweep,path,limit,false,out _) ||
                SeekTrail(map,x,y,tx,ty,Sweep,path,limit,true,out _) ? path : null;
        }
    }
}
#endif
