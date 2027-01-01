#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    // Fixture only. Set up occupied exits and move a threat across the sight
    // boundary without a full opening. Orders and results use the player API.
    public sealed partial class Duel
    {
        internal void SetObserverFixture(int id, (int X,int Y) p)
        {
            var __semanticPoint = Scenario.SemanticSetup.Before(this);
            SetObserverFixtureSemanticCore(id, p);
            if (__semanticPoint != null)
                Scenario.SemanticSetup.RecordGenerated(__semanticPoint, this, (tick, cursor, sha) =>
                    new Scenario.SetObserverFixturePreparation(tick, cursor, sha, id, p.X, p.Y));
        }

        private void SetObserverFixtureSemanticCore(int id, (int X,int Y) p)
        {
            using var edit = new Scenario.Edit(this);
            var u=Find(id)!;
            if (layout.Blocked(p.X,p.Y)) throw new InvalidOperationException("Fixture point is blocked");
            u.X=p.X; u.Y=p.Y;
            RidgeStop(u);
        }
    }

    public static partial class DuelChecks
    {
        internal static void StandingInteractions()
        {
            for (int seat=0;seat<2;seat++)
            {
                BlockReplacement(seat);
                GuardSight(seat);
                ServiceAgain(seat);
            }
            Console.WriteLine("PASS both seats: one blocked replacement and new rally, guard sight loss, interrupted service and fresh damage");
        }

        internal sealed record BlockReplacementOutputs();

        private static void BlockReplacement(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "block-replacement-0",
                1 => "block-replacement-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<BlockReplacementOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            int hq=Own(d,seat,Hull.Base).Id, yard=d.FrontierDepot(seat).Id;
            var home=new RidgeSite(Actor(d,seat,hq));
            var opening=d.View(seat);
            var field=opening.Layout;
            // Walk straight out of an outer door until the posted guard is
            // one millimetre beyond a full Guard gap. The longer line to a
            // muster may run through the original workers or other plugs.
            int release=field.Scale.Gap(Hull.Patrol,Hull.Patrol)+1;
            bool Free((int X,int Y) door,(int X,int Y) goal) =>
                RidgeConvoy.Clear(field,Hull.Patrol,door.X,door.Y,goal.X,goal.Y) &&
                !opening.Units.Any(c=>c.Speed>0 && RidgeFleet.Obstructs(c.X,c.Y,
                    door.X,door.Y,goal.X,goal.Y,field.Scale.Gap(c.Kind,Hull.Patrol)));
            var lane=(from i in Enumerable.Range(0,RidgeSite.ExitCount).Reverse()
                      let door=RidgeConvoy.Door(home,Hull.Patrol,i)
                      let face=home.Nearest(door.X,door.Y)
                      let clear=(X:door.X+release*Math.Sign(door.X-face.X),Y:door.Y+release*Math.Sign(door.Y-face.Y))
                      where d.OpenProjectStand(Hull.Patrol,door.X,door.Y) && Free(door,clear)
                      select (door,clear)).First();
            var exit=lane.door;
            int blocker=d.StageLandmarkActor(seat,Hull.Patrol,exit.X,exit.Y);
            d.PlugDoors(hq); // Count the guards only after blocking all remaining doors.
            var v=d.View(seat);
            var before=v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).Select(c=>c.Id).ToArray();
            int goal=before.Length+1, paid=v.Stock-v.Config.Price(Hull.Patrol);
            Order(d,seat,Maneuver.Maintain,hq,(int)Hull.Patrol,goal);
            Until(d,Duel.Rate,()=>Actor(d,seat,hq).Queued==1,"first purchase");
            Order(d,seat,Maneuver.Maintain,yard,(int)Hull.Patrol,goal);
            Until(d,4*v.Config.Duration(Hull.Patrol),()=>Actor(d,seat,hq).State==Work.Blocked,"expected blocked order");
            Advance(d,Duel.Rate);
            Require(d.View(seat).Stock==paid && Actor(d,seat,hq).Queued==1 &&
                    Actor(d,seat,yard).Queued==0,"blocked job double paid or lost");
            // A rally may turn around the building. Keep the destination
            // independent of the blocker and test actual dispatch below.
            var rally=Enumerable.Range(0,RidgeLayout.BerthCount).Select(home.Muster)
                .First(p=>d.OpenForStage(blocker,p.X,p.Y) &&
                    Battlefield.Length(p.X-lane.clear.X,p.Y-lane.clear.Y)>=release &&
                    RidgeConvoy.Plan(v.Layout,Hull.Patrol,exit.X,exit.Y,p.X,p.Y) is {Count:>0});
            Order(d,seat,Maneuver.Rally,hq,rally.X,rally.Y);
            Order(d,seat,Maneuver.Maintain,hq,(int)Hull.Patrol,0);
            March(d,seat,blocker,lane.clear);
            Until(d,4*Duel.Rate,()=>Actor(d,seat,hq).Queued==0,"blocked job did not release");
            var recruit=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==Hull.Patrol && !before.Contains(c.Id));
            Require(At(recruit,exit) && (recruit.TargetX,recruit.TargetY)==rally,
                $"Seat {seat} replacement {(recruit.X,recruit.Y)} → {(recruit.TargetX,recruit.TargetY)}, expected {exit} → {rally}");
            Advance(d,Duel.Rate);
            Require(Actor(d,seat,yard).Queued==0 && d.View(seat).Stock==paid,"second debit on release");
        }

        internal sealed record GuardSightOutputs();

        private static void GuardSight(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "standing-interactions-guard-sight-0",
                1 => "standing-interactions-guard-sight-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<GuardSightOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            var g=Own(d,seat,Hull.Patrol);
            var rival=Own(d,1-seat,Hull.Patrol);
            Order(d,seat,Maneuver.Stance,g.Id,(int)FirePolicy.ArmedOnly);
            Order(d,1-seat,Maneuver.Stance,rival.Id,(int)FirePolicy.Hold);
            var v=d.View(seat);
            int gap=v.Layout.Scale.Gap(g.Kind,rival.Kind);
            var post=OpenStrip(v.Layout,gap,gap,anchor:(g.X,g.Y),accept:(x,y)=>
                d.OpenForStage(g.Id,x,y) && d.OpenForStage(rival.Id,x+gap,y) &&
                Battlefield.Length(x-rival.X,y-rival.Y)>RidgeTactics.MaximumSight(v.Config,v.Config.Sight(g.Kind)) &&
                v.Layout.FireLine(x,y,x+gap,y));
            d.SetObserverFixture(g.Id,post);
            d.SetObserverFixture(rival.Id,(post.X+gap,post.Y));
            d.Step();
            Require(Actor(d,seat,g.Id).FiringAt==rival.Id && CompleteGuardStrike(d,seat,g.Id,rival.Id).Damage>0,
                "Armed-only guard failed to acquire and strike the rival");
            d.SetObserverFixture(rival.Id,(rival.X,rival.Y));
            Advance(d,Duel.Rate+1);
            var guard=Actor(d,seat,g.Id);
            Require(At(guard,post) && guard.FiringAt<0 && guard.AttackId<0 &&
                    !d.View(seat).Units.Any(c=>c.Id==rival.Id) &&
                    !d.Apply(seat,new Directive(Maneuver.Attack,g.Id,rival.Id)),"automatic pursuit or retained hidden target");
        }

        internal sealed record ServiceAgainOutputs();

        private static void ServiceAgain(int seat)
        {
            string __preparedRecipe=seat switch
            {
                0 => "service-again-0",
                1 => "service-again-1",
                _ => throw new ArgumentOutOfRangeException("prepared variant")
            };
            var (d,values)=Scenario.Situation.LoadTimeline<ServiceAgainOutputs>(__preparedRecipe);
            using var __assertions=Scenario.Situation.PreparationAssertions(__preparedRecipe);
            int w=Own(d,seat,Hull.Worker).Id, h=Own(d,seat,Hull.Base).Id;
            var foe=Own(d,1-seat,Hull.Patrol);
            var v=d.View(seat);
            d.PatchSite(w,h);
            Order(d,seat,Maneuver.Stance,h,(int)FirePolicy.Hold);
            Order(d,1-seat,Maneuver.Stance,foe.Id,(int)FirePolicy.Hold);
            var home=new RidgeSite(Actor(d,seat,h));
            // Service holds when a disclosed threat can reach the post.
            // An end wall can be outside the guard's warning radius.
            var threat=Enumerable.Range(0,RidgeSite.ExitCount).Select(i=>RidgeConvoy.Door(home,foe.Kind,i))
                .Where(p=>RidgeBody.Point(p.X,p.Y).To(RidgeBody.Point(home.X,home.Y))
                    .Within(v.Layout,v.Config.Reach(foe.Kind)))
                .First(p=>d.OpenForStage(foe.Id,p.X,p.Y) && d.SurveyedNorth(seat,p.X,p.Y));
            d.SetObserverFixture(foe.Id,threat);
            Order(d,seat,Maneuver.Duty,w,(int)Duty.Service);
            Advance(d,Duel.Rate);
            Require(Actor(d,seat,w).Standby==Standby.Unsafe && Actor(d,seat,w).RepairId<0 &&
                    d.View(seat).Stock==v.Stock,
                $"Seat {seat} under threat at {threat}, worker {Actor(d,seat,w).Standby}, job {Actor(d,seat,w).RepairId}");
            d.SetObserverFixture(foe.Id,(foe.X,foe.Y));
            Until(d,Duel.Rate+4*v.Config.RepairTicks,()=>Actor(d,seat,h).Health==Actor(d,seat,h).Maximum,"service did not restart");
            Advance(d,Duel.Rate);
            int paid=v.Stock-3*v.Config.RepairCost;
            Require(Actor(d,seat,w).Standby==Standby.NoWork && d.View(seat).Stock==paid,"restored structure overcharged");
            d.PatchSite(w,h);
            Until(d,Duel.Rate,()=>Actor(d,seat,w).RepairId==h,"fresh damage ignored");
            Order(d,seat,Maneuver.Stop,w);
            int hp=Actor(d,seat,h).Health;
            Advance(d,Duel.Rate+v.Config.RepairTicks);
            Require(d.View(seat).Stock==paid && Actor(d,seat,h).Health==hp &&
                    Actor(d,seat,w).Duty==Duty.Off,"withdrawn task repaired or charged");
        }
    }
}
