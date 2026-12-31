#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Continue the raid from OutpostBank. The surviving builder, hostile
        // guard, restored receiving site and linked study yard stay in play.
        private static void OutpostServices(Duel d,int seat,int lab,Contact post,int worker,int attacker,int node)
        {
            int id=post.Id, forward=seat==0 ? 1 : -1;
            var config=d.Config;
            var site=new RidgeSite(post);
            DuelView V()=>d.View(seat);
            Contact Builder()=>Actor(d,seat,worker);
            Contact Train(Hull kind)
            {
                var start=V();
                Order(d,seat,Maneuver.Train,id,(int)kind);
                var quote=Actor(d,seat,id).Jobs.Single();
                Advance(d,quote.Duration+quote.DeployTicks);
                var end=ShelterPacket(d,seat);
                var recruit=end.Units.Single(c=>c.Seat==seat && c.Kind==kind && start.Units.All(p=>p.Id!=c.Id));
                Require(Enumerable.Range(0,RidgeSite.ExitCount).Any(i=>At(recruit,RidgeConvoy.Door(site,kind,i))) &&
                    end.Stock==start.Stock-quote.Alloy && end.Rare==start.Rare-quote.Rare &&
                    end.Events.All(e=>e.Source!=recruit.Id && e.Target!=recruit.Id),$"{kind} {recruit.Id} at {recruit.X-post.X},{recruit.Y-post.Y} missed its door, fee or birth tick {end.Tick}");
                return recruit;
            }

            Require(!d.Apply(seat,new Directive(Maneuver.Train,id,(int)Hull.Heavy)),"Heavy available before research");
            Order(d,seat,Maneuver.Research,lab,3);
            Advance(d,config.ProjectTicks(3));
            // Retain space for a separate pack hand-off, beyond the
            // workshop frontage. A firing stand can adjoin a cliff.
            var goal=(from dx in new[]{11700,9700,13700,15700}
                      from dy in new[]{3200,1300,5200,7200,0}
                      let p=(X:post.X+dx*forward,Y:post.Y+dy)
                      where d.OpenProjectStand(Hull.Heavy,p.X,p.Y)
                      select p).First();
            Order(d,seat,Maneuver.Rally,id,goal.X,goal.Y);
            var fresh=Train(Hull.Heavy);
            Contact Gun()=>Actor(d,seat,fresh.Id);
            Order(d,1-seat,Maneuver.Attack,attacker,fresh.Id);
            d.Step();
            Require(V().Events.Any(e=>e.Tick==d.Tick && e.Phase==RidgeEventPhase.Launch && e.Source==attacker) &&
                V().Events.Any(e=>e.Tick==d.Tick && e.Source==fresh.Id && e.Target==attacker) &&
                Gun().Rounds==0 && Gun().Health==fresh.Health,"First field exchange did not launch both weapons");
            // Hold suppresses new shots, not an explicit attack order.
            // Cancel that order while the first round remains in flight.
            Order(d,1-seat,Maneuver.Stop,attacker);
            Order(d,1-seat,Maneuver.Stance,attacker,(int)FirePolicy.Hold);
            Order(d,seat,Maneuver.Stance,fresh.Id,(int)FirePolicy.Hold);
            Until(d,RidgeFlightPath.LongestLife,()=>V().Events.Any(e=>e.Tick==d.Tick &&
                e.Phase==RidgeEventPhase.Impact && e.Target==fresh.Id),"Guard shot did not reach the moving Heavy");
            Require(Gun().Health>0 && Gun().Health<fresh.Health && Gun().Rounds==0,
                "The Heavy must be damaged and out of rounds before field service");
            Require((Gun().TargetX,Gun().TargetY)==goal,$"Rally {goal} diverted to {Gun().TargetX},{Gun().TargetY} from {Gun().X},{Gun().Y}");
            int travel=OrderedTravelTicks(d,seat,fresh.Id,goal);
            // Reported coordinates can round to the rally point one tick
            // before movement consumes the final waypoint. Service needs a settled hull.
            Until(d,travel+Duel.Rate,()=>
            {
                var gun=Gun();
                return At(gun,goal) && gun.State==Work.Idle && d.OrderedNorth(gun.Id).Length==0;
            },"Heavy did not settle at its rally");
            int cash=V().Stock;
            Order(d,seat,Maneuver.Resupply,worker,fresh.Id);
            Order(d,seat,Maneuver.Resupply,worker,fresh.Id);
            Require(d.HarvestSample(worker).Receiver==post.Id,"Pack ordered from another site");
            Until(d,800,()=>Builder().AmmoPack>0,"No physical pack");
            var loaded=Builder();
            Require(site.Distance(loaded.X,loaded.Y)<=RidgeSite.Access && V().Layout.Visible(loaded.X,loaded.Y,post.X,post.Y) &&
                Gun().Rounds==0 && V().Stock==cash-config.PackCost,
                $"Pack missed the restored depot at {loaded.X-post.X},{loaded.Y-post.Y}, {site.Distance(loaded.X,loaded.Y)} mm out, or charged {cash-V().Stock} instead of {config.PackCost}");
            Until(d,800,()=>Gun().Rounds>0,"Field pack never arrived");
            var hands=Builder();
            Require(Builder().AmmoPack==0 && Gun().Rounds==config.Magazine &&
                V().Stock==cash-config.PackCost && !At(hands,(loaded.X,loaded.Y)),"Pack moved without its crew");
            int missing=Gun().Maximum-Gun().Health;
            int cycles=(missing+config.RepairAmount-1)/config.RepairAmount;
            int repair=cycles*config.RepairCost;
            cash=V().Stock;
            Order(d,seat,Maneuver.Repair,worker,fresh.Id);
            Until(d,1000,()=>Gun().Health==Gun().Maximum,"Rallied heavy could not be repaired");
            Require(cycles>0 && V().Stock==cash-repair && At(Builder(),(hands.X,hands.Y)),
                "Repair did not use the physical service point or the paid cycles");

            Order(d,seat,Maneuver.Rally,id,post.X+8100*forward,post.Y-7100);
            var guard=Train(Hull.Patrol);
            Order(d,seat,Maneuver.Attack,guard.Id,attacker);
            Until(d,500,()=>V().Wrecks.Any(w=>w.Id==attacker),"No wreck after the raid");
            var wreck=V().Wrecks.Single(w=>w.Id==attacker);
            int scrap=config.Price(Hull.Patrol)*config.SalvagePercent/100;
            Require(wreck.Amount==scrap && wreck.Reusable,"Wrong wreck basis");
            var before=V();
            Order(d,seat,Maneuver.Recover,worker,wreck.Id);
            Until(d,1000,()=>Builder().Scrap!=0,"Wreck never reached the strip crew");
            var salvager=Builder();
            // The wreck and ore have different approaches. Pin the actual
            // unloading face at dispatch. Only the rebuilt depot or its
            // still-operating reserve can satisfy this local recovery.
            int receiver=d.HarvestSample(worker).Receiver;
            var siteForScrap=V().Units.Single(c=>c.Id==receiver && (c.Id==lab || c.Id==post.Id) &&
                c.Seat==seat && c.Kind==Hull.Depot && c.Health>0 && c.BuildTicks==0);
            var destination=(salvager.TargetX,salvager.TargetY);
            Require(salvager.Scrap==scrap && AtFace(siteForScrap,destination) &&
                V().Stock==before.Stock && V().Wrecks.All(w=>w.Id!=attacker),"Premature credit or wrong receiver");
            Until(d,500,()=>V().Salvaged>before.Salvaged,"Scrap never reached the outpost");
            var paid=ShelterPacket(d,seat);
            Require(At(Builder(),destination) && Builder().Scrap==0 &&
                paid.Stock==before.Stock+scrap && paid.Salvaged==before.Salvaged+scrap &&
                paid.AlloyFraction==before.AlloyFraction && paid.Delivered==before.Delivered &&
                !d.Apply(seat,new Directive(Maneuver.Recover,worker,wreck.Id)),"Recycled metal settled incorrectly");

            Order(d,seat,Maneuver.RallyNode,id,node);
            var replacement=Train(Hull.Worker);
            Contact Runner()=>Actor(d,seat,replacement.Id);
            Require(replacement.State==Work.Gather && replacement.NodeId==node,"Visible seam did not dispatch its worker");
            Until(d,1000,()=>Runner().Cargo>0,"Replacement failed to reach the visible seam");
            int take=Runner().Cargo;
            Until(d,1000,()=>Runner().Cargo==0,"Replacement never reached a receiver");
            Require(AtFace(post,(Runner().X,Runner().Y)) && V().Remaining[node]==paid.Remaining[node]-take &&
                V().Delivered>paid.Delivered,"Rallied worker did not resume local extraction");
            Console.WriteLine($"PASS rebuilt depot {id} siege, last round, pack, {cycles} repair cycles, patrol wreck {scrap} to {receiver}, rally to node {node}");
        }
    }
}
