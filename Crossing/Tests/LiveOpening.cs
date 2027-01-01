#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Crossing
{
    public static partial class DuelChecks
    {
        private const int LiveOpeningInterval = 15;
        internal sealed record LiveOpeningInputs(int Seat, Side Faction, int Raider, int Scout,
            int RaidX, int RaidY, int Gap, int Applied);

        private static int LiveOpeningOffer(Side faction) =>
            GridField(faction == Side.FarShore ? "worksPrime" : "worksReserve");

        private static RidgeConfig LiveOpeningRules(Side faction) =>
            Preset((GridField("aiStyle"), 2), (GridField("startAlloy"), 1000),
                (GridField("fog"), 1), (GridField("thinkTicks"), 60),
                (LiveOpeningOffer(faction), faction == Side.FarShore ? RidgeConfig.Standard.WorksStock : 0));

        private static Side LiveOpeningWest(int seat, Side faction) =>
            seat == 0 ? faction : faction == Side.FarShore ? Side.Custodians : Side.FarShore;

        private static string LiveOpeningKey(int seat, Side faction) =>
            $"live-opening-{seat}-{(faction == Side.FarShore ? "far" : "custodians")}";

        // Preserve the recorded first choice, including its worker assignments,
        // orders and purchases, before reopening it under matched observations.
        internal static (Duel Game, LiveOpeningInputs Inputs) AuthorLiveOpening(int seat, Side faction)
        {
            var setup = LiveOpeningRules(faction);
            var map = Scenario.Situation.Proposals(InvestmentGround(seat, faction));
            var d = Scenario.Open(Arena.Ridge, LiveOpeningWest(seat, faction), Side.FarShore, setup, true, map, 0);
            var recording = d.Recording ?? Scenario.Record(d);

            string label = $"Seat {seat} {faction} live investment";
            Require(d.Apply(0, Ready) && d.Apply(1, Ready), label + " readiness");
            if (faction == Side.FarShore) SurveyInvestment(d, seat);
            if (d.Tick == 0) d.Step();
            Require(d.Tick == 1 && setup.PlanDue(d.Tick), label + " missed the first scheduled choice");
            d.Think(seat);
            var first = d.View(seat).HomeWorks;
            Require(first.Phase == SitePhase.Seating && first.Builder == 0 && !first.Independent,
                label + " no baseline commitment");
            d.Step();
            Order(d, seat, Maneuver.Found, 0, (int)WorksAction.Cancel);

            int raider = Own(d, 1 - seat, Hull.Patrol).Id;
            int scout = Own(d, seat, Hull.Patrol).Id;
            var observer = d.View(seat);
            int gap = setup.Sight(Hull.Patrol) / 2;
            var terrain = observer.Layout;
            var raid = OpenStrip(terrain, gap, terrain.Scale.Wall(Hull.Patrol),
                anchor: terrain.Pad(observer.HomePad),
                accept: (x, y) => terrain.InHomeland(observer.HomePad, x, y) &&
                    d.OpenForStage(raider, x, y) && !RidgeVision.Current(observer, x, y) &&
                    d.OpenForStage(scout, x, y + gap) && terrain.FireLine(x, y, x, y + gap));
            d.StageReach(raider, raid);
            Require(!d.View(seat).Units.Any(c => c.Id == raider), label + " intruder must start outside sight");
            return (d, new LiveOpeningInputs(seat, faction, raider, scout, raid.X, raid.Y, gap, recording.InputCount));
        }

        internal static bool AtLiveOpeningCut(Duel d, LiveOpeningInputs inputs, int seat, Side faction)
        {
            if ((uint)seat >= RidgeCapacity.PairedSeats || inputs.Seat != seat || inputs.Faction != faction ||
                d.Map != Arena.Ridge || d.Tick != 2 || !d.AllActiveSeatsReady || !d.Solo || !d.StagedSource ||
                d.Paused || d.Winner != RidgeOutcome.Playing || d.ConfigRevision != 0 ||
                !d.Config.Equals(LiveOpeningRules(faction)) || inputs.Gap != d.Config.Sight(Hull.Patrol) / 2)
                return false;
            int seed = faction == Side.FarShore ? (seat == 0 ? 25619 : 4) : 119;
            if (d.SourceSeed != seed) return false;

            var observer = d.View(seat);
            var raider = d.View(1 - seat).ReportedContact(inputs.Raider);
            var scout = observer.ReportedContact(inputs.Scout);
            var terrain = observer.Layout;
            return observer.FactionOf(0) == LiveOpeningWest(seat, faction) &&
                observer.FactionOf(seat) == faction && observer.HomeWorks.Phase == SitePhase.Cold &&
                raider is { Kind: Hull.Patrol } && raider.Seat == 1 - seat &&
                (raider.X, raider.Y) == (inputs.RaidX, inputs.RaidY) &&
                scout is { Kind: Hull.Patrol } && scout.Seat == seat &&
                observer.ReportedContact(inputs.Raider) == null &&
                !RidgeVision.Current(observer, inputs.RaidX, inputs.RaidY) &&
                terrain.InHomeland(observer.HomePad, inputs.RaidX, inputs.RaidY) &&
                d.OpenForStage(inputs.Scout, inputs.RaidX, inputs.RaidY + inputs.Gap) &&
                terrain.FireLine(inputs.RaidX, inputs.RaidY, inputs.RaidX, inputs.RaidY + inputs.Gap);
        }

        internal static void VerifyLiveOpeningHistory(Duel d, RecordedMatch cut, int seat)
        {
            Require(cut.StartTick == 0 && cut.EndTick == d.Tick && cut.Staged && cut.InputCount >= 6,
                "Live investment lost its first decision and cancellation history");
            bool IsOrder(MatchInput item, InputOrigin origin, int seat, int tick, Directive order) =>
                item.Origin == origin && item.Seat == seat && item.Tick == tick &&
                item.Accepted && item.Order.Same(order);
            var cancel = cut.Input(cut.InputCount - 2);
            var intrusion = cut.Input(cut.InputCount - 1);
            Require(IsOrder(cut.Input(0), InputOrigin.Player, 0, 0, Ready) &&
                IsOrder(cut.Input(1), InputOrigin.Player, 1, 0, Ready) &&
                (uint)seat < RidgeCapacity.PairedSeats && IsOrder(cancel, InputOrigin.Player, seat, 2,
                    new Directive(Maneuver.Found, 0, (int)WorksAction.Cancel)) &&
                intrusion.Origin == InputOrigin.Fixture && intrusion.Tick == 2 && intrusion.Accepted,
                "Live investment lost paired readiness, cancellation or the staged intrusion");
            bool far = d.View(seat).FactionOf(seat) == Side.FarShore;
            bool commissioned = false, decided = false;
            for (int i = 2; i < cut.InputCount - 2; i++)
            {
                var item = cut.Input(i);
                if (item.Origin == InputOrigin.Fixture)
                {
                    Require(far && !decided && item.Tick <= 1 && item.Accepted,
                        "Unexpected edit during the first investment decision");
                    continue;
                }
                Require(!decided && item.Seat == seat && item.Tick == 1 &&
                    item.Origin is InputOrigin.Controller or InputOrigin.Decision,
                    "Changed first investment decision, timing or audience");
                if (item.Origin == InputOrigin.Decision) decided = item.Accepted;
                commissioned |= IsOrder(item, InputOrigin.Controller, seat, 1,
                    new Directive(Maneuver.Found, 0, (int)WorksAction.Commission)) ||
                    far && item.Origin == InputOrigin.Controller && item.Accepted &&
                    item.Order.Action == Maneuver.SiteWorks && item.Order.Unit == 0;
            }
            Require(decided && commissioned, "First controller decision did not accept civic commission");
        }

        internal static void LiveOpening()
        {
            foreach (var family in LiveOpeningFamilies()) family.Test();
        }

        internal static IEnumerable<Checks.Family> LiveOpeningFamilies()
        {
            foreach (int seat in new[] { 0, 1 })
            foreach (Side faction in new[] { Side.FarShore, Side.Custodians })
                yield return Checks.Family.Probe(() => CheckLiveOpening(seat, faction),
                    $"DuelChecks.ReachChecks.LiveOpening.{seat}.{faction}");
        }

        private static void CheckLiveOpening(int seat, Side faction)
        {
            string key = LiveOpeningKey(seat, faction);
            var (d, inputs) = Scenario.Situation.Load<LiveOpeningInputs>(key, startGameplay: false);
            Require(AtLiveOpeningCut(d, inputs, seat, faction), "Changed live investment start");
            var startingWorld = d.CaptureCheckpoint();
            var startingKnowledge = d.CaptureKnowledge();
            var terrain = d.CheckpointTerrain.DepositGround();

            RunLiveOpening(d, inputs, "unchanged");
            foreach (string mode in new[] { "hidden", "scouted", "fog off" })
            {
                var branch = startingWorld.Restore();
                branch.RestoreKnowledge(startingKnowledge);
                using var recording = Scenario.Record(branch, openingTerrain: terrain);
                Scenario.Situation.CompareBranch(key, branch, mode);
                RunLiveOpening(branch, inputs, mode);
            }
        }

        private static void RunLiveOpening(Duel d, LiveOpeningInputs inputs, string mode)
        {
            int seat = inputs.Seat;
            int offer = LiveOpeningOffer(inputs.Faction);
            string label = $"Seat {seat} {inputs.Faction} live investment {mode}";
            string span = $"{seat}-{inputs.Faction}-{mode}";
            bool Seen() => d.View(seat).Units.Any(c => c.Id == inputs.Raider);
            Require(!Seen(), label + " intruder must start outside sight");
            using (Scenario.TimedGameplay(d, $"investment-exposure-{span}"))
            {
                Adjust(d, GridField("thinkTicks"), LiveOpeningInterval);
                if (mode != "unchanged") Adjust(d, offer, RidgeConfig.Standard[offer]);
                if (mode == "scouted") d.StageReach(inputs.Scout, (inputs.RaidX, inputs.RaidY + inputs.Gap));
                if (mode == "fog off") Adjust(d, GridField("fog"), 0);
                Require(d.Tick == 2, label + " edits advanced time");
                for (; d.Tick < 1 + LiveOpeningInterval; d.Step())
                {
                    d.Think(seat);
                    Require(d.View(seat).HomeWorks.Phase == SitePhase.Cold, label + " premature decision");
                }
            }

            bool observed = Seen();
            Require(observed == (mode is "scouted" or "fog off"), label + " wrong observation");
            using (Scenario.TimedGameplay(d, $"investment-decision-{span}"))
                d.Think(seat);

            var k = d.View(seat).HomeWorks;
            if (mode == "hidden" && inputs.Faction == Side.FarShore)
                Require(k.Phase == SitePhase.Moving && (k.TargetX, k.TargetY) != (k.X, k.Y) &&
                    CampusReport.PrimeAt(d.View(seat).Layout, k.TargetX, k.TargetY), label + " missed rich berth");
            else if (mode == "hidden")
                Require(k.Phase == SitePhase.Seating && k.Pending && !k.Independent &&
                    k.Builder > 0 && k.Quote == d.Config.WorksBuildPrice &&
                    Actor(d, seat, k.Builder).State == Work.Commission, label + " lost paid builder");
            else
                Require(k.Phase == SitePhase.Seating && k.Builder == 0 && !k.Independent && k.Quote == 0,
                    label + " chose a risky commitment");
            Scenario.ObserveOutcome($"LiveOpening/seat-{seat}/{inputs.Faction}/{mode.Replace(' ', '-')}", new
            {
                Seat = seat, Faction = inputs.Faction.ToString(), Tick = d.Tick, Observed = observed,
                Phase = k.Phase.ToString(), k.Builder, k.Quote
            }, casePrefix: $"REACH.DuelChecks.ReachChecks.LiveOpening.{seat}.{inputs.Faction}");
            Console.WriteLine($"PASS {label} tick={d.Tick} observed={observed} phase={k.Phase} builder={k.Builder} quote={k.Quote}");
        }
    }
}
