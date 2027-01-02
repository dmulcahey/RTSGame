#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // The rig shortens travel to the north and stages a gun. All orders,
        // charges, work, combat, disclosure and receipts use live authority.
        private static void CommandService()
        {
            foreach(int seat in new[]{0,1})
            {
                int rival=1-seat;
                var board=RidgeMap.Generate(68231,seat==1);
                Duel Fresh(Side own, RidgeConfig cfg)
                {
                    Side west=seat==0 ? own : own==Side.FarShore ? Side.Custodians : Side.FarShore;
                    var d=Scenario.Open(Arena.Ridge,west,Side.FarShore,cfg,false,board,0);
                    Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Industrial decision setup");
                    return d;
                }
                foreach(Side faction in new[]{Side.FarShore,Side.Custodians})
                {
                    var opening=Fresh(faction,RidgeConfig.Standard);
                    opening.AskToFound(seat);
                    var defaultWorks=opening.View(seat).HomeWorks;
                    Require(defaultWorks.Phase==SitePhase.Seating && !defaultWorks.Independent && defaultWorks.Quote==0,
                        "Default solo economy stalled");
                    var cfg=Preset((GridField("worksHP"),50),(GridField("worksSeat"),30),
                        (GridField("Heavy.damage"),48),(GridField("siege"),200),
                        (GridField("startAlloy"),100),(GridField("startingWorkers"),1),
                        (GridField("Worker.alloy"),30),(GridField("worksRecovery"),65));
                    var d=Fresh(faction,cfg);
                    string outcome=$"CommandService/seat-{seat}/{faction}";
                    using var gameplay=Scenario.TimedGameplay(d,outcome,casePrefix:"REACH.DuelChecks.CommandService");
                    int actor=Own(d,seat,Hull.Worker).Id;
                    Order(d,seat,Maneuver.Found,0,1);
                    Advance(d,30);
                    var site=d.View(seat).HomeWorks;
                    var door=site.CrewGoal(board,seat,faction,WorksAction.Rebuild);
                    Require(site.Footprint(seat,faction).Distance(door.X,door.Y)==CampusReport.StandOff,
                        "Repair goal missed actual industrial wall");
                    var gun=d.SpanFixture(rival,Hull.Heavy,0,0);
                    var original=Actor(d,rival,gun);
                    Order(d,rival,Maneuver.Stance,gun,(int)FirePolicy.Free);
                    var hidden=d.View(rival).WorksFor(seat).Phase;
                    Require(hidden==SitePhase.None,"Hidden support visible");
                    // A service door is sized for a worker. Put the Heavy
                    // on clear ground that covers the door and the works.
                    var lot=site.Footprint(seat,faction);
                    var attack=Enumerable.Range(0,RidgeSite.ExitCount)
                        .Select(i=>lot.ExitAt(i,board.Scale.Wall(Hull.Heavy)+CampusReport.StandOff))
                        .OrderBy(p=>Battlefield.Length(p.X-door.X,p.Y-door.Y))
                        .First(p=>
                        {
                            var face=site.Face(board,seat,faction,p.X,p.Y);
                            return d.OpenForStage(gun,p.X,p.Y) &&
                                Battlefield.Length(p.X-door.X,p.Y-door.Y)<=cfg.Reach(Hull.Heavy) &&
                                board.FireLine(p.X,p.Y,door.X,door.Y) &&
                                board.FireLine(p.X,p.Y,face.X,face.Y);
                        });
                    d.StageReach(gun,attack);
                    var report=ShelterPacket(d,rival);
                    Require(report.WorksFor(seat).Online,"Attacker never observed the works");
                    d.AskToFound(rival);
                    d.Step();
                    var disabled=d.View(seat).HomeWorks.Phase;
                    int shots=original.Rounds-Actor(d,rival,gun).Rounds;
                    Require(disabled==SitePhase.Disabled && shots==1,"Stationary attacker failed to disable support");
                    // A worker sighting the gun must not pay to recommission.
                    // Use a real, unoccupied witness position on this
                    // bank. The old fixed offset can be a trunk or cliff.
                    int gap=board.Scale.Gap(Hull.Worker,Hull.Heavy);
                    var witness=(from radius in new[]{gap,2*gap,3*gap}
                        from direction in new[]{(1,0),(-1,0),(0,1),(0,-1)}
                        let x=attack.X+direction.Item1*radius
                        let y=attack.Y+direction.Item2*radius
                        where d.OpenForStage(actor,x,y) && board.FireLine(x,y,attack.X,attack.Y)
                        select (x,y)).First();
                    d.StageReach(actor,witness);
                    Require(d.View(seat).Units.Any(u=>u.Id==gun &&
                        RidgeTargeting.Within(board,u,door.X,door.Y,cfg.Reach(u.Kind))),
                        "Service door was not under fire from a visible gun");
                    // Far Shore may also release its free founding
                    // surveyor. Exactly one paid job may consume alloy.
                    d.AskToFound(seat);
                    var danger=d.View(seat);
                    var queue=danger.Units.Where(c=>c.Seat==seat).SelectMany(c=>c.Jobs).ToArray();
                    var paid=queue.Where(j=>j.Alloy>0 || j.Rare>0).ToArray();
                    Require(danger.HomeWorks.Builder==0 && danger.HomeWorks.Quote==0 && danger.Stock==70 &&
                        queue.Length==(faction==Side.FarShore?2:1) &&
                        queue.Count(j=>j.Kind==Hull.Thimble && j.Alloy==0 && j.Rare==0)==(faction==Side.FarShore?1:0) &&
                        paid.Length==1 && paid[0].Kind==Hull.Worker && paid[0].Alloy==30 && paid[0].Rare==0,
                        $"Threatened site took resources reserved for the replacement worker. Seat {seat} {faction}, stock={danger.Stock} " +
                        string.Join(",",danger.Units.SelectMany(c=>c.Jobs.Select(j=>$"{c.Seat}/{c.Id}.{c.Kind}: {j.Kind} {j.Alloy}"))));
                    d.StageReach(gun,(original.X,original.Y));
                    d.StageReach(actor,door);
                    d.AskToFound(seat);
                    var active=d.View(seat);
                    Require(active.Stock==5 && active.HomeWorks.Builder==actor && active.HomeWorks.Quote==65 &&
                        Actor(d,seat,actor).State==Work.Commission,"Missing or overwritten reconstruction");
                    d.AskToFound(seat);
                    Require(d.View(seat).Stock==5 && d.View(seat).HomeWorks.Builder==actor,"Duplicate reconstruction");
                    Order(d,seat,Maneuver.Stop,actor);
                    var released=d.View(seat);
                    Require(released.Stock==70 && released.HomeWorks.Builder==0,"Lost recovery escrow");
                    d.AskToFound(seat);
                    Advance(d,30);
                    var after=ShelterPacket(d,seat);
                    Require(after.HomeWorks.Online && after.HomeWorks.Rack==site.Rack && after.Stock==5 &&
                        after.HomeWorks.Health==50 && after.HomeWorks.Builder==0,"Recovery did not settle once");
                    Scenario.ObserveOutcome(outcome,new
                    {
                        Seat=seat, Faction=faction.ToString(), DefaultPhase=defaultWorks.Phase.ToString(),
                        DefaultIndependent=defaultWorks.Independent, DefaultQuote=defaultWorks.Quote,
                        HiddenPhase=hidden.ToString(), DisabledPhase=disabled.ToString(), Shots=shots,
                        DangerStock=danger.Stock, DangerBuilder=danger.HomeWorks.Builder, DangerQuote=danger.HomeWorks.Quote,
                        Jobs=queue.Length, PaidJobs=paid.Length, PaidHull=paid[0].Kind.ToString(), PaidAlloy=paid[0].Alloy,
                        PaidRare=paid[0].Rare, ActiveStock=active.Stock, Builder=active.HomeWorks.Builder, Worker=actor,
                        ReleaseStock=released.Stock, ReleaseBuilder=released.HomeWorks.Builder, RecoveryOnline=after.HomeWorks.Online,
                        RecoveryStock=after.Stock, RecoveryHealth=after.HomeWorks.Health, RecoveryBuilder=after.HomeWorks.Builder,
                        OriginalRack=site.Rack, RecoveryRack=after.HomeWorks.Rack
                    },casePrefix:"REACH.DuelChecks.CommandService");
                    Console.WriteLine($"PASS seat {seat} {faction} default, visible support shot, unsafe hold, interruption, single 65 reconstruction and release");
                }
                // A ten-unit deposit pays 8 + 2 only after two traversals.
                // The opening can sit on ordinary or prime geology.
                const int reserve=10;
                var empty=Preset((GridField("worksStock"),reserve),(GridField("worksPrime"),reserve),
                    (GridField("worksSeat"),30),
                    (GridField("alloyLoad"),8),
                    (GridField("startAlloy"),0),(GridField("startingWorkers"),1));
                var ore=Fresh(Side.FarShore,empty);
                string courierOutcome=$"CommandService/seat-{seat}/commissioned-courier-8-and-2";
                using var courierGameplay=Scenario.TimedGameplay(ore,courierOutcome,casePrefix:"REACH.DuelChecks.CommandService");
                int worker=Own(ore,seat,Hull.Worker).Id;
                Order(ore,seat,Maneuver.Found,0,1);Advance(ore,30);
                var commissioned=ore.View(seat).HomeWorks;
                Require(commissioned.Online && commissioned.Rack==reserve,
                    $"Seat {seat} courier requires an online {reserve}-unit rack, got {commissioned.Phase}/{commissioned.Rack}");
                var source=commissioned.Ore(board,seat);
                ore.StageReach(worker,(source.X,source.Y+1000));
                ore.AskToFound(seat);
                Require(ore.View(seat).HomeWorks.Builder==worker && Actor(ore,seat,worker).State==Work.Commission,
                    "No claim on nearby finite ore");
                var trips=new List<object>();
                foreach(int balance in new[]{0,8})
                {
                    int amount=balance==0 ? 8 : 2;
                    Until(ore,540,()=>Actor(ore,seat,worker).Cargo==amount,"No northern pickup");
                    ore.AskToFound(seat);
                    var v=ShelterPacket(ore,seat);
                    Require(v.Stock==balance && v.Delivered==balance && v.HomeWorks.Builder==worker &&
                        v.HomeWorks.Rack==reserve-balance-amount,
                        $"Unpaid cargo was stolen or sold early: seat {seat}, stock {v.Stock}/{balance}, " +
                        $"delivered {v.Delivered}/{balance}, builder {v.HomeWorks.Builder}/{worker}, " +
                        $"rack {v.HomeWorks.Rack}/{reserve-balance-amount}");
                    int cargo=Actor(ore,seat,worker).Cargo;
                    Until(ore,395,()=>ore.View(seat).Stock==balance+amount,"No physical delivery");
                    var delivered=ore.View(seat);
                    trips.Add(new { Cargo=cargo, v.Stock, v.Delivered, v.HomeWorks.Builder, v.HomeWorks.Rack,
                        AfterStock=delivered.Stock, AfterDelivered=delivered.Delivered });
                }
                ore.AskToFound(seat);
                var end=ore.View(seat);
                Require(end.Stock==reserve && end.Delivered==reserve && end.HomeWorks.Rack==0 && end.HomeWorks.Builder==0,
                    "Exhausted northern work was repeated");
                Scenario.ObserveOutcome(courierOutcome,new
                {
                    Seat=seat, Worker=worker, InitialRack=commissioned.Rack, Trips=trips, end.Stock, end.Delivered, end.Tick,
                    end.HomeWorks.Rack, end.HomeWorks.Builder
                },casePrefix:"REACH.DuelChecks.CommandService");
                Console.WriteLine($"PASS seat {seat} commissioned courier 8 + 2 at door, no remote credit, no refill");
            }
        }
    }
}
