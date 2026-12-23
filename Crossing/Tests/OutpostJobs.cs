#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static byte[] OutpostDefeat(RidgeMap board,int seat,int speed)
        {
            var cfg=Preset((GridField("startAlloy"),900),(GridField("startingGuards"),1),
                (GridField("Depot.ticks"),90),(GridField("Scout.ticks"),30),(GridField("deployTicks"),seat*3),
                (GridField("weatherTicks"),0),(GridField("Patrol.rangeMm"),12500),(GridField("Patrol.damage"),48),
                (GridField("guardVsBuilding"),100),(GridField("Base.hp"),30),(GridField("Base.rangeMm"),8000),
                (GridField("Depot.hp"),30));
            int rival=1-seat;
            var watch=Scenario.Watch(Side.FarShore,cfg,board,0, speed:speed, worldScale: false);
            var d=watch.WatchFixture;
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Last post readiness");
            d.Step();
            foreach(int s in new[]{seat,rival}) Order(d,s,Maneuver.Stance,Own(d,s,Hull.Patrol).Id,(int)FirePolicy.Hold);
            int home=Own(d,seat,Hull.Base).Id, guard=Own(d,rival,Hull.Patrol).Id;
            int builder=Own(d,seat,Hull.Worker).Id, forward=seat==0?1:-1;
            var lot=LotPoint(d,seat,builder,Hull.Depot,forward);
            Order(d,seat,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            var flank=(lot.X-4300*forward,lot.Y+5300);
            March(d,rival,guard,flank);
            Until(d,15000,()=>
            {
                var s=d.CrewStepSample(guard,builder);
                return (s.X,s.Y)==flank;
            },"Last post unreachable");
            int post=Own(d,seat,Hull.Depot).Id;
            Order(d,seat,Maneuver.HoldPost,post,1);
            Order(d,seat,Maneuver.Shelter,builder,post);
            Until(d,300,()=>d.View(seat).Residents.Any(r=>r.Id==builder),"Missing last resident");
            Order(d,rival,Maneuver.Attack,guard,home);
            d.Step();
            Require(d.Winner<0 && d.View(seat).Units.All(c=>c.Id!=home),"A completed depot did not hold the bank");
            Order(d,seat,Maneuver.Train,post,(int)Hull.Scout);
            var job=Actor(d,seat,post).Jobs.Single();
            Advance(d,job.Duration+job.DeployTicks-1);
            var before=d.View(seat);
            var site=Actor(d,seat,post);
            Require(site.QueueTicks+site.DeployTicks==1 && site.Jobs.Single().Id==job.Id,"No last-tick job");
            Order(d,rival,Maneuver.Attack,guard,post);
            // Even a frame with enough credit for three ticks must stop at
            // the losing volley before deployment or a resident evacuation.
            int ticks=speed==10?1:3;
            watch.Advance((10000000L*ticks+speed*Rate-1)/(speed*Rate));
            var final=ShelterPacket(d,seat);
            Require(final.Tick==before.Tick+1 && final.Winner==rival && final.LostCrew==1 &&
                final.Residents.Length==0 && final.Stock==before.Stock && final.Evacuated==0 &&
                final.Units.All(c=>c.Id!=post && c.Id!=builder && c.Kind!=Hull.Scout) &&
                final.Events.Any(e=>e.Lethal && e.Target==post && e.Tick==final.Tick) &&
                d.View(rival).LostCrew==0 && !d.Apply(seat,new Directive(Maneuver.CancelJob,post,job.Id)),
                "Last-site loss changed the quote, resident, winner or release tick");
            Console.WriteLine($"PASS last depot bank {seat} at {speed/10.0}x defeated tick {final.Tick} with resident and ticket {job.Id}");
            return SeatPacket(final);
        }

        private static byte[] OutpostDoors(RidgeMap board,int seat,int speed)
        {
            var cfg=Preset((GridField("startAlloy"),2000),(GridField("startingWorkers"),2),
                (GridField("startingGuards"),0),(GridField("Depot.ticks"),90),(GridField("Tower.ticks"),90),
                (GridField("Worker.ticks"),30),(GridField("Scout.ticks"),30),(GridField("deployTicks"),seat*3),
                (GridField("weatherTicks"),0),(GridField("towerPower"),5));
            var watch=Scenario.Watch(Side.FarShore,cfg,board,0, speed:speed, worldScale: false);
            var d=watch.WatchFixture;
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Exit readiness");
            d.Step();
            DuelView V()=>d.View(seat);
            var hands=V().Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            int builder=hands[0],other=hands[1],direction=seat==0?1:-1;
            var lead=Own(d,seat,Hull.Lead);
            March(d,seat,lead.Id,(lead.X,lead.Y-5700));
            var lot=LotPoint(d,seat,builder,Hull.Depot,direction);
            var battery=LotPoint(d,seat,other,Hull.Tower,-direction);
            Order(d,seat,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            Order(d,seat,Maneuver.PlaceTower,other,battery.X,battery.Y);
            Until(d,2000,()=>d.Tick%5==0 && V().Units.Count(c=>c.Seat==seat &&
                (c.Kind is Hull.Depot or Hull.Tower) && c.BuildTicks==0)==2,"Missing depot or tower");
            var post=Own(d,seat,Hull.Depot);
            int id=post.Id;
            Contact Site()=>Actor(d,seat,id);
            Order(d,seat,Maneuver.HoldPost,id,1);
            Order(d,seat,Maneuver.Shelter,builder,id);
            Until(d,200,()=>V().Residents.Any(r=>r.Id==builder && r.Host==id),"Builder did not shelter");
            Job Recruit(Hull kind)
            {
                int wallet=V().Stock;
                Order(d,seat,Maneuver.Train,id,(int)kind);
                var job=Site().Jobs.Single();
                Require(job.Kind==kind && job.Alloy==cfg.Price(kind) && V().Stock==wallet-job.Alloy,
                    "Job quote or debit changed");
                return job;
            }
            void Cancel(Job job)
            {
                int wallet=V().Stock;
                var undo=new Directive(Maneuver.CancelJob,id,job.Id);
                Require(!d.Apply(1-seat,undo) && d.Apply(seat,undo) && !d.Apply(seat,undo),"Invalid ticket cancelled");
                var receipt=ShelterPacket(d,seat);
                Require(receipt.Stock==wallet+job.Alloy && receipt.Cancelled.Id==job.Id && Site().Jobs.Length==0 &&
                    d.View(1-seat).Cancelled.Id==0,"Cancellation paid twice, leaked or changed identity");
            }

            Order(d,seat,Maneuver.Grid,0,RidgeGrid.Defence);
            var held=Recruit(Hull.Scout);
            Advance(d,held.Duration+held.DeployTicks);
            Require(Site().GridHeld==RidgeGrid.Power && Site().QueueTicks==held.Duration &&
                Site().Jobs.Single().Id==held.Id,"Brownout advanced a paid job");
            Order(d,seat,Maneuver.Grid,0,RidgeGrid.Production);
            Advance(d,held.Duration+held.DeployTicks-1);
            Require(Site().QueueTicks+Site().DeployTicks==1,"Hold failed to restore its clocks");
            Cancel(held);
            d.Step();
            Require(V().Units.All(c=>c.Kind!=Hull.Scout),"Cancelled recruit appeared");

            // Occupy every physical exit with actual paid recruits. A resident
            // and a new purchase must each wait for an opening.
            var site=new RidgeSite(post);
            var doors=Enumerable.Range(0,RidgeSite.ExitCount).Select(site.Exit).ToArray();
            foreach(var p in doors)
            {
                Order(d,seat,Maneuver.Rally,id,p.X,p.Y);
                var job=Recruit(Hull.Worker);
                Advance(d,job.Duration+job.DeployTicks);
                Require(Site().Queued==0 && V().Units.Any(c=>c.Kind==Hull.Worker && At(c,p)),
                    $"Missing exit {p} on bank {seat}");
            }
            var blocked=Recruit(Hull.Scout);
            Advance(d,blocked.Duration+blocked.DeployTicks+Rate);
            Require(Site().State==Work.Blocked && Site().Jobs.Single().Id==blocked.Id &&
                !d.Apply(seat,new Directive(Maneuver.CancelJob,id,held.Id)),"Paid ticket lost to blocked doors");
            Cancel(blocked);

            Order(d,seat,Maneuver.Evacuate,id,builder);
            d.Step();
            var trapped=ShelterPacket(d,seat);
            Require(trapped.Residents.Single().Leaving && Site().BlockedExit && trapped.Evacuated==0 &&
                d.View(1-seat).Residents.Length==0,"Blocked evacuation lost or disclosed a resident");
            var door=doors[0];
            int worker=V().Units.Single(c=>At(c,door)).Id;
            March(d,seat,worker,(door.X+direction*6000,door.Y));
            Until(d,100,()=>V().Evacuated==1,"Resident failed to use the opened exit");
            Require(At(Actor(d,seat,builder),door) && V().Residents.Length==0,"Evacuation changed crew or exit");
            Order(d,seat,Maneuver.Stop,builder);
            var goal=(X:door.X+direction*8000,Y:door.Y-1800);
            Order(d,seat,Maneuver.Rally,id,goal.X,goal.Y);
            var waiting=Recruit(Hull.Scout);
            Advance(d,waiting.Duration+waiting.DeployTicks+1);
            int balance=V().Stock;
            Require(Site().State==Work.Blocked && Site().Jobs.Single().Id==waiting.Id &&
                waiting.Id!=blocked.Id,"Exit reused an old ticket or overwrote the evacuee");
            Order(d,seat,Maneuver.Shelter,builder,id);
            Until(d,5,()=>Site().Queued==0,"Opening failed to release a paid job");
            var scout=Own(d,seat,Hull.Scout);
            Require(At(scout,door) && scout.State==Work.Move && (scout.TargetX,scout.TargetY)==goal &&
                V().Residents.Single().Id==builder && V().Stock==balance,"Recruit moved on birth or paid twice");
            int born=d.Tick;
            int frames=speed==10?3:1;
            for(int i=0;i<frames;i++)
            {
                watch.Advance((30000000L+frames*speed*Rate-1)/(frames*speed*Rate));
                Require(!At(Actor(d,seat,scout.Id),door),"Recruit missed its first movement tick");
            }
            Require(d.Tick==born+3 && V().Stock==balance && Site().Queued==0,"Duplicate job or playback drift");
            var packet=SeatPacket(V());
            Until(d,500,()=>At(Actor(d,seat,scout.Id),goal),"Local rally unreachable");
            Console.WriteLine($"PASS outpost jobs bank {seat} at {speed/10.0}x paused, cancelled, occupied {doors.Length} doors, evacuated {builder}, released {scout.Id} tick {born}");
            return packet;
        }
    }
}
