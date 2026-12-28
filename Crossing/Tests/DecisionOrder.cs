#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        internal static void DecisionOrder()
        {
            var cfg = Preset((GridField("thinkTicks"), 15), (GridField("startingGuards"), 1),
                (GridField("startingWorkers"), 1), (GridField("startAlloy"), 80),
                (GridField("fs.repairBridgeTicks"), 30), (GridField("cu.repairBridgeTicks"), 30));
            foreach (Side west in new[] { Side.FarShore, Side.Custodians })
            {
                FireDecision(west, cfg, Hull.Patrol, false);
                FireDecision(west, cfg, Hull.Patrol, true);
                FireDecision(west, cfg, Hull.Base, true);
                // Vary simulation order independently of controller order.
                RepairDecision(west, cfg, 0);
                RepairDecision(west, cfg, 1);
            }
        }

        private static void FireDecision(Side west, RidgeConfig cfg, Hull kind, bool lethal)
        {
            string label = $"{west} west, " + (lethal ? $"simultaneous {kind} losses" : "first contact");
            int[] shooter = new int[2], victim = new int[2];
            void Stage(Duel d)
            {
                // Strip to the final two producers for the draw. Give each side
                // a worker so its AI does not retrain its gun crew instead.
                if (kind == Hull.Base) d.LastBanks(0);
                for (int s = 0; s < 2; s++)
                {
                    victim[s] = Own(d, s, kind).Id;
                    if (kind == Hull.Base)
                    {
                        shooter[1-s] = d.StageSiege(victim[s]);
                        d.SpanFixture(s, Hull.Worker, 0, (2*s-1)*11000);
                    }
                    else
                    {
                        shooter[s] = victim[s];
                        // Opposite ends of the deck, each just across the centre line.
                        d.SetObserverFixture(shooter[s], (RidgeLayout.OriginX + (1-2*s)*3000, d.View(s).Layout.MainY));
                    }
                    if (lethal) d.DamagePost(victim[s], 1);
                }
            }

            Directive Attack(int s) => new Directive(Maneuver.Attack, shooter[s], victim[1-s]);
            void Check(Duel d, DuelView v)
            {
                int s = v.Seat;
                Require(v.Units.Any(u => u.Id == victim[1-s] && u.Seat != s) &&
                    (kind == Hull.Base || v.Units.Count(u => u.Seat != s) == 1) &&
                    Actor(d, s, shooter[s]).AttackId == victim[1-s], label + " missing visible target");
            }
            int end = kind == Hull.Base ? 2 : 2 + cfg.ThinkTicks;
            var game = CompareDecisions(west, cfg, label, end, Stage, Attack, Check);
            var audience = game.AudienceView();
            int arrival = -1;
            for (int s = 0; s < 2; s++)
            {
                int gun = shooter[s], target = victim[1-s];
                BattleEvent hit;
                if (kind == Hull.Patrol)
                {
                    // Both guards launch on the first decision. The hit is
                    // identified by this audience's flight, not a shooter ID.
                    var launch = audience.Events.Single(e => e.Phase == RidgeEventPhase.Launch &&
                        e.Source == gun && e.Tick == 2);
                    hit = GuardTrace(audience, gun, target, launch.Serial);
                    Require(hit.Tick > launch.Tick && (arrival < 0 || hit.Tick == arrival),
                        label + " guard impacts did not arrive together");
                    arrival = hit.Tick;
                }
                else
                {
                    hit = audience.Events.Single(e => e.Phase == RidgeEventPhase.Instant && e.Tick == 2 &&
                        e.Source == gun && e.Target == target);
                }
                Require(hit.Outcome == RidgeImpactOutcome.Hull && hit.Damage > 0 && hit.Lethal == lethal &&
                    game.View(s).Units.Any(u => u.Id == victim[s]) != lethal, label + " reciprocal volley");
            }
            Require(game.Winner == (kind == Hull.Base ? RidgeOutcome.Draw : RidgeOutcome.Playing) && !game.View(0).DeadPosition,
                label + " elimination result");
            Console.WriteLine($"PASS {label}, reciprocal attacks, both evaluation orders through tick {end}");
        }

        private static void RepairDecision(Side west, RidgeConfig cfg, int first)
        {
            int other = 1-first;
            string label = $"{west} west, first worker seat {first}";
            var workers = new int[2];
            void Stage(Duel d)
            {
                d.CutBoth();
                foreach (int s in new[] { first, other })
                {
                    int side = s == 0 ? -1 : 1;
                    workers[s] = StageBridgeWorker(d, s, 0);
                    d.SpanFixture(s, Hull.Scout, 1, side * 11000);
                }
            }

            Directive Repair(int s) => new Directive(Maneuver.Engineer, workers[s], 0);
            void Check(Duel d, DuelView v)
            {
                int s = v.Seat;
                int price = cfg.BridgePrice(v.Own, false);
                var paid = d.View(s);
                Require(v.Layout.OpenMask == 0 && RidgeBridgePermit.Allows(v, Repair(s)) &&
                    paid.Passages[0].Builder == workers[s] && paid.Stock == cfg.StartAlloy-price &&
                    Actor(d, s, workers[s]).PaidAlloy == price, label + " private permit or escrow");
            }
            void Handoff(Duel d)
            {
                var won = d.View(first);
                var lost = d.View(other);
                var bounced = Actor(d, other, workers[other]);
                Require(won.Passages[0].Builder == workers[first] && won.Passages[0].Left == cfg.BridgeTicks(won.Own, false)-1 &&
                    won.Stock == cfg.StartAlloy-cfg.BridgePrice(won.Own, false) && lost.Stock == cfg.StartAlloy &&
                    !won.Layout.Open(0) && !lost.Layout.Open(0) && lost.Passages[0].Builder == 0 &&
                    bounced.Standby == Standby.NoLane && bounced.PaidAlloy == 0, label + " handoff or refund");
            }
            Side builder = first == 0 ? west : west == Side.FarShore ? Side.Custodians : Side.FarShore;
            int end = 1 + cfg.BridgeTicks(builder, false);
            var game = CompareDecisions(west, cfg, label, end, Stage, Repair, Check, Handoff);
            Require(game.View(0).Layout.Open(0) && game.View(1).Layout.Open(0), label + " bridge completion");
            Console.WriteLine($"PASS {label}, both claims legal, one handoff and one refund in both orders through tick {end}");
        }

        // The live Watch games have no order logger. Run a matched copy of each
        // with the real per-seat controllers and Apply, tracing attempts before
        // Step resolves combat and work. Compare both seats in all four games.
        private static Duel CompareDecisions(Side west, RidgeConfig cfg, string label, int end, Action<Duel> stage,
            Func<int, Directive> expected, Action<Duel, DuelView> checkOrder, Action<Duel>? handoff = null)
        {
            Duel Start(bool reverse)
            {
                var d = Scenario.Watch(west, cfg, RidgeMap.Reference, 0).WatchFixture;
                d.WatchTick(reverse);
                Require(d.Tick == 1 && d.BothReady, label + " deployment");
                stage(d);
                return d;
            }
            var ab = Start(false);
            var ba = Start(true);
            var traced = new[] { Start(false), Start(true) };
            var bots = new[,] {
                { Duel.TrialOpponent(), Duel.TrialOpponent() },
                { Duel.TrialOpponent(), Duel.TrialOpponent() }
            };
            var orders = new List<(Directive order, bool legal)>[2];
            // One receiver per game and seat. Cold-decode each survey once,
            // then validate every full packet and compare the exact wire bytes.
            var primary = new[] { new SeatReceiver(), new SeatReceiver() };
            var copies = new[] { ba, traced[0], traced[1] }.Select(game =>
                (Game: game, Reports: new[] { new SeatReceiver(), new SeatReceiver() })).ToArray();
            void Decide(int first, Duel game)
            {
                var input = new[] { game.View(0), game.View(1) };
                foreach (int s in new[] { first, 1-first })
                {
                    var trace = new List<(Directive order, bool legal)>();
                    bots[first, s](input[s], (owner, order) =>
                    {
                        Require(owner == s, label + " controller crossed seats");
                        bool legal = game.Apply(owner, order);
                        trace.Add((order, legal));
                        return legal;
                    });
                    if (first == 0) orders[s] = trace;
                    else Require(orders[s].SequenceEqual(trace), $"{label} tick {game.Tick} seat {s} changed decision");
                    if (game.Tick == 1)
                    {
                        Require(trace.Contains((expected(s), true)), $"{label} seat {s} missing legal order");
                        checkOrder(game, input[s]);
                        if (handoff != null && s == first)
                            Require(SeatPacket(input[1-s]).SequenceEqual(SeatPacket(game.View(1-s))),
                                label + " private claim leaked to the second controller");
                    }
                }
            }
            for (int tick = 1; tick <= end; tick++)
            {
                Require(ab.Tick == tick, label + " clock stopped");
                for (int s = 0; s < 2; s++)
                {
                    var packet = primary[s].ReadSnapshot(ab.View(s));
                    foreach (var other in copies)
                        Require(packet.SequenceEqual(other.Reports[s].ReadSnapshot(other.Game.View(s))), $"{label} tick {tick} seat {s} report");
                }
                if (tick == 2) handoff?.Invoke(ab);
                if (tick == end) break;
                for (int first = 0; first < 2; first++)
                {
                    if ((tick-1) % cfg.ThinkTicks == 0) Decide(first, traced[first]);
                    traced[first].Step();
                }
                ab.WatchTick();
                ba.WatchTick(true);
            }
            return ab;
        }
    }
}
