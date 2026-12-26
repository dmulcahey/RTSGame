#nullable enable
using System;
using System.Collections.Generic;

namespace Crossing
{
    // One hull-sized version of the ordinary corner graph. A seat may
    // reserve an approach only from its own survey and reported obstacles.
    public static class RidgeFleet
    {
        public const int Separation=2*RidgeCoast.HullRadius+2;

        // The same swept disc protects motion, launch clearance and a
        // reported approach. A target exactly one hull spacing away is legal.
        public static bool Obstructs(double x,double y,double ax,double ay,double bx,double by) =>
            Obstructs(x,y,ax,ay,bx,by,Separation);

        internal static bool Obstructs(double x,double y,double ax,double ay,double bx,double by,int separation) =>
            SegmentDistanceSquared(x,y,ax,ay,bx,by)<(long)separation*separation;

        internal static double SegmentDistanceSquared(double x,double y,double ax,double ay,double bx,double by)
        {
            double dx=bx-ax,dy=by-ay;
            x-=ax; y-=ay;
            double step=dx*dx+dy*dy;
            double dot=x*dx+y*dy;
            // Classify the nearest endpoint before projecting. Preserve
            // (point - start) - displacement at the far end. Subtracting
            // the endpoint directly can change a strict tangency test.
            if(step<double.PositiveInfinity)
            {
                if(step==0 || dot<=0) return x*x+y*y;
                if(dot>=step)
                {
                    x-=dx; y-=dy;
                    return x*x+y*y;
                }
            }
            // An interior ratio already lies in [0,1]. Non-finite
            // squared lengths retain the original zero or NaN ratio.
            double t=dot/step;
            x-=t*dx; y-=t*dy;
            return x*x+y*y;
        }

        public static bool InApproach(ShoreSite site,double x,double y)=>
            Obstructs(x,y,site.Berth.X,site.Berth.Y,site.Exit.X,site.Exit.Y,site.Marine.Separation);

        // Turn *after* the surveyed mouth. Prefer a broadside stop so the
        // next ship can approach straight in. Callers check the water and
        // traffic they actually know before choosing any of these points.
        public static IEnumerable<(int X,int Y)> ExitOptions(ShoreSite site)
        {
            int pitch=site.Marine.Separation+300;
            for(int rank=1;rank<=3;rank++)
                for(int forward=0;forward<=rank;forward++)
                {
                    int distance=site.Pier.ExitDistance+forward*pitch;
                    yield return site.At(distance,rank*pitch);
                    yield return site.At(distance,-rank*pitch);
                }
            for(int rank=1;rank<=3;rank++)
                yield return site.At(site.Pier.ExitDistance+rank*pitch);
        }

        public static int Weight(Hull kind)=>kind switch
        {
            Hull.Heavy=>2,
            Hull.Worker or Hull.Patrol or Hull.Scout or Hull.Lead=>1,
            _=>0
        };

        internal static (int L,int T,int R,int B) Buffer(RidgeSite d)
        {
            int r=d.Marine.HullRadius;
            return (d.X-d.HalfX-r,d.Y-d.HalfY-r,d.X+d.HalfX+r,d.Y+d.HalfY+r);
        }

        private static bool Inside((int L,int T,int R,int B) b,double x,double y)=>
            x>=b.L-.5 && y>=b.T-.5 && x<=b.R+.5 && y<=b.B+.5;

        private static bool Inside(RidgeSite dock,double x,double y)=>dock.WorldScale ?
            dock.Distance(x,y)<=dock.Marine.HullRadius : Inside(Buffer(dock),x,y);

        public static bool CanLaunch(RidgeMap known,ShoreSite site,int seat)=>
            Clear(known,seat,site.Berth.X,site.Berth.Y,site.Exit.X,site.Exit.Y);

        public static bool TryBerth(RidgeMap known,int x,int y,out ShoreSite site)
        {
            foreach(var dock in known.Structures)
                if(dock.Kind==Hull.Dock && RidgeSiting.TryShore(known,dock,out site) && site.Berth==(x,y))
                    return true;
            site=default;return false;
        }

        public static bool Navigable(RidgeMap known,int x,int y,int seat=-1)
        {
            if(known.Coast?.Navigable(x,y)!=true) return false;
            foreach(var dock in known.Structures)
            {
                if(dock.Kind!=Hull.Dock || !Inside(dock,x,y)) continue;
                if(seat>=0 && seat!=dock.Seat || !RidgeSiting.TryShore(known,dock,out var site) ||
                    site.Berth!=(x,y)) return false;
            }
            return true;
        }

        public static bool TryLanding(RidgeMap known,int x,int y,out ShoreSite site)
        {
            site=default;
            if(known.Coast==null || !known.Coast.TryLanding(x,y,out site)) return false;
            var p=site.LandingBerth;
            if(known.WorldScale)
                return !known.Blocked(site.Landing.X,site.Landing.Y) && Clear(known,-1,p.X,p.Y,p.X,p.Y);
            var exit=site.Exit;
            return !known.Blocked(site.Landing.X,site.Landing.Y) && Clear(known,-1,p.X,p.Y,exit.X,exit.Y);
        }

        // Resolve the shore again from the actual position, including a
        // ship stopped after an interrupted trip. No last-order teleport.
        public static bool TryRamp(RidgeMap known,int x,int y,out ShoreSite site)
        {
            site=default;
            return known.Coast!=null && known.Coast.TryLanding(x,y,out site,known.Marine.FerryDistance)
                && site.LandingBerth==(x,y);
        }

        // Only an axial trip can use the 11 m slip. An arriving ship turns
        // in open water. A departing ship first backs down that same line.
        private static bool Axial(ShoreSite s,double x,double y) => s.WorldScale ?
            Math.Abs(s.Across(x,y))<=1 && s.Along(x,y)>=s.Pier.BerthDistance-1 :
            Math.Abs((x-s.X)*s.DY-(y-s.Y)*s.DX)<.5 &&
            (x-s.X)*s.DX+(y-s.Y)*s.DY>=RidgeCoast.BerthDistance-.5;

        internal static bool Clear(RidgeMap field,int seat,double x,double y,double tx,double ty)
        {
            if(field.Coast?.Clear(x,y,tx,ty)!=true) return false;
            foreach(var dock in field.Structures)
            {
                if(dock.Kind!=Hull.Dock) continue;
                var box=Buffer(dock);
                if(Math.Min(x,tx)>box.R+.5 || Math.Max(x,tx)<box.L-.5 ||
                    Math.Min(y,ty)>box.B+.5 || Math.Max(y,ty)<box.T-.5) continue;
                if(field.WorldScale && !dock.IntersectsPath(x,y,tx,ty,
                   field.Marine.HullRadius,field.Marine.HullRadius,false)) continue;
                if(dock.Seat!=seat || !RidgeSiting.TryShore(field,dock,out var s) ||
                   !Axial(s,x,y) || !Axial(s,tx,ty)) return false;
            }
            return true;
        }

        public static Stack<(int X,int Y)>? Route(RidgeMap known,int x,int y,int tx,int ty,int seat=-1)=>
            Plan(known,x,y,tx,ty,seat);

        internal static Stack<(int X,int Y)>? Plan(RidgeMap known,double x,double y,int tx,int ty,int seat,
            List<(int L,int T,int R,int B)>? traffic=null,Duel? game=null)
        {
            var coast=known.Coast;
            if(coast==null || !Navigable(known,tx,ty,seat)) return null;
            var goal=(X:tx,Y:ty);
            (int X,int Y)? reverse=null;
            List<RidgeSite>? piers=null;
            foreach(var dock in known.Structures)
            {
                if(dock.Kind!=Hull.Dock) continue;
                if(known.WorldScale) (piers??=new List<RidgeSite>()).Add(dock);
                else (traffic??=new List<(int,int,int,int)>()).Add(Buffer(dock));
                bool start=Inside(dock,x,y),end=Inside(dock,tx,ty);
                if(!start && !end) continue;
                if(seat>=0 && dock.Seat!=seat || !RidgeSiting.TryShore(known,dock,out var s)) return null;
                var outside=s.Exit;
                if(start)
                {
                    if(!Axial(s,x,y) || !Clear(known,dock.Seat,x,y,outside.X,outside.Y)) return null;
                    reverse=outside;
                }
                if(end)
                {
                    if(s.Berth!=(tx,ty) || !Clear(known,dock.Seat,outside.X,outside.Y,tx,ty)) return null;
                    goal=outside;
                }
            }
            var path=coast.Route(game,reverse?.X??x,reverse?.Y??y,goal.X,goal.Y,traffic,piers?.ToArray());
            if(path==null) return null;
            if(goal!=(tx,ty)) Battlefield.Append(game,path,(tx,ty));
            if(reverse.HasValue && path.Peek()!=reverse.Value) path.Push(reverse.Value);
            return path;
        }

        internal static bool Slip(RidgeMap map,double x,double y,out ShoreSite site)
        {
            foreach(var d in map.Structures)
                if(d.Kind==Hull.Dock && Inside(d,x,y) &&
                   RidgeSiting.TryShore(map,d,out site) && Axial(site,x,y)) return true;
            site=default;return false;
        }
    }

    public sealed partial class Duel
    {
        private bool SeaRoute(Unit u,int x,int y)
        {
            if(u.Speed<=0 || !RidgeStats.Marine(u.Kind)) return false;
            if(u.TargetX==x && u.TargetY==y && (u.Path?.Count>0 || Distance2(u,x,y)<.000001))
                return RouteResult(u,RidgeRouteSignal.Cached,true);
            var known=TravelFor(u.Seat);
            var path=RidgeFleet.Plan(known,u.X,u.Y,x,y,u.Seat,game:this);
            if(path==null)
            {
                RouteObserved?.Invoke(u.Id,RidgeFleet.Navigable(known,x,y,u.Seat)
                    ? RidgeRouteSignal.Failed : RidgeRouteSignal.DestinationInvalid);
                return false;
            }
            if(u.Kind==Hull.Ferry)
            {
                if(layout.WorldScale) CancelRamp(u);
                else if(u.Room is Quarters q)
                    foreach(var rider in q.Guests) rider.Manual=rider.Blocked=false;
            }
            u.SetPath(path);
            u.TargetX=x;u.TargetY=y;u.Retry=u.Stalled=u.AvoidId=u.Turn=0;
            return RouteResult(u,RidgeRouteSignal.Planned,true);
        }

        // A hull-sized separation disc sweeps the complete segment. This
        // also protects the launch lane from a boat crossing between ends.
        private bool HullConflict(Unit other,double x,double y,double tx,double ty)=>
            RidgeFleet.Obstructs(other.X,other.Y,x,y,tx,ty,layout.Marine.Separation);

        // Launch checks the physical lane, including unseen hulls. A
        // planner sees only its own fleet and currently disclosed rivals.
        private bool BlockedApproach(ShoreSite site,Unit? owner=null,Unit? newborn=null,
            (int X,int Y)? turn=null)
        {
            var a=site.Berth; var b=site.Exit;
            var grid=PositionCandidates();
            Span<uint> rows=stackalloc uint[grid?.Words??0];
            if(grid!=null)
            {
                // Both swept segments share the mouth. A centre strictly
                // inside the spacing disc rounds into this closed square.
                var c=turn??b;
                int dx=Math.Max(Math.Abs(a.X-b.X),Math.Abs(c.X-b.X));
                int dy=Math.Max(Math.Abs(a.Y-b.Y),Math.Abs(c.Y-b.Y));
                grid.Targets(rows,b.X,b.Y,Math.Max(dx,dy)+site.Marine.Separation);
            }
            var scan=new CandidateRows(rows,units.Count);
            for(int i=scan.Next();i>=0;i=scan.Next())
            {
                BerthBodyVisited();
                var other=units[i];
                if(other==owner || other==newborn || other.Health<=0 || !RidgeStats.Marine(other.Kind)) continue;
                if(!RidgeFleet.InApproach(site,other.X,other.Y) &&
                    !(turn is { } p && HullConflict(other,b.X,b.Y,p.X,p.Y))) continue;
                if(owner==null || other.Seat==owner.Seat || RidgeVisible(owner.Seat,other)) return true;
            }
            return false;
        }

        private bool SeaLaunch(Unit dock,ShoreSite site) =>
            RidgeFleet.CanLaunch(CurrentPassages,site,dock.Seat) && !BlockedApproach(site);

        private bool LandOrder(Unit u,Directive order)
        {
            if(u.Kind!=Hull.Ferry || !RidgeFleet.TryLanding(TravelFor(u.Seat),order.X,order.Y,out var shore))
                return false;
            var goal=shore.LandingBerth;
            if(!SeaRoute(u,goal.X,goal.Y)) return false;
            ReleaseTask(u);
            u.State=Work.Land;
            return true;
        }

        // A stopped ferry remains attached to a real bank. Disembarkation
        // happens later in ShelterStep, after simultaneous fire and deaths.
        private void SeaArrival(Unit u)
        {
            if(layout.WorldScale && RidgeFleet.Slip(CurrentPassages,u.X,u.Y,out var slip))
            {
                var axis=slip.At(1000000);
                int sign=u.FaceX*slip.DX+u.FaceY*slip.DY>0?1:-1;
                SetHull(u,sign*(axis.X-slip.X),sign*(axis.Y-slip.Y));
            }
            if(u.Path?.Count>0) return;
            if(u.State==Work.Land)
            {
                u.State=Work.Idle;
                if(Distance2(u,u.TargetX,u.TargetY)>1 ||
                    !RidgeFleet.TryRamp(CurrentPassages,u.MapX,u.MapY,out var land)) return;
                SetHull(u,-land.DX,-land.DY);
                if(layout.WorldScale) u.ServiceAt=Tick+RidgeGangway.OpenTicks;
                var q=u.Room;
                if(q!=null) foreach(var g in q.Guests) g.Manual=true;
            }
            else if(layout.WorldScale && u.Kind==Hull.Ferry &&
                RidgeFleet.TryRamp(CurrentPassages,u.MapX,u.MapY,out var parked))
            {
                // An ordinary move to the same physical anchorage opens
                // the gate too, without issuing an evacuation order.
                SetHull(u,-parked.DX,-parked.DY);
                u.ServiceAt=Tick+RidgeGangway.OpenTicks;
            }
            else if(RidgeFleet.TryBerth(CurrentPassages,u.MapX,u.MapY,out var berth))
            {
                var axis=berth.At(1000000);
                SetHull(u,berth.X-axis.X,berth.Y-axis.Y);
            }
        }
    }
}
