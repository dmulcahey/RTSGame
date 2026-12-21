#nullable enable
using System;
using System.Collections.Generic;
using static Crossing.RidgeLayout;

namespace Crossing
{
    // Reconstruct legal point visibility from one seat, including an empty
    // site. A hidden scout still requires the separate detection check.
    public static class RidgeVision
    {
        // The same authorized sources feed exact point tests and the fog
        // texture. A second report on this tick can change any of them.
        public readonly struct Source
        {
            public readonly int Id,X,Y,Radius;
            public readonly bool Elevated,Deployed;

            internal Source(int id,int x,int y,int radius,bool elevated=false,bool deployed=false)
            {
                Id=id; X=x; Y=y; Radius=radius;
                Elevated=elevated; Deployed=deployed;
            }

            public bool Covers(DuelView view,int x,int y)
            {
                long dx=x-X,dy=y-Y;
                var range=new RidgeTactics.SightRange(view.Config,Radius,Elevated);
                return range.Contains(view.Layout,X,Y,x,y,dx*dx+dy*dy) &&
                    view.Layout.FireLine(X,Y,x,y);
            }
        }

        public ref struct Observers
        {
            private readonly DuelView view;
            private int cursor;
            public Observers(DuelView view) { this.view=view; cursor=0; }

            public bool Next(out Source source)
            {
                var units=view.Units;
                while(cursor<units.Length)
                {
                    var u=units[cursor++];
                    if((view.SightMask & (1<<u.Seat))==0 || u.Health<=0 || u.BuildTicks!=0) continue;
                    source=new Source(u.Id,u.X,u.Y,RidgeAdvance.Sight(view,u),true,
                        u.Kind==Hull.Scout && u.Detail.Deployed);
                    return true;
                }
                if(cursor==units.Length)
                {
                    cursor++;
                    int radius=RidgeActions.ShopVision(view.Own,view.HomeWorks,view.Config,view.Tick);
                    if(radius>0)
                    {
                        var p=view.HomeWorks.Point(view.Layout,view.BankOf(view.Seat));
                        source=new Source(0,p.X,p.Y,radius);
                        return true;
                    }
                }
                if(cursor==units.Length+1)
                {
                    cursor++;
                    int relay=RidgeFeature.Service(view.BankOf(view.Seat));
                    if(view.Paired && relay<view.Features.Length && view.Features[relay].Health>0)
                    {
                        var p=view.Layout.ServicePoint(view.BankOf(view.Seat));
                        source=new Source(relay,p.X,p.Y,RidgeTactics.Ambient(view.Config,view.Tick,view.Config.RelaySight));
                        return true;
                    }
                }
                source=default;
                return false;
            }
        }

        public static bool Current(DuelView view,int x,int y)
        {
            if(!view.Config.Fog) return true;
            var observers=new Observers(view);
            while(observers.Next(out var source))
                if(source.Covers(view,x,y)) return true;
            return false;
        }
    }

    // Public route geometry plus the reporting seat's weapon sightings only.
    // Old surveys pair roads and ends. On a free survey, try the direct
    // navigation graph first. Under visible threats try each combination
    // of open feeder and final flank, always including live traffic.
    internal static class FrontierCampus
    {
        internal const int ReactionSeconds=2;
        internal static bool Applies(RidgeMap map,int bank,double x,double y,int tx,int ty) =>
            map.Frontier && Math.Min(y,ty)<MinY && RidgeBridgePermit.BankOf(x)==bank && RidgeBridgePermit.BankOf(tx)==bank;

        // The route solver consumes the same terrain, bank and threat
        // selection from an authorized report or directly from the host.
        internal readonly struct Survey
        {
            internal readonly RidgeMap Layout;
            internal readonly RidgeConfig Config;
            internal readonly int Bank, Hostiles;
            internal readonly Contact[] Units;
            internal Survey(RidgeMap layout,RidgeConfig config,int bank,int hostiles,Contact[] units)
            { Layout=layout; Config=config; Bank=bank; Hostiles=hostiles; Units=units; }
            internal Survey(DuelView v):this(v.Layout,v.Config,v.BankOf(v.Seat),v.HostileMask,v.Units) { }
            internal bool Safe(int speed,double x,double y,Stack<(int X,int Y)> path) =>
                FrontierCampus.Safe(Layout,Config,Hostiles,Units,speed,x,y,path);
        }

        internal static bool Safe(DuelView view,int speed,double x,double y,Stack<(int X,int Y)> path) =>
            new Survey(view).Safe(speed,x,y,path);

        internal static bool Safe(RidgeMap layout,RidgeConfig config,int hostiles,Contact[] contacts,
            int speed,double x,double y,Stack<(int X,int Y)> path)
        {
            foreach(var p in path)
            {
                double dx=p.X-x,dy=p.Y-y;
                foreach(var enemy in contacts)
                {
                    if((hostiles & (1<<enemy.Seat))==0 || enemy.BuildTicks!=0 || enemy.Health<=0 ||
                        config.Damage(enemy.Kind)<=0) continue;
                    double a=enemy.X-x,b=enemy.Y-y;
                    int radius=config.Range(enemy.Kind)+speed*ReactionSeconds;
                    double fraction=Math.Clamp((a*dx+b*dy)/Math.Max(1,dx*dx+dy*dy),0,1);
                    if(layout.WorldScale)
                    {
                        int px=(int)Math.Round(x+fraction*dx),py=(int)Math.Round(y+fraction*dy);
                        if(RidgeTargeting.Within(layout,enemy,px,py,radius)) return false;
                        continue;
                    }
                    a-=fraction*dx; b-=fraction*dy;
                    if(a*a+b*b<=(long)radius*radius) return false;
                }
                x=p.X; y=p.Y;
            }
            return true;
        }

        internal static Stack<(int X,int Y)>? TryPlan(DuelView view,Contact worker,(int X,int Y) goal) =>
            Plan(view,worker.Speed,worker.X,worker.Y,goal.X,goal.Y);

        internal static Stack<(int X,int Y)>? Plan(DuelView view,int speed,double x,double y,int tx,int ty) =>
            Plan(new Survey(view),speed,x,y,tx,ty);

        internal static Stack<(int X,int Y)>? Plan(Survey view,int speed,double x,double y,int tx,int ty,
            List<(int L,int T,int R,int B)>? traffic=null)
        {
            var board=view.Layout;
            bool Crosses(int row) => Math.Min(y,ty)<row-1 && Math.Max(y,ty)>row+1;
            int gate=SouthY-(RidgeMap.ShelfEntry+RidgeMap.OldNorth)/2;
            int spine=SouthY-board.Spine;
            bool fork=board.Frontier && Crosses(gate), flank=board.Frontier && Crosses(spine);
            double best=double.PositiveInfinity;
            Stack<(int X,int Y)>? chosen=null;
            if(board.Wilds)
            {
                var free=board.Route(x,y,tx,ty,traffic);
                if(free!=null && view.Safe(speed,x,y,free)) return free;
                if(!fork && !flank)return null;
            }
            for(int route=0;route<(board.Wilds && fork && flank ? 4 : fork || flank ? 2:1);route++)
            {
                int road=route&1, end=route>=2 ? 1-road : road;
                var blocked=traffic==null ? new List<(int,int,int,int)>() :
                    new List<(int,int,int,int)>(traffic);
                void Close(int a,int b,int row)
                {
                    int l=board.SurveyPoint(view.Bank,a,0).X,r=board.SurveyPoint(view.Bank,b,0).X;
                    blocked.Add((Math.Min(l,r),row,Math.Max(l,r),row));
                }
                if(fork)
                {
                    int other=board.GateRadius(1-road);
                    Close(other-RidgeMap.GateHalf,other+RidgeMap.GateHalf,gate);
                }
                if(flank)
                {
                    if(end==0) Close(RidgeMap.BayOuter,board.FarEdge,spine);
                    else Close(board.NearEdge,RidgeMap.BayInner,spine);
                }
                var path=board.Route(x,y,tx,ty,blocked);
                if(path==null || !view.Safe(speed,x,y,path)) continue;
                double cost=0,sx=x,sy=y;
                foreach(var point in path)
                {
                    double dx=point.X-sx,dy=point.Y-sy;
                    cost+=Math.Sqrt(dx*dx+dy*dy);
                    sx=point.X; sy=point.Y;
                }
                if(cost<best) { best=cost; chosen=path; }
            }
            return chosen;
        }
    }

    public sealed partial class Duel
    {
        // Do not build a complete economy and roster packet during travel.
        // Only today's visible gun centres and the public survey are needed.
        private FrontierCampus.Survey NorthReport(Unit worker,RidgeMap? roads=null)
        {
            var guns=new List<Contact>();
            foreach(var u in units)
                if(Hostile(worker.Seat,u.Seat) && u.Health>0 && u.BuildTicks==0 && Config.Damage(u.Kind)>0 &&
                   RidgeVisible(worker.Seat,u))
                    guns.Add(new Contact { Seat=u.Seat,Kind=u.Kind,Health=u.Health,X=u.MapX,Y=u.MapY,
                        WorldScale=layout.WorldScale,Scale=Scale,Heading=u.Heading,FaceX=u.FaceX,FaceY=u.FaceY });
            return new FrontierCampus.Survey(roads ?? TravelFor(worker.Seat),Config,BankOf(worker.Seat),
                HostileMask(worker.Seat),guns.ToArray());
        }

        private bool NorthernJob(Unit u) => u.Kind==Hull.Worker && u.Duty==Duty.Off && !Committed(u) &&
            (u.State==Work.Commission || u.State==Work.Gather || u.State==Work.Return) &&
            FrontierCampus.Applies(layout,BankOf(u.Seat),u.X,u.Y,u.TargetX,u.TargetY);

        // Committed work takes the ordinary route on both legs. The safety
        // margin remains available to a delegated trip.
        private bool NorthRoute(Unit worker,int tx,int ty)
        {
            // A standing worker has already checked every sample on its fully
            // observed FieldRoute. Never substitute an unexplored alternative.
            if(Committed(worker) || worker.Duty!=Duty.Off ||
                !FrontierCampus.Applies(layout,BankOf(worker.Seat),worker.X,worker.Y,tx,ty))
                return RidgeRoute(worker,tx,ty);
            if(worker.Speed<=0) return false;
            var path=FrontierCampus.Plan(NorthReport(worker),worker.Speed,worker.X,worker.Y,tx,ty);
            if(path==null) return false;
            worker.TargetX=tx; worker.TargetY=ty;
            ResumeNorth(worker,path);
            return true;
        }

        private static void WaitNorth(Unit worker,int tx,int ty)
        {
            worker.Path?.Clear();
            worker.TargetX=tx; worker.TargetY=ty;
            worker.RouteHeld=true; worker.Standby=Standby.Unsafe;
        }

        private static void ResumeNorth(Unit worker,Stack<(int X,int Y)> path)
        {
            worker.Path=path;
            worker.Retry=worker.Stalled=worker.AvoidId=worker.Turn=0;
            worker.RouteHeld=false; worker.Standby=Standby.Ready;
        }

        // A threat appearing after dispatch can invalidate a leg. Keep the
        // quoted escrow, crew, destination and load while waiting for sight
        // to clear, using the existing half-second duty cadence.
        private void ReviewNorth(Unit worker)
        {
            if((Tick+worker.Id)%(Rate/2)!=0 || !NorthernJob(worker) ||
               !worker.RouteHeld && !(worker.Path?.Count>0)) return;
            var report=NorthReport(worker);
            if(!worker.RouteHeld && report.Safe(worker.Speed,worker.X,worker.Y,worker.Path!)) return;
            var alternate=FrontierCampus.Plan(report,worker.Speed,worker.X,worker.Y,worker.TargetX,worker.TargetY);
            if(alternate!=null) ResumeNorth(worker,alternate);
            else WaitNorth(worker,worker.TargetX,worker.TargetY);
        }
    }
}
