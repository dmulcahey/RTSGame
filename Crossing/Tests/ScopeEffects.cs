#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal sealed record RawPreparationMarker8cf5418ccb5adb31(int Slow);
        internal sealed record RawPreparationMarker3c1dcaa546eea3f0();

        private static void ScopeEffects()
        {
            var cfg=Preset((GridField("frontalGuard"),0),(GridField("flankExposure"),0));
            bool Suitable(RidgeMap m,int id)
            {
                if(!m.Open(id) || m.SpanNearY(id)!=m.SpanFarY(id) || m.SpanHalfLength(id)<=4500) return false;
                int x=m.SpanX(id),y=m.SpanY(id);
                return RidgeConvoy.Clear(m,Hull.Patrol,x-4500,y,x+4000,y) &&
                    RidgeConvoy.Fits(m,Hull.Heavy,x+4000,y) && m.FireLine(x-4500,y,x+4000,y);
            }
            var survey=PassageBoard(m=>Enumerable.Range(0,m.PublicCount).Any(id=>Suitable(m,id)),
                "straight sight and scoped movement");
            int deck=Enumerable.Range(0,survey.PublicCount).First(id=>Suitable(survey,id));
            var d=CrossingMatch(survey,cfg,solo:true);
            int guard=d.SpanFixture(0,Hull.Patrol,deck,-4500);
            int heavy=d.SpanFixture(1,Hull.Heavy,deck,4000);
            int neighbour=Own(d,0,Hull.Patrol).Id;
            Order(d,0,Maneuver.Stance,guard,(int)FirePolicy.Free);
            d.Step();
            var first=CompleteGuardStrike(d,0,guard,heavy);
            Require(first.Damage==9 && Actor(d,1,heavy).Health==171,"Control volley");
            ChangeActor(d,guard,"Patrol.rangeMm",8000);
            ChangeActor(d,guard,"Patrol.periodTicks",15);
            ChangeActor(d,guard,"Patrol.damage",10);
            var packet=ShelterPacket(d,0);
            var tuned=packet.Units.Single(u=>u.Id==guard);
            Require(tuned.Period==15 && tuned.Reach==8000 && tuned.Damage==10 &&
                tuned.ActorStats![GridField("Patrol.damage")]==10 &&
                packet.Units.Single(u=>u.Id==neighbour).Damage==5 &&
                d.View(1).Units.Single(u=>u.Id==guard).ActorStats==null,"Personal preview or visibility");
            Advance(d,31);
            Require(Actor(d,1,heavy).Health==171,"Personal range ineffective");
            ChangeActor(d,guard,"Patrol.rangeMm",9000);
            // The period governs launch cadence. Damage belongs to the
            // later swept contact and must be linked to that launch.
            int launch=d.Tick+1;
            for(int i=0;i<2;i++)
            {
                int before=171-18*i;
                while(d.Tick<launch-1)
                {
                    d.Step();
                    Require(Actor(d,1,heavy).Health==before && d.View(0).Events.All(e=>
                        e.Tick!=d.Tick || e.Source!=guard || e.Phase!=RidgeEventPhase.Launch),
                        "Early personal follow-up");
                }
                d.Step();
                var shot=d.View(0).Events.Single(e=>e.Tick==launch && e.Source==guard && e.Phase==RidgeEventPhase.Launch);
                Require(Actor(d,1,heavy).Health==before && shot.Damage==0,"Personal damage applied on launch");
                Until(d,RidgeFlightPath.LongestLife,()=>d.View(0).Events.Any(e=>
                    e.Phase==RidgeEventPhase.Impact && e.LaunchSerial==shot.Serial),"Personal shot missed");
                var hit=d.View(0).Events.Single(e=>e.Phase==RidgeEventPhase.Impact && e.LaunchSerial==shot.Serial);
                Require(hit.Tick>launch && hit.Target==heavy && hit.Damage==18 &&
                    Actor(d,1,heavy).Health==before-18,"Personal volley damage ignored");
                launch+=15;
            }

            // Independent approaches on the same straight deck. The two
            // destinations and swept runs remain disjoint.
            var travel=CrossingMatch(survey,cfg,solo:true);
            const int run=4000;
            int slow=travel.SpanFixture(0,Hull.Patrol,deck,-run);
            int fast=travel.SpanFixture(0,Hull.Patrol,deck,run);
            travel.Step();
            ChangeActor(travel,slow,"Patrol.speedMm",600);
            var v=ShelterPacket(travel,0);
            Require(v.Units.Single(c=>c.Id==slow).Speed==600 && v.Units.Single(c=>c.Id==fast).Speed==1500,"Personal speed display");
            var map=v.Layout;
            bool Advanced(int id,int side,int mm)
            {
                var actor=Actor(travel,0,id);
                return actor.X==map.SpanX(deck)+side*(run-mm) && actor.Y==map.SpanY(deck);
            }
            Require(Advanced(slow,-1,0) && Advanced(fast,1,0),"Scoped travel missed a surveyed crossing");
            Order(travel,0,Maneuver.March,slow,map.SpanX(deck)-run/2,map.SpanY(deck));
            Order(travel,0,Maneuver.March,fast,map.SpanX(deck)+run/2,map.SpanY(deck));
            Advance(travel,Duel.Rate);
            Require(Advanced(slow,-1,600) && Advanced(fast,1,1500),
                "Speed differs from independent one-second displacement");
            if (Scenario.Situation.WantsPreparationMarker("raw-scopeeffects-8cf5418ccb5adb31"))
                Scenario.Situation.MarkPreparation("raw-scopeeffects-8cf5418ccb5adb31",travel,new RawPreparationMarker8cf5418ccb5adb31(slow));
            Require(!travel.Apply(0,new Directive(Maneuver.TuneActor,slow,RidgeScope.Pack(GridField("startAlloy"),500),travel.ConfigRevision)),"Role gained setup control");
            if (Scenario.Situation.WantsPreparationMarker("raw-scopeeffects-3c1dcaa546eea3f0"))
                Scenario.Situation.MarkPreparation("raw-scopeeffects-3c1dcaa546eea3f0",travel,new RawPreparationMarker3c1dcaa546eea3f0());
            Require(!travel.Apply(0,new Directive(Maneuver.TuneFuture,GridField("Lead.hp"),350,travel.ConfigRevision)),
                "Unique lead accepted an unusable future rule");
            Console.WriteLine("PASS scoped 8/9 m gun, 18 HP, 15 tick intervals, independent 600 vs 1500 mm in one simulation second");
        }
    }
}
