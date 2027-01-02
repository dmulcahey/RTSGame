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
            var survey=PassageBoard(source=>SurveyedTrip.TryDetour(source,out _,out _),
                "two-way mixed detour",firstSeed:1);
            for (int seat=0;seat<2;seat++)
            foreach (bool fog in new[]{false,true})
            {
                var cfg=RiverSettings(fog);
                // Both fog arms use this seat's original fog-off deposit draw.
                var ground=Scenario.Situation.DepositSurvey(survey,$"mixed-passage-seat-{seat}",
                    $"RIDGE_SCENARIOS.DuelChecks.MixedPassage/seat-{seat}",out var source);
                Require(ground.Scale.PhysicalRevision==source.GetProperty("PhysicalRevision").GetString(),
                    "Mixed passage physical profile changed");
                int requested=source.GetProperty("RequestedDraw").GetInt32();
                var d=Scenario.Open(Arena.Ridge,Side.Custodians,Side.FarShore,cfg,survey:ground,deployments:requested);
                CapacityStart(d);
                var homePads=source.GetProperty("HomePads").EnumerateArray().Select(value=>value.GetInt32());
                Require(d.Scale.PhysicalRevision==ground.Scale.PhysicalRevision &&
                    d.StartDraw==source.GetProperty("AssignedDraw").GetInt32() && d.Deployment?.RequestedDraw==requested &&
                    homePads.SequenceEqual(Enumerable.Range(0,2).Select(participant=>d.View(participant).HomePad)) &&
                    d.CheckpointTerrain.SameSurvey(ground) && d.CheckpointTerrain.SameDeposits(ground),
                    "Mixed passage fog variant changed the realized opening");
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
                var formation=MixedFormation(d,m,near.X-direction*2*flank,near.Y,flank) ??
                    throw new InvalidOperationException($"No open mixed formation at approach {near} on {m.Code}, seat {seat}");
                int[] group=formation.Select(p=>d.StageCrossingActor(seat,p.Kind,p.X,p.Y)).ToArray();
                for(int member=0;member<group.Length;member++)
                {
                    int id=group[member];
                    var u=Actor(d,seat,id);
                    var p=formation[member];
                    Require(u.Kind==p.Kind && At(u,(p.X,p.Y)) && RidgeConvoy.Fits(m,u.Kind,u.X,u.Y) && group.All(other=>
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
                string predicate=$"MixedPassage/fog-{(fog?"on":"off")}/seat-{seat}";
                int began=d.Tick;
                using var gameplay=Scenario.TimedGameplay(d,predicate);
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
                ObserveFocusEngineering(nameof(MixedPassage),predicate,new { Seat=seat,Fog=fog,Entry=entry,Backup=backup,
                    Warned=warning.Units.Count(c=>group.Contains(c.Id) && c.RouteHeld),
                    Crossed=crossed.Count(c=>c),Detached=d.PassageLocation(group[2])==stop,
                    Ended=arrived.Tick,Started=began,Arrived=finished,Reopened=arrived.Layout.Open(entry) });
            }
            Console.WriteLine("PASS mixed cut both banks: private warning, safe bypass or held, manual release, detachment and opening during detour");
        }

        private static (Hull Kind,int X,int Y)[]? MixedFormation(Duel d,RidgeMap known,int x,int y,int flank)
        {
            var kinds=new[]{Hull.Scout,Hull.Patrol,Hull.Heavy};
            // Search just the staging area outside the approach. Keep each
            // file intact and try the original placement first.
            foreach(int offset in new[]{0,-1,1,-2,2})
            foreach(int hand in new[]{1,-1})
            {
                var stands=kinds.Select((kind,i)=>(Kind:kind,X:x,Y:y+(offset+hand*(i-1))*flank)).ToArray();
                if(stands.All(p=>RidgeConvoy.Fits(known,p.Kind,p.X,p.Y) && d.OpenProjectStand(p.Kind,p.X,p.Y)))
                    return stands;
            }
            return null;
        }
    }
}
