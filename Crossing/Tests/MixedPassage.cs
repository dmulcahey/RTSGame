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
                MixedPassageArm(seat, fog);
            Console.WriteLine("PASS mixed cut both banks: private warning, safe bypass or held, manual release, detachment and opening during detour");
        }

        internal sealed record MixedPassageArmOutputs();

        private static void MixedPassageArm(int seat, bool fog)
        {
            string __preparedRecipe=(seat,fog) switch
            {
                (0,false) => "mixed-passage-arm-0-false",
                (0,true) => "mixed-passage-arm-0-true",
                (1,false) => "mixed-passage-arm-1-false",
                (1,true) => "mixed-passage-arm-1-true",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<MixedPassageArmOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var cfg=d.Config;
            var m=d.View(seat).Layout;
            Require(SurveyedTrip.TryDetour(m,out int entry,out int backup),"Occupied mixed detour unavailable");
            int direction=seat==0 ? 1 : -1;
            int gun=d.SpanFixture(seat,Hull.Heavy,entry,-direction*6000);
            var service=CrewStand(m,entry,seat);
            int fitter=d.StageCrossingActor(seat,Hull.Worker,service.X,service.Y);
            // The largest vehicle sets the file spacing. A 2.4 m file
            // wedged the Guard inside the Heavy's swept clearance at
            // tick zero, before a cut could exercise any travel.
            int flank=m.Scale.Gap(Hull.Heavy,Hull.Heavy);
            var near=m.Approach(entry,seat);
            var far=m.Approach(entry,1-seat);
            int start=near.X-direction*2*flank;
            int[] group={
                d.StageCrossingActor(seat,Hull.Scout,start,near.Y+(-flank)),
                d.StageCrossingActor(seat,Hull.Patrol,start,near.Y+(0)),
                d.StageCrossingActor(seat,Hull.Heavy,start,near.Y+(flank))
            };
            foreach(int id in group)
            {
                var u=Actor(d,seat,id);
                Require(RidgeConvoy.Fits(m,u.Kind,u.X,u.Y) && group.All(other=>
                {
                    if(other==id) return true;
                    var v=Actor(d,seat,other);
                    long dx=u.X-v.X,dy=u.Y-v.Y,gap=m.Scale.Gap(u.Kind,v.Kind);
                    return dx*dx+dy*dy>=gap*gap;
                }),$"Invalid mixed crossing formation at {u.Kind} {id}");
            }
            (int X,int Y) Goal(int i) => (far.X+direction*(3-i)*flank,far.Y);
            // One March per living member is the command stream produced
            // by the formation panel. Stop detaches the slow specialist.
            for(int i=0;i<group.Length;i++) March(d,seat,group[i],Goal(i));
            Order(d,seat,Maneuver.Breach,gun,entry);
            Until(d,Duel.Rate*2,()=>d.View(seat).Passages[entry].Warning>0,"No acknowledged cut");
            var warning=ShelterPacket(d,seat);
            foreach(int id in group)
            {
                var c=warning.Units.Single(u=>u.Id==id);
                Require(c.RouteHeld==fog && (!fog || c.Standby==Standby.Unsafe),
                    $"Seat {seat} {c.Kind} {id} did not respect route knowledge under fog={fog}: "+
                    $"{c.State}/{c.Standby} held={c.RouteHeld} at {(c.X,c.Y)} to {(c.TargetX,c.TargetY)}, corners {string.Join(';',d.OrderedNorth(id))}");
            }
            Order(d,seat,Maneuver.Stop,group[2]);
            var stop=d.PassageLocation(group[2]);
            Advance(d,warning.Passages[entry].Warning);
            Require(!d.View(seat).Layout.Open(entry),"Cut never took effect");
            // The breach gun occupies the surviving ramp. Clear it by
            // order before the worker rebuilds the original landing.
            var refuge=(X:near.X-direction*2*flank,Y:near.Y-RidgeMap.BridgeHalfWidth-flank);
            March(d,seat,gun,refuge);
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
            for(int i=0;i<2;i++)
            {
                var u=d.PassageLocation(group[i]);
                Require(Duel.CrossesDeck(m,backup,u.X,u.Y,d.OrderedNorth(group[i])),
                    $"No surveyed detour for {group[i]} at {u}");
            }
            int budget=Enumerable.Range(0,2).Max(i=>OrderedTravelTicks(d,seat,group[i],Goal(i)))+
                cfg.BridgeTicks(d.View(seat).Own,false)+Duel.Rate;
            for(int t=0;t<budget;t++)
            {
                d.Step();
                var a=d.PassageLocation(group[0]);
                var b=d.PassageLocation(group[1]);
                Require(d.PassageLocation(group[2])==stop,"Old march revived after Stop");
                long x=a.X-b.X,y=a.Y-b.Y;
                long gap=m.Scale.Gap(Hull.Scout,Hull.Patrol);
                Require(x*x+y*y>=gap*gap,"Scout and patrol crossed through each other");
                for(int i=0;i<2;i++)
                {
                    var p=i==0?a:b;
                    Require(!m.OnFailedSection(entry,p.X,p.Y),"Member took the reopened main span");
                    if(!m.OnFailedSection(backup,p.X,p.Y)) continue;
                    Require(m.TidalSupport(p.X,p.Y,out var h) && h==m.Deck(backup).Height(p.X,p.Y),
                        "Member left the surveyed deck while the route changed");
                    crossed[i]=true;
                }
                if(!restore && crossed[0])
                {
                    Order(d,seat,Maneuver.Engineer,fitter,entry);
                    restore=true;
                }
                if(a==Goal(0) && b==Goal(1)) { finished=true;break; }
            }
            var arrived=ShelterPacket(d,seat);
            Require(restore && crossed.All(c=>c) && finished && arrived.Layout.Open(entry) &&
                group.All(id=>!arrived.Units.Single(c=>c.Id==id).RouteHeld),
                $"Incomplete mixed detour seat={seat}, fog={fog}, positions={d.PassageLocation(group[0])}/{d.PassageLocation(group[1])}, "+
                $"crossed={crossed[0]}/{crossed[1]} restore={restore} open={arrived.Layout.Open(entry)} "+
                $"gun={d.PassageLocation(gun)} fitter={d.PassageLocation(fitter)} {Actor(d,seat,fitter).Standby}");
        }
    }
}
