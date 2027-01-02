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
            var watch=Scenario.Watch(Side.FarShore,cfg,board,0, speed:speed);
            var d=watch.WatchFixture;
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Last post readiness");
            d.Step();
            foreach(int s in new[]{seat,rival}) Order(d,s,Maneuver.Stance,Own(d,s,Hull.Patrol).Id,(int)FirePolicy.Hold);
            int home=Own(d,seat,Hull.Base).Id, guard=Own(d,rival,Hull.Patrol).Id;
            int builder=Own(d,seat,Hull.Worker).Id;
            var headquarters=Own(d,seat,Hull.Base);
            int reach=cfg.Reach(Hull.Patrol);
            var lot=LotPoint(d,seat,builder,Hull.Depot,0,suitable:site=>
                Enumerable.Range(0,RidgeSite.ExitCount).All(i=>
                {
                    var door=RidgeConvoy.Door(site,Hull.Worker,i);
                    return d.OpenProjectStand(Hull.Worker,door.X,door.Y);
                }));
            Order(d,seat,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            var assigned=Actor(d,seat,builder);
            int travel=OrderedTravelTicks(d,seat,builder,(assigned.TargetX,assigned.TargetY));
            Until(d,travel+cfg.Duration(Hull.Depot)+10*Rate,
                ()=>d.View(seat).Units.Any(c=>c.Seat==seat && c.Kind==Hull.Depot && c.BuildTicks==0),
                "No paid replacement stronghold");
            int post=Own(d,seat,Hull.Depot).Id;
            Order(d,seat,Maneuver.HoldPost,post,1);
            Order(d,seat,Maneuver.Shelter,builder,post);
            var resident=Actor(d,seat,builder);
            int boarding=OrderedTravelTicks(d,seat,builder,(resident.TargetX,resident.TargetY));
            Until(d,boarding+Rate,()=>d.View(seat).Residents.Any(r=>r.Id==builder),"Missing last resident");

            // Stage only the opening assault. The same raider has to
            // march between its two firing stands on the surveyed ground.
            var map=d.View(seat).Layout;
            var depot=Actor(d,seat,post);
            (int X,int Y) Stand(Contact target,Contact towards)
            {
                var site=new RidgeSite(target);
                var body=RidgeBody.From(target);
                int distance=(reach+cfg.Reach(Hull.Base))/2;
                return Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>site.ExitAt(i,distance))
                    .Where(p=>d.OpenProjectStand(Hull.Patrol,p.X,p.Y) &&
                        RidgeBody.Point(p.X,p.Y).To(body).Within(map,reach))
                    .OrderBy(p=>Math.Abs(p.X-towards.X)+Math.Abs(p.Y-towards.Y)).First();
            }
            d.StageReach(guard,Stand(headquarters,depot));
            d.Step();
            Order(d,rival,Maneuver.Attack,guard,home);
            d.Step();
            Require(d.View(rival).Events.Any(e=>e.Tick==d.Tick && e.Phase==RidgeEventPhase.Launch &&
                e.Source==guard) && d.View(seat).Units.Any(c=>c.Id==home),"Missing in-flight assault");
            Until(d,RidgeFlightPath.LongestLife,()=>d.View(seat).Events.Any(e=>
                e.Tick==d.Tick && e.Phase==RidgeEventPhase.Impact && e.Target==home && e.Lethal),
                "Last headquarters survived its raid");
            Require(d.Winner<0 && d.View(seat).Units.All(c=>c.Id!=home),"A completed depot did not hold the bank");
            map=d.View(seat).Layout;
            var advance=Stand(depot,Actor(d,rival,guard));
            Scenario.Order(d,rival,new Directive(Maneuver.March,guard,advance.X,advance.Y,flags:OrderFlags.Exact));
            Until(d,OrderedTravelTicks(d,rival,guard,advance)+10*Rate,()=>At(Actor(d,rival,guard),advance),
                "Raider could not approach the last depot");
            Until(d,cfg.Period(Hull.Patrol),()=>d.GuardCooldownForCheck(guard)==0,"Guard could not reload");
            Order(d,seat,Maneuver.Train,post,(int)Hull.Scout);
            var job=Actor(d,seat,post).Jobs.Single();
            OutpostVolley(d,rival,guard,post,job.Duration+job.DeployTicks);
            var before=d.View(seat);
            var site=Actor(d,seat,post);
            Require(site.QueueTicks+site.DeployTicks==1 && site.Jobs.Single().Id==job.Id,"No last-tick job");
            // Watch issues any due orders before resolving the impact.
            // Price new work on an independent pre-impact fork. A paid
            // extra order must not look like a refund or a loss on defeat.
            int authorizedSpend=0;
            if(cfg.AIDue(before.Tick))
            {
                var cut=Scenario.Staged(d.CaptureCheckpoint().Restore());
                cut.ThinkControllers(watch:true);
                var orders=Actor(cut,seat,post).Jobs.ToArray();
                Require(orders.Length>0 && orders[0].Equals(job),"Decision changed the terminal ticket");
                foreach(var extra in orders.Skip(1))
                {
                    Require(extra.Id!=job.Id && extra.Alloy==cfg.Price(extra.Kind),"Incorrect extra ticket charge");
                    authorizedSpend=checked(authorizedSpend+extra.Alloy);
                }
                var pending=cut.View(seat);
                // A new build debits the worker's escrow before a foundation
                // exists. The loss of the last standing site is still fatal.
                foreach(var worker in pending.Units.Where(c=>c.Seat==seat && c.Placement &&
                    c.FoundationId==0 && !before.Units.Any(prior=>prior.Id==c.Id && prior.Placement)))
                {
                    Require(worker.PaidAlloy==cfg.Price(worker.PlannedKind),"Incorrect construction escrow");
                    authorizedSpend=checked(authorizedSpend+worker.PaidAlloy);
                }
                Require(pending.Stock==before.Stock-authorizedSpend,
                    "Unaccounted stock change before last-site defeat");
            }
            // Even a frame with enough credit for three ticks must stop at
            // the losing volley before deployment or a resident evacuation.
            int ticks=speed==10?1:3;
            watch.Advance((10000000L*ticks+speed*Rate-1)/(speed*Rate));
            var final=ShelterPacket(d,seat);
            Require(final.Tick==before.Tick+1 && final.Winner==rival && final.LostCrew==1 &&
                final.Residents.Length==0 && final.Stock==before.Stock-authorizedSpend && final.Evacuated==0 &&
                final.Units.All(c=>c.Id!=post && c.Id!=builder && c.Kind!=Hull.Scout) &&
                final.Events.Any(e=>e.Lethal && e.Target==post && e.Tick==final.Tick) &&
                d.View(rival).LostCrew==0 && !d.Apply(seat,new Directive(Maneuver.CancelJob,post,job.Id)),
                $"Last-site loss at {final.Tick}, winner {final.Winner}, lost {final.LostCrew}, evacuated {final.Evacuated}, " +
                $"stock {final.Stock} after {before.Stock} less {authorizedSpend} authorized before impact");
            Console.WriteLine($"PASS last depot bank {seat} at {speed/10.0}x defeated tick {final.Tick} with resident and ticket {job.Id}");
            return SeatPacket(final);
        }

        private static byte[] OutpostDoors(RidgeMap board,int seat,int speed,string predicate,out OutpostTimingSample sample)
        {
            var cfg=Preset((GridField("startAlloy"),2000),(GridField("startingWorkers"),2),
                (GridField("startingGuards"),0),(GridField("Depot.ticks"),90),(GridField("Tower.ticks"),90),
                (GridField("Worker.ticks"),30),(GridField("Scout.ticks"),30),(GridField("deployTicks"),seat*3),
                (GridField("weatherTicks"),0),(GridField("towerPower"),5));
            var watch=Scenario.Watch(Side.FarShore,cfg,board,0, speed:speed);
            var d=watch.WatchFixture;
            Require(d.Apply(0,Ready) && d.Apply(1,Ready),"Exit readiness");
            int began=d.Tick;
            using var gameplay=Scenario.TimedGameplay(d,$"{predicate}/speed-{watch.SpeedTenths}",casePrefix:"OUTPOST");
            d.Step();
            DuelView V()=>d.View(seat);
            var hands=V().Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).Select(c=>c.Id).ToArray();
            int builder=hands[0],other=hands[1];
            // The first door faces local +X, regardless of the owner's seat.
            (int X,int Y) Vacate(RidgeSite yard)=>yard.ExitAt(0,yard.Scale.Service(Hull.Worker)+6000);
            (int X,int Y) Rally(RidgeSite yard)=>
                yard.ToWorld(yard.LocalHalfX+yard.Scale.Service(Hull.Scout)+8000,-1800);
            // This test exercises all twelve usable release points. Find
            // physical doors for both hulls, plus a clear onward leg.
            var ground=V().Layout;
            bool Walkouts(RidgeSite candidate)
            {
                foreach(int door in Enumerable.Range(0,RidgeSite.ExitCount))
                foreach(var role in new[]{Hull.Worker,Hull.Scout})
                {
                    var p=RidgeConvoy.Door(candidate,role,door);
                    if(ground.Blocked(p.X,p.Y) || !d.OpenProjectStand(role,p.X,p.Y)) return false;
                }
                var built=ground.WithSites(ground.Structures.Append(candidate).ToArray(),ground.Supports);
                bool Clear(Hull kind,(int X,int Y) goal)
                {
                    var exit=RidgeConvoy.Door(candidate,kind,0);
                    return d.OpenProjectStand(kind,goal.X,goal.Y) &&
                        RidgeConvoy.Clear(built,kind,exit.X,exit.Y,goal.X,goal.Y);
                }
                return Clear(Hull.Worker,Vacate(candidate)) && Clear(Hull.Scout,Rally(candidate));
            }
            var lot=LotPoint(d,seat,builder,Hull.Depot,0,suitable:Walkouts);
            Order(d,seat,Maneuver.PlaceDepot,builder,lot.X,lot.Y);
            // Give the two builders independent approaches so the door test
            // starts with both jobs built, without relying on a detour.
            var depot=RidgeSiting.Site(ground,0,seat,Hull.Depot,lot.X,lot.Y,0);
            var builtDepot=ground.WithSites(ground.Structures.Append(depot).ToArray(),ground.Supports);
            var report=V();
            var towerCrew=report.Units.Single(c=>c.Id==other);
            bool TowerApproach(RidgeSite candidate)
            {
                if(candidate.Distance(lot.X,lot.Y)<ground.Scale.Site(Hull.Depot).HalfX+RidgeSite.Access+8000)
                    return false;
                long DistanceSquared((int X,int Y) p)
                {
                    long dx=(long)p.X-towerCrew.X,dy=(long)p.Y-towerCrew.Y;
                    return dx*dx+dy*dy;
                }
                var first=RidgeSiting.WorkFaces(ground,candidate)
                    .Where(p=>!report.Units.Any(u=>u.Id!=other && u.Speed>0 &&
                        Duel.TargetOverlap(Hull.Worker,p.X,p.Y,u.Kind,u.X,u.Y,ground.Scale)))
                    .OrderBy(DistanceSquared).ThenBy(p=>p.X).ThenBy(p=>p.Y)
                    .Select(p=>((int X,int Y)?)p).FirstOrDefault();
                return first is { } face && RidgeSiting.WorkFaces(builtDepot,candidate).Contains(face) &&
                    RidgeConvoy.Clear(builtDepot,Hull.Worker,towerCrew.X,towerCrew.Y,face.X,face.Y);
            }
            var battery=LotPoint(d,seat,other,Hull.Tower,0,suitable:TowerApproach);
            Order(d,seat,Maneuver.PlaceTower,other,battery.X,battery.Y);
            int Walk(int worker)
            {
                var request=Actor(d,seat,worker);
                return OrderedTravelTicks(d,seat,worker,(request.TargetX,request.TargetY));
            }
            int approach=Math.Max(Walk(builder),Walk(other));
            bool Both()=>V().Units.Count(c=>c.Seat==seat && (c.Kind is Hull.Depot or Hull.Tower))==2;
            Until(d,approach+10*Rate,Both,$"Missing yard {lot}/{battery} on {board.Code}");
            Advance(d,Math.Max(Own(d,seat,Hull.Depot).BuildTicks,Own(d,seat,Hull.Tower).BuildTicks));
            Require(Own(d,seat,Hull.Depot).BuildTicks==0 && Own(d,seat,Hull.Tower).BuildTicks==0,
                "Crew did not finish its paid job");
            var post=Own(d,seat,Hull.Depot);
            int id=post.Id;
            Contact Site()=>Actor(d,seat,id);
            Order(d,seat,Maneuver.HoldPost,id,1);
            Order(d,seat,Maneuver.Shelter,builder,id);
            var boarder=Actor(d,seat,builder);
            Until(d,OrderedTravelTicks(d,seat,builder,(boarder.TargetX,boarder.TargetY))+Rate,
                ()=>V().Residents.Any(r=>r.Id==builder && r.Host==id),"Builder did not shelter");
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
                    $"Missing exit {p} at {lot} on bank {seat}");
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
            March(d,seat,worker,Vacate(site));
            Until(d,100,()=>V().Evacuated==1,"Resident failed to use the opened exit");
            Require(At(Actor(d,seat,builder),door) && V().Residents.Length==0,"Evacuation changed crew or exit");
            Order(d,seat,Maneuver.Stop,builder);
            var goal=Rally(site);
            Order(d,seat,Maneuver.Rally,id,goal.X,goal.Y);
            var waiting=Recruit(Hull.Scout);
            Advance(d,waiting.Duration+waiting.DeployTicks+1);
            int balance=V().Stock;
            Require(Site().State==Work.Blocked && Site().Jobs.Single().Id==waiting.Id &&
                waiting.Id!=blocked.Id,"Exit reused an old ticket or overwrote the evacuee");
            Order(d,seat,Maneuver.Shelter,builder,id);
            Until(d,5,()=>Site().Queued==0,"Opening failed to release a paid job");
            var scout=Own(d,seat,Hull.Scout);
            Require(At(scout,RidgeConvoy.Door(site,Hull.Scout,0)) && scout.State==Work.Move && (scout.TargetX,scout.TargetY)==goal &&
                V().Residents.Single().Id==builder && V().Stock==balance,"Recruit moved on birth or paid twice");
            int born=d.Tick;
            int frames=speed==10?3:1;
            for(int i=0;i<frames;i++)
            {
                watch.Advance((30000000L+frames*speed*Rate-1)/(frames*speed*Rate));
                Require(!At(Actor(d,seat,scout.Id),RidgeConvoy.Door(site,Hull.Scout,0)),"Recruit missed its first movement tick");
            }
            Require(d.Tick==born+3 && V().Stock==balance && Site().Queued==0,"Duplicate job or playback drift");
            var packet=SeatPacket(V());
            Until(d,500,()=>At(Actor(d,seat,scout.Id),goal),"Local rally unreachable");
            Console.WriteLine($"PASS outpost jobs bank {seat} at {speed/10.0}x paused, cancelled, occupied {doors.Length} doors, evacuated {builder}, released {scout.Id} tick {born}");
            sample=new OutpostTimingSample(watch.SpeedTenths,began,d.Tick);
            return packet;
        }
    }
}
