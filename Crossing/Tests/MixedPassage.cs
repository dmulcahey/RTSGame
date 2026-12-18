#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public sealed partial class Duel
    {
        // A read-only trace for the cut. No view allocation on each travel tick.
        internal (int X,int Y) PassageLocation(int id)
        {
            var u=Find(id) ?? throw new InvalidOperationException($"Missing unit {id} at {Tick}");
            int x=Round(u.X), y=Round(u.Y);
            if(CurrentPassages.Blocked(x,y)) throw new InvalidOperationException($"Off road {x},{y} at {Tick}");
            return (x,y);
        }
    }

    public static partial class DuelChecks
    {
        internal static void MixedPassage()
        {
            for (int seat=0;seat<2;seat++)
            foreach (bool fog in new[]{false,true})
            {
                var cfg=RiverSettings(fog);
                var d=Match(cfg);
                var m=d.View(seat).Layout;
                int direction=seat==0 ? 1 : -1;
                int gun=d.SpanFixture(seat,Hull.Heavy,0,-direction*6000);
                int fitter=d.SpanFixture(seat,Hull.Worker,0,-direction*RidgeMap.ApproachOffset);
                int[] group={
                    d.SpanFixture(seat,Hull.Scout,0,-direction*17000,-2400),
                    d.SpanFixture(seat,Hull.Patrol,0,-direction*17000,0),
                    d.SpanFixture(seat,Hull.Heavy,0,-direction*17000,2400)
                };
                (int X,int Y) Goal(int i) => (OriginX+direction*(20000-2100*i),m.MainY);
                // One March per living member is the command stream produced
                // by the formation panel. Stop detaches the slow specialist.
                for(int i=0;i<group.Length;i++) March(d,seat,group[i],Goal(i));
                Order(d,seat,Maneuver.Breach,gun,0);
                Until(d,Duel.Rate*2,()=>d.View(seat).Passages[0].Warning>0,"No acknowledged cut");
                var warning=ShelterPacket(d,seat);
                foreach(int id in group)
                {
                    var c=warning.Units.Single(u=>u.Id==id);
                    Require(c.RouteHeld==fog && (!fog || c.Standby==Standby.Unsafe),
                        $"Seat {seat} member {id} did not respect route knowledge under fog={fog}");
                }
                Order(d,seat,Maneuver.Stop,group[2]);
                var stop=d.PassageLocation(group[2]);
                Advance(d,warning.Passages[0].Warning);
                Require(!d.View(seat).Layout.Open(0),"Cut never took effect");
                if(fog)
                {
                    for(int i=0;i<2;i++)
                    {
                        Require(Actor(d,seat,group[i]).RouteHeld,"Stranded member lost hold status");
                        March(d,seat,group[i],Goal(i));
                    }
                }
                var crossed=new bool[2];
                // Rebuild while the two still on orders are committed to the bypass.
                // Reopening must not revive the stopped unit or replace a new order.
                bool restore=false, finished=false;
                int budget=Duel.Rate*125000/cfg.Speed(Hull.Patrol,d.View(seat).Own);
                for(int t=0;t<budget;t++)
                {
                    d.Step();
                    var a=d.PassageLocation(group[0]);
                    var b=d.PassageLocation(group[1]);
                    Require(d.PassageLocation(group[2])==stop,"Old march revived after Stop");
                    long x=a.X-b.X,y=a.Y-b.Y;
                    Require(x*x+y*y>=1700L*1700,"Scout and patrol crossed through each other");
                    for(int i=0;i<2;i++)
                    {
                        var p=i==0?a:b;
                        if(Math.Abs(p.X-OriginX)>1000) continue;
                        Require(Math.Abs(p.Y-m.BypassY)<=LaneHalfWidth,"Member left bypass while route changed");
                        crossed[i]=true;
                    }
                    if(!restore && crossed[0])
                    {
                        Order(d,seat,Maneuver.Engineer,fitter,0);
                        restore=true;
                    }
                    if(a==Goal(0) && b==Goal(1)) { finished=true;break; }
                }
                var arrived=ShelterPacket(d,seat);
                Require(restore && crossed.All(c=>c) && finished && arrived.Layout.Open(0) &&
                    group.All(id=>!arrived.Units.Single(c=>c.Id==id).RouteHeld),
                    $"Incomplete mixed detour seat={seat}, fog={fog}, positions={d.PassageLocation(group[0])}/{d.PassageLocation(group[1])}");
            }
            Console.WriteLine("PASS mixed cut both banks: private warning, safe bypass or held, manual release, detachment and opening during detour");
        }
    }
}
