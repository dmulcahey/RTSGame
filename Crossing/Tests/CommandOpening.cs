#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Exercise actual alternatives. The moving shop needs a swept
        // approach to public alloy on its bank. The paid civic plant needs
        // room for a separate foundation. Neither is universal.
        private static RidgeMap InvestmentGround(int seat,Side faction) =>
            faction==Side.FarShore ? RidgeMap.Generate(seat==0 ? 25619 : 4) : RidgeMap.Generate(119,true);

        // Compare accepted commands and visible inputs. Only the rival's
        // private home assignment varies between each pair of fresh games.
        internal static void CommandOpening()
        {
            foreach (int seat in new[] { 0, 1 })
            foreach (Side faction in new[] { Side.FarShore, Side.Custodians })
            {
                bool fs = faction == Side.FarShore;
                Side west = seat == 0 ? faction : fs ? Side.Custodians : Side.FarShore;
                var ground = InvestmentGround(seat, faction);
                int pairs = 0;
                void Pair(int style, int funds, int expected, string? field = null, int value = 0, RidgeMap? closed = null)
                {
                    var board = closed ?? ground;
                    var options = new List<(int, int)> {
                        (GridField("aiStyle"), style), (GridField("startAlloy"), funds)
                    };
                    if (field != null) options.Add((GridField(field), value));
                    var cfg = Preset(options.ToArray());
                    string label = $"Seat {seat} {faction}, {board.Code}, style {style}, {funds} alloy" +
                        (field == null ? "" : $", {field} {value}");
                    (byte[] Input, Directive[] Orders) Decide(int deployment)
                    {
                        var d = Scenario.Open(Arena.Ridge, west, Side.FarShore, cfg, false, board, deployment);
                        Require(d.Apply(0, Ready) && d.Apply(1, Ready), label + " readiness");
                        var view = d.View(seat);
                        Require(view.Own == faction && view.WorksFor(1-view.Seat).Phase == SitePhase.None &&
                            !view.Units.Any(c => c.Seat != seat), label + " leaked start");
                        var before = SeatPacket(view);
                        if (closed != null)
                        {
                            // A fully funded shop without a usable premium berth
                            // must refuse travel and still commission in place.
                            Require(!CampusReport.TryDestination(view, 0, true, out _, out _) &&
                                CampusReport.AnchorPreview(view).Length == 0, label + " expected only local anchoring");
                            Require(!d.Apply(seat, new Directive(Maneuver.Found, 0, (int)WorksAction.TravelOrBuild)) &&
                                before.SequenceEqual(SeatPacket(d.View(seat))), label + " unavailable move changed the opening");
                        }
                        var sent = new List<Directive>();
                        var brain = Duel.TrialOpponent();
                        static bool Founding(Directive order) =>
                            order.Action == Maneuver.Found || order.Action == Maneuver.SiteWorks;
                        bool Apply(int owner, Directive order)
                        {
                            Require(owner == seat, label + " wrong owner");
                            if (order.Action == Maneuver.SiteWorks)
                                Require(CampusReport.Preview(d.View(owner),order.Unit,order.X,order.Y,order.Heading).Length == 0,
                                    label + " industrial site unavailable before order");
                            bool accepted = d.Apply(owner, order);
                            if (Founding(order))
                                Require(accepted, label + $" refused {order.Action} ({order.X},{order.Y})");
                            if (accepted) sent.Add(order);
                            return accepted;
                        }
                        brain(view, Apply);
                        var founding = sent.Where(Founding).ToArray();
                        var k = d.View(seat).HomeWorks;
                        if (expected == 0)
                        {
                            Require(founding.Length == 0 && k.Phase == SitePhase.None, label + " disabled order");
                            return (before, sent.ToArray());
                        }
                        Require(founding.Length == 1, label + $" expected one industrial order, got {founding.Length}");
                        var issued = founding[0];
                        int builder = issued.Unit;
                        Require(expected == (int)WorksAction.Commission
                            ? issued.Action == Maneuver.Found && issued.X == expected
                            : issued.Action == Maneuver.SiteWorks && (issued.X,issued.Y) == (k.TargetX,k.TargetY) &&
                                issued.Heading == k.TargetHeading,
                            label + $" unexpected {issued.Action} ({issued.X},{issued.Y})");
                        if (expected == 1)
                            Require(builder == 0 && k.Phase == SitePhase.Seating && !k.Independent &&
                                k.Quote == 0, label + " lost immediate option");
                        else if (!fs)
                        {
                            Require(k.Phase == SitePhase.Seating && k.Pending && !k.Independent && k.Quote == cfg.WorksBuildPrice &&
                                builder > 0 && k.Builder == builder && Actor(d, seat, builder).State == Work.Commission,
                                label + " lost escrow or builder during the decision");
                            Advance(d, cfg.ThinkTicks);
                            brain(d.View(seat), Apply);
                            k = d.View(seat).HomeWorks;
                            Require(k.Builder == builder && k.Quote == cfg.WorksBuildPrice &&
                                Actor(d, seat, builder).State == Work.Commission &&
                                sent.Count(Founding) == 1, label + " replaced active crew");
                        }
                        else
                        {
                            var goal = (issued.X,issued.Y);
                            Require(builder == 0 && k.Phase == SitePhase.Moving && (k.X,k.Y) != goal &&
                                CampusReport.PrimeAt(board,goal.X,goal.Y), label + " wrong destination");
                            // A routed shop can take longer than the straight-line minimum.
                            long dx = (long)goal.X-k.X, dy = (long)goal.Y-k.Y;
                            int travel = (int)Math.Ceiling(Math.Sqrt(dx*dx+dy*dy)*Duel.Rate/cfg.WorksSpeed);
                            Advance(d, travel - 1);
                            brain(d.View(seat), Apply);
                            Require(d.View(seat).HomeWorks.Phase == SitePhase.Moving && sent.Count(Founding) == 1,
                                label + " early seal or reroute");
                            Until(d, (board.Margin*2 + board.Bottom-board.Top)*Duel.Rate/cfg.WorksSpeed + 1,
                                () => d.View(seat).HomeWorks.Phase != SitePhase.Moving, label + " shop never arrived");
                            k = d.View(seat).HomeWorks;
                            Require(k.Phase == SitePhase.Cold && (k.X,k.Y) == goal, label + " stopped before arrival");
                            brain(d.View(seat), Apply);
                            Advance(d, cfg.WorksSeat);
                            k = d.View(seat).HomeWorks;
                            var orders = sent.Where(Founding).ToArray();
                            Require(k.Online && k.Committed && (k.X,k.Y) == goal && k.Rack == cfg.WorksPrime &&
                                orders.Length == 2 && orders[1].Action == Maneuver.Found &&
                                orders[1].X == (int)WorksAction.Commission, label + " failed to anchor");
                            // The premium is tied to a real public deposit.
                            // Anchoring must leave a walkable loading apron.
                            var game = d.View(seat);
                            var hand = game.Units.First(c => c.Seat == seat && c.Kind == Hull.Worker);
                            int reach = board.Scale.Get("FS-Anchored").Width;
                            var nearby = Enumerable.Range(board.FoundingSites,board.DrySites-board.FoundingSites)
                                .Where(i => {
                                    var p = board.Site(i);
                                    long u = goal.X-p.X, v = goal.Y-p.Y;
                                    return p.Seat == game.BankOf(seat) && !RidgeLayout.IsRare(p.Type) &&
                                        u*u+v*v <= (long)reach*reach;
                                }).ToArray();
                            Require(nearby.Length > 0,label + " no nearby public alloy");
                            var apron = board.PickupAt(nearby[0],RidgeLayout.SlotCount/2);
                            var route = RidgeConvoy.Plan(game.Layout,Hull.Worker,hand.X,hand.Y,apron.X,apron.Y);
                            Require(route != null,label + " anchored shop blocked loading");
                            SurveyTrip(game.Layout,(hand.X,hand.Y),apron,route!,label);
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
                    Pair(2, 500, 1, closed: RidgeMap.Generate(68231, seat == 1));
                    Pair(2, 500, 1, "worksPrime", RidgeConfig.Standard.WorksStock);
                }
                else Pair(2, 500, 1, "worksBuildPrice", 600);
                Console.WriteLine($"PASS seat {seat} {faction} industrial openings, {pairs} private deployment pairs, funded choice and fallback");
            }
        }
    }
}
