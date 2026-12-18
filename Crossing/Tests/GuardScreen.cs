#nullable enable
using System;
using System.Linq;
using static Crossing.RidgeLayout;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Same loaded worker, same explicit attack, same two guards and sight.
        // Change only permission to fire. Real volleys determine both losses.
        internal static void GuardScreen()
        {
            for (int seat = 0; seat < 2; seat++)
            {
                RunScreen(seat, FirePolicy.Hold);
                RunScreen(seat, FirePolicy.ArmedOnly);
                CounterVolley(seat);
                DepotRaid(seat);
            }
            Console.WriteLine("PASS both banks: escort versus held fire, loaded casualty, guard counter, retuned fight and depot raid");
        }

        private static void RunScreen(int seat, FirePolicy stance)
        {
            var d = Match(Preset((GridField("frontalGuard"),0),(GridField("flankExposure"),0),(GridField("magazine"),16)));
            int dir = seat == 0 ? 1 : -1, other = 1-seat;
            int load = d.SpanFixture(seat, Hull.Worker, 0, -3500*dir, ore:true);
            int decoy = d.SpanFixture(other, Hull.Worker, 0, 1200*dir);
            int heavy = d.SpanFixture(other, Hull.Heavy, 0, 6000*dir);
            var guns = new[] { -1800, 1800 }.Select(y =>
                d.SpanFixture(seat, Hull.Patrol, 0, -1500*dir, y)).ToArray();
            foreach (int id in guns)
            {
                Order(d, seat, Maneuver.Escort, id, load);
                Order(d, seat, Maneuver.Stance, id, (int)stance);
            }
            Order(d, other, Maneuver.Attack, heavy, load);
            d.Step();
            Require(guns.All(id => Actor(d,seat,id).EscortId == load &&
                Actor(d,other,id).EscortId == 0), "Escort lost on stance or disclosed to opponent");
            Require(Actor(d,seat,load).Health == 67 && Actor(d,other,heavy).Health ==
                (stance == FirePolicy.Hold ? 180 : 162), "Unexpected first exchange on escort");
            // Ten two-guard volleys kill the siege unit on tick 271.
            // A heavy needs ten shots against an unarmoured hauler, through 325.
            Advance(d, 330);
            Require(Actor(d,other,decoy).Health == 75, "Unarmed decoy drew fire");
            if (stance == FirePolicy.Hold)
            {
                Require(d.View(seat).Units.All(u => u.Id != load) && Actor(d,other,heavy).Health == 180 &&
                    guns.All(id => Actor(d,seat,id).EscortId == 0 &&
                        Actor(d,seat,id).Standby == Standby.NoWork), "Stale escort after lethal raid");
            }
            else
            {
                var survivor = Actor(d,seat,load);
                Require(d.View(other).Units.All(u => u.Id != heavy) &&
                    survivor.Cargo == 7 && survivor.Health == 11 &&
                    guns.All(id => Actor(d,seat,id).EscortId == load), "Screen failed to preserve cargo or assignment");
                Order(d, seat, Maneuver.Attack, guns[0], decoy);
                d.Step();
                Require(Actor(d,seat,guns[0]).EscortId == 0 && Actor(d,seat,guns[1]).EscortId == load &&
                    Actor(d,other,decoy).Health < 75, "Explicit raid should detach just one guard");
            }
        }

        private static void CounterVolley(int seat)
        {
            var d = Match(Preset((GridField("frontalGuard"),0),(GridField("flankExposure"),0),(GridField("magazine"),16)),solo:true);
            int other = 1-seat, dir = seat == 0 ? 1 : -1;
            int g = d.SpanFixture(seat, Hull.Patrol, 0, -4500*dir);
            int h = d.SpanFixture(other, Hull.Heavy, 0, 4000*dir);
            Order(d, seat, Maneuver.Stance, g, (int)FirePolicy.Free);
            Order(d, other, Maneuver.Stance, h, (int)FirePolicy.Free);
            d.Step();
            var first = d.View(seat).Events.Single(e => e.Source == g);
            Require(first.Damage == 9 && Actor(d,seat,g).Health == 114 &&
                Actor(d,other,h).Health == 171, "Guard/heavy counter defaults");
            Advance(d, 6);
            void Edit(string key,int value) => Adjust(d, GridField(key), value);
            Edit("Patrol.hp",240);
            Edit("Patrol.rangeMm",8000);
            Edit("Patrol.damage",6);
            Edit("guardVsHeavy",250);
            Edit("heavyVsGuard",150);
            Edit("fireRatePercent",200);
            var revised = d.View(seat);
            Require(revised.Tick == first.Tick+6 && Actor(d,seat,g).Health == 228 &&
                revised.Events.Single(e => e.Serial == first.Serial).Damage == 9 &&
                revised.Events.All(e => e.Tick == first.Tick), "Edit changed a resolved shot or created healing");
            Advance(d,24);
            Require(Actor(d,other,h).Health == 171 && Actor(d,seat,g).Health == 228,
                "An early or out-of-range shot after retuning");
            Edit("Patrol.rangeMm",9000);
            d.Step();
            Require(Actor(d,other,h).Health == 156, "In-range counter did not apply new terms");
            Advance(d,4);
            Require(Actor(d,seat,g).Health == 228, "Existing heavy cooldown was shortened");
            d.Step();
            Require(Actor(d,seat,g).Health == 216, "Next heavy shot ignored new counter");
            Advance(d,9);
            Require(Actor(d,other,h).Health == 156, "Early follow-up by guard");
            d.Step();
            Require(Actor(d,other,h).Health == 141, "Next guard interval ignored rate");
        }

        private static void DepotRaid(int seat)
        {
            var d = Match(Preset((GridField("startAlloy"), RidgeConfig.Default.Price(Hull.Depot)),(GridField("Depot.ticks"),30)),solo:true);
            int other = 1-seat, yard = Yard(other);
            var map = d.View(other).Layout;
            int worker = Own(d,other,Hull.Worker).Id;
            int gun = Own(d,seat,Hull.Patrol).Id;
            d.SetObserverFixture(worker,map.BuildAt(yard));
            Order(d,other,Maneuver.Build,worker,yard,(int)Hull.Depot);
            Advance(d,d.Config.Duration(Hull.Depot));
            var depot = Own(d,other,Hull.Depot);
            Require(depot.BuildTicks == 0, "Raid requires a real working depot");
            d.SetObserverFixture(gun,map.ExitAt(yard,0));
            Order(d,seat,Maneuver.Attack,gun,depot.Id);
            d.Step();
            int Hp() => Actor(d,other,depot.Id).Health;
            Require(Hp() == depot.Health-1, "Default guard strike on building");
            Adjust(d,GridField("guardVsBuilding"),160);
            Advance(d,29);
            Require(Hp() == depot.Health-1, "Building counter edit granted a free shot");
            d.Step();
            Require(Hp() == depot.Health-9, "Next depot strike ignored building-specific terms");
        }
    }
}
