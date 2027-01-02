#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void RaidRecovery()
        {
            foreach (Side west in new[]{Side.FarShore,Side.Custodians})
                for (int seat=0;seat<2;seat++) RaidBank(seat,west);
        }

        private static void RaidBank(int seat,Side west)
        {
            var cfg=RidgeConfig.Standard;
            int other=1-seat;
            var east=west==Side.FarShore ? Side.Custodians : Side.FarShore;
            int civil=(seat==0 ? west : east)==Side.FarShore ? 1 : 2;
            (Duel Game,Func<DuelView,Directive[]> Plan) Opening()
            {
                var map=RidgeMap.Generate(68231,false);
                var d=Scenario.Open(Arena.Ridge,west,east,cfg,false,map);
                d.Think(0);
                d.Think(1);
                d.Step();
                var brain=Duel.TrialOpponent();
                Directive[] Decide(DuelView v)
                {
                    Require(v.Seat==seat && cfg.PlanDue(v.Tick) && v.Tick==d.Tick,"Raid planning frame");
                    var sent=new List<Directive>();
                    brain(v,(owner,order)=>
                    {
                        Require(owner==seat,"Raid controller escaped its bank");
                        if (!d.Apply(owner,order)) return false;
                        sent.Add(order);
                        return true;
                    });
                    return sent.ToArray();
                }

                // A live opening earns both thresholds. Stop just before the
                // first plan that can spend them, even if it chooses a tower.
                var view=d.View(seat);
                while (!view.Units.Any(u=>RidgeAdvance.CanStudy(view,u,civil)))
                {
                    Require(d.Winner<0 && d.Tick<12000,"First study unavailable. "+RaidStatus(view));
                    Decide(view);
                    Advance(d,cfg.ThinkTicks);
                    view=d.View(seat);
                }
                return (d,Decide);
            }

            var (quiet,peace)=Opening();
            var before=quiet.View(seat);
            var frame=SeatPacket(before);
            var control=peace(before);
            var investment=control.FirstOrDefault(o=>o.Action==Maneuver.Research || o.Action==Maneuver.PlaceTower);
            Require(investment.Action==Maneuver.PlaceTower || investment.Action==Maneuver.Research && investment.X==civil,
                "No baseline investment. "+RaidStatus(before));

            // The earlier incursion tests the investment decision alone.
            // Hold the economy, buildings and information before contact fixed.
            var (early,respond)=Opening();
            Require(frame.SequenceEqual(SeatPacket(early.View(seat))),"Unmatched pre-raid opening");
            StageRaider(early,seat,Own(early,seat,Hull.Base));
            StageRaider(early,seat,Own(early,seat,Hull.Depot));
            var urgent=respond(early.View(seat));
            Require(urgent.Any(o=>o.Action==Maneuver.Research && o.X==3-civil) &&
                early.View(seat).Research==3-civil,"No defensive doctrine under pressure. "+RaidStatus(early.View(seat)));

            var (game,plan)=Opening();
            var far=ServiceBay(game.View(other));
            // This control requires both outgoing strikes on the same tick
            // as the attackers' deaths. Use the instant siege weapon.
            int gap=game.Scale.Gap(Hull.Heavy,Hull.Heavy);
            int homeRaid=game.StageLandmarkActor(other,Hull.Heavy,far.X,far.Y);
            int labRaid=game.StageLandmarkActor(other,Hull.Heavy,far.X+gap,far.Y);
            var hidden=game.View(seat);
            string predicate=$"RaidBank/{west}/seat-{seat}";
            using var gameplay=Scenario.TimedGameplay(game,predicate);
            Require(frame.SequenceEqual(SeatPacket(hidden)) && control.SequenceEqual(plan(hidden)),
                "Hidden incursion changed the filtered opening or orders");
            while (game.View(seat).Research==0)
            {
                Require(game.Tick<before.Tick+3000 && game.Winner<0,"No peacetime study. "+RaidStatus(game.View(seat)));
                Advance(game,cfg.ThinkTicks);
                plan(game.View(seat));
            }
            Advance(game,cfg.ThinkTicks);
            var funded=game.View(seat);
            int old=funded.ResearchSite;
            Require(funded.Research==civil && funded.ResearchTicks>0 && funded.ResearchTicks<cfg.ProjectTicks(civil) &&
                funded.StudyPaidAlloy==cfg.ProjectAlloy(civil) && funded.StudyPaidRare==cfg.ProjectRare(civil) &&
                funded.GridPriority==RidgeGrid.Research && !funded.Units.Any(u=>u.Id==homeRaid || u.Id==labRaid),"No active paid project. "+RaidStatus(funded));

            // The same previously hidden siege crews enter two separate firing
            // lanes. Stage one-hit casualties, then resolve only ordinary fire.
            int home=Own(game,seat,Hull.Base).Id;
            StageRaider(game,seat,Actor(game,seat,home),homeRaid);
            StageRaider(game,seat,Actor(game,seat,old),labRaid);
            game.DamagePost(old,1);
            var orders=plan(game.View(seat));
            var defended=game.View(seat);
            Require(defended.GridPriority==RidgeGrid.Defence &&
                orders.Any(o=>o.Action==Maneuver.Attack && o.X==homeRaid) &&
                orders.Any(o=>o.Action==Maneuver.Attack && o.X==labRaid),"Missed simultaneous contact. "+RaidStatus(defended));
            game.Step();
            var lost=game.View(seat);
            string homeFire=RaidVolley(defended,lost,homeRaid,home);
            string labFire=RaidVolley(defended,lost,labRaid,old);
            Require(!lost.Units.Any(u=>u.Id==old) && lost.Units.Any(u=>u.Id==home) &&
                lost.Research==0 && lost.Doctrine==0 && lost.Stock==defended.Stock && lost.Rare==defended.Rare &&
                lost.Stock<cfg.Price(Hull.Patrol) && !game.Apply(seat,new Directive(Maneuver.CancelResearch,old)),
                "Raid did not destroy paid work without refund. "+RaidStatus(lost));
            Console.WriteLine($"PASS {before.Own} bank {seat} {before.Layout.Code} {cfg.Digest} first choice at {before.Tick} " +
                $"{investment.Action} vs " +
                $"{RidgeAdvance.Name(before.Own,3-civil)}, hidden orders matched, lost lab {old} at {lost.Tick} " +
                $"with {funded.ResearchTicks} left and {lost.Stock}/{lost.Rare} stock, HQ {homeFire}, lab {labFire}");
            RaidRebuild(game,lost,plan,old,civil);
            var recovered=game.View(seat);
            Scenario.ObserveOutcome(predicate,new { Seat=seat, West=west.ToString(), Faction=before.Own.ToString(),
                OldLab=old, RaidTick=lost.Tick, EndTick=recovered.Tick, recovered.Doctrine,
                DeliveredAfterRaid=recovered.Delivered-lost.Delivered, RareAfterRaid=recovered.DeliveredRare-lost.DeliveredRare },
                "RIDGE_ROLES.DuelChecks.RaidRecovery");
        }

        private static string RaidStatus(DuelView v) =>
            $"Bank {v.Seat} tick {v.Tick} stock {v.Stock}/{v.Rare} delivered {v.Delivered}/{v.DeliveredRare} " +
            $"study {v.Research}@{v.ResearchSite} left {v.ResearchTicks}, doctrine {v.Doctrine}, " +
            "producers "+string.Join(",",v.Units.Where(u=>u.Seat==v.Seat && RidgeStanding.Producer(u.Kind)).Select(u=>
                $"{u.Id} build {u.BuildTicks} queue {u.Queued}/{u.QueueTicks} blocked {u.BlockedExit}"));

        private static void StageRaider(Duel d,int seat,Contact target,int actor=0)
        {
            int sign=target.Kind==Hull.Base ? 1-2*seat : 2*seat-1;
            var map=d.View(seat).Layout;
            foreach (int dy in new[]{2400,-2400,0,4000,-4000})
            foreach (int dx in new[]{6000,7000,5500})
            {
                int x=target.X+dx*sign,y=target.Y+dy;
                if (!d.OpenProjectStand(Hull.Heavy,x,y) || !map.FireLine(x,y,target.X,target.Y)) continue;
                if (actor==0) actor=d.StageLandmarkActor(1-seat,Hull.Heavy,x,y);
                else d.SetObserverFixture(actor,(x,y));
                Order(d,1-seat,Maneuver.Attack,actor,target.Id);
                d.DamagePost(actor,1);
                return;
            }
            throw new InvalidOperationException($"Bank {seat} no firing lane at {target.Kind} {target.Id}");
        }

        private static string RaidVolley(DuelView paid,DuelView lost,int attacker,int target)
        {
            var volley=lost.Events.Where(e=>e.Tick==paid.Tick+1 && e.Damage>0).ToArray();
            var hits=volley.Where(e=>e.Target==attacker).ToArray();
            int health=paid.Units.Single(u=>u.Id==attacker).Health;
            int assigned=paid.Units.Count(u=>u.Seat==paid.Seat && u.AttackId==attacker);
            int excess=hits.Sum(e=>e.Damage)-health;
            Require(assigned>0 && volley.Any(e=>e.Source==attacker && e.Target==target) &&
                hits.Length>1 && excess>0 && hits.Count(e=>e.Lethal)==1 &&
                !lost.Units.Any(u=>u.Id==attacker || u.AttackId==attacker),
                $"Bank {paid.Seat} tick {lost.Tick} missing raid or retained stale target at {target}");
            foreach (var e in hits)
            {
                var shooter=paid.Units.Single(u=>u.Id==e.Source);
                if (!RidgeStats.Mobile(shooter.Kind)) continue;
                int credits=lost.Units.Single(u=>u.Id==e.Source).Crew.Credits;
                Require(credits==shooter.Crew.Credits+(e.Lethal?1:0),"Duplicate credit for simultaneous fire");
            }
            return $"{assigned} assigned/{hits.Length} hits/{excess} excess";
        }

        // No further staging. Account from the casualty through the bot's
        // own build, hires, second payment, completed study and productive use.
        private static void RaidRebuild(Duel d,DuelView lost,Func<DuelView,Directive[]> plan,int old,int civil)
        {
            var cfg=d.Config;
            int seat=lost.Seat,price=cfg.Price(Hull.Depot),guard=cfg.Price(Hull.Patrol);
            int rebuild=0,hire=0,study=0,lab=0,complete=0,producer=0,ticket=0;
            string use="",delivery="";
            Advance(d,cfg.ThinkTicks-1);
            while (d.Tick<lost.Tick+15000 && d.Winner<0)
            {
                var v=d.View(seat);
                var orders=plan(v);
                var paid=d.View(seat);
                if (rebuild==0 && orders.Any(o=>o.Action==Maneuver.PlaceDepot))
                {
                    rebuild=v.Tick;
                    delivery=$"{lost.Stock}+{v.Delivered-lost.Delivered} delivered, depot {price}";
                    Require(v.Stock==lost.Stock+v.Delivered-lost.Delivered && v.Stock>=price &&
                        paid.Stock==v.Stock-price,"New deliveries did not fund replacement. "+RaidStatus(paid));
                }
                if (study==0 && orders.Any(o=>o.Action==Maneuver.Research))
                {
                    study=v.Tick;
                    lab=paid.ResearchSite;
                    Require(lab!=old && Actor(d,seat,lab).BuildTicks==0 && paid.Research==civil &&
                        paid.ResearchTicks==cfg.ProjectTicks(civil) && paid.Stock==v.Stock-cfg.ProjectAlloy(civil) &&
                        paid.Rare==v.Rare-cfg.ProjectRare(civil) && lost.Rare<cfg.ProjectRare(civil) &&
                        lost.Rare+v.DeliveredRare-lost.DeliveredRare>=cfg.ProjectRare(civil) &&
                        paid.GridPriority==RidgeGrid.Research,"Unpaid or inherited replacement study. "+RaidStatus(paid));
                }
                foreach (var order in orders.Where(o=>o.Action==Maneuver.Train && o.X==(int)Hull.Patrol))
                {
                    var job=Actor(d,seat,order.Unit).Jobs.Last();
                    Require(job.Kind==Hull.Patrol && job.Alloy==guard && job.DonorId==0,"Invalid patrol ticket");
                    if (hire==0)
                    {
                        hire=v.Tick;
                        delivery+=$", patrol {guard} from {v.Stock}";
                        Require(rebuild>0 && paid.Stock==v.Stock-guard &&
                            lost.Stock+v.Delivered-lost.Delivered>=price+guard,
                            "Insufficient delivered income for queue. "+RaidStatus(paid));
                    }
                    if (v.Own==Side.Custodians && v.Doctrine==civil && ticket==0)
                    {
                        Require(job.Duration<cfg.Duration(job.Kind),"Local reserve failed to shorten training");
                        producer=order.Unit;
                        ticket=job.Id;
                        use=$"guard ticket {ticket} quoted {job.Duration} vs {cfg.Duration(job.Kind)}";
                    }
                }
                if (v.Doctrine==civil && complete==0) complete=v.Tick;
                Advance(d,cfg.ThinkTicks);
                var next=d.View(seat);
                if (complete==0) continue;
                if (v.Own==Side.FarShore)
                {
                    // Observe a real delivery by a faster, carrying worker.
                    var worker=paid.Units.FirstOrDefault(u=>u.Seat==seat && u.Kind==Hull.Worker && u.Cargo>0 &&
                        u.CargoKind==0 && u.Speed>cfg.Speed(u.Kind,v.Own) && u.State==Work.Return &&
                        next.Units.Any(w=>w.Id==u.Id && w.Cargo==0 && w.Crew.Credits>u.Crew.Credits));
                    if (worker==null || next.Delivered<=paid.Delivered) continue;
                    use=$"worker {worker.Id} delivered at speed {worker.Speed} vs {cfg.Speed(worker.Kind,v.Own)}";
                }
                else
                {
                    if (ticket==0 || Actor(d,seat,producer).Jobs.Any(j=>j.Id==ticket)) continue;
                    var patrols=paid.Units.Where(u=>u.Seat==seat).SelectMany(u=>u.Jobs).Where(j=>j.Kind==Hull.Patrol);
                    var arrivals=next.Units.Where(u=>u.Seat==seat && u.Kind==Hull.Patrol && !paid.Units.Any(c=>c.Id==u.Id));
                    Require(patrols.Count()==1 && patrols.Single().Id==ticket && arrivals.Count()==1,
                        "Guard queue did not release its own recruit. "+RaidStatus(next));
                    use+=$" deployed guard {arrivals.Single().Id}";
                }

                Require(rebuild>0 && hire>rebuild && study>rebuild && complete-study>=cfg.ProjectTicks(civil),
                    "Missing rebuild, paid queue or research. "+RaidStatus(next));
                Console.WriteLine($"PASS {v.Own} bank {seat} replacement ordered {rebuild}, first patrol {hire}, " +
                    $"{delivery}, lab {lab} restarted {study}, {RidgeAdvance.Name(v.Own,civil)} completed {complete}, {use} by {next.Tick}, " +
                    $"new deliveries {next.Delivered-lost.Delivered}/{next.DeliveredRare-lost.DeliveredRare}");
                return;
            }
            throw new InvalidOperationException($"No recovery after rebuild {rebuild}, hire {hire}, study {study}, " +
                $"complete {complete}, ticket {ticket}. "+RaidStatus(d.View(seat)));
        }
    }
}
