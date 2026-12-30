#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        // Exercise actual alternatives. The moving shop needs a swept
        // approach to a surveyed alloy deposit. The paid civic plant needs
        // room for a separate foundation. Neither is universal.
        private static RidgeMap InvestmentGround(int seat,Side faction) =>
            faction==Side.FarShore ? RidgeMap.Generate(seat==0 ? 25619 : 4) : RidgeMap.Generate(119,true);

        // Staged disclosure for an investment test, never planner input.
        // The host chooses a real pickup to visit. Return the worker to the
        // opening crew and let only the retained survey drive the decision.
        private static DuelView SurveyInvestment(Duel game,int seat,int? requiredNode=null)
        {
            var first=game.View(seat);
            var map=game.ResourceFixtureMap;
            var eye=first.Units.First(c=>c.Seat==seat && c.Kind==Hull.Worker);
            var rig=first.HomeWorks;
            bool Offered(DuelView v)=>CampusReport.TryDestination(v,0,true,out int x,out int y) &&
                CampusReport.PrimeAt(v.Layout,x,y);
            if(!requiredNode.HasValue && Offered(first)) return first;
            var prospects=Enumerable.Range(map.FoundingSites,map.DrySites-map.FoundingSites)
                .Where(i=>(!requiredNode.HasValue || i==requiredNode.Value) &&
                    first.TryProspect(i,out _) && !RidgeLayout.IsRare(map.DepositClass(i).Type))
                .OrderBy(i=>Battlefield.Length(map.Site(i).X-rig.X,map.Site(i).Y-rig.Y));
            foreach(int id in prospects)
            {
                var stand=Enumerable.Range(0,RidgeLayout.SlotCount)
                    .OrderBy(i=>Math.Abs(i-RidgeLayout.SlotCount/2))
                    .Select(i=>map.PickupAt(id,i))
                    .Where(p=>game.OpenForStage(eye.Id,p.X,p.Y)).Take(1).ToArray();
                if(stand.Length==0) continue;
                game.StageReach(eye.Id,stand[0]);
                // A generic search screens candidate opportunities before
                // the first decision. For a specified fixture, check the
                // berth after the observer leaves the actual footprint.
                var probe=game.View(seat);
                if(!probe.Observed(id) || !requiredNode.HasValue && !Offered(probe))
                {
                    game.StageReach(eye.Id,(eye.X,eye.Y));
                    continue;
                }
                game.Step();
                var seen=game.View(seat);
                game.StageReach(eye.Id,(eye.X,eye.Y));
                var known=game.View(seat);
                Require(seen.SurveyTick(id)==seen.Tick && seen.Remaining[id]>0 &&
                    known.KnownSeam(id) && known.Layout.TrySite(id,out var p) && p==map.Site(id) &&
                    known.SurveyTick(id)==seen.Tick && !known.Layout.HasPrivateDeposits,
                    $"Missing retained survey {id} for seat {seat}");
                Require(Offered(known),$"No usable berth for surveyed alloy {id} after the observer returned");
                return known;
            }
            throw new InvalidOperationException($"No surveyed prime berth on {map.Code} home {first.HomePad}"+
                (requiredNode.HasValue ? $" for alloy {requiredNode.Value}" : ""));
        }

        // Compare accepted commands and visible inputs. Only the rival's
        // private home assignment varies between each pair of fresh games.
        internal static void CommandOpening()
        {
            foreach (int seat in new[] { 0, 1 })
            foreach (Side faction in new[] { Side.FarShore, Side.Custodians })
            {
                bool fs = faction == Side.FarShore;
                Side west = seat == 0 ? faction : fs ? Side.Custodians : Side.FarShore;
                var ground = InvestmentGround(seat, faction).WithPrivateDeposits();
                int pairs = 0;
                void Pair(int style, int funds, int expected, string? field = null, int value = 0, RidgeMap? closed = null)
                {
                    var board = closed?.WithPrivateDeposits() ?? ground;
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
                        Require(d.Deployment!.AssignedDraw==deployment,label + " paired opening changed");
                        var view = fs && closed==null && cfg.WorksEnabled ? SurveyInvestment(d,seat) : d.View(seat);
                        Require(view.Own == faction && view.HomeFor(1-seat)<0 &&
                            view.WorksFor(1-view.Seat).Phase == SitePhase.None &&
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
                                CampusReport.PrimeAt(view.Layout,goal.X,goal.Y), label + " wrong destination");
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
                            // The premium is tied to a real surveyed deposit.
                            // Anchoring must leave a walkable loading apron.
                            var game = d.View(seat);
                            var hand = game.Units.First(c => c.Seat == seat && c.Kind == Hull.Worker);
                            int reach = board.Scale.Get("FS-Anchored").Width;
                            var nearby = Enumerable.Range(board.FoundingSites,board.DrySites-board.FoundingSites)
                                .Where(i => {
                                    if (!game.KnownSeam(i) || !game.Layout.TrySite(i,out var p)) return false;
                                    long u = goal.X-p.X, v = goal.Y-p.Y;
                                    return !RidgeLayout.IsRare(p.Type) &&
                                        u*u+v*v <= (long)reach*reach;
                                }).ToArray();
                            Require(nearby.Length > 0,label + " no nearby surveyed alloy");
                            var lanes=from id in nearby
                                      from slot in Enumerable.Range(0,RidgeLayout.SlotCount)
                                      let apron=game.Layout.PickupAt(id,slot)
                                      where RidgeConvoy.Fits(game.Layout,Hull.Worker,apron.X,apron.Y)
                                      let route=RidgeConvoy.Plan(game.Layout,Hull.Worker,hand.X,hand.Y,apron.X,apron.Y)
                                      where route!=null
                                      select (apron,route);
                            var lane=lanes.FirstOrDefault();
                            Require(lane.route != null,label + " anchored shop blocked loading");
                            SurveyTrip(game.Layout,(hand.X,hand.Y),lane.apron,lane.route!,label);
                        }
                        return (before, sent.ToArray());
                    }
                    // A requested pair may be reassigned by the production
                    // solver. Compare only actual, distinct rival placements.
                    var roster=RidgeRoster.Pair(west,RidgeSeats.OtherFaction(west),false);
                    int a=-1,b=-1;
                    foreach(int home in board.Homelands)
                    {
                        a=-1;
                        foreach(int other in board.Homelands)
                        {
                            if(home==other) continue;
                            int draw=seat==0 ? RidgeDeployment.PairedDraw(board,home,other)
                                : RidgeDeployment.PairedDraw(board,other,home);
                            var placed=RidgeDeployment.CreatePair(roster,board,cfg,draw);
                            if(placed.AssignedDraw!=draw) continue;
                            if(a<0) a=draw;
                            else { b=draw; break; }
                        }
                        if(b>=0) break;
                    }
                    Require(a>=0 && b>=0 && board.PairedHome(a,seat)==board.PairedHome(b,seat) &&
                        board.PairedHome(a,1-seat)!=board.PairedHome(b,1-seat),label + " no private rival contrast");
                    var first = Decide(a);
                    var second = Decide(b);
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
