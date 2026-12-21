#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Compare accepted commands and visible inputs. Only the rival's
        // private home assignment varies between each pair of fresh games.
        internal static void CommandOpening()
        {
            foreach (int seat in new[] { 0, 1 })
            foreach (Side faction in new[] { Side.FarShore, Side.Custodians })
            {
                bool fs = faction == Side.FarShore;
                Side west = seat == 0 ? faction : fs ? Side.Custodians : Side.FarShore;
                var board = RidgeMap.Generate(68231, seat == 1);
                int pairs = 0;
                void Pair(int style, int funds, int expected, string? field = null, int value = 0)
                {
                    var options = new List<(int, int)> {
                        (GridField("aiStyle"), style), (GridField("startAlloy"), funds)
                    };
                    if (field != null) options.Add((GridField(field), value));
                    var cfg = Preset(options.ToArray());
                    string label = $"Seat {seat} {faction}, style {style}, {funds} alloy, {field} {value}";
                    (byte[] Input, Directive[] Orders) Decide(int deployment)
                    {
                        var d = Scenario.Open(Arena.Ridge, west, Side.FarShore, cfg, false, board, deployment, freePlacement:false);
                        Require(d.Apply(0, Ready) && d.Apply(1, Ready), label + " readiness");
                        var view = d.View(seat);
                        Require(view.Own == faction && view.WorksFor(1-view.Seat).Phase == SitePhase.None &&
                            !view.Units.Any(c => c.Seat != seat), label + " leaked start");
                        var before = SeatPacket(view);
                        var sent = new List<Directive>();
                        var brain = Duel.TrialOpponent();
                        bool Apply(int owner, Directive order)
                        {
                            Require(owner == seat, label + " wrong owner");
                            bool accepted = d.Apply(owner, order);
                            if (order.Action == Maneuver.Found)
                                Require(accepted, label + $" refused industrial order {order.X}");
                            if (accepted) sent.Add(order);
                            return accepted;
                        }
                        brain(view, Apply);
                        var founding = sent.Where(a => a.Action == Maneuver.Found).ToArray();
                        var k = d.View(seat).HomeWorks;
                        if (expected == 0)
                        {
                            Require(founding.Length == 0 && k.Phase == SitePhase.None, label + " disabled order");
                            return (before, sent.ToArray());
                        }
                        Require(founding.Length == 1 && founding[0].X == expected, label +
                            $" expected {expected}, got [{string.Join(",", founding.Select(a => a.X))}]");
                        int builder = founding[0].Unit;
                        if (expected == 1)
                            Require(builder == 0 && k.Phase == SitePhase.Seating && !k.Independent &&
                                k.Quote == 0, label + " lost immediate option");
                        else if (!fs)
                        {
                            Require(k.Phase == SitePhase.Seating && k.Independent && k.Quote == cfg.WorksBuildPrice &&
                                builder > 0 && k.Builder == builder && Actor(d, seat, builder).State == Work.Commission,
                                label + " lost escrow or builder during the decision");
                            Advance(d, cfg.ThinkTicks);
                            brain(d.View(seat), Apply);
                            k = d.View(seat).HomeWorks;
                            Require(k.Builder == builder && k.Quote == cfg.WorksBuildPrice &&
                                Actor(d, seat, builder).State == Work.Commission &&
                                sent.Count(a => a.Action == Maneuver.Found) == 1, label + " replaced active crew");
                        }
                        else
                        {
                            Require(builder == 0 && k.Phase == SitePhase.Moving && k.Target == RidgeMap.BayInner,
                                label + " wrong destination");
                            int route = RidgeMap.BayOuter - RidgeMap.BayInner;
                            int travel = (route * Duel.Rate + cfg.WorksSpeed - 1) / cfg.WorksSpeed;
                            // Probe in transit and at arrival, skipping quiet decisions.
                            Advance(d, travel - 1);
                            brain(d.View(seat), Apply);
                            Require(d.View(seat).HomeWorks.Phase == SitePhase.Moving, label + " early seal");
                            d.Step();
                            brain(d.View(seat), Apply);
                            Advance(d, cfg.WorksSeat);
                            k = d.View(seat).HomeWorks;
                            Require(k.Online && k.Committed && k.Radial == RidgeMap.BayInner &&
                                k.Rack == cfg.WorksPrime && sent.Where(a => a.Action == Maneuver.Found)
                                    .Select(a => a.X).SequenceEqual(new[] { 2, 1 }), label + " failed to anchor");
                        }
                        return (before, sent.ToArray());
                    }
                    var first = Decide(0);
                    var second = Decide(seat == 0 ? RidgeMap.StartsPerBank : 1);
                    Require(first.Input.SequenceEqual(second.Input) && first.Orders.SequenceEqual(second.Orders),
                        label + " hidden deployment affected the decision");
                    ++pairs;
                }
                foreach (int style in new[] { 0, 1, 2 }) Pair(style, 220, 1);
                Pair(1, 500, 1);
                Pair(2, 500, 2);
                Pair(2, 500, 0, "worksEnabled", 0);
                if (fs)
                {
                    Pair(0, 500, 1);
                    Pair(2, 500, 1, "worksPrime", RidgeConfig.Default.WorksStock);
                }
                else Pair(2, 500, 1, "worksBuildPrice", 600);
                Console.WriteLine($"PASS seat {seat} {faction} industrial openings, {pairs} private deployment pairs, funded choice and fallback");
            }
        }
    }
}
