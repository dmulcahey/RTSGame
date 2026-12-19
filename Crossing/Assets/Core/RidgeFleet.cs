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

        internal static bool Obstructs(double x,double y,double ax,double ay,double bx,double by,int separation)
        {
            double dx=bx-ax,dy=by-ay;
            x-=ax; y-=ay;
            double step=dx*dx+dy*dy;
            double t=step==0?0:Math.Clamp((x*dx+y*dy)/step,0,1);
            x-=t*dx; y-=t*dy;
            return x*x+y*y<(long)separation*separation;
        }

        public static bool InApproach(ShoreSite site,double x,double y)=>
            Obstructs(x,y,site.Berth.X,site.Berth.Y,site.Exit.X,site.Exit.Y);

        // Turn *after* the surveyed mouth. Prefer a broadside stop so the
        // next ship can approach straight in. Callers check the water and
        // traffic they actually know before choosing any of these points.
        public static IEnumerable<(int X,int Y)> ExitOptions(ShoreSite site)
        {
            const int pitch=Separation+300;
            for(int rank=1;rank<=3;rank++)
                for(int forward=0;forward<=rank;forward++)
                {
                    int distance=RidgeCoast.ExitDistance+forward*pitch;
                    yield return site.At(distance,rank*pitch);
                    yield return site.At(distance,-rank*pitch);
                }
            for(int rank=1;rank<=3;rank++)
                yield return site.At(RidgeCoast.ExitDistance+rank*pitch);
        }

        public static int Weight(Hull kind)=>kind switch
        {
            Hull.Heavy=>2,
            Hull.Worker or Hull.Patrol or Hull.Scout or Hull.Lead=>1,
            _=>0
        };

        internal static (int L,int T,int R,int B) Buffer(RidgeSite d)=>
            (d.X-d.HalfX-RidgeCoast.HullRadius,d.Y-d.HalfY-RidgeCoast.HullRadius,
             d.X+d.HalfX+RidgeCoast.HullRadius,d.Y+d.HalfY+RidgeCoast.HullRadius);

        private static bool Inside((int L,int T,int R,int B) b,double x,double y)=>
            x>=b.L-.5 && y>=b.T-.5 && x<=b.R+.5 && y<=b.B+.5;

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
                if(dock.Kind!=Hull.Dock || !Inside(Buffer(dock),x,y)) continue;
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
            var exit=site.Exit;
            return !known.Blocked(site.Landing.X,site.Landing.Y) && Clear(known,-1,p.X,p.Y,exit.X,exit.Y);
        }

        // Resolve the shore again from the actual position, including a
        // ship stopped after an interrupted trip. No last-order teleport.
        public static bool TryRamp(RidgeMap known,int x,int y,out ShoreSite site)
        {
            site=default;
            return known.Coast!=null && known.Coast.TryLanding(x,y,out site,RidgeCoast.FerryDistance)
                && site.LandingBerth==(x,y);
        }

        // Only an axial trip can use the 11 m slip. An arriving ship turns
        // in open water. A departing ship first backs down that same line.
        private static bool Axial(ShoreSite s,double x,double y) =>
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
                if(dock.Seat!=seat || !RidgeSiting.TryShore(field,dock,out var s) ||
                   !Axial(s,x,y) || !Axial(s,tx,ty)) return false;
            }
            return true;
        }

        public static Stack<(int X,int Y)>? Route(RidgeMap known,int x,int y,int tx,int ty,int seat=-1)=>
            Plan(known,x,y,tx,ty,seat);

        internal static Stack<(int X,int Y)>? Plan(RidgeMap known,double x,double y,int tx,int ty,int seat,
            List<(int L,int T,int R,int B)>? traffic=null)
        {
            var coast=known.Coast;
            if(coast==null || !Navigable(known,tx,ty,seat)) return null;
            var goal=(X:tx,Y:ty);
            (int X,int Y)? reverse=null;
            foreach(var dock in known.Structures)
            {
                if(dock.Kind!=Hull.Dock) continue;
                var box=Buffer(dock);
                (traffic??=new List<(int,int,int,int)>()).Add(box);
                bool start=Inside(box,x,y),end=Inside(box,tx,ty);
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
            var path=coast.Route(reverse?.X??x,reverse?.Y??y,goal.X,goal.Y,traffic);
            if(path==null) return null;
            if(goal!=(tx,ty))
            {
                var inbound=new Stack<(int X,int Y)>();
                inbound.Push((tx,ty));
                var points=path.ToArray();
                for(int i=points.Length-1;i>=0;i--) inbound.Push(points[i]);
                path=inbound;
            }
            if(reverse.HasValue && path.Peek()!=reverse.Value) path.Push(reverse.Value);
            return path;
        }

        internal static bool Slip(RidgeMap map,double x,double y,out ShoreSite site)
        {
            foreach(var d in map.Structures)
                if(d.Kind==Hull.Dock && Inside(Buffer(d),x,y) &&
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
                return true;
            var path=RidgeFleet.Plan(TravelFor(u.Seat),u.X,u.Y,x,y,u.Seat);
            if(path==null) return false;
            if(u.Kind==Hull.Ferry && Post(u) is Quarters q)
                foreach(var rider in q.Guests) rider.Manual=rider.Blocked=false;
            u.Path=path;
            u.TargetX=x;u.TargetY=y;u.Retry=u.Stalled=u.AvoidId=u.Turn=0;
            return true;
        }

        // A hull-sized separation disc sweeps the complete segment. This
        // also protects the launch lane from a boat crossing between ends.
        private static bool HullConflict(Unit other,double x,double y,double tx,double ty)=>
            RidgeFleet.Obstructs(other.X,other.Y,x,y,tx,ty);

        private bool SeaLaunch(Unit dock,ShoreSite site)
        {
            var a=site.Berth;var b=site.Exit;
            if(!RidgeFleet.Clear(CurrentPassages,dock.Seat,a.X,a.Y,b.X,b.Y)) return false;
            foreach(var u in units)
                if(u.Health>0 && RidgeStats.Marine(u.Kind) && HullConflict(u,a.X,a.Y,b.X,b.Y)) return false;
            return true;
        }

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
            if(u.Path?.Count>0) return;
            if(u.State==Work.Land)
            {
                u.State=Work.Idle;
                if(Distance2(u,u.TargetX,u.TargetY)>1 ||
                    !RidgeFleet.TryRamp(CurrentPassages,Round(u.X),Round(u.Y),out var land)) return;
                SetHull(u,-land.DX,-land.DY);
                var q=Post(u);
                if(q!=null) foreach(var g in q.Guests) g.Manual=true;
            }
            else if(RidgeFleet.TryBerth(CurrentPassages,Round(u.X),Round(u.Y),out var berth))
                SetHull(u,-berth.DX,-berth.DY);
        }
    }
}
