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
            {
                var map=RidgeMap.Generate(reverse ? 731 : 615,reverse);
                foreach(int seat in new[]{0,1})
                foreach(bool before in new[]{true,false})
                {
                    int other=1-seat;
                    var d=Scenario.Open(Arena.Ridge,reverse?Side.Custodians:Side.FarShore,
                        reverse?Side.FarShore:Side.Custodians,cfg,false,map,0);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Support readiness");
                    var reports=new SeatReceiver();
                    DuelView Report()
                    {
                        reports.Read(d.View(seat),out var decoded);
                        return decoded;
                    }
                    var start=d.View(seat);
                    int worker=Own(d,seat,Hull.Worker).Id, sponsor=Own(d,seat,Hull.Base).Id;
                    int backup=d.FrontierDepot(seat).Id;
                    int heavy=d.SpanFixture(other,Hull.Heavy,0,0);
                    var safe=Actor(d,other,heavy);
                    var job=new Directive(Maneuver.Found,worker,4);
                    Require(start.HomeWorks.Phase==SitePhase.Cold && !d.Apply(seat,job),"Premature reconstruction");
                    Order(d,seat,Maneuver.Found,0,1);
                    Until(d,cfg.WorksSeat+1,()=>d.View(seat).HomeWorks.Online,"Original site never entered service");
                    var active=Report().HomeWorks;
                    var lot=active.Footprint(seat,start.Own);
                    var apron=lot.ToWorld(0,lot.LocalHalfY+CampusReport.StandOff);
                    Require(active.Committed && active.Rack>0 && !map.Blocked(apron.X,apron.Y),"Service door blocked");
                    Require(d.View(other).WorksFor(seat).Phase==SitePhase.None &&
                        !d.Apply(other,new Directive(Maneuver.Found,heavy,5)),"Unknown worksite was targetable");
                    // The service apron supports a worker. The gun needs
                    // its own footprint and a clear shot to an actual face.
                    var attack=Enumerable.Range(0,RidgeSite.ExitCount)
                        .Select(i=>lot.ExitAt(i,map.Scale.Wall(Hull.Heavy)+CampusReport.StandOff))
                        .First(p=>
                        {
                            var face=active.Face(map,seat,start.Own,p.X,p.Y);
                            return d.OpenForStage(heavy,p.X,p.Y) &&
                                map.FireLine(p.X,p.Y,face.X,face.Y);
                        });
                    d.StageReach(heavy,attack);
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
                    var service=RidgeSiting.WorkFaces(d.View(seat).Layout,lot)
                        .Prepend(apron)
                        .First(p=>lot.Distance(p.X,p.Y)<=CampusReport.StandOff+1 &&
                            d.OpenForStage(worker,p.X,p.Y));
                    d.StageReach(worker,service);
                    int balance=d.View(seat).Stock;
                    Require(!d.Apply(other,job) && d.Apply(seat,job) && !d.Apply(seat,job),"Recovery owner or duplicate payment");
                    void LastStep()
                    {
                        // The assigned face may be around the corner from
                        // the service apron. Recovery starts on contact.
                        Require(d.View(seat).HomeWorks.Left==cfg.WorksSeat,"Recovery carried progress");
                        int walk=(int)Math.Ceiling(2d*(lot.HalfX+lot.HalfY)*Duel.Rate/
                            cfg.Speed(Hull.Worker,start.Own));
                        Until(d,walk+Duel.Rate,()=>d.View(seat).HomeWorks.Left<cfg.WorksSeat,
                            $"No legal repair contact {map.Code} seat {seat}");
                        Require(d.View(seat).HomeWorks.Left==cfg.WorksSeat-1,"Missed first repair tick");
                        Advance(d,cfg.WorksSeat-2);
                    }
                    LastStep();
                    var progress=Report();
                    Require(progress.HomeWorks.Phase==SitePhase.Rebuilding && progress.HomeWorks.Left==1 &&
                        progress.HomeWorks.Quote==cfg.WorksRecovery && progress.HomeWorks.Builder==worker &&
                        progress.Stock==balance-cfg.WorksRecovery,
                        $"Wrong recovery {map.Code} seat {seat}: {progress.HomeWorks.Phase} ticks={progress.HomeWorks.Left} builder={progress.HomeWorks.Builder} stock={progress.Stock}/{balance}");
                    if(before)
                    {
                        Order(d,seat,Maneuver.Found,0,(int)WorksAction.Cancel);
                        var cancelled=d.View(seat);
                        Require(cancelled.HomeWorks.Phase==SitePhase.Disabled && cancelled.Stock==balance &&
                            cancelled.HomeWorks.Left==0 && Actor(d,seat,worker).State!=Work.Commission,
                            "Cancellation completed, stranded the worker or kept payment");
                        Require(!d.Apply(seat,new Directive(Maneuver.Found,0,(int)WorksAction.Cancel)) &&
                            d.Apply(seat,job) && d.View(seat).Stock==balance-cfg.WorksRecovery,
                            "Duplicate refund or unpaid retry");
                        LastStep();
                        Require(d.View(seat).HomeWorks.Left==1,"Interrupted work transferred progress");
                    }
                    else d.Step();
                    d.DamagePost(sponsor,1);
                    int gun=d.StageSiege(sponsor);
                    Order(d,other,Maneuver.Attack,gun,sponsor);
                    d.Step();
                    var lost=Report();
                    Require(lost.Winner<0 && lost.Events.Any(ev=>ev.Target==sponsor && ev.Lethal) &&
                        lost.Units.Any(c=>c.Id==backup) && lost.Units.All(c=>c.Id!=sponsor) &&
                        lost.HomeWorks.Builder==0 && lost.HomeWorks.Quote==0,"Missing sponsor casualty or unreleased worker");
                    // Completion survives a producer change. The other
                    // sponsor is recorded in the same authoritative step.
                    Require(lost.HomeWorks.Online && lost.Stock==balance-cfg.WorksRecovery &&
                        lost.HomeWorks.Left==0 && Actor(d,seat,worker).State!=Work.Commission,
                        "Lost the funded project, double charged or stranded the worker");
                    Require(lost.HomeWorks.Online && lost.HomeWorks.Health==active.Max &&
                        lost.HomeWorks.Radial==active.Radial && lost.HomeWorks.Rack==active.Rack &&
                        lost.Stock==balance-cfg.WorksRecovery && !d.Apply(seat,job),
                        "Rebuilt twice, refilled, relocated, lost the restored site or paid an incorrect amount");
                    d.StrikeSite(backup);
                    d.Step();
                    Require(d.View(seat).Winner==other,"A support facility counted as a surviving command structure");
                }
            }
            Console.WriteLine("PASS both banks and factions: unseen refusal, legal site hit, sponsor destroyed just before or after recovery, cancellation refund, funded retry and last command loss");
        }
    }
}
