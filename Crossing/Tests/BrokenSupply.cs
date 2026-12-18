#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Start with an empty Heavy and two operating sites. After pickup,
        // use a real hostile shot to remove the source. No teleporting a
        // loaded carrier, returning a credit or injecting the replacement.
        internal static void BrokenSupply()
        {
            foreach (int seat in new[] { 0, 1 })
            {
                int foe=1-seat;
                var d=CourierBoard(seat,out int worker,out int gun);
                int yard=d.ExtraWorks(seat), hq=Own(d,seat,Hull.Base).Id;
                var source=Actor(d,seat,yard);
                var receiving=Actor(d,seat,hq);
                var map=d.View(seat).Layout;
                d.SetObserverFixture(worker,map.BuildAt(source.Pad));
                d.SetObserverFixture(gun,(source.X,source.Y+7000));
                Contact Crew()=>Actor(d,seat,worker);
                Contact Battery()=>Actor(d,seat,gun);
                var cost=d.Config.PackCost;
                var paid=d.Config.StartAlloy-cost;
                Order(d,seat,Maneuver.Duty,worker,(int)Duty.Service);
                Until(d,2*Duel.Rate,()=>Crew().AmmoPack==4,"The inland depot did not supply the post");
                Require(d.View(seat).Stock==paid && Battery().Rounds==0,"Pre-delivery balance");
                // The new capacity leaves two rounds aboard after handoff.
                Adjust(d,GridField("magazine"),2);
                int enemy=d.StageSiege(yard);
                Order(d,foe,Maneuver.Stance,enemy,(int)FirePolicy.Hold);
                d.DamagePost(yard,1);
                Order(d,foe,Maneuver.Attack,enemy,yard);
                d.Step();
                Require(d.View(seat).Events.Any(e=>e.Target==yard && e.Lethal) &&
                    d.View(seat).Units.All(u=>u.Id!=yard),"Blast failed to remove the source");
                Until(d,Duel.Rate,()=>Crew().Standby==Standby.Unsafe,"Automatic supply ignored danger");
                Require(Crew().AmmoPack==4 && Crew().Duty==Duty.Service && Battery().Rounds==0 &&
                    !d.Apply(seat,new Directive(Maneuver.Resupply,worker,yard)) &&
                    d.View(seat).Stock==paid,"Unsafe hold unloaded or refunded");
                Order(d,seat,Maneuver.Resupply,worker,gun);
                Require(Crew().Duty==Duty.Off,"Dispatch did not override the automatic hold");
                Until(d,8*Duel.Rate,()=>Battery().Rounds==2,"Manual handoff under threat");
                Require(Crew().AmmoPack==2 && d.View(seat).Stock==paid,"Paid pack was duplicated or discarded");
                Order(d,seat,Maneuver.Attack,gun,enemy);
                d.Step();
                Require(Battery().Rounds==1 && d.View(seat).Events.Any(e=>e.Source==gun && e.Target==enemy),
                    "Resupplied Heavy did not return fire");
                Order(d,seat,Maneuver.Stop,gun);
                Order(d,seat,Maneuver.Stance,gun,(int)FirePolicy.Hold);
                Order(d,seat,Maneuver.Resupply,worker,hq);
                int dx=Math.Abs(receiving.X-source.X);
                Require(dx>40000 && Crew().AmmoPack==2 && Actor(d,seat,hq).AmmoPack==0,
                    "Fallback must be a real trip to another sector");
                int limit=4*Duel.Rate*(dx+Math.Abs(receiving.Y-source.Y))/Crew().Speed;
                int start=d.Tick;
                // Check progress once a simulated second on the long leg.
                while(d.Winner<0 && d.Tick-start<limit && Crew().AmmoPack>0)
                    Advance(d,Duel.Rate);
                // The revised solo snapshot is sent only to the human. The bot consumes View directly.
                var end=seat==0?ShelterPacket(d,seat):d.View(seat);
                var returned=end.Units.Single(c=>c.Id==worker);
                Require(returned.AmmoPack==0 && Math.Abs(returned.X-receiving.X)<5000 &&
                    end.Units.Single(c=>c.Id==hq).AmmoPack==2 && Battery().Rounds==1 &&
                    end.Stock==paid && !d.Apply(seat,new Directive(Maneuver.Resupply,worker,hq)),
                    "Remaining rounds failed to reach the surviving site exactly once");
                Console.WriteLine($"PASS seat {seat}: lost loaded supply point, safe hold, manual override, one hit, two rounds returned to HQ in {d.Tick-start} ticks for one charge of {cost}");
            }
        }
    }
}
