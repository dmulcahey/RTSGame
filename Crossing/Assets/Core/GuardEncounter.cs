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

        public static void Approach(Duel game,int first,int second)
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
            var goals=Goals(game,first,second);
            int firstOwner=Owner(game,first).Seat,secondOwner=Owner(game,second).Seat;
            int travel=0;
            void March(int seat,int id)
            {
                var view=game.View(seat);
                var unit=Gun(view,id);
                var goal=goals[seat];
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
                Issue(seat,new Directive(Maneuver.Stance,id,(int)FirePolicy.Hold));
                Issue(seat,new Directive(Maneuver.March,id,goal.X,goal.Y));
            }
            March(firstOwner,first);
            March(secondOwner,second);
            bool Ready(int seat,int id,int target)
            {
                var view=game.View(seat);
                var unit=Gun(view,id);
                var other=view.ReportedContact(target);
                return (unit.X,unit.Y)==goals[seat] && other!=null && other.Health>0 &&
                    view.Layout.FireLine(unit.X,unit.Y,other.X,other.Y);
            }
            // Poll the observations once per simulated second. Preserve every
            // intervening tick and allow for turning and friendly congestion.
            for(int ticks=0;ticks<checked(2*travel+100*Duel.Rate) && game.Winner<0;ticks++)
            {
                game.Step();
                if(game.Tick%Duel.Rate!=0)continue;
                if(Ready(firstOwner,first,second) && Ready(secondOwner,second,first))return;
            }
            throw new InvalidOperationException($"Guards failed to occupy {goals[firstOwner]} and {goals[secondOwner]} under Hold Fire by tick {game.Tick}.");
        }
    }
}
#endif
