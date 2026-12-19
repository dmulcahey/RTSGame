#nullable enable
using System;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private static void Require(bool pass, string message,
            [System.Runtime.CompilerServices.CallerArgumentExpression("pass")] string? predicate = null)
        {
            if (!pass) throw Scenario.Assertion(message, predicate);
        }

        private static void Advance(Duel duel, int ticks) => Scenario.Advance(duel, ticks);

        private static Duel Create(Arena map) => Scenario.Open(map, Side.Custodians, Side.FarShore);
        private static bool Go(Duel d, int seat, int id, int x, int y) =>
            d.Apply(seat, new Directive(Maneuver.March, id, x, y));

        public static void Run()
        {
            RidgeMatch();
            Economy();
            Fog();
            Siege();
            foreach (var map in new[] { Arena.Narrows, Arena.Divide })
            {
                Navigation(map);
                for (int seat = 0; seat < 2; seat++)
                {
                    var d = Create(map);
                    for (int i = 0; i < 30 * 180 && d.Winner < 0; i++)
                    {
                        d.Think(seat);
                        d.Step();
                    }
                    Require(d.Winner == seat, $"AI failed against idle seat on {map} as {seat}");
                    int end = d.Tick;
                    d.Step();
                    Require(d.Tick == end && !d.Apply(seat, new Directive(Maneuver.Concede)), "Outcome changed");
                }
            }
            Console.WriteLine("PASS duel orders, income, fog, navigation and AI base destruction");
        }

        private static void Economy()
        {
            var d = Create(Arena.Narrows);
            var heavy = new Directive(Maneuver.Train, 2);
            var district = new Directive(Maneuver.Commit, 1);
            var mobile = new Directive(Maneuver.Commit, 2);
            Require(!d.Apply(-1, district) && !d.Apply(2, district) && !d.Apply(0, heavy), "Illegal seat or build");
            Require(!d.Apply(0, new Directive(Maneuver.Commit, 3)), "Bad plan");
            Require(d.Apply(0, district) && !d.Apply(0, mobile) && d.Apply(1, mobile), "Plan lock");
            Require(!Go(d, 0, 1, 200, 200) && Go(d, 1, 2, 850, 300), "Mobile access");
            Require(d.Apply(0, heavy) && !d.Apply(0, heavy) && d.View(0).Stock == 20, "Double spend");
            Require(Go(d, 0, 3, 210, 300), "First claim order");
            Advance(d, 30);
            Require(d.View(0).Stock == 29 && d.View(1).Stock == 104 && d.View(1).Owners[0] == 0, "Site income");
            Require(d.View(1).Units.Single(c => c.Kind == Hull.Base).X == 900, "Mobile speed");
            var other = Create(Arena.Divide);
            Require(other.Apply(0, mobile) && other.Apply(1, district), "Alternative plans");
            Advance(other, 30);
            Require(other.View(0).Stock == 106 && other.View(1).Stock == 107, "Flat bonuses");
            Advance(other, 70 * 30);
            for (int i = 2; i < Duel.Cap; i++)
                Require(other.Apply(0, new Directive(Maneuver.Train, 1)), "Legal spawn rejected");
            Require(!other.Apply(0, heavy) && other.View(0).Stock >= Duel.HeavyCost, "Cap");
            Require(other.Apply(1, new Directive(Maneuver.Concede)) && other.Winner == 0, "Concession");
        }

        private static void Siege()
        {
            var duel=Create(Arena.Narrows);
            Require(duel.Apply(0,new Directive(Maneuver.Commit,2)), "Isolated works");
            Require(duel.Apply(0,new Directive(Maneuver.Train,2)), "Heavy deployment");
            foreach (var c in duel.View(0).Units.Where(u=>u.Kind!=Hull.Base))
                Require(Go(duel,0,c.Id,920,300),"Siege order");
            Advance(duel,60);
            Require(duel.View(0).Units.Single(u=>u.Id==3).TargetX==920,"Unseen base disclosed");
            Advance(duel,260);
            var patrols=duel.View(0).Units.Where(u=>u.Seat==0 && u.Kind==Hull.Patrol).ToArray();
            Require(patrols.Length==2, "Both patrols in approach");
            foreach (var u in patrols)
            {
                int dx=u.TargetX-920, dy=u.TargetY-300;
                Require(dx*dx+dy*dy>60*60 && dx*dx+dy*dy<90*90, "Outside firing arc");
            }
            int x=patrols[0].TargetX-patrols[1].TargetX, y=patrols[0].TargetY-patrols[1].TargetY;
            Require(x*x+y*y>=29*29,"Crowded base");
            Require(Go(duel,0,3,500,300) && duel.View(0).Units.Single(u=>u.Id==3).TargetX==500, "Cannot break siege");
        }

        private static void Fog()
        {
            var d = Create(Arena.Narrows);
            var snapshot = d.View(0);
            Require(snapshot.Units.Length == 3 && snapshot.Units.All(u => u.Seat == 0), "Spawn leak");
            snapshot.Units[0].Health = 0;
            snapshot.Owners[0] = 0;
            Require(d.View(0).Units[0].Health > 0 && d.View(0).Owners[0] == -1, "Snapshot mutated server");
            Require(!Go(d, 0, 4, 500, 300), "Rival hijack");
            Require(Go(d, 0, 3, 520, 300) && Go(d, 1, 4, 350, 300), "Approach orders");
            Advance(d, 150);
            var sighting = d.View(0).Units.Single(c => c.Seat == 1);
            Require(sighting.TargetX == sighting.X && sighting.TargetY == sighting.Y, "Rival destination leak");
            Require(Go(d, 0, 3, 200, 300) && Go(d, 1, 4, 800, 300), "Withdrawal");
            Advance(d, 60);
            Require(d.View(0).Units.All(u => u.Seat == 0 && u.FiringAt < 0), "Stale contact");
        }

        private static void Navigation(Arena map)
        {
            var d = Create(map);
            int wall = map == Arena.Narrows ? 500 : 330;
            Require(!Go(d, 0, 3, wall, 150) && !Go(d, 0, 3, int.MinValue, 1), "Invalid move");
            Require(Go(d, 0, 3, 180, 150), "Approach");
            Advance(d, 90);
            Require(Go(d, 0, 3, 600, 150), "Detour order");
            for (int i = 0; i < 400; i++)
            {
                d.Step();
                var unit = d.View(0).Units.Single(c => c.Id == 3);
                Require(!Battlefield.Blocked(map, unit.X, unit.Y), "Entered wall");
            }
            var arrival = d.View(0).Units.Single(c => c.Id == 3);
            Require(arrival.X == 600 && arrival.Y == 150, "Failed detour");
        }
    }
}
