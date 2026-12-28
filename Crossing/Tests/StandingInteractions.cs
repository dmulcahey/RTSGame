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
            Console.WriteLine("PASS both banks: one blocked replacement and new rally, guard sight loss, interrupted service and fresh damage");
        }

        private static void BlockReplacement(int seat)
        {
            var d=Match();
            int hq=Own(d,seat,Hull.Base).Id, yard=d.ExtraWorks(seat);
            var v=d.View(seat);
            var crew=v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Worker).ToArray();
            for (int i=0;i<RidgeLayout.SlotCount;i++)
                d.SetObserverFixture(crew[i].Id,v.Layout.ExitAt(v.HomePad,i));
            var before=v.Units.Where(c=>c.Seat==seat && c.Kind==Hull.Patrol).Select(c=>c.Id).ToArray();
            int goal=before.Length+1, paid=v.Stock-v.Config.Price(Hull.Patrol);
            Order(d,seat,Maneuver.Maintain,hq,(int)Hull.Patrol,goal);
            Until(d,Duel.Rate,()=>Actor(d,seat,hq).Queued==1,"first purchase");
            Order(d,seat,Maneuver.Maintain,yard,(int)Hull.Patrol,goal);
            Until(d,4*v.Config.Duration(Hull.Patrol),()=>Actor(d,seat,hq).State==Work.Blocked,"expected blocked order");
            Advance(d,Duel.Rate);
            Require(d.View(seat).Stock==paid && Actor(d,seat,hq).Queued==1 &&
                    Actor(d,seat,yard).Queued==0,"blocked job double paid or lost");
            var rally=v.Layout.Muster(v.HomePad,0);
            Order(d,seat,Maneuver.Rally,hq,rally.X,rally.Y);
            Order(d,seat,Maneuver.Maintain,hq,(int)Hull.Patrol,0);
            int last=RidgeLayout.SlotCount-1;
            var exit=v.Layout.ExitAt(v.HomePad,last);
            March(d,seat,crew[last].Id,(exit.X,exit.Y-2400));
            Until(d,4*Duel.Rate,()=>Actor(d,seat,hq).Queued==0,"blocked job did not release");
            var recruit=d.View(seat).Units.Single(c=>c.Seat==seat && c.Kind==Hull.Patrol && !before.Contains(c.Id));
            Require(At(recruit,exit) && (recruit.TargetX,recruit.TargetY)==rally,"missed original exit or new rally");
            Advance(d,Duel.Rate);
            Require(Actor(d,seat,yard).Queued==0 && d.View(seat).Stock==paid,"second debit on release");
        }

        private static void GuardSight(int seat)
        {
            var d=Match();
            var g=Own(d,seat,Hull.Patrol);
            var rival=Own(d,1-seat,Hull.Patrol);
            Order(d,seat,Maneuver.Stance,g.Id,(int)FirePolicy.ArmedOnly);
            Order(d,1-seat,Maneuver.Stance,rival.Id,(int)FirePolicy.Hold);
            d.SetObserverFixture(rival.Id,(g.X+2300,g.Y));
            d.Step();
            Require(Actor(d,seat,g.Id).FiringAt==rival.Id && CompleteGuardStrike(d,seat,g.Id,rival.Id).Damage>0,
                "Armed-only guard failed to acquire and strike the rival");
            d.SetObserverFixture(rival.Id,(rival.X,rival.Y));
            Advance(d,Duel.Rate+1);
            var guard=Actor(d,seat,g.Id);
            Require(At(guard,(g.X,g.Y)) && guard.FiringAt<0 && guard.AttackId<0 &&
                    !d.View(seat).Units.Any(c=>c.Id==rival.Id) &&
                    !d.Apply(seat,new Directive(Maneuver.Attack,g.Id,rival.Id)),"automatic pursuit or retained hidden target");
        }

        private static void ServiceAgain(int seat)
        {
            var d=Match();
            int w=Own(d,seat,Hull.Worker).Id, h=Own(d,seat,Hull.Base).Id;
            var foe=Own(d,1-seat,Hull.Patrol);
            var v=d.View(seat);
            d.PatchSite(w,h);
            Order(d,seat,Maneuver.Stance,h,(int)FirePolicy.Hold);
            Order(d,1-seat,Maneuver.Stance,foe.Id,(int)FirePolicy.Hold);
            d.SetObserverFixture(foe.Id,v.Layout.ExitAt(v.HomePad,0));
            Order(d,seat,Maneuver.Duty,w,(int)Duty.Service);
            Advance(d,Duel.Rate);
            Require(Actor(d,seat,w).Standby==Standby.Unsafe && Actor(d,seat,w).RepairId<0 &&
                    d.View(seat).Stock==v.Stock,"dispatched under visible threat");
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
