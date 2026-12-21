#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Compare the same lethal volley one step either side of the handoff.
        // Placement is staged. Commission, damage, sponsor loss, settlement and
        // retry all go through the ordinary authoritative commands and ticks.
        internal static void WorksRecoveryEdges()
        {
            var cfg=Preset((GridField("worksHP"),50),(GridField("worksSeat"),30),
                (GridField("worksRecovery"),65),(GridField("Heavy.damage"),48),(GridField("siege"),200));
            foreach(bool reverse in new[]{false,true})
            foreach(int seat in new[]{0,1})
            foreach(bool before in new[]{true,false})
            {
                int other=1-seat;
                var map=RidgeMap.Generate(reverse ? 731 : 615,reverse);
                var d=Scenario.Open(Arena.Ridge,reverse?Side.Custodians:Side.FarShore,
                    reverse?Side.FarShore:Side.Custodians,cfg,false,map,0, freePlacement:false);
                Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Support readiness");
                var start=d.View(seat);
                int worker=Own(d,seat,Hull.Worker).Id, sponsor=Own(d,seat,Hull.Base).Id;
                int backup=d.ExtraWorks(seat);
                int heavy=d.SpanFixture(other,Hull.Heavy,0,0);
                var safe=Actor(d,other,heavy);
                var job=new Directive(Maneuver.Found,worker,4);
                Require(start.HomeWorks.Phase==SitePhase.Cold && !d.Apply(seat,job),"Premature reconstruction");
                Order(d,seat,Maneuver.Found,0,1);
                Until(d,cfg.WorksSeat+1,()=>d.View(seat).HomeWorks.Online,"Original site never entered service");
                var active=ShelterPacket(d,seat).HomeWorks;
                var door=active.Door(map,seat);
                Require(active.Committed && active.Rack>0 && !map.Blocked(door.X,door.Y),"Service door blocked");
                Require(d.View(other).WorksFor(seat).Phase==SitePhase.None &&
                    !d.Apply(other,new Directive(Maneuver.Found,heavy,5)),"Unknown worksite was targetable");
                d.StageReach(heavy,door);
                var observed=ShelterPacket(d,other).WorksFor(seat);
                Require(observed.Online && observed.Rack==0 && observed.Quote==0 &&
                    observed.Builder==0 && observed.Left==0,"Missing visible target or private service leak");
                Order(d,other,Maneuver.Found,heavy,5);
                d.Step();
                var hit=d.View(seat).HomeWorks;
                Require(hit.Phase==SitePhase.Disabled && hit.Committed && hit.Health==0 &&
                    Actor(d,other,heavy).Rounds==safe.Rounds-1,"Legal face shot failed or spent incorrect ammunition");
                d.StageReach(heavy,(safe.X,safe.Y));
                Require(d.View(other).WorksFor(seat).Phase==SitePhase.None,"Remote camera retained a hidden site");
                d.StageReach(worker,door);
                int balance=d.View(seat).Stock;
                Require(!d.Apply(other,job) && d.Apply(seat,job) && !d.Apply(seat,job),"Recovery owner or duplicate payment");
                Advance(d,cfg.WorksSeat-1);
                var progress=ShelterPacket(d,seat);
                Require(progress.HomeWorks.Phase==SitePhase.Rebuilding && progress.HomeWorks.Left==1 &&
                    progress.HomeWorks.Quote==cfg.WorksRecovery && progress.HomeWorks.Builder==worker &&
                    progress.Stock==balance-cfg.WorksRecovery,"Wrong recovery fee, deadline or claimant");
                if(!before) d.Step();
                d.DamagePost(sponsor,1);
                int gun=d.ReachSiege(sponsor);
                Order(d,other,Maneuver.Attack,gun,sponsor);
                d.Step();
                var lost=ShelterPacket(d,seat);
                Require(lost.Winner<0 && lost.Events.Any(ev=>ev.Target==sponsor && ev.Lethal) &&
                    lost.Units.Any(c=>c.Id==backup) && lost.Units.All(c=>c.Id!=sponsor) &&
                    lost.HomeWorks.Builder==0 && lost.HomeWorks.Quote==0,"Missing sponsor casualty or unreleased worker");
                if(before)
                {
                    Require(lost.HomeWorks.Phase==SitePhase.Disabled && lost.Stock==balance &&
                        lost.HomeWorks.Left==0 && Actor(d,seat,worker).State!=Work.Commission,
                        "Interrupted order finished, stranded its worker or kept payment");
                    Require(!d.Apply(seat,new Directive(Maneuver.Found,0,3)) && d.Apply(seat,job),
                        "Second refund or surviving producer cannot sponsor recovery");
                    Advance(d,cfg.WorksSeat-1);
                    Require(d.View(seat).HomeWorks.Left==1,"Interrupted work transferred progress");
                    d.Step();
                }
                var final=ShelterPacket(d,seat);
                Require(final.HomeWorks.Online && final.HomeWorks.Health==active.Max &&
                    final.HomeWorks.Radial==active.Radial && final.HomeWorks.Rack==active.Rack &&
                    final.Stock==balance-cfg.WorksRecovery && !d.Apply(seat,job),
                    "Rebuilt twice, refilled, relocated, lost the restored site or paid an incorrect amount");
                d.StrikeSite(backup);
                d.Step();
                Require(d.View(seat).Winner==other,"A support facility counted as a surviving command structure");
            }
            Console.WriteLine("PASS both banks and factions: unseen refusal, legal site hit, sponsor destroyed just before or after recovery, refund, fresh retry and last command loss");
        }
    }
}
