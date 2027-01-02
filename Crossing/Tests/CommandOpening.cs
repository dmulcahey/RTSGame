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

        // Use the same proposed deposits for every funded choice and
        // rejection on this survey. Hidden rival homes still vary per pair.
        private static RidgeMap InvestmentAuthority(int seat,Side faction) =>
            Scenario.Situation.Proposals(InvestmentGround(seat,faction));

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
            int retained=0;
            foreach(int id in prospects)
            {
                var faces=Enumerable.Range(0,RidgeLayout.SlotCount)
                    .OrderBy(i=>Math.Abs(i-RidgeLayout.SlotCount/2))
                    .Select(i=>map.PickupAt(id,i));
                bool inspected=false;
                foreach(var face in faces)
                {
                    if(!game.OpenForStage(eye.Id,face.X,face.Y)) continue;
                    game.StageReach(eye.Id,face);
                    if(game.View(seat).Observed(id)) { inspected=true; break; }
                    game.StageReach(eye.Id,(eye.X,eye.Y));
                }
                if(!inspected) continue;
                game.Step();
                var seen=game.View(seat);
                game.StageReach(eye.Id,(eye.X,eye.Y));
                var known=game.View(seat);
                Require(seen.SurveyTick(id)==seen.Tick && seen.Remaining[id]>0 &&
                    known.KnownSeam(id) && known.Layout.TrySite(id,out var p) && p==map.Site(id) &&
                    known.SurveyTick(id)==seen.Tick && !known.Layout.HasPrivateDeposits,
                    $"Missing retained survey {id} for seat {seat}");
                retained++;
                // A surveying worker at the pickup can block the anchor.
                // Use the occupied opening after the worker returns.
                if(Offered(known)) return known;
                Require(!requiredNode.HasValue,$"No usable berth for surveyed alloy {id} after the observer returned");
            }
            throw new InvalidOperationException($"No usable prime placement on {map.Code} home {first.HomePad}, {retained} retained surveys"+
                (requiredNode.HasValue ? $" for alloy {requiredNode.Value}" : ""));
        }

        // Compare accepted commands and visible inputs. Only the rival's
        // private home assignment varies between each pair of fresh games.
        private static void CommandOpeningFirstShore() => CommandOpening(0,Side.FarShore);
        private static void CommandOpeningFirstCustodians() => CommandOpening(0,Side.Custodians);
        private static void CommandOpeningSecondShore() => CommandOpening(1,Side.FarShore);
        private static void CommandOpeningSecondCustodians() => CommandOpening(1,Side.Custodians);

        private static void CommandOpening(int seat,Side faction)
        {
            bool fs = faction == Side.FarShore;
            Side west = seat == 0 ? faction : fs ? Side.Custodians : Side.FarShore;
            var ground = InvestmentAuthority(seat,faction);
            (int A,int B)? comparison=null;
            int pairs = 0;
            void Pair(string arm, int style, int funds, int expected, string? field = null, int value = 0, RidgeMap? closed = null)
            {
                var board = closed?.WithPrivateDeposits() ?? ground;
                var options = new List<(int, int)> {
                    (GridField("aiStyle"), style), (GridField("startAlloy"), funds)
                };
                if (field != null) options.Add((GridField(field), value));
                var cfg = Preset(options.ToArray());
                string label = $"Seat {seat} {faction}, {board.Code}, style {style}, {funds} alloy" +
                    (field == null ? "" : $", {field} {value}");
                (byte[] Input, Directive[] Orders, SitePhase Phase, int Builder, int Quote, SitePhase FinalPhase)
                    Decide(int deployment)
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
                    var decision = k;
                    if (expected == 0)
                    {
                        Require(founding.Length == 0 && k.Phase == SitePhase.None, label + " disabled order");
                        return (before, sent.ToArray(), decision.Phase, decision.Builder, decision.Quote, k.Phase);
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
                    return (before, sent.ToArray(), decision.Phase, decision.Builder, decision.Quote, k.Phase);
                }
                // A requested pair may be reassigned by the production
                // solver. Compare only actual, distinct rival placements.
                var roster=RidgeRoster.Pair(west,RidgeSeats.OtherFaction(west),false);
                // Keep the founding sites fixed when changing only the
                // decision rules. Decide checks BOTH assignments under the
                // current config before any orders can count.
                (int a,int b)=closed==null && comparison.HasValue ? comparison.Value : (-1,-1);
                if(a<0)
                {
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
                    if(closed==null) comparison=(a,b);
                }
                Require(a>=0 && b>=0,label + " no private rival contrast");
                int[] homes = { board.PairedHome(a,seat), board.PairedHome(b,seat) };
                int[] rivals = { board.PairedHome(a,1-seat), board.PairedHome(b,1-seat) };
                Require(homes[0]==homes[1] && rivals[0]!=rivals[1],label + " no private rival contrast");
                var first = Decide(a);
                var second = Decide(b);
                bool sameInput = first.Input.SequenceEqual(second.Input);
                bool sameOrders = first.Orders.SequenceEqual(second.Orders);
                Require(sameInput && sameOrders,label + " hidden deployment affected the decision");
                static string[] FoundingActions(Directive[] orders) => orders
                    .Where(order => order.Action is Maneuver.Found or Maneuver.SiteWorks)
                    .Select(order => order.Action.ToString()).ToArray();
                Scenario.ObserveOutcome($"CommandOpening/seat-{seat}/{faction}/{arm}",new
                {
                    Seat=seat, Faction=faction.ToString(), Style=cfg[GridField("aiStyle")], Funds=cfg[GridField("startAlloy")],
                    Option=field, Value=field==null ? 0 : cfg[GridField(field)],
                    Closed=closed!=null, Draws=new[]{a,b}, Homes=homes, Rivals=rivals, SameInput=sameInput, SameOrders=sameOrders,
                    Phases=new[]{first.Phase.ToString(),second.Phase.ToString()}, Builders=new[]{first.Builder,second.Builder},
                    Quotes=new[]{first.Quote,second.Quote}, BuildPrice=cfg.WorksBuildPrice, WorksStock=cfg.WorksStock,
                    FinalPhases=new[]{first.FinalPhase.ToString(),second.FinalPhase.ToString()},
                    Founding=new[]{FoundingActions(first.Orders),FoundingActions(second.Orders)}
                },casePrefix:"REACH.DuelChecks.CommandOpening");
                ++pairs;
            }
            // With works disabled the first compact Custodian district
            // has no direct depot approach. It used to exhaust the decision
            // on one crew before giving the other occupants a turn.
            bool detached=!fs && seat==0;
            if(detached)
            {
                Pair("detached-control",2,500,0,"worksEnabled",0);
                Require(comparison is { A:0 },"Missing the detached depot decision");
                comparison=null;
            }
            foreach (int style in new[] { 0, 1, 2 }) Pair($"style{style}-220-local",style,220,1);
            Pair("style1-500-local",1,500,1);
            Pair("style2-500-paid-work",2,500,2);
            Pair("style2-500-disabled",2,500,0,"worksEnabled",0);
            if (fs)
            {
                Pair("style0-500-local",0,500,1);
                Pair("style2-500-unavailable-prime",2,500,1,closed:RidgeMap.Generate(68231,seat==1));
                Pair("style2-500-no-advantage",2,500,1,"worksPrime",RidgeConfig.Standard.WorksStock);
            }
            else Pair("style2-500-unaffordable-paid-work",2,500,1,"worksBuildPrice",600);
            Require(pairs==(fs ? 9 : detached ? 8 : 7),$"Incomplete private opening comparisons for {seat} {faction}");
            Console.WriteLine($"PASS seat {seat} {faction} industrial openings, {pairs} private deployment pairs, funded choice and fallback");
        }
    }
}
